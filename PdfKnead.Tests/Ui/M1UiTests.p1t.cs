using Avalonia.Controls;
using Avalonia.VisualTree;
using PdfKnead.Core.Barcodes.Qr;
using PdfKnead.Core.Ocr;
using PdfKnead.Core.Pdf.Accessibility;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Security;
using PdfKnead.Tests.Pdf;
using PdfKnead.ViewModels;
using PdfKnead.Views;

namespace PdfKnead.Tests.Ui;

/// <summary>
/// New check of module M1, package p1t: ISO 32000-2, 6.3.2.1, sentence 7 — a processor that opens a document for processing respects
/// the standard security handler (7.6.4, Table 22) — on the ways of the main window that work with what the file holds: compressing and
/// the repairs of accessibility, the description and the text recognition change the document (bit 4), reading codes takes text out of
/// its graphics (bit 5).
/// The files are encrypted with revision 3 and open for the user, not the owner.
/// </summary>
[Collection(nameof(UiCollection))]
public sealed class M1P1TUiTests
{
    /// <summary>Granted in the file that does not allow changing: everything else Table 22 knows.</summary>
    private const PdfPermissions WithoutChanging =
        PdfPermissions.Print | PdfPermissions.Copy | PdfPermissions.Annotate | PdfPermissions.FillForms | PdfPermissions.Assemble;

    /// <summary>Granted in the file that does not allow copying: everything else Table 22 knows.</summary>
    private const PdfPermissions WithoutCopying =
        PdfPermissions.Print | PdfPermissions.Modify | PdfPermissions.Annotate | PdfPermissions.FillForms | PdfPermissions.Assemble;

    /// <summary>The message of every action the right to change forbids (as for flattening, cleaning, redacting).</summary>
    private static string ChangeRefusal => Tr.T("Dieses Dokument erlaubt keine Änderungen (Rechte der Datei) — aufheben mit Sicher → Einschränkungen entfernen.");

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
                Assert.False(doc.HasAllRights);
                await check(vm, doc, window);
            }
            finally
            {
                vm.AskSaveChanges = _ => Task.FromResult(SaveChoice.Discard);
                window.Close();
            }
        });
    }

    /// <summary>One A4 page drawing <paramref name="content"/>, a grey image /Im in its resources, encrypted granting <paramref name="permissions"/>.</summary>
    private static byte[] File(string content, PdfPermissions permissions, string? title = "Testdokument")
    {
        var pdf = TestPdf.Simple(1, title);
        var image = pdf.Add(new PdfStream(TestPdf.Dict(("Type", TestPdf.N("XObject")), ("Subtype", TestPdf.N("Image")), ("Width", PdfInteger.Of(4)),
            ("Height", PdfInteger.Of(4)), ("BitsPerComponent", PdfInteger.Of(8)), ("ColorSpace", TestPdf.N("DeviceGray"))),
            Enumerable.Repeat((byte)230, 16).ToArray()));
        ((PdfDictionary)pdf.Get(2)).GetDictionary(PdfName.Resources)!.Set(PdfName.Get("XObject"), TestPdf.Dict(("Im", TestPdf.Ref(image))));
        pdf.Replace(4, TestPdf.FlateStream(System.Text.Encoding.ASCII.GetBytes(content)));
        return pdf.Build(cipher: PdfCipher.Rc4, user: "", permissions: permissions);
    }

    // ------------------------------------------------------------ bit 4: compressing

    /// <summary>
    /// ISO 32000-2, 6.3.2.1, sentence 7, with 7.6.4.2, Table 22, bit 4: compressing rewrites the content of the document — images packed
    /// anew and made smaller, fonts cut down, what is unused left out. A file that does not grant changing refuses it with the message of
    /// every change the rights forbid, before the window opens; a file that grants it opens the window.
    /// </summary>
    [Theory]
    [InlineData(WithoutChanging, false)]
    [InlineData(PdfPermissions.Print | PdfPermissions.Modify, true)]
    public void Compress_OnlyWhereTheFileGrantsChanging(PdfPermissions permissions, bool allowed)
    {
        WithMainWindow(File(System.Text.Encoding.ASCII.GetString(TestPdf.PageContent(1)), permissions), "p1t-komprimieren.pdf", async (vm, doc, window) =>
        {
            Assert.Equal(allowed, doc.CanModifyContent);
            CompressViewModel? shown = null;
            vm.ShowCompress = model =>
            {
                shown = model;
                return Task.FromResult<string?>(null);
            };
            vm.Message = "";
            await vm.CompressCommand.ExecuteAsync(null);
            try
            {
                Assert.Equal(allowed, shown is not null);
                if (!allowed) Assert.Equal(ChangeRefusal, vm.Message);
            }
            finally
            {
                if (shown is not null)
                {
                    shown.Dispose();
                    await shown.Released.WaitAsync(TimeSpan.FromSeconds(30));
                }
            }
        });
    }

    // ------------------------------------------------------------ bit 4: the repairs of „Barrierefreiheit“

    private static List<AccessibilityRow> Rows(DocumentViewModel doc) => [.. doc.AccessibilityGroups.SelectMany(g => g.Rows)];

    /// <summary>
    /// ISO 32000-2, 6.3.2.1, sentence 7, with 7.6.4.2, Table 22, bit 4: the repairs of „Barrierefreiheit“ write into the document — the
    /// title, the language, whether readers show the title. A file that does not grant changing refuses them with the message of every
    /// change the rights forbid: nothing is scheduled for saving, the findings stay. A file that grants it takes them.
    /// </summary>
    [Theory]
    [InlineData(WithoutChanging, false)]
    [InlineData(PdfPermissions.Print | PdfPermissions.Modify, true)]
    public void AccessibilityRepairs_OnlyWhereTheFileGrantsChanging(PdfPermissions permissions, bool allowed)
    {
        WithMainWindow(File("BT /F1 12 Tf 72 780 Td (Ein kurzer deutscher Text mit einigen Woertern.) Tj ET", permissions, title: null),
            "p1t-barrierefrei.pdf", async (vm, doc, window) =>
            {
                Assert.Equal(allowed, doc.CanModifyContent);
                doc.ChosenAccessibilityProfile = DocumentViewModel.AccessibilityProfiles.Single(p => p.Profile == AccessibilityProfile.PdfUa1);
                await vm.ToggleAccessibilityCommand.ExecuteAsync(null);
                await doc.WhenIdle();
                await doc.CheckAccessibilityAsync();
                doc.AccessibilityTitle = "Mustermappe";
                doc.AccessibilityLanguage = "de-DE";
                var repairs = Rows(doc).Where(r => r.Finding.Repair is AccessibilityRepair.Title or AccessibilityRepair.Language or AccessibilityRepair.DisplayDocTitle)
                    .Select(r => r.Finding.Id).ToList();
                Assert.Contains("7.1-9", repairs);   // no title
                foreach (var id in repairs)
                {
                    if (Rows(doc).SingleOrDefault(r => r.Finding.Id == id) is not { } row) continue;
                    vm.Message = "";
                    await doc.RepairAccessibilityCommand.ExecuteAsync(row);
                    if (allowed) continue;
                    Assert.Equal(ChangeRefusal, vm.Message);
                    Assert.Contains(id, Rows(doc).Select(r => r.Finding.Id));
                }
                if (allowed) Assert.Equal("Mustermappe", doc.DescriptionOnSave?.Title);
                else
                {
                    Assert.Null(doc.DescriptionOnSave);
                    Assert.False(doc.IsModified);
                }
            });
    }

    // ------------------------------------------------------------ bit 4: text recognition

    /// <summary>Reads one word on every image and counts the pages.</summary>
    private sealed class Reader : ITextRecognizer
    {
        public int Pages { get; private set; }

        public IReadOnlyList<OcrLine> Recognize(OcrImage image, CancellationToken cancel = default)
        {
            Pages++;
            var s = image.Width / 595.0;
            return [new OcrLine([new OcrWord("Erkannt", [new(72 * s, 100 * s), new(140 * s, 100 * s), new(140 * s, 116 * s), new(72 * s, 116 * s)])], 0.97)];
        }

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// ISO 32000-2, 6.3.2.1, sentence 7, with 7.6.4.2, Table 22, bit 4: the text recognition reads the text off the graphics of the
    /// pages and writes it into their content. A file that does not grant changing refuses it and says so: the window is not shown, no
    /// page is read, the document stays as it is. A file that grants changing is read — also one that does not grant copying (bit 5):
    /// the text stays in the document, and taking it out stays barred there.
    /// </summary>
    [Theory]
    [InlineData(WithoutChanging, false)]
    [InlineData(WithoutCopying, true)]
    [InlineData(PdfPermissions.Print | PdfPermissions.Modify | PdfPermissions.Copy, true)]
    public void TextRecognition_OnlyWhereTheFileGrantsChanging(PdfPermissions permissions, bool allowed)
    {
        WithMainWindow(File("q 595 0 0 842 0 0 cm /Im Do Q", permissions), "p1t-texterkennung.pdf", async (vm, doc, window) =>
        {
            Assert.Equal(allowed, doc.CanModifyContent);
            Assert.Equal(permissions.HasFlag(PdfPermissions.Copy), doc.CopyAllowed);
            var before = doc.Document;
            var reader = new Reader();
            var asked = false;
            vm.OpenRecognizer = _ => reader;
            vm.ShowRecognizeText = _ =>
            {
                asked = true;
                return Task.FromResult(true);
            };
            vm.Message = "";
            vm.Notice = "";
            await vm.RecognizeTextCommand.ExecuteAsync(null);
            Assert.Equal(allowed, asked);
            Assert.Equal(allowed ? 1 : 0, reader.Pages);
            if (allowed) return;
            Assert.Same(before, doc.Document);
            Assert.False(doc.CanUndo);
            Assert.Equal(ChangeRefusal, vm.Message);
        });
    }

    // ------------------------------------------------------------ bit 4: the description of „Eigenschaften“

    /// <summary>
    /// ISO 32000-2, 6.3.2.1, sentence 7, with 7.6.4.2, Table 22, bit 4: title, language and the display of the title set in
    /// „Eigenschaften“ are written into the document. A file that does not grant changing refuses them with the message of every change
    /// the rights forbid and schedules nothing for saving; a file that grants it takes them.
    /// </summary>
    [Theory]
    [InlineData(WithoutChanging, false)]
    [InlineData(PdfPermissions.Print | PdfPermissions.Modify, true)]
    public void Description_AppliedOnlyWhereTheFileGrantsChanging(PdfPermissions permissions, bool allowed)
    {
        WithMainWindow(File("BT /F1 12 Tf 72 780 Td (Text) Tj ET", permissions), "p1t-eigenschaften.pdf", (vm, doc, window) =>
        {
            Assert.Equal(allowed, doc.CanModifyContent);
            doc.ResetDescription();
            doc.EditTitle = "Mustermappe";
            doc.EditLanguage = "de-DE";
            doc.EditDisplayTitle = true;
            vm.Message = "";
            doc.ApplyDescriptionCommand.Execute(null);
            if (allowed)
            {
                Assert.Equal("Mustermappe", doc.DescriptionOnSave?.Title);
                Assert.True(doc.IsModified);
            }
            else
            {
                Assert.Equal(ChangeRefusal, vm.Message);
                Assert.Null(doc.DescriptionOnSave);
                Assert.False(doc.IsModified);
            }
            return Task.CompletedTask;
        });
    }

    // ------------------------------------------------------------ bit 5: reading codes

    private const string CodeText = "P1T-KUNDE-4711";

    /// <summary>A page with a QR code of <see cref="CodeText"/> (3 pt per module, lower left corner at 100, 600); its centre in page space.</summary>
    private static (byte[] File, double X, double Y) CodePage(PdfPermissions permissions)
    {
        var qr = QrEncoder.Encode(CodeText, QrErrorCorrection.M);
        return (File(BarcodeUiTests.Vector(qr, 100, 600, 3), permissions), 100 + qr.Width * 1.5, 600 + qr.Height * 1.5);
    }

    /// <summary>
    /// ISO 32000-2, 6.3.2.1, sentence 7, with 7.6.4.2, Table 22, bit 5: the content of a code read on the page is text taken out of the
    /// document. „Inhalt kopieren“ and „Angaben kopieren“ put nothing on the clipboard in a file that does not grant copying and say why;
    /// a file that grants it copies.
    /// </summary>
    [Theory]
    [InlineData(WithoutCopying, false)]
    [InlineData(PdfPermissions.Print | PdfPermissions.Copy, true)]
    public void CodeContent_CopiedOnlyWhereTheFileGrantsCopying(PdfPermissions permissions, bool allowed)
    {
        var (file, x, y) = CodePage(permissions);
        WithMainWindow(file, "p1t-codes-kopieren.pdf", async (vm, doc, window) =>
        {
            Assert.Equal(allowed, doc.CopyAllowed);
            var copied = new List<string>();
            vm.SetClipboardText = text =>
            {
                copied.Add(text);
                return Task.CompletedTask;
            };
            vm.Tool = ViewTool.Edit;
            await doc.InspectBarcodeAsync(0, x, y);
            Assert.Equal(CodeText, doc.InspectedBarcode?.Code.Code.Text);
            vm.Message = "";
            await vm.CopyBarcodeTextCommand.ExecuteAsync(null);
            await vm.CopyBarcodeInfoCommand.ExecuteAsync(null);
            if (allowed)
            {
                Assert.Equal(2, copied.Count);
                Assert.Equal(CodeText, copied[0]);
                return;
            }
            Assert.Empty(copied);
            Assert.True(vm.Message.Length > 0, "nichts gesagt");
        });
    }

    /// <summary>
    /// ISO 32000-2, 6.3.2.1, sentence 7, with 7.6.4.2, Table 22, bit 5: the panel of a code read on the page shows its content; in a
    /// file that does not grant copying it shows it as text that cannot be selected — as the window of a hidden text does —, so that it
    /// cannot be copied from the panel past „Inhalt kopieren“. In a file that grants copying it can be selected.
    /// </summary>
    [Theory]
    [InlineData(WithoutCopying, false)]
    [InlineData(PdfPermissions.Print | PdfPermissions.Copy, true)]
    public void CodePanel_ContentSelectableOnlyWhereTheFileGrantsCopying(PdfPermissions permissions, bool allowed)
    {
        var (file, x, y) = CodePage(permissions);
        WithMainWindow(file, "p1t-codes-bereich.pdf", async (vm, doc, window) =>
        {
            vm.Tool = ViewTool.Edit;
            await doc.InspectBarcodeAsync(0, x, y);
            Assert.Equal(CodeText, doc.InspectedBarcode?.Code.Code.Text);
            // the panel lays out with the tool's panel
            UiSession.Capture(window);
            UiSession.Capture(window);
            var shown = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && (t.Text ?? "").Contains(CodeText)).ToList();
            Assert.NotEmpty(shown);   // the panel shows the content
            Assert.Equal(allowed, shown.Any(t => t is SelectableTextBlock));
        });
    }

    // ------------------------------------------------------------ fragment identifiers

    /// <summary>
    /// ISO 32000-2, 6.3.1, sentences 7 and 8 (a permission PDF-Knead does not use, today's behaviour): a processor may support fragment
    /// identifiers at the end of a URI. The window opens file paths, not URIs: what follows „#“ belongs to the name of the file, so a
    /// path with an identifier names a file that is not there — it is said, nothing is opened, nothing is fetched. The same path without
    /// the identifier opens at its first page.
    /// </summary>
    [Fact]
    public void Opening_APathWithAFragmentIdentifier_NamesAnotherFile_WithoutItTheFileOpensAtItsFirstPage_TodaysBehaviour()
    {
        var path = TestFiles.Write(TestPdf.Simple(3, "Testdokument").Build(), "p1t-fragment.pdf");
        UiSession.Run(async () =>
        {
            var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
            window.Show();
            try
            {
                await vm.OpenAsync([path + "#page=2"]);
                Assert.Empty(vm.Documents);
                Assert.True(vm.Message.Length > 0, "nichts gesagt");

                await vm.OpenAsync([path]);
                var doc = Assert.Single(vm.Documents);
                Assert.Equal(3, doc.Document.PageCount);
                Assert.Same(doc.Pages[0], doc.CurrentPage);
            }
            finally
            {
                vm.AskSaveChanges = _ => Task.FromResult(SaveChoice.Discard);
                window.Close();
            }
        });
    }
}
