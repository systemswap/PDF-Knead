using System.Text;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters.Jpx;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Rendering;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package f19 (ITU-T H.273, 3.5, 8.1 and 8.3: subsampled colour differences, the colour primaries, the range of the
/// transfer characteristics), as the Parameterized colour method of ITU-T T.801 (M.11.7.3.4) uses them: tests written from the sentences of
/// the standard. The box helpers are those of package f11.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>A Colour Specification box of the Parameterized method (METH 5, APPROX 1): ColourPrimaries, TransferCharacteristics,
    /// MatrixCoefficients, full range.</summary>
    private static byte[] F19Parameterized(int primaries, int transfer, int matrix) =>
        F11Box("colr", [5, 0, 1], F11U16(primaries), F11U16(transfer), F11U16(matrix), [0x80]);

    /// <summary>A JPX file of three components of <paramref name="depth"/> bits in one row, lossless, with the Parameterized colour given.</summary>
    private static byte[] F19File(int depth, int primaries, int transfer, int matrix, int[] c0, int[] c1, int[] c2) =>
        F19Wrapped(c0.Length, depth, primaries, transfer, matrix,
            JpxTests.AnnexG.Lossless(c0.Length, 1, [(depth, false), (depth, false), (depth, false)], [c0, c1, c2]));

    private static byte[] F19Wrapped(int width, int depth, int primaries, int transfer, int matrix, byte[] codestream) =>
        [.. F11Signature, .. F11FileType("jpx ", "jpx "), .. F11Box("jp2h", F11Ihdr(width, 1, 3, depth - 1), F19Parameterized(primaries, transfer, matrix)),
            .. F11Box("jp2c", codestream)];

    /// <summary>
    /// A codestream of one row of 8-bit samples in tiles of one pixel: luma at every pixel, the two colour differences subsampled by 2 across
    /// (XRsiz 2) — one sample each for every pair of pixels, in the tiles of the even pixels; the tiles of the odd pixels have no colour
    /// differences and so no packets for them (ITU-T T.800, B.6). Lossless 5-3, as the helpers of ITU-T T.800, Annex G code a coefficient.
    /// </summary>
    private static byte[] F19Subsampled(int[] y, int[] cb, int[] cr)
    {
        var b = new List<byte> { 0xFF, 0x4F, 0xFF, 0x51 };
        b.AddRange(F11U16(38 + 3 * 3));
        b.AddRange(F11U16(0));
        foreach (var v in new long[] { y.Length, 1, 0, 0, 1, 1, 0, 0 }) b.AddRange(F11U32(v));
        b.AddRange(F11U16(3));
        b.AddRange([7, 1, 1, 7, 2, 1, 7, 2, 1]);
        b.AddRange([0xFF, 0x52, 0, 12, 0, 0, 0, 1, 0, 0, 4, 4, 0, 1]);
        b.AddRange([0xFF, 0x5C, 0, 4, 0x40, 0x48]);
        static byte[] Packet(int sample) => JpxTests.AnnexG.Packet(JpxTests.AnnexG.Coded.Full(sample - 128), 10);
        for (var t = 0; t < y.Length; t++)
        {
            List<byte> body = [.. Packet(y[t])];
            if (t % 2 == 0) body.AddRange([.. Packet(cb[t / 2]), .. Packet(cr[t / 2])]);
            b.AddRange([0xFF, 0x90, 0, 10, .. F11U16(t), .. F11U32(12 + 2 + body.Count), 0, 1, 0xFF, 0x93]);
            b.AddRange(body);
        }
        b.AddRange([0xFF, 0xD9]);
        return [.. b];
    }

    /// <summary>A page (A4) drawing the JPX image of <paramref name="width"/> × 1 pixels as XObject /Im with the matrix given.</summary>
    private static byte[] F19Page(byte[] jpx, int width, string matrix)
    {
        var pdf = TestPdf.Simple(1);
        var image = pdf.Add(new PdfStream(TestPdf.Dict(("Type", TestPdf.N("XObject")), ("Subtype", TestPdf.N("Image")), ("Width", PdfInteger.Of(width)),
            ("Height", PdfInteger.Of(1)), ("Filter", TestPdf.N("JPXDecode"))), jpx));
        pdf.Replace(4, TestPdf.FlateStream(Encoding.ASCII.GetBytes($"q {matrix} cm /Im Do Q")));
        ((PdfDictionary)pdf.Get(5)).Set(PdfName.Resources, TestPdf.Dict(("XObject", TestPdf.Dict(("Im", TestPdf.Ref(image))))));
        return pdf.Build();
    }

    /// <summary>The 16-bit channel <paramref name="k"/> of pixel <paramref name="p"/> of big-endian RGB samples.</summary>
    private static int F19Sample16(byte[] rgb16, int p, int k) => rgb16[(p * 3 + k) * 2] << 8 | rgb16[(p * 3 + k) * 2 + 1];

    // ------------------------------------------------------------ 3.5: subsampled colour differences

    /// <summary>
    /// ITU-T H.273, 3.5, sentences 1 and 2 (reader): with 4:2:2 sampling the two colour difference components have half the luma's samples
    /// across, each standing for two neighbouring pixels. An image whose Cb and Cr are subsampled by 2 across (XRsiz 2) has the colours of the
    /// same image at 4:4:4 whose Cb and Cr repeat each sample for two pixels — pixel by pixel the same samples.
    /// </summary>
    [Fact]
    public void F19_SubsampledColourDifferences_TheColoursOfTheRepeatedOnes()
    {
        int[] y = [60, 200, 90, 140, 30, 220, 128, 70];
        int[] cb = [100, 160, 128, 90];
        int[] cr = [150, 80, 200, 128];
        int[] Repeated(int[] half) => [.. half.SelectMany(v => new[] { v, v })];
        var full = JpxDecoder.Decode(F19File(8, 1, 1, 1, y, Repeated(cb), Repeated(cr)), long.MaxValue);
        var subsampled = JpxDecoder.Decode(F19Wrapped(8, 8, 1, 1, 1, F19Subsampled(y, cb, cr)), long.MaxValue);
        Assert.Equal((8, 1, 3), (subsampled.Width, subsampled.Height, subsampled.Channels));
        Assert.False(subsampled.Truncated);
        Assert.Equal(full.Samples, subsampled.Samples);
        Assert.NotEqual(full.Samples[0..3], full.Samples[3..6]);
    }

    // ------------------------------------------------------------ 8.1: the colour primaries

    /// <summary>
    /// The 12-bit codes, with ColourPrimaries 9, TransferCharacteristics 14 and MatrixCoefficients 9 at full range, of the light (0.2, 0.4, 0.2)
    /// in the primaries of ITU-R BT.2020 — worked out here from equations of ITU-T H.273, Table 3 (value 14) and 8.3: R′ = B′ ≈ 0.4335, G′ ≈ 0.6286,
    /// Y′ ≈ 0.5657, Cb ≈ −0.0703, Cr ≈ −0.0897; in sRGB that light is about (0.0825, 0.4266, 0.1799), coded (81, 175, 118).
    /// </summary>
    private static readonly int[][] F19Bt2020Pixel = [[2317], [1760], [1681]];

    /// <summary>
    /// ITU-T H.273, 8.1, sentence 1 (reader): ColourPrimaries gives the chromaticities of the primaries as Table 2 lists them, the first field of
    /// the Parameterized colour method. With value 9 (ITU-R BT.2020: red 0.708/0.292, green 0.170/0.797, blue 0.131/0.046, D65) the light
    /// (0.2, 0.4, 0.2) of those primaries is drawn as the sRGB colour it is, (81, 175, 118) within four levels — as the primaries of sRGB it
    /// would be about (124, 170, 124).
    /// </summary>
    [Fact]
    public void F19_Primaries9_ReadAsTheChromaticitiesOfTable2()
    {
        using var doc = PdfDocument.Open(F19Page(F19File(12, 9, 14, 9, F19Bt2020Pixel[0], F19Bt2020Pixel[1], F19Bt2020Pixel[2]), 1, "100 0 0 100 100 100"));
        var stream = (PdfStream)doc.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im"))!;
        var rgba = PdfImageDecoder.Decode(new ImageSource(stream, null, null, false, 0), doc)!.Rgba;
        Assert.InRange(rgba[0], 77, 85);
        Assert.InRange(rgba[1], 171, 179);
        Assert.InRange(rgba[2], 114, 122);
    }

    /// <summary>
    /// ITU-T H.273, 8.1, sentence 1 (the PDF/A output): the PDF/A-2b copy of a page with that image — its colour method 5, which PDF/A does not
    /// allow, so the copy writes the image anew — looks like the page itself: every pixel within two levels.
    /// </summary>
    [Fact]
    public void F19_Primaries9_PdfACopyLooksLikeTheDisplay()
    {
        var pdf = F19Page(F19File(12, 9, 14, 9, F19Bt2020Pixel[0], F19Bt2020Pixel[1], F19Bt2020Pixel[2]), 1, "100 0 0 100 100 100");
        using var original = PdfDocument.Open(pdf);
        using var copy = PdfDocument.Open(PdfAExport.Write(original, PageItem.From(original), PdfAConformance.A2b).Bytes);
        using var a = ContentImageTests.Render(original, original.Pages[0]);
        using var b = ContentImageTests.Render(copy, copy.Pages[0]);
        Assert.Equal((a.Width, a.Height), (b.Width, b.Height));
        var worst = 0;
        for (var y = 0; y < a.Height; y++)
            for (var x = 0; x < a.Width; x++)
            {
                var (p, q) = (a.GetPixel(x, y), b.GetPixel(x, y));
                worst = Math.Max(worst, Math.Max(Math.Abs(p.Red - q.Red), Math.Max(Math.Abs(p.Green - q.Green), Math.Abs(p.Blue - q.Blue))));
            }
        Assert.True(worst <= 2, $"Abweichung {worst} Stufen");
        Assert.InRange(a.GetPixel(150, a.Height - 150).Green, 171, 179);
    }

    /// <summary>
    /// ITU-T H.273, 8.1, the rows of value 9 to 22 of Table 2 (reader): primaries beyond those of sRGB, value 9 those of ITU-R BT.2020. A fine
    /// ramp of 12-bit green codes in those primaries (TransferCharacteristics 14, MatrixCoefficients 0: G, B, R coded directly) keeps its
    /// gradation as in the larger working space of the reader, at 16 bits: the green of the 16-bit colours rises from pixel to pixel over all
    /// 1024 steps, where 8 bits through a profile of the primaries would repeat values.
    /// </summary>
    [Fact]
    public void F19_Primaries9_FineRampKeptAt16Bits()
    {
        int[] green = [.. Enumerable.Range(2000, 1024)];
        int[] other = [.. green.Select(_ => 819)];
        var image = JpxDecoder.Decode(F19File(12, 9, 14, 0, green, other, other), long.MaxValue);
        Assert.NotNull(image.Fine);
        for (var p = 1; p < green.Length; p++)
            Assert.True(F19Sample16(image.Fine!, p, 1) > F19Sample16(image.Fine!, p - 1, 1), $"Pixel {p}");
    }

    // ------------------------------------------------------------ 8.3: transfer characteristics beyond 0 … 1

    /// <summary>
    /// A row of 16 pixels with TransferCharacteristics 11 (IEC 61966-2-4), ColourPrimaries 1 and MatrixCoefficients 1 at 12 bits: Cb at its
    /// lowest, Cr at its highest code, the luma rising by one code per pixel — R′ above 1 and B′ below 0, colours beyond sRGB that the
    /// characteristic carries (ITU-T H.273, 8.3).
    /// </summary>
    private static byte[] F19BeyondSrgb()
    {
        int[] y = [.. Enumerable.Range(1800, 16)];
        return F19File(12, 1, 11, 1, y, [.. y.Select(_ => 0)], [.. y.Select(_ => 4095)]);
    }

    /// <summary>The 16-bit colours of the display of <see cref="F19BeyondSrgb"/> (the larger working space).</summary>
    private static byte[] F19DisplayFine()
    {
        var shown = JpxDecoder.Decode(F19BeyondSrgb(), long.MaxValue);
        Assert.NotNull(shown.Fine);
        return shown.Fine!;
    }

    /// <summary>
    /// ITU-T H.273, 8.3, sentences 19–21 (writer, redaction): with TransferCharacteristics 11 the signal E′ reaches beyond 0 … 1, and the reader
    /// shows such an image in its larger working space at 16 bits. Redacting the first four pixels of the row (each pixel 1 pt wide, so none is
    /// refined) writes the other twelve with the same 16-bit colours as the display: 16 bits per component, each sample that of the display.
    /// </summary>
    [Fact]
    public void F19_TransferBeyondOne_Redacted_KeepsTheSixteenBitColours()
    {
        var fine = F19DisplayFine();
        using var doc = PdfDocument.Open(F19Page(F19BeyondSrgb(), 16, "16 0 0 1 10 10"));
        var result = Redactor.Apply(doc, doc.Pages[0], [new PdfRectangle(0, 0, 14, 20)]);
        Assert.Equal(1, result.BlankedImages);
        var xobjects = result.Resources.GetDictionary(PdfName.Get("XObject"))!;
        var blanked = xobjects.Entries.Select(e => xobjects.Get(e.Key)).OfType<PdfStream>()
            .Single(s => s.Dictionary.GetName(PdfName.Subtype)?.Value == "Image" && s.RawData is not null);
        Assert.Equal((16L, 1L), (blanked.Dictionary.GetInteger(PdfName.Get("Width")), blanked.Dictionary.GetInteger(PdfName.Get("Height"))));
        Assert.Equal(16, blanked.Dictionary.GetInteger(PdfName.Get("BitsPerComponent")));
        var data = doc.GetStreamData(blanked);
        for (var p = 4; p < 16; p++)
            for (var k = 0; k < 3; k++)
                Assert.Equal(F19Sample16(fine, p, k), F19Sample16(data, p, k));
    }

    /// <summary>
    /// ITU-T H.273, 8.3, sentences 19–21 (editing an image): cropping the row of the test above to its last twelve pixels writes them with the
    /// same 16-bit colours as the display, as redaction should.
    /// </summary>
    [Fact]
    public void F19_TransferBeyondOne_Cropped_KeepsTheSixteenBitColours()
    {
        var fine = F19DisplayFine();
        using var doc = PdfDocument.Open(F19Page(F19BeyondSrgb(), 16, "16 0 0 1 10 10"));
        var item = PageItem.From(doc)[0];
        var images = ContentObjectEditor.ObjectsOf(item);
        var (_, streams) = ContentObjectEditor.Crop(item, [images[0].Key], RectD.FromLtrb(14, 10, 26, 11), SkiaImageCodec.Instance);
        var cut = Assert.Single(streams);
        Assert.Equal(12, cut.Dictionary.GetInteger(PdfName.Get("Width")));
        Assert.Equal(16, cut.Dictionary.GetInteger(PdfName.Get("BitsPerComponent")));
        var data = doc.GetStreamData(cut);
        for (var p = 0; p < 12; p++)
            for (var k = 0; k < 3; k++)
                Assert.Equal(F19Sample16(fine, p + 4, k), F19Sample16(data, p, k));
    }
}
