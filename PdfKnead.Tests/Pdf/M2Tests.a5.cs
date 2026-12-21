using System.Buffers.Binary;
using System.IO.Compression;
using PdfKnead.Core.Imaging;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package a5 (ISO/IEC 15948, 6 to 10 and 14, 15 and annexes A to E: integers, compression method 0, conformance):
/// tests written from the sentences of the standard — a chunk length at the top of the range as the first chunk, the zlib header the writer
/// gives large image data and the ones the reader refuses, data behind IEND, and every pair of bit depth and colour type with and without
/// interlacing. The PNG helpers are those of package a3.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ 7.1: integers

    /// <summary>
    /// ISO/IEC 15948, 7.1, sentences 4–7 (reader, beyond the range): a four-byte unsigned integer of PNG goes up to 2^31 − 1. A length of
    /// 2^31 − 1, 2^31 or 2^32 − 1 in the very first chunk behind the signature, over a few bytes, ends the reading as data cut short: the file
    /// has no header and no image and is refused with an InvalidDataException — never an exception of another kind, never a length taken as
    /// negative.
    /// </summary>
    [Theory]
    [InlineData(0x7FFFFFFFu)]
    [InlineData(0x80000000u)]
    [InlineData(0xFFFFFFFFu)]
    public void A5_HugeLengthInTheFirstChunk_RefusedAsNoImage(uint length)
    {
        var first = new byte[12 + 13];
        BinaryPrimitives.WriteUInt32BigEndian(first, length);
        "IHDR"u8.CopyTo(first.AsSpan(4));
        A3Header(2, 1, 8, 0).CopyTo(first, 8);
        Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(A3Png(first, A3Chunk("IDAT", A3Zlib([0, 10, 200])), A3Chunk("IEND", []))));
    }

    // ------------------------------------------------------------ 10.1: compression method 0

    /// <summary>The image data of a PNG file: all IDAT chunks joined.</summary>
    private static byte[] A5ImageData(byte[] file) => [.. A3Chunks(file).Where(c => c.Type == "IDAT").SelectMany(c => c.Body)];

    /// <summary>Checks a zlib header for compression method 0: method 8, a window of at most 32 768 bytes, no preset dictionary, FCHECK.</summary>
    private static void A5AssertZlibHeader(byte[] z, string where)
    {
        Assert.True(z[0] == 0x78, $"{where}: erstes Byte {z[0]:X2}");
        Assert.True((z[1] & 0x20) == 0, $"{where}: voreingestelltes Wörterbuch");
        Assert.True((z[0] << 8 | z[1]) % 31 == 0, $"{where}: FCHECK");
    }

    /// <summary>
    /// ISO/IEC 15948, 10.1, sentences 8–12 (writer, data above 16 384 bytes): the zlib header names method 8 and a window of at most 32 768
    /// bytes and no preset dictionary, and only data of 16 384 bytes or fewer may name a smaller window. The image data of an RGB image of
    /// 60 000 raw bytes, and the iCCP profile of 20 000 bytes beside it, begin with 0x78 and the dictionary bit clear.
    /// </summary>
    [Fact]
    public void A5_ZlibHeader_OfLargeData_Window32KilobytesAndNoDictionary()
    {
        var random = new Random(15948);
        var profile = new byte[20000];
        random.NextBytes(profile);
        using var output = new MemoryStream();
        PngEncoder.Encode(200, 100, 8, PngColorType.Rgb, (_, row) => random.NextBytes(row), output, iccProfile: profile);
        var file = output.ToArray();
        A5AssertZlibHeader(A5ImageData(file), "IDAT");
        var iccp = A3Chunks(file).Single(c => c.Type == "iCCP").Body;
        var zero = Array.IndexOf(iccp, (byte)0);
        Assert.Equal(0, iccp[zero + 1]);   // compression method 0
        A5AssertZlibHeader(iccp[(zero + 2)..], "iCCP");
    }

    /// <summary>Raw deflate data of <paramref name="data"/> behind the two header bytes <paramref name="cmf"/> and <paramref name="flg"/>, with its Adler-32.</summary>
    private static byte[] A5Zlib(byte cmf, byte flg, byte[] data)
    {
        using var deflated = new MemoryStream();
        using (var d = new DeflateStream(deflated, CompressionLevel.SmallestSize, leaveOpen: true)) d.Write(data);
        uint a = 1, b = 0;
        foreach (var x in data) (a, b) = ((a + x) % 65521, (b + (a + x) % 65521) % 65521);
        var adler = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(adler, b << 16 | a);
        return [cmf, flg, .. deflated.ToArray(), .. adler];
    }

    /// <summary>
    /// ISO/IEC 15948, 10.1, sentences 8–12 (reader, beside the rule): a header with a window of 256 bytes is what an encoder may write for small
    /// data and is read; one with a window of 65 536 bytes or with method 15 breaks the rule and the file is refused with an
    /// InvalidDataException. (A preset dictionary is refused as well: PngIso15948Tests.Zlib_AcrossChunks_NoPresetDictionary.)
    /// </summary>
    [Fact]
    public void A5_ZlibHeader_Window256Read_Window64KilobytesAndMethod15Refused()
    {
        byte[] row = [0, 10, 200];
        byte[] Grey(byte[] z) => A3Png(A3Chunk("IHDR", A3Header(2, 1, 8, 0)), A3Chunk("IDAT", z), A3Chunk("IEND", []));
        Assert.Equal(0, (0x08 << 8 | 0x1D) % 31);
        Assert.Equal(new byte[] { 10, 10, 10, 255, 200, 200, 200, 255 }, PngDecoder.Decode(Grey(A5Zlib(0x08, 0x1D, row))).Pixels);
        Assert.Equal(0, (0x88 << 8 | 0x1C) % 31);
        Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(Grey(A5Zlib(0x88, 0x1C, row))));
        Assert.Equal(0, (0x7F << 8 | 0x07) % 31);
        Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(Grey(A5Zlib(0x7F, 0x07, row))));
    }

    // ------------------------------------------------------------ 15.2.1: conformance of PNG datastreams

    /// <summary>
    /// ISO/IEC 15948, 15.2.1, sentences 1–13 (reader, a datastream that does not conform): nothing follows IEND in a conforming datastream. A
    /// file with bytes behind IEND — an unknown critical chunk with a right CRC, a second IDAT, and loose bytes — is still a PNG and reads as
    /// without them; what follows IEND is passed over.
    /// </summary>
    [Fact]
    public void A5_DataBehindIend_ImageReadRestPassedOver()
    {
        var image = A3Png(A3Chunk("IHDR", A3Header(2, 1, 8, 0)), A3Chunk("IDAT", A3Zlib([0, 10, 200])), A3Chunk("IEND", []));
        byte[] behind = [.. image, .. A3Chunk("CRIT", [1]), .. A3Chunk("IDAT", A3Zlib([0, 99, 99])), 1, 2, 3, 4, 5];
        Assert.True(PngDecoder.IsPng(behind));
        Assert.Equal(PngDecoder.Decode(image).Pixels, PngDecoder.Decode(behind).Pixels);
        Assert.Equal(new byte[] { 10, 10, 10, 255, 200, 200, 200, 255 }, PngDecoder.Decode(behind).Pixels);
    }

    // ------------------------------------------------------------ 15.2.3: conformance of PNG decoders

    /// <summary>The valid pairs of colour type and bit depth (ISO/IEC 15948, 11.2.2): 15 of them.</summary>
    public static TheoryData<int, int, int> A5Pairs()
    {
        var data = new TheoryData<int, int, int>();
        foreach (var (type, depths) in new (int, int[])[] { (0, [1, 2, 4, 8, 16]), (2, [8, 16]), (3, [1, 2, 4, 8]), (4, [8, 16]), (6, [8, 16]) })
            foreach (var depth in depths)
                foreach (var interlace in new[] { 0, 1 })
                    data.Add(type, depth, interlace);
        return data;
    }

    /// <summary>
    /// ISO/IEC 15948, 15.2.3, sentences 10–16 (decoder, every case it must support): each valid pair of colour type and bit depth, without and
    /// with Adam7 interlacing, reads — an image of 5 × 4 pixels whose samples run through the range of the depth (palette indices through a
    /// palette of 2^depth entries), filter type 0, packed here after the rules of the standard: every pixel has the colour and opacity its
    /// samples give, scaled to 8 bits (at 16 bits by v · 255 / 65 535, rounded).
    /// </summary>
    [Theory]
    [MemberData(nameof(A5Pairs))]
    public void A5_EveryValidPairOfBitDepthAndColourType_Read(int type, int depth, int interlace)
    {
        const int width = 5, height = 4;
        var channels = type switch { 2 => 3, 4 => 2, 6 => 4, _ => 1 };
        var max = (1 << depth) - 1;
        int Sample(int x, int y, int c) => depth == 16 ? (x * 9001 + y * 13007 + c * 2027 + 129) & 0xFFFF : (x * 37 + y * 91 + c * 53 + 11) % (max + 1);
        int Scaled(int v) => depth == 16 ? (int)Math.Round(v / 257.0) : v * 255 / max;
        var palette = new byte[type == 3 ? (max + 1) * 3 : 0];
        for (var i = 0; i < palette.Length / 3; i++) (palette[i * 3], palette[i * 3 + 1], palette[i * 3 + 2]) = ((byte)(i * 3), (byte)(255 - i), (byte)(i * 7));

        // the rows of one (sub)image: filter byte 0, then the samples packed from the most significant bit, 16 bits big-endian
        var raw = new List<byte>();
        void Rows(int x0, int y0, int dx, int dy)
        {
            var w = (width - x0 + dx - 1) / dx;
            var h = (height - y0 + dy - 1) / dy;
            if (w <= 0 || h <= 0) return;   // an empty pass has no rows at all
            for (var row = 0; row < h; row++)
            {
                raw.Add(0);
                var bits = new List<int>();
                for (var col = 0; col < w; col++)
                    for (var c = 0; c < channels; c++)
                        bits.Add(Sample(x0 + col * dx, y0 + row * dy, c));
                if (depth == 16)
                    foreach (var v in bits) raw.AddRange([(byte)(v >> 8), (byte)v]);
                else if (depth == 8)
                    foreach (var v in bits) raw.Add((byte)v);
                else
                {
                    var packed = new byte[(bits.Count * depth + 7) / 8];
                    for (var i = 0; i < bits.Count; i++) packed[i * depth / 8] |= (byte)(bits[i] << (8 - depth - i * depth % 8));
                    raw.AddRange(packed);
                }
            }
        }
        if (interlace == 0) Rows(0, 0, 1, 1);
        else
            foreach (var (x0, y0, dx, dy) in new[] { (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2) })
                Rows(x0, y0, dx, dy);

        byte[][] plte = type == 3 ? [A3Chunk("PLTE", palette)] : [];
        var image = PngDecoder.Decode(A3Png([A3Chunk("IHDR", A3Header(width, height, depth, type, interlace)), .. plte,
            A3Chunk("IDAT", A3Zlib([.. raw])), A3Chunk("IEND", [])]));
        Assert.Equal((width, height), (image.Width, image.Height));
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var expected = type switch
                {
                    0 => [Scaled(Sample(x, y, 0)), Scaled(Sample(x, y, 0)), Scaled(Sample(x, y, 0)), 255],
                    2 => [Scaled(Sample(x, y, 0)), Scaled(Sample(x, y, 1)), Scaled(Sample(x, y, 2)), 255],
                    3 => [palette[Sample(x, y, 0) * 3], palette[Sample(x, y, 0) * 3 + 1], palette[Sample(x, y, 0) * 3 + 2], 255],
                    4 => [Scaled(Sample(x, y, 0)), Scaled(Sample(x, y, 0)), Scaled(Sample(x, y, 0)), Scaled(Sample(x, y, 1))],
                    _ => new[] { Scaled(Sample(x, y, 0)), Scaled(Sample(x, y, 1)), Scaled(Sample(x, y, 2)), Scaled(Sample(x, y, 3)) },
                };
                var at = (y * width + x) * 4;
                Assert.True(expected.SequenceEqual(image.Pixels[at..(at + 4)].Select(b => (int)b)), $"Pixel ({x}, {y})");
            }
    }
}
