using PdfKnead.Core.Pdf.Filters.Jbig2;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package d11 (ITU-T T.88 (08/2018), E.2.10 and E.3.6): the end of arithmetically coded data — trimmed after the
/// encoder's flush, and not ending at the marker — as the JBIG2 decoder reads it.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// A page of 64 × 64 coded by the program's encoder (page information, one arithmetic generic region): the first <paramref name="noisyRows"/>
    /// rows noise, the others white. The coded data start at byte 67 (page information 30 bytes, segment header 11, region information 17,
    /// flags 1, adaptive pixels 8) and end with the marker 0xFF 0xAC.
    /// </summary>
    private static byte[] D11Page(int noisyRows)
    {
        var bits = Enumerable.Repeat((byte)0xFF, 8 * 64).ToArray();
        var state = 20261218u;
        for (var i = 0; i < 8 * noisyRows; i++)
        {
            state = state * 1103515245 + 12345;
            bits[i] = (byte)(state >> 16);
        }
        return Jbig2Encoder.Generic(bits, 64, 64, 8);
    }

    /// <summary>The page <paramref name="page"/> with the coded data of its region replaced by <paramref name="coded"/>, the segment length to match.</summary>
    private static byte[] D11WithCoded(byte[] page, byte[] coded) =>
        [.. page[..37], (byte)((26 + coded.Length) >> 24), (byte)((26 + coded.Length) >> 16), (byte)((26 + coded.Length) >> 8), (byte)(26 + coded.Length),
         .. page[41..67], .. coded];

    private static (byte[] Image, bool Truncated, SortedSet<string> Deviations) D11Decode(byte[] data)
    {
        var truncated = false;
        var deviations = new SortedSet<string>();
        var image = Jbig2Decoder.Decode(data, null, 64, 64, ref truncated, deviations);
        return (image, truncated, deviations);
    }

    /// <summary>
    /// ITU-T T.88, E.2.10, sentences 1 to 8: a run of 1-bits at the end of the coded data comes out as pairs 0xFF 0x7F, which may be trimmed as
    /// long as the first 0xFF of the run stays; it becomes the prefix of the marker, and the decoder, which feeds 1-bits at a marker, decodes
    /// the same. A page whose white rows end the data with such pairs: trimmed down to that 0xFF and the marker, the same image, nothing reported.
    /// </summary>
    [Fact]
    public void D11ArithmeticData_TrimmedOfTheirPairsOfOnes_SameImage()
    {
        var page = D11Page(noisyRows: 8);
        var coded = page[67..];
        Assert.Equal([0xFF, 0xAC], coded[^2..]);
        var body = coded[..^1];
        var trimmed = body;
        while (trimmed.Length >= 3 && trimmed[^3] == 0xFF && trimmed[^2] == 0x7F && trimmed[^1] == 0xFF) trimmed = trimmed[..^2];
        Assert.True(trimmed.Length < body.Length, "keine Paare 0xFF 0x7F vor der Marke");

        var (reference, referenceTruncated, _) = D11Decode(page);
        Assert.False(referenceTruncated);
        var (image, truncated, deviations) = D11Decode(D11WithCoded(page, [.. trimmed, 0xAC]));
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(reference, image);
    }

    /// <summary>
    /// ITU-T T.88, E.3.6, sentences 1 to 5 (the case the decoder does not end at the marker): at the end of the coded data the pointer stands on
    /// the 0xFF of the marker; where it does not, the data are in error. A region whose marker is replaced by sixteen bytes that hold none — no
    /// 0xFF among them, or behind its 0xFF a byte that is no marker code —: the rows before the end as decoded, and the image reported as
    /// damaged. (Data cut off before the marker, the segment longer than the stream: Jbig2DeviationTests.CutOffArithmeticData_AreReported.)
    /// </summary>
    [Fact]
    public void D11ArithmeticData_BytesBehindWithoutMarker_ReportedAsDamaged()
    {
        var page = D11Page(noisyRows: 64);
        var coded = page[67..];
        var (reference, _, _) = D11Decode(page);
        byte[] behind = [0x12, 0x34, 0x56, 0x78, 0x1A, 0x3C, 0x5E, 0x70, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x08];
        var reported = new List<bool>();
        foreach (var data in new[] { (byte[])[.. coded[..^2], .. behind], [.. coded[..^1], .. behind] })
        {
            var (image, truncated, _) = D11Decode(D11WithCoded(page, data));
            Assert.Equal(reference[..(56 * 8)], image[..(56 * 8)]);
            reported.Add(truncated);
        }
        Assert.Equal([true, true], reported);
    }
}
