using System.Text;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list c1: ISO 32000-2, 7.4.6 (the parameters EndOfLine, EncodedByteAlign and EndOfBlock of CCITTFaxDecode) —
/// written from the sentences of the standard, with rows coded by hand from the code tables of ITU-T T.4. The pass mode of ITU-T T.6,
/// 2.2.3.1 and 2.2.4 is checked with the encoder in list c3 (<see cref="C3_PassMode_CodedWhereB2LiesLeftOfA1"/>).
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>A row of 8 pixels: 2 white, 3 black, 3 white (black = 0 with the default BlackIs1 false).</summary>
    private const byte C1Row = 0b1100_0111;

    /// <summary>The row one-dimensionally: white run 2, black run 3, white run 3 (ITU-T T.4, Tables 2 and 3).</summary>
    private const string C1Row1D = "0111" + "10" + "1000";

    /// <summary>The row two-dimensionally over a white reference row: horizontal mode with white 2 and black 3, then V(0) to the end.</summary>
    private const string C1Row2DFirst = "001" + "0111" + "10" + "1";

    /// <summary>The same row again over itself: V(0) three times.</summary>
    private const string C1Row2DSame = "111";

    private const string C1Eol = "000000000001";

    private static byte[] C1Pack(string bits)
    {
        var bytes = new byte[(bits.Length + 7) / 8];
        for (var i = 0; i < bits.Length; i++)
            if (bits[i] == '1') bytes[i >> 3] |= (byte)(0x80 >> (i & 7));
        return bytes;
    }

    private static PdfDictionary C1Filter(params (string Key, PdfObject Value)[] parms)
    {
        var d = new PdfDictionary();
        d.Set(PdfName.Filter, PdfName.Get("CCITTFaxDecode"));
        d.Set(PdfName.DecodeParms, TestPdf.Dict([("Columns", PdfInteger.Of(8)), .. parms]));
        return d;
    }

    /// <summary>
    /// The bits of one row for /K 0 (one-dimensional), /K 2 (the tag bit in front: 1 for the first row, 0 for the second) or /K −1
    /// (two-dimensional, the first row over a white reference row).
    /// </summary>
    private static string C1RowBits(int k, int row) =>
        k < 0 ? row == 0 ? C1Row2DFirst : C1Row2DSame : k == 0 ? C1Row1D : row == 0 ? "1" + C1Row1D : "0" + C1Row2DSame;

    // ------------------------------------------------------------ 7.4.6 EndOfLine

    /// <summary>
    /// ISO 32000-2, 7.4.6, sentences 25T–29T (side Lesen, Gegenfall): EndOfLine true says that EOL patterns are present in the encoding,
    /// false (the default) that they need not be; the filter always accepts an EOL. A stream that claims EndOfLine true but codes its rows
    /// without any EOL — one-dimensional (/K 0), mixed (/K 2) and two-dimensional (/K −1) — reads as the same two rows as without the entry
    /// and is reported as damaged (S-A A325); without the entry it is undamaged.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(-1)]
    public void C1_EndOfLineTrue_ButNoEolInTheData_ReadAsWithoutTheEntry_Damaged(int k)
    {
        var data = C1Pack(C1RowBits(k, 0) + C1RowBits(k, 1));
        var without = StreamFilters.Decode(data, C1Filter(("K", PdfInteger.Of(k)), ("Rows", PdfInteger.Of(2))));
        var claimed = StreamFilters.Decode(data, C1Filter(("K", PdfInteger.Of(k)), ("Rows", PdfInteger.Of(2)), ("EndOfLine", PdfBoolean.True)));
        Assert.Equal([C1Row, C1Row], without.Data);
        Assert.Equal(without.Data, claimed.Data);
        Assert.False(without.Truncated);
        Assert.True(claimed.Truncated);
    }

    // ------------------------------------------------------------ 7.4.6 EncodedByteAlign

    /// <summary>
    /// ISO 32000-2, 7.4.6, sentences 12 and 30T–35T (side Schreiben, Gegenfall): with EncodedByteAlign true the filter expects zero bits before
    /// each encoded row so that the row begins on a byte boundary and skips them; for K 0 or greater the fill bits stand before the EOL of the
    /// row. Group 3 one-dimensional (/K 0) and mixed (/K 2), each row an EOL with as many zeros in front as bring the row's code to the next
    /// byte boundary, six EOLs at the end — the same two rows as the data without fill bits and without the entry, undamaged.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void C1_Group3_EncodedByteAlign_FillBitsBeforeEachEol_SameRows(int k)
    {
        var rtcPart = k == 0 ? C1Eol : C1Eol + "1";
        var rtc = string.Concat(Enumerable.Repeat(rtcPart, 6));

        var aligned = new StringBuilder();
        for (var row = 0; row < 2; row++)
        {
            // zeros so that the EOL ends on a byte boundary: the row's code then begins on one
            while ((aligned.Length + C1Eol.Length) % 8 != 0) aligned.Append('0');
            aligned.Append(C1Eol).Append(C1RowBits(k, row));
        }
        aligned.Append(rtc);
        var plain = C1Eol + C1RowBits(k, 0) + C1Eol + C1RowBits(k, 1) + rtc;

        var withoutFill = StreamFilters.Decode(C1Pack(plain), C1Filter(("K", PdfInteger.Of(k))));
        var withFill = StreamFilters.Decode(C1Pack(aligned.ToString()), C1Filter(("K", PdfInteger.Of(k)), ("EncodedByteAlign", PdfBoolean.True)));
        Assert.Equal([C1Row, C1Row], withoutFill.Data);
        Assert.Equal(withoutFill.Data, withFill.Data);
        Assert.False(withFill.Truncated);
    }

    // ------------------------------------------------------------ 7.4.6 EndOfBlock

    /// <summary>
    /// ISO 32000-2, 7.4.6, sentences 41T–51T (side Fremdes): with EndOfBlock true the filter expects the data to end with EOFB (Group 4) or
    /// RTC, and that end overrides Rows. A Group 4 stream of three rows with EOFB behind them and /Rows 1, read where no image size is known —
    /// the filter alone and the stream of a document decoded without a size, as when a mask is cut out for the export — yields all three rows
    /// up to the EOFB, undamaged.
    /// </summary>
    [Fact]
    public void C1_EndOfBlockTrue_RowsSmallerThanTheData_WithoutImageSize_ReadUpToTheEofb()
    {
        var data = C1Pack(C1Row2DFirst + C1Row2DSame + C1Row2DSame + C1Eol + C1Eol);
        var filter = C1Filter(("K", PdfInteger.Of(-1)), ("Rows", PdfInteger.Of(1)), ("EndOfBlock", PdfBoolean.True));

        var alone = StreamFilters.Decode(data, filter);
        Assert.Equal([C1Row, C1Row, C1Row], alone.Data);
        Assert.False(alone.Truncated);

        var file = DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /XObject << /M 4 0 R >> >> >>",
            $"<< /Type /XObject /Subtype /Image /ImageMask true /Width 8 /Height 3 /Filter /CCITTFaxDecode " +
            $"/DecodeParms << /K -1 /Columns 8 /Rows 1 /EndOfBlock true >> /Length {data.Length} >>\nstream\n" +
            $"{Encoding.Latin1.GetString(data)}\nendstream");
        using var doc = PdfDocument.Open(file);
        var mask = Assert.IsType<PdfStream>(doc.GetObject(4));
        var read = doc.DecodeStream(mask);
        Assert.Equal([C1Row, C1Row, C1Row], read.Data);
        Assert.False(read.Truncated);
    }

    /// <summary>
    /// ITU-T T.6, 2.2.2 to 2.2.5 (side Schreiben): the Group 4 encoder finds a1, b1 and b2 of every step in time linear in the width — a
    /// row of alternating pixels under a white row, the case where a search from a0 on every step needed about width² / 4 comparisons
    /// (16 rows of 65 535 pixels: some seconds before, milliseconds now) — and the data decode back to the same rows.
    /// </summary>
    [Fact]
    public void C1_G4Encoder_AlternatingPixelsUnderAWhiteRow_LinearInTheWidth()
    {
        const int width = 65_535, height = 16;
        const int rowBytes = (width + 7) / 8;
        var bits = new byte[rowBytes * height];
        for (var y = 1; y < height; y += 2) bits.AsSpan(y * rowBytes, rowBytes).Fill(0b1010_1010);
        for (var y = 1; y < height; y += 2) bits[y * rowBytes + rowBytes - 1] &= 0b1111_1110;   // the pad bit behind the last pixel

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var encoded = CcittEncoder.EncodeG4(bits, width, height, rowBytes, blackIs1: true);
        watch.Stop();

        Assert.True(watch.ElapsedMilliseconds < 1000, $"{watch.ElapsedMilliseconds} ms");
        var read = StreamFilters.Decode(encoded, C1Filter(("K", PdfInteger.Of(-1)), ("Columns", PdfInteger.Of(width)),
            ("Rows", PdfInteger.Of(height)), ("BlackIs1", PdfBoolean.True)));
        Assert.False(read.Truncated);
        var decoded = read.Data;
        var white = new byte[rowBytes];
        for (var y = 0; y < height; y++)
        {
            // with BlackIs1 true a 1 bit is black; the pad bit stays 0
            var expected = y % 2 == 0 ? white : bits.AsSpan(y * rowBytes, rowBytes).ToArray();
            Assert.Equal(expected, decoded.AsSpan(y * rowBytes, rowBytes).ToArray());
        }
    }

    /// <summary>
    /// The Group 4 encoder stops between rows when its cancellation is requested, as compressing, the export as TIFF and the other
    /// writers that pass their cancellation expect it.
    /// </summary>
    [Fact]
    public void C1_G4Encoder_Cancelled_Stops()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => CcittEncoder.EncodeG4(new byte[16], 8, 16, 1, blackIs1: true, cancel: cancel.Token));
    }
}
