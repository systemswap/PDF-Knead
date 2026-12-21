using PdfKnead.Core.Pdf.Filters.Jpx;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list f14: ITU-T T.801, M.11.7 — the Opacity box beside a Channel Definition box, the colour specification of
/// transformed components, the parameterized method and the illuminant of CIELab — written from the sentences of the standard (helpers in
/// M2Tests.f10.cs).
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// ITU-T T.801, M.11.7, sentences 36, 41 (reader, case): an Opacity box in the first Compositing Layer Header box says that the last
    /// channel is the opacity and the others are colours, in the place of any Channel Definition box. A file of four components whose JP2 Header
    /// box defines channel 2 as opacity and channel 3 as a colour, and whose first layer has an Opacity box of Otyp 0, is read with the colours of
    /// components 0 to 2 in their order and the opacity of component 3.
    /// </summary>
    [Fact]
    public void F14_M117_OpacityBoxBesideChannelDefinition_LastChannelIsTheOpacity()
    {
        var cs = JpxTests.AnnexG.Lossless8(2, 1, [10, 11], [20, 21], [30, 31], [200, 100]);
        var image = F10Decode(F10JpxFile(F10Box("jp2h", F10IhdrOf(cs), F10Enumerated(16, 1), F10Cdef((0, 0, 1), (1, 0, 2), (2, 1, 0), (3, 0, 3))),
            F10Box("jplh", F10Box("opct", [0])), F10Box("jp2c", cs)));
        Assert.Equal(3, image.Channels);
        Assert.Equal(new byte[] { 10, 20, 30, 11, 21, 31 }, image.Samples);
        Assert.Equal(new byte[] { 200, 100 }, image.Alpha);
    }

    /// <summary>Three pixels of sYCC (Y, Cb, Cr at 8 bits), one array per component.</summary>
    private static readonly int[][] F14Ycc = [[200, 50, 120], [100, 128, 200], [150, 128, 60]];

    /// <summary>
    /// ITU-T T.801, M.11.7.2, sentences 1–3: the colour specification applies to the components after the inverse multiple component
    /// transformation and the non-linearity. A codestream whose array-based decorrelation swaps components 0 and 2 (offsets 128 for the level),
    /// and one whose non-linearity turns each value v into 255 − v, under sYCC, give the same image as a plain codestream that holds the
    /// transformed values under sYCC.
    /// </summary>
    [Theory]
    [InlineData("decorrelation")]
    [InlineData("non-linearity")]
    public void F14_M1172_ColourSpecificationAppliesToTheTransformedComponents(string transformation)
    {
        var plain = JpxTests.AnnexG.Lossless8(3, 1, F14Ycc);
        var cs = transformation == "decorrelation"
            ? F10Codestream(3, 1, [F10Level(F14Ycc[2]), F10Level(F14Ycc[1]), F10Level(F14Ycc[0])], rsiz: 0x8100, mct: 2,
                main: [F10Cbd(8, 8, 8), F10Matrix(1, 0, 0, 1, 0, 1, 0, 1, 0, 0), F10Offsets(1, 128, 128, 128),
                    F10Mcc(0, F10Collection([0, 1, 2], [0, 1, 2], 1, 1)), F10Mco(0)])
            : F10Codestream(3, 1, [.. F14Ycc.Select(c => F10Level([.. c.Select(v => 255 - v)]))], rsiz: 0x8200, main: [F10NltLut(65535, 8, 255, 0)]);
        byte[] File(byte[] codestream) => F10JpxFile(F10Box("jp2h", F10IhdrOf(codestream), F10Enumerated(18, 1)), F10Box("jp2c", codestream));
        var expected = F10Decode(File(plain));
        var image = F10Decode(File(cs));
        Assert.Equal(expected.Color, image.Color);
        Assert.Equal(expected.Samples, image.Samples);
    }

    /// <summary>
    /// ITU-T T.801, M.11.7.2, sentences 33, 34 (reader, case): the parameterized method (METH 5) is not a method of the edition ISO 32000-2
    /// refers to (08/2002, where it is reserved); PDF-Knead reads it as the edition of 06/2021 defines it (M.11.7.3.4, ITU-T H.273; S-B B75).
    /// A file with a Colour Specification box of METH 5 (seven bytes of parameters, precedence 5) beside one of sYCC (precedence 1) is shown
    /// with METH 5, as a file with METH 5 alone, and without a report.
    /// </summary>
    [Fact]
    public void F14_M1172_ParameterizedMethodBesideSycc_ReadAsTheLaterEdition()
    {
        var cs = JpxTests.AnnexG.Lossless8(3, 1, F14Ycc);
        var sycc = F10Enumerated(18, 1);
        var parameterized = F10Colour(5, 5, 1, [0, 1, 0, 13, 0, 0, 0x80]);
        var alone = F10Decode(F10JpxFile(F10Box("jp2h", F10IhdrOf(cs), parameterized), F10Box("jp2c", cs)));
        var image = F10Decode(F10JpxFile(F10Box("jp2h", F10IhdrOf(cs), parameterized, sycc), F10Box("jp2c", cs)));
        Assert.Equal(alone.Samples, image.Samples);
        Assert.False(image.Truncated);
    }

    /// <summary>
    /// ITU-T T.801 (08/2002), M.11.7.4.1, sentences 54–57 (reader, case): the illuminant of CIELab may be a colour temperature in kelvin („CT“).
    /// A file of CIELab under a colour temperature of 2 856 K — that of the CIE illuminant A — is read with the white point of that temperature
    /// (X 1.0985, Z 0.3558 within 0.02), or the image counts as damaged where the temperature is not supported.
    /// </summary>
    [Fact]
    public void F14_M11741_ColourTemperatureBelow4000Kelvin_ItsWhitePointOrReported()
    {
        var cs = JpxTests.AnnexG.Lossless8(1, 1, [128], [128], [128]);
        byte[][] ep = [F10U32(100), F10U32(0), F10U32(170), F10U32(128), F10U32(200), F10U32(96), F10U32(0x43540B28)];
        var image = F10Decode(F10JpxFile(F10Box("jp2h", F10IhdrOf(cs), F10Enumerated(14, 1, ep)), F10Box("jp2c", cs)));
        Assert.Equal(JpxColor.Lab, image.Color);
        var white = image.WhitePoint;
        Assert.True(image.Truncated || Math.Abs(white[0] - 1.0985) < 0.02 && Math.Abs(white[2] - 0.3558) < 0.02,
            $"white point {white[0]:0.0000}, {white[1]:0.0000}, {white[2]:0.0000}, not reported");
    }
}
