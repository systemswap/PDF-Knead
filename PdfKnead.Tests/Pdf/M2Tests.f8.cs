namespace PdfKnead.Tests.Pdf;

// M2, ITU-T T.800, I.2.2 (package f8): the box structure of a JP2 file to its last byte, read by the decoder; each test is written from the
// sentences it names, with the files of package f2.
public sealed partial class M2NormTests
{
    /// <summary>
    /// ITU-T T.800, I.2.2, sentences 4, 8–10, 13, 15, 16, 18 and 19: a JP2 file consists of boxes only, the last one ends at the last byte of the
    /// file. Three or twelve bytes behind the contiguous codestream box that form no box give the image of the file without them and are
    /// reported as damaged; the file without them is not.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(12)]
    public void F8_BytesBehindTheLastBox_ImageAsWithoutAndReported(int count)
    {
        var codestream = F2Codestream(new F2Image());
        byte[] file = [.. F2Jp2(codestream), .. Enumerable.Repeat((byte)0x20, count)];
        var read = F2Decode(file);
        Assert.NotNull(read);
        Assert.Equal(F2Clean(codestream), read.Value.Planes);
        Assert.Equal(count > 0, read.Value.Truncated);
    }
}
