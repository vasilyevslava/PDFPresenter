using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace PdfPresenter.Pdf;

internal sealed unsafe class PdfDocument : IDisposable
{
    private readonly MemoryMappedFile mapping;
    private readonly MemoryMappedViewAccessor view;
    private readonly IntPtr document;

    public int PageCount { get; }

    public PdfDocument(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length == 0)
            throw new InvalidDataException("PDF-файл пуст.");

        mapping = MemoryMappedFile.CreateFromFile(stream, null, 0, MemoryMappedFileAccess.Read,
            HandleInheritability.None, leaveOpen: true);
        try
        {
            view = mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            byte* address = null;
            try
            {
                view.SafeMemoryMappedViewHandle.AcquirePointer(ref address);
                document = Pdfium.FPDF_LoadMemDocument64(address + view.PointerOffset, (nuint)stream.Length, IntPtr.Zero);
                if (document == IntPtr.Zero)
                    throw new InvalidDataException(Pdfium.FPDF_GetLastError() == 4
                        ? "Этот PDF защищён паролем."
                        : "Не удалось прочитать PDF. Проверьте, что файл открывается в другом просмотрщике.");
                PageCount = Pdfium.FPDF_GetPageCount(document);
                if (PageCount <= 0)
                    throw new InvalidDataException("В PDF нет страниц.");
            }
            catch
            {
                if (document != IntPtr.Zero)
                    Pdfium.FPDF_CloseDocument(document);
                if (address != null)
                    view.SafeMemoryMappedViewHandle.ReleasePointer();
                view.Dispose();
                throw;
            }
        }
        catch
        {
            mapping.Dispose();
            throw;
        }
    }

    public PageFrame Render(int index, int maxWidth, int maxHeight)
    {
        var page = Pdfium.FPDF_LoadPage(document, index);
        if (page == IntPtr.Zero)
            throw new InvalidDataException($"Не удалось прочитать страницу {index + 1}.");

        try
        {
            double pageWidth = Pdfium.FPDF_GetPageWidthF(page);
            double pageHeight = Pdfium.FPDF_GetPageHeightF(page);
            if (!double.IsFinite(pageWidth) || !double.IsFinite(pageHeight) || pageWidth <= 0 || pageHeight <= 0)
                throw new InvalidDataException($"Недопустимый размер страницы {index + 1}.");

            var scale = Math.Min(maxWidth / pageWidth, maxHeight / pageHeight);
            int width = Math.Clamp((int)Math.Round(pageWidth * scale), 1, maxWidth);
            int height = Math.Clamp((int)Math.Round(pageHeight * scale), 1, maxHeight);
            int stride = width * 4;
            var pixels = new byte[stride * height];
            fixed (byte* address = pixels)
            {
                const int bgrx = 3;
                var bitmap = Pdfium.FPDFBitmap_CreateEx(width, height, bgrx, address, stride);
                if (bitmap == IntPtr.Zero)
                    throw new InvalidDataException("Не удалось подготовить изображение страницы.");

                try
                {
                    Pdfium.FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xffffffff);
                    const int renderAnnotations = 0x01;
                    Pdfium.FPDF_RenderPageBitmap(bitmap, page, 0, 0, width, height, 0, renderAnnotations);
                }
                finally
                {
                    Pdfium.FPDFBitmap_Destroy(bitmap);
                }
            }

            return new PageFrame(width, height, pixels);
        }
        finally
        {
            Pdfium.FPDF_ClosePage(page);
        }
    }

    public void Dispose()
    {
        Pdfium.FPDF_CloseDocument(document);
        view.SafeMemoryMappedViewHandle.ReleasePointer();
        view.Dispose();
        mapping.Dispose();
    }

    internal static class Pdfium
    {
        private const string Library = "pdfium";

        static Pdfium() => NativeLibrary.SetDllImportResolver(typeof(Pdfium).Assembly, ResolveLibrary);

        private static IntPtr ResolveLibrary(string name, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath)
        {
            if (name != Library)
                return IntPtr.Zero;

            var filename = OperatingSystem.IsWindows() ? "pdfium.dll" : "libpdfium.dylib";
            var applicationDirectory = AppContext.BaseDirectory;
            var publishedLibrary = Path.Combine(applicationDirectory, filename);
            if (File.Exists(publishedLibrary))
                return NativeLibrary.Load(publishedLibrary);

            var developmentLibrary = Path.Combine(applicationDirectory, "runtimes",
                RuntimeInformation.RuntimeIdentifier, "native", filename);
            if (File.Exists(developmentLibrary))
                return NativeLibrary.Load(developmentLibrary);

            // The .NET host supplies the extraction directory for single-file builds.
            if (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") is string searchDirectories)
            {
                foreach (var directory in searchDirectories.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!Path.IsPathFullyQualified(directory))
                        continue;
                    var bundledLibrary = Path.Combine(directory, filename);
                    if (File.Exists(bundledLibrary))
                        return NativeLibrary.Load(bundledLibrary);
                }
            }

            throw new DllNotFoundException("PDFium was not found in the application or .NET bundle directories.");
        }

        [DllImport(Library)] public static extern void FPDF_InitLibrary();
        [DllImport(Library)] public static extern void FPDF_DestroyLibrary();
        [DllImport(Library)] public static extern IntPtr FPDF_LoadMemDocument64(byte* data, nuint size, IntPtr password);
        [DllImport(Library)] public static extern uint FPDF_GetLastError();
        [DllImport(Library)] public static extern int FPDF_GetPageCount(IntPtr document);
        [DllImport(Library)] public static extern void FPDF_CloseDocument(IntPtr document);
        [DllImport(Library)] public static extern IntPtr FPDF_LoadPage(IntPtr document, int index);
        [DllImport(Library)] public static extern void FPDF_ClosePage(IntPtr page);
        [DllImport(Library)] public static extern float FPDF_GetPageWidthF(IntPtr page);
        [DllImport(Library)] public static extern float FPDF_GetPageHeightF(IntPtr page);
        [DllImport(Library)] public static extern IntPtr FPDFBitmap_CreateEx(int width, int height, int format, byte* pixels, int stride);
        [DllImport(Library)] public static extern int FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);
        [DllImport(Library)] public static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int x, int y, int width, int height, int rotate, int flags);
        [DllImport(Library)] public static extern void FPDFBitmap_Destroy(IntPtr bitmap);
    }
}

internal sealed record PageFrame(int Width, int Height, byte[] Pixels);
