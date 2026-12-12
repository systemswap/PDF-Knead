using Avalonia.Controls;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Security;
using PdfKnead.Rendering;
using PdfKnead.Tests.Pdf;
using PdfKnead.ViewModels;
using PdfKnead.Views;
using SkiaSharp;

namespace PdfKnead.Tests.Ui;

/// <summary>
/// New check of module M1, package p1d: ISO 32000-2, 6.3.2.2, sentences 1–3 (a processor that renders draws the page as defined, respecting
/// optional content and the flags of annotations) on the previews of the compress window, and 6.3.2.1, sentence 7 (a processor respects the
/// standard security handler, 7.6.4, Table 22, bit 5) on the ways of the main window that take text or graphics out of the document —
/// copying the selection, exporting pages as images, copying and saving an image of the page. The encrypted files use revision 3 with an
/// empty user password and open for the user, not the owner.
/// </summary>
[Collection(nameof(UiCollection))]
public sealed class M1P1DUiTests
{
    /// <summary>The side of the square pages of the compress previews, in points.</summary>
    private const double Side = 300;

    /// <summary>Granted in the file that does not allow copying: everything else Table 22 knows.</summary>
    private const PdfPermissions WithoutCopying =
        PdfPermissions.Print | PdfPermissions.Modify | PdfPermissions.Annotate | PdfPermissions.FillForms | PdfPermissions.Assemble;

    /// <summary>Waits until <paramref name="done"/> holds, letting the window lay out and draw in between.</summary>
    private static async Task Until(Window window, Func<bool> done, int seconds = 60)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < until)
        {
            UiSession.Capture(window);
            await Task.Delay(20);
        }
        Assert.True(done(), "Zeitüberschreitung");
    }

    // ------------------------------------------------------------ 6.3.2.2: the previews of the compress window

    /// <summary>
    /// A page of <see cref="Side"/> points: <paramref name="content"/> with the font /F1 and the layers /Off (object 7, switched off by the
    /// default configuration) and /On (object 8) in its resources; with <paramref name="annotations"/> its /Annots (objects from 9 on).
    /// </summary>
    private static byte[] Page(string content, string annotations = "", Dictionary<int, object>? more = null)
    {
        var objects = new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R/OCProperties<</OCGs[7 0 R 8 0 R]/D<</OFF[7 0 R]>>>>>>",
            [2] = $"<</Type/Pages/Kids[3 0 R]/Count 1/MediaBox[0 0 {Side} {Side}]>>",
            [3] = "<</Type/Page/Parent 2 0 R/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>/Properties<</Off 7 0 R/On 8 0 R>>>>" +
                  (annotations.Length > 0 ? $"/Annots[{annotations}]" : "") + ">>",
            [4] = ("", content),
            [5] = "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
            [7] = "<</Type/OCG/Name(Aus)>>",
            [8] = "<</Type/OCG/Name(An)>>",
        };
        foreach (var (number, value) in more ?? []) objects[number] = value;
        return TestFiles.Build(objects);
    }

    /// <summary>
    /// Opens <paramref name="file"/> in the main window, opens the compress window on it (without showing it) and hands it to
    /// <paramref name="check"/> once the trial run and both previews are done.
    /// </summary>
    private static void WithCompress(byte[] file, string name, Func<CompressViewModel, Task> check)
    {
        var path = TestFiles.Write(file, name);
        UiSession.Run(async () =>
        {
            Services.UserSettings.Update(s => s with { Compression = null, CompressWindow = null });
            var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
            window.Show();
            CompressViewModel? compress = null;
            try
            {
                await vm.OpenAsync([path]);
                vm.ShowCompress = model =>
                {
                    compress = model;
                    return Task.FromResult<string?>(null);
                };
                await vm.CompressCommand.ExecuteAsync(null);
                Assert.NotNull(compress);
                await Until(window, () => compress.IsReady || compress.HasProblem);
                Assert.False(compress.HasProblem, compress.Problem);
                await check(compress);
            }
            finally
            {
                if (compress is not null)
                {
                    compress.Dispose();
                    await compress.Released.WaitAsync(TimeSpan.FromSeconds(30));
                }
                Services.UserSettings.Update(s => s with { Compression = null, CompressWindow = null });
                vm.AskSaveChanges = _ => Task.FromResult(SaveChoice.Discard);
                window.Close();
            }
        });
    }

    /// <summary>The pixels of a preview image (RGBA, premultiplied), as the renderer writes them.</summary>
    private static SKBitmap Pixels(SKImage image)
    {
        var bitmap = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        Assert.True(image.ReadPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes, 0, 0));
        return bitmap;
    }

    /// <summary>The colour at a point of the page (page space, y upwards) in an image of the whole page.</summary>
    private static SKColor At(SKBitmap bitmap, double x, double y)
    {
        var ppp = bitmap.Width / Side;
        return bitmap.GetPixel((int)(x * ppp), (int)((Side - y) * ppp));
    }

    private static bool Paper(SKColor c) => c.Red > 245 && c.Green > 245 && c.Blue > 245;

    private static bool Blue(SKColor c) => c.Red < 20 && c.Green < 20 && c.Blue > 235;

    /// <summary>
    /// The page drawn as the display draws it — its display list with the annotations of the file, on paper — at the resolution of the
    /// preview (pixels as the renderer writes them).
    /// </summary>
    private static byte[] Displayed(byte[] file, int width)
    {
        using var doc = PdfDocument.Open(file);
        var page = doc.Pages[0];
        using var bitmap = SkiaRenderer.RenderPage(PageInterpreter.Build(doc, page), doc, page, width / Side, new ImageCache());
        Assert.Equal(width, bitmap.Width);
        return bitmap.Bytes;
    }

    /// <summary>
    /// ISO 32000-2, 6.3.2.2, sentence 1: a processor that renders a page renders its contents as the document defines them. The preview of
    /// the compress window before compressing is such a rendering: for a page with a word that a white area of the content paints over and a
    /// word that stands free, it is the display's drawing of the same page pixel for pixel — the covered word does not show (the page drawn
    /// without it is the same), the free word does (the page drawn without it is not).
    /// </summary>
    [Fact]
    public void CompressPreview_BeforeCompressing_DrawsThePageAsTheDisplayDraws()
    {
        static byte[] File(string covered, string free) => Page(
            $"0 g BT /F1 24 Tf 40 200 Td ({covered}) Tj ET 1 g 30 190 220 40 re f 0 g BT /F1 24 Tf 40 100 Td ({free}) Tj ET");
        var file = File("VERDECKT", "FREI");
        WithCompress(file, "p1d-komprimieren-verdeckt.pdf", compress =>
        {
            using var before = Pixels(compress.BeforeImage!);
            var displayed = Displayed(file, before.Width);
            Assert.Equal(displayed, before.Bytes);
            Assert.Equal(displayed, Displayed(File("", "FREI"), before.Width));
            Assert.NotEqual(displayed, Displayed(File("VERDECKT", ""), before.Width));
            return Task.CompletedTask;
        });
    }

    /// <summary>
    /// ISO 32000-2, 6.3.2.2, sentence 2: rendering respects the default configuration of optional content. A page with a red square on a
    /// layer the file switches off and a blue square on a layer that is on: the previews before and after compressing show the blue square
    /// and paper where the red one lies.
    /// </summary>
    [Fact]
    public void CompressPreviews_ShowNothingOfALayerSwitchedOff_TheLayerSwitchedOnIsDrawn()
    {
        var file = Page("/OC /Off BDC 1 0 0 rg 40 40 80 80 re f EMC /OC /On BDC 0 0 1 rg 180 180 80 80 re f EMC");
        WithCompress(file, "p1d-komprimieren-ebenen.pdf", compress =>
        {
            foreach (var (image, which) in new[] { (compress.BeforeImage!, "vorher"), (compress.AfterImage!, "nachher") })
            {
                using var bitmap = Pixels(image);
                Assert.True(Paper(At(bitmap, 80, 80)), $"{which}: die ausgeschaltete Ebene ist zu sehen ({At(bitmap, 80, 80)})");
                Assert.True(Blue(At(bitmap, 220, 220)), $"{which}: die eingeschaltete Ebene fehlt ({At(bitmap, 220, 220)})");
            }
            return Task.CompletedTask;
        });
    }

    /// <summary>
    /// ISO 32000-2, 6.3.2.2, sentence 3, with 12.5.3 (Table 167, flag Hidden): the appearance of an annotation is drawn as its flags say. A
    /// page with two annotations with an appearance — a red one with the flag Hidden, a blue one without any flag: the previews before and
    /// after compressing show the blue one and paper where the red one lies.
    /// </summary>
    [Fact]
    public void CompressPreviews_DrawAnAnnotationOnlyAsItsFlagsSay_HiddenIsNotDrawn()
    {
        var file = Page("0.5 g 20 270 260 15 re f", "9 0 R 10 0 R", new()
        {
            [9] = "<</Type/Annot/Subtype/Square/Rect[40 40 120 120]/F 2/AP<</N 11 0 R>>>>",
            [10] = "<</Type/Annot/Subtype/Square/Rect[180 180 260 260]/AP<</N 12 0 R>>>>",
            [11] = ("/Type/XObject/Subtype/Form/BBox[0 0 80 80]", "1 0 0 rg 0 0 80 80 re f"),
            [12] = ("/Type/XObject/Subtype/Form/BBox[0 0 80 80]", "0 0 1 rg 0 0 80 80 re f"),
        });
        WithCompress(file, "p1d-komprimieren-anmerkungen.pdf", compress =>
        {
            foreach (var (image, which) in new[] { (compress.BeforeImage!, "vorher"), (compress.AfterImage!, "nachher") })
            {
                using var bitmap = Pixels(image);
                Assert.True(Paper(At(bitmap, 80, 80)), $"{which}: die verborgene Anmerkung ist zu sehen ({At(bitmap, 80, 80)})");
                Assert.True(Blue(At(bitmap, 220, 220)), $"{which}: die Anmerkung ohne Kennzeichen fehlt ({At(bitmap, 220, 220)})");
            }
            return Task.CompletedTask;
        });
    }

    // ------------------------------------------------------------ 6.3.2.1, sentence 7: bit 5 on the ways that take content out

    private const string Line = "Kopierprobe zum Recht der Datei";

    /// <summary>One A4 page with the line <see cref="Line"/> and the 4 × 4 grey image /Im drawn over 100…300 × 500…600, encrypted granting <paramref name="permissions"/>.</summary>
    private static byte[] Encrypted(PdfPermissions permissions)
    {
        var pdf = TestPdf.Simple(1, "Testdokument");
        var pixels = new byte[16];
        for (var i = 0; i < 16; i++) pixels[i] = (byte)(i % 5 == 0 ? 60 : 200);
        var image = pdf.Add(new PdfStream(TestPdf.Dict(("Type", TestPdf.N("XObject")), ("Subtype", TestPdf.N("Image")), ("Width", PdfInteger.Of(4)),
            ("Height", PdfInteger.Of(4)), ("BitsPerComponent", PdfInteger.Of(8)), ("ColorSpace", TestPdf.N("DeviceGray"))), pixels));
        ((PdfDictionary)pdf.Get(2)).GetDictionary(PdfName.Resources)!.Set(PdfName.Get("XObject"), TestPdf.Dict(("Im", TestPdf.Ref(image))));
        pdf.Replace(4, TestPdf.FlateStream(System.Text.Encoding.ASCII.GetBytes($"BT /F1 14 Tf 72 760 Td ({Line}) Tj ET q 200 0 0 100 100 500 cm /Im Do Q")));
        return pdf.Build(cipher: PdfCipher.Rc4, user: "", permissions: permissions);
    }

    /// <summary>Opens <paramref name="file"/> in the main window as user and hands it to <paramref name="check"/>; nothing is saved.</summary>
    private static void WithMainWindow(byte[] file, string name, Func<MainViewModel, DocumentViewModel, Window, Task> check)
    {
        var path = TestFiles.Write(file, name);
        UiSession.Run(async () =>
        {
            var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
            window.Show();
            try
            {
                await vm.OpenAsync([path]);
                var doc = vm.SelectedDocument!;
                Assert.Equal(3, doc.Document.Security!.Revision);
                Assert.False(doc.Document.Security.IsOwner);
                await check(vm, doc, window);
            }
            finally
            {
                vm.AskSaveChanges = _ => Task.FromResult(SaveChoice.Discard);
                window.Close();
            }
        });
    }

    /// <summary>
    /// ISO 32000-2, 6.3.2.1, sentence 7, with 7.6.4.2, Table 22, bit 5: copying selected text takes text out of the document. In a file
    /// that does not grant copying, the command „Kopieren“ puts nothing on the clipboard and says why; in the same file granting bit 5 the
    /// marked line goes onto the clipboard and nothing is reported.
    /// </summary>
    [Theory]
    [InlineData(WithoutCopying, false)]
    [InlineData(WithoutCopying | PdfPermissions.Copy, true)]
    public void CopySelection_OnlyWhereTheFileGrantsCopying(PdfPermissions permissions, bool allowed)
    {
        WithMainWindow(Encrypted(permissions), "p1d-auswahl-kopieren.pdf", async (vm, doc, window) =>
        {
            Assert.Equal(allowed, doc.CopyAllowed);
            var copied = new List<string>();
            vm.SetClipboardText = text =>
            {
                copied.Add(text);
                return Task.CompletedTask;
            };
            vm.SetClipboardSelection = selection =>
            {
                copied.Add(selection.Text);
                return Task.CompletedTask;
            };
            var text = await doc.GetTextAsync(0);
            doc.Select(0, Assert.Single(text.Find(Line)));
            Assert.True(doc.HasContentSelection);
            vm.Message = "";
            await vm.CopySelectionCommand.ExecuteAsync(null);
            if (allowed)
            {
                Assert.Equal(Line, Assert.Single(copied).Trim());
                Assert.Equal("", vm.Message);
                return;
            }
            Assert.Empty(copied);
            Assert.True(vm.Message.Length > 0, "nichts gesagt");
        });
    }

    /// <summary>
    /// ISO 32000-2, 6.3.2.1, sentence 7, with 7.6.4.2, Table 22, bit 5: saving the pages as image files (Datei → Exportieren → Seiten als
    /// Bilder) takes the graphics of the document out of it. In a file that does not grant copying nothing is written into the chosen folder
    /// and the window says why; in the same file granting bit 5 the page is written as an image file and no failure is reported.
    /// </summary>
    [Theory]
    [InlineData(WithoutCopying, false)]
    [InlineData(WithoutCopying | PdfPermissions.Copy, true)]
    public void ExportPagesAsImages_OnlyWhereTheFileGrantsCopying(PdfPermissions permissions, bool allowed)
    {
        WithMainWindow(Encrypted(permissions), "p1d-seiten-als-bilder.pdf", async (vm, doc, window) =>
        {
            Assert.Equal(allowed, doc.CopyAllowed);
            var folder = Directory.CreateTempSubdirectory("pdf-knead-p1d-bilder-").FullName;
            vm.PickPageImages = (start, _, _) =>
                Task.FromResult<Core.Imaging.PageImageSettings?>(start with { Format = Core.Imaging.PageImageFormat.Png, OneFile = false, SelectedOnly = false, Dpi = 72 });
            vm.PickFolder = _ => Task.FromResult<string?>(folder);
            vm.Message = "";
            await vm.ExportImagesCommand.ExecuteAsync(null);
            var files = Directory.GetFiles(folder);
            if (allowed)
            {
                Assert.Equal("", vm.Message);
                Assert.EndsWith(".png", Assert.Single(files));
                return;
            }
            Assert.Empty(files);
            Assert.True(vm.Message.Length > 0, "nichts gesagt");
        });
    }

    /// <summary>
    /// ISO 32000-2, 6.3.2.1, sentence 7, with 7.6.4.2, Table 22, bit 5: an image of the page copied or saved — from „Bildinfo“ or chosen with
    /// „Bilder bearbeiten“ — is graphics taken out of the document. In a file that does not grant copying both ways name the reason and
    /// neither puts the image on the clipboard nor writes a file; in the same file granting bit 5 the image is copied and saved on both ways.
    /// </summary>
    [Theory]
    [InlineData(WithoutCopying, false)]
    [InlineData(WithoutCopying | PdfPermissions.Copy, true)]
    public void ImageOfThePage_CopiedAndSavedOnlyWhereTheFileGrantsCopying(PdfPermissions permissions, bool allowed)
    {
        WithMainWindow(Encrypted(permissions), "p1d-bild.pdf", async (vm, doc, window) =>
        {
            Assert.Equal(allowed, doc.CopyAllowed);
            var folder = Directory.CreateTempSubdirectory("pdf-knead-p1d-bild-").FullName;
            var clipboard = 0;
            vm.SetClipboardImage = (_, _, _) =>
            {
                clipboard++;
                return Task.CompletedTask;
            };
            var saved = 0;
            vm.PickImageSavePath = (_, suggested, _) => Task.FromResult<string?>(Path.Combine(folder, $"{++saved} {suggested}"));

            // „Bildinfo“: the image under the point
            await doc.InspectImageAsync(0, 200, 550);
            Assert.NotNull(doc.InspectedImage);
            Assert.Equal(allowed, doc.ImageExportBlocked() is null);
            vm.Message = "";
            await vm.CopyImageCommand.ExecuteAsync(null);
            await vm.SaveImageCommand.ExecuteAsync(null);
            if (allowed)
            {
                Assert.Equal("", vm.Message);
                Assert.Equal(1, clipboard);
                Assert.Single(Directory.GetFiles(folder));
            }
            else
            {
                Assert.True(vm.Message.Length > 0, "nichts gesagt");
                Assert.Equal(0, clipboard);
                Assert.Empty(Directory.GetFiles(folder));
            }

            // „Bilder bearbeiten“: the image chosen
            await doc.ContentObjectsOnAsync(0);
            Assert.True(doc.SelectImageAt(0, 200, 550, single: false));
            Assert.Equal(allowed, doc.SelectedImagesExportBlocked() is null);
            vm.Message = "";
            await vm.CopyEditedImageCommand.ExecuteAsync(null);
            await vm.SaveEditedImageCommand.ExecuteAsync(null);
            if (allowed)
            {
                Assert.Equal("", vm.Message);
                Assert.Equal(2, clipboard);
                Assert.Equal(2, Directory.GetFiles(folder).Length);
            }
            else
            {
                Assert.True(vm.Message.Length > 0, "nichts gesagt");
                Assert.Equal(0, clipboard);
                Assert.Empty(Directory.GetFiles(folder));
            }
        });
    }
}
