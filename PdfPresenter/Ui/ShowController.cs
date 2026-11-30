using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using PdfPresenter.Pdf;

namespace PdfPresenter.Ui;

internal sealed class ShowController(RenderService renderer) : IDisposable
{
    private ShowSession? current;
    private CancellationTokenSource? start;
    private DocumentWindow? pendingOwner;

    public async Task StartAsync(DocumentWindow owner, PdfDocument document, int page, Screen screen)
    {
        CancelStart();
        pendingOwner = owner;
        start = new CancellationTokenSource();
        var token = start.Token;
        owner.SetStatus("Готовим показ…");
        try
        {
            var frame = await RenderAsync(renderer, document, page, screen, RenderPriority.Show, token);
            if (token.IsCancellationRequested || !owner.IsVisible)
                return;
            if (!DisplayChoice.For(owner).Any(choice => choice.Screen.Equals(screen)))
            {
                owner.SetStatus("Экран зрителей недоступен. Выберите другой экран.");
                return;
            }

            var session = new ShowSession(this, renderer, owner, document, page);
            current?.Dispose();
            current = session;
            try
            {
                session.Start(screen, frame);
            }
            catch
            {
                End(session);
                throw;
            }
            owner.SetStatus("");
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
                owner.SetStatus(error.Message);
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                pendingOwner = null;
                UiElements.Cancel(ref start);
            }
        }
    }

    public PresenterWindow? TryGetPresenter(DocumentWindow owner) =>
        current?.Owner == owner ? current.Presenter : null;

    public void OwnerClosed(DocumentWindow owner)
    {
        if (pendingOwner == owner)
            CancelStart();
        if (current?.Owner == owner)
            current.End();
    }

    public void End(ShowSession session)
    {
        if (session == current)
            current = null;
        session.Dispose();
    }

    public void Dispose()
    {
        CancelStart();
        current?.End();
    }

    private void CancelStart()
    {
        UiElements.Cancel(ref start);
        pendingOwner?.SetStatus("");
        pendingOwner = null;
    }

    internal static Task<PageFrame> RenderAsync(RenderService renderer, PdfDocument document, int page,
        Screen screen, RenderPriority priority, CancellationToken token) =>
        renderer.RenderAsync(document, page, screen.Bounds.Width, screen.Bounds.Height, priority, token);
}

internal sealed class ShowSession : IDisposable
{
    private readonly ShowController controller;
    private readonly RenderService renderer;
    private readonly PdfDocument document;
    private readonly Stopwatch elapsed = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Screens screens;
    private CancellationTokenSource? turn;
    private AudienceWindow? audience;
    private Screen? target;
    private PixelRect targetBounds;
    private PixelPoint presenterPosition;
    private bool disposed;
    private bool screenEventsAttached;

    public DocumentWindow Owner { get; }
    public PresenterWindow Presenter { get; }
    public int PageCount => document.PageCount;
    public int CurrentPage { get; private set; }
    public int RequestedPage { get; private set; }
    public bool IsPaused => audience is null;

    public ShowSession(ShowController controller, RenderService renderer, DocumentWindow owner,
        PdfDocument document, int page)
    {
        this.controller = controller;
        this.renderer = renderer;
        this.document = document;
        Owner = owner;
        CurrentPage = RequestedPage = page;
        screens = owner.Screens;
        Presenter = new PresenterWindow(this);
        var home = screens.ScreenFromWindow(owner) ?? screens.Primary;
        if (home is not null)
        {
            var area = home.WorkingArea;
            Presenter.Width = Math.Max(Presenter.MinWidth, Math.Min(Presenter.Width, area.Width / home.Scaling));
            Presenter.Height = Math.Max(Presenter.MinHeight, Math.Min(Presenter.Height, area.Height / home.Scaling));
            presenterPosition = new PixelPoint(
                area.X + Math.Max(0, (int)(area.Width - Presenter.Width * home.Scaling) / 2),
                area.Y + Math.Max(0, (int)(area.Height - Presenter.Height * home.Scaling) / 2));
        }
        else
        {
            presenterPosition = owner.Position;
        }
        timer.Tick += (_, _) => Presenter.SetTime(elapsed.Elapsed);
    }

    public void Start(Screen screen, PageFrame frame)
    {
        OpenAudience(screen, frame);
        Presenter.Position = presenterPosition;
        Presenter.Show();
        Presenter.Activate();
        Presenter.SetCurrent(CurrentPage, PageCount, frame);
        screens.Changed += ScreensChanged;
        screenEventsAttached = true;
        elapsed.Start();
        timer.Start();
        _ = WarmAsync(ResetTurn());
    }

    public async Task GoToAsync(int page)
    {
        if (disposed || IsPaused || target is null)
            return;
        page = Math.Clamp(page, 0, PageCount - 1);
        if (page == RequestedPage)
            return;
        var token = ResetTurn();
        var screen = target;
        RequestedPage = page;
        try
        {
            var frame = await ShowController.RenderAsync(renderer, document, page, screen, RenderPriority.Show, token);
            if (token.IsCancellationRequested || audience is null)
                return;
            audience.SetFrame(frame);
            CurrentPage = page;
            Presenter.SetCurrent(page, PageCount, frame);
            _ = WarmAsync(token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
            {
                RequestedPage = CurrentPage;
                Presenter.SetFeedback(error.Message);
            }
        }
    }

    public async Task ResumeAsync(Screen selected)
    {
        if (disposed || !IsPaused)
            return;
        var token = ResetTurn();
        try
        {
            var frame = await ShowController.RenderAsync(renderer, document, CurrentPage, selected, RenderPriority.Show, token);
            if (token.IsCancellationRequested)
                return;
            if (!DisplayChoice.For(Presenter).Any(choice => choice.Screen.Equals(selected)))
            {
                Presenter.SetRecovery(true);
                Presenter.SetFeedback("Экран зрителей недоступен.");
                return;
            }
            OpenAudience(selected, frame);
            Presenter.SetRecovery(false);
            Presenter.SetFeedback(null);
            Presenter.SetCurrent(CurrentPage, PageCount, frame);
            Presenter.BringForward();
            elapsed.Start();
            timer.Start();
            _ = WarmAsync(token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
                Presenter.SetFeedback(error.Message);
        }
    }

    private void OpenAudience(Screen screen, PageFrame frame)
    {
        var window = new AudienceWindow(screen);
        window.AddHandler(InputElement.KeyDownEvent, Presenter.HandleKeys, RoutingStrategies.Tunnel);
        window.Closed += (_, _) =>
        {
            if (audience == window)
                End();
        };
        audience = window;
        target = screen;
        targetBounds = screen.Bounds;
        try
        {
            window.Show();
            if (window.Screens.ScreenFromWindow(window)?.Equals(screen) != true)
                throw new InvalidOperationException("Не удалось вывести показ на выбранный экран.");
            window.SetFrame(frame);
            window.WindowState = WindowState.FullScreen;
        }
        catch
        {
            CloseAudience();
            throw;
        }
    }

    private async Task WarmAsync(CancellationToken token)
    {
        if (target is not { } screen)
            return;
        var page = CurrentPage;
        try
        {
            // Queue audience-size neighbors first so they are ready for the next keypress.
            var neighbors = new List<Task<PageFrame>>();
            if (page + 1 < PageCount)
                neighbors.Add(ShowController.RenderAsync(renderer, document, page + 1, screen, RenderPriority.Nearby, token));
            if (page > 0)
                neighbors.Add(ShowController.RenderAsync(renderer, document, page - 1, screen, RenderPriority.Nearby, token));
            if (page + 1 < PageCount)
            {
                var preview = renderer.RenderAsync(document, page + 1, 640, 480, RenderPriority.Preview, token);
                neighbors.Add(preview);
                var frame = await preview;
                if (!token.IsCancellationRequested && CurrentPage == page)
                    Presenter.SetNext(frame);
            }
            await Task.WhenAll(neighbors);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
                Trace.TraceWarning(error.ToString());
        }
    }

    private void ScreensChanged(object? sender, EventArgs args)
    {
        if (disposed)
            return;
        if (IsPaused)
        {
            Presenter.SetRecovery(true);
            return;
        }
        if (!screens.All.Any(screen => screen.Equals(target) && screen.Bounds == targetBounds))
        {
            UiElements.Cancel(ref turn);
            CloseAudience();
            RequestedPage = CurrentPage;
            elapsed.Stop();
            timer.Stop();
            Presenter.SetTime(elapsed.Elapsed);
            Presenter.SetRecovery(true);
            Presenter.SetFeedback("Показ приостановлен. Экран зрителей отключён или изменился.");
            Presenter.BringForward();
        }
    }

    private CancellationToken ResetTurn()
    {
        UiElements.Cancel(ref turn);
        turn = new CancellationTokenSource();
        return turn.Token;
    }

    private void CloseAudience()
    {
        var previous = audience;
        audience = null;
        previous?.Close();
    }

    public void End()
    {
        if (!disposed)
            controller.End(this);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        if (screenEventsAttached)
            screens.Changed -= ScreensChanged;
        UiElements.Cancel(ref turn);
        timer.Stop();
        elapsed.Stop();
        CloseAudience();
        if (Presenter.IsVisible)
            Presenter.Close();
    }
}

internal sealed class AudienceWindow : Window
{
    private readonly Image image = UiElements.Preview();

    public AudienceWindow(Screen screen)
    {
        Title = "PDFPresenter";
        Background = Brushes.Black;
        WindowDecorations = WindowDecorations.None;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = screen.Bounds.Position;
        Width = screen.Bounds.Width / screen.Scaling;
        Height = screen.Bounds.Height / screen.Scaling;
        Content = image;
        Closed += (_, _) => image.SetFrame(null);
    }

    public void SetFrame(PageFrame frame) => image.SetFrame(frame);
}
