using PdfKnead.Core.Pdf.Filters;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// ITU-T T.88 (08/2018), the segment header (7.2), segment types and references (7.3) and the symbol dictionary segment (7.4.2), read from
/// streams that break them; the streams come from the helpers of part d5.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>A code table segment (ITU-T T.88, 7.4.13, B.2) of one line: the value <paramref name="low"/> has the code 0, OOB the code 1.</summary>
    private static byte[] D6Table(long low, bool oob = false) =>
        [(byte)(oob ? 1 : 0), .. D5U32(low), .. D5U32(low + 1), (byte)(oob ? 0x88 : 0x80)];   // HTPS 1, HTRS 1: the line "1 0", lower 0, upper 0 (, OOB 1)

    /// <summary>
    /// A Huffman text region of 8 × 4 (ITU-T T.88, 7.4.3) of one instance, with the flags <paramref name="flags"/> and the Huffman flags
    /// <paramref name="huffFlags"/>: the symbol ID table of one symbol of code length 1 (7.4.3.1.7), then the coded <paramref name="data"/>.
    /// </summary>
    private static byte[] D6HuffmanText(int flags, int huffFlags, string data)
    {
        var table = new D5Bits().Value(0, 4).Value(1, 4);
        for (var i = 2; i < 35; i++) table.Value(0, 4);   // run code lengths: only RUNCODE1, of length 1
        table.Code("0");                                    // the symbol's code length: 1
        return [.. D5RegionInfo(8, 4), (byte)(flags >> 8), (byte)flags, (byte)(huffFlags >> 8), (byte)huffFlags, .. D5U32(1),
            .. table.ToArray(), .. new D5Bits().Code(data).ToArray()];
    }

    /// <summary>
    /// The instance of <see cref="D6HuffmanText"/> with the standard tables of ITU-T T.88: STRIPT and DT 1 (B.11), FS 0 (B.6), the ID, the end of the strip
    /// (B.8); the symbol at the top left.
    /// </summary>
    private const string D6PlainInstance = "0 0 000000000 0 01";

    /// <summary>A noisy bitmap of 16 × 8 and the page of it: page information and one immediate generic region (segment 1).</summary>
    private static (D5Bitmap Bitmap, byte[] Stream) D6NoisyPage(uint seed = 11)
    {
        var bitmap = D5Bitmap.Noise(16, 8, seed);
        return (bitmap, [.. D5PageInfo(16, 8), .. D5Segment(1, 38, D5GenericRegion(bitmap))]);
    }

    /// <summary>
    /// ITU-T T.88, 7.2.4, sentences 18, 20, 22, 24, 41, 43, 45 and 46: the retain bits of referred-to segments a segment does not have are 0.
    /// Set without a reference, in the page information and in a region, they change nothing in the image: passed over (S-A A319). What
    /// the program writes has no references and no retain bits: <see cref="Jbig2EncoderTests.Encoded_OnlyTheSegmentsPdfAllows"/>.
    /// </summary>
    [Fact]
    public void D6_SegmentHeader_RetainBitsWithoutReferences_ChangeNothing()
    {
        var (bitmap, stream) = D6NoisyPage();
        stream[5] = 0x1E;        // the page information: count 0, the retain bits of referred-to segments 1 to 4
        stream[30 + 5] = 0x1E;   // the generic region
        var (image, truncated, _) = D5Decode(stream, 16, 8);
        Assert.False(truncated);
        Assert.Equal(bitmap.PdfBits(), image);
    }

    /// <summary>
    /// ITU-T T.88, 7.2.4, sentences 11 and 26: the count of referred-to segments in the three top bits is 0 to 4, or 7 for the long form; 5 and
    /// 6 are not allowed, and what the bytes behind mean is open. A region whose header says 5 or 6 is read, the image is reported as
    /// damaged (S-A A318).
    /// </summary>
    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    public void D6_SegmentHeader_ReferredCountFiveOrSix_IsReported(int count)
    {
        var bitmap = D5Bitmap.Noise(16, 8, 11);
        byte[] region = D5GenericRegion(bitmap);
        byte[] segment = [0, 0, 0, 1, 38, (byte)(count << 5), .. new byte[count], 1, .. D5U32(region.Length), .. region];
        var (image, truncated, _) = D5Decode([.. D5PageInfo(16, 8), .. segment], 16, 8);
        Assert.Equal(bitmap.PdfBits(), image);
        Assert.True(truncated);
    }

    /// <summary>A black symbol of 2 × 2 for the dictionaries and text regions of this part.</summary>
    private static readonly D5Bitmap D6Square = D5Bitmap.Of("##", "##");

    /// <summary>
    /// ITU-T T.88, 7.2.5, sentences 5 and 6: a segment refers only to segments with lower numbers. A text region (segment 1) that refers to a
    /// dictionary (segment 2) behind it has no symbols when it is read: reported (S-A A318).
    /// </summary>
    [Fact]
    public void D6_Reference_ToALaterSegment_IsReported()
    {
        byte[] stream =
        [
            .. D5PageInfo(8, 4), .. D5Segment(1, 6, D5TextLine(8, 4, [D6Square], [(0, 1)]), 2), .. D5Segment(2, 0, D5Dictionary(D6Square)),
        ];
        var (_, truncated, deviations) = D5Decode(stream, 8, 4);
        Assert.True(truncated);
        Assert.Contains("reference", deviations);
    }

    /// <summary>
    /// ITU-T T.88, 7.2.5, sentences 5 and 6: the same reference to a higher number, with the dictionary placed before the text region in the
    /// stream. The reference breaks the rule, and a reader that resolves only lower numbers finds no symbols: the region is drawn as coded
    /// and the image reported as damaged (S-A A318).
    /// </summary>
    [Fact]
    public void D6_Reference_ToAHigherNumberReadBefore_IsDrawnAndReported()
    {
        byte[] stream =
        [
            .. D5PageInfo(8, 4), .. D5Segment(2, 0, D5Dictionary(D6Square)), .. D5Segment(1, 6, D5TextLine(8, 4, [D6Square], [(0, 1)]), 2),
        ];
        var (image, truncated, _) = D5Decode(stream, 8, 4);
        Assert.Equal(D5Expected(8, 4, [D6Square], (0, 1)), image);
        Assert.True(truncated);
    }

    /// <summary>
    /// ITU-T T.88, 7.2.7, sentences 3 and 5–7: the data length may be unknown (0xFFFFFFFF) only for an immediate generic region; the end is
    /// found from the end marker and the row count behind it. An immediate lossless generic region (type 39) of unknown length is one and
    /// reads as type 38; an intermediate one (type 36) is found the same way and changes nothing (S-A A319). What the program writes has a
    /// known length in every segment: <see cref="Jbig2EncoderTests.Encoded_OnlyTheSegmentsPdfAllows"/>.
    /// </summary>
    [Fact]
    public void D6_GenericRegionOfUnknownLength_IntermediateAndLossless()
    {
        var bitmap = D5Bitmap.Noise(16, 8, 13);
        byte[] Unknown(int number, int type) => [0, 0, 0, (byte)number, (byte)type, 0, 1, 0xFF, 0xFF, 0xFF, 0xFF, .. D5GenericRegion(bitmap), .. D5U32(8)];

        var (image, truncated, deviations) = D5Decode([.. D5PageInfo(16, 8), .. Unknown(1, 39)], 16, 8);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(bitmap.PdfBits(), image);

        byte[] refinement = [.. D5RegionInfo(16, 8), 0x01, .. new D5Arith().Refine(bitmap, bitmap, 0, 0, 1).Finish()];
        (image, truncated, deviations) = D5Decode([.. D5PageInfo(16, 8, 0x22), .. Unknown(1, 36), .. D5Segment(2, 42, refinement, 1)], 16, 8);
        Assert.False(truncated);
        Assert.All(deviations, d => Assert.Equal("length", d));
        Assert.Equal(bitmap.PdfBits(), image);
    }

    /// <summary>
    /// ITU-T T.88, 7.3, sentences 4 and 31: segment types other than those listed are reserved and not used; what a segment of such a type
    /// means is open. One between the page information and a region is passed over by its length, the page drawn, and the image
    /// reported as damaged (S-A A318).
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(63)]
    public void D6_ReservedSegmentType_IsReported(int type)
    {
        var bitmap = D5Bitmap.Noise(16, 8, 11);
        byte[] stream = [.. D5PageInfo(16, 8), .. D5Segment(1, type, [0, 0, 0, 0]), .. D5Segment(2, 38, D5GenericRegion(bitmap))];
        var (image, truncated, _) = D5Decode(stream, 16, 8);
        Assert.Equal(bitmap.PdfBits(), image);
        Assert.True(truncated);
    }

    /// <summary>
    /// Patterns of 4 × <paramref name="height"/> (ITU-T T.88, 6.7, 7.4.4) coded with MMR: white, the left half black, all black (GRAYMAX 2),
    /// with the flags <paramref name="flags"/> (HDMMR in bit 0); a width or height 0 leaves them without data.
    /// </summary>
    private static byte[] D6Patterns(int flags = 0x01, int width = 4, int height = 4)
    {
        var rows = new byte[height * 2];
        for (var y = 0; y < height; y++)
        {
            rows[y * 2] = 0b0000_1100;       // pattern 0 (x 0–3) white, pattern 1 (x 4–7) left half black
            rows[y * 2 + 1] = 0b1111_0000;   // pattern 2 (x 8–11) black
        }
        var mmr = width == 0 || height == 0 ? [] : CcittEncoder.EncodeG4(rows, 12, height, 2, blackIs1: true);
        return [(byte)flags, (byte)width, (byte)height, .. D5U32(2), .. mmr];
    }

    /// <summary>
    /// A halftone region (ITU-T T.88, 7.4.5) of 8 × 4 coded with MMR, with a grid of one row of cells 4 pixels apart, the cells' grey values
    /// <paramref name="grays"/> (two bit planes, Gray-coded, C.5) and the flags <paramref name="flags"/> added to HMMR.
    /// </summary>
    private static byte[] D6Halftone(int flags, params int[] grays)
    {
        byte Plane(int bit)
        {
            var row = 0;
            for (var i = 0; i < grays.Length; i++) row |= ((grays[i] ^ grays[i] >> 1) >> bit & 1) << (7 - i);
            return (byte)row;
        }
        var planes = new[] { 1, 0 }.SelectMany(bit => CcittEncoder.EncodeG4([Plane(bit)], grays.Length, 1, 1, blackIs1: true)).ToArray();
        return [.. D5RegionInfo(8, 4), (byte)(0x01 | flags), .. D5U32(grays.Length), .. D5U32(1), .. D5U32(0), .. D5U32(0), 4, 0, 0, 0, .. planes];
    }

    /// <summary>
    /// ITU-T T.88, 7.3.1, sentences 1, 2, 7, 9 and 15–20: page information, generic regions, pattern dictionaries, tables and the end of the
    /// page refer to no segment. Such references change nothing they read: the page is drawn as without them (S-A A319).
    /// </summary>
    [Fact]
    public void D6_ReferencesOfSegmentsThatUseNone_ChangeNothing()
    {
        var bitmap = D5Bitmap.Noise(16, 8, 17);
        byte[] page = [.. D5U32(16), .. D5U32(8), 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        byte[] stream =
        [
            .. D5Segment(1, 53, D6Table(0)), .. D5Segment(2, 48, page, 1), .. D5Segment(3, 16, D6Patterns(), 1), .. D5Segment(4, 53, D6Table(0), 1),
            .. D5Segment(5, 38, D5GenericRegion(bitmap), 1), .. D5Segment(6, 49, [], 1),
        ];
        var (image, truncated, _) = D5Decode(stream, 16, 8);
        Assert.False(truncated);
        Assert.Equal(bitmap.PdfBits(), image);
    }

    /// <summary>
    /// ITU-T T.88, 7.3.1, sentence 8: a halftone region refers to exactly one pattern dictionary. One without, or referring to a table instead,
    /// has no patterns: refused as damage. With its pattern dictionary it is drawn.
    /// </summary>
    [Fact]
    public void D6_HalftoneWithoutPatternDictionary_IsRefused()
    {
        var (image, truncated, _) = D5Decode([.. D5PageInfo(8, 4), .. D5Segment(1, 16, D6Patterns()), .. D5Segment(2, 22, D6Halftone(0, 2, 1), 1)], 8, 4);
        Assert.False(truncated);
        Assert.Equal(0x03, image[0]);   // the black cell, then the cell with its left half black (PDF: 0 = black)

        (_, truncated, _) = D5Decode([.. D5PageInfo(8, 4), .. D5Segment(1, 16, D6Patterns()), .. D5Segment(2, 22, D6Halftone(0, 2, 1))], 8, 4);
        Assert.True(truncated);
        (_, truncated, _) = D5Decode([.. D5PageInfo(8, 4), .. D5Segment(1, 53, D6Table(0)), .. D5Segment(2, 22, D6Halftone(0, 2, 1), 1)], 8, 4);
        Assert.True(truncated);
    }

    /// <summary>
    /// ITU-T T.88, 7.3.1, sentences 12 and 14: a refinement region refers only to an intermediate region. One referring to an immediate
    /// region, which keeps no bitmap, has no reference: reported (S-A A318).
    /// </summary>
    [Fact]
    public void D6_RefinementOfAnImmediateRegion_IsReported()
    {
        var bitmap = D5Bitmap.Noise(16, 8, 19);
        byte[] refinement = [.. D5RegionInfo(16, 8), 0x01, .. new D5Arith().Refine(bitmap, bitmap, 0, 0, 1).Finish()];
        byte[] stream = [.. D5PageInfo(16, 8, 0x02), .. D5Segment(1, 38, D5GenericRegion(bitmap)), .. D5Segment(2, 42, refinement, 1)];
        var (_, truncated, deviations) = D5Decode(stream, 16, 8);
        Assert.True(truncated);
        Assert.Contains("refinement-reference", deviations);
    }

    /// <summary>
    /// ITU-T T.88, 7.3.1, sentence 11: an intermediate refinement region (type 40) refers to exactly one segment. One without a reference has
    /// no region of its own to refine; it is read as refining the page and kept for the refinement that refers to it, and the image is
    /// reported as damaged (S-A A318).
    /// </summary>
    [Fact]
    public void D6_IntermediateRefinementWithoutReference_IsReported()
    {
        var bitmap = D5Bitmap.Noise(16, 8, 23);
        byte[] Refinement() => [.. D5RegionInfo(16, 8, flags: 4), 0x01, .. new D5Arith().Refine(bitmap, bitmap, 0, 0, 1).Finish()];
        byte[] stream =
        [
            .. D5PageInfo(16, 8, 0x22), .. D5Segment(1, 38, D5GenericRegion(bitmap)), .. D5Segment(2, 40, Refinement()),
            .. D5Segment(3, 42, Refinement(), 2),
        ];
        var (image, truncated, _) = D5Decode(stream, 16, 8);
        Assert.Equal(bitmap.PdfBits(), image);
        Assert.True(truncated);
    }

    /// <summary>
    /// ITU-T T.88, 7.3.2, sentences 1–8 (with ISO 32000-2, 7.4.7: the image stream is page 1, the globals page 0): a segment refers only to
    /// segments of its own page or of none, and the end of the file belongs to no page. A text region referring to a dictionary of page 2, a
    /// dictionary of the globals referring to a table of page 1 there, and an end of file of page 1 are each reported (S-A A318).
    /// </summary>
    [Fact]
    public void D6_ReferencesAcrossPages_AreReported()
    {
        byte[] Text(byte referred) => D5Segment(2, 6, D5TextLine(8, 4, [D6Square], [(0, 1)]), referred);
        var (image, truncated, deviations) = D5Decode([.. D5PageInfo(8, 4), .. D5Segment(1, 0, 1, D5Dictionary(D6Square)), .. Text(1)], 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(D5Expected(8, 4, [D6Square], (0, 1)), image);

        (_, truncated, deviations) = D5Decode([.. D5PageInfo(8, 4), .. D5Segment(1, 0, 2, D5Dictionary(D6Square)), .. Text(1)], 8, 4);
        Assert.True(truncated);
        Assert.Contains("page", deviations);

        byte[] globals = [.. D5Segment(1, 53, 1, D6Table(0)), .. D5Segment(3, 0, 0, D5Dictionary(D6Square), 1)];
        byte[] fromGlobals = [.. D5PageInfo(8, 4), .. D5Segment(4, 6, D5TextLine(8, 4, [D6Square], [(0, 1)]), 3)];
        (_, truncated, deviations) = D5Decode(fromGlobals, 8, 4, globals);
        Assert.True(truncated);
        Assert.Contains("page", deviations);

        (_, truncated, deviations) = D5Decode([.. D5PageInfo(8, 4), .. D5Segment(1, 0, 1, D5Dictionary(D6Square)), .. Text(1), .. D5Segment(3, 51, 1, [])], 8, 4);
        Assert.True(truncated);
        Assert.Contains("page", deviations);
    }

    /// <summary>Page 8 × 4, the dictionary <paramref name="dictionary"/> (segment 1) and a text region drawing its symbol of 1 × 1 at the top left.</summary>
    private static byte[] D6DotPage(byte[] dictionary) =>
        [.. D5PageInfo(8, 4), .. D5Segment(1, 0, dictionary), .. D5Segment(2, 6, D5TextLine(8, 4, [D5Bitmap.Of("#")], [(0, 0)]), 1)];

    /// <summary>
    /// ITU-T T.88, 7.4.2.1.1, sentences 18 and 25: SDHUFFDH and SDHUFFDW do not take the value 2. Taken as a table segment it would shift every
    /// later table onto another field: refused as damage, the page without the region.
    /// </summary>
    [Theory]
    [InlineData(2 << 2)]
    [InlineData(2 << 4)]
    public void D6_SymbolDictionary_TableSelectionTwo_IsRefused(int selection)
    {
        Assert.Equal(0x7F, D5Decode(D6DotPage(D5BlackDot()), 8, 4).Image[0]);
        var (image, truncated, _) = D5Decode(D6DotPage(D5BlackDot(0x0001 | selection)), 8, 4);
        Assert.True(truncated);
        Assert.All(image, b => Assert.Equal(0xFF, b));
    }

    /// <summary>
    /// ITU-T T.88, 7.4.2.1.1, sentences 3, 19, 26, 30, 34, 36, 38, 41, 44 and 45: the reserved bits 13–15 are 0, and fields without meaning in
    /// the coding chosen are 0 — the table selections with arithmetic coding, the template and the context bits with Huffman coding without
    /// refinement, the refinement template and the selection of SDHUFFAGGINST without refinement. Set, they change nothing in the symbols:
    /// passed over (S-A A319), the symbol drawn as without them.
    /// </summary>
    [Theory]
    [InlineData(true, 0xE000)]
    [InlineData(true, 0x0C00)]
    [InlineData(true, 0x0300)]
    [InlineData(true, 0x1000)]
    [InlineData(true, 0x0080)]
    [InlineData(false, 0x00FC)]
    [InlineData(false, 0xE000)]
    [InlineData(false, 0x1000)]
    public void D6_SymbolDictionary_FlagsWithoutMeaning_ChangeNothing(bool huffman, int added)
    {
        var dot = D5Bitmap.Of("#");
        var dictionary = huffman ? D5BlackDot(0x0001 | added) : D5Dictionary(new D5Arith(), added, D5NominalAt, 0, dot);
        var (image, truncated, _) = D5Decode(D6DotPage(dictionary), 8, 4);
        Assert.False(truncated);
        Assert.Equal(D5Expected(8, 4, [dot], (0, 0)), image);
    }

    /// <summary>
    /// A Huffman dictionary of one black symbol of 1 × 1 with the table selections 3 for SDHUFFDH and SDHUFFDW and 1 for SDHUFFBMSIZE (the
    /// three tables of the segments referred to, in this order: ITU-T T.88, 7.4.2.1.6), the symbol stored uncompressed; <paramref name="dhOutOfBand"/>
    /// codes OOB in place of the height difference.
    /// </summary>
    private static byte[] D6DictionaryOfTables(bool dhOutOfBand = false)
    {
        var head = new D5Bits().Code(dhOutOfBand ? "1" : "0").Code("0").Code("1").Code("0").ToArray();   // HCDH 1, DW 1, OOB, BMSIZE 0
        var exports = new D5Bits().Code("0").Value(0, 4).Code("0").Value(1, 4).ToArray();                // ITU-T T.88, B.1: runs 0 and 1
        return [0x00, 0x7D, .. D5U32(1), .. D5U32(1), .. head, 0x80, .. exports];
    }

    /// <summary>
    /// Page 8 × 4 with the table segments <paramref name="tables"/> (segments 1 on), the dictionary of <see cref="D6DictionaryOfTables"/>
    /// referring to all of them, and a Huffman text region drawing its symbol.
    /// </summary>
    private static byte[] D6PageOfTables(byte[] dictionary, params byte[][] tables)
    {
        var segments = new List<byte>(D5PageInfo(8, 4));
        for (var i = 0; i < tables.Length; i++) segments.AddRange(D5Segment(1 + i, 53, tables[i]));
        var number = tables.Length + 1;
        segments.AddRange(D5Segment(number, 0, dictionary, [.. Enumerable.Range(1, tables.Length).Select(n => (byte)n)]));
        segments.AddRange(D5Segment(number + 1, 6, D6HuffmanText(0x0011, 0, D6PlainInstance), (byte)number));
        return [.. segments];
    }

    /// <summary>
    /// ITU-T T.88, 7.4.2.1.6, sentences 3, 4 and 10–12, and 7.3.1, sentence 4: the tables a dictionary selects with 3 (or 1) are those of the
    /// table segments it refers to, in their order, at most four, the table for SDHUFFDH without OOB and that for SDHUFFDW with it. The
    /// tables as needed draw the symbol; tables beyond them (five in all) change nothing and are noted (S-A A319; docs/FEHLERGEDAECHTNIS.md,
    /// No. 1501); a missing table, an OOB for the height difference and a width table without OOB are refused as damage.
    /// </summary>
    [Fact]
    public void D6_SymbolDictionary_TablesOfTheSegmentsReferredTo()
    {
        byte[] dh = D6Table(1), dw = D6Table(1, oob: true), size = D6Table(0);
        var (image, truncated, deviations) = D5Decode(D6PageOfTables(D6DictionaryOfTables(), dh, dw, size), 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(0x7F, image[0]);

        (image, truncated, deviations) = D5Decode(D6PageOfTables(D6DictionaryOfTables(), dh, dw, size, D6Table(0), D6Table(5)), 8, 4);
        Assert.False(truncated);
        Assert.Equal(["tables"], deviations);
        Assert.Equal(0x7F, image[0]);

        (_, truncated, _) = D5Decode(D6PageOfTables(D6DictionaryOfTables(), dh, dw), 8, 4);
        Assert.True(truncated);
        (_, truncated, _) = D5Decode(D6PageOfTables(D6DictionaryOfTables(dhOutOfBand: true), D6Table(1, oob: true), dw, size), 8, 4);
        Assert.True(truncated);
        (_, truncated, _) = D5Decode(D6PageOfTables(D6DictionaryOfTables(), dh, D6Table(1), size), 8, 4);
        Assert.True(truncated);
    }

    /// <summary>
    /// ITU-T T.88, 7.3.1, sentences 4 and 5: a symbol dictionary and a text region refer to symbol dictionaries and table segments only,
    /// and to the tables their Huffman selections take. An arithmetic dictionary or text region referring to a table segment, and either of
    /// them referring to a pattern dictionary, is read as without the reference: passed over and noted (S-A A319; docs/FEHLERGEDAECHTNIS.md,
    /// No. 1501), the dot drawn as without it.
    /// </summary>
    [Fact]
    public void D6_DictionaryAndTextRegion_FurtherReferences_PassedOverAndNoted()
    {
        var dot = D5Bitmap.Of("#");
        var expected = D5Expected(8, 4, [dot], (0, 0));
        byte[] Page(int type, byte[] other, byte[] dictionaryRefers, byte[] textRefers) =>
        [
            .. D5PageInfo(8, 4), .. D5Segment(1, type, other), .. D5Segment(2, 0, D5Dictionary(dot), dictionaryRefers),
            .. D5Segment(3, 6, D5TextLine(8, 4, [dot], [(0, 0)]), [2, .. textRefers]),
        ];

        var (image, truncated, deviations) = D5Decode(Page(53, D6Table(0), [], []), 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(expected, image);

        foreach (var (type, other, dictionaryRefers, textRefers, code) in new (int, byte[], byte[], byte[], string)[]
                 {
                     (53, D6Table(0), [1], [], "tables"), (53, D6Table(0), [], [1], "tables"),
                     (16, D6Patterns(), [1], [], "references"), (16, D6Patterns(), [], [1], "references"),
                 })
        {
            (image, truncated, deviations) = D5Decode(Page(type, other, dictionaryRefers, textRefers), 8, 4);
            Assert.False(truncated);
            Assert.Equal([code], deviations);
            Assert.Equal(expected, image);
        }
    }

    /// <summary>
    /// ITU-T T.88, 6.5.8.2.1 and 6.5.8.2.3: a symbol of an arithmetic dictionary with aggregation and REFAGGNINST 2 is a text region of its
    /// own size (SBSTRIPS 1, SBREFINE 1, reference corner top left, OR), its symbol IDs of SBSYMCODELEN bits over the input and new symbols,
    /// coded with the dictionary's contexts. Two instances of the input symbol, the second refined (R 1, all differences 0), side by side
    /// one pixel apart: the new symbol is their aggregate, drawn as coded.
    /// </summary>
    [Fact]
    public void D6_SymbolDictionary_AggregateOfTwoInstances_AsCoded()
    {
        var input = D5Bitmap.Of("##", "#.");
        var refined = D5Bitmap.Of("##", "##");
        var aggregate = D5Bitmap.Of("##.##", "#..##");
        const int codeLength = 1;   // SBSYMCODELEN: one input and one new symbol (ITU-T T.88, 6.5.8.2.3)
        var coder = new D5Arith();
        coder.Int("IADH", 2).Int("IADW", 5).Int("IAAI", 2);
        // the text region of 6.4.5: STRIPT, the strip's DT, the first instance at S 0 (no IAIT with one strip), its ID and R 0; the second
        // at S 3 (IADS 2 behind the first's last column), its ID and R 1 with RDW, RDH, RDX, RDY 0 and the refinement; the strip's OOB
        coder.Int("IADT", 0).Int("IADT", 0).Int("IAFS", 0).Id(codeLength, 0).Int("IARI", 0)
            .Int("IADS", 2).Id(codeLength, 0).Int("IARI", 1).Int("IARDW", 0).Int("IARDH", 0).Int("IARDX", 0).Int("IARDY", 0)
            .Refine(refined, input, 0, 0, 1).Int("IADS", null);
        coder.Int("IADW", null).Int("IAEX", 1).Int("IAEX", 1);
        byte[] dictionary = [0x10, 0x02, .. D5NominalAt.Select(v => (byte)(sbyte)v), .. D5U32(1), .. D5U32(1), .. coder.Finish()];
        byte[] stream =
        [
            .. D5PageInfo(8, 4), .. D5Segment(1, 0, D5Dictionary(input)), .. D5Segment(2, 0, dictionary, 1),
            .. D5Segment(3, 6, D5TextLine(8, 4, [aggregate], [(0, 1)]), 2),
        ];
        var (image, truncated, deviations) = D5Decode(stream, 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(D5Expected(8, 4, [aggregate], (0, 1)), image);
    }

    /// <summary>
    /// Page 16 × 8: dictionary A (segment 1, template 0 with the nominal AT pixels, <paramref name="symbolsOfA"/> symbols, retaining its
    /// contexts if <paramref name="retains"/>), dictionary B (segment 2, referring to A, "bitmap coding context used", the template and AT
    /// pixels given) coded with what A retains, and a text region drawing B's symbol.
    /// </summary>
    private static (byte[] Stream, byte[] Expected) D6RetainedContexts(int symbolsOfA, bool retains, int templateOfB, int[] atOfB)
    {
        var symbolsA = Enumerable.Range(0, symbolsOfA).Select(i => D5Bitmap.Noise(7, 5, 31 + (uint)i)).ToArray();
        var symbolB = D5Bitmap.Noise(9, 6, 37);
        var coderA = new D5Arith();
        var dictionaryA = D5Dictionary(coderA, retains ? 0x0200 : 0, D5NominalAt, 0, symbolsA);
        var coderB = new D5Arith();
        if (retains) coderB.Keep("GB", coderA.Contexts("GB", 1 << 16)).Keep("GR", coderA.Contexts("GR", 1 << 13));
        var dictionaryB = D5Dictionary(coderB, 0x0100 | templateOfB << 10, atOfB, symbolsOfA, symbolB);
        byte[] stream =
        [
            .. D5PageInfo(16, 8), .. D5Segment(1, 0, dictionaryA), .. D5Segment(2, 0, dictionaryB, 1),
            .. D5Segment(3, 6, D5TextLine(16, 8, [symbolB], [(0, 0)]), 2),
        ];
        return (stream, D5Expected(16, 8, [symbolB], (0, 0)));
    }

    /// <summary>
    /// ITU-T T.88, 7.4.2.2, sentences 6 and 7: a dictionary that uses the bitmap coding contexts of the last dictionary it refers to needs one
    /// that retained them, with the same coding, templates and AT pixels. Then it decodes with those statistics, as coded.
    /// </summary>
    [Fact]
    public void D6_SymbolDictionary_ContextsUsed_FromAMatchingDictionary_AsCoded()
    {
        var (stream, expected) = D6RetainedContexts(1, true, 0, D5NominalAt);
        var (image, truncated, deviations) = D5Decode(stream, 16, 8);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(expected, image);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.2.2, sentences 6 and 7: a dictionary that uses the contexts of one that retained none, or retained them under another
    /// template or other AT pixels, cannot be read as meant: reported (S-A A318). The data are coded so that they decode the same whichever
    /// statistics the reader takes (fresh ones where nothing was retained, and a dictionary without symbols of its own, whose statistics
    /// are those at the start, where the template or the AT pixels differ), so only the report tells the cases apart.
    /// </summary>
    [Theory]
    [InlineData(1, false, 0, false)]
    [InlineData(0, true, 1, false)]
    [InlineData(0, true, 0, true)]
    public void D6_SymbolDictionary_ContextsUsed_FromANonMatchingDictionary_IsReported(int symbolsOfA, bool retains, int templateOfB, bool movedAt)
    {
        var (stream, expected) = D6RetainedContexts(symbolsOfA, retains, templateOfB, D5At(templateOfB, movedAt));
        var (image, truncated, _) = D5Decode(stream, 16, 8);
        Assert.Equal(expected, image);
        Assert.True(truncated);
    }
}
