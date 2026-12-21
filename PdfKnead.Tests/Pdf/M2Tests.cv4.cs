using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, follow-up list cv4: ITU-T T.4, A.3.6.2 (pad bits up to the boundary of a frame) for data after ITU-T T.6 (Group 4,
/// usable in Group 3 with error correction, ITU-T T.4, 4.3), and ITU-T T.6, 2.2.4 (make-up codes of 2 560) at the widest row read — written
/// from the sentences of the standards, with rows coded by hand from the code tables of ITU-T T.4 and the helpers of lists c1 and c4.
/// Helpers have the prefix Cv4.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>EOFB: two EOLs (ITU-T T.6, 2.4.1.1).</summary>
    private const string Cv4Eofb = C1Eol + C1Eol;

    // ------------------------------------------------------------ T.4, A.3.6.2 (Group 4 data)

    /// <summary>
    /// ITU-T T.4, A.3.6.2, sentences 2 and 3 (side Lesen, Fall): at the end of the facsimile data field pad bits (zeros) may follow up to the
    /// boundary of an octet and of a frame of 256 or 64 octets. Two rows after ITU-T T.6 (/K −1, over the white reference row) ended by EOFB,
    /// padded with zeros to 64 and to 256 octets, read without /Rows and without the size of the image: the same two rows, undamaged;
    /// nothing behind the EOFB becomes a row. The same for /K 0 and /K 2: <see cref="C4_PadBitsBehindTheRtc_UpToTheFrame_SameRowsUndamaged"/>.
    /// </summary>
    [Theory]
    [InlineData(64)]
    [InlineData(256)]
    public void Cv4_Group4_PadBitsBehindTheEofb_UpToTheFrame_SameRowsUndamaged(int octets)
    {
        var bits = C1Row2DFirst + C1Row2DSame + Cv4Eofb;
        Assert.True(bits.Length / 8 < octets);
        var result = C4Decode(C4Pack(bits, octets), -1);
        Assert.Equal([C4Row, C4Row], result.Data);
        Assert.False(result.Truncated);
    }

    /// <summary>
    /// ITU-T T.4, A.3.6.2, sentences 2 and 3 (side Lesen, Gegenfall): pad bits are used only if necessary. Three rows after ITU-T T.6
    /// (/K −1) whose codes end with the EOFB exactly on the last bit of the last octet, without any bit behind it, read without /Rows and
    /// without the size of the image: the three rows, undamaged.
    /// </summary>
    [Fact]
    public void Cv4_Group4_EofbEndingWithTheLastOctet_WithoutPadBits_SameRowsUndamaged()
    {
        var bits = C1Row2DFirst + C1Row2DSame + C1Row2DSame + Cv4Eofb;
        var data = C4Pack(bits, 0);
        Assert.Equal(bits.Length, data.Length * 8);
        Assert.Equal(1, data[^1] & 1);
        var result = C4Decode(data, -1);
        Assert.Equal([C4Row, C4Row, C4Row], result.Data);
        Assert.False(result.Truncated);
    }

    // ------------------------------------------------------------ T.6, 2.2.4 (make-up codes of 2 560 at the widest row)

    /// <summary>
    /// ITU-T T.6, 2.2.4, sentences 13 and 14 (side Fremdes): a run of 2 624 pixels or more is the make-up code of 2 560, repeated while 2 560
    /// or more remain; PDF-Knead adds them up to <see cref="PdfLimits.MaxCcittRun"/>, the widest row it reads (1 048 576). A Group 4 stream
    /// (/K −1, /Columns 1 048 576) with one row in horizontal mode, read through the filter with the size of one row: white as 410 make-up
    /// codes of 2 560 and the terminating code of 0 (1 049 600, beyond the row) — damaged, the run taken as an invalid code, without an
    /// exception; white as 409 of them (1 047 040) and black 1 536 to the end of the row — read so, undamaged.
    /// </summary>
    [Fact]
    public void Cv4_Group4_MakeUpCodesOf2560BeyondTheWidestRow_Damaged_409Read()
    {
        const int columns = 1 << 20, rowBytes = columns / 8;
        Assert.Equal(columns, PdfLimits.MaxCcittRun);
        // ITU-T T.4, Table 3b: 2 560 000000011111; Table 2: white 0 00110101, black 0 0000110111; Table 3a: black 1536 0000001011010
        static string Row(int codes, string black) =>
            "001" + string.Concat(Enumerable.Repeat("000000011111", codes)) + "00110101" + black + Cv4Eofb;
        var filter = C1Filter(("K", PdfInteger.Of(-1)), ("Columns", PdfInteger.Of(columns)));

        var beyond = StreamFilters.Decode(C1Pack(Row(410, "0000110111")), filter, rowBytes);
        Assert.True(beyond.Truncated);
        Assert.Equal(rowBytes, beyond.Data.Length);

        Assert.Equal(columns, 409 * 2560 + 1536);
        var within = StreamFilters.Decode(C1Pack(Row(409, "0000001011010" + "0000110111")), filter, rowBytes);
        Assert.False(within.Truncated);
        Assert.Equal([.. Enumerable.Repeat((byte)0xFF, 409 * 2560 / 8), .. Enumerable.Repeat((byte)0x00, 1536 / 8)], within.Data);
    }
}
