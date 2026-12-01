using System.Diagnostics;
using System.Runtime.InteropServices;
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
    private sealed record PendingStart(DocumentWindow Owner, int Page, Screen Screen, PixelRect Bounds)
    {
        public CancellationTokenSource Cancellation { get; } = new();
    }

    private ShowSession? current;
    private PendingStart? pending;

    public async Task StartAsync(DocumentWindow owner, PdfDocument document, int page, Screen screen)
    {
        var bounds = screen.Bounds;
        if (pending is { } existing && existing.Owner == owner && existing.Page == page &&
            existing.Screen.Equals(screen) && existing.Bounds == bounds)
            return;

        CancelStart();
        var request = new PendingStart(owner, page, screen, bounds);
        pending = request;
        using var cancellation = request.Cancellation;
        var token = cancellation.Token;
        owner.SetStatus("Готовим показ…");
        try
        {
            var frame = await RenderAsync(renderer, document, page, screen, RenderPriority.Show, token);
            if (token.IsCancellationRequested || !owner.IsVisible)
                return;
            if (!DisplayChoice.For(owner).Any(choice => choice.Screen.Equals(screen) && choice.Screen.Bounds == bounds))
            {
                owner.SetStatus("Экран зрителей недоступен. Выберите другой экран.");
                return;
            }

            var session = new ShowSession(this, renderer, owner, document, page);
            try
            {
                session.Start(screen, frame);
                if (!session.IsShowingOn(screen, bounds))
                    throw new InvalidOperationException("Экран зрителей недоступен. Выберите другой экран.");
            }
            catch
            {
                session.Dispose();
                throw;
            }
            var previous = current;
            current = session;
            previous?.Dispose();
            session.Presenter.Activate();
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
            if (ReferenceEquals(pending, request))
                pending = null;
        }
    }

    public PresenterWindow? TryGetPresenter(DocumentWindow owner) =>
        current?.Owner == owner ? current.Presenter : null;

    public bool CancelPendingStart(DocumentWindow owner)
    {
        if (pending is null || (pending.Owner != owner && current?.Owner != owner))
            return false;
        CancelStart();
        return true;
    }

    public void OwnerClosed(DocumentWindow owner)
    {
        if (pending?.Owner == owner)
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
        var request = pending;
        pending = null;
        request?.Cancellation.Cancel();
        request?.Owner.SetStatus("");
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
    public string AudienceScreenLabel => string.IsNullOrWhiteSpace(target?.DisplayName)
        ? "Идёт показ"
        : $"Идёт показ · {target.DisplayName}";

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
        Presenter.SetRecovery(false);
        Presenter.SetCurrent(CurrentPage, PageCount, frame);
        Presenter.Show();
        screens.Changed += ScreensChanged;
        screenEventsAttached = true;
        elapsed.Start();
        timer.Start();
        _ = WarmAsync(ResetTurn());
    }

    public bool IsShowingOn(Screen screen, PixelRect bounds) =>
        audience is { IsVisible: true } window &&
        screens.All.Any(candidate => candidate.Equals(screen) && candidate.Bounds == bounds) &&
        window.Screens.ScreenFromWindow(window)?.Equals(screen) == true;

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
            window.SetFrame(frame);
            window.Show();
            if (window.Screens.ScreenFromWindow(window)?.Equals(screen) != true)
                throw new InvalidOperationException("Не удалось вывести показ на выбранный экран.");
            window.PresentFullScreen(targetBounds);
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

    public void CancelOrEnd()
    {
        if (!controller.CancelPendingStart(Owner))
            End();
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
        Presenter.Close();
    }
}

internal sealed class AudienceWindow : Window
{
    private const int MacMainMenuWindowLevel = 8;
    private readonly Image image = UiElements.Preview();
    private WindowsAudienceLayer? windowsLayer;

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
        Closed += (_, _) =>
        {
            windowsLayer?.Dispose();
            image.SetFrame(null);
        };
    }

    public void SetFrame(PageFrame frame) => image.SetFrame(frame);

    public void PresentFullScreen(PixelRect bounds)
    {
        // The borderless macOS window already fills its display. Native fullscreen creates a Space
        // and may move it to a different display while another app is in fullscreen.
        if (OperatingSystem.IsMacOS())
        {
            if (TryGetPlatformHandle() is { HandleDescriptor: "NSWindow" } macWindow)
            {
                SetMacWindowLevel(macWindow.Handle, RegisterMacSelector("setLevel:"), (nint)(CGWindowLevelForKey(MacMainMenuWindowLevel) + 1));
                OrderMacWindowFront(macWindow.Handle, RegisterMacSelector("orderFrontRegardless"));
            }
            return;
        }
        WindowState = WindowState.FullScreen;
        if (OperatingSystem.IsWindows())
        {
            if (TryGetPlatformHandle() is not { HandleDescriptor: "HWND" } handle)
                throw new InvalidOperationException("Не удалось получить окно показа на экране зрителей.");
            windowsLayer = new WindowsAudienceLayer(handle.Handle, bounds);
        }
    }

    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static extern int CGWindowLevelForKey(int key);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "sel_registerName")]
    private static extern IntPtr RegisterMacSelector(string name);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void SetMacWindowLevel(IntPtr window, IntPtr selector, nint level);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void OrderMacWindowFront(IntPtr window, IntPtr selector);
}
