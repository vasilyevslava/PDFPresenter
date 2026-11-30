using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using PdfPresenter.Pdf;

namespace PdfPresenter.Ui;

internal sealed class PresenterWindow : Window
{
    private readonly ShowSession session;
    private readonly Image current = UiElements.Preview();
    private readonly Image next = UiElements.Preview();
    private readonly TextBlock nextLabel = UiElements.Text("Следующий", Brushes.White, 16);
    private readonly TextBlock timer = UiElements.Text("00:00", Brushes.White, 23);
    private readonly TextBlock count = UiElements.Text(foreground: Brushes.White, size: 19);
    private readonly TextBlock feedback = UiElements.Text(foreground: UiElements.DarkMuted, size: 13);
    private readonly ComboBox displays = new() { MinWidth = 150, MaxWidth = 205, PlaceholderText = "Нет экрана" };
    private readonly Button resume;
    private readonly Button previous;
    private readonly Button forward;
    private readonly StackPanel recovery;
    private readonly Grid heading;
    private readonly Grid pages;
    private readonly Border nextPane;
    private readonly Button expand;
    private string digits = "";
    private bool compact;
    private Size fullSize;

    public PresenterWindow(ShowSession session)
    {
        this.session = session;
        Title = "Докладчик";
        Width = 1020;
        Height = 620;
        MinWidth = 700;
        MinHeight = 420;
        Background = UiElements.Dark;
        RequestedThemeVariant = ThemeVariant.Dark;
        WindowStartupLocation = WindowStartupLocation.Manual;

        timer.FontWeight = FontWeight.SemiBold;
        var compactButton = UiElements.Button("Компактно", () => ToggleCompact(true));
        var stop = UiElements.AccentButton("Завершить", session.End, "Завершить показ");
        var presenterLabel = UiElements.Text("Докладчик", Brushes.White, 18);
        presenterLabel.FontWeight = FontWeight.Bold;
        heading = UiElements.Grid("Auto", "*,Auto,Auto");
        heading.Margin = new Thickness(0, 0, 0, 18);
        heading.Put(presenterLabel);
        timer.Margin = new Thickness(0, 0, 28, 0);
        heading.Put(timer, column: 1);
        heading.Put(UiElements.Row(8, compactButton, stop), column: 2);

        pages = UiElements.Grid("*", "2*,1*");
        var currentCard = UiElements.Surface(current, UiElements.DarkRaised, UiElements.DarkLine, new Thickness(1));
        currentCard.CornerRadius = new CornerRadius(7);
        pages.Put(currentCard);
        var nextContent = UiElements.Grid("Auto,*");
        nextLabel.FontWeight = FontWeight.SemiBold;
        nextLabel.Margin = new Thickness(0, 0, 0, 12);
        next.HorizontalAlignment = HorizontalAlignment.Left;
        next.VerticalAlignment = VerticalAlignment.Top;
        next.MaxHeight = 245;
        nextContent.Put(nextLabel);
        nextContent.Put(next, 1);
        nextPane = UiElements.Surface(nextContent, UiElements.Dark, UiElements.DarkLine, new Thickness(0));
        nextPane.Padding = new Thickness(20, 0, 0, 0);
        nextPane.Margin = new Thickness(8, 0, 0, 0);
        pages.Put(nextPane, column: 1);

        previous = UiElements.Button("←", () => Navigate(-1), "Предыдущий слайд");
        forward = UiElements.Button("→", () => Navigate(1), "Следующий слайд");
        expand = UiElements.Button("⤢", () => ToggleCompact(false), "Развернуть окно докладчика");
        previous.MinWidth = forward.MinWidth = expand.MinWidth = 48;
        previous.MinHeight = forward.MinHeight = expand.MinHeight = 42;
        previous.FontSize = forward.FontSize = 22;
        expand.IsVisible = false;
        count.FontWeight = FontWeight.SemiBold;
        count.HorizontalAlignment = HorizontalAlignment.Center;
        count.MinWidth = 90;
        var navigation = UiElements.Row(16, previous, count, forward, expand);
        navigation.HorizontalAlignment = HorizontalAlignment.Center;
        navigation.Margin = new Thickness(0, 16, 0, 0);
        feedback.IsVisible = false;
        feedback.TextWrapping = TextWrapping.Wrap;
        feedback.Margin = new Thickness(0, 8, 0, 0);
        feedback.HorizontalAlignment = HorizontalAlignment.Center;
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);

        resume = UiElements.Button("Возобновить", () =>
        {
            if (displays.SelectedItem is DisplayChoice choice)
                _ = session.ResumeAsync(choice.Screen);
        });
        AutomationProperties.SetName(displays, "Экран зрителей для возобновления");
        displays.SelectionChanged += (_, _) => resume.IsEnabled = displays.SelectedItem is DisplayChoice;
        var recoveryControls = UiElements.Row(8, displays, resume);
        recovery = new StackPanel
        {
            Spacing = 6,
            IsVisible = false,
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { UiElements.Text("Выберите экран зрителей", UiElements.DarkMuted, 13), recoveryControls }
        };

        var root = UiElements.Grid("Auto,*,Auto,Auto,Auto");
        root.Margin = new Thickness(22, 18);
        root.Put(heading);
        root.Put(pages, 1);
        root.Put(navigation, 2);
        root.Put(feedback, 3);
        root.Put(recovery, 4);
        Content = root;
        AddHandler(KeyDownEvent, HandleKeys, RoutingStrategies.Tunnel);
        Deactivated += (_, _) =>
        {
            if (digits.Length > 0)
                ClearDigits();
        };
        Closed += (_, _) =>
        {
            current.SetFrame(null);
            next.SetFrame(null);
            session.End();
        };
    }

    public void SetCurrent(int page, int total, PageFrame frame)
    {
        current.SetFrame(frame);
        next.SetFrame(null);
        nextLabel.Text = page + 1 < total ? "Следующий" : "Последний слайд";
        count.Text = $"{page + 1} из {total}";
        UpdateNavigation();
    }

    public void SetNext(PageFrame frame) => next.SetFrame(frame);

    public void SetTime(TimeSpan elapsed) =>
        timer.Text = elapsed.TotalHours >= 1 ? elapsed.ToString(@"h\:mm\:ss") : elapsed.ToString(@"mm\:ss");

    public void SetRecovery(bool paused)
    {
        recovery.IsVisible = paused;
        if (paused)
            DisplayChoice.Refresh(displays, this);
        UpdateNavigation();
    }

    public void SetFeedback(string? message)
    {
        feedback.Text = message;
        feedback.IsVisible = !string.IsNullOrEmpty(message);
        if (session.Owner.IsActive)
            session.Owner.SetStatus(message ?? "");
    }

    public void HandleKeys(object? sender, KeyEventArgs args)
    {
        if (args.KeyModifiers != KeyModifiers.None || displays.IsDropDownOpen)
            return;
        if (args.Key == Key.Escape)
        {
            args.Handled = true;
            session.End();
            return;
        }
        if (session.IsPaused)
            return;

        int digit = args.Key switch
        {
            >= Key.D0 and <= Key.D9 => args.Key - Key.D0,
            >= Key.NumPad0 and <= Key.NumPad9 => args.Key - Key.NumPad0,
            _ => -1
        };
        if (digit >= 0)
        {
            args.Handled = true;
            if (digits.Length < 10)
                digits += (char)('0' + digit);
            SetFeedback($"Перейти к слайду {digits} · Enter");
            return;
        }
        switch (args.Key)
        {
            case Key.Back when digits.Length > 0:
                digits = digits[..^1];
                SetFeedback(digits.Length == 0 ? null : $"Перейти к слайду {digits} · Enter");
                break;
            case Key.Enter when digits.Length > 0:
                if (int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int page) &&
                    page >= 1 && page <= session.PageCount)
                {
                    ClearDigits();
                    _ = session.GoToAsync(page - 1);
                }
                else
                {
                    digits = "";
                    SetFeedback($"Введите номер слайда от 1 до {session.PageCount}.");
                }
                break;
            case Key.Left:
            case Key.Up:
            case Key.PageUp:
                Navigate(-1);
                break;
            case Key.Right:
            case Key.Down:
            case Key.PageDown:
                Navigate(1);
                break;
            default:
                return;
        }
        args.Handled = true;
    }

    private void Navigate(int offset)
    {
        ClearDigits();
        _ = session.GoToAsync(session.RequestedPage + offset);
    }

    private void ClearDigits()
    {
        digits = "";
        SetFeedback(null);
    }

    private void UpdateNavigation()
    {
        previous.IsEnabled = !session.IsPaused && session.CurrentPage > 0;
        forward.IsEnabled = !session.IsPaused && session.CurrentPage + 1 < session.PageCount;
    }

    private void ToggleCompact(bool value)
    {
        if (WindowState == WindowState.Maximized || WindowState == WindowState.FullScreen)
            WindowState = WindowState.Normal;
        if (value)
            fullSize = new Size(Width, Height);
        compact = value;
        heading.IsVisible = !compact;
        nextPane.IsVisible = !compact;
        expand.IsVisible = compact;
        pages.ColumnDefinitions[1].Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        MinWidth = compact ? 340 : 700;
        MinHeight = compact ? 240 : 420;
        Width = compact ? 440 : fullSize.Width;
        Height = compact ? 310 : fullSize.Height;
    }
}
