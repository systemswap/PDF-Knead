using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Filters.Jbig2;
using PdfKnead.Core.Pdf.Graphics;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package d10 (ITU-T T.88 (08/2018), B.2.1): the flags of a code table segment, read by the JBIG2 decoder and on the
/// way every reader of PDF images takes.
/// </summary>
public sealed partial class M2NormTests
{
    private static byte[] D10U32(long value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    /// <summary>A segment header (ITU-T T.88, 7.2) with a one-byte number, one-byte references, page 1, and the data.</summary>
    private static byte[] D10Segment(int number, int type, byte[] data, params byte[] referred) =>
        [0, 0, 0, (byte)number, (byte)type, (byte)(referred.Length << 5), .. referred, 1, .. D10U32(data.Length), .. data];

    /// <summary>
    /// A page of 8 × 4 (ITU-T T.88, 7.4.8) with a Huffman symbol dictionary of one black symbol of 1 × 1 (tables B.4, B.2, B.1, uncompressed), a
    /// code table segment (7.4.13, B.2) with the flags <paramref name="tableFlags"/> — HTPS and HTRS 1 (bits 1 to 3 and 4 to 6 zero), HTLOW 0,
    /// HTHIGH 1, one line of prefix length 1 and range length 0: the value 0 has the code 0 — and a Huffman text region that takes it for
    /// SBHUFFFS (selection 3; DS from B.8, DT from B.11) and places the symbol once at the top left.
    /// </summary>
    private static byte[] D10Page(int tableFlags)
    {
        // the dictionary: HCDH +1 (0), DW +1 (10), OOB (111111), BMSIZE 0 (0 0000); the bitmap; the export runs 0 and 1
        byte[] dictionary = [0x00, 0x01, .. D10U32(1), .. D10U32(1), 0b0101_1111, 0b1000_0000, 0x80, 0b0000_0000, 0b0100_0000];
        byte[] table = [(byte)tableFlags, .. D10U32(0), .. D10U32(1), 0x80];
        // symbol ID table: the 35 run code lengths (RUNCODE1 of length 1, the others 0), the symbol's code length 1 (code 0); then STRIPT,
        // DT (B.11: 0), FS (the table: 0), the ID (0), the end of the strip (B.8: OOB 01)
        var bits = new List<int>();
        void Put(long v, int n) { for (var i = n - 1; i >= 0; i--) bits.Add((int)(v >> i & 1)); }
        Put(0, 4);
        Put(1, 4);
        for (var i = 2; i < 35; i++) Put(0, 4);
        Put(0, 1);
        while (bits.Count % 8 != 0) bits.Add(0);
        foreach (var c in "0" + "0" + "0" + "0" + "01") bits.Add(c - '0');
        while (bits.Count % 8 != 0) bits.Add(0);
        var coded = Enumerable.Range(0, bits.Count / 8).Select(i => (byte)Enumerable.Range(0, 8).Sum(k => bits[i * 8 + k] << (7 - k))).ToArray();
        byte[] text = [.. D10U32(8), .. D10U32(4), 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x00, 0x11, 0x00, 0x03, .. D10U32(1), .. coded];
        byte[] pageInfo = [.. D10U32(8), .. D10U32(4), 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        return [.. D10Segment(0, 48, pageInfo), .. D10Segment(1, 0, dictionary), .. D10Segment(2, 53, table), .. D10Segment(3, 6, text, 1, 2)];
    }

    /// <summary>
    /// ITU-T T.88, B.2.1, sentence 9: bit 7 of the code table flags is reserved and 0. A table with it set is read as the same table with it 0 —
    /// HTOOB, HTPS and HTRS are bits 0 to 6 — and passes in silence (S-A A319): the symbol stands at the top left as with the bit 0, the image
    /// is not reported as damaged, the deviation only noted.
    /// </summary>
    [Fact]
    public void D10TableSegment_ReservedBit7_ReadAsWithout()
    {
        var truncated = false;
        var deviations = new SortedSet<string>();
        var reference = Jbig2Decoder.Decode(D10Page(0x00), null, 8, 4, ref truncated, deviations);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal([0x7F, 0xFF, 0xFF, 0xFF], reference);   // PDF: 0 = black

        var image = Jbig2Decoder.Decode(D10Page(0x80), null, 8, 4, ref truncated, deviations);
        Assert.False(truncated);
        Assert.Equal(["reserved"], deviations);
        Assert.Equal(reference, image);
    }

    /// <summary>
    /// ITU-T T.88, B.2.1, sentence 9 on the ways that read PDF images — showing, text and search, printing, export as an image, editing,
    /// text recognition, codes, cleaning, redaction, PDF/A output —: they decode a JBIG2 image through the image decoder of the document
    /// (PdfImageDecoder), which reads the table with bit 7 set as the JBIG2 decoder does. The page as the stream of an image XObject: the
    /// black pixel at the top left, the rest white, and no damaged stream reported.
    /// </summary>
    [Fact]
    public void D10TableSegment_ReservedBit7_InAPdfImage()
    {
        var page = D10Page(0x80);
        using var doc = PdfDocument.Open(DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 80 40] /Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>",
            "<< /Length 30 >>\nstream\nq 80 0 0 40 0 0 cm /Im0 Do Q   \nendstream",
            "<< /Type /XObject /Subtype /Image /Width 8 /Height 4 /ColorSpace /DeviceGray /BitsPerComponent 1 /Filter /JBIG2Decode " +
            $"/Length {page.Length} >>\nstream\n{System.Text.Encoding.Latin1.GetString(page)}\nendstream"));
        var source = Assert.Single(PageInterpreter.Build(doc, doc.Pages[0]).Images);
        var rgba = Assert.IsType<DecodedImage>(PdfImageDecoder.Decode(source, doc)).Rgba;
        for (var i = 0; i < 8 * 4; i++) Assert.Equal(i == 0 ? 0 : 255, rgba[i * 4]);
        Assert.DoesNotContain(Tr.T("Mindestens ein Datenstrom ist beschädigt und nur teilweise lesbar."), doc.Problems);
    }
}
