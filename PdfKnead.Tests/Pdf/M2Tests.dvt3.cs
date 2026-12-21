using System.Text;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, the proofs the review of the JBIG2 rows found missing: ITU-T T.88 (08/2018), the page operator a page without
/// bit 6 gives every direct region (7.4.8.5) and the order of composition (8.2), the reserved bits of the region segment flags (7.4.1.5), the
/// references of segments that refer to none (7.2.5, 7.3.1) and of extensions (7.4.15), table segments that can code OOB where the text region
/// does not use it (7.4.3.1.6), the colour palette and the colour bit of the page (7.4.16, 7.4.8.5; ISO 32000-2, 7.4.7), and what saving and
/// compressing keep of such streams. Written from the sentences of the standards; the streams come from the helpers of the lists d1, d4 to d7.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>
    /// A page of 16 × 8 filled with <paramref name="defaultPixel"/> (ITU-T T.88, 8.2 step 3) and the <paramref name="regions"/> combined onto it
    /// in order, each at its place with its operator (4.3: 0 OR, 1 AND, 2 XOR, 3 XNOR, 4 REPLACE); parts outside the page are left out.
    /// </summary>
    private static bool[] Dv3Composed(bool defaultPixel, params (bool[] Bitmap, int Width, int Height, int X, int Y, int Op)[] regions)
    {
        var page = Enumerable.Repeat(defaultPixel, 16 * 8).ToArray();
        foreach (var (bitmap, width, height, x0, y0, op) in regions)
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                int px = x0 + x, py = y0 + y;
                if (px >= 16 || py >= 8) continue;
                bool a = page[py * 16 + px], b = bitmap[y * width + x];
                page[py * 16 + px] = op switch { 0 => a | b, 1 => a & b, 2 => a ^ b, 3 => !(a ^ b), _ => b };
            }
        return page;
    }

    /// <summary>The part of <paramref name="width"/> × <paramref name="height"/> at (<paramref name="x0"/>, <paramref name="y0"/>) of a page of 16 × 8.</summary>
    private static bool[] Dv3Crop(bool[] page, int x0, int y0, int width, int height) =>
        D1Bitmap(width, height, (x, y) => page[(y0 + y) * 16 + x0 + x]);

    /// <summary><paramref name="data"/> with <paramref name="bits"/> set in byte 16, the region segment flags of a region (ITU-T T.88, 7.4.1.5).</summary>
    private static byte[] Dv3RegionFlags(byte[] data, int bits)
    {
        var copy = (byte[])data.Clone();
        copy[16] |= (byte)bits;
        return copy;
    }

    /// <summary>
    /// Page information (ITU-T T.88, 7.4.8) as segment <paramref name="number"/> of page 1, with its flags (7.4.8.5), its striping (7.4.8.6) and
    /// the references <paramref name="referred"/>.
    /// </summary>
    private static byte[] Dv3PageInfo(int number, int width, int height, int flags = 0, int striping = 0, params byte[] referred) =>
        D5Segment(number, 48, [.. D5U32(width), .. D5U32(height), 0, 0, 0, 0, 0, 0, 0, 0, (byte)flags, (byte)(striping >> 8), (byte)striping], referred);

    /// <summary>
    /// A colour palette segment (ITU-T T.88, 7.4.16): sRGB (bits 1 to 4 of its flags 1), three components of one byte each, two values (red and
    /// blue).
    /// </summary>
    private static readonly byte[] Dv3Palette = [0x02, 3, 1, .. D5U32(2), 0xFF, 0x00, 0x00, 0x00, 0x00, 0xFF];

    /// <summary>A single-byte coded comment (ITU-T T.88, 7.4.15.1): extension type 0x20000000, the name N, the value V, the closing byte.</summary>
    private static readonly byte[] Dv3Comment = [0x20, 0, 0, 0, (byte)'N', 0, (byte)'V', 0, 0];

    /// <summary>A string of a multi-byte coded comment (ITU-T T.88, 7.4.15.2): each character in two bytes (UCS-2, high byte first), then 0x0000.</summary>
    private static byte[] Dv3Ucs2(string text) => [.. text.SelectMany(c => new[] { (byte)(c >> 8), (byte)c }), 0, 0];

    // ------------------------------------------------------------ ITU-T T.88, 7.4.8.5 and 8.2: the page operator and the order of composition

    /// <summary>
    /// ITU-T T.88, 7.4.8.5, sentence 24 (with 7.4.1.5, sentences 4–10): when bit 6 of the page flags is 0, every direct region of the page uses
    /// the page's default combination operator. A page of 16 × 8 (default pixel 0) with the sample of list d1 drawn with the page's operator and a
    /// second immediate generic region of stripes that names another one — OR on a page of XOR, XOR or the operator 5 (no operator of 7.4.1.5)
    /// on a page of OR. Both are composed with the page's operator. Where the operator named would give other pixels — black stripes over black
    /// pixels of the sample — the image is reported as damaged (S-A A318); where it gives the same pixels (the stripes lie on white pixels only),
    /// the deviation is only noted (S-A A319). Noted as „page-operator“ either way.
    /// </summary>
    [Theory]
    [InlineData(2, 0, 8, 0, true)]
    [InlineData(2, 0, 2, 3, false)]
    [InlineData(0, 2, 8, 0, true)]
    [InlineData(0, 5, 8, 0, true)]
    public void Dv3_PageOperatorNotOverridden_DirectRegionWithAnotherOperator_ComposedWithThePagesOperator(int pageOperator, int regionOperator,
        int x, int y, bool differs)
    {
        var stripes = D1Bitmap(8, 4, (i, _) => i % 2 == 0);
        byte[] data =
        [
            .. D1Page(16, 8, pageOperator << 3), .. D1MmrRegion(1, D1Sample, 16, 8, op: pageOperator), .. D1MmrRegion(2, stripes, 8, 4, x, y, regionOperator),
        ];
        var expected = Dv3Composed(false, (D1Sample, 16, 8, 0, 0, pageOperator), (stripes, 8, 4, x, y, pageOperator));
        // the data give other pixels with the operator named (5 read as REPLACE, as an overriding page composes it) exactly where the case says so
        var named = Dv3Composed(false, (D1Sample, 16, 8, 0, 0, pageOperator), (stripes, 8, 4, x, y, Math.Min(regionOperator, 4)));
        Assert.Equal(differs, D1Picture(named, 16) != D1Picture(expected, 16));

        var (image, truncated, deviations) = D1Decode(data, 16, 8);
        Assert.Equal(D1Picture(expected, 16), D1Picture(image, 16));
        Assert.Equal(["page-operator"], deviations);
        Assert.Equal(differs, truncated);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.8.5, sentences 24, 29 and 30: on a page without bit 6, a refinement that refers to an intermediate region has the page's
    /// operator, as every region other than a refinement of the page. A page of OR (bits 1 and 5 set) with an intermediate generic region of
    /// XOR and the immediate refinement that takes it, at the same place and with the same operator XOR: the refined bitmap is composed with OR.
    /// On a black page XOR would give other pixels — reported as damaged (S-A A318); on a white page the same — only noted (S-A A319).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Dv3_PageOperatorNotOverridden_RefinementOfAnIntermediateRegionWithAnotherOperator_ComposedWithThePagesOperator(bool blackPage)
    {
        byte[] data =
        [
            .. D1Page(16, 8, (blackPage ? 0x04 : 0) | 0x02 | 0x20), .. D1nIntermediate(1, D1nDecoded, D1nXor),
            .. D1nRefinement(2, 42, D1nFirst, D1nDecoded, D1nXor, 1),
        ];
        var expected = Dv3Composed(blackPage, (D1nFirst, D1nRw, D1nRh, D1nRx, D1nRy, 0));
        var named = Dv3Composed(blackPage, (D1nFirst, D1nRw, D1nRh, D1nRx, D1nRy, D1nXor));
        Assert.Equal(blackPage, D1Picture(named, 16) != D1Picture(expected, 16));

        var (image, truncated, deviations) = D1Decode(data, 16, 8);
        Assert.Equal(D1Picture(expected, 16), D1Picture(image, 16));
        Assert.Equal(["page-operator"], deviations);
        Assert.Equal(blackPage, truncated);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.8.5, sentences 24 and 30, and 8.2, sentences 35–38 (step 5 c): on a page without bit 6 whose operator is XOR, the direct
    /// regions use XOR, and an immediate refinement that refers to no region uses REPLACE — it refines a part of the page and replaces it. Two
    /// generic regions of XOR that overlap, then a refinement of the page over a part of both: the regions combine by XOR, the part the refinement
    /// covers is its refined bitmap, coded against the page as the two regions left it. Nothing breaks a rule: undamaged, nothing noted.
    /// </summary>
    [Fact]
    public void Dv3_PageOperatorXorNotOverridden_RefinementOfThePageWithReplace_ReplacesItsPart()
    {
        var first = D1Bitmap(8, 4, (x, y) => (x + y) % 2 == 0);
        var second = D1Bitmap(8, 4, (x, y) => y == 0 || x == 0 || x == 7);
        var drawn = Dv3Composed(false, (first, 8, 4, 2, 1, 2), (second, 8, 4, 6, 3, 2));
        byte[] data =
        [
            .. D1Page(16, 8, 2 << 3 | 0x02), .. D1MmrRegion(1, first, 8, 4, 2, 1, 2), .. D1MmrRegion(2, second, 8, 4, 6, 3, 2),
            .. D1Segment(3, 42, [.. D1RegionInfo(8, 4, 4, 2, 4), 0x01, .. D1RefineTemplate1(D1nThird, Dv3Crop(drawn, 4, 2, 8, 4), 8, 4)]),
        ];
        var expected = Dv3Composed(false, (first, 8, 4, 2, 1, 2), (second, 8, 4, 6, 3, 2), (D1nThird, 8, 4, 4, 2, 4));
        // composed with the page's XOR instead of replacing its part, the refined bitmap would give other pixels
        Assert.NotEqual(D1Picture(expected, 16), D1Picture(Dv3Composed(false, (first, 8, 4, 2, 1, 2), (second, 8, 4, 6, 3, 2), (D1nThird, 8, 4, 4, 2, 2)), 16));

        var (image, truncated, deviations) = D1Decode(data, 16, 8);
        Assert.Equal(D1Picture(expected, 16), D1Picture(image, 16));
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    /// <summary>
    /// ITU-T T.88, 8.2, sentences 86–91: the immediate regions that precede a refinement of the page are drawn before it, and those that follow
    /// it after it. A page of OR (bit 6 0, bit 1 set) with the sample of list d1, a refinement of the page (REPLACE) over a part of it, and a
    /// generic region over the same part: that part is the refined bitmap — coded against the sample — combined with the later region by OR.
    /// Drawn in another order, the part would differ. Undamaged, nothing noted.
    /// </summary>
    [Fact]
    public void Dv3_RefinementOfThePageBetweenTwoRegions_DrawnInTheOrderOfTheSegments()
    {
        var later = D1Bitmap(8, 4, (x, y) => y == 0 || x == 7);
        byte[] data =
        [
            .. D1Page(16, 8, 0x02), .. D1MmrRegion(1, D1Sample, 16, 8),
            .. D1Segment(2, 42, [.. D1RegionInfo(8, 4, 4, 2, 4), 0x01, .. D1RefineTemplate1(D1nFirst, Dv3Crop(D1Sample, 4, 2, 8, 4), 8, 4)]),
            .. D1MmrRegion(3, later, 8, 4, 4, 2),
        ];
        var expected = Dv3Composed(false, (D1Sample, 16, 8, 0, 0, 0), (D1nFirst, 8, 4, 4, 2, 4), (later, 8, 4, 4, 2, 0));
        Assert.NotEqual(D1Picture(expected, 16), D1Picture(Dv3Composed(false, (D1Sample, 16, 8, 0, 0, 0), (later, 8, 4, 4, 2, 0), (D1nFirst, 8, 4, 4, 2, 4)), 16));

        var (image, truncated, deviations) = D1Decode(data, 16, 8);
        Assert.Equal(D1Picture(expected, 16), D1Picture(image, 16));
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    // ------------------------------------------------------------ ITU-T T.88, 7.4.1.5: the reserved bits of the region segment flags

    /// <summary>
    /// ITU-T T.88, 7.4.1.5, sentence 19: bits 4 to 7 of the region segment flags are reserved and 0. A generic, a text, a halftone and a refinement
    /// region with one of them set read as the same stream without it: the same image, not reported as damaged, the deviation noted as
    /// „reserved“ and nothing else (S-A A319).
    /// </summary>
    [Theory]
    [InlineData("generic")]
    [InlineData("text")]
    [InlineData("halftone")]
    [InlineData("refinement")]
    public void Dv3_RegionSegmentFlags_ReservedBitSet_ReadAsWithoutItAndNoted(string kind)
    {
        var (width, height) = kind switch { "text" => (16, 4), "halftone" => (8, 4), _ => (16, 8) };
        byte[] Stream(int bit) => kind switch
        {
            "generic" => [.. D1Page(16, 8), .. D1Segment(1, 38, Dv3RegionFlags([.. D1RegionInfo(16, 8, 0, 0, 0), 0x01, .. D1Mmr(D1Sample, 16, 8)], bit))],
            "text" => D7TextPage(16, 4, Dv3RegionFlags(D5TextLine(16, 4, D7Symbols, D7Line), bit)),
            "halftone" => [.. D5PageInfo(8, 4), .. D5Segment(1, 16, D6Patterns()), .. D5Segment(2, 22, Dv3RegionFlags(D6Halftone(0, 2, 1), bit), 1)],
            _ =>
            [
                .. D1Page(16, 8, 0x02), .. D1MmrRegion(1, D1Sample, 16, 8),
                .. D1Segment(2, 42, Dv3RegionFlags([.. D1RegionInfo(8, 4, 4, 2, 4), 0x01, .. D1RefineTemplate1(D1nFirst, Dv3Crop(D1Sample, 4, 2, 8, 4), 8, 4)], bit)),
            ],
        };
        var (plain, plainTruncated, plainDeviations) = D5Decode(Stream(0), width, height);
        Assert.False(plainTruncated);
        Assert.Empty(plainDeviations);
        foreach (var bit in new[] { 0x10, 0x20, 0x40, 0x80 })
        {
            var (image, truncated, deviations) = D5Decode(Stream(bit), width, height);
            Assert.Equal(plain, image);
            Assert.False(truncated);
            Assert.Equal(["reserved"], deviations);
        }
    }

    // ------------------------------------------------------------ ITU-T T.88, 7.4.3.1.6: table segments that can code OOB

    /// <summary>
    /// ITU-T T.88, 7.4.3.1.6, sentence 15: the table segments a Huffman text region takes for SBHUFFFS, SBHUFFDT, SBHUFFRDW and SBHUFFRSIZE cannot
    /// code OOB. One such table that can — HTOOB 1 —, whose OOB the data never use, gives every value the code it has in the table as written,
    /// the code the encoder used: one instance coded with it (FS, the two DT, or the RDW and the refinement size of a refined instance) is drawn
    /// as coded, the image not reported as damaged, the table noted as „oob-unused“ (S-A A319), as in a symbol dictionary
    /// (<see cref="D6n_SymbolDictionary_TableThatCanCodeOob_Unused_ChangesNothing"/>).
    /// </summary>
    [Theory]
    [InlineData("SBHUFFFS")]
    [InlineData("SBHUFFDT")]
    [InlineData("SBHUFFRDW")]
    [InlineData("SBHUFFRSIZE")]
    public void Dv3_HuffmanTextRegion_TableSegmentThatCanCodeOob_Unused_DrawnAsCodedAndNoted(string field)
    {
        var refine = field is "SBHUFFRDW" or "SBHUFFRSIZE";
        var instance = refine ? new D4Instance(2, 0, 1, new D4Refined(1, 0, 0, 0, D4Shifted(D4Flag, 4, 4, 0, 0))) : new D4Instance(2, 0, 1);
        var text = new D4Text(10, 8, new D4Strip(0, instance)) { Refine = refine, InitialStripT = 1 };
        var (codes, selections, table) = field switch
        {
            "SBHUFFFS" => (D4StandardCodes with { Fs = v => D4TableCode(0, 7, v) }, 3, D4Table(0, 7, oob: true)),
            "SBHUFFDT" => (D4StandardCodes with { Dt = v => D4TableCode(0, 2, v) }, 3 << 4, D4Table(0, 2, oob: true)),
            "SBHUFFRDW" => (D4StandardCodes with { Rdw = v => D4TableCode(0, 2, v) }, 3 << 6, D4Table(0, 2, oob: true)),
            _ => (D4StandardCodes with { RSize = v => D4TableCode(0, 7, v) }, 1 << 14, D4Table(0, 7, oob: true)),
        };
        var (image, truncated, deviations) = D4Decode(D4TextPage(text, D4Symbols, codes, selections, table), text.Width, text.Height);
        Assert.Equal(D4Expected(text, D4Symbols).ToString(), image.ToString());
        Assert.False(truncated);
        Assert.Equal(["oob-unused"], deviations);
    }

    // ------------------------------------------------------------ ITU-T T.88, 7.2.5 and 7.3.1: references

    /// <summary>
    /// The stream of <see cref="Dv3_SegmentsThatReferToNone_WithAReference_ReadAsWithoutItAndNoted"/>: page 8 × 4 (segment 2) and the segment of
    /// <paramref name="type"/> with the segments it needs; with <paramref name="refer"/> it refers to segment 1, the table of the globals, read
    /// before it — an extension refers to the table, the page information and a generic region.
    /// </summary>
    private static byte[] Dv3ReferringStream(int type, bool refer)
    {
        byte[] r = refer ? [1] : [];
        var bitmap = D5Bitmap.Noise(8, 4, 97);
        byte[] Generic(int number) => D5Segment(number, 38, D5GenericRegion(bitmap));
        return type switch
        {
            16 => [.. Dv3PageInfo(2, 8, 4), .. D5Segment(3, 16, D6Patterns(), r), .. D5Segment(4, 22, D6Halftone(0, 2, 1), 3)],
            36 =>
            [
                .. Dv3PageInfo(2, 8, 4, 0x22), .. D5Segment(3, 36, D5GenericRegion(bitmap), r),
                .. D5Segment(4, 42, [.. D5RegionInfo(8, 4), 0x01, .. new D5Arith().Refine(bitmap, bitmap, 0, 0, 1).Finish()], 3),
            ],
            38 or 39 => [.. Dv3PageInfo(2, 8, 4), .. D5Segment(3, type, D5GenericRegion(bitmap), r)],
            48 => [.. Dv3PageInfo(2, 8, 4, referred: r), .. Generic(3)],
            49 => [.. Dv3PageInfo(2, 8, 4), .. Generic(3), .. D5Segment(4, 49, [], r)],
            50 => [.. Dv3PageInfo(2, 8, 4, striping: 0x8004), .. Generic(3), .. D5Segment(4, 50, D5U32(3), r)],
            51 => [.. Dv3PageInfo(2, 8, 4), .. Generic(3), .. D5Segment(4, 51, 0, [], r)],
            52 => [.. Dv3PageInfo(2, 8, 4), .. D5Segment(3, 52, [0, 0, 0, 0], r), .. Generic(4)],
            53 => [.. Dv3PageInfo(2, 8, 4), .. D5Segment(3, 53, D6Table(5), r), .. Generic(4)],
            54 => [.. Dv3PageInfo(2, 8, 4), .. D5Segment(3, 54, Dv3Palette, r), .. Generic(4)],
            _ => [.. Dv3PageInfo(2, 8, 4), .. Generic(3), .. D5Segment(4, 62, Dv3Comment, refer ? [1, 2, 3] : [])],
        };
    }

    /// <summary>
    /// ITU-T T.88, 7.3.1, sentences 7, 9 and 15–22: a pattern dictionary, a generic region (types 36, 38, 39), the page information, the end of
    /// the page, the end of a stripe, the end of the file, profiles, a table and a colour palette refer to no segment; an extension (sentence 21)
    /// may refer to any number of segments of any type. Each with a reference to a table read before it (in the globals) beside the same stream
    /// without: the same image, not reported as damaged, the reference noted as „references“ (S-A A319) — besides what the stream notes without it
    /// („end“ for the ends of page and file, „palette“ for the palette). An extension referring to the table, the page information and a generic
    /// region notes nothing.
    /// </summary>
    [Theory]
    [InlineData(16)]
    [InlineData(36)]
    [InlineData(38)]
    [InlineData(39)]
    [InlineData(48)]
    [InlineData(49)]
    [InlineData(50)]
    [InlineData(51)]
    [InlineData(52)]
    [InlineData(53)]
    [InlineData(54)]
    [InlineData(62)]
    public void Dv3_SegmentsThatReferToNone_WithAReference_ReadAsWithoutItAndNoted(int type)
    {
        var globals = D5Segment(1, 53, 0, D6Table(0));
        string[] plainNotes = type switch { 49 or 51 => ["end"], 54 => ["palette"], _ => [] };
        string[] notes = type == 62 ? plainNotes : [.. plainNotes.Append("references").Order(StringComparer.Ordinal)];
        var (plain, plainTruncated, plainDeviations) = D5Decode(Dv3ReferringStream(type, false), 8, 4, globals);
        var (image, truncated, deviations) = D5Decode(Dv3ReferringStream(type, true), 8, 4, globals);
        Assert.Equal(plain, image);
        Assert.False(plainTruncated);
        Assert.False(truncated);
        Assert.Equal(notes, deviations);
        Assert.Equal(plainNotes, plainDeviations);
    }

    /// <summary>
    /// ITU-T T.88, 7.2.5, sentences 5 and 6 (with 7.3.1, sentence 9): a segment refers only to segments with lower numbers, and an immediate
    /// generic region refers to none. One (segment 2) that refers to the table segment 5 — in the stream before it, or behind it — reads nothing
    /// from it: the image as without the reference, not reported as damaged, the reference noted as „references“ (S-A A319); where segment 5
    /// stands before segment 2, the numbers that do not rise are noted as „numbers“ besides.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Dv3_GenericRegionReferringToAHigherNumber_ReadAsWithoutItAndNoted(bool tableBefore)
    {
        var bitmap = D5Bitmap.Noise(8, 4, 101);
        byte[] Stream(params byte[] referred) => tableBefore
            ? [.. D5PageInfo(8, 4), .. D5Segment(5, 53, D6Table(0)), .. D5Segment(2, 38, D5GenericRegion(bitmap), referred)]
            : [.. D5PageInfo(8, 4), .. D5Segment(2, 38, D5GenericRegion(bitmap), referred), .. D5Segment(5, 53, D6Table(0))];
        var (image, truncated, deviations) = D5Decode(Stream(5), 8, 4);
        Assert.Equal(bitmap.PdfBits(), image);
        Assert.False(truncated);
        Assert.Equal(tableBefore ? ["numbers", "references"] : ["references"], deviations);
    }

    // ------------------------------------------------------------ ITU-T T.88, 7.4.15: comments

    /// <summary>
    /// ITU-T T.88, 7.4.15.1, sentences 4 and 5 (with 7.3.1, sentence 21): a single-byte coded comment associated with page 1 that refers to a
    /// segment holds comments on that segment, one that refers to none comments on the page. One referring to the immediate generic region
    /// read before it and one referring to nothing are passed over: the image as without them, undamaged, nothing noted.
    /// </summary>
    [Fact]
    public void Dv3_CommentsOnARegionAndOnThePage_PassedOver()
    {
        var bitmap = D5Bitmap.Noise(8, 4, 103);
        byte[] plain = [.. D5PageInfo(8, 4), .. D5Segment(1, 38, D5GenericRegion(bitmap))];
        byte[] commented = [.. plain, .. D5Segment(2, 62, Dv3Comment, 1), .. D5Segment(3, 62, Dv3Comment)];
        var (image, truncated, deviations) = D5Decode(commented, 8, 4);
        Assert.Equal(D5Decode(plain, 8, 4).Image, image);
        Assert.Equal(bitmap.PdfBits(), image);
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.15 and 7.4.15.2, sentences 1–3: a multi-byte coded comment (extension type 0x20000002) holds pairs of name and value as a
    /// single-byte coded comment does, each character in two bytes (UCS-2), each string ended by 0x0000 and the last pair followed by another.
    /// One of two pairs, with characters beyond ISO/IEC 8859-1, in front of a generic region is passed over: the image as without it, undamaged,
    /// nothing noted.
    /// </summary>
    [Fact]
    public void Dv3_MultiByteComment_PassedOver()
    {
        var bitmap = D5Bitmap.Noise(8, 4, 107);
        byte[] comment = [0x20, 0, 0, 0x02, .. Dv3Ucs2("Note"), .. Dv3Ucs2("Preis 5 \u20AC"), .. Dv3Ucs2("Ort"), .. Dv3Ucs2("\u00C9cole \u4E2D"), 0, 0];
        byte[] plain = [.. D5PageInfo(8, 4), .. D5Segment(2, 38, D5GenericRegion(bitmap))];
        byte[] commented = [.. D5PageInfo(8, 4), .. D5Segment(1, 62, comment), .. D5Segment(2, 38, D5GenericRegion(bitmap))];
        var (image, truncated, deviations) = D5Decode(commented, 8, 4);
        Assert.Equal(D5Decode(plain, 8, 4).Image, image);
        Assert.Equal(bitmap.PdfBits(), image);
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    // ------------------------------------------------------------ ISO 32000-2, 7.4.7 and ITU-T T.88, 7.4.16: colour

    /// <summary>
    /// ISO 32000-2, 7.4.7, sentences 1–3, and ITU-T T.88, 7.3, 7.4.16: a PDF image holds bilevel JBIG2 data, and a colour palette segment (type 54)
    /// is not to be present. One in front of a bilevel generic region is passed over: on the way of the display the image mask paints the sample
    /// and the document reports no damaged stream; read through the filter the image is the one without the segment, not reported as damaged,
    /// the palette noted as „palette“ (S-A A319).
    /// </summary>
    [Fact]
    public void Dv3_ColourPaletteSegment_BeforeABilevelRegion_PassedOverAndNoted()
    {
        byte[] without = [.. D1Page(16, 8), .. D1MmrRegion(2, D1Sample, 16, 8)];
        byte[] with = [.. D1Page(16, 8), .. D1Segment(1, 54, Dv3Palette), .. D1MmrRegion(2, D1Sample, 16, 8)];
        using (var doc = PdfDocument.Open(D1PageWithImage("/Width 16 /Height 8 /ImageMask true /BitsPerComponent 1 /Filter /JBIG2Decode", with)))
        {
            Assert.Equal(D1Picture(D1Sample, 16), D1Picture(D1Painted(D1ImageOf(doc), doc), 16));
            Assert.DoesNotContain(D1DamagedNotice, doc.Problems);
        }
        var (plain, plainTruncated, plainDeviations) = D1Decode(without, 16, 8);
        Assert.False(plainTruncated);
        Assert.Empty(plainDeviations);
        var (image, truncated, deviations) = D1Decode(with, 16, 8);
        Assert.Equal(D1Picture(plain, 16), D1Picture(image, 16));
        Assert.False(truncated);
        Assert.Equal(["palette"], deviations);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.7, sentences 1–3, and ITU-T T.88, 7.4.8.5, sentences 26–28: bit 7 of the page flags says the page might hold coloured
    /// segments, which a PDF image does not. A page with the bit set whose regions are all bilevel (no colour extension flag) reads as the same
    /// page without it: the display paints the sample without a damaged stream, and through the filter the image is the same, not reported as
    /// damaged, the bit noted as „colour“ (S-A A319).
    /// </summary>
    [Fact]
    public void Dv3_PageMightContainColouredSegments_OnlyBilevelRegions_ReadAsWithoutTheBitAndNoted()
    {
        byte[] Stream(int flags) => [.. D1Page(16, 8, flags), .. D1MmrRegion(1, D1Sample, 16, 8)];
        using (var doc = PdfDocument.Open(D1PageWithImage("/Width 16 /Height 8 /ImageMask true /BitsPerComponent 1 /Filter /JBIG2Decode", Stream(0x80))))
        {
            Assert.Equal(D1Picture(D1Sample, 16), D1Picture(D1Painted(D1ImageOf(doc), doc), 16));
            Assert.DoesNotContain(D1DamagedNotice, doc.Problems);
        }
        var (plain, plainTruncated, plainDeviations) = D1Decode(Stream(0), 16, 8);
        Assert.False(plainTruncated);
        Assert.Empty(plainDeviations);
        var (image, truncated, deviations) = D1Decode(Stream(0x80), 16, 8);
        Assert.Equal(D1Picture(plain, 16), D1Picture(image, 16));
        Assert.False(truncated);
        Assert.Equal(["colour"], deviations);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.8.5, sentence 28: with bit 7 of the page flags the background of the page is transparent, whatever bit 2 (the page
    /// default pixel value) says — in a 1-bit image the pixels nothing paints, 0. A page with bits 7 and 2 and one region over it combined
    /// with OR shows the region as on a page with the default pixel 0, noted; the same page without bit 7 starts black and shows black
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1506).
    /// </summary>
    [Fact]
    public void Dv3_PageMightContainColouredSegments_DefaultPixel1_TheBackgroundIsTransparent()
    {
        byte[] Stream(int flags) => [.. D1Page(16, 8, flags), .. D1MmrRegion(1, D1Sample, 16, 8)];
        var (white, _, _) = D1Decode(Stream(0), 16, 8);
        var (black, blackTruncated, blackDeviations) = D1Decode(Stream(0x04), 16, 8);
        Assert.False(blackTruncated);
        Assert.Empty(blackDeviations);
        Assert.NotEqual(D1Picture(white, 16), D1Picture(black, 16));
        var (image, truncated, deviations) = D1Decode(Stream(0x84), 16, 8);
        Assert.Equal(D1Picture(white, 16), D1Picture(image, 16));
        Assert.False(truncated);
        Assert.Equal(["colour"], deviations);
    }

    // ------------------------------------------------------------ what saving and compressing keep

    /// <summary>
    /// ISO 32000-2, 7.4.7, sentences 1–3, and ITU-T T.88, 7.4.14, sentences 9 and 10: the program changes no single segment of a JBIG2 stream it
    /// takes over. An image XObject (an image mask or a 1-bit grey image) whose stream holds a colour palette segment and a page information with
    /// bit 7 of its flags — or, with /JBIG2Globals, a page information, a generic region and a dependent extension (bit 30 set, bit 31 not)
    /// referring to the region — keeps its filter, its stream and its globals byte for byte when the file is saved and when it is compressed
    /// (lossless and for the screen, both with JBIG2 for bilevel images).
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Dv3_ForeignJbig2Stream_ColourOrDependentExtension_KeptByteForByte(bool dependentExtension, bool mask)
    {
        byte[] data = dependentExtension
            ? [.. Dv3PageInfo(2, 16, 8), .. D1MmrRegion(3, D1Sample, 16, 8), .. D1Segment(4, 62, [0x40, 0x00, 0x12, 0x34, 0xDE, 0xAD, 0xBE, 0xEF], 3)]
            : [.. D1Page(16, 8, 0x80), .. D1Segment(1, 54, Dv3Palette), .. D1MmrRegion(2, D1Sample, 16, 8)];
        var globals = D5Segment(1, 53, 0, D6Table(0));
        var kind = mask ? "/ImageMask true" : "/ColorSpace /DeviceGray";
        var file = dependentExtension
            ? D1PageWithImage($"/Width 16 /Height 8 {kind} /BitsPerComponent 1 /Filter /JBIG2Decode /DecodeParms << /JBIG2Globals 6 0 R >>", data,
                $"<< /Length {globals.Length} >>\nstream\n{Encoding.Latin1.GetString(globals)}\nendstream")
            : D1PageWithImage($"/Width 16 /Height 8 {kind} /BitsPerComponent 1 /Filter /JBIG2Decode", data);
        PdfSaveOptions[] saves =
        [
            new(),
            new() { Compression = CompressionSettings.For(CompressionPreset.Lossless), ImageCodec = Rendering.SkiaImageCodec.Instance },
            new() { Compression = CompressionSettings.For(CompressionPreset.Screen), ImageCodec = Rendering.SkiaImageCodec.Instance },
        ];
        Assert.All(saves.Skip(1), options => Assert.Equal(BilevelMethod.Jbig2, options.Compression!.BilevelCodec));
        foreach (var options in saves)
        {
            using var original = PdfDocument.Open(file);
            using var output = new MemoryStream();
            PdfWriter.Write(original, PageItem.From(original), output, options);
            using var copy = PdfDocument.Open(output.ToArray());
            var image = D1ImageOf(copy);
            Assert.Equal("JBIG2Decode", image.Dictionary.GetName(PdfName.Filter)?.Value);
            Assert.Equal(data, copy.GetRawStreamData(image));
            var copiedGlobals = image.Dictionary.GetDictionary(PdfName.DecodeParms)?.GetStream(PdfName.Get("JBIG2Globals"));
            if (dependentExtension)
            {
                Assert.NotNull(copiedGlobals);
                Assert.Equal(globals, copy.GetRawStreamData(copiedGlobals));
            }
            else
            {
                Assert.Null(copiedGlobals);
            }
        }
    }
}
