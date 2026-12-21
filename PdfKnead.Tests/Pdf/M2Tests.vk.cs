using System.Text;
using PdfKnead.Core.Barcodes;
using PdfKnead.Core.Barcodes.Qr;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Rendering;
using PdfKnead.Tests.Ui;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, the PNG files the command line writes (packages v2, v4 and v5 of the review of M2a; ISO/IEC 15948, 4.4, 4.5.4,
/// 4.7.2, 12.2, 15.2.2): the grey image of the code search („codes“ and „code“ with „--bild“) and a page as an image („bild“). The command
/// line writes both through the methods called here; helpers have the prefix Vk.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// ISO/IEC 15948, 4.4 sentences 1–21, 4.5.4 sentences 1–7, 4.7.2 sentences 1–15 and 15.2.2 sentences 1–3 (side Schreiben): „codes … --bild“
    /// writes the whole page and „code … --bild“ the area round a point as the code search sees them, through
    /// <see cref="PageBarcodes.WritePng"/>. A made-up page with a QR code, rendered as both commands render it: each file is a PNG
    /// datastream (signature, chunks in their order with right lengths and check values, IHDR greyscale with 8 bits, the image data one
    /// zlib stream of filtered rows in one run of IDAT), and read back with the decoder it gives the grey image of the search, pure black and
    /// pure white included.
    /// </summary>
    [Fact]
    public void VkCodeSearchImage_WrittenAsTheCodeCommandsWriteIt_ConformsAndReadsBack()
    {
        var qr = QrEncoder.Encode("Lager 9, Fach 4", QrErrorCorrection.M);
        var pdf = ImageInfoTests.OnePage(BarcodeUiTests.Vector(qr, 100, 550, 3));
        using var doc = PdfDocument.Open(pdf);
        var page = doc.Pages[0];
        var list = PageInterpreter.Build(doc, page);
        var (pw, ph) = PageGeometry.DeviceSize(page, 1);
        var box = page.CropBox;
        var centre = 100 + qr.Width * 3 / 2.0;
        var whole = PageBarcodes.Render(doc, page, list, [], new ImageCache(), new RectD(box.Left, box.Bottom, box.Right, box.Top),
            Math.Min(4, Math.Sqrt(16_000_000.0 / Math.Max(1.0, (double)pw * ph))));
        var around = PageBarcodes.Render(doc, page, list, [], new ImageCache(),
            new RectD(centre - 110, 550 + qr.Height * 1.5 - 110, centre + 110, 550 + qr.Height * 1.5 + 110), 4);
        foreach (var rendered in new[] { whole, around })
        {
            var (gray, _) = Assert.IsType<(GrayImage, Matrix)>(rendered);
            using var file = new MemoryStream();
            PageBarcodes.WritePng(gray, file);
            var png = A7Conforming(file.ToArray());
            Assert.Equal((gray.Width, gray.Height, 8, 0), (png.Width, png.Height, png.Depth, png.ColourType));
            Assert.Equal(gray.Pixels, png.Raw);
            Assert.Contains((byte)0, gray.Pixels);
            Assert.Contains((byte)255, gray.Pixels);
            var decoded = PngDecoder.Decode(file.ToArray());
            Assert.Equal((gray.Width, gray.Height), (decoded.Width, decoded.Height));
            for (var i = 0; i < gray.Pixels.Length; i++)
                Assert.Equal((gray.Pixels[i], gray.Pixels[i], gray.Pixels[i], (byte)255),
                    (decoded.Pixels[i * 4], decoded.Pixels[i * 4 + 1], decoded.Pixels[i * 4 + 2], decoded.Pixels[i * 4 + 3]));
        }
    }

    /// <summary>
    /// ISO/IEC 15948, 12.2 sentences 3–5 (side Schreiben): the command „bild“ writes a page as the PNG „Export als Bild“ writes, through
    /// <see cref="RasterExport.WriteImage"/> — the profile of the rendering as iCCP, the resolution in pHYs, a palette image for few
    /// colours (S-B B72; docs/FEHLERGEDAECHTNIS.md, No. 1474). A page of many colours, one of three colours and one only in grey: the file
    /// is byte for byte the one <see cref="RasterExport.WriteImages"/> writes for the same page.
    /// </summary>
    [Theory]
    [InlineData("viele")]
    [InlineData("drei")]
    [InlineData("grau")]
    public void VkPageAsImage_TheCommandWritesThePngOfTheExport(string kind)
    {
        var content = new StringBuilder();
        switch (kind)
        {
            case "viele":
                for (var i = 0; i < 400; i++)
                    content.Append(FormattableString.Invariant($"{i % 20 / 19.0:0.###} {i / 20 / 19.0:0.###} 0.4 rg {50 + i % 20 * 20} {300 + i / 20 * 20} 20 20 re f\n"));
                break;
            case "drei":
                content.Append("1 0 0 rg 100 600 200 100 re f 0 0 1 rg 100 400 200 100 re f");
                break;
            default:
                content.Append("0.3 g 100 600 200 100 re f 0.7 g 100 400 200 100 re f");
                break;
        }
        using var doc = PdfDocument.Open(ImageInfoTests.OnePage(content.ToString()));
        var items = PageItem.From(doc);
        var settings = new PageImageSettings(PageImageFormat.Png, Dpi: 96);
        using var written = new MemoryStream();
        var size = RasterExport.WriteImage(items, 0, settings, written);
        var folder = Path.Combine(Path.GetTempPath(), "pdfknead-vk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var exported = File.ReadAllBytes(Assert.Single(RasterExport.WriteImages(items, folder, "Seite", settings)));
            Assert.Equal(exported, written.ToArray());
        }
        finally
        {
            Directory.Delete(folder, true);
        }
        var png = A7Conforming(written.ToArray());
        Assert.Equal((size.Width, size.Height), (png.Width, png.Height));
        var types = A3Chunks(written.ToArray()).Select(c => c.Type).ToList();
        Assert.Contains("pHYs", types);
        if (kind != "grau") Assert.Contains("iCCP", types);
        Assert.Equal(kind != "viele", types.Contains("PLTE"));   // at most 256 colours: a palette image
    }
}
