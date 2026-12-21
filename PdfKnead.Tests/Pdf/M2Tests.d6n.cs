using PdfKnead.Core.Pdf.Filters.Jbig2;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// ITU-T T.88 (08/2018), the segment header (7.2), segment types, references and page associations (7.3), the region segment flags (7.4.1.5)
/// and the symbol dictionary segment (7.4.2): the cases the tests of part d6 leave open, built with the helpers of parts d4 to d6.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ 7.2: the segment header

    /// <summary>
    /// A segment of page 1 whose header (ITU-T T.88, 7.2) has the long form of the referred-to count for any count (7.2.4: 7 in the three top bits,
    /// the count in 29 bits), followed by the retention bytes <paramref name="retain"/> and one-byte references.
    /// </summary>
    private static byte[] D6nLongFormSegment(int number, int type, byte[] data, byte[] retain, params byte[] referred) =>
    [
        0, 0, 0, (byte)number, (byte)type, 0xE0, 0, 0, (byte)referred.Length, .. retain, .. referred, 1, .. D5U32(data.Length), .. data,
    ];

    /// <summary>
    /// Page 8 × 4 with <paramref name="count"/> table segments (segments 1 on: those for SDHUFFDH, SDHUFFDW and SDHUFFBMSIZE, then tables no field
    /// needs), the dictionary of <see cref="D6DictionaryOfTables"/> referring to all of them in the long form with the retention bytes
    /// <paramref name="retain"/>, and a Huffman text region drawing its symbol at the top left.
    /// </summary>
    private static byte[] D6nLongFormPage(int count, byte[] retain)
    {
        byte[][] tables = [D6Table(1), D6Table(1, oob: true), D6Table(0), .. Enumerable.Range(3, count - 3).Select(i => D6Table(i))];
        var segments = new List<byte>(D5PageInfo(8, 4));
        for (var i = 0; i < count; i++) segments.AddRange(D5Segment(1 + i, 53, tables[i]));
        segments.AddRange(D6nLongFormSegment(count + 1, 0, D6DictionaryOfTables(), retain, [.. Enumerable.Range(1, count).Select(n => (byte)n)]));
        segments.AddRange(D5Segment(count + 2, 6, D6HuffmanText(0x0011, 0, D6PlainInstance), (byte)(count + 1)));
        return [.. segments];
    }

    /// <summary>
    /// ITU-T T.88, 7.2.4, sentences 24, 33, 41, 43, 45 and 46: in the long form of the referred-to count (the value 7) a retention bit of a
    /// reference the segment does not have is 0 — bits 4 to 7 of the first retention byte with three references, bits 6 and 7 with five, the
    /// bits of the second byte beyond the count with eight. Set, they change nothing: the decoder needs no retention bit, and the page is drawn
    /// as with them 0, undamaged. In the other case — the retention bits of the segment itself and of the segments it refers to — they may be
    /// 1: drawn the same. (The short form:
    /// <see cref="D6_SegmentHeader_RetainBitsWithoutReferences_ChangeNothing"/>; the count 5 or 6:
    /// <see cref="D6_SegmentHeader_ReferredCountFiveOrSix_IsReported"/>.)
    /// </summary>
    [Theory]
    [InlineData(3, "F0")]
    [InlineData(5, "C0")]
    [InlineData(8, "00FE")]
    [InlineData(5, "3F")]
    [InlineData(8, "FF01")]
    public void D6n_SegmentHeader_LongFormRetentionBits_ChangeNothing(int count, string retain)
    {
        var plain = D5Decode(D6nLongFormPage(count, new byte[(count + 8) / 8]), 8, 4);
        Assert.False(plain.Truncated);
        Assert.Equal(0x7F, plain.Image[0]);
        var (image, truncated, deviations) = D5Decode(D6nLongFormPage(count, Convert.FromHexString(retain)), 8, 4);
        Assert.False(truncated);
        Assert.Equal(plain.Deviations, deviations);
        Assert.Equal(plain.Image, image);
    }

    /// <summary>
    /// ITU-T T.88, 7.2.7, sentences 3 and 5–7: only an immediate generic region may leave its data length unknown (0xFFFFFFFF), whose end is then
    /// found in its data. What the program writes gives every segment its length: with and without TPGDON (rows 3 and 4 repeat row 2), each
    /// segment of the encoder's stream states a length, the lengths add up to the stream, and the stream decodes to the image without a
    /// deviation. (Read with an unknown length: <see cref="D6_GenericRegionOfUnknownLength_IntermediateAndLossless"/>.)
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void D6n_Encoder_EverySegmentStatesItsLength(bool tpgdon)
    {
        var bitmap = D5Bitmap.Noise(37, 11, 41);
        for (var x = 0; x < bitmap.Width; x++) bitmap[x, 3] = bitmap[x, 4] = bitmap[x, 2];
        var rows = bitmap.PdfBits();
        var data = Jbig2Encoder.Generic(rows, 37, 11, 5, tpgdon: tpgdon);
        var p = 0;
        var types = new List<int>();
        while (p < data.Length)
        {
            var (_, type, _, length) = Jbig2Decoder.SegmentHeader(data, ref p);
            Assert.NotEqual(0xFFFFFFFFL, length);
            types.Add(type);
            p += (int)length;
        }
        Assert.Equal(data.Length, p);
        Assert.Equal(new[] { 48, 38 }, types);
        var (image, truncated, deviations) = D5Decode(data, 37, 11);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(rows, image);
    }

    // ------------------------------------------------------------ 7.3: segment types, references and page associations

    /// <summary>
    /// Page information (ITU-T T.88, 7.4.8), segment 0 of page <paramref name="page"/>, of <paramref name="width"/> × <paramref name="height"/>
    /// with the page flags <paramref name="flags"/>, striped in stripes of at most <paramref name="height"/> rows (7.4.8.6).
    /// </summary>
    private static byte[] D6nStripedPage(int width, int height, byte flags = 0, int page = 1) =>
        D5Segment(0, 48, page, [.. D5U32(width), .. D5U32(height), 0, 0, 0, 0, 0, 0, 0, 0, flags, (byte)(0x80 | height >> 8), (byte)height]);

    /// <summary>
    /// An arithmetic generic region (ITU-T T.88, 7.4.6) of <paramref name="bitmap"/> at (<paramref name="x"/>, 0), template 0 with its nominal
    /// AT pixels.
    /// </summary>
    private static byte[] D6nGenericRegion(D5Bitmap bitmap, int x) =>
    [
        .. D5RegionInfo(bitmap.Width, bitmap.Height, x), 0x00, .. D5NominalAt.Select(v => (byte)(sbyte)v),
        .. new D5Arith().Generic(bitmap, 0, D5NominalAt).Finish(),
    ];

    /// <summary>
    /// Page 16 × 8 (may refine, has intermediate regions, striped): a table (segment 1), a profiles segment of no profiles, an intermediate generic
    /// region in the left half taken by an immediate refinement region, an immediate lossless generic region in the right half, an end of
    /// stripe at the last row and an end of file; with <paramref name="referring"/> the profiles segment, both generic regions, the end of
    /// stripe and the end of file each refer to the table.
    /// </summary>
    private static (byte[] Stream, byte[] Expected) D6nSegmentsThatReferToNone(bool referring)
    {
        var left = D5Bitmap.Noise(8, 8, 43);
        var right = D5Bitmap.Noise(8, 8, 47);
        byte[] table = referring ? [1] : [];
        byte[] refinement = [.. D5RegionInfo(8, 8), 0x01, .. new D5Arith().Refine(left, left, 0, 0, 1).Finish()];
        byte[] stream =
        [
            .. D6nStripedPage(16, 8, 0x22), .. D5Segment(1, 53, D6Table(0)), .. D5Segment(2, 52, [0, 0, 0, 0], table),
            .. D5Segment(3, 36, D6nGenericRegion(left, 0), table), .. D5Segment(4, 42, refinement, 3),
            .. D5Segment(5, 39, D6nGenericRegion(right, 8), table), .. D5Segment(6, 50, D5U32(7), table), .. D5Segment(7, 51, 0, [], table),
        ];
        return (stream, new D5Bitmap(16, 8).Draw(left, 0, 0).Draw(right, 8, 0).PdfBits());
    }

    /// <summary>
    /// ITU-T T.88, 7.3.1, sentences 9 and 17–19: generic regions (here the intermediate and the immediate lossless one), the end of stripe, the end
    /// of file and profiles refer to no other segment. With a reference to a table each, they read nothing from it: the page is drawn as
    /// without the references, undamaged, the references noted (S-A A319) — the end of file, which a PDF image does not hold, is noted either
    /// way. (Page information, the immediate generic region, pattern dictionaries, tables and the end of page:
    /// <see cref="D6_ReferencesOfSegmentsThatUseNone_ChangeNothing"/>.)
    /// </summary>
    [Fact]
    public void D6n_ReferencesOfGenericRegionsStripeAndFileEndsAndProfiles_ChangeNothing()
    {
        var (plain, expected) = D6nSegmentsThatReferToNone(false);
        var (image, truncated, deviations) = D5Decode(plain, 16, 8);
        Assert.False(truncated);
        Assert.Equal(["end"], deviations);
        Assert.Equal(expected, image);

        (image, truncated, deviations) = D5Decode(D6nSegmentsThatReferToNone(true).Stream, 16, 8);
        Assert.False(truncated);
        Assert.Equal(["end", "references"], deviations);
        Assert.Equal(expected, image);
    }

    /// <summary>
    /// ITU-T T.88, 7.3.1, sentence 8: a halftone region refers to exactly one segment, its pattern dictionary. One that refers to a table besides
    /// takes its patterns from the only pattern dictionary it refers to — the table has none and changes nothing —: drawn as with the
    /// dictionary alone, undamaged, the further reference only noted (S-A A319).
    /// </summary>
    [Fact]
    public void D6n_HalftoneReferringToATableBesides_DrawnAsWithItsDictionary()
    {
        var (plain, plainTruncated, _) = D5Decode([.. D5PageInfo(8, 4), .. D5Segment(1, 16, D6Patterns()), .. D5Segment(3, 22, D6Halftone(0, 2, 1), 1)], 8, 4);
        Assert.False(plainTruncated);
        Assert.Equal(0x03, plain[0]);   // the black cell, then the cell with its left half black (PDF: 0 = black)

        byte[] stream =
        [
            .. D5PageInfo(8, 4), .. D5Segment(1, 16, D6Patterns()), .. D5Segment(2, 53, D6Table(0)), .. D5Segment(3, 22, D6Halftone(0, 2, 1), 1, 2),
        ];
        var (image, truncated, deviations) = D5Decode(stream, 8, 4);
        Assert.False(truncated);
        Assert.Equal(["references"], deviations);
        Assert.Equal(plain, image);
    }

    /// <summary>
    /// ITU-T T.88, 7.3.1, sentence 8: a halftone region refers to exactly one segment, its pattern dictionary. One that refers to two pattern
    /// dictionaries of different patterns (4 × 4 and 4 × 2) has no patterns the data name: which dictionary it takes is open, so whatever is
    /// drawn may differ from what was meant: the first is taken, and the image is reported as damaged (S-A A318, as a reference that shifts the
    /// patterns of a region; ITU-T T.88, 7.2.5).
    /// </summary>
    [Fact]
    public void D6n_HalftoneReferringToTwoPatternDictionaries_IsReported()
    {
        byte[] stream =
        [
            .. D5PageInfo(8, 4), .. D5Segment(1, 16, D6Patterns()), .. D5Segment(2, 16, D6Patterns(height: 2)),
            .. D5Segment(3, 22, D6Halftone(0, 2, 1), 1, 2),
        ];
        var (image, truncated, deviations) = D5Decode(stream, 8, 4);
        Assert.True(truncated);
        Assert.Contains("patterns", deviations);
        Assert.Equal(0x03, image[0]);   // the patterns of the first dictionary: the black cell, then the cell with its left half black
    }

    /// <summary>
    /// Page 8 × 4 (may refine, has intermediate regions): an intermediate generic region of <paramref name="first"/> at the top left (segment 1),
    /// segment 2 — a table, or a second intermediate region of <paramref name="second"/> at the same place —, a refinement of type
    /// <paramref name="type"/> referring to both (segment 3) that refines <paramref name="first"/> into itself, and for an intermediate refinement
    /// the immediate one that takes it (segment 4).
    /// </summary>
    private static byte[] D6nRefinementOfTwo(int type, D5Bitmap first, D5Bitmap? second)
    {
        byte[] Refinement() => [.. D5RegionInfo(8, 4), 0x01, .. new D5Arith().Refine(first, first, 0, 0, 1).Finish()];
        var segment2 = second is null ? D5Segment(2, 53, D6Table(0)) : D5Segment(2, 36, D5GenericRegion(second));
        var segment4 = type == 40 ? D5Segment(4, 42, Refinement(), 3) : Array.Empty<byte>();
        return [.. D5PageInfo(8, 4, 0x22), .. D5Segment(1, 36, D5GenericRegion(first)), .. segment2, .. D5Segment(3, type, Refinement(), 1, 2), .. segment4];
    }

    /// <summary>
    /// ITU-T T.88, 7.3.1, sentences 11–14: an intermediate refinement region refers to exactly one other segment, an immediate one to none or one,
    /// and that segment is an intermediate region. A refinement that refers to a table besides its intermediate region refines the region — the
    /// table has no bitmap and changes nothing —: drawn as coded, undamaged, the further reference only noted (S-A A319). One that refers to two
    /// intermediate regions refines the first; the second never reaches the page, and the image is reported as damaged (S-A A318).
    /// </summary>
    [Theory]
    [InlineData(40)]
    [InlineData(42)]
    public void D6n_RefinementReferringToTwoSegments(int type)
    {
        var first = D5Bitmap.Noise(8, 4, 53);
        var (image, truncated, deviations) = D5Decode(D6nRefinementOfTwo(type, first, null), 8, 4);
        Assert.False(truncated);
        Assert.Equal(["references"], deviations);
        Assert.Equal(first.PdfBits(), image);

        (image, truncated, deviations) = D5Decode(D6nRefinementOfTwo(type, first, D5Bitmap.Noise(8, 4, 59)), 8, 4);
        Assert.True(truncated);
        Assert.Contains("unrefined", deviations);
        Assert.Equal(first.PdfBits(), image);
    }

    /// <summary>
    /// ITU-T T.88, 7.3.1, sentences 3 and 21: an intermediate region is referred to by one other segment that is not an extension — and by any
    /// number of extension segments. Two comment extensions (7.4.15) referring to an intermediate region, one before and one after the refinement
    /// that takes it, change nothing: drawn as coded, undamaged and without a deviation. (Two refinements of one intermediate region:
    /// <see cref="Jbig2DeviationTests.Refinement_OfAnIntermediateRegion_OnceAtItsPlaceWithItsOperator"/>.)
    /// </summary>
    [Fact]
    public void D6n_IntermediateRegionReferredToByExtensions_ChangesNothing()
    {
        var bitmap = D5Bitmap.Noise(8, 4, 61);
        byte[] refinement = [.. D5RegionInfo(8, 4), 0x01, .. new D5Arith().Refine(bitmap, bitmap, 0, 0, 1).Finish()];
        byte[] comment = [0x20, 0, 0, 0, (byte)'N', 0, (byte)'V', 0, 0, 0];   // a single-byte comment: the name N, the value V, the closing pair
        byte[] stream =
        [
            .. D5PageInfo(8, 4, 0x22), .. D5Segment(1, 36, D5GenericRegion(bitmap)), .. D5Segment(2, 62, comment, 1),
            .. D5Segment(3, 42, refinement, 1), .. D5Segment(4, 62, comment, 1),
        ];
        var (image, truncated, deviations) = D5Decode(stream, 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(bitmap.PdfBits(), image);
    }

    /// <summary>
    /// Page 16 × 8 (striped) with a generic region, an end of stripe at its last row and an end of page; the segment of type
    /// <paramref name="type"/> has the page association <paramref name="page"/>, all others page 1.
    /// </summary>
    private static (byte[] Stream, byte[] Expected) D6nPageAssociation(int type, int page)
    {
        var bitmap = D5Bitmap.Noise(16, 8, 67);
        int Page(int t) => t == type ? page : 1;
        byte[] stream =
        [
            .. D6nStripedPage(16, 8, 0, Page(48)), .. D5Segment(1, 38, Page(38), D5GenericRegion(bitmap)),
            .. D5Segment(2, 50, Page(50), D5U32(7)), .. D5Segment(3, 49, Page(49), []),
        ];
        return (stream, bitmap.PdfBits());
    }

    /// <summary>
    /// ITU-T T.88, 7.3.2, sentences 2 and 3 (with ISO 32000-2, 7.4.7: the segments of the image stream belong to page 1): a region segment, the
    /// page information, the end of stripe and the end of page are associated with a page. With page 1 the page is drawn undamaged (the end of
    /// page, which a PDF image does not hold, noted; S-A A319); each of them with the page association 0 is read as a segment of the page, and
    /// the image is reported as damaged (S-A A318).
    /// </summary>
    [Theory]
    [InlineData(48)]
    [InlineData(38)]
    [InlineData(50)]
    [InlineData(49)]
    public void D6n_PageSegmentsWithoutAPage_AreReadAndReported(int type)
    {
        var (stream, expected) = D6nPageAssociation(type, 1);
        var (image, truncated, deviations) = D5Decode(stream, 16, 8);
        Assert.False(truncated);
        Assert.Equal(["end"], deviations);
        Assert.Equal(expected, image);

        (stream, _) = D6nPageAssociation(type, 0);
        (image, truncated, deviations) = D5Decode(stream, 16, 8);
        Assert.True(truncated);
        Assert.Equal(new[] { "end", "page" }, deviations);
        Assert.Equal(expected, image);
    }

    // ------------------------------------------------------------ 7.4.1.5: the region segment flags

    /// <summary>
    /// A region of the kind <paramref name="kind"/> on its page, <paramref name="added"/> added to its region segment flags (ITU-T T.88, 7.4.1.5),
    /// and the size of the page: a generic region, a text region on a dictionary, a halftone region on a pattern dictionary, or an immediate
    /// refinement of the page (REPLACE) over a generic region.
    /// </summary>
    private static (byte[] Stream, int Width, int Height) D6nRegionWithFlags(string kind, int added)
    {
        byte[] With(byte[] data)
        {
            data[16] |= (byte)added;
            return data;
        }
        var bitmap = D5Bitmap.Noise(16, 8, 71);
        return kind switch
        {
            "generic" => ([.. D5PageInfo(16, 8), .. D5Segment(1, 38, With(D5GenericRegion(bitmap)))], 16, 8),
            "text" => ([.. D5PageInfo(8, 4), .. D5Segment(1, 0, D5Dictionary(D6Square)), .. D5Segment(2, 6, With(D5TextLine(8, 4, [D6Square], [(0, 1)])), 1)], 8, 4),
            "halftone" => ([.. D5PageInfo(8, 4), .. D5Segment(1, 16, D6Patterns()), .. D5Segment(2, 22, With(D6Halftone(0, 2, 1)), 1)], 8, 4),
            _ => ([.. D5PageInfo(16, 8, 0x02), .. D5Segment(1, 38, D5GenericRegion(bitmap)),
                .. D5Segment(2, 42, With([.. D5RegionInfo(16, 8, flags: 4), 0x01, .. new D5Arith().Refine(D5Bitmap.Noise(16, 8, 73), bitmap, 0, 0, 1).Finish()]))], 16, 8),
        };
    }

    /// <summary>
    /// ITU-T T.88, 7.4.1.5, sentence 19: the bits 4–7 of the region segment flags are reserved and 0. Set — each alone — in a generic region, a
    /// text region, a halftone region and a refinement region, they change nothing: passed over (S-A A319), the page as without them, undamaged.
    /// (A generic region with bit 4: <see cref="Jbig2DeviationTests.WhatChangesNothing_IsPassedOverInSilence"/>.)
    /// </summary>
    [Theory]
    [InlineData("generic", 0x10)]
    [InlineData("generic", 0x20)]
    [InlineData("generic", 0x40)]
    [InlineData("generic", 0x80)]
    [InlineData("text", 0x10)]
    [InlineData("text", 0x20)]
    [InlineData("text", 0x40)]
    [InlineData("text", 0x80)]
    [InlineData("halftone", 0x10)]
    [InlineData("halftone", 0x20)]
    [InlineData("halftone", 0x40)]
    [InlineData("halftone", 0x80)]
    [InlineData("refinement", 0x10)]
    [InlineData("refinement", 0x20)]
    [InlineData("refinement", 0x40)]
    [InlineData("refinement", 0x80)]
    public void D6n_RegionFlags_ReservedBits_ChangeNothing(string kind, int bit)
    {
        var (plainStream, width, height) = D6nRegionWithFlags(kind, 0);
        var plain = D5Decode(plainStream, width, height);
        Assert.False(plain.Truncated);
        Assert.Empty(plain.Deviations);
        var (image, truncated, deviations) = D5Decode(D6nRegionWithFlags(kind, bit).Stream, width, height);
        Assert.False(truncated);
        Assert.Equal(plain.Image, image);
        Assert.All(deviations, d => Assert.Equal("reserved", d));
    }

    // ------------------------------------------------------------ 7.4.2: the symbol dictionary segment

    /// <summary>
    /// Page 8 × 4: an arithmetic dictionary of the input symbol (segment 1), a table segment of the single value 1 (segment 2), a Huffman
    /// dictionary with refinement (SDHUFF 1, SDREFAGG 1, SDRTEMPLATE 1) of one symbol refining the input symbol (segment 3) — its REFAGGNINST
    /// coded with that table when <paramref name="ownTable"/> (SDHUFFAGGINST 1, the dictionary refers to it), otherwise with Table B.1 —, and a
    /// text region drawing the new symbol (segment 4).
    /// </summary>
    private static (byte[] Stream, byte[] Expected) D6nAggregateCount(bool ownTable)
    {
        var input = D5Bitmap.Of("##.", "#.#", ".##");
        var refined = D5Bitmap.Of("##.#", "#.##", ".###");
        var data = new D5Arith().Refine(refined, input, 0, 0, 1).Finish();
        // ITU-T T.88, B.5: HCDH 3 (B.4), DW 4 (B.2), REFAGGNINST 1 (the table segment: 0; B.1: 0 and four bits), the ID in one bit, RDX 0 and
        // RDY 0 (B.15), BMSIZE (B.1), then byte aligned; behind the data OOB (B.2) and the export runs 1 and 1 (B.1)
        var head = new D5Bits().Code(D4B4(3)).Code(D4B2(4)).Code(ownTable ? "0" : D4B1(1)).Code("0").Code("0").Code("0").Code(D4B1(data.Length)).ToArray();
        var tail = new D5Bits().Code(D4B2Oob).Code(D4B1(1)).Code(D4B1(1)).ToArray();
        byte[] dictionary = [0x10, (byte)(ownTable ? 0x83 : 0x03), .. D5U32(1), .. D5U32(1), .. head, .. data, .. tail];
        byte[] referred = ownTable ? [1, 2] : [1];
        byte[] stream =
        [
            .. D5PageInfo(8, 4), .. D5Segment(1, 0, D5Dictionary(input)), .. D5Segment(2, 53, D6Table(1)),
            .. D5Segment(3, 0, dictionary, referred), .. D5Segment(4, 6, D5TextLine(8, 4, [refined], [(0, 2)]), 3),
        ];
        return (stream, D5Expected(8, 4, [refined], (0, 2)));
    }

    /// <summary>
    /// ITU-T T.88, 7.4.2.1.1, sentences 31–34 (sentence 34 in the other case: SDHUFF 1 and SDREFAGG 1) with 7.4.2.1.6, sentences 2–9: with Huffman
    /// coding and refinement, SDHUFFAGGINST 1 takes REFAGGNINST from the table segment the dictionary refers to, 0 from Table B.1. Both give the
    /// refined symbol as coded, undamaged; read with the other table, the count would be another.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void D6n_SymbolDictionary_AggregateCountFromItsTable(bool ownTable)
    {
        var (stream, expected) = D6nAggregateCount(ownTable);
        var (image, truncated, deviations) = D5Decode(stream, 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(expected, image);
    }

    /// <summary>
    /// A Huffman symbol dictionary with refinement (ITU-T T.88, 7.4.2: SDHUFF 1, SDREFAGG 1, <paramref name="flags"/> added; the refinement AT
    /// pixels <paramref name="at"/> with SDRTEMPLATE 0) of <paramref name="inputs"/> input symbols: with <paramref name="data"/> one new symbol of
    /// <paramref name="width"/> × <paramref name="height"/> refining input symbol 0 at offset 0 (6.5.8.2.2), its refinement in those bytes, which
    /// it exports; without, no new symbol, and it exports its input symbols (6.5.10).
    /// </summary>
    private static byte[] D6nHuffmanRefinements(int flags, int[]? at, int inputs, int width, int height, byte[]? data)
    {
        // ITU-T T.88, B.5: HCDH (B.4), DW (B.2), REFAGGNINST 1 (B.1), the ID in SBSYMCODELEN bits (at least 1, 6.5.8.2.3), RDX 0 and RDY 0
        // (B.15), BMSIZE (B.1), byte aligned; behind the data OOB (B.2) and the export runs (B.1)
        var head = data is null ? [] : new D5Bits().Code(D4B4(height)).Code(D4B2(width)).Code(D4B1(1)).Value(0, Math.Max(1, D5CodeLength(inputs + 1)))
            .Code("0").Code("0").Code(D4B1(data.Length)).ToArray();
        var tail = data is null
            ? new D5Bits().Code(D4B1(0)).Code(D4B1(inputs)).ToArray()
            : new D5Bits().Code(D4B2Oob).Code(D4B1(inputs)).Code(D4B1(1)).ToArray();
        var all = 0x0003 | flags;
        return
        [
            (byte)(all >> 8), (byte)all, .. (at ?? []).Select(v => (byte)(sbyte)v), .. D5U32(data is null ? inputs : 1), .. D5U32(data is null ? 0 : 1),
            .. head, .. data ?? [], .. tail,
        ];
    }

    /// <summary>
    /// Page 16 × 8: an arithmetic dictionary of the input symbol (segment 1), dictionary A referring to it (segment 2), Huffman dictionary B
    /// with refinement referring to A, "bitmap coding context used" (segment 3), and a text region drawing B's symbol (segment 4). The
    /// <paramref name="variant"/>: "match" — A, a Huffman dictionary with refinement and SDRTEMPLATE 1, refines the input symbol and retains its
    /// contexts, B (SDRTEMPLATE 1) refines A's symbol with them; "not retained" — the same without A's "retained" bit, B coded with fresh
    /// statistics; "template" — A as in "match" without a symbol of its own (it exports the input symbol), B with SDRTEMPLATE 0; "at" — A and B
    /// with SDRTEMPLATE 0, B with other refinement AT pixels; "coding" — A arithmetic with refinement. In the last three A has decoded nothing, so
    /// what it retains are the statistics at the start: B decodes the same whichever it takes.
    /// </summary>
    private static (byte[] Stream, byte[] Expected) D6nRetainedRefinementContexts(string variant)
    {
        var input = D5Bitmap.Noise(9, 6, 79);
        var symbolA = D5Bitmap.Noise(9, 6, 83);
        var symbolB = D5Bitmap.Noise(9, 6, 89);
        int[] nominal = [-1, -1, -1, -1], moved = [-2, -1, 1, 1];
        var coderA = new D5Arith();
        byte[] dictionaryA;
        D5Bitmap referenceOfB;
        var coderB = new D5Arith();
        if (variant is "match" or "not retained")
        {
            dictionaryA = D6nHuffmanRefinements(0x1000 | (variant == "match" ? 0x0200 : 0), null, 1, 9, 6, coderA.Refine(symbolA, input, 0, 0, 1).Finish());
            if (variant == "match") coderB.Keep("GR", coderA.Contexts("GR", 1 << 13));
            referenceOfB = symbolA;
        }
        else
        {
            dictionaryA = variant switch
            {
                "template" => D6nHuffmanRefinements(0x1200, null, 1, 0, 0, null),
                "at" => D6nHuffmanRefinements(0x0200, nominal, 1, 0, 0, null),
                _ => [0x12, 0x02, .. D5NominalAt.Select(v => (byte)(sbyte)v), .. D5U32(1), .. D5U32(0), .. coderA.Int("IAEX", 0).Int("IAEX", 1).Finish()],
            };
            referenceOfB = input;
        }
        var templateB = variant is "template" or "at" ? 0 : 1;
        int[]? atB = templateB == 0 ? (variant == "at" ? moved : nominal) : null;
        var dataB = coderB.Refine(symbolB, referenceOfB, 0, 0, templateB, atB).Finish();
        var dictionaryB = D6nHuffmanRefinements(templateB << 12 | 0x0100, atB, 1, 9, 6, dataB);
        byte[] stream =
        [
            .. D5PageInfo(16, 8), .. D5Segment(1, 0, D5Dictionary(input)), .. D5Segment(2, 0, dictionaryA, 1), .. D5Segment(3, 0, dictionaryB, 2),
            .. D5Segment(4, 6, D5TextLine(16, 8, [symbolB], [(0, 0)]), 3),
        ];
        return (stream, D5Expected(16, 8, [symbolB], (0, 0)));
    }

    /// <summary>
    /// ITU-T T.88, 7.4.2.1.1, sentences 35–38 (sentences 36 and 38 in the other case: SDHUFF 1 and SDREFAGG 1) and 7.4.2.2, sentences 5–7 and 11:
    /// a Huffman dictionary with refinement that uses the bitmap coding contexts of the last dictionary it refers to decodes its refinements
    /// with the statistics that one retained, if that one retained them and has the same SDHUFF, SDREFAGG, SDTEMPLATE, SDRTEMPLATE and AT pixels:
    /// drawn as coded, without a deviation. Where it retained none, or has another SDRTEMPLATE, other refinement AT pixels or arithmetic
    /// coding, the dictionary cannot be read as meant: reported (S-A A318), the image as decoded. (Arithmetic dictionaries without refinement:
    /// <see cref="D6_SymbolDictionary_ContextsUsed_FromAMatchingDictionary_AsCoded"/>,
    /// <see cref="D6_SymbolDictionary_ContextsUsed_FromANonMatchingDictionary_IsReported"/>.)
    /// </summary>
    [Theory]
    [InlineData("match")]
    [InlineData("not retained")]
    [InlineData("template")]
    [InlineData("at")]
    [InlineData("coding")]
    public void D6n_HuffmanRefinementDictionary_RetainedContexts(string variant)
    {
        var (stream, expected) = D6nRetainedRefinementContexts(variant);
        var (image, truncated, deviations) = D5Decode(stream, 16, 8);
        Assert.Equal(expected, image);
        if (variant == "match")
        {
            Assert.False(truncated);
            Assert.Empty(deviations);
        }
        else
        {
            Assert.True(truncated);
            Assert.Contains("contexts", deviations);
        }
    }

    /// <summary>
    /// ITU-T T.88, 7.4.2.1.6, sentence 11: a table segment taken for SDHUFFDH or SDHUFFBMSIZE cannot code OOB. One that can, but whose OOB the data
    /// never use, gives every value the code it has in the table as written — the code the encoder used —, so it changes nothing in the image:
    /// the symbol drawn as coded, undamaged, the table noted as a deviation that changes nothing. (OOB coded for the height difference: refused,
    /// <see cref="D6_SymbolDictionary_TablesOfTheSegmentsReferredTo"/>.)
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void D6n_SymbolDictionary_TableThatCanCodeOob_Unused_ChangesNothing(bool heightTable, bool sizeTable)
    {
        var stream = D6PageOfTables(D6DictionaryOfTables(), D6Table(1, oob: heightTable), D6Table(1, oob: true), D6Table(0, oob: sizeTable));
        var (image, truncated, deviations) = D5Decode(stream, 8, 4);
        Assert.False(truncated);
        Assert.Contains("oob-unused", deviations);   // noted, not reported (S-A A319; docs/FEHLERGEDAECHTNIS.md, No. 1500)
        Assert.Equal(0x7F, image[0]);
    }
}
