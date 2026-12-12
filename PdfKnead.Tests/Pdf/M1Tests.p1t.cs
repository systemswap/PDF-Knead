using System.Text;
using System.Text.RegularExpressions;
using PdfKnead.Core.Barcodes.Qr;
using PdfKnead.Core.Ocr;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Signatures;
using PdfKnead.Core.Platform;
using PdfKnead.Rendering;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M1, package p1t: ISO 32000-2, 6.3.2.1 (what a processor writes into a linearized file) and 6.3.2.2 (a processor
/// that renders draws the page as defined, respecting optional content and the flags of annotations) on the ways that draw a page
/// for another purpose than the screen — export as image, text recognition, reading codes, the visibility check of redaction.
/// </summary>
public sealed partial class M1NormTests
{
    private const double P1tSide = 300;
    private const string P1tLayerOff = "/OCProperties<</OCGs[7 0 R]/D<</OFF[7 0 R]>>>>";
    private const string P1tLayerOn = "/OCProperties<</OCGs[7 0 R]/D<<>>>>";

    /// <summary>
    /// A page of <see cref="P1tSide"/> points with a font (/F1), a grey image (/Im) and a layer (/L, object 7) in its resources; with
    /// <paramref name="annotation"/> one Square annotation over 60…180 whose appearance (object 9) is <paramref name="appearance"/>.
    /// </summary>
    private static byte[] P1tFile(string content, string catalogExtra = "", int? annotation = null, string appearance = "0 g 0 0 120 120 re f")
    {
        var objects = new Dictionary<int, object>
        {
            [1] = $"<</Type/Catalog/Pages 2 0 R{catalogExtra}>>",
            [2] = $"<</Type/Pages/Kids[3 0 R]/Count 1/MediaBox[0 0 {P1tSide} {P1tSide}]>>",
            [3] = "<</Type/Page/Parent 2 0 R/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>/XObject<</Im 6 0 R>>/Properties<</L 7 0 R>>>>" +
                  (annotation is null ? "" : "/Annots[8 0 R]") + ">>",
            [4] = ("", content),
            [5] = "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
            // a 4 × 4 grey image with a darker diagonal, so that the scan is not one flat colour
            [6] = ("/Type/XObject/Subtype/Image/Width 4/Height 4/BitsPerComponent 8/ColorSpace/DeviceGray",
                "æÈÈÈÈæÈÈÈÈæÈÈÈÈæ"),
            [7] = "<</Type/OCG/Name(Ebene)>>",
        };
        if (annotation is { } flags)
        {
            objects[8] = $"<</Type/Annot/Subtype/Square/Rect[60 60 180 180]/F {flags}/AP<</N 9 0 R>>>>";
            objects[9] = ("/Type/XObject/Subtype/Form/BBox[0 0 120 120]", appearance);
        }
        return TestFiles.Build(objects);
    }

    /// <summary>The page drawn as the display draws it: its display list (with the annotations of the file) on paper.</summary>
    private static byte[] P1tDisplayed(PdfDocument doc, double pixelsPerPoint)
    {
        using var bitmap = SkiaRenderer.RenderPage(PageInterpreter.Build(doc, doc.Pages[0]), doc, doc.Pages[0], pixelsPerPoint, new ImageCache());
        return bitmap.Bytes;
    }

    /// <summary>A recognition that only keeps the image it is given and reads one word.</summary>
    private sealed class P1tCapture : ITextRecognizer
    {
        public OcrImage? Image { get; private set; }

        public int Calls { get; private set; }

        public IReadOnlyList<OcrLine> Recognize(OcrImage image, CancellationToken cancel = default)
        {
            Calls++;
            Image = image;
            return [new OcrLine([new OcrWord("Wort", [new(10, 10), new(60, 10), new(60, 30), new(10, 30)])], 0.9)];
        }

        public void Dispose()
        {
        }
    }

    /// <summary>The image the text recognition gets for the first page; null if it does not read the page.</summary>
    private static OcrImage? P1tRecognitionImage(byte[] file)
    {
        using var doc = PdfDocument.Open(file);
        var capture = new P1tCapture();
        var found = PageRecognition.Recognize(PageItem.From(doc)[0], capture, new ImageCache());
        Assert.Equal(found is not null, capture.Calls == 1);
        return capture.Image;
    }

    /// <summary>The texts of the codes the page search finds on the first page.</summary>
    private static List<string> P1tCodes(byte[] file)
    {
        using var doc = PdfDocument.Open(file);
        var page = doc.Pages[0];
        return [.. PageBarcodes.FindAll(doc, page, PageInterpreter.Build(doc, page), [], new ImageCache()).Select(c => c.Code.Text)];
    }

    private const string P1tCodeText = "P1T-4711";

    /// <summary>The QR code of <see cref="P1tCodeText"/> as vector graphics, 3 pt per module, lower left corner at (x, y).</summary>
    private static string P1tQr(double x, double y) => Ui.BarcodeUiTests.Vector(QrEncoder.Encode(P1tCodeText, QrErrorCorrection.M), x, y, 3);

    // ------------------------------------------------------------ 6.3.2.1, sentence 4: appending to a linearized file

    private static readonly Lazy<SigningCertificate> P1tCertificate = new(() =>
        SigningCertificates.CreateOwn("Max Mustermann", Path.Combine(Path.GetTempPath(), "pdf-knead-tests", $"p1t-{Guid.NewGuid():N}.p12")));

    /// <summary>
    /// ISO 32000-2, 6.3.2.1, sentence 4, with Annex F, F.1, sentence 13 and F.3.3 (entry L): a linearized file is read through its
    /// linearization only while it is unchanged — an incremental update is allowed, and the file is then an ordinary one. Signing appends
    /// such an update: the bytes before it stay, its cross-reference section points back (/Prev) to the section the last startxref of the
    /// linearized file named (the first-page table), and the file read from its end — not through the first-page table — has the new
    /// revision: the signature form and a signature that verifies, both pages, nothing repaired; /L no longer matches the length.
    /// Appending without a signature: <see cref="FileStructureNormTests.Linearized_UpdateAppended_ReadAsOrdinaryFile"/>.
    /// </summary>
    [Fact]
    public void Signing_ALinearizedFile_AppendsARevisionThatIsReadFromTheEnd_AsAnOrdinaryFile()
    {
        var file = FileStructureNormTests.LinearizedFile();
        var original = Encoding.Latin1.GetString(file);
        var lastStartXref = long.Parse(Regex.Matches(original, @"startxref\s+(\d+)")[^1].Groups[1].Value);
        byte[] signed;
        using (var doc = PdfDocument.Open(file))
        {
            Assert.True(PdfKnead.Core.Pdf.Writing.IncrementalUpdate.CanAppend(doc));
            var signature = new InkElement
            {
                Rect = new PdfRectangle(20, 20, 180, 70),
                Strokes = [[0, 20, 40, 45, 80, 10, 120, 40, 155, 25]],
                StrokeWidth = 3,
                Color = 0x1B3A8C,
                Digital = new DigitalSigning("Max Mustermann · 12.12.2026 10:00"),
            };
            signed = PdfSigner.Sign(doc, 0, signature, P1tCertificate.Value, new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.FromHours(1)));
        }
        Assert.Equal(file, signed[..file.Length]);
        var update = Encoding.Latin1.GetString(signed, file.Length, signed.Length - file.Length);
        Assert.Equal(lastStartXref, long.Parse(Regex.Matches(update, @"/Prev\s+(\d+)")[^1].Groups[1].Value));

        using var after = PdfDocument.Open(signed);
        Assert.False(after.WasRepaired);
        Assert.Equal(2, after.PageCount);
        Assert.NotNull(after.Catalog!.GetDictionary(PdfName.Get("AcroForm")));
        Assert.NotEqual(signed.Length, after.GetObject(4)!.AsDictionary()!.GetInteger(PdfName.Get("L")));
        Assert.Equal(SignatureOutcome.ValidIdentityUnknown, SignatureVerifier.Verify(after, null, [], CancellationToken.None).Single().Outcome);
    }

    // ------------------------------------------------------------ 6.3.2.2, sentence 1: the page as defined, on every way that draws it

    /// <summary>Text, areas, a line, an image and an annotation printed and shown.</summary>
    private static byte[] P1tRichPage() => P1tFile(
        "0.31 0.27 0.9 rg 20 200 120 60 re f 0.95 0.6 0.2 rg 200 30 80 120 re f 0.1 0.1 0.1 RG 2 w 20 20 m 280 160 l S " +
        "q 80 0 0 50 190 220 cm /Im Do Q 0 g BT /F1 18 Tf 20 270 Td (Seite 1) Tj ET", annotation: 4, appearance: "0.8 0 0 rg 0 0 120 40 re f");

    /// <summary>
    /// ISO 32000-2, 6.3.2.2, sentence 1: a processor that renders a page renders its contents as the document defines them. Export as
    /// image draws the page with the same renderer as the display — the bitmap of „Als Bild sichern“ and of the image files is the
    /// display's, pixel for pixel, and the lossless image PDF carries exactly these pixels.
    /// </summary>
    [Fact]
    public void ExportAsImage_DrawsThePageAsTheDisplayDraws()
    {
        var file = P1tRichPage();
        using var doc = PdfDocument.Open(file);
        var item = PageItem.From(doc)[0];
        var displayed = P1tDisplayed(doc, 2);
        using (var exported = RasterExport.Render(item, 2, new ImageCache()))
            Assert.Equal(displayed, exported.Bytes);
        using (var exported = RasterExport.Render(item, 2, new ImageCache(), export: true))
            Assert.Equal(displayed, exported.Bytes);

        using var output = new MemoryStream();
        RasterExport.Write([item], output, new RasterSettings(Dpi: 72, Lossless: true));
        using var written = PdfDocument.Open(output.ToArray());
        var xobjects = written.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!;
        var image = Assert.IsType<PdfStream>(xobjects.Get(Assert.Single(xobjects.Entries).Key));
        var rgb = written.GetStreamData(image);
        var atOne = P1tDisplayed(doc, 1);
        Assert.Equal(atOne.Length / 4 * 3, rgb.Length);
        for (int p = 0, q = 0; p < atOne.Length; p += 4, q += 3)
            if (atOne[p] != rgb[q] || atOne[p + 1] != rgb[q + 1] || atOne[p + 2] != rgb[q + 2])
                Assert.Fail($"pixel {p / 4}: display {atOne[p]},{atOne[p + 1]},{atOne[p + 2]}, image PDF {rgb[q]},{rgb[q + 1]},{rgb[q + 2]}");
    }

    /// <summary>
    /// ISO 32000-2, 6.3.2.2, sentence 1: the text recognition reads the page as it is rendered — the image it gets is the display's
    /// drawing of the page at the resolution of the recognition, pixel for pixel (annotations included).
    /// </summary>
    [Fact]
    public void TextRecognition_GetsThePageAsTheDisplayDrawsIt()
    {
        var file = P1tRichPage();
        var image = P1tRecognitionImage(file);
        Assert.NotNull(image);
        using var doc = PdfDocument.Open(file);
        Assert.Equal(P1tDisplayed(doc, RasterExport.Scale(doc.Pages[0], PageRecognition.Dpi)), image.Rgba);
    }

    /// <summary>
    /// ISO 32000-2, 6.3.2.2, sentence 1 (and sentences 2 and 3 for the cases with a layer and with annotations): the check of redaction
    /// for characters nobody sees measures by drawing, and it must draw as the display does — a word counts as hidden exactly when the
    /// displayed page does not change without it. Covered by an area of the content it is hidden; under an annotation hidden on screen,
    /// or on a layer that is on, it is seen; on a layer switched off it is hidden. (A cover that is an annotation shown on the page has
    /// its own rule: <see cref="RedactionCheck_AWordUnderAnAnnotationShown_IsNotHiddenContent_ADarkOneIsReportedAsACover"/>.)
    /// </summary>
    [Theory]
    [InlineData("free", false)]
    [InlineData("under a white area of the content", true)]
    [InlineData("under the appearance of a hidden annotation", false)]
    [InlineData("on a layer switched off", true)]
    [InlineData("on a layer switched on", false)]
    public void RedactionCheck_JudgesAWordHiddenExactlyWhenTheDisplayDoesNotShowIt(string where, bool hiddenOnDisplay)
    {
        byte[] Page(string word)
        {
            var text = $"0 g BT /F1 10 Tf 70 110 Td ({word}) Tj ET";
            return where switch
            {
                "under a white area of the content" => P1tFile(text + " 1 g 60 100 160 30 re f"),
                "under the appearance of a hidden annotation" => P1tFile(text, annotation: 2, appearance: "1 g 0 0 120 120 re f"),
                "on a layer switched off" => P1tFile($"/OC /L BDC {text} EMC", P1tLayerOff),
                "on a layer switched on" => P1tFile($"/OC /L BDC {text} EMC", P1tLayerOn),
                _ => P1tFile(text),
            };
        }

        var with = Page("VERSTECKWORT");
        using var doc = PdfDocument.Open(with);
        using var without = PdfDocument.Open(Page(""));
        Assert.Equal(hiddenOnDisplay, P1tDisplayed(doc, 2).AsSpan().SequenceEqual(P1tDisplayed(without, 2)));
        var spots = HiddenText.Find(doc, doc.Pages[0]);
        Assert.Equal(hiddenOnDisplay, spots.Any(s => s.Text.Replace(" ", "").Contains("VERSTECKWORT")));
    }

    /// <summary>
    /// ISO 32000-2, 6.3.2.2, sentence 1, at the one place where the check of redaction does not judge by the displayed page alone: an
    /// annotation shown on the page is an element a reader can take away, and the word under it is on the page again. The word is
    /// therefore not content nobody sees — the search for hidden text does not list it, whatever the colour of the annotation, and
    /// nothing removes it as hidden. A dark annotation over a word looks like a redaction that removed nothing: the search for pretended
    /// redactions reports it as a cover with the word under it; a light one it does not report.
    /// </summary>
    [Theory]
    [InlineData("1 g 0 0 120 120 re f", false)]
    [InlineData("0 g 0 0 120 120 re f", true)]
    public void RedactionCheck_AWordUnderAnAnnotationShown_IsNotHiddenContent_ADarkOneIsReportedAsACover(string appearance, bool dark)
    {
        byte[] Page(string word) => P1tFile($"0 g BT /F1 10 Tf 70 110 Td ({word}) Tj ET", annotation: 4, appearance: appearance);
        using var doc = PdfDocument.Open(Page("VERSTECKWORT"));
        using var without = PdfDocument.Open(Page(""));
        Assert.True(P1tDisplayed(doc, 2).AsSpan().SequenceEqual(P1tDisplayed(without, 2)));   // the display does not show the word

        Assert.DoesNotContain(HiddenText.Find(doc, doc.Pages[0]), s => s.Text.Replace(" ", "").Contains("VERSTECKWORT"));
        var covers = FakeRedactions.Find(doc, doc.Pages[0], new ImageCache());
        Assert.Equal(dark, covers.Any(s => s.Kind == FakeRedactionKind.Covered && s.Text.Replace(" ", "").Contains("VERSTECKWORT")));
    }

    // ------------------------------------------------------------ 6.3.2.2, sentence 2: optional content

    /// <summary>
    /// ISO 32000-2, 6.3.2.2, sentence 2: rendering respects the default configuration of optional content. The image the text recognition
    /// reads does not show what lies on a layer switched off (it is the image of the page without it); on the layer switched on it does.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TextRecognition_DoesNotSeeContentOfALayerSwitchedOff(bool off)
    {
        const string scan = "q 300 0 0 300 0 0 cm /Im Do Q";
        var withLayer = P1tRecognitionImage(P1tFile(scan + " /OC /L BDC 0 g 40 120 200 60 re f EMC", off ? P1tLayerOff : P1tLayerOn));
        var plain = P1tRecognitionImage(P1tFile(scan));
        Assert.NotNull(withLayer);
        Assert.NotNull(plain);
        Assert.Equal(off, withLayer.Rgba.AsSpan().SequenceEqual(plain.Rgba));
    }

    /// <summary>
    /// ISO 32000-2, 6.3.2.2, sentence 2: a page whose only image lies on a layer switched off shows no image — the text recognition does
    /// not read it (it would otherwise put the text of a scan nobody sees into the page); switched on, it reads it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TextRecognition_DoesNotReadAScanOnALayerSwitchedOff(bool off)
    {
        var image = P1tRecognitionImage(P1tFile("/OC /L BDC q 300 0 0 300 0 0 cm /Im Do Q EMC", off ? P1tLayerOff : P1tLayerOn));
        Assert.Equal(off, image is null);
    }

    /// <summary>
    /// ISO 32000-2, 6.3.2.2, sentence 2: the search for codes reads the page as rendered — a QR code on a layer switched off is not
    /// found, on the layer switched on it is.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Codes_OnALayerSwitchedOff_AreNotFound(bool off)
    {
        var codes = P1tCodes(P1tFile($"/OC /L BDC {P1tQr(90, 90)} EMC", off ? P1tLayerOff : P1tLayerOn));
        if (off) Assert.Empty(codes);
        else Assert.Equal([P1tCodeText], codes);
    }

    // ------------------------------------------------------------ 6.3.2.2, sentence 3: appearance streams by the annotation flags

    /// <summary>
    /// ISO 32000-2, 6.3.2.2, sentence 3, with 12.5.3 (Table 167, flags Hidden and NoView): export as image draws the appearance of an
    /// annotation as the flags say for the screen — an annotation hidden (bit 2) or not to be viewed (bit 6, also with Print) leaves the
    /// exported page as it is without the annotation; one that is shown (Print, or no flag) is drawn.
    /// </summary>
    [Theory]
    [InlineData(2, false)]
    [InlineData(32, false)]
    [InlineData(36, false)]
    [InlineData(4, true)]
    [InlineData(0, true)]
    public void ExportAsImage_DrawsAnAnnotationOnlyAsItsFlagsSay(int flags, bool drawn)
    {
        const string content = "0.95 0.6 0.2 rg 20 20 260 260 re f";
        using var doc = PdfDocument.Open(P1tFile(content, annotation: flags));
        using var plain = PdfDocument.Open(P1tFile(content));
        foreach (var export in new[] { false, true })
        {
            using var with = RasterExport.Render(PageItem.From(doc)[0], 1, new ImageCache(), export: export);
            using var without = RasterExport.Render(PageItem.From(plain)[0], 1, new ImageCache(), export: export);
            Assert.Equal(drawn, !with.Bytes.AsSpan().SequenceEqual(without.Bytes));
        }
    }

    /// <summary>
    /// ISO 32000-2, 6.3.2.2, sentence 3: the text recognition reads the page as rendered — the appearance of an annotation hidden on
    /// screen (Hidden, NoView) is not in the image it gets; a printed annotation is.
    /// </summary>
    [Theory]
    [InlineData(2, false)]
    [InlineData(32, false)]
    [InlineData(4, true)]
    public void TextRecognition_DoesNotSeeAnAnnotationHiddenOnScreen(int flags, bool seen)
    {
        const string scan = "q 300 0 0 300 0 0 cm /Im Do Q";
        var with = P1tRecognitionImage(P1tFile(scan, annotation: flags));
        var plain = P1tRecognitionImage(P1tFile(scan));
        Assert.NotNull(with);
        Assert.NotNull(plain);
        Assert.Equal(seen, !with.Rgba.AsSpan().SequenceEqual(plain.Rgba));
    }

    /// <summary>
    /// ISO 32000-2, 6.3.2.2, sentence 3: the search for codes reads the page as rendered — a QR code in the appearance of an annotation
    /// hidden on screen (Hidden, NoView) is not found; in a printed annotation it is.
    /// </summary>
    [Theory]
    [InlineData(2, false)]
    [InlineData(32, false)]
    [InlineData(4, true)]
    public void Codes_InAnAnnotationHiddenOnScreen_AreNotFound(int flags, bool found)
    {
        var codes = P1tCodes(P1tFile("", annotation: flags, appearance: P1tQr(28.5, 28.5)));
        if (found) Assert.Equal([P1tCodeText], codes);
        else Assert.Empty(codes);
    }
}
