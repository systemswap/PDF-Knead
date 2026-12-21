using PdfKnead.Core.Pdf.Filters.Jbig2;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// Bounds of the JBIG2 decoder against crafted data (ITU-T T.88, 08/2018): a few bytes must not buy unbounded memory or work.
/// </summary>
public sealed class Jbig2LimitTests
{
    /// <summary>A segment header (T.88, 7.2) with a four-byte number, no referred-to segments, page 1, and the data.</summary>
    private static byte[] Segment(uint number, int type, byte[] data) =>
    [
        (byte)(number >> 24), (byte)(number >> 16), (byte)(number >> 8), (byte)number, (byte)type, 0, 1,
        (byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length, .. data,
    ];

    private static byte[] U32(long value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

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

        public Bits Align()
        {
            while (_bits.Count % 8 != 0) _bits.Add(0);
            return this;
        }

        public byte[] ToArray()
        {
            Align();
            return [.. Enumerable.Range(0, _bits.Count / 8).Select(i => (byte)Enumerable.Range(0, 8).Sum(k => _bits[i * 8 + k] << (7 - k)))];
        }
    }

    /// <summary>
    /// A symbol dictionary with Huffman codes (tables B.4 for the heights, B.2 for the widths), one height class of height 1 and
    /// <paramref name="count"/> symbols, the first <paramref name="firstWidth"/> wide and the others as wide as the one before (width
    /// difference 0), as one uncompressed collective bitmap of <paramref name="bitmapBytes"/> bytes; all exported.
    /// </summary>
    private static byte[] HuffmanDictionary(int count, long firstWidth, int bitmapBytes)
    {
        var bits = new Bits().Code("0");                                       // HCDH +1 (B.4)
        if (firstWidth >= 75) bits.Code("111110").Value(firstWidth - 75, 32);   // DW (B.2, 75 and above)
        else bits.Code("10");                                                  // DW +1
        for (var i = 1; i < count; i++) bits.Code("0");                        // DW 0
        bits.Code("111111");                                                   // OOB: end of the height class
        bits.Code("0").Value(0, 4);                                            // BMSIZE 0 (B.1): uncompressed
        bits.Align();
        var head = bits.ToArray();
        var exports = new Bits().Code("0").Value(0, 4).Code("110").Value(count - 272, 16).ToArray();   // runs 0 and count (B.1)
        return [0, 1, .. U32(count), .. U32(count), .. head, .. new byte[bitmapBytes], .. exports];
    }

    /// <summary>
    /// T.88, 6.5.4 and 6.5.9: TOTWIDTH, the width of the collective bitmap, is a 32-bit value. Summed in an int, 4 096 symbols of width
    /// 2^20 gave 0: the collective bitmap passed the budget empty, and cutting the 4 096 symbols out of it took 4 096 × 2^20 pixels per row
    /// from a stream of 1 KB (docs/FEHLERGEDAECHTNIS.md, No. 1448). Refused as damaged.
    /// </summary>
    [Fact]
    public void SymbolDictionary_CollectiveWidthBeyond32Bits_Refused()
    {
        var data = HuffmanDictionary(4096, 1 << 20, 0);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<Jbig2Exception>(() => Jbig2Regions.SymbolDictionary(data, 0, data.Length, [], new Queue<Jbig2Huffman>(), null, new Jbig2Budget()));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 64L << 20);
    }

    /// <summary>
    /// T.88, 7.4.3.2 (and 7.4.2.2): a text region takes the symbols of every dictionary it refers to, and the same one may stand again
    /// and again. 16 384 references to a dictionary of 4 096 symbols made a list of 67 million entries (512 MB and more); 65 536 references
    /// to larger dictionaries, gigabytes from a header of 128 KB (docs/FEHLERGEDAECHTNIS.md, No. 1449). At most
    /// <see cref="Core.Pdf.PdfLimits.MaxJbig2Symbols"/> together: beyond, the region is damaged, found before the list grows.
    /// </summary>
    [Fact]
    public void TextRegion_TheSameDictionaryReferredToAgainAndAgain_IsBounded()
    {
        const int references = 16_384;
        var dictionary = HuffmanDictionary(4096, 1, 512);
        // the text region (segment 2: references of one byte each) refers to segment 1 again and again (7.2.4, the long form of the count)
        var header = new List<byte> { 0, 0, 0, 2, 6, (byte)(0xE0 | references >> 24), (byte)(references >> 16 & 0xFF), (byte)(references >> 8 & 0xFF), (byte)(references & 0xFF) };
        header.AddRange(new byte[(references + 8) / 8]);                // retention bits
        header.AddRange(Enumerable.Repeat((byte)1, references));         // segment 1 each time
        byte[] text = [0, 0, 0, 8, 0, 0, 0, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x00, 0x11, 0x00, 0x00, 0, 0, 0, 2, 0x01, .. new byte[17], 0x00, 0x0D, 0x10];
        header.Add(1);
        header.AddRange(U32(text.Length));
        byte[] stream =
        [
            .. Segment(0, 48, [.. U32(8), .. U32(4), .. U32(0), .. U32(0), 0, 0, 0]),
            .. Segment(1, 0, dictionary), .. header, .. text,
        ];
        var truncated = false;
        var before = GC.GetAllocatedBytesForCurrentThread();
        Jbig2Decoder.Decode(stream, null, 8, 4, ref truncated);
        var taken = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(truncated);
        Assert.True(taken < 64L << 20, $"{taken} bytes taken");
    }

    /// <summary>
    /// T.88, 8.2, sentences 17 and 18: a page of unknown height grows with each end of stripe. Grown by just one row each time, 4 000 ends of
    /// stripe (15 bytes each) copied the whole page 4 000 times — about 4 GB for a page of 2 MB, and 400 000 ends made it hang for hours
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1447). The page grows by half at least: the memory taken stays a few times the page.
    /// </summary>
    [Fact]
    public void UnknownHeight_ManyStripeEnds_DoNotCopyThePageEachTime()
    {
        const int width = 4096, rows = 4000;
        var data = new List<byte>();
        // page information (7.4.8): width, height 0xFFFFFFFF (unknown), no resolution, flags 0, striped with stripes of at most one row
        data.AddRange(Segment(0, 48, [.. U32(width), .. U32(0xFFFFFFFF), .. U32(0), .. U32(0), 0, 0x80, 0x01]));
        for (var y = 0; y < rows; y++) data.AddRange(Segment((uint)y + 1, 50, U32(y)));
        var stream = data.ToArray();
        var truncated = false;
        var before = GC.GetAllocatedBytesForCurrentThread();
        var image = Jbig2Decoder.Decode(stream, null, width, rows, ref truncated);
        var taken = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.False(truncated);
        Assert.Equal(width / 8 * rows, image.Length);
        Assert.All(image, b => Assert.Equal(0xFF, b));   // nothing drawn: white
        Assert.True(taken < 64L << 20, $"{taken} bytes taken");
    }

    /// <summary>
    /// A page of unknown height that the default pixel fills black (7.4.8.5, bit 2): only the rows its stripes reach are the page — the rows
    /// the bitmap holds ahead to grow into stay out of the image (white, as the image beyond the page, which is reported as damaged since the
    /// image is higher than its page: S-A A318, docs/FEHLERGEDAECHTNIS.md, No. 1497).
    /// </summary>
    [Fact]
    public void UnknownHeight_RowsHeldAhead_AreNotPartOfThePage()
    {
        const int width = 16;
        var data = new List<byte>();
        data.AddRange(Segment(0, 48, [.. U32(width), .. U32(0xFFFFFFFF), .. U32(0), .. U32(0), 0x04, 0x80, 0x01]));
        data.AddRange(Segment(1, 50, U32(2)));   // the page reaches row 2: three rows
        var truncated = false;
        var image = Jbig2Decoder.Decode([.. data], null, width, 6, ref truncated);
        Assert.True(truncated);
        Assert.Equal(new byte[] { 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }, image);
    }
}
