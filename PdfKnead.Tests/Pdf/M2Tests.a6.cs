using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Graphics.Icc;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Scanning;
using PdfKnead.Core.Scanning.Escl;
using PdfKnead.Core.Scanning.Wia;
using PdfKnead.Rendering;
using SkiaSharp;
using static PdfKnead.Tests.Pdf.TestPdf;

namespace PdfKnead.Tests.Pdf;

// New check of module M2, package a6: ISO/IEC 15948, 11.2.1 (critical chunks: IHDR first, IEND last, one of each), 11.2.3 (PLTE), 11.3.2.1
// (tRNS), 11.3.3.3 (iCCP) and 11.3.3.5 (sRGB) — the PNG reader of colour glyphs, signatures and scanned pages, and the PNG writers of the
// image export and of page images. The files are built here chunk by chunk; the helpers carry the prefix A6.
public sealed partial class M2NormTests
{
    private static readonly byte[] A6Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    /// <summary>A chunk: length, type, data and the CRC over type and data (ISO/IEC 15948, 5.3).</summary>
    private static byte[] A6Chunk(string type, byte[] body)
    {
        var bytes = new byte[12 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)body.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(bytes, 4);
        body.CopyTo(bytes, 8);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8 + body.Length), Crc32.Update(Crc32.Update(0xFFFFFFFF, bytes.AsSpan(4, 4)), body) ^ 0xFFFFFFFF);
        return bytes;
    }

    /// <summary>The signature followed by <paramref name="chunks"/>.</summary>
    private static byte[] A6Png(params byte[][] chunks) => [.. A6Signature, .. chunks.SelectMany(c => c)];

    /// <summary>IHDR of a <paramref name="width"/> × <paramref name="height"/> image, compression, filter and interlace method 0.</summary>
    private static byte[] A6Header(int width, int height, byte depth, byte colourType)
    {
        var b = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(b, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(4), (uint)height);
        (b[8], b[9]) = (depth, colourType);
        return b;
    }

    private static byte[] A6Zlib(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.SmallestSize)) z.Write(data);
        return output.ToArray();
    }

    private static byte[] A6Inflate(ReadOnlySpan<byte> data)
    {
        using var z = new ZLibStream(new MemoryStream(data.ToArray()), CompressionMode.Decompress);
        using var result = new MemoryStream();
        z.CopyTo(result);
        return result.ToArray();
    }

    /// <summary>The chunks of a PNG file in their order: type and data.</summary>
    private static List<(string Type, byte[] Body)> A6Chunks(byte[] file)
    {
        Assert.Equal(A6Signature, file[..8]);
        var list = new List<(string, byte[])>();
        for (var at = 8; at + 12 <= file.Length;)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            list.Add((Encoding.ASCII.GetString(file, at + 4, 4), file[(at + 8)..(at + 8 + length)]));
            at += 12 + length;
        }
        return list;
    }

    /// <summary>The colour space signature in the header of the profile an iCCP chunk holds (bytes 16–19 of ICC.1, 7.2.6: „RGB “, „GRAY“ …).</summary>
    private static string A6ProfileSpace(byte[] iccp)
    {
        var name = Array.IndexOf(iccp, (byte)0);
        Assert.InRange(name, 1, 79);   // profile name of 1 to 79 bytes, then the null separator (ISO/IEC 15948, 11.3.3.3)
        Assert.Equal(0, iccp[name + 1]);   // compression method 0
        var profile = A6Inflate(iccp.AsSpan(name + 2));
        return Encoding.ASCII.GetString(profile, 16, 4);
    }

    /// <summary>„Bild speichern“ of the first image of page 1, as the image info calls it.</summary>
    private static ExportedImage A6Export(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        var list = PageInterpreter.Build(doc, doc.Pages[0]);
        var item = list.Items.Span.ToArray().First(i => i.Kind == DisplayItemKind.Image);
        return ImageExport.Export(doc, list.Images[item.Image], ImageExport.DrawnSize(list.Matrices[item.Matrix]));
    }

    private static PdfDictionary A6Image(int width, int height, int bpc, PdfObject space) =>
        Dict(("Type", N("XObject")), ("Subtype", N("Image")), ("Width", PdfInteger.Of(width)), ("Height", PdfInteger.Of(height)),
            ("BitsPerComponent", PdfInteger.Of(bpc)), ("ColorSpace", space));

    // ------------------------------------------------------------ 11.2.1: IHDR first, IEND last, one of each

    /// <summary>
    /// ISO/IEC 15948, 11.2.1, sentences 4–5: a datastream begins with the signature and IHDR, ends with IEND, and has one IHDR and one IEND.
    /// A second IHDR — right behind the first or behind the image data — is refused as no valid PNG; a datastream whose image data are
    /// complete but whose IEND is missing reads with the same pixels as the whole one (the tolerance S-A A315).
    /// </summary>
    [Fact]
    public void A6SecondHeader_Refused_MissingEndBehindCompleteData_Read()
    {
        var header = A6Chunk("IHDR", A6Header(2, 1, 8, 0));
        var data = A6Chunk("IDAT", A6Zlib([0, 10, 200]));
        var end = A6Chunk("IEND", []);
        byte[] pixels = [10, 10, 10, 255, 200, 200, 200, 255];
        Assert.Equal(pixels, PngDecoder.Decode(A6Png(header, data, end)).Pixels);
        Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(A6Png(header, header, data, end)));
        Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(A6Png(header, data, A6Chunk("IHDR", A6Header(1, 1, 8, 0)), end)));
        var withoutEnd = PngDecoder.Decode(A6Png(header, data));
        Assert.Equal(pixels, withoutEnd.Pixels);
        Assert.False(withoutEnd.Damaged);
    }

    // ------------------------------------------------------------ 11.2.3: PLTE

    /// <summary>
    /// ISO/IEC 15948, 11.2.3, sentences 14–22 (with sentence 7: PLTE may appear for colour types 2 and 6): beside truecolour the palette is
    /// only a suggestion for quantizing — it need not be used, its entries need not differ. An RGB and an RGBA image of 8 bits with a PLTE
    /// before the image data (three entries, two of them alike, none a colour of the image) read with exactly the pixels they have without
    /// it.
    /// </summary>
    [Fact]
    public void A6TruecolourWithSuggestedPalette_ReadsThePixelsOfTheImage()
    {
        var suggested = A6Chunk("PLTE", [1, 2, 3, 1, 2, 3, 250, 251, 252]);
        foreach (var (type, row, expected) in new (byte, byte[], byte[])[]
                 {
                     (2, [0, 10, 20, 30, 200, 100, 0], [10, 20, 30, 255, 200, 100, 0, 255]),
                     (6, [0, 10, 20, 30, 0, 200, 100, 0, 128], [10, 20, 30, 0, 200, 100, 0, 128]),
                 })
        {
            var header = A6Chunk("IHDR", A6Header(2, 1, 8, type));
            var data = A6Chunk("IDAT", A6Zlib(row));
            var end = A6Chunk("IEND", []);
            var without = PngDecoder.Decode(A6Png(header, data, end));
            var with = PngDecoder.Decode(A6Png(header, suggested, data, end));
            Assert.Equal(expected, without.Pixels);
            Assert.Equal(without.Pixels, with.Pixels);
            Assert.False(with.Damaged);
        }
    }

    /// <summary>
    /// ISO/IEC 15948, 11.2.3, sentence 11: a palette with more entries than the bit depth can index breaks the rule, and is read (the
    /// tolerance S-A A316) — the entries beyond are never indexed. A palette image of 1 bit with three entries, its pixels 0 and 1: the PNG
    /// reader and both scanner paths that read PNG pages (eSCL and WIA) give the colours of entries 0 and 1, and none calls the page damaged.
    /// Sentence 13 on the WIA path: an index beyond a short palette is an error, and the page is refused as on the eSCL path.
    /// </summary>
    [Fact]
    public void A6PaletteLongerThanTheBitDepthIndexes_ReadWithTheColoursOfItsIndices_OnScannerPagesToo()
    {
        var file = A6Png(A6Chunk("IHDR", A6Header(2, 1, 1, 3)), A6Chunk("PLTE", [255, 0, 0, 0, 255, 0, 0, 0, 255]),
            A6Chunk("IDAT", A6Zlib([0, 0b0100_0000])), A6Chunk("IEND", []));
        var image = PngDecoder.Decode(file);
        Assert.Equal(new byte[] { 255, 0, 0, 255, 0, 255, 0, 255 }, image.Pixels);
        Assert.False(image.Damaged);
        var escl = EsclImage.Decode(file, "image/png", 300);
        Assert.Equal((2, 1, 3), (escl.Width, escl.Height, escl.Channels));
        Assert.Equal(new byte[] { 255, 0, 0, 0, 255, 0 }, escl.Pixels);
        var wia = WiaImage.Decode(new ArrayPageData(file), 300, gray: false);
        Assert.Equal((2, 1, 3), (wia.Width, wia.Height, wia.Channels));
        Assert.Equal(new byte[] { 255, 0, 0, 0, 255, 0 }, wia.Pixels);

        var beyond = A6Png(A6Chunk("IHDR", A6Header(2, 1, 2, 3)), A6Chunk("PLTE", [10, 20, 30, 40, 50, 60]),
            A6Chunk("IDAT", A6Zlib([0, 0b0111_0000])), A6Chunk("IEND", []));
        Assert.ThrowsAny<ScanException>(() => WiaImage.Decode(new ArrayPageData(beyond), 300, gray: false));
    }

    // ------------------------------------------------------------ 11.3.2.1: tRNS

    /// <summary>
    /// ISO/IEC 15948, 11.3.2.1, sentences 9, 11 and 15, the case where no tRNS belongs: when every palette entry is opaque the chunk may be
    /// left out, and with a full alpha channel (colour types 4 and 6) it shall not appear. The writer leaves it out for a palette given with
    /// all opacities 255 or with none, for a colour image of few opaque colours written as a palette image, for grey with alpha and RGBA
    /// written directly and through the colour encoder above 256 colours; the image export likewise for an indexed image without a colour
    /// key and for grey and RGB images with a soft mask.
    /// </summary>
    [Fact]
    public void A6OpaquePaletteAndAlphaChannel_WrittenWithoutTransparencyChunk()
    {
        static List<string> Types(Action<Stream> write)
        {
            using var output = new MemoryStream();
            write(output);
            return [.. A6Chunks(output.ToArray()).Select(c => c.Type)];
        }
        byte[] palette = [255, 0, 0, 0, 255, 0, 0, 0, 255];
        Assert.DoesNotContain("tRNS", Types(o => PngEncoder.Encode(3, 1, 2, PngColorType.Palette, (_, row) => row[0] = 0b00_01_10_00, o, palette, [255, 255, 255])));
        Assert.DoesNotContain("tRNS", Types(o => PngEncoder.Encode(3, 1, 2, PngColorType.Palette, (_, row) => row[0] = 0b00_01_10_00, o, palette)));
        Assert.DoesNotContain("tRNS", Types(o => PngEncoder.Encode(2, 1, 8, PngColorType.GrayAlpha, (_, row) => row.Fill(0x40), o)));
        Assert.DoesNotContain("tRNS", Types(o => PngEncoder.Encode(2, 1, 16, PngColorType.Rgba, (_, row) => row.Fill(0x40), o)));
        var few = Types(o => Assert.True(PngEncoder.EncodeColour(4, 1, true, () => (_, row) =>
        {
            for (var x = 0; x < 4; x++) (row[x * 4], row[x * 4 + 1], row[x * 4 + 2], row[x * 4 + 3]) = ((byte)(x * 60), 7, 9, 255);
        }, o)));
        Assert.Contains("PLTE", few);
        Assert.DoesNotContain("tRNS", few);
        using var many = new MemoryStream();
        Assert.False(PngEncoder.EncodeColour(300, 1, true, () => (_, row) =>
        {
            for (var x = 0; x < 300; x++) (row[x * 4], row[x * 4 + 1], row[x * 4 + 2], row[x * 4 + 3]) = ((byte)x, (byte)(x >> 8), 5, (byte)(x % 3 * 100));
        }, many));
        var manyChunks = A6Chunks(many.ToArray());
        Assert.Equal(6, manyChunks[0].Body[9]);
        Assert.DoesNotContain(manyChunks, c => c.Type == "tRNS");

        // the image export: an indexed image without a colour key, grey and RGB with a soft mask of the same size
        var indexed = A6Export(ImageInfoTests.OnePage("q 4 0 0 1 100 100 cm /Im Do Q", ("Im", new PdfStream(
            A6Image(4, 1, 8, new PdfArray([N("Indexed"), N("DeviceRGB"), PdfInteger.Of(2), new PdfString(palette)])), [0, 1, 2, 1]))));
        Assert.Equal(3, A6Chunks(indexed.Data)[0].Body[9]);
        Assert.DoesNotContain(A6Chunks(indexed.Data), c => c.Type == "tRNS");
        foreach (var (space, colours) in new[] { ("DeviceGray", 1), ("DeviceRGB", 3) })
        {
            var pdf = new TestPdf();
            var mask = pdf.Add(FlateStream(Enumerable.Range(0, 300).Select(i => (byte)(i * 7)).ToArray(), A6Image(300, 1, 8, N("DeviceGray"))));
            // 300 different colours: RGB (p mod 256, p / 256, 77) for pixel p, so that the colour encoder writes RGBA, not a palette
            var samples = colours == 1 ? Enumerable.Range(0, 300).Select(i => (byte)(i * 13)).ToArray()
                : Enumerable.Range(0, 300).SelectMany(p => new[] { (byte)p, (byte)(p >> 8), (byte)77 }).ToArray();
            var image = FlateStream(samples, A6Image(300, 1, 8, N(space)));
            image.Dictionary.Set(N("SMask"), Ref(mask));
            var chunks = A6Chunks(A6Export(ImageInfoTests.OnePage("q 300 0 0 1 100 100 cm /Im Do Q", [("Im", image)], pdf)).Data);
            Assert.Equal(colours == 1 ? 4 : 6, chunks[0].Body[9]);
            Assert.DoesNotContain(chunks, c => c.Type == "tRNS");
        }
    }

    // ------------------------------------------------------------ 11.3.3.3: iCCP

    /// <summary>
    /// ISO/IEC 15948, 11.3.3.3, sentences 12–17: an embedded profile describes the samples, so its colour space is RGB for colour types 2, 3
    /// and 6 and grey for 0 and 4, and a datastream holds at most one profile (iCCP or sRGB). The image export: an ICC image with a grey
    /// profile and an unusual /Decode is converted to RGB and an indexed image over an ICC grey base becomes a palette of RGB colours — both
    /// colour images carry no iCCP; the same grey image with the default /Decode, alone and with a soft mask, carries its grey profile as
    /// greyscale; an ICC RGB image its RGB profile as a palette and as RGBA. Page images: a rendered colour page and a colour scan carry a
    /// profile with RGB in its header, a grey scan one with GRAY. No file has sRGB beside iCCP.
    /// </summary>
    [Fact]
    public void A6EmbeddedProfile_DescribesTheColourTypeWritten_ImageExportAndPageImages()
    {
        static void Check(byte[] file, int[] types, string? space)
        {
            var chunks = A6Chunks(file);
            Assert.Contains((int)chunks[0].Body[9], types);
            var iccp = chunks.Where(c => c.Type == "iCCP").ToList();
            if (space is null) Assert.Empty(iccp);
            else Assert.Equal(space, A6ProfileSpace(Assert.Single(iccp).Body));
            if (iccp.Count > 0) Assert.DoesNotContain(chunks, c => c.Type == "sRGB");
        }

        byte[] Exported(Func<TestPdf, PdfObject> space, int bpc, byte[] samples, int width, double[]? decode = null, byte[]? mask = null)
        {
            var pdf = new TestPdf();
            var dict = A6Image(width, 1, bpc, space(pdf));
            if (decode is not null) dict.Set(N("Decode"), Box(decode));
            var image = FlateStream(samples, dict);
            if (mask is not null) image.Dictionary.Set(N("SMask"), Ref(pdf.Add(FlateStream(mask, A6Image(width, 1, 8, N("DeviceGray"))))));
            return A6Export(ImageInfoTests.OnePage($"q {width} 0 0 1 100 100 cm /Im Do Q", [("Im", image)], pdf)).Data;
        }
        PdfObject GreyIcc(TestPdf pdf) => new PdfArray([N("ICCBased"), Ref(pdf.Add(new PdfStream(Dict(("N", PdfInteger.Of(1))), CalibratedProfile.SrgbGray())))]);
        PdfObject RgbIcc(TestPdf pdf) => new PdfArray([N("ICCBased"), Ref(pdf.Add(new PdfStream(Dict(("N", PdfInteger.Of(3))), CalibratedProfile.Srgb())))]);
        // 300 different colours (pixel p: p mod 256, p / 7, 5) with a ramp of opacity: RGBA, not a palette
        var many = Enumerable.Range(0, 300).SelectMany(p => new[] { (byte)p, (byte)(p / 7), (byte)5 }).ToArray();
        var ramp = Enumerable.Range(0, 300).Select(i => (byte)(i * 3)).ToArray();

        Check(Exported(GreyIcc, 8, [0, 60, 120, 255], 4, decode: [0, 0.5]), [2, 3], null);
        Check(Exported(pdf => new PdfArray([N("Indexed"), GreyIcc(pdf), PdfInteger.Of(1), new PdfString([40, 200])]), 8, [0, 1, 1, 0], 4), [3], null);
        Check(Exported(GreyIcc, 8, [0, 60, 120, 255], 4), [0], "GRAY");
        Check(Exported(GreyIcc, 8, [0, 60, 120, 255], 4, mask: [255, 0, 128, 255]), [4], "GRAY");
        Check(Exported(RgbIcc, 8, [10, 20, 30, 40, 50, 60, 10, 20, 30, 70, 80, 90], 4), [3], "RGB ");
        Check(Exported(RgbIcc, 8, many, 300, mask: ramp), [6], "RGB ");

        // a rendered page of a document (colour) at two sets of colours: palette and truecolour
        foreach (var colours in new[] { 2, 4096 })
        {
            var bitmap = new SKBitmap(new SKImageInfo(64, 64, SKColorType.Rgba8888, SKAlphaType.Opaque));
            for (var y = 0; y < 64; y++)
                for (var x = 0; x < 64; x++)
                    bitmap.SetPixel(x, y, colours == 2 ? (x < 32 ? SKColors.White : SKColors.Navy) : new SKColor((byte)(x * 4), (byte)(y * 4), 90));
            using var raster = new PageImageWriter.BitmapRaster(bitmap, 96);
            using var page = new MemoryStream();
            PageImageWriter.Encode(raster, new PageImageSettings(PageImageFormat.Png), page);
            Check(page.ToArray(), colours == 2 ? new[] { 3 } : new[] { 2 }, "RGB ");
        }
        // scanned pages, grey and colour
        var folder = Directory.CreateTempSubdirectory("pdf-knead-m2-a6-").FullName;
        try
        {
            ScannedImage[] scans =
            [
                new(8, 4, 1, 300, Enumerable.Range(0, 32).Select(i => (byte)(i * 8)).ToArray()),
                new(8, 4, 3, 300, Enumerable.Range(0, 96).Select(i => (byte)(i * 5)).ToArray()),
            ];
            var files = PageImageWriter.Write(scans.Length, i => scans[i], folder, "Seite", new PageImageSettings(PageImageFormat.Png));
            Check(File.ReadAllBytes(files[0]), [0], "GRAY");
            Check(File.ReadAllBytes(files[1]), [2, 3], "RGB ");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // ------------------------------------------------------------ 11.3.3.5: sRGB

    /// <summary>
    /// ISO/IEC 15948, 11.3.3.5, sentences 1–12: sRGB says the samples are in the sRGB colour space; a writer adds gAMA and cHRM with the fixed
    /// values of the table, and a reader that knows sRGB ignores gAMA and cHRM. PNG images with sRGB (each of the four rendering intents) and
    /// the fixed gAMA and cHRM, with sRGB beside other values of gAMA and cHRM, and with sRGB beside an iCCP chunk, read with exactly the
    /// pixels of the same image without these chunks — RGB and grey.
    /// </summary>
    [Fact]
    public void A6StandardRgbChunk_WithItsFixedGammaAndChromaticities_ReadAsTheSamples()
    {
        static byte[] Values(params uint[] values)
        {
            var b = new byte[values.Length * 4];
            for (var i = 0; i < values.Length; i++) BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(i * 4), values[i]);
            return b;
        }
        var gamma = A6Chunk("gAMA", Values(45455));
        var chromaticities = A6Chunk("cHRM", Values(31270, 32900, 64000, 33000, 30000, 60000, 15000, 6000));
        var otherGamma = A6Chunk("gAMA", Values(100000));
        var otherChromaticities = A6Chunk("cHRM", Values(34567, 35850, 70800, 29200, 17000, 79700, 13100, 4600));
        foreach (var (type, row) in new (byte, byte[])[] { (2, [0, 10, 128, 250, 33, 66, 99, 255, 0, 1]), (0, [0, 10, 128, 250]) })
        {
            // the profile of the colour type (11.3.3.3, sentence 13): RGB beside RGB, grey beside grey
            var profile = A6Chunk("iCCP", [.. "Probe"u8, 0, 0, .. A6Zlib(type == 2 ? CalibratedProfile.Srgb() : CalibratedProfile.SrgbGray())]);
            var header = A6Chunk("IHDR", A6Header(3, 1, 8, type));
            var data = A6Chunk("IDAT", A6Zlib(row));
            var end = A6Chunk("IEND", []);
            var plain = PngDecoder.Decode(A6Png(header, data, end)).Pixels;
            for (byte intent = 0; intent < 4; intent++)
            {
                var standard = A6Chunk("sRGB", [intent]);
                Assert.Equal(plain, PngDecoder.Decode(A6Png(header, standard, gamma, chromaticities, data, end)).Pixels);
                Assert.Equal(plain, PngDecoder.Decode(A6Png(header, standard, otherGamma, otherChromaticities, data, end)).Pixels);
                Assert.Equal(plain, PngDecoder.Decode(A6Png(header, profile, standard, gamma, data, end)).Pixels);
            }
        }
    }
}
