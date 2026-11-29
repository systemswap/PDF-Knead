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
        var pageNumbers = new Dictionary<int, int>();
        for (var i = 0; i < doc.Pages.Count; i++)
            if (doc.Pages[i].Id is { } id) pageNumbers.TryAdd(id.Number, i);
        var texts = new Dictionary<int, IReadOnlyDictionary<int, MarkedText>>();
        IReadOnlyDictionary<int, MarkedText> TextOf(int page) =>
            texts.TryGetValue(page, out var known) ? known : texts[page] = MarkedContentText.Of(doc, doc.Pages[page], cancel);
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
                case PdfInteger id when holder is not null && pageFrom is not null && PageOf(pageFrom, null) is >= 0 and var page &&
                                        TextOf(page).TryGetValue((int)Math.Clamp(id.Value, -1, int.MaxValue), out var own) && own.Text.Length > 0:
                    yield return new StructureNode(depth, TextNode, page + 1, own.Text, own.FontSize, own.X, own.Y);
                    break;
                case PdfDictionary mcr when holder is not null && mcr.GetName(PdfName.Type)?.Value == "MCR":
                    if (!mcr.ContainsKey(Stm) && PageOf(mcr, pageFrom) is >= 0 and var mcrPage && mcr.Get(Mcid) is PdfInteger mid &&
                        TextOf(mcrPage).TryGetValue((int)Math.Clamp(mid.Value, -1, int.MaxValue), out var referenced) && referenced.Text.Length > 0)
                        yield return new StructureNode(depth, TextNode, mcrPage + 1, referenced.Text, referenced.FontSize, referenced.X, referenced.Y);
                    break;
                case PdfDictionary element when element.Get(S) is PdfName own2 && seen.Add(element):
                    yield return new StructureNode(depth, StandardStructure.Resolve(element, root)?.Name ?? own2.Value, 0, "", 0);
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
/// file sets without a space character, or the next line). Content inside an artifact and the MCIDs of a form are left out.
/// </summary>
internal sealed class MarkedContentText : MarkedContentObserver
{
    private sealed class Run
    {
        public readonly StringBuilder Text = new();
        public readonly Dictionary<int, int> Sizes = [];
        public double EndX, EndY, StartX, StartY;
        public bool Any, Placed;
    }

    private readonly Dictionary<int, Run> _runs = [];

    /// <summary>The text, the most frequent font size and the place of the first character per MCID the page's content marks (within the work limit of the interpreter).</summary>
    public static IReadOnlyDictionary<int, MarkedText> Of(PdfDocument doc, PdfPage page, CancellationToken cancel = default)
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
        return text._runs.ToDictionary(r => r.Key, r => new MarkedText(r.Value.Text.ToString().Trim(),
            r.Value.Sizes.Count == 0 ? 0 : r.Value.Sizes.MaxBy(s => s.Value).Key / 100.0, r.Value.StartX, r.Value.StartY));
    }

    public override void Glyph(int op, int element, int start, int length, RectD cell, RectD ink, Matrix cellToPage, double advance, double fontSize,
        double horizontalScale, bool vertical, Matrix textToPage, string? text, bool hidden, bool invisible)
    {
        if (string.IsNullOrEmpty(text) || InArtifact || Current is not { } key) return;
        if (!_runs.TryGetValue(key, out var run)) _runs[key] = run = new Run();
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
