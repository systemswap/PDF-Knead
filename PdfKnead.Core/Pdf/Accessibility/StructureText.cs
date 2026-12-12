using System.Text;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Core.Pdf.Accessibility;

/// <summary>A node of the structure tree in the order of the tree: an element, or a piece of the text an element holds directly.</summary>
/// <param name="Depth">Its depth in the tree (the kids of the root: 0); a piece of text one deeper than its element.</param>
/// <param name="Type">
/// For an element its standard type after the role map (its own type where none can be told); <see cref="StructureText.TextNode"/> for a
/// piece of text.
/// </param>
/// <param name="Page">For a piece of text the page it stands on (from 1); 0 for an element.</param>
/// <param name="Text">The text of the piece in the order of the content; empty for an element.</param>
/// <param name="FontSize">For a piece of text the font size most of its characters have, in page units; 0 for an element.</param>
/// <param name="X">For a piece of text where its first character begins on the page (baseline, page units); 0 for an element.</param>
/// <param name="Y">For a piece of text the baseline of its first character on the page (page units, from the bottom); 0 for an element.</param>
/// <remarks>
/// The order of the tree is what the producer of the file marked; it can differ from the order on the page (a heading tagged after
/// the paragraphs under it). <paramref name="Page"/>, <paramref name="X"/> and <paramref name="Y"/> let a reader see that.
/// </remarks>
public sealed record StructureNode(int Depth, string Type, int Page, string Text, double FontSize, double X = 0, double Y = 0);

/// <summary>How the file marks a piece of the text of a page (ISO 32000-2, 14.6 and 14.8.2.2).</summary>
public enum MarkedAs
{
    /// <summary>Marked content an element of the structure tree names: real content of the document.</summary>
    Element,

    /// <summary>Inside /Artifact marked content: a running head or foot, a page number, decoration.</summary>
    Artifact,

    /// <summary>Neither: outside every marked content, or in marked content no element of the tree names.</summary>
    Unmarked,
}

/// <summary>A piece of the text of a page with the way the file marks it, in the order of the page content.</summary>
/// <param name="Page">The page (from 1).</param>
/// <param name="Marked">Whether an element of the tree holds the piece, the file calls it an artifact, or neither.</param>
/// <param name="Mcid">The identifier of its marked content in the page's own content; null outside one.</param>
/// <param name="Text">The text of the piece, read as <see cref="StructureNode.Text"/>.</param>
/// <param name="X">Where its first character begins on the page (baseline, page units).</param>
/// <param name="Y">The baseline of its first character on the page (page units, from the bottom).</param>
public sealed record MarkedPiece(int Page, MarkedAs Marked, int? Mcid, string Text, double X, double Y);

/// <summary>
/// The logical structure of a tagged file with its text (ISO 32000-2, 14.7 and 14.8): every structure element in the order of the tree,
/// and under it, in the order of its kids, the text of the marked content it holds directly. The headings with their levels, the
/// paragraphs, the rows and cells of the tables come from what the producer of the file marked — not from the place, size or weight of
/// the characters on the page. Marked content inside a form XObject (/Stm) is not read: its identifiers are the form's own.
/// </summary>
public static class StructureText
{
    /// <summary>The type of a node that is a piece of text.</summary>
    public const string TextNode = "#text";

    private const int MaxElements = 2_000_000, MaxDepth = 256;

    private static readonly PdfName S = PdfName.Get("S"), K = PdfName.Get("K"), Pg = PdfName.Get("Pg"), Mcid = PdfName.Get("MCID"), Stm = PdfName.Get("Stm");

    /// <summary>Whether the file has a structure tree.</summary>
    /// <param name="doc">The document.</param>
    /// <returns>True if the catalog names a structure tree root.</returns>
    public static bool HasStructure(PdfDocument doc) => doc.Catalog?.GetDictionary(PdfName.Get("StructTreeRoot")) is not null;

    /// <summary>The nodes of the structure tree in its order; empty for a file without one.</summary>
    /// <param name="doc">The document.</param>
    /// <param name="cancel">Cancels the work.</param>
    /// <returns>Elements and pieces of text, depth first in the order of /K.</returns>
    public static IEnumerable<StructureNode> Of(PdfDocument doc, CancellationToken cancel = default)
    {
        if (doc.Catalog?.GetDictionary(PdfName.Get("StructTreeRoot")) is not { } root) yield break;
        var texts = new Dictionary<int, IReadOnlyDictionary<int, MarkedText>>();
        IReadOnlyDictionary<int, MarkedText> TextOf(int page) =>
            texts.TryGetValue(page, out var known) ? known : texts[page] = MarkedContentText.Of(doc, doc.Pages[page], cancel);
        foreach (var found in Walk(doc, root, cancel))
        {
            if (found.Type is { } type) yield return new StructureNode(found.Depth, type, 0, "", 0);
            else if (TextOf(found.Page).TryGetValue(found.Mcid, out var own) && own.Text.Length > 0)
                yield return new StructureNode(found.Depth, TextNode, found.Page + 1, own.Text, own.FontSize, own.X, own.Y);
        }
    }

    /// <summary>
    /// The text of the pages piece by piece with the way the file marks each: held by an element of the structure tree, marked as an
    /// artifact, or neither. It shows whether the tree of a tagged file carries all the text its pages show — text the producer left
    /// without a mark is in no node of <see cref="Of"/>. A piece is the text of one marked content of the page, or a stretch of text
    /// between two marked-content operators outside every content of the tree; text inside an artifact counts as artifact also
    /// where a content of the tree lies around it. Marked content the tree names through a form XObject (/Stm) is not followed, as
    /// in <see cref="Of"/>: text of such a form reads as unmarked.
    /// </summary>
    /// <param name="doc">The document.</param>
    /// <param name="first">The first page (from 1).</param>
    /// <param name="last">The last page.</param>
    /// <param name="cancel">Cancels the work.</param>
    /// <returns>The pieces with text, page by page in the order of the page content.</returns>
    public static IEnumerable<MarkedPiece> Coverage(PdfDocument doc, int first = 1, int last = int.MaxValue, CancellationToken cancel = default)
    {
        var held = new HashSet<(int Page, int Mcid)>();
        if (doc.Catalog?.GetDictionary(PdfName.Get("StructTreeRoot")) is { } root)
            foreach (var found in Walk(doc, root, cancel))
                if (found.Type is null) held.Add((found.Page, found.Mcid));
        for (var page = Math.Max(first, 1) - 1; page < Math.Min(last, doc.Pages.Count); page++)
        {
            cancel.ThrowIfCancellationRequested();
            foreach (var (mcid, artifact, text) in MarkedContentText.Pieces(doc, doc.Pages[page], cancel))
            {
                if (text.Text.Length == 0) continue;
                var marked = artifact ? MarkedAs.Artifact : mcid is { } id && held.Contains((page, id)) ? MarkedAs.Element : MarkedAs.Unmarked;
                yield return new MarkedPiece(page + 1, marked, mcid, text.Text, text.X, text.Y);
            }
        }
    }

    /// <summary>An element of the tree (its type) or a marked content an element names (page from 0 and identifier; no type).</summary>
    private readonly record struct Found(int Depth, string? Type, int Page, int Mcid);

    /// <summary>The elements of the tree and the marked contents they name, depth first in the order of /K, without reading a page.</summary>
    private static IEnumerable<Found> Walk(PdfDocument doc, PdfDictionary root, CancellationToken cancel)
    {
        var pageNumbers = new Dictionary<int, int>();
        for (var i = 0; i < doc.Pages.Count; i++)
            if (doc.Pages[i].Id is { } id) pageNumbers.TryAdd(id.Number, i);
        int PageOf(PdfDictionary holder, PdfDictionary? inherited) =>
            (holder.GetRaw(Pg) ?? inherited?.GetRaw(Pg)) is PdfReference r && pageNumbers.TryGetValue(r.Id.Number, out var index) ? index : -1;

        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        // depth first in the order of /K; the page an element names (/Pg) holds for its content without one of its own
        var stack = new Stack<(PdfObject? Node, PdfDictionary? Holder, PdfDictionary? PageFrom, int Depth)>();
        stack.Push((root.Get(K), null, null, 0));
        while (stack.Count > 0 && seen.Count < MaxElements)
        {
            cancel.ThrowIfCancellationRequested();
            var (node, holder, pageFrom, depth) = stack.Pop();
            if (depth > MaxDepth) continue;
            switch (node)
            {
                case PdfArray list:
                    for (var i = Math.Min(list.Count, 1_000_000) - 1; i >= 0; i--) stack.Push((list.Get(i), holder, pageFrom, depth));
                    break;
                // marked content of the page the element names
                case PdfInteger id when holder is not null && pageFrom is not null && PageOf(pageFrom, null) is >= 0 and var page:
                    yield return new Found(depth, null, page, (int)Math.Clamp(id.Value, -1, int.MaxValue));
                    break;
                case PdfDictionary mcr when holder is not null && mcr.GetName(PdfName.Type)?.Value == "MCR":
                    if (!mcr.ContainsKey(Stm) && PageOf(mcr, pageFrom) is >= 0 and var mcrPage && mcr.Get(Mcid) is PdfInteger mid)
                        yield return new Found(depth, null, mcrPage, (int)Math.Clamp(mid.Value, -1, int.MaxValue));
                    break;
                case PdfDictionary element when element.Get(S) is PdfName own2 && seen.Add(element):
                    yield return new Found(depth, StandardStructure.Resolve(element, root)?.Name ?? own2.Value, -1, -1);
                    stack.Push((element.Get(K), element, element.ContainsKey(Pg) ? element : pageFrom, depth + 1));
                    break;
            }
        }
    }
}

/// <summary>The text of one marked content: its characters, the font size most of them have, and where its first character begins.</summary>
internal readonly record struct MarkedText(string Text, double FontSize, double X, double Y);

/// <summary>
/// The text of the marked content of a page per MCID of the page's own content, in the order of the content: the characters as the
/// file maps them to Unicode, a space where the next character begins away from the end of the one before (a gap between words the
/// file sets without a space character, or the next line). Content inside an artifact and the MCIDs of a form are left out of the
/// text per MCID; <see cref="Pieces"/> gives them too — the text inside an artifact and the text outside every MCID of the page,
/// one piece per stretch between two marked-content operators.
/// </summary>
internal sealed class MarkedContentText : MarkedContentObserver
{
    private sealed class Run
    {
        public readonly StringBuilder Text = new();
        public readonly Dictionary<int, int> Sizes = [];
        public double EndX, EndY, StartX, StartY;
        public bool Any, Placed;
        public int? Mcid;
        public bool Artifact;

        public MarkedText Read() =>
            new(Text.ToString().Trim(), Sizes.Count == 0 ? 0 : Sizes.MaxBy(s => s.Value).Key / 100.0, StartX, StartY);
    }

    private readonly Dictionary<int, Run> _runs = [];
    private readonly List<Run> _order = [];
    private Run? _outside;
    private int _outsideAt;

    /// <summary>The text, the most frequent font size and the place of the first character per MCID the page's content marks (within the work limit of the interpreter).</summary>
    public static IReadOnlyDictionary<int, MarkedText> Of(PdfDocument doc, PdfPage page, CancellationToken cancel = default) =>
        Observed(doc, page, cancel)._runs.ToDictionary(r => r.Key, r => r.Value.Read());

    /// <summary>
    /// Every piece of the text of the page in the order of its content: the text per MCID as <see cref="Of"/> gives it, the text
    /// inside an artifact, and the text outside both (no MCID, not an artifact).
    /// </summary>
    public static IReadOnlyList<(int? Mcid, bool Artifact, MarkedText Text)> Pieces(PdfDocument doc, PdfPage page, CancellationToken cancel = default) =>
        [.. Observed(doc, page, cancel)._order.Select(r => (r.Mcid, r.Artifact, r.Read()))];

    private static MarkedContentText Observed(PdfDocument doc, PdfPage page, CancellationToken cancel)
    {
        var text = new MarkedContentText();
        try
        {
            PageInterpreter.Observe(doc, page, text, cancel);
        }
        catch (PdfException)
        {
            // what was seen until the limit or the damage
        }
        return text;
    }

    public override void Glyph(int op, int element, int start, int length, RectD cell, RectD ink, Matrix cellToPage, double advance, double fontSize,
        double horizontalScale, bool vertical, Matrix textToPage, string? text, bool hidden, bool invisible)
    {
        if (string.IsNullOrEmpty(text)) return;
        Run? run;
        if (InArtifact || Current is not { } key)
        {
            // outside the contents the tree can name: a new piece wherever a marked content began or ended since the last character
            var artifact = InArtifact;
            if (_outside is null || _outsideAt != Marks || _outside.Artifact != artifact) _order.Add(_outside = new Run { Artifact = artifact });
            (_outsideAt, run) = (Marks, _outside);
        }
        else if (!_runs.TryGetValue(key, out run))
        {
            _runs[key] = run = new Run { Mcid = key };
            _order.Add(run);
        }
        var size = Math.Abs(fontSize) * textToPage.MeanScale;
        // where the character begins and where the next one would begin, in page space: the origin of the text matrix and the origin
        // moved by the advance (character and word spacing included) — the measure the reading of the page takes. Measured at the
        // cell of the glyph, a pair of letters the file sets apart by its spacing read as two words (docs/FEHLERGEDAECHTNIS.md, No. 1312)
        var (startX, startY) = textToPage.Transform(0, 0);
        var (endX, endY) = vertical ? textToPage.Transform(0, advance) : textToPage.Transform(advance, 0);
        if (run.Any && run.Text.Length > 0 && !char.IsWhiteSpace(run.Text[^1]) && !char.IsWhiteSpace(text[0]) && run.Text[^1] != '-' &&
            double.IsFinite(startX + startY) && Math.Sqrt(Math.Pow(startX - run.EndX, 2) + Math.Pow(startY - run.EndY, 2)) > 0.2 * Math.Max(size, 1))
            run.Text.Append(' ');
        run.Text.Append(text);
        // where the content begins on the page: its first character that is not a space
        if (!run.Placed && !string.IsNullOrWhiteSpace(text) && double.IsFinite(startX + startY)) (run.StartX, run.StartY, run.Placed) = (startX, startY, true);
        if (double.IsFinite(endX + endY)) (run.EndX, run.EndY, run.Any) = (endX, endY, true);
        var rounded = (int)Math.Round(size * 100);
        run.Sizes[rounded] = run.Sizes.GetValueOrDefault(rounded) + text.Length;
    }

    public override void Path(int op, RectD bounds, Matrix ctm, bool hidden)
    {
    }

    public override void Image(int op, Matrix imageToPage, PdfStream? stream, InlineImage? inline, PdfDictionary? resources, bool hidden)
    {
    }

    public override void Shading(int op, RectD bounds, Matrix ctm, bool hidden)
    {
    }
}
