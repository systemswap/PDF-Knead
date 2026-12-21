using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters.Jpeg;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using W = PdfKnead.Tests.Pdf.TestJpegWriter;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list e1: ISO 32000-2, 7.4.8 (Table 13, /ColorTransform for images of one or two components) and ITU-T T.81,
/// clause 7 (a decoder stores table-specification data of the abbreviated format) — written from the sentences of the standards.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    private static readonly byte[][] E1Quant = [W.Quant(2), W.Quant(4)];

    /// <summary>The segments of a JPEG up to its first scan header: marker, start of the marker, end of the segment.</summary>
    private static List<(byte Marker, int Start, int End)> E1Segments(byte[] jpeg)
    {
        var list = new List<(byte, int, int)>();
        for (var at = 2; at + 3 < jpeg.Length;)
        {
            var marker = jpeg[at + 1];
            var end = at + 2 + (jpeg[at + 2] << 8 | jpeg[at + 3]);
            list.Add((marker, at, end));
            if (marker == 0xDA) break;
            at = end;
        }
        return list;
    }

    // ------------------------------------------------------------ ISO 32000-2, 7.4.8, Table 13

    /// <summary>
    /// ISO 32000-2, 7.4.8, Table 13 (sentences 21T–39T, here the exception of sentence 35): /ColorTransform has no effect on an image of one or
    /// two colour components. A grey image and one with two components, each with /ColorTransform 1 and 0, decode to the same samples as without
    /// the entry; and the copy that image export prepares for other programs gets no Adobe marker for them — the data stays the same array.
    /// </summary>
    [Fact]
    public void E1ColorTransform_OneOrTwoComponents_IgnoredByDecoderAndExport()
    {
        foreach (var components in new[] { 1, 2 })
        {
            var comps = W.Components(24, 16, components, 1, 1, E1Quant);
            var jpeg = W.Baseline(24, 16, comps, E1Quant, withTables: true);
            var plain = JpegDecoder.Decode(jpeg);
            Assert.Equal(components, plain.Channels);
            Assert.False(plain.Damaged);
            foreach (var transform in new[] { 1, 0 })
            {
                Assert.Equal(plain.Samples, JpegDecoder.Decode(jpeg, new JpegOptions(ColorTransform: transform)).Samples);
                var parms = TestPdf.Dict(("ColorTransform", PdfInteger.Of(transform)));
                Assert.Same(jpeg, JpegHeader.Prepare(jpeg, parms, 16));
            }
        }
    }

    /// <summary>The image of the first page of a PDF as the display draws it (RGBA), and the samples redaction takes from it.</summary>
    private static (byte[] Shown, byte[]? Redaction, byte[] Export) E1Ways(byte[] jpeg, int width, int height, string space, PdfObject? transform)
    {
        var parms = transform is null ? null : TestPdf.Dict(("ColorTransform", transform));
        using var doc = PdfDocument.Open(E11Page(jpeg, width, height, space, parms: parms));
        var stream = (PdfStream)doc.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im"))!;
        var shown = PdfImageDecoder.Decode(E11Source(doc), doc)!.Rgba;
        var channels = space == "DeviceCMYK" ? 4 : 3;
        return (shown, ImageBlanker.Jpeg(stream, doc.DecodeStream(stream), channels)?.Samples, JpegHeader.Prepare(jpeg, parms, height));
    }

    /// <summary>
    /// ISO 32000-2, 7.4.8, Table 13 knows /ColorTransform 0 and 1 (S-A A330; docs/FEHLERGEDAECHTNIS.md, No. 1525): another positive integer
    /// counts as 1, a negative one as no entry, and the whole integer counts. An image of three components (YCbCr) and one of four (YCCK) with
    /// 2, 2^32, 1.0 and −1: display, redaction and the copy that image export prepares give what they give with 1 — for −1 what they give
    /// without the entry (with three components the default is 1, with four 0). 2^32 was taken in 32 bits as 0, −1 with four components as 1.
    /// </summary>
    [Theory]
    [InlineData(3, "DeviceRGB")]
    [InlineData(4, "DeviceCMYK")]
    public void E1ColorTransformOutsideZeroAndOne_AsTheReadersRead(int components, string space)
    {
        var jpeg = W.Baseline(24, 16, W.Components(24, 16, components, 1, 1, E1Quant), E1Quant, withTables: true);
        var one = E1Ways(jpeg, 24, 16, space, PdfInteger.Of(1));
        var none = E1Ways(jpeg, 24, 16, space, null);
        Assert.NotEqual(one.Shown, E1Ways(jpeg, 24, 16, space, PdfInteger.Of(0)).Shown);
        foreach (var (value, expected) in new (PdfObject, (byte[] Shown, byte[]? Redaction, byte[] Export))[]
                 {
                     (PdfInteger.Of(2), one), (PdfInteger.Of(1L << 32), one), (new PdfReal(1.0), one), (PdfInteger.Of(-1), none),
                 })
        {
            var ways = E1Ways(jpeg, 24, 16, space, value);
            Assert.True(expected.Shown.SequenceEqual(ways.Shown), $"Anzeige, /ColorTransform {value}");
            Assert.True(expected.Redaction!.SequenceEqual(ways.Redaction!), $"Schwärzen, /ColorTransform {value}");
            Assert.True(expected.Export.SequenceEqual(ways.Export), $"Export, /ColorTransform {value}");
        }
    }

    /// <summary>
    /// ISO 32000-2, 7.4.8, sentence 6 allows one, three or four components; its first edition and Adobe TN 5116 two as well, and PDF-Knead reads
    /// them (S-A A331). An image of two components in a DeviceN space of two colorants (a calculator function: cyan and magenta as they are)
    /// is drawn as the same samples are drawn without compression, and is not reported damaged.
    /// </summary>
    [Fact]
    public void E1TwoComponents_ReadInAColourSpaceOfTwo()
    {
        var jpeg = W.Baseline(24, 16, W.Components(24, 16, 2, 1, 1, E1Quant), E1Quant, withTables: true);
        var decoded = JpegDecoder.Decode(jpeg);
        Assert.Equal(2, decoded.Channels);
        Assert.False(decoded.Damaged);
        byte[] Shown(byte[] data, bool dct)
        {
            var pdf = new TestPdf();
            static PdfArray Pairs(int n) => new(Enumerable.Range(0, 2 * n).Select(i => (PdfObject)PdfInteger.Of(i % 2)).ToList());
            var tint = pdf.Add(new PdfStream(TestPdf.Dict(("FunctionType", PdfInteger.Of(4)), ("Domain", Pairs(2)), ("Range", Pairs(4))),
                "{ 0 0 }"u8.ToArray()));
            var names = new PdfArray([TestPdf.N("Cyan"), TestPdf.N("Magenta")]);
            var space = new PdfArray([TestPdf.N("DeviceN"), names, TestPdf.N("DeviceCMYK"), TestPdf.Ref(tint)]);
            var dict = TestPdf.Dict(("Type", TestPdf.N("XObject")), ("Subtype", TestPdf.N("Image")), ("Width", PdfInteger.Of(24)),
                ("Height", PdfInteger.Of(16)), ("BitsPerComponent", PdfInteger.Of(8)), ("ColorSpace", space));
            if (dct) dict.Set(PdfName.Filter, TestPdf.N("DCTDecode"));
            using var doc = PdfDocument.Open(ImageInfoTests.OnePage("q 96 0 0 64 100 100 cm /Im Do Q", [("Im", new PdfStream(dict, data))], pdf));
            return PdfImageDecoder.Decode(E11Source(doc), doc)!.Rgba;
        }
        Assert.Equal(Shown(decoded.Samples, dct: false), Shown(jpeg, dct: true));
    }

    // ------------------------------------------------------------ ITU-T T.81, clause 7

    /// <summary>
    /// ITU-T T.81, clause 7, sentence 6 b) with c): a decoder accepts and stores table-specification data in the abbreviated format (B.5: SOI,
    /// tables, EOI) and decodes compressed image data in the abbreviated format (B.4: without the tables) with the tables installed before.
    /// A DCT stream of a table part (SOI, DQT, DHT, EOI) and an image part without DQT and DHT decodes to the samples of the image with its
    /// tables, nothing reported damaged. The Huffman tables are not the typical tables of T.81, K.3, so that the image part cannot be read
    /// with those either.
    /// </summary>
    [Fact]
    public void E1TableSpecificationThenAbbreviatedImage_DecodedWithTheStoredTables()
    {
        var (complete, tablePart, imagePart) = E1TablePartAndImagePart([]);
        var reference = JpegDecoder.Decode(complete);
        Assert.False(reference.Damaged);
        Assert.Throws<JpegException>(() => JpegDecoder.Decode(tablePart));   // a table part alone holds no image

        var image = JpegDecoder.Decode([.. tablePart, .. imagePart]);
        Assert.False(image.Damaged);
        Assert.Equal((24, 16), (image.Width, image.Height));
        Assert.Equal(reference.Samples, image.Samples);
    }

    /// <summary>
    /// ITU-T T.81, B.5 with clause 7, sentence 6 (ways „Bereinigen“ and „Dokumenteigenschaften und Metadaten“): the EOI of table-specification
    /// data ends no image, and the SOI of the image part stands alone. Removing the metadata of a DCT stream of a table part and an image part
    /// in the abbreviated format drops the comment of the image part and nothing else — the cleaned stream decodes to the samples of the
    /// uncleaned one —, and the same stream without the comment has no metadata to remove (docs/FEHLERGEDAECHTNIS.md, No. 1529).
    /// </summary>
    [Fact]
    public void E1TableSpecificationThenAbbreviatedImage_KeptWholeByTheCleanup()
    {
        byte[] comment = [0xFF, 0xFE, 0x00, 0x06, (byte)'n', (byte)'o', (byte)'t', (byte)'e'];
        var (_, tablePart, imagePart) = E1TablePartAndImagePart(comment);
        byte[] stream = [.. tablePart, .. imagePart];

        var cleaned = ObjectMetadata.Jpeg(stream);
        Assert.NotNull(cleaned);
        Assert.Equal(stream.Length - comment.Length, cleaned.Length);
        Assert.Equal(JpegDecoder.Decode(stream).Samples, JpegDecoder.Decode(cleaned).Samples);

        var (_, _, plainImage) = E1TablePartAndImagePart([]);
        Assert.Null(ObjectMetadata.Jpeg([.. tablePart, .. plainImage]));
    }

    /// <summary>
    /// A baseline JPEG of 24 × 16 samples split in the abbreviated formats of ITU-T T.81, B.4 and B.5: a table part (SOI, DQT, DHT, EOI) and an
    /// image part without DQT and DHT, <paramref name="behindStart"/> right after its SOI. The Huffman tables are not the typical tables of
    /// T.81, K.3, so that the image part cannot be read with those either.
    /// </summary>
    private static (byte[] Complete, byte[] TablePart, byte[] ImagePart) E1TablePartAndImagePart(byte[] behindStart)
    {
        var comps = W.Components(24, 16, 1, 1, 1, E1Quant);
        var complete = W.Huffman(24, 16, comps, [E1Quant[0]], [new W.Scan([0], 0, 63, 0, 0)], 0xC0,
            index => index == 0 ? new() { [(0, 0)] = W.Flat(false), [(1, 0)] = W.Flat(true) } : null);
        var segments = E1Segments(complete);
        var tables = segments.Where(s => s.Marker is 0xDB or 0xC4).ToList();
        Assert.Contains(tables, s => s.Marker == 0xDB);
        Assert.Contains(tables, s => s.Marker == 0xC4);
        byte[] tablePart = [0xFF, 0xD8, .. tables.SelectMany(s => complete[s.Start..s.End]), 0xFF, 0xD9];
        var imagePart = new List<byte> { 0xFF, 0xD8 };
        imagePart.AddRange(behindStart);
        var from = 2;
        foreach (var (_, start, end) in tables)
        {
            imagePart.AddRange(complete[from..start]);
            from = end;
        }
        imagePart.AddRange(complete[from..]);
        return (complete, tablePart, [.. imagePart]);
    }

    /// <summary>
    /// ITU-T T.81, B.2.5 (ways „Anmerkungen und Formulare bearbeiten“ and „Scannen“): the number of lines of a DNL segment after the first scan
    /// counts for the bounds on the image size, as for the decoder — a colour glyph whose JPEG says 0 lines or 8 in its frame header and 65 535
    /// in a DNL segment is over the bound of a glyph, a scanned page of a few hundred bytes claiming 128 × 65 535 pixels is damaged.
    /// </summary>
    [Fact]
    public void E1_DnlLinesOverTheBound_GlyphAndScanRefused()
    {
        var whole = W.Baseline(128, 8, W.Components(128, 8, 3, 1, 1, E1Quant), [E1Quant[0], E1Quant[1]], withTables: true);
        var tall = E7WithDnl(whole, 65_535);
        var sof = E7Marker(tall, 0xC0);
        var header = tall.ToArray();
        (header[sof + 5], header[sof + 6]) = (0, 8);
        Assert.True(128L * 65_535 > PdfKnead.Core.Fonts.ColorGlyphs.MaxGlyphPixels);
        Assert.NotNull(PdfKnead.Core.Fonts.ColorGlyphs.Jpeg(whole));
        foreach (var jpeg in new[] { tall, header })
        {
            Assert.Equal(65_535, JpegDecoder.ReadFrame(jpeg)!.Value.Height);
            Assert.Null(PdfKnead.Core.Fonts.ColorGlyphs.Jpeg(jpeg));
            Assert.ThrowsAny<PdfKnead.Core.Scanning.ScanException>(() => PdfKnead.Core.Scanning.Escl.EsclImage.Decode(jpeg, "image/jpeg", 300));
        }
    }

    // ------------------------------------------------------------ JPEG files put into the document (No. 1524)

    /// <summary>
    /// ITU-T T.81 for a JPEG file put into the document (insert, replace an image, signature, stamp): it is read by the decoder that reads the
    /// JPEG streams of the PDF. A file cut off within its scan is refused with the reason, as a damaged PNG (docs/FEHLERGEDAECHTNIS.md,
    /// No. 1473); the whole file gives the decoder's samples; a linear grey profile in the file makes 128 into 188 in sRGB (ITU-T T.872, 6.5.2).
    /// </summary>
    [Fact]
    public void E1JpegFileToInsert_ReadByTheOwnDecoder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pdf-knead-tests");
        Directory.CreateDirectory(dir);
        var files = new List<string>();
        string File(byte[] data)
        {
            var file = Path.Combine(dir, $"jpeg-{Guid.NewGuid():N}.jpg");
            System.IO.File.WriteAllBytes(file, data);
            files.Add(file);
            return file;
        }
        try
        {
            var whole = W.Baseline(64, 64, W.Components(64, 64, 1, 1, 1, E1Quant), E1Quant, withTables: true);
            var scan = E1Segments(whole).Single(s => s.Marker == 0xDA).End;
            Assert.Null(Services.ImageLoader.Load(File(whole[..(scan + (whole.Length - scan) / 2)]), Services.ImageLoader.MaxSide, out var refusal));
            Assert.Equal(Core.Localization.Tr.T("Das Bild ist beschädigt oder unvollständig."), refusal);
            var image = Services.ImageLoader.Load(File(whole), Services.ImageLoader.MaxSide, out refusal);
            Assert.Null(refusal);
            Assert.NotNull(image);
            var samples = JpegDecoder.Decode(whole).Samples;
            for (var i = 0; i < samples.Length; i++) Assert.Equal(samples[i], image.Pixels[i * 4]);
            var linear = ImageInfoTests.WithSegments(E11FlatJpeg([128]), E11ProfilePart(Core.Pdf.Graphics.Icc.CalibratedProfile.Gray(null), 1, 1));
            Assert.InRange(Services.ImageLoader.Load(File(linear), Services.ImageLoader.MaxSide)!.Pixels[0], 185, 191);
        }
        finally
        {
            foreach (var file in files) System.IO.File.Delete(file);
        }
    }
}
