using PdfKnead.Core.Pdf.Filters.Jpx;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// ITU-T T.801, A.3.6 to A.3.10 and Annex J: the findings of the readers of part M2f on the multiple component transformation and the
/// non-linearity that changed the code (docs/FEHLERGEDAECHTNIS.md, No. 1550).
/// </summary>
public sealed partial class JpxColourTests
{
    /// <summary>The codestream of <paramref name="kind"/> for <see cref="Fb_Part2_RuleBroken_ReadAsItsCounterpartAndReported"/>.</summary>
    private static byte[] FbPart2(string kind)
    {
        const int l = Part2Segments.Level;
        var cbd = Part2Segments.Cbd(0x8003, 0x0B);
        var offsets = Part2Segments.Offsets(1, l, l, l);
        var identity = Part2Segments.Mcc(0, Part2Segments.Collection([0, 1, 2], [0, 1, 2], 0, 1));
        // offsets of index 1 in two segments (Ymct 1): the first in 32-bit floating point, the second with the element type of `second`
        byte[][] Series(int second) =>
            [Marker(0xFF74, U16(0), U16(0x0A01), U16(1), F32(l, l)), Marker(0xFF74, U16(1), U16(second), F32(l))];
        // NLT of the gamma style for all components (ITU-T T.801, Table A.45: E, S, T, A, B)
        byte[] Gamma(double e, double s, double t, double a) =>
            Part2(Rgb.Value, 0x8200, null, Marker(0xFF76, U16(65535), [0x07], [1], Fixed(e), Fixed(s), Fixed(t), Fixed(a), Fixed(0.099)));
        return kind switch
        {
            "identity" => Part2Segments.File(cbd, offsets, identity, Part2Segments.Mco(0)),
            "Qmcc 16 384" => FbCollections(16384),
            "Qmcc 16 383" => FbCollections(16383),
            "MCT series of two element types" => Part2Segments.File([cbd, .. Series(0x0601), identity, Part2Segments.Mco(0)]),
            "MCT series of one element type" => Part2Segments.File([cbd, .. Series(0x0A01), identity, Part2Segments.Mco(0)]),
            "CBD with a byte too many" => Part2Segments.File(Part2Segments.Cbd(0x8003, 0x0B, 0x0B), offsets, identity, Part2Segments.Mco(0)),
            "CBD of three depths with a byte too many" =>
                Part2Segments.File(Part2Segments.Cbd(0x0003, 0x0B, 0x0B, 0x0B, 0x0B), offsets, identity, Part2Segments.Mco(0)),
            // E 0 is computed as the exponent 1, A 0 as 1, S 0 gives 0 where T 0 leaves the linear part only the value 0
            "gamma with E 0" => Gamma(0, 4.5, 0.081, 1.099),
            "gamma with E 1" => Gamma(1, 4.5, 0.081, 1.099),
            "gamma with A 0" => Gamma(0.45, 4.5, 0.081, 0),
            "gamma with A 1" => Gamma(0.45, 4.5, 0.081, 1),
            "gamma with S 0" => Gamma(0.45, 0, 0, 1.099),
            "gamma with S 1" => Gamma(0.45, 1, 0, 1.099),
            "two NLTs for component 0" => Part2(Rgb.Value, 0x8200, null, T801Nlt(0, 0), T801Gamma(0)),
            "the gamma for component 0" => Part2(Rgb.Value, 0x8200, null, T801Gamma(0)),
            "two NLTs for all components" => Part2(Rgb.Value, 0x8200, null, T801Nlt(65535, 0), T801Gamma(65535)),
            "the gamma for all components" => Part2(Rgb.Value, 0x8200, null, T801Gamma(65535)),
            // a fourth input, which the codestream does not have, with a column of zeros: read as zeros
            "input index beyond the components" => Part2Segments.File(cbd, offsets, Part2Segments.Matrix(1, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0),
                Part2Segments.Mcc(0, Part2Segments.Collection([0, 1, 2, 3], [0, 1, 2], 1, 1)), Part2Segments.Mco(0)),
            // a fourth output beside the three of CBD: left out
            "output beyond Ncbd" => Part2Segments.File(cbd, offsets, Part2Segments.Offsets(2, l),
                Part2Segments.Mcc(0, Part2Segments.Collection([0, 1, 2], [0, 1, 2], 0, 1), Part2Segments.Collection([0], [3], 0, 2)),
                Part2Segments.Mco(0)),
            _ => throw new ArgumentException(kind),
        };
    }

    /// <summary>
    /// Two stages with <paramref name="count"/> collections in MCC 0: the identity for components 0 to 2 and one collection for each further
    /// output from component 0, in segments of 5 000 collections (Zmcc 0 to 3), each within the length of a segment; MCC 1 gives the identity
    /// for 0 to 2 and collects all the others into component 3 (Ncbd 4), so every intermediate component is read.
    /// </summary>
    private static byte[] FbCollections(int count)
    {
        const int l = Part2Segments.Level;
        byte[][] collections =
        [
            Part2Segments.Collection([0, 1, 2], [0, 1, 2], 0, 1),
            .. Enumerable.Range(3, count - 1).Select(o => Part2Segments.Collection([0], [o], 0, 0, wideOutputs: true)),
        ];
        var parts = collections.Chunk(5000).ToArray();
        var first = parts.Select((c, z) => Marker(0xFF75, U16(z), [0], z == 0 ? [.. U16(parts.Length - 1), .. U16(count)] : [],
            [.. c.SelectMany(b => b)]));
        var rest = Part2Segments.Collection([.. Enumerable.Range(3, count - 1)], [3], 0, 2, wideInputs: true);
        return Part2Segments.File([Part2Segments.Cbd(0x8004, 0x0B), Part2Segments.Offsets(1, l, l, l), Part2Segments.Offsets(2, l), .. first,
            Part2Segments.Mcc(1, Part2Segments.Collection([0, 1, 2], [0, 1, 2], 0, 0), rest), Part2Segments.Mco(0, 1)]);
    }

    /// <summary>
    /// ITU-T T.801, A.3.6 to A.3.10, J.2.2 and J.2.3.1: a codestream breaks a rule of the multiple component transformation or the
    /// non-linearity the decoder can read past — it is read as the codestream that keeps the rule and reported as damaged (S-A A143, S-A A145,
    /// S-A A149, S-A A321): Qmcc above 16 383 (Table A.34), an MCT series whose segments name different element types (read in the type of
    /// its first segment), a CBD with bytes beyond its depths (Equation A-5), a gamma non-linearity with E, S or A 0 (Table A.45 and its
    /// note), two NLTs for one component in a header (A.3.10), an input index at or above the number of components, an output of the last
    /// stage at or above Ncbd. Before the series of two element types refused the image, and the other breaks went without a word.
    /// </summary>
    [TestPdfsTheory]
    [InlineData("Qmcc 16 384", "Qmcc 16 383")]
    [InlineData("MCT series of two element types", "MCT series of one element type")]
    [InlineData("CBD with a byte too many", "identity")]
    [InlineData("CBD of three depths with a byte too many", "identity")]
    [InlineData("gamma with E 0", "gamma with E 1")]
    [InlineData("gamma with A 0", "gamma with A 1")]
    [InlineData("gamma with S 0", "gamma with S 1")]
    [InlineData("two NLTs for component 0", "the gamma for component 0")]
    [InlineData("two NLTs for all components", "the gamma for all components")]
    [InlineData("input index beyond the components", "identity")]
    [InlineData("output beyond Ncbd", "identity")]
    public void Fb_Part2_RuleBroken_ReadAsItsCounterpartAndReported(string broken, string kept)
    {
        var expected = FbPart2(kept);
        var file = FbPart2(broken);
        Part2Segments.Equal(Part2Segments.Planes(expected), Part2Segments.Planes(file));
        Assert.True(JpxDecoder.DecodePlanes(file, long.MaxValue).Truncated);
        Assert.False(JpxDecoder.DecodePlanes(expected, long.MaxValue).Truncated);
    }

    /// <summary>
    /// ITU-T T.801, A.3.6: CBD means something only where Rsiz names the multiple component transformation. Without that bit the segment
    /// changes nothing and is not reported, whatever it holds; before a damaged CBD and a second one were reported.
    /// </summary>
    [TestPdfsTheory]
    [InlineData("CBD of other depths")]
    [InlineData("CBD without its depths")]
    [InlineData("CBD with a byte too many")]
    [InlineData("two CBDs")]
    public void Fb_CbdWithoutTheBit_PassedOver(string kind)
    {
        byte[] cbd = kind switch
        {
            "CBD of other depths" => Part2Segments.Cbd(0x8003, 0x8B),
            "CBD without its depths" => Part2Segments.Cbd(0x8003),
            "CBD with a byte too many" => Part2Segments.Cbd(0x8003, 0x07, 0x07),
            _ => [.. Part2Segments.Cbd(0x8003, 0x07), .. Part2Segments.Cbd(0x8003, 0x8B)],
        };
        var file = Part2(Rgb.Value, 0, null, cbd);
        Part2Segments.Equal(Part2Segments.Planes(Rgb.Value), Part2Segments.Planes(file));
        Assert.False(JpxDecoder.DecodePlanes(file, long.MaxValue).Truncated);
    }

    /// <summary>
    /// ITU-T T.801, A.3.7: an MCT of a tile-part header takes the place of the one of the main header with the same index and array type,
    /// the ten low bits of Imct, whatever their element types — here offsets of 16-bit integers in the main header and of 32-bit floating
    /// point in the tile-part header.
    /// </summary>
    [TestPdfsFact]
    public void Fb_TilePartMct_OtherElementType_ReplacesTheMainOne()
    {
        const int l = Part2Segments.Level;
        var main = Marker(0xFF74, U16(0), U16(0x0201), U16(0), Part2Segments.Elements(0, 7, 7, 7));
        var file = Part2Segments.InFirstTilePart(Part2Segments.File(Part2Segments.Cbd(0x8003, 0x0B), main,
            Part2Segments.Mcc(0, Part2Segments.Collection([0, 1, 2], [0, 1, 2], 0, 1)), Part2Segments.Mco(0)), Part2Segments.Offsets(1, l, l, l));
        Part2Segments.Equal([.. Part2Segments.Raw().Select(c => Part2Segments.Of(c, l))], Part2Segments.Planes(file));
        Assert.False(JpxDecoder.DecodePlanes(file, long.MaxValue).Truncated);
    }

    /// <summary>Sample k of component c of the subsampled codestreams.</summary>
    private static int FbSample(int c, int k) => 10 + 40 * c + 7 * k;

    /// <summary>
    /// ITU-T T.801, J.2.3: only the inputs of one collection must share their size. Three unsigned 8-bit components on a row of four grid
    /// points, the first at full resolution, the other two subsampled by 2: with CBD and no stage they decode as without the transformation;
    /// with one collection for component 0 and one that swaps 1 and 2 as the codestream with 1 and 2 swapped — neither reported. Before every
    /// difference in subsampling refused the image. A collection that joins components of both sizes cannot be computed sample by sample and
    /// is refused, as before; a stage of the tile that gives a reconstructed component another size than the stages of the main header gave its
    /// plane is placed as far as it fits and reported (S-A A321).
    /// </summary>
    [Fact]
    public void Fb_Cbd_ComponentsOfDifferentSubsampling_DecodedWhereEachCollectionHasOneSize()
    {
        byte[] Row(Func<int, int, int> sample) => JpxMarkerTests.Subsampled(false, 0, 4, 0, [1, 2, 2], sample);
        var plain = Row(FbSample);
        var swapped = Row((c, k) => FbSample(c is 1 or 2 ? 3 - c : c, k));
        var cbd = Part2Segments.Cbd(0x8003, 0x07);

        var none = Part2(plain, 0x8100, 2, cbd, Part2Segments.Mco());
        Part2Segments.Equal(Part2Segments.Planes(plain), Part2Segments.Planes(none));
        Assert.False(JpxDecoder.DecodePlanes(none, long.MaxValue).Truncated);

        var bySize = Part2(plain, 0x8100, 2, cbd, Part2Segments.Matrix(1, 0, 1, 1, 0), Part2Segments.Offsets(1, 128),
            Part2Segments.Offsets(2, 128, 128),
            Part2Segments.Mcc(0, Part2Segments.Collection([0], [0], 0, 1), Part2Segments.Collection([1, 2], [1, 2], 1, 2)), Part2Segments.Mco(0));
        Part2Segments.Equal(Part2Segments.Planes(swapped), Part2Segments.Planes(bySize));
        Assert.False(JpxDecoder.DecodePlanes(bySize, long.MaxValue).Truncated);

        var mixed = Part2(plain, 0x8100, 2, cbd, Part2Segments.Offsets(1, 128, 128, 128),
            Part2Segments.Mcc(0, Part2Segments.Collection([0, 1, 2], [0, 1, 2], 0, 1)), Part2Segments.Mco(0));
        Assert.ThrowsAny<JpxException>(() => JpxDecoder.DecodePlanes(mixed, long.MaxValue));

        var other = Part2Segments.InFirstTilePart(bySize, Part2Segments.Mcc(1, Part2Segments.Collection([1], [0], 0, 0),
            Part2Segments.Collection([0], [1], 0, 0), Part2Segments.Collection([2], [2], 0, 0)), Part2Segments.Mco(1));
        Assert.True(JpxDecoder.DecodePlanes(other, long.MaxValue).Truncated);
    }
}
