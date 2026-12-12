using System.Text.Json;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Text;

namespace PdfKnead.Cli;

/// <summary>
/// <c>pdf-knead textzeilen &lt;file&gt; [--seiten a-b]</c>: every text line of the pages as the own reader sees it, one JSON object per line —
/// page, page size, block, the bounds of the block, the start of the line on its baseline (page space, points), the angle, and the runs with
/// font name, size, bold, italic, colour, underline, strike-through, the offset from the baseline of the line („dy“, where a run is
/// raised or lowered) and text. For the second, independent count of the standards
/// (docs/normabgleich/neupruefung): headings, notes, tables, the page frame and the change marks are told apart by these fields. The output
/// goes to a pipe, never into a file of the repository (it holds the text of the document). <c>--struktur</c> gives the structure tree
/// of a tagged file with its text instead, <c>--markierung</c> the text of the pages by the way the file marks it.
/// </summary>
internal static class TextLinesCheck
{
    /// <summary>The deepest level of the outline that is read or written out; items nested deeper are left out.</summary>
    private const int MaxOutlineDepthHere = 64;

    private static readonly PdfName Annots = PdfName.Get("Annots"), Subtype = PdfName.Get("Subtype"), C = PdfName.Get("C"),
        Rect = PdfName.Get("Rect"), QuadPoints = PdfName.Get("QuadPoints"), Contents = PdfName.Get("Contents"), Irt = PdfName.Get("IRT"),
        State = PdfName.Get("State"), StateModel = PdfName.Get("StateModel"), Nm = PdfName.Get("NM"), T = PdfName.Get("T");

    /// <summary>The kinds of annotation that carry the changes of a reviewed file: notes and their replies, and the markup of text.</summary>
    private static readonly HashSet<string> MarkupKinds = ["Text", "StrikeOut", "Caret", "Highlight", "Underline", "Squiggly", "FreeText"];

    /// <summary>
    /// <c>--anmerkungen</c>: the notes and the text markup of the pages, one JSON object per annotation — page, object number, kind, colour
    /// (0xRRGGBB from /C), rectangle, the text under its /QuadPoints as the own reader places it (struck through: the deleted words),
    /// the characters of the page before and after the change („davor“, „danach“: for marked words around them, for a caret or a note
    /// around the point it stands at), /Contents (a caret: the inserted text), the object number it replies to (/IRT) and the review
    /// state of a reply (/State with /StateModel). A norm file that carries its corrections as annotations (ISO 32000-2 EC3) changes its text only through them.
    /// </summary>
    public static int Annotations(PdfDocument doc, int first, int last)
    {
        using var output = Console.OpenStandardOutput();
        return Annotations(doc, first, last, output);
    }

    /// <summary>The annotations of pages <paramref name="first"/> … <paramref name="last"/> (1-based) into <paramref name="output"/>.</summary>
    public static int Annotations(PdfDocument doc, int first, int last, Stream output)
    {
        using var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var newline = "\n"u8.ToArray();
        for (var i = Math.Max(0, first - 1); i < Math.Min(doc.PageCount, last); i++)
        {
            var page = doc.Pages[i];
            if (page.Dictionary.Get(Annots) is not PdfArray annots) continue;
            TextGlyph[]? glyphs = null;
            for (var a = 0; a < annots.Count; a++)
            {
                if (annots.Get(a) is not PdfDictionary annot || annot.GetName(Subtype)?.Value is not { } kind || !MarkupKinds.Contains(kind)) continue;
                writer.WriteStartObject();
                writer.WriteNumber("s", i + 1);
                if (annots[a] is PdfReference own) writer.WriteNumber("id", own.Id.Number);
                writer.WriteString("art", kind);
                if (annot.GetArray(C) is { Count: 3 } colour)
                    writer.WriteString("farbe", string.Concat(Enumerable.Range(0, 3).Select(k =>
                        ((int)Math.Round(Math.Clamp(colour.GetNumber(k) ?? 0, 0, 1) * 255)).ToString("X2"))));
                if (PdfRectangle.From(annot.Get(Rect)) is { } rect)
                {
                    writer.WriteStartArray("rect");
                    foreach (var v in new[] { rect.Left, rect.Bottom, rect.Right, rect.Top }) writer.WriteNumberValue(Math.Round(v, 2));
                    writer.WriteEndArray();
                }
                glyphs ??= PageInterpreter.BuildText(doc, page);
                var place = (First: -1, End: -1);
                if (annot.GetArray(QuadPoints) is { Count: >= 8 } quads)
                {
                    writer.WriteString("unter", TextUnder(glyphs, quads));
                    place = Covered(glyphs, quads);
                }
                else if (PdfRectangle.From(annot.Get(Rect)) is { } at && kind is "Caret" or "Text")
                {
                    var before = InsertionPoint(glyphs, (at.Left + at.Right) / 2, at.Bottom, at.Top);
                    place = (before, before);
                }
                // where the change lies in the text: the characters before and after it, so that the sentence it changes can be found
                // (the words under a strike-out can stand more than once in a clause; a caret has no words of its own)
                if (place.First >= 0)
                {
                    writer.WriteString("davor", Around(glyphs, place.First, -1));
                    writer.WriteString("danach", Around(glyphs, place.End, 1));
                }
                if (annot.GetString(Contents) is { } contents) writer.WriteString("inhalt", contents.ToText());
                if (annot.GetString(T) is { } author) writer.WriteString("von", author.ToText());
                if (annot.GetString(Nm) is { } name) writer.WriteString("nm", name.ToText());
                if (annot.GetRaw(Irt) is PdfReference reply) writer.WriteNumber("irt", reply.Id.Number);
                if (annot.GetString(State) is { } state) writer.WriteString("status", state.ToText());
                if (annot.GetString(StateModel) is { } model) writer.WriteString("statusmodell", model.ToText());
                writer.WriteEndObject();
                writer.Flush();
                output.Write(newline);
                writer.Reset();
            }
        }
        return 0;
    }

    /// <summary>The characters whose centre lies in one of the quadrilaterals (bounds widened by a tenth of their height), in the order of
    /// the content stream, the quadrilaterals one after the other.</summary>
    private static string TextUnder(TextGlyph[] glyphs, PdfArray quads)
    {
        var text = new System.Text.StringBuilder();
        for (var q = 0; q + 8 <= quads.Count && q < 8 * 256; q += 8)
        {
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            for (var k = 0; k < 8; k += 2)
            {
                var x = quads.GetNumber(q + k) ?? 0;
                var y = quads.GetNumber(q + k + 1) ?? 0;
                (minX, maxX, minY, maxY) = (Math.Min(minX, x), Math.Max(maxX, x), Math.Min(minY, y), Math.Max(maxY, y));
            }
            var pad = (maxY - minY) / 10;
            var part = new System.Text.StringBuilder();
            foreach (var g in glyphs)
            {
                var cx = (g.X0 + g.X1 + g.X2 + g.X3) / 4;
                var cy = (g.Y0 + g.Y1 + g.Y2 + g.Y3) / 4;
                if (cx >= minX - pad && cx <= maxX + pad && cy >= minY - pad && cy <= maxY + pad) part.Append(g.Text);
            }
            // the space after the last word reaches into the widened bounds; it is no part of the marked words
            if (part.ToString().Trim() is { Length: > 0 } words) text.Append(text.Length > 0 ? " " : "").Append(words);
        }
        return text.ToString();
    }

    /// <summary>How many characters of context are given before and after a change.</summary>
    private const int ContextLength = 60;

    /// <summary>The range of glyphs (first, one past the last, in the order of the content stream) whose centre lies in one of the
    /// quadrilaterals, as <see cref="TextUnder"/> takes them; (-1, -1) if none does.</summary>
    private static (int First, int End) Covered(TextGlyph[] glyphs, PdfArray quads)
    {
        var (first, last) = (-1, -1);
        for (var q = 0; q + 8 <= quads.Count && q < 8 * 256; q += 8)
        {
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            for (var k = 0; k < 8; k += 2)
            {
                var x = quads.GetNumber(q + k) ?? 0;
                var y = quads.GetNumber(q + k + 1) ?? 0;
                (minX, maxX, minY, maxY) = (Math.Min(minX, x), Math.Max(maxX, x), Math.Min(minY, y), Math.Max(maxY, y));
            }
            var pad = (maxY - minY) / 10;
            for (var i = 0; i < glyphs.Length; i++)
            {
                var g = glyphs[i];
                var cx = (g.X0 + g.X1 + g.X2 + g.X3) / 4;
                var cy = (g.Y0 + g.Y1 + g.Y2 + g.Y3) / 4;
                if (cx < minX - pad || cx > maxX + pad || cy < minY - pad || cy > maxY + pad || g.Text.Trim().Length == 0) continue;
                first = first < 0 ? i : Math.Min(first, i);
                last = Math.Max(last, i);
            }
        }
        return first < 0 ? (-1, -1) : (first, last + 1);
    }

    /// <summary>
    /// The glyph before which a mark without words of its own stands (a caret points between two characters; a note is set beside its
    /// text): among the glyphs of the line the mark touches — the line whose glyphs lie nearest to its height — the one whose left edge
    /// is nearest to <paramref name="x"/>, or one past the last glyph of that line when the mark stands behind it. -1 on a page without
    /// text.
    /// </summary>
    private static int InsertionPoint(TextGlyph[] glyphs, double x, double bottom, double top)
    {
        var middle = (bottom + top) / 2;
        var (line, distance) = (double.NaN, double.MaxValue);
        foreach (var g in glyphs)
        {
            if (g.Text.Trim().Length == 0) continue;
            var cy = (g.Y0 + g.Y1 + g.Y2 + g.Y3) / 4.0;
            // a caret hangs below the line it points into: its top reaches the lower part of the letters
            var d = Math.Min(Math.Abs(cy - top), Math.Abs(cy - middle));
            if (d < distance) (line, distance) = (cy, d);
        }
        if (double.IsNaN(line)) return -1;
        var (best, nearest, lastOfLine, rightEdge) = (-1, double.MaxValue, -1, double.MinValue);
        for (var i = 0; i < glyphs.Length; i++)
        {
            var g = glyphs[i];
            var cy = (g.Y0 + g.Y1 + g.Y2 + g.Y3) / 4.0;
            if (Math.Abs(cy - line) > Math.Max(1.0, g.Size * 0.35)) continue;
            var left = Math.Min(Math.Min(g.X0, g.X1), Math.Min(g.X2, g.X3));
            var right = Math.Max(Math.Max(g.X0, g.X1), Math.Max(g.X2, g.X3));
            if (Math.Abs(left - x) < nearest) (best, nearest) = (i, Math.Abs(left - x));
            if (right > rightEdge) (lastOfLine, rightEdge) = (i, right);
        }
        return lastOfLine >= 0 && Math.Abs(rightEdge - x) < nearest ? lastOfLine + 1 : best;
    }

    /// <summary>Up to <see cref="ContextLength"/> characters before (<paramref name="direction"/> -1: ending before the glyph at
    /// <paramref name="index"/>) or from that glyph on (1), in the order of the content stream; white space runs as one space.</summary>
    private static string Around(TextGlyph[] glyphs, int index, int direction)
    {
        var text = new System.Text.StringBuilder();
        if (direction < 0)
        {
            for (var i = index - 1; i >= 0 && text.Length < ContextLength; i--) text.Insert(0, glyphs[i].Text);
        }
        else
        {
            for (var i = index; i < glyphs.Length && text.Length < ContextLength; i++) text.Append(glyphs[i].Text);
        }
        return System.Text.RegularExpressions.Regex.Replace(text.ToString(), @"\s+", " ").Trim();
    }

    /// <summary><c>--lesezeichen</c>: the outline of the document, one JSON object per item — depth, title and page (the inventory of the
    /// re-check compares it with the headings of both counts).</summary>
    public static int Outline(PdfDocument doc)
    {
        using var output = Console.OpenStandardOutput();
        return Outline(doc, output);
    }

    /// <summary>The outline into <paramref name="output"/> (the tests read it back).</summary>
    public static int Outline(PdfDocument doc, Stream output)
    {
        using var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var newline = "\n"u8.ToArray();
        void Walk(IReadOnlyList<OutlineItem> items, int depth)
        {
            if (depth > MaxOutlineDepthHere) return;
            foreach (var item in items)
            {
                writer.WriteStartObject();
                writer.WriteNumber("o", depth);
                writer.WriteString("t", item.Title);
                if (item.PageIndex is { } index) writer.WriteNumber("s", index + 1);
                writer.WriteEndObject();
                writer.Flush();
                output.Write(newline);
                writer.Reset();
                Walk(item.Children, depth + 1);
            }
        }
        Walk(PdfOutline.Read(doc), 0);
        return 0;
    }

    /// <summary>
    /// <c>--struktur</c>: the logical structure of a tagged file in the order of its tree, one JSON object per node — depth (<c>o</c>),
    /// kind (<c>art</c>: the standard structure type of an element, such as H2, P, Table, TR, TD, Figure; „#text“ for a piece of the text an
    /// element holds directly), and for a piece of text its page (<c>s</c>), the font size most of its characters have (<c>gr</c>), where
    /// its first character begins on the page (<c>x</c>, <c>y</c>: the baseline in page units, from the bottom) and the text (<c>t</c>).
    /// The order is the one the producer marked; page and place show where it differs from the order on the page. Headings with their levels, paragraphs and table cells come from what the producer marked, not from the place or
    /// weight of the characters (<see cref="PdfKnead.Core.Pdf.Accessibility.StructureText"/>). Nothing for a file without a structure tree.
    /// </summary>
    public static int Structure(PdfDocument doc)
    {
        using var output = Console.OpenStandardOutput();
        return Structure(doc, output);
    }

    /// <summary>The structure into <paramref name="output"/> (the tests read it back).</summary>
    public static int Structure(PdfDocument doc, Stream output)
    {
        using var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var newline = "\n"u8.ToArray();
        foreach (var node in PdfKnead.Core.Pdf.Accessibility.StructureText.Of(doc))
        {
            writer.WriteStartObject();
            writer.WriteNumber("o", node.Depth);
            writer.WriteString("art", node.Type);
            if (node.Type == PdfKnead.Core.Pdf.Accessibility.StructureText.TextNode)
            {
                writer.WriteNumber("s", node.Page);
                writer.WriteNumber("gr", Math.Round(node.FontSize, 2));
                writer.WriteNumber("x", Math.Round(node.X, 1));
                writer.WriteNumber("y", Math.Round(node.Y, 1));
                writer.WriteString("t", node.Text);
            }
            writer.WriteEndObject();
            writer.Flush();
            output.Write(newline);
            writer.Reset();
        }
        return 0;
    }

    /// <summary>
    /// <c>--markierung</c>: the text of the pages piece by piece with the way the file marks it, one JSON object per piece — page
    /// (<c>s</c>), kind (<c>art</c>: „element“ for marked content an element of the structure tree names, „randtext“ for text inside
    /// an artifact, „ohne“ for text that is neither), the identifier of its marked content where it has one (<c>mcid</c>), where its
    /// first character begins (<c>x</c>, <c>y</c>) and the text (<c>t</c>). It shows whether the tree carries all the text of a page
    /// (<see cref="PdfKnead.Core.Pdf.Accessibility.StructureText.Coverage"/>).
    /// </summary>
    public static int Marking(PdfDocument doc, int first, int last)
    {
        using var output = Console.OpenStandardOutput();
        return Marking(doc, first, last, output);
    }

    /// <summary>The marking of the text into <paramref name="output"/> (the tests read it back).</summary>
    public static int Marking(PdfDocument doc, int first, int last, Stream output)
    {
        using var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var newline = "\n"u8.ToArray();
        foreach (var piece in PdfKnead.Core.Pdf.Accessibility.StructureText.Coverage(doc, first, last))
        {
            writer.WriteStartObject();
            writer.WriteNumber("s", piece.Page);
            writer.WriteString("art", piece.Marked switch
            {
                PdfKnead.Core.Pdf.Accessibility.MarkedAs.Element => "element",
                PdfKnead.Core.Pdf.Accessibility.MarkedAs.Artifact => "randtext",
                _ => "ohne",
            });
            if (piece.Mcid is { } mcid) writer.WriteNumber("mcid", mcid);
            writer.WriteNumber("x", Math.Round(piece.X, 1));
            writer.WriteNumber("y", Math.Round(piece.Y, 1));
            writer.WriteString("t", piece.Text);
            writer.WriteEndObject();
            writer.Flush();
            output.Write(newline);
            writer.Reset();
        }
        return 0;
    }

    public static int Run(PdfDocument doc, int first, int last)
    {
        using var output = Console.OpenStandardOutput();
        return Run(doc, first, last, output);
    }

    /// <summary>A run counts as raised or lowered from this distance to the baseline of its line on (points).</summary>
    private const double MinOffset = 0.5;

    /// <summary>The characters of the page by their number in the page content; empty where the page is not split into blocks.</summary>
    private static Dictionary<int, TextBlocks.Glyph> Positions(PdfDocument doc, PdfPage page)
    {
        var found = new Dictionary<int, TextBlocks.Glyph>();
        if (TextBlocks.Collect(doc, page) is { } collected)
            foreach (var glyph in collected.Glyphs) found.TryAdd(glyph.Ordinal, glyph);
        return found;
    }

    /// <summary>
    /// How far the first visible character of <paramref name="run"/> stands above (positive) or below (negative) the baseline of its
    /// line, which starts at (<paramref name="x"/>, <paramref name="y"/>) in page space — measured along the upward direction of the
    /// character, so that it holds for rotated text too. 0 where the character is not known.
    /// </summary>
    private static double Offset(TextRun run, double x, double y, Dictionary<int, TextBlocks.Glyph> glyphs)
    {
        foreach (var ordinal in run.Glyphs)
        {
            if (!glyphs.TryGetValue(ordinal, out var glyph) || string.IsNullOrWhiteSpace(glyph.Text)) continue;
            var length = Math.Sqrt(glyph.UpX * glyph.UpX + glyph.UpY * glyph.UpY);
            var (upX, upY) = length > 0 ? (glyph.UpX / length, glyph.UpY / length) : (0, 1);
            return (glyph.X - x) * upX + (glyph.Y - y) * upY;
        }
        return 0;
    }

    /// <summary>The lines of pages <paramref name="first"/> … <paramref name="last"/> (1-based) into <paramref name="output"/>.</summary>
    public static int Run(PdfDocument doc, int first, int last, Stream output)
    {
        using var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var newline = "\n"u8.ToArray();
        for (var i = Math.Max(0, first - 1); i < Math.Min(doc.PageCount, last); i++)
        {
            var page = doc.Pages[i];
            var box = page.CropBox;
            var blocks = TextBlocks.Find(doc, page);
            var glyphs = Positions(doc, page);
            for (var b = 0; b < blocks.Count; b++)
            {
                var block = blocks[b];
                var bounds = block.Bounds;
                foreach (var line in block.Lines)
                {
                    var (x, y) = block.FrameToPage.Transform(line.Start, line.Baseline);
                    writer.WriteStartObject();
                    writer.WriteNumber("s", i + 1);
                    writer.WriteNumber("w", Math.Round(box.Width, 2));
                    writer.WriteNumber("h", Math.Round(box.Height, 2));
                    writer.WriteNumber("b", b);
                    writer.WriteStartArray("box");
                    foreach (var v in new[] { bounds.Left, bounds.Top, bounds.Right, bounds.Bottom }) writer.WriteNumberValue(Math.Round(v, 2));
                    writer.WriteEndArray();
                    writer.WriteNumber("a", Math.Round(block.Angle, 1));
                    writer.WriteNumber("x", Math.Round(x, 2));
                    writer.WriteNumber("y", Math.Round(y, 2));
                    writer.WriteNumber("len", Math.Round(line.End - line.Start, 2));
                    writer.WriteBoolean("hart", line.HardBreak);
                    writer.WriteStartArray("runs");
                    foreach (var run in line.Runs)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("f", run.Format.FontName);
                        writer.WriteNumber("z", Math.Round(run.Format.Size, 2));
                        if (run.Format.Bold) writer.WriteBoolean("fett", true);
                        if (run.Format.Italic) writer.WriteBoolean("kursiv", true);
                        if (run.Format.Rise != 0) writer.WriteNumber("hoch", Math.Round(run.Format.Rise, 2));
                        // where the run stands against the baseline of its line: an index and a superscript are set with the text
                        // matrix as often as with the rise of the text state, and the text alone reads „231“ for two to the power of 31
                        if (Offset(run, x, y, glyphs) is var dy && Math.Abs(dy) >= MinOffset) writer.WriteNumber("dy", Math.Round(dy, 2));
                        // colour and the lines found with the text: the change marks of a norm file (struck through and coloured: deleted;
                        // underlined and coloured: inserted) must not be counted as the text that applies
                        if (run.Format.Color != 0) writer.WriteString("farbe", run.Format.Color.ToString("X6"));
                        if (run.Format.Underline) writer.WriteBoolean("unter", true);
                        if (run.Format.Strikeout) writer.WriteBoolean("durch", true);
                        writer.WriteString("t", run.Text);
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                    writer.Flush();
                    output.Write(newline);
                    writer.Reset();
                }
            }
        }
        return 0;
    }
}
