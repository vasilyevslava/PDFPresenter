using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;

// Windows APIs come from System32. PDFium resolves its own absolute path.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace PdfPresenter;

internal static class Program
{
    public static WindowsActivation? Activation { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows())
            return Start(args);

        args = args.Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => DocumentPath.TryGetFullPath(path, out var fullPath) ? fullPath : string.Empty)
            .ToArray();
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
    private const int MaxRequestLength = 256 * 1024;
    private const int MaxPaths = 256;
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
        if (paths.Length > MaxPaths)
            return false;
        var request = JsonSerializer.Serialize(paths);
        if (request.Length > MaxRequestLength)
            return false;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            using var client = new NamedPipeClientStream(".", channel, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            client.ConnectAsync(timeout.Token).GetAwaiter().GetResult();
            using var output = new StreamWriter(client, leaveOpen: true) { AutoFlush = true };
            using var input = new StreamReader(client, leaveOpen: true);
            if (!uint.TryParse(ReadLineAsync(input, 16, timeout.Token).GetAwaiter().GetResult(),
                    NumberStyles.None, CultureInfo.InvariantCulture, out uint processId))
                return false;
            AllowSetForegroundWindow(processId);
            output.WriteLineAsync(request.AsMemory(), timeout.Token).GetAwaiter().GetResult();
            return ReadLineAsync(input, 16, timeout.Token).GetAwaiter().GetResult() == "OK";
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            Trace.TraceError("PDFPresenter activation failed: {0}", error.GetType().Name);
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
                if (await ReadLineAsync(input, MaxRequestLength, timeout.Token).ConfigureAwait(false) is { } line &&
                    JsonSerializer.Deserialize<string[]>(line) is { Length: <= MaxPaths } paths &&
                    Array.TrueForAll(paths, path => path is not null))
                {
                    activated(paths);
                    await output.WriteLineAsync("OK".AsMemory(), timeout.Token).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is IOException or JsonException or OperationCanceledException)
            {
                if (!token.IsCancellationRequested)
                    Trace.TraceWarning("PDFPresenter activation rejected: {0}", error.GetType().Name);
            }
        }
    }

    private static async Task<string?> ReadLineAsync(StreamReader reader, int limit, CancellationToken token)
    {
        var line = new StringBuilder();
        var buffer = new char[Math.Min(limit + 2, 4096)];
        while (true)
        {
            var count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (count == 0)
                return null;

            var newline = Array.IndexOf(buffer, '\n', 0, count);
            var length = newline < 0 ? count : newline;
            if (line.Length + length > limit + 1)
                return null;

            line.Append(buffer, 0, length);
            if (newline >= 0)
            {
                if (line.Length > 0 && line[^1] == '\r')
                    line.Length--;
                return line.Length <= limit ? line.ToString() : null;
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
