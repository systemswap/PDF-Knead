using PdfKnead.Core.Pdf.Filters.Jpx;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list f15: ITU-T T.801, M.11.20 (the Free box) and ITU-T T.42, 6.2.1.3 (the gamut range of CIELab and its integer
/// encoding) — written from the sentences of the standards (helpers in M2Tests.f10.cs).
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// ITU-T T.801, M.11.20, sentences 1–5 (reader, counter-case): a Free box holds nothing a reader uses and may stand anywhere. A file with a
    /// Free box in front of the Reader Requirements box and one inside the JP2 Header box — both holding the bytes of a colour specification
    /// CMY — shows the same image as without them, without a report, and its Reader Requirements are evaluated alike.
    /// </summary>
    [Fact]
    public void F15_M1120_FreeBoxesBeforeTheRequirementsAndInTheHeader_PassedOver()
    {
        var cs = JpxTests.AnnexG.Lossless8(2, 1, [10, 200], [20, 100], [30, 50]);
        var cmy = F10Enumerated(11, 1);
        byte[] File(bool free) => F10JpxFile(free ? F10Box("free", cmy) : Array.Empty<byte>(), F10Rreq(7),
            F10Box("jp2h", F10IhdrOf(cs), free ? F10Box("free", cmy) : Array.Empty<byte>(), F10Enumerated(16, 1)), F10Box("jp2c", cs));
        var plain = F10Decode(File(false));
        var image = F10Decode(File(true));
        Assert.Equal(plain.Samples, image.Samples);
        Assert.Equal(new byte[] { 10, 20, 30, 200, 100, 50 }, image.Samples);
        Assert.False(image.Truncated);
        Assert.Equal(plain.MissingFeatures, image.MissingFeatures);
        Assert.Equal([7], image.MissingFeatures);
    }

    /// <summary>
    /// ITU-T T.42, 6.2.1.3, sentences 9–15: the integers of n bits stand for L* = RANGE_L · N_L / (2^n − 1) and a* = RANGE_a · (N_a − OFFSET_a)
    /// / (2^n − 1), b* alike — the basic range for 12 bits with the offsets 2048 and 1536, and the optional range a*, b* in −128 … 127
    /// (RANGE 255, OFFSET 128) for 8 bits. Unsigned channels of CIELab, 12 bits without parameters and 8 bits with that optional range given,
    /// come out as these values (L* · 255 / 100, a* + 128, b* + 128) within one step.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void F15_T42_6213_LabOfTheBasicRangeAt12BitsAndOfAnOptionalRangeAt8Bits(bool optional)
    {
        var bits = optional ? 8 : 12;
        int[][] pixels = optional ? [[255, 128, 128], [0, 0, 255], [100, 200, 50]] : [[4095, 2048, 1536], [0, 4095, 0], [2048, 0, 4095], [1000, 3000, 500]];
        double max = (1 << bits) - 1, rangeA = optional ? 255 : 170, rangeB = optional ? 255 : 200, offsetA = optional ? 128 : 2048,
            offsetB = optional ? 128 : 1536;
        var cs = JpxTests.AnnexG.Lossless(pixels.Length, 1, [(bits, false), (bits, false), (bits, false)],
            [.. Enumerable.Range(0, 3).Select(c => pixels.Select(p => p[c]).ToArray())]);
        byte[][] ep = optional ? [F10U32(100), F10U32(0), F10U32(255), F10U32(128), F10U32(255), F10U32(128), F10U32(0x00443530)] : [];
        var image = F10Decode(F10JpxFile(F10Box("jp2h", F10IhdrOf(cs), F10Enumerated(14, 1, ep)), F10Box("jp2c", cs)));
        Assert.Equal(JpxColor.Lab, image.Color);
        for (var i = 0; i < pixels.Length; i++)
        {
            var l = 100 * pixels[i][0] / max;
            var a = rangeA * (pixels[i][1] - offsetA) / max;
            var b = rangeB * (pixels[i][2] - offsetB) / max;
            double[] expected = [l * 255 / 100, a + 128, b + 128];
            for (var k = 0; k < 3; k++)
                Assert.True(Math.Abs(image.Samples[3 * i + k] - expected[k]) < 1, $"pixel {i}, channel {k}: {image.Samples[3 * i + k]} for {expected[k]:0.00}");
        }
    }
}
