using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Filters.Jbig2;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// ITU-T T.88 (08/2018): decoding with MMR (6.2.6) in a generic region, in the collective bitmaps of symbol and pattern dictionaries and in the
/// bitplanes of a halftone region; the refinement of a Huffman symbol dictionary (6.5.8.2.2), the export runs of a dictionary without symbols
/// (6.5.10), and the limits of pattern dictionaries, halftone grids and text regions. The MMR data are coded by the program's Group 4 encoder or
/// bit by bit with the codes of ITU-T T.4 and T.6; the streams are built with the helpers of the parts c1, d1, d4, d5, d5n and d9.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers

    /// <summary>EOFB: two EOLs (ITU-T T.6, 2.4.1.1).</summary>
    private const string Dv1Eofb = "000000000001000000000001";

    /// <summary>An extension code of the two-dimensional coding (ITU-T T.4, Table 4: 0000001 and three bits) other than 111, the uncompressed mode.</summary>
    private const string Dv1Extension = "0000001000";

    /// <summary>The code bits of MMR data that end with EOFB (<see cref="CcittEncoder.EncodeG4"/>), without the EOFB and the padding behind it.</summary>
    private static string Dv1RowBits(byte[] mmr)
    {
        var bits = string.Concat(mmr.Select(b => D4Binary(b, 8)));
        var last = bits.LastIndexOf('1');
        Assert.Equal(Dv1Eofb, bits.Substring(last - 23, 24));
        return bits[..(last - 23)];
    }

    /// <summary>The first <paramref name="rows"/> rows of <paramref name="bitmap"/>.</summary>
    private static D4Bitmap Dv1Rows(D4Bitmap bitmap, int rows)
    {
        var part = new D4Bitmap(bitmap.Width, rows);
        D4Draw(part, bitmap, 0, 0, 4);
        return part;
    }

    /// <summary><paramref name="bitmap"/> with the rows from <paramref name="from"/> on white.</summary>
    private static D4Bitmap Dv1WhiteFrom(D4Bitmap bitmap, int from)
    {
        var copy = new D4Bitmap(bitmap.Width, bitmap.Height);
        D4Draw(copy, Dv1Rows(bitmap, from), 0, 0, 4);
        return copy;
    }

    /// <summary>A bitmap of the helpers of part d4 as one of part d5.</summary>
    private static D5Bitmap Dv1AsD5(D4Bitmap bitmap)
    {
        var d5 = new D5Bitmap(bitmap.Width, bitmap.Height);
        for (var y = 0; y < bitmap.Height; y++)
        for (var x = 0; x < bitmap.Width; x++)
            d5[x, y] = bitmap.Bit(x, y);
        return d5;
    }

    /// <summary>
    /// The Gray-coded bitplanes of the grey values of a halftone region (ITU-T T.88, C.5): plane j holds bit j of value XOR value / 2; HBPP =
    /// ⌈log2 <paramref name="patterns"/>⌉ planes, index j for bit j.
    /// </summary>
    private static D4Bitmap[] Dv1GrayPlanes(D4Halftone h, int patterns)
    {
        var g = h.Grid;
        var planes = new D4Bitmap[D4CeilLog2(patterns)];
        for (var j = 0; j < planes.Length; j++)
        {
            planes[j] = new D4Bitmap(g.Hgw, g.Hgh);
            for (var mg = 0; mg < g.Hgh; mg++)
            for (var ng = 0; ng < g.Hgw; ng++)
                planes[j][ng, mg] = ((h.Values[mg][ng] ^ h.Values[mg][ng] >> 1) >> j & 1) == 1;
        }
        return planes;
    }

    /// <summary>The bitplanes coded arithmetically in one coder, the most significant first, template 0 with the AT pixels of Table C.4.</summary>
    private static byte[] Dv1ArithmeticPlanes(D4Halftone h, int patterns)
    {
        var planes = Dv1GrayPlanes(h, patterns);
        var encoder = new MqEncoder();
        var cx = new byte[1 << 16];
        for (var j = planes.Length - 1; j >= 0; j--) D4EncodeGeneric(encoder, cx, planes[j], [3, -1, -3, -1, 2, -2, -2, -2]);
        return encoder.Finish();
    }

    /// <summary>The data of a halftone region segment (ITU-T T.88, 7.4.5) with the grey-scale data <paramref name="data"/>.</summary>
    private static byte[] Dv1HalftoneRegion(D4Halftone h, byte[] data)
    {
        var g = h.Grid;
        var flags = (h.Mmr ? 1 : 0) | h.Operator << 4 | (h.DefaultPixel ? 0x80 : 0);
        return
        [
            .. D4RegionInfo(h.Width, h.Height), (byte)flags, .. D4U32(g.Hgw), .. D4U32(g.Hgh), .. D4U32(g.Hgx), .. D4U32(g.Hgy),
            (byte)(g.Hrx >> 8), (byte)g.Hrx, (byte)(g.Hry >> 8), (byte)g.Hry, .. data,
        ];
    }

    /// <summary>A page with a pattern dictionary (segment 1, <paramref name="dictionary"/>) and a halftone region referring to it (segment 2).</summary>
    private static byte[] Dv1HalftonePage(D4Halftone h, byte[] dictionary, byte[] data) =>
        [.. D4Page(h.Width, h.Height), .. D4Segment(1, 16, dictionary), .. D4Segment(2, 22, Dv1HalftoneRegion(h, data), 1)];

    /// <summary>
    /// A Huffman symbol dictionary without refinement (ITU-T T.88, 7.4.2, 6.5) of one height class of <paramref name="symbols"/>, widths growing
    /// (tables B.4, B.2), whose collective bitmap is the MMR data <paramref name="mmr"/>, BMSIZE their length (table B.1, 6.5.9); every symbol
    /// exported (runs 0 and n).
    /// </summary>
    private static byte[] Dv1MmrDictionary(D4Bitmap[] symbols, byte[] mmr)
    {
        var bits = new D4Bits().Code(D4B4(symbols[0].Height));
        var width = 0;
        foreach (var symbol in symbols)
        {
            bits.Code(D4B2(symbol.Width - width));
            width = symbol.Width;
        }
        bits.Code(D4B2Oob).Code(D4B1(mmr.Length)).Bytes(mmr).Code(D4B1(0)).Code(D4B1(symbols.Length));
        return [0x00, 0x01, .. D4U32(symbols.Length), .. D4U32(symbols.Length), .. bits.ToArray()];
    }

    /// <summary>The collective bitmap of <paramref name="symbols"/>: their bitmaps side by side.</summary>
    private static D4Bitmap Dv1Collective(D4Bitmap[] symbols)
    {
        var collective = new D4Bitmap(symbols.Sum(s => s.Width), symbols[0].Height);
        var x = 0;
        foreach (var symbol in symbols)
        {
            D4Draw(collective, symbol, x, 0, 4);
            x += symbol.Width;
        }
        return collective;
    }

    /// <summary>The symbols cut from <paramref name="collective"/> by the widths of <paramref name="symbols"/>.</summary>
    private static D4Bitmap[] Dv1Split(D4Bitmap collective, D4Bitmap[] symbols)
    {
        var parts = new D4Bitmap[symbols.Length];
        var x = 0;
        for (var i = 0; i < symbols.Length; i++)
        {
            parts[i] = new D4Bitmap(symbols[i].Width, collective.Height);
            D4Draw(parts[i], collective, -x, 0, 4);
            x += symbols[i].Width;
        }
        return parts;
    }

    /// <summary>Plane <paramref name="j"/> of the grey values of part d9 (Gray-coded, C.5), its first <paramref name="rows"/> rows coded with MMR and EOFB.</summary>
    private static byte[] Dv1D9Plane(int[,] values, int j, int rows)
    {
        var data = new byte[rows];
        for (var m = 0; m < rows; m++)
        for (var n = 0; n < values.GetLength(1); n++)
            data[m] |= (byte)(((values[m, n] ^ values[m, n] >> 1) >> j & 1) << (7 - n));
        return CcittEncoder.EncodeG4(data, values.GetLength(1), rows, 1, blackIs1: true);
    }

    /// <summary>The page of part d9 (pattern dictionary of six patterns of 3 × 3, halftone region of 9 × 6 on a grid of 3 × 2) with MMR bitplanes.</summary>
    private static byte[] Dv1D9Page(byte[] planes) =>
    [
        .. D9PageInfo(9, 6), .. D9Segment(1, 16, D9Patterns()),
        .. D9Segment(2, 22, [.. D9RegionInfo(9, 6), 0x01, .. D9U32(3), .. D9U32(2), .. D9U32(0), .. D9U32(0), 0x03, 0x00, 0x00, 0x00, .. planes], 1),
    ];

    /// <summary>The image of the halftone region of part d9 for the grey values <paramref name="values"/> (PDF bits, 0 = black).</summary>
    private static byte[] Dv1D9Image(int[,] values)
    {
        var image = Enumerable.Repeat((byte)0xFF, 2 * 6).ToArray();
        for (var m = 0; m < 2; m++)
        for (var n = 0; n < 3; n++)
        for (var b = 0; b < 3; b++)
            if ((values[m, n] >> (2 - b) & 1) != 0) image[m * 3 * 2 + ((3 * n + b) >> 3)] &= (byte)~(0x80 >> ((3 * n + b) & 7));
        return image;
    }

    /// <summary>The bytes the current thread allocates while <paramref name="data"/> is decoded as an image of the given size.</summary>
    private static long Dv1Allocated(byte[] data, int width, int height)
    {
        var truncated = false;
        var before = GC.GetAllocatedBytesForCurrentThread();
        Jbig2Decoder.Decode(data, null, width, height, ref truncated, null);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    // ------------------------------------------------------------ 6.2.6: MMR in a generic region

    /// <summary>
    /// ITU-T T.88, 6.2.6, sentence 31: the extension codes of ITU-T T.6 must not be present in MMR data. A generic region of 8 × 3 with a known
    /// length whose first row is coded after ITU-T T.6 and whose second row holds, behind a pass code, an extension code other than the
    /// uncompressed mode: the first row as coded, the rows from the second on white, and the image reported as damaged (S-A A318).
    /// </summary>
    [Fact]
    public void Dv1_MmrGenericRegion_ExtensionCodeInTheSecondRow_FirstRowKeptRestWhite_Reported()
    {
        var first = D1Bitmap(8, 1, (x, _) => x is >= 2 and < 5);
        var bits = Dv1RowBits(D1Mmr(first, 8, 1)) + "0001" + Dv1Extension + "111";
        var (black, truncated, deviations) =
            D1Decode([.. D1Page(8, 3), .. D1Segment(1, 38, [.. D1RegionInfo(8, 3, 0, 0, 0), 0x01, .. C1Pack(bits)])], 8, 3);
        Assert.Equal(D1Picture(D1Bitmap(8, 3, (x, y) => y == 0 && x is >= 2 and < 5), 8), D1Picture(black, 8));
        Assert.True(truncated);
        Assert.Equal(["mmr"], deviations);
    }

    /// <summary>
    /// ITU-T T.88, 6.2.6, sentences 2 and 3: with MMR the generic region decoding procedure is the MMR decoder of ITU-T T.6 and decodes GBH rows. A
    /// generic region of 8 × 4 with a known length whose data end after two rows (the segment length fits the data): the two rows as coded, the
    /// other two white, and the image reported as damaged (S-A A318). The same region with all four rows, with and without EOFB (sentence 9),
    /// is whole.
    /// </summary>
    [Fact]
    public void Dv1_MmrGenericRegion_DataEndingAfterTwoOfFourRows_Reported_AllFourRowsNot()
    {
        var bitmap = D1Bitmap(8, 4, (x, y) => y switch { 0 => x is >= 2 and < 5, 1 => x is 0 or 7, 2 => x >= 3, _ => x % 2 == 1 });
        byte[] Page(byte[] mmr) => [.. D1Page(8, 4), .. D1Segment(1, 38, [.. D1RegionInfo(8, 4, 0, 0, 0), 0x01, .. mmr])];

        foreach (var mmr in new[] { D5nWithoutEofb(D1Mmr(bitmap, 8, 4)), D1Mmr(bitmap, 8, 4) })
        {
            var (whole, wholeTruncated, wholeDeviations) = D1Decode(Page(mmr), 8, 4);
            Assert.Equal(D1Picture(bitmap, 8), D1Picture(whole, 8));
            Assert.False(wholeTruncated);
            Assert.Empty(wholeDeviations);
        }

        var (black, truncated, deviations) = D1Decode(Page(D5nWithoutEofb(D1Mmr(bitmap[..16], 8, 2))), 8, 4);
        Assert.Equal(D1Picture(D1Bitmap(8, 4, (x, y) => y < 2 && bitmap[y * 8 + x]), 8), D1Picture(black, 8));
        Assert.True(truncated);
        Assert.Equal(["mmr"], deviations);
    }

    /// <summary>
    /// ITU-T T.88, 6.2.6, sentence 2: the MMR decoder is that of ITU-T T.6. A generic region of 8 × 3 whose second row codes in horizontal mode
    /// the runs white 6 and black 5, which reach beyond the end of the row, the other rows valid (the third coded against the second as cut at
    /// the row end): the pixels are those the CCITT filter reads from the same bits with /K −1 and /BlackIs1 true — the row cut at its end and
    /// read on (S-A A325) —, and the image is reported as damaged (S-A A318).
    /// </summary>
    [Fact]
    public void Dv1_MmrGenericRegion_HorizontalRunsBeyondTheRowEnd_AsTheCcittFilter_Reported()
    {
        // ITU-T T.4, Table 2: white 6 1110, black 5 0011; the third row V(0) twice over the second
        var bits = Dv1RowBits(D1Mmr(D1Bitmap(8, 1, (x, _) => x is >= 2 and < 5), 8, 1)) + "001" + "1110" + "0011" + "11";
        var data = C1Pack(bits);
        var ccittTruncated = false;
        var rows = CcittFax.Decode(data, TestPdf.Dict(("K", PdfInteger.Of(-1)), ("Columns", PdfInteger.Of(8)), ("Rows", PdfInteger.Of(3)),
            ("BlackIs1", PdfBoolean.True)), ref ccittTruncated, 3);
        Assert.True(ccittTruncated);
        var ccitt = D1Bitmap(8, 3, (x, y) => (rows[y] >> (7 - x) & 1) == 1);
        Assert.Equal("..XXX...\n......XX\n......XX", D1Picture(ccitt, 8));

        var (black, truncated, deviations) = D1Decode([.. D1Page(8, 3), .. D1Segment(1, 38, [.. D1RegionInfo(8, 3, 0, 0, 0), 0x01, .. data])], 8, 3);
        Assert.Equal(D1Picture(ccitt, 8), D1Picture(black, 8));
        Assert.True(truncated);
        Assert.Equal(["mmr"], deviations);
    }

    /// <summary>
    /// ITU-T T.88, 6.2.6, sentences 14 and 15: the length of a generic region given as 0xFFFFFFFF is not known, so its MMR data must end with
    /// EOFB. A region of 8 × 3 of unknown length whose data end without EOFB right before 00 00 and the row count, and the same region with EOFB
    /// before the end sequence: the same image both times, not damaged; without EOFB the deviation is noted (S-A A319).
    /// </summary>
    [Fact]
    public void Dv1_MmrGenericRegionOfUnknownLength_WithoutEofb_SameImageNoted()
    {
        var bitmap = D1Bitmap(8, 3, (x, y) => y switch { 0 => x < 3, 1 => x is >= 2 and < 6, _ => x == 7 });
        var withEofb = D1Mmr(bitmap, 8, 3);
        var withoutEofb = D5nWithoutEofb(withEofb);
        foreach (var mmr in new[] { withEofb, withoutEofb })
            for (var i = 0; i + 1 < mmr.Length; i++) Assert.False(mmr[i] == 0 && mmr[i + 1] == 0, "00 00 in den Daten");
        byte[] Page(byte[] mmr) =>
            [.. D1Page(8, 3), 0, 0, 0, 1, 38, 0, 1, 0xFF, 0xFF, 0xFF, 0xFF, .. D1RegionInfo(8, 3, 0, 0, 0), 0x01, .. mmr, 0x00, 0x00, .. D1U32(3)];

        var (black, truncated, deviations) = D1Decode(Page(withEofb), 8, 3);
        Assert.Equal(D1Picture(bitmap, 8), D1Picture(black, 8));
        Assert.False(truncated);
        Assert.Empty(deviations);

        (black, truncated, deviations) = D1Decode(Page(withoutEofb), 8, 3);
        Assert.Equal(D1Picture(bitmap, 8), D1Picture(black, 8));
        Assert.False(truncated);
        Assert.Equal(["eofb"], deviations);
    }

    // ------------------------------------------------------------ 6.2.6 with C.5: MMR in the bitplanes of a halftone region

    /// <summary>
    /// ITU-T T.88, 6.2.6, sentence 31, with C.5: a halftone region with HMMR 1 on four patterns of 4 × 4 (two bitplanes) whose most significant
    /// plane breaks after its first row on an extension code other than the uncompressed mode, the second plane valid: the image is reported as
    /// damaged by the MMR decoder (S-A A318); its pixels are not checked here.
    /// </summary>
    [Fact]
    public void Dv1_MmrHalftone_MostSignificantPlaneBrokenByAnInvalidCode_Reported()
    {
        var h = new D4Halftone(16, 8, new D4Grid(4, 2, 0, 0, 4 * 256, 0), [[3, 2, 1, 0], [1, 3, 0, 2]]) { Mmr = true };
        var planes = Dv1GrayPlanes(h, D4Patterns.Length);
        byte[] data = [.. C1Pack(Dv1RowBits(D4Mmr(Dv1Rows(planes[1], 1))) + Dv1Extension), .. D4Mmr(planes[0])];
        var (_, truncated, deviations) = D4Decode(Dv1HalftonePage(h, D4PatternDictionary(D4Patterns, mmr: false), data), 16, 8);
        Assert.True(truncated);
        Assert.Contains("mmr", deviations);
    }

    /// <summary>
    /// ITU-T T.88, 6.2.6, sentences 14 and 15: within the gray-scale image decoding procedure the byte count of a bitplane is not known, so each
    /// plane must end with EOFB. A halftone region with HMMR 1 and two bitplanes, each without EOFB and each starting on a byte boundary, and the
    /// same region with EOFB behind each plane: the same grey values and the same image, not damaged; without EOFB the deviation is noted
    /// (S-A A319). No eleven zero bits in a row lie in the data without EOFB.
    /// </summary>
    [Fact]
    public void Dv1_MmrHalftone_PlanesWithoutEofb_SameValuesNoted()
    {
        var h = new D4Halftone(16, 8, new D4Grid(4, 2, 0, 0, 4 * 256, 0), [[3, 2, 1, 0], [1, 3, 0, 2]]) { Mmr = true };
        var planes = Dv1GrayPlanes(h, D4Patterns.Length);
        var dictionary = D4PatternDictionary(D4Patterns, mmr: false);
        byte[] without = [.. D5nWithoutEofb(D4Mmr(planes[1])), .. D5nWithoutEofb(D4Mmr(planes[0]))];
        Assert.DoesNotContain("00000000000", string.Concat(without.Select(b => D4Binary(b, 8))));

        var (image, truncated, deviations) = D4Decode(Dv1HalftonePage(h, dictionary, [.. D4Mmr(planes[1]), .. D4Mmr(planes[0])]), 16, 8);
        Assert.Equal(D4Expected(h, D4Patterns).ToString(), image.ToString());
        Assert.False(truncated);
        Assert.Empty(deviations);

        (image, truncated, deviations) = D4Decode(Dv1HalftonePage(h, dictionary, without), 16, 8);
        Assert.Equal(D4Expected(h, D4Patterns).ToString(), image.ToString());
        Assert.False(truncated);
        Assert.Equal(["eofb"], deviations);
    }

    /// <summary>
    /// ITU-T T.88, 6.2.6, sentences 14 and 15, and C.5: as <see cref="Dv1_MmrHalftone_PlanesWithoutEofb_SameValuesNoted"/>, where the padding of
    /// the first plane and the first code of the second together hold more than eleven zero bits before a one. A grid of 4 × 1 with the values 0,
    /// 1, 1, 1: the most significant plane is white (V(0), then seven zero bits of padding), the next one starts with VL(3) (0000010). Read on a
    /// byte boundary behind the first plane, as with EOFB, the grey values are 0, 1, 1, 1 and the image is the same; the missing EOFB is noted
    /// (S-A A319).
    /// </summary>
    [Fact]
    public void Dv1_MmrHalftone_PlaneWithoutEofb_NextPlaneStartingWithZeros_SameValuesNoted()
    {
        var h = new D4Halftone(16, 4, new D4Grid(4, 1, 0, 0, 4 * 256, 0), [[0, 1, 1, 1]]) { Mmr = true };
        var planes = Dv1GrayPlanes(h, D4Patterns.Length);
        var dictionary = D4PatternDictionary(D4Patterns, mmr: false);
        byte[] without = [.. D5nWithoutEofb(D4Mmr(planes[1])), .. D5nWithoutEofb(D4Mmr(planes[0]))];
        Assert.Equal([0x80, 0x05], without);

        var (image, truncated, deviations) = D4Decode(Dv1HalftonePage(h, dictionary, [.. D4Mmr(planes[1]), .. D4Mmr(planes[0])]), 16, 4);
        Assert.Equal(D4Expected(h, D4Patterns).ToString(), image.ToString());
        Assert.False(truncated);
        Assert.Empty(deviations);

        (image, truncated, deviations) = D4Decode(Dv1HalftonePage(h, dictionary, without), 16, 4);
        Assert.Equal(D4Expected(h, D4Patterns).ToString(), image.ToString());
        Assert.False(truncated);
        Assert.Equal(["eofb"], deviations);
    }

    /// <summary>
    /// ITU-T T.88, C.5, sentences 1–7, with 6.2.6, sentence 31: the halftone region of part d9 (six patterns, three bitplanes of 3 × 2, GSMMR 1).
    /// Where the data of the last plane end after its first row, or its second row is an extension code other than the uncompressed mode, the
    /// rows read are as coded and the missing row is 0 — the grey value 5 at the end of the second row reads as 4 —, and the image is reported as
    /// damaged by the MMR decoder (S-A A318; a note on the missing EOFB besides is open here). Where a plane uses the uncompressed mode, it is
    /// read as ITU-T T.6 says — every pattern at its place — and the image is reported as damaged as such (S-A A318).
    /// </summary>
    [Theory]
    [InlineData("short")]
    [InlineData("invalid")]
    [InlineData("uncompressed")]
    public void Dv1_MmrHalftoneOfThreePlanes_ShortInvalidOrUncompressedPlane(string variant)
    {
        var values = new[,] { { 0, 1, 2 }, { 3, 4, 5 } };
        var plane2 = Dv1D9Plane(values, 2, 2);
        var plane1 = Dv1D9Plane(values, 1, 2);
        var plane0 = Dv1D9Plane(values, 0, 2);
        var firstRowOf0 = Dv1RowBits(Dv1D9Plane(values, 0, 1));
        byte[] planes = variant switch
        {
            "short" => [.. plane2, .. plane1, .. C1Pack(firstRowOf0)],
            "invalid" => [.. plane2, .. plane1, .. C1Pack(firstRowOf0 + Dv1Extension)],
            // plane 1 is ..X over XXX: the uncompressed mode (0000001111), two white pixels and the exit with tag 1 (000000001 1), V(0); then
            // VL(2) and V(0) (ITU-T T.4, Tables 4 and 5)
            _ => [.. plane2, .. C1Pack("0000001111" + "000000001" + "1" + "1" + "000010" + "1" + Dv1Eofb), .. plane0],
        };
        var (image, truncated, deviations) = D9Decode(Dv1D9Page(planes), 9, 6);
        if (variant == "uncompressed")
        {
            Assert.Equal(D9HalftoneImage(), image);
            Assert.True(truncated);
            Assert.Equal(["mmr-uncompressed"], deviations);
            return;
        }
        Assert.Equal(Dv1D9Image(new[,] { { 0, 1, 2 }, { 3, 4, 4 } }), image);
        Assert.True(truncated);
        Assert.Contains("mmr", deviations);
        Assert.Subset(new HashSet<string> { "mmr", "eofb" }, deviations);
    }

    // ------------------------------------------------------------ 6.5.9, 6.7.5 with 6.2.6: MMR in the collective bitmaps

    /// <summary>
    /// ITU-T T.88, 6.5.9, sentences 15–18, with 6.2.6: a Huffman symbol dictionary without refinement whose height class of two symbols has an
    /// MMR-coded collective bitmap (BMSIZE not 0), and a text region that sets both symbols. Where the collective bitmap ends before HCHEIGHT
    /// rows (BMSIZE and segment shortened), or holds an extension code other than the uncompressed mode at the start of its last row, the
    /// symbols are read on as far as they are coded — their last row white — and the image is reported as damaged (S-A A318); BMSIZE is known,
    /// so no EOFB is missing. The whole dictionary is drawn as coded, without a report.
    /// </summary>
    [Theory]
    [InlineData("short")]
    [InlineData("invalid")]
    [InlineData("whole")]
    public void Dv1_HuffmanDictionary_MmrCollectiveBitmapShortOrInvalid_ReadOnAndReported(string variant)
    {
        D4Bitmap[] symbols = [D4Bitmap.Of("X..X", ".XX.", "XX.X"), D4Bitmap.Of("XXX..X", "X.X.X.", "..XXXX")];
        var collective = Dv1Collective(symbols);
        var twoRows = Dv1RowBits(D4Mmr(Dv1Rows(collective, 2)));
        var mmr = variant switch
        {
            "short" => C1Pack(twoRows),
            "invalid" => C1Pack(twoRows + Dv1Extension),
            _ => D4Mmr(collective),
        };
        var read = variant == "whole" ? symbols : Dv1Split(Dv1WhiteFrom(collective, 2), symbols);
        (int, int)[] placed = [(0, 0), (1, 5)];
        var drawn = symbols.Select(Dv1AsD5).ToArray();
        byte[] stream =
        [
            .. D5PageInfo(12, 3), .. D5Segment(1, 0, Dv1MmrDictionary(symbols, mmr)), .. D5Segment(2, 6, D5TextLine(12, 3, drawn, placed), 1),
        ];
        var (image, truncated, deviations) = D5Decode(stream, 12, 3);
        Assert.Equal(D5Expected(12, 3, read.Select(Dv1AsD5).ToArray(), placed), image);
        if (variant == "whole")
        {
            Assert.False(truncated);
            Assert.Empty(deviations);
        }
        else
        {
            Assert.True(truncated);
            Assert.Equal(["mmr"], deviations);
        }
    }

    /// <summary>
    /// ITU-T T.88, 6.7.5, sentences 18–33, with 6.2.6: a pattern dictionary with HDMMR 1 of four patterns of 4 × 4 and a halftone region under it
    /// that sets each pattern once. Where the collective bitmap ends before HDPH rows, or holds an extension code other than the uncompressed
    /// mode at the start of its last row, the patterns are read on as far as they are coded — their last row white — and the image is reported
    /// as damaged (S-A A318); the byte count is known from the segment, so no EOFB is missing. The whole dictionary is drawn as coded, without a
    /// report.
    /// </summary>
    [Theory]
    [InlineData("short")]
    [InlineData("invalid")]
    [InlineData("whole")]
    public void Dv1_PatternDictionary_MmrCollectiveBitmapShortOrInvalid_ReadOnAndReported(string variant)
    {
        var collective = Dv1Collective(D4Patterns);
        var threeRows = Dv1RowBits(D4Mmr(Dv1Rows(collective, 3)));
        var mmr = variant switch
        {
            "short" => C1Pack(threeRows),
            "invalid" => C1Pack(threeRows + Dv1Extension),
            _ => D4Mmr(collective),
        };
        var read = variant == "whole" ? D4Patterns : Dv1Split(Dv1WhiteFrom(collective, 3), D4Patterns);
        var h = new D4Halftone(16, 4, new D4Grid(4, 1, 0, 0, 4 * 256, 0), [[0, 1, 2, 3]]);
        byte[] dictionary = [0x01, 4, 4, .. D4U32(D4Patterns.Length - 1), .. mmr];
        var (image, truncated, deviations) = D4Decode(Dv1HalftonePage(h, dictionary, Dv1ArithmeticPlanes(h, D4Patterns.Length)), 16, 4);
        Assert.Equal(D4Expected(h, read).ToString(), image.ToString());
        if (variant == "whole")
        {
            Assert.False(truncated);
            Assert.Empty(deviations);
        }
        else
        {
            Assert.True(truncated);
            Assert.Equal(["mmr"], deviations);
        }
    }

    // ------------------------------------------------------------ 6.5.8.2.2 and 6.5.10: refinement and export in a symbol dictionary

    /// <summary>
    /// The stream of <see cref="Dv1_HuffmanRefinement_FillBytesBehindTheMarker_ReadOnBehindTheSizeAndNoted"/>: page 12 × 3, a dictionary of the
    /// input symbol, a Huffman dictionary with refinement (SDHUFF 1, SDREFAGG 1, SDRTEMPLATE 1) of two new symbols in one height class, each
    /// refining the input symbol (REFAGGNINST 1, ID in two bits, RDX and RDY 0), the first with <paramref name="fill"/> zero bytes behind the end
    /// marker of its refinement data and its size BMSIZE counting them, and a text region drawing both new symbols.
    /// </summary>
    private static (byte[] Stream, byte[] Expected) Dv1HuffmanRefinements(int fill)
    {
        var input = D5Bitmap.Of("##.", "#.#", ".##");
        var first = D5Bitmap.Of("##.#", "#.##", ".###");
        var second = D5Bitmap.Of("#..#", "#.#.", "####");
        var coder = new D5Arith();
        byte[] firstData = [.. coder.Refine(first, input, 0, 0, 1).Finish(), .. new byte[fill]];
        // the refinements of one dictionary share their statistics (the decoder keeps GR across the symbols)
        var secondData = new D5Arith().Keep("GR", coder.Contexts("GR", 1 << 13)).Refine(second, input, 0, 0, 1).Finish();
        // ITU-T T.88, Annex B: HCDH 3 (B.4), DW 4 then 0 (B.2), REFAGGNINST 1 (B.1), ID 0 in ⌈log2 3⌉ bits, RDX 0 and RDY 0 (B.15), BMSIZE (B.1),
        // the data on the next byte; OOB (B.2), the export runs 1 and 2 (B.1)
        var bits = new D4Bits().Code(D4B4(3))
            .Code(D4B2(4)).Code(D4B1(1)).Value(0, 2).Code("0").Code("0").Code(D4B1(firstData.Length)).Bytes(firstData)
            .Code(D4B2(0)).Code(D4B1(1)).Value(0, 2).Code("0").Code("0").Code(D4B1(secondData.Length)).Bytes(secondData)
            .Code(D4B2Oob).Code(D4B1(1)).Code(D4B1(2));
        byte[] dictionary = [0x10, 0x03, .. D5U32(2), .. D5U32(2), .. bits.ToArray()];
        D5Bitmap[] drawn = [first, second];
        (int, int)[] placed = [(0, 0), (1, 6)];
        byte[] stream =
        [
            .. D5PageInfo(12, 3), .. D5Segment(1, 0, D5Dictionary(input)), .. D5Segment(2, 0, dictionary, 1),
            .. D5Segment(3, 6, D5TextLine(12, 3, drawn, placed), 2),
        ];
        return (stream, D5Expected(12, 3, drawn, placed));
    }

    /// <summary>
    /// ITU-T T.88, 6.5.8.2.2, sentences 14, 15 and 20: with Huffman coding the refinement of a symbol takes BMSIZE bytes, and the bytes the
    /// refinement procedure processes must be BMSIZE. A refinement that ends with its marker three bytes before the end of the size BMSIZE gives
    /// (fill bytes), and a second new symbol behind it: both symbols as coded — the second read from the end of the size —, not damaged, and the
    /// fill bytes noted (S-A A319); the same dictionary with the size of the data is not noted.
    /// </summary>
    [Fact]
    public void Dv1_HuffmanRefinement_FillBytesBehindTheMarker_ReadOnBehindTheSizeAndNoted()
    {
        var (stream, expected) = Dv1HuffmanRefinements(0);
        var (image, truncated, deviations) = D5Decode(stream, 12, 3);
        Assert.Equal(expected, image);
        Assert.False(truncated);
        Assert.Empty(deviations);

        (stream, _) = Dv1HuffmanRefinements(3);
        (image, truncated, deviations) = D5Decode(stream, 12, 3);
        Assert.Equal(expected, image);
        Assert.False(truncated);
        Assert.Equal(["fill"], deviations);
    }

    /// <summary>
    /// ITU-T T.88, 6.5.10, steps 1–5: the export flags are decoded as runs, and step 5 repeats steps 2 to 4 until EXINDEX reaches SDNUMINSYMS +
    /// SDNUMNEWSYMS — so a dictionary without input and without new symbols (SDNUMINSYMS, SDNUMNEWSYMS and SDNUMEXSYMS 0) still decodes one run,
    /// of length 0. Such a dictionary, arithmetically (IAEX, then the end marker) and with Huffman coding (table B.1, then the end of the
    /// segment), before a generic region on the same page: nothing reported, the region drawn.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dv1_SymbolDictionaryWithoutSymbols_ReadsOneExportRun(bool huffman)
    {
        byte[] dictionary = huffman
            ? [0x00, 0x01, .. D5U32(0), .. D5U32(0), .. new D4Bits().Code(D4B1(0)).ToArray()]
            : [0x00, 0x00, .. D5NominalAt.Select(v => (byte)(sbyte)v), .. D5U32(0), .. D5U32(0), .. new D5Arith().Int("IAEX", 0).Finish()];
        var bitmap = D5Bitmap.Noise(16, 8, 41);
        var (image, truncated, deviations) =
            D5Decode([.. D5PageInfo(16, 8), .. D5Segment(1, 0, dictionary), .. D5Segment(2, 38, D5GenericRegion(bitmap))], 16, 8);
        Assert.Empty(deviations);
        Assert.False(truncated);
        Assert.Equal(bitmap.PdfBits(), image);
    }

    // ------------------------------------------------------------ the limits of PdfLimits

    /// <summary>
    /// ITU-T T.88, 6.7.2 and 7.4.4.1.4: a pattern dictionary holds GRAYMAX + 1 patterns; the decoder takes at most
    /// <see cref="PdfLimits.MaxJbig2Patterns"/> (65 536). An MMR pattern dictionary of patterns of 1 × 1 (as in
    /// <see cref="Db_PatternDictionaries_EachPatternPaidFor"/>) whose last pattern is black, under a halftone region of one grid point that sets
    /// the last pattern: with GRAYMAX 65 535 the dictionary is read and the point drawn black, undamaged; with GRAYMAX 65 536 the dictionary is
    /// refused and the image reported as damaged, the point white.
    /// </summary>
    [Theory]
    [InlineData(65535)]
    [InlineData(65536)]
    public void Dv1_PatternDictionary_GrayMaxAtAndBeyondTheLimit(int grayMax)
    {
        var count = grayMax + 1;
        var rowBytes = (count + 7) / 8;
        var row = new byte[rowBytes];
        row[(count - 1) / 8] |= (byte)(0x80 >> ((count - 1) % 8));
        byte[] dictionary = [0x01, 1, 1, .. D5U32(grayMax), .. CcittEncoder.EncodeG4(row, count, 1, rowBytes, blackIs1: true)];
        var gray = grayMax ^ grayMax >> 1;
        byte[] planes = [.. Enumerable.Range(0, D4CeilLog2(count)).Reverse()
            .SelectMany(j => CcittEncoder.EncodeG4([(byte)((gray >> j & 1) << 7)], 1, 1, 1, blackIs1: true))];
        var h = new D4Halftone(1, 1, new D4Grid(1, 1, 0, 0, 256, 0), [[grayMax]]) { Mmr = true };
        byte[] stream = [.. D5PageInfo(8, 1), .. D5Segment(1, 16, dictionary), .. D5Segment(2, 22, Dv1HalftoneRegion(h, planes), 1)];
        var (image, truncated, deviations) = D5Decode(stream, 8, 1);
        if (grayMax < PdfLimits.MaxJbig2Patterns)
        {
            Assert.Equal(0x7F, image[0]);
            Assert.False(truncated);
            Assert.Empty(deviations);
        }
        else
        {
            Assert.True(truncated);
            Assert.Equal(0xFF, image[0]);
        }
    }

    /// <summary>
    /// ITU-T T.88, 6.6.2 (Table 20, HGW and HGH) and 7.4.5.1.2.1 and 7.4.5.1.2.2: the grid of a halftone region is HGW × HGH points; the decoder
    /// takes at most <see cref="PdfLimits.MaxJbig2SymbolSize"/> (2^20) in each direction. A halftone region with HGW 2^20 + 1 and HGH 1, and one
    /// with HGW 1 and HGH 2^20 + 1, on a small pattern dictionary and with only a few data bytes behind: refused before the grey-scale image is
    /// made — decoding the stream allocates hardly more than decoding it without the region — and the image is reported as damaged.
    /// </summary>
    [Theory]
    [InlineData((1 << 20) + 1, 1)]
    [InlineData(1, (1 << 20) + 1)]
    public void Dv1_Halftone_GridBeyond2To20_RefusedBeforeTheGrayImage(int hgw, int hgh)
    {
        byte[] dictionary = [0x01, 1, 1, .. D5U32(1), .. CcittEncoder.EncodeG4([0x40], 2, 1, 1, blackIs1: true)];
        var h = new D4Halftone(8, 1, new D4Grid(hgw, hgh, 0, 0, 256, 0), [[0]]) { Mmr = true };
        byte[] page = [.. D5PageInfo(8, 1), .. D5Segment(1, 16, dictionary)];
        byte[] stream = [.. page, .. D5Segment(2, 22, Dv1HalftoneRegion(h, C1Pack("1" + Dv1Eofb)), 1)];
        var (image, truncated, _) = D5Decode(stream, 8, 1);
        Assert.True(truncated);
        Assert.Equal(0xFF, image[0]);

        Dv1Allocated(page, 8, 1);
        var without = Dv1Allocated(page, 8, 1);
        var with = Dv1Allocated(stream, 8, 1);
        Assert.True(with - without < 64 * 1024, $"{with - without} Bytes für den abgewiesenen Bereich");
    }

    /// <summary>
    /// ITU-T T.88, 6.6.2 (Table 20) and 7.4.5.1.2.1: a grid of HGW 2^20 (<see cref="PdfLimits.MaxJbig2SymbolSize"/>) by HGH 1 is read. Its one MMR
    /// bitplane sets the black pattern at the first and the last grid point, the grid vector (1/256, 0) puts point ng at column ⌊ng / 256⌋: the
    /// first and the last column of the region of 4 096 × 1 black, undamaged (the image is large enough for the work of 2^20 grid points).
    /// </summary>
    [Fact]
    public void Dv1_Halftone_GridWidthOf2To20_Read()
    {
        const int points = 1 << 20;
        byte[] dictionary = [0x01, 1, 1, .. D5U32(1), .. CcittEncoder.EncodeG4([0x40], 2, 1, 1, blackIs1: true)];
        var plane = new byte[points / 8];
        plane[0] = 0x80;
        plane[^1] = 0x01;
        var h = new D4Halftone(4096, 1, new D4Grid(points, 1, 0, 0, 1, 0), [[0]]) { Mmr = true };
        var data = CcittEncoder.EncodeG4(plane, points, 1, points / 8, blackIs1: true);
        byte[] stream = [.. D5PageInfo(4096, 1024), .. D5Segment(1, 16, dictionary), .. D5Segment(2, 22, Dv1HalftoneRegion(h, data), 1)];
        var (image, truncated, deviations) = D5Decode(stream, 4096, 1024);
        Assert.Empty(deviations);
        Assert.False(truncated);
        Assert.Equal(0x7F, image[0]);
        Assert.Equal(0xFE, image[511]);
        Assert.All(image[1..511], b => Assert.Equal(0xFF, b));
        Assert.All(image[512..], b => Assert.Equal(0xFF, b));
    }

    /// <summary>
    /// ITU-T T.88, 7.4.3.1.4, sentence 2: SBNUMINSTANCES is the number of symbol instances of a text region; the decoder takes at most
    /// <see cref="PdfLimits.MaxJbig2Size"/> (2^24). An arithmetic text region whose field says 2^24 + 1 or 0xFFFFFFFF, with only a few data bytes
    /// behind: refused before an instance is read — decoding the stream allocates hardly more than decoding it without the region — and the
    /// image is reported as damaged, nothing drawn.
    /// </summary>
    [Theory]
    [InlineData((1L << 24) + 1)]
    [InlineData(0xFFFFFFFFL)]
    public void Dv1_TextRegion_InstanceCountBeyond2To24_RefusedBeforeAnInstance(long instances)
    {
        byte[] page = [.. D5PageInfo(8, 4), .. D5Segment(1, 0, D5Dictionary(D5Bitmap.Of("##", "#.")))];
        byte[] stream = [.. page, .. D5Segment(2, 6, [.. D5RegionInfo(8, 4), 0x00, 0x10, .. D5U32(instances), 0x00, 0x00, 0xFF, 0xAC], 1)];
        var (image, truncated, _) = D5Decode(stream, 8, 4);
        Assert.True(truncated);
        Assert.All(image, b => Assert.Equal(0xFF, b));

        Dv1Allocated(stream, 8, 4);
        var without = Dv1Allocated(page, 8, 4);
        var with = Dv1Allocated(stream, 8, 4);
        Assert.True(with - without < 64 * 1024, $"{with - without} Bytes für den abgewiesenen Bereich");
    }
}
