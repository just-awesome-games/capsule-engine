using System.Runtime.InteropServices;

namespace Capsule.Runtime.Platform;

// A modal error box the operating system draws without SDL, for when SDL is what failed to load. A no-op
// on Linux, which has no such call, where the runtime prints the exception to stderr.
internal static unsafe class SystemErrorBox
{
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    // MB_ICONERROR and MB_SETFOREGROUND.
    private const uint ErrorIcon = 0x00000010;
    private const uint SetForeground = 0x00010000;

    // kCFUserNotificationStopAlertLevel.
    private const nuint StopAlertLevel = 0;

    // Blocks until the player dismisses the box.
    internal static void Show(string title, string message)
    {
        if (OperatingSystem.IsWindows())
        {
            _ = MessageBoxW(nint.Zero, message, title, ErrorIcon | SetForeground);
        }
        else if (OperatingSystem.IsMacOS())
        {
            // The strings are left to the process, which is ending. No timeout, and the system's own OK button.
            nuint response;
            _ = CFUserNotificationDisplayAlert(
                0, StopAlertLevel, 0, 0, 0, CoreFoundationString(title), CoreFoundationString(message), 0, 0, 0, &response);
        }
    }

    private static nint CoreFoundationString(string text) => CFStringCreateWithCharacters(nint.Zero, text, text.Length);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint type);

    [DllImport(CoreFoundation, ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint CFStringCreateWithCharacters(nint allocator, string characters, nint length);

    [DllImport(CoreFoundation, ExactSpelling = true)]
    private static extern int CFUserNotificationDisplayAlert(
        double timeout,
        nuint flags,
        nint iconUrl,
        nint soundUrl,
        nint localizationUrl,
        nint header,
        nint message,
        nint defaultButton,
        nint alternateButton,
        nint otherButton,
        nuint* response);
}
