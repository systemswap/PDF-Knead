using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using PdfKnead.Core.Fonts;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Scanning;
using PdfKnead.Core.Scanning.Escl;
using PdfKnead.Core.Scanning.Wia;
using PdfKnead.Rendering;
using PdfKnead.Tests.Fonts;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package a3 (ISO/IEC 15948, 3.1: the definitions of alpha compaction and of the palette): tests written from the
/// sentences of the standard — the writer keeps an explicit alpha channel where the transparency is not a single colour, true colour is
/// written without a palette, a suggested palette beside true colour changes no pixel. The helpers of this file (PNG chunks and colour fonts
/// with given glyph images) are used by the packages a4 and a5 as well.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers (a3; used by a4 and a5)

    private static readonly byte[] A3Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>A chunk: length, type, data and CRC.</summary>
    private static byte[] A3Chunk(string type, byte[] body)
    {
        var bytes = new byte[12 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)body.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(bytes, 4);
        body.CopyTo(bytes, 8);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8 + body.Length), Crc32.Update(Crc32.Update(0xFFFFFFFF, bytes.AsSpan(4, 4)), body) ^ 0xFFFFFFFF);
        return bytes;
    }

    /// <summary>The 13 bytes of IHDR: compression and filter method 0.</summary>
    private static byte[] A3Header(int width, int height, int depth, int colorType, int interlace = 0)
    {
        var b = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(b, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(4), (uint)height);
        (b[8], b[9], b[12]) = ((byte)depth, (byte)colorType, (byte)interlace);
        return b;
    }

    private static byte[] A3Zlib(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.SmallestSize)) z.Write(data);
        return output.ToArray();
    }

    private static byte[] A3Png(params byte[][] chunks) => [.. A3Signature, .. chunks.SelectMany(c => c)];

    /// <summary>
    /// An image of 8 bits per sample, colour type 2 (or 6 with <paramref name="alpha"/>), every row with filter type 0;
    /// <paramref name="beforeData"/> stand between IHDR and IDAT.
    /// </summary>
    private static byte[] A3Rgb(int width, int height, byte[] samples, bool alpha, params byte[][] beforeData)
    {
        var channels = alpha ? 4 : 3;
        var raw = new List<byte>();
        for (var y = 0; y < height; y++)
        {
            raw.Add(0);
            raw.AddRange(samples.AsSpan(y * width * channels, width * channels).ToArray());
        }
        return A3Png([A3Chunk("IHDR", A3Header(width, height, 8, alpha ? 6 : 2)), .. beforeData, A3Chunk("IDAT", A3Zlib([.. raw])), A3Chunk("IEND", [])]);
    }

    /// <summary>The chunks of a PNG file in their order: type and data.</summary>
    private static List<(string Type, byte[] Body)> A3Chunks(byte[] file)
    {
        var list = new List<(string, byte[])>();
        for (var at = 8; at + 12 <= file.Length;)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            list.Add((Encoding.ASCII.GetString(file, at + 4, 4), file[(at + 8)..(at + 8 + length)]));
            at += 12 + length;
        }
        return list;
    }

    /// <summary>Samples of an image with one colour per pixel, all different as long as there are fewer than 65 536 pixels.</summary>
    private static byte[] A3ManyColours(int pixels, bool alpha)
    {
        var channels = alpha ? 4 : 3;
        var samples = new byte[pixels * channels];
        for (var i = 0; i < pixels; i++)
        {
            (samples[i * channels], samples[i * channels + 1], samples[i * channels + 2]) = ((byte)i, (byte)(i >> 8), 77);
            if (alpha) samples[i * channels + 3] = 255;
        }
        return samples;
    }

    /// <summary>The samples of a decoded image without its alpha (three per pixel), or with it (four).</summary>
    private static byte[] A3Samples(RgbaImage image, bool alpha) =>
        alpha ? image.Pixels : [.. image.Pixels.Where((_, i) => i % 4 != 3)];

    private static void A3U16(List<byte> b, int v)
    {
        b.Add((byte)(v >> 8));
        b.Add((byte)v);
    }

    private static void A3U32(List<byte> b, int v)
    {
        A3U16(b, v >> 16);
        A3U16(b, v);
    }

    /// <summary>The table formats of colour glyph images that hold PNG.</summary>
    public enum A3GlyphTable
    {
        /// <summary>'sbix', one strike.</summary>
        Sbix,

        /// <summary>'CBLC'/'CBDT', one strike, index subtable format 4, image format 18.</summary>
        Cbdt,

        /// <summary>'SVG ', one document per glyph with a single embedded PNG.</summary>
        Svg,
    }

    private const int A3Ppem = 64;

    /// <summary>
    /// A free handwriting font whose glyphs „A“, „a“, „M“ and „m“ all get the image <paramref name="png"/> of
    /// <paramref name="width"/> × <paramref name="height"/> pixels in the table <paramref name="table"/>; the outlines stay.
    /// </summary>
    private static byte[] A3ColourFont(A3GlyphTable table, byte[] png, int width, int height)
    {
        var source = EmbeddedFonts.LoadHandwriting("PatrickHand-Regular.ttf");
        var font = OpenTypeFont.Parse(source);
        var glyphs = "AaMm".Select(c => font.GlyphForUnicode(c)).Where(g => g > 0).Distinct().Order().ToArray();
        var tables = table switch
        {
            A3GlyphTable.Sbix => new Dictionary<string, byte[]?> { ["sbix"] = A3Sbix(font.GlyphCount, glyphs, png) },
            A3GlyphTable.Cbdt => A3Cbdt(glyphs, png, width, height),
            _ => new Dictionary<string, byte[]?> { ["SVG "] = A3Svg(font.UnitsPerEm, glyphs, png, width, height) },
        };
        return ColorFontBuilder.WithTables(source, tables);
    }

    /// <summary>The glyph „A“ of a font from <see cref="A3ColourFont"/>.</summary>
    private static int A3GlyphA(OpenTypeFont font) => font.GlyphForUnicode('A');

    private static byte[] A3Sbix(int glyphCount, int[] glyphs, byte[] png)
    {
        var header = 4 + 4 * (glyphCount + 1);
        var data = new List<byte>();
        var offsets = new List<int>();
        for (var g = 0; g < glyphCount; g++)
        {
            offsets.Add(header + data.Count);
            if (!glyphs.Contains(g)) continue;
            A3U16(data, 0);
            A3U16(data, 0);
            data.AddRange("png "u8.ToArray());
            data.AddRange(png);
        }
        offsets.Add(header + data.Count);
        var table = new List<byte>();
        A3U16(table, 1);    // version
        A3U16(table, 1);    // flags
        A3U32(table, 1);    // one strike
        A3U32(table, 12);   // at the end of this header
        A3U16(table, A3Ppem);
        A3U16(table, 72);
        foreach (var o in offsets) A3U32(table, o);
        table.AddRange(data);
        return [.. table];
    }

    private static Dictionary<string, byte[]?> A3Cbdt(int[] glyphs, byte[] png, int width, int height)
    {
        var data = new List<byte>();
        A3U16(data, 3);
        A3U16(data, 0);
        var at = new List<int>();
        foreach (var _ in glyphs)
        {
            at.Add(data.Count);
            // bigGlyphMetrics: height, width, horizontal bearings and advance, vertical bearings and advance
            data.AddRange([(byte)height, (byte)width, 0, (byte)height, A3Ppem / 2, 0, 0, A3Ppem]);
            A3U32(data, png.Length);
            data.AddRange(png);
        }
        var end = data.Count;
        // one index subtable of format 4: the glyphs with their offsets from the first image, then the end
        var sub = new List<byte>();
        A3U16(sub, 4);
        A3U16(sub, 18);
        A3U32(sub, at[0]);
        A3U32(sub, glyphs.Length);
        for (var i = 0; i < glyphs.Length; i++)
        {
            A3U16(sub, glyphs[i]);
            A3U16(sub, at[i] - at[0]);
        }
        A3U16(sub, 0);
        A3U16(sub, end - at[0]);
        while (sub.Count % 4 != 0) sub.Add(0);
        var array = new List<byte>();
        A3U16(array, glyphs[0]);
        A3U16(array, glyphs[^1]);
        A3U32(array, 8);
        array.AddRange(sub);
        var location = new List<byte>();
        A3U16(location, 3);
        A3U16(location, 0);
        A3U32(location, 1);
        A3U32(location, 8 + 48);   // the index subtable array follows the one BitmapSize record
        A3U32(location, array.Count);
        A3U32(location, 1);
        A3U32(location, 0);
        for (var m = 0; m < 2; m++)
        {
            location.Add(A3Ppem * 8 / 10);
            location.Add(unchecked((byte)(sbyte)(-A3Ppem * 2 / 10)));
            location.AddRange(new byte[10]);
        }
        A3U16(location, glyphs[0]);
        A3U16(location, glyphs[^1]);
        location.AddRange([A3Ppem, A3Ppem, 32, 1]);   // ppemX, ppemY, 32 bits per pixel, horizontal metrics
        location.AddRange(array);
        return new Dictionary<string, byte[]?> { ["CBDT"] = [.. data], ["CBLC"] = [.. location] };
    }

    private static byte[] A3Svg(int unitsPerEm, int[] glyphs, byte[] png, int width, int height)
    {
        var units = (double)unitsPerEm / A3Ppem;
        string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        var documents = glyphs.Select(g => Encoding.UTF8.GetBytes(
            $"""<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" version="1.1"><g id="glyph{g}"><image x="0" y="{N(-height * units)}" width="{N(width * units)}" height="{N(height * units)}" preserveAspectRatio="none" xlink:href="data:image/png;base64,{Convert.ToBase64String(png)}"/></g></svg>""")).ToArray();
        var table = new List<byte>();
        A3U16(table, 0);
        A3U32(table, 10);
        A3U32(table, 0);
        A3U16(table, glyphs.Length);
        var offset = 2 + 12 * glyphs.Length;
        for (var i = 0; i < glyphs.Length; i++)
        {
            A3U16(table, glyphs[i]);
            A3U16(table, glyphs[i]);
            A3U32(table, offset);
            A3U32(table, documents[i].Length);
            offset += documents[i].Length;
        }
        foreach (var d in documents) table.AddRange(d);
        return [.. table];
    }

    // ------------------------------------------------------------ 3.1, sentence 9: alpha compaction

    /// <summary>
    /// ISO/IEC 15948, 3.1, sentence 9 (writer, the condition not met): the alpha channel may be left implicit only when every pixel of one
    /// colour is fully transparent and every other pixel fully opaque. An RGBA image of more than 256 colours in which one colour is once
    /// clear and once opaque, beside a pixel of half opacity, is written with an explicit alpha channel (colour type 6, no tRNS); one of four
    /// colours with the same mix becomes a palette image whose entries keep each opacity. Both read back pixel for pixel.
    /// </summary>
    [Fact]
    public void A3_AlphaCompaction_ConditionNotMet_WriterKeepsTheOpacityOfEveryPixel()
    {
        var many = A3ManyColours(20 * 15, alpha: true);
        byte[] colour = [10, 20, 30];
        colour.CopyTo(many, 0);
        many[3] = 0;
        colour.CopyTo(many, 4);
        many[7] = 255;
        many[11] = 128;
        using var output = new MemoryStream();
        Assert.False(PngEncoder.EncodeColour(20, 15, true, () => (y, row) => many.AsSpan(y * 20 * 4, 20 * 4).CopyTo(row), output));
        var file = output.ToArray();
        var chunks = A3Chunks(file);
        Assert.Equal(6, chunks[0].Body[9]);
        Assert.DoesNotContain(chunks, c => c.Type == "tRNS");
        Assert.Equal(many, PngDecoder.Decode(file).Pixels);

        byte[] few = [10, 20, 30, 0, 10, 20, 30, 255, 200, 0, 0, 255, 0, 200, 0, 128];
        using var palette = new MemoryStream();
        Assert.True(PngEncoder.EncodeColour(4, 1, true, () => (_, row) => few.CopyTo(row), palette));
        Assert.Equal(few, PngDecoder.Decode(palette.ToArray()).Pixels);
    }

    /// <summary>
    /// ISO/IEC 15948, 3.1, sentence 9 (reader): the implicit alpha of true colour — a key of six bytes in tRNS makes exactly the pixels of
    /// that colour fully transparent and leaves all others opaque; at 16 bits both bytes of every sample count, so a pixel that differs from
    /// the key only in the lower byte of one channel stays opaque.
    /// </summary>
    [Fact]
    public void A3_TrueColourKeyOfSixBytes_EightAndSixteenBits_ExactlyThatColourClear()
    {
        var eight = A3Png(A3Chunk("IHDR", A3Header(3, 1, 8, 2)), A3Chunk("tRNS", [0, 10, 0, 20, 0, 30]),
            A3Chunk("IDAT", A3Zlib([0, 10, 20, 30, 10, 20, 31, 200, 0, 0])), A3Chunk("IEND", []));
        Assert.Equal(new byte[] { 10, 20, 30, 0, 10, 20, 31, 255, 200, 0, 0, 255 }, PngDecoder.Decode(eight).Pixels);

        byte[] key = [0x40, 0x01, 0x80, 0x02, 0xC0, 0x03];
        byte[] row = [0, .. key, 0x40, 0x01, 0x80, 0x02, 0xC0, 0x04, 0x40, 0x00, 0x80, 0x02, 0xC0, 0x03];
        var sixteen = A3Png(A3Chunk("IHDR", A3Header(3, 1, 16, 2)), A3Chunk("tRNS", key), A3Chunk("IDAT", A3Zlib(row)), A3Chunk("IEND", []));
        var image = PngDecoder.Decode(sixteen);
        Assert.Equal([0, 255, 255], Enumerable.Range(0, 3).Select(x => (int)image.Pixels[x * 4 + 3]));
    }

    // ------------------------------------------------------------ 3.1, sentence 96: the palette beside true colour

    /// <summary>
    /// ISO/IEC 15948, 3.1, sentence 96 (writer): beside true colour a palette is only a suggestion for indexed displays, and PDF-Knead writes
    /// none — a colour image of more than 256 colours, with and without alpha, is written as true colour (colour type 2 or 6) without PLTE
    /// and without a suggested palette (sPLT), and reads back exactly.
    /// </summary>
    [Fact]
    public void A3_TrueColourOfMoreThan256Colours_WrittenWithoutPalette()
    {
        foreach (var alpha in new[] { false, true })
        {
            var channels = alpha ? 4 : 3;
            var samples = A3ManyColours(20 * 15, alpha);
            using var output = new MemoryStream();
            Assert.False(PngEncoder.EncodeColour(20, 15, alpha, () => (y, row) => samples.AsSpan(y * 20 * channels, 20 * channels).CopyTo(row), output));
            var file = output.ToArray();
            var chunks = A3Chunks(file);
            Assert.Equal(alpha ? 6 : 2, chunks[0].Body[9]);
            Assert.DoesNotContain(chunks, c => c.Type is "PLTE" or "sPLT");
            Assert.Equal(samples, A3Samples(PngDecoder.Decode(file), alpha));
        }
    }

    /// <summary>
    /// ISO/IEC 15948, 3.1, sentence 96 (reader): a palette beside true colour is a suggestion only — RGB and RGBA of 8 bits and RGB of 16
    /// bits with a PLTE of three unrelated colours before the image data give the same pixels as the same files without it.
    /// </summary>
    [Fact]
    public void A3_TrueColourWithSuggestedPalette_SamePixelsAsWithout()
    {
        var plte = A3Chunk("PLTE", [1, 2, 3, 250, 251, 252, 9, 99, 199]);
        byte[] rgb = [10, 20, 30, 40, 50, 60, 70, 80, 90, 200, 150, 100];
        Assert.Equal(PngDecoder.Decode(A3Rgb(2, 2, rgb, false)).Pixels, PngDecoder.Decode(A3Rgb(2, 2, rgb, false, plte)).Pixels);
        byte[] rgba = [10, 20, 30, 0, 40, 50, 60, 128, 70, 80, 90, 255, 200, 150, 100, 7];
        Assert.Equal(PngDecoder.Decode(A3Rgb(2, 2, rgba, true)).Pixels, PngDecoder.Decode(A3Rgb(2, 2, rgba, true, plte)).Pixels);
        byte[] deep = [0, 0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC, 0xDE, 0xF0, 0x01, 0x23, 0x45, 0x67];
        byte[] Deep(params byte[][] middle) =>
            A3Png([A3Chunk("IHDR", A3Header(2, 1, 16, 2)), .. middle, A3Chunk("IDAT", A3Zlib(deep)), A3Chunk("IEND", [])]);
        Assert.Equal(PngDecoder.Decode(Deep()).Pixels, PngDecoder.Decode(Deep(plte)).Pixels);
    }

    /// <summary>
    /// ISO/IEC 15948, 3.1, sentence 96 on the way „Export als Bild“: an image of a PDF with more than 256 colours saved from the image info
    /// (DeviceRGB, 8 bits) and a colour page saved as PNG („Als Bild speichern“) are true colour files without PLTE; the saved image reads
    /// back with the samples of the PDF.
    /// </summary>
    [Fact]
    public void A3_SavedImagesOfMoreThan256Colours_WithoutPalette()
    {
        var samples = A3ManyColours(20 * 15, alpha: false);
        var image = TestPdf.FlateStream(samples, TestPdf.Dict(("Type", TestPdf.N("XObject")), ("Subtype", TestPdf.N("Image")),
            ("Width", PdfInteger.Of(20)), ("Height", PdfInteger.Of(15)), ("BitsPerComponent", PdfInteger.Of(8)), ("ColorSpace", TestPdf.N("DeviceRGB"))));
        using (var doc = PdfDocument.Open(ImageInfoTests.OnePage("q 20 0 0 15 100 100 cm /Im Do Q", ("Im", image))))
        {
            var list = PageInterpreter.Build(doc, doc.Pages[0]);
            var item = list.Items.Span.ToArray().First(i => i.Kind == DisplayItemKind.Image);
            var exported = ImageExport.Export(doc, list.Images[item.Image]);
            Assert.Equal(ImageExportFormat.Png, exported.Format);
            var chunks = A3Chunks(exported.Data);
            Assert.Equal(2, chunks[0].Body[9]);
            Assert.DoesNotContain(chunks, c => c.Type == "PLTE");
            Assert.Equal(samples, A3Samples(PngDecoder.Decode(exported.Data), alpha: false));
        }

        var folder = Directory.CreateTempSubdirectory("pdfk-m2-a3-").FullName;
        try
        {
            var pixels = new byte[120 * 80 * 3];
            for (var i = 0; i < 120 * 80; i++) (pixels[i * 3], pixels[i * 3 + 1], pixels[i * 3 + 2]) = ((byte)(i % 120 * 2), (byte)(i / 120 * 3), (byte)(i % 251));
            var page = new ScannedImage(120, 80, 3, 150, pixels);
            var file = Assert.Single(PageImageWriter.Write(1, _ => page, folder, "Seite", new PageImageSettings(PageImageFormat.Png)));
            var data = File.ReadAllBytes(file);
            var chunks = A3Chunks(data);
            Assert.Equal(2, chunks[0].Body[9]);
            Assert.DoesNotContain(chunks, c => c.Type == "PLTE");
            Assert.Equal(pixels, A3Samples(PngDecoder.Decode(data), alpha: false));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// ISO/IEC 15948, 3.1, sentence 96 on the ways „Scannen“ and „Anmerkungen und Formulare bearbeiten“: a true colour PNG with a suggested
    /// palette gives the same page when a scanner delivers it (over eSCL and over WIA) and the same colour glyph image when a signature font
    /// carries it (sbix, CBDT, SVG) as the same PNG without the palette.
    /// </summary>
    [Fact]
    public void A3_TrueColourWithSuggestedPalette_ScannedPageAndColourGlyph_SamePixels()
    {
        var samples = new byte[8 * 8 * 3];
        for (var i = 0; i < 64; i++) (samples[i * 3], samples[i * 3 + 1], samples[i * 3 + 2]) = ((byte)(i * 4), (byte)(255 - i * 3), (byte)(i * 7 % 256));
        var plain = A3Rgb(8, 8, samples, false);
        var suggested = A3Rgb(8, 8, samples, false, A3Chunk("PLTE", [1, 2, 3, 250, 251, 252]));

        foreach (var (plainPage, suggestedPage) in new[]
        {
            (EsclImage.Decode(plain, "image/png", 300), EsclImage.Decode(suggested, "image/png", 300)),
            (WiaImage.Decode(new ArrayPageData(plain), 300, false), WiaImage.Decode(new ArrayPageData(suggested), 300, false)),
        })
        {
            Assert.Equal(3, plainPage.Channels);
            Assert.Equal(samples, plainPage.Pixels);
            Assert.Equal(3, suggestedPage.Channels);
            Assert.Equal(plainPage.Pixels, suggestedPage.Pixels);
        }

        foreach (var table in Enum.GetValues<A3GlyphTable>())
        {
            var withoutFont = OpenTypeFont.Parse(A3ColourFont(table, plain, 8, 8));
            var withFont = OpenTypeFont.Parse(A3ColourFont(table, suggested, 8, 8));
            var plainGlyph = ColorGlyphs.For(withoutFont)?.Glyph(A3GlyphA(withoutFont));
            var suggestedGlyph = ColorGlyphs.For(withFont)?.Glyph(A3GlyphA(withFont));
            Assert.True(plainGlyph is not null, $"{table}: das Bild ohne Palette fehlt");
            Assert.True(suggestedGlyph is not null, $"{table}: das Bild mit Palette fehlt");
            Assert.Equal(plainGlyph.Value.Image.Pixels, suggestedGlyph.Value.Image.Pixels);
        }
    }
}
