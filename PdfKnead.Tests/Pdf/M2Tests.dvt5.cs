using System.Text;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Filters.Jbig2;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Rendering;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package d (ITU-T T.88 (08/2018); ISO 32000-2, 7.4.7): further sentences the review of the package named — the colour
/// extension of a text region, the unused bits of the last byte of a segment, segments of unknown length, the order of the user tables of a
/// symbol dictionary, the run codes of the symbol ID table, fields without meaning, the three types of text and halftone regions, the templates
/// of a pattern dictionary, the halftone grid vector, an aggregate with refinement in Huffman coding, and JBIG2 images when an image is cut or
/// written as PDF/A. The expected values come from the sentences of the standards; the streams are built with the helpers of the other parts
/// of the package.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers

    /// <summary>Page information (ITU-T T.88, 7.4.8) as segment 0 of page 1: the size, the page flags <paramref name="flags"/>, not striped.</summary>
    private static byte[] Dv5Page(int width, int height, int flags = 0) =>
        D4Segment(0, 48, [.. D4U32(width), .. D4U32(height), .. new byte[8], (byte)flags, 0, 0]);

    /// <summary>The data of the halftone region of <see cref="D4HalftonePage"/>: what follows the header of its segment 2.</summary>
    private static byte[] Dv5HalftoneData(D4Halftone h, D4Bitmap[] patterns) =>
        D4HalftonePage(h, patterns)[(30 + 11 + D4PatternDictionary(patterns, h.Mmr).Length + 12)..];

    /// <summary>
    /// A refinement region (ITU-T T.88, 7.4.7) of <paramref name="bitmap"/>'s size at the top left, combined with OR, GRTEMPLATE 1 and TPGRON
    /// 0, that refines the region it refers to into the same bitmap.
    /// </summary>
    private static byte[] Dv5SelfRefinement(D4Bitmap bitmap)
    {
        var encoder = new MqEncoder();
        D4EncodeRefinement(encoder, new byte[1 << 13], bitmap, bitmap, 0, 0, 1, [-1, -1, -1, -1]);
        return [.. D4RegionInfo(bitmap.Width, bitmap.Height), 0x01, .. encoder.Finish()];
    }

    /// <summary>The part of <paramref name="bitmap"/> of <paramref name="width"/> × <paramref name="height"/> from (<paramref name="x0"/>, <paramref name="y0"/>).</summary>
    private static D4Bitmap Dv5Part(D4Bitmap bitmap, int x0, int y0, int width, int height)
    {
        var part = new D4Bitmap(width, height);
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            part[x, y] = bitmap[x0 + x, y0 + y];
        return part;
    }

    /// <summary><paramref name="bitmap"/> as a bitmap of the other helpers (<see cref="D5Bitmap"/>).</summary>
    private static D5Bitmap Dv5ToD5(D4Bitmap bitmap)
    {
        var converted = new D5Bitmap(bitmap.Width, bitmap.Height);
        for (var y = 0; y < bitmap.Height; y++)
        for (var x = 0; x < bitmap.Width; x++)
            converted[x, y] = bitmap.Bit(x, y);
        return converted;
    }

    /// <summary>The patterns of width <paramref name="width"/> side by side in <paramref name="collective"/> (ITU-T T.88, 6.7.5 step 4).</summary>
    private static D4Bitmap[] Dv5Slices(D4Bitmap collective, int width) =>
        [.. Enumerable.Range(0, collective.Width / width).Select(i => Dv5Part(collective, i * width, 0, width, collective.Height))];

    /// <summary>A bitmap of noise as <see cref="D5Bitmap.Noise"/> makes it (about half black), as a <see cref="D4Bitmap"/>.</summary>
    private static D4Bitmap Dv5Noise(int width, int height, uint seed)
    {
        var noise = D5Bitmap.Noise(width, height, seed);
        var bitmap = new D4Bitmap(width, height);
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            bitmap[x, y] = noise[x, y] != 0;
        return bitmap;
    }

    /// <summary>An image XObject as the image decoder of the document reads it: black where its grey is dark.</summary>
    private static D4Bitmap Dv5Image(PdfDocument doc, PdfStream image)
    {
        var decoded = Assert.IsType<DecodedImage>(PdfImageDecoder.Decode(new ImageSource(image, null, null, false, 0), doc));
        var rgba = decoded.Rgba;
        var bitmap = new D4Bitmap(decoded.Width, decoded.Height);
        for (var y = 0; y < decoded.Height; y++)
        for (var x = 0; x < decoded.Width; x++)
            bitmap[x, y] = rgba[(y * decoded.Width + x) * 4] < 128;
        return bitmap;
    }

    /// <summary>The names of the filters of a stream, in their order.</summary>
    private static List<string> Dv5Filters(PdfDictionary dictionary) => dictionary.Get(PdfName.Filter) switch
    {
        PdfName name => [name.Value],
        PdfArray array => [.. Enumerable.Range(0, array.Count).Select(i => (array.Get(i) as PdfName)?.Value ?? "")],
        _ => [],
    };

    /// <summary>The image XObjects of a file.</summary>
    private static List<PdfStream> Dv5Images(PdfDocument doc) =>
    [
        .. Enumerable.Range(1, doc.ObjectCount + 16).Select(doc.GetObject).OfType<PdfStream>()
            .Where(s => s.Dictionary.GetName(PdfName.Subtype)?.Value == "Image"),
    ];

    /// <summary>The image dictionary of the JBIG2 images of 24 × 8 pixels with the global segments in object 3 (ISO 32000-2, 7.4.7).</summary>
    private const string Dv5Jbig2Image =
        "/Type/XObject/Subtype/Image/Width 24/Height 8/ColorSpace/DeviceGray/BitsPerComponent 1/Filter/JBIG2Decode/DecodeParms<</JBIG2Globals 3 0 R>>";

    /// <summary>
    /// The image stream of a page whose text region (<see cref="Td5SecondText"/>, on the symbols of the global segments) carries the colour
    /// extension bit in its region segment information (ITU-T T.88, 7.4.1.5): its decoding reports damage.
    /// </summary>
    private static byte[] Dv5ColourStream()
    {
        var region = Td5TextRegion(Td5SecondText, D4Symbols);
        region[16] |= 0x08;
        return [.. D5Segment(3, 48, 1, Td5PageInfo(24, 8)), .. D5Segment(4, 6, 1, region, 1)];
    }

    /// <summary>
    /// A page of 200 × 200 with two JBIG2 images sharing the global segments (object 3, <see cref="Td5Globals"/>): /G (object 5) the text of
    /// <see cref="Td5FirstText"/>, /D (object 6) the damaged stream of <see cref="Dv5ColourStream"/>; drawn by <paramref name="content"/>.
    /// </summary>
    private static byte[] Dv5TwoImages(string content) => TestFiles.Build(new Dictionary<int, object>
    {
        [1] = "<</Type/Catalog/Pages 2 0 R>>",
        [2] = "<</Type/Pages/Kids[4 0 R]/Count 1/MediaBox[0 0 200 200]>>",
        [3] = ("", Encoding.Latin1.GetString(Td5Globals(breakBehind: false))),
        [4] = "<</Type/Page/Parent 2 0 R/Contents 7 0 R/Resources<</XObject<</G 5 0 R/D 6 0 R>>>>>>",
        [5] = (Dv5Jbig2Image, Encoding.Latin1.GetString(Td5ImageStream(Td5FirstText))),
        [6] = (Dv5Jbig2Image, Encoding.Latin1.GetString(Dv5ColourStream())),
        [7] = ("", content),
    });

    // ------------------------------------------------------------ 7.4.1, 7.1, 7.2.7: segments

    /// <summary>
    /// ITU-T T.88, 6.4.2 (Table 9, the colour extension of a text region) with 7.4.1.5 and ISO 32000-2, 7.4.7: PDF allows no colour extension. A
    /// page of 16 × 8 with an MMR region in its lower half, a dictionary of one symbol and an immediate text region in the upper half that places
    /// it; with the colour bit (bit 3) in the flags of its region segment information, otherwise the same, the region is refused — none of its
    /// pixels drawn — and the image reported as damaged (docs/FEHLERGEDAECHTNIS.md, No. 730).
    /// </summary>
    [Fact]
    public void Dv5_TextRegionWithTheColourExtension_Refused_ImageDamaged()
    {
        var lower = Td5Noise(16, 4, 20261220);
        var text = new D4Text(16, 4, new D4Strip(0, new D4Instance(1, 0, 0)));
        byte[] Page(bool colour)
        {
            var region = Td5TextRegion(text, [D4Hook]);
            if (colour) region[16] |= 0x08;
            return
            [
                .. D4Page(16, 8), .. D1MmrRegion(1, Td5Bits(lower), 16, 4, y: 4), .. D4Segment(2, 0, D4Dictionary(D4Hook)),
                .. D4Segment(3, 6, region, 2),
            ];
        }

        var drawn = new D4Bitmap(16, 8);
        D4Draw(drawn, lower, 0, 4, 4);
        D4Draw(drawn, D4Expected(text, [D4Hook]), 0, 0, 0);
        var (image, truncated, deviations) = D4Decode(Page(colour: false), 16, 8);
        Assert.Equal(drawn.ToString(), image.ToString());
        Assert.False(truncated);
        Assert.Empty(deviations);

        var withoutRegion = new D4Bitmap(16, 8);
        D4Draw(withoutRegion, lower, 0, 4, 4);
        (image, truncated, deviations) = D4Decode(Page(colour: true), 16, 8);
        Assert.Equal(withoutRegion.ToString(), image.ToString());
        Assert.True(truncated);
        Assert.Empty(deviations);
    }

    /// <summary>
    /// ITU-T T.88, 7.1, sentence 27: unused bits in the last byte of a segment's data are 0, and the decoder does not look at them. A Huffman
    /// symbol dictionary of one black dot (its export runs end the segment with six unused bits) and a Huffman text region placing it (its last
    /// byte has two unused bits): with these bits 1 instead of 0 the page is the same — the dot at the top left —, not damaged, nothing noted.
    /// </summary>
    [Fact]
    public void Dv5_UnusedBitsOfTheLastByte_OnesReadLikeZeros()
    {
        byte[] Stream(bool ones)
        {
            var dot = D5BlackDot();
            var text = D6HuffmanText(0x0011, 0, D6PlainInstance);
            Assert.Equal(0, dot[^1] & 0x3F);
            Assert.Equal(0, text[^1] & 0x03);
            if (ones)
            {
                dot[^1] |= 0x3F;
                text[^1] |= 0x03;
            }
            return [.. D5PageInfo(8, 4), .. D5Segment(1, 0, dot), .. D5Segment(2, 6, text, 1)];
        }

        foreach (var ones in new[] { false, true })
        {
            var (image, truncated, deviations) = D5Decode(Stream(ones), 8, 4);
            Assert.Equal([0x7F, 0xFF, 0xFF, 0xFF], image);
            Assert.False(truncated);
            Assert.Empty(deviations);
        }
    }

    /// <summary>
    /// ITU-T T.88, 7.2.7, sentence 3: the data length may be 0xFFFFFFFF for an immediate generic region. The same arithmetic region of unknown
    /// length as an immediate (38) and an immediate lossless (39) generic region, and as an intermediate one (36, which the sentence does not
    /// name) with a refinement at its place that changes nothing: each gives the same image, undamaged; only the intermediate one is noted
    /// („length“, S-A A319).
    /// </summary>
    [Theory]
    [InlineData(36)]
    [InlineData(38)]
    [InlineData(39)]
    public void Dv5_GenericRegionOfUnknownLength_SameImageInEachType_OnlyTheIntermediateNoted(int type)
    {
        var bitmap = D5Bitmap.Noise(16, 8, 29);
        byte[] region = [0, 0, 0, 1, (byte)type, 0, 1, 0xFF, 0xFF, 0xFF, 0xFF, .. D5GenericRegion(bitmap), .. D5U32(8)];
        byte[] refinement = [.. D5RegionInfo(16, 8), 0x01, .. new D5Arith().Refine(bitmap, bitmap, 0, 0, 1).Finish()];
        byte[] stream = type == 36
            ? [.. D5PageInfo(16, 8, 0x22), .. region, .. D5Segment(2, 42, refinement, 1)]
            : [.. D5PageInfo(16, 8), .. region];
        var (image, truncated, deviations) = D5Decode(stream, 16, 8);
        Assert.Equal(bitmap.PdfBits(), image);
        Assert.False(truncated);
        string[] expected = type == 36 ? ["length"] : [];
        Assert.Equal(expected, deviations);
    }

    // ------------------------------------------------------------ 7.4.2.1.6: the tables of a symbol dictionary

    /// <summary>
    /// ITU-T T.88, 7.4.2.1.6, sentences 2 and 5–9: user tables are matched to SDHUFFDH, SDHUFFDW, SDHUFFBMSIZE and SDHUFFAGGINST in this order,
    /// in the order the tables segments are referred to. A Huffman dictionary with refinement (SDHUFF 1, SDREFAGG 1) selecting a user table for
    /// all four, referring to four different tables segments — HCDH 2 … 5, DW 1 … 8 with OOB, a table for BMSIZE (with refinement it decodes
    /// nothing, 6.5.9), REFAGGNINST 1 … 2 —, makes one symbol of 5 × 4 by refining the input symbol: drawn by a text region as coded, undamaged.
    /// Referred to in any of the 23 other orders, the same data decode to another image or to none.
    /// </summary>
    [Fact]
    public void Dv5_HuffmanDictionaryWithRefinement_FourUserTables_MatchedInTheirOrder()
    {
        var refined = D4Bitmap.Of("XXX.X", "X..XX", "XX...", "X..X.");
        var encoder = new MqEncoder();
        D4EncodeRefinement(encoder, new byte[1 << 13], refined, D4Flag, 0, 0, 1, [-1, -1, -1, -1]);
        var data = encoder.Finish();
        byte[][] tables = [D4Table(2, 2), D4Table(1, 3, oob: true), D4Table(0, 5), D4Table(1, 1)];
        // ITU-T T.88, 6.5.5 and 6.5.8.2.2: HCDH 4 (first table), DW 5 (second), REFAGGNINST 1 (fourth), the ID in SBSYMCODELEN = 1 bit
        // (6.5.8.2.3), RDX 0 and RDY 0 (B.15), the size (B.1) and the refinement data byte aligned; OOB of the second table, the export runs (B.1)
        var bits = new D4Bits().Code(D4TableCode(2, 2, 4)).Code(D4TableCode(1, 3, 5)).Code(D4TableCode(1, 1, 1)).Code("0").Code("0").Code("0")
            .Code(D4B1(data.Length)).Bytes(data).Code("1").Code(D4B1(1)).Code(D4B1(1));
        byte[] dictionary = [0x10, 0xFF, .. D4U32(1), .. D4U32(1), .. bits.ToArray()];
        var text = new D4Text(8, 4, new D4Strip(0, new D4Instance(1, 0, 0)));
        // the dictionary refers to five segments: the long form of the referred-to segment count (ITU-T T.88, 7.2.4)
        byte[] Page(byte[] order) =>
        [
            .. D4Page(8, 4), .. D4Segment(1, 0, D4Dictionary(D4Flag)), .. tables.SelectMany((t, i) => D4Segment(2 + i, 53, t)),
            .. D5Segment(6, 0, dictionary, [1, .. order]), .. D4Segment(7, 6, Td5TextRegion(text, [refined]), 6),
        ];

        var expected = D4Expected(text, [refined]).ToString();
        var (image, truncated, deviations) = D4Decode(Page([2, 3, 4, 5]), 8, 4);
        Assert.Equal(expected, image.ToString());
        Assert.False(truncated);
        Assert.Empty(deviations);

        IEnumerable<byte[]> Orders(byte[] rest) => rest.Length == 1
            ? [rest]
            : rest.SelectMany(first => Orders([.. rest.Where(r => r != first)]).Select(tail => (byte[])[first, .. tail]));
        foreach (var order in Orders([2, 3, 4, 5]).Where(o => !o.SequenceEqual(new byte[] { 2, 3, 4, 5 })))
        {
            var (other, otherTruncated, _) = D4Decode(Page(order), 8, 4);
            Assert.True(otherTruncated || other.ToString() != expected, $"in der Reihenfolge {string.Join(", ", order)} dasselbe Bild");
        }
    }

    // ------------------------------------------------------------ 7.4.3.1.7: the symbol ID table

    /// <summary>The symbols of the run code tests: bars of one row, 1 to 5 pixels wide (IDs 0 to 4).</summary>
    private static readonly D4Bitmap[] Dv5Bars = [D4Bitmap.Of("X"), D4Bitmap.Of("XX"), D4Bitmap.Of("XXX"), D4Bitmap.Of("XXXX"), D4Bitmap.Of("XXXXX")];

    /// <summary>
    /// A page of 8 × 1 with a dictionary of <see cref="Dv5Bars"/> and a Huffman text region (standard tables) whose symbol ID table (ITU-T T.88,
    /// 7.4.3.1.7) gives RUNCODE3, RUNCODE32, RUNCODE33 and RUNCODE34 code length 2 — by B.3 the codes 00, 01, 10 and 11 — and then reads
    /// <paramref name="runs"/>; the instance places symbol 4 (code 100 when every length is 3) at S = 1.
    /// </summary>
    private static byte[] Dv5RunCodePage(string runs)
    {
        var bits = new D4Bits();
        for (var i = 0; i < 35; i++) bits.Value(i is 3 or 32 or 33 or 34 ? 2 : 0, 4);
        bits.Code(runs.Replace(" ", "")).Align();
        bits.Code("0").Code("0").Code("00" + D4Binary(1, 7)).Code("100").Code("01");   // DT 1, DT 1 (B.11), FS 1 (B.6), the ID, OOB (B.8)
        byte[] region = [.. D4RegionInfo(8, 1), 0x00, 0x11, 0x00, 0x00, .. D4U32(1), .. bits.ToArray()];
        return [.. D4Page(8, 1), .. D4Segment(1, 0, D4Dictionary(Dv5Bars)), .. D4Segment(2, 6, region, 1)];
    }

    /// <summary>
    /// The page of <see cref="Dv5RunCodePage"/> decoded: with a valid table the bar of five pixels at x = 1, undamaged; with <paramref name="runs"/>
    /// it is refused — nothing drawn, damaged, nothing noted.
    /// </summary>
    private static void Dv5AssertRunCodesRefused(string runs)
    {
        foreach (var valid in new[] { "00 00 00 00 00", "00 01 01" })
        {
            var (image, truncated, deviations) = D4Decode(Dv5RunCodePage(valid), 8, 1);
            Assert.Equal(".XXXXX..", image.ToString());
            Assert.False(truncated);
            Assert.Empty(deviations);
        }
        var (refused, refusedTruncated, refusedDeviations) = D4Decode(Dv5RunCodePage(runs), 8, 1);
        Assert.Equal("........", refused.ToString());
        Assert.True(refusedTruncated);
        Assert.Empty(refusedDeviations);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.3.1.7, sentences 14–16: the run codes give the code lengths of the SBNUMSYMS symbols. On a dictionary of five symbols, after
    /// three lengths a run of six zeros (RUNCODE33) or of eleven (RUNCODE34) reaches beyond the last symbol: the region is refused, the image
    /// damaged.
    /// </summary>
    [Theory]
    [InlineData("00 00 00 10 011")]
    [InlineData("00 00 00 11 0000000")]
    public void Dv5_SymbolIdTable_RunBeyondTheLastSymbol_RegionRefused(string runs) => Dv5AssertRunCodesRefused(runs);

    /// <summary>
    /// ITU-T T.88, 7.4.3.1.7, Table 29 (sentences 52 and 53): RUNCODE32 copies the previous code length. As the first run code there is no previous
    /// one: the region is refused, the image damaged.
    /// </summary>
    [Fact]
    public void Dv5_SymbolIdTable_CopyAsTheFirstRunCode_RegionRefused() => Dv5AssertRunCodesRefused("01 00");

    // ------------------------------------------------------------ 7.4.3.1, 7.4.5.1: fields without meaning

    /// <summary>
    /// ITU-T T.88, 7.4.3.1.1, sentence 40: SBRTEMPLATE has a meaning only with SBREFINE 1. An arithmetic text region with SBREFINE 0 and
    /// SBRTEMPLATE 1 gives the image of the same region with SBRTEMPLATE 0, undamaged, and is noted („unused“, S-A A319).
    /// </summary>
    [Fact]
    public void Dv5_TextRegion_RefinementTemplateWithoutRefinement_SameImage_Noted()
    {
        var (plain, plainTruncated, plainDeviations) = D5Decode(D7TextPage(16, 4, D5TextLine(16, 4, D7Symbols, D7Line)), 16, 4);
        Assert.Equal(D5Expected(16, 4, D7Symbols, D7Line), plain);
        Assert.False(plainTruncated);
        Assert.Empty(plainDeviations);
        var (image, truncated, deviations) = D5Decode(D7TextPage(16, 4, D5TextLine(16, 4, D7Symbols, D7Line, 0x8010)), 16, 4);
        Assert.Equal(plain, image);
        Assert.False(truncated);
        Assert.Equal(["unused"], deviations);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.3.1.2, sentences 31, 38, 45, 52, 56 and 57: without refinement the selections SBHUFFRDW, SBHUFFRDH, SBHUFFRDX, SBHUFFRDY
    /// and SBHUFFRSIZE are 0, and bit 15 is reserved. A Huffman text region with SBREFINE 0 and one of these set gives the image of the same
    /// region with the field 0, undamaged; the selections are noted „unused“, bit 15 „reserved“ (S-A A319).
    /// </summary>
    [Theory]
    [InlineData(0x0040, "unused")]
    [InlineData(0x0080, "unused")]
    [InlineData(0x00C0, "unused")]
    [InlineData(0x0300, "unused")]
    [InlineData(0x0C00, "unused")]
    [InlineData(0x3000, "unused")]
    [InlineData(0x4000, "unused")]
    [InlineData(0x7FC0, "unused")]
    [InlineData(0x8000, "reserved")]
    [InlineData(0xFFC0, "reserved unused")]
    public void Dv5_HuffmanTextRegion_RefinementFieldsWithoutRefinement_SameImage_Noted(int added, string noted)
    {
        var (plain, plainTruncated, plainDeviations) = D5Decode(D7HuffmanPage(0x0011, 0, D6PlainInstance), 8, 4);
        Assert.Equal(0x7F, plain[0]);
        Assert.False(plainTruncated);
        Assert.Empty(plainDeviations);
        var (image, truncated, deviations) = D5Decode(D7HuffmanPage(0x0011, added, D6PlainInstance), 8, 4);
        Assert.Equal(plain, image);
        Assert.False(truncated);
        Assert.Equal(noted.Split(' '), deviations);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.5.1.1, sentences 11 and 14: with HMMR 1, HTEMPLATE and HENABLESKIP are 0. A halftone region coded with MMR and HTEMPLATE 1,
    /// 2 or 3, or HENABLESKIP 1, gives the image of the same region with both 0, undamaged, and is noted („unused“, S-A A319).
    /// </summary>
    [Theory]
    [InlineData(0x02)]
    [InlineData(0x04)]
    [InlineData(0x06)]
    [InlineData(0x08)]
    public void Dv5_HalftoneWithMmr_TemplateOrSkip_SameImage_Noted(int added)
    {
        var (plain, plainTruncated, plainDeviations) = D5Decode(D7HalftonePage(D6Patterns(), 0, 2, 1, 2), 8, 4);
        Assert.Equal(0x03, plain[0]);
        Assert.False(plainTruncated);
        Assert.Empty(plainDeviations);
        var (image, truncated, deviations) = D5Decode(D7HalftonePage(D6Patterns(), added, 2, 1, 2), 8, 4);
        Assert.Equal(plain, image);
        Assert.False(truncated);
        Assert.Equal(["unused"], deviations);
    }

    // ------------------------------------------------------------ 7.4.3, 7.4.5: the three types of a region

    /// <summary>
    /// ITU-T T.88, 7.4.3, sentence 2, with 8.2: the data of the three text region types are coded alike and acted upon differently. The same
    /// region data as an intermediate text region (4) refined by a refinement region that refers to it (42), as an immediate (6) and as an
    /// immediate lossless text region (7): each draws the instances as ITU-T T.88, 6.4.5 places them, undamaged. An intermediate region that
    /// nothing refines does not reach the page (8.2, steps 2 and 6): the page stays white, and the region left over is reported.
    /// </summary>
    [Theory]
    [InlineData(4, true)]
    [InlineData(6, false)]
    [InlineData(7, false)]
    [InlineData(4, false)]
    public void Dv5_TextRegion_TheSameDataAsEachOfTheThreeTypes(int type, bool refined)
    {
        var expected = D4Expected(Td5FirstText, D4Symbols);
        byte[] page =
        [
            .. Dv5Page(24, 8, type == 4 ? 0x22 : 0), .. D4Segment(1, 0, D4Dictionary(D4Symbols)),
            .. D4Segment(2, type, Td5TextRegion(Td5FirstText, D4Symbols), 1), .. refined ? D4Segment(3, 42, Dv5SelfRefinement(expected), 2) : [],
        ];
        var (image, truncated, deviations) = D4Decode(page, 24, 8);
        if (type == 4 && !refined)
        {
            Assert.Equal(new D4Bitmap(24, 8).ToString(), image.ToString());
            Assert.True(truncated);
            Assert.Equal(["unrefined"], deviations);
            return;
        }
        Assert.Equal(expected.ToString(), image.ToString());
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.5, sentence 2, with 8.2: the same for the halftone region types — intermediate (20) refined by a refinement region that
    /// refers to it (42), immediate (22) and immediate lossless (23) give the patterns at their grid points as ITU-T T.88, 6.6.5 places them,
    /// undamaged; an intermediate one that nothing refines does not reach the page and is reported.
    /// </summary>
    [Theory]
    [InlineData(20, true)]
    [InlineData(22, false)]
    [InlineData(23, false)]
    [InlineData(20, false)]
    public void Dv5_HalftoneRegion_TheSameDataAsEachOfTheThreeTypes(int type, bool refined)
    {
        var h = new D4Halftone(14, 10, new D4Grid(3, 2, 256, 256, 1024, 0), [[1, 3, 2], [2, 0, 3]]);
        var expected = D4Expected(h, D4Patterns);
        byte[] page =
        [
            .. Dv5Page(14, 10, type == 20 ? 0x22 : 0), .. D4Segment(1, 16, D4PatternDictionary(D4Patterns, false)),
            .. D4Segment(2, type, Dv5HalftoneData(h, D4Patterns), 1), .. refined ? D4Segment(3, 42, Dv5SelfRefinement(expected), 2) : [],
        ];
        var (image, truncated, deviations) = D4Decode(page, 14, 10);
        if (type == 20 && !refined)
        {
            Assert.Equal(new D4Bitmap(14, 10).ToString(), image.ToString());
            Assert.True(truncated);
            Assert.Equal(["unrefined"], deviations);
            return;
        }
        Assert.Equal(expected.ToString(), image.ToString());
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    // ------------------------------------------------------------ 7.4.4, 7.4.5.1.3: pattern dictionaries and the grid

    /// <summary>
    /// ITU-T T.88, 7.4.4.1.1, sentences 6 and 7, and 6.7.5 (Table 27): with HDMMR 0, HDTEMPLATE selects the template of the collective bitmap, and
    /// for the templates 1 to 3 its one AT pixel is (−HDPW, 0). Four patterns of 6 × 5 pixels of noise in a dictionary coded with each of these
    /// templates, and a halftone region that sets each pattern once: the patterns as coded, pixel by pixel, undamaged. The same patterns coded
    /// with the AT pixel at the nominal place of the template decode to others — the AT pixel decides the context.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Dv5_PatternDictionary_TemplatesOneToThree_PatternsAsCoded(int template)
    {
        const int pw = 6, ph = 5;
        var collective = Dv5Noise(4 * pw, ph, (uint)(40 + template));
        var patterns = Dv5Slices(collective, pw);
        var h = new D4Halftone(4 * pw, ph, new D4Grid(4, 1, 0, 0, pw * 256, 0), [[2, 0, 3, 1]]);
        byte[] Page(int[] at) =>
        [
            .. D4Page(4 * pw, ph),
            .. D4Segment(1, 16, [(byte)(template << 1), pw, ph, .. D4U32(3), .. new D5Arith().Generic(Dv5ToD5(collective), template, at).Finish()]),
            .. D4Segment(2, 22, Dv5HalftoneData(h, patterns), 1),
        ];

        var expected = D4Expected(h, patterns).ToString();
        var (image, truncated, deviations) = D4Decode(Page([-pw, 0]), 4 * pw, ph);
        Assert.Equal(expected, image.ToString());
        Assert.False(truncated);
        Assert.Empty(deviations);

        var (other, _, _) = D4Decode(Page(D5At(template, moved: false)), 4 * pw, ph);
        Assert.NotEqual(expected, other.ToString());
    }

    /// <summary>
    /// ITU-T T.88, 7.4.4.2, sentences 1–5: each pattern dictionary segment is decoded with the arithmetic coding statistics reset to zero. Two
    /// arithmetic pattern dictionaries of other patterns and a halftone region that refers to the second: its patterns at the grid points, pixel
    /// by pixel, undamaged — and not those of the first.
    /// </summary>
    [Fact]
    public void Dv5_TwoPatternDictionaries_TheHalftoneDrawsThePatternsOfTheOneItRefersTo()
    {
        var first = Dv5Slices(Td5Noise(16, 4, 20261221), 4);
        var h = new D4Halftone(14, 10, new D4Grid(3, 2, 256, 256, 1024, 0), [[1, 3, 2], [2, 0, 3]]);
        byte[] page =
        [
            .. D4Page(14, 10), .. D4Segment(1, 16, D4PatternDictionary(first, false)), .. D4Segment(2, 16, D4PatternDictionary(D4Patterns, false)),
            .. D4Segment(3, 22, Dv5HalftoneData(h, D4Patterns), 2),
        ];
        var (image, truncated, deviations) = D4Decode(page, 14, 10);
        Assert.Equal(D4Expected(h, D4Patterns).ToString(), image.ToString());
        Assert.NotEqual(D4Expected(h, first).ToString(), image.ToString());
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.5.1.3.1, sentence 2: HRX is an unsigned two-byte field, 256 times the horizontal coordinate of the grid vector. With its top
    /// bit set (0x8000: 128 pixels; 0x80C0: 128.75) the grid points of a row lie 128 pixels and more apart to the right — read with a sign they
    /// would lie left of the region. A halftone region of 264 × 4 with three grid points: the patterns at x = 0, 128 and 256 (257), pixel by pixel.
    /// </summary>
    [Theory]
    [InlineData(0x8000)]
    [InlineData(0x80C0)]
    public void Dv5_HalftoneGridVector_HrxWithItsTopBit_Unsigned(int hrx)
    {
        var h = new D4Halftone(264, 4, new D4Grid(3, 1, 0, 0, hrx, 0), [[1, 3, 2]]);
        Assert.Equal((128L, 0L), D4GridPoint(h.Grid, 1, 0));
        D4AssertHalftone(h, D4Patterns);
        var (image, _, _) = D4Decode(D4HalftonePage(h, D4Patterns), 264, 4);
        Assert.True(image[128, 0], "das Muster des zweiten Gitterpunkts steht nicht bei x = 128");
    }

    /// <summary>
    /// ITU-T T.88, 7.4.5.1.3.2, sentence 2: HRY is unsigned as well. With its top bit set (0x8000; 0x80C0) and HRX 0, the grid points of a row lie
    /// 128 pixels (128.75) apart upwards and those of a column 128 pixels to the right; from HGY 128 a grid of 2 × 2 points puts the patterns at
    /// (0, 128), (0, 0), (128, 128) and (128, 0) (with 0x80C0 at y = −1 for the second column of the grid) — read with a sign they would lie
    /// outside the region of 136 × 136.
    /// </summary>
    [Theory]
    [InlineData(0x8000)]
    [InlineData(0x80C0)]
    public void Dv5_HalftoneGridVector_HryWithItsTopBit_Unsigned(int hry)
    {
        var h = new D4Halftone(136, 136, new D4Grid(2, 2, 0, 0x8000, 0, hry), [[1, 3], [2, 3]]);
        Assert.Equal((128L, 128L), D4GridPoint(h.Grid, 0, 1));
        D4AssertHalftone(h, D4Patterns);
        var (image, _, _) = D4Decode(D4HalftonePage(h, D4Patterns), 136, 136);
        Assert.True(image[128, 128], "das Muster des Gitterpunkts (0, 1) steht nicht bei (128, 128)");
    }

    // ------------------------------------------------------------ 6.5.8.2.2: an aggregate with refinement in Huffman coding

    /// <summary>
    /// ITU-T T.88, 6.5.8.2.2, sentences 37–50 (with Table 17 and 6.5.8.2.3): with SDHUFF 1 and SDREFAGG 1 a symbol of REFAGGNINST instances is
    /// decoded as a text region with the standard tables B.6, B.8, B.11, B.15 and B.1, SBSYMCODELEN ⌈log2(SDNUMINSYMS + SDNUMNEWSYMS)⌉ bits per
    /// ID, one strip, TOPLEFT, OR. A Huffman dictionary (SDHUFFAGGINST B.1) whose one new symbol of 8 × 5 aggregates the two input symbols of a
    /// dictionary it refers to — the first as it is at (0, 0), the second refined (RDW 2, RDH 2, RDX 1, RDY −2) at (3, 0) —, and a text region
    /// that draws the new symbol at (2, 1): the page as drawn here pixel by pixel, undamaged, and so in the image of a PDF file through the image
    /// decoder of the display.
    /// </summary>
    [Fact]
    public void Dv5_HuffmanAggregateOfTwoInstances_SecondRefined_PixelByPixel_AlsoOnDisplay()
    {
        D4Bitmap a = D4Bitmap.Of("XX.", "X.X", ".XX"), b = D4Bitmap.Of("X.X", ".X.", "XXX");
        var refinedB = D4Bitmap.Of("X.X.X", ".XXX.", "XX.XX", ".X.X.", "XXXXX");
        var encoder = new MqEncoder();
        // GRREFERENCEDX ⌊RDW / 2⌋ + RDX = 2, GRREFERENCEDY ⌊RDH / 2⌋ + RDY = −1 (ITU-T T.88, 6.4.11.1, Table 12), SDRTEMPLATE 1
        D4EncodeRefinement(encoder, new byte[1 << 13], refinedB, b, 2, -1, 1, [-1, -1, -1, -1]);
        var data = encoder.Finish();
        var bits = new D4Bits()
            .Code(D4B4(5)).Code(D4B2(8)).Code(D4B1(2))   // HCDH 5 (B.4), DW 8 (B.2), REFAGGNINST 2 (B.1)
            .Code("0").Code("0")                         // STRIPT: DT 1, then DT 1 — the strip at T 0 (B.11)
            .Code("00" + D4Binary(0, 7))                 // FS 0 (B.6)
            .Code("00").Code("0")                        // ID 0 in two bits, RI 0
            .Code("001")                                 // DS 1 (B.8): S = 2 + 1
            .Code("01").Code("1")                        // ID 1, RI 1
            .Code("1101").Code("1101").Code("101").Code("1100")   // RDW 2, RDH 2, RDX 1, RDY −2 (B.15)
            .Code(D4B1(data.Length)).Bytes(data)         // SBHUFFRSIZE (B.1), byte aligned, the refinement data
            .Code("01")                                  // OOB (B.8): the strip ends
            .Code(D4B2Oob).Code(D4B1(2)).Code(D4B1(1));  // the height class ends; export runs: two input symbols not, the new one
        byte[] dictionary = [0x10, 0x03, .. D4U32(1), .. D4U32(1), .. bits.ToArray()];
        var aggregate = new D4Bitmap(8, 5);
        D4Draw(aggregate, a, 0, 0, 0);
        D4Draw(aggregate, refinedB, 3, 0, 0);
        var text = new D4Text(16, 8, new D4Strip(1, new D4Instance(2, 1, 0)));
        byte[] page =
        [
            .. D4Page(16, 8), .. D4Segment(1, 0, D4Dictionary(a, b)), .. D4Segment(2, 0, dictionary, 1),
            .. D4Segment(3, 6, Td5TextRegion(text, [aggregate]), 2),
        ];
        var expected = D4Expected(text, [aggregate]).ToString();
        var (image, truncated, deviations) = D4Decode(page, 16, 8);
        Assert.Equal(expected, image.ToString());
        Assert.False(truncated);
        Assert.Empty(deviations);

        using var doc = PdfDocument.Open(TestFiles.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1/MediaBox[0 0 200 200]>>",
            [3] = "<</Type/Page/Parent 2 0 R/Contents 4 0 R/Resources<</XObject<</Im0 5 0 R>>>>>>",
            [4] = ("", "q 128 0 0 64 10 10 cm /Im0 Do Q"),
            [5] = ("/Type/XObject/Subtype/Image/Width 16/Height 8/ColorSpace/DeviceGray/BitsPerComponent 1/Filter/JBIG2Decode",
                Encoding.Latin1.GetString(page)),
        }));
        Assert.Equal(expected, Dv5Image(doc, Assert.IsType<PdfStream>(doc.GetObject(5))).ToString());
        Assert.DoesNotContain(D1DamagedNotice, doc.Problems);
    }

    // ------------------------------------------------------------ ISO 32000-2, 7.4.7: cutting and writing JBIG2 images

    /// <summary>
    /// ISO 32000-2, 7.4.7, sentences 16 and 25–29: an image XObject with /JBIG2Decode whose /DecodeParms refer to /JBIG2Globals with a symbol
    /// dictionary, its text region on those symbols. Cropped to the columns 6 to 17 and rows 0 to 5, it becomes an image of 12 × 6 with the pixels
    /// the whole image has there (the symbols taken from the globals). A second image whose text region carries the colour extension bit is
    /// damaged when decoded; cropped by hand, it is cut from what could be read of it, as the display shows it (docs/FEHLERGEDAECHTNIS.md,
    /// No. 1446).
    /// </summary>
    [Fact]
    public void Dv5_Jbig2ImageWithGlobals_Cropped_ThePixelsOfTheWholeImage_ADamagedOneAsDisplayed()
    {
        using var doc = PdfDocument.Open(Dv5TwoImages("q 192 0 0 64 4 120 cm /G Do Q q 192 0 0 64 4 20 cm /D Do Q"));
        var whole = D4Expected(Td5FirstText, D4Symbols);
        Assert.Equal(whole.ToString(), Dv5Image(doc, Assert.IsType<PdfStream>(doc.GetObject(5))).ToString());
        var item = PageItem.From(doc)[0];
        var objects = ContentObjectEditor.ObjectsOf(item);
        var all = Enumerable.Range(0, objects.Count).Select(i => objects[i]).ToList();
        var good = Assert.Single(all, o => o.ObjectNumber == 5);
        var damaged = Assert.Single(all, o => o.ObjectNumber == 6);

        var (_, streams) = ContentObjectEditor.Crop(item, [good.Key], RectD.FromLtrb(52, 136, 148, 184), SkiaImageCodec.Instance);
        var cut = Assert.Single(streams);
        Assert.Equal(Dv5Part(whole, 6, 0, 12, 6).ToString(), Dv5Image(doc, cut).ToString());

        var displayed = Dv5Image(doc, Assert.IsType<PdfStream>(doc.GetObject(6)));
        Assert.Contains(D1DamagedNotice, doc.Problems);
        var (_, damagedCut) = ContentObjectEditor.Crop(item, [damaged.Key], RectD.FromLtrb(52, 36, 148, 84), SkiaImageCodec.Instance);
        Assert.Equal(Dv5Part(displayed, 6, 0, 12, 6).ToString(), Dv5Image(doc, Assert.Single(damagedCut)).ToString());
    }

    /// <summary>
    /// ISO 32000-2, 7.4.7 (with „Dokument bereinigen“ → „Verdeckte Teile von Bildern“): two JBIG2 images with shared /JBIG2Globals, each partly
    /// outside its clip. The one that decodes undamaged is cut to what the clip shows — 12 × 8 pixels with the pixels the whole image has there,
    /// its stream no longer in the file —; the one whose decoding reports damage (a text region with the colour extension bit) stays whole and
    /// unchanged: its stream byte for byte, with /JBIG2Decode and its global segments; the page is listed among those whose images kept their
    /// hidden parts, and nothing counts as written from damaged data (docs/FEHLERGEDAECHTNIS.md, No. 1509). The damaged image has a copy of
    /// the global segments of its own: global segments shared with an image that is cut go with it, and the images still using them are
    /// written without them (No. 353).
    /// </summary>
    [Fact]
    public void Dv_Cleanup_PartlyCoveredJbig2Image_CutToWhatIsSeen_ADamagedOneKeptWhole()
    {
        var globals = Td5Globals(breakBehind: false);
        var good = Td5ImageStream(Td5FirstText);
        var damaged = Dv5ColourStream();
        using var doc = PdfDocument.Open(TestFiles.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[4 0 R]/Count 1/MediaBox[0 0 200 200]>>",
            [3] = ("", Encoding.Latin1.GetString(globals)),
            [4] = "<</Type/Page/Parent 2 0 R/Contents 7 0 R/Resources<</XObject<</G 5 0 R/D 6 0 R>>>>>>",
            [5] = (Dv5Jbig2Image, Encoding.Latin1.GetString(good)),
            [6] = (Dv5Jbig2Image.Replace("3 0 R", "8 0 R"), Encoding.Latin1.GetString(damaged)),
            [7] = ("", "q 52 120 96 64 re W n 192 0 0 64 4 120 cm /G Do Q q 52 20 96 64 re W n 192 0 0 64 4 20 cm /D Do Q"),
            [8] = ("", Encoding.Latin1.GetString(globals)),
        }));
        using var output = new MemoryStream();
        var result = PdfWriter.Write(doc, PageItem.From(doc), output,
            new PdfSaveOptions { Cleanup = CleanupItems.HiddenImageParts, ImageCodec = SkiaImageCodec.Instance });
        Assert.Equal([0], result.ImagePartsKept);
        Assert.Equal(0, result.DamagedDataRewritten);
        using var cleaned = PdfDocument.Open(output.ToArray());
        var images = Dv5Images(cleaned);

        Assert.DoesNotContain(images, s => cleaned.GetRawStreamData(s).AsSpan().SequenceEqual(good));
        var seen = Dv5Part(D4Expected(Td5FirstText, D4Symbols), 6, 0, 12, 8).ToString();
        Assert.Contains(images, s => s.Dictionary.GetInteger(PdfName.Get("Width")) == 12 && Dv5Image(cleaned, s).ToString() == seen);

        var kept = Assert.Single(images, s => cleaned.GetRawStreamData(s).AsSpan().SequenceEqual(damaged));
        Assert.Equal(24, kept.Dictionary.GetInteger(PdfName.Get("Width")));
        Assert.Equal(["JBIG2Decode"], Dv5Filters(kept.Dictionary));
        var parms = Assert.IsType<PdfDictionary>(kept.Dictionary.Get(PdfName.DecodeParms));
        Assert.Equal(globals, cleaned.GetRawStreamData(Assert.IsType<PdfStream>(parms.Get(PdfName.Get("JBIG2Globals")))));
    }

    /// <summary>
    /// ISO 32000-2, 7.4.7, and ISO 19005-2, 6.1.7.2 (PDF/A-2 knows the standard filters of ISO 32000-1, among them /JBIG2Decode, not
    /// /BrotliDecode): written as PDF/A-2b, an image whose filters are /BrotliDecode before /JBIG2Decode (with /JBIG2Globals) is decoded once
    /// through both and written with its pixels — no /JBIG2Decode, no /BrotliDecode left, the pixels of the JBIG2 image —, and an image with
    /// /JBIG2Decode alone and the same globals stays byte for byte, its global segments too.
    /// </summary>
    [Fact]
    public void Dv_PdfACopy_Jbig2ImageBehindAFilterThePartDoesNotKnow_DecodedOnce()
    {
        var globals = Td5Globals(breakBehind: false);
        var behind = Td5ImageStream(Td5FirstText);
        var alone = Td5ImageStream(Td5SecondText);
        const string image = "/Type/XObject/Subtype/Image/Width 24/Height 8/ColorSpace/DeviceGray/BitsPerComponent 1";
        var file = TestFiles.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[4 0 R]/Count 1/MediaBox[0 0 200 200]>>",
            [3] = ("", Encoding.Latin1.GetString(globals)),
            [4] = "<</Type/Page/Parent 2 0 R/Contents 7 0 R/Resources<</XObject<</A 5 0 R/B 6 0 R>>>>>>",
            [5] = (image + "/Filter[/BrotliDecode/JBIG2Decode]/DecodeParms[null<</JBIG2Globals 3 0 R>>]",
                Encoding.Latin1.GetString(Brotli.Encode(behind))),
            [6] = (image + "/Filter/JBIG2Decode/DecodeParms<</JBIG2Globals 3 0 R>>", Encoding.Latin1.GetString(alone)),
            [7] = ("", "q 192 0 0 64 4 120 cm /A Do Q q 192 0 0 64 4 20 cm /B Do Q"),
        });
        var expected = D4Expected(Td5FirstText, D4Symbols).ToString();
        using var doc = PdfDocument.Open(file);
        Assert.Equal(expected, Dv5Image(doc, Assert.IsType<PdfStream>(doc.GetObject(5))).ToString());

        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { PdfA = PdfAConformance.A2b });
        using var copy = PdfDocument.Open(output.ToArray());
        var xobjects = copy.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!;
        var a = Assert.IsType<PdfStream>(xobjects.Get(PdfName.Get("A")));
        var b = Assert.IsType<PdfStream>(xobjects.Get(PdfName.Get("B")));

        Assert.DoesNotContain("JBIG2Decode", Dv5Filters(a.Dictionary));
        Assert.DoesNotContain("BrotliDecode", Dv5Filters(a.Dictionary));
        Assert.Equal(expected, Dv5Image(copy, a).ToString());
        Assert.DoesNotContain(D1DamagedNotice, copy.Problems);

        Assert.Equal(["JBIG2Decode"], Dv5Filters(b.Dictionary));
        Assert.Equal(alone, copy.GetRawStreamData(b));
        var parms = Assert.IsType<PdfDictionary>(b.Dictionary.Get(PdfName.DecodeParms));
        Assert.Equal(globals, copy.GetRawStreamData(Assert.IsType<PdfStream>(parms.Get(PdfName.Get("JBIG2Globals")))));
    }
}
