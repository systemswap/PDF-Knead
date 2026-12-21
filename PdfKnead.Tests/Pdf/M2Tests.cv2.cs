using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, follow-up list cv2: ITU-T T.4, 2.3 (the width a receiver accepts) and 3.2 (the bounded length of a coded line) as
/// the limits of the CCITT reader on foreign data — /Columns beyond the widest row read, and a run added up from make-up codes beyond the
/// longest run read. Rows coded by hand from the code tables of ITU-T T.4 (Tables 2, 3a, 3b); helpers have the prefix Cv2.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary><paramref name="head"/> as they are, then the bits of <paramref name="tail"/>, zeros up to the byte boundary.</summary>
    private static byte[] Cv2Pack(byte[] head, string tail)
    {
        var bytes = new byte[head.Length + (tail.Length + 7) / 8];
        head.CopyTo(bytes, 0);
        for (var i = 0; i < tail.Length; i++)
            if (tail[i] == '1') bytes[head.Length + (i >> 3)] |= (byte)(0x80 >> (i & 7));
        return bytes;
    }

    private static PdfDictionary Cv2Filter(params (string Key, PdfObject Value)[] parms)
    {
        var d = new PdfDictionary();
        d.Set(PdfName.Filter, PdfName.Get("CCITTFaxDecode"));
        d.Set(PdfName.DecodeParms, TestPdf.Dict(parms));
        return d;
    }

    // ------------------------------------------------------------ T.4, 2.3 (/Columns)

    /// <summary>
    /// ITU-T T.4, 2.3, sentence 1 (side Fremdes): a receiver accepts documents at least as wide as ISO A4; PDF-Knead reads rows up to
    /// <see cref="PdfLimits.MaxCcittColumns"/> (2^20) pixels and a wider /Columns as that. A Group 4 stream (/K −1, /Rows 1) whose one row
    /// is white (V(0) over the imaginary white reference row) and that ends with EOFB, read through the filter alone: with /Columns 2^20 + 8
    /// and with /Columns 2^31 − 1 the row has 2^20 pixels (131 072 bytes, all white), the same as with /Columns 2^20, undamaged, and the
    /// filter takes memory for that row, not for the given /Columns.
    /// </summary>
    [Fact]
    public void Cv2_ColumnsBeyondTheWidestRow_ReadAsThatWidth_Undamaged()
    {
        Assert.Equal(1 << 20, PdfLimits.MaxCcittColumns);
        var data = C1Pack("1" + C1Eol + C1Eol);
        StreamFilters.DecodeResult Read(long columns, out long allocated)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var result = StreamFilters.Decode(data,
                Cv2Filter(("K", PdfInteger.Of(-1)), ("Columns", PdfInteger.Of(columns)), ("Rows", PdfInteger.Of(1))));
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            return result;
        }

        var exact = Read(1 << 20, out _);
        Assert.Equal(131_072, exact.Data.Length);
        Assert.All(exact.Data, b => Assert.Equal(0xFF, b));
        Assert.False(exact.Truncated);
        foreach (var columns in new long[] { (1 << 20) + 8, int.MaxValue })
        {
            var wider = Read(columns, out var allocated);
            Assert.Equal(exact.Data, wider.Data);
            Assert.False(wider.Truncated);
            // the changing elements of two rows (4 bytes per pixel) and the row itself: about 8.1 MB for 2^20 pixels
            Assert.True(allocated < 32L << 20, $"{allocated} Bytes für /Columns {columns}");
        }
    }

    // ------------------------------------------------------------ T.4, 3.2 (the longest run)

    /// <summary>
    /// ITU-T T.4, 3.2, sentences 1 and 2 (side Fremdes): a coded line has a bounded length, beyond it the receiver gives up; PDF-Knead adds up
    /// make-up codes only up to <see cref="PdfLimits.MaxCcittRun"/>. A one-dimensional stream (/K 0, /Columns 2 048, /Rows 1) whose row begins
    /// with a white run of 1 677 722 make-up codes of 2 560 and the terminating code of 0 — a sum just above 2^32 that would be 1 024 as a
    /// 32-bit number — then black 1 024: the run counts as an invalid code, the stream is damaged and the row is not read as white 1 024,
    /// black 1 024; the filter ends without an exception in well under a second for about 2.5 MB of data. The same row as white 1 024 (the
    /// make-up code of 1 024 and the terminating code of 0) and black 1 024 reads so, undamaged.
    /// </summary>
    [Fact]
    [Trait(TestKind.Name, TestKind.Time)]
    public void Cv2_RunBeyondTheLongestRun_InvalidCode_Damaged_NoOverflow()
    {
        // ITU-T T.4, Table 3a: white 1024 011010101, black 1024 0000001110100; Table 2: white 0 00110101, black 0 0000110111
        const string black1024 = "0000001110100" + "0000110111";
        byte[] halves = [.. Enumerable.Repeat((byte)0xFF, 128), .. Enumerable.Repeat((byte)0x00, 128)];
        var filter = Cv2Filter(("K", PdfInteger.Of(0)), ("Columns", PdfInteger.Of(2048)), ("Rows", PdfInteger.Of(1)));

        var whole = StreamFilters.Decode(C1Pack("011010101" + "00110101" + black1024), filter);
        Assert.Equal(halves, whole.Data);
        Assert.False(whole.Truncated);

        // two make-up codes of 2 560 (ITU-T T.4, Table 3b: 000000011111) fill three bytes: 00000001 11110000 00011111
        const int codes = 1_677_722;
        Assert.True((long)codes * 2560 - (1L << 32) == 1024);
        var head = new byte[codes / 2 * 3];
        for (var i = 0; i < head.Length; i += 3) (head[i], head[i + 1], head[i + 2]) = (0x01, 0xF0, 0x1F);
        var data = Cv2Pack(head, "00110101" + black1024);
        Assert.InRange(data.Length, 2_500_000, 2_600_000);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var beyond = StreamFilters.Decode(data, filter);
        watch.Stop();
        Assert.True(beyond.Truncated);
        Assert.NotEqual(halves, beyond.Data);
        Assert.True(watch.Elapsed.TotalSeconds < 1 * TestKind.Factor, $"{watch.ElapsedMilliseconds} ms");
    }
}
