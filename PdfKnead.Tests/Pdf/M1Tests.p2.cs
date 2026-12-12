using System.Text;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.IO;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Parsing;
using PdfKnead.Core.Printing;

namespace PdfKnead.Tests.Pdf;

public sealed partial class M1NormTests
{
    /// <summary>A file of one page whose font stands under the name „F{1}“ in the resources and in the content stream.</summary>
    private static byte[] PageWithBracesInAName()
    {
        const string content = "BT /F{1} 24 Tf 72 700 Td (Hallo) Tj ET";
        return DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F{1} 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
    }

    private static PdfDictionary FontsOf(PdfDocument doc) =>
        Assert.IsType<PdfDictionary>(Assert.IsType<PdfDictionary>(doc.Pages[0].Dictionary.Get(PdfName.Resources)).Get(PdfName.Get("Font")));

    /// <summary>
    /// ISO 32000-2, 7.2.3, sentences 36 and 74 with footnote a of Table 2 as corrected: the curly braces are delimiters only inside a
    /// Type 4 function and regular characters everywhere else — in the objects of the file and in a content stream a name, a number and
    /// a keyword do not end at them.
    /// </summary>
    [Fact]
    public void CurlyBraces_OutsideACalculatorFunction_AreRegularCharacters()
    {
        var lexer = new PdfLexer(PdfSource.FromBytes(Encoding.Latin1.GetBytes("/F{1} 24 Tf a{b} 12{ <</K}ey 1>>")));
        var tokens = new List<PdfToken>();
        for (var t = lexer.Next(); t.Kind != PdfTokenKind.EndOfFile; t = lexer.Next()) tokens.Add(t);
        Assert.Equal(
            [PdfTokenKind.Name, PdfTokenKind.Integer, PdfTokenKind.Keyword, PdfTokenKind.Keyword, PdfTokenKind.Keyword,
                PdfTokenKind.DictionaryStart, PdfTokenKind.Name, PdfTokenKind.Integer, PdfTokenKind.DictionaryEnd],
            tokens.Select(t => t.Kind));
        Assert.Equal("F{1}", tokens[0].Text);
        Assert.Equal("a{b}", tokens[3].Text);
        Assert.Equal("12{", tokens[4].Text);
        Assert.Equal("K}ey", tokens[6].Text);

        var content = new ContentParser("/F{1} 24 Tf"u8.ToArray());
        Assert.Equal("Tf", content.Next());
        Assert.Equal("F{1}", content.Operands[0].Name!.Value);
        Assert.Equal(24, content.Operands[1].Number);
    }

    /// <summary>
    /// ISO 32000-2, 7.2.3, sentence 36 and 7.3.5: a name with curly braces is one name. The page finds its font under it, and the copy
    /// keeps the entry — written with #7B and #7D, which every reader reads as the same name. Read as delimiters, the key ended at the
    /// brace and the copy lost the entry (docs/FEHLERGEDAECHTNIS.md, No. 1347).
    /// </summary>
    [Fact]
    public void Name_WithCurlyBraces_IsOneName_AndTheCopyKeepsItsEntry()
    {
        var file = PageWithBracesInAName();
        using (var doc = PdfDocument.Open(file))
        {
            Assert.Equal(["F{1}"], FontsOf(doc).Entries.Select(e => e.Key.Value));
            Assert.Contains("Hallo", string.Concat(PageInterpreter.Build(doc, doc.Pages[0]).Text.Select(g => g.Text)));
        }

        using var copy = DocumentStructureNormTests.Saved(file);
        var fonts = FontsOf(copy);
        Assert.Equal(["F{1}"], fonts.Entries.Select(e => e.Key.Value));
        Assert.Equal("Helvetica", Assert.IsType<PdfDictionary>(fonts.Get(PdfName.Get("F{1}"))).GetName(PdfName.Get("BaseFont"))?.Value);
        Assert.Contains("Hallo", string.Concat(PageInterpreter.Build(copy, copy.Pages[0]).Text.Select(g => g.Text)));
        Assert.Equal("/F#7B1#7D", Encoding.ASCII.GetString(PdfKnead.Core.Pdf.Writing.PdfSerializer.ToBytes(PdfName.Get("F{1}"))));
    }

    /// <summary>
    /// ISO 32000-2, 7.2.3, sentence 36, the other side: inside a Type 4 function the curly braces are delimiters — a program written
    /// without any white space around them is read operator by operator.
    /// </summary>
    [Theory]
    [InlineData("{dup mul}", 0.5, 0.25)]
    [InlineData("{dup 0.5 lt{pop 0}{pop 1}ifelse}", 0.25, 0)]
    [InlineData("{dup 0.5 lt{pop 0}{pop 1}ifelse}", 0.75, 1)]
    public void CurlyBraces_InsideACalculatorFunction_AreDelimiters(string program, double input, double expected)
    {
        using var doc = PdfDocument.Open(DocumentStructureNormTests.FileOf("<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>",
            $"<< /FunctionType 4 /Domain [0 1] /Range [0 1] /Length {program.Length} >>\nstream\n{program}\nendstream"));
        var function = PdfFunction.Create(doc.GetObject(4), doc);
        Assert.NotNull(function);
        Span<double> output = stackalloc double[1];
        function.Evaluate([input], output);
        Assert.Equal(expected, output[0], 6);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.5, sentence 1: a name holds any character but the null character. A name a file writes with #00 is read with it
    /// and written back with #00 — changed here, it would no longer match the content stream taken over as read (sonderregeln.md,
    /// S-B B45); the program itself makes no such name.
    /// </summary>
    [Fact]
    public void Name_WithANullCharacterFromAFile_IsReadAndWrittenBackAsItCame()
    {
        const string name = "A\u0000B";
        const string content = "BT /A#00B 24 Tf 72 700 Td (Hallo) Tj ET";
        var file = DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /A#00B 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        using (var doc = PdfDocument.Open(file))
            Assert.Equal([name], FontsOf(doc).Entries.Select(e => e.Key.Value));

        using var copy = DocumentStructureNormTests.Saved(file);
        Assert.Equal([name], FontsOf(copy).Entries.Select(e => e.Key.Value));
        Assert.Equal("Helvetica", Assert.IsType<PdfDictionary>(FontsOf(copy).Get(PdfName.Get(name))).GetName(PdfName.Get("BaseFont"))?.Value);
        Assert.Equal("/A#00B", Encoding.ASCII.GetString(PdfKnead.Core.Pdf.Writing.PdfSerializer.ToBytes(PdfName.Get(name))));
    }

    /// <summary>
    /// ISO 32000-2, 7.3.3, sentence 10: where an integer is asked for, a real is no integer. An entry of a part this program does not
    /// write itself goes into the copy by its value (here the number of copies of the viewer preferences, an integer by ISO 32000-2,
    /// Table 147): a real without a fraction („2.0“) is written without point and is an integer for every reader; a real with a
    /// fraction stays the real it was — the foreign part is passed on, not rewritten by the types of the tables (decision of
    /// 12.12.2026). What the program reads as an integer and writes so itself stands with its own tests (the entries of a function, the
    /// rotation of a page, the keys into the parent tree).
    /// </summary>
    [Theory]
    [InlineData("2.0", true, 2)]
    [InlineData("2.5", false, 2.5)]
    [InlineData("2", true, 2)]
    public void Integer_InAForeignEntryWrittenAsAReal_GoesIntoTheCopyByItsValue(string written, bool integer, double value)
    {
        var file = DocumentStructureNormTests.FileOf(
            $"<< /Type /Catalog /Pages 2 0 R /ViewerPreferences << /NumCopies {written} >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>");
        using var copy = DocumentStructureNormTests.Saved(file);
        var preferences = Assert.IsType<PdfDictionary>(copy.Catalog!.Get(PdfName.Get("ViewerPreferences")));
        var copies = preferences.Get(PdfName.Get("NumCopies"));
        if (integer) Assert.Equal((long)value, Assert.IsType<PdfInteger>(copies).Value);
        else Assert.Equal(value, Assert.IsType<PdfReal>(copies).Value);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.4.2, sentence 19: an end of line written bare inside a literal string is read as one line feed, whatever it
    /// was. The lettering of a print sheet is the one literal string written beside the serializer; a carriage return in it goes in as
    /// its escape sequence, so the sheet says what it was given (docs/FEHLERGEDAECHTNIS.md, No. 1349).
    /// </summary>
    [Theory]
    [InlineData("Teil 1\rSeite 2")]
    [InlineData("Teil 1\r\nSeite 2")]
    [InlineData("Teil 1\nSeite 2")]
    [InlineData("Teil (1) \\ Seite 2")]
    public void LiteralString_OfASheetLettering_KeepsItsEndOfLineAndItsParentheses(string lettering)
    {
        using var original = PdfDocument.Open(DocumentStructureNormTests.FileOf("<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>"));
        using var flat = SheetPdf.Flatten(original, PageItem.From(original));
        PrintSheet[] sheets =
        [
            new(200, 200, [new SheetPlacement(0, 0, 0, 1, 200, 200)], Marks: [new SheetMark(SheetMarkKind.Text, 20, 20, Size: 7, Text: lettering)]),
        ];
        using var sheet = SheetPdf.Build(flat, [0], sheets);

        var content = new MemoryStream();
        var contents = sheet.Pages[0].Dictionary.Get(PdfName.Get("Contents"));
        foreach (var part in contents is PdfArray parts ? Enumerable.Range(0, parts.Count).Select(parts.Get) : [contents])
            content.Write(sheet.GetStreamData(Assert.IsType<PdfStream>(part)));
        var parser = new ContentParser(content.ToArray());
        string? shown = null;
        for (var op = parser.Next(); op is not null; op = parser.Next())
            if (op == "Tj") shown = Encoding.Latin1.GetString(Assert.IsType<PdfString>(parser.Operands[0].Object).Bytes);
        Assert.Equal(lettering, shown);
    }
}
