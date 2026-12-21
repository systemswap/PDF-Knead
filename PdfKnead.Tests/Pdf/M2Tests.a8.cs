using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using PdfKnead.Core.Fonts;
using PdfKnead.Core.Fonts.Layout;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Scanning;
using PdfKnead.Core.Scanning.Escl;
using PdfKnead.Core.Scanning.Wia;
using PdfKnead.Tests.Fonts;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// M2, package a8: ISO/IEC 15948, clause 13 (decoder and viewer behaviour), tests written from the sentences — every valid combination of
/// colour type, bit depth and interlacing read; errors of the datastream handled on every path that reads PNG (the decoder, scanner pages,
/// colour glyphs, signature fonts); an IEND with contents and a gAMA of zero; non-square pixels of a scanner page; grey by the primaries of
/// ITU-R BT.709; transparent pixels of a scanner page. The files are built here (helpers with the prefix A8).
/// </summary>
public sealed partial class M2NormTests
{
    private static readonly byte[] A8Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>A chunk with its CRC.</summary>
    private static byte[] A8Chunk(string type, byte[] body)
    {
        var bytes = new byte[12 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)body.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(bytes, 4);
        body.CopyTo(bytes, 8);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8 + body.Length), Crc32.Update(Crc32.Update(0xFFFFFFFF, bytes.AsSpan(4, 4)), body) ^ 0xFFFFFFFF);
        return bytes;
    }

    private static byte[] A8Png(params byte[][] chunks) => [.. A8Signature, .. chunks.SelectMany(c => c)];

    /// <summary>The 13 bytes of IHDR: compression and filter method 0.</summary>
    private static byte[] A8Header(int width, int height, int depth, int colorType, int interlace = 0)
    {
        var b = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(b, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(4), (uint)height);
        (b[8], b[9], b[12]) = ((byte)depth, (byte)colorType, (byte)interlace);
        return b;
    }

    private static byte[] A8Zlib(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.SmallestSize)) z.Write(data);
        return output.ToArray();
    }

    /// <summary>A grey image of 2 × 1 pixels at 8 bits (10 and 200) with <paramref name="middle"/> between IHDR and IDAT and the given end chunk.</summary>
    private static byte[] A8Grey(byte[][] middle, byte[]? end = null) =>
        A8Png([A8Chunk("IHDR", A8Header(2, 1, 8, 0)), .. middle, A8Chunk("IDAT", A8Zlib([0, 10, 200])), end ?? A8Chunk("IEND", [])]);

    private static readonly byte[] A8GreyPixels = [10, 10, 10, 255, 200, 200, 200, 255];

    // ---- 13.1: every valid combination

    /// <summary>The 15 valid pairs of colour type and bit depth (ISO/IEC 15948, 11.2.2), each without and with Adam7 interlacing.</summary>
    public static TheoryData<int, int, int> A8ValidCombinations
    {
        get
        {
            var data = new TheoryData<int, int, int>();
            foreach (var (type, depths) in new (int, int[])[] { (0, [1, 2, 4, 8, 16]), (2, [8, 16]), (3, [1, 2, 4, 8]), (4, [8, 16]), (6, [8, 16]) })
                foreach (var depth in depths)
                    foreach (var interlace in new[] { 0, 1 })
                        data.Add(type, depth, interlace);
            return data;
        }
    }

    /// <summary>The row filter of filter method 0 applied to <paramref name="row"/> (the unfiltered row above it, or null at the top of a pass).</summary>
    private static byte[] A8Filtered(byte[] row, byte[]? above, int type, int bpp)
    {
        static int Paeth(int a, int b, int c)
        {
            int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
        var output = new byte[row.Length + 1];
        output[0] = (byte)type;
        for (var i = 0; i < row.Length; i++)
        {
            int a = i >= bpp ? row[i - bpp] : 0, b = above?[i] ?? 0, c = i >= bpp && above is not null ? above[i - bpp] : 0;
            var predicted = type switch { 0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2, _ => Paeth(a, b, c) };
            output[i + 1] = (byte)(row[i] - predicted);
        }
        return output;
    }

    /// <summary>
    /// ISO/IEC 15948, 13.1, sentences 1–7: a decoder supports every valid combination of bit depth, colour type, compression, filter and
    /// interlace method. An image of 9 × 7 pixels (every Adam7 pass has pixels) for each of the 15 pairs, once without and once with
    /// interlacing, all five row filters in turn, written here sample by sample: each pixel comes back as written — the samples chosen so that
    /// their 8-bit value is exact (multiples of 255 / (2^depth − 1) below 8 bits, multiples of 257 at 16 bits), the palette colours by index,
    /// alpha where the colour type has it, opaque otherwise.
    /// </summary>
    [Theory]
    [MemberData(nameof(A8ValidCombinations))]
    public void A8_EveryValidCombination_ReadPixelForPixel(int colorType, int depth, int interlace)
    {
        const int width = 9, height = 7;
        var channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, _ => 4 };
        var levels = depth == 16 ? 256 : 1 << depth;   // 16 bits: the values k · 257, both bytes k
        int Sample(int x, int y, int c) => (x * 7 + y * 13 + c * 5 + 3) % levels;
        byte Eight(int k) => depth >= 8 ? (byte)k : (byte)(k * 255 / (levels - 1));
        var palette = colorType == 3
            ? Enumerable.Range(0, levels).SelectMany(i => new[] { (byte)(i * 37 + 11), (byte)(i * 101 + 7), (byte)(i * 53 + 200) }).ToArray()
            : [];
        var bitsPerPixel = channels * depth;
        var bpp = Math.Max(1, bitsPerPixel / 8);

        byte[] Row(int y, int x0, int dx, int w)
        {
            var row = new byte[(w * bitsPerPixel + 7) / 8];
            var bit = 0;
            for (var i = 0; i < w; i++)
                for (var c = 0; c < channels; c++, bit += depth)
                {
                    var k = Sample(x0 + i * dx, y, c);
                    if (depth == 16) (row[bit >> 3], row[(bit >> 3) + 1]) = ((byte)k, (byte)k);
                    else if (depth == 8) row[bit >> 3] = (byte)k;
                    else row[bit >> 3] |= (byte)(k << (8 - depth - (bit & 7)));
                }
            return row;
        }

        (int X, int Y, int Dx, int Dy)[] passes = interlace == 0
            ? [(0, 0, 1, 1)]
            : [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)];
        var data = new List<byte>();
        var rows = 0;
        foreach (var (x0, y0, dx, dy) in passes)
        {
            var w = (width - x0 + dx - 1) / dx;
            byte[]? above = null;
            for (var y = y0; y < height; y += dy)
            {
                var row = Row(y, x0, dx, w);
                data.AddRange(A8Filtered(row, above, rows++ % 5, bpp));
                above = row;
            }
        }
        var file = A8Png([A8Chunk("IHDR", A8Header(width, height, depth, colorType, interlace)), .. colorType == 3 ? new[] { A8Chunk("PLTE", palette) } : [],
            A8Chunk("IDAT", A8Zlib([.. data])), A8Chunk("IEND", [])]);

        var expected = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var at = (y * width + x) * 4;
                byte[] pixel = colorType switch
                {
                    0 => [Eight(Sample(x, y, 0)), Eight(Sample(x, y, 0)), Eight(Sample(x, y, 0)), 255],
                    2 => [Eight(Sample(x, y, 0)), Eight(Sample(x, y, 1)), Eight(Sample(x, y, 2)), 255],
                    3 => [palette[Sample(x, y, 0) * 3], palette[Sample(x, y, 0) * 3 + 1], palette[Sample(x, y, 0) * 3 + 2], 255],
                    4 => [Eight(Sample(x, y, 0)), Eight(Sample(x, y, 0)), Eight(Sample(x, y, 0)), Eight(Sample(x, y, 1))],
                    _ => [Eight(Sample(x, y, 0)), Eight(Sample(x, y, 1)), Eight(Sample(x, y, 2)), Eight(Sample(x, y, 3))],
                };
                pixel.CopyTo(expected, at);
            }
        var image = PngDecoder.Decode(file);
        Assert.Equal((width, height, false), (image.Width, image.Height, image.Damaged));
        Assert.Equal(expected, image.Pixels);
    }

    // ---- 13.2, 13.3, 13.4: errors of the datastream on every path

    /// <summary>A chunk header naming <paramref name="length"/> bytes of type teXt, without the bytes.</summary>
    private static byte[] A8HugeChunk(uint length)
    {
        var b = new byte[12];
        BinaryPrimitives.WriteUInt32BigEndian(b, length);
        "teXt"u8.CopyTo(b.AsSpan(4));
        return b;
    }

    /// <summary>
    /// Every PNG image in <paramref name="data"/>, in place: the chunk right behind IHDR gets <paramref name="length"/> as its length (type teXt).
    /// </summary>
    private static byte[] A8SpoiltBehindTheHeader(byte[] data, uint length)
    {
        var copy = (byte[])data.Clone();
        for (var from = 0; copy.AsSpan(from).IndexOf(A8Signature) is var i and >= 0;)
        {
            var start = from + i;
            if (copy.AsSpan(start + 12, 4).SequenceEqual("IHDR"u8))
            {
                BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(start + 33), length);
                "teXt"u8.CopyTo(copy.AsSpan(start + 37));
            }
            from = start + 8;
        }
        return copy;
    }

    /// <summary>
    /// Every PNG embedded as base64 in an uncompressed SVG table, spoilt as <see cref="A8SpoiltBehindTheHeader"/> does (same length in base64).
    /// </summary>
    private static byte[] A8SpoiltSvgImages(byte[] font, uint length)
    {
        var copy = (byte[])font.Clone();
        var prefix = "data:image/png;base64,"u8.ToArray();
        for (var from = 0; copy.AsSpan(from).IndexOf(prefix) is var i and >= 0;)
        {
            var start = from + i + prefix.Length;
            var end = Array.IndexOf(copy, (byte)'"', start);
            var png = Convert.FromBase64String(Encoding.ASCII.GetString(copy, start, end - start));
            Encoding.ASCII.GetBytes(Convert.ToBase64String(A8SpoiltBehindTheHeader(png, length))).CopyTo(copy, start);
            from = end;
        }
        return copy;
    }

    /// <summary>
    /// ISO/IEC 15948, 13.2, sentences 35–40 (fatal condition): a chunk length just below 2^31 right behind IHDR, over the few bytes that follow,
    /// corrupts the datastream — every reader of PNG fails gracefully and the program goes on: the decoder refuses with its own exception, a
    /// scanner page over eSCL and over WIA is refused with a scanner error, and a colour glyph of an sbix, CBDT and SVG font spoilt so gives
    /// no image and no exception (the glyph keeps its outline, a name of such glyphs composes to no image).
    /// </summary>
    [Fact]
    public void A8_ChunkLengthJustBelow2To31_EveryReaderFailsGracefully()
    {
        foreach (var length in new[] { 0x7FFFFFFFu, 0x7FFFFFF0u })
        {
            var file = A8Png(A8Chunk("IHDR", A8Header(2, 1, 8, 2)), A8HugeChunk(length));
            Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(file));
            Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(file, complete: true));
            Assert.ThrowsAny<ScanException>(() => EsclImage.Decode(file, "image/png", 300));
            Assert.ThrowsAny<ScanException>(() => WiaImage.Decode(new ArrayPageData(file), 300, gray: false));
        }
        foreach (var kind in new[] { ColorFontBuilder.Kind.Sbix, ColorFontBuilder.Kind.Cbdt, ColorFontBuilder.Kind.SvgShared })
        {
            var original = ColorFontBuilder.Build(kind, 64);
            var intact = OpenTypeFont.Parse(original);
            var a = intact.GlyphForUnicode('A');
            Assert.NotNull(ColorGlyphs.For(intact)!.Glyph(a));
            foreach (var length in new[] { 0x7FFFFFFFu, 0x7FFFFFF0u })
            {
                var spoilt = kind == ColorFontBuilder.Kind.SvgShared ? A8SpoiltSvgImages(original, length) : A8SpoiltBehindTheHeader(original, length);
                Assert.NotEqual(original, spoilt);
                var font = OpenTypeFont.Parse(spoilt);
                var colour = ColorGlyphs.For(font);
                Assert.NotNull(colour);
                Assert.Null(colour.Glyph(a));
                Assert.Null(colour.Compose(TextShaper.For(font).Shape("Aa"), font.UnitsPerEm));
            }
        }
    }

    /// <summary>
    /// The free handwriting font with an sbix table of one strike, as <see cref="ColorFontBuilder"/> writes it; <paramref name="png"/> gives
    /// the PNG stored for each glyph image the builder drew.
    /// </summary>
    private static byte[] A8SbixFont(int ppem, Func<ColorFontBuilder.Image, byte[]> png)
    {
        static void U16(List<byte> list, int v) => list.AddRange([(byte)(v >> 8), (byte)v]);
        static void U32(List<byte> list, int v) => list.AddRange([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
        var source = EmbeddedFonts.LoadHandwriting("PatrickHand-Regular.ttf");
        var font = OpenTypeFont.Parse(source);
        var images = ColorFontBuilder.Images(font, ppem).ToDictionary(i => i.Glyph);
        var k = (double)ppem / font.UnitsPerEm;
        var data = new List<byte>();
        var offsets = new List<int>();
        var header = 4 + 4 * (font.GlyphCount + 1);
        for (var g = 0; g < font.GlyphCount; g++)
        {
            offsets.Add(header + data.Count);
            if (!images.TryGetValue(g, out var image)) continue;
            // the origin counts from the lower left corner of the glyph box for a glyph with contours (OpenType sbix)
            var (xMin, yMin) = font.ContourCorner(g) ?? (0, 0);
            U16(data, (short)(image.Left - (int)Math.Round(xMin * k)));
            U16(data, (short)(image.Bottom - (int)Math.Round(yMin * k)));
            data.AddRange("png "u8.ToArray());
            data.AddRange(png(image));
        }
        offsets.Add(header + data.Count);
        var table = new List<byte>();
        U16(table, 1);       // version
        U16(table, 1);       // flags
        U32(table, 1);       // one strike
        U32(table, 12);      // at offset 12
        U16(table, ppem);
        U16(table, 72);
        foreach (var offset in offsets) U32(table, offset);
        table.AddRange(data);
        return ColorFontBuilder.WithTables(source, new Dictionary<string, byte[]?> { ["sbix"] = [.. table] });
    }

    /// <summary><paramref name="png"/> with a chunk inserted right behind IHDR.</summary>
    private static byte[] A8WithChunk(byte[] png, string type, byte[] body) => [.. png[..33], .. A8Chunk(type, body), .. png[33..]];

    /// <summary>
    /// ISO/IEC 15948, 13.2, sentences 12–14 and 35–40 (a recoverable, non-fatal error): the image of a colour glyph whose palette index lies
    /// beyond its palette is read on (the pixel drawn black and opaque), the glyph keeps its image and the name still composes — and the damage
    /// is reported on the way to the user: the decoder marks the glyph image as damaged, and the composed image of the signature carries the
    /// mark on, so that setting the signature can tell the user.
    /// </summary>
    [Fact]
    public void A8_ColourGlyphWithARecoverableError_ReadOn_AndTheDamageReachesTheSignature()
    {
        var plain = OpenTypeFont.Parse(EmbeddedFonts.LoadHandwriting("PatrickHand-Regular.ttf"));
        var a = plain.GlyphForUnicode('A');
        var bytes = A8SbixFont(64, image =>
        {
            if (image.Glyph != a) return image.Png;
            // eight bits, two colours (the ink and a clear one); the first pixel has the index 9
            var raw = new byte[image.Height * (image.Width + 1)];
            raw[1] = 9;
            return A8Png(A8Chunk("IHDR", A8Header(image.Width, image.Height, 8, 3)), A8Chunk("PLTE", [0x10, 0x20, 0x90, 255, 255, 255]),
                A8Chunk("tRNS", [255, 0]), A8Chunk("IDAT", A8Zlib(raw)), A8Chunk("IEND", []));
        });
        var font = OpenTypeFont.Parse(bytes);
        var colour = ColorGlyphs.For(font)!;
        var glyph = colour.Glyph(a);
        Assert.NotNull(glyph);
        Assert.Equal(new byte[] { 0, 0, 0, 255, 0x10, 0x20, 0x90, 255 }, glyph.Value.Image.Pixels[..8]);
        Assert.True(glyph.Value.Image.Damaged);
        var composed = colour.Compose(TextShaper.For(font).Shape("A"), font.UnitsPerEm);
        Assert.NotNull(composed);
        Assert.True(composed.Damaged, "das Bild der Unterschrift trägt den Schaden des Farbzeichens nicht weiter");
    }

    /// <summary>
    /// ISO/IEC 15948, 13.16, sentences 1–33 (way „Unterschrift“ with a colour font): the images of colour glyphs are composed source over
    /// destination, not premultiplied (S-B B51) — two half-transparent red glyph images of 4 × 4 pixels, the second 2 pixels to the right of
    /// the first, give the opacity 128 where one lies, the opacity of both where they overlap, and the red unchanged.
    /// </summary>
    [Fact]
    public void A8_ColourGlyphs_ComposedSourceOverDestination()
    {
        var a = OpenTypeFont.Parse(EmbeddedFonts.LoadHandwriting("PatrickHand-Regular.ttf")).GlyphForUnicode('A');
        var raw = new byte[4 * (1 + 4 * 4)];
        for (var y = 0; y < 4; y++)
            for (var x = 0; x < 4; x++)
                (raw[y * 17 + 1 + x * 4], raw[y * 17 + 4 + x * 4]) = (200, 128);
        var red = A8Png(A8Chunk("IHDR", A8Header(4, 4, 8, 6)), A8Chunk("IDAT", A8Zlib(raw)), A8Chunk("IEND", []));
        var font = OpenTypeFont.Parse(A8SbixFont(64, image => image.Glyph == a ? red : image.Png));
        var colour = ColorGlyphs.For(font)!;
        var composed = colour.Compose([new ShapedGlyph { Glyph = a, XAdvance = 2.0 * font.UnitsPerEm / 64 }, new ShapedGlyph { Glyph = a }],
            font.UnitsPerEm)!;
        Assert.Equal((6, 4), (composed.Width, composed.Height));
        var half = 128 / 255.0;
        var both = (byte)Math.Round((half + half * (1 - half)) * 255);
        for (var y = 0; y < 4; y++)
            for (var x = 0; x < 6; x++)
            {
                var at = (y * 6 + x) * 4;
                Assert.Equal(new byte[] { 200, 0, 0, x is 2 or 3 ? both : (byte)128 }, composed.Pixels[at..(at + 4)]);
            }
    }

    /// <summary>
    /// ISO/IEC 15948, 13.3, sentences 8–14 (with 13.2, sentence 29): IEND has a known length of zero; an IEND with four bytes of contents is an
    /// error the decoder may pass over, as an invalid IEND is the example of an error a decoder recovers from — the image reads as written, not
    /// marked as damaged, also as a scanner page.
    /// </summary>
    [Fact]
    public void A8_EndChunkWithContents_PassedOver_ImageReads()
    {
        var file = A8Grey([], A8Chunk("IEND", [1, 2, 3, 4]));
        var image = PngDecoder.Decode(file);
        Assert.Equal(A8GreyPixels, image.Pixels);
        Assert.False(image.Damaged);
        Assert.Equal(new byte[] { 10, 200 }, EsclImage.Decode(file, "image/png", 300).Pixels);
    }

    // ---- 13.6, 13.13, 13.14, 13.16: pixel dimensions, gamma, grey, alpha

    /// <summary>
    /// ISO/IEC 15948, 13.6, sentences 1–11 (the unit is known): non-square pixels may be shown as square ones. A scanner page with pHYs in
    /// pixels per metre: 11 811 on both axes counts as 300 dpi; 11 811 across and 5 905 down (300 and 150 dpi) gives the resolution asked for
    /// (200), the page keeps its pixels — square, not stretched.
    /// </summary>
    [Fact]
    public void A8_ScannerPage_NonSquarePixelsInMetres_ResolutionAskedFor_PixelsKept()
    {
        static byte[] Page(uint x, uint y)
        {
            var phys = new byte[9];
            BinaryPrimitives.WriteUInt32BigEndian(phys, x);
            BinaryPrimitives.WriteUInt32BigEndian(phys.AsSpan(4), y);
            phys[8] = 1;
            return A8Grey([A8Chunk("pHYs", phys)]);
        }
        Assert.Equal(300, EsclImage.Decode(Page(11811, 11811), "image/png", 200).Dpi);
        var page = EsclImage.Decode(Page(11811, 5905), "image/png", 200);
        Assert.Equal((2, 1, 1, 200), (page.Width, page.Height, page.Channels, page.Dpi));
        Assert.Equal(new byte[] { 10, 200 }, page.Pixels);
    }

    /// <summary>
    /// ISO/IEC 15948, 13.13, sentences 19–30: a gAMA chunk with the value zero carries no usable gamma and is passed over — the image reads as
    /// without gAMA.
    /// </summary>
    [Fact]
    public void A8_GammaZero_ReadAsWithoutGamma()
    {
        var image = PngDecoder.Decode(A8Grey([A8Chunk("gAMA", [0, 0, 0, 0])]));
        Assert.Equal(PngDecoder.Decode(A8Grey([])).Pixels, image.Pixels);
        Assert.Equal(A8GreyPixels, image.Pixels);
        Assert.False(image.Damaged);
    }

    /// <summary>
    /// ISO/IEC 15948, 13.14, sentences 20–25, for the background removal of an image signature (a scanned or photographed signature): the
    /// lightness of a colour pixel is the luminance with the weights of the primaries of ITU-R BT.709, not those of the NTSC primaries. Paper
    /// (70 white pixels) and ink (10 black ones) set the scale, so the opacity of a pixel is 255 minus its lightness: pure red 201, green 73,
    /// blue 237 (the NTSC weights would give 179, 105 and 226).
    /// </summary>
    [Fact]
    public void A8_RemoveWhiteBackground_LightnessByTheWeightsOfBt709()
    {
        var image = RgbaImage.Blank(10, 10);
        for (var i = 0; i < 100; i++)
        {
            byte[] p = i < 70 ? [255, 255, 255, 255] : i < 80 ? [0, 0, 0, 255] : i < 87 ? [255, 0, 0, 255] : i < 94 ? [0, 255, 0, 255] : [0, 0, 255, 255];
            p.CopyTo(image.Pixels, i * 4);
        }
        var result = ImageTools.RemoveWhiteBackground(image);
        Assert.Equal((0, 255, 201, 73, 237), (result.Pixels[0 * 4 + 3], result.Pixels[70 * 4 + 3], result.Pixels[80 * 4 + 3], result.Pixels[87 * 4 + 3],
            result.Pixels[94 * 4 + 3]));
    }

    /// <summary>
    /// ISO/IEC 15948, 13.16, sentences 1–10 and 36–43: an image with transparency is shown composited against a background — at least
    /// transparent pixels replaced by one background colour, the opaque ones unchanged; a partly covered pixel is mixed with the background
    /// by its alpha, or, by a decoder that handles only full transparency, taken as opaque. A scanner page over eSCL and over WIA as RGBA:
    /// two clear pixels of different stored colours both become the background, an opaque one stays, one with alpha 128 is mixed or opaque;
    /// as RGB with a tRNS key: the pixel of the key colour becomes the same background, the other stays.
    /// </summary>
    [Fact]
    public void A8_ScannerPage_TransparentPixels_OneBackground_OpaqueUnchanged()
    {
        var rgba = A8Png(A8Chunk("IHDR", A8Header(4, 1, 8, 6)),
            A8Chunk("IDAT", A8Zlib([0, 10, 20, 30, 0, 200, 100, 50, 0, 60, 70, 80, 255, 200, 100, 50, 128])), A8Chunk("IEND", []));
        var keyed = A8Png(A8Chunk("IHDR", A8Header(2, 1, 8, 2)), A8Chunk("tRNS", [0, 10, 0, 20, 0, 30]), A8Chunk("IDAT", A8Zlib([0, 10, 20, 30, 60, 70, 80])),
            A8Chunk("IEND", []));
        var failures = new List<string>();
        foreach (var (way, decode) in new (string, Func<byte[], ScannedImage>)[]
                 {
                     ("eSCL", d => EsclImage.Decode(d, "image/png", 300)),
                     ("WIA", d => WiaImage.Decode(new ArrayPageData(d), 300, gray: false)),
                 })
        {
            var page = decode(rgba);
            Assert.Equal(3, page.Channels);
            var p = page.Pixels;
            var background = p[0..3];
            if (!p[3..6].SequenceEqual(background)) failures.Add($"{way}: klare Pixel ({string.Join(", ", p[0..3])}) und ({string.Join(", ", p[3..6])})");
            if (!p[6..9].SequenceEqual(new byte[] { 60, 70, 80 })) failures.Add($"{way}: deckendes Pixel verändert");
            byte[] half = [200, 100, 50];
            var mixed = Enumerable.Range(0, 3).All(c => Math.Abs(p[9 + c] - (128 / 255.0 * half[c] + (1 - 128 / 255.0) * background[c])) <= 1);
            if (!mixed && !p[9..12].SequenceEqual(half)) failures.Add($"{way}: halb deckendes Pixel ({string.Join(", ", p[9..12])})");
            var keyedPage = decode(keyed).Pixels;
            if (!keyedPage[0..3].SequenceEqual(background)) failures.Add($"{way}: Pixel der Schlüsselfarbe ({string.Join(", ", keyedPage[0..3])})");
            if (!keyedPage[3..6].SequenceEqual(new byte[] { 60, 70, 80 })) failures.Add($"{way}: Pixel neben der Schlüsselfarbe verändert");
        }
        Assert.Empty(failures);
    }

    /// <summary>
    /// ISO/IEC 15948, 13.5, sentences 4–6: an unknown critical chunk met while an image is extracted is reported to the user (the image cannot
    /// be shown as its maker meant it); an unknown ancillary chunk, also one with the reserved bit set, is no error. A colour
    /// font (sbix) whose glyph images carry an ancillary chunk „tesT“ imports without a message and its glyphs have their images; the same font
    /// whose glyph images carry a chunk „CRIT“ has no glyph image, and importing it as a signature font tells the user (the import result is
    /// the program's only message to the user about a font).
    /// </summary>
    [Fact]
    public void A8_ColourFontWithAnUnknownCriticalChunk_UserIsTold_AncillaryChunkNoError()
    {
        var folder = Directory.CreateTempSubdirectory("pdf-knead-a8-").FullName;
        try
        {
            var target = Path.Combine(folder, "ziel");
            var ancillary = Path.Combine(folder, "Farbschrift-Hilfsblock.ttf");
            File.WriteAllBytes(ancillary, A8SbixFont(64, image => A8WithChunk(image.Png, "tesT", [1])));
            var ancillaryFont = OpenTypeFont.Parse(File.ReadAllBytes(ancillary));
            Assert.NotNull(ColorGlyphs.For(ancillaryFont)!.Glyph(ancillaryFont.GlyphForUnicode('A')));
            Assert.Null(SignatureFonts.Import(ancillary, [target]).Error);

            var critical = Path.Combine(folder, "Farbschrift-kritisch.ttf");
            File.WriteAllBytes(critical, A8SbixFont(64, image => A8WithChunk(image.Png, "CRIT", [1])));
            var criticalFont = OpenTypeFont.Parse(File.ReadAllBytes(critical));
            Assert.Null(ColorGlyphs.For(criticalFont)!.Glyph(criticalFont.GlyphForUnicode('A')));
            var result = SignatureFonts.Import(critical, [target]);
            Assert.True(result.Error is not null, "der Import einer Farbschrift mit unbekanntem kritischem Block meldet nichts");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    /// <summary>
    /// ISO/IEC 15948, 13.5, sentences 4–6, at import: the check reads the glyph images of every character of Latin-1 the font maps, not only
    /// the four letters that make a font usable. A colour font (sbix) whose only image with a chunk „CRIT“ is that of „ü“ is reported at
    /// import, while „A“ keeps its image for drawing (docs/FEHLERGEDAECHTNIS.md, No. 1432).
    /// </summary>
    [Fact]
    public void A8_ColourFontWithAnUnknownCriticalChunkOnlyInUUmlaut_ImportTellsTheUser()
    {
        var umlaut = OpenTypeFont.Parse(EmbeddedFonts.LoadHandwriting("PatrickHand-Regular.ttf")).GlyphForUnicode('ü');
        Assert.True(umlaut > 0);
        var folder = Directory.CreateTempSubdirectory("pdf-knead-a8-").FullName;
        try
        {
            var file = Path.Combine(folder, "Farbschrift-ü-kritisch.ttf");
            File.WriteAllBytes(file, A8SbixFont(64, image => image.Glyph == umlaut ? A8WithChunk(image.Png, "CRIT", [1]) : image.Png));
            var font = OpenTypeFont.Parse(File.ReadAllBytes(file));
            Assert.NotNull(ColorGlyphs.For(font)!.Glyph(font.GlyphForUnicode('A')));
            var result = SignatureFonts.Import(file, [Path.Combine(folder, "ziel")]);
            Assert.True(result.Error is not null, "der Import meldet den unbekannten kritischen Block im Bild von „ü“ nicht");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    /// <summary>
    /// ISO/IEC 15948, 14.2 and 14.3.2, the examples: a PNG editor that does not know a safe-to-copy ancillary chunk may put it on the wrong side
    /// of a palette it adds, and no program can rely on a private ancillary chunk standing right before IEND — another may have put a chunk
    /// behind it. A decoder therefore takes no meaning from the place of an unknown ancillary chunk: a palette image with an unknown
    /// safe-to-copy chunk before PLTE and another between PLTE and IDAT, and one with a private chunk behind the image data followed by a
    /// further unknown chunk before IEND, read as the same image without them. PDF-Knead edits no PNG file (Teilbereich PNG-7).
    /// </summary>
    [Fact]
    public void A8_UnknownAncillaryChunks_ReadWhereverTheyStand_AsTheExamplesForEditors()
    {
        byte[] palette = [10, 20, 30, 200, 210, 220];
        byte[] Image(byte[][] beforePalette, byte[][] beforeData, byte[][] behindData) => A8Png(
            [A8Chunk("IHDR", A8Header(2, 1, 8, 3)), .. beforePalette, A8Chunk("PLTE", palette), .. beforeData,
             A8Chunk("IDAT", A8Zlib([0, 0, 1])), .. behindData, A8Chunk("IEND", [])]);
        var plain = PngDecoder.Decode(Image([], [], [])).Pixels;
        Assert.Equal(new byte[] { 10, 20, 30, 255, 200, 210, 220, 255 }, plain);
        Assert.Equal(plain, PngDecoder.Decode(Image([A8Chunk("sAFe", [1])], [A8Chunk("sAFe", [2])], [])).Pixels);
        Assert.Equal(plain, PngDecoder.Decode(Image([], [], [A8Chunk("prVt", [3]), A8Chunk("tEXx", [4])])).Pixels);
    }
}
