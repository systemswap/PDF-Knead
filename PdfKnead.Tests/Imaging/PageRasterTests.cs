using System.Buffers.Binary;
using System.Text;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Rendering;
using PdfKnead.Tests.Pdf;

namespace PdfKnead.Tests.Imaging;

/// <summary>The raster of a page for the tools that count pixels (<see cref="PageRaster"/>, the command „raster“).</summary>
public sealed class PageRasterTests
{
    /// <summary>
    /// The raster is the page as the renderer draws it, at a resolution the export does not take (50 dpi; the export draws 72 dpi at
    /// least): the size of the device, every pixel the renderer's, colour type 2 at 8 bits with nothing but IHDR, IDAT and IEND — on a page
    /// of three colours, which the export writes as a palette image (docs/FEHLERGEDAECHTNIS.md, No. 1491; ISO/IEC 15948, 11.2.2).
    /// </summary>
    [Fact]
    public void Raster_AtFiftyDpi_IsThePixelsOfTheRenderer_WithoutProfileResolutionOrPalette()
    {
        using var doc = PdfDocument.Open(ImageInfoTests.OnePage(
            "1 0 0 rg 100 600 200 100 re f 0 0 1 rg 100 400 200 100 re f 0.5 w 0 g 50 50 m 500 700 l S"));
        using var written = new MemoryStream();
        var size = PageRaster.WritePng(doc, 0, 50, written);
        var file = written.ToArray();

        var page = doc.Pages[0];
        Assert.Equal(PageGeometry.DeviceSize(page, 50 / 72.0), size);
        Assert.Equal(new[] { "IHDR", "IDAT", "IEND" }, Chunks(file).Select(c => c.Type));
        var header = Chunks(file)[0].Body;
        Assert.Equal(((byte)8, (byte)2), (header[8], header[9]));

        var png = PngDecoder.Decode(file, complete: true);
        Assert.Equal(size, (png.Width, png.Height));
        using var drawn = SkiaRenderer.RenderPage(PageInterpreter.Build(doc, page), doc, page, 50 / 72.0, new ImageCache());
        for (var y = 0; y < png.Height; y++)
            for (var x = 0; x < png.Width; x++)
            {
                var colour = drawn.GetPixel(x, y);
                var at = (y * png.Width + x) * 4;
                Assert.Equal((colour.Red, colour.Green, colour.Blue), (png.Pixels[at], png.Pixels[at + 1], png.Pixels[at + 2]));
            }
    }

    /// <summary>
    /// A resolution below one pixel per inch or above <see cref="PdfLimits.MaxPageImageDpi"/>, and a page that does not exist, are
    /// refused before anything is written.
    /// </summary>
    [Theory]
    [InlineData(0, 0.5)]
    [InlineData(0, PdfLimits.MaxPageImageDpi + 1)]
    [InlineData(0, double.NaN)]
    [InlineData(1, 50)]
    [InlineData(-1, 50)]
    public void Raster_OutOfRange_Refused(int pageIndex, double dpi)
    {
        using var doc = PdfDocument.Open(ImageInfoTests.OnePage("0 g 100 100 200 200 re f"));
        using var written = new MemoryStream();
        Assert.Throws<ArgumentOutOfRangeException>(() => PageRaster.WritePng(doc, pageIndex, dpi, written));
        Assert.Equal(0, written.Length);
    }

    private static List<(string Type, byte[] Body)> Chunks(byte[] file)
    {
        var list = new List<(string, byte[])>();
        for (var at = 8; at + 12 <= file.Length;)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            list.Add((Encoding.ASCII.GetString(file, at + 4, 4), file[(at + 8)..(at + 8 + length)]));
            at += 12 + length;
        }
        return list;
    }
}
