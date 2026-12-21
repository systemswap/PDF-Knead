namespace PdfKnead.Tests.Pdf;

// M2, ITU-T T.800, B.10.8, B.11 and B.12 (package f5): the end of a packet header, tiles and tile-parts, and the progression orders by position,
// read by the decoder; each test is written from the sentences it names, with the codestreams of package f2.
public sealed partial class M2NormTests
{
    /// <summary>
    /// ITU-T T.800, B.10.8, sentences 2–4: EPH may follow a packet header whether or not the packet carries data, and with PPT or PPM it follows
    /// the header there. A second layer of empty packets, each header followed by EPH (0x00 0xFF 0x92) — in the bit stream, in PPT, in PPM —
    /// gives the image of the first layer alone, without damage.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void F5_EndOfPacketHeader_BehindEmptyPackets_SameImage(int headers)
    {
        var one = F2Clean(F2Codestream(new F2Image { Scod = 4, Headers = headers }));
        Assert.Equal(one, F2Clean(F2Codestream(new F2Image { Scod = 4, Layers = 2, Headers = headers })));
    }

    /// <summary>
    /// ITU-T T.800, B.11, sentence 9: each tile has at least one tile-part. Two tiles of one pixel each, the tile-part of the second left out: the
    /// image of the first tile is shown, and the codestream is reported as damaged.
    /// </summary>
    [Fact]
    public void F5_TileWithoutTilePart_Reported()
    {
        var both = JpxTests.AnnexG.Lossless8(2, 1, [10, 200]);
        var sot = Enumerable.Range(0, both.Length - 1).First(i => both[i] == 0xFF && both[i + 1] == 0x90);
        var psot = (int)(both[sot + 6] << 24 | both[sot + 7] << 16 | both[sot + 8] << 8 | both[sot + 9]);
        byte[] first = [.. both[..(sot + psot)], 0xFF, 0xD9];
        var read = F2Decode(first);
        Assert.NotNull(read);
        Assert.Equal(10, read.Value.Planes[0][0]);
        Assert.True(read.Value.Truncated);
        Assert.False(F2Decode(both)!.Value.Truncated);
    }

    /// <summary>
    /// ITU-T T.800, B.11, sentence 10: tile-parts are divided at packet boundaries. The body of one tile-part cut in two in the middle of the
    /// coded data of its second packet is reported as damaged; cut between the third and the fourth packet it is not (the same image both ways).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void F5_TilePartsDividedInsideAPacket_Reported(bool inside)
    {
        var image = new F2Image();
        var (main, parts) = F2Pieces(image);
        var body = parts[0][14..];
        var packets = F2Packets(image);
        var at = inside ? packets[0].Header.Length + packets[0].Body.Length + packets[1].Header.Length + packets[1].Body.Length / 2
            : packets.Take(3).Sum(p => p.Header.Length + p.Body.Length);
        Assert.True(packets[1].Body.Length >= 2);
        var read = F2Decode([.. main, .. F2TilePart(0, 2, [], body[..at]), .. F2TilePart(1, 2, [], body[at..]), 0xFF, 0xD9]);
        Assert.NotNull(read);
        Assert.Equal(F2Clean(F2Codestream(image)), read.Value.Planes);
        Assert.Equal(inside, read.Value.Truncated);
    }

    /// <summary>
    /// ITU-T T.800, B.12.1.3, sentence 25, and B.12.1.4, sentence 3: with the progression orders by position (RPCL, PCRL) XRsiz and YRsiz of every
    /// component are powers of two. A component of XRsiz 3 under RPCL and one of YRsiz 3 under PCRL are reported as damaged; XRsiz 2 and
    /// YRsiz 2 are not, and give the image of the same codestream in LRCP.
    /// </summary>
    [Theory]
    [InlineData(2, 3, 1)]
    [InlineData(3, 1, 3)]
    [InlineData(2, 2, 1)]
    [InlineData(3, 1, 2)]
    public void F5_PositionOrders_SubsamplingNotAPowerOfTwo_Reported(int order, int dx, int dy)
    {
        F2Image Image(int o) => new() { Order = o, Dx = [1, dx, 1], Dy = [1, dy, 1] };
        var read = F2Decode(F2Codestream(Image(order)));
        Assert.NotNull(read);
        var power = int.IsPow2(dx) && int.IsPow2(dy);
        Assert.Equal(!power, read.Value.Truncated);
        if (power) Assert.Equal(F2Clean(F2Codestream(Image(0))), read.Value.Planes);
    }
}
