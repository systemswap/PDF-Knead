using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Tests.Pdf;
using PdfKnead.ViewModels;
using PdfKnead.Views;
using static PdfKnead.Tests.Pdf.TestPdf;

namespace PdfKnead.Tests.Ui;

/// <summary>
/// New check of module M2, package a7, on the way „Text auslesen und Suchen“: copying a selection that holds an image puts the image as it
/// is drawn on the clipboard as a PNG file (the main window, Ctrl+A and „Kopieren“). Checked against ISO/IEC 15948, clause 12: what the
/// encoder knows of the colours (ISO/IEC 15948, 12.2, 12.3, 12.11.3), the alpha channel (ISO/IEC 15948, 12.2, sentences 56–57, and 12.4)
/// and the colour type of an image of few colours (ISO/IEC 15948, 12.8). Each test opens a page that holds nothing but the image.
/// </summary>
[Collection(nameof(UiCollection))]
public sealed class M2A7UiTests
{
    /// <summary>
    /// Opens <paramref name="file"/> in the main window, selects the whole document and copies it: the PNG file of the one image on the
    /// clipboard, and the pixels handed over beside it.
    /// </summary>
    private static (byte[] Png, byte[] Rgba) Copied(byte[] file, string name)
    {
        var path = TestFiles.Write(file, name);
        byte[]? png = null, rgba = null;
        UiSession.Run(async () =>
        {
            var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
            window.Show();
            try
            {
                await vm.OpenAsync([path]);
                var doc = vm.SelectedDocument!;
                doc.SelectAll();
                var copy = (await doc.CopySelectionAsync())!;
                png = Assert.IsType<ClipImage>(Assert.Single(copy.Parts)).Png;
                rgba = copy.Single!.Value.Rgba;
            }
            finally
            {
                vm.AskSaveChanges = _ => Task.FromResult(SaveChoice.Discard);
                window.Close();
            }
        });
        return (png!, rgba!);
    }

    /// <summary>A page with the image <paramref name="image"/> of <paramref name="width"/> × <paramref name="height"/> pixels drawn large on it.</summary>
    private static byte[] Page(PdfStream image, int width, int height, TestPdf? pdf = null) =>
        ImageInfoTests.OnePage($"q {width * 10} 0 0 {height * 10} 100 400 cm /Im Do Q", [("Im", image)], pdf);

    private static PdfDictionary Image(int width, int height, int bpc, PdfObject space) =>
        Dict(("Type", N("XObject")), ("Subtype", N("Image")), ("Width", PdfInteger.Of(width)), ("Height", PdfInteger.Of(height)),
            ("BitsPerComponent", PdfInteger.Of(bpc)), ("ColorSpace", space));

    /// <summary>The chunks of a PNG file in their order: type and data.</summary>
    private static List<(string Type, byte[] Body)> Chunks(byte[] file)
    {
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, file[..8]);
        var list = new List<(string, byte[])>();
        for (var at = 8; at + 12 <= file.Length;)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            list.Add((Encoding.ASCII.GetString(file, at + 4, 4), file[(at + 8)..(at + 8 + length)]));
            at += 12 + length;
        }
        return list;
    }

    /// <summary>
    /// ISO/IEC 15948, 12.2, sentences 56–57 (gamma does not apply to alpha, alpha is linear), and 12.4, sentences 1–5 (the colours of fully
    /// transparent pixels are kept when the alpha channel is a mask over the image): an RGB image with a soft mask of the same size is copied
    /// with its alpha channel equal to the mask, value for value, and with the colour of every pixel as the image has it — the two fully
    /// transparent pixels too, each its own colour. The pixels handed over beside the file are the same.
    /// </summary>
    [Fact]
    public void CopiedImageWithSoftMask_AlphaIsTheMask_ColoursOfClearPixelsKept()
    {
        var pdf = new TestPdf();
        byte[] mask = [0, 0, 64, 128, 200, 255, 1, 254];
        byte[] colours = [200, 10, 30, 20, 220, 40, 30, 40, 230, 90, 90, 90, 255, 128, 0, 0, 128, 255, 17, 34, 51, 250, 251, 252];
        var image = FlateStream(colours, Image(8, 1, 8, N("DeviceRGB")));
        image.Dictionary.Set(N("SMask"), Ref(pdf.Add(FlateStream(mask, Image(8, 1, 8, N("DeviceGray"))))));
        var (png, rgba) = Copied(Page(image, 8, 1, pdf), "m2-a7-maske.pdf");
        var pixels = PngDecoder.Decode(png).Pixels;
        for (var i = 0; i < 8; i++)
        {
            Assert.Equal(mask[i], pixels[i * 4 + 3]);
            Assert.Equal(colours[(i * 3)..(i * 3 + 3)], pixels[(i * 4)..(i * 4 + 3)]);
        }
        Assert.Equal(pixels, rgba);
    }

    /// <summary>
    /// ISO/IEC 15948, 12.4, sentences 11–13: premultiplied colours (a soft mask with /Matte, ISO 32000-2, 11.6.5.3) are converted to PNG's
    /// unpremultiplied form by dividing by the alpha value; where alpha is zero the output is black. The colour (200, 10, 255) premultiplied
    /// with the matte (0.2, 0.4, 0.6) at α = 128 is (126, 56, 204): the copy gives (200, 10, 255) back within one step; the opaque pixel
    /// stays; the pixel of opacity 0 is black (0, 0, 0) with alpha 0, not the matte colour it holds.
    /// </summary>
    [Fact]
    public void CopiedImageWithMatte_BlackWhereFullyTransparent()
    {
        var pdf = new TestPdf();
        var mask = FlateStream([128, 255, 0], Image(3, 1, 8, N("DeviceGray")));
        mask.Dictionary.Set(N("Matte"), Box(0.2, 0.4, 0.6));
        var image = FlateStream([126, 56, 204, 30, 40, 50, 51, 102, 153], Image(3, 1, 8, N("DeviceRGB")));
        image.Dictionary.Set(N("SMask"), Ref(pdf.Add(mask)));
        var (png, _) = Copied(Page(image, 3, 1, pdf), "m2-a7-matte.pdf");
        var pixels = PngDecoder.Decode(png).Pixels;
        byte[] unblended = [200, 10, 255];
        for (var c = 0; c < 3; c++) Assert.InRange(pixels[c], unblended[c] - 1, unblended[c] + 1);
        Assert.Equal(128, pixels[3]);
        Assert.Equal(new byte[] { 30, 40, 50, 255 }, pixels[4..8]);
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, pixels[8..12]);
    }

    /// <summary>
    /// ISO/IEC 15948, 12.8, sentences 1–4: colour images of 256 or fewer colours should almost always be stored as indexed colour, and
    /// filter type 0 is recommended for them. An RGB image of 8 × 8 pixels in four colours is copied as a palette image (colour type 3) whose
    /// pixels read back as the image.
    /// </summary>
    [Fact]
    public void CopiedImageOfFewColours_IsAPaletteImage()
    {
        byte[][] four = [[255, 0, 0], [0, 128, 0], [0, 0, 255], [250, 250, 250]];
        var samples = new byte[8 * 8 * 3];
        for (var i = 0; i < 64; i++) four[(i + i / 8) % 4].CopyTo(samples, i * 3);
        var (png, _) = Copied(Page(FlateStream(samples, Image(8, 8, 8, N("DeviceRGB"))), 8, 8), "m2-a7-palette.pdf");
        Assert.Equal(3, png[25]);   // colour type in IHDR
        var pixels = PngDecoder.Decode(png).Pixels;
        for (var i = 0; i < 64; i++) Assert.Equal([.. samples[(i * 3)..(i * 3 + 3)], 255], pixels[(i * 4)..(i * 4 + 4)]);
    }

    /// <summary>
    /// ISO/IEC 15948, 12.2, sentences 3–5, 12.3, sentences 3–6, and 12.11.3, sentences 1–3: an encoder that knows the samples are sRGB is
    /// strongly encouraged to write sRGB (or the profile, iCCP), and in both cases a gAMA chunk for decoders that know neither; the
    /// standard ancillary chunks are written when the information is there. The copied image holds the colours as the screen draws them —
    /// sRGB — so its PNG says so: sRGB or an RGB profile, and gAMA beside it (with sRGB the value 45455 of 11.3.3.5).
    /// </summary>
    [Fact]
    public void CopiedImage_SaysItsColoursAreStandardRgb_WithGamma()
    {
        var samples = new byte[64 * 4 * 3];
        for (var i = 0; i < 64 * 4; i++) (samples[i * 3], samples[i * 3 + 1], samples[i * 3 + 2]) = ((byte)(i * 4), (byte)(i / 2), (byte)(255 - i));
        var (png, _) = Copied(Page(FlateStream(samples, Image(64, 4, 8, N("DeviceRGB"))), 64, 4), "m2-a7-srgb.pdf");
        var chunks = Chunks(png);
        var standard = chunks.FirstOrDefault(c => c.Type == "sRGB").Body;
        var profile = chunks.FirstOrDefault(c => c.Type == "iCCP").Body;
        Assert.True(standard is not null || profile is not null, "weder sRGB noch iCCP");
        var gamma = chunks.FirstOrDefault(c => c.Type == "gAMA").Body;
        Assert.NotNull(gamma);
        if (standard is not null) Assert.Equal(45455u, BinaryPrimitives.ReadUInt32BigEndian(gamma));
        if (profile is not null)
        {
            var name = Array.IndexOf(profile, (byte)0);
            using var z = new ZLibStream(new MemoryStream(profile[(name + 2)..]), CompressionMode.Decompress);
            using var icc = new MemoryStream();
            z.CopyTo(icc);
            Assert.Equal("RGB ", Encoding.ASCII.GetString(icc.ToArray(), 16, 4));
        }
    }

    /// <summary>
    /// ISO/IEC 15948, 11.3.5.3 and 12.11.3, sentences 1–3: the copied image goes to the clipboard with the size it is drawn at, so its PNG
    /// notes that resolution in pHYs on each axis — 72 × 36 pixels drawn 36 points square are 144 and 72 pixels per inch, 5 669 and 2 835 per
    /// metre, unit 1 (docs/FEHLERGEDAECHTNIS.md, No. 1436).
    /// </summary>
    [Fact]
    public void CopiedImage_NotesTheResolutionOfItsDrawnSize_InPhys()
    {
        var samples = new byte[72 * 36 * 3];
        for (var i = 0; i < samples.Length; i++) samples[i] = (byte)(i * 7);
        var file = ImageInfoTests.OnePage("q 36 0 0 36 100 400 cm /Im Do Q", [("Im", FlateStream(samples, Image(72, 36, 8, N("DeviceRGB"))))], null);
        var (png, _) = Copied(file, "m2-a7-phys.pdf");
        var physical = Chunks(png).FirstOrDefault(c => c.Type == "pHYs").Body;
        Assert.NotNull(physical);
        Assert.Equal((5669u, 2835u, (byte)1),
            (BinaryPrimitives.ReadUInt32BigEndian(physical), BinaryPrimitives.ReadUInt32BigEndian(physical.AsSpan(4)), physical[8]));
    }
}
