using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Filters.Jpeg;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using W = PdfKnead.Tests.Pdf.TestJpegWriter;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list e3: ITU-T T.81, B.2.1 to B.2.5 — the structure of the interchange format, the frame and scan headers, the
/// table segments, DRI and DNL — written from the sentences of the standard. The images come from crafted segments or from the test writer
/// (<see cref="TestJpegWriter"/>); the codec of the graphics library stands for what PDF-Knead writes (<see cref="E2CodecJpegs"/>).
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    private static byte[] E3Segment(byte marker, params byte[] payload) =>
        [0xFF, marker, (byte)((payload.Length + 2) >> 8), (byte)(payload.Length + 2), .. payload];

    private static readonly byte[] E3Dqt = E3Segment(0xDB, [0, .. Enumerable.Repeat((byte)1, 64)]);

    /// <summary>A DC and an AC table with one code of length 1 each (symbol 0: DC difference 0, AC end of block): every block takes two 0-bits.</summary>
    private static readonly byte[] E3Dht = E3Segment(0xC4, [0x00, 1, .. new byte[15], 0, 0x10, 1, .. new byte[15], 0]);

    /// <summary>A frame header with one component (identifier 1, 1 × 1, table 0), or with the given identifiers.</summary>
    private static byte[] E3Sof(byte marker, int width, int height, params byte[] ids)
    {
        if (ids.Length == 0) ids = [1];
        return E3Segment(marker, [8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, (byte)ids.Length,
            .. ids.SelectMany(id => new byte[] { id, 0x11, 0 })]);
    }

    /// <summary>A scan header naming the given components with tables 0, Ss 0, Se 63, Ah = Al = 0.</summary>
    private static byte[] E3Sos(params byte[] ids) => E3Segment(0xDA, [(byte)ids.Length, .. ids.SelectMany(id => new byte[] { id, 0x00 }), 0, 63, 0]);

    private static byte[] E3Jpeg(params byte[][] parts) => [0xFF, 0xD8, .. parts.SelectMany(p => p), 0xFF, 0xD9];

    /// <summary>The positions of the SOS markers of a JPEG (none can stand in entropy-coded data: a X'FF' there is followed by 0 or RSTm).</summary>
    private static List<int> E3ScanStarts(byte[] jpeg)
    {
        var list = new List<int>();
        for (var at = jpeg.AsSpan().IndexOf([(byte)0xFF, (byte)0xDA]); at >= 0;)
        {
            list.Add(at);
            var next = jpeg.AsSpan(at + 2).IndexOf([(byte)0xFF, (byte)0xDA]);
            at = next < 0 ? -1 : at + 2 + next;
        }
        return list;
    }

    /// <summary>Whether the 8 × 8 block at (<paramref name="bx"/>, <paramref name="by"/>) of a grey image is grey (128) throughout.</summary>
    private static bool E3GreyBlock(JpegImage image, int bx, int by)
    {
        for (var y = by * 8; y < Math.Min(image.Height, by * 8 + 8); y++)
            for (var x = bx * 8; x < Math.Min(image.Width, bx * 8 + 8); x++)
                if (image.Samples[y * image.Width + x] != 128) return false;
        return true;
    }

    private static readonly Dictionary<(int Class, int Destination), (byte[] Counts, byte[] Symbols)> E3FlatTables = new()
    {
        [(0, 0)] = W.Flat(false), [(0, 1)] = W.Flat(false), [(1, 0)] = W.Flat(true), [(1, 1)] = W.Flat(true),
    };

    // ------------------------------------------------------------ B.2.1

    /// <summary>
    /// ITU-T T.81, B.2.1, sentences 30–31: the interchange format begins with SOI, holds one frame and ends with EOI; a frame begins with its
    /// frame header and holds one or more scans. A second frame header after the first scan, data without frame header, a frame without a
    /// scan, a scan header before the frame header and data without SOI are each refused by the decoder; the same parts in the right order
    /// decode.
    /// </summary>
    [Fact]
    public void E3InterchangeFormat_OneFrameWithScans_OtherwiseRefused()
    {
        var valid = E3Jpeg(E3Dqt, E3Sof(0xC0, 16, 8), E3Dht, E3Sos(1), [0x00]);
        Assert.False(JpegDecoder.Decode(valid).Damaged);
        Assert.Throws<JpegException>(() => JpegDecoder.Decode(E3Jpeg(E3Dqt, E3Sof(0xC0, 16, 8), E3Dht, E3Sos(1), [0x00], E3Sof(0xC0, 16, 8), E3Sos(1), [0x00])));
        Assert.Throws<JpegException>(() => JpegDecoder.Decode(E3Jpeg(E3Dqt, E3Dht)));
        Assert.Throws<JpegException>(() => JpegDecoder.Decode(E3Jpeg(E3Dqt, E3Sof(0xC0, 16, 8), E3Dht)));
        Assert.Throws<JpegException>(() => JpegDecoder.Decode(E3Jpeg(E3Dqt, E3Dht, E3Sos(1), [0x00], E3Sof(0xC0, 16, 8))));
        Assert.Throws<JpegException>(() => JpegDecoder.Decode(valid[2..]));
    }

    /// <summary>
    /// ITU-T T.81, B.2.1, sentences 32, 39 and 46 (with E.1.3, sentence 2): table-specification and miscellaneous marker segments may precede
    /// the frame header and every scan header — so metadata can also stand before a later scan of a progressive JPEG. „Bereinigen:
    /// Metadaten“ removes a comment (COM) and an Exif segment (APP1) before the second scan as it removes them before the first: the cleaned
    /// JPEG is byte for byte the image without them, both where the cleaning works on the data and in a saved document.
    /// </summary>
    [Fact]
    public void E3MetadataBeforeALaterScan_RemovedByCleanup()
    {
        var comps = W.Components(24, 16, 1, 1, 1, E1Quant);
        W.Scan[] scans = [new([0], 0, 0, 0, 0), new([0], 1, 63, 0, 0)];
        byte[] metadata = [.. E3Segment(0xFE, [.. "E3KOMMENTARGEHEIM"u8]), .. E3Segment(0xE1, [.. "Exif\0\0"u8, .. "E3KAMERAGEHEIM"u8])];
        var plain = W.Huffman(24, 16, comps, [E1Quant[0]], scans, 0xC2, index => index == 0 ? E3FlatTables : null);
        var withMetadata = W.Huffman(24, 16, comps, [E1Quant[0]], scans, 0xC2, index => index == 0 ? E3FlatTables : null, index => index == 1 ? metadata : null);
        Assert.Equal(JpegDecoder.Decode(plain).Samples, JpegDecoder.Decode(withMetadata).Samples);

        Assert.Equal(plain, ObjectMetadata.Jpeg(withMetadata));

        var image = new PdfStream(TestPdf.Dict(("Type", TestPdf.N("XObject")), ("Subtype", TestPdf.N("Image")), ("Width", PdfInteger.Of(24)),
            ("Height", PdfInteger.Of(16)), ("BitsPerComponent", PdfInteger.Of(8)), ("ColorSpace", TestPdf.N("DeviceGray")),
            ("Filter", TestPdf.N("DCTDecode"))), withMetadata);
        using var doc = PdfDocument.Open(ImageInfoTests.OnePage("q 24 0 0 16 100 100 cm /Im Do Q", ("Im", image)));
        using var output = new MemoryStream();
        PdfWriter.Write(doc, output, new PdfSaveOptions { Cleanup = CleanupItems.Metadata, CompressStreams = false });
        using var saved = PdfDocument.Open(output.ToArray());
        var written = (PdfStream)saved.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im"))!;
        Assert.Equal(plain, saved.GetRawStreamData(written));
    }

    /// <summary>
    /// ITU-T T.81, B.2.1, sentence 33 (the case that a DNL segment is present): it immediately follows the first scan. An image with 0 lines in
    /// its frame header and two scans (one component each): a DNL segment right after the first scan gives the number of lines; one after the
    /// second scan is not taken — without /Height the image is refused, with it the height is that of the PDF.
    /// </summary>
    [Fact]
    public void E3DnlAfterTheSecondScan_NotTaken()
    {
        var sof = E3Sof(0xC0, 16, 0, 1, 2);
        var dnl = E3Segment(0xDC, 0, 8);
        Assert.Equal(8, JpegDecoder.Decode(E3Jpeg(E3Dqt, sof, E3Dht, E3Sos(1), [0x00], dnl, E3Sos(2), [0x00]), new JpegOptions(PdfHeight: 16)).Height);
        var late = E3Jpeg(E3Dqt, sof, E3Dht, E3Sos(1), [0x00], E3Sos(2), [0x00], dnl);
        Assert.Throws<JpegException>(() => JpegDecoder.Decode(late));
        Assert.Equal(16, JpegDecoder.Decode(late, new JpegOptions(PdfHeight: 16)).Height);
    }

    /// <summary>
    /// ITU-T T.81, B.2.1, sentences 40–42, 44 and 45: restart markers stand between the entropy-coded segments only when restart is enabled;
    /// without it a scan has one segment and no restart marker. An image coded in intervals of one MCU with its RST markers but without the DRI
    /// segment that enables them: the decoder does not take a marker as a restart — the data ends there, the blocks after it are grey (zero
    /// coefficients), and the image is reported damaged. With the DRI segment the same data decodes whole.
    /// </summary>
    [Fact]
    public void E3RestartMarkerWithoutRestartInterval_NotReadAsRestart()
    {
        var comps = W.Components(32, 8, 1, 1, 1, E1Quant);
        var withDri = W.Huffman(32, 8, comps, [E1Quant[0]], [new W.Scan([0], 0, 63, 0, 0)], 0xC0, index => index == 0 ? E3FlatTables : null,
            restartInterval: 1);
        var reference = JpegDecoder.Decode(withDri);
        Assert.False(reference.Damaged);
        var dri = withDri.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xDD, 0, 4]);
        Assert.True(dri > 0);
        byte[] withoutDri = [.. withDri[..dri], .. withDri[(dri + 6)..]];
        Assert.True(withoutDri.AsSpan().IndexOf([(byte)0xFF, (byte)0xD0]) > 0);

        var image = JpegDecoder.Decode(withoutDri);
        Assert.True(image.Damaged);
        for (var y = 0; y < 8; y++)   // the first interval is read
            Assert.Equal(reference.Samples.AsSpan(y * 32, 8).ToArray(), image.Samples.AsSpan(y * 32, 8).ToArray());
        for (var bx = 1; bx < 4; bx++)
        {
            Assert.False(E3GreyBlock(reference, bx, 0));
            Assert.True(E3GreyBlock(image, bx, 0), $"Block {bx}");
        }
    }

    // ------------------------------------------------------------ B.2.2, B.2.3

    /// <summary>
    /// ITU-T T.81, B.2.2, sentences 1–3 and 28–32: the frame header gives each component a unique identifier Ci, different from those before
    /// it, by which the scan headers name it. A frame header with two components both named 1 is refused; with 1 and 2 the image decodes.
    /// </summary>
    [Fact]
    public void E3FrameHeaderWithTwoEqualIdentifiers_Refused()
    {
        Assert.Throws<JpegException>(() => JpegDecoder.Decode(E3Jpeg(E3Dqt, E3Sof(0xC0, 16, 8, 1, 1), E3Dht, E3Sos(1), [0x00, 0x00])));
        Assert.Equal(2, JpegDecoder.Decode(E3Jpeg(E3Dqt, E3Sof(0xC0, 16, 8, 1, 2), E3Dht, E3Sos(1, 2), [0x00, 0x00])).Channels);
    }

    /// <summary>
    /// ITU-T T.81, B.2.3, sentences 1–3, 14–20, 23, 29 and 98T (footnote a of Table B.3): each scan component selector Csj matches one of the
    /// Ci of the frame header and differs from Cs1 … Csj−1. A scan header naming component 1 twice, and one naming a component the frame does
    /// not have, are refused; naming 1 and 2 the image decodes.
    /// </summary>
    [Fact]
    public void E3ScanHeaderNamingAComponentTwice_Refused()
    {
        var sof = E3Sof(0xC0, 16, 8, 1, 2);
        Assert.Throws<JpegException>(() => JpegDecoder.Decode(E3Jpeg(E3Dqt, sof, E3Dht, E3Sos(1, 1), [0x00, 0x00])));
        Assert.Throws<JpegException>(() => JpegDecoder.Decode(E3Jpeg(E3Dqt, sof, E3Dht, E3Sos(1, 3), [0x00, 0x00])));
        Assert.False(JpegDecoder.Decode(E3Jpeg(E3Dqt, sof, E3Dht, E3Sos(1, 2), [0x00, 0x00])).Damaged);
    }

    /// <summary>
    /// ITU-T T.81, B.2.3, sentences 36, 37, 39, 40, 43, 44, 47 and 48: for the sequential DCT processes Ss is 0, Se 63, Ah 0 (as in the first
    /// scan of each band) and Al 0. Every JPEG of the codec (compressing and cropping write through it) has a sequential frame header (SOF0)
    /// and in every scan header Ss 0, Se 63, Ah 0, Al 0.
    /// </summary>
    [Fact]
    public void E3CodecScanHeader_SequentialValues()
    {
        foreach (var (name, jpeg) in E2CodecJpegs())
        {
            var segments = E2Segments(jpeg);
            Assert.Contains(segments, s => s.Marker == 0xC0);
            Assert.DoesNotContain(segments, s => s.Marker is 0xC2 or 0xC9 or 0xCA);
            foreach (var (_, scan) in segments.Where(s => s.Marker == 0xDA))
            {
                var at = 1 + 2 * scan[0];
                Assert.True((scan[at], scan[at + 1], scan[at + 2] >> 4, scan[at + 2] & 15) == (0, 63, 0, 0), name);
            }
        }
    }

    // ------------------------------------------------------------ B.2.4

    /// <summary>
    /// ITU-T T.81, B.2.4, sentences 3 and 4 (the case of a table specification given again): it replaces the one before for its destination
    /// and is used in the remaining scans. A progressive arithmetic image (DC scan, then the AC band 1–63) whose AC scan was coded with Kx = 2:
    /// with a DAC segment for AC table 0 with Kx = 2 between the scans it decodes to the samples of the same coefficients coded throughout
    /// with the defaults, nothing reported; without that DAC segment (Kx = 5 of the defaults) the same data does not.
    /// </summary>
    [Fact]
    public void E3ConditioningRedefinedBetweenArithmeticScans_AppliesFromTheNextScan()
    {
        var comps = W.Components(40, 24, 1, 1, 1, E1Quant);
        W.Scan[] scans = [new([0], 0, 0, 0, 0), new([0], 1, 63, 0, 0)];
        var defaults = W.Write(40, 24, comps, [E1Quant[0]], scans);
        var kx2 = W.Write(40, 24, comps, [E1Quant[0]], scans, conditioning: new W.Conditioning([(0, 1)], [2]));
        var reference = JpegDecoder.Decode(defaults);
        Assert.False(reference.Damaged);
        int a = E3ScanStarts(defaults)[1], b = E3ScanStarts(kx2)[1];
        var spliced = JpegDecoder.Decode([.. defaults[..a], .. E3Segment(0xCC, 0x10, 2), .. kx2[b..]]);
        Assert.False(spliced.Damaged);
        Assert.Equal(reference.Samples, spliced.Samples);
        var unconditioned = JpegDecoder.Decode([.. defaults[..a], .. kx2[b..]]);
        Assert.True(unconditioned.Damaged || !unconditioned.Samples.SequenceEqual(reference.Samples));
    }

    /// <summary>
    /// ITU-T T.81, B.2.4.1, sentences 15–17 and 46: Pq is 0 (8-bit Qk) for a sample precision of 8 bits; an 8-bit DCT process uses no 16-bit
    /// table. Every DQT segment of every JPEG of the codec gives its tables with Pq 0, Tq 0–3 and 64 values Qk of 1–255 (Table B.4), and the
    /// frame header has a precision of 8 bits.
    /// </summary>
    [Fact]
    public void E3CodecQuantisationTables_EightBitPrecision()
    {
        foreach (var (name, jpeg) in E2CodecJpegs())
        {
            var segments = E2Segments(jpeg);
            Assert.Equal(8, segments.Single(s => s.Marker == 0xC0).Content[0]);
            var tables = 0;
            foreach (var (_, dqt) in segments.Where(s => s.Marker == 0xDB))
                for (var at = 0; at < dqt.Length; at += 65)
                {
                    Assert.True(dqt[at] >> 4 == 0, $"{name}: Pq {dqt[at] >> 4}");
                    Assert.InRange(dqt[at] & 15, 0, 3);
                    Assert.True(at + 65 <= dqt.Length, name);
                    Assert.All(dqt[(at + 1)..(at + 65)], q => Assert.InRange(q, 1, 255));
                    tables++;
                }
            Assert.True(tables >= 1, name);
        }
    }

    /// <summary>
    /// ITU-T T.81, B.2.4.4, sentences 1, 2 and 10–17: a DRI segment with Ri not 0 enables restart intervals for the following scans, one with
    /// Ri = 0 disables them again. An image of three scans (one component each): the first coded in intervals of two MCUs after DRI with Ri = 2,
    /// then DRI with Ri = 0 and the other scans without restart markers — the same samples as the image without any restart interval, nothing
    /// reported damaged.
    /// </summary>
    [Fact]
    public void E3RestartIntervalDisabledBetweenScans_LaterScansWithoutMarkers()
    {
        var comps = W.Components(40, 24, 3, 1, 1, E1Quant);
        W.Scan[] scans = [new([0], 0, 63, 0, 0), new([1], 0, 63, 0, 0), new([2], 0, 63, 0, 0)];
        var plain = W.Huffman(40, 24, comps, E1Quant, scans, 0xC0, index => index == 0 ? E3FlatTables : null);
        var restarts = W.Huffman(40, 24, comps, E1Quant, scans, 0xC0, index => index == 0 ? E3FlatTables : null, restartInterval: 2);
        var reference = JpegDecoder.Decode(plain);
        Assert.False(reference.Damaged);
        int a = E3ScanStarts(restarts)[1], b = E3ScanStarts(plain)[1];
        Assert.True(restarts.AsSpan(0, a).IndexOf([(byte)0xFF, (byte)0xD0]) > 0);
        var image = JpegDecoder.Decode([.. restarts[..a], .. E3Segment(0xDD, 0, 0), .. plain[b..]]);
        Assert.False(image.Damaged);
        Assert.Equal(reference.Samples, image.Samples);
    }

    /// <summary>
    /// ITU-T T.81, B.2.4.4, sentences 3–9 and 18T–27T (Figure B.9, Table B.7): the DRI segment has Lr = 4 and a 16-bit Ri. A DRI segment with
    /// Lr = 3 (one byte of Ri) is refused; with Lr = 4 the image decodes.
    /// </summary>
    [Fact]
    public void E3RestartIntervalSegmentOfLengthThree_Refused()
    {
        Assert.Throws<JpegException>(() => JpegDecoder.Decode(E3Jpeg(E3Dqt, E3Segment(0xDD, 0), E3Sof(0xC0, 16, 8), E3Dht, E3Sos(1), [0x00])));
        Assert.False(JpegDecoder.Decode(E3Jpeg(E3Dqt, E3Segment(0xDD, 0, 0), E3Sof(0xC0, 16, 8), E3Dht, E3Sos(1), [0x00])).Damaged);
    }

    // ------------------------------------------------------------ B.2.5

    /// <summary>
    /// ITU-T T.81, B.2.5, sentences 1–6, 14–16 and 31T (the case of a DNL segment where the frame header has a number): the DNL segment defines
    /// or redefines the number of lines Y of the frame header at the end of the first scan, consistent with the MCU rows coded. A grey image of
    /// 8 lines whose frame header says 16, with a DNL segment of 8 lines after its scan: the decoder takes 8 lines — the samples of the image
    /// with 8 in its frame header, nothing reported damaged.
    /// </summary>
    [Fact]
    public void E3DnlRedefiningTheLinesOfTheHeader_Taken()
    {
        var comps = W.Components(24, 8, 1, 1, 1, E1Quant);
        var jpeg = W.Baseline(24, 8, comps, E1Quant, withTables: true);
        var reference = JpegDecoder.Decode(jpeg);
        var sof = E1Segments(jpeg).Single(s => s.Marker == 0xC0).Start;
        var redefined = (byte[])[.. jpeg[..^2], .. E3Segment(0xDC, 0, 8), 0xFF, 0xD9];
        (redefined[sof + 5], redefined[sof + 6]) = (0, 16);
        var image = JpegDecoder.Decode(redefined);
        Assert.Equal((24, 8), (image.Width, image.Height));
        Assert.False(image.Damaged);
        Assert.Equal(reference.Samples, image.Samples);
    }

    /// <summary>
    /// ITU-T T.81, B.2.5, sentences 17T–30T (Table B.10): Ld is 4 and NL 1–65 535. With 0 lines in the frame header, a DNL segment of length 6
    /// (saying 16 lines) and one saying 0 lines are not taken: the height is the /Height of the PDF (8, S-A A15).
    /// </summary>
    [Fact]
    public void E3DnlOfAnotherLengthOrOfZeroLines_HeightFromThePdf()
    {
        foreach (var dnl in new[] { E3Segment(0xDC, 0, 16, 0, 0), E3Segment(0xDC, 0, 0) })
        {
            var image = JpegDecoder.Decode(E3Jpeg(E3Dqt, E3Sof(0xC0, 16, 0), E3Dht, E3Sos(1), [0x00], dnl), new JpegOptions(PdfHeight: 8));
            Assert.Equal((16, 8), (image.Width, image.Height));
        }
    }

    /// <summary>
    /// ITU-T T.81, B.2.4.3 (Table B.6): La = 2 + 2 × n, so a DAC segment of odd length has a single byte at its end. It is read over, the
    /// conditioning before it taken (here the default values L 0, U 1 of DC table 0), and the image is reported as damaged (S-A A119;
    /// docs/FEHLERGEDAECHTNIS.md, No. 1521).
    /// </summary>
    [Fact]
    public void E3ConditioningOfOddLength_ReadAndReportedDamaged()
    {
        var quant = new[] { W.Quant(4) };
        var comps = W.Components(32, 32, 1, 1, 1, quant);
        var reference = JpegDecoder.Decode(W.Write(32, 32, comps, quant));
        var image = JpegDecoder.Decode(W.Write(32, 32, comps, quant, beforeScan: i => i == 0 ? [0xFF, 0xCC, 0x00, 0x05, 0x00, 0x10, 0x05] : null));
        Assert.False(reference.Damaged);
        Assert.True(image.Damaged);
        Assert.Equal(reference.Samples, image.Samples);
    }

    /// <summary>
    /// ITU-T T.81, B.2.1 (one SOI starts the image) and B.2.4.4, sentence 15 (SOI disables restart intervals): a second SOI among the segments
    /// is passed over, the image read on and reported as damaged (S-A A328) — a restart interval defined before it no longer holds, so an image
    /// coded without restart markers behind it keeps its samples. Behind the EOI of table-specification data (B.5) the SOI starts the image
    /// in the abbreviated format: whole, and their restart interval ends there too. A restart marker between segments changes nothing and is
    /// passed over without a report: some encoders end the last interval with one (docs/FEHLERGEDAECHTNIS.md, No. 1521).
    /// </summary>
    [Fact]
    public void E3SecondStartOfImage_ReadOnAndReportedDamaged()
    {
        var quant = new[] { W.Quant(4) };
        var comps = W.Components(32, 32, 1, 1, 1, quant);
        var jpeg = W.Baseline(32, 32, comps, quant, withTables: true);
        var reference = JpegDecoder.Decode(jpeg);
        Assert.False(reference.Damaged);

        var twice = JpegDecoder.Decode([0xFF, 0xD8, 0xFF, 0xD8, .. jpeg[2..]]);
        Assert.True(twice.Damaged);
        Assert.Equal(reference.Samples, twice.Samples);

        var afterAnInterval = JpegDecoder.Decode([0xFF, 0xD8, 0xFF, 0xDD, 0x00, 0x04, 0x00, 0x01, 0xFF, 0xD8, .. jpeg[2..]]);
        Assert.True(afterAnInterval.Damaged);
        Assert.Equal(reference.Samples, afterAnInterval.Samples);

        // behind the EOI of table-specification data the SOI starts the image (ITU-T T.81, B.5) and ends their restart interval
        var afterTables = JpegDecoder.Decode([0xFF, 0xD8, 0xFF, 0xDD, 0x00, 0x04, 0x00, 0x01, 0xFF, 0xD9, .. jpeg]);
        Assert.False(afterTables.Damaged);
        Assert.Equal(reference.Samples, afterTables.Samples);
        Assert.True(JpegDecoder.Decode([0xFF, 0xD8, 0xFF, 0xD9, 0xFF, 0xD8, .. jpeg]).Damaged);

        var sos = jpeg.AsSpan().IndexOf([(byte)0xFF, (byte)0xDA]);
        var restartBetween = JpegDecoder.Decode([.. jpeg[..sos], 0xFF, 0xD0, .. jpeg[sos..]]);
        Assert.False(restartBetween.Damaged);
        Assert.Equal(reference.Samples, restartBetween.Samples);
    }

    // ------------------------------------------------------------ the lines of a DNL segment outside the decoder (No. 1523)

    /// <summary>A grey image of 24 × 8 with its tables, the decoder's reading of it, and the positions of its frame and scan headers.</summary>
    private static (byte[] Jpeg, JpegImage Reference, int Sof, int Sos) E3EightLines()
    {
        var jpeg = W.Baseline(24, 8, W.Components(24, 8, 1, 1, 1, E1Quant), E1Quant, withTables: true);
        var segments = E1Segments(jpeg);
        return (jpeg, JpegDecoder.Decode(jpeg), segments.Single(s => s.Marker == 0xC0).Start, segments.Single(s => s.Marker == 0xDA).Start);
    }

    /// <summary>
    /// The image with <paramref name="header"/> lines in its frame header and a DNL segment of <paramref name="dnl"/> lines after its scan.
    /// </summary>
    private static byte[] E3WithDnl(byte[] jpeg, int sof, int header, int? dnl)
    {
        byte[] result = dnl is { } n ? [.. jpeg[..^2], .. E3Segment(0xDC, (byte)(n >> 8), (byte)n), 0xFF, 0xD9] : [.. jpeg];
        (result[sof + 5], result[sof + 6]) = ((byte)(header >> 8), (byte)header);
        return result;
    }

    /// <summary>
    /// ITU-T T.81, B.2.5 (the DNL segment after the first scan) with S-A A101 and B.2.4.4: on the way to the first scan, bytes between segments
    /// are passed over to the next marker, and TEM and RSTm stand alone without a length. An image of 8 lines with 0 in its frame header and a DNL
    /// segment of 8 lines, with two bytes, a TEM or an RST0 before its scan header: the decoder finds the DNL segment and takes 8 lines (without
    /// a /Height it has no other) — the samples of the image; the frame information says 8 lines too.
    /// </summary>
    [Theory]
    [InlineData(new byte[] { 0x12, 0x34 })]
    [InlineData(new byte[] { 0xFF, 0x01 })]
    [InlineData(new byte[] { 0xFF, 0xD0 })]
    public void E3DnlBehindBytesOrAStandaloneMarkerBeforeTheScan_Found(byte[] before)
    {
        var (jpeg, reference, sof, sos) = E3EightLines();
        var zero = E3WithDnl(jpeg, sof, 0, 8);
        byte[] data = [.. zero[..sos], .. before, .. zero[sos..]];
        Assert.Equal(8, JpegDecoder.ReadFrame(data)!.Value.Height);
        var image = JpegDecoder.Decode(data);
        Assert.Equal((24, 8), (image.Width, image.Height));
        Assert.Equal(reference.Samples, image.Samples);
    }

    /// <summary>
    /// ITU-T T.81, B.2.5, sentences 3 and 4 (the DNL segment defines or redefines the number of lines) for the copy of a JPEG that another program
    /// reads: the export writes the number of lines the decoder takes into the frame header and leaves the DNL segment out, so that the file shows
    /// what the display shows — 8 lines from a DNL segment behind a header of 16, behind a placeholder of 65,535 where the PDF says 16, and behind
    /// a header of 0 where the /Height is unknown. A header that already holds the number the decoder takes stays as it is, with or without a DNL
    /// segment that repeats it.
    /// </summary>
    [Theory]
    [InlineData(16, 8, 16)]
    [InlineData(0xFFFF, 8, 16)]
    [InlineData(0, 8, 0)]
    public void E3ExportOfAJpeg_TheLinesTheDecoderTakesInTheHeader(int header, int dnl, int pdfHeight)
    {
        var (jpeg, reference, sof, _) = E3EightLines();
        var exported = JpegHeader.Prepare(E3WithDnl(jpeg, sof, header, dnl), null, pdfHeight);
        Assert.Equal(8, exported[sof + 5] << 8 | exported[sof + 6]);
        Assert.DoesNotContain(E2Segments(exported), s => s.Marker == 0xDC);
        Assert.Equal(reference.Samples, JpegDecoder.Decode(exported).Samples);
        foreach (var same in new[] { E3WithDnl(jpeg, sof, 8, 8), E3WithDnl(jpeg, sof, 8, null) })
            Assert.Same(same, JpegHeader.Prepare(same, null, pdfHeight));
    }

    /// <summary>
    /// The image information reads the header as the decoder does: the number of lines of a DNL segment (ITU-T T.81, B.2.5; behind 0 and behind
    /// 16 in the frame header), bytes before the start marker (S-A A14), bytes between segments (S-A A101), and table-specification data with
    /// its own EOI before the image in the abbreviated format (B.5) — each time 24 × 8.
    /// </summary>
    [Fact]
    public void E3ImageInfoOfAJpeg_SizeAsTheDecoderReadsIt()
    {
        var (jpeg, _, sof, _) = E3EightLines();
        var dqt = E1Segments(jpeg).First(s => s.Marker == 0xDB);
        foreach (var data in new[]
        {
            E3WithDnl(jpeg, sof, 0, 8),
            E3WithDnl(jpeg, sof, 16, 8),
            [0x0D, 0x0A, 0x25, 0x00, 0x20, .. jpeg],
            [.. jpeg[..sof], 0x12, 0x34, .. jpeg[sof..]],
            [0xFF, 0xD8, .. jpeg[dqt.Start..dqt.End], 0xFF, 0xD9, .. jpeg],
        })
        {
            var image = JpegDecoder.Decode(data);
            Assert.Equal((24, 8), (image.Width, image.Height));
            Assert.Equal((24, 8), Core.Imaging.ImageMetadata.FromJpeg(data)!.Size);
        }
    }

    /// <summary>
    /// ITU-T T.81, B.2.3 (Table B.3: Tdj and Taj name one of four tables) for the count of rows while a scanner sends a page: a scan header whose
    /// selector names table 4 gives no count, as the decoder refuses it; with table 0 the rows of the image are counted.
    /// </summary>
    [Theory]
    [InlineData(0x40)]
    [InlineData(0x04)]
    public void E3RowCountWithATableSelectorPastThree_NoCount(byte selectors)
    {
        var (jpeg, _, _, sos) = E3EightLines();
        Assert.Equal((8, 8), JpegLines.Count(jpeg, jpeg.Length));
        var wrong = (byte[])jpeg.Clone();
        wrong[sos + 6] = selectors;
        Assert.Null(JpegLines.Count(wrong, wrong.Length));
        Assert.Throws<JpegException>(() => JpegDecoder.Decode(wrong));
    }
}
