using PdfKnead.Core.Imaging;
using PdfKnead.Services;
using SkiaSharp;

namespace PdfKnead.Tests.Ui;

/// <summary>Tests for loading images for signatures: decoding at reduced size and all EXIF orientations.</summary>
[Collection(nameof(UiCollection))]
public sealed class ImageLoaderTests
{
    /// <summary>Builds a 3 × 2 image in which every pixel has its own colour (red = column, green = row).</summary>
    private static RgbaImage Sample()
    {
        var image = RgbaImage.Blank(3, 2);
        for (var y = 0; y < 2; y++)
            for (var x = 0; x < 3; x++)
                ((byte[])[(byte)(x * 100), (byte)(y * 100), 0, 255]).CopyTo(image.Pixels, (y * 3 + x) * 4);
        return image;
    }

    private static (int X, int Y) At(RgbaImage image, int x, int y) =>
        (image.Pixels[(y * image.Width + x) * 4] / 100, image.Pixels[(y * image.Width + x) * 4 + 1] / 100);

    [Fact]
    public void Orient_AllEightExifOrientations()
    {
        var s = Sample();
        // Which source pixel ends up at the top left of the result? (EXIF 1–8)
        Assert.Equal((0, 0), At(ImageLoader.Orient(s, SKEncodedOrigin.TopLeft), 0, 0));
        Assert.Equal((2, 0), At(ImageLoader.Orient(s, SKEncodedOrigin.TopRight), 0, 0));      // mirrored
        Assert.Equal((2, 1), At(ImageLoader.Orient(s, SKEncodedOrigin.BottomRight), 0, 0));   // 180°
        Assert.Equal((0, 1), At(ImageLoader.Orient(s, SKEncodedOrigin.BottomLeft), 0, 0));    // flipped vertically
        Assert.Equal((0, 0), At(ImageLoader.Orient(s, SKEncodedOrigin.LeftTop), 0, 0));       // transposed
        Assert.Equal((0, 1), At(ImageLoader.Orient(s, SKEncodedOrigin.RightTop), 0, 0));      // 90° clockwise
        Assert.Equal((2, 1), At(ImageLoader.Orient(s, SKEncodedOrigin.RightBottom), 0, 0));   // transverse
        Assert.Equal((2, 0), At(ImageLoader.Orient(s, SKEncodedOrigin.LeftBottom), 0, 0));    // 270°
        foreach (var origin in (SKEncodedOrigin[])[SKEncodedOrigin.LeftTop, SKEncodedOrigin.RightTop, SKEncodedOrigin.RightBottom, SKEncodedOrigin.LeftBottom])
            Assert.Equal((2, 3), (ImageLoader.Orient(s, origin).Width, ImageLoader.Orient(s, origin).Height));
        // 90° and 270° cancel each other out, and so does mirroring twice
        Assert.Equal(s.Pixels, ImageLoader.Orient(ImageLoader.Orient(s, SKEncodedOrigin.RightTop), SKEncodedOrigin.LeftBottom).Pixels);
        Assert.Equal(s.Pixels, ImageLoader.Orient(ImageLoader.Orient(s, SKEncodedOrigin.RightBottom), SKEncodedOrigin.RightBottom).Pixels);
        Assert.Equal(s.Pixels, ImageLoader.Orient(ImageLoader.Orient(s, SKEncodedOrigin.LeftTop), SKEncodedOrigin.LeftTop).Pixels);
    }

    /// <summary>A large JPEG decoded at reduced size gives the same result as a full decode followed by downscaling.</summary>
    [Fact]
    public void LargeJpeg_DecodedScaled_LooksLikeFullDecode()
    {
        var file = Path.Combine(Path.GetTempPath(), "pdf-knead-tests", $"foto-{Guid.NewGuid():N}.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using (var bitmap = new SKBitmap(4000, 3000))
        {
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.White);
                using var paint = new SKPaint { Color = new SKColor(20, 40, 140), StrokeWidth = 24, IsAntialias = true, Style = SKPaintStyle.Stroke };
                for (var i = 0; i < 12; i++) canvas.DrawLine(300 + i * 280, 900, 520 + i * 260, 2100 + i % 3 * 120, paint);
            }
            using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 92);
            File.WriteAllBytes(file, data.ToArray());
        }
        // Detailed messages: in the full test run this test failed twice without a message (suspected cause: a virus scanner locking the new file)
        var loaded = ImageLoader.Load(file);
        Assert.True(loaded is not null, $"ImageLoader.Load lieferte nichts (Datei da: {File.Exists(file)}, {new FileInfo(file).Length} Bytes)");
        using var decoded = SKBitmap.Decode(file);
        Assert.True(decoded is not null, "SKBitmap.Decode lieferte nichts");
        using var full = decoded.Copy(SKColorType.Rgba8888);
        var reference = ImageTools.Downscale(new RgbaImage(full.Width, full.Height, full.Bytes), ImageLoader.MaxSide);
        Assert.Equal((reference.Width, reference.Height), (loaded.Width, loaded.Height));
        long sum = 0;
        for (var i = 0; i < loaded.Pixels.Length; i++) sum += Math.Abs(loaded.Pixels[i] - reference.Pixels[i]);
        var mean = (double)sum / loaded.Pixels.Length;
        Assert.True(mean < 1.5, $"mittlere Abweichung {mean:0.00}");
        File.Delete(file);
    }

    /// <summary>
    /// A PNG is decoded at full size before it is scaled down, and its size comes from the header: a file of a few bytes naming more than
    /// <see cref="ImageLoader.MaxPixels"/> pixels is refused before any memory is taken, as an image that cannot be read. Without the bound,
    /// 30 000 × 30 000 pixels passed the largest array (an error the callers do not catch) and 12 000 × 12 000 took 576 MB at once for a file
    /// of 60 bytes (docs/FEHLERGEDAECHTNIS.md, No. 1409; ISO/IEC 15948, 0, sentence 14 asks every decoder to read every conforming image —
    /// the bound is named).
    /// </summary>
    [Theory]
    [InlineData(30_000, 30_000)]
    [InlineData(12_000, 12_000)]
    public void HugePngHeader_RefusedBeforeDecoding(int width, int height)
    {
        var file = Path.Combine(Path.GetTempPath(), "pdf-knead-tests", $"gross-{Guid.NewGuid():N}.png");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        (header[8], header[9]) = (8, 6);   // 8 bits, colour with alpha
        File.WriteAllBytes(file, [137, 80, 78, 71, 13, 10, 26, 10, .. Chunk("IHDR", header), .. Chunk("IDAT", Core.Pdf.Filters.Flate.Encode(new byte[16])),
            .. Chunk("IEND", [])]);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var loaded = ImageLoader.Load(file, ImageLoader.MaxPictureSide);
        var taken = GC.GetAllocatedBytesForCurrentThread() - before;
        File.Delete(file);
        Assert.Null(loaded);
        Assert.True(taken < 16 << 20, $"{taken >> 20} MB");
    }

    /// <summary>
    /// A PNG is read by the own reader, which does what ISO/IEC 15948 asks of a decoder (docs/FEHLERGEDAECHTNIS.md, No. 1439): a palette
    /// image whose tRNS has more entries than the palette reads with the alpha of its entries (11.3.2.1; S-A A316 — the graphics library
    /// passed the chunk over and showed both entries opaque); a grey key in tRNS makes the pixels of that value transparent; a suggested
    /// palette beside true colour leaves the colours as they are (11.2.3); a short tRNS leaves the other entries opaque.
    /// </summary>
    [Fact]
    public void Png_ReadByTheOwnReader_AsTheNormAsks()
    {
        byte[] plte = [255, 0, 0, 0, 255, 0];
        Assert.Equal(new byte[] { 255, 0, 0, 255, 0, 255, 0, 128 },
            LoadPng(Png(3, [Chunk("PLTE", plte), Chunk("tRNS", [255, 128, 0, 0, 0])], [0, 0, 1])).Pixels);
        Assert.Equal(new byte[] { 255, 0, 0, 0, 0, 255, 0, 255 }, LoadPng(Png(3, [Chunk("PLTE", plte), Chunk("tRNS", [0])], [0, 0, 1])).Pixels);
        Assert.Equal(new byte[] { 10, 10, 10, 0, 200, 200, 200, 255 }, LoadPng(Png(0, [Chunk("tRNS", [0, 10])], [0, 10, 200])).Pixels);
        Assert.Equal(new byte[] { 1, 2, 3, 255, 4, 5, 6, 255 }, LoadPng(Png(2, [Chunk("PLTE", [9, 9, 9])], [0, 1, 2, 3, 4, 5, 6])).Pixels);
    }

    /// <summary>
    /// „Bild einfügen“ and „Bild ersetzen“ build the image object from what the loader read: the transparency of a PNG — a grey key and
    /// the alpha of palette entries in tRNS (ISO/IEC 15948, 11.3.2.1) — becomes the soft mask of the image, the colours of a true colour
    /// image with a suggested palette stay its colours.
    /// </summary>
    [Fact]
    public void Png_TransparencyChunk_BecomesTheSoftMaskOfTheImage()
    {
        static byte[]? Mask(RgbaImage image) =>
            (Core.Pdf.Editing.ElementAppearance.ImageStream(image).Dictionary.Get(Core.Pdf.Objects.PdfName.Get("SMask")) as Core.Pdf.Objects.PdfStream)?.RawData;
        Assert.Equal(new byte[] { 0, 255 }, Mask(LoadPng(Png(0, [Chunk("tRNS", [0, 10])], [0, 10, 200]))));
        Assert.Equal(new byte[] { 255, 128 }, Mask(LoadPng(Png(3, [Chunk("PLTE", [255, 0, 0, 0, 255, 0]), Chunk("tRNS", [255, 128])], [0, 0, 1]))));
        var colours = LoadPng(Png(2, [Chunk("PLTE", [9, 9, 9])], [0, 1, 2, 3, 4, 5, 6]));
        Assert.Null(Mask(colours));
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, Core.Pdf.Editing.ElementAppearance.ImageStream(colours).RawData);
    }

    /// <summary>
    /// A PNG with a critical chunk the reader does not know is refused, and the user is told why (ISO/IEC 15948, 5.4: such an image
    /// cannot be shown safely; 13.5: a decoder that can tell the user does so) — for an inserted, a replaced and a signature image alike,
    /// which all load through <see cref="ImageLoader.Load(string, int, out string?)"/>.
    /// </summary>
    [Fact]
    public void Png_UnknownCriticalChunk_RefusedWithAReason()
    {
        var file = PngFile(Png(0, [Chunk("CHNk", [1, 2, 3])], [0, 10, 200]));
        var image = ImageLoader.Load(file, ImageLoader.MaxPictureSide, out var refusal);
        var plain = ImageLoader.Load(PngFile(Png(0, [], [0, 10, 200])), ImageLoader.MaxPictureSide, out var none);
        File.Delete(file);
        Assert.Null(image);
        Assert.Equal(Core.Localization.Tr.T("Das Bild enthält unbekannte Daten und lässt sich nicht sicher anzeigen."), refusal);
        Assert.NotNull(plain);
        Assert.Null(none);
    }

    /// <summary>A 2 × 1 PNG of 8 bits in the colour type, with the chunks between IHDR and IDAT and the raw row (filter byte first).</summary>
    private static byte[] Png(byte colourType, byte[][] between, byte[] row)
    {
        var header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(header, 2);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 1);
        (header[8], header[9]) = (8, colourType);
        return [137, 80, 78, 71, 13, 10, 26, 10, .. Chunk("IHDR", header), .. between.SelectMany(c => c), .. Chunk("IDAT", Core.Pdf.Filters.Flate.Encode(row)),
            .. Chunk("IEND", [])];
    }

    private static string PngFile(byte[] data)
    {
        var file = Path.Combine(Path.GetTempPath(), "pdf-knead-tests", $"png-{Guid.NewGuid():N}.png");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, data);
        return file;
    }

    private static RgbaImage LoadPng(byte[] data)
    {
        var file = PngFile(data);
        var image = ImageLoader.Load(file);
        File.Delete(file);
        Assert.NotNull(image);
        return image;
    }

    private static byte[] Chunk(string type, byte[] body)
    {
        var chunk = new byte[12 + body.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(chunk, (uint)body.Length);
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(chunk, 4);
        body.CopyTo(chunk, 8);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + body.Length),
            Crc32.Update(Crc32.Update(0xFFFFFFFF, chunk.AsSpan(4, 4)), body) ^ 0xFFFFFFFF);
        return chunk;
    }
}
