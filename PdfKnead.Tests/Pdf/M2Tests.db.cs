using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Filters.Jbig2;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// ITU-T T.88 (08/2018): the findings of the readers of part M2d that changed the decoder, built with the helpers of parts d4 to d6.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// ITU-T T.88, 6.7.5: a pattern dictionary splits its collective bitmap into GRAYMAX + 1 patterns. Each pattern is paid for like a symbol
    /// cut from a height class (docs/FEHLERGEDAECHTNIS.md, No. 1495): eight dictionaries of 65 536 patterns of 1 × 1, a few bytes of MMR each,
    /// made 524 288 bitmaps for nothing; the work limit stops the decoder, and the image is reported as damaged.
    /// </summary>
    [Fact]
    public void Db_PatternDictionaries_EachPatternPaidFor()
    {
        var white = CcittEncoder.EncodeG4(new byte[1 << 13], 1 << 16, 1, 1 << 13, blackIs1: true);
        byte[] dictionary = [0x01, 1, 1, .. D5U32(0xFFFF), .. white];
        var stream = new List<byte>(D5PageInfo(8, 4));
        for (var i = 1; i <= 8; i++) stream.AddRange(D5Segment(i, 16, dictionary));
        var (_, truncated, _) = D5Decode([.. stream], 8, 4);
        Assert.True(truncated);

        // one such dictionary stays within the limit
        (_, truncated, _) = D5Decode([.. D5PageInfo(8, 4), .. D5Segment(1, 16, dictionary)], 8, 4);
        Assert.False(truncated);
    }

    /// <summary>
    /// ITU-T T.88, 7.2.7: behind the last segment of a stream come no bytes too few for a segment header — they are the start of a segment cut
    /// off, and the image is reported as damaged (S-A A318; docs/FEHLERGEDAECHTNIS.md, No. 1496). Before they were passed over in silence.
    /// The end marker of D.3 (FF AB) is no such rest (D1TwoByteMarker_AroundTheSegments_PassedOver).
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(10)]
    public void Db_BytesBehindTheLastSegment_TooFewForAHeader_Reported(int rest)
    {
        byte[] data = [.. D1Page(16, 8), .. D1MmrRegion(1, D1Sample, 16, 8), .. D1Segment(2, 38, []).AsSpan(0, rest)];
        var (image, truncated, deviations) = D1Decode(data, 16, 8);
        Assert.True(truncated);
        Assert.Contains("rest", deviations);
        Assert.Equal(D1Picture(D1Sample, 16), D1Picture(image, 16));
    }

    /// <summary>
    /// ISO 32000-2, 7.4.7, sentences 23, 24 and 28: the page information of a PDF image lies in its own stream, the globals hold the segments of
    /// no page. A page information in the globals is read — an image stream without its own still has a page — and the image is reported as
    /// damaged (S-A A318); the image stream's own opens the page anew, and its regions are drawn. Before it ended the image at once: nothing of
    /// the image stream was drawn, without a word (docs/FEHLERGEDAECHTNIS.md, No. 1496).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Db_PageInformationInTheGlobals_ReadAndReported(bool ownPageInformation)
    {
        byte[] globals = D5Segment(0, 48, 0, [.. D5U32(16), .. D5U32(8), .. new byte[8], 0, 0, 0]);
        byte[] image = ownPageInformation ? [.. D1Page(16, 8), .. D1MmrRegion(1, D1Sample, 16, 8)] : D1MmrRegion(1, D1Sample, 16, 8);
        var (black, truncated, deviations) = D1Decode(image, 16, 8, globals);
        Assert.True(truncated);
        Assert.Contains("page", deviations);
        Assert.Equal(D1Picture(D1Sample, 16), D1Picture(black, 16));
    }

    /// <summary>
    /// ISO 32000-2, 8.9.5.1 with 7.4.7: the image is as large as its dictionary says. A JBIG2 page narrower or lower than the image leaves the
    /// rest without data: it stays white, and the image is reported as damaged, as data that end before the image does (S-A A318); a page
    /// larger than the image is cut to it, undamaged, the cut noted (S-A A319). Before both were silent (docs/FEHLERGEDAECHTNIS.md, No. 1497).
    /// </summary>
    [Fact]
    public void Db_PageOfAnotherSizeThanTheImage()
    {
        byte[] page = [.. D1Page(16, 8), .. D1MmrRegion(1, D1Sample, 16, 8)];
        var (black, truncated, deviations) = D1Decode(page, 24, 8);
        Assert.True(truncated);
        Assert.Equal(["page-smaller"], deviations);
        Assert.Equal(D1Picture(D1Bitmap(24, 8, (x, y) => x < 16 && D1Sample[y * 16 + x]), 24), D1Picture(black, 24));

        (black, truncated, deviations) = D1Decode(page, 16, 10);
        Assert.True(truncated);
        Assert.Equal(["page-smaller"], deviations);

        (black, truncated, deviations) = D1Decode(page, 8, 4);
        Assert.False(truncated);
        Assert.Equal(["page-larger"], deviations);
        Assert.Equal(D1Picture(D1Bitmap(8, 4, (x, y) => D1Sample[y * 16 + x]), 8), D1Picture(black, 8));
    }

    /// <summary>
    /// ITU-T T.88, 4.3: ⌈log2 n⌉ for every n a 64-bit count can hold. Shifting 1 left until it reached n never ended for n above 2^62 — the
    /// callers pass counts far below, so it lay hidden (docs/FEHLERGEDAECHTNIS.md, No. 1498).
    /// </summary>
    [Fact]
    public async Task Db_CeilLog2_ForEveryCount()
    {
        long[] counts = [-1, 0, 1, 2, 3, 4, 5, 255, 256, 257, 1L << 62, (1L << 62) + 1, long.MaxValue];
        int[] expected = [0, 0, 0, 1, 2, 2, 3, 8, 8, 9, 62, 63, 63];
        var computed = await Task.Run(() => counts.Select(Jbig2Read.CeilLog2).ToArray()).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(expected, computed);
    }
}
