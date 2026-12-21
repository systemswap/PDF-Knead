using System.Buffers.Binary;
using System.IO.Compression;
using PdfKnead.Core.Imaging;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package a17 (the TIFF technical notes on Deflate and on trees of directories): proofs for the Deflate strips and
/// the directory chain of the TIFF writer. The TIFF files are read with the reader of package a13 (<c>A13Directories</c>).
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// TIFF technical notes, Deflate, sentences 10–20 and 22–24 (every strip packed by itself as one whole zlib stream) and 40–42 (back
    /// references stay inside the zlib stream of their strip): CMYK images with more than 8 KB of row data (8 bits; 16 bits with
    /// alpha) and grey and RGB pages lie in several strips; each strip, unpacked on its own by a fresh decompressor, gives exactly the
    /// horizontal differences of its own rows and ends with their Adler-32 sum — although the rows repeat every third row, so a back reference
    /// into the strip before would have paid.
    /// </summary>
    [Fact]
    public void A17Deflate_EachStripACompleteZlibStreamOfItsOwnRows()
    {
        foreach (var image in A17LargeImages())
        {
            var fields = Assert.Single(A13Directories(image.File));
            var rowsPerStrip = (int)fields[278].Values[0];
            var (offsets, counts) = (fields[273].Values, fields[279].Values);
            var height = image.Rows.Length / image.RowBytes;
            Assert.True(offsets.Length > 1, $"{image.What}: ein Streifen");
            Assert.Equal((height + rowsPerStrip - 1) / rowsPerStrip, offsets.Length);
            for (var s = 0; s < offsets.Length; s++)
            {
                var strip = image.File.AsSpan((int)offsets[s], (int)counts[s]).ToArray();
                var first = s * rowsPerStrip;
                var expected = A17Differences(image, first, Math.Min(rowsPerStrip, height - first));
                using var unpacked = new MemoryStream();
                using (var z = new ZLibStream(new MemoryStream(strip), CompressionMode.Decompress)) z.CopyTo(unpacked);
                Assert.Equal(expected, unpacked.ToArray());
                Assert.Equal(A17Adler32(expected), BinaryPrimitives.ReadUInt32BigEndian(strip.AsSpan(strip.Length - 4)));
            }
        }
    }

    /// <summary>
    /// TIFF technical notes, Deflate, sentences 25–29: the zlib header of each strip — compression method 8 in bits 0–3 of CMF, a window size
    /// RFC 1950 allows in bits 4–7 (at most 7), FDICT (bit 5 of FLG) clear, so no DICTID follows, and CMF · 256 + FLG a multiple of 31 —
    /// in every Deflate strip of grey, RGB and CMYK files.
    /// </summary>
    [Fact]
    public void A17Deflate_ZlibHeaderOfEveryStrip()
    {
        var strips = 0;
        foreach (var (what, file) in A13EncodedTiffs().Concat(A17LargeImages().Select(i => (i.What, i.File))))
            foreach (var fields in A13Directories(file))
            {
                if (fields[259].Values[0] != 8) continue;
                for (var s = 0; s < fields[273].Values.Length; s++)
                {
                    int cmf = file[fields[273].Values[s]], flg = file[fields[273].Values[s] + 1];
                    Assert.True(fields[279].Values[s] >= 6, what);
                    Assert.Equal(8, cmf & 0x0F);
                    Assert.InRange(cmf >> 4, 0, 7);
                    Assert.Equal(0, flg & 0x20);
                    Assert.Equal(0, (cmf * 256 + flg) % 31);
                    strips++;
                }
            }
        Assert.True(strips > 40);
    }

    /// <summary>
    /// TIFF technical notes of 1995, trees of directories, sentences 31–33: child images hang under SubIFDs, their chain ends with 0. The writer
    /// writes no child images: no directory of the pages of every kind, the CMYK images or the exported files has SubIFDs (330), and the chain
    /// of the main directories ends with 0.
    /// </summary>
    [Fact]
    public void A17SubIfds_NeverWritten()
    {
        foreach (var (what, file) in A13EncodedTiffs().Concat(A13ExportedTiffs()))
        {
            var directories = A13Directories(file);   // follows the chain to the offset 0
            Assert.NotEmpty(directories);
            Assert.All(directories, fields => Assert.False(fields.ContainsKey(330), what));
        }
    }

    // ------------------------------------------------------------ helpers

    /// <summary>A TIFF file of one image with the rows it was written from.</summary>
    private sealed record A17Image(string What, byte[] File, byte[] Rows, int RowBytes, int Stride, int BytesPerSample);

    /// <summary>
    /// Images of several strips: CMYK 300 pixels wide (8 bits; 16 bits with alpha) and pages 3 000 pixels wide in grey and 1 000 in RGB,
    /// 40 rows each, from rows that repeat every third row.
    /// </summary>
    private static List<A17Image> A17LargeImages()
    {
        const int height = 40;
        var images = new List<A17Image>();
        foreach (var (depth, alpha) in new[] { (8, false), (16, true) })
        {
            const int width = 300;
            var stride = (alpha ? 5 : 4) * depth / 8;
            var rows = A17RepeatingRows(width * stride, height);
            using var output = new MemoryStream();
            TiffEncoder.EncodeCmyk(width, height, depth, alpha, (y, row) => rows.AsSpan(y * width * stride, width * stride).CopyTo(row), null, output);
            images.Add(new($"CMYK {depth} Bit", output.ToArray(), rows, width * stride, stride, depth / 8));
        }
        foreach (var (kind, width) in new[] { (TiffPageKind.Gray, 3000), (TiffPageKind.Rgb, 1000) })
        {
            var stride = kind == TiffPageKind.Rgb ? 3 : 1;
            var rows = A17RepeatingRows(width * stride, height);
            using var output = new MemoryStream();
            TiffEncoder.EncodePages(1, _ => new TiffPage(width, height, kind, 300, (y, row) => rows.AsSpan(y * width * stride, width * stride).CopyTo(row)), output);
            images.Add(new($"Seite {kind}", output.ToArray(), rows, width * stride, stride, 1));
        }
        return images;
    }

    /// <summary>Pseudo-random rows that repeat every third row.</summary>
    private static byte[] A17RepeatingRows(int rowBytes, int height)
    {
        var three = new byte[rowBytes * 3];
        new Random(rowBytes).NextBytes(three);
        var rows = new byte[rowBytes * height];
        for (var y = 0; y < height; y++) three.AsSpan(y % 3 * rowBytes, rowBytes).CopyTo(rows.AsSpan(y * rowBytes));
        return rows;
    }

    /// <summary>Rows <paramref name="first"/> … of an image with horizontal differencing (TIFF 6.0, section 14), as the strip holds them.</summary>
    private static byte[] A17Differences(A17Image image, int first, int count)
    {
        var data = image.Rows.AsSpan(first * image.RowBytes, count * image.RowBytes).ToArray();
        for (var start = 0; start < data.Length; start += image.RowBytes)
            for (var i = image.RowBytes - image.BytesPerSample; i >= image.Stride; i -= image.BytesPerSample)
                if (image.BytesPerSample == 1) data[start + i] -= data[start + i - image.Stride];
                else
                    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(start + i), (ushort)(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(start + i))
                        - BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(start + i - image.Stride))));
        return data;
    }

    /// <summary>The Adler-32 sum of RFC 1950, 8.2.</summary>
    private static uint A17Adler32(byte[] data)
    {
        uint a = 1, b = 0;
        foreach (var d in data)
        {
            a = (a + d) % 65521;
            b = (b + a) % 65521;
        }
        return b << 16 | a;
    }
}
