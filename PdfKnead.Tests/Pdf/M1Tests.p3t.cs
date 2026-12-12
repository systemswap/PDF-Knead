using System.Text;
using System.Text.RegularExpressions;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.IO;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Parsing;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M1, package p3t (ISO 32000-2, 7.3.6 to 7.3.10): the proofs a row of docs/normabgleich/M1-syntax.md lacked, written from
/// the sentence of the norm — arrays, dictionaries, streams and indirect objects, on the side of reading, of writing and of a foreign part
/// passed on by a save.
/// </summary>
public sealed partial class M1NormTests
{
    private static string P3tLatin1(byte[] bytes) => Encoding.Latin1.GetString(bytes);

    /// <summary>One object read by the parser alone (references stay references).</summary>
    private static PdfObject P3tParse(string text) => new PdfParser(new PdfLexer(PdfSource.FromBytes(Encoding.Latin1.GetBytes(text)))).ParseObject();

    /// <summary>The file as PDF-Knead saves it, with the given pages (null: the pages of the file as they are) and options.</summary>
    private static byte[] P3tSave(byte[] file, PdfSaveOptions? options = null, Func<PdfDocument, IReadOnlyList<PageItem>>? pages = null)
    {
        using var doc = PdfDocument.Open(file);
        using var output = new MemoryStream();
        PdfWriter.Write(doc, pages?.Invoke(doc) ?? PageItem.From(doc), output, options ?? new PdfSaveOptions());
        return output.ToArray();
    }

    /// <summary>A file of one page that shows „Hallo“ in Helvetica; <paramref name="extra"/> are further objects from number 6 on, the catalogue
    /// gets <paramref name="catalogue"/> as further entries, the font <paramref name="fontType"/> as its /Type.</summary>
    private static byte[] P3tOnePage(string catalogue = "", string fontType = "/Font", params string[] extra)
    {
        const string content = "BT /F1 24 Tf 72 700 Td (Hallo) Tj ET";
        return DocumentStructureNormTests.FileOf([
            $"<< /Type /Catalog /Pages 2 0 R {catalogue} >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            $"<< /Type {fontType} /Subtype /Type1 /BaseFont /Helvetica >>",
            .. extra]);
    }

    private static string P3tText(PdfDocument doc) => string.Concat(PageInterpreter.Build(doc, doc.Pages[0]).Text.Select(g => g.Text));

    /// <summary>
    /// Every stream of a written file is an indirect object of its own: each „endstream“ of the file closes one of the streams the file holds
    /// under an object number — none stands inside an array or a dictionary.
    /// </summary>
    private static void P3tEveryStreamIsAnObjectOfItsOwn(byte[] bytes)
    {
        using var doc = PdfDocument.Open(bytes);
        var streams = 0;
        for (var n = 1; n <= doc.HighestObjectNumber; n++)
            if (doc.GetObject(n) is PdfStream { Id: not null }) streams++;
        Assert.True(streams > 0);
        Assert.Equal(streams, Regex.Matches(P3tLatin1(bytes), @"\bendstream\b").Count);
    }

    /// <summary>The bytes of a stream of a file as they stand between the end of line after „stream“ and the one before „endstream“.</summary>
    private static byte[] P3tStoredBytes(byte[] file, PdfStream stream) => file[(int)stream.DataOffset..(int)(stream.DataOffset + stream.DataLength)];

    /// <summary>
    /// The framing of a written stream as 7.3.8.1 and 7.3.8.2 ask: „stream“ followed by LF or CR LF, /Length a direct integer equal to the bytes
    /// of the data, an end of line and „endstream“ right after them.
    /// </summary>
    private static void P3tFramedAsAsked(byte[] bytes, PdfStream stream)
    {
        var text = P3tLatin1(bytes);
        var start = (int)stream.DataOffset;
        Assert.Matches(@"stream\r?\n$", text[Math.Max(0, start - 8)..start]);
        Assert.Equal(stream.DataLength, Assert.IsType<PdfInteger>(stream.Dictionary.GetRaw(PdfName.Length)).Value);
        Assert.Matches(@"^\r?\nendstream", text.Substring(start + (int)stream.DataLength, Math.Min(11, text.Length - start - (int)stream.DataLength)));
    }

    // ------------------------------------------------------------ 7.3.6 arrays

    /// <summary>
    /// ISO 32000-2, 7.3.6, sentences 1, 2, 4, 5, 7 and 8: an array is an ordered row of objects of any kind — mixed, empty, or arrays in arrays
    /// as deep as the bound both reader and writer keep (<see cref="PdfLimits.MaxNesting"/>). The serializer writes each in square brackets,
    /// with every element where it was and of its kind (two numbers do not run into one, a name does not swallow the number after it); read
    /// back, the array writes the same bytes again.
    /// </summary>
    [Fact]
    public void Writer_Arrays_OfAnyObjects_EmptyAndNested_ReadBackAsWritten()
    {
        var inner = new PdfDictionary();
        inner.Set(PdfName.Get("Wert"), PdfInteger.Of(4));
        PdfObject deep = new PdfArray();
        for (var i = 0; i < PdfLimits.MaxNesting; i++) deep = new PdfArray([deep]);
        PdfArray[] arrays =
        [
            new([PdfInteger.Of(549), new PdfReal(3.14), PdfBoolean.False, new PdfString("Probe"u8.ToArray()), PdfName.Get("EinName"), PdfInteger.Of(-3),
                PdfName.Get(""), PdfInteger.Of(7), PdfNull.Instance, new PdfArray([PdfInteger.Of(1), PdfInteger.Of(2)]), inner,
                new PdfReference(new PdfObjectId(12, 0)), new PdfString([0x00, 0xFF], isHex: true), PdfBoolean.True]),
            new(),
            (PdfArray)deep,
        ];
        foreach (var array in arrays)
        {
            var written = PdfSerializer.ToBytes(array);
            var text = P3tLatin1(written);
            Assert.StartsWith("[", text);
            Assert.EndsWith("]", text);
            var read = Assert.IsType<PdfArray>(P3tParse(text));
            Assert.Equal(array.Count, read.Count);
            for (var i = 0; i < array.Count; i++) Assert.Equal(array[i].GetType(), read[i].GetType());
            Assert.Equal(written, PdfSerializer.ToBytes(read));
        }
        var levels = 0;
        for (PdfObject o = Assert.IsType<PdfArray>(P3tParse(P3tLatin1(PdfSerializer.ToBytes(deep)))); o is PdfArray a; o = a.Count > 0 ? a[0] : PdfNull.Instance)
            levels++;
        Assert.Equal(PdfLimits.MaxNesting + 1, levels);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.6, sentence 3 (writing): a stream is referred to by an indirect reference, also as the element of an array. Flattened
    /// into the page, a text element makes streams in memory that go into the content array of the page — each is written as an object of its
    /// own and named in the array by its reference.
    /// </summary>
    [Fact]
    public void Writer_AStreamMadeInMemory_AsAnArrayElement_IsWrittenAsAReference()
    {
        var bytes = P3tSave(P3tOnePage(), new PdfSaveOptions { Flatten = true }, doc =>
            [PageItem.From(doc)[0].WithElements([new TextElement { Rect = new PdfRectangle(72, 600, 300, 630), Text = "Probe", FontSize = 14 }])]);
        using var saved = PdfDocument.Open(bytes);
        var contents = Assert.IsType<PdfArray>(saved.Pages[0].Dictionary.GetRaw(PdfName.Contents));
        Assert.True(contents.Count > 1, "the page has one content stream of the file: no stream made in memory went into the array");
        for (var i = 0; i < contents.Count; i++)
        {
            Assert.IsType<PdfReference>(contents[i]);
            Assert.IsType<PdfStream>(contents.Get(i));
        }
        var text = P3tText(saved);
        Assert.Contains("Hallo", text);
        Assert.Contains("Probe", text);
        P3tEveryStreamIsAnObjectOfItsOwn(bytes);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.6, sentence 3 (reading): a file that writes a stream directly into an array breaks the rule. Reading takes no stream as
    /// an element (a stream is only ever an object of its own), keeps the elements before it and the rest of the file, and does not fail; the
    /// copy of such a file holds every stream as an object of its own. Read in an array object and in an array inside the catalogue.
    /// </summary>
    [Theory]
    [InlineData("object")]
    [InlineData("value")]
    public void Reader_AStreamWrittenDirectlyInAnArray_IsNoElement_AndTheFileReads(string where)
    {
        const string array = "[1 << /Length 3 >>\nstream\nabc\nendstream 2]";
        var file = where == "object" ? P3tOnePage("/X 6 0 R /Nach 5", "/Font", array) : P3tOnePage($"/Vor 5 /Arr {array}");
        using (var doc = PdfDocument.Open(file))
        {
            Assert.Equal(1, doc.PageCount);
            Assert.Equal("Hallo", P3tText(doc));
            Assert.Equal(5, doc.Catalog!.GetInteger(PdfName.Get(where == "object" ? "Nach" : "Vor")));
            var read = Assert.IsType<PdfArray>(where == "object" ? doc.GetObject(6) : doc.Catalog!.Get(PdfName.Get("Arr")));
            Assert.Equal(1, Assert.IsType<PdfInteger>(read.Get(0)).Value);
            for (var i = 0; i < read.Count; i++) Assert.IsNotType<PdfStream>(read.Get(i));
        }
        var copy = P3tSave(file);
        using (var saved = PdfDocument.Open(copy))
        {
            Assert.Equal(1, saved.PageCount);
            Assert.Equal("Hallo", P3tText(saved));
        }
        P3tEveryStreamIsAnObjectOfItsOwn(copy);
    }

    // ------------------------------------------------------------ 7.3.7 dictionaries

    /// <summary>
    /// ISO 32000-2, 7.3.7, sentence 6 (writing): a stream is referred to by an indirect reference, also as the value of an entry. The appearance
    /// of a text element is a stream built in memory; in the annotation that shows it, /AP /N names it by reference.
    /// </summary>
    [Fact]
    public void Writer_AStreamMadeInMemory_AsTheValueOfAnEntry_IsWrittenAsAReference()
    {
        var bytes = P3tSave(P3tOnePage(), null, doc =>
            [PageItem.From(doc)[0].WithElements([new TextElement { Rect = new PdfRectangle(72, 600, 300, 630), Text = "Probe", FontSize = 14 }])]);
        using var saved = PdfDocument.Open(bytes);
        var annots = Assert.IsType<PdfArray>(saved.Pages[0].Dictionary.Get(PdfName.Get("Annots")));
        var appearances = Enumerable.Range(0, annots.Count).Select(i => annots.Get(i) as PdfDictionary)
            .Select(a => a?.GetDictionary(PdfName.Get("AP"))).Where(ap => ap is not null).ToList();
        Assert.NotEmpty(appearances);
        foreach (var ap in appearances)
        {
            Assert.IsType<PdfReference>(ap!.GetRaw(PdfName.N));
            Assert.IsType<PdfStream>(ap.Get(PdfName.N));
        }
        P3tEveryStreamIsAnObjectOfItsOwn(bytes);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.7, sentence 6 (reading): a file that writes a stream directly as the value of an entry breaks the rule. Reading takes no
    /// stream as the value, keeps the entries before it and the rest of the file, and does not fail; the copy holds every stream as an object of
    /// its own.
    /// </summary>
    [Fact]
    public void Reader_AStreamWrittenDirectlyAsAValue_IsNoValue_AndTheFileReads()
    {
        var file = P3tOnePage("/X 6 0 R /Nach 5", "/Font", "<< /A 1 /S << /Length 3 >>\nstream\nabc\nendstream /B 2 >>");
        using (var doc = PdfDocument.Open(file))
        {
            Assert.Equal(1, doc.PageCount);
            Assert.Equal("Hallo", P3tText(doc));
            Assert.Equal(5, doc.Catalog!.GetInteger(PdfName.Get("Nach")));
            var holder = doc.Catalog!.Get(PdfName.Get("X")).AsDictionary()!;
            Assert.Equal(1, holder.GetInteger(PdfName.Get("A")));
            Assert.IsNotType<PdfStream>(holder.Get(PdfName.Get("S")));
        }
        var copy = P3tSave(file);
        using (var saved = PdfDocument.Open(copy))
            Assert.Equal("Hallo", P3tText(saved));
        P3tEveryStreamIsAnObjectOfItsOwn(copy);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.7, sentences 1 to 4: an entry is a pair of a key and a value, and the key is a name written directly. A reference where a
    /// key belongs is no key: reading passes over it together with the value after it — whatever kind that value is — and keeps the entries
    /// around it, as they stand; nothing inside that value becomes an entry of the dictionary.
    /// </summary>
    [Theory]
    [InlineData("7")]
    [InlineData("(Text)")]
    [InlineData("9 0 R")]
    [InlineData("[1 /N 2]")]
    [InlineData("<< /K 1 >>")]
    public void Reader_AReferenceWhereAKeyBelongs_IsPassedOverWithItsValue_TheEntriesAroundItStay(string value)
    {
        var file = P3tOnePage("/X 6 0 R", "/Font", $"<< /A 1 7 0 R {value} /B 2 >>", "<< /Z 9 >>");
        using var doc = PdfDocument.Open(file);
        var dict = Assert.IsType<PdfDictionary>(doc.GetObject(6));
        Assert.Equal(["A", "B"], dict.Entries.Select(e => e.Key.Value).Order());
        Assert.Equal(1, dict.GetInteger(PdfName.Get("A")));
        Assert.Equal(2, dict.GetInteger(PdfName.Get("B")));
    }

    /// <summary>
    /// ISO 32000-2, 7.3.7, sentence 13 with its correction: one key stands once in a dictionary — also where a file writes it a second time in
    /// another spelling (a character as #-escape: /K#65y is /Key). A foreign dictionary with the key twice is read with one entry, the last value
    /// (sonderregeln.md, S-A A68), and the copy writes that one entry once.
    /// </summary>
    [Theory]
    [InlineData("/Key 1 /Key 2")]
    [InlineData("/Key 1 /K#65y 2")]
    [InlineData("/K#65y 1 /Key 2")]
    public void Foreign_ADictionaryWithAKeyTwice_IsReadWithTheLast_AndWrittenWithItOnce(string twice)
    {
        var file = P3tOnePage("/X 6 0 R", "/Font", $"<< {twice} /Andere 3 >>");
        using (var doc = PdfDocument.Open(file))
        {
            var read = Assert.IsType<PdfDictionary>(doc.GetObject(6));
            Assert.Equal(2, read.Count);
            Assert.Equal(2, read.GetInteger(PdfName.Get("Key")));
        }
        var copy = P3tSave(file, new PdfSaveOptions { ObjectStreams = false });
        var text = P3tLatin1(copy);
        Assert.Single(Regex.Matches(text, @"/Key\b"));
        Assert.DoesNotContain("/K#", text);
        using var saved = PdfDocument.Open(copy);
        var written = saved.Catalog!.GetDictionary(PdfName.Get("X"))!;
        Assert.Equal(2, written.Count);
        Assert.Equal(2, written.GetInteger(PdfName.Get("Key")));
        Assert.Equal(3, written.GetInteger(PdfName.Get("Andere")));
    }

    /// <summary>
    /// ISO 32000-2, 7.3.7, sentences 20 to 28 (reading, the condition holds: a /Type entry with a value that is not the right one): where the kind
    /// of a dictionary is given by its place, the /Type entry only documents it. The catalogue named by the trailer is read as the catalogue
    /// whatever its /Type says (another name, a string, the name of another kind) — its pages and text read as usual; the copy writes the value
    /// that belongs there.
    /// </summary>
    [Theory]
    [InlineData("/Katalog")]
    [InlineData("(Catalog)")]
    [InlineData("/Pages")]
    public void Reader_ACatalogueWithAWrongType_IsReadByItsPlace_AndWrittenWithTheRightOne(string type)
    {
        var file = Encoding.Latin1.GetBytes(P3tLatin1(P3tOnePage()).Replace("<< /Type /Catalog ", $"<< /Type {type} "));
        using (var doc = PdfDocument.Open(file))
        {
            Assert.Equal(1, doc.PageCount);
            Assert.Equal("Hallo", P3tText(doc));
        }
        using var saved = PdfDocument.Open(P3tSave(file));
        Assert.Equal("Catalog", Assert.IsType<PdfName>(saved.Catalog!.GetRaw(PdfName.Type)).Value);
        Assert.Equal("Hallo", P3tText(saved));
    }

    /// <summary>
    /// ISO 32000-2, 7.3.7, sentences 24 to 26 (reading, the example the norm gives): the value of an entry of a page's font resources is a font,
    /// so its /Type entry only documents it — a font whose /Type is another name draws the same glyphs at the same places as with /Type /Font.
    /// </summary>
    [Fact]
    public void Reader_AFontWithAWrongType_DrawsAsTheFontItIsByItsPlace()
    {
        static List<(string, float, float, float)> Glyphs(byte[] file)
        {
            using var doc = PdfDocument.Open(file);
            return [.. PageInterpreter.Build(doc, doc.Pages[0]).Text.Select(t => (t.Text, t.X0, t.Y0, t.Size))];
        }
        var right = Glyphs(P3tOnePage());
        Assert.Equal("Hallo", string.Concat(right.Select(g => g.Item1)));
        Assert.Equal(right, Glyphs(P3tOnePage(fontType: "/Schrift")));
    }

    /// <summary>
    /// ISO 32000-2, 7.3.7, sentences 20 to 28 (a foreign part): the /Type of a dictionary in private data names a kind the norm does not define and
    /// nobody registered. PDF-Knead does not know the private data of other programs and passes them on: the dictionary in the page-piece
    /// dictionary of a page comes into the copy with its /Type and its values as they were.
    /// </summary>
    [Fact]
    public void Foreign_APrivateDictionaryWithAnUnregisteredType_IsPassedOnAsItIs()
    {
        var file = Encoding.Latin1.GetBytes(P3tLatin1(P3tOnePage("", "/Font", "<< /Type /EigenerTyp /Wert 1 /Text (Probe) >>"))
            .Replace("/Contents 4 0 R >>", "/Contents 4 0 R /LastModified (D:20261212090000Z) /PieceInfo << /Probe << /LastModified (D:20261212090000Z) /Private 6 0 R >> >> >>"));
        using var saved = PdfDocument.Open(P3tSave(file));
        var piece = saved.Pages[0].Dictionary.GetDictionary(PdfName.Get("PieceInfo"))!.GetDictionary(PdfName.Get("Probe"))!;
        var privateData = piece.GetDictionary(PdfName.Get("Private"))!;
        Assert.Equal(3, privateData.Count);
        Assert.Equal("EigenerTyp", privateData.GetName(PdfName.Type)?.Value);
        Assert.Equal(1, privateData.GetInteger(PdfName.Get("Wert")));
        Assert.Equal("Probe", privateData.GetString(PdfName.Get("Text"))?.ToText());
    }

    // ------------------------------------------------------------ 7.3.8 streams

    /// <summary>
    /// ISO 32000-2, 7.3.8.1, sentences 6 to 10 (a foreign part): after „stream“ comes CR LF or LF, never CR alone. A file that writes CR alone,
    /// or spaces before the LF, is read with the data its /Length names, and the copy frames the same data as the norm asks — „stream“ and LF,
    /// /Length equal to the data, an end of line before „endstream“.
    /// </summary>
    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    [InlineData("\r")]
    [InlineData("  \n")]
    public void Foreign_TheEndOfLineAfterStream_IsReadAndWrittenAsAsked(string endOfLine)
    {
        var file = P3tOnePage("/S 6 0 R", "/Font", $"<< /Length 6 >>\nstream{endOfLine}abcdef\nendstream");
        using (var doc = PdfDocument.Open(file))
            Assert.Equal("abcdef"u8.ToArray(), doc.GetStreamData(doc.Catalog!.GetStream(PdfName.Get("S"))!));
        var copy = P3tSave(file);
        using var saved = PdfDocument.Open(copy);
        var stream = saved.Catalog!.GetStream(PdfName.Get("S"))!;
        Assert.Equal("abcdef"u8.ToArray(), saved.GetStreamData(stream));
        P3tFramedAsAsked(copy, stream);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.8.1, sentence 14 (writing, the way of the PDF/A copy): bytes in an external file — named by /F with /FFilter and
    /// /FDecodeParms — make the bytes between „stream“ and „endstream“ meaningless. PDF-Knead shows the bytes in the stream (sonderregeln.md,
    /// S-A A66); the PDF/A copy takes the reference to the outside away, so that what is shown is what the norm reads: no stream of the copy
    /// names an external file, and the page shows the same text from its content and from a form it draws.
    /// </summary>
    [Fact]
    public void Writer_PdfA_TakesTheExternalFileAway_TheBytesInTheStreamStay()
    {
        const string content = "BT /F1 12 Tf 20 20 Td (Im Strom) Tj ET /Fm0 Do", form = "BT /F1 12 Tf 20 60 Td (In der Form) Tj ET";
        var file = DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Font << /F1 5 0 R >> /XObject << /Fm0 6 0 R >> >> /Contents 4 0 R >>",
            $"<< /F (extern-inhalt.txt) /FFilter /FlateDecode /FDecodeParms << /Predictor 12 >> /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Type /XObject /Subtype /Form /BBox [0 0 200 200] /Resources << /Font << /F1 5 0 R >> >> /F (extern-form.txt) /FFilter /FlateDecode /Length {form.Length} >>\nstream\n{form}\nendstream");
        using (var original = PdfDocument.Open(file))
            Assert.Equal("Im StromIn der Form", P3tText(original));
        using var saved = PdfDocument.Open(P3tSave(file, new PdfSaveOptions { PdfA = PdfAConformance.A2b }));
        for (var n = 1; n <= saved.HighestObjectNumber; n++)
            if (saved.GetObject(n) is PdfStream stream)
                foreach (var key in new[] { "F", "FFilter", "FDecodeParms" })
                    Assert.Null(stream.Dictionary.GetRaw(PdfName.Get(key)));
        var text = P3tText(saved);
        Assert.Contains("Im Strom", text);
        Assert.Contains("In der Form", text);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.8.1, sentences 15 to 17 (reading, through the document): the filter entries of a stream say whether and how its data are
    /// decoded before use. No filter: the data as stored; one filter; two filters in the order of the array, each with its parameters (null for
    /// one without); a chain ending in an image format: decoded up to it, the data then still in that format, which the result names.
    /// </summary>
    [Fact]
    public void Reader_TheFilterEntries_DecideHowTheDocumentDecodesAStream()
    {
        var rows = Flate.Encode([0, (byte)'A', (byte)'B', (byte)'C', 0, (byte)'D', (byte)'E', (byte)'F']);
        var file = P3tOnePage("/S1 6 0 R /S2 7 0 R /S3 8 0 R /S4 9 0 R", "/Font",
            "<< /Length 5 >>\nstream\nDaten\nendstream",
            "<< /Filter /ASCIIHexDecode /Length 11 >>\nstream\n446174656E>\nendstream",
            $"<< /Filter [/ASCIIHexDecode /FlateDecode] /DecodeParms [null << /Predictor 12 /Columns 3 >>] /Length {rows.Length * 2 + 1} >>\nstream\n{Convert.ToHexString(rows)}>\nendstream",
            "<< /Filter [/ASCIIHexDecode /DCTDecode] /Length 9 >>\nstream\nFFD8FFD9>\nendstream");
        using var doc = PdfDocument.Open(file);
        StreamFilters.DecodeResult Decoded(string key) => doc.DecodeStream(doc.Catalog!.GetStream(PdfName.Get(key))!);
        Assert.Equal("Daten"u8.ToArray(), Decoded("S1").Data);
        Assert.Equal("Daten"u8.ToArray(), Decoded("S2").Data);
        Assert.Equal("ABCDEF"u8.ToArray(), Decoded("S3").Data);
        var image = Decoded("S4");
        Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, image.Data);
        Assert.Equal("DCTDecode", image.ImageFilter?.Value);
        Assert.All(new[] { "S1", "S2", "S3", "S4" }, key => Assert.False(Decoded(key).Truncated));
    }

    /// <summary>
    /// ISO 32000-2, 7.3.8.2, sentences 1 to 3 (a foreign part): every stream dictionary has /Length, the number of the (encoded) bytes of the data.
    /// A file whose /Length is too large, too small, missing, negative, a reference into the void or no number is read up to „endstream“
    /// (sonderregeln.md, S-A A02); the copy writes /Length as a direct integer equal to the bytes it writes, and the data decode as before —
    /// for a stream without a filter and for one with Flate.
    /// </summary>
    [Theory]
    [InlineData("/Length 999", false)]
    [InlineData("/Length 3", false)]
    [InlineData("", false)]
    [InlineData("/Length -5", false)]
    [InlineData("/Length 90 0 R", false)]
    [InlineData("/Length (zehn)", false)]
    [InlineData("/Length 3", true)]
    [InlineData("", true)]
    public void Foreign_AWrongOrMissingLength_IsWrittenAsTheBytesOfTheData(string length, bool flate)
    {
        var plain = "abcdefghij Daten im Strom"u8.ToArray();
        var data = flate ? Flate.Encode(plain) : plain;
        var file = P3tOnePage("/S 6 0 R", "/Font", $"<< {(flate ? "/Filter /FlateDecode " : "")}{length} >>\nstream\n{P3tLatin1(data)}\nendstream");
        using (var doc = PdfDocument.Open(file))
            Assert.Equal(plain, doc.GetStreamData(doc.Catalog!.GetStream(PdfName.Get("S"))!));
        var copy = P3tSave(file);
        using var saved = PdfDocument.Open(copy);
        var stream = saved.Catalog!.GetStream(PdfName.Get("S"))!;
        Assert.Equal(plain, saved.GetStreamData(stream));
        P3tFramedAsAsked(copy, stream);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.8.2, sentences 4, 5 (with its correction: the end marker of an encoding counts to the encoded data) and 9 (a foreign part):
    /// a stream holds no more than its data, but for one end of line before „endstream“. Spare white space before „endstream“ is no data: the copy
    /// writes exactly the bytes /Length names. Bytes behind the end marker of a filter (ASCIIHex, Flate after its check sum) decode to nothing; the
    /// data decode as before, and the bytes stay as stored — nothing a save cannot restore goes, removing them is sanitising (decision of
    /// 19.11.2026, docs/FEHLERGEDAECHTNIS.md, No. 963; <see cref="Flate.Checked"/>).
    /// </summary>
    [Theory]
    [InlineData("white space")]
    [InlineData("behind ASCIIHex")]
    [InlineData("behind Flate")]
    public void Foreign_TooMuchDataInAStream_IsWrittenAsDecided(string kind)
    {
        var plain = "abcdef"u8.ToArray();
        var (dict, stored) = kind switch
        {
            "white space" => ("/Length 6", "abcdef\r\n\r\n  "),
            "behind ASCIIHex" => ("/Filter /ASCIIHexDecode /Length 23", "616263646566>4142434445"),
            _ => ($"/Filter /FlateDecode /Length {Flate.Encode(plain).Length + 6}", P3tLatin1(Flate.Encode(plain)) + "ZUSATZ"),
        };
        var file = P3tOnePage("/S 6 0 R", "/Font", $"<< {dict} >>\nstream\n{stored}\nendstream");
        byte[] asRead;
        using (var doc = PdfDocument.Open(file))
        {
            var stream = doc.Catalog!.GetStream(PdfName.Get("S"))!;
            Assert.Equal(plain, doc.GetStreamData(stream));
            asRead = P3tStoredBytes(file, stream);
        }
        var copy = P3tSave(file);
        using var saved = PdfDocument.Open(copy);
        var written = saved.Catalog!.GetStream(PdfName.Get("S"))!;
        Assert.Equal(plain, saved.GetStreamData(written));
        P3tFramedAsAsked(copy, written);
        Assert.Equal(kind == "white space" ? plain : asRead, P3tStoredBytes(copy, written));
    }

    /// <summary>
    /// ISO 32000-2, 7.3.8.2, Table 5, /Filter (sentences 14T to 17T; the note against the same filter twice is informative) — a foreign part: a
    /// stream packed twice with Flate. The plain save passes the chain on as it is, in its order, and the data decode as before. A save that
    /// compresses repacks a stream only where that makes it smaller: then the chain is replaced and no filter stands twice; where it would not
    /// (both layers packed well already), the stream goes on as it is.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Foreign_TheSameFilterTwice_PassedOnOrRepackedOnce(bool compress, bool packedWell)
    {
        static byte[] Zlib(byte[] data, System.IO.Compression.CompressionLevel level)
        {
            using var packed = new MemoryStream();
            using (var z = new System.IO.Compression.ZLibStream(packed, level, leaveOpen: true)) z.Write(data);
            return packed.ToArray();
        }
        var plain = Encoding.ASCII.GetBytes(string.Join(" ", Enumerable.Range(0, 900)));
        var level = packedWell ? System.IO.Compression.CompressionLevel.Optimal : System.IO.Compression.CompressionLevel.NoCompression;
        var twice = Zlib(Zlib(plain, level), level);
        var file = P3tOnePage("/S 6 0 R", "/Font", $"<< /Filter [/FlateDecode /FlateDecode] /Length {twice.Length} >>\nstream\n{P3tLatin1(twice)}\nendstream");
        using (var doc = PdfDocument.Open(file))
            Assert.Equal(plain, doc.GetStreamData(doc.Catalog!.GetStream(PdfName.Get("S"))!));
        var options = compress ? new PdfSaveOptions { Compression = CompressionSettings.For(CompressionPreset.Lossless) } : new PdfSaveOptions();
        var copy = P3tSave(file, options);
        using var saved = PdfDocument.Open(copy);
        var stream = saved.Catalog!.GetStream(PdfName.Get("S"))!;
        Assert.Equal(plain, saved.GetStreamData(stream));
        var chain = StreamFilters.Chain(stream.Dictionary).Select(f => f.Name).ToList();
        if (compress && !packedWell)
        {
            Assert.True(stream.DataLength < twice.Length);
            Assert.Equal(chain.Distinct(), chain);
        }
        else
        {
            Assert.Equal(["FlateDecode", "FlateDecode"], chain);
            Assert.Equal(twice, P3tStoredBytes(copy, stream));
        }
    }

    // ------------------------------------------------------------ 7.3.10 indirect objects

    /// <summary>
    /// A file of catalogue (1), page tree (2), page (3), an object stream (4) holding <paramref name="contained"/> and a cross-reference stream.
    /// The catalogue names the first contained object as /X with generation <paramref name="generation"/> and the second as /Y. With
    /// <paramref name="keywords"/> each definition in the stream is written as „n 0 obj … endobj“; the offset in the header points at its
    /// object number, or with <paramref name="offsetAtValue"/> at its value.
    /// </summary>
    private static byte[] P3tObjectStreamFile((int Number, string Value)[] contained, bool keywords, bool offsetAtValue, int generation)
    {
        var output = new MemoryStream();
        void Text(string s) => output.Write(Encoding.Latin1.GetBytes(s));
        var offsets = new Dictionary<int, long>();
        void Obj(int number, string body)
        {
            offsets[number] = output.Position;
            Text($"{number} 0 obj\n{body}\nendobj\n");
        }
        Text("%PDF-1.7\n%\xE2\xE3\xCF\xD3\n");
        Obj(1, $"<< /Type /Catalog /Pages 2 0 R /X {contained[0].Number} {generation} R /Y {contained[1].Number} 0 R >>");
        Obj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Obj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>");
        var header = new StringBuilder();
        var body = new StringBuilder();
        foreach (var (number, value) in contained)
        {
            var head = keywords ? $"{number} 0 obj\n" : "";
            header.Append($"{number} {body.Length + (offsetAtValue ? head.Length : 0)} ");
            body.Append(head).Append(value).Append(keywords ? "\nendobj\n" : "\n");
        }
        var data = header + body.ToString();
        Obj(4, $"<< /Type /ObjStm /N {contained.Length} /First {header.Length} /Length {data.Length} >>\nstream\n{data}\nendstream");
        var xref = contained.Max(c => c.Number) + 1;
        offsets[xref] = output.Position;
        var rows = new List<byte>();
        void Row(byte type, long field2, int field3) => rows.AddRange([type, (byte)(field2 >> 24), (byte)(field2 >> 16), (byte)(field2 >> 8), (byte)field2, (byte)field3]);
        for (var n = 0; n <= xref; n++)
        {
            var index = Array.FindIndex(contained, c => c.Number == n);
            if (index >= 0) Row(2, 4, index);
            else if (offsets.TryGetValue(n, out var at)) Row(1, at, 0);
            else Row(0, 0, n == 0 ? 255 : 0);
        }
        Text($"{xref} 0 obj\n<< /Type /XRef /Size {xref + 1} /W [1 4 1] /Root 1 0 R /Length {rows.Count} >>\nstream\n");
        output.Write(rows.ToArray());
        Text($"\nendstream\nendobj\nstartxref\n{offsets[xref]}\n%%EOF\n");
        return output.ToArray();
    }

    /// <summary>
    /// ISO 32000-2, 7.3.10, sentences 17 and 18 (reading): an object in an object stream is defined without „obj“ and „endobj“. A file that
    /// writes them around each definition breaks the rule; reading takes the object as its definition holds it (sonderregeln.md, S-A A294) —
    /// it does not hand out the object number as the object. That holds where the offsets point at the object numbers and where they point
    /// at the values.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reader_ObjectsOfAnObjectStreamWithObjAndEndobj_AreReadAsTheirDefinitionHoldsThem(bool offsetAtValue)
    {
        using var doc = PdfDocument.Open(P3tObjectStreamFile([(5, "<< /A 1 >>"), (6, "<< /B 2 >>")], keywords: true, offsetAtValue, generation: 0));
        Assert.Equal(1, doc.PageCount);
        Assert.Equal(1, doc.Catalog!.GetDictionary(PdfName.Get("X"))?.GetInteger(PdfName.Get("A")));
        Assert.Equal(2, doc.Catalog!.GetDictionary(PdfName.Get("Y"))?.GetInteger(PdfName.Get("B")));
    }

    /// <summary>
    /// ISO 32000-2, 7.3.10, sentences 17 and 18 (reading): an object in an object stream has generation 0, and a reference names it with 0. A
    /// reference with another generation still finds it, as widely used readers do (sonderregeln.md, S-A A65).
    /// </summary>
    [Fact]
    public void Reader_AReferenceWithAnotherGeneration_FindsTheObjectInAnObjectStream()
    {
        using var doc = PdfDocument.Open(P3tObjectStreamFile([(5, "<< /A 1 >>"), (6, "<< /B 2 >>")], keywords: false, offsetAtValue: false, generation: 1));
        Assert.Equal(1, doc.Catalog!.GetDictionary(PdfName.Get("X"))?.GetInteger(PdfName.Get("A")));
        Assert.Equal(2, doc.Catalog!.GetDictionary(PdfName.Get("Y"))?.GetInteger(PdfName.Get("B")));
    }

    /// <summary>
    /// ISO 32000-2, 7.3.10, sentence 21 (writing, the condition holds: values given indirectly): a value may stand directly or as a reference with
    /// the same meaning — also over a chain of objects that are only a reference each. A file whose page, catalogue entry and stream length are
    /// reached over such chains keeps that meaning in the copy, written with or without object streams.
    /// </summary>
    [Theory]
    [InlineData("1.4")]
    [InlineData("1.7")]
    public void Writer_ValuesReachedOverAChainOfReferences_KeepTheirMeaning(string version)
    {
        const string content = "BT /F1 24 Tf 72 700 Td (Hallo) Tj ET";
        var file = DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R /MarkInfo 7 0 R >>",
            "<< /Type /Pages /Kids [6 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
            "<< /Length 10 0 R >>\nstream\n" + content + "\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "3 0 R",
            "8 0 R",
            "9 0 R",
            "<< /Marked true >>",
            "11 0 R",
            $"{content.Length}");
        using (var doc = PdfDocument.Open(file))
        {
            Assert.Equal(1, doc.PageCount);
            Assert.Equal("Hallo", P3tText(doc));
            Assert.Equal(true, doc.Catalog!.GetDictionary(PdfName.Get("MarkInfo"))?.GetBoolean(PdfName.Get("Marked")));
        }
        using var saved = PdfDocument.Open(P3tSave(file, new PdfSaveOptions { Version = version }));
        Assert.Equal(1, saved.PageCount);
        Assert.Equal(400, saved.Pages[0].MediaBox.Height, 3);
        Assert.Equal("Hallo", P3tText(saved));
        Assert.Equal(true, saved.Catalog!.GetDictionary(PdfName.Get("MarkInfo"))?.GetBoolean(PdfName.Get("Marked")));
    }
}
