using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters.Jpeg;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Rendering;
using W = PdfKnead.Tests.Pdf.TestJpegWriter;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, part M2e, the review of its rows on the decoder: a quantisation table of 16-bit steps in an 8-bit image, a DNL
/// segment of more lines than the first scan codes, EXP segments without the hierarchical process, a marker other than RSTm inside a restart
/// interval, the scale 1/8, the rows the scanning counts against the rows the decoder reads, the refinement of DC coefficients with a stuffed
/// byte, and a damaged JPEG in a saved and in a compressed copy.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>The blocks of a component, <paramref name="high"/> × <paramref name="wide"/>, each with its own DC and one AC coefficient.</summary>
    private static short[][][] Edv2Blocks(int high, int wide) =>
        [.. Enumerable.Range(0, high).Select(y => Enumerable.Range(0, wide).Select(x =>
        {
            var z = new short[64];
            z[0] = (short)(((x * 7 + y * 3) % 30 + 10) * ((x + y) % 2 == 0 ? 1 : -1));
            z[1] = (short)(x % 3 - 1);
            z[2] = 2;
            return z;
        }).ToArray())];

    /// <summary>The samples of an 8 × 8 block of a grey image (<paramref name="bx"/>, <paramref name="by"/> in blocks), row by row.</summary>
    private static byte[] Edv2Block(JpegImage image, int bx, int by) =>
        [.. Enumerable.Range(by * 8, 8).SelectMany(y => image.Samples.AsSpan(y * image.Width + bx * 8, 8).ToArray())];

    /// <summary>
    /// ITU-T T.81, B.2.4.1, sentence 46 with Table B.4 (Qk 1–255 for Pq 0, 1–65 535 for Pq 1): an 8-bit DCT-based process shall not use a table
    /// of 16-bit steps. A grey baseline image whose table comes in 16-bit steps (Pq 1) with one step of 300 is read with that step — the same
    /// samples as the image whose 8-bit table holds 150 there and whose blocks hold twice that coefficient — and reported as damaged; the image
    /// with the 8-bit table is not. (A table of 16-bit steps all below 256, and a step of 0, are checked by
    /// <see cref="EvQuantisationTableWithAStepOfZeroOrSixteenBitSteps_ReportedAsDamaged"/>.)
    /// </summary>
    [Fact]
    public void Edv2_SixteenBitTableWithAStepOver255_ReadWithItsStepAndReportedAsDamaged()
    {
        const int k = 20;   // zig-zag index of the step
        var table = W.Quant(4);
        table[k] = 150;
        var comps = W.Components(32, 16, 1, 1, 1, [table]);
        W.Component With(int factor) => comps[0] with
        {
            Blocks = [.. comps[0].Blocks.Select((row, y) => row.Select((zz, x) =>
            {
                var b = (short[])zz.Clone();
                b[k] = (short)(factor * ((x + 2 * y) % 3 - 1));
                return b;
            }).ToArray())],
        };
        var doubled = W.Baseline(32, 16, [With(2)], [table], withTables: true);
        var single = W.Baseline(32, 16, [With(1)], [table], withTables: true);

        // the table of the second image in 16-bit steps, with 300 in place of 150
        var dqt = TeSegment(single, 0xDB);
        var length = single[dqt + 2] << 8 | single[dqt + 3];
        byte[] steps = [0x10, .. Enumerable.Range(0, 64).SelectMany(i => { var q = i == k ? 300 : table[i]; return new[] { (byte)(q >> 8), (byte)q }; })];
        byte[] wide = [.. single.AsSpan(0, dqt), .. E9Segment(0xDB, steps), .. single.AsSpan(dqt + 2 + length)];

        var reference = JpegDecoder.Decode(doubled);
        Assert.False(reference.Damaged);
        // the step matters: with 150 and the single coefficient the samples differ
        Assert.NotEqual(reference.Samples, JpegDecoder.Decode(single).Samples);
        var image = JpegDecoder.Decode(wide);
        Assert.True(image.Damaged);
        Assert.Equal(reference.Samples, image.Samples);
    }

    /// <summary>
    /// ITU-T T.81, B.2.5, sentences 4 and 31T: the number of lines of a DNL segment shall be consistent with the MCU rows the first scan codes.
    /// A grey image of 24 pixels with 0 lines in its frame header whose scan codes one row of MCUs (8 lines), and behind it a DNL segment of 16
    /// lines, is read as data cut off: 16 lines, the first 8 as in the image whose DNL segment says 8, the other 8 as in the image with 16 lines
    /// in its frame header and the same data — the block in which the data end from the bits there and zero bits behind them, the blocks after it
    /// grey, the middle step of zero coefficients (S-A A333) —, the image reported as damaged.
    /// </summary>
    [Fact]
    public void Edv2_DnlOfMoreLinesThanTheFirstScanCodes_ReadAsDataCutOff()
    {
        var (jpeg, _, sof, _) = E3EightLines();
        var eight = JpegDecoder.Decode(E3WithDnl(jpeg, sof, 0, 8));
        Assert.False(eight.Damaged);
        Assert.Equal((24, 8), (eight.Width, eight.Height));
        Assert.Contains(eight.Samples, s => s != 128);

        var image = JpegDecoder.Decode(E3WithDnl(jpeg, sof, 0, 16));
        Assert.Equal((24, 16), (image.Width, image.Height));
        Assert.True(image.Damaged);
        Assert.Equal(eight.Samples, image.Samples[..(24 * 8)]);
        var cut = JpegDecoder.Decode(E3WithDnl(jpeg, sof, 16, null));
        Assert.True(cut.Damaged);
        Assert.Equal(cut.Samples, image.Samples);
        Assert.All(Enumerable.Range(1, 2), bx => Assert.All(Edv2Block(image, bx, 1), s => Assert.Equal(128, s)));
    }

    /// <summary>
    /// ITU-T T.81, B.3.3, sentences 3–5: an EXP segment belongs to the hierarchical process — it is present only where reference components are
    /// expanded, and the frame it applies to is a differential frame. An EXP segment without DHP segment among the segments before the only
    /// frame header (SOF0) of an ordinary image with one scan makes the data no image of a process the decoder embodies: refused, like a DHP
    /// segment there (the hierarchical process is not supported, ISO 32000-2, 7.4.8); without the EXP segment the image decodes.
    /// </summary>
    [Fact]
    public void Edv2_ExpandSegmentWithoutDhpBeforeTheOnlyFrame_Refused()
    {
        byte[][] quant = [W.Quant(4)];
        var jpeg = W.Baseline(24, 16, W.Components(24, 16, 1, 1, 1, quant), quant, withTables: true);
        var sof = TeSegment(jpeg, 0xC0);
        byte[] withExp = [.. jpeg.AsSpan(0, sof), .. E3Segment(0xDF, 0x11), .. jpeg.AsSpan(sof)];
        Assert.False(JpegDecoder.Decode(jpeg).Damaged);
        Assert.Throws<JpegException>(() => JpegDecoder.Decode(withExp));
    }

    /// <summary>
    /// ITU-T T.81, B.6, sentence 4: an EXP segment can stand among the segments before a frame header, not among those before a scan header. A
    /// progressive image (SOF2, a DC scan and an AC scan) without DHP segment, with an EXP segment between the end of its first scan and the
    /// header of its second, is refused — not passed over as a segment the decoder does not know; without the EXP segment it decodes whole.
    /// </summary>
    [Fact]
    public void Edv2_ExpandSegmentBetweenTheScansOfAProgressiveImage_Refused()
    {
        var comps = W.Components(24, 16, 1, 1, 1, E1Quant);
        W.Scan[] scans = [new([0], 0, 0, 0, 0), new([0], 1, 63, 0, 0)];
        var plain = W.Huffman(24, 16, comps, [E1Quant[0]], scans, 0xC2, i => i == 0 ? E3FlatTables : null);
        var withExp = W.Huffman(24, 16, comps, [E1Quant[0]], scans, 0xC2, i => i == 0 ? E3FlatTables : null, i => i == 1 ? E3Segment(0xDF, 0x11) : null);
        Assert.False(JpegDecoder.Decode(plain).Damaged);
        Assert.Throws<JpegException>(() => JpegDecoder.Decode(withExp));
    }

    /// <summary>
    /// ITU-T T.81, F.2.2.5, sentences 7 and 11–23 (Figure F.18: a marker other than RSTm and DNL in the Huffman coded data is an error) with
    /// F.2.4.4 (the recovery is left to the decoder): a grey baseline image of 64 × 40 in restart intervals of one row of blocks (five intervals),
    /// every block two whole bytes (DC difference of category 4, end of block, the code tables of 4 and 8 bits), and in the second interval,
    /// behind its third block, X'FFC4' alone or a whole DHT segment. The blocks before the marker are those of the whole image; the block at the
    /// marker is read from zero bits (S-A A333): the code of category 0 and the end of block, its DC the one before it; every block after it is
    /// grey (the middle step) — the rest of the interval and the intervals behind the later RSTm markers, which the decoder does not read on
    /// to —, and the image is reported as damaged.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Edv2_MarkerOtherThanRstInARestartInterval_TheBlockAtItFromZeroBits_EveryLaterBlockGrey(bool wholeSegment)
    {
        var table = W.Quant(4);
        table[0] = 8;
        // DC 8 and 16 in turn: each difference ±8, category 4 — four bits of code, four of magnitude, eight of the end of block
        short[][][] blocks = [.. Enumerable.Range(0, 5).Select(_ => Enumerable.Range(0, 8).Select(x =>
        {
            var z = new short[64];
            z[0] = (short)(x % 2 == 0 ? 8 : 16);
            return z;
        }).ToArray())];
        var whole = W.Huffman(64, 40, [new W.Component(1, 1, 1, 0, 0, 0, blocks)], [table], [new W.Scan([0], 0, 63, 0, 0)], 0xC0,
            i => i == 0 ? E3FlatTables : null, restartInterval: 8);
        var reference = JpegDecoder.Decode(whole);
        Assert.False(reference.Damaged);
        Assert.All(Enumerable.Range(0, 40), b => Assert.False(E3GreyBlock(reference, b % 8, b / 8)));

        // the first interval: 16 bytes, then RST0; the marker behind the third block of the second
        var sos = TeSegment(whole, 0xDA);
        var data = sos + 2 + (whole[sos + 2] << 8 | whole[sos + 3]);
        Assert.Equal([0xFF, 0xD0], whole[(data + 16)..(data + 18)]);
        Assert.Equal([0xFF, 0xD1], whole[(data + 34)..(data + 36)]);
        var at = data + 18 + 3 * 2;
        byte[] marker = wholeSegment ? E7Dht : [0xFF, 0xC4];
        var image = JpegDecoder.Decode([.. whole.AsSpan(0, at), .. marker, .. whole.AsSpan(at)]);

        Assert.Equal((64, 40), (image.Width, image.Height));
        Assert.True(image.Damaged);
        for (var b = 0; b < 8 + 3; b++)
            Assert.Equal(Edv2Block(reference, b % 8, b / 8), Edv2Block(image, b % 8, b / 8));
        Assert.Equal(Edv2Block(reference, 2, 1), Edv2Block(image, 3, 1));
        var notGrey = Enumerable.Range(8 + 4, 40 - 12).Where(b => !E3GreyBlock(image, b % 8, b / 8))
            .Select(b => $"Block ({b % 8}, {b / 8}): {Edv2Block(image, b % 8, b / 8)[0]}").ToList();
        Assert.True(notGrey.Count == 0, "nicht grau: " + string.Join("; ", notGrey));
    }

    /// <summary>
    /// ITU-T T.81, F.2.1.5, sentences 2–3 and 5: after the inverse DCT the samples are level-shifted by 128 and clamped to 0–255. Decoded at the
    /// scale 1/8 (one pixel per block, <see cref="JpegOptions.MaxPixels"/> 1), a grey block of 8 × 8 whose DC coefficient lies far beyond eight
    /// bits (category 11, ±2047, step 255) gives the value from its DC coefficient with the level shift, clamped — the value every pixel of the
    /// image has at full size: 255 and 0.
    /// </summary>
    [Theory]
    [InlineData(new byte[] { 0x7F, 0xF7 }, 255)]   // DC code, magnitude +2047, end of block, one bits as padding
    [InlineData(new byte[] { 0x00, 0x07 }, 0)]     // magnitude −2047
    public void Edv2_ScaleOneEighth_TheValueOfItsDcLevelShiftedAndClamped(byte[] scan, int expected)
    {
        var dqt = E3Segment(0xDB, [0, .. Enumerable.Repeat((byte)255, 64)]);
        // DC: one code of length 1 for category 11; AC: one code of length 1 for the end of block
        var dht = E3Segment(0xC4, [0x00, 1, .. new byte[15], 11, 0x10, 1, .. new byte[15], 0]);
        var jpeg = E3Jpeg(dqt, E3Sof(0xC0, 8, 8), dht, E3Sos(1), scan);
        var full = JpegDecoder.Decode(jpeg);
        Assert.False(full.Damaged);
        Assert.All(full.Samples, v => Assert.Equal(expected, v));
        var small = JpegDecoder.Decode(jpeg, new JpegOptions(MaxPixels: 1));
        Assert.False(small.Damaged);
        Assert.Equal(8, small.Scale);
        Assert.Equal((1, 1, 1), (small.Width, small.Height, small.Channels));
        Assert.Equal(expected, small.Samples[0]);
    }

    /// <summary>
    /// ITU-T T.81, F.2.1.1, sentences 1–3 with A.1.1 and A.2.2: a component alone in a scan is decoded block by block over its own samples,
    /// ⌈X × H / Hmax⌉ wide — also where Hmax / H is no whole number. A sequential Huffman image (SOF0) of 64 × 32 with two components, H 4 and
    /// H 3 (V 1), not interleaved, the first scan holding the one with H 3 (six blocks a row), without restart intervals: for every beginning of
    /// the data that ends inside the first scan or at its end, the rows the scanning counts of a page while it arrives
    /// (<see cref="JpegLines.Count"/>) are the rows the decoder reads from that beginning as in the whole image — 0, 8, 16, 24 and 32 each come
    /// up; the whole data give the height. (The rows behind restart markers are checked by
    /// <see cref="EvScanLines_AComponentWhoseFactorDividesNoWholeNumber_CountedAsTheDecoderCountsItsBlocks"/>.)
    /// </summary>
    [Fact]
    public void Edv2_ScanLinesOfAComponentAlone_TheRowsTheDecoderReadsFromEachBeginning()
    {
        W.Component[] comps = [new(1, 4, 1, 0, 0, 0, Edv2Blocks(4, 8)), new(2, 3, 1, 0, 0, 0, Edv2Blocks(4, 6))];
        byte[][] quant = [W.Quant(4)];
        var data = W.Huffman(64, 32, comps, quant, [new W.Scan([1], 0, 63, 0, 0), new W.Scan([0], 0, 63, 0, 0)], 0xC0,
            i => i == 0 ? EvTypical() : null);
        var whole = JpegDecoder.Decode(data);
        Assert.False(whole.Damaged);
        Assert.Equal((64, 32, 2), (whole.Width, whole.Height, whole.Channels));
        Assert.Equal((32, 32), JpegLines.Count(data, data.Length));

        // the rows of the second channel (the component with H 3) that a beginning gives as the whole image does, from the top
        int RowsRead(JpegImage part)
        {
            var rows = 0;
            for (; rows < 32; rows++)
                for (var x = 0; x < 64; x++)
                    if (part.Samples[(rows * 64 + x) * 2 + 1] != whole.Samples[(rows * 64 + x) * 2 + 1])
                        return rows;
            return rows;
        }
        var starts = E3ScanStarts(data);
        var first = starts[0] + 2 + (data[starts[0] + 2] << 8 | data[starts[0] + 3]);
        var seen = new SortedSet<int>();
        for (var end = first; end <= starts[1]; end++)
        {
            var read = RowsRead(JpegDecoder.Decode(data[..end]));
            var counted = JpegLines.Count(data, end);
            Assert.True(counted == (read, 32), $"Anfang bis Byte {end - first} des Scans: gezählt {counted}, gelesen {read} Zeilen");
            seen.Add(read);
        }
        Assert.Equal([0, 8, 16, 24, 32], seen);
    }

    /// <summary>
    /// ITU-T T.81, G.1.2.1, sentence 3 (the bits of a DC refinement scan are appended without coding) with F.1.2.3 and B.1.1.5 (a data byte
    /// X'FF' is followed by a stuffed zero byte): a progressive grey Huffman image of 64 × 16 (sixteen blocks, every DC coefficient odd) with a
    /// first DC scan at Al = 1, a DC refinement scan (Ah = 1, Al = 0) — sixteen 1-bits, X'FF' X'00' X'FF' X'00' — and an AC scan, read by the own
    /// decoder: the same samples as the sequential image of the same coefficients, neither reported as damaged.
    /// </summary>
    [Fact]
    public void Edv2_ProgressiveDcRefinementWithAStuffedByte_SameAsSequential()
    {
        short[][][] blocks = [.. Enumerable.Range(0, 2).Select(y => Enumerable.Range(0, 8).Select(x =>
        {
            var z = new short[64];
            z[0] = (short)(2 * ((x * 5 + y * 3) % 11) - 9);
            z[1] = (short)(x % 3 - 1);
            z[8] = (short)(y == 0 ? 2 : -1);
            return z;
        }).ToArray())];
        W.Component[] comps = [new(1, 1, 1, 0, 0, 0, blocks)];
        byte[][] quant = [W.Quant(4)];
        W.Scan[] progressive = [new([0], 0, 0, 0, 1), new([0], 0, 0, 1, 0), new([0], 1, 63, 0, 0)];
        var prog = W.Huffman(64, 16, comps, quant, progressive, 0xC2, i => i == 0 ? E3FlatTables : null);
        var sequential = W.Huffman(64, 16, comps, quant, [new W.Scan([0], 0, 63, 0, 0)], 0xC0, i => i == 0 ? E3FlatTables : null);

        var refinement = E3ScanStarts(prog)[1];
        var data = refinement + 2 + (prog[refinement + 2] << 8 | prog[refinement + 3]);
        Assert.Equal([0xFF, 0x00, 0xFF, 0x00], prog[data..(data + 4)]);
        Assert.Equal([0xFF, 0xDA], prog[(data + 4)..(data + 6)]);

        var expected = JpegDecoder.Decode(sequential);
        var image = JpegDecoder.Decode(prog);
        Assert.False(expected.Damaged);
        Assert.False(image.Damaged);
        Assert.Equal(expected.Samples, image.Samples);
    }

    /// <summary>
    /// ITU-T T.81, F.2.2.5, sentence 7 (only RSTm may occur within Huffman coded data) for the copies PDF-Knead writes: a page with a grey
    /// baseline JPEG (DCTDecode) of 256 × 256 at 288 dpi into whose Huffman data a whole DHT segment is put about halfway — the decoder reads
    /// it as damaged. Saved, and compressed with the preset „E-Book“, the image keeps its data byte for byte in both copies, and nothing counts
    /// as written anew from damaged data (<see cref="PdfSaveResult.DamagedDataRewritten"/> 0; docs/FEHLERGEDAECHTNIS.md, No. 1446); the same
    /// image without the segment is packed anew by the compression.
    /// </summary>
    [Fact]
    public void Edv2_JpegWithAMarkerInItsData_SavedAndCompressed_KeptByteForByte()
    {
        byte[][] quant = [W.Quant(4)];
        var whole = W.Baseline(256, 256, W.Components(256, 256, 1, 1, 1, quant), quant, withTables: true);
        var damaged = E7Inserted(whole, 0.5, E7Dht);
        Assert.False(JpegDecoder.Decode(whole).Damaged);
        Assert.True(JpegDecoder.Decode(damaged).Damaged);

        byte[] Page(byte[] jpeg) => ImageInfoTests.OnePage("q 64 0 0 64 100 100 cm /Im Do Q", ("Im", new PdfStream(TestPdf.Dict(
            ("Type", TestPdf.N("XObject")), ("Subtype", TestPdf.N("Image")), ("Width", PdfInteger.Of(256)), ("Height", PdfInteger.Of(256)),
            ("BitsPerComponent", PdfInteger.Of(8)), ("ColorSpace", TestPdf.N("DeviceGray")), ("Filter", TestPdf.N("DCTDecode"))), jpeg)));
        (byte[] Data, PdfSaveResult Result) Written(byte[] jpeg, PdfSaveOptions options)
        {
            using var doc = PdfDocument.Open(Page(jpeg));
            using var output = new MemoryStream();
            var result = PdfWriter.Write(doc, PageItem.From(doc), output, options);
            using var copy = PdfDocument.Open(output.ToArray());
            var image = Assert.IsType<PdfStream>(copy.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im")));
            return (copy.GetRawStreamData(image), result);
        }

        var ebook = new PdfSaveOptions { Compression = CompressionSettings.For(CompressionPreset.EBook), ImageCodec = SkiaImageCodec.Instance };
        Assert.NotEqual(whole, Written(whole, ebook).Data);
        foreach (var (way, options) in new[] { ("Speichern", new PdfSaveOptions()), ("Komprimieren „E-Book“", ebook) })
        {
            var (data, result) = Written(damaged, options);
            Assert.True(damaged.AsSpan().SequenceEqual(data), way + ": die Daten des Bildes sind nicht mehr dieselben");
            Assert.Equal(0, result.DamagedDataRewritten);
        }
    }
}
