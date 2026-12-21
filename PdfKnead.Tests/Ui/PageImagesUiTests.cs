using System.Buffers.Binary;
using PdfKnead.Core.Imaging;
using PdfKnead.Tests.Pdf;
using PdfKnead.ViewModels;
using PdfKnead.Views;

namespace PdfKnead.Tests.Ui;

/// <summary>Saving pages as image files from the main window (Datei → Exportieren → Seiten als Bilder).</summary>
[Collection(nameof(UiCollection))]
public sealed class PageImagesUiTests
{
    /// <summary>
    /// TIFF 6.0, section 12, PageNumber, with section 8, NewSubfileType: a page chosen alone and saved as a TIFF file of its own names its
    /// place in the document — the second of three pages is (1, 3) with bit 1 set. The window handed on only the chosen pages, and the file
    /// named the first of a document of one page, (0, 1) and 0 (docs/FEHLERGEDAECHTNIS.md, No. 1410).
    /// </summary>
    [Fact]
    public void ChosenPageAsTiff_KeepsItsNumberInTheDocument()
    {
        var pdf = TestFiles.Write(TestPdf.Simple(pages: 3).Build(), "seiten-als-tiff.pdf");
        var folder = Directory.CreateTempSubdirectory("pdf-knead-seiten-tiff-").FullName;
        UiSession.Run(async () =>
        {
            var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
            window.Show();
            try
            {
                await vm.OpenAsync([pdf]);
                var doc = vm.SelectedDocument!;
                foreach (var p in doc.Pages) p.IsSelected = false;
                doc.Pages[1].IsSelected = true;
                vm.PickPageImages = (start, _, _) =>
                    Task.FromResult<PageImageSettings?>(start with { Format = PageImageFormat.Tiff, OneFile = false, SelectedOnly = true, Dpi = 36 });
                vm.PickFolder = _ => Task.FromResult<string?>(folder);
                vm.Message = "";
                await vm.ExportImagesCommand.ExecuteAsync(null);
                Assert.Equal("", vm.Message);
                var tiff = File.ReadAllBytes(Assert.Single(Directory.GetFiles(folder)));
                Assert.Equal([1u, 3u], Field(tiff, 297));
                Assert.Equal([2u], Field(tiff, 254));
            }
            finally
            {
                vm.AskSaveChanges = _ => Task.FromResult(SaveChoice.Discard);
                window.Close();
                Directory.Delete(folder, true);
            }
        });
    }

    /// <summary>The values of a field of the first directory of a big-endian TIFF file, held in the entry itself (four bytes at most).</summary>
    private static uint[] Field(byte[] file, int tag)
    {
        var at = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(4));
        for (var i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at)); i++)
        {
            var e = at + 2 + i * 12;
            if (BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(e)) != tag) continue;
            var shorts = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(e + 2)) == 3;
            var count = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(e + 4));
            return [.. Enumerable.Range(0, count).Select(k => shorts
                ? BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(e + 8 + 2 * k))
                : BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(e + 8 + 4 * k)))];
        }
        return [];
    }
}
