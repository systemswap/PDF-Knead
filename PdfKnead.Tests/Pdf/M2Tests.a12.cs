using System.Text;
using PdfKnead.Core.Pdf.Filters;
using static PdfKnead.Tests.Pdf.TestPdf;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package a12 (TIFF 6.0, sections 11 and 13): proofs for the LZW decoder of the PDF filters, whose codes and table
/// TIFF 6.0, section 13 describes.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// TIFF 6.0, section 13, sentences 18–19, 28–31 and 89–90: decoding rebuilds the table of the encoder, one entry per code from 258 on, at
    /// most 4 096 entries. A code below the next free entry, or the next free entry itself after a first code (the string of the previous code plus
    /// its first character), is part of that table and reads without a note; a code above the next free entry, or the next free entry right
    /// after a clear code, names an entry neither side has made — the data end there, what came before stays, and the stream counts as
    /// damaged. Codes of 9 bits, packed from the most significant bit.
    /// </summary>
    [Theory]
    [InlineData("256 65 66 258 257", "ABAB", false)]       // 258 = "AB", made by the second code
    [InlineData("256 65 258 257", "AAA", false)]           // 258 is the next free entry: "A" plus its first character
    [InlineData("256 65 66 258 300 67 257", "ABAB", true)] // 300 is above the next free entry 260
    [InlineData("256 258 65 257", "", true)]               // 258 right after the clear code: there is no previous code
    public void A12Lzw_CodeAboveTheNextFreeEntry_EndsAsDamage(string codes, string expected, bool damaged)
    {
        var packed = A12Codes9([.. codes.Split(' ').Select(int.Parse)]);
        var result = StreamFilters.Decode(packed, Dict(("Filter", N("LZWDecode"))));
        Assert.Equal(expected, Encoding.ASCII.GetString(result.Data));
        Assert.Equal(damaged, result.Truncated);
    }

    /// <summary>Codes of 9 bits each, packed from the most significant bit, the last byte filled with zero bits.</summary>
    private static byte[] A12Codes9(int[] codes)
    {
        var output = new byte[(codes.Length * 9 + 7) / 8];
        for (var i = 0; i < codes.Length; i++)
            for (var b = 0; b < 9; b++)
                if ((codes[i] >> (8 - b) & 1) == 1)
                {
                    var bit = i * 9 + b;
                    output[bit >> 3] |= (byte)(0x80 >> (bit & 7));
                }
        return output;
    }
}
