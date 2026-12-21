using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Graphics;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package v6: the sentences of TIFF 6.0, section 8 about the resolution an image stores — what it means for the
/// image info of a JPEG whose Exif directory gives one. The Exif block is built entry by entry with the helpers of package a9.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// TIFF 6.0, section 8, sentences 258 and 259 (side Lesen, Fall): the resolution stored in the image does not say at which size the image
    /// is displayed or printed — it is up to the program what it makes of it. A JPEG of 32 × 32 pixels whose Exif directory gives 300 pixels
    /// per inch each way, drawn on a page at 100 × 100 points: the image info shows the stored 300 dpi under „Im Bild gespeichert“, while the
    /// resolution under „Auf der Seite“ follows the drawn size (23 dpi), not the stored one.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void V6StoredResolution_ShownBesideTheOneOfTheDrawnSize(bool little)
    {
        var exif = new A9Exif(little);
        exif.First(exif.Directory([exif.Rational(0x011A, (300, 1)), exif.Rational(0x011B, (300, 1)), exif.Short(0x0128, 2)]));
        using var doc = PdfDocument.Open(ImageInfoTests.OnePage("q 100 0 0 100 50 50 cm /Im Do Q",
            ("Im", ImageInfoTests.JpegImage(exif.Jpeg(), 32, 32))));
        var list = PageInterpreter.Build(doc, doc.Pages[0]);
        var info = ImageInspector.Inspect(doc, doc.Pages[0], list, Assert.Single(ImageInspector.ImagesAt(list, 100, 100)));

        Assert.Equal((300.0, 300.0), info.Embedded!.StoredDpi);
        Assert.Equal(32 / (100 / 72.0), info.DpiX, 2);
        Assert.Equal(32 / (100 / 72.0), info.DpiY, 2);
        var sections = ImageInspector.Sections(info);
        var stored = sections.Single(s => s.Title == Tr.T("Im Bild gespeichert")).Rows;
        Assert.Equal(Tr.T("{0} dpi", "300"), stored.Single(r => r.Label == Tr.T("Gespeicherte Auflösung")).Value);
        var placed = sections.Single(s => s.Title == Tr.T("Auf der Seite")).Rows;
        Assert.Equal(Tr.T("{0} dpi", "23"), placed.Single(r => r.Label == Tr.T("Auflösung")).Value);
    }
}
