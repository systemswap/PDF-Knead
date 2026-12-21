using PdfKnead.Core.Imaging;
using Xunit;

namespace PdfKnead.Tests.Pdf;

// M2, TIFF 6.0, sections 6 and 7 (package a10): RGB pages and the types and values of the required fields as the two TIFF writers store
// them, read back from the directory (helpers in M2Tests.a9.cs).
public sealed partial class M2NormTests
{
    /// <summary>
    /// TIFF 6.0, section 6, sentences 1–14: RGB pixels consist of red, green and blue, and the image has no colour map; BitsPerSample 8,8,8,
    /// PhotometricInterpretation 2, SamplesPerPixel of type SHORT with the value 3 (no extra samples). An RGB page of the page writer: no
    /// field 320, BitsPerSample SHORT with three values 8, PhotometricInterpretation SHORT 2, SamplesPerPixel SHORT with one value 3.
    /// </summary>
    [Fact]
    public void RgbPage_NoColorMap_SamplesPerPixelShortThree()
    {
        var file = A9EncodePages(A9Page(TiffPageKind.Rgb, 120, 80, 3));
        var directory = Assert.Single(A9Directories(file));
        Assert.DoesNotContain(directory, f => f.Tag == 320);
        A10Expect(file, directory, 258, 3, [8, 8, 8]);
        A10Expect(file, directory, 262, 3, [2]);
        A10Expect(file, directory, 277, 3, [3]);
        Assert.DoesNotContain(directory, f => f.Tag == 338);
    }

    /// <summary>
    /// TIFF 6.0, section 6, sentences 35–41 (the table of required fields with their types): BitsPerSample, Compression,
    /// PhotometricInterpretation, SamplesPerPixel and ResolutionUnit are SHORT; ImageWidth, ImageLength, StripOffsets, RowsPerStrip and
    /// StripByteCounts SHORT or LONG; XResolution and YResolution RATIONAL. Pages of every kind from the page writer carry each of these
    /// fields with that type.
    /// </summary>
    [Theory]
    [InlineData(TiffPageKind.BlackWhite)]
    [InlineData(TiffPageKind.Gray)]
    [InlineData(TiffPageKind.Rgb)]
    public void RequiredFields_TypesOfTheTable_EveryKindOfPage(TiffPageKind kind)
    {
        var file = A9EncodePages(A9Page(kind, 150, 90, 4));
        var directory = Assert.Single(A9Directories(file));
        int[] shortOnly = [258, 259, 262, 277, 296], shortOrLong = [256, 257, 273, 278, 279], rational = [282, 283];
        foreach (var tag in shortOnly) Assert.True(directory.Single(f => f.Tag == tag).Type == 3, $"Tag {tag} nicht SHORT");
        foreach (var tag in shortOrLong) Assert.True(directory.Single(f => f.Tag == tag).Type is 3 or 4, $"Tag {tag} weder SHORT noch LONG");
        foreach (var tag in rational) Assert.True(directory.Single(f => f.Tag == tag).Type == 5, $"Tag {tag} nicht RATIONAL");
    }

    /// <summary>
    /// TIFF 6.0, section 7, sentences 57–59: RowsPerStrip so that each strip holds about 8K bytes, also uncompressed; when a row is larger
    /// than 8K, RowsPerStrip 1. CMYK images from the CMYK writer: rows of 10 000 bytes (2 000 pixels, 8 bits, alpha) and of exactly 8 192
    /// bytes get one row per strip; narrower ones as many rows as fit into 8 192 bytes of raw data (20 of 400 bytes, 2 of 3 000 bytes at 16
    /// bits with alpha).
    /// </summary>
    [Theory]
    [InlineData(2000, 8, true, 1)]
    [InlineData(2048, 8, false, 1)]
    [InlineData(100, 8, false, 20)]
    [InlineData(300, 16, true, 2)]
    public void Cmyk_StripsAboutEightKilobytes_OneRowWhenLarger(int width, int depth, bool alpha, int rows)
    {
        var file = A9Cmyk(width, 100, depth, alpha);
        var directory = Assert.Single(A9Directories(file));
        Assert.Equal([(uint)rows], A9Values(file, directory.Single(f => f.Tag == 278)));
        var rowBytes = width * (alpha ? 5 : 4) * depth / 8;
        Assert.True(rows == 1 ? rowBytes >= 8192 : rows * rowBytes <= 8192 && (rows + 1) * rowBytes > 8192);
    }

    /// <summary>
    /// TIFF 6.0, section 7, sentences 46, 47 (its first part), 48, 52, 53 and 60–63: ImageWidth, ImageLength, RowsPerStrip, StripOffsets and
    /// StripByteCounts may be SHORT or LONG, and a writer may use either. Pages of every kind from the page writer and CMYK images of 8 and 16
    /// bits from the CMYK writer store each of these fields as SHORT or LONG, never as another type.
    /// </summary>
    [Theory]
    [InlineData("Seiten")]
    [InlineData("Cmyk")]
    public void SizeAndStripFields_ShortOrLong_EveryKindAndCmyk(string path)
    {
        foreach (var file in A9Files(path))
            foreach (var directory in A9Directories(file))
                foreach (var tag in new[] { 256, 257, 273, 278, 279 })
                    Assert.True(directory.Single(f => f.Tag == tag).Type is 3 or 4, $"Tag {tag} weder SHORT noch LONG");
    }

    /// <summary>
    /// TIFF 6.0, section 7, sentences 64–66 and 68–70: XResolution and YResolution are RATIONAL, and they may differ; ResolutionUnit is
    /// SHORT. Pages of every kind, CMYK images from the CMYK writer and a CMYK image saved from the image info („Export als Bild“) store
    /// both resolutions as RATIONAL with one value and ResolutionUnit as SHORT with one value; a CMYK image drawn at 150 × 300 dpi keeps the
    /// two different resolutions.
    /// </summary>
    [Theory]
    [InlineData("Seiten")]
    [InlineData("Cmyk")]
    [InlineData("Bild")]
    public void Resolution_RationalAndUnitShort_EveryKindAndCmyk(string path)
    {
        var files = A9Files(path);
        if (path == "Cmyk") files.Add(A9Cmyk(20, 10, 8, false, (150, 300)));
        foreach (var file in files)
            foreach (var directory in A9Directories(file))
            {
                foreach (var tag in new[] { 282, 283 })
                    Assert.Equal((5, 1u), (directory.Single(f => f.Tag == tag).Type, directory.Single(f => f.Tag == tag).Count));
                Assert.Equal((3, 1u), (directory.Single(f => f.Tag == 296).Type, directory.Single(f => f.Tag == 296).Count));
            }
        if (path != "Cmyk") return;
        var unequal = Assert.Single(A9Directories(files[^1]));
        uint[] x = A9Values(files[^1], unequal.Single(f => f.Tag == 282)), y = A9Values(files[^1], unequal.Single(f => f.Tag == 283));
        Assert.Equal((150.0, 300.0), (x[0] / (double)x[1], y[0] / (double)y[1]));
    }

    /// <summary>Asserts type and values of a field of a written directory.</summary>
    private static void A10Expect(byte[] file, List<A9Field> directory, int tag, int type, uint[] values)
    {
        var field = directory.Single(f => f.Tag == tag);
        Assert.Equal(type, field.Type);
        Assert.Equal(values, A9Values(file, field));
    }
}
