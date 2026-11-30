namespace PdfPresenter.Pdf;

internal enum RenderPriority { Show, Preview, Nearby, Thumbnail }

internal sealed class RenderService : IDisposable
{
    private const long CacheLimit = 192L * 1024 * 1024;
    private readonly object gate = new();
    private readonly PriorityQueue<Action, (int Priority, long Order)> jobs = new();
    private readonly Dictionary<RenderKey, LinkedListNode<CacheEntry>> cached = new();
    private readonly LinkedList<CacheEntry> recentlyUsed = new();
    private readonly HashSet<PdfDocument> documents = new();
    private readonly Thread worker;
    private long cacheBytes;
    private long order;
    private bool stopping;
    private Exception? initializationError;

    public RenderService()
    {
        worker = new Thread(Run) { IsBackground = true, Name = "PDFium" };
        worker.Start();
    }

    public Task<PdfDocument> OpenAsync(string path) => Enqueue(() =>
    {
        var document = new PdfDocument(path);
        documents.Add(document);
        return document;
    }, RenderPriority.Preview);

    public Task<PageFrame> RenderAsync(PdfDocument document, int page, int width, int height,
        RenderPriority priority, CancellationToken cancellation = default) => Enqueue(() =>
    {
        if (!documents.Contains(document))
            throw new ObjectDisposedException(nameof(PdfDocument));
        var key = new RenderKey(document, page, Math.Clamp(width, 1, 4096), Math.Clamp(height, 1, 4096));
        if (cached.TryGetValue(key, out var node))
        {
            recentlyUsed.Remove(node);
            recentlyUsed.AddFirst(node);
            return node.Value.Frame;
        }

        var frame = document.Render(page, key.Width, key.Height);
        var entry = new CacheEntry(key, frame);
        cached.Add(key, recentlyUsed.AddFirst(entry));
        cacheBytes += frame.Pixels.LongLength;
        while (cacheBytes > CacheLimit)
            Evict(recentlyUsed.Last!);
        return frame;
    }, priority, cancellation);

    public Task CloseAsync(PdfDocument document) => Enqueue(() =>
    {
        for (var node = recentlyUsed.First; node is not null;)
        {
            var next = node.Next;
            if (node.Value.Key.Document == document)
                Evict(node);
            node = next;
        }
        if (documents.Remove(document))
            document.Dispose();
        return true;
    }, RenderPriority.Preview);

    private void Evict(LinkedListNode<CacheEntry> node)
    {
        cached.Remove(node.Value.Key);
        recentlyUsed.Remove(node);
        cacheBytes -= node.Value.Frame.Pixels.LongLength;
    }

    private Task<T> Enqueue<T>(Func<T> operation, RenderPriority priority, CancellationToken cancellation = default)
    {
        if (cancellation.IsCancellationRequested)
            return Task.FromCanceled<T>(cancellation);
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (stopping)
                return Task.FromException<T>(new ObjectDisposedException(nameof(RenderService)));
            jobs.Enqueue(() =>
            {
                if (cancellation.IsCancellationRequested)
                {
                    result.TrySetCanceled(cancellation);
                    return;
                }

                try
                {
                    if (initializationError is not null)
                        throw new InvalidOperationException("Не удалось запустить модуль чтения PDF.", initializationError);
                    result.SetResult(operation());
                }
                catch (Exception error)
                {
                    result.SetException(error);
                }
            }, ((int)priority, order++));
            Monitor.Pulse(gate);
        }
        return result.Task;
    }

    private void Run()
    {
        try { PdfDocument.Pdfium.FPDF_InitLibrary(); }
        catch (Exception error) { initializationError = error; }

        while (true)
        {
            Action job;
            lock (gate)
            {
                while (jobs.Count == 0 && !stopping)
                    Monitor.Wait(gate);
                if (jobs.Count == 0)
                    break;
                job = jobs.Dequeue();
            }
            job();
        }

        foreach (var document in documents)
            document.Dispose();
        if (initializationError is null)
            PdfDocument.Pdfium.FPDF_DestroyLibrary();
    }

    public void Dispose()
    {
        lock (gate)
        {
            stopping = true;
            Monitor.Pulse(gate);
        }
    }

    private readonly record struct RenderKey(PdfDocument Document, int Page, int Width, int Height);
    private sealed record CacheEntry(RenderKey Key, PageFrame Frame);
}
