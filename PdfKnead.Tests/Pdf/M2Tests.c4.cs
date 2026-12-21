using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list c4: ITU-T T.4, A.3.6.2 (pad bits behind the RTC up to the boundary of a frame) and B.6 — written from the
/// sentences of the standard, with rows coded by hand from the code tables of ITU-T T.4.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>A row of 8 pixels: 2 white, 3 black, 3 white (black = 0 with the default BlackIs1 false).</summary>
    private const byte C4Row = 0b1100_0111;

    private const string C4Eol = "000000000001";

    /// <summary>
    /// Two rows ending with an RTC (six EOLs, for /K greater than 0 each with the tag bit 1), with as many fill zeros in front as make the
    /// whole a multiple of 8 bits: one-dimensional (/K 0) white 2, black 3, white 3 twice; mixed (/K 2) the same row one-dimensionally, then
    /// two-dimensionally over itself (V(0) three times).
    /// </summary>
    private static string C4RowsWithRtc(int k)
    {
        var body = k == 0
            ? C4Eol + "0111" + "10" + "1000" + C4Eol + "0111" + "10" + "1000" + string.Concat(Enumerable.Repeat(C4Eol, 6))
            : C4Eol + "1" + "0111" + "10" + "1000" + C4Eol + "0" + "111" + string.Concat(Enumerable.Repeat(C4Eol + "1", 6));
        return new string('0', (8 - body.Length % 8) % 8) + body;
    }

    private static byte[] C4Pack(string bits, int length)
    {
        var bytes = new byte[Math.Max(length, (bits.Length + 7) / 8)];
        for (var i = 0; i < bits.Length; i++)
            if (bits[i] == '1') bytes[i >> 3] |= (byte)(0x80 >> (i & 7));
        return bytes;
    }

    private static StreamFilters.DecodeResult C4Decode(byte[] data, int k)
    {
        var d = new PdfDictionary();
        d.Set(PdfName.Filter, PdfName.Get("CCITTFaxDecode"));
        d.Set(PdfName.DecodeParms, TestPdf.Dict(("K", PdfInteger.Of(k)), ("Columns", PdfInteger.Of(8))));
        return StreamFilters.Decode(data, d);
    }

    // ------------------------------------------------------------ A.3.6.2 and B.6

    /// <summary>
    /// ITU-T T.4, A.3.6.2, sentences 2 and 3, and B.6, sentence 8 (side Lesen, Fall): behind the RTC pad bits (zeros) may follow up to the
    /// boundary of a frame. Two rows with RTC, one-dimensional (/K 0) and mixed (/K 2), padded with zeros to 64 and to 256 octets, read without
    /// /Rows as the same two rows, undamaged; nothing behind the RTC becomes a row.
    /// </summary>
    [Theory]
    [InlineData(0, 64)]
    [InlineData(0, 256)]
    [InlineData(2, 64)]
    [InlineData(2, 256)]
    public void C4_PadBitsBehindTheRtc_UpToTheFrame_SameRowsUndamaged(int k, int octets)
    {
        var bits = C4RowsWithRtc(k);
        Assert.True(bits.Length / 8 < octets);
        var result = C4Decode(C4Pack(bits, octets), k);
        Assert.Equal([C4Row, C4Row], result.Data);
        Assert.False(result.Truncated);
    }

    /// <summary>
    /// ITU-T T.4, A.3.6.2, sentences 2 and 3 (side Lesen, Gegenfall): an RTC that ends exactly with the last octet, without any pad bits, reads
    /// as the same two rows, one-dimensional (/K 0) and mixed (/K 2), undamaged.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void C4_RtcEndingWithTheLastOctet_WithoutPadBits_SameRowsUndamaged(int k)
    {
        var bits = C4RowsWithRtc(k);
        var data = C4Pack(bits, 0);
        Assert.Equal(bits.Length, data.Length * 8);
        Assert.Equal(1, data[^1] & 1);
        var result = C4Decode(data, k);
        Assert.Equal([C4Row, C4Row], result.Data);
        Assert.False(result.Truncated);
    }
}
