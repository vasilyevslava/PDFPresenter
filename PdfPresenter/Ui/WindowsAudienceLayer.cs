using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Threading;

namespace PdfPresenter.Ui;

internal sealed class WindowsAudienceLayer : IDisposable
{
    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint NoSize = 0x0001;
    private const uint NoMove = 0x0002;
    private const uint NoActivate = 0x0010;
    private const uint WindowOrderOnly = NoSize | NoMove | NoActivate;
    private const int CloakedAttribute = 14;
    private readonly IntPtr audience;
    private readonly PixelRect display;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly EnumWindowsCallback checkWindow;
    private uint foregroundProcess;
    private IntPtr foregroundShow;

    public WindowsAudienceLayer(IntPtr audience, PixelRect display)
    {
        this.audience = audience;
        this.display = display;
        if (!SetWindowPos(audience, HwndTopmost, 0, 0, 0, 0, WindowOrderOnly))
            throw new InvalidOperationException("Не удалось поднять окно показа на экране зрителей.");

        checkWindow = FindFullScreenWindow;
        timer.Tick += YieldToForegroundShow;
        timer.Start();
    }

    private void YieldToForegroundShow(object? sender, EventArgs args)
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out foregroundProcess);
        if (foregroundProcess == 0 || foregroundProcess == (uint)Environment.ProcessId)
            return;

        // Presenter View can have focus on a different screen from the slideshow it owns.
        foregroundShow = IntPtr.Zero;
        EnumWindows(checkWindow, IntPtr.Zero);
        if (foregroundShow != IntPtr.Zero && SetWindowPos(audience, foregroundShow, 0, 0, 0, 0, WindowOrderOnly))
            timer.Stop();
    }

    private bool FindFullScreenWindow(IntPtr window, IntPtr context)
    {
        GetWindowThreadProcessId(window, out uint process);
        if (process != foregroundProcess || !IsWindowVisible(window) || !GetWindowRect(window, out var rect) ||
            Math.Abs(rect.Left - display.X) > 2 || Math.Abs(rect.Top - display.Y) > 2 ||
            Math.Abs(rect.Right - display.Right) > 2 || Math.Abs(rect.Bottom - display.Bottom) > 2 ||
            (DwmGetWindowAttribute(window, CloakedAttribute, out int cloaked, sizeof(int)) == 0 && cloaked != 0))
            return true;

        foregroundShow = window;
        return false;
    }

    public void Dispose() => timer.Stop();

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left, Top, Right, Bottom;
    }

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr context);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr context);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out WindowRect rect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
}
