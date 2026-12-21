using System.Text;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters.Jpeg;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Rendering;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, part M2e, the tests that came with taking its rows over: ITU-T T.81, A.2.4 (completion of partial MCUs) on the
/// side of writing — what the encoder of the graphics library writes for PDF-Knead; the written frame header is enlarged to whole MCUs, so
/// the decoder shows the samples the encoder added. Then what every way of writing a JPEG gives (the level shift of A.3.1, the
/// subsampling TN 5116 recommends, the place of the JFIF marker), and the extension segments „Bereinigen“ removes.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// ITU-T T.81, A.2.4, Satz 6 (H-Soll): incomplete MCUs should be completed by replicating the right-most column and the bottom line of
    /// each component. The codec (`SkiaImageCodec`, the one encoder of PDF-Knead) writes an image of 13 × 11 samples, dark except for a bright
    /// last column and a bright last line; the frame header of the written data is then set to 16 × 16 — whole MCUs for grey (8 × 8) and for
    /// colour (4:2:0, 16 × 16) — and the decoder reads the added samples. They carry the bright value of the edge: a completion by mirroring
    /// would make the first added column dark, one by zeros all of them.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void TeEncoderCompletesPartialMcus_ByReplicatingTheLastColumnAndLine(int components)
    {
        const int width = 13, height = 11, whole = 16, dark = 40, bright = 210;
        var samples = new byte[width * height * components];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                for (var c = 0; c < components; c++)
                    samples[(y * width + x) * components + c] = x == width - 1 || y == height - 1 ? (byte)bright : (byte)dark;
        var jpeg = SkiaImageCodec.Instance.EncodeJpeg(width, height, components, samples, 95);
        Assert.NotNull(jpeg);

        // the frame header (SOF0): length, precision, Y (lines), X (samples per line)
        var at = TeSegment(jpeg, 0xC0);
        Assert.Equal(height, (jpeg[at + 5] << 8) | jpeg[at + 6]);
        Assert.Equal(width, (jpeg[at + 7] << 8) | jpeg[at + 8]);
        var enlarged = (byte[])jpeg.Clone();
        enlarged[at + 5] = 0;
        enlarged[at + 6] = whole;
        enlarged[at + 7] = 0;
        enlarged[at + 8] = whole;

        var image = JpegDecoder.Decode(enlarged);
        Assert.False(image.Damaged);
        Assert.Equal(whole, image.Width);
        Assert.Equal(whole, image.Height);
        for (var y = 0; y < whole; y++)
            for (var x = 0; x < whole; x++)
            {
                if (x < width && y < height)
                    continue;
                for (var c = 0; c < image.Channels; c++)
                {
                    var value = image.Samples[(y * whole + x) * image.Channels + c];
                    Assert.True(value > (dark + bright) / 2, $"{components} Komponenten: ergänzter Wert {value} bei x {x}, y {y}, Kanal {c}");
                }
            }
    }

    /// <summary>
    /// ITU-T T.81, A.3.1, Satz 1: before the FDCT the encoder makes the unsigned samples signed by subtracting 2^(P−1) — 128 at 8 bits —, and
    /// the decoder adds it back after the IDCT. Every way PDF-Knead writes a JPEG on besides the codec itself (<see cref="E4WrittenJpegs"/>:
    /// scanning, the page image, pages as image as flattening and redaction write them, the compact background, the print sheet) is given
    /// samples near black, and its JPEG, read by the own decoder as it stands (/ColorTransform 0: Y, Cb and Cr not converted), keeps dark
    /// samples of Y. Without the shift the decoder's addition would lift every sample by 128, and no Y would fall below 128.
    /// </summary>
    [Fact]
    public void TeJpegsOfEveryWayOfWriting_SamplesShiftedBeforeTheTransform()
    {
        foreach (var (name, jpeg) in E4WrittenJpegs().Where(j => !j.Name.StartsWith("Codec", StringComparison.Ordinal)))
        {
            var image = JpegDecoder.Decode(jpeg, new JpegOptions(ColorTransform: 0));
            var darkest = 255;
            for (var i = 0; i < image.Samples.Length; i += image.Channels)
                darkest = Math.Min(darkest, image.Samples[i]);
            Assert.True(darkest < 64, $"{name}: das dunkelste Y hat {darkest}");
        }
    }

    /// <summary>
    /// Adobe TN 5116, section 21, Satz 17 (Soll): applications should subsample heavily and win back part of the lost quality with smaller
    /// quantisers. Every colour JPEG of every way PDF-Knead writes (<see cref="E4WrittenJpegs"/>: the codec at three qualities, scanning, the
    /// page image, pages as image, the compact background, the print sheet) has three components, Y at 2 × 2 and Cb and Cr at 1 × 1 sampling
    /// factors in its frame header: the colour components at half the resolution in both directions (4:2:0).
    /// </summary>
    [Fact]
    public void TeJpegsOfEveryWayOfWriting_ColourSubsampledTwoToOne()
    {
        var colour = 0;
        foreach (var (name, jpeg) in E4WrittenJpegs())
        {
            var frame = E2Segments(jpeg).Single(s => s.Marker == 0xC0).Content;
            if (frame[5] == 1)
                continue;
            Assert.Equal(3, frame[5]);
            Assert.True((frame[7], frame[10], frame[13]) == (0x22, 0x11, 0x11),
                $"{name}: Abtastfaktoren {frame[7]:X2} {frame[10]:X2} {frame[13]:X2}");
            colour++;
        }
        Assert.True(colour >= 7, $"{colour} farbige Bilder");
    }

    /// <summary>
    /// ITU-T T.871, 6.3, Satz 1, JFIF 1.02, section 2, Satz 5, and Adobe TN 5116, section 20, Satz 6: the JFIF APP0 marker follows SOI
    /// immediately, before any other APP0 marker, and extension markers only right behind it. Every JPEG of every way PDF-Knead writes
    /// (<see cref="E4WrittenJpegs"/>; the page image with its density written into the marker) begins with SOI and the JFIF marker, and no
    /// other APP0 marker follows: PDF-Knead writes no extension.
    /// </summary>
    [Fact]
    public void TeJpegsOfEveryWayOfWriting_JfifRightAfterSoi()
    {
        foreach (var (name, jpeg) in E4WrittenJpegs())
        {
            Assert.True(jpeg[2] == 0xFF && jpeg[3] == 0xE0 && jpeg.AsSpan(6, 5).SequenceEqual("JFIF\0"u8), $"{name}: keine JFIF-Marke hinter SOI");
            Assert.Single(E2Segments(jpeg), s => s.Marker == 0xE0);
        }
    }

    /// <summary>
    /// ITU-T T.871, 6.4, Sätze 1–3, and JFIF 1.02, section 2, Sätze 17–21: extension segments (APP0 „JFXX“) follow the JFIF marker, and a
    /// decoder passes over those it does not support. PDF-Knead writes none; „Bereinigen: Metadaten“ removes them — the thumbnail of one can
    /// show what the image showed before it was cropped. A JPEG of the codec with a JFXX extension (a thumbnail of 1 × 1 RGB pixel) right
    /// behind its JFIF marker comes out as the JPEG was before: JFIF right after SOI, no JFXX. Without the extension nothing is removed.
    /// </summary>
    [Fact]
    public void TeCleaning_ExtensionSegmentRemoved_JfifStaysRightAfterSoi()
    {
        var jpeg = E2CodecJpegs().First().Jpeg;
        var behindJfif = 4 + ((jpeg[4] << 8) | jpeg[5]);
        var withExtension = (byte[])[.. jpeg[..behindJfif], .. E9Segment(0xE0, [.. "JFXX\0"u8, 0x13, 1, 1, 200, 100, 50]), .. jpeg[behindJfif..]];
        Assert.False(JpegDecoder.Decode(withExtension).Damaged);

        var cleaned = Assert.IsType<byte[]>(ObjectMetadata.Jpeg(withExtension));
        Assert.Equal(-1, cleaned.AsSpan().IndexOf("JFXX"u8));
        Assert.Equal(jpeg, cleaned);
        Assert.Null(ObjectMetadata.Jpeg(jpeg));
    }

    /// <summary>
    /// The JPEGs of the ways that cut an image and write the cut part through the codec: „Bereinigen“ with „Verdeckte Teile von Bildern“ for an
    /// image whose right half its clip hides — without a mask (the image cut in its own data) and with a finer soft mask (the JPEG cut beside
    /// its mask) —, and the cut of „Text und Bilder bearbeiten“; grey and colour.
    /// </summary>
    private static IEnumerable<(string Name, byte[] Jpeg)> TeCutJpegs()
    {
        foreach (var components in new[] { 1, 3 })
        {
            var colour = components == 3 ? "farbig" : "grau";
            var samples = new byte[40 * 40 * components];
            for (var p = 0; p < 1600; p++)
                for (var c = 0; c < components; c++) samples[p * components + c] = (byte)((p % 40 * 5 + p / 40 * 3 + c * 70) % 256);
            var jpeg = SkiaImageCodec.Instance.EncodeJpeg(40, 40, components, samples, 90)!;
            var space = components == 3 ? "DeviceRGB" : "DeviceGray";
            foreach (var masked in new[] { false, true })
                yield return ($"Bereinigen, verdeckter Teil, {(masked ? "mit" : "ohne")} Maske, {colour}", TeHiddenPartCut(jpeg, space, masked));
            yield return ($"Text und Bilder bearbeiten, zugeschnitten, {colour}", TeCropped(jpeg, space));
        }
    }

    /// <summary>A 40 × 40 DCT image in the colour space, with a soft mask of 80 × 80 where <paramref name="masked"/>.</summary>
    private static PdfStream TeImage(TestPdf pdf, byte[] jpeg, string space, bool masked)
    {
        var dict = TestPdf.Dict(("Type", TestPdf.N("XObject")), ("Subtype", TestPdf.N("Image")), ("Width", PdfInteger.Of(40)),
            ("Height", PdfInteger.Of(40)), ("ColorSpace", TestPdf.N(space)), ("BitsPerComponent", PdfInteger.Of(8)), ("Filter", TestPdf.N("DCTDecode")));
        if (masked)
        {
            var alpha = new byte[80 * 80];
            for (var i = 0; i < alpha.Length; i++) alpha[i] = (byte)(i % 80 < 70 ? 255 : 0);
            var mask = pdf.Add(TestPdf.FlateStream(alpha, TestPdf.Dict(("Type", TestPdf.N("XObject")), ("Subtype", TestPdf.N("Image")),
                ("Width", PdfInteger.Of(80)), ("Height", PdfInteger.Of(80)), ("ColorSpace", TestPdf.N("DeviceGray")), ("BitsPerComponent", PdfInteger.Of(8)))));
            dict.Set(PdfName.Get("SMask"), TestPdf.Ref(mask));
        }
        return new PdfStream(dict, jpeg);
    }

    /// <summary>The image drawn 200 × 200 with its right half kept by the clip, cleaned with „Verdeckte Teile von Bildern“: the JPEG written.</summary>
    private static byte[] TeHiddenPartCut(byte[] jpeg, string space, bool masked)
    {
        var pdf = TestPdf.Simple(1);
        var image = pdf.Add(TeImage(pdf, jpeg, space, masked));
        pdf.Replace(4, TestPdf.FlateStream(Encoding.ASCII.GetBytes("q 200 400 100 200 re W n q 200 0 0 200 100 400 cm /P Do Q Q\n")));
        ((PdfDictionary)pdf.Get(5)).Set(PdfName.Resources, TestPdf.Dict(("XObject", TestPdf.Dict(("P", TestPdf.Ref(image))))));
        using var doc = PdfDocument.Open(pdf.Build());
        using var output = new MemoryStream();
        var result = PdfWriter.Write(doc, PageItem.From(doc), output,
            new PdfSaveOptions { Cleanup = CleanupItems.HiddenImageParts, ImageCodec = SkiaImageCodec.Instance });
        Assert.Empty(result.ImagePartsKept);
        using var cleaned = PdfDocument.Open(output.ToArray());
        var written = Enumerable.Range(1, cleaned.ObjectCount + 8).Select(cleaned.GetObject).OfType<PdfStream>()
            .Single(s => s.Dictionary.GetName(PdfName.Filter)?.Value == "DCTDecode");
        // cut: the right half of the samples
        Assert.Equal(20, written.Dictionary.GetInteger(PdfName.Get("Width")));
        return cleaned.GetRawStreamData(written);
    }

    /// <summary>The image drawn 200 × 200, cut to its right half in „Text und Bilder bearbeiten“: the JPEG of the cut part.</summary>
    private static byte[] TeCropped(byte[] jpeg, string space)
    {
        var pdf = TestPdf.Simple(1);
        var image = pdf.Add(TeImage(pdf, jpeg, space, false));
        pdf.Replace(4, TestPdf.FlateStream("q 200 0 0 200 100 100 cm /P Do Q"u8.ToArray()));
        ((PdfDictionary)pdf.Get(5)).Set(PdfName.Resources, TestPdf.Dict(("XObject", TestPdf.Dict(("P", TestPdf.Ref(image))))));
        using var doc = PdfDocument.Open(pdf.Build());
        var item = PageItem.From(doc)[0];
        var objects = ContentObjectEditor.ObjectsOf(item);
        var (_, streams) = ContentObjectEditor.Crop(item, [objects[0].Key], RectD.FromLtrb(200, 100, 300, 300), SkiaImageCodec.Instance);
        var cut = Assert.Single(streams);
        Assert.Equal("DCTDecode", cut.Dictionary.GetName(PdfName.Filter)?.Value);
        Assert.Equal(20, cut.Dictionary.GetInteger(PdfName.Get("Width")));
        return cut.RawData!;
    }

    /// <summary>The place of the marker of the first segment with this marker (its first byte X'FF').</summary>
    private static int TeSegment(byte[] jpeg, byte marker)
    {
        for (var at = 2; at + 3 < jpeg.Length;)
        {
            Assert.Equal(0xFF, jpeg[at]);
            if (jpeg[at + 1] == marker)
                return at;
            at += 2 + ((jpeg[at + 2] << 8) | jpeg[at + 3]);
        }
        throw new Xunit.Sdk.XunitException($"kein Segment X'FF{marker:X2}'");
    }
}
