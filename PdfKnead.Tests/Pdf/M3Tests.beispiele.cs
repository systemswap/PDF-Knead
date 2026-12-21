using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.IO;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Parsing;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M3: the examples of ISO 32000-2, 7.5 and Annex F that count as test cases. Each test rebuilds the layout of its
/// example — object numbers, sections and subsections, generations, the chain of free entries, field widths and references — with contents
/// of its own and the offsets the file really has, and checks that PDF-Knead reads the file as the clause explains the example and, where
/// the example shows what a writer produces, that PDF-Knead writes it the same way.
/// </summary>
public sealed partial class M3NormTests
{
    /// <summary>A file identifier of 16 bytes for the trailers of the files below.</summary>
    private const string ExId = "0F1E2D3C4B5A69788796A5B4C3D2E1F0";

    /// <summary>A second file identifier, for the changing part of an updated file.</summary>
    private const string ExIdChanged = "00112233445566778899AABBCCDDEEFF";

    /// <summary>Header line and binary comment of the files below.</summary>
    private static string ExHeader(string version) => $"%PDF-{version}\n%\xE2\xE3\xCF\xD3\n";

    /// <summary>
    /// One entry of a classic cross-reference table: ten digits, a space, five digits of the generation, a space, „n“ or „f“ and the
    /// end-of-line sequence SP LF — 20 bytes (ISO 32000-2, 7.5.4).
    /// </summary>
    private static string ExEntry(long field1, int generation, char kind) =>
        string.Create(CultureInfo.InvariantCulture, $"{field1:D10} {generation:D5} {kind} \n");

    /// <summary>A subsection of a classic table: the line „first count“ with one space between the numbers, then the entries.</summary>
    private static string ExRun(int first, params string[] entries) =>
        string.Create(CultureInfo.InvariantCulture, $"{first} {entries.Length}\n") + string.Concat(entries);

    /// <summary>Parses one object written as text.</summary>
    private static PdfObject ExParse(string text)
    {
        using var source = PdfSource.FromBytes(Encoding.Latin1.GetBytes(text));
        return new PdfParser(new PdfLexer(source)).ParseObject();
    }

    /// <summary>The text of /Contents of the annotation at <paramref name="index"/> in /Annots of the page.</summary>
    private static string ExNote(PdfPage page, int index) =>
        page.Dictionary.GetArray(PdfName.Get("Annots"))!.Get(index).AsDictionary()!.GetString(PdfName.Contents)!.ToText();

    /// <summary>A file put together by hand: text written in order, the offset of every object and of named places recorded.</summary>
    private sealed class ExFile
    {
        private readonly StringBuilder _text = new();

        /// <summary>Offset of each object by number (of the copy written last under that number).</summary>
        public Dictionary<int, long> At { get; } = [];

        /// <summary>Offsets of named places.</summary>
        public Dictionary<string, long> Marks { get; } = [];

        /// <summary>The offset the next byte gets.</summary>
        public long Position => _text.Length;

        /// <summary>The file as text, one character per byte.</summary>
        public string Content => _text.ToString();

        /// <summary>The file.</summary>
        public byte[] Bytes => Encoding.Latin1.GetBytes(_text.ToString());

        /// <summary>Appends text, one character per byte.</summary>
        public void Text(string text) => _text.Append(text);

        /// <summary>Records the current offset under a name.</summary>
        public void Mark(string name) => Marks[name] = _text.Length;

        /// <summary>Appends an indirect object.</summary>
        public void Obj(int number, string body, int generation = 0)
        {
            At[number] = _text.Length;
            _text.Append(CultureInfo.InvariantCulture, $"{number} {generation} obj\n{body}\nendobj\n");
        }

        /// <summary>Appends a stream object with a direct /Length after the given entries.</summary>
        public void Stream(int number, string dictionary, string data, int generation = 0) =>
            Obj(number, string.Create(CultureInfo.InvariantCulture, $"<< {dictionary} /Length {data.Length} >>\nstream\n{data}\nendstream"), generation);

        /// <summary>Appends a classic section — „xref“, the subsections, the trailer — with startxref naming it and %%EOF.</summary>
        /// <returns>The offset of „xref“.</returns>
        public long Section(string subsections, string trailer)
        {
            var at = Position;
            _text.Append(CultureInfo.InvariantCulture, $"xref\n{subsections}trailer\n{trailer}\nstartxref\n{at}\n%%EOF\n");
            return at;
        }
    }

    /// <summary>
    /// Builds a file twice, the second time with the offsets of the first, for a file that names places lying after the naming; the
    /// numbers for such places are written ten digits wide, so that both builds have the same layout.
    /// </summary>
    private static ExFile ExTwice(Func<ExFile?, ExFile> build)
    {
        var first = build(null);
        var second = build(first);
        Assert.Equal(first.Content.Length, second.Content.Length);
        Assert.Equal(first.At, second.At);
        Assert.Equal(first.Marks, second.Marks);
        return second;
    }

    // ------------------------------------------------------------ 7.5.4 cross-reference table

    /// <summary>
    /// ISO 32000-2, 7.5.4, Beispiel 1: the line „28 5“ opens a subsection of five entries, for the objects 28 to 32. A file of the objects 1
    /// to 27 gets an update whose section holds the changed page (subsection „3 1“) and the subsection „28 5“ with five new notes: each of the
    /// five entries leads to its object at the offset it names, there is no entry for 33, and the page shows the five notes, nothing rebuilt.
    /// PDF-Knead's own update, adding five objects to the same file, numbers them 28 to 32 and writes them as the one subsection „28 5“ with
    /// five entries of 20 bytes.
    /// </summary>
    [Fact]
    public void XRefTable_ExampleOfTheStandard1_SubsectionOfFiveObjectsFrom28To32()
    {
        static string Note(int n) => $"<< /Type /Annot /Subtype /Text /Rect [{10 * (n - 27)} 10 {10 * (n - 27) + 8} 18] /Contents (Notiz {n}) >>";
        var f = new ExFile();
        f.Text(ExHeader("1.7"));
        f.Obj(1, "<< /Type /Catalog /Pages 2 0 R >>");
        f.Obj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        f.Obj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>");
        for (var n = 4; n <= 27; n++) f.Obj(n, $"(Fuellobjekt {n})");
        var main = f.Section(ExRun(0, [ExEntry(0, 65535, 'f'), .. Enumerable.Range(1, 27).Select(n => ExEntry(f.At[n], 0, 'n'))]),
            "<< /Size 28 /Root 1 0 R >>");
        var original = f.Bytes;

        f.Obj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [28 0 R 29 0 R 30 0 R 31 0 R 32 0 R] >>");
        for (var n = 28; n <= 32; n++) f.Obj(n, Note(n));
        var section = f.Section(ExRun(3, ExEntry(f.At[3], 0, 'n')) + ExRun(28, [.. Enumerable.Range(28, 5).Select(n => ExEntry(f.At[n], 0, 'n'))]),
            $"<< /Size 33 /Root 1 0 R /Prev {main} >>");
        var bytes = f.Bytes;
        Assert.Matches(@"^xref\n3 1\n\d{10} 00000 n \n28 5\n(\d{10} 00000 n \n){5}trailer\n", f.Content[(int)section..]);

        using (var source = PdfSource.FromBytes(bytes))
        {
            var table = XRefReader.Read(source, 0);
            for (var n = 28; n <= 32; n++) Assert.Equal(new XRefEntry(XRefEntryType.InFile, f.At[n], 0), table.Entries[n]);
            Assert.False(table.Entries.ContainsKey(33));
        }
        using (var doc = PdfDocument.Open(bytes))
        {
            Assert.Equal(Enumerable.Range(28, 5).Select(n => $"Notiz {n}"), Enumerable.Range(0, 5).Select(i => ExNote(doc.Pages[0], i)));
            Assert.False(doc.WasRepaired);
        }

        using var opened = PdfDocument.Open(original);
        var update = new IncrementalUpdate(opened);
        var added = Enumerable.Range(28, 5).Select(n => update.Add(ExParse(Note(n)))).ToList();
        Assert.Equal(Enumerable.Range(28, 5), added.Select(r => r.Id.Number));
        using var output = new MemoryStream();
        update.WriteTo(output);
        var appended = Encoding.Latin1.GetString(output.ToArray()[original.Length..]);
        Assert.Matches(@"\nxref\n28 5\n(\d{10} 00000 n\r\n){5}trailer\n", appended);
        using var after = PdfDocument.Open(output.ToArray());
        for (var n = 28; n <= 32; n++) Assert.Equal($"Notiz {n}", after.GetObject(n).AsDictionary()!.GetString(PdfName.Contents)!.ToText());
        Assert.False(after.WasRepaired);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.4, Beispiel 2 as corrected (the subsection line with one space between its numbers): a section of one subsection with
    /// six entries — objects 1, 2, 4 and 5 in use, 0 and 3 free; object 0 heads the list of free entries and names 3, object 3 names 0 again
    /// and carries generation 7, the one its number gets when it is used next. The bytes of the deleted object stay in the file under its
    /// old generation. PDF-Knead reads 1, 2, 4 and 5 where their entries say, takes object 3 as deleted — null, a reference to it as well,
    /// although its bytes are in the file — and rebuilds nothing. An update that uses number 3 again with generation 7 makes it an object
    /// again, a reference „3 7 R“ finds it. PDF-Knead's own update takes no number from the list of free entries (it never needs generation 7):
    /// its first new object is 6.
    /// </summary>
    [Fact]
    public void XRefTable_ExampleOfTheStandard2_DeletedObjectFreeWithTheNextGeneration()
    {
        var f = new ExFile();
        f.Text(ExHeader("1.7"));
        f.Obj(1, "<< /Type /Catalog /Pages 2 0 R /Alt 3 0 R >>");
        f.Obj(2, "<< /Type /Pages /Kids [4 0 R] /Count 1 >>");
        f.Obj(3, "(entfernter Inhalt)", generation: 6);
        f.Obj(4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 5 0 R >>");
        f.Stream(5, "", "0 0 m 100 100 l S");
        var main = f.Section(ExRun(0, ExEntry(3, 65535, 'f'), ExEntry(f.At[1], 0, 'n'), ExEntry(f.At[2], 0, 'n'), ExEntry(0, 7, 'f'),
            ExEntry(f.At[4], 0, 'n'), ExEntry(f.At[5], 0, 'n')), "<< /Size 6 /Root 1 0 R >>");
        var original = f.Bytes;
        Assert.Matches(@"^xref\n0 6\n0000000003 65535 f \n\d{10} 00000 n \n\d{10} 00000 n \n0000000000 00007 f \n(\d{10} 00000 n \n){2}trailer",
            f.Content[(int)main..]);

        using (var source = PdfSource.FromBytes(original))
        {
            var table = XRefReader.Read(source, 0);
            foreach (var n in new[] { 1, 2, 4, 5 }) Assert.Equal(new XRefEntry(XRefEntryType.InFile, f.At[n], 0), table.Entries[n]);
            Assert.True(table.IsFree(0));
            Assert.True(table.IsFree(3));
        }
        using (var doc = PdfDocument.Open(original))
        {
            Assert.IsType<PdfNull>(doc.GetObject(3));
            Assert.IsType<PdfNull>(doc.Catalog!.Get(PdfName.Get("Alt")));
            Assert.Equal(1, doc.PageCount);
            Assert.Equal("0 0 m 100 100 l S"u8.ToArray(), doc.GetStreamData((PdfStream)doc.Pages[0].Dictionary.Get(PdfName.Contents)));
            Assert.False(doc.WasRepaired);

            var update = new IncrementalUpdate(doc);
            Assert.Equal(new PdfObjectId(6, 0), update.Add(new PdfDictionary()).Id);
        }

        f.Obj(1, "<< /Type /Catalog /Pages 2 0 R /Neu 3 7 R >>");
        f.Obj(3, "(wieder angelegt)", generation: 7);
        f.Section(ExRun(1, ExEntry(f.At[1], 0, 'n')) + ExRun(3, ExEntry(f.At[3], 7, 'n')), $"<< /Size 6 /Root 1 0 R /Prev {main} >>");
        using var reused = PdfDocument.Open(f.Bytes);
        Assert.Equal("wieder angelegt", Assert.IsType<PdfString>(reused.Catalog!.Get(PdfName.Get("Neu"))).ToText());
        using (var source = PdfSource.FromBytes(f.Bytes))
            Assert.Equal(new XRefEntry(XRefEntryType.InFile, f.At[3], 7), XRefReader.Read(source, 0).Entries[3]);
        Assert.False(reused.WasRepaired);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.4, Beispiel 3 as corrected (the subsection lines and the first entry with single spaces): the section of an update
    /// with four subsections and five entries — object 0 free, object 3 in use, objects 23 and 24 in use where 23 carries generation 2
    /// because it was used again after being deleted, and object 30 in use. The original section lists 23 as free with the next generation 2;
    /// its old bytes stay in the file. PDF-Knead finds each of the five entries, reads the new page 3, the object 23 under generation 2 (a
    /// reference „23 2 R“ leads to it), the new 24 and 30; the original part alone still has 23 deleted. PDF-Knead's own update replacing the
    /// same objects writes the same subsections „3 1“, „23 2“ and „30 1“ with 23 under its generation 2 — without the subsection for object 0,
    /// which an update section need not have.
    /// </summary>
    [Fact]
    public void XRefTable_ExampleOfTheStandard3_UpdateWithFourSubsections()
    {
        var f = new ExFile();
        f.Text(ExHeader("1.7"));
        f.Obj(1, "<< /Type /Catalog /Pages 2 0 R >>");
        f.Obj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        f.Obj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>");
        for (var n = 4; n <= 29; n++)
        {
            if (n == 23) f.Obj(23, "(zweimal entfernt)", generation: 1);
            else f.Obj(n, n == 24 ? "(vierundzwanzig, erste Fassung)" : $"(Fuellobjekt {n})");
        }
        var main = f.Section(ExRun(0, [ExEntry(23, 65535, 'f'), .. Enumerable.Range(1, 29).Select(n => n == 23 ? ExEntry(0, 2, 'f') : ExEntry(f.At[n], 0, 'n'))]),
            "<< /Size 30 /Root 1 0 R >>");
        var original = f.Bytes;

        f.Obj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Annots [23 2 R 30 0 R] >>");
        f.Obj(23, "<< /Type /Annot /Subtype /Text /Rect [10 10 30 30] /Contents (Notiz unter Nummer 23) >>", generation: 2);
        f.Obj(24, "(vierundzwanzig, zweite Fassung)");
        f.Obj(30, "<< /Type /Annot /Subtype /Text /Rect [40 10 60 30] /Contents (Notiz unter Nummer 30) >>");
        var section = f.Section(ExRun(0, ExEntry(0, 65535, 'f')) + ExRun(3, ExEntry(f.At[3], 0, 'n'))
            + ExRun(23, ExEntry(f.At[23], 2, 'n'), ExEntry(f.At[24], 0, 'n')) + ExRun(30, ExEntry(f.At[30], 0, 'n')),
            $"<< /Size 31 /Root 1 0 R /Prev {main} >>");
        var bytes = f.Bytes;
        Assert.Matches(@"^xref\n0 1\n0000000000 65535 f \n3 1\n\d{10} 00000 n \n23 2\n\d{10} 00002 n \n\d{10} 00000 n \n30 1\n\d{10} 00000 n \ntrailer\n",
            f.Content[(int)section..]);

        using (var source = PdfSource.FromBytes(bytes))
        {
            var table = XRefReader.Read(source, 0);
            Assert.True(table.IsFree(0));
            Assert.Equal(new XRefEntry(XRefEntryType.InFile, f.At[3], 0), table.Entries[3]);
            Assert.Equal(new XRefEntry(XRefEntryType.InFile, f.At[23], 2), table.Entries[23]);
            Assert.Equal(new XRefEntry(XRefEntryType.InFile, f.At[24], 0), table.Entries[24]);
            Assert.Equal(new XRefEntry(XRefEntryType.InFile, f.At[30], 0), table.Entries[30]);
        }
        using (var before = PdfDocument.Open(original))
        {
            Assert.IsType<PdfNull>(before.GetObject(23));
            Assert.Equal("vierundzwanzig, erste Fassung", Assert.IsType<PdfString>(before.GetObject(24)).ToText());
        }
        using var doc = PdfDocument.Open(bytes);
        Assert.Equal(300, doc.Pages[0].MediaBox.Width);
        Assert.Equal(new PdfObjectId(23, 2), Assert.IsType<PdfReference>(doc.Pages[0].Dictionary.GetArray(PdfName.Get("Annots"))![0]).Id);
        Assert.Equal("Notiz unter Nummer 23", ExNote(doc.Pages[0], 0));
        Assert.Equal("Notiz unter Nummer 30", ExNote(doc.Pages[0], 1));
        Assert.Equal("vierundzwanzig, zweite Fassung", Assert.IsType<PdfString>(doc.GetObject(24)).ToText());
        Assert.False(doc.WasRepaired);

        var update = new IncrementalUpdate(doc);
        var page = new PdfDictionary();
        foreach (var (key, value) in doc.Pages[0].Dictionary.Entries) page.Set(key, value);
        page.Set(PdfName.Get("MediaBox"), ExParse("[0 0 400 400]"));
        update.Replace(doc.Pages[0].Id!.Value, page);
        var annots = doc.Pages[0].Dictionary.GetArray(PdfName.Get("Annots"))!;
        foreach (var (index, text) in new[] { (0, "dritte Fassung von 23"), (1, "zweite Fassung von 30") })
        {
            var note = new PdfDictionary();
            foreach (var (key, value) in annots.Get(index).AsDictionary()!.Entries) note.Set(key, value);
            note.Set(PdfName.Contents, new PdfString(Encoding.Latin1.GetBytes(text)));
            update.Replace(((PdfReference)annots[index]).Id, note);
        }
        update.Replace(new PdfObjectId(24, 0), new PdfString("vierundzwanzig, dritte Fassung"u8.ToArray()));
        using var output = new MemoryStream();
        update.WriteTo(output);
        var appended = Encoding.Latin1.GetString(output.ToArray()[bytes.Length..]);
        Assert.Matches(@"\nxref\n3 1\n\d{10} 00000 n\r\n23 2\n\d{10} 00002 n\r\n\d{10} 00000 n\r\n30 1\n\d{10} 00000 n\r\ntrailer\n", appended);
        Assert.Contains("\n23 2 obj\n", appended);
        using var after = PdfDocument.Open(output.ToArray());
        Assert.Equal(400, after.Pages[0].MediaBox.Width);
        Assert.Equal("dritte Fassung von 23", ExNote(after.Pages[0], 0));
        Assert.Equal("zweite Fassung von 30", ExNote(after.Pages[0], 1));
        Assert.False(after.WasRepaired);
    }

    // ------------------------------------------------------------ 7.5.5 file trailer

    /// <summary>
    /// ISO 32000-2, 7.5.5, Beispiel: the trailer of a file never updated — no /Prev —, with /Size 22, /Root 2 0 R, /Info 1 0 R and an /ID of
    /// two equal strings of 16 bytes, laid out over several lines as in the example, then startxref with the offset of the only section and
    /// %%EOF. PDF-Knead reads the file from that last section: /Size 22 as a direct integer, object 2 as the catalogue, object 1 as the
    /// information dictionary, both identifier strings, no older section, nothing rebuilt. A file PDF-Knead writes anew is such a file as
    /// well: one section, a trailer without /Prev, with /Size one above the highest object number, /Root as a reference and an /ID of two
    /// strings of at least 16 bytes.
    /// </summary>
    [Fact]
    public void Trailer_ExampleOfTheStandard_FileNeverUpdated()
    {
        var f = new ExFile();
        f.Text(ExHeader("1.7"));
        f.Obj(1, "<< /Title (Nie aktualisiert) /Producer (Handarbeit) >>");
        f.Obj(2, "<< /Type /Catalog /Pages 3 0 R >>");
        f.Obj(3, "<< /Type /Pages /Kids [4 0 R] /Count 1 >>");
        f.Obj(4, "<< /Type /Page /Parent 3 0 R /MediaBox [0 0 200 200] >>");
        for (var n = 5; n <= 21; n++) f.Obj(n, $"(Fuellobjekt {n})");
        var xref = f.Section(ExRun(0, [ExEntry(0, 65535, 'f'), .. Enumerable.Range(1, 21).Select(n => ExEntry(f.At[n], 0, 'n'))]),
            $"   <</Size 22\n     /Root 2 0 R\n     /Info 1 0 R\n     /ID [<{ExId}>\n        <{ExId}>\n        ]\n   >>");
        var bytes = f.Bytes;

        using var doc = PdfDocument.Open(bytes);
        Assert.False(doc.WasRepaired);
        Assert.Equal(xref, doc.NewestXRefSection);
        Assert.False(doc.NewestTrailer!.ContainsKey(PdfName.Prev));
        Assert.Equal(22, Assert.IsType<PdfInteger>(doc.Trailer.GetRaw(PdfName.Size)).Value);
        Assert.Equal(2, Assert.IsType<PdfReference>(doc.Trailer.GetRaw(PdfName.Root)).Id.Number);
        Assert.True(doc.Catalog!.IsType(PdfName.Catalog));
        Assert.Equal(1, Assert.IsType<PdfReference>(doc.Trailer.GetRaw(PdfName.Info)).Id.Number);
        Assert.Equal("Nie aktualisiert", doc.Info.Title);
        var id = Assert.IsType<PdfArray>(doc.Trailer.GetRaw(PdfName.ID));
        Assert.Equal(2, id.Count);
        var expected = Convert.FromHexString(ExId);
        Assert.All(id, s => Assert.Equal(expected, Assert.IsType<PdfString>(s).Bytes));
        Assert.Equal(1, doc.PageCount);

        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { Version = "1.4" });
        var written = Encoding.Latin1.GetString(output.ToArray());
        Assert.Single(Regex.Matches(written, @"(?m)^xref$"));
        Assert.Single(Regex.Matches(written, "startxref"));
        Assert.EndsWith("%%EOF\n", written);
        using var saved = PdfDocument.Open(output.ToArray());
        Assert.False(saved.WasRepaired);
        Assert.False(saved.Trailer.ContainsKey(PdfName.Prev));
        Assert.Equal(saved.HighestObjectNumber + 1, Assert.IsType<PdfInteger>(saved.Trailer.GetRaw(PdfName.Size)).Value);
        Assert.IsType<PdfReference>(saved.Trailer.GetRaw(PdfName.Root));
        var savedId = Assert.IsType<PdfArray>(saved.Trailer.GetRaw(PdfName.ID));
        Assert.Equal(2, savedId.Count);
        Assert.All(savedId, s => Assert.True(Assert.IsType<PdfString>(s).Bytes.Length >= 16));
    }

    // ------------------------------------------------------------ 7.5.6 incremental updates

    /// <summary>
    /// ISO 32000-2, 7.5.6, Beispiel: several copies of one object after a text annotation was changed and the file saved twice — each update
    /// writes the annotation anew under the same object number and generation (4 0), its section has an entry for it at the new copy, its
    /// trailer names the section before with /Prev and ends with its own %%EOF, and the bytes before stay as they were. The updates are
    /// written by PDF-Knead; read back, the newest copy counts (the second update's text), the file as it was after the first update shows
    /// that update's text, the original its own.
    /// </summary>
    [Fact]
    public void IncrementalUpdate_ExampleOfTheStandard_SeveralCopiesOfOneObject()
    {
        var f = new ExFile();
        f.Text(ExHeader("1.7"));
        f.Obj(1, "<< /Type /Catalog /Pages 2 0 R >>");
        f.Obj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        f.Obj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [4 0 R] >>");
        f.Obj(4, "<< /Type /Annot /Subtype /Text /Rect [20 150 40 170] /Contents (Fassung 1) >>");
        f.Section(ExRun(0, [ExEntry(0, 65535, 'f'), .. Enumerable.Range(1, 4).Select(n => ExEntry(f.At[n], 0, 'n'))]), "<< /Size 5 /Root 1 0 R >>");
        var original = f.Bytes;

        static byte[] Changed(byte[] file, string contents)
        {
            using var doc = PdfDocument.Open(file);
            var note = new PdfDictionary();
            foreach (var (key, value) in doc.GetObject(4).AsDictionary()!.Entries) note.Set(key, value);
            note.Set(PdfName.Contents, new PdfString(Encoding.Latin1.GetBytes(contents)));
            var update = new IncrementalUpdate(doc);
            update.Replace(new PdfObjectId(4, 0), note);
            using var output = new MemoryStream();
            update.WriteTo(output);
            return output.ToArray();
        }
        var once = Changed(original, "Fassung 2");
        var twice = Changed(once, "Fassung 3");
        Assert.Equal(original, once[..original.Length]);
        Assert.Equal(once, twice[..once.Length]);

        var text = Encoding.Latin1.GetString(twice);
        var copies = Regex.Matches(text, @"(?m)^4 0 obj\n").Select(m => (long)m.Index).ToList();
        Assert.Equal(3, copies.Count);
        var listed = Regex.Matches(text, @"xref\n4 1\n(\d{10}) 00000 n").Select(m => long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(copies.Skip(1), listed);
        Assert.Equal(3, Regex.Matches(text, "%%EOF").Count);
        using (var source = PdfSource.FromBytes(twice))
            Assert.Equal(new XRefEntry(XRefEntryType.InFile, copies[2], 0), XRefReader.Read(source, 0).Entries[4]);

        static (string Note, long? Prev, long? Section) Read(byte[] file)
        {
            using var doc = PdfDocument.Open(file);
            Assert.False(doc.WasRepaired);
            return (ExNote(doc.Pages[0], 0), doc.NewestTrailer!.GetInteger(PdfName.Prev), doc.NewestXRefSection);
        }
        var (first, _, firstSection) = Read(original);
        var (second, secondPrev, secondSection) = Read(once);
        var (third, thirdPrev, _) = Read(twice);
        Assert.Equal(["Fassung 1", "Fassung 2", "Fassung 3"], new[] { first, second, third });
        Assert.Equal(firstSection, secondPrev);
        Assert.Equal(secondSection, thirdPrev);
    }

    // ------------------------------------------------------------ 7.5.7 object streams

    /// <summary>The three objects of the examples 3 and 4 of 7.5.7 — two fonts and a font descriptor — with values of their own.</summary>
    private static readonly Dictionary<int, string> ExFontObjects = new()
    {
        [11] = "<< /Type /Font /Subtype /TrueType /BaseFont /Probeschrift /FirstChar 32 /LastChar 32 /Widths [278] /FontDescriptor 12 0 R >>",
        [12] = "<< /Type /FontDescriptor /FontName /Probeschrift /Flags 32 /FontBBox [0 -210 1000 880] /ItalicAngle 0 /Ascent 880 /Descent -210 "
               + "/CapHeight 700 /StemV 80 /FontFile2 22 0 R >>",
        [13] = "<< /Type /Font /Subtype /Type0 /BaseFont /Probeschrift /Encoding /Identity-H /DescendantFonts [14 0 R] /ToUnicode 10 0 R >>",
    };

    /// <summary>
    /// The file of 7.5.7, example 3 (PDF 1.4, objects 1 to 31, the fonts 11 and 13 and the descriptor 12 as ordinary objects, a table „0 32“)
    /// or of example 4 (PDF 1.5, the same three objects in object stream 15 at index 0, 1 and 2, a cross-reference stream 99 with /W [1 2 2]
    /// and /Filter /ASCIIHexDecode, a type 1 entry for the object stream). Example 4 gives the stream /Index [0 32] and /Size 32 and so no
    /// entry for the stream 99 itself, which 7.5.8.3 asks for, and a /Size below its number (Table 17): here it has /Index [0 32 99 1] and
    /// /Size 100.
    /// </summary>
    private static ExFile ExFontsFile(bool objectStream)
    {
        var f = new ExFile();
        f.Text(ExHeader(objectStream ? "1.5" : "1.4"));
        const string cmap = "/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CMapName /Probe-UCS def\n/CMapType 2 def\n"
                            + "1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n1 beginbfchar\n<0001> <0050>\nendbfchar\nendcmap\n"
                            + "CMapName currentdict /CMap defineresource pop\nend\nend";
        for (var n = 1; n <= 31; n++)
        {
            if (objectStream && n is >= 11 and <= 13) continue;
            switch (n)
            {
                case 1: f.Obj(1, "<< /Type /Catalog /Pages 2 0 R >>"); break;
                case 2: f.Obj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"); break;
                case 3: f.Obj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Font << /F1 11 0 R /F2 13 0 R >> >> /Contents 4 0 R >>"); break;
                case 4: f.Stream(4, "", "BT /F1 12 Tf 20 100 Td ( ) Tj /F2 12 Tf 20 80 Td <0001> Tj ET"); break;
                case 10: f.Stream(10, "", cmap); break;
                case 14:
                    f.Obj(14, "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /Probeschrift "
                              + "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor 12 0 R /DW 500 >>");
                    break;
                case 15 when objectStream:
                    var bodies = new[] { ExFontObjects[11], ExFontObjects[12], ExFontObjects[13] };
                    var header = $"11 0 12 {bodies[0].Length + 1} 13 {bodies[0].Length + bodies[1].Length + 2}";
                    f.Stream(15, $"/Type /ObjStm /N 3 /First {header.Length + 1}", header + "\n" + string.Join("\n", bodies));
                    break;
                case 22: f.Stream(22, "/Length1 19", "keine echte Schrift"); break;
                default: f.Obj(n, ExFontObjects.TryGetValue(n, out var font) ? font : $"(Fuellobjekt {n})"); break;
            }
        }
        f.Mark("section");
        if (!objectStream)
        {
            f.Section(ExRun(0, [ExEntry(0, 65535, 'f'), .. Enumerable.Range(1, 31).Select(n => ExEntry(f.At[n], 0, 'n'))]), "<< /Size 32 /Root 1 0 R >>");
            return f;
        }
        var at = f.Position;
        var rows = new StringBuilder();
        for (var n = 0; n <= 31; n++)
            rows.Append(n switch
            {
                0 => "00 0000 FFFF\n",
                >= 11 and <= 13 => string.Create(CultureInfo.InvariantCulture, $"02 000F {n - 11:X4}\n"),
                _ => string.Create(CultureInfo.InvariantCulture, $"01 {f.At[n]:X4} 0000\n"),
            });
        rows.Append(CultureInfo.InvariantCulture, $"01 {at:X4} 0000\n");
        f.Stream(99, "/Type /XRef /Index [0 32 99 1] /W [1 2 2] /Filter /ASCIIHexDecode /Size 100 /Root 1 0 R", rows.ToString());
        f.Text($"startxref\n{at}\n%%EOF\n");
        return f;
    }

    /// <summary>
    /// ISO 32000-2, 7.5.7, Beispiel 3 und Beispiel 4 (example 4 as corrected: its text names the three fields of the entries — type 2, the
    /// object stream 15, the index 0, 1 and 2): the same three objects — a TrueType font (11) naming its descriptor 12, the descriptor naming
    /// the font program 22, a Type0 font (13) naming its ToUnicode stream 10 — once as ordinary objects of a PDF 1.4 file with a table from 0
    /// with 32 entries, once in the object stream 15 of a PDF 1.5 file (/N 3, /First after the line of numbers and offsets) with a
    /// cross-reference stream 99 whose entries for 11, 12 and 13 are of type 2 — stream 15, index 0, 1 and 2 — and that for 15 itself of
    /// type 1. PDF-Knead reads the same objects from both files, with the same values and references. Written as PDF 1.5, the 1.4 file gets
    /// the two fonts and the descriptor as compressed objects of an object stream that has an entry of type 1 itself; written as PDF 1.4,
    /// the 1.5 file holds them as ordinary objects again, without object streams. The example's cross-reference stream has no entry for
    /// itself: the file here gives it one (see <see cref="ExFontsFile"/>).
    /// </summary>
    [Fact]
    public void ObjectStream_ExamplesOfTheStandard3And4_SameObjectsInATableAndInAStream()
    {
        var plain = ExFontsFile(objectStream: false);
        var packed = ExFontsFile(objectStream: true);
        Assert.Matches(@"^xref\n0 32\n0000000000 65535 f \n", plain.Content[(int)plain.Marks["section"]..]);
        Assert.Contains("/Type /ObjStm /N 3 /First ", packed.Content);
        Assert.Contains("\nstream\n11 0 12 ", packed.Content);
        using (var source = PdfSource.FromBytes(plain.Bytes))
        {
            var table = XRefReader.Read(source, 0);
            for (var n = 11; n <= 13; n++) Assert.Equal(new XRefEntry(XRefEntryType.InFile, plain.At[n], 0), table.Entries[n]);
        }
        using (var source = PdfSource.FromBytes(packed.Bytes))
        {
            var table = XRefReader.Read(source, 0);
            for (var n = 11; n <= 13; n++) Assert.Equal(new XRefEntry(XRefEntryType.Compressed, 15, n - 11), table.Entries[n]);
            Assert.Equal(new XRefEntry(XRefEntryType.InFile, packed.At[15], 0), table.Entries[15]);
            Assert.Equal(new XRefEntry(XRefEntryType.InFile, packed.At[99], 0), table.Entries[99]);
            Assert.True(table.IsFree(0));
        }

        using var doc14 = PdfDocument.Open(plain.Bytes);
        using var doc15 = PdfDocument.Open(packed.Bytes);
        foreach (var doc in new[] { doc14, doc15 })
        {
            var fonts = doc.Pages[0].Resources!.GetDictionary(PdfName.Get("Font"))!;
            Assert.Equal(11, Assert.IsType<PdfReference>(fonts.GetRaw(PdfName.Get("F1"))).Id.Number);
            Assert.Equal(13, Assert.IsType<PdfReference>(fonts.GetRaw(PdfName.Get("F2"))).Id.Number);
            var trueType = doc.GetObject(11).AsDictionary()!;
            Assert.Equal("TrueType", trueType.GetName(PdfName.Get("Subtype"))!.Value);
            Assert.Equal(12, Assert.IsType<PdfReference>(trueType.GetRaw(PdfName.Get("FontDescriptor"))).Id.Number);
            var descriptor = doc.GetObject(12).AsDictionary()!;
            Assert.Equal(880, descriptor.GetNumber(PdfName.Get("Ascent")));
            Assert.Equal(22, Assert.IsType<PdfReference>(descriptor.GetRaw(PdfName.Get("FontFile2"))).Id.Number);
            Assert.IsType<PdfStream>(descriptor.Get(PdfName.Get("FontFile2")));
            var type0 = doc.GetObject(13).AsDictionary()!;
            Assert.Equal("Type0", type0.GetName(PdfName.Get("Subtype"))!.Value);
            Assert.Equal(10, Assert.IsType<PdfReference>(type0.GetRaw(PdfName.Get("ToUnicode"))).Id.Number);
            Assert.IsType<PdfStream>(type0.Get(PdfName.Get("ToUnicode")));
            Assert.False(doc.WasRepaired);
        }
        for (var n = 11; n <= 13; n++)
        {
            using var a = new MemoryStream();
            using var b = new MemoryStream();
            PdfSerializer.Write(doc14.GetObject(n), a);
            PdfSerializer.Write(doc15.GetObject(n), b);
            Assert.Equal(a.ToArray(), b.ToArray());
        }

        // written as PDF 1.5: the fonts and the descriptor go into an object stream
        using (var output = new MemoryStream())
        {
            PdfWriter.Write(doc14, PageItem.From(doc14), output, new PdfSaveOptions { Version = "1.5" });
            using var saved = PdfDocument.Open(output.ToArray());
            Assert.True(saved.NewestXRefIsStream);
            var fonts = saved.Pages[0].Resources!.GetDictionary(PdfName.Get("Font"))!;
            var f1 = Assert.IsType<PdfReference>(fonts.GetRaw(PdfName.Get("F1"))).Id.Number;
            var f2 = Assert.IsType<PdfReference>(fonts.GetRaw(PdfName.Get("F2"))).Id.Number;
            var descriptor = Assert.IsType<PdfReference>(saved.GetObject(f1).AsDictionary()!.GetRaw(PdfName.Get("FontDescriptor"))).Id.Number;
            Assert.Equal(880, saved.GetObject(descriptor).AsDictionary()!.GetNumber(PdfName.Get("Ascent")));
            using var source = PdfSource.FromBytes(output.ToArray());
            var table = XRefReader.Read(source, 0);
            foreach (var n in new[] { f1, descriptor, f2 })
            {
                Assert.Equal(XRefEntryType.Compressed, table.Entries[n].Type);
                var stream = (int)table.Entries[n].Offset;
                Assert.Equal(XRefEntryType.InFile, table.Entries[stream].Type);
                Assert.True(Assert.IsType<PdfStream>(saved.GetObject(stream)).Dictionary.IsType(PdfName.ObjStm));
            }
        }

        // written as PDF 1.4: ordinary objects again
        using (var output = new MemoryStream())
        {
            PdfWriter.Write(doc15, PageItem.From(doc15), output, new PdfSaveOptions { Version = "1.4" });
            Assert.DoesNotContain("/ObjStm", Encoding.Latin1.GetString(output.ToArray()));
            using var saved = PdfDocument.Open(output.ToArray());
            Assert.False(saved.NewestXRefIsStream);
            var fonts = saved.Pages[0].Resources!.GetDictionary(PdfName.Get("Font"))!;
            using var source = PdfSource.FromBytes(output.ToArray());
            var table = XRefReader.Read(source, 0);
            foreach (var key in new[] { "F1", "F2" })
                Assert.Equal(XRefEntryType.InFile, table.Entries[Assert.IsType<PdfReference>(fonts.GetRaw(PdfName.Get(key))).Id.Number].Type);
            Assert.Equal(880, fonts.GetDictionary(PdfName.Get("F1"))!.GetDictionary(PdfName.Get("FontDescriptor"))!.GetNumber(PdfName.Get("Ascent")));
        }
    }

    // ------------------------------------------------------------ 7.5.8 cross-reference streams

    /// <summary>
    /// ISO 32000-2, 7.5.8.1, Beispiel: a file whose only cross-reference section is the stream object 12 — its dictionary holds the entries of
    /// the trailer (/Size, /Root, here also /Info and /ID), its data the entries of the table —, with objects before it and more objects
    /// after it; startxref gives the offset of object 12, and the file has neither „xref“ nor „trailer“. PDF-Knead takes the trailer from the
    /// stream's dictionary, finds the objects before and after the stream, rebuilds nothing. A file PDF-Knead writes with object streams has
    /// the same form: startxref names a stream object of type XRef with /Size and /Root, and neither keyword stands in it.
    /// </summary>
    [Fact]
    public void XRefStream_ExampleOfTheStandard_InPlaceOfTableAndTrailer()
    {
        var f = ExTwice(before =>
        {
            long Was(int n) => before?.At.GetValueOrDefault(n) ?? 0;
            var g = new ExFile();
            g.Text(ExHeader("1.5"));
            g.Obj(1, "<< /Type /Catalog /Pages 2 0 R /Nachtrag 14 0 R >>");
            g.Obj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
            g.Obj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [13 0 R] >>");
            g.Obj(4, "<< /Title (Querverweisstrom statt Tabelle) >>");
            for (var n = 5; n <= 11; n++) g.Obj(n, $"(Fuellobjekt {n})");
            var at = g.Position;
            var rows = new StringBuilder();
            void Row(int type, long field2, int field3) => rows.Append((char)type).Append((char)(field2 >> 24 & 0xFF)).Append((char)(field2 >> 16 & 0xFF))
                .Append((char)(field2 >> 8 & 0xFF)).Append((char)(field2 & 0xFF)).Append((char)(field3 >> 8 & 0xFF)).Append((char)(field3 & 0xFF));
            Row(0, 0, 65535);
            for (var n = 1; n <= 11; n++) Row(1, g.At[n], 0);
            Row(1, at, 0);
            Row(1, Was(13), 0);
            Row(1, Was(14), 0);
            g.Stream(12, $"/Type /XRef /Size 15 /W [1 4 2] /Root 1 0 R /Info 4 0 R /ID [<{ExId}> <{ExId}>]", rows.ToString());
            g.Obj(13, "<< /Type /Annot /Subtype /Text /Rect [20 150 40 170] /Contents (nach dem Strom) >>");
            g.Obj(14, "(nach dem Querverweisstrom geschrieben)");
            g.Text($"startxref\n{at}\n%%EOF\n");
            return g;
        });
        var text = f.Content;
        Assert.DoesNotMatch(@"(^|\n)xref\s", text);
        Assert.DoesNotContain("trailer", text);
        Assert.EndsWith($"startxref\n{f.At[12]}\n%%EOF\n", text);
        Assert.True(f.At[13] > f.At[12] && f.At[14] > f.At[12]);

        using var doc = PdfDocument.Open(f.Bytes);
        Assert.False(doc.WasRepaired);
        Assert.True(doc.NewestXRefIsStream);
        Assert.Equal(f.At[12], doc.NewestXRefSection);
        Assert.Equal(15, doc.Trailer.GetInteger(PdfName.Size));
        Assert.Equal(1, Assert.IsType<PdfReference>(doc.Trailer.GetRaw(PdfName.Root)).Id.Number);
        Assert.True(doc.Catalog!.IsType(PdfName.Catalog));
        Assert.Equal("Querverweisstrom statt Tabelle", doc.Info.Title);
        Assert.Equal(Convert.FromHexString(ExId), Assert.IsType<PdfString>(doc.Trailer.GetArray(PdfName.ID)!.Get(0)).Bytes);
        Assert.Equal("nach dem Strom", ExNote(doc.Pages[0], 0));
        Assert.Equal("nach dem Querverweisstrom geschrieben", doc.Catalog.GetString(PdfName.Get("Nachtrag"))!.ToText());

        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { Version = "1.5" });
        var written = Encoding.Latin1.GetString(output.ToArray());
        var startxref = long.Parse(Regex.Match(written, @"startxref\n(\d+)\n%%EOF\n$").Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.DoesNotMatch(@"(^|\n)xref\s", written);
        Assert.DoesNotContain("trailer", written);
        using var source = PdfSource.FromBytes(output.ToArray());
        var section = Assert.IsType<PdfStream>(new PdfParser(new PdfLexer(source)).ParseIndirectObject(startxref)!.Value.Value).Dictionary;
        Assert.True(section.IsType(PdfName.XRef));
        Assert.IsType<PdfInteger>(section.GetRaw(PdfName.Size));
        Assert.IsType<PdfReference>(section.GetRaw(PdfName.Root));
    }

    /// <summary>
    /// ISO 32000-2, 7.5.8.2, Table 17 (entry W), Beispiel: /W [1 2 1] — every entry of the cross-reference stream is one byte of type, two
    /// bytes of the second field and one byte of the third, high-order byte first. The stream lists objects 1 to 8: in-use objects at offsets
    /// above 255 (both bytes of field 2 count), object 4 with generation 3 in field 3, objects 6 and 7 of type 2 in object stream 5 at index
    /// 1 and 0, the stream itself; its data are 8 × 4 bytes. PDF-Knead takes every field in its width: each object where its entry says,
    /// „4 3 R“ found, the compressed objects at their index.
    /// </summary>
    [Fact]
    public void XRefStream_ExampleOfTheStandard_FieldWidthsOneTwoOne()
    {
        var f = new ExFile();
        f.Text(ExHeader("1.5"));
        f.Obj(1, $"<< /Type /Catalog /Pages 2 0 R /Probe 4 3 R /Gepackt [6 0 R 7 0 R] /Notiz ({new string('-', 300)}) >>");
        f.Obj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        f.Obj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>");
        f.Obj(4, "(Generation drei)", generation: 3);
        string[] contained = ["(Index null)", "(Index eins)"];
        var header = $"7 0 6 {contained[0].Length + 1}";
        f.Stream(5, $"/Type /ObjStm /N 2 /First {header.Length + 1}", $"{header}\n{contained[0]}\n{contained[1]}");
        var at = f.Position;
        static string Row(int type, long field2, int field3) => $"{(char)type}{(char)(field2 >> 8 & 0xFF)}{(char)(field2 & 0xFF)}{(char)field3}";
        var data = Row(1, f.At[1], 0) + Row(1, f.At[2], 0) + Row(1, f.At[3], 0) + Row(1, f.At[4], 3) + Row(1, f.At[5], 0) + Row(2, 5, 1) + Row(2, 5, 0)
                   + Row(1, at, 0);
        f.Stream(8, "/Type /XRef /Size 9 /Index [1 8] /W [1 2 1] /Root 1 0 R", data);
        f.Text($"startxref\n{at}\n%%EOF\n");
        Assert.True(f.At[4] > 255);

        using (var source = PdfSource.FromBytes(f.Bytes))
        {
            var table = XRefReader.Read(source, 0);
            foreach (var n in new[] { 1, 2, 3, 5, 8 }) Assert.Equal(new XRefEntry(XRefEntryType.InFile, f.At[n], 0), table.Entries[n]);
            Assert.Equal(new XRefEntry(XRefEntryType.InFile, f.At[4], 3), table.Entries[4]);
            Assert.Equal(new XRefEntry(XRefEntryType.Compressed, 5, 1), table.Entries[6]);
            Assert.Equal(new XRefEntry(XRefEntryType.Compressed, 5, 0), table.Entries[7]);
        }
        using var doc = PdfDocument.Open(f.Bytes);
        Assert.False(doc.WasRepaired);
        Assert.Equal("Generation drei", doc.Catalog!.GetString(PdfName.Get("Probe"))!.ToText());
        var packed = doc.Catalog.GetArray(PdfName.Get("Gepackt"))!;
        Assert.Equal("Index eins", Assert.IsType<PdfString>(packed.Get(0)).ToText());
        Assert.Equal("Index null", Assert.IsType<PdfString>(packed.Get(1)).ToText());
        Assert.Equal(8 * (1 + 2 + 1), doc.GetStreamData(Assert.IsType<PdfStream>(doc.GetObject(8))).Length);
        Assert.Equal(1, doc.PageCount);
    }

    /// <summary>
    /// The hybrid-reference file of 7.5.8.4 with values of its own: catalogue 1 (naming the structure tree root 3 0 R), page tree 12, page 13,
    /// objects 14 to 98 and 99 in the body; the main table from 0 with 100 entries — object 0 heading the free list 2 → 3 → … → 11 → 0, all
    /// with generation 65535, 1 and 12 to 99 in use — with /Size 100; then the object stream 2 (/N 8) holding the objects 3 to 10 of the
    /// structure tree, the cross-reference stream 11 (/Index [2 10], /W [1 2 1], /Size 100, /Filter /ASCIIHexDecode, its rows one per line)
    /// with entries for 2 and 11 of type 1 and for 3 to 10 of type 2; last the update section without entries, whose trailer names the main
    /// section (/Prev) and the stream (/XRefStm).
    /// </summary>
    private static (ExFile File, long MainEnd, long Update) ExHybrid()
    {
        var f = new ExFile();
        f.Text(ExHeader("1.5"));
        f.Obj(1, "<< /Type /Catalog /Pages 12 0 R /StructTreeRoot 3 0 R /MarkInfo << /Marked true >> >>");
        f.Obj(12, "<< /Type /Pages /Kids [13 0 R] /Count 1 >>");
        f.Obj(13, "<< /Type /Page /Parent 12 0 R /MediaBox [0 0 200 200] /StructParents 0 /Contents 14 0 R >>");
        f.Stream(14, "", "/Textfeld << /MCID 0 >> BDC 0 0 m 50 50 l S EMC");
        for (var n = 15; n <= 98; n++) f.Obj(n, $"(Fuellobjekt {n})");
        f.Obj(99, "<< /Zweck (letztes Objekt vor der Haupttabelle) >>");
        var entries = Enumerable.Range(0, 100).Select(n => n switch
        {
            0 => ExEntry(2, 65535, 'f'),
            >= 2 and <= 11 => ExEntry(n == 11 ? 0 : n + 1, 65535, 'f'),
            _ => ExEntry(f.At[n], 0, 'n'),
        }).ToArray();
        var main = f.Section(ExRun(0, entries), $"<< /Size 100\n   /Root 1 0 R\n   /ID [<{ExId}> <{ExId}>]\n>>");
        var mainEnd = f.Position;

        string[] contained =
        [
            "<< /Type /StructTreeRoot /K 4 0 R /RoleMap 5 0 R /ClassMap 6 0 R /ParentTree 7 0 R /ParentTreeNextKey 1 >>",
            "<< /Type /StructElem /S /Mappe /P 3 0 R /K 8 0 R >>",
            "<< /Mappe /Div /Blatt /Sect /Textfeld /P >>",
            "<< /Hervorgehoben << /O /Layout /BackgroundColor [1 1 0] >> >>",
            "<< /Nums [0 10 0 R] >>",
            "<< /Type /StructElem /S /Blatt /P 4 0 R /K 9 0 R /C /Hervorgehoben >>",
            "<< /Type /StructElem /S /Textfeld /P 8 0 R /Pg 13 0 R /K 0 >>",
            "[9 0 R]",
        ];
        var header = new StringBuilder();
        var offset = 0;
        for (var i = 0; i < contained.Length; i++)
        {
            header.Append(CultureInfo.InvariantCulture, $"{(i == 0 ? "" : " ")}{3 + i} {offset}");
            offset += contained[i].Length + 1;
        }
        f.Stream(2, $"/Type /ObjStm /N 8 /First {header.Length + 1}", $"{header}\n{string.Concat(contained.Select(c => c + "\n"))}");

        var at = f.Position;
        var rows = string.Create(CultureInfo.InvariantCulture, $"01 {f.At[2]:X4} 00\n")
                   + string.Concat(Enumerable.Range(0, 8).Select(i => string.Create(CultureInfo.InvariantCulture, $"02 0002 {i:X2}\n")))
                   + string.Create(CultureInfo.InvariantCulture, $"01 {at:X4} 00\n");
        f.Stream(11, "/Type /XRef /Index [2 10] /Size 100 /W [1 2 1] /Filter /ASCIIHexDecode", rows);
        var update = f.Section("0 0\n", $"<< /Size 100\n   /Prev {main}\n   /XRefStm {at}\n   /Root 1 0 R\n   /ID [<{ExId}> <{ExIdChanged}>]\n>>");
        return (f, mainEnd, update);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.8.4, Beispiel: a hybrid-reference file (see <see cref="ExHybrid"/>). The search for the structure tree root 3 starts at
    /// the update section, which has no entries. A reader of PDF before 1.5 goes on over /Prev to the main table, where 3 is free — the main
    /// part read alone has no structure tree. PDF-Knead goes on over /XRefStm first: object 3 is compressed, in object stream 2 at index 0,
    /// the free entry of the main table is passed over; the objects 4 to 10 are found the same way, 2 and 11 at their offsets, 1, 12, 13 and
    /// 99 in the main table. The document has its structure tree — root, role map, kids, parent tree —, the stream's hex rows decode to ten
    /// entries of four bytes, and nothing is rebuilt.
    /// </summary>
    [Fact]
    public void HybridFile_ExampleOfTheStandard_XRefStmSearchedBeforeThePreviousSection()
    {
        var (f, mainEnd, update) = ExHybrid();
        var bytes = f.Bytes;
        Assert.StartsWith("xref\n0 0\ntrailer\n", f.Content[(int)update..]);
        Assert.EndsWith($"startxref\n{update}\n%%EOF\n", f.Content);

        using (var older = PdfDocument.Open(bytes[..(int)mainEnd]))
        {
            Assert.False(older.WasRepaired);
            Assert.IsType<PdfNull>(older.GetObject(3));
            Assert.Null(older.Catalog!.GetDictionary(PdfName.Get("StructTreeRoot")));
            Assert.Equal(1, older.PageCount);
        }

        using (var source = PdfSource.FromBytes(bytes))
        {
            var table = XRefReader.Read(source, 0);
            Assert.True(table.IsFree(0));
            Assert.Equal(new XRefEntry(XRefEntryType.InFile, f.At[2], 0), table.Entries[2]);
            for (var n = 3; n <= 10; n++) Assert.Equal(new XRefEntry(XRefEntryType.Compressed, 2, n - 3), table.Entries[n]);
            Assert.Equal(new XRefEntry(XRefEntryType.InFile, f.At[11], 0), table.Entries[11]);
            foreach (var n in new[] { 1, 12, 13, 99 }) Assert.Equal(new XRefEntry(XRefEntryType.InFile, f.At[n], 0), table.Entries[n]);
        }

        using var doc = PdfDocument.Open(bytes);
        Assert.False(doc.WasRepaired);
        Assert.Equal(update, doc.NewestXRefSection);
        var root = doc.Catalog!.GetDictionary(PdfName.Get("StructTreeRoot"))!;
        Assert.True(root.IsType(PdfName.Get("StructTreeRoot")));
        Assert.Equal("Div", root.GetDictionary(PdfName.Get("RoleMap"))!.GetName(PdfName.Get("Mappe"))!.Value);
        Assert.True(root.GetDictionary(PdfName.Get("ClassMap"))!.ContainsKey(PdfName.Get("Hervorgehoben")));
        var top = root.GetDictionary(PdfName.Get("K"))!;
        Assert.Equal("Mappe", top.GetName(PdfName.Get("S"))!.Value);
        var sheet = top.GetDictionary(PdfName.Get("K"))!;
        Assert.Equal("Blatt", sheet.GetName(PdfName.Get("S"))!.Value);
        Assert.Equal("Textfeld", sheet.GetDictionary(PdfName.Get("K"))!.GetName(PdfName.Get("S"))!.Value);
        var parents = root.GetDictionary(PdfName.Get("ParentTree"))!.GetArray(PdfName.Get("Nums"))!;
        Assert.Equal("Textfeld", Assert.IsType<PdfArray>(parents.Get(1)).Get(0).AsDictionary()!.GetName(PdfName.Get("S"))!.Value);
        Assert.Equal(10 * 4, doc.GetStreamData(Assert.IsType<PdfStream>(doc.GetObject(11))).Length);
        Assert.Equal("Fuellobjekt 98", Assert.IsType<PdfString>(doc.GetObject(98)).ToText());
        Assert.Equal(1, doc.PageCount);
    }

    // ------------------------------------------------------------ Annex F linearized PDF

    /// <summary>
    /// The linearized file of F.3.1, examples 1 to 11, part by part, with contents of its own and a document of 20 pages. Second group,
    /// numbered from 1: the pages 2 to 20 each followed by its content (1/2, 3/4 … 37/38, part 7), the font shared by those pages (39, part 8),
    /// the information dictionary 40 with its title 41 and the page tree 42 (part 9); no overflow hint stream (part 10). First group, numbered
    /// on from 43: the linearization parameter dictionary 43 (part 2), the catalogue 44 (part 4), the first page 45 with its content 46, its
    /// font 47 — which the other pages share, so it stands with the first page — and eight notes 48 to 55 (part 6), and the primary hint
    /// stream 56 (part 5, between parts 4 and 6). Part 3, the first-page table, lists 43 to 56 and its trailer has /Size 57, /Prev to the
    /// main table, /Root 44 0 R, /Info and /ID, followed by startxref 0; part 11, the main table, lists 0 to 42 with a trailer of /Size 43
    /// only, and the last startxref names the first-page table. The parameters /L, /H, /O, /E, /N and /T state the file as it is.
    /// </summary>
    /// <remarks>
    /// Corrected after the standard: example 5 as corrected — the dictionary of the hint stream closes before the keyword „stream“. Not
    /// corrected there and laid out right here: in example 2 /O is 5 although the first page is object 45 (example 6), /T (2786) does not lie
    /// in the main table that /Prev of example 3 puts at 52776, /E (437) lies before objects of the first page (1073); in example 3 the
    /// subsection line reads „43 4“ although the section lists 43 to 56 (/Size 57), and its entries have two spaces and a generation of four
    /// digits; in example 11 the line „0  43“ and the entry „0000000000  65535 f“ have two spaces (the entry is 21 bytes long); /N of example 2
    /// is 1 although example 7 shows further pages.
    /// </remarks>
    private static ExFile ExLinearized() => ExTwice(before =>
    {
        long Was(int n) => before?.At.GetValueOrDefault(n) ?? 0;
        long Place(string name) => before?.Marks.GetValueOrDefault(name) ?? 0;
        var f = new ExFile();
        // part 1: header with the binary comment
        f.Text(ExHeader("2.0"));
        // part 2: linearization parameter dictionary
        f.Obj(43, string.Create(CultureInfo.InvariantCulture,
            $"<< /Linearized 1.0 /L {Place("end"):D10} /H [{Was(56):D10} {Place("hint end") - Was(56):D10}] /O 45 "
            + $"/E {Place("first page end"):D10} /N 20 /T {Place("main entries"):D10} >>"));
        // part 3: first-page cross-reference table and trailer
        f.Mark("first-page table");
        f.Text("xref\n43 14\n");
        for (var n = 43; n <= 56; n++) f.Text(ExEntry(Was(n), 0, 'n'));
        f.Text(string.Create(CultureInfo.InvariantCulture,
            $"trailer\n<< /Size 57 /Prev {Place("main table"):D10} /Root 44 0 R /Info 40 0 R /ID [<{ExId}> <{ExId}>] >>\nstartxref\n0\n%%EOF\n"));
        // part 4: catalogue
        f.Obj(44, "<< /Type /Catalog /Pages 42 0 R >>");
        // part 5: primary hint stream (its tables are of no use to PDF-Knead)
        const string pageOffsets = "SEITENTABELLE-0123456789", sharedObjects = "GETEILT-ABCDEF";
        f.Stream(56, $"/S {pageOffsets.Length}", pageOffsets + sharedObjects);
        f.Mark("hint end");
        // part 6: first-page section
        f.Obj(45, "<< /Type /Page /Parent 42 0 R /MediaBox [0 0 300 400] /Resources << /Font << /F1 47 0 R >> >> /Contents 46 0 R "
                  + $"/Annots [{string.Join(" ", Enumerable.Range(48, 8).Select(n => $"{n} 0 R"))}] >>");
        f.Stream(46, "", "BT /F1 12 Tf 20 360 Td (Seite 1) Tj ET");
        f.Obj(47, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        for (var n = 48; n <= 55; n++) f.Obj(n, $"<< /Type /Annot /Subtype /Text /Rect [{30 * (n - 48)} 10 {30 * (n - 48) + 20} 30] /Contents (Notiz {n - 47}) >>");
        f.Mark("first page end");
        // part 7: remaining pages, each followed by its nonshared objects
        for (var page = 2; page <= 20; page++)
        {
            var number = 2 * page - 3;
            f.Obj(number, $"<< /Type /Page /Parent 42 0 R /MediaBox [0 0 300 400] /Resources << /Font << /F1 47 0 R /F2 39 0 R >> >> /Contents {number + 1} 0 R >>");
            f.Stream(number + 1, "", $"BT /F2 12 Tf 20 360 Td (Seite {page}) Tj ET");
        }
        // part 8: shared objects for all pages except the first
        f.Obj(39, "<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>");
        // part 9: objects not associated with pages
        f.Obj(40, "<< /Title 41 0 R /Producer (Handarbeit) >>");
        f.Obj(41, "(Linearisierte Probe)");
        f.Obj(42, $"<< /Type /Pages /Kids [45 0 R {string.Join(" ", Enumerable.Range(2, 19).Select(p => $"{2 * p - 3} 0 R"))}] /Count 20 >>");
        // part 10: no overflow hint stream
        // part 11: main cross-reference table and trailer
        f.Mark("main table");
        f.Text("xref\n0 43\n");
        f.Mark("main entries");
        f.Text(ExEntry(0, 65535, 'f'));
        for (var n = 1; n <= 42; n++) f.Text(ExEntry(Was(n), 0, 'n'));
        f.Text(string.Create(CultureInfo.InvariantCulture, $"trailer\n<< /Size 43 >>\nstartxref\n{f.Marks["first-page table"]}\n%%EOF\n"));
        f.Mark("end");
        return f;
    });

    /// <summary>
    /// ISO 32000-2, F.3.1, Beispiel 1 bis Beispiel 11: the linearized file of the examples, built as a whole (<see cref="ExLinearized"/>), each
    /// part checked as PDF-Knead reads it — as an ordinary file, without using the linearization (it writes no linearized files and reads
    /// them so, decided for T3). Part 1: header of version 2.0 with four bytes of 128 or more on the second line. Part 2: object 43 comes
    /// first, within the first 1 024 bytes, nothing refers to it; read as a dictionary, its /Linearized 1.0 is a real and /L, /H, /O, /E, /N
    /// and /T state the file. Part 3: the entries 43 to 56 lead to their objects, its trailer is the newest one (/Size 57, /Prev to the main
    /// table, /Root 44 0 R), its startxref 0 is never followed. Part 4: object 44 is the catalogue. Part 5: object 56 is a stream with /S
    /// and its data, referred to by nothing. Part 6: object 45 is the first page, with its content 46, font 47 and the eight notes. Part 7: the
    /// pages 2 to 20 are the objects 1, 3 … 37 in the order of the page tree. Part 8: the font 39 serves every page but the first. Part 9: the
    /// information dictionary 40 with the title 41. Part 10: none, /H has two numbers. Part 11: the main table from 0 with 43 entries, its
    /// trailer of /Size only, the last startxref naming the first-page table. 20 pages, nothing rebuilt. Example 5 is built as corrected;
    /// the faults no correction removes (/O, /T, /E and /N of example 2, the subsection lines and entries of examples 3 and 11) are laid out
    /// right, as the remarks of <see cref="ExLinearized"/> list them.
    /// </summary>
    [Fact]
    public void Linearized_ExamplesOfTheStandard_EveryPartOfTheFileReadAsAnOrdinaryFile()
    {
        var f = ExLinearized();
        var bytes = f.Bytes;
        var text = f.Content;
        using var doc = PdfDocument.Open(bytes);
        Assert.False(doc.WasRepaired);
        Assert.Equal(20, doc.PageCount);

        // part 1
        Assert.StartsWith("%PDF-2.0\n%", text);
        Assert.All(bytes[10..14], b => Assert.True(b >= 128));
        Assert.Equal("2.0", doc.HeaderVersion.Text);

        // part 2
        Assert.Equal(f.At.Values.Min(), f.At[43]);
        Assert.True(text.IndexOf("endobj", (int)f.At[43], StringComparison.Ordinal) < 1024);
        Assert.DoesNotContain("43 0 R", text);
        var parameters = doc.GetObject(43).AsDictionary()!;
        Assert.IsType<PdfReal>(parameters.GetRaw(PdfName.Get("Linearized")));
        Assert.Equal(1.0, parameters.GetNumber(PdfName.Get("Linearized")));
        Assert.Equal(bytes.Length, parameters.GetInteger(PdfName.Get("L")));
        var hint = parameters.GetArray(PdfName.Get("H"))!;
        Assert.Equal(2, hint.Count);
        Assert.Equal(f.At[56], hint.GetNumber(0));
        Assert.Equal(f.Marks["hint end"] - f.At[56], hint.GetNumber(1));
        Assert.Equal(doc.Pages[0].Id!.Value.Number, parameters.GetInteger(PdfName.Get("O")));
        Assert.Equal(f.Marks["first page end"], parameters.GetInteger(PdfName.Get("E")));
        Assert.Equal(doc.PageCount, parameters.GetInteger(PdfName.Get("N")));
        Assert.Equal(f.Marks["main entries"], parameters.GetInteger(PdfName.Get("T")));

        // part 3
        using (var source = PdfSource.FromBytes(bytes))
        {
            var table = XRefReader.Read(source, 0);
            for (var n = 43; n <= 56; n++) Assert.Equal(new XRefEntry(XRefEntryType.InFile, f.At[n], 0), table.Entries[n]);
            for (var n = 1; n <= 42; n++) Assert.Equal(new XRefEntry(XRefEntryType.InFile, f.At[n], 0), table.Entries[n]);
            Assert.True(table.IsFree(0));
        }
        Assert.Equal(f.Marks["first-page table"], doc.NewestXRefSection);
        Assert.Equal(57, doc.NewestTrailer!.GetInteger(PdfName.Size));
        Assert.Equal(f.Marks["main table"], doc.NewestTrailer.GetInteger(PdfName.Prev));
        Assert.Contains("\nstartxref\n0\n%%EOF\n", text[(int)f.Marks["first-page table"]..(int)f.At[44]]);

        // part 4
        Assert.Equal(44, Assert.IsType<PdfReference>(doc.Trailer.GetRaw(PdfName.Root)).Id.Number);
        Assert.True(doc.Catalog!.IsType(PdfName.Catalog));
        Assert.Equal(42, Assert.IsType<PdfReference>(doc.Catalog.GetRaw(PdfName.Get("Pages"))).Id.Number);

        // part 5
        var hintStream = Assert.IsType<PdfStream>(doc.GetObject(56));
        Assert.Equal("SEITENTABELLE-0123456789".Length, hintStream.Dictionary.GetInteger(PdfName.Get("S")));
        Assert.Equal("SEITENTABELLE-0123456789GETEILT-ABCDEF"u8.ToArray(), doc.GetStreamData(hintStream));
        Assert.DoesNotContain("56 0 R", text);
        Assert.Matches(@"^56 0 obj\n<< [^\n]*>>\nstream\n", text[(int)f.At[56]..]);

        // part 6
        var first = doc.Pages[0];
        Assert.Equal(45, first.Id!.Value.Number);
        Assert.Equal(46, Assert.IsType<PdfReference>(first.Dictionary.GetRaw(PdfName.Contents)).Id.Number);
        Assert.Equal(47, Assert.IsType<PdfReference>(first.Resources!.GetDictionary(PdfName.Get("Font"))!.GetRaw(PdfName.Get("F1"))).Id.Number);
        Assert.Equal(Enumerable.Range(1, 8).Select(i => $"Notiz {i}"), Enumerable.Range(0, 8).Select(i => ExNote(first, i)));
        Assert.True(f.Marks["first page end"] > f.At[55] && f.Marks["first page end"] == f.At[1]);

        // parts 7 and 8
        Assert.Equal(new[] { 45 }.Concat(Enumerable.Range(2, 19).Select(p => 2 * p - 3)), doc.Pages.Select(p => p.Id!.Value.Number));
        Assert.False(first.Resources!.GetDictionary(PdfName.Get("Font"))!.ContainsKey(PdfName.Get("F2")));
        for (var i = 1; i < doc.PageCount; i++)
        {
            var fonts = doc.Pages[i].Resources!.GetDictionary(PdfName.Get("Font"))!;
            Assert.Equal(39, Assert.IsType<PdfReference>(fonts.GetRaw(PdfName.Get("F2"))).Id.Number);
            Assert.Equal(47, Assert.IsType<PdfReference>(fonts.GetRaw(PdfName.Get("F1"))).Id.Number);
            Assert.Equal(Encoding.Latin1.GetBytes($"BT /F2 12 Tf 20 360 Td (Seite {i + 1}) Tj ET"),
                doc.GetStreamData((PdfStream)doc.Pages[i].Dictionary.Get(PdfName.Contents)));
        }
        Assert.Equal("Courier", doc.GetObject(39).AsDictionary()!.GetName(PdfName.Get("BaseFont"))!.Value);

        // part 9
        Assert.Equal(40, Assert.IsType<PdfReference>(doc.Trailer.GetRaw(PdfName.Info)).Id.Number);
        Assert.Equal("Linearisierte Probe", doc.Info.Title);

        // part 11
        Assert.StartsWith("xref\n0 43\n0000000000 65535 f \n", text[(int)f.Marks["main table"]..]);
        Assert.Contains("trailer\n<< /Size 43 >>\nstartxref\n", text[(int)f.Marks["main table"]..]);
        Assert.EndsWith($"startxref\n{f.Marks["first-page table"]}\n%%EOF\n", text);
        Assert.Equal(57, doc.Trailer.GetInteger(PdfName.Size));
    }
}
