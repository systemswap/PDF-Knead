using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using PdfKnead.Controls;
using PdfKnead.Tests.Pdf;
using PdfKnead.ViewModels;
using PdfKnead.Views;

namespace PdfKnead.Tests.Ui;

/// <summary>The page list on the left: one click on a page shows it in the document view.</summary>
[Collection(nameof(UiCollection))]
public sealed class PageListClickTests
{
    private static void Pump(Window window, int milliseconds)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < until)
        {
            UiSession.Capture(window);
            Thread.Sleep(16);
        }
    }

    private static Point CenterOf(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    /// <summary>The pages whose entries stand wholly inside the list.</summary>
    private static int[] Visible(ListBox list) => [.. Enumerable.Range(0, list.ItemCount).Where(i => list.ContainerFromIndex(i) is ListBoxItem { IsVisible: true } c
        && c.IsAttachedToVisualTree() && c.TranslatePoint(default, list) is { } p && p.Y >= 0 && p.Y + c.Bounds.Height <= list.Bounds.Height)];

    private static void Click(Window window, ListBox list, int index)
    {
        var item = (ListBoxItem)list.ContainerFromIndex(index)!;
        var at = CenterOf(window, item);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Pump(window, 150);
    }

    [Fact]
    public void OneClickOnAPage_ShowsIt_AlsoAfterTheViewWasScrolledElsewhere()
    {
        var pdf = TestFiles.Write(TestPdf.Simple(pages: 40).Build(), "seitenliste.pdf");
        UiSession.Run(async () =>
        {
            var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
            window.Show();
            try
            {
                await vm.OpenAsync([pdf]);
                var doc = vm.SelectedDocument!;
                var list = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "PageList");
                Pump(window, 300);
                // a click on the page next to the current one
                Click(window, list, 1);
                Assert.Equal(1, doc.CurrentPage!.Index);

                // the view goes to another page (the list follows), then a page next to it is clicked
                doc.CurrentPage = doc.Pages[20];
                Pump(window, 400);
                var near = Visible(list).First(i => i != 20);
                Click(window, list, near);
                Assert.Equal(near, doc.CurrentPage!.Index);

                // the list is scrolled by the wheel until the selected page is out of sight — it has no entry any more —, then a
                // visible page is clicked once: the view shows it, and only it is selected (the page commands act on the selection)
                var over = list.TranslatePoint(new Point(list.Bounds.Width / 2, list.Bounds.Height / 2), window)!.Value;
                for (var i = 0; i < 40; i++)
                {
                    window.MouseWheel(over, new Vector(0, 1));
                    Pump(window, 20);
                }
                Pump(window, 300);
                var clicked = Visible(list)[0];
                Assert.NotEqual(near, clicked);
                Assert.DoesNotContain(near, Visible(list));
                Click(window, list, clicked);
                Assert.Equal(clicked, doc.CurrentPage!.Index);
                Assert.Equal([clicked], doc.Pages.Where(p => p.IsSelected).Select(p => p.Index));
                var view = window.GetVisualDescendants().OfType<DocumentView>().First();
                Pump(window, 200);
                Assert.True(view.PagePointToView(clicked, 0, 0).Y < view.Bounds.Height, "die Ansicht zeigt die angeklickte Seite nicht");
            }
            finally
            {
                vm.AskSaveChanges = _ => Task.FromResult(SaveChoice.Discard);
                window.Close();
            }
        });
    }
}
