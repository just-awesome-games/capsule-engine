using System.Runtime.InteropServices;
using Capsule.Input;
using Capsule.Runtime.Platform;

namespace Capsule.Runtime.Input;

// Turns the OS keyboard into a DeviceSnapshot. The only place hardware enters the engine. A key is
// read by its scancode, the key's position, whatever character the active layout prints on it, and
// that character is read separately, for InputState.KeyCharacter.
internal static class KeyboardSampler
{
    private static readonly int[] ScancodeByKey = BuildLookup();

    // The length of a key layout table, which is indexed by key.
    internal static int KeyCount => ScancodeByKey.Length;

    // The keys held now, and every key that went down since the last sample, released or not.
    internal static unsafe DeviceSnapshot Sample(InputEvents events)
    {
        int count;
        byte* state = Sdl3.SDL_GetKeyboardState(&count);
        ReadOnlySpan<byte> held = state == null ? default : new ReadOnlySpan<byte>(state, count);
        ReadOnlySpan<bool> pressed = events.KeysPressed;
        DeviceSnapshot snapshot = DeviceSnapshot.Empty;

        // From 1, because index 0 is Key.None and not a snapshot member.
        for (int index = 1; index < ScancodeByKey.Length; index++)
        {
            int code = ScancodeByKey[index];
            if ((code < held.Length && held[code] != 0) || pressed[code])
            {
                snapshot = snapshot.With((Key)index);
            }
        }

        return snapshot;
    }

    // Writes into characters, indexed by key, what the active layout prints on each key's position,
    // uppercased, and null for a key it prints no character on. Allocates, and runs only when the
    // layout changes.
    internal static unsafe void ReadLayout(string?[] characters)
    {
        for (int index = 1; index < ScancodeByKey.Length && index < characters.Length; index++)
        {
            uint keycode = Sdl3.SDL_GetKeyFromScancode(ScancodeByKey[index], Sdl3.KeymodNone, keyEvent: false);
            characters[index] = PrintsCharacter(keycode)
                ? Marshal.PtrToStringUTF8((nint)Sdl3.SDL_GetKeyName(keycode)) is { Length: > 0 } name ? name.ToUpperInvariant() : null
                : null;
        }
    }

    // Whether an SDL keycode is a character the key prints. Space, the control characters and Delete
    // print none, and neither does a keycode that names a scancode or an extended key.
    internal static bool PrintsCharacter(uint keycode) =>
        (keycode & (Sdl3.KeycodeScancodeMask | Sdl3.KeycodeExtendedMask)) == 0 && keycode > ' ' && keycode != 0x7F;

    private static int[] BuildLookup()
    {
        // GetValues sorts by value. The last key is the highest.
        Key[] keys = Enum.GetValues<Key>();
        int[] lookup = new int[(int)keys[^1] + 1];
        foreach (Key key in keys)
        {
            lookup[(int)key] = Scancode.Of(key);
        }

        return lookup;
    }
}
