using PdfKnead.Core.Fonts;
using PdfKnead.Core.Fonts.Layout;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Filters.Jpeg;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Rendering;
using PdfKnead.Tests.Fonts;
using W = PdfKnead.Tests.Pdf.TestJpegWriter;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package e7 (ITU-T T.81, F.2.1 to F.2.4: the sequential DCT decoder with Huffman and with arithmetic decoding),
/// tests written from the sentences: the colour glyphs of a handwriting font whose sbix table holds JPEG images (the text of an annotation, a
/// visible signature) take the image of the own decoder — sequential Huffman and arithmetic images with restart intervals and all four table
/// destinations, a frame header without its number of lines and a DNL segment, another marker inside the scan, a damaged restart interval;
/// the decoder ends a scan at a marker other than RSTm, detects a cut-off arithmetic scan and a magnitude beyond 15 bits; saving an image
/// writes the number of lines of a DNL segment into the frame header. The JPEGs come from the test writer (helpers with the prefix E7).
/// </summary>
public sealed partial class M2NormTests
{
    private const int E7Width = 61, E7Height = 37;

    /// <summary>Quantisation tables on all four destinations: 0 and 3 with the steps of the first component, 1 and 2 with those of the others.</summary>
    private static readonly byte[][] E7Quant = [W.Quant(2), W.Quant(4), W.Quant(4), W.Quant(2)];

    /// <summary>A DHT segment that defines DC table 0 again with the typical luminance table of ITU-T T.81, K.3.</summary>
    private static readonly byte[] E7Dht =
        [0xFF, 0xC4, 0x00, (byte)(2 + 1 + 16 + W.Typical[0].Symbols.Length), 0x00, .. W.Typical[0].Counts, .. W.Typical[0].Symbols];

    // ------------------------------------------------------------ colour glyphs (way „Anmerkungen und Formulare bearbeiten“)

    /// <summary>
    /// ITU-T T.81, F.2.1.1 sentences 1–3, F.2.1.2 sentence 1, F.2.1.3 sentences 1–3, F.2.1.3.1 sentences 1–3, F.2.1.3.2 sentences 1–2,
    /// F.2.1.4 sentences 1–2, F.2.1.5 sentences 1–5, F.2.2 sentences 1–2, F.2.2.1 sentences 1–11, F.2.2.2 sentences 1–33, F.2.2.3 sentences
    /// 1–5 and 8–33, F.2.2.4 sentences 1–11, F.2.2.5 sentences 1–6, 9 and 12–23, F.2.3 sentences 1–2 (way „Anmerkungen und Formulare
    /// bearbeiten“): a colour glyph whose sbix image is a sequential Huffman JPEG takes the image of the own decoder at the place of the glyph,
    /// alone and in a composed name. The JPEG has three components with MCUs of two luminance blocks, restart intervals of three MCUs, the
    /// quantisation tables on the destinations 1 to 3 (and 0 defined), the DC tables on 0 to 2 and the AC tables on 3 to 1 — the typical tables
    /// of ITU-T T.81, K.3 with codes up to 16 bits and tables of one code length —, stuffed X'FF' bytes, end of block, runs of sixteen zeros
    /// and two blocks whose samples lie beyond 0 and 255 before clamping. The image is that of the image codec of the display within one step
    /// (the rounding of the upsampled chroma).
    /// </summary>
    [Fact]
    public void E7_SbixJpegGlyph_HuffmanWithRestartsAndFourDestinations_IsTheImageOfTheOwnDecoder()
    {
        var tables = new Dictionary<(int Class, int Destination), (byte[] Counts, byte[] Symbols)>
        {
            [(0, 0)] = W.Typical[0], [(0, 1)] = W.Typical[1], [(0, 2)] = W.Flat(false),
            [(1, 3)] = W.Typical[2], [(1, 2)] = W.Typical[3], [(1, 1)] = W.Flat(true),
        };
        var jpeg = W.Huffman(E7Width, E7Height, E7Components(), E7Quant, [new W.Scan([0, 1, 2], 0, 63, 0, 0)], 0xC1, i => i == 0 ? tables : null,
            restartInterval: 3);
        var data = jpeg.AsSpan(E7ScanData(jpeg));
        Assert.True(data.IndexOf([(byte)0xFF, (byte)0x00]) >= 0, "keine gestopfte X'FF' in den Daten");
        Assert.True(data.IndexOf([(byte)0xFF, (byte)0xD1]) >= 0, "keine Wiederanlaufmarken in den Daten");

        var own = E7GlyphIsTheImageOfTheDecoder(jpeg);
        Assert.False(own.Damaged);
        E7SameAsTheCodec(own, jpeg, 1);
    }

    /// <summary>
    /// ITU-T T.81, F.2.1.3.1 sentences 1–3, F.2.4 sentences 1–6, F.2.4.1 sentences 1–17, F.2.4.2 sentences 1–28, F.2.4.3 sentences 1–3,
    /// F.2.4.3.1 sentences 1–17, F.2.4.3.1.1 sentences 1–16, F.2.4.3.1.2 sentences 1–19, F.2.4.3.1.3 sentences 1–16, F.2.4.4 sentences 1–3
    /// (way „Anmerkungen und Formulare bearbeiten“): a colour glyph whose sbix image is a sequential arithmetic JPEG (SOF9) takes the image of
    /// the own decoder at the place of the glyph, alone and in a composed name. The JPEG has three components with MCUs of two luminance
    /// blocks, restart intervals of two MCUs (statistics and predictions start again with each), DC tables 0 to 2 and AC tables 3 to 1 with
    /// conditioning of their own for all four (DAC: L and U other than the defaults, Kx 5, 40, 2, 63), AC values up to 1 023 on
    /// both sides of Kx, and two blocks whose samples lie beyond 0 and 255 before clamping. The image is that of the image codec of the display
    /// within one step (the rounding of the upsampled chroma).
    /// </summary>
    [Fact]
    public void E7_SbixJpegGlyph_ArithmeticWithRestartsAndFourDestinations_IsTheImageOfTheOwnDecoder()
    {
        var conditioning = new W.Conditioning([(0, 1), (2, 5), (1, 3), (0, 0)], [5, 40, 2, 63]);
        var jpeg = W.Write(E7Width, E7Height, E7Components(), E7Quant, null, 2, conditioning);
        Assert.Equal(0xC9, JpegDecoder.ReadFrame(jpeg)!.Value.Marker);
        Assert.True(jpeg.AsSpan(E7ScanData(jpeg)).IndexOf([(byte)0xFF, (byte)0xD1]) >= 0, "keine Wiederanlaufmarken in den Daten");

        var own = E7GlyphIsTheImageOfTheDecoder(jpeg);
        Assert.False(own.Damaged);
        E7SameAsTheCodec(own, jpeg, 1);
    }

    /// <summary>
    /// ITU-T T.81, F.2.2.5 sentences 10–11 (way „Anmerkungen und Formulare bearbeiten“): a colour glyph whose sbix image is a JPEG with 0 lines
    /// in its frame header and a DNL segment of 8 lines after the first scan takes the image of the own decoder — 8 lines high, the samples of
    /// the same JPEG with the 8 lines in its header.
    /// </summary>
    [Fact]
    public void E7_SbixJpegGlyph_LinesInADnlSegment_IsTheImageOfTheOwnDecoder()
    {
        var whole = W.Baseline(16, 8, W.Components(16, 8, 3, 1, 1, E7Quant), [E7Quant[0], E7Quant[1]], withTables: true);
        var own = E7GlyphIsTheImageOfTheDecoder(E7WithDnl(whole, 8));
        Assert.Equal((16, 8), (own.Width, own.Height));
        Assert.False(own.Damaged);
        Assert.Equal(JpegDecoder.Decode(whole).Samples, own.Samples);
    }

    /// <summary>
    /// ITU-T T.81, F.2.2.5 sentences 7–8 (way „Anmerkungen und Formulare bearbeiten“): a colour glyph whose sbix image is a grey JPEG of 16 × 64
    /// pixels with a DHT segment in the middle of its Huffman coded data takes the image of the own decoder — the scan ends at the marker: the
    /// blocks before it as in the whole image, the last two rows of blocks grey.
    /// </summary>
    [Fact]
    public void E7_SbixJpegGlyph_OtherMarkerInTheScan_IsTheImageOfTheOwnDecoder()
    {
        var whole = W.Baseline(16, 64, W.Components(16, 64, 1, 1, 1, E7Quant), [E7Quant[0]], withTables: true);
        var reference = JpegDecoder.Decode(whole).Samples;
        Assert.Contains(reference.AsSpan(48 * 16).ToArray(), s => s != 128);
        var own = E7GlyphIsTheImageOfTheDecoder(E7Inserted(whole, 0.5, E7Dht));
        Assert.True(own.Damaged);
        Assert.Equal(reference.AsSpan(0, 16 * 16).ToArray(), own.Samples.AsSpan(0, 16 * 16).ToArray());
        Assert.All(own.Samples.AsSpan(48 * 16).ToArray(), s => Assert.Equal(128, s));
    }

    /// <summary>
    /// ITU-T T.81, F.2.4.4 sentences 1–3, 4–7 and 11–14 (way „Anmerkungen und Formulare bearbeiten“): a colour glyph whose sbix image is a grey
    /// JPEG of 64 × 16 pixels in four restart intervals of four blocks, the second of them damaged, takes the image of the own decoder — the
    /// error is detected, the decoder finds the next RSTm marker and goes on: the other intervals as in the undamaged image, the blocks of the
    /// damaged interval after the error grey. Arithmetic: a DC difference whose magnitude needs more than 15 bits (impossible data) in the
    /// second block of the interval; Huffman: the interval made of X'FF' data bytes, which are no code of the DC table (the expected code is
    /// not found).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void E7_SbixJpegGlyph_DamagedRestartInterval_IsTheImageOfTheOwnDecoder(bool arithmetic)
    {
        var (whole, damaged) = E7DamagedInterval(arithmetic);
        var reference = JpegDecoder.Decode(whole);
        Assert.False(reference.Damaged);
        var own = E7GlyphIsTheImageOfTheDecoder(damaged);
        Assert.True(own.Damaged);
        Assert.Equal(E7Region(reference.Samples, 64, 0, 0, 32, 8), E7Region(own.Samples, 64, 0, 0, 32, 8));
        Assert.Equal(E7Region(reference.Samples, 64, 0, 8, 64, 8), E7Region(own.Samples, 64, 0, 8, 64, 8));
        var (x, w) = arithmetic ? (48, 16) : (32, 32);
        Assert.Contains(E7Region(reference.Samples, 64, x, 0, w, 8), s => s != 128);
        Assert.All(E7Region(own.Samples, 64, x, 0, w, 8), s => Assert.Equal(128, s));
    }

    // ------------------------------------------------------------ reading

    /// <summary>
    /// ITU-T T.81, F.2.2.5 sentences 7–8 (the other case: a marker that is not RSTm inside the Huffman coded data): a grey baseline JPEG of
    /// 16 × 64 pixels with X'FFC4' in the middle of its scan — as the bare marker, and as a whole DHT segment — ends the scan there: the blocks
    /// before it as in the whole image, the rest grey, the image reported as damaged, nothing thrown.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void E7_MarkerOtherThanRstInTheHuffmanData_EndsTheScan_TheRestGreyAndReported(bool wholeSegment)
    {
        var whole = W.Baseline(16, 64, W.Components(16, 64, 1, 1, 1, E7Quant), [E7Quant[0]], withTables: true);
        var reference = JpegDecoder.Decode(whole).Samples;
        Assert.Contains(reference.AsSpan(48 * 16).ToArray(), s => s != 128);
        var image = JpegDecoder.Decode(E7Inserted(whole, 0.5, wholeSegment ? E7Dht : [0xFF, 0xC4]));
        Assert.Equal((16, 64), (image.Width, image.Height));
        Assert.True(image.Damaged);
        Assert.Equal(reference.AsSpan(0, 16 * 16).ToArray(), image.Samples.AsSpan(0, 16 * 16).ToArray());
        Assert.All(image.Samples.AsSpan(48 * 16).ToArray(), s => Assert.Equal(128, s));
    }

    /// <summary>
    /// ITU-T T.81, F.2.4.4 sentences 4–7: errors of an arithmetic coded image (SOF9) are detected — a grey image of 16 × 64 pixels whose data
    /// end a third into its scan (the marker expected at the end is not found), and a grey image of 64 × 8 pixels whose third block has a DC
    /// difference with a magnitude beyond 15 bits (physically impossible data): reported as damaged, the blocks before the error as in the
    /// undamaged image, the blocks after it grey.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void E7_ArithmeticScanCutOffOrMagnitudeBeyond15Bits_ReportedAndTheRestGrey(bool cutOff)
    {
        if (cutOff)
        {
            var whole = W.Write(16, 64, W.Components(16, 64, 1, 1, 1, E7Quant), [E7Quant[0]]);
            var scan = E7ScanData(whole);
            var reference = JpegDecoder.Decode(whole);
            Assert.False(reference.Damaged);
            Assert.Contains(reference.Samples.AsSpan(56 * 16).ToArray(), s => s != 128);
            var image = JpegDecoder.Decode(whole[..(scan + (whole.Length - scan) / 3)]);
            Assert.Equal((16, 64), (image.Width, image.Height));
            Assert.True(image.Damaged);
            Assert.Equal(reference.Samples.AsSpan(0, 16 * 8).ToArray(), image.Samples.AsSpan(0, 16 * 8).ToArray());
            Assert.All(image.Samples.AsSpan(56 * 16).ToArray(), s => Assert.Equal(128, s));
            return;
        }
        var valid = JpegDecoder.Decode(W.Write(64, 8, E7DcOnly(80, 80, 100, 40, 60, 20, -40, 0), [E7Quant[0]]));
        Assert.False(valid.Damaged);
        var broken = JpegDecoder.Decode(W.Write(64, 8, E7DcOnly(80, 80, 100, short.MinValue, 60, 20, -40, 0), [E7Quant[0]]));
        Assert.True(broken.Damaged);
        Assert.Equal(E7Region(valid.Samples, 64, 0, 0, 24, 8), E7Region(broken.Samples, 64, 0, 0, 24, 8));
        Assert.Contains(E7Region(valid.Samples, 64, 32, 0, 32, 8), s => s != 128);
        Assert.All(E7Region(broken.Samples, 64, 32, 0, 32, 8), s => Assert.Equal(128, s));
    }

    /// <summary>
    /// ITU-T T.81, F.2.4.4 sentences 4–7 (sentence 7: an arithmetic decoder that does not detect the error may go on using the compressed data
    /// very slowly): a grey arithmetic image of 2 048 × 2 048 pixels cut off a third into its scan, and the same image with a magnitude beyond
    /// 15 bits in its third block, are decoded within a fixed time, reported as damaged, the last row grey.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait(TestKind.Name, TestKind.Time)]
    public void E7_ArithmeticScanCutOffOrMagnitudeBeyond15Bits_LargeImage_EndsInBoundedTime(bool cutOff)
    {
        const int size = 2048;
        var comps = W.Components(size, size, 1, 1, 1, E7Quant);
        if (!cutOff)
        {
            comps[0].Blocks[0][1][0] = 100;
            comps[0].Blocks[0][2][0] = short.MinValue;
        }
        var jpeg = W.Write(size, size, comps, [E7Quant[0]]);
        if (cutOff)
        {
            var scan = E7ScanData(jpeg);
            jpeg = jpeg[..(scan + (jpeg.Length - scan) / 3)];
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var image = JpegDecoder.Decode(jpeg);
        watch.Stop();
        Assert.True(watch.Elapsed.TotalSeconds < 1 * TestKind.Factor, $"{watch.Elapsed.TotalMilliseconds:0} ms");
        Assert.True(image.Damaged);
        Assert.All(image.Samples.AsSpan((size - 1) * size).ToArray(), s => Assert.Equal(128, s));
    }

    // ------------------------------------------------------------ writing

    /// <summary>
    /// ITU-T T.81, F.2.2.5 sentences 10–11 (the number of lines of a DNL segment, which ends the first scan): „Bild speichern“ of a JPEG with
    /// 0 lines in its frame header and a DNL segment of 8 lines, in an image of /Height 8, writes a JPEG with the 8 lines in its frame header and
    /// without the DNL segment — byte for byte the same JPEG written with its number of lines.
    /// </summary>
    [Fact]
    public void E7_SavedImageWithItsLinesInADnlSegment_HasTheLinesInTheFrameHeaderAndNoDnl()
    {
        var whole = W.Baseline(16, 8, W.Components(16, 8, 3, 1, 1, E7Quant), [E7Quant[0], E7Quant[1]], withTables: true);
        var exported = E7Export(ImageInfoTests.OnePage("q 16 0 0 8 100 100 cm /Im Do Q", ("Im", ImageInfoTests.JpegImage(E7WithDnl(whole, 8), 16, 8))));
        Assert.Equal(ImageExportFormat.Jpeg, exported.Format);
        var data = exported.Data;
        var sof = E7Marker(data, 0xC0);
        Assert.Equal(8, data[sof + 5] << 8 | data[sof + 6]);
        Assert.True(data.AsSpan(E7ScanData(data)).IndexOf([(byte)0xFF, (byte)0xDC]) < 0, "das DNL-Segment steht noch in den Daten");
        Assert.Equal(whole, data);
    }

    // ------------------------------------------------------------ helpers

    /// <summary>
    /// Three components of <see cref="E7Width"/> × <see cref="E7Height"/> pixels, the first sampled 2 × 1, from the test writer's pseudo-random
    /// coefficients: quantisation tables 3, 1, 2, DC tables 0, 1, 2, AC tables 3, 2, 1; two blocks of the first component DC only with DC
    /// ±1 200 (samples 128 ± 150 before clamping).
    /// </summary>
    private static W.Component[] E7Components()
    {
        var comps = W.Components(E7Width, E7Height, 3, 2, 1, E7Quant).Select((c, i) => c with { Tq = i == 0 ? 3 : i, Td = i, Ta = 3 - i }).ToArray();
        foreach (var (row, column, dc) in new[] { (1, 3, 1200), (3, 6, -1200) })
        {
            var zz = comps[0].Blocks[row][column];
            Array.Clear(zz);
            zz[0] = (short)dc;
        }
        return comps;
    }

    /// <summary>One grey component of one row of blocks, each with only the DC coefficient given (zig-zag order, table 0).</summary>
    private static W.Component[] E7DcOnly(params short[] dc)
    {
        var row = dc.Select(v =>
        {
            var zz = new short[64];
            zz[0] = v;
            return zz;
        }).ToArray();
        return [new W.Component(1, 1, 1, 0, 0, 0, [row])];
    }

    /// <summary>
    /// A grey image of 64 × 16 pixels in four restart intervals of four blocks, whole and with its second interval damaged: arithmetic with a
    /// DC difference beyond 15 bits in its second block (the first given the DC 100); Huffman (tables of one code length) with the bytes of
    /// the interval replaced by stuffed X'FF' data bytes.
    /// </summary>
    private static (byte[] Whole, byte[] Damaged) E7DamagedInterval(bool arithmetic)
    {
        byte[][] quant = [E7Quant[0]];
        if (arithmetic)
        {
            var whole = W.Write(64, 16, W.Components(64, 16, 1, 1, 1, quant), quant, null, 4);
            var bad = W.Components(64, 16, 1, 1, 1, quant);
            bad[0].Blocks[0][4][0] = 100;
            bad[0].Blocks[0][5][0] = short.MinValue;
            return (whole, W.Write(64, 16, bad, quant, null, 4));
        }
        var tables = new Dictionary<(int Class, int Destination), (byte[] Counts, byte[] Symbols)> { [(0, 0)] = W.Flat(false), [(1, 0)] = W.Flat(true) };
        var jpeg = W.Huffman(64, 16, W.Components(64, 16, 1, 1, 1, quant), quant, [new W.Scan([0], 0, 63, 0, 0)], 0xC0, i => i == 0 ? tables : null,
            restartInterval: 4);
        var scan = E7ScanData(jpeg);
        var first = jpeg.AsSpan(scan).IndexOf([(byte)0xFF, (byte)0xD0]) + scan + 2;
        var second = jpeg.AsSpan(scan).IndexOf([(byte)0xFF, (byte)0xD1]) + scan;
        Assert.True(second > first);
        var ff = Enumerable.Repeat(new byte[] { 0xFF, 0x00 }, Math.Max(2, (second - first) / 2)).SelectMany(b => b);
        return (jpeg, [.. jpeg.AsSpan(0, first), .. ff, .. jpeg.AsSpan(second)]);
    }

    /// <summary>The position of the first segment with the marker <paramref name="marker"/> before the scan data; −1 if there is none.</summary>
    private static int E7Marker(byte[] jpeg, byte marker)
    {
        for (var at = 2; at + 3 < jpeg.Length && jpeg[at] == 0xFF; at += 2 + (jpeg[at + 2] << 8 | jpeg[at + 3]))
            if (jpeg[at + 1] == marker) return at;
        return -1;
    }

    /// <summary>Where the entropy-coded data of the (first) scan start.</summary>
    private static int E7ScanData(byte[] jpeg)
    {
        var sos = E7Marker(jpeg, 0xDA);
        Assert.True(sos > 0);
        return sos + 2 + (jpeg[sos + 2] << 8 | jpeg[sos + 3]);
    }

    /// <summary>The JPEG with 0 lines in its frame header and a DNL segment of <paramref name="lines"/> lines between its scan data and EOI.</summary>
    private static byte[] E7WithDnl(byte[] jpeg, int lines)
    {
        var copy = jpeg.ToArray();
        var sof = E7Marker(copy, 0xC0);
        (copy[sof + 5], copy[sof + 6]) = (0, 0);
        Assert.Equal([0xFF, 0xD9], copy[^2..]);
        return [.. copy.AsSpan(0, copy.Length - 2), 0xFF, 0xDC, 0x00, 0x04, (byte)(lines >> 8), (byte)lines, 0xFF, 0xD9];
    }

    /// <summary><paramref name="insert"/> put into the scan data of a JPEG at the fraction <paramref name="at"/>, not behind an X'FF' byte.</summary>
    private static byte[] E7Inserted(byte[] jpeg, double at, byte[] insert)
    {
        var start = E7ScanData(jpeg);
        var p = start + (int)((jpeg.Length - 2 - start) * at);
        while (jpeg[p - 1] == 0xFF) p++;
        return [.. jpeg.AsSpan(0, p), .. insert, .. jpeg.AsSpan(p)];
    }

    /// <summary>The samples of a region of a grey image, row by row.</summary>
    private static byte[] E7Region(byte[] samples, int width, int x, int y, int w, int h) =>
        [.. Enumerable.Range(y, h).SelectMany(row => samples.AsSpan(row * width + x, w).ToArray())];

    /// <summary>The samples of a decoded JPEG as RGBA, grey repeated in the three colours, opaque.</summary>
    private static byte[] E7Rgba(JpegImage jpeg)
    {
        var rgba = new byte[jpeg.Width * jpeg.Height * 4];
        for (var i = 0; i < jpeg.Width * jpeg.Height; i++)
        {
            for (var c = 0; c < 3; c++) rgba[i * 4 + c] = jpeg.Samples[i * jpeg.Channels + (jpeg.Channels == 3 ? c : 0)];
            rgba[i * 4 + 3] = 255;
        }
        return rgba;
    }

    /// <summary>
    /// The free handwriting font with an sbix table of one strike (64 pixels per em) in which the glyph of „A“ is the JPEG <paramref name="jpeg"/>
    /// (graphic type „jpg “) and every other glyph has no image.
    /// </summary>
    private static (OpenTypeFont Font, int Glyph) E7SbixJpegFont(byte[] jpeg)
    {
        static void U16(List<byte> list, int v) => list.AddRange([(byte)(v >> 8), (byte)v]);
        static void U32(List<byte> list, int v) => list.AddRange([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
        var source = EmbeddedFonts.LoadHandwriting("PatrickHand-Regular.ttf");
        var plain = OpenTypeFont.Parse(source);
        var a = plain.GlyphForUnicode('A');
        var header = 4 + 4 * (plain.GlyphCount + 1);
        var table = new List<byte>();
        U16(table, 1);       // version
        U16(table, 1);       // flags
        U32(table, 1);       // one strike
        U32(table, 12);      // at offset 12
        U16(table, 64);      // ppem
        U16(table, 72);      // ppi
        for (var g = 0; g <= plain.GlyphCount; g++) U32(table, header + (g > a ? 8 + jpeg.Length : 0));
        U16(table, 0);       // originOffsetX
        U16(table, 0);       // originOffsetY
        table.AddRange("jpg "u8.ToArray());
        table.AddRange(jpeg);
        var font = OpenTypeFont.Parse(ColorFontBuilder.WithTables(source, new Dictionary<string, byte[]?> { ["sbix"] = [.. table] }));
        return (font, a);
    }

    /// <summary>
    /// The colour glyph of a font whose sbix image is <paramref name="jpeg"/>: its image, alone and composed as the name „A“, is the image of the
    /// own decoder of that JPEG, pixel for pixel; returns that decoded image.
    /// </summary>
    private static JpegImage E7GlyphIsTheImageOfTheDecoder(byte[] jpeg)
    {
        var own = JpegDecoder.Decode(jpeg);
        var expected = E7Rgba(own);
        var (font, a) = E7SbixJpegFont(jpeg);
        var colour = ColorGlyphs.For(font);
        Assert.NotNull(colour);
        var glyph = colour.Glyph(a);
        Assert.True(glyph is not null, "das Farbzeichen hat kein Bild");
        Assert.Equal((own.Width, own.Height), (glyph.Value.Image.Width, glyph.Value.Image.Height));
        Assert.Equal(expected, glyph.Value.Image.Pixels);
        // damage of the data reaches the glyph and the composed image, as with a PNG glyph (docs/FEHLERGEDAECHTNIS.md, No. 1467)
        Assert.Equal(own.Damaged, glyph.Value.Image.Damaged);
        var composed = colour.Compose(TextShaper.For(font).Shape("A"), font.UnitsPerEm);
        Assert.NotNull(composed);
        Assert.Equal((own.Width, own.Height), (composed.Width, composed.Height));
        Assert.Equal(expected, composed.Pixels);
        Assert.Equal(own.Damaged, composed.Damaged);
        return own;
    }

    /// <summary>The own decoder gives the samples of the image codec of the display within <paramref name="limit"/> steps.</summary>
    private static void E7SameAsTheCodec(JpegImage own, byte[] jpeg, int limit)
    {
        var codec = SkiaImageCodec.Instance.Decode(jpeg, "DCTDecode", long.MaxValue);
        Assert.True(codec is not null, "der Bildcodec liest das Bild nicht");
        var (max, mean) = JpegDecoderTests.Compare(own, codec.Value);
        Assert.True(max <= limit, $"größter Unterschied {max}, Mittel {mean:0.000}");
    }

    /// <summary>„Bild speichern“ of the first image of the first page, with its drawn size, as the image info calls it.</summary>
    private static ExportedImage E7Export(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        var list = PageInterpreter.Build(doc, doc.Pages[0]);
        var item = list.Items.Span.ToArray().First(i => i.Kind == DisplayItemKind.Image);
        return ImageExport.Export(doc, list.Images[item.Image], ImageExport.DrawnSize(list.Matrices[item.Matrix]));
    }

    // ------------------------------------------------------------ lost restart markers (docs/FEHLERGEDAECHTNIS.md, No. 1522)

    /// <summary>
    /// ITU-T T.81, F.2.4.4: a decoder that finds a restart marker with another number than the expected compares the numbers modulo 8, fills
    /// the lines of the lost intervals and goes on at the right place. An image of eight blocks in a row, one interval per block, in four codings
    /// (the restart markers in the last scan changed): with one or two markers left out, the blocks of the intervals whose data stood before the
    /// next marker stay empty — grey in a sequential scan, without the band of the scan in a progressive one — and every other block keeps its
    /// place (with arithmetic coding except the block before the lost marker); a marker with a wrong number right after the data of its
    /// interval — three or one ahead — is taken, and every block keeps its place. Reported as damaged either way (S-A A100).
    /// </summary>
    [Theory]
    [InlineData("Huffman", "eine Marke verloren")]
    [InlineData("Huffman", "zwei Marken verloren")]
    [InlineData("Huffman", "falsche Nummer")]
    [InlineData("Huffman", "Nummer eins weiter")]
    [InlineData("arithmetisch", "eine Marke verloren")]
    [InlineData("arithmetisch", "zwei Marken verloren")]
    [InlineData("arithmetisch", "falsche Nummer")]
    [InlineData("arithmetisch", "Nummer eins weiter")]
    [InlineData("Huffman progressiv", "eine Marke verloren")]
    [InlineData("Huffman progressiv", "falsche Nummer")]
    [InlineData("arithmetisch progressiv", "eine Marke verloren")]
    [InlineData("arithmetisch progressiv", "falsche Nummer")]
    public void E7LostRestartMarker_TheFollowingIntervalsKeepTheirPlaces(string coding, string what)
    {
        var quant = new[] { W.Quant(4) };
        var comps = W.Components(64, 8, 1, 1, 1, quant);
        W.Scan[] progressive = [new([0], 0, 0, 0, 0), new([0], 1, 63, 0, 0)];
        W.Scan[] sequential = [new([0], 0, 63, 0, 0)];
        Dictionary<(int Class, int Destination), (byte[] Counts, byte[] Symbols)> tables = new()
        {
            [(0, 0)] = W.Flat(false), [(1, 0)] = W.Flat(true),
        };
        var jpeg = coding switch
        {
            "Huffman" => W.Huffman(64, 8, comps, quant, sequential, 0xC0, i => i == 0 ? tables : null, restartInterval: 1),
            "Huffman progressiv" => W.Huffman(64, 8, comps, quant, progressive, 0xC2, i => i == 0 ? tables : null, restartInterval: 1),
            "arithmetisch" => W.Write(64, 8, comps, quant, restartInterval: 1),
            _ => W.Write(64, 8, comps, quant, progressive, restartInterval: 1),
        };
        var reference = JpegDecoder.Decode(jpeg);
        Assert.False(reference.Damaged);
        var scan = jpeg.AsSpan().LastIndexOf([(byte)0xFF, (byte)0xDA]);
        int rst2 = scan + jpeg.AsSpan(scan).IndexOf([(byte)0xFF, (byte)0xD2]), rst3 = scan + jpeg.AsSpan(scan).IndexOf([(byte)0xFF, (byte)0xD3]);
        Assert.True(rst2 > scan && rst3 > rst2);
        byte[] data = what switch
        {
            "eine Marke verloren" => [.. jpeg[..rst2], .. jpeg[(rst2 + 2)..]],
            "zwei Marken verloren" => [.. jpeg[..rst2], .. jpeg[(rst2 + 2)..rst3], .. jpeg[(rst3 + 2)..]],
            "Nummer eins weiter" => [.. jpeg[..rst2], 0xFF, 0xD3, .. jpeg[(rst2 + 2)..]],
            _ => [.. jpeg[..rst2], 0xFF, 0xD5, .. jpeg[(rst2 + 2)..]],
        };
        int[] lost = what switch { "eine Marke verloren" => [3], "zwei Marken verloren" => [3, 4], _ => [] };
        var image = JpegDecoder.Decode(data);
        Assert.True(image.Damaged);
        // with arithmetic coding the end of the interval before a lost marker reads the bytes of the next interval where the decoder supplies
        // zeros behind a marker (the encoder may leave out the zero bytes at the end of an interval, ITU-T T.81, D.1.8): that block may differ
        var unsure = coding.StartsWith("arithmetisch") && lost.Length > 0 ? lost[0] - 1 : -1;
        for (var block = 0; block < 8; block++)
        {
            if (block == unsure) continue;
            var samples = Enumerable.Range(0, 64).Select(i => image.Samples[i / 8 * 64 + block * 8 + i % 8]).ToArray();
            var expected = Enumerable.Range(0, 64).Select(i => reference.Samples[i / 8 * 64 + block * 8 + i % 8]).ToArray();
            if (!lost.Contains(block)) Assert.True(expected.SequenceEqual(samples), $"Block {block} nicht an seinem Platz");
            else if (coding.EndsWith("progressiv")) Assert.False(expected.SequenceEqual(samples), $"Block {block} nicht leer");
            else Assert.True(samples.All(v => v == 128), $"Block {block} nicht grau");
        }
    }
}
