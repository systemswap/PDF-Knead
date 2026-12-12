using System.Text;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Rendering;
using SkiaSharp;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M1, package p1d: ISO 32000-2, 6.3.2.2, sentence 2 (a processor that renders respects the default configuration of
/// optional content) on the way that turns annotations into page content — flattening.
/// </summary>
public sealed partial class M1NormTests
{
    /// <summary>The side of the square pages of this package, in points.</summary>
    private const double P1dSide = 300;

    /// <summary>
    /// A page of <see cref="P1dSide"/> points with a grey band in its content and two Square annotations with an appearance each, both
    /// printed and shown by their flags: a red one over 40…120 on the layer „Aus“ (object 7, switched off by the default configuration) and a
    /// blue one over 180…260 on the layer „An“ (object 8, on).
    /// </summary>
    private static byte[] P1dLayeredAnnotations() => TestFiles.Build(new Dictionary<int, object>
    {
        [1] = "<</Type/Catalog/Pages 2 0 R/OCProperties<</OCGs[7 0 R 8 0 R]/D<</OFF[7 0 R]>>>>>>",
        [2] = $"<</Type/Pages/Kids[3 0 R]/Count 1/MediaBox[0 0 {P1dSide} {P1dSide}]>>",
        [3] = "<</Type/Page/Parent 2 0 R/Contents 4 0 R/Annots[9 0 R 10 0 R]>>",
        [4] = ("", "0.5 g 20 270 260 15 re f"),
        [7] = "<</Type/OCG/Name(Aus)>>",
        [8] = "<</Type/OCG/Name(An)>>",
        [9] = "<</Type/Annot/Subtype/Square/Rect[40 40 120 120]/F 4/OC 7 0 R/AP<</N 11 0 R>>>>",
        [10] = "<</Type/Annot/Subtype/Square/Rect[180 180 260 260]/F 4/OC 8 0 R/AP<</N 12 0 R>>>>",
        [11] = ("/Type/XObject/Subtype/Form/BBox[0 0 80 80]", "1 0 0 rg 0 0 80 80 re f"),
        [12] = ("/Type/XObject/Subtype/Form/BBox[0 0 80 80]", "0 0 1 rg 0 0 80 80 re f"),
    });

    /// <summary>The first page as the display draws it (its display list with the annotations of the file), one pixel per point.</summary>
    private static SKBitmap P1dDisplayed(PdfDocument doc) =>
        SkiaRenderer.RenderPage(PageInterpreter.Build(doc, doc.Pages[0]), doc, doc.Pages[0], 1, new ImageCache());

    /// <summary>The colour at a point of the page (page space, y upwards) in a bitmap of one pixel per point.</summary>
    private static SKColor P1dAt(SKBitmap bitmap, double x, double y) => bitmap.GetPixel((int)x, (int)(P1dSide - y));

    /// <summary>Whether a colour is the paper (white), with a small allowance.</summary>
    private static bool P1dPaper(SKColor c) => c.Red > 245 && c.Green > 245 && c.Blue > 245;

    /// <summary>Whether a colour is the blue of the annotation on the layer that is on.</summary>
    private static bool P1dBlue(SKColor c) => c.Red < 20 && c.Green < 20 && c.Blue > 235;

    /// <summary>
    /// ISO 32000-2, 6.3.2.2, sentence 2 (with 8.11.3.3 for annotations with /OC): flattening draws the appearances of the annotations into the
    /// page content, and what the page then shows must respect the default configuration of optional content as the page did before. A page
    /// with two annotations with an appearance — one on a layer the file switches off, one on a layer that is on — is flattened: the written
    /// page has no annotation left, its content draws the appearance of the annotation on the layer that is on, and the one on the layer
    /// that is off does not appear on the drawn page; the display of the written file shows exactly what the display of the source showed
    /// at both places.
    /// </summary>
    [Fact]
    public void Flattening_AnAnnotationOnALayerSwitchedOff_DoesNotAppear_OneOnALayerSwitchedOnIsDrawnIntoTheContent()
    {
        var file = P1dLayeredAnnotations();
        byte[] flat;
        using (var doc = PdfDocument.Open(file))
        {
            // the source as displayed: the blue annotation is shown, the red one is not
            using var source = P1dDisplayed(doc);
            Assert.True(P1dPaper(P1dAt(source, 80, 80)), P1dAt(source, 80, 80).ToString());
            Assert.True(P1dBlue(P1dAt(source, 220, 220)), P1dAt(source, 220, 220).ToString());

            using var output = new MemoryStream();
            PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { Flatten = true });
            flat = output.ToArray();
        }

        using var written = PdfDocument.Open(flat);
        var page = written.Pages[0];
        // flattened: nothing is left as an annotation, the appearance is in the content
        Assert.True(page.Dictionary.GetArray(PdfName.Get("Annots")) is null or { Count: 0 });
        string content;
        using (var bytes = PageInterpreter.PageContent(written, page.Dictionary))
            content = Encoding.Latin1.GetString(bytes.Span);
        Assert.Contains(" Do", content);

        using var shown = P1dDisplayed(written);
        Assert.True(P1dPaper(P1dAt(shown, 80, 80)), $"die Anmerkung der ausgeschalteten Ebene ist zu sehen: {P1dAt(shown, 80, 80)}");
        Assert.True(P1dBlue(P1dAt(shown, 220, 220)), $"die Anmerkung der eingeschalteten Ebene fehlt: {P1dAt(shown, 220, 220)}");
        Assert.True(P1dPaper(P1dAt(shown, 150, 150)));
    }
}
