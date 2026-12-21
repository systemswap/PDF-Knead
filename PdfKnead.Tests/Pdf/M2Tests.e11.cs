using System.Buffers.Binary;
using System.IO.Compression;
using PdfKnead.Core.Fonts;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters.Jpeg;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Graphics.Icc;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Core.Scanning.Escl;
using Xunit;
using static PdfKnead.Tests.Pdf.TestPdf;
using W = PdfKnead.Tests.Pdf.TestJpegWriter;

namespace PdfKnead.Tests.Pdf;

// M2, ITU-T T.872 and Adobe TN 5116, sections 18 and 20 (package e11): the decoders of every way reading conforming and tolerated JPEG
// files, the raster images PDF-Knead writes, the colour encoding of an exported JPEG, the colour profile in APP2, the Adobe marker and the
// place of the JFIF marker; each test is written from the sentences it names.
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers (e11)

    /// <summary>A one-page document with the JPEG as image XObject „Im“ of 8 bits.</summary>
    private static byte[] E11Page(byte[] jpeg, int width, int height, string space, PdfArray? decode = null, PdfDictionary? parms = null)
    {
        var dict = Dict(("Type", N("XObject")), ("Subtype", N("Image")), ("Width", PdfInteger.Of(width)), ("Height", PdfInteger.Of(height)),
            ("BitsPerComponent", PdfInteger.Of(8)), ("ColorSpace", N(space)), ("Filter", N("DCTDecode")));
        if (decode is not null) dict.Set(PdfName.Get("Decode"), decode);
        if (parms is not null) dict.Set(PdfName.DecodeParms, parms);
        return ImageInfoTests.OnePage($"q {width * 4} 0 0 {height * 4} 100 100 cm /Im Do Q", ("Im", new PdfStream(dict, jpeg)));
    }

    /// <summary>The image of the first page as the display list holds it.</summary>
    private static ImageSource E11Source(PdfDocument doc)
    {
        var list = PageInterpreter.Build(doc, doc.Pages[0]);
        var item = list.Items.Span.ToArray().First(i => i.Kind == DisplayItemKind.Image);
        return list.Images[item.Image];
    }

    /// <summary>
    /// The samples (one or three per pixel) the ways that decode JPEG with the own decoder get from <paramref name="jpeg"/>: the display (and
    /// every way that draws a page through it — printing, export, flattening, compressing, text recognition, codes, PDF/A), redaction, the
    /// colour glyphs of a font and the scanner's image intake.
    /// </summary>
    private static List<(string Way, byte[]? Samples)> E11DecodingWays(byte[] jpeg, int width, int height, int components)
    {
        var ways = new List<(string, byte[]?)>();
        using (var doc = PdfDocument.Open(E11Page(jpeg, width, height, components == 1 ? "DeviceGray" : "DeviceRGB")))
        {
            var shown = PdfImageDecoder.Decode(E11Source(doc), doc);
            byte[]? samples = null;
            if (shown is not null)
            {
                var rgba = shown.Rgba;
                samples = new byte[width * height * components];
                for (var p = 0; p < width * height; p++)
                    for (var c = 0; c < components; c++)
                        samples[p * components + c] = rgba[p * 4 + c];
            }
            ways.Add(("Anzeigen", samples));
            var stream = (PdfStream)doc.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im"))!;
            ways.Add(("Schwärzen", ImageBlanker.Jpeg(stream, doc.DecodeStream(stream), components)?.Samples));
        }
        var glyph = ColorGlyphs.Jpeg(jpeg);
        byte[]? glyphSamples = null;
        if (glyph is not null)
        {
            glyphSamples = new byte[width * height * components];
            for (var p = 0; p < width * height; p++)
                for (var c = 0; c < components; c++)
                    glyphSamples[p * components + c] = glyph.Pixels[p * 4 + c];
        }
        ways.Add(("Farbzeichen", glyphSamples));
        byte[]? scanned;
        try
        {
            scanned = EsclImage.Decode(jpeg, "image/jpeg", 300).Pixels;
        }
        catch (Core.Scanning.ScanException)
        {
            scanned = null;
        }
        ways.Add(("Scannen", scanned));
        return ways;
    }

    /// <summary>Every way gets <paramref name="expected"/> within one step.</summary>
    private static void E11AssertWays(List<(string Way, byte[]? Samples)> ways, byte[] expected, string what)
    {
        foreach (var (way, samples) in ways)
        {
            Assert.True(samples is not null, $"{what}, {way}: nicht gelesen");
            Assert.Equal(expected.Length, samples.Length);
            var worst = 0;
            for (var i = 0; i < expected.Length; i++) worst = Math.Max(worst, Math.Abs(expected[i] - samples[i]));
            Assert.True(worst <= 1, $"{what}, {way}: Abweichung bis {worst}");
        }
    }

    /// <summary>A JPEG with the Adobe marker <paramref name="body"/> (APP14) right after SOI.</summary>
    private static byte[] E11WithApp14(byte[] jpeg, byte[] body) => [0xFF, 0xD8, .. E9Segment(0xEE, body), .. jpeg.AsSpan(2)];

    // ------------------------------------------------------------ ITU-T T.872, 5

    /// <summary>
    /// ITU-T T.872, 5, sentence 4 (a conforming decoder reports no error for a conforming file): a JPEG as a scanner sends it — JFIF,
    /// three components, Cb and Cr halved in both directions (4:2:0) — taken in by the scanning: the page has the size of the frame, three
    /// channels and exactly the samples of the own decoder; nothing is reported as damaged.
    /// </summary>
    [Fact]
    public void E11_ScannerJpeg_TakenWithTheDecodersSamples()
    {
        var jpeg = E9EncoderJpeg(64, 48, 3);
        Assert.True(jpeg.AsSpan(6, 5).SequenceEqual("JFIF\0"u8));
        var frame = E9Frame(jpeg) ?? throw new InvalidOperationException("kein Bildkopf");
        Assert.Equal((3, 0x22, 0x11, 0x11), (jpeg[frame.At + 9], jpeg[frame.At + 11], jpeg[frame.At + 14], jpeg[frame.At + 17]));
        var decoded = JpegDecoder.Decode(jpeg);
        Assert.False(decoded.Damaged);
        var page = EsclImage.Decode(jpeg, "image/jpeg", 300);
        Assert.Equal((64, 48, 3), (page.Width, page.Height, page.Channels));
        Assert.Equal(decoded.Samples, page.Pixels);
    }

    /// <summary>
    /// ITU-T T.872, 5, sentence 4 on every way that decodes JPEG with the own decoder: the scanner's JPEG (JFIF, 4:2:0) and a grey JPEG of one
    /// component are read without error by the display (and the ways drawing through it), redaction, the colour glyphs of a font and the
    /// scanner's image intake, each with the samples of the decoder.
    /// </summary>
    [Fact]
    public void E11_ConformingJpeg_ReadWithoutErrorOnEveryDecodingWay()
    {
        foreach (var components in new[] { 3, 1 })
        {
            var jpeg = E9EncoderJpeg(64, 48, components);
            var decoded = JpegDecoder.Decode(jpeg);
            Assert.False(decoded.Damaged);
            E11AssertWays(E11DecodingWays(jpeg, 64, 48, components), decoded.Samples, $"{components} Komponenten");
        }
    }

    /// <summary>
    /// ITU-T T.872, 5, sentence 6 (the files of a conforming encoder are formatted as specified; 6.4: SOF0 … with 8-bit samples and one, three
    /// or four components) for the page images of the raster ways: a sheet printed at low resolution, a page written as image (flattening
    /// and redaction as image) and the compact image PDF (colour and grey background) have a baseline frame header (SOF0), 8 bits, one or
    /// three components, a height above 0 in the frame header and no DNL segment.
    /// </summary>
    [Fact]
    public void E11_RasterPageImages_BaselineEightBitsWithHeightAndNoDnl()
    {
        string[] ways = ["Drucken (niedrige Auflösung)", "Seite als Bild (Flachlegen, Schwärzen)", "Seite als Bild, kompakt"];
        var written = E9WrittenJpegs().Where(w => ways.Contains(w.Way)).ToList();
        Assert.Equal(ways.Order(), written.Select(w => w.Way).Distinct().Order());
        var counts = new HashSet<int>();
        foreach (var (way, jpeg) in written)
        {
            var frame = E9Frame(jpeg) ?? throw new InvalidOperationException($"{way}: kein Bildkopf");
            Assert.True(frame.Marker == 0xC0, $"{way}: SOF{frame.Marker - 0xC0}");
            Assert.True(jpeg[frame.At + 4] == 8, $"{way}: {jpeg[frame.At + 4]} Bit");
            Assert.True(jpeg[frame.At + 9] is 1 or 3, $"{way}: {jpeg[frame.At + 9]} Komponenten");
            counts.Add(jpeg[frame.At + 9]);
            Assert.True((jpeg[frame.At + 5] << 8 | jpeg[frame.At + 6]) > 0, $"{way}: Höhe 0 im Bildkopf");
            var scan = E9Segments(jpeg).Last().At;
            for (var i = scan; i + 1 < jpeg.Length; i++)
                Assert.False(jpeg[i] == 0xFF && jpeg[i + 1] == 0xDC, $"{way}: DNL");
        }
        Assert.Equal([1, 3], counts.Order());
    }

    // ------------------------------------------------------------ ITU-T T.872, 6.1

    /// <summary>The ink (CMYK) or grey value per sample as ITU-T T.872, 6.1 and 6.5.3 read a JPEG file without other information.</summary>
    private static (int Components, byte[] Values) E11AsT872(byte[] jpeg)
    {
        var image = JpegDecoder.Decode(jpeg);
        var adobe = E9Segments(jpeg).Where(s => s.Marker == 0xEE && s.Length >= 14 && jpeg.AsSpan(s.At + 4, 5).SequenceEqual("Adobe"u8))
            .Select(s => (int?)jpeg[s.At + 15]).FirstOrDefault();
        var values = (byte[])image.Samples.Clone();
        // four components: CMYK with (0, 0, 0, 0) white; with an APP14 marker of transform 0 all four complemented, of transform 2 YCCK (the
        // decoder gives the complemented CMYK then)
        if (image.Channels == 4 && adobe is 0 or 2)
            for (var i = 0; i < values.Length; i++) values[i] = (byte)(255 - values[i]);
        return (image.Channels, values);
    }

    /// <summary>A CMYK TIFF as the image export writes it (big-endian, chunky, 8 bits, Deflate with horizontal differencing): the ink values.</summary>
    private static byte[] E11TiffInk(byte[] tiff)
    {
        uint U32(int at) => BinaryPrimitives.ReadUInt32BigEndian(tiff.AsSpan(at));
        int U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(tiff.AsSpan(at));
        var ifd = (int)U32(4);
        var tags = new Dictionary<int, uint[]>();
        for (var i = 0; i < U16(ifd); i++)
        {
            var e = ifd + 2 + i * 12;
            var (tag, type, n) = (U16(e), U16(e + 2), (int)U32(e + 4));
            if (type is not (3 or 4)) continue;   // only SHORT and LONG are read here (resolution, profile and text are not needed)
            var size = type == 3 ? 2 : 4;
            var at = size * n <= 4 ? e + 8 : (int)U32(e + 8);
            tags[tag] = [.. Enumerable.Range(0, n).Select(k => type == 3 ? (uint)U16(at + 2 * k) : U32(at + 4 * k))];
        }
        var (w, channels) = ((int)tags[256][0], (int)tags[277][0]);
        Assert.Equal(8u, tags[259][0]);
        using var all = new MemoryStream();
        foreach (var (offset, length) in tags[273].Zip(tags[279]))
        {
            using var z = new ZLibStream(new MemoryStream(tiff, (int)offset, (int)length), CompressionMode.Decompress);
            z.CopyTo(all);
        }
        var data = all.ToArray();
        if (tags.TryGetValue(317, out var predictor) && predictor[0] == 2)
            for (var row = 0; row < data.Length; row += w * channels)
                for (var x = channels; x < w * channels; x++) data[row + x] += data[row + x - channels];
        return channels == 4 ? data : [.. data.Where((_, i) => i % channels < 4)];
    }

    /// <summary>
    /// ITU-T T.872, 6.1, sentences 2–6: without other information one component is grey with 0 black, four components are CMYK with
    /// (0, 0, 0, 0) white, unless an APP14 marker says CMYK with all four values complemented (6.5.3). In a PDF the file is the container:
    /// /Decode and the colour space give the meaning. „Bild speichern“ takes the JPEG out of that container — the file it writes must be read
    /// outside PDF as the PDF shows the image. Three images: one component with /Decode [1 0], four components without APP14 and with
    /// /Decode [1 0 1 0 1 0 1 0], four components with APP14 transform 0 and the ordinary /Decode. The grey or ink values of the written
    /// file, read as clause 6.1 says (a PNG or TIFF as such), equal those of the PDF.
    /// </summary>
    [Fact]
    public void E11_ImageExportOfJpeg_ReadOutsidePdfAsThePdfShowsIt()
    {
        int[] cmyk = [30, 180, 90, 60];
        var cases = new (string Name, byte[] Jpeg, string Space, PdfArray? Decode)[]
        {
            ("eine Komponente, /Decode [1 0]", TestJpegWriter.Baseline(8, 8, [E9FlatComponent(1, 60)], E9FlatQuant, withTables: true), "DeviceGray", Box(1, 0)),
            ("vier Komponenten ohne APP14, /Decode umgekehrt", TestJpegWriter.Baseline(8, 8, [.. cmyk.Select((v, i) => E9FlatComponent(i + 1, v))], E9FlatQuant, withTables: true),
                "DeviceCMYK", Box(1, 0, 1, 0, 1, 0, 1, 0)),
            ("vier Komponenten, APP14 Transform 0, /Decode gewöhnlich", TestJpegWriter.Baseline(8, 8, [.. cmyk.Select((v, i) => E9FlatComponent(i + 1, v))], E9FlatQuant,
                withTables: true, adobe: 0), "DeviceCMYK", null),
        };
        var wrong = new List<string>();
        foreach (var (name, jpeg, space, decode) in cases)
        {
            // what the PDF shows: the decoded samples through /Decode (ISO 32000-2, 8.9.5.2)
            var samples = JpegDecoder.Decode(jpeg).Samples;
            var inverted = decode is not null && ((PdfReal)decode.Get(0)!).Value > ((PdfReal)decode.Get(1)!).Value;
            var shown = samples.Select(s => (byte)(inverted ? 255 - s : s)).ToArray();

            using var doc = PdfDocument.Open(E11Page(jpeg, 8, 8, space, decode));
            var exported = ImageExport.Export(doc, E11Source(doc));
            byte[] read;
            switch (exported.Format)
            {
                case ImageExportFormat.Jpeg:
                    read = E11AsT872(exported.Data).Values;
                    break;
                case ImageExportFormat.Png when space == "DeviceGray":
                    var png = PngDecoder.Decode(exported.Data);
                    read = [.. Enumerable.Range(0, 64).Select(p => png.Pixels[p * 4])];
                    break;
                case ImageExportFormat.Tiff:
                    read = E11TiffInk(exported.Data);
                    break;
                default:
                    wrong.Add($"{name}: als {exported.Format} gespeichert, nicht vergleichbar");
                    continue;
            }
            var worst = read.Length != shown.Length ? 255 : read.Zip(shown).Max(p => Math.Abs(p.First - p.Second));
            if (worst > 2) wrong.Add($"{name}: Datei {string.Join(" ", read.Take(space == "DeviceGray" ? 1 : 4))}, im PDF {string.Join(" ", shown.Take(space == "DeviceGray" ? 1 : 4))}");
        }
        Assert.True(wrong.Count == 0, string.Join("; ", wrong));
    }

    // ------------------------------------------------------------ ITU-T T.872, 6.5.2

    /// <summary>A JPEG of the encoder with an Exif segment and the sRGB profile in a single APP2 segment (number 1 of 1) after SOI.</summary>
    private static (byte[] Jpeg, byte[] Profile) E11WithOneProfileSegment()
    {
        var profile = CalibratedProfile.Srgb();
        var jpeg = E9EncoderJpeg(32, 24, 3);
        return ([0xFF, 0xD8, .. E9Segment(0xE1, [.. "Exif"u8, 0, 0, .. "MM"u8, 0, 42, 0, 0, 0, 8]),
            .. E9Segment(0xE2, [.. "ICC_PROFILE\0"u8, 1, 1, .. profile]), .. jpeg.AsSpan(2)], profile);
    }

    /// <summary>The APP2 segments with an ICC profile anywhere in the file: offset, sequence number and count.</summary>
    private static List<(int At, int Number, int Count)> E11ProfileSegments(byte[] jpeg)
    {
        var found = new List<(int, int, int)>();
        for (var i = 2; i + 18 <= jpeg.Length; i++)
            if (jpeg[i] == 0xFF && jpeg[i + 1] == 0xE2 && jpeg.AsSpan(i + 4, 12).SequenceEqual("ICC_PROFILE\0"u8)) found.Add((i, jpeg[i + 16], jpeg[i + 17]));
        return found;
    }

    /// <summary>
    /// ITU-T T.872, 6.5.2, sentences 4–5 (several APP2 segments that make one profile stand before the first SOS) where the profile has a
    /// single segment: „Bereinigen: Metadaten“ removes the Exif segment and writes the profile as one segment, number 1 of 1, before the first
    /// scan; it is the cleaned profile, and no profile segment stands behind the scan.
    /// </summary>
    [Fact]
    public void E11_CleaningKeepsASingleProfileSegmentBeforeTheScan()
    {
        var (file, profile) = E11WithOneProfileSegment();
        var cleaned = ObjectMetadata.Jpeg(file);
        Assert.NotNull(cleaned);
        Assert.DoesNotContain(E9Segments(cleaned), s => s.Marker == 0xE1);
        var parts = E11ProfileSegments(cleaned);
        var part = Assert.Single(parts);
        Assert.Equal((1, 1), (part.Number, part.Count));
        var sos = E9Segments(cleaned).Single(s => s.Marker == 0xDA).At;
        Assert.True(part.At < sos);
        var length = cleaned[part.At + 2] << 8 | cleaned[part.At + 3];
        Assert.Equal(ObjectMetadata.Icc(profile) ?? profile, cleaned.AsSpan(part.At + 18, length - 16).ToArray());
    }

    /// <summary>
    /// ITU-T T.872, 6.5.2, sentences 4–5 for a file that breaks them: a profile segment that stands behind the first SOS marker does not
    /// belong to the profile — the image info, which reads the header up to the first scan, names no profile for it; the same segment before
    /// the scan gives the profile its name. The image itself reads without damage.
    /// </summary>
    [Fact]
    public void E11_ProfileSegmentAfterTheFirstScan_NotTakenIntoTheProfile()
    {
        var profile = CalibratedProfile.Srgb();
        var jpeg = E9EncoderJpeg(32, 24, 3);
        var segment = E9Segment(0xE2, [.. "ICC_PROFILE\0"u8, 1, 1, .. profile]);
        byte[] before = [0xFF, 0xD8, .. segment, .. jpeg.AsSpan(2)];
        byte[] behind = [.. jpeg.AsSpan(0, jpeg.Length - 2), .. segment, 0xFF, 0xD9];
        Assert.Equal(CalibratedProfile.SrgbName, ImageMetadata.FromJpeg(before)!.IccProfile);
        Assert.Null(ImageMetadata.FromJpeg(behind)!.IccProfile);
        Assert.False(JpegDecoder.Decode(behind).Damaged);
    }

    // ------------------------------------------------------------ ITU-T T.872, 6.5.3

    /// <summary>
    /// ITU-T T.872, 6.5.3, sentences 4–5 (transform 0, 1 and 2 are supported; 1 belongs to three components, 2 to four): an APP14 marker with
    /// another value (3) or with a value of the other pair (2 with three, 1 with four components) is read as the transform of its number of
    /// components — three components as with 1, four as with 2 — without refusal or damage.
    /// </summary>
    [Fact]
    public void E11_AdobeTransformOutsideItsPairs_ReadLikeOneOrTwo()
    {
        byte[][] quant = [TestJpegWriter.Quant(2), TestJpegWriter.Quant(4)];
        foreach (var (count, own, others) in new[] { (3, 1, new[] { 2, 3 }), (4, 2, new[] { 1, 3 }) })
        {
            var comps = TestJpegWriter.Components(24, 16, count, 1, 1, quant);
            var expected = JpegDecoder.Decode(TestJpegWriter.Baseline(24, 16, comps, quant, withTables: true, adobe: own));
            Assert.NotEqual(JpegDecoder.Decode(TestJpegWriter.Baseline(24, 16, comps, quant, withTables: true, adobe: 0)).Samples, expected.Samples);
            foreach (var other in others)
            {
                var image = JpegDecoder.Decode(TestJpegWriter.Baseline(24, 16, comps, quant, withTables: true, adobe: other));
                Assert.False(image.Damaged);
                Assert.Equal(expected.Samples, image.Samples);
            }
        }
    }

    // ------------------------------------------------------------ Adobe TN 5116, 18

    /// <summary>The Adobe marker variants of TN 5116, 18 that must not change how three components read, and a three-component JPEG without marker.</summary>
    private static (byte[] Plain, List<(string Name, byte[] Jpeg)> Variants) E11AdobeVariants()
    {
        var plain = E9EncoderJpeg(48, 32, 3);
        var bare = plain.AsSpan(20).ToArray();   // without the JFIF marker: three components are YCbCr by default
        byte[] Marker(ushort flags0, ushort flags1, byte transform, int extra = 0) =>
            [.. "Adobe"u8, 0, 0x65, (byte)(flags0 >> 8), (byte)flags0, (byte)(flags1 >> 8), (byte)flags1, transform, .. Enumerable.Repeat((byte)0x5A, extra)];
        byte[] noMarker = [0xFF, 0xD8, .. bare];
        return (noMarker,
        [
            ("Bits in flags0 und flags1", E11WithApp14(noMarker, Marker(0x8000, 0xFFFF, 1))),
            ("unbekannter Code 3", E11WithApp14(noMarker, Marker(0, 0, 3))),
            ("längeres Segment", E11WithApp14(noMarker, Marker(0, 0, 1, extra: 9))),
            ("APP14 ohne „Adobe“", E11WithApp14(noMarker, [.. "Xdobe"u8, 0, 0x65, 0, 0, 0, 0, 0])),
        ]);
    }

    /// <summary>
    /// Adobe TN 5116, 18, sentences 1–7 (a decoder could reject 1 bits in flags1 or a transform code it cannot interpret, but rejects only
    /// with Picky; more bytes may follow; an APP14 segment not beginning „Adobe“ is skipped): three components with an Adobe marker whose
    /// flags0 and flags1 have bits set, with the unknown code 3, with nine more bytes, and an APP14 segment beginning „Xdobe“ read as YCbCr,
    /// like the file without any marker, nothing refused or damaged; the image export takes a longer marker as the marker and adds none.
    /// </summary>
    [Fact]
    public void E11_AdobeMarkerFlagsUnknownCodeAndLongerSegment_NotRejected()
    {
        var (plain, variants) = E11AdobeVariants();
        var expected = JpegDecoder.Decode(plain);
        foreach (var (name, jpeg) in variants)
        {
            var image = JpegDecoder.Decode(jpeg);
            Assert.False(image.Damaged, name);
            Assert.True(expected.Samples.AsSpan().SequenceEqual(image.Samples), name);
        }
        var longer = variants.Single(v => v.Name == "längeres Segment").Jpeg;
        Assert.Same(longer, JpegHeader.Prepare(longer, Dict(("ColorTransform", PdfInteger.Of(0))), 32));
    }

    /// <summary>
    /// Adobe TN 5116, 18, sentences 1–7 on every way that decodes JPEG with the own decoder: the marker variants of
    /// <see cref="E11_AdobeMarkerFlagsUnknownCodeAndLongerSegment_NotRejected"/> read on the display (and the ways drawing through it),
    /// redaction, the colour glyphs of a font and the scanner's image intake as the file without a marker.
    /// </summary>
    [Fact]
    public void E11_AdobeMarkerVariants_ReadAlikeOnEveryDecodingWay()
    {
        var (plain, variants) = E11AdobeVariants();
        var expected = JpegDecoder.Decode(plain).Samples;
        foreach (var (name, jpeg) in variants) E11AssertWays(E11DecodingWays(jpeg, 48, 32, 3), expected, name);
    }

    /// <summary>
    /// Adobe TN 5116, 18, sentences 8–9 (applications should not imitate the Adobe marker): no JPEG file PDF-Knead writes through the encoder
    /// of the graphics library carries an APP14 segment — compressing, cutting an image (also the cut parts of „Bereinigen“), printing at low
    /// resolution, flattening and redaction as image, the compact image PDF, export as image, scanning into a PDF and saving scans as images.
    /// </summary>
    [Fact]
    public void E11_WrittenJpegs_CarryNoAdobeMarker()
    {
        var written = E9WrittenJpegs();
        E9AllWaysPresent(written.Select(w => w.Way));
        var marked = written.Where(w => E9Segments(w.Jpeg).Any(s => s.Marker == 0xEE)).Select(w => w.Way).Distinct().ToList();
        Assert.True(marked.Count == 0, "Adobe-Marke: " + string.Join("; ", marked));
    }

    // ------------------------------------------------------------ Adobe TN 5116, 20

    /// <summary>
    /// Adobe TN 5116, 20, sentence 6 (JFIF stands immediately after SOI, before any other APP0 marker, and its extension markers immediately
    /// after it): a JPEG with the JFIF marker and a JFXX extension marker behind it, in a PDF with /ColorTransform 1, saved with „Bild
    /// speichern“ — the export adds the Adobe marker for the entry. The file begins SOI, JFIF, JFXX; the Adobe marker (transform 1) stands
    /// behind them, and the image data are unchanged.
    /// </summary>
    [Fact]
    public void E11_ImageExportWithColorTransformOne_JfifStaysRightAfterSoi()
    {
        var encoder = E9EncoderJpeg(40, 20, 3);
        var jfif = encoder.AsSpan(2, 18).ToArray();
        byte[] jfxx = E9Segment(0xE0, [.. "JFXX\0"u8, 0x13, 1, 1, 200, 100, 50]);
        byte[] jpeg = [0xFF, 0xD8, .. jfif, .. jfxx, .. encoder.AsSpan(20)];
        using var doc = PdfDocument.Open(E11Page(jpeg, 40, 20, "DeviceRGB", parms: Dict(("ColorTransform", PdfInteger.Of(1)))));
        var exported = ImageExport.Export(doc, E11Source(doc));
        Assert.Equal(ImageExportFormat.Jpeg, exported.Format);
        var data = exported.Data;
        var segments = E9Segments(data);
        var adobe = segments.FindIndex(s => s.Marker == 0xEE);
        Assert.True(adobe >= 0, "keine Adobe-Marke");
        Assert.Equal(1, data[segments[adobe].At + 15]);
        Assert.True(data.AsSpan(0, 2).SequenceEqual((byte[])[0xFF, 0xD8]));
        Assert.True(segments[0].Marker == 0xE0 && data.AsSpan(segments[0].At + 4, 5).SequenceEqual("JFIF\0"u8),
            $"nach SOI steht {segments[0].Marker:X2} statt der JFIF-Marke");
        Assert.True(segments[1].Marker == 0xE0 && data.AsSpan(segments[1].At + 4, 5).SequenceEqual("JFXX\0"u8), "die Erweiterung folgt nicht direkt auf JFIF");
        Assert.True(adobe > 1);
        Assert.Equal(encoder.AsSpan(20).ToArray(), data.AsSpan(data.Length - (encoder.Length - 20)).ToArray());
    }

    /// <summary>
    /// ITU-T T.872, 6.5.2 (an ICC profile in APP2 segments gives the colours of the file) with ISO 32000-2, 8.9.5.1 (in a PDF the colour space
    /// decides): a JPEG of three components with a profile segment of its own, in a PDF as ICCBased with the sRGB profile, is saved with
    /// „Bild speichern“ as a JPEG that carries the profile of the PDF — one APP2 segment, number 1 of 1, behind the JFIF marker — and not
    /// its own; the scan data are unchanged. The same JPEG in a Lab space, which no file of three components can say, is saved converted.
    /// </summary>
    [Fact]
    public void E11_ImageExportOfAnIccBasedJpeg_CarriesTheProfileOfThePdf()
    {
        var encoder = E9EncoderJpeg(24, 16, 3);
        var jfifEnd = 4 + (encoder[4] << 8 | encoder[5]);
        byte[] own = [.. "EIGENESPROFIL"u8];
        byte[] jpeg = [.. encoder.AsSpan(0, jfifEnd), .. E9Segment(0xE2, [.. "ICC_PROFILE\0"u8, 1, 1, .. own]), .. encoder.AsSpan(jfifEnd)];
        var srgb = CalibratedProfile.Srgb();
        foreach (var lab in new[] { false, true })
        {
            var pdf = new TestPdf();
            PdfObject space = lab
                ? new PdfArray([N("Lab"), Dict(("WhitePoint", Box(0.9505, 1, 1.089)), ("Range", Box(-100, 100, -100, 100)))])
                : new PdfArray([N("ICCBased"), Ref(pdf.Add(new PdfStream(Dict(("N", PdfInteger.Of(3))), srgb)))]);
            var dict = Dict(("Type", N("XObject")), ("Subtype", N("Image")), ("Width", PdfInteger.Of(24)), ("Height", PdfInteger.Of(16)),
                ("BitsPerComponent", PdfInteger.Of(8)), ("ColorSpace", space), ("Filter", N("DCTDecode")));
            using var doc = PdfDocument.Open(ImageInfoTests.OnePage("q 96 0 0 64 100 100 cm /Im Do Q", [("Im", new PdfStream(dict, jpeg))], pdf));
            var exported = ImageExport.Export(doc, E11Source(doc));
            if (lab)
            {
                Assert.NotEqual(ImageExportFormat.Jpeg, exported.Format);
                Assert.True(exported.ColorsConverted);
                continue;
            }
            Assert.Equal(ImageExportFormat.Jpeg, exported.Format);
            var data = exported.Data;
            var segments = E11ProfileSegments(data);
            Assert.Equal([(jfifEnd, 1, 1)], segments);
            var length = data[jfifEnd + 2] << 8 | data[jfifEnd + 3];
            Assert.Equal(srgb, data[(jfifEnd + 18)..(jfifEnd + 2 + length)]);
            Assert.Equal(-1, data.AsSpan().IndexOf(own));
            Assert.Equal(encoder[jfifEnd..], data[(jfifEnd + 2 + length)..]);
        }
    }

    // ------------------------------------------------------------ T.872, 6.5.2: the segments of a profile (No. 1523)

    /// <summary>An APP2 segment with a part of a profile, its sequence number and the number of segments (ITU-T T.872, 6.5.2).</summary>
    private static byte[] E11ProfilePart(ReadOnlySpan<byte> part, int number, int count)
    {
        var length = 2 + 14 + part.Length;
        return [0xFF, 0xE2, (byte)(length >> 8), (byte)length, .. "ICC_PROFILE\0"u8, (byte)number, (byte)count, .. part];
    }

    /// <summary>
    /// ITU-T T.872, 6.5.2, sentences 4 and 5 (each segment carries its sequence number from 1 and the number of segments): the image information
    /// names the profile of a JPEG only where its segments make one — the sRGB profile in two segments, in either order. A count that differs from
    /// the number of segments, a missing or doubled number, or bytes without the profile signature give no profile, as for Clean up, which
    /// removes such segments: the image information names no profile that Clean up then takes away.
    /// </summary>
    [Fact]
    public void E11ProfileSegmentsThatMakeNoProfile_NoProfileInTheImageInfo()
    {
        var srgb = CalibratedProfile.Srgb();
        var name = ImageMetadata.IccName(srgb);
        Assert.NotNull(name);
        var half = srgb.Length / 2;
        var notAProfile = (byte[])srgb.Clone();
        notAProfile[36] = (byte)'x';
        var jpeg = ImageInfoTests.Jpeg(16, 8, 90);
        foreach (var (parts, whole) in new (byte[][] Parts, bool Whole)[]
        {
            ([E11ProfilePart(srgb.AsSpan(..half), 1, 2), E11ProfilePart(srgb.AsSpan(half..), 2, 2)], true),
            ([E11ProfilePart(srgb.AsSpan(half..), 2, 2), E11ProfilePart(srgb.AsSpan(..half), 1, 2)], true),
            ([E11ProfilePart(srgb.AsSpan(..half), 1, 3), E11ProfilePart(srgb.AsSpan(half..), 2, 3)], false),
            ([E11ProfilePart(srgb.AsSpan(..half), 1, 2), E11ProfilePart(srgb.AsSpan(half..), 3, 2)], false),
            ([E11ProfilePart(srgb.AsSpan(..half), 1, 2), E11ProfilePart(srgb.AsSpan(half..), 1, 2)], false),
            ([E11ProfilePart(notAProfile, 1, 1)], false),
        })
        {
            var data = ImageInfoTests.WithSegments(jpeg, parts);
            Assert.Equal(whole ? name : null, ImageMetadata.FromJpeg(data)!.IccProfile);
            var cleaned = ObjectMetadata.Jpeg(data) ?? data;
            Assert.Equal(whole, cleaned.AsSpan().IndexOf("ICC_PROFILE\0"u8) >= 0);
        }
    }

    // ------------------------------------------------------------ T.872, 6.5: JPEG files outside a PDF in sRGB (No. 1524)

    /// <summary>
    /// An 8 × 8 JPEG (baseline, typical tables) whose components hold one level each throughout — one block with only its DC (quantiser 1:
    /// a sample of 128 + DC / 8) —, with an Adobe marker of that transform where one is given.
    /// </summary>
    private static byte[] E11FlatJpeg(int[] levels, int? adobe = null)
    {
        byte[][] quant = [W.Quant(8), W.Quant(8)];
        var comps = levels.Select((level, c) => new W.Component(c + 1, 1, 1, Math.Min(c, 1), Math.Min(c, 1), Math.Min(c, 1),
            [[[(short)((level - 128) * 8), .. new short[63]]]])).ToArray();
        return W.Baseline(8, 8, comps, quant, withTables: true, adobe: adobe);
    }

    /// <summary>
    /// ITU-T T.872, 6.5.2, sentences 1 and 2, with 6.5.1 (the colour profile of a JPEG file says what its samples mean): a page from a scanner
    /// and the glyph image of a colour font are taken in sRGB with the profile of the image. A grey image of 128 throughout with a linear grey
    /// profile (gamma 1) is 188 in sRGB; without the profile, or with a profile of RGB that does not fit its one component, it stays 128.
    /// </summary>
    [Fact]
    public void E11ProfileOfAScannedPageOrAGlyphImage_DecidesItsColours()
    {
        var grey = E11FlatJpeg([128]);
        var linear = ImageInfoTests.WithSegments(grey, E11ProfilePart(CalibratedProfile.Gray(null), 1, 1));
        var foreign = ImageInfoTests.WithSegments(grey, E11ProfilePart(CalibratedProfile.Srgb(), 1, 1));
        foreach (var (data, expected) in new[] { (linear, 188), (grey, 128), (foreign, 128) })
        {
            Assert.InRange(EsclImage.Decode(data, "image/jpeg", 300).Pixels[0], expected - 3, expected + 3);
            Assert.InRange(ColorGlyphs.Jpeg(data)!.Pixels[0], expected - 3, expected + 3);
        }
    }

    /// <summary>
    /// ITU-T T.872, 6.5.3 (four components behind an Adobe marker are complemented), with the bundled CMYK profile for an image without its own,
    /// as for DeviceCMYK in a PDF: the glyph image of a colour font in CMYK is drawn — no ink (stored 255 behind the marker, 0 without it)
    /// white, all inks dark. An image of four components was not drawn at all.
    /// </summary>
    [Fact]
    public void E11CmykGlyphImage_DrawnAndComplementedBehindTheAdobeMarker()
    {
        foreach (var (levels, adobe, white) in new (int[] Levels, int? Adobe, bool White)[]
        {
            ([255, 255, 255, 255], 0, true), ([0, 0, 0, 0], 0, false), ([0, 0, 0, 0], null, true), ([255, 255, 255, 255], null, false),
        })
        {
            var image = ColorGlyphs.Jpeg(E11FlatJpeg(levels, adobe));
            Assert.NotNull(image);
            foreach (var value in image.Pixels.AsSpan(0, 3).ToArray())
                if (white) Assert.InRange(value, 240, 255);
                else Assert.InRange(value, 0, 50);
        }
    }
}
