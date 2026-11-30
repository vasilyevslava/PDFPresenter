using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PdfPresenter.Pdf;

namespace PdfPresenter.Ui;

internal static class UiElements
{
    public static readonly IBrush Paper = Brush.Parse("#FAF9F7");
    public static readonly IBrush Canvas = Brush.Parse("#F0EFED");
    public static readonly IBrush Line = Brush.Parse("#DBDAD7");
    public static readonly IBrush Ink = Brush.Parse("#25292C");
    public static readonly IBrush Muted = Brush.Parse("#596166");
    public static readonly IBrush Accent = Brush.Parse("#009D8D");
    public static readonly IBrush AccentPale = Brush.Parse("#DDF2EE");
    public static readonly IBrush Dark = Brush.Parse("#272A2C");
    public static readonly IBrush DarkRaised = Brush.Parse("#35393B");
    public static readonly IBrush DarkLine = Brush.Parse("#515659");
    public static readonly IBrush DarkMuted = Brush.Parse("#C9CFD0");

    public static Button Button(string label, Action action, string? accessibleName = null)
    {
        var button = new Button
        {
            Content = label,
            MinHeight = 34,
            Padding = new Thickness(12, 5),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        button.Click += (_, _) => action();
        if (accessibleName is not null)
        {
            AutomationProperties.SetName(button, accessibleName);
            ToolTip.SetTip(button, accessibleName);
        }
        return button;
    }

    public static Button AccentButton(string label, Action action, string? accessibleName = null)
    {
        var button = Button(label, action, accessibleName);
        button.Background = Accent;
        button.Foreground = Brushes.White;
        button.BorderBrush = Accent;
        button.FontWeight = FontWeight.SemiBold;
        return button;
    }

    public static TextBlock Text(string text = "", IBrush? foreground = null, double size = 14) =>
        new() { Text = text, Foreground = foreground ?? Ink, FontSize = size, VerticalAlignment = VerticalAlignment.Center };

    public static StackPanel Row(double spacing, params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        foreach (var child in children)
            row.Children.Add(child);
        return row;
    }

    public static Grid Grid(string rows, string columns = "*") =>
        new() { RowDefinitions = new RowDefinitions(rows), ColumnDefinitions = new ColumnDefinitions(columns) };

    public static void Put(this Panel panel, Control control, int row = 0, int column = 0)
    {
        Avalonia.Controls.Grid.SetRow(control, row);
        Avalonia.Controls.Grid.SetColumn(control, column);
        panel.Children.Add(control);
    }

    public static Border Surface(Control child, IBrush background, IBrush border, Thickness sides) =>
        new() { Child = child, Background = background, BorderBrush = border, BorderThickness = sides };

    public static Image Preview() => new() { Stretch = Stretch.Uniform, IsHitTestVisible = false };

    public static unsafe void SetFrame(this Image image, PageFrame? frame)
    {
        var old = image.Source as Bitmap;
        Bitmap? bitmap = null;
        if (frame is not null)
        {
            fixed (byte* buffer = frame.Pixels)
                bitmap = new Bitmap(PixelFormats.Bgra8888, AlphaFormat.Opaque, (IntPtr)buffer,
                    new PixelSize(frame.Width, frame.Height), new Vector(96, 96), frame.Width * 4);
        }
        image.Source = bitmap;
        old?.Dispose();
    }

    public static void BringForward(this Window window)
    {
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
    }

    public static void Cancel(ref CancellationTokenSource? cancellation)
    {
        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = null;
    }
}
