using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Filters.Jbig2;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// What the JBIG2 decoder does with data that break ITU-T T.88 (08/2018), and with damaged data: values whose meaning the norm leaves
/// open are read on and the image is reported as damaged (S-A A318), what changes nothing in the image is passed over (S-A A319), cut-off
/// data are reported, and table values are exact (docs/FEHLERGEDAECHTNIS.md, No. 1450).
/// </summary>
public sealed class Jbig2DeviationTests
{
    /// <summary>A segment header (T.88, 7.2) with a one-byte number, one-byte references, page 1, and the data.</summary>
    private static byte[] Segment(int number, int type, byte[] data, params byte[] referred) =>
    [
        0, 0, 0, (byte)number, (byte)type, (byte)(referred.Length << 5), .. referred, 1,
        (byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length, .. data,
    ];

    private static byte[] U32(long value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static byte[] PageInfo(int width, int height, byte flags = 0) =>
        Segment(0, 48, [.. U32(width), .. U32(height), 0, 0, 0, 0, 0, 0, 0, 0, flags, 0, 0]);

    private static byte[] RegionInfo(int width, long height, byte flags = 0) => [.. U32(width), .. U32(height), 0, 0, 0, 0, 0, 0, 0, 0, flags];

    /// <summary>Bits written most significant first, the last byte filled with zeros.</summary>
    private sealed class Bits
    {
        private readonly List<int> _bits = [];

        public Bits Code(string code)
        {
            _bits.AddRange(code.Where(ch => ch is '0' or '1').Select(ch => ch - '0'));
            return this;
        }

        public Bits Value(long value, int count)
        {
            for (var i = count - 1; i >= 0; i--) _bits.Add((int)(value >> i & 1));
            return this;
        }

        public byte[] ToArray()
        {
            while (_bits.Count % 8 != 0) _bits.Add(0);
            return [.. Enumerable.Range(0, _bits.Count / 8).Select(i => (byte)Enumerable.Range(0, 8).Sum(k => _bits[i * 8 + k] << (7 - k)))];
        }
    }

    private static (byte[] Image, bool Truncated, SortedSet<string> Deviations) Decode(byte[] data, int width, int height) =>
        Decode(data, null, width, height);

    private static (byte[] Image, bool Truncated, SortedSet<string> Deviations) Decode(byte[] data, byte[]? globals, int width, int height)
    {
        var truncated = false;
        var deviations = new SortedSet<string>();
        var image = Jbig2Decoder.Decode(data, globals, width, height, ref truncated, deviations);
        return (image, truncated, deviations);
    }

    /// <summary>A noisy 64 × 64 image coded by the program's own encoder: page information and one generic region, ending with 0xFF 0xAC.</summary>
    private static byte[] NoisyPage()
    {
        var bits = new byte[8 * 64];
        var state = 12345u;
        for (var i = 0; i < bits.Length; i++)
        {
            state = state * 1103515245 + 12345;
            bits[i] = (byte)(state >> 16);
        }
        return Jbig2Encoder.Generic(bits, 64, 64, 8);
    }

    /// <summary>
    /// T.88, 7.2.7 and E.3.6: a segment longer than the stream, and arithmetic data cut off before their end (the length made to fit), were
    /// decoded to the last row from 1-bits fed beyond the end and counted as whole; both are reported now. The whole stream decodes without
    /// a report, and the rows before the cut as before.
    /// </summary>
    [Fact]
    public void CutOffArithmeticData_AreReported()
    {
        var whole = NoisyPage();
        var (image, truncated, _) = Decode(whole, 64, 64);
        Assert.False(truncated);

        var cut = whole[..(whole.Length - 200)];
        var (shortImage, shortTruncated, shortDeviations) = Decode(cut, 64, 64);
        Assert.True(shortTruncated);
        Assert.Contains("truncated", shortDeviations);
        Assert.Equal(image.AsSpan(0, 8 * 8).ToArray(), shortImage.AsSpan(0, 8 * 8).ToArray());

        // the length of the region made to fit what is left: only the decoder running past the data tells
        var fitted = (byte[])cut.Clone();
        var length = (fitted[30 + 7] << 24 | fitted[30 + 8] << 16 | fitted[30 + 9] << 8 | fitted[30 + 10]) - 200;
        U32(length).CopyTo(fitted, 30 + 7);
        var (_, fittedTruncated, fittedDeviations) = Decode(fitted, 64, 64);
        Assert.True(fittedTruncated);
        Assert.Equal(["arithmetic-end"], fittedDeviations);
    }

    /// <summary>
    /// T.88, 7.4.1.5: the external combination operator has the values 0 to 4. With the page allowing the regions their own operator, 5
    /// composes as REPLACE and the image is reported as damaged (S-A A318); without that permission the field has no effect.
    /// </summary>
    [Fact]
    public void OperatorBeyondFour_ReportedWhereTheRegionsOwnOperatorCounts()
    {
        var page = NoisyPage();
        var reference = Decode(page, 64, 64).Image;
        page[57] = 5;
        var (image, truncated, _) = Decode(page, 64, 64);
        Assert.False(truncated);
        Assert.Equal(reference, image);

        page[27] |= 0x40;
        (image, truncated, var deviations) = Decode(page, 64, 64);
        Assert.True(truncated);
        Assert.Contains("operator", deviations);
        Assert.Equal(reference, image);
    }

    /// <summary>
    /// A Huffman symbol dictionary (tables B.4 and B.2) of one black symbol of 1 × 1 pixels, uncompressed (BMSIZE 0), with the export runs
    /// <paramref name="runs"/> (B.1) and SDNUMEXSYMS <paramref name="exported"/>; <paramref name="flags"/> added to SDHUFF.
    /// </summary>
    private static byte[] OneSymbolDictionary(int exported = 1, int[]? runs = null, int flags = 0)
    {
        var bits = new Bits().Code("0").Code("10").Code("111111").Code("0").Value(0, 4);   // HCDH +1, DW +1, OOB, BMSIZE 0
        var head = bits.ToArray();
        var exports = new Bits();
        foreach (var run in runs ?? [0, 1]) exports.Code("0").Value(run, 4);
        return [(byte)(flags >> 8), (byte)(1 | flags), .. U32(exported), .. U32(1), .. head, 0x80, .. exports.ToArray()];
    }

    /// <summary>
    /// T.88, 6.5.10 step 5: a dictionary exports exactly SDNUMEXSYMS symbols. One that exports another number shifts the symbol numbers of
    /// every region that refers to it and to a dictionary after it: read as it comes, the image reported as damaged (S-A A318).
    /// </summary>
    [Fact]
    public void SymbolDictionary_ExportingAnotherNumber_IsReported()
    {
        Assert.False(Decode([.. PageInfo(8, 4), .. Segment(1, 0, OneSymbolDictionary())], 8, 4).Truncated);
        var (_, truncated, deviations) = Decode([.. PageInfo(8, 4), .. Segment(1, 0, OneSymbolDictionary(exported: 2))], 8, 4);
        Assert.True(truncated);
        Assert.Equal(["exported"], deviations);
    }

    /// <summary>
    /// T.88, 6.5.10: export runs may be 0. Three in a row were refused as damage, because an endless stream of them had kept the decoder
    /// busy; each run is paid for now, and the norm's data are read.
    /// </summary>
    [Fact]
    public void SymbolDictionary_ZeroRunsInARow_AreRead()
    {
        var (_, truncated, deviations) = Decode([.. PageInfo(8, 4), .. Segment(1, 0, OneSymbolDictionary(runs: [0, 0, 0, 1]))], 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    /// <summary>
    /// T.88, 7.2.5: a dictionary or region that refers to a segment without a result has its symbols, tables or patterns shifted: reported
    /// (S-A A318). An extension segment may refer to any segment (7.4.14): a comment on the page and its region changes nothing.
    /// </summary>
    [Fact]
    public void ReferenceToASegmentWithoutResult_IsReported_ByADictionaryOnly()
    {
        var (_, truncated, deviations) = Decode([.. PageInfo(8, 4), .. Segment(1, 0, OneSymbolDictionary(), 9)], 8, 4);
        Assert.True(truncated);
        Assert.Equal(["reference"], deviations);

        var page = NoisyPage();
        byte[] comment = [.. Segment(2, 62, [0x20, 0, 0, 0, 0, 0, 0, 0], 0, 1)];
        var (_, commentTruncated, commentDeviations) = Decode([.. page, .. comment], 64, 64);
        Assert.False(commentTruncated);
        Assert.Empty(commentDeviations);
    }

    /// <summary>A code table segment (T.88, 7.4.13, B.2) with one line of prefix length 1 and range length 0: the value <paramref name="low"/> has the code 0.</summary>
    private static byte[] OneValueTable(long low, bool oob = false) =>
        [(byte)(oob ? 1 : 0), .. U32(low), .. U32(low + 1), (byte)(oob ? 0x88 : 0x80)];   // HTPS 1, HTRS 1: line "1 0", lower 0, upper 0 (, OOB 1)

    /// <summary>
    /// A Huffman text region of 8 × 4 (T.88, 7.4.3) placing symbol 0 of the dictionary it refers to once at the top left, with SBHUFF flags
    /// <paramref name="huffFlags"/>: the symbol ID table of one symbol of length 1, then STRIPT and DT (B.11), FS (<paramref name="fs"/>), the ID
    /// and the end of the strip (<paramref name="ds"/>).
    /// </summary>
    private static byte[] TextRegion(int huffFlags, string fs, string ds)
    {
        var bits = new Bits().Value(0, 4).Value(1, 4);
        for (var i = 2; i < 35; i++) bits.Value(0, 4);   // run code lengths: RUNCODE1 of length 1
        bits.Code("0");                                   // the symbol's code length: 1
        var table = bits.ToArray();
        var data = new Bits().Code("0").Code("0").Code(fs).Code("0").Code(ds).ToArray();
        return [.. RegionInfo(8, 4), 0x00, 0x11, (byte)(huffFlags >> 8), (byte)huffFlags, .. U32(1), .. table, .. data];
    }

    /// <summary>
    /// T.88, 7.4.3.1.2: SBHUFFFS 2 is not allowed. Taken as a table segment, as before, it shifted every later table onto the wrong field;
    /// refused as damage now, as the same value is in a symbol dictionary. FS 3 takes the table segment.
    /// </summary>
    [Fact]
    public void TextRegion_TableSelectionTwo_IsRefused()
    {
        byte[] Stream(int fsSelection) =>
            [.. PageInfo(8, 4), .. Segment(1, 0, OneSymbolDictionary()), .. Segment(2, 53, OneValueTable(0)),
             .. Segment(3, 6, TextRegion(fsSelection, "0", "01"), 1, 2)];
        var (image, truncated, _) = Decode(Stream(3), 8, 4);
        Assert.False(truncated);
        Assert.Equal(0x7F, image[0]);   // the black symbol at the top left (PDF: 0 = black)

        (image, truncated, _) = Decode(Stream(2), 8, 4);
        Assert.True(truncated);
        Assert.Equal(0xFF, image[0]);
    }

    /// <summary>
    /// T.88, 6.4.5 step 3 c ii and 7.4.3.1.6: a strip ends with the out-of-band value of SBHUFFDS. A table segment for DS without one lets
    /// every strip run to the last instance: read on, reported (S-A A318).
    /// </summary>
    [Fact]
    public void TextRegion_DsTableWithoutOutOfBand_IsReported()
    {
        byte[] Stream(bool oob) =>
            [.. PageInfo(8, 4), .. Segment(1, 0, OneSymbolDictionary()), .. Segment(2, 53, OneValueTable(0, oob)),
             .. Segment(3, 6, TextRegion(3 << 2, "000000000", oob ? "1" : "0"), 1, 2)];
        var (image, truncated, _) = Decode(Stream(true), 8, 4);
        Assert.False(truncated);
        Assert.Equal(0x7F, image[0]);

        (image, truncated, var deviations) = Decode(Stream(false), 8, 4);
        Assert.True(truncated);
        Assert.Equal(["strip-end", "table-oob"], deviations);
        Assert.Equal(0x7F, image[0]);
    }

    /// <summary>
    /// T.88, 6.4.5 step 4 c ii: after the last instance of the region its strip ends with the out-of-band value of SBHUFFDS. A value there
    /// instead ends the strip all the same — the region has all its instances, and what would follow is no part of it —, in silence
    /// (S-A A319), noted as a deviation that changes nothing (docs/FEHLERGEDAECHTNIS.md, No. 1500).
    /// </summary>
    [Fact]
    public void TextRegion_ValueInsteadOfOutOfBandAfterTheLastInstance_EndsTheStripInSilence()
    {
        byte[] Stream(string ds) =>
            [.. PageInfo(8, 4), .. Segment(1, 0, OneSymbolDictionary()), .. Segment(2, 53, OneValueTable(0, oob: true)),
             .. Segment(3, 6, TextRegion(3 << 2, "000000000", ds), 1, 2)];
        var (image, truncated, deviations) = Decode(Stream("1"), 8, 4);
        Assert.False(truncated);
        Assert.DoesNotContain("strip-end", deviations);
        Assert.Equal(0x7F, image[0]);

        (image, truncated, deviations) = Decode(Stream("0"), 8, 4);
        Assert.False(truncated);
        Assert.Contains("strip-end", deviations);
        Assert.Equal(0x7F, image[0]);
    }

    /// <summary>
    /// Patterns of 4 × 4 for a halftone region coded with MMR (T.88, 6.7, 7.4.4): white, the left half black, all black (GRAYMAX 2);
    /// <paramref name="width"/> = 0 makes them empty.
    /// </summary>
    private static byte[] Patterns(int width = 4)
    {
        var rows = new byte[4 * 2];
        // collective bitmap 12 wide: pattern 0 (x 0–3) white, pattern 1 (x 4–7) left half black, pattern 2 (x 8–11) black
        for (var y = 0; y < 4; y++) rows[y * 2] = 0b0000_1100;
        for (var y = 0; y < 4; y++) rows[y * 2 + 1] = 0b1111_0000;
        var mmr = width == 0 ? [] : CcittEncoder.EncodeG4(rows, 12, 4, 2, blackIs1: true);
        return [0x01, (byte)width, 4, .. U32(2), .. mmr];
    }

    /// <summary>
    /// A halftone region (T.88, 7.4.5) of 8 × 4 with a grid of 2 × 1 cells, coded with MMR, the cells' grey values <paramref name="first"/> and
    /// <paramref name="second"/> (two bit planes, Gray-coded, C.5); <paramref name="flags"/> added to the MMR bit.
    /// </summary>
    private static byte[] Halftone(int first, int second, int flags = 0, long height = 4)
    {
        int Gray(int v) => v ^ (v >> 1);
        byte Plane(int bit) => (byte)((Gray(first) >> bit & 1) << 7 | (Gray(second) >> bit & 1) << 6);
        var planes = new[] { 1, 0 }.SelectMany(bit => CcittEncoder.EncodeG4([Plane(bit)], 2, 1, 1, blackIs1: true)).ToArray();
        return [.. RegionInfo(8, height), (byte)(0x01 | flags), .. U32(2), .. U32(1), .. U32(0), .. U32(0), 4, 0, 0, 0, .. planes];
    }

    private static byte[] HalftonePage(byte[] patterns, byte[] halftone) =>
        [.. PageInfo(8, 4), .. Segment(1, 16, patterns), .. Segment(2, 22, halftone, 1)];

    /// <summary>
    /// T.88, 6.6.5.2, 7.4.5.1.1, 7.4.4.1.2 and 7.2.7: a grey value beyond HNUMPATS − 1 takes the last pattern, the combination operators 5
    /// to 7 compose as REPLACE, patterns of width 0 are empty — each reported as damage now (S-A A318); a halftone region of unknown height,
    /// which only an immediate generic region may have, was set with height 0 and drew nothing, and is refused as a text region is.
    /// </summary>
    [Fact]
    public void Halftone_ValuesTheNormLeavesOpen_AreReported()
    {
        var (image, truncated, deviations) = Decode(HalftonePage(Patterns(), Halftone(2, 1)), 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(0x03, image[0]);   // the black cell, then the cell with its left half black (PDF: 0 = black)

        (image, truncated, deviations) = Decode(HalftonePage(Patterns(), Halftone(2, 3)), 8, 4);
        Assert.True(truncated);
        Assert.Equal(["gray"], deviations);
        Assert.Equal(0x00, image[0]);   // the last pattern, black, for 3

        (_, truncated, deviations) = Decode(HalftonePage(Patterns(), Halftone(2, 1, 5 << 4)), 8, 4);
        Assert.True(truncated);
        Assert.Equal(["operator"], deviations);

        (_, truncated, deviations) = Decode(HalftonePage(Patterns(width: 0), Halftone(0, 0)), 8, 4);
        Assert.True(truncated);
        Assert.Contains("pattern-size", deviations);

        (_, truncated, _) = Decode(HalftonePage(Patterns(), Halftone(2, 1, height: 0xFFFFFFFF)), 8, 4);
        Assert.True(truncated);
    }

    /// <summary>
    /// An immediate refinement region (T.88, 7.4.7) of <paramref name="width"/> × 4 at the top left, template 1, all pixels white, referring
    /// to <paramref name="referred"/>: every context is 0 when reference and result are white.
    /// </summary>
    private static byte[] Refinement(int width, params byte[] referred) => RefinementSegment(3, 42, width, 0, 0, referred);

    /// <summary>
    /// A refinement region of <paramref name="width"/> × 4 at (<paramref name="x"/>, 0) with the region flags <paramref name="regionFlags"/>
    /// (bits 0 to 2: the operator), template 1, every pixel coded as 0 — white where its reference is white.
    /// </summary>
    private static byte[] RefinementSegment(int number, int type, int width, long x, byte regionFlags, params byte[] referred)
    {
        var encoder = new MqEncoder();
        var cx = new byte[1 << 13];
        for (var i = 0; i < width * 4; i++) encoder.Encode(cx, 0, 0);
        return Segment(number, type, [.. U32(width), .. U32(4), .. U32(x), 0, 0, 0, 0, regionFlags, 0x01, .. encoder.Finish()], referred);
    }

    /// <summary>
    /// A refinement region of <paramref name="width"/> × 4 at the top left, template 0 with the adaptive pixels RA1 (<paramref name="x1"/>,
    /// <paramref name="y1"/>) and RA2 (<paramref name="x2"/>, <paramref name="y2"/>) (T.88, 7.4.7.3), every pixel coded as 0 — white where its
    /// reference is white.
    /// </summary>
    private static byte[] RefinementTemplate0(int width, int x1, int y1, int x2, int y2, params byte[] referred)
    {
        var encoder = new MqEncoder();
        var cx = new byte[1 << 13];
        for (var i = 0; i < width * 4; i++) encoder.Encode(cx, 0, 0);
        return Segment(3, 42, [.. U32(width), .. U32(4), .. U32(0), 0, 0, 0, 0, 0, 0x00, (byte)x1, (byte)y1, (byte)x2, (byte)y2, .. encoder.Finish()],
            referred);
    }

    /// <summary>
    /// T.88, 6.3.5.3 and Figure 12: the first adaptive pixel of refinement template 0 (RA1) lies on the bitmap being decoded — above the
    /// current row, or in it left of the current pixel; the second (RA2) lies on the reference, where every pixel is known. RA1 on or right
    /// of the current pixel, or below its row, reads pixels not yet decoded: read as 0 and reported (S-A A318); RA2 anywhere is not.
    /// </summary>
    [Theory]
    [InlineData(-1, -1, false)]
    [InlineData(-2, 0, false)]
    [InlineData(0, 0, true)]
    [InlineData(1, 0, true)]
    [InlineData(-1, 1, true)]
    public void RefinementTemplate0_FirstAdaptivePixelNotYetDecoded_IsReported(int x, int y, bool reported)
    {
        var (image, truncated, deviations) = Decode([.. PageInfo(8, 4, 0x22), .. WhiteIntermediate(), .. RefinementTemplate0(4, x, y, 2, 2, 1)], 8, 4);
        Assert.Equal(reported, truncated);
        Assert.Equal(reported ? new[] { "at" } : [], deviations);
        Assert.Equal(0xFF, image[0]);
    }

    /// <summary>An intermediate generic region (type 36) of 4 × 4, white, template 0 with the usual AT pixels.</summary>
    private static byte[] WhiteIntermediate()
    {
        var encoder = new MqEncoder();
        var cx = new byte[1 << 16];
        for (var i = 0; i < 16; i++) encoder.Encode(cx, 0, 0);
        return Segment(1, 36, [.. RegionInfo(4, 4), 0x00, 3, 0xFF, 0xFD, 0xFF, 2, 0xFE, 0xFE, 0xFE, .. encoder.Finish()]);
    }

    /// <summary>
    /// T.88, 7.4.7.4 and 7.4.7.5 sentences 4 and 5: a refinement refers to an intermediate region of its own size, or to none (then it
    /// refines the page). One that refers to a table refines the page, one that refers to a region of another size refines that region as it
    /// lies — both reported (S-A A318). The page says it may have refinements and intermediate regions (T.88, 7.4.8.5, bits 1 and 5).
    /// </summary>
    [Fact]
    public void Refinement_ReferringToNoBitmapOrAnotherSize_IsReported()
    {
        var (_, truncated, deviations) = Decode([.. PageInfo(8, 4, 0x22), .. WhiteIntermediate(), .. Refinement(4, 1)], 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);

        (_, truncated, deviations) = Decode([.. PageInfo(8, 4, 0x22), .. Segment(1, 53, OneValueTable(0)), .. RefinementSegment(3, 42, 8, 0, 4, 1)], 8, 4);
        Assert.True(truncated);
        Assert.Equal(["refinement-reference"], deviations);

        (_, truncated, deviations) = Decode([.. PageInfo(8, 4, 0x22), .. WhiteIntermediate(), .. Refinement(8, 1)], 8, 4);
        Assert.True(truncated);
        Assert.Equal(["refinement-size"], deviations);
    }

    /// <summary>
    /// T.88, 8.2 and 7.4.7.5 step 1: every intermediate region is refined once before the page ends, by a refinement at its place with its
    /// operator. One never refined, one refined a second time (it is refined again as it was decoded), and one refined at another place or
    /// with another operator (composed where and as the refinement says) are reported (S-A A318). A refinement of the page is composed with
    /// REPLACE whatever operator it names (8.2 step 5 c); decoders differ there: reported too (S-A A318).
    /// </summary>
    [Fact]
    public void Refinement_OfAnIntermediateRegion_OnceAtItsPlaceWithItsOperator()
    {
        var (_, truncated, deviations) = Decode([.. PageInfo(8, 4, 0x22), .. WhiteIntermediate()], 8, 4);
        Assert.True(truncated);
        Assert.Equal(["unrefined"], deviations);

        (_, truncated, deviations) = Decode(
            [.. PageInfo(8, 4, 0x22), .. WhiteIntermediate(), .. RefinementSegment(3, 42, 4, 0, 0, 1), .. RefinementSegment(4, 42, 4, 0, 0, 1)], 8, 4);
        Assert.True(truncated);
        Assert.Equal(["refinement-twice"], deviations);

        (_, truncated, deviations) = Decode([.. PageInfo(8, 4, 0x22), .. WhiteIntermediate(), .. RefinementSegment(3, 42, 4, 1, 0, 1)], 8, 4);
        Assert.True(truncated);
        Assert.Equal(["refinement-place"], deviations);

        // (the page does not allow other operators, bit 6: the refinement with XOR over a page of OR is noted for that as well — as damage
        // only where XOR and OR give other pixels; No. 1505)
        (_, truncated, deviations) = Decode([.. PageInfo(8, 4, 0x22), .. WhiteIntermediate(), .. RefinementSegment(3, 42, 4, 0, 2, 1)], 8, 4);
        Assert.True(truncated);
        Assert.Equal(["page-operator", "refinement-place"], deviations);

        // an intermediate refinement (type 40) is itself refined later: the first is taken, the second is due
        (_, truncated, deviations) = Decode(
            [.. PageInfo(8, 4, 0x22), .. WhiteIntermediate(), .. RefinementSegment(3, 40, 4, 0, 0, 1), .. RefinementSegment(4, 42, 4, 0, 0, 3)], 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);

        (_, truncated, deviations) = Decode([.. PageInfo(8, 4, 0x02), .. RefinementSegment(3, 42, 8, 0, 0)], 8, 4);
        Assert.True(truncated);
        Assert.Equal(["refinement-operator"], deviations);

        (_, truncated, deviations) = Decode([.. PageInfo(8, 4, 0x02), .. RefinementSegment(3, 42, 8, 0, 4)], 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    /// <summary>
    /// T.88, 6.2.6: MMR data of a generic region use the coding of ITU-T T.6 without its uncompressed mode (2.3.1). Data that use it all the
    /// same are read as T.6 says — one row of 8 pixels: the entrance, the patterns 01, 1, 0001 and the exit with one white pixel and tag 0
    /// give white, black, black, three white, black, white — and the image is reported as damaged (S-A A318).
    /// </summary>
    [Fact]
    public void MmrWithTheUncompressedMode_IsReadAndReported()
    {
        var mmr = new Bits().Code("0000001111").Code("01").Code("1").Code("0001").Code("00000001").Code("0").ToArray();
        var (image, truncated, deviations) = Decode([.. PageInfo(8, 1), .. Segment(1, 38, [.. RegionInfo(8, 1), 0x01, .. mmr])], 8, 1);
        Assert.True(truncated);
        Assert.Equal(["mmr-uncompressed"], deviations);
        Assert.Equal(unchecked((byte)~0b0110_0010), image[0]);
    }

    /// <summary>
    /// T.88, 6.1 leaves a decoder free where the data break the norm. What changes nothing in the image is passed over in silence (S-A A319):
    /// reserved bits of the region information, the template bits of a pattern dictionary coded with MMR. An adaptive pixel on a pixel not
    /// yet decoded is read as 0, but decoders differ there: reported (S-A A318).
    /// </summary>
    [Fact]
    public void WhatChangesNothing_IsPassedOverInSilence()
    {
        var page = NoisyPage();
        var reference = Decode(page, 64, 64).Image;
        page[57] |= 0x10;
        var (image, truncated, deviations) = Decode(page, 64, 64);
        Assert.False(truncated);
        Assert.Equal(["reserved"], deviations);
        Assert.Equal(reference, image);

        var patterns = Patterns();
        patterns[0] |= 0x02;
        (_, truncated, deviations) = Decode(HalftonePage(patterns, Halftone(2, 1)), 8, 4);
        Assert.False(truncated);
        Assert.Equal(["unused"], deviations);

        // the first AT pixel of a generic region moved onto the current pixel (template 0, AT bytes after the flags)
        var atPage = NoisyPage();
        atPage[59] = 0;
        atPage[60] = 0;
        (_, truncated, deviations) = Decode(atPage, 64, 64);
        Assert.True(truncated);
        Assert.Contains("at", deviations);
        Assert.DoesNotContain("reserved", deviations);
    }

    /// <summary>
    /// T.88, B.2 sentence 5: every value of a table lies between −2^31 and 2^31 − 1, and T.88, A.2 gives integers of 32 bits and more. Both
    /// decoders held their values to ±(2^30 − 1) without a rule; the values are exact now.
    /// </summary>
    [Fact]
    public void TableAndIntegerValues_AreExact()
    {
        var segment = OneValueTable((1L << 30) + 5);
        var table = Jbig2Huffman.FromSegment(segment, 0, segment.Length, new Jbig2Budget());
        Assert.Equal((1 << 30) + 5, table.Value(new Jbig2BitReader([0x00, 0x00], 0, 2)));

        var encoder = new MqEncoder();
        var cx = new byte[512];
        encoder.EncodeInt(cx, (1 << 30) + 7);
        encoder.EncodeInt(cx, -((1 << 30) + 9));
        var data = encoder.Finish();
        var decoder = new MqDecoder(data, 0, data.Length);
        var dx = new byte[512];
        Assert.Equal((1 << 30) + 7, decoder.DecodeInt(dx));
        Assert.Equal(-((1 << 30) + 9), decoder.DecodeInt(dx));
    }

    /// <summary>
    /// T.88, B.2 steps 5 to 5d: a line is read before the test whether the ranges reach HTHIGH; checked first, a segment with HTLOW equal to
    /// HTHIGH read no line, and the lower and upper range lines came from its fields. A range length over 32 leaves the values of B.2
    /// sentence 5: C# shifted by the low six bits of the count, so 64 added 1.
    /// </summary>
    [Fact]
    public void TableSegment_LinesAsB2Reads_And_RangeBeyond32Refused()
    {
        // HTPS 2, HTRS 1, HTLOW = HTHIGH = 5: line (prefix 1, range 0), lower prefix 2, upper prefix 2 — codes 0, 10, 11
        byte[] equal = [0x02, .. U32(5), .. U32(5), .. new Bits().Value(1, 2).Value(0, 1).Value(2, 2).Value(2, 2).ToArray()];
        var table = Jbig2Huffman.FromSegment(equal, 0, equal.Length, new Jbig2Budget());
        Assert.Equal(5, table.Value(new Jbig2BitReader([0x00, 0x00], 0, 2)));

        // HTRS 8: one line of range length 64
        byte[] wide = [0x70, .. U32(0), .. U32(2), .. new Bits().Value(1, 1).Value(64, 8).Value(0, 1).Value(0, 1).ToArray()];
        Assert.Throws<Jbig2Exception>(() => Jbig2Huffman.FromSegment(wide, 0, wide.Length, new Jbig2Budget()));
    }

    /// <summary>
    /// ISO 32000-2, 7.4.7: the globals are a stream of their own before the image stream. Damaged globals ended the whole image, which stayed
    /// white; the image stream is read now, its generic region drawn, and the image reported as damaged (docs/FEHLERGEDAECHTNIS.md, No. 1451).
    /// </summary>
    [Fact]
    public void DamagedGlobals_TheImageStreamIsStillRead()
    {
        var page = NoisyPage();
        var reference = Decode(page, 64, 64).Image;
        byte[] wide = [0x70, .. U32(0), .. U32(2), .. new Bits().Value(1, 1).Value(64, 8).Value(0, 1).Value(0, 1).ToArray()];
        var globals = Segment(9, 53, wide);
        globals[6] = 0;   // page 0
        var (image, truncated, _) = Decode(page, globals, 64, 64);
        Assert.True(truncated);
        Assert.Equal(reference, image);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.7 sentences 24, 28 and 29: the segments of the image stream belong to page 1, those of the globals to page 0. A
    /// region of page 2 was drawn without a word; it is read as one of the image and reported now (S-A A318), and so is a table of page 1
    /// in the globals (docs/FEHLERGEDAECHTNIS.md, No. 1451).
    /// </summary>
    [Fact]
    public void SegmentOfAnotherPage_IsReadAndReported()
    {
        var page = NoisyPage();
        var reference = Decode(page, 64, 64).Image;
        page[30 + 6] = 2;   // the page association of the generic region
        var (image, truncated, deviations) = Decode(page, 64, 64);
        Assert.True(truncated);
        Assert.Equal(["page"], deviations);
        Assert.Equal(reference, image);

        var table = Segment(9, 53, OneValueTable(0));
        (image, truncated, deviations) = Decode(NoisyPage(), table, 64, 64);
        Assert.True(truncated);
        Assert.Equal(["page"], deviations);
        Assert.Equal(reference, image);
        table[6] = 0;
        (_, truncated, deviations) = Decode(NoisyPage(), table, 64, 64);
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    /// <summary>The noisy page with an unknown height (0xFFFFFFFF) and the page striping information <paramref name="striping"/> (T.88, 7.4.8.6).</summary>
    private static byte[] UnknownHeight(int striping = 0x8040)
    {
        var page = NoisyPage();
        U32(0xFFFFFFFF).CopyTo(page, 15);
        page[28] = (byte)(striping >> 8);
        page[29] = (byte)striping;
        return page;
    }

    private static byte[] EndOfStripe(int number, long row) => Segment(number, 50, U32(row));

    /// <summary>
    /// T.88, 7.4.8.6 and 7.4.10: a page of unknown height is striped and has an end of stripe; each end row lies below the one before, the
    /// last tells the height of the page, and no segment after an end of stripe changes the rows down to its end row. The height came from
    /// the regions, and the rest passed without a word; now the last end row gives it, and each break is reported (S-A A318). A page of
    /// unknown height without the striping bit and an end of page with data are read alike, in silence (S-A A319;
    /// docs/FEHLERGEDAECHTNIS.md, No. 1452).
    /// </summary>
    [Fact]
    public void StripesOfAPageOfUnknownHeight()
    {
        var reference = Decode(NoisyPage(), 64, 64).Image;
        var (image, truncated, deviations) = Decode([.. UnknownHeight(), .. EndOfStripe(2, 63)], 64, 64);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(reference, image);

        // the last end row 31: the rows below it are outside the page, and the image is higher than its page (No. 1497)
        (image, truncated, deviations) = Decode([.. UnknownHeight(), .. EndOfStripe(2, 31)], 64, 64);
        Assert.True(truncated);
        Assert.Equal(["page-smaller", "stripe"], deviations);
        Assert.Equal(reference.AsSpan(0, 32 * 8).ToArray(), image.AsSpan(0, 32 * 8).ToArray());
        Assert.All(image.AsSpan(32 * 8).ToArray(), b => Assert.Equal(0xFF, b));

        // no end of stripe; an end row above the one before; a region after an end of stripe over the rows down to it
        Assert.Equal(["stripe"], Decode(UnknownHeight(), 64, 64).Deviations);
        Assert.Equal(["stripe"], Decode([.. UnknownHeight(), .. EndOfStripe(2, 63), .. EndOfStripe(3, 40)], 64, 64).Deviations);
        var region = NoisyPage()[30..];
        // (the page then reaches row 127, below the image: cut to it, noted; No. 1497 — and the region keeps the number it has in front of the
        // end of stripe, noted; No. 1506)
        Assert.Equal(["numbers", "page-larger", "stripe"],
            Decode([.. UnknownHeight(), .. EndOfStripe(2, 63), .. region, .. EndOfStripe(3, 127)], 64, 64).Deviations);

        (image, truncated, deviations) = Decode([.. UnknownHeight(0x0040), .. EndOfStripe(2, 63)], 64, 64);
        Assert.False(truncated);
        Assert.Equal(["striping"], deviations);
        Assert.Equal(reference, image);
        // an end of page with data: the data change nothing, and the end of page, which a PDF image does not hold, is noted (No. 1504)
        (image, truncated, deviations) = Decode([.. NoisyPage(), .. Segment(2, 49, [0])], 64, 64);
        Assert.False(truncated);
        Assert.Equal(["end", "length"], deviations);
        Assert.Equal(reference, image);
    }

    /// <summary>
    /// A table segment of <paramref name="lines"/> lines of prefix length 0 (no code) and range length 0, two bits each: HTPS 1, HTRS 1.
    /// </summary>
    private static byte[] LongTable(int lines) => [0x00, .. U32(0), .. U32(lines), .. new byte[(2 * lines + 2 + 7) / 8]];

    /// <summary>
    /// The tables of an image stay until it is decoded, and each line costs two bits but some 40 bytes: all tables of one image together hold
    /// at most PdfLimits.MaxJbig2TableLines lines (docs/FEHLERGEDAECHTNIS.md, No. 1450).
    /// </summary>
    [Fact]
    public void TableLines_OfAllTablesTogether_AreBounded()
    {
        Assert.False(Decode([.. PageInfo(8, 4), .. Segment(1, 53, LongTable(40_000))], 8, 4).Truncated);
        Assert.True(Decode([.. PageInfo(8, 4), .. Segment(1, 53, LongTable(40_000)), .. Segment(2, 53, LongTable(40_000))], 8, 4).Truncated);
    }

    /// <summary>
    /// T.88, 6.5.9: BMSIZE is a byte count. A negative one, which only a table of the file can give, led the reader back into data already
    /// read; refused as damage.
    /// </summary>
    [Fact]
    public void SymbolDictionary_NegativeBitmapSize_IsRefused()
    {
        var dictionary = OneSymbolDictionary(flags: 0x40);
        var (_, truncated, _) = Decode([.. PageInfo(8, 4), .. Segment(1, 53, OneValueTable(-1)), .. Segment(2, 0, dictionary, 1)], 8, 4);
        Assert.True(truncated);
    }

    /// <summary>
    /// The context arrays a segment makes are paid for (Jbig2Budget.Contexts): 20 000 generic regions of one pixel for an image of one pixel
    /// allocated 64 KB each without cost, and dictionaries that keep their contexts held 72 KB each until the image was decoded.
    /// </summary>
    [Fact]
    public void ContextArrays_ArePaidFor()
    {
        var encoder = new MqEncoder();
        encoder.Encode(new byte[1 << 16], 0, 0);
        byte[] coded = [.. RegionInfo(1, 1), 0x00, 3, 0xFF, 0xFD, 0xFF, 2, 0xFE, 0xFE, 0xFE, .. encoder.Finish()];
        var regions = Enumerable.Range(0, 20_000).SelectMany(i => Segment(1, 38, coded)).ToArray();
        Assert.True(Decode([.. PageInfo(1, 1), .. regions], 1, 1).Truncated);
        Assert.False(Decode([.. PageInfo(1, 1), .. regions[..(regions.Length / 10_000)]], 1, 1).Truncated);

        // arithmetic dictionaries without symbols that keep their contexts (SDCTXRETAINED, bit 9)
        byte[] keeping = [0x02, 0x00, 3, 0xFF, 0xFD, 0xFF, 2, 0xFE, 0xFE, 0xFE, .. U32(0), .. U32(0)];
        var dictionaries = Enumerable.Range(0, 200).SelectMany(i => Segment(1, 0, keeping)).ToArray();
        Assert.True(Decode([.. PageInfo(1, 1), .. dictionaries], 1, 1).Truncated);
    }
}
