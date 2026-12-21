using System.Text;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, follow-up list cv3: ITU-T T.4, 4.1.4 and 4.2.4 (RTC, with Figures 2 and 9) and 4.2.1.3.3 (the extensions of
/// one-dimensional coding, Table 4 and its Note 4, the uncompressed mode of Table 5) — written from the sentences of the standard, with rows
/// coded by hand from the code tables of ITU-T T.4 and the helpers of list c1. Helpers have the prefix Cv3.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>A row of 8 pixels that is all black: white 0 (00110101), black 8 (000101); ITU-T T.4, Table 2.</summary>
    private const string Cv3Black1D = "00110101" + "000101";

    /// <summary>Reads the bits through the filter, /Columns 8 unless given, without an image size.</summary>
    private static StreamFilters.DecodeResult Cv3Read(string bits, params (string Key, PdfObject Value)[] parms) =>
        StreamFilters.Decode(C1Pack(bits), C1Filter(parms));

    /// <summary>The RTC: six EOLs, with /K greater than 0 each followed by the tag bit 1 (ITU-T T.4, 4.1.4 and 4.2.4).</summary>
    private static string Cv3Rtc(int k) => string.Concat(Enumerable.Repeat(k > 0 ? C1Eol + "1" : C1Eol, 6));

    // ------------------------------------------------------------ T.4, 4.1.4 (RTC)

    /// <summary>
    /// ITU-T T.4, 4.1.4, sentences 1 and 4, with Figure 2 (side Lesen, Fall): six EOLs in a row are the RTC that ends the page; what follows it
    /// is no longer picture data. One-dimensional data (/K 0) without /Rows and without the size of the image: an EOL before each of two rows,
    /// the RTC, then a third complete row with its EOL — two rows read, the third not, undamaged.
    /// </summary>
    [Fact]
    public void Cv3_Group3OneDimensional_RowAfterTheRtc_NotRead_Undamaged()
    {
        var result = Cv3Read(C1Eol + C1Row1D + C1Eol + C1Row1D + Cv3Rtc(0) + C1Eol + Cv3Black1D, ("K", PdfInteger.Of(0)));
        Assert.Equal([C1Row, C1Row], result.Data);
        Assert.False(result.Truncated);
    }

    // ------------------------------------------------------------ T.4, 4.2.4 (RTC with fill, Figure 9)

    /// <summary>
    /// ITU-T T.4, 4.2.4, sentences 1 and 2, with Figure 9 (and Figure 2 of 4.1.4) (side Lesen, Fall): the RTC is six EOL + 1; the last row,
    /// coded two- or one-dimensionally, may end with fill bits right before the first EOL + 1 of the RTC, without a further EOL + 0. Mixed
    /// data (/K 2, an EOL before each row) whose last row is two-dimensional and whose last row is one-dimensional, and one-dimensional data
    /// (/K 0), each with 9 and with 29 fill zeros right before the RTC: the same rows as without the fill zeros, undamaged.
    /// </summary>
    [Theory]
    [InlineData(9)]
    [InlineData(29)]
    public void Cv3_FillBitsRightBeforeTheRtc_SameRowsUndamaged(int fill)
    {
        var zeros = new string('0', fill);
        var cases = new (int K, string Rows, byte[] Expected)[]
        {
            (2, C1Eol + "1" + C1Row1D + C1Eol + "0" + C1Row2DSame, [C1Row, C1Row]),
            (2, C1Eol + "1" + C1Row1D + C1Eol + "0" + C1Row2DSame + C1Eol + "1" + Cv3Black1D, [C1Row, C1Row, 0x00]),
            (0, C1Eol + C1Row1D + C1Eol + Cv3Black1D, [C1Row, 0x00]),
        };
        foreach (var (k, rows, expected) in cases)
        {
            var plain = Cv3Read(rows + Cv3Rtc(k), ("K", PdfInteger.Of(k)));
            Assert.Equal(expected, plain.Data);
            Assert.False(plain.Truncated);
            var filled = Cv3Read(rows + zeros + Cv3Rtc(k), ("K", PdfInteger.Of(k)));
            Assert.Equal(expected, filled.Data);
            Assert.False(filled.Truncated, $"K {k}, {fill} Füllnullen");
        }
    }

    // ------------------------------------------------------------ T.4, 4.2.1.3.3 (uncompressed mode after a code ending in 000)

    /// <summary>
    /// ITU-T T.4, 4.2.1.3.3, Note 4 to Table 4, sentence 69 (side Lesen, Gegenfall): the coder does not switch into the uncompressed mode on a
    /// one-dimensional line right after a code word ending in 000; data that do so anyway are read as coded, the sequence taken at its place
    /// as the entrance. A row of 16 pixels: white 3 (1000), the entrance 000000001111 (Table 5), then 1 (black), 01 (white, black), the exit
    /// 0000001 with tag 0 (white next), white 10 — then a second row white 2, black 3, white 11; one-dimensional (/K 0) without and with
    /// EOL, mixed (/K 2, tag 1) without and with EOL: both rows as coded, undamaged.
    /// </summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void Cv3_UncompressedModeRightAfterACodeEndingIn000_ReadAsCoded_Undamaged(int k, bool eol)
    {
        // ITU-T T.4, Table 2: white 3 1000, white 10 00111, white 2 0111, black 3 10, white 11 01000
        const string first = "1000" + "000000001111" + "1" + "01" + "0000001" + "0" + "00111";
        const string second = "0111" + "10" + "01000";
        var tag = k > 0 ? "1" : "";
        var bits = new StringBuilder();
        foreach (var row in new[] { first, second }) bits.Append(eol ? C1Eol : "").Append(tag).Append(row);
        if (eol) bits.Append(Cv3Rtc(k));
        (string Key, PdfObject Value)[] parms = eol
            ? [("K", PdfInteger.Of(k)), ("Columns", PdfInteger.Of(16))]
            : [("K", PdfInteger.Of(k)), ("Columns", PdfInteger.Of(16)), ("Rows", PdfInteger.Of(2))];
        var result = Cv3Read(bits.ToString(), parms);
        // pixels 0–2 white, 3 black, 4 white, 5 black, 6–15 white; then 0–1 white, 2–4 black, 5–15 white (black = 0)
        Assert.Equal([0b1110_1011, 0xFF, 0b1100_0111, 0xFF], result.Data);
        Assert.False(result.Truncated);
    }

    // ------------------------------------------------------------ T.4, 4.2.1.3.3 (extension of one-dimensional coding other than 111)

    /// <summary>
    /// ITU-T T.4, 4.2.1.3.3, Table 4, sentences 58–64 (side Lesen, Gegenfall): the extension of one-dimensional coding is 000000001xxx, and
    /// only xxx = 111 is assigned (the uncompressed mode); with another value the row has no reading — it is damaged, replaced as every
    /// damaged row (by the row before it if that was not damaged), the reading goes on at the next EOL, and the image is reported damaged
    /// (S-A A72; the reading of the uncompressed mode as decided in docs/ENTSCHEIDUNGEN.md and docs/FEHLERGEDAECHTNIS.md, No. 1020).
    /// Three rows with an EOL before each, the second white 2,
    /// then the extension with 000 or 110 at the place of the black run, the third all black — one-dimensional (/K 0) and mixed (/K 2, all
    /// tags 1): rows 1, 1 (the replacement), all black; damaged.
    /// </summary>
    [Theory]
    [InlineData(0, "000")]
    [InlineData(0, "110")]
    [InlineData(2, "000")]
    [InlineData(2, "110")]
    public void Cv3_OneDimensionalExtensionOtherThan111_RowDamaged_ReplacedAndReadOnAtTheNextEol(int k, string xxx)
    {
        var tag = k > 0 ? "1" : "";
        var damaged = "0111" + "000000001" + xxx + "1" + "01";
        var bits = C1Eol + tag + C1Row1D + C1Eol + tag + damaged + C1Eol + tag + Cv3Black1D + Cv3Rtc(k);
        var result = Cv3Read(bits, ("K", PdfInteger.Of(k)));
        Assert.Equal([C1Row, C1Row, 0x00], result.Data);
        Assert.True(result.Truncated);
    }
}
