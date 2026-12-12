using System.Text;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.IO;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Parsing;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M1 (ISO 32000-2, chapters 1 to 7.3 and Annex C): the tests written from the sentence of the norm while every row of
/// docs/normabgleich/M1-syntax.md was read again at the code. The older tests of the module stand in <see cref="SyntaxNormTests"/>.
/// </summary>
public sealed partial class M1NormTests
{
    /// <summary>A file of one page whose content stream (object 4) shows one word; each parameter changes one place of it.</summary>
    private static byte[] OnePage(string contentsReference = "4 0 R", string header = "4 0 obj", string afterData = "\nendstream\nendobj\n")
    {
        const string content = "BT /F1 24 Tf 72 700 Td (Hallo) Tj ET";
        string[] objects =
        [
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n",
            $"3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> /Contents {contentsReference} >>\nendobj\n",
            $"{header}\n<< /Length {content.Length} >>\nstream\n{content}{afterData}",
            "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n",
        ];
        var file = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        foreach (var o in objects)
        {
            offsets.Add(file.Length);
            file.Append(o);
        }
        var table = file.Length;
        file.Append("xref\n0 6\n0000000000 65535 f \n");
        foreach (var offset in offsets) file.Append($"{offset:D10} 00000 n \n");
        file.Append($"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(file.ToString());
    }

    private static byte[] Saved(byte[] file)
    {
        using var doc = PdfDocument.Open(file);
        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions());
        return output.ToArray();
    }

    /// <summary>The content of the one page, as the document reads it.</summary>
    private static string ContentOf(byte[] file)
    {
        using var doc = PdfDocument.Open(file);
        Assert.Equal(1, doc.PageCount);
        var contents = doc.Pages[0].Dictionary.Get(PdfName.Get("Contents"));
        return Encoding.Latin1.GetString(doc.GetStreamData(Assert.IsType<PdfStream>(contents)));
    }

    /// <summary>
    /// ISO 32000-2, 7.3.10, sentences 4 and 5 as corrected: the object number and the generation number are bare decimal digits, without
    /// a sign and without leading zeros. Reading takes them also with a plus sign and with leading zeros, as the reference readers do
    /// (sonderregeln.md, S-A A292); the copy carries the required form.
    /// </summary>
    [Theory]
    [InlineData("+4 0 R", "4 0 obj")]
    [InlineData("004 0 R", "4 0 obj")]
    [InlineData("4 0 R", "004 0 obj")]
    [InlineData("4 0 R", "+4 0 obj")]
    [InlineData("4 00 R", "4 00 obj")]
    public void Reader_ObjectNumbersWithSignOrLeadingZeros_AreRead_AndWrittenPlain(string reference, string header)
    {
        var file = OnePage(reference, header);
        Assert.Contains("(Hallo) Tj", ContentOf(file));

        var copy = Saved(file);
        Assert.Contains("(Hallo) Tj", ContentOf(copy));
        var text = Encoding.Latin1.GetString(copy);
        Assert.DoesNotMatch(@"[+]\d+ \d+ (R|obj)\b", text);
        Assert.DoesNotMatch(@"(?<![\d.])0\d+ \d+ (R|obj)\b", text);
        Assert.DoesNotMatch(@"(?<![\d.])\d+ 0\d+ (R|obj)\b", text);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.8.1, sentence 12 (only white space between „endstream“ and „endobj“) and 7.3.10, sentence 8 (an indirect object
    /// ends with „endobj“): reading takes a file that breaks either, as the reference readers do (sonderregeln.md, S-A A293); the copy
    /// carries both words with nothing but the end of line between them.
    /// </summary>
    [Theory]
    [InlineData("\nendstream\nXYZ 12 (abc)\nendobj\n")]
    [InlineData("\nendstream\n")]
    public void Reader_TakesWhatStandsBeforeEndobj_AndAnObjectWithoutIt_AndWritesBothWords(string afterData)
    {
        var file = OnePage(afterData: afterData);
        Assert.Contains("(Hallo) Tj", ContentOf(file));

        var copy = Saved(file);
        Assert.Contains("(Hallo) Tj", ContentOf(copy));
        var text = Encoding.Latin1.GetString(copy);
        Assert.DoesNotContain("XYZ", text);
        var streams = System.Text.RegularExpressions.Regex.Matches(text, @"endstream").Count;
        Assert.True(streams > 0);
        Assert.Equal(streams, System.Text.RegularExpressions.Regex.Matches(text, @"endstream\r?\nendobj").Count);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.6: an array holds any number of elements, of any kind, nested to any depth. The search for embedded files that
    /// sanitising and redaction rely on follows an array to its end, into every level and through every object — an attachment behind
    /// element 100 000, below level 32 or behind 200 000 objects is found like any other (docs/FEHLERGEDAECHTNIS.md, No. 1346).
    /// </summary>
    [Theory]
    [InlineData("behind element 100 000 of an array")]
    [InlineData("nested 40 levels deep")]
    [InlineData("behind 200 000 objects")]
    public void EmbeddedFiles_AreFoundBehindAnyNumberOfElementsLevelsAndObjects(string where)
    {
        var pdf = TestPdf.Simple(1);
        var data = pdf.Add(TestPdf.FlateStream("Anhang"u8.ToArray()));
        var spec = pdf.Add(TestPdf.Dict(("Type", TestPdf.N("Filespec")), ("EF", TestPdf.Dict(("F", TestPdf.Ref(data))))));
        PdfObject holder;
        switch (where)
        {
            case "behind element 100 000 of an array":
                var long_ = new PdfArray();
                for (var i = 0; i < 100_000; i++) long_.Add(PdfNull.Instance);
                long_.Add(TestPdf.Ref(spec));
                holder = long_;
                break;
            case "nested 40 levels deep":
                holder = TestPdf.Ref(spec);
                for (var i = 0; i < 40; i++) holder = new PdfArray([holder]);
                break;
            default:
                var many = new PdfArray();
                for (var i = 0; i < 200_001; i++) many.Add(TestPdf.Ref(pdf.Add(new PdfDictionary())));
                many.Add(TestPdf.Ref(spec));
                holder = many;
                break;
        }
        ((PdfDictionary)pdf.Get(pdf.RootNumber)).Set(PdfName.Get("PieceInfo"), TestPdf.Dict(("Held", holder)));

        using var doc = PdfDocument.Open(pdf.Build());
        var found = DocumentCleanup.EmbeddedFileStreams(doc, PageItem.From(doc));
        Assert.Contains(found, id => id.Number == data);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.6, sentence 3, 7.3.7, sentence 6 and 7.3.8.1: a stream is always an indirect object — an array element or the
    /// value of a dictionary entry refers to it. The serializer of direct objects could write only its dictionary; it refuses a stream
    /// instead of leaving its data out (docs/FEHLERGEDAECHTNIS.md, No. 1344).
    /// </summary>
    [Fact]
    public void Writer_AStreamAsADirectObject_IsRefused_NotWrittenWithoutItsData()
    {
        var stream = new PdfStream(new PdfDictionary(), [1, 2, 3]);
        var inArray = new PdfArray([PdfInteger.Of(1), stream]);
        var asValue = new PdfDictionary();
        asValue.Set(PdfName.Get("Data"), stream);

        using var output = new MemoryStream();
        Assert.Throws<InvalidOperationException>(() => PdfSerializer.Write(inArray, output));
        Assert.Throws<InvalidOperationException>(() => PdfSerializer.Write(asValue, output));
        Assert.Throws<InvalidOperationException>(() => PdfSerializer.Write(stream, output));
    }

    /// <summary>
    /// ISO 32000-2, 7.3.5, sentences 47 to 50 (writing, today's behaviour): where a name has to count as text, its bytes are read as UTF-8.
    /// A new name with a character above FFh is written as the UTF-8 bytes of that character; a character from 80h to FFh is written as
    /// one byte, as a name read from a file holds it — writing new names from text as UTF-8 throughout comes with the form fields
    /// (docs/normabgleich/vorgemerkt.md, V01).
    /// </summary>
    [Fact]
    public void Writer_ANameWithACharacterAboveFFh_IsWrittenAsUtf8_OneUpToFFhAsOneByte_TodaysBehaviour()
    {
        Assert.Equal("/A#E2#82#AC", Encoding.Latin1.GetString(PdfSerializer.ToBytes(PdfName.Get("A\u20AC"))));
        Assert.Equal("/#C4", Encoding.Latin1.GetString(PdfSerializer.ToBytes(PdfName.Get("\u00C4"))));
    }

    /// <summary>
    /// ISO 32000-2, 7.3.5, sentences 47 to 50 (reading, today's behaviour): the bytes of a name are not text as a rule. A name whose bytes
    /// are UTF-8 is held byte for byte — one character per byte, not read as text — and goes back into the copy with the same bytes
    /// (a name from a foreign file stays as it is, only new names become UTF-8; docs/normabgleich/vorgemerkt.md, V01).
    /// </summary>
    [Fact]
    public void Reader_ANameOfUtf8Bytes_IsHeldByteForByte_AndWrittenBackTheSame_TodaysBehaviour()
    {
        var name = Assert.IsType<PdfName>(new PdfParser(new PdfLexer(PdfSource.FromBytes(Encoding.Latin1.GetBytes("/#C3#84rger")))).ParseObject());
        Assert.Equal("\u00C3\u0084rger", name.Value);
        Assert.Equal("/#C3#84rger", Encoding.Latin1.GetString(PdfSerializer.ToBytes(name)));
    }

    /// <summary>
    /// ISO 32000-2, 7.3.8.1 and 7.3.10: an object appended to a file is framed like one written anew — object number, generation
    /// number and „obj“, the value, „endobj“ —, and a stream among them has an end of line between its data and „endstream“ that
    /// /Length does not count, and nothing but an end of line between „endstream“ and „endobj“.
    /// </summary>
    [Fact]
    public void Append_AnAppendedObject_IsFramedAsAWrittenOne_TheEndOfLineBeforeEndstreamIsNotCounted()
    {
        var original = TestPdf.Simple(pages: 1).Build();
        byte[] updated;
        PdfReference stream, plain;
        using (var doc = PdfDocument.Open(original))
        {
            var update = new IncrementalUpdate(doc);
            stream = update.Add(new PdfStream(TestPdf.Dict(("Type", TestPdf.N("Test"))), "Anhang"u8.ToArray()));
            plain = update.Add(TestPdf.Dict(("Kind", TestPdf.N("Plain"))));
            var infoRef = (PdfReference)doc.Trailer.GetRaw(PdfName.Get("Info"))!;
            var info = new PdfDictionary();
            foreach (var (key, value) in ((PdfDictionary)doc.Resolve(infoRef.Id)).Entries) info.Set(key, value);
            info.Set(PdfName.Get("Extra"), stream);
            info.Set(PdfName.Get("More"), plain);
            update.Replace(infoRef.Id, info);
            using var output = new MemoryStream();
            update.WriteTo(output);
            updated = output.ToArray();
        }
        Assert.Equal(original, updated.AsSpan(0, original.Length).ToArray());
        var appended = Encoding.Latin1.GetString(updated, original.Length, updated.Length - original.Length);

        // the stream: its definition, the length of the six bytes of data alone, one end of line before and one after „endstream“
        var written = System.Text.RegularExpressions.Regex.Match(appended,
            $@"(?<![0-9]){stream.Id.Number} {stream.Id.Generation} obj\n<<(?<dictionary>[^>]*)>>\nstream\nAnhang\nendstream\nendobj\n");
        Assert.True(written.Success, appended);
        Assert.Matches(@"/Length 6(?![0-9])", written.Groups["dictionary"].Value);
        // the dictionary: number, generation, „obj“, the value, „endobj“
        Assert.Matches($@"(?<![0-9]){plain.Id.Number} {plain.Id.Generation} obj\n<<\s*/Kind\s*/Plain\s*>>\nendobj\n", appended);

        using var reopened = PdfDocument.Open(updated);
        Assert.False(reopened.WasRepaired);
        var extra = Assert.IsType<PdfStream>(reopened.Trailer.GetDictionary(PdfName.Get("Info"))!.Get(PdfName.Get("Extra")));
        Assert.Equal("Anhang"u8.ToArray(), reopened.GetRawStreamData(extra));
        Assert.Equal(6, extra.Dictionary.GetInteger(PdfName.Get("Length")));
    }

    /// <summary>
    /// ISO 32000-2, 7.2.3 (CR, LF and CR LF each are one end of line) at a stream whose /Length cannot be used: the data end before
    /// the end of line that stands before „endstream“ — one marker, whichever of the three it is, and no more than one.
    /// </summary>
    [Theory]
    [InlineData("\r\n", "abcdef")]
    [InlineData("\n", "abcdef")]
    [InlineData("\r", "abcdef")]
    [InlineData("\n\r\n", "abcdef\n")]
    [InlineData("\r\r", "abcdef\r")]
    public void Reader_AStreamWithoutAUsableLength_EndsBeforeOneEndOfLine_CrLfIsOneMarker(string beforeEndstream, string data)
    {
        var file = P3tOnePage("/S 6 0 R", "/Font", $"<< /Length 999 >>\nstream\nabcdef{beforeEndstream}endstream");
        using var doc = PdfDocument.Open(file);
        Assert.Equal(Encoding.Latin1.GetBytes(data), doc.GetStreamData(doc.Catalog!.GetStream(PdfName.Get("S"))!));
    }
}
