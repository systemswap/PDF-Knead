using PdfKnead.Core.Pdf.Filters.Jpx;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// ITU-T T.800, I.5.3.4 and Annex F, ITU-T T.801, M.11.7.4.1, PIMA 7667, 4.5.2: the findings of the readers of part M2f on decoding —
/// palette images reduced, CIELab beyond ±128, the sRGB curve of the enumerated spaces, the buffers of the wavelet transform
/// (docs/FEHLERGEDAECHTNIS.md, No. 1553).
/// </summary>
public sealed partial class JpxColourTests
{
    /// <summary>
    /// Two pixels, one 8-bit component, one decomposition level with the 5-3 filter: the LL coefficient −127 and the HL coefficient 2 give the
    /// samples 0 and 2 (ITU-T T.800, F.3.8: X(0) = −127 − ⌊(2 + 2 + 2) / 4⌋ = −128, X(1) = 2 + X(0); plus 128), the LL band alone 1.
    /// </summary>
    private static byte[] FbTwoIndices()
    {
        const int magnitude = 2 + 9 - 1;   // Mb = G + ε − 1 (ITU-T T.800, E-2): two guard bits, ε 9 for every band
        byte[] body = [.. JpxTests.AnnexG.Packet(JpxTests.AnnexG.Coded.Full(-127), magnitude),
            .. JpxTests.AnnexG.Packet(JpxTests.AnnexG.Coded.Full(2), magnitude)];
        return
        [
            0xFF, 0x4F,
            0xFF, 0x51, 0, 41, 0, 0, .. U32(2), .. U32(1), .. U32(0), .. U32(0), .. U32(2), .. U32(1), .. U32(0), .. U32(0), 0, 1, 7, 1, 1,
            // COD: LRCP, one layer, no transformation; one level, blocks of 64 × 64, style 0, the 5-3 filter
            0xFF, 0x52, 0, 12, 0, 0, 0, 1, 0, 1, 4, 4, 0, 1,
            // QCD: no quantization, two guard bits, ε 9 for LL, HL, LH and HH
            0xFF, 0x5C, 0, 7, 0x40, 9 << 3, 9 << 3, 9 << 3, 9 << 3,
            0xFF, 0x90, 0, 10, 0, 0, .. U32((uint)(14 + body.Length)), 0, 1,
            0xFF, 0x93, .. body,
            0xFF, 0xD9,
        ];
    }

    /// <summary>
    /// ITU-T T.800, I.5.3.4 (the samples are indices into the palette): an image with a palette, reduced below its size, takes the index of
    /// each reduced pixel at its place on the full grid — the colour of a palette entry the image has there. Before the index came from the
    /// coarser level of the wavelet transform, a weighted mean of neighbouring indices, and the palette turned it into the colour of an entry
    /// no pixel has (here entry 1 between 0 and 2). The same with the palette of the PDF page (/Indexed, the indices as they are).
    /// </summary>
    [Fact]
    public void Fb_PaletteImage_Reduced_TakesTheIndexAtItsPlace()
    {
        var file = Jpx(FbTwoIndices(), [Enumerated(16), Pclr([7, 7, 7], [10, 20, 30], [100, 110, 120], [200, 210, 220]), CmapColumns(3)]);
        var full = JpxDecoder.Decode(file, long.MaxValue);
        Assert.Equal((2, 1, 0), (full.Width, full.Height, full.Reduced));
        Assert.Equal(new byte[] { 10, 20, 30, 200, 210, 220 }, full.Samples);
        Assert.False(full.Truncated);

        var reduced = JpxDecoder.Decode(file, 1);
        Assert.Equal((1, 1, 1), (reduced.Width, reduced.Height, reduced.Reduced));
        Assert.Equal(new byte[] { 10, 20, 30 }, reduced.Samples);
        Assert.False(reduced.Truncated);

        var indices = JpxDecoder.Decode(file, 1, applyPalette: false);
        Assert.Equal(new byte[] { 0 }, indices.Samples);
        // without a palette the coarser level stays the way to reduce: the LL band, 1
        Assert.Equal(new ushort[] { 1 }, JpxDecoder.DecodePlanes(Jpx(FbTwoIndices(), [Enumerated(17)]), 1).Planes[0]);
    }

    /// <summary>
    /// ITU-T T.801, M.11.7.4.1 (EP: RA 400, OA 200 on unsigned 8-bit channels, MAX 255): a* = (v − 200)·400/255 runs from −313.7 to 86.3. The
    /// image keeps it: /Range of the colour space from −314 to 127, a* written over that range, b* (RB 200, OB 96: −75.3 to 124.7) over −128 to
    /// 127 as without parameters. Before a* was cut at −128.
    /// </summary>
    [Fact]
    public void Fb_CieLab_ChannelBeyond128_RangeWidened()
    {
        int[] a = [0, 100, 200, 255];
        var cs = JpxTests.AnnexG.Lossless8(4, 1, [128, 128, 128, 128], a, [96, 96, 96, 96]);
        byte[] ep = [.. U32(100), .. U32(0), .. U32(400), .. U32(200), .. U32(200), .. U32(96), .. U32(0x00443530)];
        var image = JpxDecoder.Decode(Jpx(cs, [Enumerated(14, ep: ep)]), long.MaxValue);
        Assert.Equal(JpxColor.Lab, image.Color);
        Assert.False(image.Truncated);
        var dictionary = (PdfDictionary)Assert.IsType<PdfArray>(image.SpaceObject()).Get(1);
        var range = dictionary.GetArray(PdfName.Get("Range"))!.Select(v => ((PdfInteger)v).Value).ToArray();
        Assert.Equal(new long[] { -314, 127, -128, 127 }, range);
        for (var i = 0; i < a.Length; i++)
        {
            var written = range[0] + image.Samples[3 * i + 1] * (range[1] - range[0]) / 255.0;
            Assert.Equal((a[i] - 200) * 400 / 255.0, written, (range[1] - range[0]) / 255.0 / 2 + 1e-9);
            Assert.Equal(128, image.Samples[3 * i + 2]);
        }
    }

    /// <summary>
    /// PIMA 7667, 4.5.2, equations 6a to 6c, and 4.4.3, equation 3 (IEC 61966-2-1): the enumerated spaces of JPX built on sRGB — e-sRGB (20),
    /// sYCC (18), e-sYCC (24) — invert the curve with the printed constants 1.055, 0.055 and 0.04045, mirrored for negative values: R′ 0.04
    /// lies on the line, 0.04 / 12.92. Before the constants of continuity (1.0550107, threshold 0.039293) gave 0.0030963. The Parameterized
    /// method keeps those of continuity (ITU-T H.273, 8.2: α and β meet in value and slope).
    /// </summary>
    [Theory]
    [InlineData(20u)]
    [InlineData(18u)]
    [InlineData(24u)]
    public void Fb_EnumeratedSrgb_CurveWithThePrintedConstants(uint space)
    {
        var enumerated = JpxParameterized.Enumerated(space)!;
        Assert.Equal(0.04 / 12.92, enumerated.Inverse(0.04), 1e-12);
        Assert.Equal(-0.04 / 12.92, enumerated.Inverse(-0.04), 1e-12);
        Assert.Equal(Math.Pow((0.5 + 0.055) / 1.055, 2.4), enumerated.Inverse(0.5), 1e-12);
        Assert.Equal(-Math.Pow((0.5 + 0.055) / 1.055, 2.4), enumerated.Inverse(-0.5), 1e-12);
        Assert.Equal(12.92 * 0.003, enumerated.Forward(0.003), 1e-12);
        Assert.Equal(1.055 * Math.Pow(0.5, 1 / 2.4) - 0.055, enumerated.Forward(0.5), 1e-12);

        var parameterized = JpxParameterized.Read([0, 1, 0, 13, 0, 5, 0x80])!;
        Assert.NotEqual(0.04 / 12.92, parameterized.Inverse(0.04), 1e-9);
    }

    /// <summary>
    /// ITU-T T.800, Annex F (2D_SR, the columns in strips of 32): a narrow, tall component of 64 × 65 536 samples with one level. The buffers of
    /// the columns — per worker (h + 8)·32 values, here two strips — count against the memory budget of decoding: at the top level they are as
    /// large as the component. Before only the component and the plane were counted, and the true peak lay up to twice above the budget.
    /// </summary>
    [Fact]
    public void Fb_Wavelet_BuffersOfTheColumnsCountedInTheBudget()
    {
        const int width = 64, height = 1 << 16;
        byte[] cs =
        [
            0xFF, 0x4F,
            0xFF, 0x51, 0, 41, 0, 0, .. U32(width), .. U32(height), .. U32(0), .. U32(0), .. U32(width), .. U32(height), .. U32(0), .. U32(0),
            0, 1, 7, 1, 1,
            0xFF, 0x52, 0, 12, 0, 0, 0, 1, 0, 1, 4, 4, 0, 1,
            0xFF, 0x5C, 0, 7, 0x40, 9 << 3, 9 << 3, 9 << 3, 9 << 3,
            0xFF, 0x90, 0, 10, 0, 0, .. U32(16), 0, 1,
            0xFF, 0x93, 0, 0,
            0xFF, 0xD9,
        ];
        var planes = JpxDecoder.DecodePlanes(cs, long.MaxValue);
        Assert.Equal((width, height), (planes.Width, planes.Height));
        var workers = Math.Min(Environment.ProcessorCount, width / 32);
        // the plane (2 bytes a sample), the tile-component (4) and the buffers of the columns (4 bytes a value)
        var needed = 6L * width * height + (long)workers * (height + 8) * 32 * 4;
        Assert.True(planes.Budget.Peak >= needed, $"peak {planes.Budget.Peak}, needed {needed}");
    }
}
