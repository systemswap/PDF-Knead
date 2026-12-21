namespace PdfKnead.Tests.Pdf;

// M2, ITU-T T.800, A.7.4 and A.7.5 (package f4): packed packet headers in the main header (PPM) and in tile-part headers (PPT), read by the
// decoder; each test is written from the sentences it names, with the codestreams of package f2.
public sealed partial class M2NormTests
{
    /// <summary>
    /// ITU-T T.800, A.7.4, sentences 9–10, and A.7.5, sentences 3, 8 and 9: the headers of the packets stand either in PPT (or PPM) or in the bit
    /// stream, never in both, and a PPT stands in the header of a tile-part no later than the tile-part with the data of its packets. A tile
    /// in two tile-parts whose headers all stand in the PPT of the second tile-part, and one whose headers stand in PPT (or in PPM) and once
    /// more in the bit stream, are each reported as damaged.
    /// </summary>
    [Theory]
    [InlineData("laterPart")]
    [InlineData("alsoInStream")]
    [InlineData("ppmAlsoInStream")]
    public void F4_PackedHeaders_OutOfTheirRules_Reported(string kind)
    {
        var image = kind switch
        {
            "laterPart" => new F2Image { Split = [3, 3], Headers = 1, PptPart = 1 },
            "alsoInStream" => new F2Image { Split = [3, 3], Headers = 1, HeadersAlsoInStream = true },
            _ => new F2Image { Split = [3, 3], Headers = 2, HeadersAlsoInStream = true },
        };
        var read = F2Decode(F2Codestream(image));
        Assert.NotNull(read);
        Assert.True(read.Value.Truncated);
    }

    /// <summary>
    /// ITU-T T.800, A.7.5, sentences 3, 8 and 9 (the case as asked): the headers of each tile-part in the PPT of its own header give the image of
    /// the headers in the bit stream, without damage.
    /// </summary>
    [Fact]
    public void F4_PackedHeaders_EachTilePartItsOwn_SameImage()
    {
        var plain = F2Clean(F2Codestream(new F2Image { Split = [3, 3] }));
        Assert.Equal(plain, F2Clean(F2Codestream(new F2Image { Split = [3, 3], Headers = 1 })));
        Assert.Equal(plain, F2Clean(F2Codestream(new F2Image { Split = [3, 3], Headers = 2 })));
    }
}
