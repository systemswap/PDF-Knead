using System.Globalization;
using Avalonia.Controls;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Tests.Pdf;
using PdfKnead.ViewModels;
using PdfKnead.Views;

namespace PdfKnead.Tests.Ui;

/// <summary>
/// New check of module M1, package ed: ISO 32000-1, Annex C (C.2, the limits of the first edition) on the ways of the main window — the
/// zoom a destination asks for, and the nesting of q and Q in a page exported as an image.
/// </summary>
[Collection(nameof(UiCollection))]
public sealed class M1EDUiTests
{
    /// <summary>Opens <paramref name="path"/> in the main window and hands it to <paramref name="check"/>; nothing is saved.</summary>
    private static void EdWithMainWindow(string path, Func<MainViewModel, DocumentViewModel, Window, Task> check)
    {
        UiSession.Run(async () =>
        {
            var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
            window.Show();
            try
            {
                await vm.OpenAsync([path]);
                await check(vm, vm.SelectedDocument!, window);
            }
            finally
            {
                vm.AskSaveChanges = _ => Task.FromResult(SaveChoice.Discard);
                window.Close();
            }
        });
    }

    /// <summary>Three A4 pages, one bookmark leading to page 2 with /XYZ and the zoom <paramref name="zoom"/>.</summary>
    private static string EdOutlined(double zoom) => TestFiles.Write(TestFiles.Build(new Dictionary<int, object>
    {
        [1] = "<</Type/Catalog/Pages 2 0 R/Outlines 6 0 R>>",
        [2] = "<</Type/Pages/Kids[3 0 R 4 0 R 5 0 R]/Count 3/MediaBox[0 0 595 842]>>",
        [3] = "<</Type/Page/Parent 2 0 R>>",
        [4] = "<</Type/Page/Parent 2 0 R>>",
        [5] = "<</Type/Page/Parent 2 0 R>>",
        [6] = "<</Type/Outlines/First 7 0 R/Last 7 0 R/Count 1>>",
        [7] = string.Create(CultureInfo.InvariantCulture, $"<</Title(Abschnitt)/Parent 6 0 R/Dest[4 0 R/XYZ 0 400 {zoom}]>>"),
    }), "ed-lesezeichen.pdf");

    /// <summary>The zoom of the view after following the single bookmark of the file with the zoom <paramref name="zoom"/>.</summary>
    private static double EdZoomAfterTheBookmark(double zoom)
    {
        var shown = double.NaN;
        EdWithMainWindow(EdOutlined(zoom), (vm, doc, window) =>
        {
            vm.FitPageCommand.Execute(null);
            UiSession.Capture(window);
            vm.GoToOutlineCommand.Execute(Assert.Single(PdfOutline.Read(doc.Document)));
            UiSession.Capture(window);
            shown = doc.Zoom;
            return Task.CompletedTask;
        });
        return shown;
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentence 36 (second part: the magnification of a view is kept between about 8 % and 6 400 %) at both ends of that span: a
    /// bookmark whose /XYZ destination asks for 8 % or for 6 400 %. Following it, the view shows the zoom asked for.
    /// </summary>
    [Theory]
    [InlineData(0.08)]
    [InlineData(64.0)]
    public void Outline_AnXyzZoomWithinTheSpan_IsShownAsAsked(double zoom) => Assert.Equal(zoom, EdZoomAfterTheBookmark(zoom), 6);

    /// <summary>
    /// ISO 32000-1, C.2, sentence 36 (second part) beyond the span, with the tolerance decided for it: the view keeps the zoom between its own
    /// ends, 5 % and 6 400 %, and takes a zoom asked for beyond them to the nearer end. A bookmark asking for 10 000 % shows 6 400 %, one asking
    /// for 1 % shows 5 %.
    /// </summary>
    [Theory]
    [InlineData(100.0, DocumentViewModel.MaxZoom)]
    [InlineData(0.01, DocumentViewModel.MinZoom)]
    public void Outline_AnXyzZoomBeyondTheSpan_IsTakenToTheNearestEnd(double zoom, double shown) =>
        Assert.Equal(shown, EdZoomAfterTheBookmark(zoom), 6);

    /// <summary>
    /// ISO 32000-1, C.2, sentence 5 (second part: a writer stays within the limits of Table C.1) with the q/Q nesting of Table C.1 (28), on the
    /// way „PDF als Bild exportieren“: a page whose content nests q and Q 28 levels deep around a filled rectangle. The exported file has the
    /// page, and its content nests q and Q no deeper than 28 levels.
    /// </summary>
    [Fact]
    public void ExportAsImagePdf_APageNesting28LevelsOfQ_IsWrittenNestingNoDeeperThan28()
    {
        var content = string.Concat(Enumerable.Repeat("q ", 28)) + "0 0 1 rg 100 100 200 200 re f " + string.Concat(Enumerable.Repeat("Q ", 28));
        var path = TestFiles.Write(TestFiles.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            [3] = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 400 400]/Resources<<>>/Contents 4 0 R>>",
            [4] = ("", content),
        }), "ed-verschachtelt.pdf");
        var target = Path.Combine(Path.GetDirectoryName(path)!, "ed-als-bild.pdf");
        EdWithMainWindow(path, async (vm, _, _) =>
        {
            vm.PickExportRaster = _ => Task.FromResult<PdfKnead.Rendering.RasterSettings?>(new PdfKnead.Rendering.RasterSettings(72));
            vm.PickSavePath = (_, _, _) => Task.FromResult<string?>(target);
            await vm.ExportImagePdfCommand.ExecuteAsync(null);
        });

        using var exported = PdfDocument.Open(File.ReadAllBytes(target));
        var page = Assert.Single(exported.Pages);
        var contents = page.Dictionary.Get(PdfName.Get("Contents"));
        var (depth, deepest) = (0, 0);
        foreach (var part in contents is PdfArray parts ? Enumerable.Range(0, parts.Count).Select(parts.Get) : [contents])
        {
            var parser = new ContentParser(exported.GetStreamData(Assert.IsType<PdfStream>(part)));
            for (var op = parser.Next(); op is not null; op = parser.Next())
                if (op == "q") deepest = Math.Max(deepest, ++depth);
                else if (op == "Q") depth = Math.Max(0, depth - 1);
        }
        Assert.InRange(deepest, 0, 28);
    }
}
