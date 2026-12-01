using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using PdfPresenter.Pdf;

namespace PdfPresenter.Ui;

internal static class UiElements
{
    public const string LightAccent = "#185E4D";
    public const string PresenterAccent = "#A7E0BE";
    public static readonly IBrush Paper = Brush.Parse("#F8F9F7");
    public static readonly IBrush Canvas = Brush.Parse("#E8EDE9");
    public static readonly IBrush Line = Brush.Parse("#CFD8D0");
    public static readonly IBrush Ink = Brush.Parse("#192922");
    public static readonly IBrush Muted = Brush.Parse("#4A5E54");
    public static readonly IBrush Accent = Brush.Parse(LightAccent);
    public static readonly IBrush AccentPale = Brush.Parse("#E3EFE8");
    public static readonly IBrush Dark = Brush.Parse("#171E1C");
    public static readonly IBrush DarkRaised = Brush.Parse("#202926");
    public static readonly IBrush DarkCanvas = Brush.Parse("#121815");
    public static readonly IBrush DarkLine = Brush.Parse("#3A4B42");
    public static readonly IBrush DarkInk = Brush.Parse("#EEF6EE");
    public static readonly IBrush DarkMuted = Brush.Parse("#B6C8BD");
    public static readonly IBrush DarkAccent = Brush.Parse(PresenterAccent);
    public static readonly IBrush DarkWarning = Brush.Parse("#FFC2AC");
    private static readonly IBrush LightHover = Brush.Parse("#EEF3EF");
    private static readonly IBrush DarkHover = Brush.Parse("#293630");
    private static readonly FontFamily InterfaceFont = new(OperatingSystem.IsMacOS()
        ? ".AppleSystemUIFont"
        : "Segoe UI Variable Text");

    public static void ApplyFocusTheme(Window window, bool dark)
    {
        window.FontFamily = InterfaceFont;
        window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        window.Background = dark ? Dark : Paper;
        var resources = window.Resources;
        var surface = dark ? DarkRaised : Brushes.White;
        var line = dark ? DarkLine : Line;
        var ink = dark ? DarkInk : Ink;
        var muted = dark ? DarkMuted : Muted;
        var hover = dark ? DarkHover : LightHover;
        var pressed = dark ? Brush.Parse("#33463C") : AccentPale;
        var accent = dark ? DarkAccent : Accent;
        resources["ControlCornerRadius"] = new CornerRadius(7);
        foreach (var control in new[] { "Button", "ComboBox" })
        {
            resources[control + "Background"] = surface;
            resources[control + "BackgroundPointerOver"] = hover;
            resources[control + "BackgroundPressed"] = pressed;
            resources[control + "BackgroundDisabled"] = hover;
            resources[control + "BorderBrush"] = line;
            resources[control + "BorderBrushPointerOver"] = line;
            resources[control + "BorderBrushPressed"] = accent;
            resources[control + "BorderBrushDisabled"] = line;
            resources[control + "Foreground"] = ink;
            resources[control + "ForegroundDisabled"] = muted;
        }
        resources["ButtonForegroundPointerOver"] = ink;
        resources["ButtonForegroundPressed"] = ink;
        resources["ComboBoxPlaceHolderForeground"] = muted;
        resources["ComboBoxBackgroundBorderBrushFocused"] = accent;
        resources["ComboBoxDropDownBackground"] = surface;
        resources["ComboBoxDropDownBorderBrush"] = line;
        resources["AccentButtonBackground"] = accent;
        resources["AccentButtonBackgroundPointerOver"] = Brush.Parse(dark ? "#B7EACB" : "#135342");
        resources["AccentButtonBackgroundPressed"] = Brush.Parse(dark ? "#90D0AA" : "#104437");
        resources["AccentButtonBackgroundDisabled"] = hover;
        resources["AccentButtonForeground"] = dark ? DarkCanvas : Brushes.White;
        resources["AccentButtonForegroundPointerOver"] = resources["AccentButtonForeground"];
        resources["AccentButtonForegroundPressed"] = resources["AccentButtonForeground"];
        resources["AccentButtonForegroundDisabled"] = muted;
        resources["AccentButtonBorderBrush"] = accent;
        resources["AccentButtonBorderBrushPointerOver"] = resources["AccentButtonBackgroundPointerOver"];
        resources["AccentButtonBorderBrushPressed"] = resources["AccentButtonBackgroundPressed"];
        resources["AccentButtonBorderBrushDisabled"] = line;
    }

    public static void ApplyThumbnailTheme(ListBox thumbnails)
    {
        var resources = thumbnails.Resources;
        resources["ListBoxItemPadding"] = new Thickness(0);
        resources["SystemControlHighlightListLowBrush"] = LightHover;
        resources["SystemControlHighlightListMediumBrush"] = AccentPale;
        resources["SystemControlHighlightListAccentLowBrush"] = Brushes.Transparent;
        resources["SystemControlHighlightListAccentMediumBrush"] = Brushes.Transparent;
        resources["SystemControlHighlightListAccentHighBrush"] = Brushes.Transparent;
    }

    public static Button Button(string label, Action action, string? accessibleName = null)
    {
        var button = new Button
        {
            Content = label,
            MinHeight = 34,
            Padding = new Thickness(12, 5),
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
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
        button.Classes.Add("accent");
        return button;
    }

    public static Button EndButton(string label, Action action)
    {
        var button = Button(label, action, "Завершить показ");
        button.Resources["ButtonForeground"] = DarkWarning;
        button.Resources["ButtonForegroundPointerOver"] = DarkWarning;
        button.Resources["ButtonForegroundPressed"] = DarkWarning;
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
