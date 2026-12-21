using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters.Jpeg;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Core.Printing;
using PdfKnead.Core.Scanning;
using PdfKnead.Rendering;
using SkiaSharp;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list e4: ITU-T T.81, B.3 (the hierarchical mode and its DHP segment), B.5 (table-specification data alone) and
/// Annex E (the control procedures of encoding and decoding) — written from the sentences of the standard. <see cref="E4WrittenJpegs"/>
/// collects the JPEGs of every way PDF-Knead writes one through the codec of the graphics library.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>
    /// A page with a colour gradient, a grey gradient and a filled red area (so that a page image has colour, edges and flat parts), and a
    /// thin black line: the compact way lays the line into a mask of its own and writes the rest as background — a page of images and areas
    /// alone it writes as one image like the other way, and the background (grey or colour) would never be written.
    /// </summary>
    private static byte[] E4Page(bool grey)
    {
        var rgb = new byte[64 * 64 * 3];
        var gray = new byte[64 * 64];
        for (var y = 0; y < 64; y++)
            for (var x = 0; x < 64; x++)
            {
                (rgb[(y * 64 + x) * 3], rgb[(y * 64 + x) * 3 + 1], rgb[(y * 64 + x) * 3 + 2]) = ((byte)(x * 4), (byte)(y * 4), 90);
                gray[y * 64 + x] = (byte)((x + y) * 2);
            }
        PdfStream Image(byte[] data, string space) => TestPdf.FlateStream(data, TestPdf.Dict(("Type", TestPdf.N("XObject")),
            ("Subtype", TestPdf.N("Image")), ("Width", PdfInteger.Of(64)), ("Height", PdfInteger.Of(64)), ("BitsPerComponent", PdfInteger.Of(8)),
            ("ColorSpace", TestPdf.N(space))));
        return grey
            ? ImageInfoTests.OnePage("q 300 0 0 300 100 400 cm /Gr Do Q 0 G 1 w 100 300 m 400 300 l S", ("Gr", Image(gray, "DeviceGray")))
            : ImageInfoTests.OnePage("q 200 0 0 200 50 500 cm /Im Do Q q 200 0 0 200 300 500 cm /Gr Do Q 0.9 0.2 0.1 rg 50 100 450 250 re f "
                + "0 G 1 w 50 450 m 500 450 l S",
                ("Im", Image(rgb, "DeviceRGB")), ("Gr", Image(gray, "DeviceGray")));
    }

    /// <summary>The stored data of every DCTDecode image on the pages of a PDF.</summary>
    private static List<byte[]> E4DctImages(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        var list = new List<byte[]>();
        foreach (var page in doc.Pages)
            if (page.Resources?.GetDictionary(PdfName.Get("XObject")) is { } xobjects)
                foreach (var key in xobjects.Keys)
                    if (xobjects.Get(key) is PdfStream s && s.Dictionary.Get(PdfName.Filter) is PdfName { Value: "DCTDecode" })
                        list.Add(doc.GetRawStreamData(s));
        return list;
    }

    /// <summary>
    /// The JPEGs of every way PDF-Knead writes one through the codec: the codec itself (compressing, cropping, inserting; grey and colour at
    /// three qualities), a scanned page (grey and colour), a page image exported as JPEG, a page written as image (the way of „Seiten als
    /// Bild“ and of redaction written as image; also compact, where the background is a JPEG, grey and colour), a sheet of the raster
    /// print path, and the cut parts of „Bereinigen“ (hidden parts of images, without and with a soft mask) and of „Text und Bilder
    /// bearbeiten“, grey and colour (<see cref="TeCutJpegs"/>).
    /// </summary>
    private static List<(string Name, byte[] Jpeg)> E4WrittenJpegs()
    {
        var list = E2CodecJpegs().Select(j => ("Codec, " + j.Name, j.Jpeg)).ToList();

        var grey = new byte[50 * 30];
        var colour = new byte[50 * 30 * 3];
        for (var i = 0; i < grey.Length; i++)
        {
            grey[i] = (byte)(i * 7 % 251);
            (colour[i * 3], colour[i * 3 + 1], colour[i * 3 + 2]) = ((byte)(i % 50 * 5), (byte)(i / 50 * 8), (byte)(i * 13 % 256));
        }
        list.Add(("Scan, grau", ScanPdf.Jpeg(new ScannedImage(50, 30, 1, 300, grey), 85)));
        list.Add(("Scan, farbig", ScanPdf.Jpeg(new ScannedImage(50, 30, 3, 300, colour), 85)));

        using (var bitmap = new SKBitmap(new SKImageInfo(48, 40, SKColorType.Rgba8888, SKAlphaType.Opaque)))
        {
            for (var y = 0; y < 40; y++)
                for (var x = 0; x < 48; x++)
                    bitmap.SetPixel(x, y, new SKColor((byte)(x * 5), (byte)(y * 6), (byte)((x ^ y) * 4)));
            using var raster = new PageImageWriter.BitmapRaster(bitmap, 96);
            using var file = new MemoryStream();
            PageImageWriter.Encode(raster, new PageImageSettings(PageImageFormat.Jpeg, Quality: 90), file);
            list.Add(("Seitenbild", file.ToArray()));
        }

        foreach (var (name, settings, greyPage) in new[]
                 {
                     ("Seite als Bild", new RasterSettings(Dpi: 72), false),
                     ("Seite als Bild, kompakt, farbig", new RasterSettings(Dpi: 72, Compact: true), false),
                     ("Seite als Bild, kompakt, grau", new RasterSettings(Dpi: 72, Compact: true), true),
                 })
        {
            using var doc = PdfDocument.Open(E4Page(greyPage));
            using var output = new MemoryStream();
            RasterExport.Write(PageItem.From(doc), output, settings);
            var images = E4DctImages(output.ToArray());
            Assert.True(images.Count > 0, name);
            if (settings.Compact)
            {
                // the line in a mask of its own, the rest as background: more than the one image of a page written whole
                using var written = PdfDocument.Open(output.ToArray());
                Assert.True(written.Pages[0].Resources?.GetDictionary(PdfName.Get("XObject"))?.Keys.Count() > 1, $"{name}: nicht getrennt");
                Assert.Equal(greyPage ? 1 : 3, E2Segments(images[0]).Single(s => s.Marker == 0xC0).Content[5]);
            }
            list.AddRange(images.Select(j => (name, j)));
        }

        using (var doc = PdfDocument.Open(E4Page(false)))
        using (var pages = PrintPages.Prepare(doc, PageItem.From(doc)))
        {
            var layout = PrintLayout.Arrange([pages.Size(0)], new PrintLayoutOptions());
            using var sheets = new PrintJobSheets(pages, layout, [0]);
            using var output = new MemoryStream();
            sheets.WriteRasterPdf([0], 72, output, CancellationToken.None);
            var images = E4DctImages(output.ToArray());
            Assert.Single(images);
            list.Add(("Druckbogen", images[0]));
        }
        list.AddRange(TeCutJpegs());
        return list;
    }

    // ------------------------------------------------------------ B.3, B.5

    /// <summary>
    /// ITU-T T.81, B.3.1, sentences 10, 12–13 and 15–17, and B.3.2, sentences 1–4: the hierarchical mode is marked by a DHP segment before the
    /// first frame, and its frames follow it; the hierarchical process is one PDF-Knead's decoder does not embody (ISO 32000-2, 7.4.8, Adobe
    /// TN 5116: DHP is not decoded, a compressed image with it is rejected). A DHP segment before a single SOF0 frame with its scan makes the
    /// data a hierarchical sequence — refused like any other, not drawn as a non-hierarchical image; without the DHP segment the image decodes.
    /// </summary>
    [Fact]
    public void E4HierarchicalSegmentBeforeASingleFrame_Refused()
    {
        var dhp = E3Segment(0xDE, 8, 0, 8, 0, 16, 1, 1, 0x11, 0);
        Assert.False(JpegDecoder.Decode(E3Jpeg(E3Dqt, E3Dht, E3Sof(0xC0, 16, 8), E3Sos(1), [0x00])).Damaged);
        Assert.Throws<JpegException>(() => JpegDecoder.Decode(E3Jpeg(E3Dqt, E3Dht, dhp, E3Sof(0xC0, 16, 8), E3Sos(1), [0x00])));
    }

    /// <summary>
    /// ITU-T T.81, B.5, sentences 1–3 (the case of no frame): compressed image data without a frame only conveys tables or miscellaneous
    /// segments — the abbreviated format for table-specification data (Figure B.15: SOI, tables, EOI). Such data alone holds no image: SOI, DQT,
    /// DHT, EOI is refused by the decoder (no frame header), never read as an image.
    /// </summary>
    [Fact]
    public void E4TableSpecificationDataAlone_RefusedAsNoImage()
    {
        Assert.Throws<JpegException>(() => JpegDecoder.Decode(E3Jpeg(E3Dqt, E3Dht)));
        Assert.Null(JpegDecoder.ReadFrame(E3Jpeg(E3Dqt, E3Dht)));
    }

    // ------------------------------------------------------------ E.1

    /// <summary>
    /// ITU-T T.81, E.1.1, sentences 1–6 (Figure E.1): encoding an image appends SOI, encodes the frame and appends EOI. Every JPEG PDF-Knead
    /// writes through the codec — compressing and cropping, scanning, exporting a page image, writing pages as image, printing as image —
    /// begins with SOI (X'FFD8'), holds one frame header and ends with EOI (X'FFD9').
    /// </summary>
    [Fact]
    public void E4WrittenJpegs_BeginWithSoiOneFrameEndWithEoi()
    {
        foreach (var (name, jpeg) in E4WrittenJpegs())
        {
            Assert.True(jpeg[..2].SequenceEqual(new byte[] { 0xFF, 0xD8 }), name);
            Assert.True(jpeg[^2..].SequenceEqual(new byte[] { 0xFF, 0xD9 }), name);
            Assert.Single(E2Segments(jpeg), s => s.Marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC));
        }
    }

    /// <summary>
    /// ITU-T T.81, E.1.2, sentences 2, 3 and 5–14 (Figure E.2): a frame is encoded as its frame header and then its scans, a DNL segment only
    /// after the first scan. A JPEG in a PDF with 0 lines in its frame header and its 8 lines in a DNL segment after the scan, exported as image
    /// (the copy for other programs): the frame header has 8 lines, no DNL segment is left, the scans follow the frame header, and the
    /// samples are those of the original.
    /// </summary>
    [Fact]
    public void E4ExportOfAJpegWithItsLinesInADnl_LinesInTheFrameHeader()
    {
        var original = E2CodecJpegs().First().Jpeg;
        var height = JpegDecoder.ReadFrame(original)!.Value.Height;
        var sof = E1Segments(original).Single(s => s.Marker == 0xC0).Start;
        var zeroLines = (byte[])[.. original[..^2], .. E3Segment(0xDC, (byte)(height >> 8), (byte)height), 0xFF, 0xD9];
        (zeroLines[sof + 5], zeroLines[sof + 6]) = (0, 0);
        var exported = JpegHeader.Prepare(zeroLines, null, height);
        Assert.Equal(height, JpegDecoder.ReadFrame(exported)!.Value.Height);
        var segments = E2Segments(exported);
        Assert.DoesNotContain(segments, s => s.Marker == 0xDC);
        Assert.True(segments.FindIndex(s => s.Marker == 0xC0) < segments.FindIndex(s => s.Marker == 0xDA));
        Assert.Equal(JpegDecoder.Decode(original).Samples, JpegDecoder.Decode(exported).Samples);
    }

    // ------------------------------------------------------------ E.2.1

    /// <summary>
    /// ITU-T T.81, E.2.1, sentences 3, 23 and 30–32 (the other case: data that do not begin with SOI): the first marker must be SOI — data
    /// without it at the start are an error condition. The display reads past bytes before SOI (S-A A14), but a JPEG exported as image is a file
    /// for other programs: from a PDF whose DCT data have two line feeds and four other bytes before SOI, the exported file begins with
    /// X'FFD8' and is exactly the JPEG.
    /// </summary>
    [Fact]
    public void E4ExportOfAJpegWithBytesBeforeItsStart_BeginsWithSoi()
    {
        var jpeg = E2CodecJpegs().Skip(4).First().Jpeg;   // colour, quality 90
        var frame = JpegDecoder.ReadFrame(jpeg)!.Value;
        var image = ImageInfoTests.JpegImage([(byte)'\n', (byte)'\n', 1, 2, 3, 4, .. jpeg], frame.Width, frame.Height);
        using var doc = PdfDocument.Open(ImageInfoTests.OnePage("q 67 0 0 45 100 100 cm /Im Do Q", ("Im", image)));
        var list = PageInterpreter.Build(doc, doc.Pages[0]);
        var item = list.Items.Span.ToArray().First(i => i.Kind == DisplayItemKind.Image);
        var exported = ImageExport.Export(doc, list.Images[item.Image]);
        Assert.Equal(ImageExportFormat.Jpeg, exported.Format);
        Assert.True(exported.Data[..2].SequenceEqual(new byte[] { 0xFF, 0xD8 }), $"beginnt mit {Convert.ToHexString(exported.Data[..4])}");
        Assert.Equal(jpeg, exported.Data);
    }

    /// <summary>
    /// ITU-T T.81, E.2.1, sentence 23: optional X'FF' fill bytes before a marker are discarded before it is determined which marker is
    /// present. „Bereinigen: Metadaten“ finds a comment and an Exif segment behind fill bytes as without them: both are gone, only fill bytes
    /// (X'FF') stand where they were, and the image decodes to the same samples.
    /// </summary>
    [Fact]
    public void E4FillBytesBeforeMetadataSegments_RemovedByCleanup()
    {
        var jpeg = E2CodecJpegs().First().Jpeg;
        byte[] withFill = [.. jpeg[..2], 0xFF, 0xFF, 0xFF, .. E3Segment(0xFE, [.. "E4KOMMENTARGEHEIM"u8]), 0xFF, 0xFF,
            .. E3Segment(0xE1, [.. "Exif\0\0"u8, .. "E4KAMERAGEHEIM"u8]), .. jpeg[2..]];
        var cleaned = ObjectMetadata.Jpeg(withFill);
        Assert.NotNull(cleaned);
        Assert.Equal(-1, cleaned.AsSpan().IndexOf("E4KOMMENTARGEHEIM"u8));
        Assert.Equal(-1, cleaned.AsSpan().IndexOf("E4KAMERAGEHEIM"u8));
        Assert.Equal(jpeg.Length + 5, cleaned.Length);   // the five fill bytes stay, they are allowed before any marker
        Assert.Equal(JpegDecoder.Decode(jpeg).Samples, JpegDecoder.Decode(cleaned).Samples);
    }
}
