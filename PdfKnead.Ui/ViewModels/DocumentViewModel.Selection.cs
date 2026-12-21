using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Text;
using PdfKnead.Core.Platform;
using PdfKnead.Rendering;

namespace PdfKnead.ViewModels;

/// <summary>One end of the selection in the document view.</summary>
/// <param name="Page">Page index.</param>
/// <param name="Caret">Caret position in the text of the page; -1 = not known yet (the text was not read when the end was set): it is
/// then found from the point.</param>
/// <param name="X">X of the point in page space the end was set at; NaN where the end was set by its caret alone (a word, a line).</param>
/// <param name="Y">Y of that point.</param>
public readonly record struct SelectionEnd(int Page, int Caret, double X = double.NaN, double Y = double.NaN)
{
    /// <summary>Whether the end knows the point it was set at.</summary>
    public bool HasPoint => !double.IsNaN(X) && !double.IsNaN(Y);

    /// <summary>The caret of this end in the text of its page.</summary>
    /// <param name="text">The text of the page.</param>
    /// <returns>A position from 0 to the length of the text.</returns>
    internal int CaretIn(PageText text) =>
        Caret >= 0 ? Math.Min(Caret, text.Text.Length) : HasPoint ? Math.Max(0, text.CaretForSelection(X, Y)) : 0;
}

/// <summary>What a selection gives to the clipboard.</summary>
/// <param name="Text">The text alone, with the line breaks of the operating system.</param>
/// <param name="Parts">Text and images in reading order.</param>
/// <param name="OmittedText">Text under redaction marks was left out.</param>
/// <param name="OmittedImages">Images under redaction marks were left out.</param>
/// <param name="Truncated">Not every image fitted (too many or too large).</param>
/// <param name="Single">The pixels of the image if the selection holds one image and nothing else (RGBA, not premultiplied).</param>
public sealed record SelectionCopy(string Text, IReadOnlyList<ClipPart> Parts, bool OmittedText, bool OmittedImages, bool Truncated,
    (int Width, int Height, byte[] Rgba)? Single = null)
{
    /// <summary>Whether the selection holds an image.</summary>
    public bool HasImages => Parts.Any(p => p is ClipImage);
}

/// <summary>
/// The selection of the document view: from one place in the document to another, across pages, with the images in its range — the
/// way a word processor selects. On the first page it runs from its start to the end of the page, on the last one from the top to its
/// end, the pages between are selected whole; an image belongs to it where the range passes over it.
/// </summary>
public sealed partial class DocumentViewModel
{
    /// <summary>At most this many images go to the clipboard with one copy.</summary>
    internal const int MaxCopiedImages = 200;

    /// <summary>At most this many bytes of PNG data go to the clipboard with one copy (the formats repeat them, RTF doubled).</summary>
    internal const long MaxCopiedImageBytes = 64L << 20;

    private SelectionEnd? _selectionFrom, _selectionTo;   // in the order of the document; null = nothing selected
    private bool _selectionWhole;

    // the images of a page are listed once per display list (a large drawing has hundreds of thousands of entries)
    private static readonly ConditionalWeakTable<DisplayList, List<ImagePlace>> ImagePlaces = new();

    /// <summary>Where the selection begins, in the order of the document; null without a selection.</summary>
    public SelectionEnd? SelectionFrom => _selectionFrom;

    /// <summary>Where the selection ends.</summary>
    public SelectionEnd? SelectionTo => _selectionTo;

    /// <summary>Whether something is selected in the document view: text, or a range that may hold images.</summary>
    public bool HasContentSelection { get; private set; }

    private void SetSelection(SelectionEnd? from, SelectionEnd? to, bool whole)
    {
        if (from == _selectionFrom && to == _selectionTo && whole == _selectionWhole) return;
        var had = HasContentSelection;
        (_selectionFrom, _selectionTo, _selectionWhole) = (from, to, whole);
        HasContentSelection = from is { } a && to is { } b && (whole || !Collapsed(a, b));
        if (had != HasContentSelection) OnPropertyChanged(nameof(HasContentSelection));
        HighlightsChanged?.Invoke();
    }

    /// <summary>Both ends at the same place: nothing between them.</summary>
    private static bool Collapsed(SelectionEnd a, SelectionEnd b) =>
        a.Page == b.Page && (a.Caret < 0 || b.Caret < 0 || a.Caret == b.Caret)
        && (!a.HasPoint || !b.HasPoint || (Math.Abs(a.X - b.X) < 3 && Math.Abs(a.Y - b.Y) < 3));

    /// <summary>Selects a range of the text of one page (a word, a line, a search hit).</summary>
    /// <param name="page">Page index; -1 = no selection.</param>
    /// <param name="range">Range in the page text; empty = no selection.</param>
    public void Select(int page, TextRange range)
    {
        if (page < 0 || range.IsEmpty) SetSelection(null, null, false);
        else SetSelection(new SelectionEnd(page, range.Start), new SelectionEnd(page, range.End), false);
    }

    /// <summary>Selects from one place to another (dragging with the mouse); the two may come in either order.</summary>
    /// <param name="anchor">Where the selection was begun.</param>
    /// <param name="focus">Where the pointer is now.</param>
    public void SelectBetween(SelectionEnd anchor, SelectionEnd focus)
    {
        if ((uint)anchor.Page >= (uint)Pages.Count || (uint)focus.Page >= (uint)Pages.Count)
        {
            SetSelection(null, null, false);
            return;
        }
        var swap = anchor.Page != focus.Page ? anchor.Page > focus.Page
            : anchor.Caret >= 0 && focus.Caret >= 0 && anchor.Caret != focus.Caret ? anchor.Caret > focus.Caret
            : anchor.HasPoint && focus.HasPoint && DisplayY(anchor) > DisplayY(focus);
        if (swap) SetSelection(focus, anchor, false);
        else SetSelection(anchor, focus, false);
    }

    /// <summary>Selects the whole document: the text and the images of every page (Ctrl+A).</summary>
    public void SelectAll()
    {
        if (Pages.Count == 0) SetSelection(null, null, false);
        else SetSelection(new SelectionEnd(0, 0), new SelectionEnd(Pages.Count - 1, int.MaxValue), true);
    }

    /// <summary>Clears the selection.</summary>
    public void ClearSelection() => SetSelection(null, null, false);

    /// <summary>Whether the selection reaches onto a page.</summary>
    /// <param name="page">Page index.</param>
    /// <returns>True if the page lies between the two ends (inclusive).</returns>
    public bool SelectionCovers(int page) =>
        HasContentSelection && _selectionFrom is { } from && _selectionTo is { } to && page >= from.Page && page <= to.Page;

    /// <summary>The selected range in the text of a page.</summary>
    /// <param name="page">Page index.</param>
    /// <param name="text">The text of that page.</param>
    /// <returns>The range; empty if the selection does not reach onto the page or holds none of its text.</returns>
    public TextRange SelectedRangeOn(int page, PageText text) =>
        SelectionCovers(page) ? RangeOn(_selectionFrom!.Value, _selectionTo!.Value, _selectionWhole, page, text) : default;

    private static TextRange RangeOn(SelectionEnd from, SelectionEnd to, bool whole, int page, PageText text)
    {
        var length = text.Text.Length;
        if (page < from.Page || page > to.Page) return default;
        if (whole || (page > from.Page && page < to.Page)) return new TextRange(0, length);
        if (from.Page == to.Page) return PageText.Between(from.CaretIn(text), to.CaretIn(text));
        if (page == from.Page)
        {
            var start = from.CaretIn(text);
            return new TextRange(start, length - start);
        }
        return new TextRange(0, to.CaretIn(text));
    }

    /// <summary>Page of the selection where it lies on one page; -1 without a selection or where it spans pages.</summary>
    public int SelectionPage => HasContentSelection && _selectionFrom is { } from && _selectionTo is { } to && from.Page == to.Page ? from.Page : -1;

    /// <summary>The selected range where the selection lies on one page whose text has been read; empty otherwise.</summary>
    public TextRange Selection => SelectionPage is >= 0 and var page && TryGetText(page) is { } text ? SelectedRangeOn(page, text) : default;

    /// <summary>The selected text of the pages whose text has been read (for tests; copying reads every page: <see cref="CopySelectionAsync"/>).</summary>
    public string SelectedText
    {
        get
        {
            if (!HasContentSelection || _selectionFrom is not { } from || _selectionTo is not { } to) return "";
            var all = new StringBuilder();
            for (var page = from.Page; page <= to.Page && page < Pages.Count; page++)
            {
                if (TryGetText(page) is not { } text || SelectedRangeOn(page, text) is not { IsEmpty: false } range) continue;
                if (all.Length > 0) all.Append(Environment.NewLine);
                all.Append(text.GetText(range));
            }
            return all.ToString();
        }
    }

    /// <summary>Whether a range holds text to see: more than the line breaks and spaces between lines.</summary>
    /// <param name="text">The text of the page.</param>
    /// <param name="range">A range of it.</param>
    /// <returns>False for an empty range and one of white space only.</returns>
    public static bool HoldsText(PageText text, TextRange range) =>
        !range.IsEmpty && text.Text.AsSpan(Math.Clamp(range.Start, 0, text.Text.Length), Math.Clamp(range.End, range.Start, text.Text.Length) - Math.Clamp(range.Start, 0, text.Text.Length)).ContainsAnyExcept(" \n\r\t\u00A0");

    // ------------------------------------------------------------ Images in the range

    /// <summary>Page space to the page as it is shown (y downwards, the rotation of the page and of the view applied), at 1 unit per point.</summary>
    private Matrix ToDisplay(int page) => DocumentRenderer.PageToDevice(Pages[page].Page, 1, Rotation);

    private double DisplayY(SelectionEnd end) => ToDisplay(end.Page).Transform(end.X, end.Y).Y;

    /// <summary>The images of a page the selection holds.</summary>
    /// <param name="page">Page index.</param>
    /// <param name="list">The display list of that page.</param>
    /// <param name="text">The text of that page if it has been read; without it only the points of the two ends count.</param>
    /// <returns>The images in drawing order; empty if there are none.</returns>
    public IReadOnlyList<ImagePlace> SelectedImagesOn(int page, DisplayList list, PageText? text) =>
        SelectionCovers(page) ? ImagesOn(_selectionFrom!.Value, _selectionTo!.Value, _selectionWhole, page, list, text) : [];

    /// <summary>
    /// A page selected whole gives all its images. Otherwise the selection is a band across the page as it is shown — from the
    /// line (or the point) it begins at down to where it ends, to the foot of the page where it runs on to the next page — and holds
    /// the images whose middle lies in the band. A drag that took no text along is a frame instead: it holds what it touches.
    /// </summary>
    private IReadOnlyList<ImagePlace> ImagesOn(SelectionEnd from, SelectionEnd to, bool whole, int page, DisplayList list, PageText? text)
    {
        if (page < from.Page || page > to.Page || (uint)page >= (uint)Pages.Count) return [];
        var places = ImagePlaces.GetValue(list, ImageInspector.Places);
        if (places.Count == 0 || whole || (page > from.Page && page < to.Page)) return places;
        var toDisplay = ToDisplay(page);
        double top = double.PositiveInfinity, bottom = double.NegativeInfinity;
        void Take(double x, double y)
        {
            var at = toDisplay.Transform(x, y).Y;
            top = Math.Min(top, at);
            bottom = Math.Max(bottom, at);
        }
        if (page == from.Page && from.HasPoint) Take(from.X, from.Y);
        if (page == to.Page && to.HasPoint) Take(to.X, to.Y);
        var range = text is null ? default : RangeOn(from, to, whole, page, text);
        if (text is not null && !range.IsEmpty)
            foreach (var q in text.Quads(range))
            {
                Take(q.X0, q.Y0);
                Take(q.X1, q.Y1);
                Take(q.X2, q.Y2);
                Take(q.X3, q.Y3);
            }
        if (page == from.Page && page < to.Page) bottom = double.PositiveInfinity;
        if (page == to.Page && page > from.Page) top = double.NegativeInfinity;
        // dragged over the page without taking text along: a frame
        RectD? frame = null;
        if (from.Page == to.Page && from.HasPoint && to.HasPoint && (text is null || !HoldsText(text, range)))
        {
            var (ax, ay) = toDisplay.Transform(from.X, from.Y);
            var (bx, by) = toDisplay.Transform(to.X, to.Y);
            frame = RectD.FromLtrb(Math.Min(ax, bx), Math.Min(ay, by), Math.Max(ax, bx), Math.Max(ay, by));
        }
        var found = new List<ImagePlace>();
        foreach (var place in places)
        {
            double left = double.PositiveInfinity, right = double.NegativeInfinity, high = double.PositiveInfinity, low = double.NegativeInfinity;
            foreach (var (x, y) in place.Corners)
            {
                var (dx, dy) = toDisplay.Transform(x, y);
                left = Math.Min(left, dx);
                right = Math.Max(right, dx);
                high = Math.Min(high, dy);
                low = Math.Max(low, dy);
            }
            var middle = (high + low) / 2;
            if (middle >= top && middle <= bottom
                || frame is { } f && f.Left <= right && f.Right >= left && f.Top <= low && f.Bottom >= high)
                found.Add(place);
        }
        return found;
    }

    // ------------------------------------------------------------ Copying

    /// <summary>
    /// What the selection gives to the clipboard: its text and its images in reading order. Every page of the range is read (the text,
    /// and where it has images in the range, its display list); text and images under redaction marks that are not applied yet stay
    /// in the document.
    /// </summary>
    /// <param name="cancel">Cancels the reading.</param>
    /// <returns>The copy; null without a selection.</returns>
    public async Task<SelectionCopy?> CopySelectionAsync(CancellationToken cancel = default)
    {
        if (!HasContentSelection || _selectionFrom is not { } from || _selectionTo is not { } to) return null;
        var whole = _selectionWhole;
        var parts = new List<ClipPart>();
        var chunk = new StringBuilder();
        bool omittedText = false, omittedImages = false, truncated = false;
        long imageBytes = 0;
        var images = 0;
        (int, int, byte[])? single = null;

        void Flush()
        {
            if (chunk.Length == 0) return;
            var piece = PageText.ForPlainText(chunk.ToString().Trim('\n'));
            if (!string.IsNullOrWhiteSpace(piece)) parts.Add(new ClipText(piece));
            chunk.Clear();
        }

        for (var page = from.Page; page <= to.Page && page < Pages.Count; page++)
        {
            cancel.ThrowIfCancellationRequested();
            var item = Pages[page].Item;
            var text = await GetTextAsync(page).WaitAsync(cancel);
            var range = RangeOn(from, to, whole, page, text);
            var toDisplay = ToDisplay(page);

            // the images of the page in the range, from the top of the page down
            var pictures = new List<(double Y, ClipImage Image)>();
            if ((Renderer.TryGetDisplayList(item.Id) ?? await Renderer.GetDisplayList(item.Id).WaitAsync(cancel)) is { } list)
                foreach (var place in ImagesOn(from, to, whole, page, list, text))
                {
                    var box = RectD.FromLtrb(place.Corners.Min(c => c.X), place.Corners.Min(c => c.Y), place.Corners.Max(c => c.X), place.Corners.Max(c => c.Y));
                    if (ExportBlocked(page, box, ownElement: false) is not null)
                    {
                        omittedImages = true;
                        continue;
                    }
                    if (images >= MaxCopiedImages || imageBytes >= MaxCopiedImageBytes)
                    {
                        truncated = true;
                        break;
                    }
                    if (await Task.Run(() => EncodeImage(item, list, place), cancel) is not { } picture) continue;
                    images++;
                    imageBytes += picture.Image.Png.Length;
                    single = images == 1 ? picture.Pixels : null;
                    pictures.Add((place.Corners.Average(c => toDisplay.Transform(c.X, c.Y).Y), picture.Image));
                }
            pictures.Sort((a, b) => a.Y.CompareTo(b.Y));

            // the text line by line; an image goes before the first line that lies below its middle
            var areas = range.IsEmpty ? [] : MarkAreas(page);
            var next = 0;
            if (!range.IsEmpty && chunk.Length > 0) chunk.Append('\n');
            for (var line = range.Start; line < range.End;)
            {
                var stop = text.Text.IndexOf('\n', line, range.End - line);
                if (stop < 0) stop = range.End;
                var lineRange = new TextRange(line, stop - line);
                if (next < pictures.Count && !lineRange.IsEmpty && text.Quads(lineRange) is [var quad, ..])
                {
                    var y = (toDisplay.Transform(quad.X0, quad.Y0).Y + toDisplay.Transform(quad.X2, quad.Y2).Y) / 2;
                    while (next < pictures.Count && pictures[next].Y < y)
                    {
                        Flush();
                        parts.Add(pictures[next++].Image);
                    }
                }
                chunk.Append(Copyable(text, lineRange, areas, ref omittedText));
                if (stop < range.End) chunk.Append('\n');
                line = stop + 1;
            }
            if (next < pictures.Count)
            {
                Flush();
                for (; next < pictures.Count; next++) parts.Add(pictures[next].Image);
            }
        }
        Flush();
        var plain = string.Join(Environment.NewLine, parts.OfType<ClipText>().Select(t => t.Text.Replace("\n", Environment.NewLine)));
        if (plain.Length > 0 || images != 1) single = null;
        return new SelectionCopy(plain, parts, omittedText, omittedImages, truncated, single);
    }

    /// <summary>The text of a range without the characters under redaction marks (they must not leave the document), lines separated by a line feed.</summary>
    private static string Copyable(PageText text, TextRange range, List<RectD> areas, ref bool omitted)
    {
        if (range.IsEmpty) return "";
        if (areas.Count == 0) return text.Text[range.Start..range.End];
        var result = new StringBuilder();
        var start = range.Start;
        for (var c = range.Start; c <= range.End; c++)
        {
            if (c < range.End && !Covered(text, new TextRange(c, 1), areas)) continue;
            // character c lies under a redaction (or the end is reached): take the section before it
            if (c > start) result.Append(text.Text, start, c - start);
            if (c < range.End) omitted = true;
            start = c + 1;
        }
        return result.ToString();
    }

    /// <summary>An image of a page as it is drawn (colours of the screen, mask applied), as a PNG file and as pixels.</summary>
    private (ClipImage Image, (int, int, byte[]) Pixels)? EncodeImage(PageItem item, DisplayList list, ImagePlace place)
    {
        using var use = Renderer.Use(item.Source);
        if (use is null) return null;   // the file is being closed
        try
        {
            // stencil masks in black, as „Bild speichern“ writes them
            var source = list.Images[list.Items.Span[place.Item].Image] with { StencilColor = 0xFF000000 };
            if (PdfImageDecoder.Decode(source, item.Source) is not { } decoded) return null;
            var rgba = decoded.Rgba;
            int width = decoded.Width, height = decoded.Height;
            var c = place.Corners;
            var unit = item.Page.UserUnit;
            var widthPoints = Math.Sqrt(Math.Pow(c[1].X - c[0].X, 2) + Math.Pow(c[1].Y - c[0].Y, 2)) * unit;
            var heightPoints = Math.Sqrt(Math.Pow(c[3].X - c[0].X, 2) + Math.Pow(c[3].Y - c[0].Y, 2)) * unit;
            using var png = new MemoryStream();
            // at most 256 colours as a palette image (ISO/IEC 15948, 12.8; docs/FEHLERGEDAECHTNIS.md, No. 1424); the colours are those the
            // screen draws, sRGB, and the image says so with the profile and gAMA beside it (12.2, 12.3; No. 1431); the size it is drawn at
            // gives the resolution in pHYs (11.3.5.3, 12.11.3; No. 1436)
            (double X, double Y)? dpi = widthPoints > 0 && heightPoints > 0 ? (width * 72 / widthPoints, height * 72 / heightPoints) : null;
            // an opaque image without its alpha channel, as „Bild speichern“ writes it: the channel would only say „opaque“ for every pixel
            // (ISO/IEC 15948, 4.3.2; docs/FEHLERGEDAECHTNIS.md, No. 1471)
            var opaque = true;
            for (var i = 3; i < rgba.Length && opaque; i += 4) opaque = rgba[i] == 255;
            PngEncoder.EncodeColour(width, height, withAlpha: !opaque, () => (y, row) =>
            {
                var source = rgba.AsSpan(y * width * 4, width * 4);
                if (!opaque) source.CopyTo(row);
                else
                    for (var x = 0; x < width; x++)
                    {
                        row[x * 3] = source[x * 4];
                        row[x * 3 + 1] = source[x * 4 + 1];
                        row[x * 3 + 2] = source[x * 4 + 2];
                    }
            }, png, iccProfile: PageImageFiles.RenderedProfile(colour: true), dpi: dpi, level: CompressionLevel.Fastest);
            return (new ClipImage(png.ToArray(), width, height, widthPoints, heightPoints), (width, height, rgba));
        }
        catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
        {
            AppLog.Write("Bild kopieren", e.ToString());   // a damaged image does not stop the copy
            return null;
        }
    }
}
