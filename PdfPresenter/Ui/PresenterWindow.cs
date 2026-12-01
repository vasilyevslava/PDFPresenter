using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using PdfPresenter.Pdf;

namespace PdfPresenter.Ui;

internal sealed class PresenterWindow : Window
{
    private readonly ShowSession session;
    private readonly Image current = UiElements.Preview();
    private readonly Image next = UiElements.Preview();
    private readonly TextBlock currentNumber = UiElements.Text(foreground: UiElements.DarkMuted, size: 12);
    private readonly TextBlock nextNumber = UiElements.Text(foreground: UiElements.DarkMuted, size: 12);
    private readonly TextBlock endOfDeck = UiElements.Text("Последний слайд", UiElements.DarkMuted, 12);
    private readonly TextBlock timer = UiElements.Text("00:00", UiElements.DarkInk, 28);
    private readonly TextBlock showStatus = UiElements.Text(foreground: UiElements.DarkInk, size: 13);
    private readonly Border statusDot = new() { Width = 7, Height = 7, CornerRadius = new CornerRadius(4) };
    private readonly TextBlock feedback = UiElements.Text(foreground: UiElements.DarkMuted, size: 13);
    private readonly ComboBox displays = new() { MinWidth = 150, MaxWidth = 205, PlaceholderText = "Нет экрана" };
    private readonly Button resume;
    private readonly Button previous;
    private readonly Button forward;
    private readonly Border recovery;
    private readonly Border heading;
    private readonly Grid pages;
    private readonly Grid nextPane;
    private readonly Grid currentCaption;
    private readonly StackPanel navigation;
    private readonly Button compactButton;
    private readonly Button expand;
    private readonly Button compactEnd;
    private readonly Button count;
    private readonly Flyout jumpFlyout;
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
        UiElements.ApplyFocusTheme(this, dark: true);
        WindowStartupLocation = WindowStartupLocation.Manual;

        showStatus.FontWeight = FontWeight.SemiBold;
        showStatus.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetLiveSetting(showStatus, AutomationLiveSetting.Polite);
        statusDot.VerticalAlignment = VerticalAlignment.Center;
        statusDot.Background = UiElements.DarkAccent;
        var status = UiElements.Grid("Auto", "Auto,*");
        statusDot.Margin = new Thickness(0, 0, 8, 0);
        status.Put(statusDot);
        status.Put(showStatus, column: 1);
        timer.FontWeight = FontWeight.SemiBold;
        compactButton = UiElements.Button("Компактно", () => ToggleCompact(true));
        var stop = UiElements.EndButton("■  Завершить", session.End);
        var headingRow = UiElements.Grid("Auto", "*,Auto,*");
        headingRow.Margin = new Thickness(16, 11);
        headingRow.Put(status);
        headingRow.Put(UiElements.Row(8, timer, UiElements.Text("Время показа", UiElements.DarkMuted, 11)), column: 1);
        var headingActions = UiElements.Row(8, compactButton, stop);
        headingActions.HorizontalAlignment = HorizontalAlignment.Right;
        headingRow.Put(headingActions, column: 2);
        heading = UiElements.Surface(headingRow, UiElements.Dark, UiElements.DarkLine, new Thickness(0, 0, 0, 1));

        pages = UiElements.Grid("*", "2*,18,1*");
        pages.Margin = new Thickness(18, 16, 18, 14);
        var currentPane = UiElements.Grid("Auto,*,Auto,Auto");
        currentCaption = Caption("Текущий", currentNumber);
        currentPane.Put(currentCaption);
        current.Margin = next.Margin = new Thickness(5);
        var currentCard = UiElements.Surface(current, UiElements.DarkCanvas, UiElements.DarkLine, new Thickness(1));
        currentCard.CornerRadius = new CornerRadius(7);
        currentCard.ClipToBounds = true;
        currentPane.Put(currentCard, 1);
        pages.Put(currentPane);
        nextPane = UiElements.Grid("Auto,*");
        nextPane.Put(Caption("Следующий", nextNumber));
        endOfDeck.IsVisible = false;
        endOfDeck.HorizontalAlignment = HorizontalAlignment.Center;
        var nextImages = new Grid { Children = { next, endOfDeck } };
        var nextCard = UiElements.Surface(nextImages, UiElements.DarkCanvas, UiElements.DarkLine, new Thickness(1));
        nextCard.CornerRadius = new CornerRadius(7);
        nextCard.ClipToBounds = true;
        nextCard.VerticalAlignment = VerticalAlignment.Top;
        nextCard.Height = 171;
        nextPane.SizeChanged += (_, _) => nextCard.Height = Math.Min(245, nextPane.Bounds.Width * 9 / 16);
        nextPane.Put(nextCard, 1);
        pages.Put(nextPane, column: 2);

        previous = UiElements.Button("←", () => Navigate(-1), "Предыдущий слайд");
        forward = UiElements.Button("→", () => Navigate(1), "Следующий слайд");
        expand = UiElements.Button("Развернуть", () => ToggleCompact(false), "Развернуть окно докладчика");
        compactEnd = UiElements.EndButton("■", session.End);
        expand.IsVisible = compactEnd.IsVisible = false;
        previous.MinWidth = forward.MinWidth = 44;
        previous.FontSize = forward.FontSize = 19;
        jumpFlyout = CreateJumpFlyout();
        count = UiElements.Button("", () => jumpFlyout.ShowAt(count!), "Перейти к слайду");
        foreach (var button in new[] { previous, forward, count, expand, compactEnd })
            button.MinHeight = 40;
        navigation = UiElements.Row(8, previous, count, forward, expand, compactEnd);
        navigation.HorizontalAlignment = HorizontalAlignment.Left;
        navigation.Margin = new Thickness(0, 12, 0, 0);
        currentPane.Put(navigation, 2);
        feedback.IsVisible = false;
        feedback.TextWrapping = TextWrapping.Wrap;
        feedback.Margin = new Thickness(0, 6, 0, 0);
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        currentPane.Put(feedback, 3);

        resume = UiElements.AccentButton("Возобновить", () =>
        {
            if (displays.SelectedItem is DisplayChoice choice)
                _ = session.ResumeAsync(choice.Screen);
        });
        AutomationProperties.SetName(displays, "Экран зрителей для возобновления");
        displays.SelectionChanged += (_, _) => resume.IsEnabled = displays.SelectedItem is DisplayChoice;
        var recoveryControls = UiElements.Row(8, displays, resume);
        recoveryControls.Margin = new Thickness(12, 6);
        recoveryControls.HorizontalAlignment = HorizontalAlignment.Center;
        recovery = UiElements.Surface(recoveryControls, UiElements.DarkRaised, UiElements.DarkLine, new Thickness(0, 1, 0, 0));
        recovery.IsVisible = false;

        var root = UiElements.Grid("Auto,*,Auto");
        root.Background = UiElements.Dark;
        root.Put(heading);
        root.Put(pages, 1);
        root.Put(recovery, 2);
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

    private static Grid Caption(string label, TextBlock number)
    {
        var caption = UiElements.Grid("Auto", "*,Auto");
        caption.Margin = new Thickness(2, 0, 2, 8);
        var title = UiElements.Text(label, UiElements.DarkInk, 12);
        title.FontWeight = FontWeight.SemiBold;
        caption.Put(title);
        caption.Put(number, column: 1);
        return caption;
    }

    private Flyout CreateJumpFlyout()
    {
        var label = UiElements.Text($"Номер слайда · от 1 до {session.PageCount}", UiElements.DarkInk, 13);
        var input = new TextBox { MinWidth = 195, MaxLength = 10 };
        AutomationProperties.SetName(input, "Номер слайда");
        var error = UiElements.Text(foreground: UiElements.DarkWarning, size: 12);
        error.IsVisible = false;
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
        var flyout = new Flyout();
        var submit = UiElements.AccentButton("Перейти", Submit);
        flyout.Content = new StackPanel { Spacing = 8, Children = { label, input, error, submit } };
        flyout.Opened += (_, _) =>
        {
            ClearDigits();
            input.Text = (session.CurrentPage + 1).ToString(CultureInfo.InvariantCulture);
            error.IsVisible = false;
            Dispatcher.UIThread.Post(() =>
            {
                if (!flyout.IsOpen)
                    return;
                input.Focus();
                input.SelectAll();
            });
        };
        input.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                args.Handled = true;
                Submit();
            }
            else if (args.Key == Key.Escape)
            {
                args.Handled = true;
                flyout.Hide();
                count.Focus();
            }
        };
        return flyout;

        void Submit()
        {
            if (!TryParsePage(input.Text?.Trim(), out var page))
            {
                error.Text = $"Введите номер от 1 до {session.PageCount}.";
                error.IsVisible = true;
                input.Focus();
                return;
            }
            flyout.Hide();
            count.Focus();
            _ = session.GoToAsync(page - 1);
        }
    }

    public void SetCurrent(int page, int total, PageFrame frame)
    {
        current.SetFrame(frame);
        next.SetFrame(null);
        bool last = page + 1 == total;
        currentNumber.Text = (page + 1).ToString();
        nextNumber.Text = last ? null : (page + 2).ToString();
        endOfDeck.IsVisible = last;
        count.Content = $"{page + 1} из {total}";
        AutomationProperties.SetName(count, $"{count.Content}. Перейти к слайду");
        UpdateNavigation();
    }

    public void SetNext(PageFrame frame) => next.SetFrame(frame);

    public void SetTime(TimeSpan elapsed) =>
        timer.Text = elapsed.TotalHours >= 1 ? elapsed.ToString(@"h\:mm\:ss") : elapsed.ToString(@"mm\:ss");

    public void SetRecovery(bool paused)
    {
        recovery.IsVisible = paused;
        statusDot.Background = paused ? UiElements.DarkWarning : UiElements.DarkAccent;
        showStatus.Text = paused ? "Показ приостановлен" : session.AudienceScreenLabel;
        if (paused)
        {
            jumpFlyout.Hide();
            DisplayChoice.Refresh(displays, this);
        }
        resume.IsEnabled = displays.SelectedItem is DisplayChoice;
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
        if (args.KeyModifiers != KeyModifiers.None || displays.IsDropDownOpen || jumpFlyout.IsOpen)
            return;
        if (args.Key == Key.Escape)
        {
            args.Handled = true;
            session.CancelOrEnd();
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
                if (TryParsePage(digits, out int page))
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
            case Key.Space:
                Navigate(1);
                break;
            case Key.Home:
            case Key.End:
                ClearDigits();
                _ = session.GoToAsync(args.Key == Key.Home ? 0 : session.PageCount - 1);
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

    private bool TryParsePage(string? value, out int page) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out page) &&
        page >= 1 && page <= session.PageCount;

    private void ClearDigits()
    {
        digits = "";
        SetFeedback(null);
    }

    private void UpdateNavigation()
    {
        previous.IsEnabled = !session.IsPaused && session.CurrentPage > 0;
        forward.IsEnabled = !session.IsPaused && session.CurrentPage + 1 < session.PageCount;
        count.IsEnabled = !session.IsPaused;
    }

    private void ToggleCompact(bool value)
    {
        if (WindowState == WindowState.Maximized || WindowState == WindowState.FullScreen)
            WindowState = WindowState.Normal;
        if (value)
            fullSize = new Size(Width, Height);
        compact = value;
        heading.IsVisible = currentCaption.IsVisible = !compact;
        nextPane.IsVisible = !compact;
        expand.IsVisible = compactEnd.IsVisible = compact;
        pages.ColumnDefinitions[1].Width = new GridLength(compact ? 0 : 18);
        pages.ColumnDefinitions[2].Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        pages.Margin = compact ? new Thickness(8) : new Thickness(18, 16, 18, 14);
        navigation.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        navigation.Margin = new Thickness(0, compact ? 8 : 12, 0, 0);
        MinWidth = compact ? 340 : 700;
        MinHeight = compact ? 240 : 420;
        Width = compact ? 440 : fullSize.Width;
        Height = compact ? 310 : fullSize.Height;
        (compact ? expand : compactButton).Focus();
    }
}
