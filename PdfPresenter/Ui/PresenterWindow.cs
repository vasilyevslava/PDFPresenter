using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
    private readonly ComboBox displays = new() { MaxWidth = 205, PlaceholderText = "Нет экрана" };
    private readonly Button resume;
    private readonly Button previous;
    private readonly Button forward;
    private readonly Border recovery;
    private readonly Grid headingRow;
    private readonly TextBlock timerLabel = UiElements.Text("Время показа", UiElements.DarkMuted, 11);
    private readonly Grid pages;
    private readonly Grid nextPane;
    private readonly Grid currentCaption;
    private readonly Grid navigation;
    private readonly ToggleButton loop;
    private readonly Button stop;
    private readonly Button count;
    private readonly TextBlock countText = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Flyout jumpFlyout;
    private string digits = "";
    private bool small;

    public PresenterWindow(ShowSession session)
    {
        this.session = session;
        Title = "Докладчик";
        Width = 1020;
        Height = 620;
        MinWidth = 240;
        MinHeight = 140;
        UiElements.ApplyMonochromeTheme(this, dark: true);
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
        var loopIcon = new PathIcon
        {
            Data = Geometry.Parse("M 15,1 L 15,5 L 11,5 L 13,3 A 6,6 0 1 0 14,10 L 16,11 A 8,8 0 1 1 14,2 Z"),
            Width = 16, Height = 16
        };
        loop = new ToggleButton
        {
            Content = loopIcon, MinWidth = 28, MinHeight = 28, Padding = new Thickness(5),
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(loop, "Цикл");
        var loopSelected = Brush.Parse("#B5E4DD");
        foreach (var state in new[] { "Checked", "CheckedPointerOver", "CheckedPressed" })
        {
            loop.Resources["ToggleButtonBackground" + state] = loopSelected;
            loop.Resources["ToggleButtonForeground" + state] = UiElements.DarkCanvas;
            loop.Resources["ToggleButtonBorderBrush" + state] = loopSelected;
        }
        ToolTip.SetTip(loop, "Цикл · после последнего слайда перейти к первому");
        loop.IsCheckedChanged += (_, _) => session.SetLoop(loop.IsChecked == true);
        stop = UiElements.EndButton("□  Завершить", session.End);
        headingRow = UiElements.Grid("Auto", "*,Auto,*");
        headingRow.Margin = new Thickness(16, 11);
        headingRow.Put(status);
        var clock = UiElements.Row(8, timer, timerLabel);
        clock.Margin = new Thickness(6, 0);
        headingRow.Put(clock, column: 1);
        var headingActions = UiElements.Row(6, loop, stop);
        headingActions.HorizontalAlignment = HorizontalAlignment.Right;
        headingRow.Put(headingActions, column: 2);
        var heading = UiElements.Surface(headingRow, UiElements.Dark, UiElements.DarkLine, new Thickness(0, 0, 0, 1));

        pages = UiElements.Grid("*", "2*,18,1*");
        pages.Margin = new Thickness(18, 16, 18, 14);
        var currentPane = UiElements.Grid("Auto,*,Auto");
        currentCaption = Caption("Текущий", currentNumber);
        currentPane.Put(currentCaption);
        current.Margin = next.Margin = new Thickness(5);
        var currentCard = UiElements.Surface(current, UiElements.DarkCanvas, UiElements.DarkLine, new Thickness(1));
        currentCard.CornerRadius = new CornerRadius(7);
        currentCard.ClipToBounds = true;
        currentPane.Put(currentCard, 1);
        pages.Put(currentPane);
        nextPane = UiElements.Grid("Auto,*");
        var nextCaption = Caption("Следующий", nextNumber);
        nextPane.Put(nextCaption);
        endOfDeck.IsVisible = false;
        endOfDeck.HorizontalAlignment = HorizontalAlignment.Center;
        var nextImages = new Grid { Children = { next, endOfDeck } };
        var nextCard = UiElements.Surface(nextImages, UiElements.DarkCanvas, UiElements.DarkLine, new Thickness(1));
        nextCard.CornerRadius = new CornerRadius(7);
        nextCard.ClipToBounds = true;
        nextCard.VerticalAlignment = VerticalAlignment.Top;
        nextCard.Height = 171;
        nextPane.SizeChanged += (_, _) => nextCard.Height =
            Math.Max(0, Math.Min(nextPane.Bounds.Height - nextCaption.DesiredSize.Height,
                Math.Min(245, nextPane.Bounds.Width * 9 / 16)));
        nextPane.Put(nextCard, 1);
        pages.Put(nextPane, column: 2);

        previous = UiElements.Button("←", () => Navigate(-1), "Предыдущий слайд");
        forward = UiElements.Button("→", () => Navigate(1), "Следующий слайд");
        previous.MinWidth = forward.MinWidth = 44;
        previous.FontSize = forward.FontSize = 19;
        jumpFlyout = CreateJumpFlyout();
        count = UiElements.Button("", () => jumpFlyout.ShowAt(count!), "Перейти к слайду");
        count.Content = countText;
        foreach (var button in new[] { previous, forward, count })
            button.MinHeight = 40;
        navigation = UiElements.Grid("Auto", "Auto,Auto,Auto,*");
        navigation.ColumnSpacing = 8;
        navigation.Put(previous);
        navigation.Put(count, column: 1);
        navigation.Put(forward, column: 2);
        navigation.Margin = new Thickness(0, 12, 0, 0);
        currentPane.Put(navigation, 2);
        feedback.IsVisible = false;
        feedback.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        navigation.Put(feedback, column: 3);

        resume = UiElements.AccentButton("Возобновить", () =>
        {
            if (displays.SelectedItem is DisplayChoice choice)
                _ = session.ResumeAsync(choice.Screen);
        });
        AutomationProperties.SetName(displays, "Экран зрителей для возобновления");
        displays.SelectionChanged += (_, _) => resume.IsEnabled = displays.SelectedItem is DisplayChoice;
        var recoveryControls = UiElements.Grid("Auto", "*,Auto");
        recoveryControls.ColumnSpacing = 6;
        recoveryControls.MaxWidth = 325;
        recoveryControls.Margin = new Thickness(6, 4);
        displays.HorizontalAlignment = HorizontalAlignment.Stretch;
        recoveryControls.Put(displays);
        recoveryControls.Put(resume, column: 1);
        recovery = UiElements.Surface(recoveryControls, UiElements.DarkRaised, UiElements.DarkLine, new Thickness(0, 1, 0, 0));
        recovery.IsVisible = false;

        var root = UiElements.Grid("Auto,*,Auto");
        root.Background = UiElements.Dark;
        root.Put(heading);
        root.Put(pages, 1);
        root.Put(recovery, 2);
        Content = root;
        root.SizeChanged += (_, _) => UpdateResponsiveLayout(root.Bounds.Size);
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
        currentNumber.Text = (page + 1).ToString();
        countText.Text = $"{page + 1} из {total}";
        AutomationProperties.SetName(count, $"{countText.Text}. Перейти к слайду");
        UpdateNavigation();
    }

    public void SetNext(PageFrame frame) => next.SetFrame(frame);

    public void RefreshNext()
    {
        next.SetFrame(null);
        UpdateNavigation();
    }

    public void SetTime(TimeSpan elapsed) =>
        timer.Text = elapsed.TotalHours >= 1 ? elapsed.ToString(@"h\:mm\:ss") : elapsed.ToString(@"mm\:ss");

    public void SetRecovery(bool paused)
    {
        recovery.IsVisible = paused;
        statusDot.Background = paused ? Brushes.Transparent : UiElements.DarkAccent;
        statusDot.BorderBrush = UiElements.DarkMuted;
        statusDot.BorderThickness = new Thickness(paused ? 1 : 0);
        showStatus.Text = paused ? "Показ приостановлен" : "Идёт показ";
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
        ToolTip.SetTip(feedback, message);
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
        if (args.Key == Key.F6 && session.SwitchShowWindow())
        {
            args.Handled = true;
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
            ShowDigits();
            return;
        }
        switch (args.Key)
        {
            case Key.Back when digits.Length > 0:
                digits = digits[..^1];
                ShowDigits();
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
                Navigate(1);
                break;
            case Key.Space when args.Source != loop:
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
        _ = session.MoveAsync(offset);
    }

    private void ShowDigits() =>
        SetFeedback(digits.Length == 0 ? null : small ? $"{digits} · Enter" : $"Перейти к слайду {digits} · Enter");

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
        var following = session.NextPage(session.CurrentPage);
        forward.IsEnabled = !session.IsPaused && following is not null;
        nextNumber.Text = following is { } page ? (page + 1).ToString() : null;
        endOfDeck.IsVisible = following is null;
        count.IsEnabled = !session.IsPaused;
    }

    private void UpdateResponsiveLayout(Size size)
    {
        bool showNext = size.Width >= 620 && size.Height >= 300;
        small = size.Width < 480 || size.Height < 235;
        timerLabel.IsVisible = !small;
        timer.FontSize = small ? 16 : Math.Clamp(size.Width / 35, 18, 28);
        showStatus.FontSize = small ? 11 : 13;
        stop.FontSize = small ? 12 : 13;
        previous.FontSize = forward.FontSize = small ? 16 : 19;
        count.FontSize = small ? 11 : 13;
        stop.Content = small ? "□" : "□  Завершить";
        stop.Padding = new Thickness(small ? 5 : 12, 3);
        stop.MinHeight = small ? 26 : 34;
        headingRow.Margin = small ? new Thickness(6, 3) : new Thickness(16, 11);
        headingRow.ColumnDefinitions[2].Width = small ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        currentCaption.IsVisible = size.Height >= 190;
        nextPane.IsVisible = showNext;
        pages.ColumnDefinitions[1].Width = new GridLength(showNext ? 18 : 0);
        pages.ColumnDefinitions[2].Width = new GridLength(showNext ? 1 : 0, GridUnitType.Star);
        pages.Margin = small ? new Thickness(6) : new Thickness(18, 16, 18, 14);
        current.Margin = new Thickness(small ? 2 : 5);
        navigation.Margin = new Thickness(0, small ? 4 : 12, 0, 0);
        navigation.ColumnSpacing = small ? 4 : 8;
        previous.MinWidth = forward.MinWidth = small ? 29 : 44;
        foreach (var button in new[] { previous, forward, count })
        {
            button.MinHeight = small ? 26 : 40;
            button.Padding = small ? new Thickness(5, 2) : new Thickness(12, 5);
        }
        count.MaxWidth = small ? 90 : 160;
        feedback.FontSize = small ? 11 : 13;
        if (digits.Length > 0)
            ShowDigits();
    }
}
