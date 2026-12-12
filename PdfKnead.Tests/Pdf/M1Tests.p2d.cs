using System.Text;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.IO;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Parsing;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

public sealed partial class M1NormTests
{
    // ------------------------------------------------------------ helpers of this file

    /// <summary>Where the data of each stream lies in a file: the objects at the given positions, read as they stand there.</summary>
    private static List<(long Start, long End)> P2dStreamData(byte[] file, IEnumerable<long> positions)
    {
        var ranges = new List<(long Start, long End)>();
        foreach (var position in positions)
            if (new PdfParser(new PdfLexer(PdfSource.FromBytes(file))).ParseIndirectObject(position)?.Value is PdfStream { DataOffset: >= 0 } stream)
                ranges.Add((stream.DataOffset, stream.DataOffset + stream.DataLength));
        return ranges;
    }

    /// <summary>
    /// Each place from <paramref name="from"/> on where <paramref name="keyword"/> stands as a token of its own, outside the stream data: a
    /// keyword of letters neither begins nor ends inside a longer run of regular characters (so „stream“ in „endstream“ and „xref“ in
    /// „startxref“ do not count) and is no part of a name.
    /// </summary>
    private static List<int> P2dKeyword(byte[] file, string keyword, List<(long Start, long End)> data, int from = 0)
    {
        var bytes = Encoding.ASCII.GetBytes(keyword);
        var found = new List<int>();
        for (var at = from; at + bytes.Length <= file.Length; at++)
        {
            if (!file.AsSpan(at).StartsWith(bytes) || data.Any(r => at >= r.Start && at < r.End)) continue;
            if (char.IsAsciiLetter(keyword[0]))
            {
                if (at > 0 && (PdfLexer.IsRegular(file[at - 1]) || file[at - 1] == '/')) continue;
                if (at + bytes.Length < file.Length && PdfLexer.IsRegular(file[at + bytes.Length])) continue;
            }
            found.Add(at);
        }
        return found;
    }

    private static bool P2dEndOfLine(byte b) => b is (byte)'\r' or (byte)'\n';

    /// <summary>
    /// The comments from <paramref name="from"/> on: each percent sign outside literal and hexadecimal strings and outside the stream data,
    /// with the rest of its line.
    /// </summary>
    private static List<string> P2dComments(byte[] file, int from, List<(long Start, long End)> data)
    {
        var comments = new List<string>();
        for (var i = from; i < file.Length; i++)
        {
            var at = i;
            var inData = data.FindIndex(r => at >= r.Start && at < r.End);
            if (inData >= 0)
            {
                i = (int)data[inData].End - 1;
                continue;
            }
            switch (file[i])
            {
                case (byte)'(':
                    var depth = 1;
                    for (i++; i < file.Length && depth > 0; i++)
                        if (file[i] == '\\') i++;
                        else if (file[i] == '(') depth++;
                        else if (file[i] == ')') depth--;
                    i--;
                    break;
                case (byte)'<' when i + 1 < file.Length && file[i + 1] == '<':
                    i++;
                    break;
                case (byte)'<':
                    while (i < file.Length && file[i] != '>') i++;
                    break;
                case (byte)'%':
                    var start = i;
                    while (i < file.Length && !P2dEndOfLine(file[i])) i++;
                    comments.Add(Encoding.Latin1.GetString(file, start, i - start));
                    break;
            }
        }
        return comments;
    }

    /// <summary>The bytes of the string each Tj of a content stream receives (the content given as Latin-1 text).</summary>
    private static List<byte[]> P2dShown(string content)
    {
        var parser = new ContentParser(Encoding.Latin1.GetBytes(content));
        var shown = new List<byte[]>();
        for (var op = parser.Next(); op is not null; op = parser.Next())
            if (op == "Tj") shown.Add(Assert.IsType<PdfString>(Assert.Single(parser.Operands).Object).Bytes);
        return shown;
    }

    // ------------------------------------------------------------ 7.2.3: end-of-line markers before tokens that begin a line

    /// <summary>
    /// ISO 32000-2, 7.2.3, sentence 31, the writer: where a token has to stand at the beginning of a line, an end-of-line marker comes
    /// before it. A file of one page whose content is a stream, written by the main writer with a classic cross-reference table: before
    /// every „stream“ and „endstream“ and before „xref“, „trailer“, „startxref“ and „%%EOF“ — each found outside the data of the streams —
    /// stands CR or LF.
    /// </summary>
    [Fact]
    public void Writer_ClassicTable_EachKeywordThatBeginsALine_HasAnEndOfLineBeforeIt()
    {
        var file = TestPdf.Simple(pages: 1).Build();
        byte[] written;
        using (var doc = PdfDocument.Open(file))
        using (var output = new MemoryStream())
        {
            PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { ObjectStreams = false });
            written = output.ToArray();
        }

        using var saved = PdfDocument.Open(written);
        Assert.False(saved.WasRepaired);
        var data = P2dStreamData(written, saved.StoredObjects.Select(o => o.Position));
        var content = Assert.IsType<PdfStream>(saved.Pages[0].Dictionary.Get(PdfName.Contents));
        Assert.Contains(data, r => r.Start == content.DataOffset);

        foreach (var keyword in new[] { "stream", "endstream", "xref", "trailer", "startxref", "%%EOF" })
        {
            var places = P2dKeyword(written, keyword, data);
            Assert.Equal(keyword is "stream" or "endstream" ? data.Count : 1, places.Count);
            Assert.All(places, at => Assert.True(P2dEndOfLine(written[at - 1]), $"„{keyword}“ at {at} follows byte {written[at - 1]:X2}"));
        }
    }

    /// <summary>
    /// ISO 32000-2, 7.2.3, sentence 31, appending: an update of a file with a classic cross-reference table (a stream and a dictionary
    /// added) puts an end-of-line marker before each object definition it writes and before its „xref“, „trailer“, „startxref“ and
    /// „%%EOF“; the bytes of the file before it stay as they were.
    /// </summary>
    [Fact]
    public void Append_ClassicTable_EachObjectAndXrefTrailerStartxrefEof_HaveAnEndOfLineBeforeThem()
    {
        var original = TestPdf.Simple(pages: 1).Build();
        byte[] updated;
        Dictionary<int, long> offsets;
        using (var doc = PdfDocument.Open(original))
        {
            var update = new IncrementalUpdate(doc);
            update.Add(new PdfStream(TestPdf.Dict(("Type", TestPdf.N("Test"))), "Anhang"u8.ToArray()));
            update.Add(TestPdf.Dict(("Kind", TestPdf.N("Plain"))));
            using var output = new MemoryStream();
            update.WriteTo(output);
            updated = output.ToArray();
            offsets = update.Offsets.ToDictionary();
        }
        Assert.Equal(original, updated.AsSpan(0, original.Length).ToArray());

        Assert.Equal(2, offsets.Count);
        foreach (var (number, at) in offsets)
        {
            Assert.True(P2dEndOfLine(updated[at - 1]), $"object {number} at {at} follows byte {updated[at - 1]:X2}");
            Assert.StartsWith($"{number} 0 obj", Encoding.Latin1.GetString(updated, (int)at, 16));
        }

        var data = P2dStreamData(updated, offsets.Values);
        foreach (var keyword in new[] { "xref", "trailer", "startxref", "%%EOF" })
        {
            var at = Assert.Single(P2dKeyword(updated, keyword, data, original.Length));
            Assert.True(P2dEndOfLine(updated[at - 1]), $"„{keyword}“ at {at} follows byte {updated[at - 1]:X2}");
        }
    }

    /// <summary>
    /// ISO 32000-2, 7.2.3, sentence 31, appending, the other side: a file that ends right behind „%%EOF“ without an end-of-line marker
    /// gets one before the first object of the update; a file that ends in a CR has its marker already — together with what the update
    /// writes before its first object, it stays one marker (a CR, or CR LF), never two. The old bytes stay as they were, and the file reads
    /// with the new object.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("\r")]
    public void Append_ToAFileEndingWithoutEndOfLineOrInCr_TheFirstObjectBeginsTheNextLine(string end)
    {
        var built = TestPdf.Simple(pages: 1).Build();
        Assert.Equal((byte)'\n', built[^1]);
        var original = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(built, 0, built.Length - 1) + end);
        Assert.EndsWith("%%EOF" + end, Encoding.Latin1.GetString(original));

        byte[] updated;
        PdfReference added;
        long first;
        using (var doc = PdfDocument.Open(original))
        {
            var update = new IncrementalUpdate(doc);
            added = update.Add(TestPdf.Dict(("Kind", TestPdf.N("Plain"))));
            using var output = new MemoryStream();
            update.WriteTo(output);
            updated = output.ToArray();
            first = update.Offsets.Values.Min();
        }
        Assert.Equal(original, updated.AsSpan(0, original.Length).ToArray());

        var between = Encoding.Latin1.GetString(updated, original.Length, (int)first - original.Length);
        Assert.Contains(end + between, new[] { "\n", "\r", "\r\n" });
        Assert.StartsWith($"{added.Id.Number} 0 obj", Encoding.Latin1.GetString(updated, (int)first, 16));

        using var reopened = PdfDocument.Open(updated);
        Assert.False(reopened.WasRepaired);
        Assert.Equal("Plain", Assert.IsType<PdfDictionary>(reopened.GetObject(added.Id.Number)).GetName(PdfName.Get("Kind"))?.Value);
    }

    // ------------------------------------------------------------ 7.2.4: comments

    /// <summary>
    /// ISO 32000-2, 7.2.4, sentences 8 and 9: of the comments only the header and the end-of-file marker mean something, and a writer
    /// need not keep any. An update appended to a file with a classic cross-reference table and to one with a cross-reference stream
    /// writes no comment but its „%%EOF“ at the end — a percent sign in a string and in the data of a stream it adds is no comment.
    /// </summary>
    [Theory]
    [InlineData(XRefStyle.Table)]
    [InlineData(XRefStyle.Stream)]
    public void Append_WritesNoCommentButItsEndOfFileMarker(XRefStyle style)
    {
        var original = TestPdf.Simple(pages: 1).Build(style);
        byte[] updated;
        Dictionary<int, long> offsets;
        using (var doc = PdfDocument.Open(original))
        {
            var update = new IncrementalUpdate(doc);
            update.Add(new PdfStream(TestPdf.Dict(("Type", TestPdf.N("Test"))), "Anhang 100 % fremd"u8.ToArray()));
            update.Add(TestPdf.Dict(("Kind", TestPdf.N("Plain")), ("Text", new PdfString("50 % (Anteil)"u8.ToArray()))));
            using var output = new MemoryStream();
            update.WriteTo(output);
            updated = output.ToArray();
            offsets = update.Offsets.ToDictionary();
        }

        var data = P2dStreamData(updated, offsets.Values);
        Assert.Equal(style == XRefStyle.Stream ? 2 : 1, data.Count);
        Assert.Equal(["%%EOF"], P2dComments(updated, original.Length, data));
        Assert.EndsWith("%%EOF\n", Encoding.Latin1.GetString(updated));
    }

    // ------------------------------------------------------------ 7.3.3: numbers

    /// <summary>
    /// ISO 32000-2, 7.3.3, the note the corrections add behind sentence 14: a sign or a point does not separate two numbers, white space
    /// has to stand between them. „1-2“, „5+3“ and „-1-2“ are therefore no pair of numbers but one word each, and „1.2.3“ is one number,
    /// read up to its second point (S-A A01). In an array of the file the words are no objects (null) and none of the four is an integer;
    /// in a content stream each word is an operator of its own (an unknown one), and the number is the operand of the operator after it.
    /// </summary>
    [Fact]
    public void Reader_ASignOrAPointDoesNotSeparateNumbers_TheRunIsOneWordOrOneNumber()
    {
        var lexer = new PdfLexer(PdfSource.FromBytes("1-2 5+3 -1-2 1.2.3"u8.ToArray()));
        var tokens = new List<PdfToken>();
        for (var t = lexer.Next(); t.Kind != PdfTokenKind.EndOfFile; t = lexer.Next()) tokens.Add(t);
        Assert.Equal([PdfTokenKind.Keyword, PdfTokenKind.Keyword, PdfTokenKind.Keyword, PdfTokenKind.Real], tokens.Select(t => t.Kind));
        Assert.Equal(["1-2", "5+3", "-1-2"], tokens.Take(3).Select(t => t.Text));
        Assert.Equal(1.2, tokens[3].Real, 1e-12);

        using var doc = PdfDocument.Open(DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R /Werte [1-2 5+3 -1-2 1.2.3] >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>"));
        var array = doc.Catalog!.GetArray(PdfName.Get("Werte"))!;
        Assert.Equal(4, array.Count);
        for (var i = 0; i < 3; i++) Assert.IsType<PdfNull>(array[i]);
        Assert.Equal(1.2, Assert.IsType<PdfReal>(array[3]).Value, 1e-12);

        Assert.Equal(["1-2()", "5+3()", "-1-2()", "w(1.2)"], P2tOperators("1-2 5+3 -1-2 1.2.3 w"u8.ToArray()));
    }

    /// <summary>
    /// ISO 32000-2, 7.3.3, sentence 13: a writer uses no exponent form — a file that does is read so (S-A A01): „1.5e3“ is the number 1.5
    /// (the reading ends at the letter after the digits behind the point), „15e3“ without a point is no number but a word. As values of a
    /// dictionary of the file and as operands of w in its content stream; the entry after them is read as usual.
    /// </summary>
    [Fact]
    public void Reader_AnExponentForm_WithAPointIsTheNumberBeforeTheLetter_WithoutAPointAWord()
    {
        const string content = "1.5e3 w 15e3 w";
        using var doc = PdfDocument.Open(DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R /Werte << /A 1.5e3 /B 15e3 /C 7 >> >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream"));
        var values = doc.Catalog!.GetDictionary(PdfName.Get("Werte"))!;
        Assert.Equal(1.5, Assert.IsType<PdfReal>(values.Get(PdfName.Get("A"))).Value);
        Assert.Null(values.GetNumber(PdfName.Get("B")));
        Assert.Equal(7, values.GetInteger(PdfName.Get("C")));

        var data = doc.GetStreamData(Assert.IsType<PdfStream>(doc.Pages[0].Dictionary.Get(PdfName.Contents)));
        Assert.Equal(["w(1.5)", "15e3()", "w()"], P2tOperators(data));
    }

    // ------------------------------------------------------------ 7.3.4.3: hexadecimal strings

    /// <summary>
    /// ISO 32000-2, 7.3.4.3, sentence 5 with Table 1: in a hexadecimal string every one of the six white-space characters (NUL, HT, LF, FF,
    /// CR, SP) is passed over — between two pairs of digits and between the two digits of one pair. As the value of an entry of the file
    /// and as the operand of Tj in a content stream the string is the four bytes of its digits; the entry after it is read as usual.
    /// </summary>
    [Fact]
    public void Reader_HexString_EachWhiteSpaceCharacterBetweenItsDigits_IsPassedOver()
    {
        const string hex = "<4\u00001\t4\n2\f4\r3 44>";
        using var doc = PdfDocument.Open(DocumentStructureNormTests.FileOf(
            $"<< /Type /Catalog /Pages 2 0 R /H {hex} /N 7 >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>"));
        Assert.Equal("ABCD"u8.ToArray(), doc.Catalog!.GetString(PdfName.Get("H"))!.Bytes);
        Assert.Equal(7, doc.Catalog.GetInteger(PdfName.Get("N")));

        Assert.Equal(["BT()", "Tj((ABCD))", "ET()"], P2tOperators(Encoding.Latin1.GetBytes($"BT {hex} Tj ET")));
    }

    /// <summary>
    /// ISO 32000-2, 7.3.4.3, sentence 6 with the note the corrections add behind it: a hexadecimal string holds white space, but no
    /// comment. A percent sign in it is passed over like any other character that is no digit (S-A A01): the digits after it up to „&gt;“
    /// belong to the string — „&lt;41%42&gt;“ is AB, „&lt; % &gt;“ the empty string —, and what follows the „&gt;“ is read as usual: the next
    /// entry of the dictionary in the file, the next operator in the content stream.
    /// </summary>
    [Fact]
    public void Reader_APercentSignInAHexString_IsPassedOver_NoComment()
    {
        using var doc = PdfDocument.Open(DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R /H <41%42> /N 7 /E < % > /M 8 >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>"));
        var catalog = doc.Catalog!;
        Assert.Equal("AB"u8.ToArray(), catalog.GetString(PdfName.Get("H"))!.Bytes);
        Assert.Equal(7, catalog.GetInteger(PdfName.Get("N")));
        Assert.Empty(catalog.GetString(PdfName.Get("E"))!.Bytes);
        Assert.Equal(8, catalog.GetInteger(PdfName.Get("M")));

        Assert.Equal(["Tj((AB))", "Tj(())", "g(0)"], P2tOperators("<41%42> Tj < % > Tj 0 g"u8.ToArray()));
    }

    // ------------------------------------------------------------ 7.2.3 and 7.2.4 in foreign content written for PDF/A

    /// <summary>
    /// ISO 32000-2, 7.2.3, sentences 6–8: each white-space character separates tokens, a run of them as one. Foreign content whose tokens
    /// stand only between NUL, HT, FF or CR (or a run of all four) and which holds a malformed number („--5“) as an operand: the number is
    /// found and written in the form of 7.3.3 with the value the display reads, every other byte stays — the same form and the same
    /// finding as with spaces between the tokens (S-A A01).
    /// </summary>
    [Theory]
    [InlineData("00")]
    [InlineData("09")]
    [InlineData("0C")]
    [InlineData("0D")]
    [InlineData("00090C0D")]
    public void Foreign_TokensBetweenOtherWhiteSpace_AMalformedNumberIsFoundAndWrittenAsBetweenSpaces(string separatorInHex)
    {
        var separator = Encoding.Latin1.GetString(Convert.FromHexString(separatorInHex));
        string[] parts = ["q", "1", "0", "0", "1", "--5", "10", "cm", "0", "0", "m", "Q"];
        var repaired = parts.Select(p => p == "--5" ? "5" : p).ToArray();
        static byte[] Joined(string by, string[] tokens) => Encoding.Latin1.GetBytes(string.Join(by, tokens));
        var content = Joined(separator, parts);

        Assert.True(ContentConformance.Suspect(content, content.Length));
        Assert.Equal(Joined(separator, repaired), ContentConformance.CanonicalSyntax(content));
        Assert.Equal(ContentFaults.IntegerOutOfRange, ContentConformance.Scan(content));

        var spaced = Joined(" ", parts);
        Assert.Equal(Joined(" ", repaired), ContentConformance.CanonicalSyntax(spaced));
        Assert.Equal(ContentConformance.Scan(spaced), ContentConformance.Scan(content));
    }

    /// <summary>
    /// ISO 32000-2, 7.2.4, sentences 1–5: a comment runs from the percent sign to the end of its line and counts as one white-space
    /// character; nothing in it is a token. Foreign content with a comment that holds „(“, „&lt;“ and a malformed number and ends in a CR
    /// without LF, and a malformed number as an operand on the next line: the comment stays byte for byte, the number after it is written
    /// in the form of 7.3.3 (S-A A01). The other side: with a well-formed number on the next line nothing is found and nothing rewritten —
    /// the number inside the comment is no fault.
    /// </summary>
    [Fact]
    public void Foreign_ACommentWithBracketsAndAMalformedNumber_StaysAsItIs_TheNumberOnTheNextLineIsWrittenAsAllowed()
    {
        const string comment = "%Notiz ( < --7";
        var content = Encoding.Latin1.GetBytes($"q {comment}\r1 0 0 1 --5 0 cm Q");
        Assert.True(ContentConformance.Suspect(content, content.Length));
        Assert.Equal($"q {comment}\r1 0 0 1 5 0 cm Q", Encoding.Latin1.GetString(ContentConformance.CanonicalSyntax(content)!));
        Assert.Equal(ContentFaults.IntegerOutOfRange, ContentConformance.Scan(content));

        var commentOnly = Encoding.Latin1.GetBytes($"q {comment}\r1 0 0 1 5 0 cm Q");
        Assert.False(ContentConformance.Suspect(commentOnly, commentOnly.Length));
        Assert.Null(ContentConformance.CanonicalSyntax(commentOnly));
        Assert.Equal(ContentFaults.None, ContentConformance.Scan(commentOnly));
    }

    /// <summary>
    /// ISO 32000-2, 7.2.4, sentences 1–5, the check of the file syntax for PDF/A: in an object a comment that holds „(“ and „&lt;“ and ends
    /// in a CR stands before a hexadecimal string. The check passes over the comment to its CR and judges the string behind it: with an odd
    /// number of digits it reports exactly that, with an even number nothing. The reader takes the comment as white space as well.
    /// </summary>
    [Theory]
    [InlineData("ABC", true)]
    [InlineData("ABCD", false)]
    public void PdfACheck_ACommentWithBracketsEndingInCr_IsPassedOver_TheHexStringBehindItIsJudged(string digits, bool odd)
    {
        var file = PdfARuleCases.Raw(PdfARuleCases.Page(catalogue: "/Extra 5 0 R",
            more: [PdfARuleCases.Obj(5, $"<</Wert %Notiz ( mit < Klammer\r<{digits}>>>")]));
        using var doc = PdfDocument.Open(file);
        var found = new List<PdfARule>();
        PdfAFileSyntax.Check(doc, (rule, _) => found.Add(rule), CancellationToken.None, PdfAConformance.A2b);
        PdfARule[] expected = odd ? [PdfARules.HexEven] : [];
        Assert.Equal(expected, found);

        var value = doc.Catalog!.GetDictionary(PdfName.Get("Extra"))!.GetString(PdfName.Get("Wert"))!;
        Assert.Equal(Convert.FromHexString(odd ? digits + "0" : digits), value.Bytes);
    }

    // ------------------------------------------------------------ 7.3.2: booleans

    /// <summary>
    /// ISO 32000-2, 7.3.2, sentences 1 and 2 (with 7.2.3: the syntax tells upper from lower case): the booleans are the keywords true and
    /// false — in a content stream as values of the property list of BDC and as operands before an operator. „True“ and „FALSE“ are no
    /// booleans: they are words of their own, operators the operator after them does not receive.
    /// </summary>
    [Fact]
    public void ContentStream_TrueAndFalse_AreBooleans_InOtherCaseTheyAreNot()
    {
        var content = "/OC <</Sichtbar true /Gesperrt false>> BDC true false MeinOp True FALSE EMC"u8.ToArray();
        Assert.Equal(["BDC(/OC <</Sichtbar true /Gesperrt false>>)", "MeinOp(true false)", "True()", "FALSE()", "EMC()"], P2tOperators(content));

        var parser = new ContentParser(content);
        Assert.Equal("BDC", parser.Next());
        var properties = Assert.IsType<PdfDictionary>(parser.Operands[1].Object);
        Assert.Same(PdfBoolean.True, properties.Get(PdfName.Get("Sichtbar")));
        Assert.Same(PdfBoolean.False, properties.Get(PdfName.Get("Gesperrt")));
        Assert.Equal("MeinOp", parser.Next());
        Assert.Equal([PdfBoolean.True, PdfBoolean.False], parser.Operands.Select(o => o.Object));
    }

    // ------------------------------------------------------------ 7.3.4.2: literal strings in a content stream

    /// <summary>
    /// ISO 32000-2, 7.3.4.2, sentences 1–3: a literal string stands between parentheses; balanced pairs inside need nothing, a single
    /// parenthesis and the backslash are written with a backslash before them. The operand Tj receives in a content stream: the pairs as
    /// they stand (also nested), the single parenthesis and the backslash without the escaping backslash.
    /// </summary>
    [Fact]
    public void ContentStream_LiteralString_BalancedParenthesesAsTheyStand_EscapedOnesWithoutTheBackslash()
    {
        var shown = P2dShown(@"(Klammern (paarig) bleiben) Tj (x(y(z))w) Tj (eine \( offen) Tj (eine \) zu) Tj (Rueck\\strich) Tj");
        Assert.Equal(["Klammern (paarig) bleiben", "x(y(z))w", "eine ( offen", "eine ) zu", @"Rueck\strich"], shown.Select(Encoding.Latin1.GetString));
    }

    /// <summary>
    /// ISO 32000-2, 7.3.4.2, sentences 6–8: a backslash before a character that begins no sequence of Table 3 is ignored, the character
    /// stays — a letter, a space, a percent sign, the digits 8 and 9 (no octal digits), a solidus, a less-than sign, a byte above 127.
    /// </summary>
    [Fact]
    public void ContentStream_LiteralString_ABackslashBeforeAnyOtherCharacter_IsIgnored()
    {
        var shown = Assert.Single(P2dShown(@"(\q\A\ \%\8\9\/\<\" + "ä) Tj"));
        Assert.Equal(Encoding.Latin1.GetBytes("qA %89/<ä"), shown);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.4.2, Table 3 (sentences 9–14 of the table): each escape sequence in a content stream — \n, \r, \t, \b, \f, \(, \),
    /// \\ and \ddd — gives the byte the table names: 0A, 0D, 09, 08, 0C, 28, 29, 5C, and the byte of the octal code (101 = 41, 347 = E7).
    /// </summary>
    [Fact]
    public void ContentStream_LiteralString_EachSequenceOfTable3_GivesItsByte()
    {
        var shown = Assert.Single(P2dShown(@"(\n\r\t\b\f\(\)\\\101\347) Tj"));
        Assert.Equal(new byte[] { 0x0A, 0x0D, 0x09, 0x08, 0x0C, 0x28, 0x29, 0x5C, 0x41, 0xE7 }, shown);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.4.2, sentences 15–17: a backslash at the end of a line continues the string on the next; the backslash and the
    /// end-of-line marker after it — CR, LF or CR LF — are no part of it. A string over four lines in a content stream reads as the same
    /// string written on one.
    /// </summary>
    [Fact]
    public void ContentStream_LiteralString_ABackslashAtTheEndOfALine_ContinuesIt_WithoutTheMarker()
    {
        var shown = P2dShown("(eins\\\rzwei\\\ndrei\\\r\nvier) Tj (einszweidreivier) Tj");
        Assert.Equal(2, shown.Count);
        Assert.Equal("einszweidreivier"u8.ToArray(), shown[0]);
        Assert.Equal(shown[1], shown[0]);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.4.2, sentence 19: an end-of-line marker in a literal string without a backslash before it is one byte 0A — a bare
    /// CR, a bare LF and CR LF alike (CR LF is one marker, not two).
    /// </summary>
    [Fact]
    public void ContentStream_LiteralString_ABareEndOfLine_IsOneLineFeed()
    {
        var shown = Assert.Single(P2dShown("(a\rb\nc\r\nd) Tj"));
        Assert.Equal("a\nb\nc\nd"u8.ToArray(), shown);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.4.2, sentences 21, 23 and 24: \ddd takes one, two or three octal digits — \7 is 07, \53 and \053 are 2B; a fourth
    /// digit is a character of its own (\0053 is 05 and „3“, \1014 is „A“ and „4“); a code above 377 loses its high-order bit (\501 is 41,
    /// \777 is FF).
    /// </summary>
    [Fact]
    public void ContentStream_LiteralString_OctalCodes_OneToThreeDigits_OverflowIgnored()
    {
        var shown = Assert.Single(P2dShown(@"(\7|\53|\053|\0053|\1014|\501|\777) Tj"));
        Assert.Equal(new byte[] { 0x07, 0x7C, 0x2B, 0x7C, 0x2B, 0x7C, 0x05, 0x33, 0x7C, 0x41, 0x34, 0x7C, 0x41, 0x7C, 0xFF }, shown);
    }
}
