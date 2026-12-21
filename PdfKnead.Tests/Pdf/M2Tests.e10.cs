using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters.Jpeg;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Rendering;
using Xunit;
using static PdfKnead.Tests.Pdf.TestPdf;

namespace PdfKnead.Tests.Pdf;

// M2, Adobe TN 5116 (package e10): which images the compressor gives to DCT, what the raster ways write, the colour transform of one and
// two components, and the upsampling of Table 2; each test is written from the sentences it names.
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ Adobe TN 5116, 2

    /// <summary>
    /// Adobe TN 5116, 2, sentences 1–9: the DCT filters take 8-bit samples; samples of 2 or 4 bits cannot be used directly and 12 bits and
    /// more have to be reduced to 8 first. Images of a smooth colour photo with 2, 4 and 16 bits per component, compressed lossily with the
    /// encoder of the graphics library at hand, are not written as DCTDecode: they keep their depth and every sample. The same photo with 8
    /// bits becomes DCTDecode, so the compressor would have chosen JPEG.
    /// </summary>
    [Fact]
    public void E10_SamplesOfTwoFourOrSixteenBits_NotWrittenAsDct()
    {
        const int w = 600, h = 400;
        foreach (var bpc in new[] { 2, 4, 16, 8 })
        {
            var max = (1 << bpc) - 1;
            var rowBytes = (w * 3 * bpc + 7) / 8;
            var raw = new byte[rowBytes * h];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    for (var c = 0; c < 3; c++)
                    {
                        var v = (int)Math.Round(max * (0.5 + 0.45 * Math.Sin(x / (37.0 + c * 5)) * Math.Cos(y / 23.0)));
                        var bit = (long)(x * 3 + c) * bpc;
                        if (bpc == 16)
                        {
                            raw[y * rowBytes + bit / 8] = (byte)(v >> 8);
                            raw[y * rowBytes + bit / 8 + 1] = (byte)v;
                        }
                        else if (bpc == 8) raw[y * rowBytes + bit / 8] = (byte)v;
                        else raw[y * rowBytes + bit / 8] |= (byte)(v << (8 - bpc - (int)(bit % 8)));
                    }
            var pdf = new TestPdf();
            var image = FlateStream(raw, Dict(("Type", N("XObject")), ("Subtype", N("Image")), ("Width", PdfInteger.Of(w)), ("Height", PdfInteger.Of(h)),
                ("BitsPerComponent", PdfInteger.Of(bpc)), ("ColorSpace", N("DeviceRGB"))));
            var file = ImageInfoTests.OnePage("q 144 0 0 96 72 400 cm /Im Do Q", [("Im", image)], pdf);
            using var original = PdfDocument.Open(file);
            using var output = new MemoryStream();
            PdfWriter.Write(original, PageItem.From(original), output,
                new PdfSaveOptions { Compression = CompressionSettings.For(CompressionPreset.EBook), ImageCodec = SkiaImageCodec.Instance });
            using var saved = PdfDocument.Open(output.ToArray());
            var stream = (PdfStream)saved.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im"))!;
            var filters = stream.Dictionary.Get(PdfName.Filter) switch
            {
                PdfName n => [n.Value],
                PdfArray a => a.Select(f => (f as PdfName)?.Value).ToArray(),
                _ => Array.Empty<string?>(),
            };
            if (bpc == 8)
            {
                Assert.Contains("DCTDecode", filters);
                continue;
            }
            Assert.DoesNotContain("DCTDecode", filters);
            Assert.Equal(bpc, stream.Dictionary.GetInteger(PdfName.Get("BitsPerComponent")));
            Assert.Equal((w, h), ((int)stream.Dictionary.GetInteger(PdfName.Get("Width"))!, (int)stream.Dictionary.GetInteger(PdfName.Get("Height"))!));
            Assert.Equal(raw, saved.GetStreamData(stream));
        }
    }

    // ------------------------------------------------------------ Adobe TN 5116, 7

    /// <summary>
    /// Adobe TN 5116, 7, sentences 1–2 (the encoder writes a Baseline image of one frame and one scan) on the ways printing, redaction and
    /// scanning: the JPEG of a printed sheet at low resolution, of a page written as image (redaction as image) and of a scanned page, grey
    /// and colour, has an SOF0 frame header with 8-bit samples, exactly one scan, and reads with the own decoder without damage.
    /// </summary>
    [Fact]
    public void E10_PrintRedactionAndScan_BaselineWithOneScan()
    {
        string[] ways = ["Drucken (niedrige Auflösung)", "Seite als Bild (Flachlegen, Schwärzen)", "Scannen (PDF)"];
        var written = E9WrittenJpegs().Where(w => ways.Contains(w.Way)).ToList();
        Assert.Equal(ways.Order(), written.Select(w => w.Way).Distinct().Order());
        foreach (var (way, jpeg) in written)
        {
            var frame = E9Frame(jpeg) ?? throw new InvalidOperationException($"{way}: kein Bildkopf");
            Assert.True(frame.Marker == 0xC0, $"{way}: SOF{frame.Marker - 0xC0}");
            Assert.True(jpeg[frame.At + 4] == 8, $"{way}: {jpeg[frame.At + 4]} Bit");
            Assert.True(E10Scans(jpeg) == 1, $"{way}: {E10Scans(jpeg)} Scans");
            var image = JpegDecoder.Decode(jpeg);
            Assert.False(image.Damaged, $"{way}: beschädigt gelesen");
        }
    }

    /// <summary>The number of SOS markers: X'FF' X'DA' cannot stand in entropy-coded data (X'FF' is followed by X'00' or a restart there).</summary>
    private static int E10Scans(byte[] jpeg)
    {
        var count = 0;
        for (var i = 0; i + 1 < jpeg.Length; i++)
            if (jpeg[i] == 0xFF && jpeg[i + 1] == 0xDA) count++;
        return count;
    }

    // ------------------------------------------------------------ Adobe TN 5116, 12

    /// <summary>
    /// Adobe TN 5116, 12, sentences 7–9 (/ColorTransform 1 is ignored with one or two colours, not an error): JPEG files of one and of two
    /// components read with /ColorTransform 1 and with an Adobe marker of transform 1 give the same samples as without either, without an
    /// exception; and the image export puts no Adobe marker into such a file for the entry.
    /// </summary>
    [Fact]
    public void E10_ColorTransformWithOneOrTwoComponents_Ignored()
    {
        byte[][] quant = [TestJpegWriter.Quant(2), TestJpegWriter.Quant(4)];
        foreach (var count in new[] { 1, 2 })
        {
            var comps = TestJpegWriter.Components(24, 16, count, 1, 1, quant);
            var plain = TestJpegWriter.Baseline(24, 16, comps, quant, withTables: true);
            var marked = TestJpegWriter.Baseline(24, 16, comps, quant, withTables: true, adobe: 1);
            var expected = JpegDecoder.Decode(plain);
            Assert.Equal(count, expected.Channels);
            Assert.False(expected.Damaged);
            Assert.Equal(expected.Samples, JpegDecoder.Decode(plain, new JpegOptions(ColorTransform: 1)).Samples);
            Assert.Equal(expected.Samples, JpegDecoder.Decode(marked).Samples);
            Assert.Equal(expected.Samples, JpegDecoder.Decode(marked, new JpegOptions(ColorTransform: 1)).Samples);
            Assert.Same(plain, JpegHeader.Prepare(plain, Dict(("ColorTransform", PdfInteger.Of(1))), 16));
        }
    }

    // ------------------------------------------------------------ Adobe TN 5116, 15

    /// <summary>
    /// A JPEG of 8 × 8 Cb samples that vary in one direction (one AC coefficient), Y and Cr flat at 128, with Y sampled <paramref name="h"/>
    /// × <paramref name="v"/> and Cb, Cr 1 × 1; and the same Cb block without subsampling, whose blue channel is the Cb plane as the decoder
    /// gives it (blue = Y + 1.772 (Cb − 128)). Returns the blue channel of both.
    /// </summary>
    private static (int[,] Sub, int[,] Plane) E10Upsampled(int h, int v)
    {
        short[] Flat(int value)
        {
            var zz = new short[64];
            zz[0] = (short)(value - 128);
            return zz;
        }
        var cb = Flat(128);
        cb[v > 1 ? 2 : 1] = 12;                 // zig-zag 1: one cycle across, 2: one cycle down
        short[][][] Ys(int rows, int cols) => [.. Enumerable.Range(0, rows).Select(_ => Enumerable.Range(0, cols).Select(_ => Flat(128)).ToArray())];
        byte[][] quant = [[.. Enumerable.Repeat((byte)8, 64)], [.. Enumerable.Repeat((byte)8, 64)]];
        var sub = JpegDecoder.Decode(TestJpegWriter.Baseline(8 * h, 8 * v,
            [new(1, h, v, 0, 0, 0, Ys(v, h)), new(2, 1, 1, 1, 1, 1, [[cb]]), new(3, 1, 1, 1, 1, 1, [[Flat(128)]])], quant, withTables: true));
        var full = JpegDecoder.Decode(TestJpegWriter.Baseline(8, 8,
            [new(1, 1, 1, 0, 0, 0, Ys(1, 1)), new(2, 1, 1, 1, 1, 1, [[cb]]), new(3, 1, 1, 1, 1, 1, [[Flat(128)]])], quant, withTables: true));
        Assert.False(sub.Damaged || full.Damaged);
        Assert.Equal((8 * h, 8 * v), (sub.Width, sub.Height));
        var subBlue = new int[8 * v, 8 * h];
        for (var y = 0; y < 8 * v; y++)
            for (var x = 0; x < 8 * h; x++) subBlue[y, x] = sub.Samples[(y * 8 * h + x) * 3 + 2];
        var plane = new int[8, 8];
        for (var y = 0; y < 8; y++)
            for (var x = 0; x < 8; x++) plane[y, x] = full.Samples[(y * 8 + x) * 3 + 2];
        return (subBlue, plane);
    }

    /// <summary>Every pixel of the subsampled image takes the Cb sample ⌊x / h⌋, ⌊y / v⌋ — each sample repeated, as Table 2 gives it.</summary>
    private static void E10AssertRepeated(int h, int v)
    {
        var (sub, plane) = E10Upsampled(h, v);
        var distinct = new HashSet<int>();
        for (var y = 0; y < 8 * v; y++)
            for (var x = 0; x < 8 * h; x++)
            {
                Assert.True(sub[y, x] == plane[y / v, x / h], $"{h} × {v}: Pixel ({x}, {y}) Blau {sub[y, x]}, erwartet {plane[y / v, x / h]}");
                distinct.Add(sub[y, x]);
            }
        Assert.True(distinct.Count > 4, "die Cb-Proben unterscheiden sich nicht");
    }

    /// <summary>
    /// Adobe TN 5116, 15, sentences 1–19 (Table 2, vertical part): with maxv 3 and vc 1 the upsampling is 0, 0, 0, with maxv 4 and vc 1
    /// it is 0, 0, 0, 0 — every Cb row of a JPEG whose Y has the vertical factor 3 resp. 4 and Cb, Cr the factor 1 is repeated three resp.
    /// four times, without blending neighbouring rows.
    /// </summary>
    [Fact]
    public void E10_Upsampling_VerticalThreeAndFourToOne_Repeated()
    {
        E10AssertRepeated(1, 3);
        E10AssertRepeated(1, 4);
    }

    /// <summary>
    /// Adobe TN 5116, 15, sentences 20–35 (Table 2, horizontal part, maxh 3 and hc 1: 0, 0, 0): every Cb sample of a JPEG whose Y has the
    /// horizontal factor 3 and Cb, Cr the factor 1 is repeated three times across.
    /// </summary>
    [Fact]
    public void E10_Upsampling_HorizontalThreeToOne_Repeated() => E10AssertRepeated(3, 1);

    /// <summary>
    /// Adobe TN 5116, 15, sentences 36–46 (Table 2, horizontal part, maxh 4 and hc 1: 0, 0, 0, 0): every Cb sample of a JPEG whose Y has
    /// the horizontal factor 4 and Cb, Cr the factor 1 is repeated four times across.
    /// </summary>
    [Fact]
    public void E10_Upsampling_HorizontalFourToOne_Repeated() => E10AssertRepeated(4, 1);
}
