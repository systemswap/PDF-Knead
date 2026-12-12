using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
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
    /// <summary>A file of the given objects (numbered from 1, object 1 the catalogue) with a file identifier of 16 bytes in its trailer.</summary>
    private static byte[] P2tFileWithId(params string[] objects)
    {
        var text = new StringBuilder("%PDF-1.7\n%âãÏÓ\n");
        var offsets = new List<int>();
        foreach (var body in objects)
        {
            offsets.Add(text.Length);
            text.Append($"{offsets.Count} 0 obj\n{body}\nendobj\n");
        }
        var xref = text.Length;
        text.Append($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) text.Append($"{o:D10} 00000 n \n");
        text.Append($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R /ID [<00112233445566778899AABBCCDDEEFF><00112233445566778899AABBCCDDEEFF>] >>\n");
        text.Append($"startxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(text.ToString());
    }

    /// <summary>
    /// The file with the second part of its identifier set to zeros: that part is new with every writing (ISO 32000-2, 14.4), all else of
    /// two writings of the same document with the same date is the same.
    /// </summary>
    private static byte[] P2tWithoutChangingId(byte[] file)
    {
        var text = Encoding.Latin1.GetString(file);
        var ids = Regex.Matches(text, @"/ID\s*\[\s*<[0-9A-Fa-f]*>\s*<([0-9A-Fa-f]*)>");
        Assert.NotEmpty(ids);
        var copy = (byte[])file.Clone();
        foreach (Match id in ids)
            for (var i = 0; i < id.Groups[1].Length; i++) copy[id.Groups[1].Index + i] = (byte)'0';
        return copy;
    }

    /// <summary>Every operator of a content stream with its operands, written out (numbers in the invariant culture).</summary>
    private static List<string> P2tOperators(byte[] content)
    {
        var parser = new ContentParser(content);
        var read = new List<string>();
        for (var op = parser.Next(); op is not null; op = parser.Next())
            read.Add($"{op}({string.Join(" ", parser.Operands.Select(P2tOperand))})");
        return read;
    }

    private static string P2tOperand(Operand operand) =>
        operand.Object is null ? operand.Number.ToString("R", CultureInfo.InvariantCulture) : P2tObject(operand.Object);

    private static string P2tObject(PdfObject obj) => obj switch
    {
        PdfInteger i => i.Value.ToString(CultureInfo.InvariantCulture),
        PdfReal r => r.Value.ToString("R", CultureInfo.InvariantCulture),
        PdfName n => "/" + n.Value,
        PdfString s => "(" + Encoding.Latin1.GetString(s.Bytes) + ")",
        PdfArray a => "[" + string.Join(" ", Enumerable.Range(0, a.Count).Select(k => P2tObject(a[k]))) + "]",
        PdfDictionary d => "<<" + string.Join(" ", d.Entries.Select(e => "/" + e.Key.Value + " " + P2tObject(e.Value))) + ">>",
        PdfBoolean b => b.Value ? "true" : "false",
        _ => "null",
    };

    /// <summary>
    /// ISO 32000-2, 7.2.2, sentence 7: a file that holds binary data goes on as a binary file, so that every byte stays as it is. Saving to the
    /// disk hands on the bytes of the main writer one for one: the file on the disk is the file the writer gives in memory — no end of line
    /// translated, no byte dropped or added (up to the second part of the file identifier, which every writing makes new) — and the binary
    /// data in it read back byte for byte.
    /// </summary>
    [Fact]
    public void Saver_PutsTheBytesOfTheWriterOnTheDisk_OneForOne()
    {
        // stream data with every byte value, among them the ends of line in every order and lone; a string with bytes above 127
        var data = new StringBuilder();
        for (var b = 0; b < 256; b++) data.Append((char)b);
        data.Append("\r\n\n\r\r\r\n\n\u001Aÿ\u0000");
        var file = P2tFileWithId(
            "<< /Type /Catalog /Pages 2 0 R /Extra 4 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>",
            $"<< /Length {data.Length} /Bytes <00FF0D0A1A80> /Text (Grüße\\r\\nzurück) >>\nstream\n{data}\nendstream");
        var options = new PdfSaveOptions { ModificationTime = new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero) };

        byte[] inMemory;
        using (var doc = PdfDocument.Open(file))
        using (var output = new MemoryStream())
        {
            PdfWriter.Write(doc, PageItem.From(doc), output, options);
            inMemory = output.ToArray();
        }

        var folder = Directory.CreateTempSubdirectory("pdfknead-m1-p2t-");
        try
        {
            var path = Path.Combine(folder.FullName, "Kopie.pdf");
            using (var doc = PdfDocument.Open(file)) PdfFileSaver.Save(doc, PageItem.From(doc), path, options);
            var onDisk = File.ReadAllBytes(path);

            Assert.Contains(onDisk, b => b >= 0x80);   // a binary file
            Assert.Equal(inMemory.Length, onDisk.Length);
            Assert.Equal(P2tWithoutChangingId(inMemory), P2tWithoutChangingId(onDisk));

            using var saved = PdfDocument.Open(onDisk);
            var stream = Assert.IsType<PdfStream>(saved.Catalog!.Get(PdfName.Get("Extra")));
            Assert.Equal(Encoding.Latin1.GetBytes(data.ToString()), saved.GetStreamData(stream));
            Assert.Equal(new byte[] { 0x00, 0xFF, 0x0D, 0x0A, 0x1A, 0x80 }, stream.Dictionary.GetString(PdfName.Get("Bytes"))!.Bytes);
            Assert.Equal(Encoding.Latin1.GetBytes("Grüße\r\nzurück"), stream.Dictionary.GetString(PdfName.Get("Text"))!.Bytes);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// ISO 32000-2, 7.2.3, sentences 6–8 with Table 1: each of the six white-space characters (NUL, HT, LF, FF, CR, SP) separates the
    /// parts of a content stream — operands from each other and from their operator, also inside an array and a dictionary operand —, and
    /// a run of them counts as one character: the stream reads as with single spaces, no operand more or less. Inside a string a run of
    /// white space stays as it stands.
    /// </summary>
    [Theory]
    [InlineData("00")]
    [InlineData("09")]
    [InlineData("0A")]
    [InlineData("0C")]
    [InlineData("0D")]
    [InlineData("20")]
    [InlineData("00090A0C0D20")]
    [InlineData("0D0A0D0A20200909000C")]
    public void ContentStream_EachWhiteSpaceCharacterAndAnyRunOfThem_SeparateLikeOneSpace(string separatorInHex)
    {
        var separator = Encoding.Latin1.GetString(Convert.FromHexString(separatorInHex));
        string[] parts =
        [
            "q", "1", "0", "0", "1", "72.5", "700", "cm", "/F1", "24", "Tf", "[", "(A)", "-120", "(B)", "]", "TJ",
            "/Span", "<<", "/MCID", "3", ">>", "BDC", "(1  \t\f 2)", "Tj", "EMC", "Q",
        ];
        var content = Encoding.Latin1.GetBytes(separator + string.Join(separator, parts) + separator);

        Assert.Equal(
            ["q()", "cm(1 0 0 1 72.5 700)", "Tf(/F1 24)", "TJ([(A) -120 (B)])", "BDC(/Span <</MCID 3>>)", "Tj((1  \t\f 2))", "EMC()", "Q()"],
            P2tOperators(content));
    }

    /// <summary>
    /// ISO 32000-2, 7.2.4, sentences 1–5: in a content stream a percent sign outside a string begins a comment, which runs to the end of
    /// the line (CR, LF or both) and not further; its content — operators, strings, brackets — has no effect, and it counts as one
    /// white-space character: it separates the part before it from the part after it (also inside an array or a dictionary operand). A
    /// percent sign inside a string is a byte of the string.
    /// </summary>
    [Theory]
    [InlineData("BT%(versteckt) Tj ET\rET", new[] { "BT()", "ET()" })]
    [InlineData("72%Kommentar\n700 Td", new[] { "Td(72 700)" })]
    [InlineData("/F1%Kommentar\r\n24 Tf", new[] { "Tf(/F1 24)" })]
    [InlineData("[(A)%(C) ] TJ\n-120(B)]TJ", new[] { "TJ([(A) -120 (B)])" })]
    [InlineData("/Span<</MCID%1 >> BDC\r3>>BDC", new[] { "BDC(/Span <</MCID 3>>)" })]
    [InlineData("1 0 0 1 72 700%Notiz (/%) ] >> und so 99 re\rcm", new[] { "cm(1 0 0 1 72 700)" })]
    [InlineData("Q%a\n%b\r%c\r\nQ%am Ende ohne Zeilenende", new[] { "Q()", "Q()" })]
    [InlineData("(50 %) Tj(%)Tj", new[] { "Tj((50 %))", "Tj((%))" })]
    public void ContentStream_Comment_RunsToTheEndOfTheLine_AndSeparatesLikeOneSpace(string content, string[] expected) =>
        Assert.Equal(expected, P2tOperators(Encoding.Latin1.GetBytes(content)));

    /// <summary>
    /// ISO 32000-2, 7.3.3, sentences 8 and 9 with the examples 1 and 2 as corrected (the appended page of the corrections adds a value with
    /// leading zeros to each): the integers of example 1 are read as integer objects of their signed decimal value, the reals of example 2
    /// as real objects — in the objects of the file and, with the same values, in a content stream. The bare „0“ among the reals of example
    /// 2 has no point; by the syntax figure of the correction it is an integer, which may stand where a real is expected.
    /// </summary>
    [Fact]
    public void Numbers_TheExamplesOfTheStandardAsCorrected_AreReadWithTheirKindAndValue()
    {
        (string Text, PdfTokenKind Kind, double Value)[] numbers =
        [
            ("123", PdfTokenKind.Integer, 123), ("43445", PdfTokenKind.Integer, 43445), ("+17", PdfTokenKind.Integer, 17),
            ("-98", PdfTokenKind.Integer, -98), ("0", PdfTokenKind.Integer, 0), ("00987", PdfTokenKind.Integer, 987),
            ("34.5", PdfTokenKind.Real, 34.5), ("-3.62", PdfTokenKind.Real, -3.62), ("+123.6", PdfTokenKind.Real, 123.6),
            ("4.", PdfTokenKind.Real, 4), ("-.002", PdfTokenKind.Real, -0.002), ("009.87", PdfTokenKind.Real, 9.87),
        ];
        var line = string.Join(" ", numbers.Select(n => n.Text));

        var lexer = new PdfLexer(PdfSource.FromBytes(Encoding.ASCII.GetBytes(line)));
        var tokens = new List<PdfToken>();
        for (var t = lexer.Next(); t.Kind != PdfTokenKind.EndOfFile; t = lexer.Next()) tokens.Add(t);
        Assert.Equal(numbers.Select(n => n.Kind), tokens.Select(t => t.Kind));
        for (var i = 0; i < numbers.Length; i++)
            Assert.Equal(numbers[i].Value, tokens[i].Kind == PdfTokenKind.Integer ? tokens[i].Integer : tokens[i].Real, 1e-12);

        var array = Assert.IsType<PdfArray>(new PdfParser(new PdfLexer(PdfSource.FromBytes(Encoding.ASCII.GetBytes($"[{line}]")))).ParseObject());
        Assert.Equal(numbers.Length, array.Count);
        for (var i = 0; i < numbers.Length; i++)
        {
            if (numbers[i].Kind == PdfTokenKind.Integer) Assert.Equal((long)numbers[i].Value, Assert.IsType<PdfInteger>(array[i]).Value);
            else Assert.Equal(numbers[i].Value, Assert.IsType<PdfReal>(array[i]).Value, 1e-12);
        }

        // in a content stream (its own number reader), before an operator no table limits: the same values as the lexer, bit for bit
        var parser = new ContentParser(Encoding.ASCII.GetBytes(line + " Zahlen"));
        Assert.Equal("Zahlen", parser.Next());
        Assert.Equal(numbers.Length, parser.Operands.Count);
        for (var i = 0; i < numbers.Length; i++)
        {
            Assert.True(parser.Operands[i].IsNumber);
            Assert.Equal(tokens[i].Kind == PdfTokenKind.Integer ? tokens[i].Integer : tokens[i].Real, parser.Operands[i].Number);
        }
    }

    /// <summary>
    /// ISO 32000-2, 7.3.4.3, sentences 1–6: a string is written in hexadecimal form where it was read so, and where the writer encrypts it;
    /// such a string is nothing but pairs of hexadecimal digits between the angle brackets, each pair one byte (any byte, 00 to FF), the
    /// empty string the two brackets alone — and it reads back to the same bytes, again as a hexadecimal string. A literal string the writer
    /// does not encrypt stays literal. The same holds for a copy the main writer saves.
    /// </summary>
    [Fact]
    public void Writer_HexadecimalString_IsDigitPairsInAngleBrackets_AndReadsBackAsItWas()
    {
        var every = Enumerable.Range(0, 256).Select(b => (byte)b).ToArray();
        var written = Encoding.ASCII.GetString(PdfSerializer.ToBytes(new PdfString(every, isHex: true)));
        Assert.Matches("^<(?:[0-9A-F]{2})*>$", written);
        Assert.Equal(2 + 2 * every.Length, written.Length);
        for (var i = 0; i < every.Length; i++) Assert.Equal(i.ToString("X2", CultureInfo.InvariantCulture), written.Substring(1 + 2 * i, 2));
        var read = Assert.IsType<PdfString>(new PdfParser(new PdfLexer(PdfSource.FromBytes(Encoding.ASCII.GetBytes(written)))).ParseObject());
        Assert.True(read.IsHex);
        Assert.Equal(every, read.Bytes);

        Assert.Equal("<>", Encoding.ASCII.GetString(PdfSerializer.ToBytes(new PdfString([], isHex: true))));
        Assert.Empty(Assert.IsType<PdfString>(new PdfParser(new PdfLexer(PdfSource.FromBytes("<>"u8.ToArray()))).ParseObject()).Bytes);

        // the other side: a literal string stays literal, an encrypted one is written in hexadecimal form
        Assert.Equal("(Text)", Encoding.ASCII.GetString(PdfSerializer.ToBytes(new PdfString("Text"u8.ToArray()))));
        Assert.Matches("^<(?:[0-9A-F]{2})+>$", Encoding.ASCII.GetString(PdfSerializer.ToBytes(new PdfString("Text"u8.ToArray()), bytes => bytes)));

        // through the main writer: the hexadecimal string of the source goes into the copy in hexadecimal form, the literal one as literal
        var file = DocumentStructureNormTests.FileOf("<< /Type /Catalog /Pages 2 0 R /Extra 4 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>", "<< /H <00ff0D0a28 29 5C> /E <> /L (Wort) >>");
        using var doc = PdfDocument.Open(file);
        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { ObjectStreams = false });
        var copy = Encoding.Latin1.GetString(output.ToArray());
        Assert.Matches(@"/H\s*<00FF0D0A28295C>", copy);
        Assert.Matches(@"/E\s*<>", copy);
        Assert.Matches(@"/L\s*\(Wort\)", copy);
        using var saved = PdfDocument.Open(output.ToArray());
        var extra = saved.Catalog!.GetDictionary(PdfName.Get("Extra"))!;
        Assert.Equal(new byte[] { 0x00, 0xFF, 0x0D, 0x0A, 0x28, 0x29, 0x5C }, extra.GetString(PdfName.Get("H"))!.Bytes);
        Assert.True(extra.GetString(PdfName.Get("H"))!.IsHex);
        Assert.Empty(extra.GetString(PdfName.Get("E"))!.Bytes);
    }
}
