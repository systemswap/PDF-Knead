using PdfKnead.Core.Pdf.Filters.Jpx;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package f18 (PIMA 7667, A.1 and C.2: e-sRGB beyond the range of sRGB, and the decoding of sYCC): tests written
/// from the sentences of the standard. The box helpers are those of package f11.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>
    /// A codestream of <paramref name="width"/> × <paramref name="height"/> on the reference grid in one tile, two components of one bit,
    /// subsampled by 255 and 254 (their greatest common divisor 1, so the image keeps the size of the grid), no levels, every packet empty:
    /// every sample is the level shift, 1.
    /// </summary>
    private static byte[] F18SubsampledCodestream(int width, int height)
    {
        var b = new List<byte> { 0xFF, 0x4F, 0xFF, 0x51 };
        b.AddRange(F11U16(38 + 3 * 2));
        b.AddRange(F11U16(0));
        foreach (var v in new long[] { width, height, 0, 0, width, height, 0, 0 }) b.AddRange(F11U32(v));
        b.AddRange(F11U16(2));
        b.AddRange([0, 255, 255, 0, 254, 254]);
        b.AddRange([0xFF, 0x52, 0, 12, 0, 0, 0, 1, 0, 0, 4, 4, 0, 1]);
        b.AddRange([0xFF, 0x5C, 0, 4, 0x40, 0x48]);
        b.AddRange([0xFF, 0x90, 0, 10, 0, 0, .. F11U32(12 + 2 + 2), 0, 1]);
        b.AddRange([0xFF, 0x93, 0, 0, 0xFF, 0xD9]);
        return [.. b];
    }

    /// <summary>
    /// A JPX file in e-sRGB (enumerated space 20) of that codestream: a palette of two 12-bit entries for three colours — entry 0 black
    /// (code 1536), entry 1 a red beyond sRGB (R code 4095, R′ about 1.25) — every pixel of component 0 pointing at entry 1.
    /// </summary>
    private static byte[] F18ESrgbBeyondSrgb(int width, int height)
    {
        byte[] Entry(int r, int g, int b) => [.. F11U16(r), .. F11U16(g), .. F11U16(b)];
        var pclr = F11Box("pclr", F11U16(2), [3, 11, 11, 11], Entry(1536, 1536, 1536), Entry(4095, 1536, 1536));
        var cmap = F11Box("cmap", [0, 0, 1, 0, 0, 0, 1, 1, 0, 0, 1, 2]);
        return [.. F11Signature, .. F11FileType("jpx ", "jpx "), .. F11Box("jp2h", F11Ihdr(width, height, 2, 0), F11Enumerated(20), pclr, cmap),
            .. F11Box("jp2c", F18SubsampledCodestream(width, height))];
    }

    /// <summary>A JPX file in sYCC (enumerated space 18) of a lossless codestream of the samples given.</summary>
    private static byte[] F18Sycc(int depth, int[] y, int[] cb, int[] cr) =>
        [.. F11Signature, .. F11FileType("jpx ", "jpx "), .. F11Box("jp2h", F11Ihdr(y.Length, 1, 3, depth - 1), F11Enumerated(18)),
            .. F11Box("jp2c", JpxTests.AnnexG.Lossless(y.Length, 1, [(depth, false), (depth, false), (depth, false)], [y, cb, cr]))];

    // ------------------------------------------------------------ A.1: values beyond the range of sRGB

    /// <summary>
    /// PIMA 7667, A.1, sentences 3, 7 and 8 (reader, a large image): e-sRGB codes colours beyond sRGB, which a reader keeps in the larger
    /// working space. An e-sRGB image of 1 048 576 × 342 pixels — 1.08 billion values in three channels —, its pixels beyond sRGB, needs more
    /// than one array can hold for that space at 16 bits; the reader refuses it with its own exception for an image too large (JpxException),
    /// as it does for its other buffers, never with an OutOfMemoryException that the callers do not catch. The same file 2 pixels high is read
    /// in the larger working space, with its 16-bit colours (the counter case).
    /// </summary>
    [Fact]
    public void F18_ESrgbBeyondSrgb_TooLargeForTheWideSpace_RefusedAsTooLarge()
    {
        var small = JpxDecoder.Decode(F18ESrgbBeyondSrgb(1 << 20, 2), long.MaxValue);
        Assert.NotNull(small.Fine);
        Assert.Equal((long)(1 << 20) * 2 * 3 * 2, small.Fine!.LongLength);
        Assert.Throws<JpxException>(() => JpxDecoder.Decode(F18ESrgbBeyondSrgb(1 << 20, 342), long.MaxValue));
    }

    // ------------------------------------------------------------ C.2: from sYCC to sRGB

    /// <summary>
    /// PIMA 7667, C.2, sentences 2–9 (reader): sYCC is decoded by taking the colour differences from their middle code, 2^(n−1), and converting
    /// to R′G′B′ with the matrix of the annex — so Cb = Cr = 128 at 8 bits, 2048 at 12 bits, is no colour at all: every pixel of such an image,
    /// dark or light, is a neutral grey, R = G = B.
    /// </summary>
    [Theory]
    [InlineData(8)]
    [InlineData(12)]
    public void F18_SyccMiddleColourDifferences_NeutralGrey(int depth)
    {
        var scale = 1 << (depth - 8);
        int[] y = [0, 100 * scale, 160 * scale, (1 << depth) - 1];
        int[] middle = [.. y.Select(_ => 1 << (depth - 1))];
        var image = JpxDecoder.Decode(F18Sycc(depth, y, middle, middle), long.MaxValue);
        Assert.Equal(3, image.Channels);
        for (var p = 0; p < y.Length; p++)
        {
            var (r, g, b) = (image.Samples[3 * p], image.Samples[3 * p + 1], image.Samples[3 * p + 2]);
            Assert.True(r == g && g == b, $"Pixel {p}: {r}/{g}/{b}");
        }
        Assert.Equal(new byte[] { 0, 255 }, new[] { image.Samples[0], image.Samples[9] });
    }
}
