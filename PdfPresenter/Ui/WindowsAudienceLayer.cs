using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;

namespace PdfPresenter.Ui;

internal sealed class WindowsAudienceLayer(IntPtr audience)
{
    private static readonly IntPtr HwndTopmost = new(-1);
    private static readonly IntPtr HwndNotTopmost = new(-2);
    private static readonly IntPtr HwndBottom = new(1);
    private const int DwmWindowCloaked = 14;
    private const uint NoSize = 0x0001;
    private const uint NoMove = 0x0002;
    private const uint NoZOrder = 0x0004;
    private const uint NoActivate = 0x0010;
    private const uint NoOwnerZOrder = 0x0200;
    private const uint LayerOnly = NoSize | NoMove | NoActivate | NoOwnerZOrder;
    private PixelRect display;

    public void CoverDisplay(PixelRect bounds)
    {
        display = bounds;
        if (!SetWindowPos(audience, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height,
                NoZOrder | NoActivate | NoOwnerZOrder))
            throw new InvalidOperationException("Не удалось установить размер окна показа на экране зрителей.");
    }

    public void SetRaised(bool raised, bool yielded)
    {
        var order = raised ? HwndTopmost : yielded ? HwndBottom : HwndNotTopmost;
        if (!SetWindowPos(audience, order, 0, 0, 0, 0, LayerOnly))
            throw new InvalidOperationException("Не удалось изменить порядок окна показа на экране зрителей.");
    }

    public void KeepRaised()
    {
        if (GetWindowRect(audience, out var rect) && rect.Bounds != display)
            CoverDisplay(display);
        SetWindowPos(audience, HwndTopmost, 0, 0, 0, 0, LayerOnly);
    }

    public unsafe nint FindPowerPointShow(out bool foreground)
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var foregroundProcess);
        var show = IntPtr.Zero;
        uint showProcess = 0;
        EnumWindows((window, _) =>
        {
            if (window == audience || !IsWindowVisible(window) || IsIconic(window) ||
                !GetWindowRect(window, out var rect) || !CoversDisplay(rect.Bounds))
                return true;

            GetWindowThreadProcessId(window, out var processId);
            if (processId == 0 || processId == Environment.ProcessId)
                return true;

            Span<char> name = stackalloc char[64];
            fixed (char* buffer = name)
            {
                var length = GetClassName(window, buffer, name.Length);
                if (!name[..length].Equals("screenClass", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            try
            {
                using var process = Process.GetProcessById((int)processId);
                if (process.ProcessName.Equals("POWERPNT", StringComparison.OrdinalIgnoreCase) &&
                    (DwmGetWindowAttribute(window, DwmWindowCloaked, out var cloaked, sizeof(int)) != 0 || cloaked == 0))
                {
                    show = window;
                    showProcess = processId;
                }
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or
                System.ComponentModel.Win32Exception) { }
            return show == IntPtr.Zero;
        }, IntPtr.Zero);
        foreground = showProcess != 0 && showProcess == foregroundProcess;
        return show;
    }

    private bool CoversDisplay(PixelRect rect)
    {
        const int edgeTolerance = 2;
        return Math.Abs(rect.X - display.X) <= edgeTolerance &&
            Math.Abs(rect.Y - display.Y) <= edgeTolerance &&
            Math.Abs(rect.Right - display.Right) <= edgeTolerance &&
            Math.Abs(rect.Bottom - display.Bottom) <= edgeTolerance;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly PixelRect Bounds => new(Left, Top, Right - Left, Bottom - Top);
    }

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

    [DllImport("user32.dll", EntryPoint = "GetClassNameW")]
    private static extern unsafe int GetClassName(IntPtr window, char* className, int length);
}
