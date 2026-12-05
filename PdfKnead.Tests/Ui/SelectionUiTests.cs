using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using PdfKnead.Controls;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Platform;
using PdfKnead.Tests.Pdf;
using PdfKnead.ViewModels;
using PdfKnead.Views;
using static PdfKnead.Tests.Pdf.TestPdf;

namespace PdfKnead.Tests.Ui;

/// <summary>
/// Selecting in the document view with „Text markieren“: dragging from anywhere on a page, across pages, with the images in the range;
/// Shift+click, Ctrl+A for the whole document; what goes to the clipboard.
/// </summary>
[Collection(nameof(UiCollection))]
public sealed class SelectionUiTests
{
    /// <summary>
    /// Three pages. Page 1: a line, an image below it, a second line. Page 2: a line, an image, a line. Page 3: one line.
    /// </summary>
    private static byte[] Document()
    {
        var pdf = new TestPdf();
        var pages = pdf.Add(new PdfDictionary());
        var font = pdf.Add(Dict(("Type", N("Font")), ("Subtype", N("Type1")), ("BaseFont", N("Helvetica"))));
        var image = pdf.Add(ImageInfoTests.JpegImage(ImageInfoTests.Jpeg(120, 60, 85), 120, 60));
        PdfObject Page(string content)
        {
            var stream = pdf.Add(new PdfStream(new PdfDictionary(), Encoding.ASCII.GetBytes(content)));
            return Ref(pdf.Add(Dict(("Type", N("Page")), ("Parent", Ref(pages)), ("Contents", Ref(stream)), ("MediaBox", Box(0, 0, 595, 842)),
                ("Resources", Dict(("Font", Dict(("F1", Ref(font)))), ("XObject", Dict(("Bild", Ref(image)))))))));
        }
        var kids = new PdfArray([
            Page("BT /F1 24 Tf 72 760 Td (Erste Zeile) Tj ET q 200 0 0 100 72 500 cm /Bild Do Q BT /F1 24 Tf 72 400 Td (Zweite Zeile) Tj ET"),
            Page("BT /F1 24 Tf 72 760 Td (Dritte Zeile) Tj ET q 150 0 0 150 72 300 cm /Bild Do Q BT /F1 24 Tf 72 200 Td (Vierte Zeile) Tj ET"),
            Page("BT /F1 24 Tf 72 760 Td (Letzte Zeile) Tj ET"),
        ]);
        pdf.Replace(pages, Dict(("Type", N("Pages")), ("Kids", kids), ("Count", PdfInteger.Of(3))));
        pdf.RootNumber = pdf.Add(Dict(("Type", N("Catalog")), ("Pages", Ref(pages))));
        return pdf.Build();
    }

    private static void Pump(Window window, int milliseconds)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < until)
        {
            UiSession.Capture(window);
            Thread.Sleep(16);
        }
    }

    private static string Lines(string text) => text.Replace("\r\n", "\n").Trim('\n');

    private static void Run(double zoom, Func<MainViewModel, DocumentViewModel, Window, DocumentView, Func<int, double, double, Point>, Task> test)
    {
        var pdf = TestFiles.Write(Document(), "auswahl.pdf");
        UiSession.Run(async () =>
        {
            var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
            window.Show();
            try
            {
                await vm.OpenAsync([pdf]);
                var doc = vm.SelectedDocument!;
                doc.ZoomMode = ZoomMode.Custom;
                doc.Zoom = zoom;
                doc.ScrollToPage(0);
                await doc.GetTextAsync(0);
                await doc.GetTextAsync(1);
                Pump(window, 300);
                var view = window.GetVisualDescendants().OfType<DocumentViewer>().Single().View;
                Assert.Equal(ViewTool.SelectText, vm.Tool);
                await test(vm, doc, window, view, (page, x, y) => view.TranslatePoint(view.PagePointToView(page, x, y), window)!.Value);
            }
            finally
            {
                vm.AskSaveChanges = _ => Task.FromResult(SaveChoice.Discard);
                window.Close();
            }
        });
    }

    [Fact]
    public void DragAcrossPages_ThenShiftClick_TakesTextAndImagesInReadingOrder()
    {
        Run(0.25, async (vm, doc, window, view, at) =>
        {
            // from the start of the second line of page 1 to the end of the first line of page 2
            var from = at(0, 60, 410);
            var to = at(1, 300, 770);
            Assert.True(to.Y < window.Height - 40, "Seite 2 ist nicht zu sehen");
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(from + new Point(8, 8), RawInputModifiers.LeftMouseButton);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left);
            Assert.True(doc.HasContentSelection);
            Assert.Equal((0, 1), (doc.SelectionFrom!.Value.Page, doc.SelectionTo!.Value.Page));
            Assert.Equal("Zweite Zeile\nDritte Zeile", Lines(doc.SelectedText));
            var first = (await doc.Renderer.GetDisplayList(doc.Pages[0].Item.Id))!;
            var second = (await doc.Renderer.GetDisplayList(doc.Pages[1].Item.Id))!;
            // the image of page 1 lies above the start, that of page 2 below the end: neither belongs to it
            Assert.Empty(doc.SelectedImagesOn(0, first, doc.TryGetText(0)));
            Assert.Empty(doc.SelectedImagesOn(1, second, doc.TryGetText(1)));

            // Shift+click below the image of page 2, above its last line: the image comes along, the last line does not
            var below = at(1, 300, 255);
            Assert.True(below.Y < window.Height - 20, "die Stelle auf Seite 2 ist nicht zu sehen");
            window.MouseDown(below, MouseButton.Left, RawInputModifiers.Shift);
            window.MouseUp(below, MouseButton.Left, RawInputModifiers.Shift);
            Assert.Equal("Zweite Zeile\nDritte Zeile", Lines(doc.SelectedText));
            Assert.Single(doc.SelectedImagesOn(1, second, doc.TryGetText(1)));
            Assert.Empty(doc.SelectedImagesOn(0, first, doc.TryGetText(0)));

            // Ctrl+C: plain text, and text and image in reading order for word processors
            SelectionCopy? copied = null;
            string? plain = null;
            vm.SetClipboardSelection = c =>
            {
                copied = c;
                return Task.CompletedTask;
            };
            vm.SetClipboardText = t =>
            {
                plain = t;
                return Task.CompletedTask;
            };
            view.Focus();
            window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
            var until = DateTime.UtcNow.AddSeconds(10);
            while (copied is null && DateTime.UtcNow < until) Pump(window, 30);
            Assert.NotNull(copied);
            Assert.Null(plain);
            Assert.Equal("Zweite Zeile\nDritte Zeile", Lines(copied.Text));
            Assert.Collection(copied.Parts,
                p => Assert.Equal("Zweite Zeile\nDritte Zeile", Assert.IsType<ClipText>(p).Text),
                p =>
                {
                    var image = Assert.IsType<ClipImage>(p);
                    Assert.Equal((120, 60), (image.Width, image.Height));
                    Assert.Equal(150, image.WidthPoints, 1);
                    Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], image.Png[..4]);
                });
            Assert.Null(copied.Single);   // text and an image: no single picture
        });
    }

    [Fact]
    public void CtrlA_SelectsEveryPage_AlsoThoseNotYetRead()
    {
        Run(0.6, async (vm, doc, window, view, at) =>
        {
            view.Focus();
            window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
            Assert.True(doc.HasContentSelection);
            Assert.Equal((0, 2), (doc.SelectionFrom!.Value.Page, doc.SelectionTo!.Value.Page));
            var copy = (await doc.CopySelectionAsync())!;
            Assert.Equal("Erste Zeile\nZweite Zeile\nDritte Zeile\nVierte Zeile\nLetzte Zeile", Lines(copy.Text));
            Assert.Collection(copy.Parts,
                p => Assert.Equal("Erste Zeile", Assert.IsType<ClipText>(p).Text),
                p => Assert.IsType<ClipImage>(p),
                p => Assert.Equal("Zweite Zeile\nDritte Zeile", Assert.IsType<ClipText>(p).Text),
                p => Assert.IsType<ClipImage>(p),
                p => Assert.Equal("Vierte Zeile\nLetzte Zeile", Assert.IsType<ClipText>(p).Text));

            // Esc clears it
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(doc.HasContentSelection);
        });
    }

    [Fact]
    public void DragOverAnImageBesideTheText_TakesTheImageAlone_EmptyPaperAndAClickTakeNothing()
    {
        Run(0.6, async (vm, doc, window, view, at) =>
        {
            var list = (await doc.Renderer.GetDisplayList(doc.Pages[0].Item.Id))!;
            var text = doc.TryGetText(0)!;

            // a frame over the corner of the image, between the two lines: neither line is touched
            var from = at(0, 60, 620);
            var to = at(0, 150, 520);
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left);
            Assert.True(doc.HasContentSelection);
            Assert.False(DocumentViewModel.HoldsText(text, doc.SelectedRangeOn(0, text)));
            Assert.Single(doc.SelectedImagesOn(0, list, text));
            var copy = (await doc.CopySelectionAsync())!;
            Assert.Equal("", copy.Text);
            Assert.IsType<ClipImage>(Assert.Single(copy.Parts));
            Assert.Equal((120, 60), (copy.Single!.Value.Width, copy.Single.Value.Height));

            // a click beside it clears the selection
            var beside = at(0, 450, 300);
            window.MouseDown(beside, MouseButton.Left);
            window.MouseUp(beside, MouseButton.Left);
            Assert.False(doc.HasContentSelection);

            // dragging over empty paper selects nothing
            window.MouseDown(beside, MouseButton.Left);
            window.MouseMove(at(0, 520, 250), RawInputModifiers.LeftMouseButton);
            window.MouseUp(at(0, 520, 250), MouseButton.Left);
            Assert.False(doc.HasContentSelection);

            // dragging no longer moves the view on a page (wheel, middle button and „Verschieben“ do)
            var offset = view.Offset;
            window.MouseDown(beside, MouseButton.Left);
            window.MouseMove(beside + new Point(0, -120), RawInputModifiers.LeftMouseButton);
            window.MouseUp(beside + new Point(0, -120), MouseButton.Left);
            Assert.Equal(offset, view.Offset);
            window.MouseDown(beside, MouseButton.Middle);
            window.MouseMove(beside + new Point(0, -120), RawInputModifiers.MiddleMouseButton);
            window.MouseUp(beside + new Point(0, -120), MouseButton.Middle);
            Assert.NotEqual(offset, view.Offset);
        });
    }

    [Fact]
    public void DraggingToTheLowerEdge_ScrollsAlong_AndReachesTheNextPage()
    {
        Run(1.0, async (vm, doc, window, view, at) =>
        {
            await Task.CompletedTask;
            // at this zoom page 2 is out of sight; the pointer stays at the lower edge and the view comes along
            var from = at(0, 60, 770);
            var edge = view.TranslatePoint(new Point(view.Bounds.Width / 2, view.Bounds.Height - 4), window)!.Value;
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(from + new Point(6, 6), RawInputModifiers.LeftMouseButton);
            window.MouseMove(edge, RawInputModifiers.LeftMouseButton);
            var until = DateTime.UtcNow.AddSeconds(15);
            while (doc.SelectionTo is not { Page: >= 1 } && DateTime.UtcNow < until) Pump(window, 50);
            window.MouseUp(edge, MouseButton.Left);
            Assert.True(view.Offset.Y > 100, "die Ansicht ist nicht mitgerollt");
            Assert.Equal(0, doc.SelectionFrom!.Value.Page);
            Assert.True(doc.SelectionTo!.Value.Page >= 1);
            Assert.StartsWith("Erste Zeile\nZweite Zeile", Lines(doc.SelectedText));
        });
    }
}
