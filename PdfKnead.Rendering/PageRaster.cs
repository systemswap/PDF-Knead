using System.IO.Compression;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;

namespace PdfKnead.Rendering;

/// <summary>
/// A page as the renderer draws it on the screen, as a plain PNG at any resolution: a measuring aid for the tools that count the pixels of
/// a page (the command „raster“), which need the same pixels at every resolution and from every version of the program. The image a user
/// saves is written by <see cref="RasterExport"/>: between 72 and <see cref="PdfLimits.MaxPageImageDpi"/> dpi, with the profile of the
/// rendering, the resolution and, for few colours, a palette (docs/FEHLERGEDAECHTNIS.md, Nos. 1474 and 1491).
/// </summary>
public static class PageRaster
{
    /// <summary>
    /// Draws one page and writes it as a PNG of colour type 2 at 8 bits (ISO/IEC 15948, 11.2.2, Table 11.1) with no chunk but IHDR, IDAT
    /// and IEND — no profile, resolution or palette, so a reader gets the pixels of the renderer and nothing else. The data is packed
    /// fast rather than small: the tools draw thousands of pages.
    /// </summary>
    /// <param name="doc">The document.</param>
    /// <param name="pageIndex">The page, counted from 0.</param>
    /// <param name="dpi">Pixels per inch, from 1 to <see cref="PdfLimits.MaxPageImageDpi"/>.</param>
    /// <param name="output">Where the file goes.</param>
    /// <param name="cancel">Cancels the drawing.</param>
    /// <returns>The size of the image in pixels.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The page does not exist or the resolution is out of range.</exception>
    public static (int Width, int Height) WritePng(PdfDocument doc, int pageIndex, double dpi, Stream output, CancellationToken cancel = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pageIndex, doc.PageCount);
        if (!(dpi >= 1 && dpi <= PdfLimits.MaxPageImageDpi)) throw new ArgumentOutOfRangeException(nameof(dpi));
        var page = doc.Pages[pageIndex];
        var images = new ImageCache();
        try
        {
            var list = PageInterpreter.Build(doc, page, cancel);
            using var raster = new PageImageWriter.BitmapRaster(SkiaRenderer.RenderPage(list, doc, page, dpi / 72, images, cancel), dpi);
            PngEncoder.Encode(raster.Width, raster.Height, 8, PngColorType.Rgb, (y, line) => raster.Line(y).CopyTo(line), output,
                level: CompressionLevel.Fastest);
            return (raster.Width, raster.Height);
        }
        finally
        {
            images.Clear();
        }
    }
}
