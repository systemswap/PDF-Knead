namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package a15 (TIFF 6.0, section 20): proofs for the colorimetry fields of the TIFF writer. The TIFF files are read
/// with the reader of package a13 (<c>A13Directories</c>).
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// TIFF 6.0, section 20, sentences 59–60 and 78–85: the TransferFunction applies to RGB, palette, YCbCr, WhiteIsZero and BlackIsZero
    /// images only, not to others. A CMYK image (PhotometricInterpretation 5) — 8 and 16 bits, with and without alpha — carries no field 301;
    /// wherever the writer writes one, PhotometricInterpretation is one of those five.
    /// </summary>
    [Fact]
    public void A15TransferFunction_NeverOnSeparatedImages()
    {
        var separated = 0;
        foreach (var (what, file) in A13EncodedTiffs())
            foreach (var fields in A13Directories(file))
            {
                var photometric = fields[262].Values[0];
                if (photometric == 5)
                {
                    separated++;
                    Assert.False(fields.ContainsKey(301), what);
                }
                if (fields.ContainsKey(301)) Assert.Contains(photometric, (uint[])[0, 1, 2, 3, 6]);
            }
        Assert.Equal(4, separated);
    }

    /// <summary>
    /// TIFF 6.0, section 20, sentences 89, 101 and 124: without TransferRange (342) the TransferFunction spans 0 to 2^BitsPerSample − 1, and
    /// without ReferenceBlackWhite (532) the coding range is 0 to 2^BitsPerSample − 1 for each component — the range the values of the pages
    /// have. Grey and RGB pages carry neither field.
    /// </summary>
    [Fact]
    public void A15Pages_NoTransferRangeAndNoReferenceBlackWhite()
    {
        var pages = 0;
        foreach (var (what, file) in A13EncodedTiffs())
            foreach (var fields in A13Directories(file))
            {
                if (fields[262].Values[0] is not (1 or 2)) continue;
                pages++;
                Assert.False(fields.ContainsKey(342), what);
                Assert.False(fields.ContainsKey(532), what);
            }
        Assert.True(pages >= 4);
    }
}
