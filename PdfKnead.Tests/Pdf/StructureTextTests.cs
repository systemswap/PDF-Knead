using System.Text.Json;
using PdfKnead.Cli;
using PdfKnead.Core.Pdf.Accessibility;
using PdfKnead.Core.Pdf.Document;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// The logical structure of a tagged file with its text (<see cref="StructureText"/>; <c>pdf-knead textzeilen --struktur</c>): the elements
/// in the order of the tree with the text of the marked content each holds directly. The second count of the standards takes headings,
/// paragraphs and table cells from it, so order, nesting, the page of a piece and what is left out must be right.
/// </summary>
public sealed class StructureTextTests
{
    /// <summary>
    /// Two pages. Page 1: a heading (H1 through the role map: „Heading1“), a paragraph whose text is set in two pieces around a link
    /// (P: MCID 1, Link: MCID 2, P again: MCID 3 — the second piece on a new line and without a space character between the words), a
    /// footer as an artifact, a figure. Page 2: the paragraph of page 1 goes on (an MCR with its own /Pg), then a table of one row with
    /// a header cell and a data cell. The tree names the table before the continued paragraph ends — the order of the tree counts.
    /// </summary>
    internal static byte[] Bytes() => CraftedFileTests.Build(new Dictionary<int, object>
    {
        [1] = "<</Type/Catalog/Pages 2 0 R/MarkInfo<</Marked true>>/StructTreeRoot 10 0 R>>",
        [2] = "<</Type/Pages/Kids[4 0 R 5 0 R]/Count 2/MediaBox[0 0 595 842]>>",
        [3] = "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
        [4] = "<</Type/Page/Parent 2 0 R/Contents 6 0 R/Resources<</Font<</F1 3 0 R>>>>/StructParents 0>>",
        [5] = "<</Type/Page/Parent 2 0 R/Contents 7 0 R/Resources<</Font<</F1 3 0 R>>>>/StructParents 1>>",
        [6] = ("", "/Heading1 <</MCID 0>> BDC BT /F1 14 Tf 72 760 Td (1 Scope) Tj ET EMC " +
                   "/P <</MCID 1>> BDC BT /F1 10 Tf 72 730 Td (See ) Tj ET EMC " +
                   "/Link <</MCID 2>> BDC BT /F1 10 Tf 92 730 Td (Annex A) Tj ET EMC " +
                   "/P <</MCID 3>> BDC BT /F1 10 Tf 130 730 Td ( for the) Tj 0 -12 Td -58 0 Td (syntax) Tj ET EMC " +
                   "/Artifact BMC BT /F1 8 Tf 72 30 Td (Page 1) Tj ET EMC " +
                   "/Figure <</MCID 4>> BDC 300 300 100 100 re f EMC"),
        [7] = ("", "/P <</MCID 0>> BDC BT /F1 10 Tf 72 760 Td (of the file.) Tj ET EMC " +
                   "/TH <</MCID 1>> BDC BT /F1 9 Tf 72 700 Td (Value) Tj ET EMC " +
                   "/TD <</MCID 2>> BDC BT /F1 9 Tf 172 700 Td (0 to 255) Tj ET EMC"),
        [10] = "<</Type/StructTreeRoot/K 11 0 R/RoleMap<</Heading1/H1>>/ParentTree<</Nums[0[12 0 R 13 0 R 14 0 R 13 0 R 15 0 R] 1[13 0 R 18 0 R 19 0 R]]>>>>",
        [11] = "<</Type/StructElem/S/Document/P 10 0 R/K[12 0 R 13 0 R 15 0 R 16 0 R]>>",
        [12] = "<</Type/StructElem/S/Heading1/P 11 0 R/Pg 4 0 R/K 0>>",
        [13] = "<</Type/StructElem/S/P/P 11 0 R/Pg 4 0 R/K[1 14 0 R 3 <</Type/MCR/Pg 5 0 R/MCID 0>>]>>",
        [14] = "<</Type/StructElem/S/Link/P 13 0 R/Pg 4 0 R/K 2>>",
        [15] = "<</Type/StructElem/S/Figure/P 11 0 R/Pg 4 0 R/K 4/Alt(A square)>>",
        [16] = "<</Type/StructElem/S/Table/P 11 0 R/K 17 0 R>>",
        [17] = "<</Type/StructElem/S/TR/P 16 0 R/K[18 0 R 19 0 R]>>",
        [18] = "<</Type/StructElem/S/TH/P 17 0 R/Pg 5 0 R/K 1>>",
        [19] = "<</Type/StructElem/S/TD/P 17 0 R/Pg 5 0 R/K 2>>",
    });

    [Fact]
    public void Of_ElementsInTreeOrder_TextUnderItsElement_ArtifactsLeftOut()
    {
        using var doc = PdfDocument.Open(Bytes());
        Assert.True(StructureText.HasStructure(doc));
        var nodes = StructureText.Of(doc).ToList();
        string Line(StructureNode n) => n.Type == StructureText.TextNode ? $"{n.Depth} #text {n.Page} [{n.Text}]" : $"{n.Depth} {n.Type}";
        Assert.Equal(
        [
            "0 Document",
            "1 H1", "2 #text 1 [1 Scope]",                // the type after the role map
            "1 P", "2 #text 1 [See]",
            "2 Link", "3 #text 1 [Annex A]",              // the link between the two pieces of its paragraph
            "2 #text 1 [for the syntax]",                 // the next line: a space where the file sets none
            "2 #text 2 [of the file.]",                   // the paragraph goes on on page 2 (a reference with its own page)
            "1 Figure",                                   // a figure holds no text
            "1 Table", "2 TR", "3 TH", "4 #text 2 [Value]", "3 TD", "4 #text 2 [0 to 255]",
        ], nodes.Select(Line));
        // the artifact (the footer „Page 1“) is in no node
        Assert.DoesNotContain(nodes, n => n.Text.Contains("Page 1", StringComparison.Ordinal));
        // the font size of a piece: the heading in 14, the cells in 9
        Assert.Equal(14, nodes[2].FontSize, 1);
        Assert.Equal(9, nodes[^1].FontSize, 1);
        // where a piece begins on its page: the heading at (72, 760), the second piece of the paragraph where its first word stands
        // (the space before it does not place it), the data cell of the table at (172, 700)
        Assert.Equal((72, 760), (nodes[2].X, nodes[2].Y));
        Assert.Equal(730, nodes[7].Y, 1);
        Assert.InRange(nodes[7].X, 131, 136);
        Assert.Equal((172, 700), (nodes[^1].X, nodes[^1].Y));
        Assert.All(nodes.Where(n => n.Type != StructureText.TextNode), n => Assert.Equal((0, 0), (n.X, n.Y)));
    }

    /// <summary>
    /// A word the file sets with character spacing is one word: the gap between two of its letters is the spacing the file asks
    /// for, not a gap between words. A gap the file sets by moving the next piece (a number in the array of a show operator) still
    /// reads as a space. The end of a character was measured at the cell of its glyph — every spaced letter read as a word of its
    /// own, and in a standard counted over its tags about eighty field names read as two words (docs/FEHLERGEDAECHTNIS.md, No. 1312).
    /// </summary>
    [Fact]
    public void Of_WordSetWithCharacterSpacing_IsOneWord()
    {
        var bytes = CraftedFileTests.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R/MarkInfo<</Marked true>>/StructTreeRoot 10 0 R>>",
            [2] = "<</Type/Pages/Kids[4 0 R]/Count 1/MediaBox[0 0 595 842]>>",
            [3] = "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
            [4] = "<</Type/Page/Parent 2 0 R/Contents 6 0 R/Resources<</Font<</F1 3 0 R>>>>/StructParents 0>>",
            [6] = ("", "/P <</MCID 0>> BDC BT /F1 10 Tf 72 760 Td 3 Tc (Offset) Tj 0 Tc [( of the) -600 (table)] TJ ET EMC"),
            [10] = "<</Type/StructTreeRoot/K 11 0 R/ParentTree<</Nums[0[11 0 R]]>>>>",
            [11] = "<</Type/StructElem/S/P/P 10 0 R/Pg 4 0 R/K 0>>",
        });
        using var doc = PdfDocument.Open(bytes);
        var text = StructureText.Of(doc).Single(n => n.Type == StructureText.TextNode);
        Assert.Equal("Offset of the table", text.Text);
        Assert.Equal((72, 760), (text.X, text.Y));
    }

    [Fact]
    public void Of_FileWithoutStructure_Nothing()
    {
        using var doc = PdfDocument.Open(CraftedFileTests.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[4 0 R]/Count 1/MediaBox[0 0 595 842]>>",
            [3] = "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
            [4] = "<</Type/Page/Parent 2 0 R/Contents 6 0 R/Resources<</Font<</F1 3 0 R>>>>>>",
            [6] = ("", "/P <</MCID 0>> BDC BT /F1 10 Tf 72 700 Td (Marked, but in no tree) Tj ET EMC"),
        }));
        Assert.False(StructureText.HasStructure(doc));
        Assert.Empty(StructureText.Of(doc));
    }

    /// <summary>An element named twice in the tree (a damaged or prepared file) is read once: the walk ends.</summary>
    [Fact]
    public void Of_ElementThatIsItsOwnKid_ReadOnce()
    {
        using var doc = PdfDocument.Open(CraftedFileTests.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R/StructTreeRoot 10 0 R>>",
            [2] = "<</Type/Pages/Kids[4 0 R]/Count 1/MediaBox[0 0 595 842]>>",
            [3] = "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
            [4] = "<</Type/Page/Parent 2 0 R/Contents 6 0 R/Resources<</Font<</F1 3 0 R>>>>/StructParents 0>>",
            [6] = ("", "/P <</MCID 0>> BDC BT /F1 10 Tf 72 700 Td (Once) Tj ET EMC"),
            [10] = "<</Type/StructTreeRoot/K 11 0 R>>",
            [11] = "<</Type/StructElem/S/P/P 10 0 R/Pg 4 0 R/K[0 11 0 R 11 0 R]>>",
        }));
        var nodes = StructureText.Of(doc).ToList();
        Assert.Equal(["P", StructureText.TextNode], nodes.Select(n => n.Type));
        Assert.Equal("Once", nodes[1].Text);
    }

    /// <summary>
    /// What the tree of a tagged file does not carry: the text inside an artifact, the text outside every marked content, and the
    /// text of a marked content no element names. A count taken from the tree lacks the last two, so they must be told apart from
    /// the first. One page: a paragraph of the tree, a footer as an artifact, text without a mark, a marked content the tree does
    /// not name, text without a mark again (a piece of its own: a marked content lies between), and a paragraph of the tree with
    /// an artifact inside it — the artifact is no text of the paragraph.
    /// </summary>
    internal static byte[] PartlyMarked() => CraftedFileTests.Build(new Dictionary<int, object>
    {
        [1] = "<</Type/Catalog/Pages 2 0 R/MarkInfo<</Marked true>>/StructTreeRoot 10 0 R>>",
        [2] = "<</Type/Pages/Kids[4 0 R]/Count 1/MediaBox[0 0 595 842]>>",
        [3] = "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
        [4] = "<</Type/Page/Parent 2 0 R/Contents 6 0 R/Resources<</Font<</F1 3 0 R>>>>/StructParents 0>>",
        [6] = ("", "/P <</MCID 0>> BDC BT /F1 10 Tf 72 760 Td (In the tree) Tj ET EMC " +
                   "/Artifact BMC BT /F1 8 Tf 72 30 Td (Page 1) Tj ET EMC " +
                   "BT /F1 10 Tf 72 700 Td (No mark) Tj ET " +
                   "/P <</MCID 1>> BDC BT /F1 10 Tf 72 680 Td (In no element) Tj ET EMC " +
                   "BT /F1 10 Tf 72 660 Td (Again none) Tj ET " +
                   "/P <</MCID 2>> BDC BT /F1 10 Tf 72 640 Td (Before ) Tj ET /Artifact BMC BT /F1 10 Tf 110 640 Td (inside) Tj ET EMC " +
                   "BT /F1 10 Tf 150 640 Td (after) Tj ET EMC"),
        [10] = "<</Type/StructTreeRoot/K[11 0 R 12 0 R]/ParentTree<</Nums[0[11 0 R null 12 0 R]]>>>>",
        [11] = "<</Type/StructElem/S/P/P 10 0 R/Pg 4 0 R/K 0>>",
        [12] = "<</Type/StructElem/S/P/P 10 0 R/Pg 4 0 R/K 2>>",
    });

    [Fact]
    public void Coverage_TellsElementArtifactAndUnmarkedTextApart()
    {
        using var doc = PdfDocument.Open(PartlyMarked());
        var pieces = StructureText.Coverage(doc).ToList();
        Assert.Equal(
        [
            (1, MarkedAs.Element, 0, "In the tree"),
            (1, MarkedAs.Artifact, null, "Page 1"),
            (1, MarkedAs.Unmarked, null, "No mark"),
            (1, MarkedAs.Unmarked, 1, "In no element"),        // marked, but no element of the tree names it
            (1, MarkedAs.Unmarked, null, "Again none"),
            (1, MarkedAs.Element, 2, "Before after"),          // the artifact inside is not its text
            (1, MarkedAs.Artifact, null, "inside"),
        ], pieces.Select(p => (p.Page, p.Marked, p.Mcid, p.Text)));
        Assert.Equal((72, 700), (pieces[2].X, pieces[2].Y));
        // the tree itself holds the two paragraphs and nothing else
        Assert.Equal(["In the tree", "Before after"], StructureText.Of(doc).Where(n => n.Type == StructureText.TextNode).Select(n => n.Text));
    }

    [Fact]
    public void Coverage_PagesAsAsked_AndAFileWithoutTreeHoldsNoElementText()
    {
        using var tagged = PdfDocument.Open(Bytes());
        Assert.All(StructureText.Coverage(tagged, 2, 2), p => Assert.Equal(2, p.Page));
        Assert.Equal(["of the file.", "Value", "0 to 255"], StructureText.Coverage(tagged, 2, 2).Select(p => p.Text));
        Assert.Equal(8, StructureText.Coverage(tagged).Count());   // page 1: four pieces of the tree and the footer; page 2: three
        using var plain = PdfDocument.Open(CraftedFileTests.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[4 0 R]/Count 1/MediaBox[0 0 595 842]>>",
            [3] = "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
            [4] = "<</Type/Page/Parent 2 0 R/Contents 6 0 R/Resources<</Font<</F1 3 0 R>>>>>>",
            [6] = ("", "/P <</MCID 0>> BDC BT /F1 10 Tf 72 700 Td (Marked, but in no tree) Tj ET EMC"),
        }));
        var only = Assert.Single(StructureText.Coverage(plain));
        Assert.Equal((MarkedAs.Unmarked, 0), (only.Marked, only.Mcid));
    }

    [Fact]
    public void CommandLine_Marking_OneJsonObjectPerPiece()
    {
        using var doc = PdfDocument.Open(PartlyMarked());
        using var output = new MemoryStream();
        Assert.Equal(0, TextLinesCheck.Marking(doc, 1, 1, output));
        var lines = System.Text.Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();
        Assert.Equal(["element", "randtext", "ohne", "ohne", "ohne", "element", "randtext"], lines.Select(l => l.GetProperty("art").GetString()));
        Assert.All(lines, l => Assert.Equal(1, l.GetProperty("s").GetInt32()));
        Assert.Equal(0, lines[0].GetProperty("mcid").GetInt32());
        Assert.False(lines[1].TryGetProperty("mcid", out _));
        Assert.Equal(1, lines[3].GetProperty("mcid").GetInt32());
        Assert.Equal("No mark", lines[2].GetProperty("t").GetString());
        Assert.Equal(700, lines[2].GetProperty("y").GetDouble(), 1);
    }

    [Fact]
    public void CommandLine_OneJsonObjectPerNode()
    {
        using var doc = PdfDocument.Open(Bytes());
        using var output = new MemoryStream();
        Assert.Equal(0, TextLinesCheck.Structure(doc, output));
        var lines = System.Text.Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();
        Assert.Equal(16, lines.Count);
        Assert.Equal("H1", lines[1].GetProperty("art").GetString());
        Assert.Equal(1, lines[1].GetProperty("o").GetInt32());
        Assert.False(lines[1].TryGetProperty("t", out _));
        var text = lines[2];
        Assert.Equal("#text", text.GetProperty("art").GetString());
        Assert.Equal(1, text.GetProperty("s").GetInt32());
        Assert.Equal(14, text.GetProperty("gr").GetDouble(), 1);
        Assert.Equal("1 Scope", text.GetProperty("t").GetString());
        Assert.Equal(72, text.GetProperty("x").GetDouble(), 1);
        Assert.Equal(760, text.GetProperty("y").GetDouble(), 1);
    }
}
