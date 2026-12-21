using PdfKnead.Core.Pdf.Filters.Jpx;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list f17: ITU-T T.801, Annex J — series of marker segments, the order of the stages and the non-linearity, the CBD
/// marker segment across tiles and in a framed codestream, the intermediate components between stages and the length of the arrays —
/// written from the sentences of the standard (helpers in M2Tests.f10.cs).
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>Three pixels of three 8-bit components, one array per component.</summary>
    private static readonly int[][] F17Samples = [[10, 200, 90], [20, 100, 160], [30, 50, 240]];

    /// <summary>
    /// The main header of a codestream of three 8-bit components with one stage of the array-based decorrelation (MCC 0, arrays 1): CBD of three
    /// 8-bit components, the matrix and the offsets as given, the collection over the components given, MCO with that stage.
    /// </summary>
    private static byte[][] F17OneStage(float[] matrix, float[] offsets, int[]? inputs = null, int[]? outputs = null) =>
    [
        F10Cbd(8, 8, 8), F10Matrix(1, matrix), F10Offsets(1, offsets), F10Mcc(0, F10Collection(inputs ?? [0, 1, 2], outputs ?? [0, 1, 2], 1, 1)),
        F10Mco(0),
    ];

    /// <summary>The decorrelation that swaps components 0 and 2 (rows: output 0 from input 2, output 1 from 1, output 2 from 0).</summary>
    private static readonly float[] F17Swap = [0, 0, 1, 0, 1, 0, 1, 0, 0];

    /// <summary>
    /// ITU-T T.801, J.2, sentences 14, 17 (reader): a series of MCT marker segments stands entirely in one header, the main header or the first
    /// tile-part header. A decorrelation array whose first part (Zmct 0, Ymct 1) is in the main header and whose second part (Zmct 1) is in
    /// the tile-part header is not joined: the codestream is refused with „MCT unvollständig“.
    /// </summary>
    [Fact]
    public void F17_J2_SeriesAcrossTwoHeaders_Refused()
    {
        var first = F10Marker(0xFF74, F10U16(0), F10U16(0x0901), F10U16(1), F10F32(F17Swap[..5]));
        var second = F10Marker(0xFF74, F10U16(1), F10U16(0x0901), F10F32(F17Swap[5..]));
        var cs = F10Codestream(3, 1, [.. F17Samples.Select(c => F10Level(c))], rsiz: 0x8100, mct: 2,
            main: [F10Cbd(8, 8, 8), first, F10Offsets(1, 128, 128, 128), F10Mcc(0, F10Collection([0, 1, 2], [0, 1, 2], 1, 1)), F10Mco(0)],
            tile: _ => second);
        var e = Assert.Throws<JpxException>(() => F10Decode(cs));
        Assert.Contains("MCT unvollständig", e.Message);
    }

    /// <summary>
    /// ITU-T T.801, J.2.1, sentences 1–3, 5, 25 (reader, case; Figure J.1): the non-linearity is applied to the outputs of the last stage. A
    /// codestream whose stage swaps components 0 and 2 and whose non-linearity turns v into 255 − v for component 0 gives component 0 as 255 less
    /// the coded component 2, component 1 as coded and component 2 as the coded component 0.
    /// </summary>
    [Fact]
    public void F17_J21_NonLinearityOnTheOutputsOfTheLastStage()
    {
        var cs = F10Codestream(3, 1, [.. F17Samples.Select(c => F10Level(c))], rsiz: 0x8300, mct: 2,
            main: [.. F17OneStage(F17Swap, [128, 128, 128]), F10NltLut(0, 8, 255, 0)]);
        var image = F10Decode(cs);
        Assert.False(image.Truncated);
        for (var i = 0; i < 3; i++)
            Assert.Equal(new[] { 255 - F17Samples[2][i], F17Samples[1][i], F17Samples[0][i] }, image.Samples[(3 * i)..(3 * i + 3)].Select(v => (int)v));
    }

    /// <summary>
    /// ITU-T T.801, J.2.1, sentences 22–24 (reader): the CBD marker segment applies to every tile, also one without a transformation, and is
    /// made for the largest bit depth of all tiles. A codestream of two tiles, the first without a stage (Nmco 0), the second with one that
    /// doubles the value, under a CBD of 8 bits: the first gives 100, the second 2 · (250 − 128) + 128 = 372, more than 8 bits hold — it comes
    /// out as 255, and the image counts as damaged.
    /// </summary>
    [Fact]
    public void F17_J21_TileValueAboveTheDepthOfCbd_LimitedAndReported()
    {
        var cs = F10Codestream(2, 1, [F10Level(100, 250)], rsiz: 0x8100, mct: 2,
            main: [F10Cbd(8), F10Matrix(1, 2), F10Offsets(1, 128), F10Mcc(0, F10Collection([0], [0], 1, 1))],
            tile: t => t == 0 ? F10Mco() : F10Mco(0));
        var image = F10Decode(cs);
        Assert.Equal(new byte[] { 100, 255 }, image.Samples);
        Assert.True(image.Truncated);
    }

    /// <summary>
    /// A bare codestream of ITU-T T.801 whose CBD names three 12-bit components made from one 8-bit component of SIZ (one collection: input 0,
    /// outputs 0 to 2, each the input plus 2048).
    /// </summary>
    private static byte[] F17ThreeFromOne() =>
        F10Codestream(2, 1, [F10Level(10, 200)], rsiz: 0x8100, mct: 2,
            main: [F10Cbd(12, 12, 12), F10Matrix(1, 1, 1, 1), F10Offsets(1, 2048, 2048, 2048), F10Mcc(0, F10Collection([0], [0, 1, 2], 1, 1)), F10Mco(0)]);

    /// <summary>
    /// The frame of a codestream as the image data of a file: none (the bare codestream stays), or a JP2 Header box whose Image Header box
    /// names the components of CBD — three of 12 bits (NC 3, BPC 11).
    /// </summary>
    private static void F17FramedAfterCbd(byte[] data)
    {
        if (data is [0xFF, 0x4F, ..]) return;
        var (components, bpc, _) = F10HeaderOf(data);
        Assert.Equal((3, 11), (components, bpc));
    }

    /// <summary>
    /// ITU-T T.801, J.2.1, sentences 38–47 (a foreign part): with the multiple component transformation the decoded components are those of
    /// CBD, which may differ in number and depth from those of SIZ. A bare codestream whose CBD makes three 12-bit components from one 8-bit
    /// component decodes to three channels; framed for a file, its Image Header box names three components of 12 bits, or it is not framed.
    /// </summary>
    [Fact]
    public void F17_J21_FramedCodestreamWithOtherComponentsThanSiz_HeaderAfterCbdOrNone()
    {
        var cs = F17ThreeFromOne();
        Assert.Equal(3, F10Decode(cs).Channels);
        F17FramedAfterCbd(PdfAJpeg2000.Wrap(cs) ?? cs);
    }

    /// <summary>
    /// ITU-T T.801, J.2.1, sentences 38–47 (reach: saving and saving as another version, which frame a bare codestream on the shared writing
    /// path of pages and merging, compressing): the same codestream as the image of a page — after saving the image data are the bare codestream
    /// or a frame whose Image Header box names three components of 12 bits.
    /// </summary>
    [Theory]
    [InlineData("save")]
    [InlineData("version 2.0")]
    public void F17_J21_SavedCodestreamWithOtherComponentsThanSiz_HeaderAfterCbdOrNone(string way)
    {
        using var saved = F10Saved(F10PdfWithJpx(F17ThreeFromOne(), 2, 1), F10Options(way));
        F17FramedAfterCbd(saved.GetRawStreamData(F10Image(saved)));
    }

    /// <summary>
    /// ITU-T T.801 (08/2002), J.2.3.1, sentences 7–9 (reader, counter-case): the collections of a stage touch every intermediate component of its
    /// input, each index from 0 to NI − 1 on some input list (else in a null transformation). A stage whose only collection reads components 0
    /// and 2 and leaves component 1 on no list is read, and the image counts as damaged.
    /// </summary>
    [Fact]
    public void F17_J231_IntermediateComponentOnNoInputList_Reported()
    {
        var cs = F10Codestream(3, 1, [.. F17Samples.Select(c => F10Level(c))], rsiz: 0x8100, mct: 2,
            main: [F10Cbd(8, 8, 8), F10Matrix(1, 1, 0, 0, 1), F10Offsets(1, 128, 128), F10Mcc(0, F10Collection([0, 2], [0, 2], 1, 1)), F10Mco(0)]);
        var image = F10Decode(cs);
        Assert.Equal(3, image.Width);
        Assert.True(image.Truncated);
    }

    /// <summary>
    /// ITU-T T.801 (08/2002), J.2.3.1, sentences 19, 20 (reader, counter-case): no output component of a stage has a number above NI − 1 of the next
    /// stage. A first stage that writes components 0 to 2 and a component 5, and a second stage that reads at most component 2, is read, and the
    /// image counts as damaged.
    /// </summary>
    [Fact]
    public void F17_J231_OutputAboveTheInputsOfTheNextStage_Reported()
    {
        float[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1];
        var cs = F10Codestream(3, 1, [.. F17Samples.Select(c => F10Level(c))], rsiz: 0x8100, mct: 2,
            main:
            [
                F10Cbd(8, 8, 8), F10Matrix(1, identity), F10Matrix(2, 1), F10Offsets(3, 128, 128, 128),
                F10Mcc(1, F10Collection([0, 1, 2], [0, 1, 2], 1, 0), F10Collection([0], [5], 2, 0)),
                F10Mcc(2, F10Collection([0, 1, 2], [0, 1, 2], 1, 3)),
                F10Mco(1, 2),
            ]);
        var image = F10Decode(cs);
        Assert.Equal(new byte[] { 10, 20, 30, 200, 100, 50, 90, 160, 240 }, image.Samples);
        Assert.True(image.Truncated);
    }

    /// <summary>
    /// ITU-T T.801, J.3.1.1.1, sentences 6, 7, 9 (reader, case): a decorrelation array of a collection of N inputs and M outputs holds M × N
    /// values, its offset array M values. With fewer the codestream is refused with „MCT zu kurz“.
    /// </summary>
    [Theory]
    [InlineData("matrix")]
    [InlineData("offsets")]
    public void F17_J3111_ArrayTooShort_Refused(string array)
    {
        var main = array == "matrix" ? F17OneStage(F17Swap[..8], [128, 128, 128]) : F17OneStage(F17Swap, [128, 128]);
        var cs = F10Codestream(3, 1, [.. F17Samples.Select(c => F10Level(c))], rsiz: 0x8100, mct: 2, main: main);
        var e = Assert.Throws<JpxException>(() => F10Decode(cs));
        Assert.Contains("MCT zu kurz", e.Message);
    }

    /// <summary>
    /// ITU-T T.801, J.3.1.1.1, sentences 6, 7, 9 (reader, case): with more values than M × N, or than M offsets, the codestream does not
    /// conform either. It is read with the values it needs — the same image as with arrays of the right length — and counts as damaged.
    /// </summary>
    [Theory]
    [InlineData("matrix")]
    [InlineData("offsets")]
    public void F17_J3111_ArrayTooLong_ReadAndReported(string array)
    {
        var coefficients = (int[][])[.. F17Samples.Select(c => F10Level(c))];
        var exact = F10Decode(F10Codestream(3, 1, coefficients, rsiz: 0x8100, mct: 2, main: F17OneStage(F17Swap, [128, 128, 128])));
        var main = array == "matrix" ? F17OneStage([.. F17Swap, 1], [128, 128, 128]) : F17OneStage(F17Swap, [128, 128, 128, 128]);
        var image = F10Decode(F10Codestream(3, 1, coefficients, rsiz: 0x8100, mct: 2, main: main));
        Assert.Equal(exact.Samples, image.Samples);
        Assert.True(image.Truncated);
    }
}
