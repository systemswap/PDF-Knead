using System.Buffers.Binary;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters.Jpx;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Core.Printing;
using PdfKnead.Rendering;
using SkiaSharp;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// ISO 32000-2, 7.4.9, ITU-T T.800, A.7, A.10 and I.5.3, ITU-T T.42, 6.2.1.2: the findings of the readers of part M2f on tests that showed
/// less than their rows claim (docs/FEHLERGEDAECHTNIS.md, No. 1554).
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// ISO 32000-2, 7.4.9, sentences 6 and 7: each component of a codestream of ITU-T T.800 (without the extension of part 2) has a depth of
    /// its own, from 1 to 38 bits. Six components of 1, 4, 8, 12, 16 and 20 bits keep their values; the one above 16 bits comes at 16 (its
    /// lowest four bits dropped), as the planes hold at most 16.
    /// </summary>
    [Fact]
    public void Fb_Part1_ComponentsOfDifferentDepths_EachKeepsItsValues()
    {
        int[] depths = [1, 4, 8, 12, 16, 20];
        int[][] samples = [.. depths.Select(d => new[] { 0, (1 << d) - 1, (1 << d) / 3 })];
        var cs = JpxTests.AnnexG.Lossless(3, 1, [.. depths.Select(d => (d, false))], samples);
        Assert.Equal(0, BinaryPrimitives.ReadUInt16BigEndian(cs.AsSpan(6)));   // Rsiz 0: ITU-T T.800 alone
        var planes = JpxDecoder.DecodePlanes(cs, long.MaxValue);
        Assert.False(planes.Truncated);
        for (var c = 0; c < depths.Length; c++)
            Assert.Equal(samples[c].Select(v => (ushort)(depths[c] > 16 ? v >> (depths[c] - 16) : v)), planes.Planes[c]);
    }

    /// <summary>
    /// ITU-T T.800, A.7.1 to A.7.3: the lengths of tile-parts (TLM) and packets (PLM in the main header, PLT in the tile-part header) that
    /// fit the codestream are passed over without a word — also several of each, as the sentences allow (Ztlm and Zplm 0 and 1, two PLT in one
    /// tile-part header with Zplt 0 and 1). The image is the one without them, and not damaged; before only the samples were compared.
    /// </summary>
    [Theory]
    [InlineData("two TLM and two PLM")]
    [InlineData("two PLT in each tile-part header")]
    public void Fb_PointerSegments_Valid_NotReported(string kind)
    {
        int[][] samples = [[10, 60, 110, 160], [20, 70, 120, 170], [30, 80, 130, 180]];
        JpxTests.AnnexG.Image Image() => new()
        {
            Width = 2, Height = 2, Components = [(8, false), (8, false), (8, false)], Exponent = 9,
            Value = (t, c) => JpxTests.AnnexG.Coded.Full(samples[c][t] - 128),
        };
        var plain = Image();
        // the packets of each tile (one per component, LRCP, one layer) and their lengths
        var packets = Enumerable.Range(0, 4).Select(t => Enumerable.Range(0, 3)
            .Select(c => JpxTests.AnnexG.Packet(plain.Value(t, c), plain.MagnitudeBits).Length).ToArray()).ToArray();
        var image = Image();
        if (kind == "two TLM and two PLM")
        {
            // Stlm 0x10: Ttlm of 8 bits, Ptlm of 16 bits; Psot = SOT (12) + SOD (2) + the packets
            byte[] Tlm(int z, params int[] tiles) => FbSegment(0xFF55,
                [(byte)z, 0x10, .. tiles.SelectMany(t => (byte[])[(byte)t, .. Be16(14 + packets[t].Sum())])]);
            byte[] Plm(int z, params int[] tiles) => FbSegment(0xFF57,
                [(byte)z, .. tiles.SelectMany(t => (byte[])[(byte)packets[t].Length, .. packets[t].Select(n => (byte)n)])]);
            image.MainMarkers = [Tlm(0, 0, 1), Tlm(1, 2, 3), Plm(0, 0, 1), Plm(1, 2, 3)];
        }
        else
            image.TileMarkers = t => [.. FbSegment(0xFF58, [0, .. packets[t][..2].Select(n => (byte)n)]),
                .. FbSegment(0xFF58, [1, (byte)packets[t][2]])];
        Assert.All(packets.SelectMany(p => p), n => Assert.True(n < 128));   // one byte of Iplm or Iplt each
        var expected = JpxDecoder.Decode(JpxTests.AnnexG.Codestream(plain), long.MaxValue);
        var decoded = JpxDecoder.Decode(JpxTests.AnnexG.Codestream(image), long.MaxValue);
        Assert.False(expected.Truncated);
        Assert.False(decoded.Truncated);
        Assert.Equal(expected.Samples, decoded.Samples);

        static byte[] Be16(int v) => [(byte)(v >> 8), (byte)v];
    }

    /// <summary>A marker segment: marker, length (two bytes more than the parameters), parameters.</summary>
    private static byte[] FbSegment(int marker, byte[] parameters) =>
        [(byte)(marker >> 8), (byte)marker, (byte)((parameters.Length + 2) >> 8), (byte)(parameters.Length + 2), .. parameters];

    /// <summary>
    /// ITU-T T.800, A.10, Table A.45 (sentences 9 and 11): a codestream that names profile 0 or 1 in Rsiz and breaks one of its restrictions —
    /// a POC that does not start at the first component (it takes components 1 and 2, then 0), tile-parts out of the order of the tiles,
    /// precincts that split the lowest resolution, a lowest resolution wider than 128 (profile 0) or 2048 (profile 1) samples — is drawn as
    /// the same codestream with Rsiz 0 and reported as damaged; with Rsiz 0 it is whole. The writer rejects the same cases before it names a
    /// profile (JpxProfile.Check for both).
    /// </summary>
    [Theory]
    [InlineData("POC first component 1", 1)]
    [InlineData("tile-parts 1 0", 1)]
    [InlineData("precincts 64", 1)]
    [InlineData("width 256 levels 0", 1)]
    [InlineData("width 258 levels 1", 1)]
    [InlineData("width 4096 levels 0", 2)]
    public void Fb_ProfileNamedByRsiz_RestrictionBroken_DrawnAndReported(string change, int rsiz)
    {
        byte[] Case(int r) => change switch
        {
            "POC first component 1" => FbEmptyPackets(r, 64, 64, 0, 3, main: [0xFF, 0x5F, 0, 16, 0, 1, 0, 1, 1, 3, 0, 0, 0, 0, 1, 1, 1, 0]),
            "tile-parts 1 0" => FbEmptyPackets(r, 256, 128, 1, 6, tiles: [1, 0]),
            "precincts 64" => FbEmptyPackets(r, 128, 128, 1, 9, precincts: [0x66, 0x66]),
            "width 256 levels 0" => FbEmptyPackets(r, 256, 256, 0, 3),
            "width 258 levels 1" => FbEmptyPackets(r, 258, 258, 1, 6),
            _ => FbEmptyPackets(r, 4096, 4096, 0, 3),
        };
        Assert.Null(PdfAJpeg2000.Profile(Case(rsiz)));
        var whole = JpxDecoder.Decode(Case(0), long.MaxValue);
        var broken = JpxDecoder.Decode(Case(rsiz), long.MaxValue);
        Assert.False(whole.Truncated);
        Assert.True(broken.Truncated);
        Assert.Equal((whole.Width, whole.Height), (broken.Width, broken.Height));
        Assert.Equal(whole.Samples, broken.Samples);
    }

    /// <summary>
    /// A codestream of three 8-bit components whose packets are all empty (ITU-T T.800, B.10: one 0 byte each), one row high: Rsiz
    /// <paramref name="rsiz"/>, tiles of <paramref name="tile"/>, COD with LRCP, one layer, <paramref name="levels"/> levels, code-blocks of
    /// 64 × 64, the 5-3 filter and the precinct bytes where given, QCD without quantization (one exponent per sub-band), the segments
    /// <paramref name="main"/> at the end of the main header, <paramref name="packets"/> packets per tile, the tiles in the order
    /// <paramref name="tiles"/>.
    /// </summary>
    private static byte[] FbEmptyPackets(int rsiz, uint width, uint tile, int levels, int packets, byte[]? precincts = null, byte[]? main = null,
        int[]? tiles = null)
    {
        var b = new List<byte> { 0xFF, 0x4F, 0xFF, 0x51 };
        void U16(int v) => b.AddRange([(byte)(v >> 8), (byte)v]);
        void U32(uint v) => b.AddRange([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
        U16(38 + 9);
        U16(rsiz);
        U32(width); U32(1); U32(0); U32(0); U32(tile); U32(tile); U32(0); U32(0);
        U16(3);
        for (var c = 0; c < 3; c++) b.AddRange([0x07, 1, 1]);
        precincts ??= [];
        b.AddRange([0xFF, 0x52]);
        U16(12 + precincts.Length);
        b.AddRange([(byte)(precincts.Length > 0 ? 1 : 0), 0, 0, 1, 0, (byte)levels, 4, 4, 0, 1, .. precincts]);
        b.AddRange([0xFF, 0x5C]);
        U16(3 + 3 * levels + 1);
        b.Add(0x40);
        for (var k = 0; k <= 3 * levels; k++) b.Add((byte)((k == 0 ? 8 : 10) << 3));
        b.AddRange(main ?? []);
        foreach (var t in tiles ?? [.. Enumerable.Range(0, (int)((width + tile - 1) / tile))])
        {
            b.AddRange([0xFF, 0x90, 0, 10]);
            U16(t);
            U32((uint)(14 + packets));
            b.AddRange([0, 1, 0xFF, 0x93]);
            b.AddRange(new byte[packets]);
        }
        b.AddRange([0xFF, 0xD9]);
        return [.. b];
    }

    /// <summary>
    /// ITU-T T.800, I.5.3, sentences 3–7: one JP2 Header box at the top level of the file, between the file type box and the codestream. A
    /// second one behind the codestream, or the only one inside another superbox (the file then has none at its top level), breaks the rule:
    /// the image is read and reported as damaged (S-A A321); a file with the one JP2 Header box in its place is whole.
    /// </summary>
    [Theory]
    [InlineData("second JP2 Header box behind the codestream", true)]
    [InlineData("JP2 Header box inside another superbox", true)]
    [InlineData("JP2 Header box in its place", false)]
    public void Fb_Jp2HeaderBox_OutOfItsPlace_Reported(string kind, bool reported)
    {
        var cs = JpxTests.AnnexG.Lossless8(2, 1, [10, 200]);
        var header = F10Box("jp2h", F10IhdrOf(cs), F10Enumerated(17));
        var jp2c = F10Box("jp2c", cs);
        var file = kind switch
        {
            "second JP2 Header box behind the codestream" => F10Jp2File(header, jp2c, header),
            "JP2 Header box inside another superbox" => F10Jp2File(F10Box("res ", header), jp2c),
            _ => F10Jp2File(header, jp2c),
        };
        var image = F10Decode(file);
        Assert.Equal(new byte[] { 10, 200 }, image.Samples);
        Assert.Equal(reported, image.Truncated);
    }

    /// <summary>
    /// ITU-T T.42, 6.2.1.2 and ITU-T T.801, M.11.7.4.1 (Table M.29): the default white point of CIELab is D50 with X0 = 0.96422, Y0 = 1 and
    /// Z0 = 0.82521 — all three values, as the decoder takes them and as /WhitePoint of the Lab colour space writes them.
    /// </summary>
    [Fact]
    public void Fb_CieLab_DefaultWhitePoint_AllThreeValuesOfD50()
    {
        Assert.Equal([0.96422, 1, 0.82521], JpxDecoder.Illuminant(0x00443530));
        var cs = JpxTests.AnnexG.Lossless8(1, 1, [128], [128], [128]);
        var image = JpxDecoder.Decode(F10Jp2File(F10Box("jp2h", F10IhdrOf(cs), F10Enumerated(14, 1)), F10Box("jp2c", cs)), long.MaxValue);
        Assert.Equal(JpxColor.Lab, image.Color);
        Assert.Equal([0.96422, 1, 0.82521], image.WhitePoint);
        var dictionary = (PdfDictionary)Assert.IsType<PdfArray>(image.SpaceObject()).Get(1)!;
        var white = dictionary.GetArray(PdfName.Get("WhitePoint"))!.Select(v => v.AsNumber() ?? double.NaN).ToArray();
        Assert.Equal([0.96422, 1, 0.82521], white);
    }

    // ---- the ways of drawing with a JPEG 2000 image (f6-B2): display, printing, export as an image, hidden parts of images

    /// <summary>A page of 200 × 200 with a JPEG 2000 image of 4 × 2 drawn from (20, 60) to (180, 140): the left half red, the right half
    /// blue; with <paramref name="clip"/> only the left half of the image is seen.</summary>
    private static byte[] FbJpxPage(bool clip = false)
    {
        int[] red = [255, 255, 0, 0, 255, 255, 0, 0], blue = [0, 0, 255, 255, 0, 0, 255, 255], green = new int[8];
        var cs = JpxTests.AnnexG.Lossless8(4, 2, red, green, blue);
        var content = (clip ? "q 20 60 80 80 re W n " : "q ") + "160 0 0 80 20 60 cm /Im0 Do Q";
        return TestFiles.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1/MediaBox[0 0 200 200]>>",
            [3] = "<</Type/Page/Parent 2 0 R/Contents 4 0 R/Resources<</XObject<</Im0 5 0 R>>>>>>",
            [4] = ("", content),
            [5] = ("/Type/XObject/Subtype/Image/Width 4/Height 2/ColorSpace/DeviceRGB/BitsPerComponent 8/Filter/JPXDecode",
                System.Text.Encoding.Latin1.GetString(cs)),
        });
    }

    private static bool FbRed(SKColor c) => c is { Red: > 200, Green: < 60, Blue: < 60 };

    private static bool FbBlue(SKColor c) => c is { Blue: > 200, Green: < 60, Red: < 60 };

    /// <summary>
    /// ISO 32000-2, 7.4.9, the reach of the rows of M2f: every way that draws a page draws a JPEG 2000 image of it — the display, printing
    /// (the bands for a printer and the PDF for the print system), export as an image (the page as a PNG). Each finds the red half left of the
    /// blue one.
    /// </summary>
    [Theory]
    [InlineData("display")]
    [InlineData("printing in bands")]
    [InlineData("printing as PDF")]
    [InlineData("export as an image")]
    public void Fb_Jpx_EveryWayOfDrawing_DrawsTheImage(string way)
    {
        using var doc = PdfDocument.Open(FbJpxPage());
        using var bitmap = way switch
        {
            "display" => SkiaRenderer.RenderPage(PageInterpreter.Build(doc, doc.Pages[0]), doc, doc.Pages[0], 1, new ImageCache()),
            "printing in bands" => FbPrinted(doc, asPdf: false),
            "printing as PDF" => FbPrinted(doc, asPdf: true),
            _ => FbExported(doc),
        };
        var scale = bitmap.Width / 200.0;
        Assert.True(FbRed(bitmap.GetPixel((int)(60 * scale), (int)(100 * scale))));
        Assert.True(FbBlue(bitmap.GetPixel((int)(140 * scale), (int)(100 * scale))));
    }

    /// <summary>The page printed on a sheet of its own size at 72 dpi — in bands as for a printer driver (BGR), or as the PDF for the print
    /// system, drawn again.</summary>
    private static SKBitmap FbPrinted(PdfDocument doc, bool asPdf)
    {
        using var pages = PrintPages.Prepare(doc, PageItem.From(doc));
        var layout = PrintLayout.Arrange([pages.Size(0)], new PrintLayoutOptions { PaperWidth = 200, PaperHeight = 200, Margin = 0 });
        using var sheets = new PrintJobSheets(pages, layout, [0]);
        if (asPdf)
        {
            using var output = new MemoryStream();
            sheets.WritePdf([0], output, CancellationToken.None);
            using var printed = PdfDocument.Open(output.ToArray());
            return SkiaRenderer.RenderPage(PageInterpreter.Build(printed, printed.Pages[0]), printed, printed.Pages[0], 1, new ImageCache());
        }
        var (w, h) = sheets.SheetSize(0);
        int width = (int)Math.Ceiling(w), height = (int)Math.Ceiling(h), stride = (width * 3 + 3) & ~3;
        var band = new byte[stride * height];
        sheets.RenderBand(0, 1, 0, width, height, band, stride, false, CancellationToken.None);
        var bitmap = new SKBitmap(width, height);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                bitmap.SetPixel(x, y, new SKColor(band[y * stride + 3 * x + 2], band[y * stride + 3 * x + 1], band[y * stride + 3 * x]));
        return bitmap;
    }

    /// <summary>The page saved as a PNG at 72 dpi, read back.</summary>
    private static SKBitmap FbExported(PdfDocument doc)
    {
        using var png = new MemoryStream();
        RasterExport.WriteImage(PageItem.From(doc), 0, new Core.Imaging.PageImageSettings(Core.Imaging.PageImageFormat.Png, Dpi: 72), png);
        return SKBitmap.Decode(png.ToArray());
    }

    /// <summary>
    /// ISO 32000-2, 7.4.9, the reach of the rows of M2f (cleaning: hidden parts of images): a JPEG 2000 image of which only the left half is
    /// seen is cut to what is seen — narrower than the image was, and the page looks the same as before.
    /// </summary>
    [Fact]
    public void Fb_Jpx_HiddenPartsOfImages_CutToWhatIsSeen()
    {
        using var doc = PdfDocument.Open(FbJpxPage(clip: true));
        using var before = SkiaRenderer.RenderPage(PageInterpreter.Build(doc, doc.Pages[0]), doc, doc.Pages[0], 1, new ImageCache());
        using var output = new MemoryStream();
        var result = PdfWriter.Write(doc, PageItem.From(doc), output,
            new PdfSaveOptions { Cleanup = CleanupItems.HiddenImageParts, ImageCodec = SkiaImageCodec.Instance });
        Assert.Empty(result.ImagePartsKept);
        using var cleaned = PdfDocument.Open(output.ToArray());
        var image = Assert.Single(Dv5Images(cleaned));
        Assert.True(image.Dictionary.GetInteger(PdfName.Get("Width")) < 4);
        using var after = SkiaRenderer.RenderPage(PageInterpreter.Build(cleaned, cleaned.Pages[0]), cleaned, cleaned.Pages[0], 1, new ImageCache());
        Assert.True(FbRed(after.GetPixel(60, 100)));
        Assert.Equal(before.Pixels, after.Pixels);
    }
}
