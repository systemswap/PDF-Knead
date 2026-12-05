using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using PdfKnead.Core.Pdf.Text;
using PdfKnead.ViewModels;

namespace PdfKnead.Controls;

/// <summary>
/// Selecting in the document view. With „Text markieren“ a press anywhere on a page begins a selection — on text or on free space —,
/// dragging takes everything from there to the pointer along, across pages, with the images in the range; near the upper or lower
/// edge the view scrolls along. Shift+click selects from where the last selection was begun to the click, Ctrl+A the whole document.
/// A click without dragging clears the selection. The redaction tools select text of one page only, from a press on a character (their
/// selection becomes a redaction mark). The view itself is moved with the wheel, the middle mouse button or the tool „Verschieben“.
/// </summary>
public sealed partial class DocumentView
{
    /// <summary>A selection being dragged: where it was begun (page and point in page space, point of the view).</summary>
    private sealed record SelectionDrag(int Page, double X, double Y, Point Start, bool SinglePage)
    {
        /// <summary>The pointer has left the spot of the press: from now on the drag selects.</summary>
        public bool Moved { get; set; }
    }

    private static readonly Cursor ArrowCursor = new(StandardCursorType.Arrow);

    private SelectionDrag? _selectDrag;
    private SelectionDrag? _selectOrigin;   // where the selection shown was begun, for Shift+click
    private Point _selectPointer;
    private double _selectScrollSpeed;
    private bool _selectScrolling;
    private readonly HashSet<int> _selectAwaited = [];   // pages whose text is being read for the selection

    /// <summary>Drops a selection drag and what belongs to it (document or pages changed, capture lost).</summary>
    private void EndSelectionDrag(bool forgetOrigin = false)
    {
        _selectDrag = null;
        _selectScrollSpeed = 0;
        if (forgetOrigin) _selectOrigin = null;
    }

    /// <summary>A press of the left button in a tool that selects. true = the press begins (or made) a selection.</summary>
    private bool SelectionPressed(PointerPressedEventArgs e, Point position)
    {
        if (_doc is not { Tool: ViewTool.SelectText or ViewTool.InsertRedaction or ViewTool.RedactText } doc) return false;
        var redact = doc.Tool != ViewTool.SelectText;
        var hit = TextAt(position);
        // double click: the word, triple click: the line — in the redaction tools at once a mark
        if (hit is { } on && e.ClickCount >= 2)
        {
            var caret = on.Text.CaretAt(on.X, on.Y);
            doc.Select(on.Page, e.ClickCount == 2 ? on.Text.WordAt(caret) : on.Text.LineAt(caret));
            if (redact) doc.RedactSelection();
            else _selectOrigin = null;
            return true;
        }
        if (redact)
        {
            // text of one page, from a press on a character; beside the text the view is moved
            if (hit is not { } start) return false;
            _selectDrag = new SelectionDrag(start.Page, start.X, start.Y, position, SinglePage: true) { Moved = true };
            doc.ClearSelection();
        }
        else
        {
            if (PageAt(position) is not { } page) return false;   // beside the pages the view is moved
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _selectOrigin is { } origin && doc.HasContentSelection && origin.Page < doc.PageCount)
            {
                // Shift+click: from where the selection was begun to here
                _selectDrag = origin with { Start = position };
                _selectDrag.Moved = true;
                _selectPointer = position;
                ExtendSelection(position);
            }
            else
            {
                var (x, y) = ToPage(page, position);
                _selectDrag = new SelectionDrag(page, x, y, position, SinglePage: false);
            }
        }
        _selectPointer = position;
        e.Pointer.Capture(this);
        return true;
    }

    /// <summary>The pointer moved with a selection drag under way. true = handled.</summary>
    private bool SelectionMoved(Point position)
    {
        if (_selectDrag is not { } drag || _doc is null) return false;
        _selectPointer = position;
        if (!drag.Moved)
        {
            var delta = position - drag.Start;
            if (Math.Abs(delta.X) + Math.Abs(delta.Y) <= 3) return true;
            drag.Moved = true;
        }
        ExtendSelection(position);
        ScrollWithSelection(position);
        return true;
    }

    /// <summary>The button was released. true = a selection drag ended here.</summary>
    private bool SelectionReleased(PointerReleasedEventArgs e)
    {
        if (_selectDrag is not { } drag) return false;
        EndSelectionDrag();
        e.Pointer.Capture(null);
        if (_doc is not { } doc) return true;
        if (drag.SinglePage)
        {
            doc.RedactSelection();   // redaction tools: the selection becomes a mark
            return true;
        }
        var position = e.GetPosition(this);
        if (!drag.Moved)
        {
            // a click: the selection goes; beside the text it shows the details of an image there (reading tools)
            doc.ClearSelection();
            _selectOrigin = null;
            if (e.InitialPressMouseButton == MouseButton.Left && TextAt(position) is null) ReadingClick(position);
            return true;
        }
        ExtendSelection(position);
        _selectOrigin = drag;
        if (SelectionIsEmpty(doc))
        {
            doc.ClearSelection();
            _selectOrigin = null;
        }
        return true;
    }

    /// <summary>The view was scrolled (wheel) while a selection is being dragged: it reaches to the pointer's new place.</summary>
    private void SelectionScrolled(Point position)
    {
        if (_selectDrag is not { Moved: true }) return;
        _selectPointer = position;
        ExtendSelection(position);
    }

    /// <summary>Sets the selection from where the drag was begun to a point of the view.</summary>
    private void ExtendSelection(Point position)
    {
        if (_selectDrag is not { } drag || _doc is not { } doc || drag.Page >= doc.PageCount) return;
        if ((drag.SinglePage ? drag.Page : PageNear(position)) is not { } page || page >= _pageRects.Count) return;
        var (x, y) = ToPage(page, position);
        doc.SelectBetween(EndAt(doc, drag.Page, drag.X, drag.Y, drag.SinglePage), EndAt(doc, page, x, y, drag.SinglePage));
    }

    /// <summary>
    /// An end of the selection at a point of a page; its caret is known once the text of the page has been read. The redaction tools
    /// (<paramref name="nearest"/>) take the position at the nearest character, as they always did; reading takes whole lines beside
    /// the text (<see cref="PageText.CaretForSelection"/>).
    /// </summary>
    private SelectionEnd EndAt(DocumentViewModel doc, int page, double x, double y, bool nearest)
    {
        if (doc.TryGetText(page) is { } text) return new SelectionEnd(page, nearest ? text.CaretAt(x, y) : text.CaretForSelection(x, y), x, y);
        if (_selectAwaited.Add(page))
            _ = doc.GetTextAsync(page).ContinueWith(_ => Dispatcher.UIThread.Post(() =>
            {
                _selectAwaited.Remove(page);
                if (!ReferenceEquals(doc, _doc)) return;
                if (_selectDrag is { Moved: true }) ExtendSelection(_selectPointer);
                InvalidateVisual();
            }), TaskScheduler.Default);
        return new SelectionEnd(page, -1, x, y);
    }

    /// <summary>The page under a point of the view, or the shown page nearest to it (between two pages, beside them, beyond the last one).</summary>
    private int? PageNear(Point viewPoint)
    {
        if (PageAt(viewPoint) is { } on) return on;
        var p = viewPoint + _offset;
        int? best = null;
        var bestDistance = double.MaxValue;
        for (var i = 0; i < _pageRects.Count; i++)
        {
            if (!_shown[i]) continue;
            var r = _pageRects[i];
            var dx = Math.Max(0, Math.Max(r.Left - p.X, p.X - r.Right));
            var dy = Math.Max(0, Math.Max(r.Top - p.Y, p.Y - r.Bottom));
            // the page of the pointer's height counts before one that is merely nearer sideways
            var distance = dy * 1000 + dx;
            if (distance < bestDistance) (best, bestDistance) = (i, distance);
        }
        return best;
    }

    /// <summary>Whether a selection on one page holds neither text nor an image (dragged over empty paper).</summary>
    private bool SelectionIsEmpty(DocumentViewModel doc)
    {
        if (doc.SelectionPage is not (>= 0 and var page)) return !doc.HasContentSelection;
        if (doc.TryGetText(page) is not { } text) return false;   // not read yet: it may hold text
        if (DocumentViewModel.HoldsText(text, doc.SelectedRangeOn(page, text))) return false;
        return doc.Renderer.TryGetDisplayList(doc.Pages[page].Item.Id) is { } list && doc.SelectedImagesOn(page, list, text).Count == 0;
    }

    /// <summary>
    /// Scrolls the view while the pointer of a selection drag is at or beyond the upper or lower edge, the faster the further out.
    /// A loop with a delay, not a timer: a timer of the dispatcher never ticks without a screen (docs/FEHLERGEDAECHTNIS.md, No. 20).
    /// </summary>
    private async void ScrollWithSelection(Point position)
    {
        const double Edge = 24;
        var beyond = position.Y < Edge ? position.Y - Edge : position.Y > Bounds.Height - Edge ? position.Y - (Bounds.Height - Edge) : 0;
        _selectScrollSpeed = Math.Clamp(beyond, -80, 80) * 0.6;
        if (_selectScrollSpeed == 0 || _selectScrolling) return;
        _selectScrolling = true;
        try
        {
            while (_selectDrag is { Moved: true } && _selectScrollSpeed != 0)
            {
                var before = _offset;
                Offset += new Vector(0, _selectScrollSpeed);
                if (_offset != before) ExtendSelection(_selectPointer);
                await Task.Delay(16);
            }
        }
        finally
        {
            _selectScrolling = false;
        }
    }

    /// <summary>Draws the selection of a visible page: its text and, over them, the images it holds.</summary>
    private void DrawSelection(DrawingContext context, DocumentViewModel doc, int page, PageText? text, PdfKnead.Core.Pdf.Graphics.Matrix toView)
    {
        if (text is not null && doc.SelectedRangeOn(page, text) is { IsEmpty: false } range)
            foreach (var quad in text.Quads(range)) context.DrawGeometry(SelectionBrush, null, QuadGeometry(quad, toView));
        if (doc.Renderer.TryGetDisplayList(doc.Pages[page].Item.Id) is not { } list) return;
        foreach (var place in doc.SelectedImagesOn(page, list, text))
        {
            var c = place.Corners;
            context.DrawGeometry(SelectionBrush, null, QuadGeometry(new TextQuad(c[0].X, c[0].Y, c[1].X, c[1].Y, c[2].X, c[2].Y, c[3].X, c[3].Y), toView));
        }
    }
}
