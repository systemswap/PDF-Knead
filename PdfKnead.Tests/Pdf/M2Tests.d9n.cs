namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package d9, the evidence still missing (ITU-T T.88 (08/2018), Annex D): the order of the segments in the
/// random-access organisation — written from the sentences of the norm, the file built by hand with the helpers of package d9.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// ITU-T T.88, D.2, sentence 8: in the random-access organisation, too, the segments appear in increasing order of their numbers. A file in
    /// that organisation whose page information is segment 9 and whose region is segment 4 is read in the order its headers stand, as the
    /// sequential file and the embedded stream are (D9SegmentNumbersDecreasing_ReadInTheOrderTheyStand): the same image, undamaged, the order
    /// noted with the header and the ends (S-A A319).
    /// </summary>
    [Fact]
    public void D9nRandomAccess_SegmentNumbersDecreasing_ReadInTheOrderTheyStand()
    {
        var file = D9RandomAccess(0x02, null, [D9PageInfo(8, 2, number: 9), D9MmrRegion(4), D9Segment(2, 49, []), D9EndOfFile(1)]);
        var (image, truncated, deviations) = D9Decode(file, 8, 2);
        Assert.False(truncated);
        Assert.Equal(["end", "header", "numbers"], deviations);
        Assert.Equal(D9MmrImage, image);
    }
}
