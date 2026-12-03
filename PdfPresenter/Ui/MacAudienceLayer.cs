using System.Runtime.InteropServices;

namespace PdfPresenter.Ui;

internal sealed class MacAudienceLayer
{
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const int ScreenSaverWindowLevelKey = 13;
    private const nint PresentationSpaces = (1 << 0) | (1 << 8);
    private const uint VisibleWindows = (1 << 0) | (1 << 4);
    private readonly IntPtr window;
    private MacRect display;

    public MacAudienceLayer(IntPtr window)
    {
        this.window = window;
        SendValue(window, Selector("setCollectionBehavior:"), PresentationSpaces);
    }

    public void CoverDisplay()
    {
        var screen = Send(window, Selector("screen"));
        if (screen == IntPtr.Zero)
            throw new InvalidOperationException("Не удалось определить границы экрана зрителей.");

        // NSScreen.frame includes the menu bar and Dock and uses AppKit points.
        MacRect frame;
        if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
            GetRectX64(out frame, screen, Selector("frame"));
        else
            frame = GetRect(screen, Selector("frame"));

        var device = Send(screen, Selector("deviceDescription"));
        var displayId = (uint)Send(AtKey(device, "NSScreenNumber"), Selector("unsignedIntValue"));
        display = GetDisplayBounds(displayId);
        SetWindowFrame(window, Selector("setFrame:display:"), frame, 1);
    }

    public void SetRaised(bool raised, bool yielded)
    {
        SendValue(window, Selector("setLevel:"), raised ? CGWindowLevelForKey(ScreenSaverWindowLevelKey) : 0);
        if (raised)
            Send(window, Selector("orderFrontRegardless"));
        else if (yielded)
            SendObject(window, Selector("orderBack:"), IntPtr.Zero);
    }

    public nint FindPowerPointShow(out bool foreground)
    {
        var workspace = Send(GetClass("NSWorkspace"), Selector("sharedWorkspace"));
        var front = Send(workspace, Selector("frontmostApplication"));
        var frontPid = Send(front, Selector("processIdentifier"));
        foreground = false;

        var windows = CGWindowListCopyWindowInfo(VisibleWindows, 0);
        if (windows == IntPtr.Zero)
            return IntPtr.Zero;
        try
        {
            var count = Send(windows, Selector("count"));
            for (nint index = 0; index < count; index++)
            {
                var info = SendObject(windows, Selector("objectAtIndex:"), index);
                var pid = Send(AtKey(info, "kCGWindowOwnerPID"), Selector("intValue"));
                if (pid == Environment.ProcessId)
                    continue;

                var bounds = AtKey(info, "kCGWindowBounds");
                if (bounds == IntPtr.Zero || !CGRectMakeWithDictionaryRepresentation(bounds, out var rect) ||
                    !rect.Matches(display))
                    continue;

                // A regular editor window stops at the menu bar and Dock. The slide show
                // covers the full display, including when its AppKit level is normal.
                var application = SendObject(GetClass("NSRunningApplication"),
                    Selector("runningApplicationWithProcessIdentifier:"), pid);
                if (IsPowerPoint(application))
                {
                    foreground = pid == frontPid;
                    return Send(AtKey(info, "kCGWindowNumber"), Selector("unsignedIntValue"));
                }
            }
            return IntPtr.Zero;
        }
        finally
        {
            CFRelease(windows);
        }
    }

    private static bool IsPowerPoint(IntPtr application) =>
        SendBool(Send(application, Selector("bundleIdentifier")), Selector("isEqualToString:"),
            String("com.microsoft.Powerpoint"));

    private static IntPtr AtKey(IntPtr dictionary, string key) =>
        SendObject(dictionary, Selector("objectForKey:"), String(key));

    private static IntPtr String(string value) => CreateString(GetClass("NSString"), Selector("stringWithUTF8String:"), value);

    [StructLayout(LayoutKind.Sequential)]
    private struct MacRect
    {
        public double X, Y, Width, Height;

        public readonly bool Matches(MacRect other) =>
            Math.Abs(X - other.X) <= 1 && Math.Abs(Y - other.Y) <= 1 &&
            Math.Abs(Width - other.Width) <= 1 && Math.Abs(Height - other.Height) <= 1;
    }

    [DllImport(CoreGraphics)]
    private static extern int CGWindowLevelForKey(int key);

    [DllImport(CoreGraphics)]
    private static extern IntPtr CGWindowListCopyWindowInfo(uint options, uint relativeToWindow);

    [DllImport(CoreGraphics)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CGRectMakeWithDictionaryRepresentation(IntPtr dictionary, out MacRect rect);

    [DllImport(CoreGraphics, EntryPoint = "CGDisplayBounds")]
    private static extern MacRect GetDisplayBounds(uint displayId);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(IntPtr value);

    [DllImport(ObjC, EntryPoint = "sel_registerName")]
    private static extern IntPtr Selector(string name);

    [DllImport(ObjC, EntryPoint = "objc_getClass")]
    private static extern IntPtr GetClass(string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr target, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendObject(IntPtr target, IntPtr selector, nint argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendBool(IntPtr target, IntPtr selector, IntPtr argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr CreateString(IntPtr target, IntPtr selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern MacRect GetRect(IntPtr target, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend_stret")]
    private static extern void GetRectX64(out MacRect frame, IntPtr target, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SetWindowFrame(IntPtr target, IntPtr selector, MacRect frame, byte display);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendValue(IntPtr target, IntPtr selector, nint value);
}
