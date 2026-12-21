using System.Text;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Filters.Jbig2;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Core.Scanning;
using PdfKnead.Rendering;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list d1: ISO 32000-2, 7.4.7 (the JBIG2Decode filter) and ITU-T T.88 (08/2018), 8.2 (page image composition) and
/// Annex J — written from the sentences of the standards. The JBIG2 data are made here: generic regions coded with MMR (ITU-T T.6), a
/// refinement with the arithmetic coder of the project in the context bit order the decoder uses (ITU-T T.88, 6.3.5.3 leaves the order free).
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    private const string D1DamagedNotice = "Mindestens ein Datenstrom ist beschädigt und nur teilweise lesbar.";

    private static byte[] D1U32(long value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    /// <summary>A segment (ITU-T T.88, 7.2): a one-byte number, the short form of up to four referred-to segments of one byte each, page 1.</summary>
    private static byte[] D1Segment(int number, int type, byte[] data, params byte[] referred) =>
    [
        0, 0, 0, (byte)number, (byte)type, (byte)(referred.Length << 5), .. referred, 1, .. D1U32(data.Length), .. data,
    ];

    /// <summary>Page information (ITU-T T.88, 7.4.8) of a known size with its flags (7.4.8.5), not striped.</summary>
    private static byte[] D1Page(int width, int height, int flags = 0) =>
        D1Segment(0, 48, [.. D1U32(width), .. D1U32(height), .. new byte[8], (byte)flags, 0, 0]);

    /// <summary>The region segment information field (ITU-T T.88, 7.4.1): size, place and external combination operator.</summary>
    private static byte[] D1RegionInfo(int width, int height, int x, int y, int op) =>
        [.. D1U32(width), .. D1U32(height), .. D1U32(x), .. D1U32(y), (byte)op];

    /// <summary>A bitmap of the tests, row by row; true is 1 (black in ITU-T T.88).</summary>
    private static bool[] D1Bitmap(int width, int height, Func<int, int, bool> black) =>
        [.. Enumerable.Range(0, width * height).Select(i => black(i % width, i / width))];

    /// <summary>The rows of a bitmap in „X“ (1) and „.“ (0): a failed comparison shows the picture.</summary>
    private static string D1Picture(bool[] bitmap, int width) =>
        string.Join('\n', bitmap.Chunk(width).Select(row => string.Concat(row.Select(b => b ? 'X' : '.'))));

    /// <summary>A bitmap coded with MMR (ITU-T T.6), 1 black.</summary>
    private static byte[] D1Mmr(bool[] bitmap, int width, int height)
    {
        var rowBytes = (width + 7) / 8;
        var rows = new byte[rowBytes * height];
        for (var i = 0; i < bitmap.Length; i++)
            if (bitmap[i]) rows[i / width * rowBytes + i % width / 8] |= (byte)(0x80 >> (i % width % 8));
        return CcittEncoder.EncodeG4(rows, width, height, rowBytes, blackIs1: true);
    }

    /// <summary>An immediate lossless generic region segment (ITU-T T.88, 7.4.6) coded with MMR.</summary>
    private static byte[] D1MmrRegion(int number, bool[] bitmap, int width, int height, int x = 0, int y = 0, int op = 0) =>
        D1Segment(number, 38, [.. D1RegionInfo(width, height, x, y, op), 0x01, .. D1Mmr(bitmap, width, height)]);

    /// <summary>Decodes a page as the data of a PDF image of its size; the black pixels row by row.</summary>
    private static (bool[] Black, bool Truncated, SortedSet<string> Deviations) D1Decode(byte[] data, int width, int height, byte[]? globals = null)
    {
        var truncated = false;
        var deviations = new SortedSet<string>();
        var bits = Jbig2Decoder.Decode(data, globals, width, height, ref truncated, deviations);
        var rowBytes = (width + 7) / 8;
        var black = D1Bitmap(width, height, (x, y) => (bits[y * rowBytes + x / 8] >> (7 - x % 8) & 1) == 0);   // PDF image data: 0 is black
        return (black, truncated, deviations);
    }

    /// <summary>The header of a segment as ITU-T T.88, 7.2 gives it, with where its data begin and how long they are.</summary>
    private sealed record D1Header(long Number, int Type, long Page, long[] Referred, int Start, long Length);

    /// <summary>
    /// Reads the segments of data in the sequential organisation (ITU-T T.88, D.1: each header followed by its data), with the short and the long
    /// form of the referred-to segments (7.2.4) and both sizes of the page association (7.2.6); fails where the data do not end with a segment.
    /// </summary>
    private static List<D1Header> D1Segments(byte[] data)
    {
        var segments = new List<D1Header>();
        long U(int at, int size)
        {
            Assert.True(at + size <= data.Length, $"Segmentkopf endet hinter den Daten bei {at}");
            long v = 0;
            for (var i = 0; i < size; i++) v = v << 8 | data[at + i];
            return v;
        }
        var p = 0;
        while (p < data.Length)
        {
            var number = U(p, 4);
            var flags = (int)U(p + 4, 1);
            p += 5;
            long count = data[p] >> 5;
            if (count == 7)
            {
                count = U(p, 4) & 0x1FFFFFFF;
                p += 4 + (int)((count + 8) / 8);
            }
            else
            {
                Assert.True(count <= 4, $"Segment {number}: Anzahl der Verweise {count}");
                p += 1;
            }
            var size = number <= 256 ? 1 : number <= 65536 ? 2 : 4;
            var referred = new long[count];
            for (var i = 0; i < count; i++, p += size) referred[i] = U(p, size);
            var pageSize = (flags & 0x40) != 0 ? 4 : 1;
            var page = U(p, pageSize);
            var length = U(p + pageSize, 4);
            p += pageSize + 4;
            Assert.NotEqual(0xFFFFFFFFL, length);
            segments.Add(new D1Header(number, flags & 0x3F, page, referred, p, length));
            p += (int)length;
            Assert.True(p <= data.Length, $"Segment {number}: Daten enden hinter dem Strom");
        }
        return segments;
    }

    /// <summary>
    /// Codes <paramref name="target"/> with the generic refinement procedure (ITU-T T.88, 6.3.5), template 1 (Figure 13), TPGRON 0, against a
    /// reference of the same size at the same place: four pixels of the bitmap, six of the reference, in the decoder's bit order. A pixel outside
    /// a bitmap reads as 0.
    /// </summary>
    private static byte[] D1RefineTemplate1(bool[] target, bool[] reference, int width, int height)
    {
        int Bit(bool[] bitmap, int x, int y) => x >= 0 && y >= 0 && x < width && y < height && bitmap[y * width + x] ? 1 : 0;
        var encoder = new MqEncoder();
        var gr = new byte[1 << 13];
        var coded = new bool[target.Length];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var context = Bit(coded, x - 1, y) | Bit(coded, x + 1, y - 1) << 1 | Bit(coded, x, y - 1) << 2 | Bit(coded, x - 1, y - 1) << 3
                | Bit(reference, x + 1, y + 1) << 4 | Bit(reference, x, y + 1) << 5 | Bit(reference, x + 1, y) << 6 | Bit(reference, x, y) << 7
                | Bit(reference, x - 1, y) << 8 | Bit(reference, x, y - 1) << 9;
            encoder.Encode(gr, context, target[y * width + x] ? 1 : 0);
            coded[y * width + x] = target[y * width + x];
        }
        return encoder.Finish();
    }

    /// <summary>A page of one image (/Im0, object 5) with its stream dictionary entries and data, and further objects from number 6 on.</summary>
    private static byte[] D1PageWithImage(string imageDict, byte[] data, params string[] more) => DocumentStructureNormTests.FileOf(
    [
        "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>",
        $"<< /Length {D1Place.Length} >>\nstream\n{D1Place}\nendstream",
        $"<< /Type /XObject /Subtype /Image {imageDict} /Length {data.Length} >>\nstream\n{Encoding.Latin1.GetString(data)}\nendstream",
        .. more,
    ]);

    private const string D1Place = "q 160 0 0 80 20 20 cm /Im0 Do Q";

    private static PdfStream D1ImageOf(PdfDocument doc) =>
        Assert.IsType<PdfStream>(doc.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im0")));

    /// <summary>The pixels an image mask paints, as the display reads it (opacity 255).</summary>
    private static bool[] D1Painted(PdfStream mask, PdfDocument doc)
    {
        var read = PdfImageDecoder.MaskOpacity(mask, doc);
        Assert.NotNull(read);
        return [.. read.Value.Alpha.Select(a => a == 255)];
    }

    /// <summary>The bitmap of the tests on pages of 16 × 8: a frame, a diagonal and a filled corner, so that a shift or a flip shows.</summary>
    private static readonly bool[] D1Sample = D1Bitmap(16, 8, (x, y) => x == 0 || y == 7 || x == 2 * y + 1 || x >= 12 && y <= 2);

    // ------------------------------------------------------------ ISO 32000-2, 7.4.7: what a PDF image may hold

    /// <summary>
    /// ISO 32000-2, 7.4.7, sentences 1–3: the filter decodes bitonal data, a colour palette segment (type 54) is not to be present and the colour
    /// extension flag is 0. A segment of type 54 in front of a region without the flag: it is passed over, and the image is the bitonal one it is
    /// without the segment — undamaged, the segment noted (S-A A319).
    /// </summary>
    [Fact]
    public void D1ColourPaletteSegment_BeforeABitonalRegion_PassedOver()
    {
        byte[] without = [.. D1Page(16, 8), .. D1MmrRegion(2, D1Sample, 16, 8)];
        byte[] with = [.. D1Page(16, 8), .. D1Segment(1, 54, [0, 0, 0, 2, 0xFF, 0x00, 0x00, 0x00, 0x00, 0xFF]), .. D1MmrRegion(2, D1Sample, 16, 8)];
        var (plain, _, _) = D1Decode(without, 16, 8);
        Assert.Equal(D1Picture(D1Sample, 16), D1Picture(plain, 16));
        var (image, truncated, deviations) = D1Decode(with, 16, 8);
        Assert.Equal(D1Picture(D1Sample, 16), D1Picture(image, 16));
        Assert.False(truncated);
        Assert.Equal(["palette"], deviations);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.7, sentences 1–3, 7–14, 15, 20–24 and 30–35; ITU-T T.88, 8.2, sentences 1–12 and 13–19; Annex J, sentences 3 and 12 —
    /// on the way a black and white scan is written (a JBIG2 image mask on the page). The data hold only what a PDF image may hold: the embedded
    /// organisation without the two-byte marker, in sequential order (D.1), no file header, no end of page or end of file segment, every segment
    /// on page 1 and in increasing order, no global segments (so no /JBIG2Globals), the page information first with a known height, no colour
    /// palette and every colour extension flag 0, every region combined with the page operator when the page does not say it overrides it. Read
    /// back through the filter, the mask paints the scanned ink pixel for pixel (lossless, as Annex J leaves open and a scan needs).
    /// </summary>
    [Fact]
    public void D1ScanPage_BlackAndWhite_Jbig2MaskAsPdfAllowsAndReadBackPixelForPixel()
    {
        const int width = 37, height = 23;
        var ink = D1Bitmap(width, height, (x, y) => (x * 3 + y * 5) % 7 == 0 || x == 0 || y == height - 1 || x > 30 && y < 4);
        var pixels = ink.Select(b => b ? (byte)0 : (byte)255).ToArray();
        using var doc = ScanPdf.Build([new ScannedImage(width, height, 1, 300, pixels, BlackWhite: true)]);
        var xobjects = doc.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!;
        var masks = xobjects.Keys.Select(k => xobjects.Get(k)).OfType<PdfStream>()
            .Where(s => s.Dictionary.GetName(PdfName.Filter)?.Value == "JBIG2Decode").ToList();
        var mask = Assert.Single(masks);
        var dict = mask.Dictionary;
        Assert.True(dict.GetBoolean(PdfName.Get("ImageMask")));
        Assert.Equal(1, dict.GetInteger(PdfName.Get("BitsPerComponent")) ?? 1);
        Assert.Equal((width, height), ((int)dict.GetInteger(PdfName.Get("Width"))!, (int)dict.GetInteger(PdfName.Get("Height"))!));
        Assert.Null(dict.GetRaw(PdfName.DecodeParms));

        var data = doc.GetRawStreamData(mask);
        Assert.False(data.AsSpan().StartsWith(new byte[] { 0x97, 0x4A, 0x42, 0x32, 0x0D, 0x0A, 0x1A, 0x0A }), "Dateikopf");
        Assert.False(data.AsSpan().StartsWith(new byte[] { 0xFF, 0xAA }), "Marke am Anfang");
        Assert.False(data.AsSpan().EndsWith(new byte[] { 0xFF, 0xAB }), "Marke am Ende");
        var segments = D1Segments(data);
        Assert.NotEmpty(segments);
        Assert.All(segments, s => Assert.Equal(1, s.Page));
        Assert.DoesNotContain(segments, s => s.Type is 49 or 51 or 54);
        Assert.Equal(segments.Select(s => s.Number).Order(), segments.Select(s => s.Number));
        Assert.Equal(segments.Count, segments.Select(s => s.Number).Distinct().Count());

        var page = segments[0];
        Assert.Equal(48, page.Type);
        Assert.Single(segments, s => s.Type == 48);
        Assert.Equal(width, (int)D1Read(data, page.Start, 4));
        Assert.Equal(height, (int)D1Read(data, page.Start + 4, 4));
        var pageFlags = data[page.Start + 16];
        int[] regionTypes = [4, 6, 7, 20, 22, 23, 36, 38, 39, 40, 42, 43];
        var regions = segments.Where(s => regionTypes.Contains(s.Type)).ToList();
        Assert.NotEmpty(regions);
        foreach (var region in regions)
        {
            var flags = data[region.Start + 16];
            Assert.Equal(0, flags & 0x08);   // colour extension flag
            if ((pageFlags & 0x40) == 0) Assert.Equal((pageFlags >> 3) & 3, flags & 7);
            Assert.True(D1Read(data, region.Start + 8, 4) + D1Read(data, region.Start, 4) <= width);
            Assert.True(D1Read(data, region.Start + 12, 4) + D1Read(data, region.Start + 4, 4) <= height);
        }

        Assert.Equal(D1Picture(ink, width), D1Picture(D1Painted(mask, doc), width));
        Assert.Empty(doc.Problems);
    }

    private static long D1Read(byte[] data, int at, int size)
    {
        long v = 0;
        for (var i = 0; i < size; i++) v = v << 8 | data[at + i];
        return v;
    }

    /// <summary>
    /// ISO 32000-2, 7.4.7, sentences 15 and 20–24 (the part about the two-byte marker; the part about a segment of another page is
    /// Jbig2DeviationTests.SegmentOfAnotherPage_IsReadAndReported): ITU-T T.88, D.3 suggests the bytes FF AA in front of and FF AB behind the
    /// data of an embedded stream, and in a PDF image they are not to be present. When they are, they are passed over: the image is the image
    /// without the marker, undamaged, the marker noted (S-A A319; docs/FEHLERGEDAECHTNIS.md, No. 1496).
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void D1TwoByteMarker_AroundTheSegments_PassedOver(bool before, bool after)
    {
        byte[] segments = [.. D1Page(16, 8), .. D1MmrRegion(1, D1Sample, 16, 8)];
        var start = before ? new byte[] { 0xFF, 0xAA } : Array.Empty<byte>();
        var end = after ? new byte[] { 0xFF, 0xAB } : Array.Empty<byte>();
        byte[] data = [.. start, .. segments, .. end];
        var (image, truncated, deviations) = D1Decode(data, 16, 8);
        Assert.False(truncated);
        Assert.Equal(["marker"], deviations);
        Assert.Equal(D1Picture(D1Sample, 16), D1Picture(image, 16));
    }

    /// <summary>
    /// ISO 32000-2, 7.4.7, sentences 16 and 25–29: the global segments of an image lie in the stream /JBIG2Globals names. When that stream cannot
    /// be decoded (its Flate data break at once), the image is drawn from the data of its own stream as far as they go — here they hold the whole
    /// page — and the document reports a damaged stream. A copy keeps both streams as they are stored.
    /// </summary>
    [Fact]
    public void D1GlobalsThatCannotBeDecoded_TheImageStreamIsDrawnAndReported()
    {
        byte[] image = [.. D1Page(16, 8), .. D1MmrRegion(1, D1Sample, 16, 8)];
        byte[] broken = [0x78, 0x9C, 0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x13, 0x37];
        var file = D1PageWithImage("/Width 16 /Height 8 /ImageMask true /BitsPerComponent 1 /Filter /JBIG2Decode /DecodeParms << /JBIG2Globals 6 0 R >>",
            image, $"<< /Filter /FlateDecode /Length {broken.Length} >>\nstream\n{Encoding.Latin1.GetString(broken)}\nendstream");
        using (var doc = PdfDocument.Open(file))
        {
            Assert.Equal(D1Picture(D1Sample, 16), D1Picture(D1Painted(D1ImageOf(doc), doc), 16));
            Assert.Contains(D1DamagedNotice, doc.Problems);

            using var output = new MemoryStream();
            PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions());
            using var copy = PdfDocument.Open(output.ToArray());
            var copied = D1ImageOf(copy);
            Assert.Equal(image, copy.GetRawStreamData(copied));
            var globals = copied.Dictionary.GetDictionary(PdfName.DecodeParms)?.GetStream(PdfName.Get("JBIG2Globals"));
            Assert.NotNull(globals);
            Assert.Equal(broken, copy.GetRawStreamData(globals));
        }
    }

    // ------------------------------------------------------------ ITU-T T.88, 8.2: page image composition

    /// <summary>
    /// ITU-T T.88, 8.2, sentences 25–34: the page buffer is filled with the default pixel value (step 3), and an immediate direct region is
    /// combined with it with the region's operator (step 5 a). A page of default pixel 1 without regions is black; with a region at (4, 2) it is
    /// black outside the region, and inside the region each pixel is the page pixel 1 combined with the region pixel by OR, AND, XOR, XNOR or
    /// REPLACE (the page says it overrides its own operator OR).
    /// </summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void D1BlackDefaultPixel_PageFilledAndRegionCombinedWithItsOperator(int op)
    {
        const int width = 16, height = 8, rw = 8, rh = 4, rx = 4, ry = 2;
        var region = D1Bitmap(rw, rh, (x, y) => x % 3 == 0 || y == 1);
        var flags = 0x04 | (op > 0 ? 0x40 : 0);
        byte[] data = op < 0 ? D1Page(width, height, flags) : [.. D1Page(width, height, flags), .. D1MmrRegion(1, region, rw, rh, rx, ry, op)];
        var expected = D1Bitmap(width, height, (x, y) =>
        {
            if (op < 0 || x < rx || y < ry || x >= rx + rw || y >= ry + rh) return true;
            var b = region[(y - ry) * rw + x - rx];
            return op switch { 0 => true, 1 => b, 2 => !b, 3 => b, _ => b };
        });
        var (image, truncated, deviations) = D1Decode(data, width, height);
        Assert.Equal(D1Picture(expected, width), D1Picture(image, width));
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    /// <summary>
    /// ITU-T T.88, 8.2, sentences 35–38: an immediate refinement region that refers to no other segment refines the part of the page buffer it
    /// names and replaces that part with the refined version (step 5 c; its operator is REPLACE, 7.4.7.5 step 1). On a page of default pixel 1
    /// the reference is black; the refined bitmap has white pixels, and they are white on the page afterwards — the rest of the page stays black.
    /// </summary>
    [Fact]
    public void D1RefinementOfTheBlackPage_ReplacesItsPart()
    {
        const int width = 16, height = 8, rw = 8, rh = 4, rx = 5, ry = 3;
        var target = D1Bitmap(rw, rh, (x, y) => (x + y) % 3 != 0);
        var reference = D1Bitmap(rw, rh, (_, _) => true);
        byte[] refinement = [.. D1RegionInfo(rw, rh, rx, ry, 4), 0x01, .. D1RefineTemplate1(target, reference, rw, rh)];
        byte[] data = [.. D1Page(width, height, 0x04 | 0x02 | 0x40), .. D1Segment(1, 42, refinement)];
        var expected = D1Bitmap(width, height, (x, y) =>
            x < rx || y < ry || x >= rx + rw || y >= ry + rh || target[(y - ry) * rw + x - rx]);
        var (image, truncated, deviations) = D1Decode(data, width, height);
        Assert.Equal(D1Picture(expected, width), D1Picture(image, width));
        Assert.False(truncated);
        Assert.Empty(deviations);
    }
}
