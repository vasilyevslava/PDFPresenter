using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PdfPresenter.Pdf;

namespace PdfPresenter.Ui;

internal sealed class DocumentWindow : Window
{
    private static readonly BoxShadows PageShadow = BoxShadows.Parse("0 10 24 #24172119");
    private readonly Workspace workspace;
    private readonly ListBox thumbnails = new() { Background = Brushes.White, BorderThickness = new Thickness(0) };
    private readonly ComboBox displays = new()
    {
        Width = 174, PlaceholderText = "Нет второго экрана", MinHeight = 34, FontSize = 13,
        BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Image preview = UiElements.Preview();
    private readonly Border previewFrame;
    private readonly Grid stage = new() { Background = UiElements.Canvas, ClipToBounds = true };
    private readonly TextBlock status = UiElements.Text(foreground: UiElements.Muted, size: 12);
    private readonly TextBlock counter = UiElements.Text(foreground: UiElements.Muted, size: 12);
    private readonly TextBlock pageTotal = UiElements.Text(foreground: UiElements.Muted, size: 12);
    private readonly TextBlock emptyHeading = UiElements.Text("Откройте PDF", size: 24);
    private readonly TextBlock emptyBody = UiElements.Text("Перетащите файл сюда или нажмите «Открыть PDF».", UiElements.Muted);
    private readonly HashSet<Grid> visibleThumbnailRows = [];
    private readonly StackPanel empty;
    private readonly Button fromStart;
    private readonly Button fromCurrent;
    private readonly Button open;
    private readonly Button showMenuButton;
    private readonly Button compactShowButton;
    private readonly Button compactScreenButton;
    private readonly TextBlock screenLabel = UiElements.Text("Экран зрителей", UiElements.Muted, 12);
    private readonly Grid railHeading;
    private readonly StackPanel compactControls;
    private readonly ContextMenu showMenu = new();
    private readonly ContextMenu screenMenu = new();
    private readonly Grid toolbar;
    private readonly Grid body;
    private double thumbnailHeight = 92;
    private CancellationTokenSource? previewRequest;
    private string? path;
    private bool closed;

    public PdfDocument? Document { get; private set; }
    public bool CanOpen => path is null;

    public DocumentWindow(Workspace workspace)
    {
        this.workspace = workspace;
        Title = "PDFPresenter";
        Width = 1280;
        Height = 760;
        MinWidth = 290;
        MinHeight = 112;
        UiElements.ApplyFocusTheme(this, dark: false);
        UiElements.ApplyThumbnailTheme(thumbnails);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        open = UiElements.Button("Открыть PDF", () => _ = PickAsync(), "Открыть PDF");
        fromStart = UiElements.Button("С начала", () => StartShow(0));
        fromCurrent = UiElements.AccentButton("▶  С текущего", () => StartShow(thumbnails.SelectedIndex),
            "С текущего слайда");
        ToolTip.SetTip(fromStart, "С начала · F5");
        ToolTip.SetTip(fromCurrent, "С текущего слайда · Shift+F5");
        var menuFromStart = new MenuItem { Header = "С начала" };
        menuFromStart.Click += (_, _) => StartShow(0);
        var menuFromCurrent = new MenuItem { Header = "С текущего слайда" };
        menuFromCurrent.Click += (_, _) => StartShow(thumbnails.SelectedIndex);
        showMenu.Items.Add(menuFromStart);
        showMenu.Items.Add(menuFromCurrent);
        showMenuButton = UiElements.AccentButton("Показ ▾", () => showMenu.Open(showMenuButton), "Начать показ PDF");
        showMenuButton.IsVisible = false;
        AutomationProperties.SetName(displays, "Экран зрителей");
        AutomationProperties.SetName(thumbnails, "Страницы PDF");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        status.TextTrimming = TextTrimming.CharacterEllipsis;

        toolbar = UiElements.Grid("Auto", "Auto,*,Auto");
        toolbar.Margin = new Thickness(16, 11);
        toolbar.Put(open);
        screenLabel.FontWeight = FontWeight.SemiBold;
        var actions = UiElements.Row(8, screenLabel, displays, fromStart, fromCurrent, showMenuButton);
        toolbar.Put(actions, column: 2);

        emptyHeading.FontWeight = FontWeight.SemiBold;
        emptyHeading.TextAlignment = TextAlignment.Center;
        emptyHeading.TextWrapping = TextWrapping.Wrap;
        emptyBody.TextAlignment = TextAlignment.Center;
        emptyBody.TextWrapping = TextWrapping.Wrap;
        empty = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(24),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { emptyHeading, emptyBody }
        };
        previewFrame = UiElements.Surface(preview, Brushes.White, UiElements.Line, new Thickness(1));
        previewFrame.HorizontalAlignment = HorizontalAlignment.Center;
        previewFrame.VerticalAlignment = VerticalAlignment.Center;
        previewFrame.Margin = new Thickness(32);
        previewFrame.BoxShadow = PageShadow;
        previewFrame.IsVisible = false;
        stage.Children.Add(previewFrame);
        stage.Children.Add(empty);
        var railLabel = UiElements.Text("Страницы", UiElements.Muted, 12);
        railLabel.FontWeight = pageTotal.FontWeight = FontWeight.SemiBold;
        railHeading = UiElements.Grid("Auto", "*,Auto");
        railHeading.Margin = new Thickness(14, 12, 14, 6);
        railHeading.Put(railLabel);
        railHeading.Put(pageTotal, column: 1);
        railHeading.IsVisible = false;
        var rail = UiElements.Grid("Auto,*");
        rail.Put(railHeading);
        rail.Put(thumbnails, 1);
        body = UiElements.Grid("*", "212,*");
        body.Put(UiElements.Surface(rail, Brushes.White, UiElements.Line, new Thickness(0, 0, 1, 0)));
        body.Put(stage, column: 1);

        var footer = UiElements.Grid("Auto", "Auto,*,Auto");
        footer.MinHeight = 31;
        footer.Margin = new Thickness(13, 0);
        footer.Put(counter);
        status.Margin = new Thickness(14, 0, 0, 0);
        footer.Put(status, column: 1);
        var compactOpenButton = UiElements.Button("Открыть", () => _ = PickAsync(), "Открыть PDF");
        compactShowButton = UiElements.AccentButton("Показ ▾", () => showMenu.Open(compactShowButton), "Начать показ PDF");
        compactScreenButton = UiElements.Button("Экран ▾", OpenScreenMenu, "Выбрать экран зрителей");
        foreach (var button in new[] { compactOpenButton, compactShowButton, compactScreenButton })
        {
            button.MinHeight = 26;
            button.Padding = new Thickness(5, 2);
            button.FontSize = 11;
        }
        compactControls = UiElements.Row(3, compactOpenButton, compactShowButton, compactScreenButton);
        compactControls.IsVisible = false;
        footer.Put(compactControls, column: 2);
        var root = UiElements.Grid("Auto,*,Auto");
        root.Put(UiElements.Surface(toolbar, UiElements.Paper, UiElements.Line, new Thickness(0, 0, 0, 1)));
        root.Put(body, 1);
        root.Put(UiElements.Surface(footer, UiElements.Paper, UiElements.Line, new Thickness(0, 1, 0, 0)), 2);
        Content = root;

        thumbnails.ItemTemplate = new FuncDataTemplate<int>((index, _) => CreateThumbnail(index));
        thumbnails.SelectionChanged += (_, _) => _ = UpdatePreviewAsync();
        stage.SizeChanged += (_, _) => _ = UpdatePreviewAsync();
        root.SizeChanged += (_, _) => UpdateResponsiveLayout(root.Bounds.Size);
        displays.SelectionChanged += (_, _) => UpdateActions();
        Opened += (_, _) =>
        {
            Screens.Changed += RefreshDisplays;
            PositionChanged += RefreshDisplays;
            RefreshDisplays(null, EventArgs.Empty);
        };
        Closed += (_, _) => Release();
        AddHandler(KeyDownEvent, HandleKeys, RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(root, true);
        DragDrop.AddDragOverHandler(root, (_, args) => args.DragEffects =
            args.DataTransfer.Formats.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None);
        DragDrop.AddDropHandler(root, (_, args) =>
        {
            var paths = args.DataTransfer.TryGetFiles()?.Select(file => file.TryGetLocalPath())
                .OfType<string>().Where(IsPdf).ToArray() ?? Array.Empty<string>();
            if (paths.Length > 0)
                workspace.Activate(paths);
            else
                SetStatus("Выберите файл с расширением .pdf.");
        });
        UpdateActions();
    }

    public async Task LoadAsync(string fullPath)
    {
        path = fullPath;
        Title = Path.GetFileName(fullPath);
        emptyHeading.Text = "Открываем PDF…";
        emptyBody.Text = "";
        SetStatus("");
        try
        {
            var document = await workspace.Renderer.OpenAsync(fullPath);
            if (closed)
            {
                await workspace.Renderer.CloseAsync(document);
                return;
            }
            Document = document;
            emptyHeading.Text = "Готовим слайд…";
            thumbnails.ItemsSource = Enumerable.Range(0, document.PageCount).ToArray();
            thumbnails.SelectedIndex = 0;
            UpdateActions();
        }
        catch (Exception error)
        {
            if (closed)
                return;
            workspace.Forget(fullPath, this);
            path = null;
            emptyHeading.Text = "Не удалось открыть PDF";
            emptyBody.Text = error is IOException or InvalidDataException or InvalidOperationException ? error.Message
                : "Проверьте, что файл доступен для чтения.";
            Title = "PDFPresenter";
            UpdateActions();
        }
    }

    public void SetStatus(string text) => status.Text = text;

    private static bool IsPdf(string path) => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    private async Task PickAsync()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Открыть PDF",
                AllowMultiple = true,
                FileTypeFilter = [FilePickerFileTypes.Pdf]
            });
            var paths = files.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray();
            if (paths.Length > 0)
                workspace.Activate(paths);
        }
        catch (Exception error)
        {
            SetStatus($"Не удалось выбрать PDF. {error.Message}");
        }
    }

    private Control CreateThumbnail(int index)
    {
        var image = UiElements.Preview();
        var row = UiElements.Grid("92", "32,*");
        var number = UiElements.Text((index + 1).ToString(), UiElements.Muted, 12);
        number.FontWeight = FontWeight.SemiBold;
        number.HorizontalAlignment = HorizontalAlignment.Center;
        row.Put(number);
        var tile = UiElements.Surface(image, Brushes.White, UiElements.Line, new Thickness(1));
        tile.CornerRadius = new CornerRadius(3);
        tile.ClipToBounds = true;
        tile.Margin = new Thickness(0, 4, 4, 4);
        row.Put(tile, column: 1);
        var selection = UiElements.Surface(row, Brushes.Transparent, Brushes.Transparent, new Thickness(1));
        selection.CornerRadius = new CornerRadius(7);
        selection.Margin = new Thickness(0, 1);
        AutomationProperties.SetName(selection, $"Слайд {index + 1}");

        void UpdateSelection(object? _, SelectionChangedEventArgs __)
        {
            bool selected = thumbnails.SelectedIndex == index;
            selection.Background = selected ? UiElements.AccentPale : Brushes.Transparent;
            selection.BorderBrush = selected ? UiElements.Accent : Brushes.Transparent;
            number.Foreground = selected ? UiElements.Accent : UiElements.Muted;
        }

        CancellationTokenSource? request = null;
        row.AttachedToVisualTree += async (_, _) =>
        {
            visibleThumbnailRows.Add(row);
            ApplyThumbnailLayout(row, toolbar.IsVisible == false);
            thumbnails.SelectionChanged += UpdateSelection;
            UpdateSelection(null, null!);
            if (Document is not { } document)
                return;
            UiElements.Cancel(ref request);
            request = new CancellationTokenSource();
            var token = request.Token;
            try
            {
                var frame = await workspace.Renderer.RenderAsync(document, index, 360, 180, RenderPriority.Thumbnail, token);
                if (!token.IsCancellationRequested)
                    image.SetFrame(frame);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is IOException or InvalidDataException or ObjectDisposedException)
            {
                if (!token.IsCancellationRequested)
                    ToolTip.SetTip(row, error.Message);
            }
        };
        row.DetachedFromVisualTree += (_, _) =>
        {
            visibleThumbnailRows.Remove(row);
            thumbnails.SelectionChanged -= UpdateSelection;
            UiElements.Cancel(ref request);
            image.SetFrame(null);
        };
        return selection;
    }

    private async Task UpdatePreviewAsync()
    {
        if (closed || Document is not { } document || thumbnails.SelectedIndex < 0)
            return;
        UiElements.Cancel(ref previewRequest);
        previewRequest = new CancellationTokenSource();
        var token = previewRequest.Token;
        var page = thumbnails.SelectedIndex;
        counter.Text = $"Стр. {page + 1} из {document.PageCount}";
        pageTotal.Text = document.PageCount.ToString();
        int width = (int)Math.Ceiling((stage.Bounds.Width - previewFrame.Margin.Left - previewFrame.Margin.Right - 2) * RenderScaling);
        int height = (int)Math.Ceiling((stage.Bounds.Height - previewFrame.Margin.Top - previewFrame.Margin.Bottom - 2) * RenderScaling);
        if (width <= 0 || height <= 0)
            return;
        try
        {
            var frame = await workspace.Renderer.RenderAsync(document, page, width, height, RenderPriority.Preview, token);
            if (token.IsCancellationRequested)
                return;
            preview.SetFrame(frame);
            previewFrame.IsVisible = true;
            empty.IsVisible = false;
            foreach (var neighbor in new[] { page + 1, page - 1 }.Where(index => index >= 0 && index < document.PageCount))
                await workspace.Renderer.RenderAsync(document, neighbor, width, height, RenderPriority.Nearby, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
            {
                empty.IsVisible = false;
                SetStatus(error.Message);
            }
        }
    }

    private void StartShow(int page)
    {
        if (Document is not { } document || page < 0)
            return;
        if (displays.SelectedItem is DisplayChoice display)
            _ = workspace.Show.StartAsync(this, document, page, display.Screen);
        else
            SetStatus("Подключите дополнительный экран для показа.");
    }

    private void RefreshDisplays(object? sender, EventArgs args)
    {
        DisplayChoice.Refresh(displays, this);
        UpdateActions();
    }

    private void UpdateActions()
    {
        railHeading.IsVisible = toolbar.IsVisible && Document is not null;
        fromStart.IsEnabled = fromCurrent.IsEnabled = Document is not null && displays.SelectedItem is DisplayChoice;
        showMenuButton.IsEnabled = fromCurrent.IsEnabled;
        compactShowButton.IsEnabled = fromCurrent.IsEnabled;
        compactScreenButton.IsEnabled = displays.ItemCount > 0;
        displays.IsEnabled = displays.ItemCount > 0;
    }

    private void OpenScreenMenu()
    {
        screenMenu.Items.Clear();
        foreach (var choice in (displays.ItemsSource as DisplayChoice[] ?? []))
        {
            var item = new MenuItem
            {
                Header = (Equals(displays.SelectedItem, choice) ? "✓  " : "    ") + choice.Label
            };
            item.Click += (_, _) => displays.SelectedItem = choice;
            screenMenu.Items.Add(item);
        }
        screenMenu.Open(compactScreenButton);
    }

    private void UpdateResponsiveLayout(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0)
            return;

        bool tiny = size.Width < 400 || size.Height < 180;
        bool small = size.Width < 680;
        toolbar.IsVisible = !tiny;
        compactControls.IsVisible = tiny;
        railHeading.IsVisible = !tiny && Document is not null;
        screenLabel.IsVisible = !small;
        fromStart.IsVisible = fromCurrent.IsVisible = !small;
        showMenuButton.IsVisible = small;

        toolbar.Margin = small ? new Thickness(8, 6) : new Thickness(16, 11);
        open.Content = small ? "Открыть" : "Открыть PDF";
        displays.Width = small ? 142 : 174;

        double railWidth = tiny ? 78 : Math.Clamp(size.Width * 0.18, 102, 212);
        body.ColumnDefinitions[0].Width = new GridLength(railWidth);
        thumbnails.Padding = tiny ? new Thickness(1, 2) : small ? new Thickness(3, 4) : new Thickness(8, 8);
        previewFrame.Margin = new Thickness(tiny ? 2 : Math.Clamp(size.Width * 0.03, 12, 42));
        previewFrame.BoxShadow = tiny ? default : PageShadow;
        thumbnailHeight = tiny ? Math.Clamp(size.Height * 0.24, 28, 44)
            : Math.Clamp((railWidth - 39) * 9 / 16 + 8, 44, 108);
        foreach (var row in visibleThumbnailRows.ToArray())
            ApplyThumbnailLayout(row, tiny);

        emptyHeading.FontSize = tiny ? 12 : small ? 17 : 24;
        emptyBody.IsVisible = !tiny;
        emptyBody.FontSize = small ? 12 : 14;
        empty.Margin = small ? new Thickness(8) : new Thickness(24);
        counter.FontSize = tiny ? 10 : 12;
        status.IsVisible = !tiny;
    }

    private void ApplyThumbnailLayout(Grid row, bool tiny)
    {
        row.RowDefinitions[0].Height = new GridLength(thumbnailHeight);
        row.ColumnDefinitions[0].Width = new GridLength(tiny ? 17 : 24);
        if (row.Children.OfType<TextBlock>().FirstOrDefault() is { } number)
            number.FontSize = tiny ? 9 : 12;
        if (row.Children.OfType<Border>().FirstOrDefault() is { } tile)
        {
            tile.Margin = tiny ? new Thickness(0, 2, 2, 2) : new Thickness(0, 4, 4, 4);
        }
    }

    private void HandleKeys(object? sender, KeyEventArgs args)
    {
        var shortcut = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (args.Key == Key.O && args.KeyModifiers == shortcut)
        {
            args.Handled = true;
            _ = PickAsync();
            return;
        }
        if (displays.IsDropDownOpen || showMenu.IsOpen || screenMenu.IsOpen)
            return;
        if (args.Key == Key.F5 && args.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            args.Handled = true;
            StartShow(args.KeyModifiers == KeyModifiers.Shift ? thumbnails.SelectedIndex : 0);
            return;
        }
        if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None && workspace.Show.CancelPendingStart(this))
        {
            args.Handled = true;
            return;
        }
        if (workspace.Show.TryGetPresenter(this) is { } presenter)
            presenter.HandleKeys(sender, args);
    }

    private void Release()
    {
        closed = true;
        Screens.Changed -= RefreshDisplays;
        UiElements.Cancel(ref previewRequest);
        preview.SetFrame(null);
        thumbnails.ItemsSource = null;
        workspace.WindowClosed(this);
        if (path is not null)
            workspace.Forget(path, this);
        if (Document is { } document)
            _ = workspace.Renderer.CloseAsync(document);
    }
}
