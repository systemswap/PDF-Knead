using System.Buffers.Binary;
using System.Text;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters.Jpeg;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Core.Printing;
using PdfKnead.Core.Scanning;
using PdfKnead.Core.Scanning.Escl;
using PdfKnead.Rendering;
using Xunit;
using static PdfKnead.Tests.Pdf.TestPdf;

namespace PdfKnead.Tests.Pdf;

// M2, ITU-T T.871 (JFIF) and JFIF 1.02 (package e9): the JPEG files PDF-Knead writes through the encoder of the graphics library, the JFIF
// marker it reads, and the pixels of an inserted picture; each test is written from the sentences it names. The helpers of this file (the
// segments before the first scan, the JPEG files of every writing way) serve the packages e10 and e11 as well.
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers (e9; used by e10 and e11)

    /// <summary>The segments before the first scan: marker, offset of its X'FF' and length field Lp (0 for SOI and markers without one).</summary>
    private static List<(byte Marker, int At, int Length)> E9Segments(byte[] jpeg)
    {
        var list = new List<(byte, int, int)>();
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8) return list;
        for (var at = 2; at + 4 <= jpeg.Length && jpeg[at] == 0xFF;)
        {
            var marker = jpeg[at + 1];
            var length = jpeg[at + 2] << 8 | jpeg[at + 3];
            list.Add((marker, at, length));
            if (marker == 0xDA) break;
            at += 2 + length;
        }
        return list;
    }

    /// <summary>The frame header (SOFn) as segment, or null.</summary>
    private static (byte Marker, int At, int Length)? E9Frame(byte[] jpeg) =>
        E9Segments(jpeg).Where(s => s.Marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC)).Select(s => ((byte, int, int)?)s).FirstOrDefault();

    /// <summary>A segment: marker, length field and body.</summary>
    private static byte[] E9Segment(byte marker, params byte[] body) => [0xFF, marker, (byte)((body.Length + 2) >> 8), (byte)(body.Length + 2), .. body];

    /// <summary>
    /// A JPEG of the graphics library's encoder (the encoder every writing way of PDF-Knead uses): a smooth colour photo, or grey with one
    /// component.
    /// </summary>
    private static byte[] E9EncoderJpeg(int width, int height, int components, int quality = 90)
    {
        var samples = new byte[width * height * components];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                for (var c = 0; c < components; c++)
                    samples[(y * width + x) * components + c] = (byte)(128 + 90 * Math.Sin(x / (9.0 + 3 * c)) * Math.Cos(y / 7.0));
        return SkiaImageCodec.Instance.EncodeJpeg(width, height, components, samples, quality) ?? throw new InvalidOperationException("JPEG");
    }

    /// <summary>The raw data of every DCTDecode image of a document (images of the pages and of forms in them).</summary>
    private static List<byte[]> E9DctImages(PdfDocument doc)
    {
        var found = new List<byte[]>();
        var seen = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        void Walk(PdfDictionary? resources, int depth)
        {
            if (resources?.GetDictionary(PdfName.Get("XObject")) is not { } xobjects || depth > 8) return;
            foreach (var key in xobjects.Keys)
            {
                if (xobjects.Get(key) is not PdfStream stream || !seen.Add(stream)) continue;
                var filter = stream.Dictionary.Get(PdfName.Filter) switch
                {
                    PdfName n => n.Value,
                    PdfArray { Count: > 0 } a => (a.Get(a.Count - 1) as PdfName)?.Value,
                    _ => null,
                };
                if (filter == "DCTDecode") found.Add(doc.GetRawStreamData(stream));
                if (stream.Dictionary.GetName(PdfName.Subtype)?.Value == "Form") Walk(stream.Dictionary.GetDictionary(PdfName.Resources), depth + 1);
            }
        }
        foreach (var page in doc.Pages) Walk(page.Resources, 0);
        return found;
    }

    /// <summary>
    /// Two pages to draw: a colour photo with a line of text, and a grey photo with a line of text (the compact image PDF writes its
    /// background grey then).
    /// </summary>
    private static byte[] E9PagesToDraw()
    {
        var pdf = new TestPdf();
        var catalog = pdf.Add(Dict(("Type", N("Catalog"))));
        var pagesNode = pdf.Add(new PdfDictionary());
        var font = pdf.Add(Dict(("Type", N("Font")), ("Subtype", N("Type1")), ("BaseFont", N("Helvetica"))));
        var kids = new PdfArray();
        foreach (var components in new[] { 3, 1 })
        {
            const int w = 160, h = 120;
            var data = new byte[w * h * components];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    for (var c = 0; c < components; c++)
                        data[(y * w + x) * components + c] = (byte)(120 + 80 * Math.Sin(x / (11.0 + 4 * c)) * Math.Cos(y / 9.0));
            var image = pdf.Add(FlateStream(data, Dict(("Type", N("XObject")), ("Subtype", N("Image")), ("Width", PdfInteger.Of(w)), ("Height", PdfInteger.Of(h)),
                ("BitsPerComponent", PdfInteger.Of(8)), ("ColorSpace", N(components == 3 ? "DeviceRGB" : "DeviceGray")))));
            var content = pdf.Add(FlateStream(Encoding.ASCII.GetBytes("q 451 0 0 338 72 300 cm /Im Do Q BT /F1 28 Tf 72 720 Td (Probe der Seite) Tj ET")));
            kids.Add(Ref(pdf.Add(Dict(("Type", N("Page")), ("Parent", Ref(pagesNode)), ("Contents", Ref(content)), ("MediaBox", Box(0, 0, 595.28, 841.89)),
                ("Resources", Dict(("XObject", Dict(("Im", Ref(image)))), ("Font", Dict(("F1", Ref(font))))))))));
        }
        pdf.Replace(pagesNode, Dict(("Type", N("Pages")), ("Kids", kids), ("Count", PdfInteger.Of(kids.Count))));
        ((PdfDictionary)pdf.Get(catalog)).Set(PdfName.Pages, Ref(pagesNode));
        pdf.RootNumber = catalog;
        return pdf.Build();
    }

    /// <summary>A scanned page of the given channels: a smooth photo.</summary>
    private static ScannedImage E9Scan(int channels)
    {
        const int w = 200, h = 150;
        var pixels = new byte[w * h * channels];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                for (var c = 0; c < channels; c++)
                    pixels[(y * w + x) * channels + c] = (byte)(130 + 90 * Math.Sin(x / (13.0 + 2 * c)) * Math.Cos(y / 10.0));
        return new ScannedImage(w, h, channels, 150, pixels);
    }

    private static readonly Lazy<List<(string Way, byte[] Jpeg)>> E9Written = new(E9CollectWrittenJpegs);

    /// <summary>
    /// The JPEG files PDF-Knead writes, one or more per way: the compressor (colour and grey photo), cutting an image with a mask („Text und
    /// Bilder bearbeiten“), the cut parts that „Bereinigen“ with „Verdeckte Teile von Bildern“ and the crop of „Text und Bilder bearbeiten“
    /// write through their own entry points (<see cref="TeCutJpegs"/>), printing at low resolution, a page as image (flattening and
    /// redaction as image), the compact image PDF, export as image, scanning into a PDF and saving scans as images. Every one goes through
    /// the encoder of the graphics library.
    /// </summary>
    private static List<(string Way, byte[] Jpeg)> E9WrittenJpegs() => E9Written.Value;

    private static List<(string Way, byte[] Jpeg)> E9CollectWrittenJpegs()
    {
        var written = new List<(string, byte[])>();
        void FromPdf(string way, byte[] pdf)
        {
            using var doc = PdfDocument.Open(pdf);
            foreach (var jpeg in E9DctImages(doc)) written.Add((way, jpeg));
        }

        // the compressor: a photo larger than the target resolution becomes JPEG
        foreach (var components in new[] { 3, 1 })
        {
            var file = CompressionWriterTests.WithImage(1200, 800, components, (x, y, c) => (byte)(128 + 100 * Math.Sin(x / (37.0 + c * 5)) * Math.Cos(y / 23.0)), inches: 2);
            using var original = PdfDocument.Open(file);
            using var output = new MemoryStream();
            PdfWriter.Write(original, PageItem.From(original), output,
                new PdfSaveOptions { Compression = CompressionSettings.For(CompressionPreset.EBook), ImageCodec = SkiaImageCodec.Instance });
            FromPdf("Komprimieren", output.ToArray());
        }

        // cutting an image with a mask (the cut part is a new JPEG)
        using (var doc = PdfDocument.Open(TestPdf.Simple(pages: 1).Build()))
        {
            var mask = new PdfStream(Dict(("Type", N("XObject")), ("Subtype", N("Image")), ("Width", PdfInteger.Of(64)), ("Height", PdfInteger.Of(32)),
                ("BitsPerComponent", PdfInteger.Of(8)), ("ColorSpace", N("DeviceGray"))), Enumerable.Repeat((byte)255, 64 * 32).ToArray());
            var image = new PdfStream(Dict(("Type", N("XObject")), ("Subtype", N("Image")), ("Width", PdfInteger.Of(64)), ("Height", PdfInteger.Of(32)),
                ("BitsPerComponent", PdfInteger.Of(8)), ("ColorSpace", N("DeviceRGB")), ("Filter", N("DCTDecode")), ("SMask", mask)), E9EncoderJpeg(64, 32, 3));
            var cut = ImageCut.CutEncoded(doc, image, null, 0.5, 0, 1, 1, SkiaImageCodec.Instance, 90) ?? throw new InvalidOperationException("kein Ausschnitt");
            written.Add(("Ausschnitt (Text und Bilder bearbeiten)", cut.RawData!));
        }
        foreach (var (name, jpeg) in TeCutJpegs())
            written.Add((name.StartsWith("Bereinigen", StringComparison.Ordinal) ? "Bereinigen (verdeckter Teil)" : "Zuschneiden (Text und Bilder bearbeiten)", jpeg));

        var pages = E9PagesToDraw();
        using (var doc = PdfDocument.Open(pages))
        {
            // printing at low resolution: the sheets as images
            using (var print = PrintPages.Prepare(doc, PageItem.From(doc)))
            {
                var layout = PrintLayout.Arrange([print.Size(0), print.Size(1)], new PrintLayoutOptions { Scaling = PrintScaling.ActualSize, Margin = 0 });
                using var sheets = new PrintJobSheets(print, layout, [0, 1]);
                using var output = new MemoryStream();
                sheets.WriteRasterPdf([.. Enumerable.Range(0, sheets.SheetCount)], 72, output, CancellationToken.None);
                FromPdf("Drucken (niedrige Auflösung)", output.ToArray());
            }
            // a page as image: flattening as image and redaction as image write this
            using (var output = new MemoryStream())
            {
                RasterExport.Write(PageItem.From(doc), output, new RasterSettings(72));
                FromPdf("Seite als Bild (Flachlegen, Schwärzen)", output.ToArray());
            }
            using (var output = new MemoryStream())
            {
                RasterExport.Write(PageItem.From(doc), output, new RasterSettings(72, Compact: true));
                FromPdf("Seite als Bild, kompakt", output.ToArray());
            }
            // export as image
            var folder = Directory.CreateTempSubdirectory("pdf-knead-test-").FullName;
            try
            {
                foreach (var path in RasterExport.WriteImages(PageItem.From(doc), folder, "Seite", new PageImageSettings(PageImageFormat.Jpeg, Dpi: 72)))
                    written.Add(("Export als Bild", File.ReadAllBytes(path)));
                foreach (var path in PageImageWriter.Write(2, i => E9Scan(i == 0 ? 3 : 1), folder, "Scan", new PageImageSettings(PageImageFormat.Jpeg)))
                    written.Add(("Scannen (als Bild)", File.ReadAllBytes(path)));
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        // scanning into a PDF
        using (var scanned = ScanPdf.Build([E9Scan(3), E9Scan(1)]))
            foreach (var jpeg in E9DctImages(scanned))
                written.Add(("Scannen (PDF)", jpeg));
        return written;
    }

    /// <summary>The ways whose JPEG files are checked, so that a way that writes none cannot pass unnoticed.</summary>
    private static void E9AllWaysPresent(IEnumerable<string> ways)
    {
        string[] expected = ["Komprimieren", "Ausschnitt (Text und Bilder bearbeiten)", "Bereinigen (verdeckter Teil)", "Zuschneiden (Text und Bilder bearbeiten)",
            "Drucken (niedrige Auflösung)", "Seite als Bild (Flachlegen, Schwärzen)", "Seite als Bild, kompakt", "Export als Bild", "Scannen (als Bild)",
            "Scannen (PDF)"];
        Assert.Equal(expected.Order(), ways.Distinct().Order());
    }

    // ------------------------------------------------------------ ITU-T T.871, 5

    /// <summary>
    /// ITU-T T.871, 5, sentence 7 (with 10.1, sentences 2–61): a file of a conforming JFIF encoder is formatted as specified. The JPEG files of
    /// the graphics library's encoder, grey and colour: SOI, the JFIF APP0 segment right after it with Lp = 16 + 3 k, the identifier
    /// „JFIF“ with its null byte, the version X'0102', units 0, 1 or 2, both densities non-zero; the frame with one or three components
    /// named 1, 2, 3.
    /// </summary>
    [Fact]
    public void E9_GraphicsLibraryEncoder_FileFormattedAsJfifSpecifies()
    {
        var wrong = new List<string>();
        foreach (var components in new[] { 1, 3 })
        {
            var jpeg = E9EncoderJpeg(48, 32, components);
            var segments = E9Segments(jpeg);
            Assert.True(segments.Count > 1, "kein JPEG");
            var app0 = segments[0];
            if (app0.Marker != 0xE0 || !jpeg.AsSpan(6, 5).SequenceEqual("JFIF\0"u8))
            {
                wrong.Add($"{components} Komponenten: keine JFIF-Marke direkt nach SOI");
                continue;
            }
            var k = jpeg[18] * jpeg[19];
            if (app0.Length != 16 + 3 * k) wrong.Add($"{components} Komponenten: Lp {app0.Length} statt {16 + 3 * k}");
            if ((jpeg[11], jpeg[12]) != (1, 2)) wrong.Add($"{components} Komponenten: Version {jpeg[11]}.{jpeg[12]:00} statt 1.02");
            if (jpeg[13] > 2) wrong.Add($"{components} Komponenten: Einheit {jpeg[13]}");
            if (BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(14)) == 0 || BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(16)) == 0)
                wrong.Add($"{components} Komponenten: Dichte 0");
            var frame = E9Frame(jpeg) ?? throw new InvalidOperationException("kein Bildkopf");
            var nf = jpeg[frame.At + 9];
            if (nf != components) wrong.Add($"{components} Komponenten: Nf {nf}");
            for (var i = 0; i < nf; i++)
                if (jpeg[frame.At + 10 + 3 * i] != i + 1) wrong.Add($"{components} Komponenten: Kennung C{i + 1} = {jpeg[frame.At + 10 + 3 * i]}");
        }
        Assert.True(wrong.Count == 0, string.Join("; ", wrong));
    }

    // ------------------------------------------------------------ ITU-T T.871, 6.2

    /// <summary>
    /// ITU-T T.871, 6.2, sentences 1–3 and 6 (three components of a JFIF file are Y, Cb, Cr) against ISO 32000-2, 7.4.8, Table 13 (an Adobe
    /// marker decides, otherwise /ColorTransform): a foreign JPEG of three components with the JFIF marker right after SOI and also an Adobe
    /// marker with transform 0 — or with the JFIF marker alone and /ColorTransform 0 in the PDF — is read as RGB, the rule of the PDF; with
    /// the JFIF marker alone and no entry it is YCbCr. The image passes through saving unchanged.
    /// </summary>
    [Fact]
    public void E9_JfifWithAdobeTransformZero_ThreeComponentsReadAsRgbAndPassedOn()
    {
        int[] values = [200, 60, 90];
        byte[] jfif = E9Segment(0xE0, [.. "JFIF\0"u8, 1, 2, 0, 0, 1, 0, 1, 0, 0]);
        var withAdobe = TestJpegWriter.Baseline(8, 8, [.. values.Select((v, i) => E9FlatComponent(i + 1, v))], E9FlatQuant, withTables: true, adobe: 0);
        var plain = TestJpegWriter.Baseline(8, 8, [.. values.Select((v, i) => E9FlatComponent(i + 1, v))], E9FlatQuant, withTables: true);
        byte[] jfifAndAdobe = [0xFF, 0xD8, .. jfif, .. withAdobe.AsSpan(2)];
        byte[] jfifOnly = [0xFF, 0xD8, .. jfif, .. plain.AsSpan(2)];
        Assert.Equal(0xE0, jfifAndAdobe[3]);
        Assert.Equal(0xEE, jfifAndAdobe[2 + jfif.Length + 1]);

        void Rgb(JpegImage image)
        {
            Assert.False(image.Damaged);
            for (var p = 0; p < 64; p++)
                for (var c = 0; c < 3; c++)
                    Assert.InRange(image.Samples[p * 3 + c], values[c] - 1, values[c] + 1);
        }
        Rgb(JpegDecoder.Decode(jfifAndAdobe));
        Rgb(JpegDecoder.Decode(jfifAndAdobe, new JpegOptions(ColorTransform: 1)));   // the marker decides before the entry
        Rgb(JpegDecoder.Decode(jfifOnly, new JpegOptions(ColorTransform: 0)));
        // without marker and entry: YCbCr (Y 200, Cb 60, Cr 90 give a red far below 200)
        Assert.True(JpegDecoder.Decode(jfifOnly).Samples[0] < 160);

        // the foreign image is taken over as it is
        var image = ImageInfoTests.JpegImage(jfifAndAdobe, 8, 8);
        using var saved = DocumentStructureNormTests.Saved(ImageInfoTests.OnePage("q 80 0 0 80 100 100 cm /Im Do Q", ("Im", image)));
        Assert.Equal(jfifAndAdobe, Assert.Single(E9DctImages(saved)));
    }

    private static readonly byte[][] E9FlatQuant = [[.. Enumerable.Repeat((byte)8, 64)]];

    /// <summary>A component of one 8 × 8 block whose samples are all <paramref name="value"/> (DC only: DC × 8 / 8 + 128).</summary>
    private static TestJpegWriter.Component E9FlatComponent(int id, int value)
    {
        var zz = new short[64];
        zz[0] = (short)(value - 128);
        return new TestJpegWriter.Component(id, 1, 1, 0, 0, 0, [[zz]]);
    }

    // ------------------------------------------------------------ ITU-T T.871, 7; JFIF 1.02, 3

    /// <summary>
    /// ITU-T T.871, 7, sentence 12 (Y, Cb and Cr clamped to 0–255) and JFIF 1.02, 3, sentences 1–4 (clamped to 255 at their maximum): pure
    /// blue (0, 0, 255) gives Cb = 255.5 and pure red (255, 0, 0) Cr = 255.5 by the relations of clause 7. Through the encoder of the
    /// graphics library the stored Cb resp. Cr stands at 255 (read without the colour transform), not wrapped round, and the image reads back
    /// with blue resp. red 255 ± 1.
    /// </summary>
    [Fact]
    public void E9_GraphicsLibraryEncoder_ClampsCbAndCrOfPureBlueAndRed()
    {
        foreach (var (rgb, channel) in new[] { (((byte)0, (byte)0, (byte)255), 2), (((byte)255, (byte)0, (byte)0), 0) })
        {
            var samples = new byte[16 * 16 * 3];
            for (var p = 0; p < 256; p++) (samples[p * 3], samples[p * 3 + 1], samples[p * 3 + 2]) = (rgb.Item1, rgb.Item2, rgb.Item3);
            var jpeg = SkiaImageCodec.Instance.EncodeJpeg(16, 16, 3, samples, 98)!;
            // without the colour transform the decoder gives Y, Cb, Cr as stored: Cb (index 1) for blue, Cr (index 2) for red
            var stored = JpegDecoder.Decode(jpeg, new JpegOptions(ColorTransform: 0));
            var read = JpegDecoder.Decode(jpeg);
            Assert.False(stored.Damaged || read.Damaged);
            for (var p = 0; p < 256; p++)
            {
                Assert.InRange(stored.Samples[p * 3 + (channel == 2 ? 1 : 2)], 253, 255);
                Assert.InRange(read.Samples[p * 3 + channel], 254, 255);
            }
        }
    }

    // ------------------------------------------------------------ ITU-T T.871, 8; JFIF 1.02, 4

    /// <summary>
    /// ITU-T T.871, 8, sentences 5–6 and JFIF 1.02, 4, sentences 1–4: an image file stored bottom-up has its lines inverted before it is
    /// encoded as JFIF. A BMP file of 16 × 16 pixels stored bottom-up (positive height), red in its upper half as the picture is meant, blue in
    /// its lower one, is read through „Bild einfügen“ and encoded as JPEG with the encoder of the graphics library: the first image line of the
    /// JPEG is red, the last blue.
    /// </summary>
    [Fact]
    public void E9_BottomUpBitmap_InsertedAndSavedAsJpeg_FirstLineOnTop()
    {
        const int size = 16;
        var rowBytes = size * 3;
        var bmp = new byte[54 + rowBytes * size];
        "BM"u8.CopyTo(bmp);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), size);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), size);   // positive: the first stored row is the bottom one
        BinaryPrimitives.WriteInt16LittleEndian(bmp.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bmp.AsSpan(28), 24);
        for (var stored = 0; stored < size; stored++)
        {
            var top = size - 1 - stored;                   // the line of the picture this stored row is
            var red = top < size / 2;
            for (var x = 0; x < size; x++)
                (bmp[54 + stored * rowBytes + x * 3], bmp[54 + stored * rowBytes + x * 3 + 1], bmp[54 + stored * rowBytes + x * 3 + 2]) =
                    red ? ((byte)0, (byte)0, (byte)255) : ((byte)255, (byte)0, (byte)0);   // B, G, R
        }
        var path = TestFiles.Write(bmp, "unten-nach-oben.bmp");
        try
        {
            var loaded = Services.ImageLoader.Load(path, Services.ImageLoader.MaxPictureSide);
            Assert.NotNull(loaded);
            var jpeg = SkiaImageCodec.Instance.EncodeJpeg(loaded.Width, loaded.Height, 4, loaded.Pixels, 95)!;
            var image = JpegDecoder.Decode(jpeg);
            Assert.Equal((size, size, 3), (image.Width, image.Height, image.Channels));
            int Red(int y) => image.Samples[(y * size + size / 2) * 3];
            int Blue(int y) => image.Samples[(y * size + size / 2) * 3 + 2];
            Assert.True(Red(0) > 200 && Blue(0) < 60, $"erste Zeile R {Red(0)} B {Blue(0)}");
            Assert.True(Blue(size - 1) > 200 && Red(size - 1) < 60, $"letzte Zeile R {Red(size - 1)} B {Blue(size - 1)}");
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    // ------------------------------------------------------------ ITU-T T.871, 10.1; JFIF 1.02, 6 and 11

    /// <summary>
    /// ITU-T T.871, 10.1, sentence 23 (files encoded according to the Recommendation use the version X'0102') and JFIF 1.02, 6, sentences
    /// 5–14 (the JFIF fields; the identifier of zero parity): the JPEG of the graphics library's encoder — what the compressor and the image
    /// export write — and the file of „Export als Bild“, whose existing JFIF marker gets the density of the page, have bytes 11 and 12 of
    /// 1 and 2, Lp 16 and the identifier „JFIF“ with its null byte, bit 7 of every byte 0.
    /// </summary>
    [Fact]
    public void E9_JfifVersion_IsOneZeroTwo_InTheEncoderAndTheImageExport()
    {
        var encoder = E9EncoderJpeg(40, 30, 3);
        var exported = PageImageFiles.WithJpegDensity(E9EncoderJpeg(40, 30, 3), 150);
        var wrong = new List<string>();
        foreach (var (way, jpeg) in new[] { ("Kodierer", encoder), ("Export als Bild", exported) })
        {
            Assert.True(jpeg.AsSpan(0, 4).SequenceEqual((byte[])[0xFF, 0xD8, 0xFF, 0xE0]) && jpeg.AsSpan(6, 5).SequenceEqual("JFIF\0"u8), $"{way}: keine JFIF-Marke");
            Assert.Equal(16, jpeg[4] << 8 | jpeg[5]);
            Assert.All(jpeg[6..11], b => Assert.Equal(0, b & 0x80));
            if ((jpeg[11], jpeg[12]) != (1, 2)) wrong.Add($"{way}: Version {jpeg[11]}.{jpeg[12]:00}");
        }
        Assert.True(wrong.Count == 0, "Version nicht 1.02: " + string.Join("; ", wrong));
    }

    /// <summary>
    /// ITU-T T.871, 10.1, sentence 23 on every way that writes JPEG: the version of the JFIF marker is X'0102' in every JPEG file PDF-Knead
    /// writes — compressing, cutting an image („Text und Bilder bearbeiten“, also through its crop), the cut parts of „Bereinigen“,
    /// printing at low resolution, flattening and redaction as image, the compact image PDF, export as image, scanning into a PDF and saving
    /// scans as images.
    /// </summary>
    [Fact]
    public void E9_JfifVersion_IsOneZeroTwo_OnEveryWritingWay()
    {
        var written = E9WrittenJpegs();
        E9AllWaysPresent(written.Select(w => w.Way));
        var wrong = written.Where(w => w.Jpeg.Length < 13 || !w.Jpeg.AsSpan(6, 5).SequenceEqual("JFIF\0"u8) || (w.Jpeg[11], w.Jpeg[12]) != (1, 2))
            .Select(w => w.Jpeg.Length >= 13 ? $"{w.Way}: {w.Jpeg[11]}.{w.Jpeg[12]:00}" : w.Way).Distinct().ToList();
        Assert.True(wrong.Count == 0, "Version nicht 1.02: " + string.Join("; ", wrong));
    }

    /// <summary>
    /// ITU-T T.871, 10.1, sentences 35 and 39 (Hdensity and Vdensity non-zero) and JFIF 1.02, 11, sentence 5 (always non-zero) for a foreign
    /// file that breaks them: a JFIF marker with the density 0 in inch, centimetre and without units gives no resolution — the image info
    /// names none, the scanner takes the resolution it asked for, the image export writes the one of the page —, and nothing divides by 0.
    /// </summary>
    [Fact]
    public void E9_JfifDensityZero_GivesNoResolution()
    {
        foreach (var units in new byte[] { 0, 1, 2 })
        {
            var jpeg = E9EncoderJpeg(40, 30, 3);
            jpeg[13] = units;
            jpeg.AsSpan(14, 4).Clear();
            Assert.Null(ImageMetadata.FromJpeg(jpeg)!.StoredDpi);
            Assert.Equal(200, EsclImage.Decode(jpeg, "image/jpeg", 200).Dpi);
            var written = PageImageFiles.WithJpegDensity((byte[])jpeg.Clone(), 300);
            Assert.Equal((1, 300, 300), (written[13], BinaryPrimitives.ReadUInt16BigEndian(written.AsSpan(14)), BinaryPrimitives.ReadUInt16BigEndian(written.AsSpan(16))));
        }
    }

    /// <summary>
    /// ITU-T T.871, 10.1, sentences 35 and 39 for the writer: Hdensity and Vdensity in the JFIF marker of the graphics library's encoder are
    /// not 0, grey and colour.
    /// </summary>
    [Fact]
    public void E9_EncoderJfifDensity_NotZero()
    {
        foreach (var components in new[] { 1, 3 })
        {
            var jpeg = E9EncoderJpeg(24, 16, components);
            Assert.True(jpeg.AsSpan(6, 5).SequenceEqual("JFIF\0"u8));
            Assert.NotEqual(0, BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(14)));
            Assert.NotEqual(0, BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(16)));
        }
    }

    /// <summary>
    /// ITU-T T.871, 10.1, sentences 35 and 39 on every way that writes JPEG: every JPEG file PDF-Knead writes has a JFIF marker whose
    /// densities are not 0 (the ways of <see cref="E9_JfifVersion_IsOneZeroTwo_OnEveryWritingWay"/>).
    /// </summary>
    [Fact]
    public void E9_JfifDensity_NotZero_OnEveryWritingWay()
    {
        var written = E9WrittenJpegs();
        E9AllWaysPresent(written.Select(w => w.Way));
        var wrong = written.Where(w => w.Jpeg.Length < 18 || !w.Jpeg.AsSpan(6, 5).SequenceEqual("JFIF\0"u8) ||
                                       BinaryPrimitives.ReadUInt16BigEndian(w.Jpeg.AsSpan(14)) == 0 || BinaryPrimitives.ReadUInt16BigEndian(w.Jpeg.AsSpan(16)) == 0)
            .Select(w => w.Way).Distinct().ToList();
        Assert.True(wrong.Count == 0, "Dichte 0 oder keine JFIF-Marke: " + string.Join("; ", wrong));
    }

    /// <summary>
    /// ITU-T T.871, 10.1, sentences 15–22 and 24–34 (units 0: the densities give only the pixel aspect ratio, width : height = Vdensity :
    /// Hdensity), JFIF 1.02, 6, sentences 15–23 and 11, sentences 3–5: a JPEG of 32 × 16 pixels whose JFIF marker has units 0, Hdensity 2
    /// and Vdensity 1 has pixels twice as high as wide — the picture is square. Read through „Bild einfügen“ (and „Bild ersetzen“, which
    /// loads the file the same way), the image keeps that shape: its width and height are in the ratio 1 : 1.
    /// </summary>
    [Fact]
    public void E9_PixelAspectRatioOfJfif_KeptWhenInsertingAnImage()
    {
        var jpeg = E9EncoderJpeg(32, 16, 3, 95);
        Assert.True(jpeg.AsSpan(6, 5).SequenceEqual("JFIF\0"u8));
        jpeg[13] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(14), 2);
        BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(16), 1);
        var path = TestFiles.Write(jpeg, "pixel-hoch.jpg");
        try
        {
            var loaded = Services.ImageLoader.Load(path, Services.ImageLoader.MaxPictureSide);
            Assert.NotNull(loaded);
            var ratio = (double)loaded.Width / loaded.Height;
            Assert.True(Math.Abs(ratio - 1) < 0.07, $"geladen {loaded.Width} × {loaded.Height}, Seitenverhältnis {ratio:0.00} statt 1");
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    /// <summary>
    /// ITU-T T.871, 10.1, sentences 51–61 and JFIF 1.02, 6, sentences 24–32 (Nf 1 or 3; C1 = 1 for Y, with three components C2 = 2 for Cb and
    /// C3 = 3 for Cr): the frame header of the graphics library's encoder names one component 1, and three components 1, 2, 3.
    /// </summary>
    [Fact]
    public void E9_EncoderComponentIdentifiers_OneTwoThree()
    {
        foreach (var components in new[] { 1, 3 })
        {
            var jpeg = E9EncoderJpeg(24, 16, components);
            var frame = E9Frame(jpeg) ?? throw new InvalidOperationException("kein Bildkopf");
            Assert.Equal(components, jpeg[frame.At + 9]);
            Assert.Equal(Enumerable.Range(1, components), Enumerable.Range(0, components).Select(i => (int)jpeg[frame.At + 10 + 3 * i]));
        }
    }

    /// <summary>
    /// JFIF 1.02, 6, sentences 5–14 for a foreign file: a JPEG whose JFIF marker has the version 1.01 and a preview of 2 × 1 pixels.
    /// „Bereinigen: Metadaten“ keeps the marker right after SOI with its version and its fields and without the preview (Lp 16, Xthumbnail
    /// and Ythumbnail 0); noting a resolution changes the density and keeps the version.
    /// </summary>
    [Fact]
    public void E9_ForeignJfifMarker_PassedOnWithItsVersion()
    {
        var bare = E9EncoderJpeg(24, 16, 3);
        var rest = bare.AsSpan(2 + 2 + 16).ToArray();   // after SOI and the encoder's own JFIF segment
        byte[] jfif = E9Segment(0xE0, [.. "JFIF\0"u8, 1, 1, 1, 0, 72, 0, 72, 2, 1, 10, 20, 30, 40, 50, 60]);
        byte[] foreign = [0xFF, 0xD8, .. jfif, .. rest];

        var cleaned = ObjectMetadata.Jpeg(foreign);
        Assert.NotNull(cleaned);
        Assert.True(cleaned.AsSpan(2, 2).SequenceEqual((byte[])[0xFF, 0xE0]) && cleaned.AsSpan(6, 5).SequenceEqual("JFIF\0"u8));
        Assert.Equal(16, cleaned[4] << 8 | cleaned[5]);
        Assert.Equal((1, 1, 1, 72, 72, 0, 0), (cleaned[11], cleaned[12], cleaned[13], cleaned[14] << 8 | cleaned[15], cleaned[16] << 8 | cleaned[17], cleaned[18], cleaned[19]));
        Assert.Equal(rest, cleaned[20..]);

        var noted = PageImageFiles.WithJpegDensity((byte[])foreign.Clone(), 300);
        Assert.Equal((1, 1, 1, 300, 300), (noted[11], noted[12], noted[13], noted[14] << 8 | noted[15], noted[16] << 8 | noted[17]));
        Assert.False(JpegDecoder.Decode(cleaned).Damaged);
    }

    /// <summary>
    /// ITU-T T.871, 6.2, sentence 6 (three components of a JFIF file are Y, Cb, Cr) against ISO 32000-2, 7.4.8, Table 13 (in a PDF the Adobe
    /// marker in the data decides): a JPEG of the encoder with its JFIF marker and an Adobe marker of transform 0 behind it, in a PDF as
    /// DeviceRGB, is shown as RGB. „Bild speichern“ writes the file so that it says the same outside PDF: the JFIF marker becomes another
    /// application marker (APP15), the Adobe marker and the image data stay.
    /// </summary>
    [Fact]
    public void E9_JfifMarkerBesideAnAdobeMarkerOfTransformZero_RenamedOnExport()
    {
        var encoder = E9EncoderJpeg(24, 16, 3);
        var jfifEnd = 4 + (encoder[4] << 8 | encoder[5]);
        byte[] adobe = [0xFF, 0xEE, 0x00, 0x0E, .. "Adobe"u8, 0x00, 0x64, 0x00, 0x00, 0x00, 0x00, 0];
        byte[] jpeg = [.. encoder.AsSpan(0, jfifEnd), .. adobe, .. encoder.AsSpan(jfifEnd)];
        using var doc = PdfDocument.Open(E11Page(jpeg, 24, 16, "DeviceRGB"));
        var exported = ImageExport.Export(doc, E11Source(doc));
        Assert.Equal(ImageExportFormat.Jpeg, exported.Format);
        var segments = E9Segments(exported.Data);
        Assert.Equal(0xEF, segments[0].Marker);
        Assert.DoesNotContain(segments, s => s.Marker == 0xE0 && exported.Data.AsSpan(s.At + 4, 5).SequenceEqual("JFIF\0"u8));
        Assert.Equal([.. jpeg.AsSpan(0, 3), .. jpeg.AsSpan(4)], [.. exported.Data.AsSpan(0, 3), .. exported.Data.AsSpan(4)]);
        Assert.Equal(JpegDecoder.Decode(jpeg).Samples, JpegDecoder.Decode(exported.Data).Samples);
    }

    /// <summary>
    /// ITU-T T.871, 10.1, sentences 10–14 (Lp counts the segment: 16 bytes and three per thumbnail pixel): a JPEG whose JFIF marker right after
    /// SOI is only 9 bytes long (identifier and version, no density). Noting a resolution writes a whole JFIF marker in its place — version
    /// 1.02, units 1, 300 × 300 — and leaves the segments behind it as they were; the image decodes as before.
    /// </summary>
    [Fact]
    public void E9_ShortJfifMarker_ReplacedWhenTheResolutionIsNoted()
    {
        var encoder = E9EncoderJpeg(24, 16, 3);
        var rest = encoder.AsSpan(4 + (encoder[4] << 8 | encoder[5])).ToArray();
        byte[] jpeg = [0xFF, 0xD8, .. E9Segment(0xE0, [.. "JFIF\0"u8, 1, 1]), .. rest];
        var noted = PageImageFiles.WithJpegDensity((byte[])jpeg.Clone(), 300);
        Assert.True(noted.AsSpan(0, 4).SequenceEqual((byte[])[0xFF, 0xD8, 0xFF, 0xE0]) && noted.AsSpan(6, 5).SequenceEqual("JFIF\0"u8));
        Assert.Equal((16, 1, 2, 1, 300, 300), (noted[4] << 8 | noted[5], noted[11], noted[12], noted[13], noted[14] << 8 | noted[15], noted[16] << 8 | noted[17]));
        Assert.Equal(rest, noted[20..]);
        Assert.Equal(JpegDecoder.Decode(jpeg).Samples, JpegDecoder.Decode(noted).Samples);
    }
}
