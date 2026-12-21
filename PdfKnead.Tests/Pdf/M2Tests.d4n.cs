namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list d4, tests written from the sentences of ITU-T T.88 (08/2018) where the tests of the list d4 leave a part of a
/// sentence open. The halftone regions are built and drawn with the helpers of the list d4 (<see cref="D4HalftonePage"/>, <c>D4Expected</c>).
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// The place of the flags byte of the halftone region (ITU-T T.88, 7.4.5.1.1) in a page of <see cref="D4HalftonePage"/>: behind the page
    /// information segment (30 bytes), the header of the pattern dictionary segment (11 bytes) and its data, the header of the region segment
    /// with its one referred-to segment (12 bytes) and the region segment information field (17 bytes, 7.4.1).
    /// </summary>
    private static int D4nHalftoneFlagsAt(D4Bitmap[] patterns, bool mmr) => 30 + 11 + D4PatternDictionary(patterns, mmr).Length + 12 + 17;

    /// <summary>
    /// ITU-T T.88, 6.6.2, sentence 23T (Table 20, footnote a): with HMMR 1 the template HTEMPLATE has no use, as HENABLESKIP has none. An
    /// MMR-coded halftone region whose flags name the template 1, 2 or 3 (bits 1 and 2, 7.4.5.1.1) draws the same region as with the template
    /// 0, and is not damaged.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void D4nHalftone_MmrWithATemplate_TheTemplateHasNoUse(int template)
    {
        var h = new D4Halftone(14, 8, new D4Grid(3, 2, 256, 0, 4 * 256, 0), [[3, 1, 2], [2, 0, 3]]) { Mmr = true };
        D4AssertHalftone(h, D4Patterns);

        var page = D4HalftonePage(h, D4Patterns);
        var flagsAt = D4nHalftoneFlagsAt(D4Patterns, mmr: true);
        Assert.Equal(1, page[flagsAt]);   // HMMR 1, HTEMPLATE 0, HENABLESKIP 0, HCOMBOP OR, HDEFPIXEL 0 as built
        page[flagsAt] |= (byte)(template << 1);
        var (image, truncated, _) = D4Decode(page, h.Width, h.Height);
        Assert.Equal(D4Expected(h, D4Patterns).ToString(), image.ToString());
        Assert.False(truncated);
    }
}
