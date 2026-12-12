using Capsule.Input;

namespace Capsule.Runtime.Platform;

// The SDL_Scancode values a Key binds, from SDL_scancode.h. A scancode names a key's position on a
// US layout, whatever character the active layout prints on it.
internal static class Scancode
{
    // No discard arm: adding a Key without a mapping must fail the build (CS8509).
#pragma warning disable CS8524 // Key has no unnamed values; only a cast can produce one.
    internal static int Of(Key key) => key switch
    {
        Key.None => 0,
        Key.A => 4,
        Key.B => 5,
        Key.C => 6,
        Key.D => 7,
        Key.E => 8,
        Key.F => 9,
        Key.G => 10,
        Key.H => 11,
        Key.I => 12,
        Key.J => 13,
        Key.K => 14,
        Key.L => 15,
        Key.M => 16,
        Key.N => 17,
        Key.O => 18,
        Key.P => 19,
        Key.Q => 20,
        Key.R => 21,
        Key.S => 22,
        Key.T => 23,
        Key.U => 24,
        Key.V => 25,
        Key.W => 26,
        Key.X => 27,
        Key.Y => 28,
        Key.Z => 29,

        Key.Digit0 => 39,
        Key.Digit1 => 30,
        Key.Digit2 => 31,
        Key.Digit3 => 32,
        Key.Digit4 => 33,
        Key.Digit5 => 34,
        Key.Digit6 => 35,
        Key.Digit7 => 36,
        Key.Digit8 => 37,
        Key.Digit9 => 38,

        Key.Grave => 53,

        Key.Left => 80,
        Key.Right => 79,
        Key.Up => 82,
        Key.Down => 81,

        Key.Escape => 41,
        Key.Enter => 40, // SDL_SCANCODE_RETURN
        Key.Space => 44,
        Key.Tab => 43,
        Key.Backspace => 42,

        Key.LeftShift => 225,
        Key.RightShift => 229,
        Key.LeftControl => 224,
        Key.RightControl => 228,
        Key.LeftAlt => 226,
        Key.RightAlt => 230,

        Key.F1 => 58,
        Key.F2 => 59,
        Key.F3 => 60,
        Key.F4 => 61,
        Key.F5 => 62,
        Key.F6 => 63,
        Key.F7 => 64,
        Key.F8 => 65,
        Key.F9 => 66,
        Key.F10 => 67,
        Key.F11 => 68,
        Key.F12 => 69,

        Key.Minus => 45,
        Key.Equals => 46,
        Key.LeftBracket => 47,
        Key.RightBracket => 48,
        Key.Backslash => 49,
        Key.Semicolon => 51,
        Key.Apostrophe => 52,
        Key.Comma => 54,
        Key.Period => 55,
        Key.Slash => 56,

        Key.Insert => 73,
        Key.Delete => 76,
        Key.Home => 74,
        Key.End => 77,
        Key.PageUp => 75,
        Key.PageDown => 78,

        Key.CapsLock => 57,
        Key.NumLock => 83, // SDL_SCANCODE_NUMLOCKCLEAR
        Key.ScrollLock => 71,
        Key.PrintScreen => 70,
        Key.Pause => 72,

        Key.LeftMeta => 227, // SDL_SCANCODE_LGUI
        Key.RightMeta => 231, // SDL_SCANCODE_RGUI
        Key.Menu => 101, // SDL_SCANCODE_APPLICATION

        Key.Numpad0 => 98,
        Key.Numpad1 => 89,
        Key.Numpad2 => 90,
        Key.Numpad3 => 91,
        Key.Numpad4 => 92,
        Key.Numpad5 => 93,
        Key.Numpad6 => 94,
        Key.Numpad7 => 95,
        Key.Numpad8 => 96,
        Key.Numpad9 => 97,
        Key.NumpadDivide => 84,
        Key.NumpadMultiply => 85,
        Key.NumpadSubtract => 86, // SDL_SCANCODE_KP_MINUS
        Key.NumpadAdd => 87, // SDL_SCANCODE_KP_PLUS
        Key.NumpadDecimal => 99, // SDL_SCANCODE_KP_PERIOD
    };
#pragma warning restore CS8524
}
