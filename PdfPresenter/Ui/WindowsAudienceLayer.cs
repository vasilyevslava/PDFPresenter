using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Threading;

namespace PdfPresenter.Ui;

internal sealed class WindowsAudienceLayer : IDisposable
{
    private static readonly IntPtr HwndTopmost = new(-1);
    private static readonly IntPtr HwndNotTopmost = new(-2);
    private const uint NoSize = 0x0001;
    private const uint NoMove = 0x0002;
    private const uint NoActivate = 0x0010;
    private const uint NoOwnerZOrder = 0x0200;
    private readonly IntPtr audience;
    private readonly PixelRect display;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    public WindowsAudienceLayer(IntPtr audience, PixelRect display)
    {
        this.audience = audience;
        this.display = display;
        timer.Tick += (_, _) =>
            SetWindowPos(audience, HwndTopmost, 0, 0, 0, 0, NoSize | NoMove | NoActivate | NoOwnerZOrder);
    }

    public void SetRaised(bool raised)
    {
        timer.Stop();
        if (!SetWindowPos(audience, raised ? HwndTopmost : HwndNotTopmost,
                display.X, display.Y, display.Width, display.Height, NoActivate | NoOwnerZOrder))
            throw new InvalidOperationException("Не удалось изменить порядок окна показа на экране зрителей.");

        // The taskbar and other topmost windows can raise themselves while a show is running.
        if (raised)
            timer.Start();
    }

    public void Dispose() => timer.Stop();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
