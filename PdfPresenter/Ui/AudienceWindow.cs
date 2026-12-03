using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using PdfPresenter.Pdf;

namespace PdfPresenter.Ui;

internal sealed class AudienceWindow : Window
{
    private const double MaxZoom = 4;
    private readonly Image image = new ViewportImage { IsHitTestVisible = false };
    private readonly Border viewport;
    private readonly DispatcherTimer layerTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private WindowsAudienceLayer? windowsLayer;
    private MacAudienceLayer? macLayer;
    private bool presentationRaised;
    private bool yielded;
    private nint previousPowerPointShow;
    private bool powerPointWasForeground;
    private int missingShowChecks;
    private double zoom = 1;
    private Vector offset;
    private IPointer? panPointer;
    private Point lastPanPosition;
    private bool positioned;

    public AudienceWindow(Screen screen)
    {
        Title = "PDFPresenter";
        Background = Brushes.Black;
        WindowDecorations = WindowDecorations.None;
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;

        // Start well inside the selected display. Its native size is set after the platform places the window.
        Width = 160;
        Height = 120;
        Position = screen.Bounds.Center;
        image.RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Absolute);
        viewport = new Border { Background = Brushes.Black, ClipToBounds = true, Child = image };
        viewport.PointerWheelChanged += ZoomAtPointer;
        viewport.PointerPressed += BeginPan;
        viewport.PointerMoved += MovePan;
        viewport.PointerReleased += (_, args) =>
        {
            if (args.Pointer == panPointer && !args.GetCurrentPoint(viewport).Properties.IsLeftButtonPressed)
            {
                EndPan();
                args.Handled = true;
            }
        };
        viewport.PointerCaptureLost += (_, args) =>
        {
            if (args.Pointer == panPointer)
                panPointer = null;
        };
        viewport.SizeChanged += (_, _) => UpdateZoom();
        Content = viewport;

        layerTimer.Tick += (_, _) => RefreshPresentationLayer();
        Closed += (_, _) =>
        {
            EndPan();
            layerTimer.Stop();
            image.SetFrame(null);
        };
    }

    public void SetFrame(PageFrame frame, bool resetZoom = true)
    {
        image.SetFrame(frame);
        if (resetZoom)
            ResetZoom();
        else
            UpdateZoom();
    }

    public void PresentFullScreen(Screen screen)
    {
        if (OperatingSystem.IsMacOS() &&
            TryGetPlatformHandle() is { HandleDescriptor: "NSWindow" } macWindow)
            macLayer = new MacAudienceLayer(macWindow.Handle);
        else if (OperatingSystem.IsWindows() &&
            TryGetPlatformHandle() is { HandleDescriptor: "HWND" } winWindow)
            windowsLayer = new WindowsAudienceLayer(winWindow.Handle);
        else if (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows())
            throw new InvalidOperationException("Не удалось получить окно показа на экране зрителей.");
        else
            WindowState = WindowState.FullScreen;

        presentationRaised = true;
        UpdateDisplay(screen);
        RememberPowerPointShow();
        layerTimer.Start();
    }

    public void UpdateDisplay(Screen screen)
    {
        // Put the window inside the new geometry before asking AppKit for its NSScreen.
        if (macLayer is not null)
        {
            if (positioned && Screens.ScreenFromWindow(this)?.Equals(screen) != true)
                Position = screen.Bounds.Center;
            macLayer.SetRaised(presentationRaised && !yielded, yielded);
            macLayer.CoverDisplay();
        }
        else if (windowsLayer is not null)
        {
            windowsLayer.CoverDisplay(screen.Bounds);
            windowsLayer.SetRaised(presentationRaised && !yielded, yielded);
        }
        else
        {
            Topmost = presentationRaised;
        }
        positioned = true;
    }

    public void SetPresentationLayer(bool raised)
    {
        presentationRaised = raised;
        if (raised)
        {
            yielded = false;
            RememberPowerPointShow();
        }
        ApplyLayer();
    }

    private void RefreshPresentationLayer()
    {
        try
        {
            var show = FindPowerPointShow(out var foreground);
            if (show != IntPtr.Zero)
            {
                missingShowChecks = 0;
                // A new slide-show window can open behind us before PowerPoint receives focus.
                if (!yielded && (show != previousPowerPointShow || (foreground && !powerPointWasForeground)))
                {
                    yielded = true;
                    ApplyLayer();
                }
            }
            else if (yielded && ++missingShowChecks >= 2)
            {
                yielded = false;
                ApplyLayer();
            }
            previousPowerPointShow = show;
            powerPointWasForeground = foreground;

            // Keep the taskbar covered when its own topmost window is raised.
            if (presentationRaised && !yielded)
                windowsLayer?.KeepRaised();
        }
        catch (Exception error)
        {
            Trace.TraceWarning(error.ToString());
        }
    }

    private nint FindPowerPointShow(out bool foreground)
    {
        if (macLayer is not null)
            return macLayer.FindPowerPointShow(out foreground);
        if (windowsLayer is not null)
            return windowsLayer.FindPowerPointShow(out foreground);
        foreground = false;
        return IntPtr.Zero;
    }

    private void RememberPowerPointShow()
    {
        previousPowerPointShow = FindPowerPointShow(out powerPointWasForeground);
        missingShowChecks = 0;
    }

    private void ApplyLayer()
    {
        var raised = presentationRaised && !yielded;
        if (!raised)
            EndPan();
        if (macLayer is not null)
        {
            macLayer.SetRaised(raised, yielded);
            if (raised)
                macLayer.CoverDisplay();
        }
        else if (windowsLayer is not null)
            windowsLayer.SetRaised(raised, yielded);
        else
            Topmost = raised;
    }

    private void ZoomAtPointer(object? sender, PointerWheelEventArgs args)
    {
        if (image.Source is null || args.Delta.Y == 0)
            return;

        var newZoom = Math.Clamp(zoom * Math.Pow(1.25, args.Delta.Y), 1, MaxZoom);
        var pointer = (Vector)args.GetPosition(viewport);
        offset = pointer - (pointer - offset) * (newZoom / zoom);
        zoom = newZoom;
        if (zoom == 1)
            EndPan();
        UpdateZoom();
        args.Handled = true;
    }

    private void BeginPan(object? sender, PointerPressedEventArgs args)
    {
        var point = args.GetCurrentPoint(viewport);
        if (point.Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonPressed)
        {
            ResetZoom();
            args.Handled = true;
        }
        else if (zoom > 1 && panPointer is null &&
            point.Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
        {
            lastPanPosition = point.Position;
            panPointer = args.Pointer;
            panPointer.Capture(viewport);
            args.Handled = true;
        }
    }

    private void MovePan(object? sender, PointerEventArgs args)
    {
        if (args.Pointer != panPointer)
            return;

        var point = args.GetCurrentPoint(viewport);
        if (!point.Properties.IsLeftButtonPressed)
        {
            EndPan();
            return;
        }

        offset += point.Position - lastPanPosition;
        lastPanPosition = point.Position;
        UpdateZoom();
        args.Handled = true;
    }

    private void EndPan()
    {
        var pointer = panPointer;
        panPointer = null;
        if (pointer?.Captured == viewport)
            pointer.Capture(null);
    }

    private void ResetZoom()
    {
        EndPan();
        zoom = 1;
        offset = default;
        UpdateZoom();
    }

    private void UpdateZoom()
    {
        if (image.Source is not { Size: { Width: > 0, Height: > 0 } source } || viewport.Bounds.Size is not
            { Width: > 0, Height: > 0 } area)
            return;

        var fit = Math.Min(area.Width / source.Width, area.Height / source.Height);
        offset = new Vector(
            ConstrainOffset(offset.X, area.Width, source.Width * fit, zoom),
            ConstrainOffset(offset.Y, area.Height, source.Height * fit, zoom));
        image.RenderTransform = zoom == 1 ? null :
            new MatrixTransform(new Matrix(zoom, 0, 0, zoom, offset.X, offset.Y));
    }

    private static double ConstrainOffset(double offset, double viewportSize, double pageSize, double zoom)
    {
        var leading = (viewportSize - pageSize) / 2 * zoom;
        var scaledPage = pageSize * zoom;
        if (scaledPage <= viewportSize)
            return (viewportSize - scaledPage) / 2 - leading;
        return Math.Clamp(offset, viewportSize - scaledPage - leading, -leading);
    }

    private sealed class ViewportImage : Image
    {
        // Keep the transform origin fixed at the viewport corner across page shapes.
        protected override Size ArrangeOverride(Size finalSize) => finalSize;
    }
}
