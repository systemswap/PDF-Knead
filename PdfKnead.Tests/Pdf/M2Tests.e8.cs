using PdfKnead.Core.Pdf.Filters.Jpeg;
using W = PdfKnead.Tests.Pdf.TestJpegWriter;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list e8: ITU-T T.81, G.1.1.1.1 (spectral selection), G.1.1.1.2 (successive approximation), G.1.2.3 (the Huffman
/// coding of refinement scans) and J.2.1 (the markers before the frame) — written from the sentences of the standard, on the side of
/// reading. The images come from the test writer (<see cref="TestJpegWriter"/>) or from crafted segments (<see cref="E3Segment"/>).
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>A progressive Huffman image of the test writer with these scans, the tables of all classes in destinations 0 and 1.</summary>
    private static JpegImage E8Progressive(W.Component[] comps, params W.Scan[] scans) =>
        JpegDecoder.Decode(W.Huffman(40, 24, comps, E1Quant, scans, 0xC2, index => index == 0 ? E3FlatTables : null));

    /// <summary>A progressive scan header of one component (identifier 1, tables 0) for the band Ss–Se with Ah and Al.</summary>
    private static byte[] E8Sos(int ss, int se, int ah, int al) => E3Segment(0xDA, 1, 1, 0x00, (byte)ss, (byte)se, (byte)(ah << 4 | al));

    // ------------------------------------------------------------ G.1.1.1.1

    /// <summary>
    /// ITU-T T.81, G.1.1.1.1, sentences 1–6: the zig-zag sequence is split into bands, one band per scan; DC is coded apart from AC and only DC
    /// scans interleave components; apart from the first DC scans the bands need not follow the zig-zag order. Three components: the DC scan
    /// interleaved, then per component the band 6–63 before the band 1–5 — the same samples as with the bands in zig-zag order and as the
    /// sequential image, nothing reported damaged.
    /// </summary>
    [Fact]
    public void E8BandsAgainstTheZigZagOrder_SameSamples()
    {
        var comps = W.Components(40, 24, 3, 1, 1, E1Quant);
        var sequential = JpegDecoder.Decode(W.Baseline(40, 24, comps, E1Quant, withTables: true));
        var inOrder = E8Progressive(comps, [new([0, 1, 2], 0, 0, 0, 0), .. Enumerable.Range(0, 3).SelectMany(c => new W.Scan[] { new([c], 1, 5, 0, 0), new([c], 6, 63, 0, 0) })]);
        var reversed = E8Progressive(comps, [new([0, 1, 2], 0, 0, 0, 0), .. Enumerable.Range(0, 3).SelectMany(c => new W.Scan[] { new([c], 6, 63, 0, 0), new([c], 1, 5, 0, 0) })]);
        Assert.False(inOrder.Damaged);
        Assert.False(reversed.Damaged);
        Assert.Equal(sequential.Samples, inOrder.Samples);
        Assert.Equal(inOrder.Samples, reversed.Samples);
    }

    /// <summary>
    /// ITU-T T.81, G.1.1.1.1, sentence 7: for each component a first DC scan precedes its AC scans — data that break it are read as they come
    /// (S-A A99: the bands do not depend on each other). An AC scan of the band 1–63 with its non-zero coefficients before the DC scan of the
    /// same component gives the samples of the image with the DC scan first, not reported damaged.
    /// </summary>
    [Fact]
    public void E8AcScanWithDataBeforeTheDcScan_SameSamples()
    {
        var comps = W.Components(40, 24, 1, 1, 1, E1Quant);
        var dcFirst = E8Progressive(comps, new([0], 0, 0, 0, 0), new([0], 1, 63, 0, 0));
        var acFirst = E8Progressive(comps, new([0], 1, 63, 0, 0), new([0], 0, 0, 0, 0));
        Assert.False(dcFirst.Damaged);
        Assert.False(acFirst.Damaged);
        Assert.Equal(dcFirst.Samples, acFirst.Samples);
    }

    // ------------------------------------------------------------ G.1.1.1.2

    /// <summary>
    /// ITU-T T.81, G.1.1.1.2, sentences 1–4 (the other case: a scan that is no first scan of its band without one before it): Ah holds the Al of
    /// the preceding scans of the band and is zero when there are none; each later scan improves the precision by one bit. A refinement of the
    /// band 1–63 (Ah 1, Al 0) without a first AC scan, one after a first scan with Al 2 (Ah = Al + 1 holds, but Ah is not the Al of that scan),
    /// and a DC refinement before any DC scan are each reported damaged; after a first scan with Al 1 the refinement is read without report.
    /// </summary>
    [Fact]
    public void E8RefinementWithoutItsFirstScanOrWithAnotherAh_ReportedDamaged()
    {
        var sof = E3Sof(0xC2, 16, 8);
        JpegImage Read(params byte[][] scans) => JpegDecoder.Decode(E3Jpeg([E3Dqt, sof, E3Dht, .. scans.SelectMany(s => new byte[][] { s, [0x00] })]));
        Assert.False(Read(E8Sos(0, 0, 0, 0), E8Sos(1, 63, 0, 1), E8Sos(1, 63, 1, 0)).Damaged);
        var unreported = new List<string>();
        if (!Read(E8Sos(0, 0, 0, 0), E8Sos(1, 63, 1, 0)).Damaged) unreported.Add("Verfeinerung ohne ersten Scan des Bandes");
        if (!Read(E8Sos(0, 0, 0, 0), E8Sos(1, 63, 0, 2), E8Sos(1, 63, 1, 0)).Damaged) unreported.Add("Ah ungleich dem Al des vorigen Scans");
        if (!Read(E8Sos(0, 0, 1, 0), E8Sos(0, 0, 0, 1)).Damaged) unreported.Add("DC-Verfeinerung vor dem ersten DC-Scan");
        Assert.True(unreported.Count == 0, "nicht gemeldet: " + string.Join("; ", unreported));
    }

    // ------------------------------------------------------------ G.1.2.3

    /// <summary>
    /// ITU-T T.81, G.1.2.3, sentences 1–7, 9–11 and 13–18 (the other case: a newly non-zero coefficient of another magnitude category): in a
    /// refinement scan a coefficient with zero history is coded as RRRRSSSS with SSSS only one, followed by its sign bit. An 8 × 8 image: DC
    /// scan, first AC scan with Al 1 (all zero), refinement Ah 1, Al 0 with one new coefficient at position 1 — coded with SSSS = 1 it is read
    /// without report and changes the samples; the same bits with SSSS = 2 are reported damaged.
    /// </summary>
    [Fact]
    public void E8NewCoefficientOfCategoryTwoInARefinement_ReportedDamaged()
    {
        JpegImage Read(byte symbol)
        {
            // DC: „0“ difference 0; AC: „0“ EOB0, „1“ the new coefficient (run 0, category in symbol)
            var dht = E3Segment(0xC4, [0x00, 1, .. new byte[15], 0, 0x10, 2, .. new byte[15], 0x00, symbol]);
            // refinement: „1“ (the symbol), sign „1“ (positive), „0“ EOB0 for the rest of the band, 1-bits to the end of the byte
            var dqt = E3Segment(0xDB, [0, .. Enumerable.Repeat((byte)64, 64)]);   // steps of 64, so that a coefficient of 1 shows
            return JpegDecoder.Decode(E3Jpeg(dqt, E3Sof(0xC2, 8, 8), dht, E8Sos(0, 0, 0, 0), [0x00], E8Sos(1, 63, 0, 1), [0x00],
                E8Sos(1, 63, 1, 0), [0b1101_1111]));
        }
        var one = Read(0x01);
        Assert.False(one.Damaged);
        Assert.Contains(one.Samples, s => s != 128);
        Assert.True(Read(0x02).Damaged);
    }

    // ------------------------------------------------------------ J.2.1

    /// <summary>
    /// ITU-T T.81, J.2.1, sentences 23 and 25c, with clause 7, sentence 6 b, c: the markers before the frame are interpreted until an SOF or EOI
    /// marker is found; an EOI there ends table-specification data in the abbreviated format (B.5), whose tables stay installed for the image
    /// that follows. SOI, DQT, EOI followed by a whole image: the image decodes as it does alone, nothing reported damaged; the same data with
    /// nothing behind the EOI are refused (no frame).
    /// </summary>
    [Fact]
    public void E8EndOfImageBeforeTheFrame_TablesKeptAndTheImageRead()
    {
        var image = E3Jpeg(E3Dqt, E3Sof(0xC0, 16, 8), E3Dht, E3Sos(1), [0x00]);
        var alone = JpegDecoder.Decode(image);
        Assert.False(alone.Damaged);
        var behind = JpegDecoder.Decode([.. E3Jpeg(E3Dqt), .. image]);
        Assert.False(behind.Damaged);
        Assert.Equal(alone.Samples, behind.Samples);
        Assert.Throws<JpegException>(() => JpegDecoder.Decode(E3Jpeg(E3Dqt)));
    }
}
