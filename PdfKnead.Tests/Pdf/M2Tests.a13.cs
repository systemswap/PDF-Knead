using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Rendering;
using static PdfKnead.Tests.Pdf.TestPdf;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package a13 (TIFF 6.0, sections 12, 14, 15 and 16): proofs for the TIFF writer (pages of scans and documents,
/// CMYK images), for the export paths that use it, and for the TIFF predictor of the PDF filters. The TIFF files are read field by field
/// with the reader of this file, which the files of packages a14, a15 and a17 use as well.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ section 12, PageNumber

    /// <summary>
    /// TIFF 6.0, section 12, sentences 8–15: PageNumber is SHORT with two values, the number of the page counted from 0 and the pages of the
    /// document. Pages of every kind in one file carry (0, 3), (1, 3), (2, 3); page 5 of 10 written alone carries (4, 10) — from the TIFF
    /// writer, and from „Seiten als Bilder“ saving page 5 of a document of ten pages as a file of its own, where NewSubfileType (LONG) has
    /// bit 1 set for a page of a multi-page document.
    /// </summary>
    [Fact]
    public void A13PageNumber_ShortWithTwoValues()
    {
        var paged = A13Directories(A13Pages([TiffPageKind.BlackWhite, TiffPageKind.Gray, TiffPageKind.Rgb]));
        Assert.Equal(3, paged.Count);
        for (var i = 0; i < 3; i++) A13AssertPageNumber(paged[i], i, 3);
        A13AssertPageNumber(Assert.Single(A13Directories(A13Pages([TiffPageKind.Gray], firstPage: 4, documentPages: 10))), 4, 10);

        var folder = Directory.CreateTempSubdirectory("pdf-knead-m2-a13-").FullName;
        try
        {
            using var doc = PdfDocument.Open(TestPdf.Simple(pages: 10).Build());
            var file = Assert.Single(RasterExport.WriteImages(PageItem.From(doc), folder, "Seite", new PageImageSettings(PageImageFormat.Tiff, Dpi: 72),
                indices: [4]));
            var fields = Assert.Single(A13Directories(File.ReadAllBytes(file)));
            A13AssertPageNumber(fields, 4, 10);
            Assert.Equal(4, fields[254].Type);
            Assert.Equal([2u], fields[254].Values);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static void A13AssertPageNumber(Dictionary<int, A13Field> fields, int page, int pages)
    {
        var f = fields[297];
        Assert.Equal((3, 2u), (f.Type, f.Count));
        Assert.Equal([(uint)page, (uint)pages], f.Values);
    }

    // ------------------------------------------------------------ section 14, Predictor

    /// <summary>
    /// TIFF 6.0, section 14, sentences 1–16 (Predictor: tag 317, SHORT, one value; 1 none, 2 horizontal differencing, default 1) and sentences
    /// 17, 49 and 55 (differencing serves continuous-tone images): every directory with Deflate carries 317 as SHORT with the one value 2;
    /// a black and white page with Group 4 has no field 317, so the default 1 holds — its strips decode to the rows as given, without
    /// differences.
    /// </summary>
    [Fact]
    public void A13Predictor_ShortWithOneValueBesideDeflate_NoneOnBlackAndWhite()
    {
        foreach (var (what, file) in A13EncodedTiffs())
            foreach (var fields in A13Directories(file))
            {
                var compression = Assert.Single(fields[259].Values);
                if (compression == 4)
                {
                    Assert.False(fields.ContainsKey(317), what);
                    continue;
                }
                Assert.Equal(8u, compression);
                Assert.Equal((3, 1u), (fields[317].Type, fields[317].Count));
                Assert.Equal([2u], fields[317].Values);
            }

        const int width = 40, height = 24;
        var page = A13Page(TiffPageKind.BlackWhite, width, height, 0);
        var bw = A13Pages([TiffPageKind.BlackWhite]);
        var strips = Assert.Single(A13Directories(bw));
        var rowsPerStrip = (int)strips[278].Values[0];
        var rowBytes = (width + 7) / 8;
        var expected = new byte[rowBytes];
        for (var s = 0; s < strips[273].Values.Length; s++)
        {
            var (offset, length) = ((int)strips[273].Values[s], (int)strips[279].Values[s]);
            var rows = Math.Min(rowsPerStrip, height - s * rowsPerStrip);
            var decoded = CcittFax.DecodeMmr(bw, offset, offset + length, width, rows, out _);
            for (var y = 0; y < rows; y++)
            {
                page.Row(s * rowsPerStrip + y, expected);
                Assert.Equal(expected, decoded.AsSpan(y * rowBytes, rowBytes).ToArray());
            }
        }
    }

    /// <summary>
    /// TIFF 6.0, section 14, sentences 1–16 for a reader, with sentences 26–30 and 43–44: /Predictor 2 after LZWDecode reverses the
    /// horizontal differences component by component — the distance is the number of components of a pixel, 4-bit components each on its
    /// own, 16-bit components as words, modulo 2^bits; /Predictor 1 and no /Predictor (the default 1) leave the data as they are.
    /// </summary>
    [Theory]
    [InlineData(2, 1, 8)]
    [InlineData(2, 3, 8)]
    [InlineData(2, 1, 4)]
    [InlineData(2, 2, 16)]
    [InlineData(1, 3, 8)]
    [InlineData(0, 3, 8)]
    public void A13Lzw_WithPredictor2_ReversedComponentByComponent(int predictor, int colors, int bits)
    {
        const int columns = 6, rows = 5;
        var samples = new byte[(columns * colors * bits + 7) / 8 * rows];
        new Random(14 + colors * bits).NextBytes(samples);
        var stored = predictor == 2 ? A13TiffDifference(samples, columns, colors, bits) : samples;
        var dict = Dict(("Filter", N("LZWDecode")));
        if (predictor > 0)
            dict.Set(N("DecodeParms"), Dict(("Predictor", PdfInteger.Of(predictor)), ("Colors", PdfInteger.Of(colors)),
                ("BitsPerComponent", PdfInteger.Of(bits)), ("Columns", PdfInteger.Of(columns))));
        var result = StreamFilters.Decode(A13LzwLiterals(stored), dict);
        Assert.Equal(samples, result.Data);
        Assert.False(result.Truncated);
    }

    /// <summary>
    /// TIFF 6.0, section 14, sentences 18–34 (the differences reversed, modulo 2^8) and 35–48, 50–54 (with several components the distance is
    /// one pixel): an image of 8 bits with FlateDecode and /Predictor 2, grey and RGB, read row by row as the display, printing, redaction
    /// and the image export read large images gives the same bytes as the whole stream — also where the last row is short, which is reversed
    /// as far as its bytes go (S-A A314), its missing bytes 0. Complete rows are no damage on either way.
    /// </summary>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(3, 0)]
    [InlineData(1, 23)]
    [InlineData(3, 7)]
    public void A13Predictor2_ImageRowsAsTheWholeStream(int colors, int missing)
    {
        const int width = 64, height = 6;
        var rowBytes = width * colors;
        var samples = new byte[rowBytes * height];
        new Random(1072 + colors).NextBytes(samples);
        var zlib = A13Zlib(A13TiffDifference(samples, width, colors, 8)[..^missing]);
        var parms = Dict(("Predictor", PdfInteger.Of(2)), ("Colors", PdfInteger.Of(colors)), ("Columns", PdfInteger.Of(width)));
        var whole = StreamFilters.Decode(zlib, Dict(("Filter", N("FlateDecode")), ("DecodeParms", parms)));
        Assert.Equal(samples[..^missing], whole.Data);

        using var doc = PdfDocument.Open(DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>",
            "<< /Length 0 >>\nstream\n\nendstream",
            $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /{(colors == 3 ? "DeviceRGB" : "DeviceGray")} " +
            $"/BitsPerComponent 8 /Filter /FlateDecode /DecodeParms << /Predictor 2 /Colors {colors} /Columns {width} >> /Length {zlib.Length} >>\n" +
            $"stream\n{Encoding.Latin1.GetString(zlib)}\nendstream"));
        var read = new byte[rowBytes * height];
        using (var rows = Assert.IsType<ImageRows>(ImageRows.Open(doc, Assert.IsType<PdfStream>(doc.GetObject(5)), rowBytes)))
        {
            for (var y = 0; y < height; y++) Assert.True(rows.Read(read.AsSpan(y * rowBytes, rowBytes)));
            if (missing == 0) Assert.False(rows.Truncated);
        }
        Assert.Equal([.. whole.Data, .. new byte[missing]], read);
        if (missing == 0) Assert.False(whole.Truncated);
    }

    // ------------------------------------------------------------ section 15, tiles

    /// <summary>
    /// TIFF 6.0, section 15, sentences 6–8 (tile fields replace the strip fields; never both in one file) and sentences 12, 34, 37, 44 (the
    /// padding and the multiples of 16 of tiles): every directory the TIFF writer writes — pages of each kind, CMYK images — holds its data
    /// in strips (StripOffsets, RowsPerStrip, StripByteCounts) and none of the tile fields TileWidth, TileLength, TileOffsets, TileByteCounts.
    /// </summary>
    [Fact]
    public void A13Tiles_NeverBesideStrips()
    {
        foreach (var (what, file) in A13EncodedTiffs()) A13AssertStripsNoTiles(what, file);
    }

    /// <summary>
    /// TIFF 6.0, section 15, sentences 6–8, on the export paths: the CMYK images „Bild speichern“ writes and the pages „Seiten als Bilder“
    /// writes as TIFF (a file per page, all pages in one file) hold strips and no tile field.
    /// </summary>
    [Fact]
    public void A13Tiles_NeverBesideStrips_ExportedFiles()
    {
        foreach (var (what, file) in A13ExportedTiffs()) A13AssertStripsNoTiles(what, file);
    }

    private static void A13AssertStripsNoTiles(string what, byte[] file)
    {
        foreach (var fields in A13Directories(file))
        {
            Assert.All((int[])[273, 278, 279], tag => Assert.True(fields.ContainsKey(tag), $"{what}: Feld {tag} fehlt"));
            Assert.All((int[])[322, 323, 324, 325], tag => Assert.False(fields.ContainsKey(tag), $"{what}: Feld {tag}"));
        }
    }

    // ------------------------------------------------------------ section 16, CMYK

    /// <summary>
    /// TIFF 6.0, section 16, sentences 15–19 and 21–23: a separated image has SamplesPerPixel as SHORT (the four inks, five with the alpha
    /// channel), BitsPerSample as SHORT with one value per sample, all equal (8 or 16), and PhotometricInterpretation 5 as SHORT.
    /// </summary>
    [Fact]
    public void A13Separated_SamplesBitsPhotometric_AsShort()
    {
        foreach (var depth in new[] { 8, 16 })
            foreach (var alpha in new[] { false, true })
            {
                var fields = Assert.Single(A13Directories(A13Cmyk(depth, alpha)));
                var samples = alpha ? 5u : 4u;
                Assert.Equal((3, 1u), (fields[277].Type, fields[277].Count));
                Assert.Equal([samples], fields[277].Values);
                Assert.Equal((3, samples), (fields[258].Type, fields[258].Count));
                Assert.All(fields[258].Values, v => Assert.Equal((uint)depth, v));
                Assert.Equal((3, 1u), (fields[262].Type, fields[262].Count));
                Assert.Equal([5u], fields[262].Values);
            }
    }

    /// <summary>
    /// TIFF 6.0, section 16, sentences 24–28 and 30–37: InkSet is SHORT with one value, 1 for CMYK (its default), the components in the order
    /// cyan, magenta, yellow, black; NumberOfInks stays at its default 4 — the inks, without the extra sample of the alpha channel — and InkNames
    /// is not written, so both are absent.
    /// </summary>
    [Fact]
    public void A13Separated_InkSetShortWithOneValue_NumberOfInksAndInkNamesAbsent()
    {
        foreach (var depth in new[] { 8, 16 })
            foreach (var alpha in new[] { false, true })
            {
                var fields = Assert.Single(A13Directories(A13Cmyk(depth, alpha)));
                Assert.Equal((3, 1u), (fields[332].Type, fields[332].Count));
                Assert.Equal([1u], fields[332].Values);
                Assert.False(fields.ContainsKey(334));
                Assert.False(fields.ContainsKey(333));
            }
    }

    /// <summary>
    /// TIFF 6.0, section 16, sentences 49–51: DotRange is not to be used to turn the values of a CMYK image round (low values for much ink),
    /// and its two values lie within the range of the samples. A DeviceCMYK image with /Decode [1 0 1 0 1 0 1 0] (raw 0 is full ink) is not
    /// written as a TIFF of its raw values: „Bild speichern“ converts it as drawn and writes a PNG — the pixels those of the drawn image, raw 0
    /// black, raw 255 white. The same image without /Decode is a CMYK TIFF of its raw values, without DotRange (336), so 0 is no ink.
    /// </summary>
    [Fact]
    public void A13CmykWithInvertedDecode_SavedConvertedAsPng_NotAsRawTiff()
    {
        byte[] raw = [0, 0, 0, 0, 255, 255, 255, 255, 0, 255, 255, 255, 255, 0, 255, 255];
        var image = FlateStream(raw, A13ImageDict(4, 1, 8, N("DeviceCMYK")));
        image.Dictionary.Set(N("Decode"), Box(1, 0, 1, 0, 1, 0, 1, 0));
        var bytes = ImageInfoTests.OnePage("q 4 0 0 1 100 100 cm /Im Do Q", ("Im", image));
        var exported = A13Export(bytes);
        Assert.Equal((ImageExportFormat.Png, ".png", true), (exported.Format, exported.Extension, exported.ColorsConverted));
        var png = PngDecoder.Decode(exported.Data);
        using (var doc = PdfDocument.Open(bytes))
        {
            var drawn = PdfImageDecoder.Decode(PageInterpreter.Build(doc, doc.Pages[0]).Images[0], doc)!;
            Assert.Equal(ImagePixels.Rgba, drawn.Format);
            for (var i = 0; i < 4 * 4; i++)
                if (i % 4 != 3) Assert.InRange(png.Pixels[i], drawn.Pixels[i] - 1, drawn.Pixels[i] + 1);
        }
        Assert.All(png.Pixels[..3], v => Assert.True(v < 64, $"Schwarz: {v}"));
        Assert.All(png.Pixels[4..7], v => Assert.True(v > 240, $"Weiß: {v}"));

        var plain = A13Export(ImageInfoTests.OnePage("q 4 0 0 1 100 100 cm /Im Do Q", ("Im", FlateStream(raw, A13ImageDict(4, 1, 8, N("DeviceCMYK"))))));
        Assert.Equal((ImageExportFormat.Tiff, false), (plain.Format, plain.ColorsConverted));
        Assert.False(Assert.Single(A13Directories(plain.Data)).ContainsKey(336));
    }

    // ------------------------------------------------------------ helpers (also used by the files of a14, a15 and a17)

    /// <summary>A field of a TIFF directory: tag, type, count and its values — SHORT and LONG one each, RATIONAL numerator and denominator,
    /// every other type one per byte.</summary>
    private sealed record A13Field(int Tag, int Type, uint Count, uint[] Values);

    /// <summary>The directories of a big-endian TIFF file in their chain from the header to the offset 0, each with its fields by tag.</summary>
    private static List<Dictionary<int, A13Field>> A13Directories(byte[] file)
    {
        Assert.Equal("MM"u8.ToArray(), file[..2]);
        Assert.Equal(42, BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(2)));
        uint U16(long at) => BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan((int)at));
        uint U32(long at) => BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)at));
        var directories = new List<Dictionary<int, A13Field>>();
        for (long at = U32(4); at != 0;)
        {
            Assert.True(directories.Count < 1000 && at + 2 <= file.Length, $"Verzeichnis bei {at}");
            var count = (int)U16(at);
            var fields = new Dictionary<int, A13Field>();
            for (var i = 0; i < count; i++)
            {
                var e = at + 2 + 12 * i;
                int tag = (int)U16(e), type = (int)U16(e + 2);
                var n = U32(e + 4);
                var unit = type switch { 3 or 8 => 2, 4 or 9 or 11 => 4, 5 or 10 or 12 => 8, _ => 1 };
                var valueAt = unit * (long)n <= 4 ? e + 8 : U32(e + 8);
                uint[] values = type switch
                {
                    3 => [.. Enumerable.Range(0, (int)n).Select(k => U16(valueAt + 2 * k))],
                    4 => [.. Enumerable.Range(0, (int)n).Select(k => U32(valueAt + 4 * k))],
                    5 => [.. Enumerable.Range(0, 2 * (int)n).Select(k => U32(valueAt + 4 * k))],
                    _ => [.. file.AsSpan((int)valueAt, (int)(unit * n)).ToArray().Select(b => (uint)b)],
                };
                fields.Add(tag, new A13Field(tag, type, n, values));
            }
            directories.Add(fields);
            at = U32(at + 2 + 12 * count);
        }
        return directories;
    }

    /// <summary>
    /// What the TIFF writer writes, each kind once: pages of each kind in one file, each kind as a file of one page, page 5 of 10 alone, and
    /// CMYK images with 8 and 16 bits, with and without alpha, with a profile.
    /// </summary>
    private static List<(string What, byte[] File)> A13EncodedTiffs()
    {
        TiffPageKind[] kinds = [TiffPageKind.BlackWhite, TiffPageKind.Gray, TiffPageKind.Rgb];
        var files = new List<(string, byte[])> { ("Seiten jeder Art in einer Datei", A13Pages(kinds)) };
        files.AddRange(kinds.Select(kind => ($"eine Seite {kind}", A13Pages([kind]))));
        files.Add(("Seite 5 von 10 allein", A13Pages([TiffPageKind.Gray], firstPage: 4, documentPages: 10)));
        foreach (var depth in new[] { 8, 16 })
            foreach (var alpha in new[] { false, true })
                files.Add(($"CMYK {depth} Bit{(alpha ? " mit Alpha" : "")}", A13Cmyk(depth, alpha)));
        return files;
    }

    /// <summary>
    /// The TIFF files the export paths write: „Bild speichern“ of CMYK images (8 bits; 16 bits with a soft mask; 8 bits with a colour key) and
    /// „Seiten als Bilder“ as TIFF — the second of three pages as a file of its own, and all three pages in one file.
    /// </summary>
    private static List<(string What, byte[] File)> A13ExportedTiffs()
    {
        var files = new List<(string, byte[])>();
        var cmyk = new byte[8 * 4 * 4];
        new Random(13).NextBytes(cmyk);
        var cmyk16 = new byte[8 * 4 * 8];
        new Random(16).NextBytes(cmyk16);
        files.Add(("Bild CMYK 8 Bit", A13ExportTiff(ImageInfoTests.OnePage("q 8 0 0 4 100 100 cm /Im Do Q", ("Im", FlateStream(cmyk, A13ImageDict(8, 4, 8, N("DeviceCMYK"))))))));

        var pdf = new TestPdf();
        var mask = pdf.Add(FlateStream([.. Enumerable.Range(0, 32).Select(i => (byte)(i * 8))], A13ImageDict(8, 4, 8, N("DeviceGray"))));
        var masked = FlateStream(cmyk16, A13ImageDict(8, 4, 16, N("DeviceCMYK")));
        masked.Dictionary.Set(N("SMask"), Ref(mask));
        files.Add(("Bild CMYK 16 Bit mit Soft-Maske", A13ExportTiff(ImageInfoTests.OnePage("q 8 0 0 4 100 100 cm /Im Do Q", [("Im", masked)], pdf))));

        var keyed = FlateStream(cmyk, A13ImageDict(8, 4, 8, N("DeviceCMYK")));
        keyed.Dictionary.Set(N("Mask"), Box(0, 127, 0, 255, 0, 255, 0, 255));
        files.Add(("Bild CMYK mit Farbschlüssel", A13ExportTiff(ImageInfoTests.OnePage("q 8 0 0 4 100 100 cm /Im Do Q", ("Im", keyed)))));

        var folder = Directory.CreateTempSubdirectory("pdf-knead-m2-a13-").FullName;
        try
        {
            using var doc = PdfDocument.Open(TestPdf.Simple(pages: 3).Build());
            var pages = PageItem.From(doc);
            var single = RasterExport.WriteImages(pages, folder, "Seite", new PageImageSettings(PageImageFormat.Tiff, Dpi: 72), indices: [1]);
            files.Add(("Seite 2 von 3 als eigene Datei", File.ReadAllBytes(Assert.Single(single))));
            var all = RasterExport.WriteImages(pages, folder, "Alle", new PageImageSettings(PageImageFormat.Tiff, OneFile: true, Dpi: 72));
            files.Add(("alle Seiten in einer Datei", File.ReadAllBytes(Assert.Single(all))));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
        return files;
    }

    /// <summary>Pages of the given kinds in one file (40 × 24 pixels, pseudo-random), numbered from <paramref name="firstPage"/>.</summary>
    private static byte[] A13Pages(TiffPageKind[] kinds, int firstPage = 0, int documentPages = 0)
    {
        using var output = new MemoryStream();
        TiffEncoder.EncodePages(kinds.Length, i => A13Page(kinds[i], 40, 24, i), output, firstPage: firstPage, documentPages: documentPages);
        return output.ToArray();
    }

    /// <summary>A page with pseudo-random pixels: black and white packed from the most significant bit, grey one byte, RGB three per pixel.</summary>
    private static TiffPage A13Page(TiffPageKind kind, int width, int height, int seed)
    {
        var rowBytes = kind switch { TiffPageKind.BlackWhite => (width + 7) / 8, TiffPageKind.Gray => width, _ => width * 3 };
        var data = new byte[rowBytes * height];
        new Random(seed).NextBytes(data);
        if (kind == TiffPageKind.BlackWhite && width % 8 != 0)
            for (var y = 0; y < height; y++) data[(y + 1) * rowBytes - 1] &= (byte)(0xFF << (8 - width % 8));   // the bits beyond the width
        return new TiffPage(width, height, kind, 150, (y, row) => data.AsSpan(y * rowBytes, rowBytes).CopyTo(row));
    }

    /// <summary>A CMYK image of 40 × 24 pseudo-random pixels as the TIFF writer writes it, with a profile.</summary>
    private static byte[] A13Cmyk(int depth, bool alpha)
    {
        var rowBytes = 40 * (alpha ? 5 : 4) * depth / 8;
        var data = new byte[rowBytes * 24];
        new Random(depth + (alpha ? 1 : 0)).NextBytes(data);
        using var output = new MemoryStream();
        TiffEncoder.EncodeCmyk(40, 24, depth, alpha, (y, row) => data.AsSpan(y * rowBytes, rowBytes).CopyTo(row), [1, 2, 3, 4, 5], output);
        return output.ToArray();
    }

    private static PdfDictionary A13ImageDict(int width, int height, int bpc, PdfObject space) =>
        Dict(("Type", N("XObject")), ("Subtype", N("Image")), ("Width", PdfInteger.Of(width)), ("Height", PdfInteger.Of(height)),
            ("BitsPerComponent", PdfInteger.Of(bpc)), ("ColorSpace", space));

    /// <summary>„Bild speichern“ of the first image of the first page, with its drawn size, as the image info calls it.</summary>
    private static ExportedImage A13Export(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        var list = PageInterpreter.Build(doc, doc.Pages[0]);
        var item = list.Items.Span.ToArray().First(i => i.Kind == DisplayItemKind.Image);
        return ImageExport.Export(doc, list.Images[item.Image], ImageExport.DrawnSize(list.Matrices[item.Matrix]));
    }

    private static byte[] A13ExportTiff(byte[] pdf)
    {
        var exported = A13Export(pdf);
        Assert.Equal(ImageExportFormat.Tiff, exported.Format);
        return exported.Data;
    }

    private static byte[] A13Zlib(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true)) z.Write(data);
        return output.ToArray();
    }

    /// <summary>
    /// LZW data of literal codes only: a clear code, one code of 9 bits per byte, a clear code again after every 250 of them (so the code
    /// length stays 9 bits), the end code; packed from the most significant bit.
    /// </summary>
    private static byte[] A13LzwLiterals(byte[] data)
    {
        var codes = new List<int> { 256 };
        for (var i = 0; i < data.Length; i++)
        {
            if (i > 0 && i % 250 == 0) codes.Add(256);
            codes.Add(data[i]);
        }
        codes.Add(257);
        var output = new byte[(codes.Count * 9 + 7) / 8];
        for (var i = 0; i < codes.Count; i++)
            for (var b = 0; b < 9; b++)
                if ((codes[i] >> (8 - b) & 1) == 1)
                    output[(i * 9 + b) >> 3] |= (byte)(0x80 >> ((i * 9 + b) & 7));
        return output;
    }

    /// <summary>
    /// Horizontal differencing as TIFF 6.0, section 14 describes it: in each row, from right to left, each component minus the same component
    /// of the pixel to its left, modulo 2^bits — components of fewer than 8 bits taken apart and packed again, 16-bit ones as big-endian words.
    /// </summary>
    private static byte[] A13TiffDifference(byte[] samples, int columns, int colors, int bits)
    {
        var rowBytes = (columns * colors * bits + 7) / 8;
        var output = new byte[samples.Length];
        var count = columns * colors;
        for (var start = 0; start + rowBytes <= samples.Length; start += rowBytes)
        {
            var values = new int[count];
            for (var k = 0; k < count; k++) values[k] = A13Component(samples, start, k, bits);
            for (var k = count - 1; k >= colors; k--) values[k] = (values[k] - values[k - colors]) & ((1 << bits) - 1);
            for (var k = 0; k < count; k++)
            {
                if (bits == 16) BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(start + 2 * k), (ushort)values[k]);
                else
                {
                    var bit = k * bits;
                    output[start + (bit >> 3)] |= (byte)(values[k] << (8 - bits - (bit & 7)));
                }
            }
        }
        return output;
    }

    private static int A13Component(byte[] data, int start, int k, int bits)
    {
        if (bits == 16) return BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(start + 2 * k));
        var bit = k * bits;
        return data[start + (bit >> 3)] >> (8 - bits - (bit & 7)) & ((1 << bits) - 1);
    }
}
