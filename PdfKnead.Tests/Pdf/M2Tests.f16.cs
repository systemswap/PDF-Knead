namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list f16: ITU-T T.801, A.3.6 (the CBD marker segment without the multiple component capability) and K.1.3 (the bit
/// depth of components without a non-linearity) — written from the sentences of the standard (helpers in M2Tests.f10.cs).
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// ITU-T T.801, A.3.6, sentences 2–5 (reader, counter-case): the CBD marker segment belongs to the multiple component transformation, which
    /// Rsiz announces. A codestream of one 8-bit component whose Rsiz names ITU-T T.801 without that capability (0x8000, and 0x8200 with the
    /// non-linearity only), with a valid CBD of three 12-bit components in its main header, is decoded after SIZ — one channel, the samples
    /// as coded — and the CBD counts as no damage.
    /// </summary>
    [Theory]
    [InlineData(0x8000)]
    [InlineData(0x8200)]
    public void F16_A36_CbdWithoutTheMultipleComponentCapability_ComponentsOfSiz(int rsiz)
    {
        var cs = F10Codestream(2, 1, [F10Level(10, 200)], rsiz, main: [F10Cbd(12, 12, 12)]);
        var image = F10Decode(cs);
        Assert.Equal(1, image.Channels);
        Assert.Equal(new byte[] { 10, 200 }, image.Samples);
        Assert.False(image.Truncated);
    }

    /// <summary>
    /// ITU-T T.801, K.1.3, sentence 3: a reconstructed component that does not undergo a non-linear transformation keeps its bit depth. A
    /// codestream of one 8-bit component whose main header gives every component a non-linearity of 16 bits, and whose tile-part headers
    /// switch it off for component 0 (Tnlt 0), shows component 0 in its own depth: the samples 10 and 200 as 10 and 200 (within one step).
    /// </summary>
    [Fact]
    public void F16_K13_ComponentWithoutNonLinearity_KeepsItsBitDepth()
    {
        var cs = F10Codestream(2, 1, [F10Level(10, 200)], rsiz: 0x8200, main: [F10NltLinear(65535, 16)], tile: _ => F10NltNone(0, 8));
        var image = F10Decode(cs);
        Assert.Equal(1, image.Channels);
        Assert.True(Math.Abs(image.Samples[0] - 10) <= 1 && Math.Abs(image.Samples[1] - 200) <= 1, $"{image.Samples[0]}, {image.Samples[1]}");
    }
}
