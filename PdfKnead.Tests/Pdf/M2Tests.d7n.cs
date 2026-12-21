namespace PdfKnead.Tests.Pdf;

/// <summary>
/// ITU-T T.88 (08/2018), the text region segment (7.4.3.1.1, 7.4.3.1.2) and the pattern dictionary segment (7.4.4.1.1): the cases the tests of
/// part d7 leave open — Huffman text regions with strips of eight, with every standard table a selection names, with table B.15 for the
/// refinement fields and with a table segment for RSIZE, and pattern dictionaries coded with MMR that name a template —, built with the
/// helpers of parts d4 to d7.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ 7.4.3.1.1: SBSTRIPS with Huffman coding

    /// <summary>
    /// ITU-T T.88, 7.4.3.1.1, sentences 6–11 (with 6.4.9): LOGSBSTRIPS 3 makes strips of eight rows, and with Huffman coding CURT is read in three
    /// bits. Two strips with T offsets 0 to 7 in each are drawn as coded, undamaged. (Arithmetic coding:
    /// <see cref="D7_TextRegion_StripsOfEightPixels_AsCoded"/>.)
    /// </summary>
    [Fact]
    public void D7n_HuffmanTextRegion_StripsOfEightPixels_CurtInThreeBits()
    {
        var text = new D4Text(24, 20,
            new D4Strip(0, new D4Instance(0, 0, 0), new D4Instance(3, 7, 1), new D4Instance(8, 3, 0), new D4Instance(12, 5, 1)),
            new D4Strip(8, new D4Instance(1, 14, 1), new D4Instance(6, 8, 0), new D4Instance(10, 11, 0), new D4Instance(17, 15, 1)))
        { LogStrips = 3 };
        D4AssertText(text, D4Symbols, D4CustomCodes, D4CustomSelections, D4CustomTables);
    }

    // ------------------------------------------------------------ 7.4.3.1.2: the standard tables of the selections

    /// <summary>
    /// A code of a line of a standard table (ITU-T T.88, B.5): the prefix, then <paramref name="value"/> − <paramref name="low"/> in
    /// <paramref name="rangeBits"/> bits.
    /// </summary>
    private static string D7nLine(string prefix, long low, int rangeBits, long value) => prefix + (rangeBits == 0 ? "" : D4Binary(value - low, rangeBits));

    private static ArgumentOutOfRangeException D7nOutside(long value) => new(nameof(value), value, "not a line the test uses");

    /// <summary>Table B.6 (ITU-T T.88, B.5), the lines −32 … −1 and 0 … 127.</summary>
    private static string D7nB6(long v) => v switch
    {
        >= -32 and <= -1 => D7nLine("1011", -32, 5, v),
        >= 0 and <= 127 => D7nLine("00", 0, 7, v),
        _ => throw D7nOutside(v),
    };

    /// <summary>Table B.7 (ITU-T T.88, B.5), the lines −32 … −1, 0 … 31 and 32 … 63.</summary>
    private static string D7nB7(long v) => v switch
    {
        >= -32 and <= -1 => D7nLine("1010", -32, 5, v),
        >= 0 and <= 31 => D7nLine("1011", 0, 5, v),
        >= 32 and <= 63 => D7nLine("11100", 32, 5, v),
        _ => throw D7nOutside(v),
    };

    /// <summary>Table B.8 (ITU-T T.88, B.5), the lines −1 … 19; OOB is 01.</summary>
    private static string D7nB8(long v) => v switch
    {
        -1 => "1010",
        0 or 1 => D7nLine("00", 0, 1, v),
        2 => "11010",
        3 => "111010",
        >= 4 and <= 19 => D7nLine("100", 4, 4, v),
        _ => throw D7nOutside(v),
    };

    /// <summary>Table B.9 (ITU-T T.88, B.5), the lines −1 … 6; OOB is 00.</summary>
    private static string D7nB9(long v) => v switch
    {
        -1 or 0 => D7nLine("010", -1, 1, v),
        1 or 2 => D7nLine("011", 1, 1, v),
        3 or 4 => D7nLine("11010", 3, 1, v),
        5 or 6 => D7nLine("111010", 5, 1, v),
        _ => throw D7nOutside(v),
    };

    /// <summary>Table B.10 (ITU-T T.88, B.5), the lines −2 … 5; OOB is 10.</summary>
    private static string D7nB10(long v) => v switch
    {
        >= -2 and <= 1 => D7nLine("00", -2, 2, v),
        2 => "11001",
        3 => "110110",
        4 => "1111100",
        5 => "11111101",
        _ => throw D7nOutside(v),
    };

    /// <summary>Table B.11 (ITU-T T.88, B.5), the lines 1 … 6.</summary>
    private static string D7nB11(long v) => v switch
    {
        1 => "0",
        2 or 3 => D7nLine("10", 2, 1, v),
        4 => "1100",
        5 or 6 => D7nLine("1101", 5, 1, v),
        _ => throw D7nOutside(v),
    };

    /// <summary>Table B.12 (ITU-T T.88, B.5), the lines 1 … 5.</summary>
    private static string D7nB12(long v) => v switch
    {
        1 => "0",
        2 => "10",
        3 or 4 => D7nLine("110", 3, 1, v),
        5 => "11100",
        _ => throw D7nOutside(v),
    };

    /// <summary>Table B.13 (ITU-T T.88, B.5), the lines 1 … 6.</summary>
    private static string D7nB13(long v) => v switch
    {
        1 => "0",
        2 => "100",
        3 => "1100",
        4 => "11100",
        5 or 6 => D7nLine("1101", 5, 1, v),
        _ => throw D7nOutside(v),
    };

    /// <summary>
    /// ITU-T T.88, 7.4.3.1.2, sentences 7–24: SBHUFFFS 0 and 1 select tables B.6 and B.7, SBHUFFDS 0, 1 and 2 tables B.8, B.9 and B.10, SBHUFFDT
    /// 0, 1 and 2 tables B.11, B.12 and B.13. A region of four strips — first S coordinates 2, −2, 40 and −30 apart, S gaps from −1 to 5, the
    /// strip T moving by 2 to 5 after the first value 1 — coded with the tables of each selection, is drawn as coded, undamaged; read with
    /// another table, the values would be others. (Selection 2 for SBHUFFFS:
    /// <see cref="Jbig2DeviationTests.TextRegion_TableSelectionTwo_IsRefused"/>;
    /// selection 3: <see cref="D7_HuffmanTextRegion_TablesOfTheSegmentsReferredTo"/>.)
    /// </summary>
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 1, 1)]
    [InlineData(0, 2, 2)]
    [InlineData(1, 2, 0)]
    public void D7n_HuffmanTextRegion_StandardTableOfEachSelection(int fs, int ds, int dt)
    {
        var text = new D4Text(48, 20,
            new D4Strip(1, new D4Instance(2, 1, 0), new D4Instance(5, 1, 1), new D4Instance(12, 1, 0), new D4Instance(13, 1, 0)),
            new D4Strip(4, new D4Instance(0, 4, 1), new D4Instance(3, 4, 0), new D4Instance(3, 4, 0)),
            new D4Strip(8, new D4Instance(40, 8, 0), new D4Instance(44, 8, 1)),
            new D4Strip(13, new D4Instance(10, 13, 1), new D4Instance(16, 13, 0), new D4Instance(21, 13, 0)))
        { InitialStripT = 1 };
        Func<long, string>[] fsTables = [D7nB6, D7nB7], dsTables = [D7nB8, D7nB9, D7nB10], dtTables = [D7nB11, D7nB12, D7nB13];
        string[] dsOob = ["01", "00", "10"];
        var codes = new D4Codes(fsTables[fs], dsTables[ds], dsOob[ds], dtTables[dt]);
        D4AssertText(text, D4Symbols, codes, fs | ds << 2 | dt << 4);
    }

    // ------------------------------------------------------------ 7.4.3.1.2: the refinement tables

    /// <summary>Table B.15 (ITU-T T.88, B.5), the lines −4 … 4.</summary>
    private static string D7nB15(long v) => v switch
    {
        0 => "0",
        -1 => "100",
        1 => "101",
        -2 => "1100",
        2 => "1101",
        -4 or -3 => D7nLine("11100", -4, 1, v),
        3 or 4 => D7nLine("11101", 3, 1, v),
        _ => throw D7nOutside(v),
    };

    /// <summary>
    /// ITU-T T.88, 7.4.3.1.2, sentences 25–30, 32–37, 39–44 and 46–51: SBHUFFRDW, SBHUFFRDH, SBHUFFRDX and SBHUFFRDY 1 select table B.15. One
    /// instance refined with the value in one field (RDW, RDH, RDX or RDY) — coded with B.15, the other fields with B.14, where the value has
    /// another code — is drawn as coded, undamaged. (Selection 0 and 3: <see cref="D4Text_HuffmanRefinementField_FromItsOwnTable"/>; selection 2:
    /// <see cref="D7_HuffmanTextRegion_RefinementTableSelectionTwo_IsRefused"/>.)
    /// </summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    [InlineData(2, 3)]
    [InlineData(3, -1)]
    public void D7n_HuffmanTextRegion_RefinementFieldFromTableB15(int field, int value)
    {
        int rdw = field == 0 ? value : 0, rdh = field == 1 ? value : 0, rdx = field == 2 ? value : 0, rdy = field == 3 ? value : 0;
        var refined = D4Shifted(D4Flag, 3 + rdw, 4 + rdh, (int)Math.Floor(rdw / 2.0) + rdx, (int)Math.Floor(rdh / 2.0) + rdy);
        var text = new D4Text(10, 8, new D4Strip(0, new D4Instance(2, 0, 1, new D4Refined(rdw, rdh, rdx, rdy, refined)))) { Refine = true, InitialStripT = 1 };
        Func<long, string> b15 = D7nB15, b14 = D4B14;
        var codes = D4StandardCodes with
        {
            Rdw = field == 0 ? b15 : b14, Rdh = field == 1 ? b15 : b14, Rdx = field == 2 ? b15 : b14, Rdy = field == 3 ? b15 : b14,
        };
        D4AssertText(text, D4Symbols, codes, 1 << (6 + 2 * field));
    }

    /// <summary>
    /// ITU-T T.88, 7.4.3.1.2, sentences 53–55 (with 7.4.3.1.6): SBHUFFRSIZE 0 selects table B.1, 1 the table of a segment the region refers to.
    /// One refined instance whose refinement size is coded with a table segment of the values 0 to 63 in a prefix bit and six bits — read with
    /// B.1, the size would be another — is drawn as coded, undamaged; with B.1 likewise.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void D7n_HuffmanTextRegion_RefinementSizeFromItsTable(bool ownTable)
    {
        var refined = D4Shifted(D4Flag, 4, 4, 0, 0);
        var text = new D4Text(10, 8, new D4Strip(0, new D4Instance(2, 0, 1, new D4Refined(1, 0, 0, 0, refined)))) { Refine = true, InitialStripT = 1 };
        if (ownTable) D4AssertText(text, D4Symbols, D4StandardCodes with { RSize = v => D4TableCode(0, 6, v) }, 0x4000, D4Table(0, 6));
        else D4AssertText(text, D4Symbols, D4StandardCodes);
    }

    // ------------------------------------------------------------ 7.4.4.1.1: the pattern dictionary flags

    /// <summary>
    /// ITU-T T.88, 7.4.4.1.1, sentences 8 and 9: with HDMMR 1 the field HDTEMPLATE is 0 — the template belongs to arithmetic coding. Set to 1, 2
    /// or 3, it changes nothing: passed over (S-A A319), the halftone region on the patterns drawn as without it, undamaged. (Bits 3–7:
    /// <see cref="D7_PatternDictionary_ReservedBits_ChangeNothing"/>.)
    /// </summary>
    [Theory]
    [InlineData(0x02)]
    [InlineData(0x04)]
    [InlineData(0x06)]
    public void D7n_PatternDictionary_TemplateWithMmr_ChangesNothing(int template)
    {
        var (plain, plainTruncated, _) = D5Decode(D7HalftonePage(D6Patterns(), 0, 2, 1), 8, 4);
        Assert.False(plainTruncated);
        Assert.Equal(0x03, plain[0]);
        var (image, truncated, _) = D5Decode(D7HalftonePage(D6Patterns(0x01 | template), 0, 2, 1), 8, 4);
        Assert.False(truncated);
        Assert.Equal(plain, image);
    }
}
