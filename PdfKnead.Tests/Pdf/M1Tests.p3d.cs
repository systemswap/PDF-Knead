using System.Text;
using System.Text.RegularExpressions;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Filters.Jbig2;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Core.Printing;
using SkiaSharp;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M1, package p3d (ISO 32000-2, 7.3.5 to 7.3.10): the proofs a row of docs/normabgleich/M1-syntax.md lacked, written from
/// the sentence of the norm — names with a stray number sign, null entries and large dictionaries, the framing of the streams PDF-Knead
/// hands to the printer, the parameters of a filter left alone, the decoded length as a hint, and objects appended to a file.
/// </summary>
public sealed partial class M1NormTests
{
    // ------------------------------------------------------------ 7.3.5 names

    /// <summary>
    /// ISO 32000-2, 7.3.5, sentence 8 (a foreign part): a number sign that belongs to a name is written as its two hexadecimal digits behind a
    /// number sign. A foreign file whose names carry a „#“ without two hexadecimal digits after it — as a key („/A#G1“), as a value right before
    /// the closing „&gt;&gt;“ („/B#4“) and as the last element of an array („/C#“) — is read with the „#“ as a character of the name
    /// (sonderregeln.md, S-A A295); the copy writes that character as #23, and the copy reads back with the same names.
    /// </summary>
    [Fact]
    public void Foreign_ANumberSignWithoutTwoHexDigits_StaysACharacterOfTheName_AndTheCopyWritesItAs23()
    {
        var file = P3tOnePage("/X 6 0 R", "/Font", "<< /A#G1 1 /Liste [1 /C#] /Wert /B#4>>");
        static void Names(PdfDocument doc)
        {
            var dict = doc.Catalog!.GetDictionary(PdfName.Get("X"))!;
            Assert.Equal(["A#G1", "Liste", "Wert"], dict.Entries.Select(e => e.Key.Value).Order());
            Assert.Equal(1, dict.GetInteger(PdfName.Get("A#G1")));
            Assert.Equal("B#4", dict.GetName(PdfName.Get("Wert"))?.Value);
            var list = dict.GetArray(PdfName.Get("Liste"))!;
            Assert.Equal(2, list.Count);
            Assert.Equal("C#", Assert.IsType<PdfName>(list.Get(1)).Value);
        }
        using (var doc = PdfDocument.Open(file))
            Names(doc);
        var copy = P3tSave(file, new PdfSaveOptions { ObjectStreams = false });
        var text = P3tLatin1(copy);
        Assert.Contains("/A#23G1", text);
        Assert.Contains("/B#234", text);
        Assert.Contains("/C#23", text);
        Assert.DoesNotMatch(@"/[ABC]#(?!23)", text);
        using var saved = PdfDocument.Open(copy);
        Names(saved);
    }

    // ------------------------------------------------------------ 7.3.7 dictionaries

    /// <summary>
    /// ISO 32000-2, 7.3.7, sentence 7 (reading): an entry whose value is null counts as an entry that is not there. An inline image without a
    /// filter has data of a length fixed by its width, height, bits and colour space (here 8 × 2 grey samples of 8 bits: 16 bytes); a /F null
    /// or /Filter null in its dictionary is no filter, so the data have that length too — also where they hold „EI“ between white space
    /// followed by what looks like operators. The image takes its 16 bytes, and the operators after it are those after the real „EI“. The
    /// image without any filter entry is read the same way.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("/F null ")]
    [InlineData("/Filter null ")]
    public void Reader_AnInlineImageWithAFilterEntryOfNull_IsReadAsWithoutAFilter_ItsDataHaveTheirFixedLength(string entry)
    {
        const string data = "xx EI 0 0 m Q yy";
        Assert.Equal(16, data.Length);
        var parser = new ContentParser(Encoding.Latin1.GetBytes($"q BI /W 8 /H 2 /CS /G /BPC 8 {entry}ID {data}\nEI 0 0 10 10 re f Q"));
        var operators = new List<string>();
        InlineImage? image = null;
        while (parser.Next() is { } op)
        {
            if (op == "BI") image = parser.InlineImage;
            operators.Add(op);
        }
        Assert.NotNull(image);
        Assert.Equal(data, P3tLatin1(image.Data));
        Assert.Equal(["q", "BI", "re", "f", "Q"], operators);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.7, sentences 8 and 9 (a foreign part): the number of entries of a dictionary may be bounded by an implementation, and a
    /// dictionary may have no entries at all. PDF-Knead sets no bound to the number of entries (the behaviour given for this row): a dictionary
    /// of 100 000 entries is read with all of them, the copy writes all of them, and the copy reads back with all of them, each with its value;
    /// an empty dictionary — an object of its own and one written directly as a value — stays a dictionary without entries.
    /// </summary>
    [Fact]
    public void Foreign_ADictionaryOf100000Entries_AndAnEmptyOne_KeepAllTheirEntriesInTheCopy()
    {
        const int count = 100_000;
        var large = new StringBuilder("<<");
        for (var i = 0; i < count; i++) large.Append(" /K").Append(i).Append(' ').Append(i);
        large.Append(" >>");
        var file = P3tOnePage("/Gross 6 0 R /Leer 7 0 R /LeerDirekt << >>", "/Font", large.ToString(), "<< >>");
        static void Entries(PdfDocument doc)
        {
            var catalogue = doc.Catalog!;
            var dict = catalogue.GetDictionary(PdfName.Get("Gross"))!;
            Assert.Equal(count, dict.Count);
            for (var i = 0; i < count; i++) Assert.Equal(i, dict.GetInteger(PdfName.Get("K" + i)));
            Assert.Empty(Assert.IsType<PdfDictionary>(catalogue.Get(PdfName.Get("Leer"))).Entries);
            Assert.Empty(Assert.IsType<PdfDictionary>(catalogue.Get(PdfName.Get("LeerDirekt"))).Entries);
        }
        using (var doc = PdfDocument.Open(file))
            Entries(doc);
        using var saved = PdfDocument.Open(P3tSave(file));
        Entries(saved);
    }

    // ------------------------------------------------------------ 7.3.8 streams, the output for the printer

    /// <summary>A file of two pages: the first with one content stream, a font and an image, the second with its content in two streams.</summary>
    private static byte[] P3dTwoPages()
    {
        const string first = "BT /F1 24 Tf 20 300 Td (Bogen eins) Tj ET q 100 0 0 100 20 20 cm /Im Do Q", secondA = "BT /F1 24 Tf 20 300 Td",
            secondB = "(Bogen zwei) Tj ET";
        return DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 9 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] /Resources << /Font << /F1 5 0 R >> /XObject << /Im 6 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {first.Length} >>\nstream\n{first}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Length 12 >>\nstream\nABCDEFGHIJKL\nendstream",
            $"<< /Length {secondA.Length} >>\nstream\n{secondA}\nendstream",
            $"<< /Length {secondB.Length} >>\nstream\n{secondB}\nendstream",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] /Resources << /Font << /F1 5 0 R >> >> /Contents [7 0 R 8 0 R] >>");
    }

    private static byte[] P3dJpeg()
    {
        using var bitmap = new SKBitmap(8, 8);
        bitmap.Erase(new SKColor(200, 120, 40));
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    /// <summary>
    /// What PDF-Knead hands to the printer. „sheets“: the two pages of <see cref="P3dTwoPages"/> on one sheet with borders (<see cref="SheetPdf"/>
    /// — page forms, the copied font and image, the content of the sheet). „image pages“: an image PDF for printing at low resolution
    /// (<see cref="RasterPdfBuilder"/>), one page with a JPEG image, one of layers — a JPEG background and a JBIG2 mask in one colour.
    /// </summary>
    private static byte[] P3dPrinterOutput(string way)
    {
        using var output = new MemoryStream();
        if (way == "sheets")
        {
            using var source = PdfDocument.Open(P3dTwoPages());
            int[] indices = [0, 1];
            var sheets = PrintLayout.Arrange([.. indices.Select(i => (source.Pages[i].Width, source.Pages[i].Height))],
                new PrintLayoutOptions { PagesPerSheet = 2, Borders = true, PaperWidth = 612, PaperHeight = 792 });
            SheetPdf.Write(source, indices, sheets, output);
        }
        else
        {
            var jpeg = P3dJpeg();
            var builder = new RasterPdfBuilder(output);
            builder.AddPage(200, 300, jpeg, "DCTDecode", 8, 8);
            var bits = new byte[2 * 16];
            for (var y = 0; y < 16; y++) bits[2 * y + y / 8] = (byte)~(0x80 >> (y & 7));   // a diagonal line, 0 = paint
            builder.AddLayeredPage(200, 300, (jpeg, 8, 8, false),
                [new RasterPdfBuilder.ColorMask(0x20, 0x40, 0x80, Jbig2Encoder.Generic(bits, 16, 16, 2), 16, 16)]);
            builder.Finish();
        }
        return output.ToArray();
    }

    /// <summary>
    /// A stream as it stands in a written file, read from its bytes: the end of line after „stream“, where its data begin and end, the end of
    /// line before „endstream“, what stands between „endstream“ and „endobj“, and the value of /Length as written.
    /// </summary>
    private readonly record struct P3dFrame(int Number, string AfterStream, int Start, int End, string BeforeEndstream, string BeforeEndobj, PdfObject? Length);

    /// <summary>
    /// The frames of every stream of a written file; the file opens without repair, and the dictionary of each stream stands right before its
    /// keyword „stream“. The data end where the first „endstream“ after them begins, less the end of line before it.
    /// </summary>
    private static List<P3dFrame> P3dFrames(byte[] bytes)
    {
        var text = P3tLatin1(bytes);
        using var doc = PdfDocument.Open(bytes);
        Assert.False(doc.WasRepaired);
        var frames = new List<P3dFrame>();
        for (var n = 1; n <= doc.HighestObjectNumber; n++)
        {
            if (doc.GetObject(n) is not PdfStream { DataOffset: >= 0 } stream) continue;
            var start = (int)stream.DataOffset;
            var head = Regex.Match(text[Math.Max(0, start - 40)..start], @">>[\0\t\n\f\r ]*stream(\r\n|\n|\r)\z");
            Assert.True(head.Success, $"object {n}: its dictionary and „stream“ with an end of line do not stand right before its data");
            var endstream = text.IndexOf("endstream", start, StringComparison.Ordinal);
            Assert.True(endstream >= 0, $"object {n}: no „endstream“ after its data");
            var before = endstream - start >= 2 && text[(endstream - 2)..endstream] == "\r\n" ? "\r\n"
                : endstream > start && text[endstream - 1] is '\r' or '\n' ? text[(endstream - 1)..endstream] : "";
            var tail = new Regex(@"\Gendstream(?<between>[\s\S]*?)endobj").Match(text, endstream);
            Assert.True(tail.Success, $"object {n}: no „endobj“ after „endstream“");
            frames.Add(new(n, head.Groups[1].Value, start, endstream - before.Length, before, tail.Groups["between"].Value,
                stream.Dictionary.GetRaw(PdfName.Length)));
        }
        Assert.NotEmpty(frames);
        return frames;
    }

    /// <summary>
    /// ISO 32000-2, 7.3.8.1, sentences 6 to 12 (writing, the output for the printer): a stream is its dictionary followed by its bytes between
    /// „stream“ and „endstream“; it is an indirect object, its dictionary a direct one; „stream“ is followed by CR LF or LF, never CR alone; an
    /// end of line stands after the data before „endstream“; between „endstream“ and „endobj“ stands nothing but white space. The sheets of a
    /// print job and the image PDF for printing at low resolution are written so, and each object stands between its number, generation and
    /// „obj“ and its „endobj“.
    /// </summary>
    [Theory]
    [InlineData("sheets")]
    [InlineData("image pages")]
    public void Printer_TheObjectsAndStreamsOfTheOutputForThePrinter_AreFramedAsTheNormAsks(string way)
    {
        var bytes = P3dPrinterOutput(way);
        var frames = P3dFrames(bytes);
        foreach (var frame in frames)
        {
            Assert.True(frame.AfterStream is "\n" or "\r\n", $"object {frame.Number}: after „stream“ stands {Convert.ToHexString(Encoding.Latin1.GetBytes(frame.AfterStream))}");
            Assert.True(frame.BeforeEndstream is "\n" or "\r\n" or "\r", $"object {frame.Number}: no end of line before „endstream“");
            Assert.Matches(@"^[\0\t\n\f\r ]*$", frame.BeforeEndobj);
        }
        P3tEveryStreamIsAnObjectOfItsOwn(bytes);
        Assert.Equal(frames.Count, Regex.Matches(P3tLatin1(bytes), @">>[\0\t\n\f\r ]*stream\b").Count);

        // every object: its number, generation and „obj“, its value, „endobj“ — read with the data of the streams masked
        var masked = P3tLatin1(bytes).ToCharArray();
        foreach (var frame in frames) Array.Fill(masked, ' ', frame.Start, frame.End - frame.Start);
        var marks = Regex.Matches(new string(masked), @"(?<![0-9])\d+ \d+ obj\b|\bendobj\b").Select(m => m.Value == "endobj" ? "endobj" : "obj").ToList();
        Assert.True(marks.Count > 2 * frames.Count, $"{marks.Count} marks for {frames.Count} streams");
        for (var i = 0; i < marks.Count; i++) Assert.Equal(i % 2 == 0 ? "obj" : "endobj", marks[i]);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.8.2, Table 5, /Length (sentences 11T to 13T; writing, the output for the printer): /Length is an integer, the number of
    /// bytes from the start of the line after „stream“ to the last byte before „endstream“, an end of line before „endstream“ not counted. In
    /// the sheets of a print job and in the image PDF for printing at low resolution, every stream has a direct integer /Length equal to the
    /// bytes between the end of line after „stream“ and the end of line before „endstream“.
    /// </summary>
    [Theory]
    [InlineData("sheets")]
    [InlineData("image pages")]
    public void Printer_TheLengthOfEveryStreamOfTheOutputForThePrinter_CountsTheBytesBetweenTheEndsOfLine(string way)
    {
        foreach (var frame in P3dFrames(P3dPrinterOutput(way)))
        {
            var length = Assert.IsType<PdfInteger>(frame.Length);
            Assert.Equal(frame.End - frame.Start, length.Value);
        }
    }

    // ------------------------------------------------------------ 7.3.8.2 stream extent

    /// <summary>
    /// ISO 32000-2, 7.3.8.2, Table 5, /DecodeParms, sentence 20T (writing, the condition holds: one filter with parameters): where a stream has
    /// only one filter and that filter has parameters that are not all their defaults, /DecodeParms is that filter's parameter dictionary. A
    /// foreign stream of an unencrypted file with the chain [/Crypt /FlateDecode] and the parameters [&lt;&lt;/Name /Identity&gt;&gt;
    /// &lt;&lt;/Predictor 12 …&gt;&gt;] is saved without its crypt filter; the one filter left, Flate, keeps its parameters as the dictionary
    /// /DecodeParms, and the data decode as before.
    /// </summary>
    [Fact]
    public void Writer_ACryptFilterTakenAway_TheOneFilterLeftHasItsParameterDictionary()
    {
        // two rows of four samples, each with the PNG predictor Up (type 2): decoded 1 2 3 4 and 2 3 4 5
        byte[] decoded = [1, 2, 3, 4, 2, 3, 4, 5];
        var packed = Flate.Encode([2, 1, 2, 3, 4, 2, 1, 1, 1, 1]);
        var file = P3tOnePage("/S 6 0 R", "/Font",
            $"<< /Filter [/Crypt /FlateDecode] /DecodeParms [<< /Name /Identity >> << /Predictor 12 /Colors 1 /Columns 4 >>] /Length {packed.Length} >>\nstream\n{P3tLatin1(packed)}\nendstream");
        using (var doc = PdfDocument.Open(file))
            Assert.Equal(decoded, doc.GetStreamData(doc.Catalog!.GetStream(PdfName.Get("S"))!));
        using var saved = PdfDocument.Open(P3tSave(file));
        var stream = saved.Catalog!.GetStream(PdfName.Get("S"))!;
        Assert.Equal(decoded, saved.GetStreamData(stream));
        Assert.Equal(["FlateDecode"], StreamFilters.Chain(stream.Dictionary).Select(f => f.Name));
        var parameters = Assert.IsType<PdfDictionary>(stream.Dictionary.Get(PdfName.DecodeParms));
        Assert.Equal(12, parameters.GetInteger(PdfName.Get("Predictor")));
        Assert.Equal(1, parameters.GetInteger(PdfName.Get("Colors")));
        Assert.Equal(4, parameters.GetInteger(PdfName.Get("Columns")));
    }

    /// <summary>
    /// ISO 32000-2, 7.4.1 sentences 8–9 (writing, a chain left behind a crypt filter): data encoded with several methods in turn are decoded
    /// by the filters of the chain in their order. A foreign stream of an unencrypted file with the chain [/Crypt /ASCIIHexDecode /FlateDecode]
    /// and the parameters [&lt;&lt;/Name /Identity&gt;&gt; null &lt;&lt;/Predictor 12 …&gt;&gt;] is saved without its crypt filter; the
    /// two filters left keep their order and their parameters in step, and the data decode as before.
    /// </summary>
    [Fact]
    public void Writer_ACryptFilterTakenAway_TheChainLeftKeepsItsOrderAndParameters()
    {
        byte[] decoded = [1, 2, 3, 4, 2, 3, 4, 5];
        var packed = Convert.ToHexString(Flate.Encode([2, 1, 2, 3, 4, 2, 1, 1, 1, 1])) + ">";
        var file = P3tOnePage("/S 6 0 R", "/Font",
            "<< /Filter [/Crypt /ASCIIHexDecode /FlateDecode] /DecodeParms [<< /Name /Identity >> null << /Predictor 12 /Colors 1 /Columns 4 >>] " +
            $"/Length {packed.Length} >>\nstream\n{packed}\nendstream");
        using (var doc = PdfDocument.Open(file))
            Assert.Equal(decoded, doc.GetStreamData(doc.Catalog!.GetStream(PdfName.Get("S"))!));
        using var saved = PdfDocument.Open(P3tSave(file));
        var stream = saved.Catalog!.GetStream(PdfName.Get("S"))!;
        Assert.Equal(decoded, saved.GetStreamData(stream));
        Assert.Equal(["ASCIIHexDecode", "FlateDecode"], StreamFilters.Chain(stream.Dictionary).Select(f => f.Name));
        var parameters = Assert.IsType<PdfArray>(stream.Dictionary.Get(PdfName.DecodeParms));
        Assert.Equal(2, parameters.Count);
        Assert.IsType<PdfNull>(parameters.Get(0));
        Assert.Equal(12, Assert.IsType<PdfDictionary>(parameters.Get(1)).GetInteger(PdfName.Get("Predictor")));
    }

    /// <summary>
    /// ISO 32000-2, 7.3.8.2, Table 5, /DL, sentence 49T (reading): the decoded length is only a hint. A CCITT image of 16 × 8 pixels (Group 4,
    /// /Rows 8, with /EndOfBlock true and false) whose /DL says 1 byte is decoded through the document without a size given by the caller: all
    /// eight rows of two bytes come out, as encoded — the hint does not cut them.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reader_TheDecodedLengthOfACcittImage_IsOnlyAHint_EveryRowIsDecoded(bool endOfBlock)
    {
        var rows = new byte[16];
        for (var y = 0; y < 8; y++)
        {
            rows[2 * y] = (byte)(0xFF >> y);
            rows[2 * y + 1] = (byte)(0x80 >> y);
        }
        var encoded = CcittEncoder.EncodeG4(rows, 16, 8, 2, blackIs1: false);
        var file = P3tOnePage("/S 6 0 R", "/Font",
            "<< /Type /XObject /Subtype /Image /Width 16 /Height 8 /ColorSpace /DeviceGray /BitsPerComponent 1 /Filter /CCITTFaxDecode " +
            $"/DecodeParms << /K -1 /Columns 16 /Rows 8 /EndOfBlock {(endOfBlock ? "true" : "false")} >> /DL 1 /Length {encoded.Length} >>\nstream\n{P3tLatin1(encoded)}\nendstream");
        using var doc = PdfDocument.Open(file);
        var data = doc.GetStreamData(doc.Catalog!.GetStream(PdfName.Get("S"))!);
        Assert.Equal(16, data.Length);
        Assert.Equal(rows, data);
    }

    // ------------------------------------------------------------ 7.3.10 indirect objects, appended

    /// <summary>
    /// ISO 32000-2, 7.3.10, sentence 7, part a, with 7.5.6, sentences 14 to 19 (writing, the condition holds: a file that already carries a
    /// generation other than 0): an object keeps its number and its generation when an update replaces it, and number and generation together
    /// name it. In a file whose object 4 has generation 2 — in its definition and in the cross-reference table — and is named „4 2 R“ by the
    /// catalogue, an appended update writes the replaced object as „4 2 obj“ with a table entry of generation 2 that points at it, and a new
    /// object with generation 0 and its entry; opened again, „4 2 R“ gives the new copy.
    /// </summary>
    [Fact]
    public void Append_AnObjectOfGeneration2_IsReplacedUnderItsNumberAndGeneration_ANewOneGetsGeneration0()
    {
        string[] objects =
        [
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R /X 4 2 R >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>\nendobj\n",
            "4 2 obj\n<< /Alt 1 >>\nendobj\n",
        ];
        var build = new StringBuilder("%PDF-1.7\n");
        var at = new List<int>();
        foreach (var o in objects)
        {
            at.Add(build.Length);
            build.Append(o);
        }
        var table = build.Length;
        build.Append("xref\n0 5\n0000000000 65535 f \n");
        for (var i = 0; i < at.Count; i++) build.Append($"{at[i]:D10} {(i == 3 ? 2 : 0):D5} n \n");
        build.Append($"trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
        var file = Encoding.Latin1.GetBytes(build.ToString());

        byte[] updated;
        PdfReference added;
        using (var doc = PdfDocument.Open(file))
        {
            Assert.False(doc.WasRepaired);
            Assert.Equal(1, doc.Catalog!.GetDictionary(PdfName.Get("X"))?.GetInteger(PdfName.Get("Alt")));
            var update = new IncrementalUpdate(doc);
            update.Replace(new PdfObjectId(4, 2), TestPdf.Dict(("Neu", PdfInteger.Of(2))));
            added = update.Add(TestPdf.Dict(("Zusatz", PdfInteger.Of(3))));
            using var output = new MemoryStream();
            update.WriteTo(output);
            updated = output.ToArray();
        }
        Assert.Equal(file, updated[..file.Length]);
        var whole = P3tLatin1(updated);
        var appended = whole[file.Length..];
        Assert.Matches(@"(?<![0-9])4 2 obj\n<<\s*/Neu 2\s*>>\nendobj", appended);
        Assert.Matches($@"(?<![0-9]){added.Id.Number} 0 obj\n<<\s*/Zusatz 3\s*>>\nendobj", appended);
        Assert.Equal(0, added.Id.Generation);

        // the cross-reference section of the update: object number → offset, generation, type
        var entries = new Dictionary<int, (long Offset, int Generation, string Type)>();
        var section = appended[(appended.IndexOf("xref\n", StringComparison.Ordinal) + 5)..appended.IndexOf("trailer", StringComparison.Ordinal)];
        var lines = section.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r', ' ')).ToList();
        for (var i = 0; i < lines.Count;)
        {
            var head = lines[i++].Split(' ');
            var (first, count) = (int.Parse(head[0]), int.Parse(head[1]));
            for (var k = 0; k < count; k++)
            {
                var entry = lines[i++].Split(' ');
                entries[first + k] = (long.Parse(entry[0]), int.Parse(entry[1]), entry[2]);
            }
        }
        Assert.Equal(((long)whole.IndexOf("4 2 obj", file.Length, StringComparison.Ordinal), 2, "n"), entries[4]);
        Assert.Equal(((long)whole.IndexOf($"{added.Id.Number} 0 obj", file.Length, StringComparison.Ordinal), 0, "n"), entries[added.Id.Number]);

        using var reopened = PdfDocument.Open(updated);
        Assert.False(reopened.WasRepaired);
        Assert.Equal(new PdfObjectId(4, 2), Assert.IsType<PdfReference>(reopened.Catalog!.GetRaw(PdfName.Get("X"))).Id);
        var replaced = reopened.Catalog!.GetDictionary(PdfName.Get("X"))!;
        Assert.Equal(2, replaced.GetInteger(PdfName.Get("Neu")));
        Assert.Null(replaced.GetInteger(PdfName.Get("Alt")));
        Assert.Equal(3, Assert.IsType<PdfDictionary>(reopened.GetObject(added.Id.Number)).GetInteger(PdfName.Get("Zusatz")));
    }

    /// <summary>
    /// ISO 32000-2, 7.3.6, sentence 3, part a (writing, the way of the appended update): a stream is named in an array by an indirect reference.
    /// An appended array that names an appended stream by its reference is written so — the array holds „n 0 R“, the stream stands as an object
    /// of its own with its data, and the file opened again finds the stream behind the element. An array handed in with the stream itself as an
    /// element is never written with the stream inside it: either the update is refused (no finished update, no stream data in the array), or
    /// the stream is written as an object of its own and the array names it by reference.
    /// </summary>
    [Theory]
    [InlineData("by reference")]
    [InlineData("directly")]
    public void Append_AnArrayHoldingAStream_NamesItByReference_NeverWritesItInside(string how)
    {
        var original = TestPdf.Simple(pages: 1).Build();
        var data = "Anhang"u8.ToArray();
        byte[] written;
        PdfReference? stream = null;
        Exception? refused;
        using (var doc = PdfDocument.Open(original))
        {
            var update = new IncrementalUpdate(doc);
            using var output = new MemoryStream();
            refused = Record.Exception(() =>
            {
                PdfObject element = new PdfStream(TestPdf.Dict(("Type", TestPdf.N("Test"))), data);
                if (how == "by reference") element = stream = update.Add(element);
                update.Add(new PdfArray([PdfInteger.Of(1), element]));
                update.WriteTo(output);
            });
            written = output.ToArray();
        }
        var appended = P3tLatin1(written.Length > original.Length ? written[original.Length..] : []);
        if (how == "by reference") Assert.Null(refused);
        if (refused is not null)
        {
            Assert.True(refused is InvalidOperationException or ArgumentException, refused.ToString());
            Assert.DoesNotContain("stream", appended);
            Assert.DoesNotContain("%%EOF", appended);
            return;
        }
        Assert.Equal(original, written[..original.Length]);
        Assert.Single(Regex.Matches(appended, @"\bendstream\b"));
        using var reopened = PdfDocument.Open(written);
        Assert.False(reopened.WasRepaired);
        var arrays = Enumerable.Range(1, reopened.HighestObjectNumber).Select(n => reopened.GetObject(n)).OfType<PdfArray>()
            .Where(a => a.Count == 2 && a[0] is PdfInteger { Value: 1 }).ToList();
        var read = Assert.Single(arrays);
        var element = Assert.IsType<PdfReference>(read[1]);
        if (stream is not null) Assert.Equal(stream.Id, element.Id);
        Assert.Matches($@"\[1 {element.Id.Number} {element.Id.Generation} R\]", appended);
        var target = Assert.IsType<PdfStream>(read.Get(1));
        Assert.Equal(data, reopened.GetRawStreamData(target));
        Assert.Equal(data.Length, target.Dictionary.GetInteger(PdfName.Length));
    }
}
