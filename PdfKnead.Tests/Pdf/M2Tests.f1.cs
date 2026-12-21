using System.Text;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters.Jpx;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

// M2, ISO 32000-2, 7.4.9 (package f1): JPEG 2000 data in a PDF file — inline images, opacity channels, /SMaskInData, /ColorSpace and
// /ImageMask with JPXDecode, and the bare codestreams the writer keeps; each test is written from the sentences it names, with the codestreams
// and files of package f2.
public sealed partial class M2NormTests
{
    /// <summary>The image of the page drawn with JPXDecode as an inline image (/W 8 /H 4) of <paramref name="codestream"/>.</summary>
    private static byte[] F1InlinePage(byte[] codestream)
    {
        var pdf = TestPdf.Simple(1);
        var page = (PdfDictionary)pdf.Get(5);
        page.Set(PdfName.Resources, TestPdf.Dict());
        pdf.Replace(4, TestPdf.FlateStream([.. "q 80 0 0 40 20 20 cm BI /W 8 /H 4 /F /JPXDecode ID "u8, .. codestream, .. "\nEI Q\n"u8]));
        return pdf.Build();
    }

    /// <summary>The content of the first page, decoded.</summary>
    private static string F1Content(PdfDocument doc) => doc.Pages[0].Dictionary.Get(PdfName.Contents) switch
    {
        PdfStream s => Encoding.Latin1.GetString(doc.GetStreamData(s)),
        PdfArray parts => string.Concat(Enumerable.Range(0, parts.Count).Select(i => parts.Get(i)).OfType<PdfStream>()
            .Select(s => Encoding.Latin1.GetString(doc.GetStreamData(s)))),
        _ => "",
    };

    /// <summary>The image XObjects of the resources of the first page.</summary>
    private static List<PdfStream> F1Images(PdfDocument doc) =>
        doc.Pages[0].Resources?.GetDictionary(PdfName.Get("XObject")) is { } x
            ? [.. x.Keys.Select(k => x.Get(k)).OfType<PdfStream>().Where(s => s.Dictionary.GetName(PdfName.Subtype)?.Value == "Image")]
            : [];

    /// <summary>The pixels of an image XObject as the display decodes them (RGBA).</summary>
    private static byte[]? F1Pixels(PdfDocument doc, PdfStream image, bool stencil = false) =>
        PdfImageDecoder.Decode(new ImageSource(image, null, doc.Pages[0].Resources, stencil, 0xFF000000), doc)?.Rgba;

    /// <summary>The pixels of <paramref name="codestream"/> as an image XObject of 8 × 4.</summary>
    private static byte[] F1Reference(byte[] codestream)
    {
        using var doc = PdfDocument.Open(F2PdfWithImage(codestream, ("Width", PdfInteger.Of(8)), ("Height", PdfInteger.Of(4))));
        var pixels = F1Pixels(doc, Assert.Single(F1Images(doc)));
        Assert.NotNull(pixels);
        return pixels;
    }

    /// <summary>The written copy of a page with an inline JPEG 2000 image holds it as an image XObject that decodes to the same pixels.</summary>
    private static void F1AsXObject(byte[] copy, byte[] codestream)
    {
        using var doc = PdfDocument.Open(copy);
        Assert.DoesNotContain(" BI ", " " + F1Content(doc).Replace('\n', ' ') + " ");
        var image = Assert.Single(F1Images(doc));
        Assert.Equal(F1Reference(codestream), F1Pixels(doc, image));
    }

    /// <summary>
    /// ISO 32000-2, 7.4.9, sentence 5 (on the path PDF/A): JPXDecode is not used with inline images. The PDF/A-2b copy of a page with an inline
    /// JPEG 2000 image holds it as an image XObject with the same pixels — the image is neither dropped nor left inline.
    /// </summary>
    [Fact]
    public void F1_PdfACopy_InlineJpxImage_BecomesAnImageXObject()
    {
        var codestream = F2Codestream(new F2Image());
        using var doc = PdfDocument.Open(F1InlinePage(codestream));
        var copy = PdfAExport.Write(doc, PageItem.From(doc), PdfAConformance.A2b);
        F1AsXObject(copy.Bytes, codestream);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.9, sentence 5 (on the paths „Flachlegen“, „Bereinigen“, „Text und Bilder bearbeiten“ and „Schwärzen“): the copy of a
    /// page with an inline JPEG 2000 image — saved flattened, with „Metadaten entfernen“, with a shape added to the page, or with an area
    /// redacted away from the image — holds it as an image XObject with the same pixels.
    /// </summary>
    [Theory]
    [InlineData("flatten")]
    [InlineData("cleanup")]
    [InlineData("element")]
    [InlineData("redact")]
    public void F1_Saved_InlineJpxImage_BecomesAnImageXObject(string path)
    {
        var codestream = F2Codestream(new F2Image());
        using var doc = PdfDocument.Open(F1InlinePage(codestream));
        var item = PageItem.From(doc)[0];
        var away = new PdfRectangle(300, 700, 350, 750);
        using var output = new MemoryStream();
        switch (path)
        {
            case "flatten":
                PdfWriter.Write(doc, output, new PdfSaveOptions { Flatten = true });
                break;
            case "cleanup":
                PdfWriter.Write(doc, output, new PdfSaveOptions { Cleanup = CleanupItems.Metadata });
                break;
            case "element":
                PdfWriter.Write(doc, [item.WithElements([new ShapeElement { Rect = away }])], output, new PdfSaveOptions());
                break;
            default:
                var emptied = Redactor.Apply(doc, doc.Pages[0], [away], paper: true);
                PdfWriter.Write(doc, [item.WithEmptiedArea(emptied, item.Elements)], output, new PdfSaveOptions());
                break;
        }
        F1AsXObject(output.ToArray(), codestream);
    }

    /// <summary>The JP2 file of <paramref name="codestream"/> with the colour space <paramref name="enumerated"/> and a channel definition box.</summary>
    private static byte[] F1WithChannels(byte[] codestream, int components, int enumerated, params (int, int, int)[] channels) =>
        [.. F2Start, .. F2Box("jp2h", F2Ihdr(8, 4, components), F2Colr(enumerated), F2Cdef(channels)), .. F2Box("jp2c", codestream)];

    /// <summary>The three JP2 files of the opacity tests: two opacity channels for the same colour (grey), an opacity for the red channel only
    /// (RGB), one opacity for the whole image (RGB, as asked).</summary>
    private static byte[] F1Opacity(string kind) => kind switch
    {
        "twoForOne" => F1WithChannels(F2Codestream(new F2Image()), 3, 17, (0, 0, 1), (1, 1, 0), (2, 1, 0)),
        "partial" => F1WithChannels(F2Codestream(new F2Image { Components = 4 }), 4, 16, (0, 0, 1), (1, 0, 2), (2, 0, 3), (3, 1, 1)),
        _ => F1WithChannels(F2Codestream(new F2Image { Components = 4 }), 4, 16, (0, 0, 1), (1, 0, 2), (2, 0, 3), (3, 1, 0)),
    };

    /// <summary>
    /// ISO 32000-2, 7.4.9, sentences 30–34: the channels of a JPEG 2000 image are colour, opacity or premultiplied opacity, and at most one
    /// opacity channel applies to a colour channel. Two opacity channels for the same grey channel, and an opacity channel for the red channel
    /// of an RGB image only, are reported as damaged; one opacity channel for the whole image is not.
    /// </summary>
    [Theory]
    [InlineData("twoForOne", true)]
    [InlineData("partial", true)]
    [InlineData("whole", false)]
    public void F1_OpacityChannels_OutOfTheirRules_Reported(string kind, bool reported)
    {
        Assert.Equal(reported, JpxDecoder.Decode(F1Opacity(kind), long.MaxValue).Truncated);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.9, sentences 69–70: with /SMaskInData 1 the data hold exactly one opacity channel, which applies to all colour channels.
    /// The images of <see cref="F1_OpacityChannels_OutOfTheirRules_Reported"/> with /SMaskInData 1: two opacity channels and a partial one leave
    /// a message on the document; one for the whole image does not.
    /// </summary>
    [Theory]
    [InlineData("twoForOne", true)]
    [InlineData("partial", true)]
    [InlineData("whole", false)]
    public void F1_SMaskInData_OpacityOutOfItsRules_Reported(string kind, bool reported)
    {
        using var doc = PdfDocument.Open(F2PdfWithImage(F1Opacity(kind), ("Width", PdfInteger.Of(8)), ("Height", PdfInteger.Of(4)),
            ("SMaskInData", PdfInteger.Of(1))));
        Assert.NotNull(F1Pixels(doc, Assert.Single(F1Images(doc))));
        Assert.Equal(reported, doc.Problems.Count > 0);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.9, sentences 51 and 61: a JPEG 2000 image whose colour space is none of the enumerated ones of the JPX format should be
    /// a vendor colour space, and its metadata should be replicated. A bare codestream of two or of five components without /SMaskInData
    /// (no colour space of the JP2 format fits it) is saved as it is: PDF-Knead writes no JP2 wrapper with an enumerated colour space for it.
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    public void F1_Saved_BareCodestreamWithoutFittingSpace_StaysBare(int components)
    {
        var codestream = F2Codestream(new F2Image { Components = components });
        var file = F2PdfWithImage(codestream, ("Width", PdfInteger.Of(8)), ("Height", PdfInteger.Of(4)));
        using var saved = PdfDocument.Open(F2Save(file));
        Assert.Equal(codestream, F2SavedImage(saved).Raw);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.9, sentences 56–59 and 62: /ColorSpace of a JPEG 2000 image overrides the colour of the data and is no Pattern space. A
    /// JPEG 2000 image with /ColorSpace /Pattern is decoded without an exception — in the colours of its data (the pixels of the image without
    /// /ColorSpace) or not at all with a message on the document.
    /// </summary>
    [Fact]
    public void F1_ColorSpacePattern_DataColoursOrReported()
    {
        var codestream = F2Codestream(new F2Image());
        using var doc = PdfDocument.Open(F2PdfWithImage(codestream, ("Width", PdfInteger.Of(8)), ("Height", PdfInteger.Of(4)),
            ("ColorSpace", TestPdf.N("Pattern"))));
        var pixels = F1Pixels(doc, Assert.Single(F1Images(doc)));
        if (pixels is null) Assert.NotEmpty(doc.Problems);
        else Assert.Equal(F1Reference(codestream), pixels);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.9, sentence 72: with /ImageMask true the JPEG 2000 data have one channel of one bit. A stencil mask from data of three
    /// channels, and from one channel of 8 bits, leaves a message on the document; from one channel of one bit it does not.
    /// </summary>
    [Theory]
    [InlineData(3, 8, true)]
    [InlineData(1, 8, true)]
    [InlineData(1, 1, false)]
    public void F1_ImageMask_DataNotOneChannelOfOneBit_Reported(int components, int depth, bool reported)
    {
        var codestream = F2Codestream(new F2Image { Components = components, Depth = depth, Empty = true });
        using var doc = PdfDocument.Open(F2PdfWithImage(codestream, ("Width", PdfInteger.Of(8)), ("Height", PdfInteger.Of(4)),
            ("ImageMask", PdfBoolean.True)));
        F1Pixels(doc, Assert.Single(F1Images(doc)), stencil: true);
        Assert.Equal(reported, doc.Problems.Count > 0);
    }
}
