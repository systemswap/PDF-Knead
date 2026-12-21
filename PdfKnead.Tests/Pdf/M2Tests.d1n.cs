using PdfKnead.Core.Pdf.Filters.Jbig2;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list d1, the proofs still missing: ITU-T T.88 (08/2018), 8.2 (page image composition) — the auxiliary buffers of
/// intermediate regions and the refinements that take them, and a page of unknown height whose ends of stripe reach far beyond the image.
/// Written from the sentences of the standard; the streams come from the helpers of list d1 (MMR regions, refinements with template 1).
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>Size and place of the auxiliary buffer of the tests on the page of 16 × 8.</summary>
    private const int D1nRw = 8, D1nRh = 4, D1nRx = 4, D1nRy = 2;

    /// <summary>
    /// Page flags (ITU-T T.88, 7.4.8.5): bit 1 refinements, bit 5 auxiliary buffers, bit 6 the regions' own operators; default pixel 0, OR.
    /// </summary>
    private const int D1nPageFlags = 0x02 | 0x20 | 0x40;

    /// <summary>The external combination operators XOR and REPLACE (ITU-T T.88, 7.4.1.5).</summary>
    private const int D1nXor = 2, D1nReplace = 4;

    /// <summary>The bitmap of the intermediate region as decoded, and the three refined bitmaps of the tests; all differ from each other.</summary>
    private static readonly bool[] D1nDecoded = D1Bitmap(D1nRw, D1nRh, (x, y) => x == 2 * y || x == 7 - 2 * y);

    private static readonly bool[] D1nFirst = D1Bitmap(D1nRw, D1nRh, (x, y) => (x + y) % 2 == 0);

    private static readonly bool[] D1nSecond = D1Bitmap(D1nRw, D1nRh, (x, y) => y == 0 || x == 0 || x == 7);

    private static readonly bool[] D1nThird = D1Bitmap(D1nRw, D1nRh, (x, y) => x >= 4 && y >= 1 || x == 1);

    /// <summary>An intermediate generic region (type 36, ITU-T T.88, 7.4.6) coded with MMR at the place of the tests.</summary>
    private static byte[] D1nIntermediate(int number, bool[] bitmap, int op) =>
        D1Segment(number, 36, [.. D1RegionInfo(D1nRw, D1nRh, D1nRx, D1nRy, op), 0x01, .. D1Mmr(bitmap, D1nRw, D1nRh)]);

    /// <summary>
    /// A refinement region (ITU-T T.88, 7.4.7) of <paramref name="type"/> 40 or 42 at the place of the tests, template 1, that codes
    /// <paramref name="target"/> against <paramref name="reference"/> — decoded against another reference it gives another bitmap.
    /// </summary>
    private static byte[] D1nRefinement(int number, int type, bool[] target, bool[] reference, int op, params byte[] referred) =>
        D1Segment(number, type,
            [.. D1RegionInfo(D1nRw, D1nRh, D1nRx, D1nRy, op), 0x01, .. D1RefineTemplate1(target, reference, D1nRw, D1nRh)], referred);

    /// <summary>The start of every page of the tests: page information of 16 × 8 and the sample of list d1 drawn on the whole page (OR).</summary>
    private static byte[] D1nPageWithSample() => [.. D1Page(16, 8, D1nPageFlags), .. D1MmrRegion(1, D1Sample, 16, 8)];

    /// <summary>The sample of list d1 with <paramref name="parts"/> combined by XOR at the place of the tests.</summary>
    private static bool[] D1nSampleXor(params bool[][] parts) => D1Bitmap(16, 8, (x, y) =>
    {
        var black = D1Sample[y * 16 + x];
        if (x >= D1nRx && y >= D1nRy && x < D1nRx + D1nRw && y < D1nRy + D1nRh)
            foreach (var part in parts) black ^= part[(y - D1nRy) * D1nRw + x - D1nRx];
        return black;
    });

    /// <summary>A segment (ITU-T T.88, 7.2) with a four-byte number, no referred-to segments, page 1.</summary>
    private static byte[] D1nSegment(uint number, int type, byte[] data) =>
        [.. D1U32(number), (byte)type, 0, 1, .. D1U32(data.Length), .. data];

    // ------------------------------------------------------------ ITU-T T.88, 8.2: auxiliary buffers

    /// <summary>
    /// ITU-T T.88, 8.2, sentences 39–51 and 53 (step 5 d and e): an intermediate region keeps its bitmap in an auxiliary buffer and is not drawn;
    /// an immediate refinement that refers to it refines that buffer and combines the result with the page at the buffer's place with its own
    /// operator — here XOR over the sample of the list. An intermediate refinement in between (sentence 42) replaces the buffer's contents with
    /// its result, which the immediate refinement then refines. Only the last refined bitmap reaches the page, and nothing is reported.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void D1nIntermediateRegion_RefinedThenDrawnAtItsPlaceWithTheRefinementsOperator(bool throughAnIntermediateRefinement)
    {
        byte[] data = throughAnIntermediateRefinement
            ? [.. D1nPageWithSample(), .. D1nIntermediate(2, D1nDecoded, D1nXor), .. D1nRefinement(3, 40, D1nFirst, D1nDecoded, D1nXor, 2),
               .. D1nRefinement(4, 42, D1nSecond, D1nFirst, D1nXor, 3)]
            : [.. D1nPageWithSample(), .. D1nIntermediate(2, D1nDecoded, D1nXor), .. D1nRefinement(3, 42, D1nSecond, D1nDecoded, D1nXor, 2)];
        var (image, truncated, deviations) = D1Decode(data, 16, 8);
        Assert.Equal(D1Picture(D1nSampleXor(D1nSecond), 16), D1Picture(image, 16));
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    /// <summary>
    /// ITU-T T.88, 8.2, sentences 40 and 47 (the case the intermediate region has already had a refinement refer to it): an immediate
    /// refinement takes the buffer, and a second refinement refers to the same region — an immediate one (against sentence 40), or an
    /// intermediate one that a third refinement draws (against sentence 47). As S-A A318 sets, the second refines the region again as it was
    /// decoded: both results are combined at the region's place with their operator (XOR), and the image is reported as damaged.
    /// </summary>
    [Theory]
    [InlineData(42)]
    [InlineData(40)]
    public void D1nSecondRefinementOfTheSameIntermediateRegion_RefinesItAsDecoded_Reported(int secondType)
    {
        byte[] start = [.. D1nPageWithSample(), .. D1nIntermediate(2, D1nDecoded, D1nXor), .. D1nRefinement(3, 42, D1nFirst, D1nDecoded, D1nXor, 2)];
        byte[] data = secondType == 42
            ? [.. start, .. D1nRefinement(4, 42, D1nSecond, D1nDecoded, D1nXor, 2)]
            : [.. start, .. D1nRefinement(4, 40, D1nSecond, D1nDecoded, D1nXor, 2), .. D1nRefinement(5, 42, D1nThird, D1nSecond, D1nXor, 4)];
        var last = secondType == 42 ? D1nSecond : D1nThird;
        var (image, truncated, deviations) = D1Decode(data, 16, 8);
        Assert.Equal(D1Picture(D1nSampleXor(D1nFirst, last), 16), D1Picture(image, 16));
        Assert.True(truncated);
        Assert.Equal(["refinement-twice"], deviations);
    }

    /// <summary>
    /// ITU-T T.88, 8.2, sentences 39 and 40 (the case the segment referred to has no auxiliary buffer): an immediate refinement refers to an
    /// immediate region, which is drawn and keeps nothing, or to a code table segment. As S-A A318 sets, it has no reference of its own and
    /// refines the part of the page it names as in step 5 c (sentences 35–38): the sample of the list in that part is its reference, and the
    /// refined bitmap replaces it. The image is reported as damaged.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void D1nRefinementReferringToASegmentWithoutAuxiliaryBuffer_RefinesThePage_Reported(bool table)
    {
        var part = D1Bitmap(D1nRw, D1nRh, (x, y) => D1Sample[(D1nRy + y) * 16 + D1nRx + x]);
        // a code table segment (ITU-T T.88, 7.4.13, B.2): HTPS 1, HTRS 1, the one line "1 0" for the value 0, both range lines of length 0
        var tableSegment = table ? D1Segment(2, 53, [0x00, .. D1U32(0), .. D1U32(1), 0x80]) : [];
        byte[] data = [.. D1nPageWithSample(), .. tableSegment, .. D1nRefinement(3, 42, D1nSecond, part, D1nReplace, table ? (byte)2 : (byte)1)];
        var expected = D1Bitmap(16, 8, (x, y) => x >= D1nRx && y >= D1nRy && x < D1nRx + D1nRw && y < D1nRy + D1nRh
            ? D1nSecond[(y - D1nRy) * D1nRw + x - D1nRx]
            : D1Sample[y * 16 + x]);
        var (image, truncated, deviations) = D1Decode(data, 16, 8);
        Assert.Equal(D1Picture(expected, 16), D1Picture(image, 16));
        Assert.True(truncated);
        string[] reported = table ? ["refinement-reference"] : ["reference", "refinement-reference"];
        Assert.Equal(reported, deviations);
    }

    /// <summary>
    /// ITU-T T.88, 8.2, sentence 52: when the page ends, every auxiliary buffer has been refined, drawn and discarded. An intermediate region
    /// that no refinement takes — or whose intermediate refinement no refinement takes in turn — never reaches the page, as S-A A318 sets: the
    /// page is the sample of the list alone, and the image is reported as damaged.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void D1nAuxiliaryBufferLeftAtTheEndOfThePage_NotDrawn_Reported(bool refinedIntermediately)
    {
        var refinement = refinedIntermediately ? D1nRefinement(3, 40, D1nFirst, D1nDecoded, D1nXor, 2) : [];
        byte[] data = [.. D1nPageWithSample(), .. D1nIntermediate(2, D1nDecoded, D1nXor), .. refinement];
        var (image, truncated, deviations) = D1Decode(data, 16, 8);
        Assert.Equal(D1Picture(D1Sample, 16), D1Picture(image, 16));
        Assert.True(truncated);
        Assert.Equal(["unrefined"], deviations);
    }

    // ------------------------------------------------------------ ITU-T T.88, 8.2: a page of unknown height

    /// <summary>
    /// ITU-T T.88, 8.2, sentences 17 and 18: the buffer of a page of unknown height grows with each end of stripe. 400 000 ends of stripe of
    /// 15 bytes each, every one a row deeper, on a page 4 096 pixels wide in an image of 4 096 × 4: the page grows in steps until it would be
    /// larger than the decoder allows for this image, and there decoding stops — the image reported as damaged and white, the memory taken a
    /// few times the largest page rather than a copy of the whole page for each end of stripe (docs/FEHLERGEDAECHTNIS.md, No. 1447).
    /// </summary>
    [Fact]
    public void D1nUnknownHeight_StripeEndsFarBeyondTheImage_StopAtTheDecodersLimit()
    {
        const int width = 4096, ends = 400_000;
        var data = new List<byte>(ends * 15 + 64);
        // page information (7.4.8): height 0xFFFFFFFF (unknown), no resolution, flags 0, striped with stripes of at most one row (7.4.8.6)
        data.AddRange(D1nSegment(0, 48, [.. D1U32(width), .. D1U32(0xFFFFFFFF), .. new byte[8], 0, 0x80, 0x01]));
        for (var row = 0; row < ends; row++) data.AddRange(D1nSegment((uint)row + 1, 50, D1U32(row)));
        var stream = data.ToArray();

        var truncated = false;
        var before = GC.GetAllocatedBytesForCurrentThread();
        var image = Jbig2Decoder.Decode(stream, null, width, 4, ref truncated);
        var taken = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(truncated);
        Assert.All(image, b => Assert.Equal(0xFF, b));
        Assert.True(taken < 64L << 20, $"{taken} Bytes belegt");
    }
}
