using System.Buffers.Binary;
using PdfKnead.Core.Fonts;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Filters.Jpeg;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Graphics.Icc;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Core.Scanning;
using PdfKnead.Core.Scanning.Escl;
using Xunit;
using static PdfKnead.Tests.Pdf.TestPdf;
using W = PdfKnead.Tests.Pdf.TestJpegWriter;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, part M2e, the tests the review of its rows found missing: the JFIF marker (pixel aspect ratio, densities of 0, a
/// marker before two or four components), the Adobe marker between the scans of a progressive JPEG on every way that reads or writes it, the
/// colour profile of the JPEG data on export and on Clean up, the scanning of four components, the segments Clean up leaves around later
/// scans, and the upsampling of subsampled components (Adobe TN 5116, 15 with S-B B81).
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers

    /// <summary>A quantisation table of 1 throughout: the coefficients of the test blocks are the dequantised ones.</summary>
    private static readonly byte[] Edv4Ones = [.. Enumerable.Repeat((byte)1, 64)];

    /// <summary>The inverted /Decode of four components, as a JPEG behind an Adobe marker is stored in a PDF.</summary>
    private static PdfArray Edv4Complemented() => new([.. Enumerable.Range(0, 8).Select(i => (PdfObject)PdfInteger.Of(1 - i % 2))]);

    /// <summary>A JFIF marker (JFIF 1.02, 6) of version 1.02 with the units and densities given and no thumbnail.</summary>
    private static byte[] Edv4Jfif(int units = 0, int x = 1, int y = 1) =>
        E9Segment(0xE0, [.. "JFIF\0"u8, 1, 2, (byte)units, (byte)(x >> 8), (byte)x, (byte)(y >> 8), (byte)y, 0, 0]);

    /// <summary>The JPEG with a JFIF marker right after SOI.</summary>
    private static byte[] Edv4WithJfif(byte[] jpeg) => [0xFF, 0xD8, .. Edv4Jfif(), .. jpeg.AsSpan(2)];

    /// <summary>The JPEG with the segments behind its JFIF marker where it has one right after SOI, otherwise right after SOI.</summary>
    private static byte[] Edv4WithSegments(byte[] jpeg, IEnumerable<byte[]> segments)
    {
        var at = jpeg[3] == 0xE0 && jpeg.AsSpan(6, 5).SequenceEqual("JFIF\0"u8) ? 4 + (jpeg[4] << 8 | jpeg[5]) : 2;
        return [.. jpeg.AsSpan(0, at), .. segments.SelectMany(s => s), .. jpeg.AsSpan(at)];
    }

    /// <summary>
    /// A progressive Huffman coded JPEG (SOF2): the DC of all components in the first scan, then the AC band of each component in a scan of
    /// its own, with what <paramref name="beforeScan"/> gives before the scan of that index.
    /// </summary>
    private static byte[] Edv4Progressive(int components, Func<int, byte[]?>? beforeScan, int width = 32, int height = 16)
    {
        byte[][] quant = [W.Quant(4), W.Quant(6)];
        var comps = W.Components(width, height, components, 1, 1, quant);
        W.Scan[] scans = [new([.. Enumerable.Range(0, components)], 0, 0, 0, 0), .. Enumerable.Range(0, components).Select(c => new W.Scan([c], 1, 63, 0, 0))];
        return W.Huffman(width, height, comps, quant, scans, 0xC2, i => i == 0 ? E3FlatTables : null, beforeScan);
    }

    /// <summary>A one-page document with the JPEG as image XObject „Im“ of 8 bits in the colour space <paramref name="space"/> makes.</summary>
    private static byte[] Edv4Page(byte[] jpeg, int width, int height, Func<TestPdf, PdfObject> space, PdfArray? decode = null, PdfDictionary? parms = null)
    {
        var pdf = new TestPdf();
        var dict = Dict(("Type", N("XObject")), ("Subtype", N("Image")), ("Width", PdfInteger.Of(width)), ("Height", PdfInteger.Of(height)),
            ("BitsPerComponent", PdfInteger.Of(8)), ("ColorSpace", space(pdf)), ("Filter", N("DCTDecode")));
        if (decode is not null) dict.Set(PdfName.Get("Decode"), decode);
        if (parms is not null) dict.Set(PdfName.DecodeParms, parms);
        return ImageInfoTests.OnePage($"q {width * 4} 0 0 {height * 4} 100 100 cm /Im Do Q", [("Im", new PdfStream(dict, jpeg))], pdf);
    }

    /// <summary>The image of the page as the display draws it, as RGBA.</summary>
    private static byte[] Edv4Shown(byte[] page)
    {
        using var doc = PdfDocument.Open(page);
        return (PdfImageDecoder.Decode(E11Source(doc), doc) ?? throw new Xunit.Sdk.XunitException("nicht angezeigt")).Rgba;
    }

    /// <summary>The picture „Bild einfügen“ gets from the file (<c>ImageLoader.Load</c>).</summary>
    private static RgbaImage Edv4Inserted(byte[] jpeg)
    {
        var path = TestFiles.Write(jpeg, "bild.jpg");
        try
        {
            return Services.ImageLoader.Load(path, Services.ImageLoader.MaxPictureSide) ?? throw new Xunit.Sdk.XunitException("nicht eingefügt");
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    /// <summary>A scanned page (one or three channels) as RGBA.</summary>
    private static byte[] Edv4Rgba(ScannedImage page)
    {
        var rgba = new byte[page.Width * page.Height * 4];
        for (var i = 0; i < page.Width * page.Height; i++)
        {
            for (var c = 0; c < 3; c++) rgba[i * 4 + c] = page.Pixels[i * page.Channels + (page.Channels == 3 ? c : 0)];
            rgba[i * 4 + 3] = 255;
        }
        return rgba;
    }

    /// <summary>The largest difference between the colour channels of two RGBA images of the same size.</summary>
    private static int Edv4Worst(byte[] a, byte[] b)
    {
        Assert.Equal(a.Length, b.Length);
        var worst = 0;
        for (var i = 0; i < a.Length; i++)
            if (i % 4 != 3) worst = Math.Max(worst, Math.Abs(a[i] - b[i]));
        return worst;
    }

    /// <summary>The profile the APP2 segments of the file carry, put together in the order of their numbers; empty without one.</summary>
    private static byte[] Edv4ProfileIn(byte[] jpeg)
    {
        var bytes = new List<byte>();
        foreach (var (at, _, _) in E11ProfileSegments(jpeg).OrderBy(p => p.Number))
            bytes.AddRange(jpeg.AsSpan(at + 18, (jpeg[at + 2] << 8 | jpeg[at + 3]) - 16).ToArray());
        return [.. bytes];
    }

    /// <summary>The Adobe markers (APP14 „Adobe“) of the file: offset and transform.</summary>
    private static List<(int At, int Transform)> Edv4AdobeMarkers(byte[] jpeg)
    {
        var found = new List<(int, int)>();
        for (var i = 2; i + 16 <= jpeg.Length; i++)
            if (jpeg[i] == 0xFF && jpeg[i + 1] == 0xEE && jpeg.AsSpan(i + 4, 5).SequenceEqual("Adobe"u8)) found.Add((i, jpeg[i + 15]));
        return found;
    }

    /// <summary>The place of the first SOS marker of the file, walking its segments from SOI.</summary>
    private static int Edv4FirstScan(byte[] jpeg)
    {
        for (var at = 2; at + 3 < jpeg.Length; at += 2 + (jpeg[at + 2] << 8 | jpeg[at + 3]))
        {
            Assert.Equal(0xFF, jpeg[at]);
            if (jpeg[at + 1] == 0xDA) return at;
        }
        throw new Xunit.Sdk.XunitException("kein Scan");
    }

    /// <summary>
    /// Each scan of the file: the markers in its entropy-coded data other than a stuffed zero (ITU-T T.81, F.1.2.3) and the marker right behind
    /// it, walking the segments from SOI.
    /// </summary>
    private static List<(List<byte> Inside, byte Behind)> Edv4ScanMarkers(byte[] jpeg)
    {
        var scans = new List<(List<byte>, byte)>();
        for (var at = 2; at + 3 < jpeg.Length;)
        {
            Assert.Equal(0xFF, jpeg[at]);
            var marker = jpeg[at + 1];
            if (marker == 0xD9) break;
            at += 2 + (jpeg[at + 2] << 8 | jpeg[at + 3]);
            if (marker != 0xDA) continue;
            var inside = new List<byte>();
            for (; at + 1 < jpeg.Length; at++)
            {
                if (jpeg[at] != 0xFF || jpeg[at + 1] == 0x00) continue;
                if (jpeg[at + 1] is >= 0xD0 and <= 0xD7)
                {
                    inside.Add(jpeg[at + 1]);
                    at++;
                    continue;
                }
                break;
            }
            scans.Add((inside, jpeg[at + 1]));
        }
        return scans;
    }

    /// <summary>
    /// Blocks of a component, [row][column], each with a DC of its own and a strong coefficient of the lowest frequency along the rows
    /// (<paramref name="vertical"/>) or the columns, its sign alternating from block to block: within a block the samples fall or rise from row
    /// to row (or column to column) by 8 steps or more, and neighbouring blocks differ in their DC — every row (column) differs from the next.
    /// With the quantiser 1 the samples stay within ±90 of the middle (the DC adds |F| / 8, the first frequency at most |F| / (4 √2)).
    /// </summary>
    private static short[][][] Edv4Waves(int rows, int columns, bool vertical, int seed)
    {
        var blocks = new short[rows][][];
        for (var r = 0; r < rows; r++)
        {
            blocks[r] = new short[columns][];
            for (var c = 0; c < columns; c++)
            {
                var n = r * columns + c + seed;
                var zz = new short[64];
                zz[0] = (short)((n * 37 % 9 - 4) * 40);
                zz[Array.IndexOf(JpegEntropy.ZigZag, (byte)(vertical ? 8 : 1))] = (short)((n % 2 == 0 ? 1 : -1) * (320 + 40 * (n % 3)));
                blocks[r][c] = zz;
            }
        }
        return blocks;
    }

    /// <summary>The samples of a component at its own resolution: the same blocks decoded as the only component of an image of that size.</summary>
    private static byte[] Edv4Plane(short[][][] blocks, int width, int height)
    {
        var image = JpegDecoder.Decode(W.Baseline(width, height, [new W.Component(1, 1, 1, 0, 0, 0, blocks)], [Edv4Ones], withTables: true));
        Assert.False(image.Damaged);
        Assert.Equal((width, height, 1), (image.Width, image.Height, image.Channels));
        return image.Samples;
    }

    /// <summary>
    /// A JPEG of three components with the luma sampled <paramref name="h"/> × <paramref name="v"/> and Cb, Cr <paramref name="ch"/> ×
    /// <paramref name="cv"/>, decoded with /ColorTransform 0 (the components as they are): Cb at the full resolution, and Cb at its own.
    /// </summary>
    private static (byte[] Upsampled, byte[] Plane, int PlaneWidth, int PlaneHeight) Edv4Chroma(int width, int height, int h, int v, int ch, int cv, bool vertical)
    {
        int mcusWide = width / (8 * h), mcusHigh = height / (8 * v);
        var cb = Edv4Waves(mcusHigh * cv, mcusWide * ch, vertical, 2);
        W.Component[] comps =
        [
            new(1, h, v, 0, 0, 0, Edv4Waves(mcusHigh * v, mcusWide * h, vertical, 1)),
            new(2, ch, cv, 0, 1, 1, cb),
            new(3, ch, cv, 0, 1, 1, Edv4Waves(mcusHigh * cv, mcusWide * ch, vertical, 3)),
        ];
        var decoded = JpegDecoder.Decode(W.Baseline(width, height, comps, [Edv4Ones], withTables: true), new JpegOptions(ColorTransform: 0));
        Assert.False(decoded.Damaged);
        Assert.Equal((width, height, 3), (decoded.Width, decoded.Height, decoded.Channels));
        var upsampled = new byte[width * height];
        for (var i = 0; i < upsampled.Length; i++) upsampled[i] = decoded.Samples[i * 3 + 1];
        // ITU-T T.81, A.1.1: the component is ⌈X × H / Hmax⌉ × ⌈Y × V / Vmax⌉ samples
        int planeWidth = width * ch / h, planeHeight = height * cv / v;
        return (upsampled, Edv4Plane(cb, planeWidth, planeHeight), planeWidth, planeHeight);
    }

    // ------------------------------------------------------------ JFIF: pixel aspect ratio and densities

    /// <summary>
    /// ITU-T T.81, 1, sentence 7 (the aspect ratio belongs to the application) with ITU-T T.871, 10.1 and JFIF 1.02, 6 (units 0: Hdensity and
    /// Vdensity give only the pixel aspect ratio): a JPEG of 48 × 24 pixels whose JFIF marker has units 0 and the densities 1 and 2, and the same
    /// file with 2 and 1. „Bild einfügen“ gives an image of square pixels whose width and height are in the ratio (width / horizontal density) :
    /// (height / vertical density) of the file — 4 : 1 and 1 : 1.
    /// </summary>
    [Fact]
    public void Edv4_JfifUnitsZeroWithUnequalDensities_InsertedImageHasTheShapeTheDensitiesGive()
    {
        foreach (var (x, y) in new[] { (1, 2), (2, 1) })
        {
            var jpeg = E9EncoderJpeg(48, 24, 3, 95);
            Assert.True(jpeg.AsSpan(6, 5).SequenceEqual("JFIF\0"u8));
            jpeg[13] = 0;
            BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(14), (ushort)x);
            BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(16), (ushort)y);
            var loaded = Edv4Inserted(jpeg);
            var expected = 48.0 / x / (24.0 / y);
            var ratio = (double)loaded.Width / loaded.Height;
            Assert.True(Math.Abs(ratio / expected - 1) < 0.05,
                $"Dichten {x}:{y}: eingefügt {loaded.Width} × {loaded.Height}, Seitenverhältnis {ratio:0.00} statt {expected:0.00}");
        }
    }

    /// <summary>
    /// JFIF 1.02, 11, sentence 5 and ITU-T T.871, 10.1 (Hdensity and Vdensity are not 0) for a file that breaks them: a JFIF marker with both
    /// densities 0, only the horizontal one 0 or only the vertical one 0, each with the units 0, 1 and 2. A density of 0 is no information: the
    /// image information names neither an aspect ratio nor a resolution, and „Bild einfügen“ gives the image in its pixel size, nothing divides
    /// by 0.
    /// </summary>
    [Fact]
    public void Edv4_JfifDensityZero_InsertedInItsPixelSize_NoResolution()
    {
        foreach (var units in new byte[] { 0, 1, 2 })
            foreach (var (x, y) in new[] { (0, 0), (0, 150), (150, 0) })
            {
                var jpeg = E9EncoderJpeg(40, 30, 3);
                Assert.True(jpeg.AsSpan(6, 5).SequenceEqual("JFIF\0"u8));
                jpeg[13] = units;
                BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(14), (ushort)x);
                BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(16), (ushort)y);
                var info = ImageMetadata.FromJpeg(jpeg)!;
                Assert.Null(info.JfifDensity);
                Assert.Null(info.StoredDpi);
                var loaded = Edv4Inserted(jpeg);
                Assert.True((loaded.Width, loaded.Height) == (40, 30), $"Einheit {units}, Dichten {x}/{y}: {loaded.Width} × {loaded.Height}");
            }
    }

    // ------------------------------------------------------------ JFIF before two or four components (S-A A332)

    /// <summary>
    /// ITU-T T.871, 6.1, sentence 8 (a JFIF file has one or three components) with S-A A332: a DCT stream of an image in DeviceCMYK whose data
    /// carry a JFIF marker right after SOI and then a frame of four components — without an Adobe marker, with one of transform 0 and with one
    /// of transform 2 — is read as the same stream without the JFIF marker: the samples of the decoder and the image the display draws are the
    /// same, nothing is reported damaged.
    /// </summary>
    [Fact]
    public void Edv4_JfifMarkerBeforeFourComponents_ReadAsWithoutIt_InADeviceCmykImage()
    {
        byte[][] quant = [W.Quant(4), W.Quant(6)];
        var comps = W.Components(24, 16, 4, 1, 1, quant);
        foreach (var adobe in new int?[] { null, 0, 2 })
        {
            var plain = W.Baseline(24, 16, comps, quant, withTables: true, adobe: adobe);
            var jfif = Edv4WithJfif(plain);
            var expected = JpegDecoder.Decode(plain);
            var read = JpegDecoder.Decode(jfif);
            Assert.False(expected.Damaged);
            Assert.False(read.Damaged, $"Adobe {adobe}: beschädigt gemeldet");
            Assert.Equal(expected.Samples, read.Samples);
            var decode = adobe is null ? null : Edv4Complemented();
            Assert.Equal(Edv4Shown(Edv4Page(plain, 24, 16, _ => N("DeviceCMYK"), decode)), Edv4Shown(Edv4Page(jfif, 24, 16, _ => N("DeviceCMYK"), decode)));
        }
    }

    /// <summary>
    /// ITU-T T.871, 6.1, sentence 8 with S-A A332: a DCT stream of an image in a DeviceN space of two colorants whose data carry a JFIF marker
    /// right after SOI and then a frame of two components is read as the same stream without the marker: the same samples, the same image on
    /// the page, nothing reported damaged.
    /// </summary>
    [Fact]
    public void Edv4_JfifMarkerBeforeTwoComponents_ReadAsWithoutIt_InADeviceNImage()
    {
        var plain = W.Baseline(24, 16, W.Components(24, 16, 2, 1, 1, E1Quant), E1Quant, withTables: true);
        var jfif = Edv4WithJfif(plain);
        var expected = JpegDecoder.Decode(plain);
        var read = JpegDecoder.Decode(jfif);
        Assert.Equal(2, read.Channels);
        Assert.False(read.Damaged);
        Assert.Equal(expected.Samples, read.Samples);
        static PdfObject DeviceN(TestPdf pdf)
        {
            static PdfArray Pairs(int n) => new([.. Enumerable.Range(0, 2 * n).Select(i => (PdfObject)PdfInteger.Of(i % 2))]);
            var tint = pdf.Add(new PdfStream(Dict(("FunctionType", PdfInteger.Of(4)), ("Domain", Pairs(2)), ("Range", Pairs(4))), "{ 0 0 }"u8.ToArray()));
            return new PdfArray([N("DeviceN"), new PdfArray([N("Cyan"), N("Magenta")]), N("DeviceCMYK"), Ref(tint)]);
        }
        Assert.Equal(Edv4Shown(Edv4Page(plain, 24, 16, DeviceN)), Edv4Shown(Edv4Page(jfif, 24, 16, DeviceN)));
    }

    /// <summary>
    /// ITU-T T.871, 6.1, sentence 8 with S-A A332 for a JPEG file outside a PDF: „Bild einfügen“ of a file with a JFIF marker right after SOI and
    /// four components — CMYK without an Adobe marker, and YCCK behind an Adobe marker of transform 2 — gives the picture of the same file
    /// without the JFIF marker.
    /// </summary>
    [Fact]
    public void Edv4_JfifMarkerBeforeFourComponents_InsertedAsWithoutIt()
    {
        byte[][] quant = [W.Quant(4), W.Quant(6)];
        var comps = W.Components(24, 16, 4, 1, 1, quant);
        foreach (var adobe in new int?[] { null, 2 })
        {
            var plain = W.Baseline(24, 16, comps, quant, withTables: true, adobe: adobe);
            var expected = Edv4Inserted(plain);
            var read = Edv4Inserted(Edv4WithJfif(plain));
            Assert.Equal((24, 16), (read.Width, read.Height));
            Assert.Equal(expected.Pixels, read.Pixels);
        }
    }

    // ------------------------------------------------------------ scanning: four components

    /// <summary>
    /// ISO 32000-2, 7.4.8 and ITU-T T.872, 5, sentence 4 with 6.5.3, ITU-T T.871, 6.1, sentence 8 and Adobe TN 5116, 13.1, sentences 1–3: a page a
    /// network scanner sends as JPEG of four components is taken as a JPEG file outside a PDF is read, in sRGB, nothing reported:
    /// <list type="bullet">
    /// <item>CMYK with a JFIF marker right after SOI: the page has the pixels „Bild einfügen“ gets from the same file;</item>
    /// <item>progressive (SOF2) YCCK behind an Adobe marker of transform 2: the pixels <see cref="JpegFile.Decode"/> gives;</item>
    /// <item>behind an Adobe marker the four values are complemented (ITU-T T.872, 6.5.3): stored values behind a marker of transform 0 give
    /// the page of their complements without a marker;</item>
    /// <item>the same CMYK values written once as CMYK behind a marker of transform 0 and once as YCCK behind a marker of transform 2 (Y, Cb, Cr
    /// from R = 255 − C, G = 255 − M, B = 255 − Y of the stored values, K as it is; the transform of ITU-T T.871, 7) give the same page within
    /// the rounding of the transform.</item>
    /// </list>
    /// </summary>
    [Fact]
    public void Edv4_Scanning_FourComponents_JfifProgressiveComplementedAndYcck_AsAJpegFileOutsideAPdf()
    {
        byte[][] quant = [W.Quant(4), W.Quant(6)];
        var jfif = Edv4WithJfif(W.Baseline(32, 24, W.Components(32, 24, 4, 1, 1, quant), quant, withTables: true));
        var page = EsclImage.Decode(jfif, "image/jpeg", 300);
        Assert.Equal((32, 24, 3), (page.Width, page.Height, page.Channels));
        Assert.Equal(Edv4Inserted(jfif).Pixels, Edv4Rgba(page));

        var progressive = Edv4Progressive(4, i => i == 0 ? EvAdobe(2) : null, 32, 24);
        var file = JpegFile.Decode(progressive)!;
        Assert.False(file.Damaged);
        var scanned = EsclImage.Decode(progressive, "image/jpeg", 300);
        Assert.Equal((32, 24, 3), (scanned.Width, scanned.Height, scanned.Channels));
        Assert.Equal(file.Pixels, Edv4Rgba(scanned));

        foreach (var stored in new[] { new[] { 30, 200, 90, 10 }, new[] { 255, 255, 255, 255 }, new[] { 120, 60, 240, 180 } })
        {
            var cmyk = EsclImage.Decode(E11FlatJpeg(stored, adobe: 0), "image/jpeg", 300);
            var complements = EsclImage.Decode(E11FlatJpeg([.. stored.Select(s => 255 - s)]), "image/jpeg", 300);
            Assert.Equal(Edv4Rgba(complements), Edv4Rgba(cmyk));

            double r = 255 - stored[0], g = 255 - stored[1], b = 255 - stored[2];
            static int Level(double v) => (int)Math.Clamp(Math.Round(v), 0, 255);
            int[] ycck = [Level(0.299 * r + 0.587 * g + 0.114 * b), Level(-0.1687 * r - 0.3313 * g + 0.5 * b + 128),
                Level(0.5 * r - 0.4187 * g - 0.0813 * b + 128), stored[3]];
            var fromYcck = EsclImage.Decode(E11FlatJpeg(ycck, adobe: 2), "image/jpeg", 300);
            var worst = Edv4Worst(Edv4Rgba(cmyk), Edv4Rgba(fromYcck));
            Assert.True(worst <= 3, $"CMYK {string.Join(" ", stored)}: YCCK weicht um {worst} ab");
        }
    }

    // ------------------------------------------------------------ the Adobe marker between the scans (AUS-78)

    /// <summary>
    /// ITU-T T.871, 6.2, sentence 6, ITU-T T.872, 6.5.3, sentences 4–5 and Adobe TN 5116, 18, sentences 1–7, with the reading AUS-78 (the last
    /// Adobe marker before the first scan decides, one behind it does not count): every way that reads or writes a progressive JPEG whose Adobe
    /// marker stands between its first and its second scan takes the marker by the same rule and gives the same colours.
    /// <list type="bullet">
    /// <item>Three components with a JFIF marker, a marker of transform 0 between the scans: YCbCr as without the marker — shown as an image of
    /// the page (DeviceRGB), inserted as a file, and after „Bild speichern“ read with the own decoder.</item>
    /// <item>Four components: (a) the only marker, of transform 2, between the scans — no marker counts; (b) a marker of transform 0 before the
    /// first scan and one of transform 2 between the scans — transform 0 counts. Shown as an image in DeviceCMYK (with the inverted /Decode
    /// where a marker counts, as such files are stored in a PDF), as the glyph image of a colour font and inserted as a file: each way as for the
    /// data with only the markers that count, and the three ways in the same colours.</item>
    /// <item>„Bild speichern“ of an image in DeviceRGB with /ColorTransform 1 whose data carry a marker of transform 0 only between the scans:
    /// the file says before its first scan the one transform the PDF shows the data with — YCbCr —, and <see cref="JpegFile.Decode"/> reads it
    /// in the colours of the page.</item>
    /// </list>
    /// </summary>
    [Fact]
    public void Edv4_AdobeMarkerBetweenTheScansOfAProgressiveJpeg_EveryWayTakesTheSameRule()
    {
        // three components with JFIF, transform 0 between the scans
        var three = Edv4WithJfif(Edv4Progressive(3, i => i == 1 ? EvAdobe(0) : null));
        var threePlain = Edv4WithJfif(Edv4Progressive(3, null));
        Assert.Null(JpegHeader.AdobeTransform(three));
        var shown = Edv4Shown(Edv4Page(three, 32, 16, _ => N("DeviceRGB")));
        Assert.Equal(Edv4Shown(Edv4Page(threePlain, 32, 16, _ => N("DeviceRGB"))), shown);
        Assert.Equal(0, Edv4Worst(shown, Edv4Inserted(three).Pixels));
        using (var doc = PdfDocument.Open(Edv4Page(three, 32, 16, _ => N("DeviceRGB"))))
        {
            var exported = ImageExport.Export(doc, E11Source(doc));
            Assert.Equal(ImageExportFormat.Jpeg, exported.Format);
            Assert.Equal(0, Edv4Worst(shown, JpegFile.Decode(exported.Data)!.Pixels));
            Assert.Equal(JpegDecoder.Decode(threePlain).Samples, JpegDecoder.Decode(exported.Data).Samples);
        }

        // four components: (a) only transform 2 between the scans, (b) transform 0 before the first scan and transform 2 between them
        foreach (var (data, counted, inverted) in new (byte[] Data, byte[] Counted, bool Inverted)[]
                 {
                     (Edv4Progressive(4, i => i == 1 ? EvAdobe(2) : null), Edv4Progressive(4, null), false),
                     (Edv4Progressive(4, i => i switch { 0 => EvAdobe(0), 1 => EvAdobe(2), _ => null }), Edv4Progressive(4, i => i == 0 ? EvAdobe(0) : null), true),
                 })
        {
            var what = inverted ? "(b)" : "(a)";
            foreach (var decode in new[] { (PdfArray?)null, Edv4Complemented() })
                Assert.Equal(Edv4Shown(Edv4Page(counted, 32, 16, _ => N("DeviceCMYK"), decode)), Edv4Shown(Edv4Page(data, 32, 16, _ => N("DeviceCMYK"), decode)));
            var glyph = ColorGlyphs.Jpeg(data) ?? throw new Xunit.Sdk.XunitException($"{what}: Farbzeichen nicht gelesen");
            Assert.Equal(ColorGlyphs.Jpeg(counted)!.Pixels, glyph.Pixels);
            var inserted = Edv4Inserted(data);
            Assert.Equal(Edv4Inserted(counted).Pixels, inserted.Pixels);
            var page = Edv4Shown(Edv4Page(data, 32, 16, _ => N("DeviceCMYK"), inverted ? Edv4Complemented() : null));
            Assert.True(Edv4Worst(page, glyph.Pixels) <= 2, $"{what}: Anzeige und Farbzeichen weichen um {Edv4Worst(page, glyph.Pixels)} ab");
            Assert.Equal(glyph.Pixels, inserted.Pixels);
        }

        // „Bild speichern“: DeviceRGB, /ColorTransform 1, transform 0 only between the scans
        var rgb = Edv4Progressive(3, i => i == 1 ? EvAdobe(0) : null);
        var exportPage = Edv4Page(rgb, 32, 16, _ => N("DeviceRGB"), parms: Dict(("ColorTransform", PdfInteger.Of(1))));
        var display = Edv4Shown(exportPage);
        using (var doc = PdfDocument.Open(exportPage))
        {
            var exported = ImageExport.Export(doc, E11Source(doc)).Data;
            var first = Edv4FirstScan(exported);
            var before = Edv4AdobeMarkers(exported).Where(m => m.At < first).ToList();
            Assert.Equal(1, Assert.Single(before).Transform);
            Assert.Equal(1, JpegHeader.AdobeTransform(exported));
            Assert.Equal(0, Edv4Worst(display, JpegFile.Decode(exported)!.Pixels));
        }
    }

    // ------------------------------------------------------------ the profile of the JPEG data on export (ITU-T T.872, 6.2)

    /// <summary>
    /// ITU-T T.872, 6.2, sentences 1–2 (outside a PDF the profile in the file gives the colours) with ISO 32000-2, 8.9.5.1 (in a PDF the colour
    /// space decides): „Bild speichern“ of a JPEG that keeps its data, whose data carry a whole profile of their own that is far from sRGB —
    /// <list type="bullet">
    /// <item>DeviceGray with a grey profile of gamma 1 and DeviceRGB with an RGB profile of gamma 1: the file has no profile;</item>
    /// <item>DeviceCMYK (complemented, behind an Adobe marker of transform 0) with a CMYK profile of its own: the file has the CMYK profile the
    /// display takes for a document without output intent, not its own;</item>
    /// <item>ICCBased with three components and the sRGB profile in the data: the file has the profile of the colour space;</item>
    /// </list>
    /// and <see cref="JpegFile.Decode"/> reads the saved file in the colours of the page — which the data with their own profile would not give.
    /// </summary>
    [Fact]
    public void Edv4_ImageExportOfAJpegWithAProfileOfItsOwn_TheColourSpaceDecides()
    {
        // linear RGB with the primaries of sRGB (ITU-R BT.709 under D65), a linear grey, and a CMYK profile of a plain ink model
        var linearRgb = CalibratedProfile.Rgb(Dict(("WhitePoint", Box(0.9505, 1, 1.089)),
            ("Matrix", Box(0.4124, 0.2126, 0.0193, 0.3576, 0.7152, 0.1192, 0.1805, 0.0722, 0.9505))));
        var linearGray = CalibratedProfile.Gray(null);
        var ownCmyk = CmykProfile.Bake((c, m, y, k) => ((1 - c) * (1 - k), (1 - m) * (1 - k), (1 - y) * (1 - k)));
        byte[][] quant = [W.Quant(4), W.Quant(6)];
        var cmyk = W.Baseline(24, 16, W.Components(24, 16, 4, 1, 1, quant), quant, withTables: true, adobe: 0);
        PdfObject Iccbased(TestPdf pdf) => new PdfArray([N("ICCBased"), Ref(pdf.Add(new PdfStream(Dict(("N", PdfInteger.Of(3))), linearRgb)))]);
        foreach (var (what, plain, space, decode, own, expected) in new (string, byte[], Func<TestPdf, PdfObject>, PdfArray?, byte[], byte[])[]
                 {
                     ("DeviceGray", E9EncoderJpeg(24, 16, 1), _ => N("DeviceGray"), null, linearGray, []),
                     ("DeviceRGB", E9EncoderJpeg(24, 16, 3), _ => N("DeviceRGB"), null, linearRgb, []),
                     ("DeviceCMYK", cmyk, _ => N("DeviceCMYK"), Edv4Complemented(), ownCmyk, CmykProfile.Bytes()),
                     ("ICCBased", E9EncoderJpeg(24, 16, 3), Iccbased, null, CalibratedProfile.Srgb(), linearRgb),
                 })
        {
            var jpeg = Edv4WithSegments(plain, JpegIccProfile.Segments(own));
            Assert.Equal(own, Edv4ProfileIn(jpeg));
            var page = Edv4Page(jpeg, 24, 16, space, decode);
            var shown = Edv4Shown(page);
            Assert.True(Edv4Worst(shown, JpegFile.Decode(jpeg)!.Pixels) > 10, $"{what}: das eigene Profil ändert die Farben nicht");
            using var doc = PdfDocument.Open(page);
            var exported = ImageExport.Export(doc, E11Source(doc));
            Assert.Equal(ImageExportFormat.Jpeg, exported.Format);
            Assert.True(expected.AsSpan().SequenceEqual(Edv4ProfileIn(exported.Data)), $"{what}: Profil der gespeicherten Datei");
            var worst = Edv4Worst(shown, JpegFile.Decode(exported.Data)!.Pixels);
            Assert.True(worst <= 2, $"{what}: die gespeicherte Datei weicht um {worst} von der Seite ab");
        }
    }

    // ------------------------------------------------------------ Clean up

    /// <summary>
    /// ITU-T T.872, 6.5.2, sentences 4–5 with the reading AUS-72 (a profile comes from the segments before the first scan) for progressive
    /// data: (a) a profile in two segments, 1 of 2 before the first scan and 2 of 2 between the first and the second scan; (b) a whole profile
    /// in one segment only between the scans; (c) a whole profile before the first scan and another whole one between the scans. Clean up
    /// („Metadaten“) leaves no profile segment behind the first scan, keeps one that makes a profile before it, and the image information of
    /// the cleaned data names the profile that of the source names — none in (a) and (b), sRGB in (c); the samples stay.
    /// </summary>
    [Fact]
    public void Edv4_CleanUpOfAProgressiveJpeg_ProfilePartsBehindTheFirstScanGo()
    {
        var srgb = CalibratedProfile.Srgb();
        var half = srgb.Length / 2;
        var name = ImageMetadata.IccName(srgb);
        Assert.NotNull(name);
        foreach (var (what, data, profile) in new (string, byte[], string?)[]
                 {
                     ("(a)", Edv4Progressive(3, i => i switch { 0 => E11ProfilePart(srgb.AsSpan(..half), 1, 2), 1 => E11ProfilePart(srgb.AsSpan(half..), 2, 2), _ => null }), null),
                     ("(b)", Edv4Progressive(3, i => i == 1 ? E11ProfilePart(srgb, 1, 1) : null), null),
                     ("(c)", Edv4Progressive(3, i => i <= 1 ? E11ProfilePart(srgb, 1, 1) : null), name),
                 })
        {
            Assert.Equal(profile, ImageMetadata.FromJpeg(data)!.IccProfile);
            var cleaned = ObjectMetadata.Jpeg(data) ?? data;
            var first = Edv4FirstScan(cleaned);
            var parts = E11ProfileSegments(cleaned);
            Assert.True(parts.All(p => p.At < first), $"{what}: ein Profilteil hinter dem ersten Scan");
            Assert.Equal(profile is not null, parts.Count > 0);
            Assert.Equal(profile, ImageMetadata.FromJpeg(cleaned)!.IccProfile);
            Assert.Equal(JpegDecoder.Decode(data).Samples, JpegDecoder.Decode(cleaned).Samples);
        }
    }

    /// <summary>
    /// ITU-T T.81, F.2.2.5, sentences 7–8 (in the coded data the only marker is RSTm; at the end of a scan only EOI, DNL or the markers that may
    /// stand before a scan): progressive JPEGs of four scans with an APP1 and a COM segment before the second and before the third scan —
    /// arithmetic coded with restart intervals, and Huffman coded —, cleaned with „Metadaten“. In the cleaned data each scan holds the restart
    /// markers it held, and right behind the first three scans stands the next scan header, behind the last EOI; the samples stay.
    /// </summary>
    [Fact]
    public void Edv4_CleanUpOfMetadataBeforeLaterScans_OnlyRestartMarkersInsideAndTheNextScanBehind()
    {
        byte[][] quant = [W.Quant(2), W.Quant(4)];
        var comps = W.Components(32, 32, 3, 2, 2, quant);
        W.Scan[] scans = [new([0, 1, 2], 0, 0, 0, 0), new([0], 1, 63, 0, 0), new([1], 1, 63, 0, 0), new([2], 1, 63, 0, 0)];
        byte[] metadata = [.. E9Segment(0xE1, [.. "Exif\0\0"u8, .. "DV4KAMERA"u8]), .. E9Segment(0xFE, [.. "DV4KOMMENTAR"u8])];
        byte[]? Before(int i) => i is 1 or 2 ? metadata : null;
        foreach (var (what, plain, data) in new[]
                 {
                     ("arithmetisch", W.Write(32, 32, comps, quant, scans, restartInterval: 2), W.Write(32, 32, comps, quant, scans, restartInterval: 2, beforeScan: Before)),
                     ("Huffman", W.Huffman(32, 32, comps, quant, scans, 0xC2, i => i == 0 ? E3FlatTables : null),
                         W.Huffman(32, 32, comps, quant, scans, 0xC2, i => i == 0 ? E3FlatTables : null, Before)),
                 })
        {
            Assert.Equal(new byte[] { 0xE1, 0xE1 }, Edv4ScanMarkers(data).Take(2).Select(m => m.Behind));
            var cleaned = ObjectMetadata.Jpeg(data);
            Assert.NotNull(cleaned);
            var expected = Edv4ScanMarkers(plain);
            var found = Edv4ScanMarkers(cleaned);
            Assert.Equal(4, found.Count);
            for (var s = 0; s < 4; s++)
            {
                Assert.True(found[s].Inside.All(m => m is >= 0xD0 and <= 0xD7), $"{what}, Scan {s + 1}: andere Marke in den Daten");
                Assert.Equal(expected[s].Inside, found[s].Inside);
                Assert.True(found[s].Behind == (s < 3 ? 0xDA : 0xD9), $"{what}, hinter Scan {s + 1}: X'FF{found[s].Behind:X2}'");
            }
            Assert.Equal(JpegDecoder.Decode(plain).Samples, JpegDecoder.Decode(cleaned).Samples);
        }
    }

    // ------------------------------------------------------------ upsampling (Adobe TN 5116, 15; S-B B81)

    /// <summary>
    /// Adobe TN 5116, 15, Table 2 (maxv 4, vc 2) with S-B B81 and ITU-T T.871, clause 9 (chroma samples centred): Y sampled 1 × 4, Cb and Cr
    /// 1 × 2 — vertically 4 : 2 —, Cb with rows that differ strongly, read with /ColorTransform 0. Each row of the full resolution takes three
    /// quarters of the Cb row it lies in and one quarter of the neighbouring row it is nearer to (the row above for even rows, below for odd
    /// ones); at the top and bottom edge the row itself — within the rounding of one step. Repeating each row would differ by more.
    /// </summary>
    [Fact]
    public void Edv4_VerticalFourToTwo_CentredBetweenTheNeighbouringRows()
    {
        var (upsampled, plane, pw, ph) = Edv4Chroma(16, 64, 1, 4, 1, 2, vertical: true);
        Assert.Equal((16, 32), (pw, ph));
        var repeatedWrong = 0;
        for (var y = 0; y < 64; y++)
        {
            var r = y >> 1;
            var other = (y & 1) == 0 ? Math.Max(r - 1, 0) : Math.Min(r + 1, ph - 1);
            for (var x = 0; x < 16; x++)
            {
                var expected = (3.0 * plane[r * pw + x] + plane[other * pw + x]) / 4;
                var actual = upsampled[y * 16 + x];
                Assert.True(Math.Abs(actual - expected) <= 1, $"Zeile {y}, Spalte {x}: {actual} statt {expected:0.00}");
                if (Math.Abs(plane[r * pw + x] - expected) > 1.5) repeatedWrong++;
            }
        }
        Assert.True(repeatedWrong > 64, $"nur {repeatedWrong} Stellen unterscheiden Mitteln und Wiederholen");
    }

    /// <summary>
    /// Adobe TN 5116, 15, Table 2 (maxv 4, vc 3: the samples 0, 1, 1, 2) with S-B B81: Y sampled 1 × 4, Cb and Cr 1 × 3 — vertically 4 : 3, a
    /// ratio that is no whole number —, read with /ColorTransform 0. Each group of four rows of the full resolution carries the rows 0, 1, 1 and 2
    /// of the three Cb rows of the group as they are, the nearest one (ITU-T T.871, clause 9: samples centred).
    /// </summary>
    [Fact]
    public void Edv4_VerticalFourToThree_EachRowTakesTheNearestRowOfTable2()
    {
        var (upsampled, plane, pw, ph) = Edv4Chroma(8, 64, 1, 4, 1, 3, vertical: true);
        Assert.Equal((8, 48), (pw, ph));
        for (var r = 1; r < ph; r++)
            Assert.False(plane.AsSpan((r - 1) * pw, pw).SequenceEqual(plane.AsSpan(r * pw, pw)), $"Cb-Zeilen {r - 1} und {r} gleich");
        int[] table = [0, 1, 1, 2];
        for (var y = 0; y < 64; y++)
        {
            var r = y / 4 * 3 + table[y % 4];
            Assert.True(upsampled.AsSpan(y * 8, 8).SequenceEqual(plane.AsSpan(r * pw, pw)), $"Zeile {y} trägt nicht die Cb-Zeile {r}");
        }
    }

    /// <summary>
    /// Adobe TN 5116, 15, Table 2 (maxh 4, hc 2) with S-B B81 and ITU-T T.871, clause 9: Y sampled 4 × 1, Cb and Cr 2 × 1 — horizontally 4 : 2 —,
    /// Cb 32 samples wide with columns that differ strongly, read with /ColorTransform 0. Each column of the full resolution takes three quarters
    /// of the Cb column it lies in and one quarter of the neighbouring column it is nearer to; at the left and right edge the column itself —
    /// within the rounding of one step.
    /// </summary>
    [Fact]
    public void Edv4_HorizontalFourToTwo_CentredBetweenTheNeighbouringColumns()
    {
        var (upsampled, plane, pw, ph) = Edv4Chroma(64, 16, 4, 1, 2, 1, vertical: false);
        Assert.Equal((32, 16), (pw, ph));
        var repeatedWrong = 0;
        for (var y = 0; y < 16; y++)
            for (var x = 0; x < 64; x++)
            {
                var i = x >> 1;
                var other = (x & 1) == 0 ? Math.Max(i - 1, 0) : Math.Min(i + 1, pw - 1);
                var expected = (3.0 * plane[y * pw + i] + plane[y * pw + other]) / 4;
                var actual = upsampled[y * 64 + x];
                Assert.True(Math.Abs(actual - expected) <= 1, $"Zeile {y}, Spalte {x}: {actual} statt {expected:0.00}");
                if (Math.Abs(plane[y * pw + i] - expected) > 1.5) repeatedWrong++;
            }
        Assert.True(repeatedWrong > 64, $"nur {repeatedWrong} Stellen unterscheiden Mitteln und Wiederholen");
    }
}
