using System.Buffers.Binary;
using System.Text;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Tests.Pdf;
using PdfKnead.ViewModels;
using PdfKnead.Views;
using static PdfKnead.Tests.Pdf.TestPdf;

namespace PdfKnead.Tests.Ui;

/// <summary>
/// New check of module M2, package v2 of the review of M2a, on the way „Text auslesen und Suchen“: copying a selection that holds an image
/// puts the image on the clipboard as a PNG file (the main window, Ctrl+A and „Kopieren“). Checked against ISO/IEC 15948, 4.3.2: the alpha
/// channel of an image that is opaque everywhere.
/// </summary>
[Collection(nameof(UiCollection))]
public sealed class M2V2UiTests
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

    /// <summary>The chunk types of a PNG file in their order.</summary>
    private static List<string> ChunkTypes(byte[] file)
    {
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, file[..8]);
        var list = new List<string>();
        for (var at = 8; at + 12 <= file.Length;)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            list.Add(Encoding.ASCII.GetString(file, at + 4, 4));
            at += 12 + length;
        }
        return list;
    }

    /// <summary>
    /// ISO/IEC 15948, 4.3.2, sentences 1 and 2 (side Schreiben, Fall: every alpha sample has the maximum value): the alpha channel may then
    /// be left out, which gives an equivalent image encoded more compactly. A page with nothing but an opaque RGB image of 20 × 15 pixels in
    /// 300 different colours, without a mask: the copied PNG is true colour without alpha (colour type 2 in IHDR, as „Bild speichern“
    /// writes an opaque image) and has no tRNS; its pixels are those of the image, every one opaque.
    /// </summary>
    [Fact]
    public void CopiedOpaqueImageOfManyColours_WrittenWithoutAlphaChannel()
    {
        const int width = 20, height = 15;
        var samples = new byte[width * height * 3];
        for (var i = 0; i < width * height; i++)
            (samples[i * 3], samples[i * 3 + 1], samples[i * 3 + 2]) = ((byte)(i % 256), (byte)(i / 256 * 90 + 40), (byte)(i * 37));
        var image = FlateStream(samples, Dict(("Type", N("XObject")), ("Subtype", N("Image")), ("Width", PdfInteger.Of(width)),
            ("Height", PdfInteger.Of(height)), ("BitsPerComponent", PdfInteger.Of(8)), ("ColorSpace", N("DeviceRGB"))));
        var file = ImageInfoTests.OnePage($"q {width * 10} 0 0 {height * 10} 100 400 cm /Im Do Q", [("Im", image)], null);
        var (png, _) = Copied(file, "m2-v2-deckend.pdf");
        Assert.Equal(2, png[25]);   // colour type in IHDR
        Assert.DoesNotContain("tRNS", ChunkTypes(png));
        var pixels = PngDecoder.Decode(png).Pixels;
        for (var i = 0; i < width * height; i++) Assert.Equal([.. samples[(i * 3)..(i * 3 + 3)], 255], pixels[(i * 4)..(i * 4 + 4)]);
    }
}
