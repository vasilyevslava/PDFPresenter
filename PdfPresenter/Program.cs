using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;

namespace PdfPresenter;

internal static class Program
{
    public static WindowsActivation? Activation { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows())
            return Start(args);

        args = args.Where(path => !string.IsNullOrWhiteSpace(path)).Select(Path.GetFullPath).ToArray();
        using var activation = new WindowsActivation();
        if (!activation.Acquire())
        {
            if (activation.Forward(args))
                return 0;
            if (!activation.Acquire())
                return 1;
        }

        Activation = activation;
        return Start(args);
    }

    private static int Start(string[] args)
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect();
        if (OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
        {
            // Software rendering avoids display-driver stalls during startup on Windows ARM64 in Parallels.
            builder.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] });
        }
        return builder.StartWithClassicDesktopLifetime(args);
    }
}

internal sealed class WindowsActivation : IDisposable
{
    private readonly string channel;
    private readonly Mutex instance;
    private readonly CancellationTokenSource shutdown = new();
    private bool ownsInstance;

    public WindowsActivation()
    {
        var identity = Encoding.UTF8.GetBytes($"{Environment.UserDomainName}\\{Environment.UserName}");
        var user = Convert.ToHexString(SHA256.HashData(identity));
        channel = $"PDFPresenter.{Process.GetCurrentProcess().SessionId}.{user}";
        instance = new Mutex(false, $"Local\\{channel}");
    }

    public bool Acquire()
    {
        try { ownsInstance = instance.WaitOne(0); }
        catch (AbandonedMutexException) { ownsInstance = true; }
        return ownsInstance;
    }

    public bool Forward(string[] paths)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            using var client = new NamedPipeClientStream(".", channel, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            client.ConnectAsync(timeout.Token).GetAwaiter().GetResult();
            using var output = new StreamWriter(client, leaveOpen: true) { AutoFlush = true };
            using var input = new StreamReader(client, leaveOpen: true);
            if (!uint.TryParse(input.ReadLineAsync(timeout.Token).AsTask().GetAwaiter().GetResult(),
                    NumberStyles.None, CultureInfo.InvariantCulture, out uint processId))
                return false;
            AllowSetForegroundWindow(processId);
            output.WriteLineAsync(JsonSerializer.Serialize(paths).AsMemory(), timeout.Token).GetAwaiter().GetResult();
            return input.ReadLineAsync(timeout.Token).AsTask().GetAwaiter().GetResult() == "OK";
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            Trace.TraceError(error.ToString());
            return false;
        }
    }

    public async Task ListenAsync(Action<string[]> activated)
    {
        var token = shutdown.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(channel, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                using var input = new StreamReader(pipe, leaveOpen: true);
                using var output = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                await output.WriteLineAsync(Environment.ProcessId.ToString(CultureInfo.InvariantCulture).AsMemory(),
                    timeout.Token).ConfigureAwait(false);
                if (await input.ReadLineAsync(timeout.Token).ConfigureAwait(false) is { } line &&
                    JsonSerializer.Deserialize<string[]>(line) is { } paths)
                {
                    activated(paths);
                    await output.WriteLineAsync("OK".AsMemory(), timeout.Token).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is IOException or JsonException or OperationCanceledException)
            {
                if (!token.IsCancellationRequested)
                    Trace.TraceWarning(error.ToString());
            }
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);

    public void Dispose()
    {
        shutdown.Cancel();
        if (ownsInstance)
            instance.ReleaseMutex();
        instance.Dispose();
        shutdown.Dispose();
    }
}
