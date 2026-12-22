using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Unicode;
using Capsule.Diagnostics;
using Capsule.Input;
using Capsule.Rendering;

namespace Capsule.Localization;

// A key and the arguments that fill it, decoded on demand into a caller's buffer in any language. A keyed
// Label holds one and decodes it again on each language change, and on each input change while it names a
// button. Run.GetText decodes one once.
internal sealed class KeyedText
{
    // The most room a formatted argument is given. A TryFormat that refuses every size would otherwise grow the
    // buffer without end, and a value it does not fit is formatted as a string.
    internal const int MaxFormatted = 4096;

    // Each pseudo-language literal's text before it is rewritten, shared by every decode on the thread. A literal
    // is rewritten whole before a decode goes on, and a nested one then reuses it.
    [ThreadStatic]
    private static char[]? LiteralScratch;

    // The text of each argument formatted once at the call, each ending at its slot's End. A key argument is
    // held in its slot's Key instead, marked in _keyArguments, and resolves with the template. A button or
    // action argument is held the same way, in Button and Action, and marked in _buttonArguments.
    private char[] _arguments = [];
    private Slots _slots;
    private int _keyArguments;
    private int _buttonArguments;
    private int _argumentCount;

    // How the pseudo-language rewrites a literal: not at all, as words, or as a lone caption that may double.
    private enum Pseudo
    {
        None,
        Words,
        Caption,
    }

    // The key the text resolves from. Default until the first Set, and for a bare button or action.
    internal TextKey Key { get; private set; }

    // Whether the text names a button, and changes with the device, the pad, the layout or the bindings.
    internal bool NamesButtons => _buttonArguments != 0;

    internal void Set(TextKey text) => Reset(text, 0, 0);

    // Holds one button or action alone, with no text around it.
    internal void SetBare<T>(T value)
    {
        Key = default;
        _argumentCount = 0;
        _keyArguments = 0;
        _buttonArguments = 0;
        Append(value);
    }

    internal void Set<T0>(TextKey text, T0 arg0)
    {
        ValidateKeyArgument(arg0, nameof(arg0));
        Reset(text, 1, IntegerBit<T0>(0));
        Append(arg0);
    }

    internal void Set<T0, T1>(TextKey text, T0 arg0, T1 arg1)
    {
        ValidateKeyArgument(arg0, nameof(arg0));
        ValidateKeyArgument(arg1, nameof(arg1));
        Reset(text, 2, IntegerBit<T0>(0) | IntegerBit<T1>(1));
        Append(arg0);
        Append(arg1);
    }

    internal void Set<T0, T1, T2>(TextKey text, T0 arg0, T1 arg1, T2 arg2)
    {
        ValidateKeyArgument(arg0, nameof(arg0));
        ValidateKeyArgument(arg1, nameof(arg1));
        ValidateKeyArgument(arg2, nameof(arg2));
        Reset(text, 3, IntegerBit<T0>(0) | IntegerBit<T1>(1) | IntegerBit<T2>(2));
        Append(arg0);
        Append(arg1);
        Append(arg2);
    }

    // Decodes the text in the shipped language closest to tag into buffer from its start, growing it while
    // it is too short, and returns the length written. A button argument reads input, and takes the game's
    // own names from names, the run's table, else from the text's own table, else the engine's English. Font is
    // the one the text draws in. The pseudo-language accents a letter only where it carries the accented form,
    // or always when it is null.
    internal int Decode(string? tag, InputState input, StringTable? names, BitmapFont? font, ref char[] buffer)
    {
        Decoding at = new(tag, input, names ?? Key.Table, font);
        if (Key.IsDefault)
        {
            return DecodeArgument(ref at, 0, Pseudo.None, ref buffer, length: 0);
        }

        ReadOnlySpan<byte> template = Template(Key, tag, out int language);
        Pseudo pseudo = !PseudoLanguage.Shows(tag) ? Pseudo.None
            : template.IndexOfAny(StringTable.Placeholder, StringTable.PluralOpen) < 0 ? Pseudo.Caption
            : Pseudo.Words;

        return DecodeTemplate(ref at, Key.Table, language, template, pseudo, counted: -1, ref buffer, length: 0);
    }

    // 1 << index when T is an integer type a plural form selects on, else 0. The JIT folds it to a constant.
    private static int IntegerBit<T>(int index) =>
        typeof(T) == typeof(sbyte) || typeof(T) == typeof(byte) || typeof(T) == typeof(short) || typeof(T) == typeof(ushort)
        || typeof(T) == typeof(int) || typeof(T) == typeof(uint) || typeof(T) == typeof(long) || typeof(T) == typeof(ulong)
            ? 1 << index
            : 0;

    // An integer value's magnitude, and whether it is negative. The JIT keeps only T's branch.
    private static ulong Magnitude<T>(T value, out bool negative)
    {
        if (typeof(T) == typeof(byte) || typeof(T) == typeof(ushort) || typeof(T) == typeof(uint) || typeof(T) == typeof(ulong))
        {
            negative = false;

            return typeof(T) == typeof(byte) ? Unsafe.As<T, byte>(ref value)
                : typeof(T) == typeof(ushort) ? Unsafe.As<T, ushort>(ref value)
                : typeof(T) == typeof(uint) ? Unsafe.As<T, uint>(ref value)
                : Unsafe.As<T, ulong>(ref value);
        }

        long signed = typeof(T) == typeof(sbyte) ? Unsafe.As<T, sbyte>(ref value)
            : typeof(T) == typeof(short) ? Unsafe.As<T, short>(ref value)
            : typeof(T) == typeof(int) ? Unsafe.As<T, int>(ref value)
            : Unsafe.As<T, long>(ref value);
        negative = signed < 0;

        // Negating long.MinValue wraps to itself, whose bits as a ulong are its magnitude.
        return negative ? unchecked((ulong)-signed) : (ulong)signed;
    }

    // Takes a key, once its argument count is checked and every argument that selects a plural form is an
    // integer, and drops the arguments of any key before it. Nothing changes when it throws.
    private void Reset(TextKey text, int arguments, int integers)
    {
        _ = text.Required(nameof(text));
        if (text.ArgumentCount != arguments)
        {
            throw new ArgumentException(
                $"The text '{text}' takes {text.ArgumentCount} argument(s), and {arguments} were passed. Call the overload taking {text.ArgumentCount}.",
                nameof(text));
        }

        if ((text.PluralMask & ~integers) is not 0 and int refused)
        {
            throw new ArgumentException(
                $"The text '{text}' selects a plural form on argument {int.TrailingZeroCount(refused)}, which was passed no integer. Pass a count of an integer type, sbyte to ulong.",
                nameof(text));
        }

        Key = text;
        _argumentCount = 0;
        _keyArguments = 0;
        _buttonArguments = 0;
    }

    // Refuses a key argument no text can show: a null or default key, or one with placeholders of its own.
    // The JIT drops the call for any other value type.
    private static void ValidateKeyArgument<T>(T value, string parameter)
    {
        if (typeof(T) == typeof(TextKey?) && !Unsafe.As<T, TextKey?>(ref value).HasValue)
        {
            throw new ArgumentException("The text key is null and names no text. Pass a key that names one.", parameter);
        }

        if (!TryGetKey(ref value, out TextKey key))
        {
            return;
        }

        _ = key.Required(parameter);
        if (key.ArgumentCount != 0)
        {
            throw new ArgumentException(
                $"The text '{key}' takes {key.ArgumentCount} argument(s) and cannot fill a placeholder. Pass a key taking none, or fill its placeholders in the outer text.",
                parameter);
        }
    }

    // Formats one argument after the ones before it, growing the buffer they share while it is too short.
    // An integer is also kept as the count a plural form selects on, and a key, a button or an action is kept
    // to resolve with the template, taking no room in the buffer.
    private void Append<T>(T value)
    {
        int start = _argumentCount == 0 ? 0 : _slots[_argumentCount - 1].End;
        ref Slot slot = ref _slots[_argumentCount];
        int written = 0;
        if (IntegerBit<T>(0) != 0)
        {
            slot.Count = Magnitude(value, out slot.Negative);
        }

        if (TryGetKey(ref value, out slot.Key))
        {
            _keyArguments |= 1 << _argumentCount;
        }
        else if (IsButton<T>())
        {
            (slot.Button, slot.Action) = typeof(T) == typeof(InputAction)
                ? (InputButton.None, Unsafe.As<T, InputAction>(ref value))
                : (Button(ref value), default);
            _buttonArguments |= 1 << _argumentCount;
        }
        else if (value is not ISpanFormattable || !TryFormat(value, start, out written))
        {
            // A string's ToString is the string itself.
            string formatted = (value is IFormattable formattable ? formattable.ToString(null, CultureInfo.InvariantCulture) : value?.ToString()) ?? string.Empty;
            Reserve(ref _arguments, start + formatted.Length);
            formatted.CopyTo(_arguments.AsSpan(start));
            written = formatted.Length;
        }

        slot.End = start + written;
        _argumentCount++;
    }

    // Formats value into the arguments from start, giving it room up to MaxFormatted, and false where it never fits.
    private bool TryFormat<T>(T value, int start, out int written)
    {
        // Optimized code (tiered JIT, Release, NativeAOT) elides the box this cast makes of a value type, as the
        // runtime's own interpolated-string handler relies on. Debug code boxes.
        while (!((ISpanFormattable)value!).TryFormat(_arguments.AsSpan(start), out written, default, CultureInfo.InvariantCulture))
        {
            if (_arguments.Length - start >= MaxFormatted)
            {
                return false;
            }

            Reserve(ref _arguments, Math.Min(Math.Max(start + 16, _arguments.Length * 2), start + MaxFormatted));
        }

        return true;
    }

    // The key value is or holds: a TextKey, a TextKey? with a value, or an object boxing one. The JIT keeps
    // only T's branch, and reads a key of either value type without boxing it.
    private static bool TryGetKey<T>(ref T value, out TextKey key)
    {
        if (typeof(T) == typeof(TextKey))
        {
            key = Unsafe.As<T, TextKey>(ref value);

            return true;
        }

        if (typeof(T) == typeof(TextKey?))
        {
            TextKey? held = Unsafe.As<T, TextKey?>(ref value);
            key = held.GetValueOrDefault();

            return held.HasValue;
        }

        if (!typeof(T).IsValueType && value is TextKey boxed)
        {
            key = boxed;

            return true;
        }

        key = default;

        return false;
    }

    // Whether T names a button: an InputButton, an enum that converts to one, or an action. The JIT folds it.
    private static bool IsButton<T>() =>
        typeof(T) == typeof(InputButton) || typeof(T) == typeof(Key) || typeof(T) == typeof(PadButton)
        || typeof(T) == typeof(MouseButton) || typeof(T) == typeof(StickDirection) || typeof(T) == typeof(InputAction);

    // The button value names, of a type IsButton holds other than an action. The JIT keeps only T's branch.
    private static InputButton Button<T>(ref T value) =>
        typeof(T) == typeof(Key) ? Unsafe.As<T, Key>(ref value)
        : typeof(T) == typeof(PadButton) ? Unsafe.As<T, PadButton>(ref value)
        : typeof(T) == typeof(MouseButton) ? Unsafe.As<T, MouseButton>(ref value)
        : typeof(T) == typeof(StickDirection) ? Unsafe.As<T, StickDirection>(ref value)
        : Unsafe.As<T, InputButton>(ref value);

    // Grows buffer to at least length, keeping what it holds.
    internal static void Reserve(ref char[] buffer, int length)
    {
        if (buffer.Length < length)
        {
            Array.Resize(ref buffer, Math.Max(length, buffer.Length * 2));
        }
    }

    // The key's encoded text in the shipped language closest to tag, and the language whose plural rules it
    // takes. The pseudo-language shows the fallback even where a table ships a tag it matches.
    private static ReadOnlySpan<byte> Template(TextKey key, string? tag, out int language)
    {
        StringTable table = key.Table;
        language = PseudoLanguage.Matches(tag) ? table.Fallback : table.Resolve(tag);
        ReadOnlySpan<byte> template = table.Template(language, key.Index);

        // A slot the language lacks holds the source text, whose plurals take the source language's rules.
        if (!template.IsEmpty && template[0] == StringTable.SourceText)
        {
            template = template[1..];
            language = 0;
        }

        return template;
    }

    // Decodes template into buffer from length on, and returns the new length. A plural block writes the
    // branch its count selects, in which each count mark writes the text of argument counted. The
    // pseudo-language rewrites each literal, and a key argument's text as words.
    private int DecodeTemplate(ref Decoding at, StringTable table, int language, ReadOnlySpan<byte> template, Pseudo pseudo, int counted, ref char[] buffer, int length)
    {
        while (true)
        {
            int marker = template.IndexOfAny(StringTable.Placeholder, StringTable.PluralOpen, StringTable.Count);
            ReadOnlySpan<byte> literal = marker < 0 ? template : template[..marker];

            // A UTF-8 byte decodes to at most one char. The build check lets a shipping publish trim the rewrite.
            if (!Development.IsSupported || pseudo == Pseudo.None)
            {
                Reserve(ref buffer, length + literal.Length);
                _ = Utf8.ToUtf16(literal, buffer.AsSpan(length), out _, out int decoded);
                length += decoded;
            }
            else
            {
                char[] scratch = LiteralScratch ?? [];
                Reserve(ref scratch, literal.Length);
                LiteralScratch = scratch;
                _ = Utf8.ToUtf16(literal, scratch, out _, out int decoded);
                length = PseudoLanguage.Write(scratch.AsSpan(0, decoded), pseudo == Pseudo.Caption, at.Font, ref at.InTag, ref buffer, length);
            }

            if (marker < 0)
            {
                return length;
            }

            byte code = template[marker];
            if (code == StringTable.Count)
            {
                length = DecodeArgument(ref at, counted, pseudo, ref buffer, length);
                template = template[(marker + 1)..];
                continue;
            }

            int argument = template[marker + 1] - '0';
            template = template[(marker + 2)..];
            if (code == StringTable.Placeholder)
            {
                length = DecodeArgument(ref at, argument, pseudo, ref buffer, length);
                continue;
            }

            int close = template.IndexOf(StringTable.PluralClose);
            ref readonly Slot slot = ref _slots[argument];
            ReadOnlySpan<byte> branch = StringTable.Branch(template[..close], slot.Count, slot.Negative, table.Category(language, slot.Count));
            length = DecodeTemplate(ref at, table, language, branch, pseudo, argument, ref buffer, length);
            template = template[(close + 1)..];
        }
    }

    // Copies argument's formatted text into buffer at length, or decodes a key argument's text in the
    // shipped language closest to the decode's tag, or names a button or action argument's button, and returns
    // the new length.
    private int DecodeArgument(ref Decoding at, int argument, Pseudo pseudo, ref char[] buffer, int length)
    {
        int bit = 1 << argument;
        ref readonly Slot slot = ref _slots[argument];
        if ((_keyArguments & bit) != 0)
        {
            ReadOnlySpan<byte> template = Template(slot.Key, at.Tag, out int language);
            pseudo = pseudo == Pseudo.None ? Pseudo.None : Pseudo.Words;

            return DecodeTemplate(ref at, slot.Key.Table, language, template, pseudo, counted: -1, ref buffer, length);
        }

        if ((_buttonArguments & bit) != 0)
        {
            return DecodeButton(ref at, slot.Action.Name is null ? slot.Button : at.Input.ButtonFor(slot.Action), ref buffer, length);
        }

        int start = argument == 0 ? 0 : _slots[argument - 1].End;
        int count = slot.End - start;
        Reserve(ref buffer, length + count);
        _arguments.AsSpan(start, count).CopyTo(buffer.AsSpan(length));

        return length + count;
    }

    // Names button into buffer at length and returns the new length: the character the player's layout
    // prints on it, else the game's own name for it in the language closest to the decode's tag, else the
    // engine's English for the pad family the player used last. No button takes the name of none.
    private int DecodeButton(ref Decoding at, InputButton button, ref char[] buffer, int length)
    {
        string? name = at.Input.KeyCharacter(button);
        if (name is null)
        {
            (string path, name) = ButtonNames.Of(button, at.Input.PadFamily);
            if (at.Names?.Find(path) is { } key && key.ArgumentCount == 0)
            {
                ReadOnlySpan<byte> template = Template(key, at.Tag, out int language);

                return DecodeTemplate(ref at, at.Names, language, template, Pseudo.None, counted: -1, ref buffer, length);
            }
        }

        Reserve(ref buffer, length + name.Length);
        name.CopyTo(buffer.AsSpan(length));

        return length + name.Length;
    }

    // One decode's language tag, input and button names, and the pseudo-language's state through it: the font
    // whose glyphs decide its accents, and whether a [..] span runs on from the literal before.
    private ref struct Decoding(string? tag, InputState input, StringTable? names, BitmapFont? font)
    {
        internal readonly string? Tag = tag;
        internal readonly InputState Input = input;
        internal readonly StringTable? Names = names;
        internal readonly BitmapFont? Font = font;
        internal bool InTag;
    }

    // One argument: the end of its text in _arguments, the key or the button or action it holds, and the
    // magnitude and sign of an integer, the count a plural form selects on.
    private struct Slot
    {
        internal int End;
        internal TextKey Key;
        internal InputButton Button;
        internal InputAction Action;
        internal ulong Count;
        internal bool Negative;
    }

    // One slot per placeholder a key can take.
    [InlineArray(3)]
    private struct Slots
    {
        private Slot _slot;
    }
}
