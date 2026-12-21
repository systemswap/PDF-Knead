using System.Buffers.Binary;
using System.IO.Compression;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Scanning;
using PdfKnead.Rendering;
using static PdfKnead.Tests.Pdf.TestPdf;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package a14 (TIFF 6.0, sections 17, 18 and 19): proofs for the fields the TIFF writer leaves out, on every path
/// that writes TIFF, and for the alpha channel of CMYK images. The TIFF files are read with the reader of package a13
/// (<c>A13Directories</c>).
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ section 17, HalftoneHints and GrayResponseCurve

    /// <summary>
    /// TIFF 6.0, section 17, sentences 9–22 (HalftoneHints: tag 321, SHORT, two values, no default) and 23–32 (recommended for colour and
    /// grey images deeper than one bit; the right values depend on the output device): PDF-Knead knows no highlight and shadow of the device
    /// its files go to and writes no field 321 — not on grey, RGB or black and white pages, not on CMYK images of 8 or 16 bits.
    /// </summary>
    [Fact]
    public void A14HalftoneHints_NeverWritten()
    {
        foreach (var (what, file) in A13EncodedTiffs()) A14AssertAbsent(what, file, 321);
    }

    /// <summary>TIFF 6.0, section 17, sentences 23–32, on the export paths: CMYK images and pages saved as TIFF carry no field 321.</summary>
    [Fact]
    public void A14HalftoneHints_NeverWritten_ExportedFiles()
    {
        foreach (var (what, file) in A13ExportedTiffs()) A14AssertAbsent(what, file, 321);
    }

    /// <summary>TIFF 6.0, section 17, sentences 23–32, when scanning: grey, colour and black and white scans saved as TIFF (a file per page,
    /// all pages in one file) carry no field 321.</summary>
    [Fact]
    public void A14HalftoneHints_NeverWritten_ScansSavedAsTiff()
    {
        foreach (var (what, file) in A14ScannedTiffs()) A14AssertAbsent(what, file, 321);
    }

    /// <summary>
    /// TIFF 6.0, section 17, sentences 33–39: grey data other than linear need a GrayResponseCurve or a TransferFunction that says how they
    /// deviate, and a GrayResponseCurve has to agree with PhotometricInterpretation and HalftoneHints. The grey pages (BlackIsZero) carry the
    /// TransferFunction and neither GrayResponseCurve (291) nor GrayResponseUnit (290) — so there is no curve that could disagree.
    /// </summary>
    [Fact]
    public void A14GreyPage_TransferFunctionWithoutGrayResponseCurve()
    {
        var grey = 0;
        foreach (var (what, file) in A13EncodedTiffs().Concat(A14ScannedTiffs()))
            foreach (var fields in A13Directories(file))
            {
                if (fields[262].Values[0] != 1) continue;
                grey++;
                Assert.True(fields.ContainsKey(301), $"{what}: keine TransferFunction");
                Assert.False(fields.ContainsKey(290), what);
                Assert.False(fields.ContainsKey(291), what);
            }
        Assert.True(grey >= 3);
    }

    // ------------------------------------------------------------ section 18, ExtraSamples

    /// <summary>
    /// TIFF 6.0, section 18, sentences 34–36 and 38: unassociated alpha is extra information kept apart from the colours, which are not
    /// premultiplied with it. A CMYK image with a soft mask of its size and /Matte (0.2, 0.4, 0.6, 0.1), whose colours are premultiplied
    /// (ISO 32000-2, 11.6.5.3), is saved as TIFF with ExtraSamples 2 (SHORT) and the colours unblended: (126, 56, 204, 63) at opacity 128
    /// gives (200, 10, 255, 100), an opaque pixel stays, at opacity 0 the colour is 0 (no ink).
    /// </summary>
    [Fact]
    public void A14CmykSoftMaskWithMatte_UnassociatedAlpha_ColoursUnblended()
    {
        var pdf = new TestPdf();
        var mask = FlateStream([128, 255, 0], A13ImageDict(3, 1, 8, N("DeviceGray")));
        mask.Dictionary.Set(N("Matte"), Box(0.2, 0.4, 0.6, 0.1));
        var maskRef = pdf.Add(mask);
        var image = FlateStream([126, 56, 204, 63, 30, 40, 50, 60, 51, 102, 153, 26], A13ImageDict(3, 1, 8, N("DeviceCMYK")));
        image.Dictionary.Set(N("SMask"), Ref(maskRef));
        var file = A13ExportTiff(ImageInfoTests.OnePage("q 3 0 0 1 100 100 cm /Im Do Q", [("Im", image)], pdf));
        var fields = Assert.Single(A13Directories(file));
        Assert.Equal((3, 1u), (fields[338].Type, fields[338].Count));
        Assert.Equal([2u], fields[338].Values);
        Assert.Equal([5u], fields[277].Values);
        Assert.Equal([200, 10, 255, 100, 128, 30, 40, 50, 60, 255, 0, 0, 0, 0, 0], A14Samples(file));
    }

    /// <summary>
    /// TIFF 6.0, section 18, sentences 34–36 and 38, the other case: a mask makes a pixel either fully transparent or fully opaque. A CMYK
    /// image with a colour key
    /// (/Mask as an array, ISO 32000-2, 8.9.6.4), 8 and 16 bits, is saved with ExtraSamples 2 and an alpha channel of nothing but 0 (the keyed
    /// pixel) and the maximum; the colours stay as they are.
    /// </summary>
    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void A14CmykColourKey_UnassociatedAlpha_OnlyNoneOrFull(int depth)
    {
        int[] values = [10, 20, 30, 40, 100, 110, 120, 130, 200, 210, 220, 230];
        var scale = depth == 16 ? 257 : 1;
        var raw = depth == 16
            ? values.SelectMany(v => new[] { (byte)(v * 257 >> 8), (byte)(v * 257) }).ToArray()
            : [.. values.Select(v => (byte)v)];
        var image = FlateStream(raw, A13ImageDict(3, 1, depth, N("DeviceCMYK")));
        image.Dictionary.Set(N("Mask"), new PdfArray(new[] { 95, 105, 105, 115, 115, 125, 125, 135 }.Select(v => (PdfObject)PdfInteger.Of(v * scale))));
        var file = A13ExportTiff(ImageInfoTests.OnePage("q 3 0 0 1 100 100 cm /Im Do Q", ("Im", image)));
        var fields = Assert.Single(A13Directories(file));
        Assert.Equal([2u], fields[338].Values);
        Assert.All(fields[258].Values, v => Assert.Equal((uint)depth, v));
        var samples = A14Samples(file);
        var max = (1 << depth) - 1;
        int Sample(int k) => depth == 16 ? BinaryPrimitives.ReadUInt16BigEndian(samples.AsSpan(2 * k)) : samples[k];
        for (var x = 0; x < 3; x++)
        {
            for (var c = 0; c < 4; c++) Assert.Equal(values[x * 4 + c] * scale, Sample(x * 5 + c));
            Assert.Equal(x == 1 ? 0 : max, Sample(x * 5 + 4));
        }
    }

    // ------------------------------------------------------------ section 19, SampleFormat, SMinSampleValue, SMaxSampleValue

    /// <summary>
    /// TIFF 6.0, section 19, sentences 1–11: without SampleFormat the samples are unsigned integers (its default 1). The writer stores
    /// unsigned integers only and writes no field 339 — not for CMYK images of 8 and 16 bits, not for pages.
    /// </summary>
    [Fact]
    public void A14SampleFormat_NeverWritten()
    {
        foreach (var (what, file) in A13EncodedTiffs()) A14AssertAbsent(what, file, 339);
    }

    /// <summary>TIFF 6.0, section 19, sentences 1–11, on the export paths: CMYK images and pages saved as TIFF carry no field 339.</summary>
    [Fact]
    public void A14SampleFormat_NeverWritten_ExportedFiles()
    {
        foreach (var (what, file) in A13ExportedTiffs()) A14AssertAbsent(what, file, 339);
    }

    /// <summary>
    /// TIFF 6.0, section 19, sentences 12–15 and 17: SMinSampleValue and SMaxSampleValue, if written, carry one value per sample; left out,
    /// every value of the type is allowed. The writer uses the full range and writes neither field 340 nor 341, on pages and CMYK images.
    /// </summary>
    [Fact]
    public void A14SampleMinMax_NeverWritten()
    {
        foreach (var (what, file) in A13EncodedTiffs()) A14AssertAbsent(what, file, 340, 341);
    }

    // ------------------------------------------------------------ helpers

    private static void A14AssertAbsent(string what, byte[] file, params int[] tags)
    {
        var directories = A13Directories(file);
        Assert.NotEmpty(directories);
        foreach (var fields in directories)
            foreach (var tag in tags) Assert.False(fields.ContainsKey(tag), $"{what}: Feld {tag}");
    }

    /// <summary>Scans saved as TIFF the way the scan window saves them: grey, colour and black and white, a file per page and all in one file.</summary>
    private static List<(string What, byte[] File)> A14ScannedTiffs()
    {
        var random = new Random(17);
        byte[] Pixels(int length)
        {
            var data = new byte[length];
            random.NextBytes(data);
            return data;
        }
        ScannedImage[] scans =
        [
            new(40, 24, 1, 300, Pixels(40 * 24)),
            new(40, 24, 3, 300, Pixels(40 * 24 * 3)),
            new(40, 24, 1, 300, [.. Pixels(40 * 24).Select(v => v < 128 ? (byte)0 : (byte)255)], BlackWhite: true),
        ];
        var files = new List<(string, byte[])>();
        var folder = Directory.CreateTempSubdirectory("pdf-knead-m2-a14-").FullName;
        try
        {
            foreach (var path in PageImageWriter.Write(scans.Length, i => scans[i], folder, "Scan", new PageImageSettings(PageImageFormat.Tiff)))
                files.Add(($"Scan {Path.GetFileName(path)}", File.ReadAllBytes(path)));
            var one = PageImageWriter.Write(scans.Length, i => scans[i], folder, "Stapel", new PageImageSettings(PageImageFormat.Tiff, OneFile: true));
            files.Add(("Scans in einer Datei", File.ReadAllBytes(Assert.Single(one))));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
        Assert.Equal(4, files.Count);
        return files;
    }

    /// <summary>
    /// The samples of a TIFF file of one directory with Deflate and horizontal differencing (TIFF 6.0, section 14): the strips unpacked one by
    /// one and the differences reversed in each row, per byte or per 16-bit word.
    /// </summary>
    private static byte[] A14Samples(byte[] file)
    {
        var fields = Assert.Single(A13Directories(file));
        Assert.Equal([8u], fields[259].Values);
        Assert.Equal([2u], fields[317].Values);
        int width = (int)fields[256].Values[0], samples = (int)fields[277].Values[0], bytes = (int)fields[258].Values[0] / 8;
        using var raw = new MemoryStream();
        for (var s = 0; s < fields[273].Values.Length; s++)
        {
            using var z = new ZLibStream(new MemoryStream(file, (int)fields[273].Values[s], (int)fields[279].Values[s]), CompressionMode.Decompress);
            z.CopyTo(raw);
        }
        var data = raw.ToArray();
        var stride = samples * bytes;
        var rowBytes = width * stride;
        for (var start = 0; start < data.Length; start += rowBytes)
            for (var i = stride; i < rowBytes; i += bytes)
                if (bytes == 1) data[start + i] += data[start + i - stride];
                else
                    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(start + i), (ushort)(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(start + i))
                        + BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(start + i - stride))));
        return data;
    }
}
