using PdfKnead.Core.Pdf.Filters.Jbig2;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package d8, the evidence still missing (ITU-T T.88 (08/2018), 7.4.7.5, 7.4.10 and 7.4.16): what a refinement that
/// differs from the region it refers to draws, what a page of unknown height draws when its stripes break 7.4.10, and colour palette segments
/// with the values the tests of package d8 leave out — each written from the sentences of the norm, the segments built by hand with the
/// helpers of package d8.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// A generic refinement region of 8 × <c>target.Length</c> at (0, <paramref name="y"/>) (ITU-T T.88, 7.4.7), template 1 without TPGRON, with
    /// the region flags <paramref name="regionFlags"/> (bits 0 to 2: the external combination operator), coding <paramref name="target"/> (JBIG2
    /// rows, 1 = black) against <paramref name="reference"/> as it lies at the top left — pixels outside the reference count as 0 (6.3.5.3) —
    /// in the ten pixels of the template of Figure 13.
    /// </summary>
    private static byte[] D8nRefinement(int number, byte[] target, byte[] reference, long y, int regionFlags, params byte[] referred)
    {
        int Pixel(byte[] rows, int x, int row) => x is >= 0 and < 8 && row >= 0 && row < rows.Length ? rows[row] >> (7 - x) & 1 : 0;
        (int X, int Y)[] own = [(-1, 0), (-1, -1), (0, -1), (1, -1)];
        (int X, int Y)[] fromReference = [(0, -1), (-1, 0), (0, 0), (1, 0), (0, 1), (1, 1)];
        var encoder = new MqEncoder();
        var cx = new byte[1 << 13];
        for (var row = 0; row < target.Length; row++)
        for (var x = 0; x < 8; x++)
        {
            var context = 0;
            foreach (var (dx, dy) in own) context = context << 1 | Pixel(target, x + dx, row + dy);
            foreach (var (dx, dy) in fromReference) context = context << 1 | Pixel(reference, x + dx, row + dy);
            encoder.Encode(cx, context, Pixel(target, x, row));
        }
        return D8Segment(number, 42, [.. D8RegionInfo(8, target.Length, y, regionFlags), 0x01, .. encoder.Finish()], referred);
    }

    /// <summary>
    /// An intermediate MMR generic region (type 36) of 8 × 2 at the top left with the region flags <paramref name="regionFlags"/> — the rows of
    /// <see cref="D8MmrRegion"/>, 0011 1000 in JBIG2 bits.
    /// </summary>
    private static byte[] D8nIntermediate(int number, int regionFlags) =>
        D8Segment(number, 36, [.. D8RegionInfo(8, 2, 0, regionFlags), 0x01, 0x2F, 0x78]);

    /// <summary>
    /// ITU-T T.88, 7.4.7.5, sentences 4 and 5 (the case the refinement refers to another region): its region bitmap size, location and external
    /// combination operator equal those of the region it refers to. A refinement that breaks this is read on as PDF-Knead lays down (S-A A318)
    /// and the image is reported as damaged: one at another place is drawn where it lies; one with another operator, on a page that lets regions
    /// use their own (bit 6), is composed with its own — as if its region had named it too; one of another size refines the region as it lies at
    /// its top left. Each time the image is the one the refinement codes. The report alone, without the image:
    /// Jbig2DeviationTests.Refinement_ReferringToNoBitmapOrAnotherSize_IsReported and
    /// Jbig2DeviationTests.Refinement_OfAnIntermediateRegion_OnceAtItsPlaceWithItsOperator.
    /// </summary>
    [Fact]
    public void D8nRefinementUnlikeItsRegion_DrawnAsItSays_ReportedAsDamaged()
    {
        byte[] region = [0x38, 0x38], refined = [0x38, 0x39];

        // the same size, place and operator (white page, refinements and intermediate regions announced)
        var (image, truncated, deviations) =
            D8Decode([.. D8PageInfo(8, 4, flags: 0x22), .. D8nIntermediate(1, 0), .. D8nRefinement(2, refined, region, 0, 0, 1)], 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal([0xC7, 0xC6, 0xFF, 0xFF], image);   // PDF: 0 = black

        // another place: rows 2 and 3 instead of 0 and 1
        (image, truncated, deviations) =
            D8Decode([.. D8PageInfo(8, 4, flags: 0x22), .. D8nIntermediate(1, 0), .. D8nRefinement(2, refined, region, 2, 0, 1)], 8, 4);
        Assert.True(truncated);
        Assert.Equal(["refinement-place"], deviations);
        Assert.Equal([0xFF, 0xFF, 0xC7, 0xC6], image);

        // another operator: a black page (bit 2) whose regions use their own operators (bit 6), the refinement XOR
        byte[] OnABlackPage(int regionOperator) =>
            [.. D8PageInfo(8, 4, flags: 0x66), .. D8nIntermediate(1, regionOperator), .. D8nRefinement(2, refined, region, 0, Jbig2Bitmap.Xor, 1)];
        (image, truncated, deviations) = D8Decode(OnABlackPage(Jbig2Bitmap.Xor), 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal([0x38, 0x39, 0x00, 0x00], image);
        (image, truncated, deviations) = D8Decode(OnABlackPage(Jbig2Bitmap.Or), 8, 4);
        Assert.True(truncated);
        Assert.Equal(["refinement-place"], deviations);
        Assert.Equal([0x38, 0x39, 0x00, 0x00], image);

        // another size: 8 × 4 against the region of 8 × 2 at its top left, the rows below the region read as 0
        byte[] taller = [0x38, 0x39, 0x00, 0x81];
        (image, truncated, deviations) =
            D8Decode([.. D8PageInfo(8, 4, flags: 0x22), .. D8nIntermediate(1, 0), .. D8nRefinement(2, taller, region, 0, 0, 1)], 8, 4);
        Assert.True(truncated);
        Assert.Equal(["refinement-size"], deviations);
        Assert.Equal([0xC7, 0xC6, 0xFF, 0x7E], image);
    }

    /// <summary>
    /// A page of 8 × unknown height (ITU-T T.88, 7.4.8.2), striped with stripes of at most 4 rows (7.4.8.6), with the MMR region of
    /// <see cref="D8MmrRegion"/> on rows 0 and 2, an end of stripe (7.4.10) after each region at the end rows <paramref name="endRows"/> in turn
    /// as long as there are any, and the rest of <paramref name="endRows"/> behind them.
    /// </summary>
    private static byte[] D8nStripedPage(params long[] endRows)
    {
        List<byte> stream = [.. D8PageInfo(8, 0xFFFFFFFF, striping: 0x8004)];
        var number = 1;
        for (var i = 0; i < Math.Max(2, endRows.Length); i++)
        {
            if (i < 2) stream.AddRange(D8MmrRegion(number++, 2 * i));
            if (i < endRows.Length) stream.AddRange(D8Segment(number++, 50, D8U32(endRows[i])));
        }
        return [.. stream];
    }

    /// <summary>
    /// ITU-T T.88, 7.4.10, sentence 7: the end row of an end of stripe lies below every end row before it. The page of <see cref="D8nStripedPage"/>
    /// with the end rows 1 and 3 has four rows, drawn, and nothing is reported. A further end of stripe whose end row is not below 3 — 1, or 3
    /// again — is passed over (S-A A318): the page keeps its four rows (were 1 taken, it would have two), and the image is reported as damaged.
    /// </summary>
    [Theory]
    [InlineData(1L)]
    [InlineData(3L)]
    public void D8nEndOfStripe_NotBelowTheLastEndRow_PassedOver_ReportedAsDamaged(long endRow)
    {
        byte[] fourRows = [0xC7, 0xC7, 0xC7, 0xC7];
        var (image, truncated, deviations) = D8Decode(D8nStripedPage(1, 3), 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(fourRows, image);

        (image, truncated, deviations) = D8Decode(D8nStripedPage(1, 3, endRow), 8, 4);
        Assert.True(truncated);
        Assert.Equal(["stripe"], deviations);
        Assert.Equal(fourRows, image);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.10, sentence 8: a page whose height was unknown has at least one end of stripe, which tells its height. The page of
    /// <see cref="D8nStripedPage"/> without any: it is as high as its regions reach (S-A A318) — rows 0 to 3 drawn, the rows below not part of
    /// it, so that the image of six rows is higher than its page (docs/FEHLERGEDAECHTNIS.md, No. 1497) — and the image is reported as damaged.
    /// </summary>
    [Fact]
    public void D8nUnknownHeightWithoutEndOfStripe_AsHighAsItsRegions_ReportedAsDamaged()
    {
        var (image, truncated, deviations) = D8Decode(D8nStripedPage(), 8, 6);
        Assert.True(truncated);
        Assert.Equal(["page-smaller", "stripe"], deviations);
        Assert.Equal([0xC7, 0xC7, 0xC7, 0xC7, 0xFF, 0xFF], image);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.16.1.1 sentences 7 to 12 (the colour spaces 0 to 2, 3 to 15 reserved), 7.4.16.1.2 sentence 5 (CPNCOMP is the dimension of
    /// the colour space), 7.4.16.1.3 sentence 3 (CPCOMPLEN 4) and 7.4.16.1.4 sentences 1 to 3 (CPNVALS from 0 to 2^32 − 1): a palette in Adobe RGB
    /// with components of four bytes, one in the reserved colour space 15, one in RGB with a single component, one without values, and one that
    /// says 2^32 − 1 values and holds one. A palette gives a PDF image nothing (ISO 32000-2, 7.4.7 allows bitonal JBIG2 only) and is passed
    /// over by its length (S-A A319): the page the same, undamaged, the segment noted, and the count of values takes no memory (under 1 MB
    /// allocated).
    /// The palettes of package d8: D8ColourPaletteSegment_PassedOver_PageTheSame.
    /// </summary>
    [Fact]
    public void D8nColourPalette_OtherSpacesAndCountsAtTheirBounds_PassedOver()
    {
        var (reference, truncated, deviations) = D8Decode([.. D8PageInfo(8, 2), .. D8MmrRegion(2)], 8, 2);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal([0xC7, 0xC7], reference);

        byte[][] palettes =
        [
            [0x04, 3, 4, .. D8U32(1), .. new byte[12]],         // Adobe RGB, three components of four bytes
            [0x1E, 3, 1, .. D8U32(1), 1, 2, 3],                 // colour space 15, reserved
            [0x00, 1, 1, .. D8U32(2), 7, 9],                    // RGB with one component instead of three
            [0x02, 3, 1, .. D8U32(0)],                          // sRGB without any value
            [0x02, 3, 1, .. D8U32(0xFFFFFFFF), 1, 2, 3],        // 2^32 − 1 values said, one there
        ];
        foreach (var palette in palettes)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            (var image, truncated, deviations) = D8Decode([.. D8PageInfo(8, 2), .. D8Segment(1, 54, palette), .. D8MmrRegion(2)], 8, 2);
            Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1 << 20);
            Assert.False(truncated);
            Assert.Equal(["palette"], deviations);
            Assert.Equal(reference, image);
        }
    }
}
