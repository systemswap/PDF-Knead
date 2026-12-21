using PdfKnead.Core.Pdf.Filters.Jbig2;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package d8 (ITU-T T.88 (08/2018), 7.4.6.2 to 7.4.16.2): the flags of generic and refinement regions, the page
/// information segment with its flags and striping, and the colour palette segment — each written from the sentences of the norm, the
/// segments built by hand.
/// </summary>
public sealed partial class M2NormTests
{
    private static byte[] D8U32(long value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    /// <summary>A segment header (ITU-T T.88, 7.2) with a one-byte number, one-byte references, page 1, and the data.</summary>
    private static byte[] D8Segment(int number, int type, byte[] data, params byte[] referred) =>
        [0, 0, 0, (byte)number, (byte)type, (byte)(referred.Length << 5), .. referred, 1, .. D8U32(data.Length), .. data];

    /// <summary>The page information (ITU-T T.88, 7.4.8) with its flags (7.4.8.5) and striping information (7.4.8.6).</summary>
    private static byte[] D8PageInfo(int width, long height, int flags = 0, int striping = 0) =>
        D8Segment(0, 48, [.. D8U32(width), .. D8U32(height), 0, 0, 0, 0, 0, 0, 0, 0, (byte)flags, (byte)(striping >> 8), (byte)striping]);

    /// <summary>The region segment information field (ITU-T T.88, 7.4.1).</summary>
    private static byte[] D8RegionInfo(int width, int height, long y = 0, int flags = 0) =>
        [.. D8U32(width), .. D8U32(height), 0, 0, 0, 0, .. D8U32(y), (byte)flags];

    /// <summary>
    /// An immediate MMR generic region (type 38) of 8 × 2 at row <paramref name="y"/> — twice „2 white, 3 black, 3 white“, in PDF bits 1100 0111
    /// each row — with the generic region flags <paramref name="genericFlags"/> (bit 0, MMR, set), the type <paramref name="type"/> and the
    /// region segment flags <paramref name="regionFlags"/> (bits 0 to 2: the external combination operator).
    /// </summary>
    private static byte[] D8MmrRegion(int number, int y = 0, int genericFlags = 0x01, int type = 38, int regionFlags = 0) =>
        D8Segment(number, type, [.. D8RegionInfo(8, 2, y, regionFlags), (byte)genericFlags, 0x2F, 0x78]);

    private static (byte[] Image, bool Truncated, SortedSet<string> Deviations) D8Decode(byte[] data, int width, int height)
    {
        var truncated = false;
        var deviations = new SortedSet<string>();
        var image = Jbig2Decoder.Decode(data, null, width, height, ref truncated, deviations);
        return (image, truncated, deviations);
    }

    /// <summary>
    /// A generic refinement region of 8 × <paramref name="height"/> at the top left (ITU-T T.88, 7.4.7), template 1 without TPGRON, its flags
    /// byte <paramref name="refinementFlags"/> and its region flags <paramref name="regionFlags"/> (the external combination operator), coding
    /// <paramref name="target"/> (JBIG2 rows, 1 = black) against <paramref name="reference"/>. The encoder forms the context of each pixel from
    /// the ten pixels of the template of Figure 13 on its own: four of the region decoded so far — (−1, 0), (−1, −1), (0, −1), (1, −1) — and six
    /// of the reference — (0, −1), (−1, 0), (0, 0), (1, 0), (0, 1), (1, 1).
    /// </summary>
    private static byte[] D8Refinement(int number, int type, byte[] target, byte[] reference, int height, int refinementFlags = 0x01,
        int regionFlags = 0, params byte[] referred)
    {
        int Pixel(byte[] rows, int x, int y) => x is >= 0 and < 8 && y >= 0 && y < height ? rows[y] >> (7 - x) & 1 : 0;
        (int X, int Y)[] own = [(-1, 0), (-1, -1), (0, -1), (1, -1)];
        (int X, int Y)[] fromReference = [(0, -1), (-1, 0), (0, 0), (1, 0), (0, 1), (1, 1)];
        var encoder = new MqEncoder();
        var cx = new byte[1 << 13];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < 8; x++)
        {
            var context = 0;
            foreach (var (dx, dy) in own) context = context << 1 | Pixel(target, x + dx, y + dy);
            foreach (var (dx, dy) in fromReference) context = context << 1 | Pixel(reference, x + dx, y + dy);
            encoder.Encode(cx, context, Pixel(target, x, y));
        }
        return D8Segment(number, type, [.. D8RegionInfo(8, height, flags: regionFlags), (byte)refinementFlags, .. encoder.Finish()], referred);
    }

    /// <summary>The page of <see cref="D8MmrRegion"/> on 8 × 4 with a black pixel at the bottom right added by a refinement of the page (JBIG2 rows).</summary>
    private static readonly byte[] D8Region = [0x38, 0x38, 0x00, 0x00], D8Refined = [0x38, 0x38, 0x00, 0x01];

    /// <summary>
    /// ITU-T T.88, 7.4.6.2, sentences 4, 10 and 15: with MMR the template field GBTEMPLATE is 0, and bits 5 to 7 of the generic region flags are
    /// reserved and 0. An MMR region with GBTEMPLATE 2, and one with bits 5 to 7 set, read as the same region with those bits 0 — the fields
    /// have no meaning there — and pass in silence (S-A A319): the image is not reported as damaged, the deviations are only noted.
    /// </summary>
    [Fact]
    public void D8MmrGenericRegion_TemplateAndReservedBits_PassedOverInSilence()
    {
        var (reference, truncated, deviations) = D8Decode([.. D8PageInfo(8, 2), .. D8MmrRegion(1)], 8, 2);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal([0xC7, 0xC7], reference);

        (int Flags, string[] Expected)[] cases = [(0x05, ["unused"]), (0xE1, ["reserved"]), (0xE5, ["reserved", "unused"])];
        foreach (var (flags, expected) in cases)
        {
            (var image, truncated, deviations) = D8Decode([.. D8PageInfo(8, 2), .. D8MmrRegion(1, genericFlags: flags)], 8, 2);
            Assert.False(truncated);
            Assert.Equal(expected, deviations);
            Assert.Equal(reference, image);
        }
    }

    /// <summary>
    /// ITU-T T.88, 7.4.7.2, sentences 3 and 10: bits 2 to 7 of the generic refinement region flags are reserved and 0. A refinement of the page
    /// (it refers to no region, REPLACE) with them set refines the page as the same refinement with them 0 — template and TPGRON are bits 0
    /// and 1 — and passes in silence (S-A A319).
    /// </summary>
    [Fact]
    public void D8RefinementRegion_ReservedBits_PassedOverInSilence()
    {
        byte[] Stream(int refinementFlags) =>
            [.. D8PageInfo(8, 4, flags: 0x02), .. D8MmrRegion(1), .. D8Refinement(2, 42, D8Refined, D8Region, 4, refinementFlags, regionFlags: 4)];
        var (reference, truncated, deviations) = D8Decode(Stream(0x01), 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal([0xC7, 0xC7, 0xFF, 0xFE], reference);

        (var image, truncated, deviations) = D8Decode(Stream(0xFD), 8, 4);
        Assert.False(truncated);
        Assert.Equal(["reserved"], deviations);
        Assert.Equal(reference, image);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.8, sentence 25 (Figure 55): the first segment of a page is its page information segment. A direct region before it has
    /// no page to be drawn on: the stream is reported as damaged and the image stays white, as an image without page information. The same
    /// segments in the order of the norm draw the region. (The encoder writes the page information first: Jbig2EncoderTests.Encoded_OnlyTheSegmentsPdfAllows.)
    /// </summary>
    [Fact]
    public void D8RegionBeforeThePageInformation_ReportedAsDamaged_ImageWhite()
    {
        var (image, truncated, _) = D8Decode([.. D8PageInfo(8, 2), .. D8MmrRegion(1)], 8, 2);
        Assert.False(truncated);
        Assert.Equal([0xC7, 0xC7], image);

        (image, truncated, _) = D8Decode([.. D8MmrRegion(1), .. D8PageInfo(8, 2)], 8, 2);
        Assert.True(truncated);
        Assert.Equal([0xFF, 0xFF], image);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.8, sentence 25, as <see cref="D8RegionBeforeThePageInformation_ReportedAsDamaged_ImageWhite"/> for an immediate
    /// refinement region without a reference, which refines the page (7.4.7.5): before the page information there is no page to refine — the
    /// stream is reported as damaged and the image stays white. After it the refinement draws its pixels on the white page.
    /// </summary>
    [Fact]
    public void D8RefinementOfThePageBeforeThePageInformation_ReportedAsDamaged_ImageWhite()
    {
        var refinement = D8Refinement(1, 42, D8Refined, new byte[4], 4, regionFlags: 4);
        var (image, truncated, deviations) = D8Decode([.. D8PageInfo(8, 4, flags: 0x02), .. refinement], 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal([0xC7, 0xC7, 0xFF, 0xFE], image);

        (image, truncated, _) = D8Decode([.. refinement, .. D8PageInfo(8, 4, flags: 0x02)], 8, 4);
        Assert.True(truncated);
        Assert.Equal([0xFF, 0xFF, 0xFF, 0xFF], image);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.8.5, sentences 5 to 10 (the case bit 1 = 0): a page whose bit 1 says it has no refinement region and has one. The bit only
    /// promises less work: the refinement is read and drawn as on a page with bit 1 = 1, and the image is not reported as damaged (S-A A319;
    /// the deviation is noted as „page-flags“).
    /// </summary>
    [Fact]
    public void D8PageWithoutTheRefinementBit_RefinementReadInSilence()
    {
        byte[] Stream(int pageFlags) =>
            [.. D8PageInfo(8, 4, flags: pageFlags), .. D8MmrRegion(1), .. D8Refinement(2, 42, D8Refined, D8Region, 4, regionFlags: 4)];
        var (reference, truncated, deviations) = D8Decode(Stream(0x02), 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);

        (var image, truncated, deviations) = D8Decode(Stream(0x00), 8, 4);
        Assert.False(truncated);
        Assert.Equal(["page-flags"], deviations);
        Assert.Equal(reference, image);
        Assert.Equal([0xC7, 0xC7, 0xFF, 0xFE], image);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.8.5, sentences 11 to 19: bit 2 is the value of every pixel of the page before any region is drawn, and bits 3 and 4 the
    /// default combination operator — 0 OR, 1 AND, 2 XOR, 3 XNOR — which merges the regions with the page default pixel. An MMR region of
    /// 8 × 2 (each row 0011 1000 in JBIG2 bits) on a page of 8 × 4 whose bit 6 is 0 (every region uses the page's operator, and the region
    /// names it; sentence 24): the rows of the
    /// region show its pixels combined with the default pixel by the operator of the table, the rows outside it the default pixel.
    /// </summary>
    [Theory]
    [InlineData(0, 0, 0xC7)]
    [InlineData(0, 1, 0xFF)]
    [InlineData(0, 2, 0xC7)]
    [InlineData(0, 3, 0x38)]
    [InlineData(1, 0, 0x00)]
    [InlineData(1, 1, 0xC7)]
    [InlineData(1, 2, 0x38)]
    [InlineData(1, 3, 0xC7)]
    public void D8PageDefaultPixelAndOperator_AsBits2To4Say(int defaultPixel, int pageOperator, byte regionRow)
    {
        var (image, truncated, deviations) =
            D8Decode([.. D8PageInfo(8, 4, flags: defaultPixel << 2 | pageOperator << 3), .. D8MmrRegion(1, regionFlags: pageOperator)], 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        var outside = (byte)(defaultPixel == 1 ? 0x00 : 0xFF);   // PDF: 0 = black
        Assert.Equal([regionRow, regionRow, outside, outside], image);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.8.5, sentences 20 to 22 (the case bit 5 = 0): a page whose bit 5 says no region needs an auxiliary buffer, with an
    /// intermediate MMR generic region (type 36) and the refinement that takes it (type 42, same size, place and operator). The intermediate
    /// region is kept and refined as on a page with bit 5 = 1; the bit only promises less memory, and the image is not reported as damaged
    /// (S-A A319; noted as „page-flags“).
    /// </summary>
    [Fact]
    public void D8PageWithoutTheAuxiliaryBit_IntermediateRegionReadInSilence()
    {
        byte[] rows = [0x38, 0x38];
        byte[] Stream(int pageFlags) =>
            [.. D8PageInfo(8, 2, flags: pageFlags), .. D8MmrRegion(1, type: 36), .. D8Refinement(2, 42, rows, rows, 2, referred: 1)];
        var (reference, truncated, deviations) = D8Decode(Stream(0x22), 8, 2);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal([0xC7, 0xC7], reference);

        (var image, truncated, deviations) = D8Decode(Stream(0x02), 8, 2);
        Assert.False(truncated);
        Assert.Equal(["page-flags"], deviations);
        Assert.Equal(reference, image);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.8.6, sentences 9 and 10: a page may have end of stripe segments if it is striped, and then no stripe — the distance of an
    /// end row from the one before, or from 0 for the first — is larger than the maximum stripe size. Two stripes of 2 rows (end rows 1 and 3)
    /// on a page of 4 rows with the maximum 2 pass without a word; with the maximum 1, or on a page that is not striped, the same segments are
    /// read alike and the image is not reported as damaged (S-A A319; noted as „striping“). Sentence 11 (unknown height without the striped bit):
    /// Jbig2DeviationTests.StripesOfAPageOfUnknownHeight.
    /// </summary>
    [Fact]
    public void D8Stripes_LargerThanTheMaximumOrOnAPageNotStriped_ReadInSilence()
    {
        byte[] Stream(int striping) =>
            [.. D8PageInfo(8, 4, striping: striping), .. D8MmrRegion(1, 0), .. D8Segment(2, 50, D8U32(1)), .. D8MmrRegion(3, 2), .. D8Segment(4, 50, D8U32(3))];
        var (reference, truncated, deviations) = D8Decode(Stream(0x8002), 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal([0xC7, 0xC7, 0xC7, 0xC7], reference);

        foreach (var striping in new[] { 0x8001, 0x0002 })
        {
            (var image, truncated, deviations) = D8Decode(Stream(striping), 8, 4);
            Assert.False(truncated);
            Assert.Equal(["striping"], deviations);
            Assert.Equal(reference, image);
        }
    }

    /// <summary>
    /// ITU-T T.88, 7.4.16 to 7.4.16.2 with 6.8.4: a colour palette segment (type 54) — its flags (bit 0: the flags continue, bits 1 to 4 the colour
    /// space, bits 5 to 7 reserved), CPNCOMP (1 to 255), CPCOMPLEN (1, 2 or 4), CPNVALS and CPNVALS values of CPNCOMP fields of CPCOMPLEN bytes
    /// each. Colours have no place in a PDF image (ISO 32000-2, 7.4.7 allows bitonal JBIG2 only), and no region of the page uses the palette: a
    /// palette before the region is passed over — a valid one, one whose flags continue, and ones that break 7.4.16.1.1 sentence 13,
    /// 7.4.16.1.2 sentence 3 and 7.4.16.1.3 sentence 3 —, the page is the same and undamaged, the segment noted (S-A A319).
    /// </summary>
    [Fact]
    public void D8ColourPaletteSegment_PassedOver_PageTheSame()
    {
        var (reference, truncated, deviations) = D8Decode([.. D8PageInfo(8, 2), .. D8MmrRegion(2)], 8, 2);
        Assert.False(truncated);
        Assert.Empty(deviations);

        byte[][] palettes =
        [
            [0x02, 3, 1, .. D8U32(2), 0xFF, 0x00, 0x00, 0x00, 0x00, 0xFF],   // sRGB, three components of one byte, two values
            [0x01, 0x00, 3, 2, .. D8U32(1), 0, 1, 0, 2, 0, 3],                // RGB with a second flags byte, components of two bytes
            [0xE0, 3, 1, .. D8U32(1), 1, 2, 3],                               // reserved bits 5 to 7 set
            [0x00, 0, 1, .. D8U32(0)],                                        // CPNCOMP 0
            [0x00, 3, 3, .. D8U32(1), 1, 2, 3, 4, 5, 6, 7, 8, 9],             // CPCOMPLEN 3
        ];
        foreach (var palette in palettes)
        {
            (var image, truncated, deviations) = D8Decode([.. D8PageInfo(8, 2), .. D8Segment(1, 54, palette), .. D8MmrRegion(2)], 8, 2);
            Assert.False(truncated);
            Assert.Equal(["palette"], deviations);
            Assert.Equal(reference, image);
        }
    }
}
