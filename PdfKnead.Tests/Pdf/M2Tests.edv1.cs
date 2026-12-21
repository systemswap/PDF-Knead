using PdfKnead.Core.Pdf.Filters.Jpeg;
using W = PdfKnead.Tests.Pdf.TestJpegWriter;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, part M2e, the tests its review asked for on the side of the decoder: the conditioning of the arithmetic coding at
/// SOI and in images coded with Huffman tables, the markers before the frame header, the frame and scan headers (sample precision, the sizes of
/// the components, the order of the data units of an interleaved scan, a second scan of a component, a Huffman destination no DHT defines) and
/// arithmetic data with a marker an encoder should have resolved or a X'FF' whose stuffed zero is missing — each written from the sentences of
/// ITU-T T.81 (09/1992). The images come from the test writer (<see cref="TestJpegWriter"/>) or are put together byte by byte.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers

    /// <summary>The marker segments between SOI and the first SOS of a JPEG, each whole, and the rest from the SOS marker on.</summary>
    private static (List<byte[]> Segments, byte[] Tail) Edv1Split(byte[] jpeg)
    {
        Assert.True(jpeg[0] == 0xFF && jpeg[1] == 0xD8);
        var segments = new List<byte[]>();
        var at = 2;
        while (jpeg[at + 1] != 0xDA)
        {
            Assert.Equal(0xFF, jpeg[at]);
            var length = jpeg[at + 2] << 8 | jpeg[at + 3];
            segments.Add(jpeg[at..(at + 2 + length)]);
            at += 2 + length;
        }
        return (segments, jpeg[at..]);
    }

    /// <summary>SOI, the segments in the order given, then the rest (from the SOS marker on).</summary>
    private static byte[] Edv1Join(IEnumerable<byte[]> segments, byte[] rest) => [0xFF, 0xD8, .. segments.SelectMany(s => s), .. rest];

    // ------------------------------------------------------------ the conditioning of the arithmetic coding

    /// <summary>
    /// ITU-T T.81, E.2.1, sentence 4 with 4.3, sentence 23, F.1.4.4.1.4 and F.1.4.4.2.1: SOI sets the conditioning of the arithmetic coding to
    /// its defaults, L = 0 and U = 1 for every DC table, Kx = 5 for every AC table; table-specification data before an image change none of them.
    /// Table-specification data (SOI, DQT, DAC, EOI) with a DAC segment for DC table 0 alone (L = 2, U = 5), and with one for AC table 0 alone
    /// (Kx = 40), each followed in the same data by SOI and an arithmetically coded grey image without DAC, coded with the defaults: the image
    /// reads as alone, nothing reported. Each condition counts by itself in this image: the same DAC segment inside it, before its scan, changes
    /// the samples — its DC differences fall in other classes under the two pairs of bounds (F.1.4.4.1.2), and its AC values of magnitude 2 and
    /// more at k = 6 to 40 take other bins under Kx = 40 than under Kx = 5 (F.1.4.4.2). Both conditions in one DAC segment:
    /// <see cref="EvSoi_SetsTheArithmeticConditioningToItsDefaults"/>.
    /// </summary>
    [Fact]
    public void Edv1_TableDataWithAQuantisationTableAndADac_DcAndAcConditionsEachSetBackAtSoi()
    {
        byte[][] quant = [W.Quant(4)];
        var comps = W.Components(64, 64, 1, 1, 1, quant);
        // the coefficients reach every condition: DC differences of 1 and 2 (small under L = 0, in the class of zero under L = 2), of 3 to 32
        // (large under U = 1, small under U = 5), above 32 (large under both); AC values of magnitude 2 and more between k = 6 and 40
        var blocks = comps[0].Blocks.SelectMany(row => row).ToArray();
        var differences = blocks.Select((b, i) => Math.Abs(b[0] - (i == 0 ? 0 : blocks[i - 1][0]))).ToArray();
        Assert.Contains(differences, d => d is 1 or 2);
        Assert.Contains(differences, d => d is > 2 and <= 32);
        Assert.Contains(differences, d => d > 32);
        Assert.Contains(blocks, b => Enumerable.Range(6, 35).Any(k => Math.Abs((int)b[k]) >= 2));

        var image = W.Write(64, 64, comps, quant);
        var alone = JpegDecoder.Decode(image);
        Assert.False(alone.Damaged);
        foreach (var dac in new[] { E9Segment(0xCC, 0x00, 0x52), E9Segment(0xCC, 0x10, 40) })
        {
            var inside = JpegDecoder.Decode(W.Write(64, 64, comps, quant, beforeScan: i => i == 0 ? dac : null));
            Assert.NotEqual(alone.Samples, inside.Samples);
            byte[] tables = [0xFF, 0xD8, .. E9Segment(0xDB, [0, .. quant[0]]), .. dac, 0xFF, 0xD9];
            var behind = JpegDecoder.Decode([.. tables, .. image]);
            Assert.False(behind.Damaged);
            Assert.Equal(alone.Samples, behind.Samples);
        }
    }

    /// <summary>
    /// ITU-T T.81, E.2.1, sentence 4 and B.2.1: SOI sets the conditioning of the arithmetic coding to its defaults; a second SOI that does not
    /// follow the EOI of table-specification data breaks the order of the data. An arithmetically coded grey image coded with the defaults,
    /// before whose segments stand SOI and a DAC segment of other conditions (L = 2, U = 5, Kx = 40), then the image's own SOI: the second SOI is
    /// passed over and sets the defaults — the samples are those of the image alone, which the DAC segment inside the image would change — and
    /// the image is reported as damaged (S-A A328).
    /// </summary>
    [Fact]
    public void Edv1_SoiDacSoiBeforeAnArithmeticImage_DefaultsHold_ReportedDamaged()
    {
        byte[][] quant = [W.Quant(4)];
        var comps = W.Components(48, 32, 1, 1, 1, quant);
        var image = W.Write(48, 32, comps, quant);
        var dac = E9Segment(0xCC, 0x00, 0x52, 0x10, 40);
        var alone = JpegDecoder.Decode(image);
        Assert.False(alone.Damaged);
        Assert.NotEqual(alone.Samples, JpegDecoder.Decode(W.Write(48, 32, comps, quant, beforeScan: i => i == 0 ? dac : null)).Samples);
        var behind = JpegDecoder.Decode([0xFF, 0xD8, .. dac, .. image]);
        Assert.True(behind.Damaged);
        Assert.Equal(alone.Samples, behind.Samples);
    }

    /// <summary>
    /// ITU-T T.81, Annex D, sentence 2 with B.1.1.3 (Table B.1) and E.2.1, sentence 26: arithmetic coding is used in any process but the baseline
    /// one, the frame marker says which (SOF9 and SOF10 arithmetic, SOF0 baseline with Huffman coding), and DAC segments are interpreted by the
    /// processes with arithmetic coding. (a) An arithmetically coded grey image with its DAC segment, the frame marker SOF9 replaced by SOF0,
    /// without DHT: the data are not decoded arithmetically — they are read as Huffman data with the typical tables of K.3, which the decoder
    /// takes for the destinations 0 and 1 where no DHT defined them (S-A A102): the samples those of the same data with these tables given in DHT
    /// segments, not those of the arithmetic image, and the image is reported as damaged. (b) A baseline image with a DAC segment of other
    /// conditions before its scan: the samples as without it, nothing reported.
    /// </summary>
    [Fact]
    public void Edv1_FrameMarkerDecidesTheCoding_ArithmeticDataUnderSof0ReadAsHuffman_DacInABaselineImagePassedOver()
    {
        byte[][] quant = [W.Quant(4)];
        var comps = W.Components(32, 32, 1, 1, 1, quant);
        var arithmetic = W.Write(32, 32, comps, quant, conditioning: new W.Conditioning([(1, 3)], [20]));
        var underSof0 = (byte[])arithmetic.Clone();
        underSof0[TeSegment(arithmetic, 0xC9) + 1] = 0xC0;
        var sos = TeSegment(underSof0, 0xDA);
        byte[] dht = [.. E9Segment(0xC4, [0x00, .. W.Typical[0].Counts, .. W.Typical[0].Symbols]),
            .. E9Segment(0xC4, [0x10, .. W.Typical[2].Counts, .. W.Typical[2].Symbols])];
        byte[] withTables = [.. underSof0[..sos], .. dht, .. underSof0[sos..]];
        var asArithmetic = JpegDecoder.Decode(arithmetic);
        var read = JpegDecoder.Decode(underSof0);
        Assert.False(asArithmetic.Damaged);
        Assert.True(read.Damaged);
        Assert.Equal(JpegDecoder.Decode(withTables).Samples, read.Samples);
        Assert.NotEqual(asArithmetic.Samples, read.Samples);

        var baseline = W.Baseline(32, 32, comps, quant, withTables: true);
        var scan = TeSegment(baseline, 0xDA);
        var withDac = JpegDecoder.Decode([.. baseline[..scan], .. E9Segment(0xCC, 0x00, 0x52, 0x10, 40), .. baseline[scan..]]);
        Assert.False(withDac.Damaged);
        Assert.Equal(JpegDecoder.Decode(baseline).Samples, withDac.Samples);
    }

    /// <summary>
    /// ITU-T T.81, B.2.4.3 (Table B.6) with E.2.1, sentence 26: the DAC segment conditions the arithmetic coding; Table B.6 gives no values for
    /// the processes with Huffman coding, whose decoders have no use for it. A baseline grey image with a DAC segment of the defaults before its
    /// frame header (DC table 0: L = 0, U = 1; AC table 0: Kx = 5): the samples as without it, nothing reported.
    /// </summary>
    [Fact]
    public void Edv1_BaselineImageWithADacOfTheDefaultsBeforeTheFrame_SameSamplesNotDamaged()
    {
        byte[][] quant = [W.Quant(4)];
        var jpeg = W.Baseline(32, 16, W.Components(32, 16, 1, 1, 1, quant), quant, withTables: true);
        var image = JpegDecoder.Decode([0xFF, 0xD8, .. E9Segment(0xCC, 0x00, 0x10, 0x10, 5), .. jpeg.AsSpan(2)]);
        Assert.False(image.Damaged);
        Assert.Equal(JpegDecoder.Decode(jpeg).Samples, image.Samples);
    }

    /// <summary>
    /// ITU-T T.81, B.2.4.3 (Table B.6: Kx from 1 to 63): a DAC segment that gives an AC table Kx = 0 is refused — in a baseline image, which
    /// would not use it, as in an arithmetically coded one.
    /// </summary>
    [Fact]
    public void Edv1_DacWithKxZero_RefusedInABaselineImageAsInAnArithmeticOne()
    {
        byte[][] quant = [W.Quant(4)];
        var comps = W.Components(32, 16, 1, 1, 1, quant);
        var dac = E9Segment(0xCC, 0x10, 0);
        foreach (var jpeg in new[] { W.Baseline(32, 16, comps, quant, withTables: true), W.Write(32, 16, comps, quant) })
            Assert.Throws<JpegException>(() => JpegDecoder.Decode([0xFF, 0xD8, .. dac, .. jpeg.AsSpan(2)]));
    }

    // ------------------------------------------------------------ arithmetic data at a marker

    /// <summary>
    /// ITU-T T.81, D.1.6, sentences 49, 53, 58 and 59: an encoder that holds back an unresolved carry resolves it before the data leave it — a
    /// temporary marker X'FF01' left in the data is no part of a valid segment; X'FF' followed by a byte other than zero is a marker (B.1.1.2),
    /// and at a marker the decoder supplies zero bits (D.1.8, sentence 19). An arithmetically coded grey image of eight rows of blocks with
    /// X'FF' X'01' put between two bytes of its scan at about two thirds of the data (next to no X'FF'): the image comes at full size, its first
    /// row of blocks as in the intact image, the bytes behind the marker are passed over to the next marker (S-A A101), and the image is
    /// reported as damaged.
    /// </summary>
    [Fact]
    public void Edv1_ArithmeticScanWithAnUnresolvedTemporaryMarker_FullSizeFirstRowKept_ReportedDamaged()
    {
        byte[][] quant = [W.Quant(4)];
        var jpeg = W.Write(64, 64, W.Components(64, 64, 1, 1, 1, quant), quant);
        var sos = TeSegment(jpeg, 0xDA);
        var start = sos + 2 + (jpeg[sos + 2] << 8 | jpeg[sos + 3]);
        var end = jpeg.Length - 2;
        var at = start + 2 * (end - start) / 3;
        while (jpeg[at - 1] == 0xFF || jpeg[at] == 0xFF) at++;
        Assert.True(at < end);
        byte[] marked = [.. jpeg[..at], 0xFF, 0x01, .. jpeg[at..]];

        var intact = JpegDecoder.Decode(jpeg);
        var image = JpegDecoder.Decode(marked);
        Assert.False(intact.Damaged);
        Assert.True(image.Damaged);
        Assert.Equal((64, 64), (image.Width, image.Height));
        Assert.Equal(intact.Samples.AsSpan(0, 64 * 8).ToArray(), image.Samples.AsSpan(0, 64 * 8).ToArray());
        Assert.NotEqual(intact.Samples, image.Samples);
    }

    /// <summary>
    /// ITU-T T.81, D.1.8, sentence 16: stuffed zero bytes are not discarded — a X'FF' that ends the data of a segment without its zero stands
    /// right before the marker, and X'FF' bytes before a marker are fill bytes (B.1.1.2). Decisions of one bin coded by the test writer's
    /// encoder, searched over sequences until the segment ends with a X'FF' and its stuffed zero; with the zero left out and X'FFD9' behind, the
    /// decoder takes that X'FF' as a fill byte before the marker and supplies zero bits from there: the same decisions as from the segment that
    /// ends before that X'FF'. In at least one of the sequences found these decisions differ from the coded ones, so the X'FF' is data there
    /// and its reading counts.
    /// </summary>
    [Fact]
    public void Edv1_ArithmeticSegmentEndingInFfWithoutItsStuffedZero_FfTakenAsAFillByteBeforeTheMarker()
    {
        var found = 0;
        var differs = false;
        for (var seed = 0; seed < 50_000 && found < 3; seed++)
        {
            var rng = new Random(seed);
            var decisions = new byte[200 + seed % 300];
            for (var i = 0; i < decisions.Length; i++) decisions[i] = (byte)(rng.Next(100) < 5 + seed % 45 ? 1 : 0);
            var coder = new W.Coder();
            var stats = new byte[1];
            foreach (var d in decisions) coder.Code(stats, 0, d);
            var coded = coder.Flush();
            if (coded.Length < 4 || coded[^2] != 0xFF || coded[^1] != 0) continue;
            found++;
            Assert.Equal(decisions, JpegArithmetic.DecisionsOfOneBin([.. coded, 0xFF, 0xD9], decisions.Length));
            var withoutItsZero = JpegArithmetic.DecisionsOfOneBin([.. coded[..^1], 0xFF, 0xD9], decisions.Length);
            var beforeTheFf = JpegArithmetic.DecisionsOfOneBin([.. coded[..^2], 0xFF, 0xD9], decisions.Length);
            Assert.Equal(beforeTheFf, withoutItsZero);
            differs |= !beforeTheFf.AsSpan().SequenceEqual(decisions);
        }
        Assert.True(found >= 3, $"nur {found} Folgen mit X'FF' 00 am Ende gefunden");
        Assert.True(differs, "das X'FF' am Ende war in keiner Folge Teil der Daten");
    }

    // ------------------------------------------------------------ markers before the frame header

    /// <summary>
    /// ITU-T T.81, J.2.1, sentences 23, 25c and 25d: the markers that may precede the frame header — table specifications, the restart interval,
    /// comments — are interpreted until the SOF marker is found, as far as the decoding needs them. DHT, DRI and COM before the frame header of a
    /// baseline grey image with restart intervals of two MCUs, and DAC, DRI and COM before that of an arithmetically coded one with restart
    /// intervals and other conditions (L = 2, U = 5, Kx = 40): each image reads as the same image with these segments behind the frame header,
    /// nothing reported. The segments matter: without its DRI the first image does not read so, without its DAC the second.
    /// </summary>
    [Fact]
    public void Edv1_TablesRestartIntervalAndCommentBeforeTheFrameHeader_ReadAsBehindIt()
    {
        byte[][] quant = [W.Quant(4)];
        var comps = W.Components(32, 32, 1, 1, 1, quant);
        var huffman = W.Huffman(32, 32, comps, quant, [new W.Scan([0], 0, 63, 0, 0)], 0xC0, i => i == 0 ? EvTypical() : null, restartInterval: 2);
        var arithmetic = W.Write(32, 32, comps, quant, restartInterval: 2, conditioning: new W.Conditioning([(2, 5)], [40]));
        var comment = E9Segment(0xFE, [.. "Kommentar vor dem Bildkopf"u8]);
        foreach (var (jpeg, needed) in new[] { (huffman, (byte)0xDD), (arithmetic, (byte)0xCC) })
        {
            var (segments, rest) = Edv1Split(jpeg);
            var frame = Assert.Single(segments, s => s[1] is 0xC0 or 0xC9);
            Assert.True(segments.IndexOf(frame) < segments.FindIndex(s => s[1] == needed));
            var behind = JpegDecoder.Decode(Edv1Join([.. segments, comment], rest));
            var before = JpegDecoder.Decode(Edv1Join([.. segments.Where(s => s != frame), comment, frame], rest));
            Assert.False(behind.Damaged);
            Assert.False(before.Damaged);
            Assert.Equal(behind.Samples, before.Samples);
            var without = JpegDecoder.Decode(Edv1Join(segments.Where(s => s[1] != needed), rest));
            Assert.True(without.Damaged || !without.Samples.AsSpan().SequenceEqual(behind.Samples));
        }
    }

    /// <summary>
    /// ITU-T T.81, B.1.1.3 (Table B.1): X'FFC8' (JPG) and X'FFF0' to X'FFFD' (JPGn) are reserved and start segments, X'FFD0' to X'FFD7' (RSTm)
    /// stand alone. A baseline grey image of 32 × 16 before whose frame header stand a JPG segment whose content looks like a frame header of
    /// 99 × 77, X'FFD0', a segment X'FFF0', X'FFD7' and a segment X'FFFD': JPG is no frame header and is passed over by its length like the JPGn
    /// segments, the restart markers change nothing — the decoder gives the samples of the image without them, nothing reported, and
    /// <see cref="JpegDecoder.ReadFrame"/> gives the size of the real frame header.
    /// </summary>
    [Fact]
    public void Edv1_JpgAndJpgnSegmentsAndRestartMarkersBeforeTheFrame_PassedOver()
    {
        byte[][] quant = [W.Quant(4)];
        var jpeg = W.Baseline(32, 16, W.Components(32, 16, 1, 1, 1, quant), quant, withTables: true);
        byte[] extra = [.. E9Segment(0xC8, 8, 0, 77, 0, 99, 1, 1, 0x11, 0), 0xFF, 0xD0, .. E9Segment(0xF0, 1, 2), 0xFF, 0xD7, .. E9Segment(0xFD, 3, 4)];
        byte[] data = [0xFF, 0xD8, .. extra, .. jpeg.AsSpan(2)];
        var image = JpegDecoder.Decode(data);
        Assert.False(image.Damaged);
        Assert.Equal((32, 16), (image.Width, image.Height));
        Assert.Equal(JpegDecoder.Decode(jpeg).Samples, image.Samples);
        var frame = JpegDecoder.ReadFrame(data);
        Assert.NotNull(frame);
        Assert.Equal((32, 16, 0xC0), (frame.Value.Width, frame.Value.Height, frame.Value.Marker));
    }

    // ------------------------------------------------------------ frame and scan headers

    /// <summary>
    /// ITU-T T.81, Annex G, sentences 1 to 3: the progressive processes come with 8-bit and with 12-bit samples; PDF keeps one byte per
    /// component (ISO 32000-2, 7.4.8), and the decoder reads 8-bit samples only. A progressive frame header with P = 12 — SOF2 with Huffman
    /// tables, SOF10 — and a scan: refused as an extended sequential frame header (SOF1) with P = 12 is.
    /// </summary>
    [Theory]
    [InlineData(0xC2)]
    [InlineData(0xCA)]
    public void Edv1_ProgressiveFrameOfTwelveBits_RefusedAsAnExtendedOne(int marker)
    {
        static byte[] Frame(byte marker) => E3Segment(marker, 12, 0, 8, 0, 16, 1, 1, 0x11, 0);
        var dcFirst = E3Segment(0xDA, 1, 1, 0x00, 0, 0, 0);
        var extended = Assert.Throws<JpegException>(() => JpegDecoder.Decode(E3Jpeg(E3Dqt, Frame(0xC1), E3Dht, E3Sos(1), [0x00])));
        byte[][] parts = marker == 0xC2 ? [E3Dqt, Frame((byte)marker), E3Dht, dcFirst, [0x00]] : [E3Dqt, Frame((byte)marker), dcFirst, [0x00]];
        var progressive = Assert.Throws<JpegException>(() => JpegDecoder.Decode(E3Jpeg(parts)));
        Assert.Equal(extended.Message, progressive.Message);
    }

    /// <summary>
    /// ITU-T T.81, A.1.1, sentences 11 to 18: the example of an image of 512 × 512 with three components sampled 4 × 1, 2 × 2 and 1 × 1 has
    /// Hmax = 4, Vmax = 2 and components of 512 × 256, 256 × 512 and 128 × 256 samples. The decoder lays out its components with
    /// <see cref="JpegDecoder.ComponentSize"/>: these sizes, and 64 × 32, 32 × 64 and 16 × 32 blocks for a scan of a component alone (A.2.2). An
    /// image of these factors, coded once in one interleaved scan and once with a scan for each component alone — which covers exactly the
    /// component's own blocks —, decodes to the same samples, nothing reported.
    /// </summary>
    [Fact]
    public void Edv1_ComponentSizesOfTheExampleInA11()
    {
        Assert.Equal((512, 256, 64, 32), JpegDecoder.ComponentSize(512, 512, 4, 1, 4, 2));
        Assert.Equal((256, 512, 32, 64), JpegDecoder.ComponentSize(512, 512, 2, 2, 4, 2));
        Assert.Equal((128, 256, 16, 32), JpegDecoder.ComponentSize(512, 512, 1, 1, 4, 2));

        (int H, int V)[] factors = [(4, 1), (2, 2), (1, 1)];
        byte[][] quant = [W.Quant(2), W.Quant(4)];
        // blocks over the grid of whole MCUs (16 × 32 MCUs of 32 × 16 pixels), from a single-component image of exactly that many blocks
        var comps = factors.Select((f, i) => new W.Component(i + 1, f.H, f.V, Math.Min(i, 1), Math.Min(i, 1), Math.Min(i, 1),
            W.Components(16 * f.H * 8, 32 * f.V * 8, 1, 1, 1, [quant[Math.Min(i, 1)]])[0].Blocks)).ToArray();
        var interleaved = JpegDecoder.Decode(W.Huffman(512, 512, comps, quant, [new W.Scan([0, 1, 2], 0, 63, 0, 0)], 0xC0,
            i => i == 0 ? EvTypical() : null));
        var alone = JpegDecoder.Decode(W.Huffman(512, 512, comps, quant, [.. Enumerable.Range(0, 3).Select(c => new W.Scan([c], 0, 63, 0, 0))], 0xC0,
            i => i == 0 ? EvTypical() : null));
        Assert.False(interleaved.Damaged);
        Assert.False(alone.Damaged);
        Assert.Equal((512, 512), (alone.Width, alone.Height));
        Assert.Equal(interleaved.Samples, alone.Samples);
    }

    /// <summary>
    /// ITU-T T.81, A.2.3, sentences 5 and 6 with Figure A.3: in an interleaved scan of four components sampled 2 × 2, 2 × 1, 1 × 2 and 1 × 1 an
    /// MCU holds the data units of the top-left region of Cs1 (left to right, top to bottom), then those of the same region of Cs2, Cs3 and
    /// Cs4; the next MCU takes the next region to the right. A baseline image of three MCUs by two (48 × 32), coded here byte by byte in the
    /// order of the figure — MCU 1 to 4 as the figure lists them, 5 and 6 on the same rule —, each data unit a flat block of a level of its own:
    /// the decoder puts every data unit at the component and the place the figure gives (each read at the middle of its block, where the
    /// upsampling of a flat block keeps its level), nothing reported.
    /// </summary>
    [Fact]
    public void Edv1_InterleavedScanOfFourComponents_DataUnitsInTheOrderOfFigureA3()
    {
        (int H, int V)[] factors = [(2, 2), (2, 1), (1, 2), (1, 1)];
        // the data units of each MCU as (component, row, column of the component's blocks)
        (int C, int Row, int Col)[][] mcus =
        [
            [(0, 0, 0), (0, 0, 1), (0, 1, 0), (0, 1, 1), (1, 0, 0), (1, 0, 1), (2, 0, 0), (2, 1, 0), (3, 0, 0)],
            [(0, 0, 2), (0, 0, 3), (0, 1, 2), (0, 1, 3), (1, 0, 2), (1, 0, 3), (2, 0, 1), (2, 1, 1), (3, 0, 1)],
            [(0, 0, 4), (0, 0, 5), (0, 1, 4), (0, 1, 5), (1, 0, 4), (1, 0, 5), (2, 0, 2), (2, 1, 2), (3, 0, 2)],
            [(0, 2, 0), (0, 2, 1), (0, 3, 0), (0, 3, 1), (1, 1, 0), (1, 1, 1), (2, 2, 0), (2, 3, 0), (3, 1, 0)],
            [(0, 2, 2), (0, 2, 3), (0, 3, 2), (0, 3, 3), (1, 1, 2), (1, 1, 3), (2, 2, 1), (2, 3, 1), (3, 1, 1)],
            [(0, 2, 4), (0, 2, 5), (0, 3, 4), (0, 3, 5), (1, 1, 4), (1, 1, 5), (2, 2, 2), (2, 3, 2), (3, 1, 2)],
        ];
        var units = mcus.SelectMany(m => m).ToArray();
        static int Level(int unit) => 20 + 4 * unit;   // 20 … 232: a level of its own for each of the 54 data units

        // the entropy-coded data (ITU-T T.81, F.1.2): per data unit its DC difference and the end of block, with the tables of TestJpegWriter.Flat
        var data = new List<byte>();
        int buffer = 0, count = 0;
        void Put(int value, int length)
        {
            for (var i = length - 1; i >= 0; i--)
            {
                buffer = buffer << 1 | (value >> i & 1);
                if (++count < 8) continue;
                data.Add((byte)buffer);
                if (buffer == 0xFF) data.Add(0);
                buffer = count = 0;
            }
        }
        var prediction = new int[4];
        for (var u = 0; u < units.Length; u++)
        {
            var c = units[u].C;
            var dc = 8 * (Level(u) - 128);                  // all quantisation steps 1: a flat block of the level
            var diff = dc - prediction[c];
            prediction[c] = dc;
            var size = diff == 0 ? 0 : 32 - int.LeadingZeroCount(Math.Abs(diff));
            Put(size, 4);                                   // the DC table: category s has the code s of four bits
            Put(diff < 0 ? diff + (1 << size) - 1 : diff, size);
            Put(0, 8);                                      // the AC table: the end of block (X'00') has the code 0 of eight bits
        }
        while (count != 0) Put(1, 1);
        var (dcTable, acTable) = (W.Flat(false), W.Flat(true));
        byte[] jpeg =
        [
            0xFF, 0xD8,
            .. E9Segment(0xDB, [0, .. Enumerable.Repeat((byte)1, 64)]),
            .. E9Segment(0xC0, [8, 0, 32, 0, 48, 4, .. factors.SelectMany((f, i) => new[] { (byte)(i + 1), (byte)(f.H << 4 | f.V), (byte)0 })]),
            .. E9Segment(0xC4, [0x00, .. dcTable.Counts, .. dcTable.Symbols]),
            .. E9Segment(0xC4, [0x10, .. acTable.Counts, .. acTable.Symbols]),
            .. E9Segment(0xDA, 4, 1, 0x00, 2, 0x00, 3, 0x00, 4, 0x00, 0, 63, 0),
            .. data,
            0xFF, 0xD9,
        ];

        var image = JpegDecoder.Decode(jpeg);
        Assert.False(image.Damaged);
        Assert.Equal((48, 32, 4), (image.Width, image.Height, image.Channels));
        var wrong = new List<string>();
        for (var u = 0; u < units.Length; u++)
        {
            var (c, row, col) = units[u];
            var (h, v) = factors[c];
            // the middle of the block in the image: Hmax = Vmax = 2
            int x = (8 * col + 4) * 2 / h, y = (8 * row + 4) * 2 / v;
            var read = image.Samples[(y * 48 + x) * 4 + c];
            if (read != Level(u)) wrong.Add($"MCU {u / 9 + 1}, Dateneinheit {u % 9 + 1} (Cs{c + 1}, Zeile {row}, Spalte {col}): {read} statt {Level(u)}");
        }
        Assert.Empty(wrong);
    }

    /// <summary>
    /// ITU-T T.81, 3.1.116: in a sequential process each component is coded within a single scan. A sequential grey image (SOF0) with two whole
    /// scans of its component, the first of a bright image (level 208), the second of a dark one (level 48): the second scan is passed over, the
    /// samples are those of the first, and the image is reported as damaged.
    /// </summary>
    [Fact]
    public void Edv1_SequentialImageWithASecondScanOfItsComponent_SecondPassedOver_ReportedDamaged()
    {
        byte[][] quant = [W.Quant(4)];
        static W.Component Flat(short dc) =>
            new(1, 1, 1, 0, 0, 0, [.. Enumerable.Range(0, 2).Select(_ => Enumerable.Range(0, 4).Select(_ => { var z = new short[64]; z[0] = dc; return z; }).ToArray())]);
        var bright = W.Baseline(32, 16, [Flat(640)], quant, withTables: true);
        var dark = W.Baseline(32, 16, [Flat(-640)], quant, withTables: true);
        byte[] twice = [.. bright.AsSpan(0, bright.Length - 2), .. dark.AsSpan(TeSegment(dark, 0xDA))];

        var first = JpegDecoder.Decode(bright);
        Assert.False(first.Damaged);
        Assert.All(first.Samples, s => Assert.Equal(208, s));
        Assert.All(JpegDecoder.Decode(dark).Samples, s => Assert.Equal(48, s));
        var image = JpegDecoder.Decode(twice);
        Assert.True(image.Damaged);
        Assert.Equal(first.Samples, image.Samples);
    }

    /// <summary>
    /// ITU-T T.81, B.2.4.2, sentence 58: a destination for which no Huffman table was ever defined gives unpredictable results when a scan
    /// header names it; the typical tables of K.3 stand in for the destinations 0 and 1 only (S-A A102). An image with an extended sequential
    /// frame header (SOF1), three components (Adobe marker with transform 0, so each channel is its component) in a scan each, whose second
    /// component takes DC table 2 — in a second image AC table 3 — while the DHT segment of that destination is left out, all other tables
    /// given: that scan is passed over, its component stays grey (128), the other two as in the image with the table given, and the image is
    /// reported as damaged.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Edv1_ExtendedImageNamingAHuffmanDestinationNoDhtDefines_ScanPassedOver_ComponentGrey(int tableClass)
    {
        byte[][] quant = [W.Quant(4), W.Quant(6)];
        var comps = W.Components(32, 16, 3, 1, 1, quant);
        var destination = tableClass == 0 ? 2 : 3;
        comps[1] = tableClass == 0 ? comps[1] with { Td = 2 } : comps[1] with { Ta = 3 };
        var tables = EvTypical();
        tables[(tableClass, destination)] = W.Typical[tableClass == 0 ? 1 : 3];
        W.Scan[] scans = [.. Enumerable.Range(0, 3).Select(i => new W.Scan([i], 0, 63, 0, 0))];
        var given = W.Huffman(32, 16, comps, quant, scans, 0xC1, i => i == 0 ? tables : null);
        given = [0xFF, 0xD8, .. EvAdobe(0), .. given.AsSpan(2)];
        var (segments, rest) = Edv1Split(given);
        var kept = segments.Where(s => !(s[1] == 0xC4 && s[4] == (tableClass << 4 | destination))).ToList();
        Assert.Equal(segments.Count - 1, kept.Count);

        var reference = JpegDecoder.Decode(given);
        var image = JpegDecoder.Decode(Edv1Join(kept, rest));
        Assert.False(reference.Damaged);
        Assert.True(image.Damaged);
        Assert.Equal(3, image.Channels);
        for (var i = 0; i < 32 * 16; i++)
        {
            Assert.Equal(reference.Samples[3 * i], image.Samples[3 * i]);
            Assert.Equal(128, image.Samples[3 * i + 1]);
            Assert.Equal(reference.Samples[3 * i + 2], image.Samples[3 * i + 2]);
        }
        Assert.Contains(reference.Samples.Where((_, i) => i % 3 == 1), s => s != 128);
    }
}
