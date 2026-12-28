using HelixExplorer.Localization;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace HelixExplorer.Services;

internal sealed record PdfRenderedPage(byte[] Png, int PageCount);

internal static class PdfPageRenderer
{
    private const string Library = "pdfium";
    private const int MaximumPages = 2_000;
    private const int BgraFormat = 4;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static bool _initialised;

    public static PdfRenderedPage Render(byte[] bytes, int index, int maximumEdge, CancellationToken cancellationToken)
    {
        Gate.Wait(cancellationToken);
        try
        {
            // PDFium's public API is not thread-safe, including its process-wide initialisation.
            if (!_initialised)
            {
                FPDF_InitLibrary();
                _initialised = true;
            }

            var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                var document = FPDF_LoadMemDocument64(pin.AddrOfPinnedObject(), (nuint)bytes.Length, 0);
                if (document == 0)
                    throw new InvalidDataException(UiStrings.Get("ThePDFIsProtectedOrCouldNotBe"));
                try
                {
                    if (FPDF_GetSecurityHandlerRevision(document) >= 0)
                        throw new InvalidDataException(UiStrings.Get("ThePDFIsEncrypted"));

                    var count = FPDF_GetPageCount(document);
                    if (count <= 0 || count > MaximumPages || (uint)index >= count)
                        throw new InvalidDataException(UiStrings.Get("ThePDFExceedsThePageLimitOrHas"));

                    var page = FPDF_LoadPage(document, index);
                    if (page == 0)
                        throw new InvalidDataException(UiStrings.Get("ThePDFPageCouldNotBeRead"));
                    try
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var width = FPDF_GetPageWidthF(page);
                        var height = FPDF_GetPageHeightF(page);
                        if (!float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0)
                            throw new InvalidDataException(UiStrings.Get("ThePDFHasInvalidPageDimensions"));

                        var scale = maximumEdge / Math.Max(width, height);
                        var pixelWidth = Math.Clamp((int)MathF.Round(width * scale), 1, maximumEdge);
                        var pixelHeight = Math.Clamp((int)MathF.Round(height * scale), 1, maximumEdge);
                        using var bitmap = new SKBitmap(pixelWidth, pixelHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
                        var nativeBitmap = FPDFBitmap_CreateEx(pixelWidth, pixelHeight, BgraFormat, bitmap.GetPixels(), bitmap.RowBytes);
                        if (nativeBitmap == 0)
                            throw new InvalidDataException(UiStrings.Get("ThePDFPageCouldNotBeRendered"));
                        try
                        {
                            if (FPDFBitmap_FillRect(nativeBitmap, 0, 0, pixelWidth, pixelHeight, 0xFFFFFFFF) == 0)
                                throw new InvalidDataException(UiStrings.Get("ThePDFPageBackgroundCouldNotBeRendered"));
                            // Render static page content only. Do not initialise form-fill, JavaScript or action handlers.
                            FPDF_RenderPageBitmap(nativeBitmap, page, 0, 0, pixelWidth, pixelHeight, 0, 0);
                            cancellationToken.ThrowIfCancellationRequested();
                            using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                            return new PdfRenderedPage(encoded.ToArray(), count);
                        }
                        finally
                        {
                            FPDFBitmap_Destroy(nativeBitmap);
                        }
                    }
                    finally
                    {
                        FPDF_ClosePage(page);
                    }
                }
                finally
                {
                    FPDF_CloseDocument(document);
                }
            }
            finally
            {
                pin.Free();
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void FPDF_InitLibrary();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint FPDF_LoadMemDocument64(nint data, nuint size, nint password);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int FPDF_GetSecurityHandlerRevision(nint document);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int FPDF_GetPageCount(nint document);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint FPDF_LoadPage(nint document, int index);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern float FPDF_GetPageWidthF(nint page);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern float FPDF_GetPageHeightF(nint page);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint FPDFBitmap_CreateEx(int width, int height, int format, nint buffer, int stride);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, uint colour);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void FPDF_RenderPageBitmap(nint bitmap, nint page, int left, int top, int width, int height, int rotate, int flags);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void FPDFBitmap_Destroy(nint bitmap);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void FPDF_ClosePage(nint page);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void FPDF_CloseDocument(nint document);
}
