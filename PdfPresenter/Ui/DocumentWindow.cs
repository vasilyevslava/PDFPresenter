using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using PdfPresenter.Pdf;

namespace PdfPresenter.Ui;

internal sealed class DocumentWindow : Window
{
    private static readonly BoxShadows PageShadow = BoxShadows.Parse("0 3 12 #12000000");
    private readonly Workspace workspace;
    private readonly ListBox thumbnails = new() { Background = UiElements.Rail, BorderThickness = new Thickness(0) };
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
    private readonly Button compactFromStart;
    private readonly Button compactFromCurrent;
    private readonly Button compactScreenButton;
    private readonly Button screenSettings;
    private readonly Grid railHeading;
    private readonly StackPanel compactControls;
    private readonly ContextMenu screenMenu = new();
    private readonly Grid toolbar;
    private readonly Grid footer;
    private readonly Grid body;
    private double thumbnailHeight = 92;
    private CancellationTokenSource? previewRequest;
    private string? path;
    private bool closed;

    public PdfDocument? Document { get; private set; }
    public bool CanOpen => path is null;

    public DocumentWindow(Workspace workspace, Size? rememberedSize = null)
    {
        this.workspace = workspace;
        Title = "PDFPresenter";
        Width = rememberedSize?.Width ?? 1280;
        Height = rememberedSize?.Height ?? 760;
        MinWidth = 290;
        MinHeight = 112;
        UiElements.ApplyMonochromeTheme(this, dark: false);
        UiElements.ApplyThumbnailTheme(thumbnails);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        open = UiElements.Button("Открыть PDF", () => _ = PickAsync(), "Открыть PDF");
        screenSettings = UiElements.Button("Настройки экрана ▾", () => OpenScreenMenu(screenSettings!),
            "Настройки экрана");
        fromStart = UiElements.Button("С начала", () => StartShow(0));
        fromCurrent = UiElements.AccentButton("▷  С текущего", () => StartShow(thumbnails.SelectedIndex),
            "С текущего слайда");
        open.BorderThickness = screenSettings.BorderThickness = fromStart.BorderThickness = new Thickness(0);
        ToolTip.SetTip(fromStart, "С начала · F5");
        ToolTip.SetTip(fromCurrent, "С текущего слайда · Shift+F5");
        AutomationProperties.SetName(thumbnails, "Страницы PDF");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        status.TextTrimming = TextTrimming.CharacterEllipsis;

        toolbar = UiElements.Grid("Auto", "Auto,*,Auto");
        toolbar.Margin = new Thickness(16, 11);
        toolbar.Put(UiElements.Row(8, open, screenSettings));
        var actions = UiElements.Row(8, fromStart, fromCurrent);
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
        body.Put(UiElements.Surface(rail, UiElements.Rail, UiElements.Line, new Thickness(0, 0, 1, 0)));
        body.Put(stage, column: 1);

        footer = UiElements.Grid("Auto", "Auto,*,Auto");
        footer.MinHeight = 31;
        footer.Margin = new Thickness(13, 0);
        footer.Put(counter);
        status.Margin = new Thickness(14, 0, 0, 0);
        footer.Put(status, column: 1);
        var compactOpenButton = UiElements.Button("Открыть", () => _ = PickAsync(), "Открыть PDF");
        compactFromStart = UiElements.Button("С начала", () => StartShow(0), "С начала");
        compactFromCurrent = UiElements.AccentButton("С текущего", () => StartShow(thumbnails.SelectedIndex),
            "С текущего слайда");
        compactScreenButton = UiElements.Button("Экран ▾", () => OpenScreenMenu(compactScreenButton!),
            "Настройки экрана");
        foreach (var button in new[] { compactOpenButton, compactScreenButton, compactFromStart, compactFromCurrent })
        {
            button.MinHeight = 26;
            button.Padding = new Thickness(5, 2);
            button.FontSize = 11;
        }
        compactControls = UiElements.Row(3, compactOpenButton, compactScreenButton, compactFromStart, compactFromCurrent);
        compactControls.IsVisible = false;
        footer.Put(compactControls, column: 2);
        var root = UiElements.Grid("Auto,*,Auto");
        var commandBar = UiElements.Surface(toolbar, UiElements.Paper, UiElements.Line,
            new Thickness(0, 0, 0, 1));
        commandBar.Bind(IsVisibleProperty, toolbar.GetObservable(IsVisibleProperty));
        root.Put(commandBar);
        root.Put(body, 1);
        root.Put(UiElements.Surface(footer, UiElements.Paper, UiElements.Line, new Thickness(0, 1, 0, 0)), 2);
        Content = root;

        thumbnails.ItemTemplate = new FuncDataTemplate<int>((index, _) => CreateThumbnail(index));
        thumbnails.SelectionChanged += (_, _) => _ = UpdatePreviewAsync();
        stage.SizeChanged += (_, _) => _ = UpdatePreviewAsync();
        root.SizeChanged += (_, _) => UpdateResponsiveLayout(root.Bounds.Size);
        Opened += (_, _) =>
        {
            Screens.Changed += RefreshDisplays;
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
        selection.CornerRadius = new CornerRadius(9);
        selection.Margin = new Thickness(0, 1);
        AutomationProperties.SetName(selection, $"Слайд {index + 1}");

        void UpdateSelection(object? _, SelectionChangedEventArgs __)
        {
            bool selected = thumbnails.SelectedIndex == index;
            selection.Background = selected ? UiElements.AccentPale : Brushes.Transparent;
            number.Foreground = selected ? UiElements.Ink : UiElements.Muted;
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
        UpdateCounter(page, document.PageCount);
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
        if (DisplayChoice.Resolve(this, workspace.PreferredAudienceScreen) is { } display)
            _ = workspace.Show.StartAsync(this, document, page, display);
        else
            SetStatus("Нет доступного экрана для показа.");
    }

    private void RefreshDisplays(object? sender, EventArgs args)
    {
        UpdateActions();
    }

    private void UpdateActions()
    {
        railHeading.IsVisible = toolbar.IsVisible && Document is not null;
        fromStart.IsEnabled = fromCurrent.IsEnabled = Document is not null && Screens.All.Count > 0;
        compactFromStart.IsEnabled = compactFromCurrent.IsEnabled = fromCurrent.IsEnabled;
    }

    private void OpenScreenMenu(Button anchor)
    {
        screenMenu.Items.Clear();
        var choices = DisplayChoice.For(this);
        var preferred = choices.FirstOrDefault(choice => choice.Screen.Equals(workspace.PreferredAudienceScreen));
        AddChoice("Автоматически", null, preferred is null);
        foreach (var choice in choices)
            AddChoice(choice.Label, choice.Screen, choice == preferred);
        screenMenu.Open(anchor);

        void AddChoice(string label, Screen? screen, bool selected)
        {
            var item = new MenuItem
            {
                Header = label,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = selected
            };
            item.Click += (_, _) => workspace.PreferredAudienceScreen = screen;
            screenMenu.Items.Add(item);
        }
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


        toolbar.Margin = small ? new Thickness(8, 6) : new Thickness(16, 11);
        open.Content = small ? "Открыть" : "Открыть PDF";
        screenSettings.Content = small ? "Экран ▾" : "Настройки экрана ▾";
        fromCurrent.Content = small ? "С текущего" : "▷  С текущего";
        foreach (var button in new[] { open, screenSettings, fromStart, fromCurrent })
        {
            button.MinHeight = small ? 30 : 34;
            button.Padding = small ? new Thickness(8, 3) : new Thickness(12, 5);
            button.FontSize = small ? 12 : 13;
        }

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
        footer.Margin = new Thickness(tiny ? 5 : 13, 0);
        counter.FontSize = tiny ? 10 : 12;
        counter.MaxWidth = tiny ? 43 : double.PositiveInfinity;
        counter.TextTrimming = TextTrimming.CharacterEllipsis;
        if (Document is { } document && thumbnails.SelectedIndex >= 0)
            UpdateCounter(thumbnails.SelectedIndex, document.PageCount);
        status.IsVisible = !tiny;
    }

    private void UpdateCounter(int page, int total) =>
        counter.Text = toolbar.IsVisible ? $"Стр. {page + 1} из {total}" : $"{page + 1}/{total}";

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
        if (screenMenu.IsOpen)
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
