namespace PdfKnead.Tests.Pdf;

// M2, ITU-T T.800, A.6.4, A.6.6, A.8.2 and A.9 (package f3): quantization, progression order change, end of packet header and the informational
// segments, read by the decoder; each test is written from the sentences it names, with the codestreams of package f2.
public sealed partial class M2NormTests
{
    /// <summary>
    /// ITU-T T.800, A.6.4, sentences 11–12 and 22–24 (Table A.30): without quantization QCD gives one exponent per sub-band — as many as the
    /// sub-bands of the tile-component with the most decomposition levels. A QCD with two exponents for the four sub-bands of one level is
    /// read as today (the last exponent stands for the sub-bands it lacks: the same image as with that exponent written out) and reported as
    /// damaged; written out in full it is not.
    /// </summary>
    [Fact]
    public void F3_QuantizationWithFewerValuesThanSubBands_ReadAndReported()
    {
        var full = F2Clean(F2Codestream(new F2Image { Exponents = [8, 9, 9, 9] }));
        var read = F2Decode(F2Codestream(new F2Image { Exponents = [8, 9] }));
        Assert.NotNull(read);
        Assert.Equal(full, read.Value.Planes);
        Assert.True(read.Value.Truncated);
    }

    /// <summary>
    /// ITU-T T.800, A.6.6, sentences 3, 6, 8 and 9: where a POC is used the progression of every packet of the tile is defined in POC, and the
    /// POC of a tile stands in its first tile-part header. A POC that leaves out the packets of the third component, a POC without any
    /// progression, and a POC only in the header of the second tile-part are each reported as damaged.
    /// </summary>
    [Theory]
    [InlineData("notAll")]
    [InlineData("noEntry")]
    [InlineData("secondPartOnly")]
    public void F3_ProgressionOrderChange_OutOfItsRules_Reported(string kind)
    {
        // RSpoc, CSpoc, LYEpoc (2 bytes), REpoc, CEpoc, Ppoc
        var image = kind switch
        {
            "notAll" => new F2Image { MainMarkers = [F2Seg(0xFF5F, 0, 0, 0, 1, 2, 2, 0)], Select = p => [.. p.Where(q => q.Component < 2)] },
            "noEntry" => new F2Image { MainMarkers = [F2Seg(0xFF5F)] },
            _ => new F2Image { Split = [3, 3], PartMarkers = i => i == 1 ? F2Seg(0xFF5F, 0, 0, 0, 1, 2, 3, 0) : [] },
        };
        var read = F2Decode(F2Codestream(image));
        Assert.NotNull(read);
        Assert.True(read.Value.Truncated);
    }

    /// <summary>
    /// ITU-T T.800, A.6.6, sentence 6 (the case as asked): the same POC in the header of the first tile-part gives the image of the codestream
    /// without POC, without damage.
    /// </summary>
    [Fact]
    public void F3_ProgressionOrderChange_InTheFirstTilePart_SameImage()
    {
        var plain = F2Clean(F2Codestream(new F2Image { Split = [3, 3] }));
        Assert.Equal(plain, F2Clean(F2Codestream(new F2Image { Split = [3, 3], PartMarkers = i => i == 0 ? F2Seg(0xFF5F, 0, 0, 0, 1, 2, 3, 0) : [] })));
    }

    /// <summary>
    /// ITU-T T.800, A.8.2, sentences 5, 6, 8 and 9: EPH follows each packet header if and only if Scod bit 2 says so; with the headers in PPT or
    /// PPM it follows them there and does not stand in the bit stream. EPH without the bit, and the bit without EPH, are read as today (the same
    /// image) and reported as damaged; an EPH in the bit stream beside headers in PPT or PPM is reported as damaged.
    /// </summary>
    [Theory]
    [InlineData("ephWithoutBit")]
    [InlineData("bitWithoutEph")]
    [InlineData("ephInStreamBesidePpt")]
    [InlineData("ephInStreamBesidePpm")]
    public void F3_EndOfPacketHeader_OutOfItsRules_Reported(string kind)
    {
        var plain = F2Clean(F2Codestream(new F2Image { Scod = 4 }));
        var image = kind switch
        {
            "ephWithoutBit" => new F2Image { EphAlways = true },
            "bitWithoutEph" => new F2Image { Scod = 4, Eph = false },
            "ephInStreamBesidePpt" => new F2Image { Scod = 4, Headers = 1, EphInStream = true },
            _ => new F2Image { Scod = 4, Headers = 2, EphInStream = true },
        };
        var read = F2Decode(F2Codestream(image));
        Assert.NotNull(read);
        if (kind is "ephWithoutBit" or "bitWithoutEph") Assert.Equal(plain, read.Value.Planes);
        Assert.True(read.Value.Truncated);
    }

    /// <summary>
    /// ITU-T T.800, A.8.2, sentences 6, 8 and 9 (the cases as asked): with Scod bit 2 an EPH behind each header — in the bit stream, in PPT, in
    /// PPM — gives the image of the codestream without EPH, without damage.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void F3_EndOfPacketHeader_AsAsked_SameImage(int headers)
    {
        var plain = F2Clean(F2Codestream(new F2Image()));
        Assert.Equal(plain, F2Clean(F2Codestream(new F2Image { Scod = 4, Headers = headers })));
    }

    /// <summary>
    /// ITU-T T.800, A.9.1, sentences 1, 2, 3, 5, 9 and 10: CRG has no effect on decoding, stands only in the main header, and only once. Two CRG
    /// in the main header give the same image and are reported as damaged; one CRG gives the same image without damage.
    /// </summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void F3_ComponentRegistration_Twice_SameImageAndReported(int count, bool reported)
    {
        // Xcrg, Ycrg (2 bytes each) per component
        var crg = F2Seg(0xFF63, 0, 0, 0, 0, 0x80, 0, 0, 0, 0, 0, 0x80, 0);
        var image = new F2Image();
        for (var i = 0; i < count; i++) image.MainMarkers.Add(crg);
        var read = F2Decode(F2Codestream(image));
        Assert.NotNull(read);
        Assert.Equal(F2Clean(F2Codestream(new F2Image())), read.Value.Planes);
        Assert.Equal(reported, read.Value.Truncated);
    }
}
