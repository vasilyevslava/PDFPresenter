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
    private Size? presenterSize;
    private PixelPoint? presenterPosition;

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

            var session = new ShowSession(this, renderer, owner, document, page, presenterSize);
            try
            {
                session.Start(screen, frame, presenterPosition,
                    current?.Presenter.WindowState == WindowState.Minimized);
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
            RememberPresenterPosition(session);
            if (session.Presenter.WindowState == WindowState.Normal && session.Presenter.ClientSize is { Width: > 0, Height: > 0 } size)
                presenterSize = size;
            session.Presenter.PositionChanged += (_, _) => RememberPresenterPosition(session);
            session.Presenter.Resized += (_, args) =>
            {
                if (current == session && UiElements.IsNormalResize(session.Presenter, args))
                    presenterSize = args.ClientSize;
            };
            previous?.Dispose();
            session.FocusShow();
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

    private void RememberPresenterPosition(ShowSession session)
    {
        if (current == session && session.Presenter.WindowState == WindowState.Normal)
            presenterPosition = session.Presenter.Position;
    }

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
    private bool disposed;
    private bool screenEventsAttached;
    private bool sharedScreen;
    private bool loop;

    public DocumentWindow Owner { get; }
    public PresenterWindow Presenter { get; }
    public int PageCount => document.PageCount;
    public int CurrentPage { get; private set; }
    public int RequestedPage { get; private set; }
    public bool IsPaused => audience is null;
    public ShowSession(ShowController controller, RenderService renderer, DocumentWindow owner,
        PdfDocument document, int page, Size? rememberedSize = null)
    {
        this.controller = controller;
        this.renderer = renderer;
        this.document = document;
        Owner = owner;
        CurrentPage = RequestedPage = page;
        screens = owner.Screens;
        Presenter = new PresenterWindow(this);
        if (rememberedSize is { } size)
        {
            Presenter.Width = size.Width;
            Presenter.Height = size.Height;
        }
        timer.Tick += (_, _) => Presenter.SetTime(elapsed.Elapsed);
    }

    public void Start(Screen screen, PageFrame frame, PixelPoint? rememberedPosition = null, bool minimized = false)
    {
        PlacePresenter(screen, Owner, rememberedPosition);
        OpenAudience(screen, frame);
        Presenter.ShowActivated = !sharedScreen && !minimized;
        Presenter.SetRecovery(false);
        Presenter.SetCurrent(CurrentPage, PageCount, frame);
        Presenter.Show();
        if (minimized)
            Presenter.WindowState = WindowState.Minimized;
        screens.Changed += ScreensChanged;
        screenEventsAttached = true;
        elapsed.Start();
        timer.Start();
        _ = WarmAsync(ResetTurn());
    }

    private void PlacePresenter(Screen audienceScreen, Window reference, PixelPoint? rememberedPosition = null)
    {
        if (rememberedPosition is { } position)
        {
            // Use a point just inside the title bar so a partly off-screen window can keep its position.
            var titlePoint = new PixelPoint(position.X + 24, position.Y + 12);
            var rememberedDisplay = screens.All.FirstOrDefault(candidate => candidate.Bounds.Contains(titlePoint));
            if (rememberedDisplay is not null)
            {
                sharedScreen = rememberedDisplay.Equals(audienceScreen);
                Presenter.Position = position;
                return;
            }
        }

        var home = screens.ScreenFromWindow(reference) ?? screens.Primary;
        var display = home is not null && !home.Equals(audienceScreen) ? home
            : screens.All.FirstOrDefault(candidate => !candidate.Equals(audienceScreen)) ?? audienceScreen;
        sharedScreen = display.Equals(audienceScreen);
        if (reference == Presenter && home?.Equals(display) == true)
            return;

        var area = display.WorkingArea;
        var size = Presenter.IsVisible ? Presenter.ClientSize : new Size(Presenter.Width, Presenter.Height);
        Presenter.Width = Math.Max(Presenter.MinWidth, Math.Min(size.Width, area.Width / display.Scaling));
        Presenter.Height = Math.Max(Presenter.MinHeight, Math.Min(size.Height, area.Height / display.Scaling));
        Presenter.Position = new PixelPoint(
            area.X + Math.Max(0, (int)(area.Width - Presenter.Width * display.Scaling) / 2),
            area.Y + Math.Max(0, (int)(area.Height - Presenter.Height * display.Scaling) / 2));
    }

    public void FocusShow()
    {
        if (sharedScreen)
            audience?.Activate();
        else if (Presenter.WindowState != WindowState.Minimized)
            Presenter.BringForward();
    }

    public bool SwitchShowWindow()
    {
        if (!sharedScreen || audience is null)
            return false;
        if (Presenter.IsActive)
        {
            audience.SetPresentationLayer(true);
            audience.Activate();
        }
        else
        {
            audience.SetPresentationLayer(false);
            Presenter.BringForward();
        }
        return true;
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

    public int? NextPage(int page)
    {
        if (page + 1 < PageCount)
            return page + 1;
        return loop && PageCount > 1 ? 0 : null;
    }

    public Task MoveAsync(int offset) =>
        GoToAsync(offset > 0 ? NextPage(RequestedPage) ?? RequestedPage : RequestedPage - 1);

    public void SetLoop(bool enabled)
    {
        if (loop == enabled)
            return;
        loop = enabled;
        var page = CurrentPage;
        if (page + 1 < PageCount)
            return;
        Presenter.RefreshNext();
        if (!IsPaused && turn is { } request)
            _ = WarmAsync(request.Token);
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
            PlacePresenter(selected, Presenter);
            OpenAudience(selected, frame);
            Presenter.SetRecovery(false);
            Presenter.SetFeedback(null);
            Presenter.SetCurrent(CurrentPage, PageCount, frame);
            FocusShow();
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
            var neighbors = new List<Task>();
            if (NextPage(page) is { } following)
                neighbors.Add(ShowController.RenderAsync(renderer, document, following, screen, RenderPriority.Nearby, token));
            if (page > 0)
                neighbors.Add(ShowController.RenderAsync(renderer, document, page - 1, screen, RenderPriority.Nearby, token));
            neighbors.Add(WarmNextPreviewAsync(page, token));
            await Task.WhenAll(neighbors);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
                Trace.TraceWarning(error.ToString());
        }
    }

    private async Task WarmNextPreviewAsync(int page, CancellationToken token)
    {
        if (NextPage(page) is not { } following)
            return;
        try
        {
            var frame = await renderer.RenderAsync(document, following, 640, 480, RenderPriority.Preview, token);
            if (!token.IsCancellationRequested && CurrentPage == page && NextPage(page) == following)
                Presenter.SetNext(frame);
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
    private const int MacScreenSaverWindowLevelKey = 13;
    private const nint MacPresentationSpaces = (1 << 0) | (1 << 8);
    private readonly Image image = UiElements.Preview();
    private WindowsAudienceLayer? windowsLayer;

    public AudienceWindow(Screen screen)
    {
        Title = "PDFPresenter";
        Background = Brushes.Black;
        WindowDecorations = WindowDecorations.None;
        ShowInTaskbar = false;
        ShowActivated = false;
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
        // A borderless macOS window can cover the screen without creating a separate Space.
        if (OperatingSystem.IsMacOS())
        {
            if (TryGetPlatformHandle() is not { HandleDescriptor: "NSWindow" } macWindow)
                throw new InvalidOperationException("Не удалось получить окно показа на экране зрителей.");
            SetMacWindowValue(macWindow.Handle, RegisterMacSelector("setCollectionBehavior:"), MacPresentationSpaces);
        }
        else
        {
            WindowState = WindowState.FullScreen;
        }

        if (OperatingSystem.IsWindows())
        {
            if (TryGetPlatformHandle() is not { HandleDescriptor: "HWND" } handle)
                throw new InvalidOperationException("Не удалось получить окно показа на экране зрителей.");
            windowsLayer = new WindowsAudienceLayer(handle.Handle, bounds);
        }
        SetPresentationLayer(true);
    }

    public void SetPresentationLayer(bool raised)
    {
        if (OperatingSystem.IsMacOS())
        {
            if (TryGetPlatformHandle() is not { HandleDescriptor: "NSWindow" } macWindow)
                return;
            var level = raised ? CGWindowLevelForKey(MacScreenSaverWindowLevelKey) : 0;
            SetMacWindowValue(macWindow.Handle, RegisterMacSelector("setLevel:"), level);
            if (raised)
            {
                CoverMacDisplay(macWindow.Handle);
                OrderMacWindowFront(macWindow.Handle, RegisterMacSelector("orderFrontRegardless"));
            }
        }
        else if (windowsLayer is not null)
        {
            windowsLayer.SetRaised(raised);
        }
        else
        {
            Topmost = raised;
        }
    }

    private static void CoverMacDisplay(IntPtr window)
    {
        var screen = GetMacWindowObject(window, RegisterMacSelector("screen"));
        if (screen == IntPtr.Zero)
            throw new InvalidOperationException("Не удалось определить границы экрана зрителей.");

        // AppKit may constrain the initial window to the visible area when showing it.
        // Set the native frame to the full screen after it has moved above the menu bar.
        var frameSelector = RegisterMacSelector("frame");
        MacRect frame;
        if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
            GetMacRectX64(out frame, screen, frameSelector);
        else
            frame = GetMacRect(screen, frameSelector);
        SetMacWindowFrame(window, RegisterMacSelector("setFrame:display:"), frame, 1);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MacRect
    {
        public double X, Y, Width, Height;
    }

    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static extern int CGWindowLevelForKey(int key);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "sel_registerName")]
    private static extern IntPtr RegisterMacSelector(string name);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern IntPtr GetMacWindowObject(IntPtr window, IntPtr selector);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern MacRect GetMacRect(IntPtr window, IntPtr selector);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend_stret")]
    private static extern void GetMacRectX64(out MacRect frame, IntPtr window, IntPtr selector);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void SetMacWindowFrame(IntPtr window, IntPtr selector, MacRect frame, byte display);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void SetMacWindowValue(IntPtr window, IntPtr selector, nint value);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void OrderMacWindowFront(IntPtr window, IntPtr selector);
}
