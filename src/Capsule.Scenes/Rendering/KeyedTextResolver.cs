using Capsule.Assets;
using Capsule.Input;
using Capsule.Localization;
using Capsule.Scenes;

namespace Capsule.Rendering;

// A keyed label's key and arguments, and what they were last decoded under: the run, its language version, the font,
// and the input a button's name depends on while the text names one. The pseudo-language's accents follow the font.
internal sealed class KeyedTextResolver
{
    private Run? _run;
    private int _languageVersion;
    private BitmapFont? _font;
    private (InputDevice Device, PadFamily Family, int Bindings, int Layout) _inputs;

    // The key and arguments, which a keyed write fills before the next Decode reads them.
    internal KeyedText Text { get; } = new();

    // Makes the next Decode read the text whatever it last decoded under.
    internal void Reset() => _run = null;

    // Decodes the text into buffer with each argument's text in its placeholder and returns its length, or returns -1
    // while all it was last decoded under stands, which costs a few compares.
    internal int Decode(Run run, BitmapFont font, ref char[] buffer)
    {
        InputState input = run.InputState;
        (InputDevice, PadFamily, int, int) inputs = Text.NamesButtons
            ? (input.ActiveDevice, input.PadFamily, run.Input.Bindings.Version, input.KeyLayoutVersion)
            : default;
        bool sameFont = font == _font || !PseudoLanguage.Shows(run.ActiveLanguage);
        if (run == _run && run.LanguageVersion == _languageVersion && sameFont && inputs == _inputs)
        {
            return -1;
        }

        _run = run;
        _languageVersion = run.LanguageVersion;
        _font = font;
        _inputs = inputs;

        return Text.Decode(run.ActiveLanguage, input, run.Strings, font, ref buffer);
    }
}
