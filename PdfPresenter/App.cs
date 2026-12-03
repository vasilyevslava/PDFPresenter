using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using PdfPresenter.Pdf;
using PdfPresenter.Ui;

namespace PdfPresenter;

public sealed class App : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Light;
        var theme = new FluentTheme();
        theme.Palettes[ThemeVariant.Light] = new ColorPaletteResources { Accent = Color.Parse(UiElements.LightAccent) };
        theme.Palettes[ThemeVariant.Dark] = new ColorPaletteResources { Accent = Color.Parse(UiElements.PresenterAccent) };
        Styles.Add(theme);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var workspace = new Workspace();
            desktop.ShutdownMode = OperatingSystem.IsMacOS()
                ? ShutdownMode.OnExplicitShutdown
                : ShutdownMode.OnLastWindowClose;
            desktop.Exit += (_, _) => workspace.Dispose();
            if (this.TryGetFeature<IActivatableLifetime>() is { } lifetime)
            {
                lifetime.Activated += (_, args) =>
                {
                    if (args is FileActivatedEventArgs files)
                        workspace.Activate(files.Files.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray());
                    else if (args.Kind == ActivationKind.Reopen && workspace.IsEmpty)
                        workspace.Activate(Array.Empty<string>());
                };
            }

            if (OperatingSystem.IsMacOS())
            {
                var quit = new NativeMenuItem("Завершить PDFPresenter");
                quit.Click += (_, _) => desktop.Shutdown();
                NativeMenu.SetMenu(this, new NativeMenu { Items = { quit } });
            }

            if (Program.Activation is { } activation)
                _ = activation.ListenAsync(paths => Dispatcher.UIThread.Post(() => workspace.Activate(paths)));

            Dispatcher.UIThread.Post(() => workspace.Activate(desktop.Args ?? Array.Empty<string>()));
        }
        base.OnFrameworkInitializationCompleted();
    }
}

internal static class DocumentPath
{
    public static bool TryGetFullPath(string path, out string fullPath)
    {
        try
        {
            fullPath = Path.GetFullPath(path);
            return true;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            fullPath = string.Empty;
            return false;
        }
    }
}

internal sealed class Workspace : IDisposable
{
    private readonly Dictionary<string, DocumentWindow> documents = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly List<DocumentWindow> windows = new();
    private Size? documentSize;

    public RenderService Renderer { get; } = new();
    public ShowController Show { get; }
    public Screen? PreferredAudienceScreen { get; set; }
    public bool IsEmpty => windows.Count == 0;

    public Workspace() => Show = new ShowController(Renderer);

    public void Activate(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            (windows.LastOrDefault() ?? CreateWindow()).BringForward();
            return;
        }

        foreach (var path in paths)
            Open(path);
    }

    private void Open(string path)
    {
        if (!DocumentPath.TryGetFullPath(path, out var fullPath))
        {
            (windows.LastOrDefault() ?? CreateWindow()).SetStatus("Не удалось прочитать путь к PDF.");
            return;
        }

        try
        {
            fullPath = File.ResolveLinkTarget(fullPath, returnFinalTarget: true)?.FullName ?? fullPath;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Opening the file below reports the error in its document window.
        }

        if (documents.TryGetValue(fullPath, out var existing))
        {
            existing.BringForward();
            return;
        }

        var window = windows.FirstOrDefault(candidate => candidate.CanOpen) ?? CreateWindow();
        documents.Add(fullPath, window);
        _ = window.LoadAsync(fullPath);
        window.BringForward();
    }

    private DocumentWindow CreateWindow()
    {
        var window = new DocumentWindow(this, documentSize);
        window.Resized += (_, args) =>
        {
            if (window.IsVisible && UiElements.IsNormalResize(window, args))
                documentSize = args.ClientSize;
        };
        windows.Add(window);
        window.Show();
        return window;
    }

    public void Forget(string path, DocumentWindow window)
    {
        if (documents.TryGetValue(path, out var registered) && registered == window)
            documents.Remove(path);
    }

    public void WindowClosed(DocumentWindow window)
    {
        Show.OwnerClosed(window);
        windows.Remove(window);
    }

    public void Dispose()
    {
        Show.Dispose();
        Renderer.Dispose();
    }
}
