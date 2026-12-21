using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Graphics.Icc;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Rendering;
using static PdfKnead.Tests.Pdf.TestPdf;

namespace PdfKnead.Tests.Pdf;

// New check of module M2, package a7: ISO/IEC 15948, clause 12 (encoder behaviour) — 12.1 (the datastream conforms to the format), 12.2 and
// 12.3 (gamma and colour), 12.5 (sample depth scaling) — on the PNG encoder, the image export and the images the code commands write. The
// clipboard image of a copied selection is checked in M2A7UiTests (it needs the main window). The helpers carry the prefix A7.
public sealed partial class M2NormTests
{
    private static readonly byte[] A7Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    /// <summary>A PNG datastream after <see cref="A7Conforming"/>: the header fields, the chunks in order and the unfiltered rows.</summary>
    private sealed record A7Datastream(int Width, int Height, int Depth, int ColourType, List<(string Type, byte[] Body)> Chunks, byte[] Raw)
    {
        public int Channels => ColourType switch { 0 or 3 => 1, 4 => 2, 2 => 3, _ => 4 };

        public int RowBytes => (Width * Channels * Depth + 7) / 8;

        public byte[]? Body(string type) => Chunks.FirstOrDefault(c => c.Type == type).Body;

        /// <summary>Sample <paramref name="index"/> of row <paramref name="y"/> as stored (a palette index for colour type 3).</summary>
        public int Sample(int y, int index)
        {
            var row = Raw.AsSpan(y * RowBytes, RowBytes);
            if (Depth == 16) return row[index * 2] << 8 | row[index * 2 + 1];
            if (Depth == 8) return row[index];
            var bit = index * Depth;
            return row[bit >> 3] >> (8 - Depth - (bit & 7)) & ((1 << Depth) - 1);
        }

        /// <summary>The colour of pixel <paramref name="x"/> of row <paramref name="y"/> for colour types 0, 2 and 3: R, G, B as stored, the palette looked up.</summary>
        public (int R, int G, int B) Colour(int y, int x) => ColourType switch
        {
            3 => (Body("PLTE")![Sample(y, x) * 3], Body("PLTE")![Sample(y, x) * 3 + 1], Body("PLTE")![Sample(y, x) * 3 + 2]),
            0 or 4 => (Sample(y, x * Channels), Sample(y, x * Channels), Sample(y, x * Channels)),
            _ => (Sample(y, x * Channels), Sample(y, x * Channels + 1), Sample(y, x * Channels + 2)),
        };
    }

    /// <summary>
    /// Checks a PNG datastream against the format of ISO/IEC 15948 and fails the test at the first deviation: the signature (clause 5.2),
    /// the chunk layout, letters and CRC (clause 5.3, 5.4), IHDR first and IEND last, one of each, no unknown critical chunk (clause
    /// 11.2.1), the header values and the pairs of bit depth and colour type (clause 11.2.2), the order of the chunks and those that occur
    /// once (clause 5.6), PLTE (clause 11.2.3), tRNS (clause 11.3.2.1), the name and colour space of an embedded profile (clause 11.3.3.3),
    /// sRGB (clause 11.3.3.5) beside no profile, gAMA (clause 11.3.3.2), cHRM (clause 11.3.3.1), sBIT (clause 11.3.3.4) and pHYs (clause
    /// 11.3.5.3) by their lengths and values, and the image data: one zlib datastream (clause 10) of exactly the rows the header names,
    /// each with a filter type 0 to 4 of filter method 0 (clause 9), unfiltered into the rows returned.
    /// </summary>
    private static A7Datastream A7Conforming(byte[] file)
    {
        Assert.True(file.Length > 8 && file.AsSpan(0, 8).SequenceEqual(A7Signature), "keine PNG-Signatur");
        var chunks = new List<(string Type, byte[] Body)>();
        for (var at = 8; at < file.Length;)
        {
            Assert.True(at + 12 <= file.Length, "Block abgeschnitten");
            var length = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            Assert.True(length <= int.MaxValue && at + 12L + length <= file.Length, "Blocklänge");
            var type = file.AsSpan(at + 4, 4);
            foreach (var b in type) Assert.True(b is >= 65 and <= 90 or >= 97 and <= 122, "Blocktyp nicht aus Buchstaben");
            Assert.True((type[2] & 0x20) == 0, "reserviertes Bit des Blocktyps gesetzt");
            var body = file.AsSpan(at + 8, (int)length);
            Assert.Equal(Crc32.Update(Crc32.Update(0xFFFFFFFF, type), body) ^ 0xFFFFFFFF, BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 8 + (int)length)));
            chunks.Add((Encoding.ASCII.GetString(type), body.ToArray()));
            at += 12 + (int)length;
        }
        var types = chunks.Select(c => c.Type).ToList();
        Assert.Equal("IHDR", types[0]);
        Assert.Equal("IEND", types[^1]);
        Assert.Empty(chunks[^1].Body);
        Assert.Equal(1, types.Count(t => t == "IHDR"));
        Assert.Equal(1, types.Count(t => t == "IEND"));
        Assert.All(types, t => Assert.True((t[0] & 0x20) != 0 || t is "IHDR" or "PLTE" or "IDAT" or "IEND", $"unbekannter kritischer Block {t}"));

        var ihdr = chunks[0].Body;
        Assert.Equal(13, ihdr.Length);
        var (width, height) = (BinaryPrimitives.ReadUInt32BigEndian(ihdr), BinaryPrimitives.ReadUInt32BigEndian(ihdr.AsSpan(4)));
        Assert.InRange(width, 1u, (uint)int.MaxValue);
        Assert.InRange(height, 1u, (uint)int.MaxValue);
        int depth = ihdr[8], colourType = ihdr[9];
        Assert.True(colourType switch
        {
            0 => depth is 1 or 2 or 4 or 8 or 16,
            3 => depth is 1 or 2 or 4 or 8,
            2 or 4 or 6 => depth is 8 or 16,
            _ => false,
        }, $"Farbtyp {colourType} mit {depth} Bit");
        Assert.Equal(0, ihdr[10]);
        Assert.Equal(0, ihdr[11]);
        Assert.InRange(ihdr[12], (byte)0, (byte)1);

        // ISO/IEC 15948, 5.6: the image data in one run; these chunks at most once, before PLTE and IDAT or before IDAT
        var firstData = types.IndexOf("IDAT");
        var lastData = types.LastIndexOf("IDAT");
        Assert.True(firstData > 0, "keine Bilddaten");
        for (var i = firstData; i <= lastData; i++) Assert.Equal("IDAT", types[i]);
        foreach (var t in new[] { "PLTE", "tRNS", "iCCP", "sRGB", "gAMA", "cHRM", "sBIT", "pHYs", "bKGD" })
            Assert.True(types.Count(x => x == t) <= 1, $"{t} mehrfach");
        var palettePlace = types.IndexOf("PLTE");
        foreach (var t in new[] { "iCCP", "sRGB", "gAMA", "cHRM", "sBIT" })
            if (types.IndexOf(t) is var i and >= 0) Assert.True(i < firstData && (palettePlace < 0 || i < palettePlace), $"{t} nicht vor PLTE und IDAT");
        foreach (var t in new[] { "PLTE", "tRNS", "bKGD", "pHYs" })
            if (types.IndexOf(t) is var i and >= 0) Assert.True(i < firstData, $"{t} nicht vor IDAT");
        foreach (var t in new[] { "tRNS", "bKGD" })
            if (types.IndexOf(t) is var i and >= 0 && palettePlace >= 0) Assert.True(i > palettePlace, $"{t} vor PLTE");

        byte[]? Body(string type) => chunks.FirstOrDefault(c => c.Type == type).Body;
        // ISO/IEC 15948, 11.2.3: PLTE for colour type 3, none for 0 and 4; 1 to 256 entries, at most as many as the bit depth indexes
        var palette = Body("PLTE");
        if (colourType == 3) Assert.NotNull(palette);
        if (colourType is 0 or 4) Assert.Null(palette);
        if (palette is not null)
        {
            Assert.True(palette.Length is >= 3 and <= 768 && palette.Length % 3 == 0, "Palettenlänge");
            if (colourType == 3) Assert.True(palette.Length / 3 <= 1 << depth, "mehr Paletteneinträge, als die Bittiefe nennt");
        }
        // ISO/IEC 15948, 11.3.2.1: tRNS not beside an alpha channel; two bytes for grey, six for RGB, no more than the palette entries
        if (Body("tRNS") is { } transparency)
        {
            Assert.True(colourType is 0 or 2 or 3, "tRNS neben einem Alphakanal");
            if (colourType == 0) Assert.Equal(2, transparency.Length);
            if (colourType == 2) Assert.Equal(6, transparency.Length);
            if (colourType == 3) Assert.True(transparency.Length >= 1 && transparency.Length <= palette!.Length / 3, "tRNS länger als die Palette");
        }
        // ISO/IEC 15948, 11.3.3.3: a name of 1 to 79 printable Latin-1 characters without leading, trailing or double spaces, method 0, and a
        // profile of the colour space of the colour type
        if (Body("iCCP") is { } iccp)
        {
            var name = Array.IndexOf(iccp, (byte)0);
            Assert.InRange(name, 1, 79);
            Assert.All(iccp[..name], c => Assert.True(c is >= 32 and <= 126 or >= 161, "Zeichen des Profilnamens"));
            var text = Encoding.Latin1.GetString(iccp, 0, name);
            Assert.False(text.StartsWith(' ') || text.EndsWith(' ') || text.Contains("  "), "Leerzeichen im Profilnamen");
            Assert.Equal(0, iccp[name + 1]);
            using var z = new ZLibStream(new MemoryStream(iccp[(name + 2)..]), CompressionMode.Decompress);
            using var profile = new MemoryStream();
            z.CopyTo(profile);
            Assert.Equal(colourType is 0 or 4 ? "GRAY" : "RGB ", Encoding.ASCII.GetString(profile.ToArray(), 16, 4));
        }
        // ISO/IEC 15948, 11.3.3.5: one byte, a rendering intent 0 to 3; sentence 12: not together with iCCP
        if (Body("sRGB") is { } standard)
        {
            Assert.Single(standard);
            Assert.InRange(standard[0], (byte)0, (byte)3);
            Assert.Null(Body("iCCP"));
        }
        // ISO/IEC 15948, 11.3.3.2, 11.3.3.1, 11.3.5.3: gAMA four bytes not 0, cHRM 32 bytes, pHYs nine bytes with the unit 0 or 1
        if (Body("gAMA") is { } gamma) Assert.True(gamma.Length == 4 && BinaryPrimitives.ReadUInt32BigEndian(gamma) > 0, "gAMA");
        if (Body("cHRM") is { } chromaticities) Assert.Equal(32, chromaticities.Length);
        if (Body("pHYs") is { } physical) Assert.True(physical.Length == 9 && physical[8] <= 1, "pHYs");
        // ISO/IEC 15948, 11.3.3.4: one value per channel (the three of the palette for colour type 3), each 1 to the sample depth
        if (Body("sBIT") is { } significant)
        {
            var sampleDepth = colourType == 3 ? 8 : depth;
            Assert.Equal(colourType switch { 0 => 1, 2 or 3 => 3, 4 => 2, _ => 4 }, significant.Length);
            Assert.All(significant, b => Assert.InRange(b, (byte)1, (byte)sampleDepth));
        }

        // ISO/IEC 15948, clauses 9 and 10: the IDAT data are one zlib datastream of exactly the filtered rows; filter types 0 to 4
        var channels = colourType switch { 0 or 3 => 1, 4 => 2, 2 => 3, _ => 4 };
        using var compressed = new MemoryStream();
        foreach (var part in chunks.Where(x => x.Type == "IDAT")) compressed.Write(part.Body);
        compressed.Position = 0;
        Assert.Equal(8, compressed.GetBuffer()[0] & 0x0F);   // zlib compression method 8 (deflate)
        Assert.Equal(0, compressed.GetBuffer()[1] & 0x20);   // no preset dictionary
        using var inflater = new ZLibStream(compressed, CompressionMode.Decompress);
        using var inflated = new MemoryStream();
        inflater.CopyTo(inflated);
        var data = inflated.ToArray();
        var rowBytes = (int)((width * channels * depth + 7) / 8);
        var bpp = Math.Max(1, channels * depth / 8);
        if (ihdr[12] == 1)
        {
            // Adam7: the size of the seven reduced images, each with a filter byte per row
            long size = 0;
            foreach (var (x0, y0, dx, dy) in new[] { (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2) })
            {
                long w = (width - x0 + dx - 1) / dx, h = (height - y0 + dy - 1) / dy;
                if (w > 0 && h > 0) size += h * (1 + (w * channels * depth + 7) / 8);
            }
            Assert.Equal(size, data.Length);
            return new A7Datastream((int)width, (int)height, depth, colourType, chunks, []);
        }
        Assert.Equal((long)height * (rowBytes + 1), data.Length);
        var raw = new byte[rowBytes * (int)height];
        for (var y = 0; y < height; y++)
        {
            var filter = data[y * (rowBytes + 1)];
            Assert.InRange(filter, (byte)0, (byte)4);
            for (var i = 0; i < rowBytes; i++)
            {
                int a = i >= bpp ? raw[y * rowBytes + i - bpp] : 0, b = y > 0 ? raw[(y - 1) * rowBytes + i] : 0;
                int c = i >= bpp && y > 0 ? raw[(y - 1) * rowBytes + i - bpp] : 0;
                int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                var predicted = filter switch { 1 => a, 2 => b, 3 => (a + b) / 2, 4 => pa <= pb && pa <= pc ? a : pb <= pc ? b : c, _ => 0 };
                raw[y * rowBytes + i] = (byte)(data[y * (rowBytes + 1) + 1 + i] + predicted);
            }
        }
        return new A7Datastream((int)width, (int)height, depth, colourType, chunks, raw);
    }

    /// <summary>„Bild speichern“ of the first image of page 1, as the image info calls it.</summary>
    private static ExportedImage A7Export(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        var list = PageInterpreter.Build(doc, doc.Pages[0]);
        var item = list.Items.Span.ToArray().First(i => i.Kind == DisplayItemKind.Image);
        return ImageExport.Export(doc, list.Images[item.Image], ImageExport.DrawnSize(list.Matrices[item.Matrix]));
    }

    private static PdfDictionary A7Image(int width, int height, int bpc, PdfObject space) =>
        Dict(("Type", N("XObject")), ("Subtype", N("Image")), ("Width", PdfInteger.Of(width)), ("Height", PdfInteger.Of(height)),
            ("BitsPerComponent", PdfInteger.Of(bpc)), ("ColorSpace", space));

    /// <summary>A page with one image of one row drawn on it, the image with the soft mask <paramref name="mask"/> (8 bits) if given.</summary>
    private static byte[] A7OneImage(PdfDictionary dict, byte[] samples, byte[]? mask = null)
    {
        var pdf = new TestPdf();
        var width = (int)dict.GetInteger(N("Width"))!;
        var image = FlateStream(samples, dict);
        if (mask is not null) image.Dictionary.Set(N("SMask"), Ref(pdf.Add(FlateStream(mask, A7Image(width, 1, 8, N("DeviceGray"))))));
        return ImageInfoTests.OnePage($"q {width} 0 0 1 100 100 cm /Im Do Q", [("Im", image)], pdf);
    }

    /// <summary>Samples of <paramref name="bits"/> bits packed into whole bytes from the most significant bit, as a PDF image row stores them.</summary>
    private static byte[] A7Packed(IReadOnlyList<int> values, int bits)
    {
        var packed = new byte[(values.Count * bits + 7) / 8];
        for (var i = 0; i < values.Count; i++)
            for (var b = 0; b < bits; b++)
                if ((values[i] >> (bits - 1 - b) & 1) != 0) packed[(i * bits + b) >> 3] |= (byte)(0x80 >> ((i * bits + b) & 7));
        return packed;
    }

    // ------------------------------------------------------------ 12.1: the datastream conforms to the format

    /// <summary>
    /// ISO/IEC 15948, 12.1, sentence 3: an encoder produces a datastream that conforms to the format of the preceding clauses. The encoder
    /// writes every pair of colour type and bit depth (with a palette and its opacities, with a profile of the colour type, a resolution and
    /// significant bits where they fit), and the colour encoder images of few and of many colours with and without alpha: each file passes
    /// every check of the format, and its unfiltered rows are the rows given (the colour encoder's file reads back as the pixels given).
    /// </summary>
    [Fact]
    public void A7EncoderOutput_ConformsToTheFormat_EveryColourTypeAndDepth()
    {
        var random = new Random(15948);
        var grey = CalibratedProfile.SrgbGray();
        var rgb = CalibratedProfile.Srgb();
        foreach (var (type, depths) in new (PngColorType, int[])[]
                 {
                     (PngColorType.Gray, [1, 2, 4, 8, 16]), (PngColorType.Rgb, [8, 16]), (PngColorType.Palette, [1, 2, 4, 8]),
                     (PngColorType.GrayAlpha, [8, 16]), (PngColorType.Rgba, [8, 16]),
                 })
            foreach (var depth in depths)
                foreach (var width in new[] { 1, 13 })
                {
                    const int height = 5;
                    var channels = type switch { PngColorType.Gray or PngColorType.Palette => 1, PngColorType.GrayAlpha => 2, PngColorType.Rgb => 3, _ => 4 };
                    var rowBytes = (width * channels * depth + 7) / 8;
                    var entries = type == PngColorType.Palette ? Math.Min(1 << depth, 200) : 0;
                    var rows = new byte[height][];
                    for (var y = 0; y < height; y++)
                    {
                        rows[y] = new byte[rowBytes];
                        if (type == PngColorType.Palette)
                            rows[y] = A7Packed([.. Enumerable.Range(0, width).Select(_ => random.Next(entries))], depth);
                        else random.NextBytes(rows[y]);
                    }
                    var palette = type == PngColorType.Palette ? Enumerable.Range(0, entries * 3).Select(_ => (byte)random.Next(256)).ToArray() : null;
                    var alpha = type == PngColorType.Palette ? Enumerable.Range(0, entries).Select(i => i % 3 == 0 ? (byte)90 : (byte)255).ToArray() : null;
                    var profile = type is PngColorType.Gray or PngColorType.GrayAlpha ? grey : rgb;
                    var sampleDepth = type == PngColorType.Palette ? 8 : depth;
                    var bits = sampleDepth > 1 ? Enumerable.Repeat((byte)(sampleDepth - 1), type == PngColorType.Palette ? 3 : channels).ToArray() : null;
                    using var output = new MemoryStream();
                    PngEncoder.Encode(width, height, depth, type, (y, row) => rows[y].CopyTo(row), output, palette, alpha, profile, (300, 300), significantBits: bits);
                    var png = A7Conforming(output.ToArray());
                    Assert.Equal((width, height, depth, (int)type), (png.Width, png.Height, png.Depth, png.ColourType));
                    Assert.Equal(rows.SelectMany(r => r).ToArray(), png.Raw);
                }

        foreach (var withAlpha in new[] { false, true })
            foreach (var colours in new[] { 3, 256, 2000 })
            {
                const int width = 50, height = 40;
                var channels = withAlpha ? 4 : 3;
                var pixels = new byte[width * height * channels];
                for (var i = 0; i < width * height; i++)
                {
                    var k = i % colours;
                    pixels[i * channels] = (byte)k;
                    pixels[i * channels + 1] = (byte)(k >> 8);
                    pixels[i * channels + 2] = 33;
                    if (withAlpha) pixels[i * channels + 3] = (byte)(k % 5 * 60);
                }
                using var output = new MemoryStream();
                var asPalette = PngEncoder.EncodeColour(width, height, withAlpha, () => (y, row) => pixels.AsSpan(y * width * channels, width * channels).CopyTo(row),
                    output, rgb, (150, 150));
                Assert.Equal(colours <= 256, asPalette);
                var file = output.ToArray();
                Assert.Equal(asPalette ? 3 : withAlpha ? 6 : 2, A7Conforming(file).ColourType);
                var decoded = PngDecoder.Decode(file).Pixels;
                for (var i = 0; i < width * height; i++)
                {
                    for (var c = 0; c < 3; c++) Assert.Equal(pixels[i * channels + c], decoded[i * 4 + c]);
                    Assert.Equal(withAlpha ? pixels[i * channels + 3] : 255, decoded[i * 4 + 3]);
                }
            }
    }

    /// <summary>
    /// ISO/IEC 15948, 12.1, sentence 3, on the way of the code commands: „codes --bild“ writes the whole page and „code --bild“ the area
    /// round a point as the code search sees them, through the PNG encoder as grey of 8 bits. The page is rendered here as both commands
    /// render it and written as both write it: each file conforms to the format, and its rows are the grey image of the search.
    /// </summary>
    [Fact]
    public void A7CodeSearchImage_AsTheCodeCommandsWriteIt_ConformsToTheFormat()
    {
        var pdf = ImageInfoTests.OnePage("0 0 0 rg 100 600 200 100 re f 0.5 g 320 600 60 60 re f");
        using var doc = PdfDocument.Open(pdf);
        var page = doc.Pages[0];
        var list = PageInterpreter.Build(doc, page);
        var (pw, ph) = PageGeometry.DeviceSize(page, 1);
        var box = page.CropBox;
        var whole = PageBarcodes.Render(doc, page, list, [], new ImageCache(), new RectD(box.Left, box.Bottom, box.Right, box.Top),
            Math.Min(4, Math.Sqrt(16_000_000.0 / Math.Max(1.0, (double)pw * ph))));
        var around = PageBarcodes.Render(doc, page, list, [], new ImageCache(), new RectD(200 - 110, 650 - 110, 200 + 110, 650 + 110), 4);
        foreach (var rendered in new[] { whole, around })
        {
            var (gray, _) = Assert.IsType<(PdfKnead.Core.Barcodes.GrayImage, Matrix)>(rendered);
            using var file = new MemoryStream();
            PageBarcodes.WritePng(gray, file);
            var png = A7Conforming(file.ToArray());
            Assert.Equal((gray.Width, gray.Height, 8, 0), (png.Width, png.Height, png.Depth, png.ColourType));
            Assert.Equal(gray.Pixels, png.Raw);
            Assert.Contains(gray.Pixels, v => v < 64);   // the black area is in the image
        }
    }

    // ------------------------------------------------------------ 12.11.3: ancillary chunks

    /// <summary>
    /// ISO/IEC 15948, 12.11.3, sentences 1–3: encoders are encouraged to write the standard ancillary chunks whose data they have. „Bild
    /// speichern“ knows the size an image is drawn at, so pHYs notes the resolution of that size on each axis in pixels per metre (unit 1,
    /// 11.3.5.3): an image of 300 × 150 pixels drawn one inch square has 300 and 150 pixels per inch — 11 811 and 5 906 per metre — as grey,
    /// colour and palette image alike, and a soft mask of 150 × 75 pixels saved beside it 150 and 75 per inch. Without a drawn size the file
    /// notes none (docs/FEHLERGEDAECHTNIS.md, No. 1436).
    /// </summary>
    [Fact]
    public void A7_ExportedImage_NotesTheResolutionOfItsDrawnSize_InPhys()
    {
        const int width = 300, height = 150;
        static uint[] Physical(byte[] file) => A7Conforming(file).Body("pHYs") is { } p
            ? [BinaryPrimitives.ReadUInt32BigEndian(p), BinaryPrimitives.ReadUInt32BigEndian(p.AsSpan(4)), p[8]]
            : [];
        var grey = Enumerable.Range(0, width * height).Select(i => (byte)(i * 7)).ToArray();
        var rgb = Enumerable.Range(0, width * height).SelectMany(i => new[] { (byte)i, (byte)(i >> 8), (byte)50 }).ToArray();
        var indexed = new PdfArray([N("Indexed"), N("DeviceRGB"), PdfInteger.Of(1), new PdfString([10, 20, 30, 200, 210, 220])]);
        var maskSamples = Enumerable.Range(0, width / 2 * (height / 2)).Select(i => (byte)(i * 3)).ToArray();
        foreach (var (space, samples, withMask) in new (PdfObject, byte[], bool)[]
                 {
                     (N("DeviceGray"), grey, false), (N("DeviceRGB"), rgb, false), (indexed, grey.Select(b => (byte)(b & 1)).ToArray(), false),
                     (N("DeviceGray"), grey, true),
                 })
        {
            var pdf = new TestPdf();
            var image = FlateStream(samples, A7Image(width, height, 8, space));
            if (withMask)
                image.Dictionary.Set(N("SMask"), Ref(pdf.Add(FlateStream(maskSamples, A7Image(width / 2, height / 2, 8, N("DeviceGray"))))));
            var file = ImageInfoTests.OnePage("q 72 0 0 72 100 100 cm /Im Do Q", [("Im", image)], pdf);
            var exported = A7Export(file);
            Assert.Equal([11811u, 5906u, 1u], Physical(exported.Data));
            if (withMask) Assert.Equal([5906u, 2953u, 1u], Physical(exported.MaskPng!));

            using var doc = PdfDocument.Open(file);
            var list = PageInterpreter.Build(doc, doc.Pages[0]);
            var item = list.Items.Span.ToArray().First(i => i.Kind == DisplayItemKind.Image);
            Assert.Empty(Physical(ImageExport.Export(doc, list.Images[item.Image]).Data));
        }
    }

    // ------------------------------------------------------------ 12.2, 12.3: gamma and colour

    /// <summary>
    /// ISO/IEC 15948, 12.2, sentences 3–5 and 48–55, and 12.3, sentences 3–6, where nothing is known about the colours: an encoder writes
    /// iCCP, sRGB, gAMA and cHRM for what it knows of the samples, and one that cannot infer the gamma leaves gAMA out — the guess is the
    /// decoder's. Images in device colour spaces (DeviceRGB of few and of many colours, DeviceRGB with a soft mask, DeviceGray of 8 and 1
    /// bits, an indexed image over DeviceRGB) are exported with none of the four chunks. A CalRGB image says its gamma: a gAMA chunk, if
    /// one is written, holds the reciprocal of its gamma above 1 (12.2, sentence 49).
    /// </summary>
    [Fact]
    public void A7DeviceColours_ExportedWithoutProfileStandardRgbOrGamma()
    {
        var many = Enumerable.Range(0, 300).SelectMany(p => new[] { (byte)p, (byte)(p >> 8), (byte)50 }).ToArray();
        var opacity = Enumerable.Range(0, 300).Select(i => (byte)(i * 5)).ToArray();
        foreach (var file in new[]
                 {
                     A7OneImage(A7Image(4, 1, 8, N("DeviceRGB")), [255, 0, 0, 0, 255, 0, 255, 0, 0, 9, 9, 9]),
                     A7OneImage(A7Image(300, 1, 8, N("DeviceRGB")), many),
                     A7OneImage(A7Image(300, 1, 8, N("DeviceRGB")), many, opacity),
                     A7OneImage(A7Image(4, 1, 8, N("DeviceGray")), [0, 80, 160, 255]),
                     A7OneImage(A7Image(16, 1, 1, N("DeviceGray")), [0b1010_1100, 0b0101_0011]),
                     A7OneImage(A7Image(4, 1, 8, new PdfArray([N("Indexed"), N("DeviceRGB"), PdfInteger.Of(1), new PdfString([10, 20, 30, 200, 210, 220])])), [0, 1, 1, 0]),
                 })
        {
            var png = A7Conforming(A7Export(file).Data);
            foreach (var chunk in new[] { "iCCP", "sRGB", "gAMA", "cHRM" }) Assert.Null(png.Body(chunk));
        }

        var calibrated = new PdfArray([N("CalRGB"), Dict(("WhitePoint", Box(0.9505, 1, 1.089)), ("Gamma", Box(2.2, 2.2, 2.2)))]);
        var cal = A7Conforming(A7Export(A7OneImage(A7Image(4, 1, 8, calibrated), [255, 0, 0, 0, 255, 0, 255, 0, 0, 9, 9, 9])).Data);
        if (cal.Body("gAMA") is { } gamma) Assert.Equal(45455u, BinaryPrimitives.ReadUInt32BigEndian(gamma));
    }

    // ------------------------------------------------------------ 12.5: sample depth scaling

    /// <summary>
    /// ISO/IEC 15948, 12.5, sentences 3–7 and 10–13: samples are scaled up by the linear equation output = floor(input · MAXOUT / MAXIN + 0.5),
    /// or by left bit replication, which matches it or is never off by more than one; the example of the clause takes the 5-bit value 27 to
    /// 222. Grey images of 1, 2 and 4 bits with a soft mask become grey with alpha of 8 bits: every value is the linear one, its high bits
    /// are the original value, and sBIT names the original depth (sentences 20–21). A grey image of 5 bits (saved with its colours
    /// converted) holds for every value 0 to 31 the linear or the replicated value at 8 bits — 27 is 222, 31 is white.
    /// </summary>
    [Fact]
    public void A7SamplesScaledUp_ByTheLinearEquation_TheExampleOfFiveBits()
    {
        foreach (var bits in new[] { 1, 2, 4 })
        {
            var max = (1 << bits) - 1;
            var values = Enumerable.Range(0, max + 1).ToArray();
            var mask = values.Select(v => v == 0 ? (byte)128 : (byte)255).ToArray();
            var png = A7Conforming(A7Export(A7OneImage(A7Image(values.Length, 1, bits, N("DeviceGray")), A7Packed(values, bits), mask)).Data);
            Assert.Equal((8, 4), (png.Depth, png.ColourType));
            Assert.Equal(new byte[] { (byte)bits, 8 }, png.Body("sBIT"));
            foreach (var v in values)
            {
                var stored = png.Sample(0, v * 2);
                Assert.Equal((int)Math.Floor(v * 255.0 / max + 0.5), stored);
                Assert.Equal(v, stored >> (8 - bits));
            }
        }

        var five = Enumerable.Range(0, 32).ToArray();
        var image = A7Conforming(A7Export(A7OneImage(A7Image(32, 1, 5, N("DeviceGray")), A7Packed(five, 5))).Data);
        Assert.True(image.ColourType == 3 || image.Depth == 8);
        foreach (var v in five)
        {
            var (r, g, b) = image.Colour(0, v);
            Assert.Equal((r, r), (g, b));
            Assert.Contains(r, new[] { (int)Math.Floor(v * 255.0 / 31 + 0.5), v << 3 | v >> 2 });
        }
        Assert.Equal(222, image.Colour(0, 27).R);
        Assert.Equal(255, image.Colour(0, 31).R);
        Assert.Equal(0, image.Colour(0, 0).R);
    }

    /// <summary>
    /// ISO/IEC 15948, 12.5, sentences 1–2: samples of a depth PNG cannot hold directly are scaled up to a depth it allows. A grey image of
    /// 12 bits saved as PNG keeps every one of its values: a PNG of 16 bits whose high 12 bits are the original samples (sBIT, if written,
    /// naming 12). A grey image of 5 bits goes to 8 bits or more, never fewer (sentence 2 says up).
    /// </summary>
    [Fact]
    public void A7DepthPngDoesNotHold_ScaledUpToAnAllowedDepth()
    {
        int[] values = [0, 1, 2048, 2049, 4000, 4094, 4095, 77];
        var png = A7Conforming(A7Export(A7OneImage(A7Image(values.Length, 1, 12, N("DeviceGray")), A7Packed(values, 12))).Data);
        Assert.Equal(16, png.Depth);
        for (var x = 0; x < values.Length; x++)
        {
            var (r, g, b) = png.Colour(0, x);
            Assert.Equal((r, r), (g, b));
            Assert.Equal(values[x], r >> 4);
        }
        if (png.Body("sBIT") is { } bits) Assert.All(bits, b => Assert.Equal(12, b));

        var five = A7Conforming(A7Export(A7OneImage(A7Image(32, 1, 5, N("DeviceGray")), A7Packed([.. Enumerable.Range(0, 32)], 5))).Data);
        Assert.True(five.ColourType == 3 || five.Depth >= 8, "5 Bit nicht auf eine erlaubte Tiefe hochgerechnet");
    }

    /// <summary>
    /// ISO/IEC 15948, 12.5, sentences 29–31: source data whose range is not a power of 2 are scaled by the linear equation, and no sBIT is
    /// recommended for them — sBIT says the original range was 0 … 2^S − 1. An RGB image of 4 bits and a grey image of 4 bits with a
    /// /Decode that narrows their range are saved with their colours converted: sBIT, if written, names the full sample depth for the
    /// colours, with and without a soft mask. The same RGB image with the default /Decode keeps its
    /// range 0 … 15 and says so with sBIT 4.
    /// </summary>
    [Fact]
    public void A7ColoursOfARangeNotAPowerOfTwo_NoSignificantBitsForThem()
    {
        var rgb = A7Packed([0, 5, 10, 15, 3, 6, 9, 12, 1, 2, 4, 8], 4);
        foreach (var (dict, colours) in new (PdfDictionary, int)[]
                 {
                     (A7Image(4, 1, 4, N("DeviceRGB")), 3),
                     (A7Image(4, 1, 4, N("DeviceGray")), 1),
                 })
        {
            dict.Set(N("Decode"), Box(Enumerable.Range(0, colours).SelectMany(_ => new[] { 0.0, 0.5 }).ToArray()));
            var samples = colours == 3 ? rgb : A7Packed([0, 7, 11, 15], 4);
            foreach (var mask in new byte[]?[] { null, [0, 85, 170, 255] })
            {
                var exported = A7Export(A7OneImage(dict, samples, mask));
                Assert.True(exported.ColorsConverted);
                var png = A7Conforming(exported.Data);
                if (png.Body("sBIT") is not { } bits) continue;
                var sampleDepth = png.ColourType == 3 ? 8 : png.Depth;
                var colourChannels = png.ColourType is 0 or 4 ? 1 : 3;
                Assert.All(bits.Take(colourChannels), b => Assert.Equal(sampleDepth, b));
            }
        }

        var plain = A7Conforming(A7Export(A7OneImage(A7Image(4, 1, 4, N("DeviceRGB")), rgb, [0, 85, 170, 255])).Data);
        Assert.Equal(new byte[] { 4, 4, 4 }, plain.Body("sBIT")![..3]);
    }

    /// <summary>
    /// ISO/IEC 15948, 12.2, sentences 3–5, and 12.3, sentences 3–6: beside a profile of sRGB the encoder writes gAMA with 45455 and, for colour,
    /// cHRM with the chromaticities of sRGB (11.3.3.5), for decoders without colour management; beside another profile neither (S-B B72;
    /// docs/FEHLERGEDAECHTNIS.md, No. 1431). The own sRGB profile in both versions, the own grey profile with the sRGB curve, ROMM RGB, none.
    /// </summary>
    [Fact]
    public void A7_SrgbProfile_GammaAndChromaticitiesBeside_OtherProfileWithout()
    {
        static A7Datastream Encoded(PngColorType type, byte[]? profile)
        {
            using var output = new MemoryStream();
            PngEncoder.Encode(2, 1, 8, type, (_, row) => row.Fill(100), output, iccProfile: profile);
            return A7Conforming(output.ToArray());
        }
        static uint[] Values(byte[] body) => [.. Enumerable.Range(0, body.Length / 4).Select(i => BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(i * 4)))];
        foreach (var srgb in new[] { CalibratedProfile.Srgb(), CalibratedProfile.Srgb(version4: true) })
        {
            var png = Encoded(PngColorType.Rgb, srgb);
            Assert.Equal([45455u], Values(png.Body("gAMA")!));
            Assert.Equal([31270u, 32900, 64000, 33000, 30000, 60000, 15000, 6000], Values(png.Body("cHRM")!));
            Assert.NotNull(png.Body("iCCP"));
        }
        var grey = Encoded(PngColorType.Gray, CalibratedProfile.SrgbGray());
        Assert.Equal([45455u], Values(grey.Body("gAMA")!));
        Assert.Null(grey.Body("cHRM"));
        var romm = Encoded(PngColorType.Rgb, CalibratedProfile.RommRgb());
        Assert.NotNull(romm.Body("iCCP"));
        Assert.Null(romm.Body("gAMA"));
        Assert.Null(romm.Body("cHRM"));
        Assert.Null(Encoded(PngColorType.Rgb, null).Body("gAMA"));
    }
}
