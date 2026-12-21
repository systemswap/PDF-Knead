using System.Globalization;
using System.Text;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.IO;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Parsing;
using PdfKnead.Core.Pdf.Signatures;
using PdfKnead.Core.Pdf.Text;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Core.Platform;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M3, package eins: ISO 32000-1, 7.5.8.4 (hybrid-reference files) in the sentences of the first edition — /XRefStm only in
/// the trailer of an update section, /Size over the hidden objects, hidden numbers never given out again, which objects may be hidden and which
/// must stay visible, and what becomes of such a file when PDF-Knead reads it, appends to it, signs it and writes it anew; written from the
/// sentences of the standard.
/// </summary>
public sealed partial class M3NormTests
{
    // ------------------------------------------------------------ helpers of the package

    /// <summary>The permanent part of the file identifier of the files below (16 bytes).</summary>
    private const string EinsId = "5A5A3C3C1E1E0F0F8787C3C3E1E1F0F0";

    /// <summary>The changing part of the file identifier in the update section of the files below.</summary>
    private const string EinsIdUpdate = "0123456789ABCDEFFEDCBA9876543210";

    /// <summary>A hybrid-reference file built by <see cref="EinsBuildHybrid"/>.</summary>
    /// <param name="Bytes">The file.</param>
    /// <param name="MainEnd">The length of the part up to the end of the main section: the file as a reader before PDF 1.5 would have it without the update.</param>
    /// <param name="Update">Offset of the update section (named by the last startxref).</param>
    /// <param name="Size">/Size of both trailers.</param>
    /// <param name="Hidden">The numbers only the cross-reference stream lists: the packed and the loose objects, the object stream and the stream itself.</param>
    private sealed record EinsHybridFile(byte[] Bytes, long MainEnd, long Update, int Size, IReadOnlySet<int> Hidden);

    /// <summary>
    /// A hybrid-reference file as ISO 32000-1, 7.5.8.4 describes it: header 1.5 and the <paramref name="visible"/> objects; then the main section,
    /// one subsection with an entry for every number from 0 to /Size − 1 — the visible objects in use, every other number free with the next
    /// generation 65535, chained from object 0 (sentences 12 and 21) — and a trailer with /Size, /Root 1 0 R and /ID; behind it the
    /// <paramref name="loose"/> objects in the file, the <paramref name="packed"/> objects in an object stream, the cross-reference stream
    /// (/W [1 4 2]) listing the object stream, the packed objects (type 2), the loose ones and itself (type 1), and last the update section
    /// without entries whose trailer names the main section in /Prev and the stream in /XRefStm. The object stream and the cross-reference
    /// stream take the two numbers after the highest one given.
    /// </summary>
    /// <param name="visible">Objects the main table lists in use.</param>
    /// <param name="packed">Hidden objects in the object stream (no streams among them); at least one.</param>
    /// <param name="loose">Hidden objects written directly in the file (streams allowed); listed by the cross-reference stream only.</param>
    /// <param name="size">/Size of both trailers; null: the highest number + 1, as sentence 11 asks. A smaller value leaves the higher numbers
    /// out of the main table (a file against sentences 11 and 12).</param>
    private static EinsHybridFile EinsBuildHybrid((int N, string Body)[] visible, (int N, string Body)[] packed, (int N, string Body)[]? loose = null,
        int? size = null)
    {
        loose ??= [];
        var text = new StringBuilder("%PDF-1.5\n%\xE2\xE3\xCF\xD3\n");
        var at = new Dictionary<int, long>();
        void Obj(int number, string body)
        {
            at[number] = text.Length;
            text.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n{body}\nendobj\n");
        }

        var highest = visible.Concat(packed).Concat(loose).Max(o => o.N);
        int objectStream = highest + 1, xrefStream = highest + 2;
        var count = size ?? xrefStream + 1;
        foreach (var (n, body) in visible) Obj(n, body);

        var inUse = visible.Select(o => o.N).ToHashSet();
        var free = Enumerable.Range(1, Math.Max(0, count - 1)).Where(n => !inUse.Contains(n)).ToList();
        var main = text.Length;
        text.Append(CultureInfo.InvariantCulture, $"xref\n0 {count}\n");
        for (var n = 0; n < count; n++)
        {
            if (inUse.Contains(n))
            {
                text.Append(CultureInfo.InvariantCulture, $"{at[n]:D10} 00000 n \n");
                continue;
            }
            var position = n == 0 ? -1 : free.IndexOf(n);
            var next = position + 1 < free.Count ? free[position + 1] : 0;
            text.Append(CultureInfo.InvariantCulture, $"{next:D10} 65535 f \n");
        }
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {count} /Root 1 0 R /ID [<{EinsId}> <{EinsId}>] >>\nstartxref\n{main}\n%%EOF\n");
        var mainEnd = text.Length;

        foreach (var (n, body) in loose) Obj(n, body);
        var header = new StringBuilder();
        var bodies = new StringBuilder();
        foreach (var (n, body) in packed)
        {
            header.Append(CultureInfo.InvariantCulture, $"{n} {bodies.Length} ");
            bodies.Append(body).Append('\n');
        }
        Obj(objectStream, string.Create(CultureInfo.InvariantCulture,
            $"<< /Type /ObjStm /N {packed.Length} /First {header.Length} /Length {header.Length + bodies.Length} >>\nstream\n{header}{bodies}\nendstream"));

        var stream = text.Length;
        var rows = new List<(int N, int Type, long Field2, int Field3)> { (objectStream, 1, at[objectStream], 0), (xrefStream, 1, stream, 0) };
        for (var i = 0; i < packed.Length; i++) rows.Add((packed[i].N, 2, objectStream, i));
        foreach (var (n, _) in loose) rows.Add((n, 1, at[n], 0));
        rows.Sort((a, b) => a.N.CompareTo(b.N));
        var index = new StringBuilder();
        var data = new StringBuilder();
        for (var i = 0; i < rows.Count; i++)
        {
            if (i == 0 || rows[i].N != rows[i - 1].N + 1)
            {
                var run = 1;
                while (i + run < rows.Count && rows[i + run].N == rows[i].N + run) run++;
                index.Append(CultureInfo.InvariantCulture, $"{(index.Length == 0 ? "" : " ")}{rows[i].N} {run}");
            }
            var (_, type, field2, field3) = rows[i];
            data.Append((char)type).Append((char)(byte)(field2 >> 24)).Append((char)(byte)(field2 >> 16)).Append((char)(byte)(field2 >> 8))
                .Append((char)(byte)field2).Append((char)(byte)(field3 >> 8)).Append((char)(byte)field3);
        }
        Obj(xrefStream, string.Create(CultureInfo.InvariantCulture,
            $"<< /Type /XRef /Size {xrefStream + 1} /W [1 4 2] /Index [{index}] /Length {data.Length} >>\nstream\n{data}\nendstream"));

        var update = text.Length;
        text.Append(CultureInfo.InvariantCulture,
            $"xref\n0 0\ntrailer\n<< /Size {count} /Root 1 0 R /Prev {main} /XRefStm {stream} /ID [<{EinsId}> <{EinsIdUpdate}>] >>\nstartxref\n{update}\n%%EOF\n");
        var hidden = packed.Select(o => o.N).Concat(loose.Select(o => o.N)).Append(objectStream).Append(xrefStream).ToHashSet();
        return new EinsHybridFile(Encoding.Latin1.GetBytes(text.ToString()), mainEnd, update, count, hidden);
    }

    /// <summary>A stream object's body: the dictionary entries, /Length and the data (one character per byte).</summary>
    private static string EinsStream(string entries, string data) =>
        string.Create(CultureInfo.InvariantCulture, $"<< {entries} /Length {data.Length} >>\nstream\n{data}\nendstream");

    /// <summary>
    /// What a reader designed only for PDF before 1.5 sees of a file (ISO 32000-1, 7.5.8.4, sentences 7, 20 and 32): the classic sections from
    /// the last startxref along /Prev, /XRefStm passed over. <c>View</c> holds the newest entry per number (true in use, false free),
    /// <c>Newest</c> the objects the newest section lists in use with their offsets, <c>Trailer</c> the trailer of the newest section. Fails
    /// where a section is no classic table.
    /// </summary>
    private static (Dictionary<int, bool> View, Dictionary<int, long> Newest, PdfDictionary Trailer) EinsClassicView(byte[] file)
    {
        var view = new Dictionary<int, bool>();
        var newest = new Dictionary<int, long>();
        PdfDictionary? newestTrailer = null;
        using var source = PdfSource.FromBytes(file);
        var text = Encoding.Latin1.GetString(file);
        var tail = text.LastIndexOf("startxref", StringComparison.Ordinal);
        var lexer = new PdfLexer(source, tail + "startxref".Length);
        long? next = lexer.Next().Integer;
        var seen = new HashSet<long>();
        while (next is { } offset && seen.Add(offset))
        {
            lexer = new PdfLexer(source, offset);
            Assert.True(lexer.Next().IsKeyword("xref"), $"no classic section at {offset}");
            while (true)
            {
                var position = lexer.Position;
                var start = lexer.Next();
                if (start.Kind != PdfTokenKind.Integer)
                {
                    lexer.Position = position;
                    break;
                }
                var count = lexer.Next().Integer;
                for (var i = 0; i < count; i++)
                {
                    var field1 = lexer.Next().Integer;
                    lexer.Next();
                    var used = lexer.Next().IsKeyword("n");
                    var number = (int)(start.Integer + i);
                    if (view.TryAdd(number, used) && used && newestTrailer is null) newest[number] = field1;
                }
            }
            Assert.True(lexer.Next().IsKeyword("trailer"));
            var trailer = Assert.IsType<PdfDictionary>(new PdfParser(lexer).ParseObject());
            newestTrailer ??= trailer;
            next = trailer.GetRaw(PdfName.Prev) is PdfInteger prev ? prev.Value : null;
        }
        return (view, newest, newestTrailer!);
    }

    /// <summary>Whether a reader before PDF 1.5 finds the object in use (<see cref="EinsClassicView"/>).</summary>
    private static bool EinsSeenByOldReader(Dictionary<int, bool> view, int number) => view.TryGetValue(number, out var used) && used;

    /// <summary>Keys whose value a dictionary must have where they occur here: the page tree, the fields of a form, the resources and the
    /// font data of a page (ISO 32000-1, 7.5.8.4, sentences 26, 28 and 37).</summary>
    private static readonly HashSet<string> EinsRequiredKeys = ["Pages", "Kids", "Parent", "Fields", "Resources", "Font", "Widths", "FontDescriptor"];

    /// <summary>
    /// The references in the objects of the newest section that a reader before PDF 1.5 cannot follow although ISO 32000-1, 7.5.8.4, sentences 23
    /// to 29 and 37 say it must: every element of an array, the value of a required key (<see cref="EinsRequiredKeys"/>) and every font of a
    /// /Font dictionary, where it names an object the classic sections do not list in use. Each as „object → number“.
    /// </summary>
    private static List<string> EinsHiddenBehindVisible(byte[] file)
    {
        var (view, newest, _) = EinsClassicView(file);
        var found = new List<string>();
        using var source = PdfSource.FromBytes(file);
        foreach (var (number, offset) in newest.OrderBy(e => e.Key))
        {
            var parsed = new PdfParser(new PdfLexer(source)).ParseIndirectObject(offset);
            Assert.NotNull(parsed);
            Walk(number, parsed.Value.Value, required: false);
        }
        return found;

        void Walk(int owner, PdfObject value, bool required)
        {
            switch (value)
            {
                case PdfReference reference:
                    if (required && !EinsSeenByOldReader(view, reference.Id.Number)) found.Add($"{owner} → {reference.Id.Number}");
                    break;
                case PdfArray array:
                    for (var i = 0; i < array.Count; i++) Walk(owner, array[i], required: true);
                    break;
                case PdfStream stream:
                    Walk(owner, stream.Dictionary, required: false);
                    break;
                case PdfDictionary dictionary:
                    foreach (var (key, entry) in dictionary.Entries)
                    {
                        if (key.Value == "Font" && entry is PdfDictionary fonts)
                            foreach (var (_, font) in fonts.Entries) Walk(owner, font, required: true);
                        else Walk(owner, entry, EinsRequiredKeys.Contains(key.Value));
                    }
                    break;
            }
        }
    }

    /// <summary>A copy of a dictionary with its entries as stored (references stay references) and one more entry.</summary>
    private static PdfDictionary EinsCopyWith(PdfDictionary source, string key, PdfObject value)
    {
        var copy = new PdfDictionary();
        foreach (var (name, entry) in source.Entries) copy.Set(name, entry);
        copy.Set(PdfName.Get(key), value);
        return copy;
    }

    /// <summary>An update of <paramref name="file"/> that writes the catalogue anew with one more entry and adds <paramref name="added"/> new objects.</summary>
    /// <returns>The updated file and the numbers the new objects got.</returns>
    private static (byte[] Bytes, List<int> Added) EinsAppend(byte[] file, int added)
    {
        using var doc = PdfDocument.Open(file);
        Assert.True(IncrementalUpdate.CanAppend(doc));
        var update = new IncrementalUpdate(doc);
        update.Replace(new PdfObjectId(1, 0), EinsCopyWith(doc.Catalog!, "Marke", PdfInteger.Of(7)));
        var numbers = new List<int>();
        for (var i = 0; i < added; i++) numbers.Add(update.Add(new PdfString(Encoding.ASCII.GetBytes($"neu {i}"))).Id.Number);
        using var output = new MemoryStream();
        update.WriteTo(output);
        return (output.ToArray(), numbers);
    }

    /// <summary>The text of a page as PDF-Knead extracts it.</summary>
    private static string EinsText(PdfDocument doc, int page) => PageText.Create(PageInterpreter.BuildText(doc, doc.Pages[page])).Text;

    /// <summary>The titles and page indices of the top-level bookmarks.</summary>
    private static string EinsOutline(PdfDocument doc) => string.Join(" | ", PdfOutline.Read(doc).Select(i => $"{i.Title} → {i.PageIndex}"));

    // ------------------------------------------------------------ 7.5.8.4, sentences 7 and 11–13: /XRefStm and /Size

    /// <summary>
    /// ISO 32000-1, 7.5.8.4, sentences 7 and 11–13 (Schreiben): an update to a hybrid-reference file whose hidden objects carry the highest
    /// numbers. The appended section is a classic table whose trailer carries no /XRefStm (the entry belongs to the update section that has the
    /// cross-reference stream, never to a section without one); its /Size covers every object, the hidden ones of the stream included, and the
    /// new one; the bytes of the file before the update stay as they are.
    /// </summary>
    [Fact]
    public void Eins_UpdateToHybridFile_TrailerWithoutXRefStm_SizeCoversTheHiddenObjects()
    {
        var hybrid = EinsBuildHybrid(
            [(1, "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 4 0 R >>"), (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
             (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>")],
            [(4, "<< /Type /StructTreeRoot /K 5 0 R >>"), (5, "<< /Type /StructElem /S /Document /P 4 0 R >>")]);
        Assert.Equal(8, hybrid.Size);

        var (bytes, added) = EinsAppend(hybrid.Bytes, 1);
        Assert.Equal(hybrid.Bytes, bytes[..hybrid.Bytes.Length]);
        var (_, newest, trailer) = EinsClassicView(bytes);
        Assert.False(trailer.ContainsKey(PdfName.Get("XRefStm")));
        Assert.Equal(hybrid.Update, trailer.GetInteger(PdfName.Prev));
        var size = trailer.GetInteger(PdfName.Get("Size"))!.Value;
        Assert.True(size > hybrid.Hidden.Max(), $"/Size {size} does not cover the hidden objects up to {hybrid.Hidden.Max()}");
        Assert.Equal(added.Max() + 1, size);
        Assert.Equal(new[] { 1, added[0] }, newest.Keys.Order());

        using var doc = PdfDocument.Open(bytes);
        Assert.False(doc.WasRepaired);
        Assert.Equal("Document", doc.Catalog!.GetDictionary(PdfName.Get("StructTreeRoot"))!.GetDictionary(PdfName.Get("K"))!.GetName(PdfName.Get("S"))!.Value);
    }

    /// <summary>
    /// ISO 32000-1, 7.5.8.4, sentences 7 and 11–13 (Lesen): a file against sentence 13 — its only section, the main one, names a cross-reference
    /// stream in /XRefStm. The table covers the objects 0 to 4; the stream lists object 4 once more (another copy), the object stream 5 holding
    /// object 6, and itself. PDF-Knead reads it without rebuilding the cross-references: the table's entry comes before the stream's (object 4
    /// is the copy the table names, sentence 15), and the object only the stream lists resolves. The tolerance is S-A A309.
    /// </summary>
    [Fact]
    public void Eins_XRefStmInTheTrailerOfTheMainSection_TableFirst_StreamObjectsResolve()
    {
        var text = new StringBuilder("%PDF-1.5\n%\xE2\xE3\xCF\xD3\n");
        var at = new Dictionary<string, long>();
        void Obj(string key, int number, string body)
        {
            at[key] = text.Length;
            text.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n{body}\nendobj\n");
        }
        Obj("1", 1, "<< /Type /Catalog /Pages 2 0 R /Probe 4 0 R /Gepackt 6 0 R >>");
        Obj("2", 2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Obj("3", 3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>");
        Obj("4tabelle", 4, "<< /Wert (Tabelle) >>");
        Obj("4strom", 4, "<< /Wert (Strom) >>");
        const string packed = "<< /Wert (gepackt) >>";
        Obj("5", 5, EinsStream("/Type /ObjStm /N 1 /First 4", "6 0 " + packed));
        var stream = text.Length;
        byte[] Row(int type, long field2, int field3) => [(byte)type, (byte)(field2 >> 24), (byte)(field2 >> 16), (byte)(field2 >> 8), (byte)field2, 0, (byte)field3];
        byte[] rows = [.. Row(1, at["4strom"], 0), .. Row(1, at["5"], 0), .. Row(2, 5, 0), .. Row(1, stream, 0)];
        Obj("7", 7, EinsStream("/Type /XRef /Size 8 /W [1 4 2] /Index [4 4]", Encoding.Latin1.GetString(rows)));
        var main = text.Length;
        text.Append("xref\n0 5\n0000000000 65535 f \n");
        foreach (var key in new[] { "1", "2", "3", "4tabelle" }) text.Append(CultureInfo.InvariantCulture, $"{at[key]:D10} 00000 n \n");
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 8 /Root 1 0 R /XRefStm {stream} /ID [<{EinsId}> <{EinsId}>] >>\nstartxref\n{main}\n%%EOF\n");
        var file = Encoding.Latin1.GetBytes(text.ToString());

        using (var source = PdfSource.FromBytes(file))
        {
            var table = XRefReader.Read(source, 0);
            Assert.Equal(new XRefEntry(XRefEntryType.InFile, at["4tabelle"], 0), table.Entries[4]);
            Assert.Equal(new XRefEntry(XRefEntryType.Compressed, 5, 0), table.Entries[6]);
        }
        using var doc = PdfDocument.Open(file);
        Assert.False(doc.WasRepaired);
        Assert.Equal("Tabelle", doc.Catalog!.GetDictionary(PdfName.Get("Probe"))!.GetString(PdfName.Get("Wert"))!.ToText());
        Assert.Equal("gepackt", doc.Catalog.GetDictionary(PdfName.Get("Gepackt"))!.GetString(PdfName.Get("Wert"))!.ToText());
        Assert.Equal(1, doc.PageCount);
    }

    /// <summary>
    /// ISO 32000-1, 7.5.8.4, sentences 11–13 (Lesen): a file against sentence 13 whose only section names a cross-reference stream in /XRefStm
    /// and lists the stream's objects in its own table as free — the object stream 5, the object 6 packed in it and the stream 7. The entry of
    /// the stream counts before the free one of the table of the same section, so the hidden objects resolve (S-A A309;
    /// docs/FEHLERGEDAECHTNIS.md, No. 1399). A number the table lists in use keeps the table's entry (object 4), and a number a newer section
    /// freed stays free: the stream of an older section does not bring it back.
    /// </summary>
    [Fact]
    public void Eins_XRefStmInTheTrailerOfTheMainSection_TableListsTheStreamsObjectsAsFree_TheStreamsEntryCounts()
    {
        var text = new StringBuilder("%PDF-1.5\n%\xE2\xE3\xCF\xD3\n");
        var at = new Dictionary<string, long>();
        void Obj(string key, int number, string body)
        {
            at[key] = text.Length;
            text.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n{body}\nendobj\n");
        }
        Obj("1", 1, "<< /Type /Catalog /Pages 2 0 R /Probe 4 0 R /Gepackt 6 0 R >>");
        Obj("2", 2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Obj("3", 3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>");
        Obj("4tabelle", 4, "<< /Wert (Tabelle) >>");
        Obj("4strom", 4, "<< /Wert (Strom) >>");
        Obj("5", 5, EinsStream("/Type /ObjStm /N 1 /First 4", "6 0 << /Wert (gepackt) >>"));
        var stream = text.Length;
        byte[] Row(int type, long field2, int field3) => [(byte)type, (byte)(field2 >> 24), (byte)(field2 >> 16), (byte)(field2 >> 8), (byte)field2, 0, (byte)field3];
        byte[] rows = [.. Row(1, at["4strom"], 0), .. Row(1, at["5"], 0), .. Row(2, 5, 0), .. Row(1, stream, 0)];
        Obj("7", 7, EinsStream("/Type /XRef /Size 8 /W [1 4 2] /Index [4 4]", Encoding.Latin1.GetString(rows)));
        var main = text.Length;
        text.Append("xref\n0 8\n0000000000 65535 f \n");
        foreach (var key in new[] { "1", "2", "3", "4tabelle" }) text.Append(CultureInfo.InvariantCulture, $"{at[key]:D10} 00000 n \n");
        for (var i = 0; i < 3; i++) text.Append("0000000000 65535 f \n");
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 8 /Root 1 0 R /XRefStm {stream} /ID [<{EinsId}> <{EinsId}>] >>\nstartxref\n{main}\n%%EOF\n");
        var file = Encoding.Latin1.GetBytes(text.ToString());

        using (var source = PdfSource.FromBytes(file))
        {
            var table = XRefReader.Read(source, 0);
            Assert.Equal(new XRefEntry(XRefEntryType.InFile, at["4tabelle"], 0), table.Entries[4]);
            Assert.Equal(new XRefEntry(XRefEntryType.InFile, at["5"], 0), table.Entries[5]);
            Assert.Equal(new XRefEntry(XRefEntryType.Compressed, 5, 0), table.Entries[6]);
            Assert.Equal([5, 6, 7], table.Hidden!.Order());
        }
        using (var doc = PdfDocument.Open(file))
        {
            Assert.False(doc.WasRepaired);
            Assert.Equal("Tabelle", doc.Catalog!.GetDictionary(PdfName.Get("Probe"))!.GetString(PdfName.Get("Wert"))!.ToText());
            Assert.Equal("gepackt", doc.Catalog.GetDictionary(PdfName.Get("Gepackt"))!.GetString(PdfName.Get("Wert"))!.ToText());
            Assert.Equal(1, doc.PageCount);
        }

        // a newer section that frees object 6: the free entry of the newer table stays before the stream of the older section
        var update = new StringBuilder(text.ToString());
        var newer = update.Length;
        update.Append("xref\n0 1\n0000000000 65535 f \n6 1\n0000000000 00001 f \n");
        update.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 8 /Root 1 0 R /Prev {main} /ID [<{EinsId}> <{EinsId}>] >>\nstartxref\n{newer}\n%%EOF\n");
        using var freed = PdfDocument.Open(Encoding.Latin1.GetBytes(update.ToString()));
        Assert.False(freed.WasRepaired);
        Assert.Null(freed.Catalog!.GetDictionary(PdfName.Get("Gepackt")));
        Assert.Equal("Tabelle", freed.Catalog.GetDictionary(PdfName.Get("Probe"))!.GetString(PdfName.Get("Wert"))!.ToText());
    }

    // ------------------------------------------------------------ 7.5.8.4, sentences 16–18, 20 and 21: hidden numbers are not given out again

    /// <summary>
    /// ISO 32000-1, 7.5.8.4, sentences 16–18, 20 and 21 (Schreiben): every hidden object of a hybrid-reference file has a free entry in the main
    /// table (next generation 65535) and an entry in the cross-reference stream, so its number is never used again. An update that adds three
    /// objects gives none of them a hidden number (nor that of the object stream or the cross-reference stream), and the hidden objects still
    /// resolve from the stream afterwards. The same holds for a foreign file whose /Size leaves the hidden objects out of the main table (against
    /// sentences 11 and 12): the numbers the stream lists are taken as well.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Eins_UpdateToHybridFile_NewObjectsGetNoHiddenNumber(bool sizeCoversHidden)
    {
        var hybrid = EinsBuildHybrid(
            [(1, "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 4 0 R >>"), (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
             (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>")],
            [(4, "<< /Type /StructTreeRoot /K 5 0 R /ParentTree 6 0 R >>"), (5, "<< /Type /StructElem /S /Document /P 4 0 R >>"), (6, "<< /Nums [] >>")],
            size: sizeCoversHidden ? null : 4);
        Assert.Equal(new[] { 4, 5, 6, 7, 8 }, hybrid.Hidden.Order());

        var (bytes, added) = EinsAppend(hybrid.Bytes, 3);
        Assert.Equal(hybrid.Bytes, bytes[..hybrid.Bytes.Length]);
        Assert.Empty(added.Intersect(hybrid.Hidden));
        Assert.All(added, n => Assert.True(n > hybrid.Hidden.Max(), $"new object {n} below a hidden number"));

        using (var source = PdfSource.FromBytes(bytes))
        {
            var table = XRefReader.Read(source, 0);
            for (var n = 4; n <= 6; n++) Assert.Equal(new XRefEntry(XRefEntryType.Compressed, 7, n - 4), table.Entries[n]);
        }
        using var doc = PdfDocument.Open(bytes);
        Assert.False(doc.WasRepaired);
        Assert.Equal("Document", doc.Catalog!.GetDictionary(PdfName.Get("StructTreeRoot"))!.GetDictionary(PdfName.Get("K"))!.GetName(PdfName.Get("S"))!.Value);
        for (var i = 0; i < added.Count; i++) Assert.Equal($"neu {i}", Assert.IsType<PdfString>(doc.GetObject(added[i])).ToText());
    }

    // ------------------------------------------------------------ 7.5.8.4, sentences 22–29, 36 and 37: what must stay visible

    private static readonly Lazy<SigningCertificate> EinsCertificate = new(() =>
        SigningCertificates.CreateOwn("Max Mustermann", Path.Combine(Path.GetTempPath(), "pdf-knead-tests", $"m3eins-{Guid.NewGuid():N}.p12")));

    /// <summary>
    /// A hybrid-reference file with a form whose parts are all hidden: the catalogue names the hidden /AcroForm 4, whose /Fields is the hidden
    /// array 5 with the hidden text field 6 (its own widget); the visible page names the hidden /Annots array 7 holding the same widget. The
    /// entries /AcroForm and /Annots are optional and indirect, so hiding them is allowed (sentences 30 and 38).
    /// </summary>
    private static EinsHybridFile EinsHiddenForm() => EinsBuildHybrid(
        [(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm 4 0 R >>"), (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
         (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Annots 7 0 R >>")],
        [(4, "<< /Fields 5 0 R /DA (/Helv 0 Tf 0 g) >>"), (5, "[6 0 R]"),
         (6, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Ort) /V (Musterstadt) /Rect [20 230 200 260] /P 3 0 R /F 4 >>"), (7, "[6 0 R]")]);

    /// <summary>
    /// ISO 32000-1, 7.5.8.4, sentences 22–29, 36 and 37 (Schreiben, Fall; way Anhängen und Signieren): signing the hybrid-reference file of
    /// <see cref="EinsHiddenForm"/> appends a revision that writes the form's /Fields array and the page's /Annots array anew — they are
    /// visible from then on. A visible array has only visible elements and a visible dictionary only visible values of required keys, so after
    /// the update no object of the new section may point at an object that a reader before PDF 1.5 finds free (docs/FEHLERGEDAECHTNIS.md, No. 1379).
    /// </summary>
    [Fact]
    public void Eins_SignedHybridFileWithHiddenForm_NoVisibleArrayNamesAHiddenObject()
    {
        var hybrid = EinsHiddenForm();
        byte[] signed;
        using (var doc = PdfDocument.Open(hybrid.Bytes))
        {
            Assert.False(doc.WasRepaired);
            Assert.True(IncrementalUpdate.CanAppend(doc));
            var signature = new InkElement
            {
                Rect = new PdfRectangle(220, 20, 380, 70),
                Strokes = [[0, 20, 40, 45, 80, 10, 120, 40, 155, 25]],
                StrokeWidth = 3,
                Color = 0x1B3A8C,
                Digital = new DigitalSigning("Max Mustermann · 12.12.2026 10:00"),
            };
            signed = PdfSigner.Sign(doc, 0, signature, EinsCertificate.Value, new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.FromHours(1)));
        }
        Assert.Equal(hybrid.Bytes, signed[..hybrid.Bytes.Length]);

        var behind = EinsHiddenBehindVisible(signed);
        Assert.True(behind.Count == 0, "visible objects of the signed revision name hidden ones: " + string.Join(", ", behind));
    }

    /// <summary>
    /// ISO 32000-1, 7.5.8.4, sentences 22–29, 36 and 37 (Schreiben, Gegenfall): the catalogue's /Outlines names a hidden outline tree — allowed,
    /// /Outlines is optional and indirect (sentences 33 and 34), and then sentence 36 does not ask for the tree to be visible. An update that
    /// writes the catalogue anew and adds an object leaves the outline as it was: none of its objects is written, a reader before PDF 1.5 still
    /// finds them free, PDF-Knead still reads the bookmarks from the stream, no visible object of the update names a hidden one at a place
    /// that must be visible, and the bytes before the update stay.
    /// </summary>
    [Fact]
    public void Eins_UpdateToHybridFileWithHiddenOutline_OutlineStaysHidden()
    {
        var hybrid = EinsBuildHybrid(
            [(1, "<< /Type /Catalog /Pages 2 0 R /Outlines 4 0 R >>"), (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
             (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>")],
            [(4, "<< /Type /Outlines /First 5 0 R /Last 6 0 R /Count 2 >>"),
             (5, "<< /Title (Anfang) /Parent 4 0 R /Next 6 0 R /Dest [3 0 R /Fit] >>"),
             (6, "<< /Title (Ende) /Parent 4 0 R /Prev 5 0 R /Dest [3 0 R /XYZ 0 100 0] >>")]);

        var (bytes, added) = EinsAppend(hybrid.Bytes, 1);
        Assert.Equal(hybrid.Bytes, bytes[..hybrid.Bytes.Length]);
        var (view, newest, _) = EinsClassicView(bytes);
        Assert.Equal(new[] { 1, added[0] }, newest.Keys.Order());
        foreach (var n in new[] { 4, 5, 6 }) Assert.False(EinsSeenByOldReader(view, n), $"outline object {n} became visible");
        Assert.Empty(EinsHiddenBehindVisible(bytes));

        using var doc = PdfDocument.Open(bytes);
        Assert.False(doc.WasRepaired);
        Assert.Equal(7, doc.Catalog!.GetInteger(PdfName.Get("Marke")));
        Assert.Equal("Anfang → 0 | Ende → 0", EinsOutline(doc));
    }

    /// <summary>
    /// A hybrid-reference file with two pages and a visible outline (root 4, bookmarks 5 and 6 to the first and the second page, all in use in
    /// the main table); hidden in the object stream are only optional parts the catalogue names indirectly: the structure tree 7 and 8.
    /// <paramref name="outlineHidden"/> moves the outline into the object stream instead.
    /// </summary>
    private static EinsHybridFile EinsOutlineFile(bool outlineHidden)
    {
        (int, string)[] outline =
        [
            (4, "<< /Type /Outlines /First 5 0 R /Last 6 0 R /Count 2 >>"),
            (5, "<< /Title (Einleitung) /Parent 4 0 R /Next 6 0 R /Dest [3 0 R /Fit] >>"),
            (6, "<< /Title (Hauptteil) /Parent 4 0 R /Prev 5 0 R /Dest [9 0 R /XYZ 0 200 0] >>"),
        ];
        (int, string)[] visible =
        [
            (1, "<< /Type /Catalog /Pages 2 0 R /Outlines 4 0 R /StructTreeRoot 7 0 R >>"), (2, "<< /Type /Pages /Kids [3 0 R 9 0 R] /Count 2 >>"),
            (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>"), (9, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>"),
        ];
        (int, string)[] tree = [(7, "<< /Type /StructTreeRoot /K 8 0 R >>"), (8, "<< /Type /StructElem /S /Document /P 7 0 R >>")];
        return outlineHidden ? EinsBuildHybrid(visible, [.. outline, .. tree]) : EinsBuildHybrid([.. visible, .. outline], tree);
    }

    /// <summary>
    /// ISO 32000-1, 7.5.8.4, sentences 22–29, 36 and 37 (Lesen, Fall): /Outlines names a visible object, so the whole outline tree is visible
    /// (sentence 36). PDF-Knead reads both bookmarks with their pages without rebuilding the cross-references — and so it does from the main
    /// part alone, as a reader before PDF 1.5 sees the file: the visible tree is complete there.
    /// </summary>
    [Fact]
    public void Eins_HybridFileWithVisibleOutline_EveryBookmarkResolves()
    {
        var hybrid = EinsOutlineFile(outlineHidden: false);
        Assert.DoesNotContain(4, hybrid.Hidden);
        using (var doc = PdfDocument.Open(hybrid.Bytes))
        {
            Assert.False(doc.WasRepaired);
            Assert.Equal("Einleitung → 0 | Hauptteil → 1", EinsOutline(doc));
            Assert.NotNull(doc.Catalog!.GetDictionary(PdfName.Get("StructTreeRoot")));
        }
        using var older = PdfDocument.Open(hybrid.Bytes[..(int)hybrid.MainEnd]);
        Assert.False(older.WasRepaired);
        Assert.Equal("Einleitung → 0 | Hauptteil → 1", EinsOutline(older));
        Assert.Null(older.Catalog!.GetDictionary(PdfName.Get("StructTreeRoot")));
    }

    /// <summary>
    /// ISO 32000-1, 7.5.8.4, sentences 22–29, 36 and 37 (Lesen, Gegenfall): /Outlines names a hidden object — the outline tree lies in the
    /// object stream. PDF-Knead finds it over the cross-reference stream: both bookmarks with their pages, nothing rebuilt. The main part alone
    /// (the file as a reader before PDF 1.5 sees it) has no outline and is not repaired either: the reference counts as one to the null object.
    /// </summary>
    [Fact]
    public void Eins_HybridFileWithHiddenOutline_BookmarksResolveFromTheStream()
    {
        var hybrid = EinsOutlineFile(outlineHidden: true);
        Assert.Contains(4, hybrid.Hidden);
        using (var doc = PdfDocument.Open(hybrid.Bytes))
        {
            Assert.False(doc.WasRepaired);
            Assert.Equal("Einleitung → 0 | Hauptteil → 1", EinsOutline(doc));
        }
        using var older = PdfDocument.Open(hybrid.Bytes[..(int)hybrid.MainEnd]);
        Assert.False(older.WasRepaired);
        Assert.Empty(PdfOutline.Read(older));
        Assert.Equal(2, older.PageCount);
    }

    /// <summary>
    /// ISO 32000-1, 7.5.8.4, sentences 22–29, 36 and 37 (Fremdes): a foreign hybrid-reference file that hides what must stay visible — the
    /// second node of the page tree with the second page (an element of the visible /Kids array), the resource dictionary of both pages, its
    /// font and the font's width table; the content stream of the second page is listed by the cross-reference stream only. PDF-Knead shows
    /// both pages completely, the text of each through the hidden font, without rebuilding the cross-references; an update passes the
    /// foreign part through — the bytes before it stay — and the file reads the same afterwards.
    /// </summary>
    [Fact]
    public void Eins_HybridFileHidingPageTreeFontAndResources_PagesComplete_UpdateKeepsTheBytes()
    {
        var widths = string.Join(' ', Enumerable.Repeat("556", 95));
        var hybrid = EinsBuildHybrid(
            [(1, "<< /Type /Catalog /Pages 2 0 R >>"), (2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>"),
             (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 200] /Resources 10 0 R /Contents 5 0 R >>"),
             (5, EinsStream("", "BT /F1 18 Tf 20 100 Td (Sichtbar) Tj ET"))],
            [(4, "<< /Type /Pages /Parent 2 0 R /Kids [6 0 R] /Count 1 >>"),
             (6, "<< /Type /Page /Parent 4 0 R /MediaBox [0 0 300 200] /Resources 10 0 R /Contents 7 0 R >>"),
             (10, "<< /Font << /F1 11 0 R >> >>"),
             (11, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding /FirstChar 32 /LastChar 126 /Widths 12 0 R >>"),
             (12, $"[{widths}]")],
            [(7, EinsStream("", "BT /F1 18 Tf 20 100 Td (Versteckt) Tj ET"))]);
        Assert.Superset(new HashSet<int> { 4, 6, 7, 10, 11, 12 }, hybrid.Hidden.ToHashSet());

        void Check(byte[] file)
        {
            using var doc = PdfDocument.Open(file);
            Assert.Equal(2, doc.PageCount);
            Assert.Equal("Sichtbar", EinsText(doc, 0).Trim());
            Assert.Equal("Versteckt", EinsText(doc, 1).Trim());
            var font = doc.Pages[1].Dictionary.GetDictionary(PdfName.Get("Resources"))!.GetDictionary(PdfName.Get("Font"))!.GetDictionary(PdfName.Get("F1"))!;
            Assert.Equal(95, font.GetArray(PdfName.Get("Widths"))!.Count);
            Assert.False(doc.WasRepaired);
        }

        Check(hybrid.Bytes);
        var (bytes, _) = EinsAppend(hybrid.Bytes, 1);
        Assert.Equal(hybrid.Bytes, bytes[..hybrid.Bytes.Length]);
        Check(bytes);
    }

    // ------------------------------------------------------------ 7.5.8.4, sentences 30–32 and 38: what may be hidden

    /// <summary>
    /// A hybrid-reference file with two pages whose optional parts are all hidden in the object stream, each named by an indirect reference
    /// from a visible object: the outline (root 5, bookmarks 6 and 7, the second through the named destination „zwei“), the destinations
    /// dictionary 8, the article threads 9 (thread 10, bead 11 on the first page), the page labels 12 (lower-case Roman, then decimal with
    /// the prefix „S. “), the Web Capture information 13 and the first page's /Annots array 14 with the text annotation 15.
    /// </summary>
    private static EinsHybridFile EinsOptionalPartsHidden() => EinsBuildHybrid(
        [(1, "<< /Type /Catalog /Pages 2 0 R /Outlines 5 0 R /Dests 8 0 R /Threads 9 0 R /PageLabels 12 0 R /SpiderInfo 13 0 R >>"),
         (2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>"),
         (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots 14 0 R >>"),
         (4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>")],
        [(5, "<< /Type /Outlines /First 6 0 R /Last 7 0 R /Count 2 >>"),
         (6, "<< /Title (Erstes Kapitel) /Parent 5 0 R /Next 7 0 R /Dest [3 0 R /Fit] >>"),
         (7, "<< /Title (Zweites Kapitel) /Parent 5 0 R /Prev 6 0 R /Dest /zwei >>"),
         (8, "<< /zwei [4 0 R /XYZ 0 200 0] >>"),
         (9, "[10 0 R]"),
         (10, "<< /Type /Thread /F 11 0 R /I << /Title (Ein Artikel) >> >>"),
         (11, "<< /Type /Bead /T 10 0 R /N 11 0 R /V 11 0 R /P 3 0 R /R [10 10 190 190] >>"),
         (12, "<< /Nums [0 << /S /r >> 1 << /S /D /P (S. ) >>] >>"),
         (13, "<< /V 1.0 >>"),
         (14, "[15 0 R]"),
         (15, "<< /Type /Annot /Subtype /Text /Rect [20 20 40 40] /Contents (Notiz im Versteck) /P 3 0 R >>")]);

    /// <summary>The optional parts of <see cref="EinsOptionalPartsHidden"/> as PDF-Knead reads them (without the Web Capture information).</summary>
    private static void EinsAssertOptionalParts(PdfDocument doc)
    {
        Assert.Equal("Erstes Kapitel → 0 | Zweites Kapitel → 1", EinsOutline(doc));
        Assert.Equal(1, PdfOutline.ResolveDestination(doc, PdfName.Get("zwei")));
        var annots = doc.Pages[0].Dictionary.GetArray(PdfName.Get("Annots"))!;
        Assert.Single(annots);
        Assert.Equal("Notiz im Versteck", annots.Get(0).AsDictionary()!.GetString(PdfName.Contents)!.ToText());
        var thread = doc.Catalog!.GetArray(PdfName.Get("Threads"))!.Get(0).AsDictionary()!;
        Assert.Equal("Ein Artikel", thread.GetDictionary(PdfName.Get("I"))!.GetString(PdfName.Get("Title"))!.ToText());
        var bead = thread.GetDictionary(PdfName.Get("F"))!;
        Assert.Equal(doc.Pages[0].Id, Assert.IsType<PdfReference>(bead.GetRaw(PdfName.Get("P"))).Id);
        var labels = PageLabels.Of(doc)!;
        Assert.Equal(new PageLabel("r", "", 1), labels[0]);
        Assert.Equal(new PageLabel("D", "S. ", 1), labels[1]);
    }

    /// <summary>
    /// ISO 32000-1, 7.5.8.4, sentences 30–32 and 38 (Lesen): the optional objects a hybrid-reference file may hide — outline, destinations,
    /// article threads, page labels, Web Capture information, annotations — are found over the cross-reference stream, every one of them, and
    /// nothing is rebuilt. Read as a reader before PDF 1.5 sees the file (the main part alone), the same references count as references to the
    /// null object, as if the entries were left out: no bookmark, no annotation, no thread, no page labels, no destination — and no repair.
    /// </summary>
    [Fact]
    public void Eins_HybridFileHidingOptionalParts_AllResolve_TheMainPartAloneTreatsThemAsNull()
    {
        var hybrid = EinsOptionalPartsHidden();
        using (var doc = PdfDocument.Open(hybrid.Bytes))
        {
            Assert.False(doc.WasRepaired);
            EinsAssertOptionalParts(doc);
            Assert.Equal(1.0, doc.Catalog!.GetDictionary(PdfName.Get("SpiderInfo"))!.GetNumber(PdfName.Get("V")));
            Assert.False(doc.WasRepaired);
        }

        using var older = PdfDocument.Open(hybrid.Bytes[..(int)hybrid.MainEnd]);
        Assert.False(older.WasRepaired);
        Assert.Equal(2, older.PageCount);
        Assert.Empty(PdfOutline.Read(older));
        Assert.Null(PdfOutline.ResolveDestination(older, PdfName.Get("zwei")));
        Assert.Null(older.Pages[0].Dictionary.GetArray(PdfName.Get("Annots")));
        Assert.Null(older.Catalog!.GetArray(PdfName.Get("Threads")));
        Assert.Null(PageLabels.Of(older));
        Assert.Null(older.Catalog.GetDictionary(PdfName.Get("SpiderInfo")));
        Assert.False(older.WasRepaired);
    }

    /// <summary>
    /// ISO 32000-1, 7.5.8.4, sentences 30–32 and 38 (Fremdes): the file of <see cref="EinsOptionalPartsHidden"/> written anew — as PDF 1.4 with
    /// classic tables only and as PDF 1.7 with object and cross-reference streams — has no /XRefStm: the hidden objects are ordinary objects
    /// there, in PDF 1.4 every object reached from the catalogue is in use in the classic table, and the outline, destinations, threads, page
    /// labels and annotations are all kept. With an update instead they stay hidden as they were: the update writes none of them, a reader
    /// before PDF 1.5 still finds them free, PDF-Knead still reads them all, and the bytes before the update stay.
    /// </summary>
    [Fact]
    public void Eins_HybridFileHidingOptionalParts_WrittenAnewOrdinary_UpdatedStillHidden()
    {
        var hybrid = EinsOptionalPartsHidden();
        foreach (var version in new[] { "1.4", "1.7" })
        {
            byte[] written;
            using (var doc = PdfDocument.Open(hybrid.Bytes))
            {
                using var output = new MemoryStream();
                PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { Version = version });
                written = output.ToArray();
            }
            Assert.DoesNotContain("/XRefStm", Encoding.Latin1.GetString(written));
            using var again = PdfDocument.Open(written);
            Assert.False(again.WasRepaired);
            EinsAssertOptionalParts(again);
            if (version != "1.4") continue;
            var (view, _, _) = EinsClassicView(written);
            var reached = EinsReachable(again);
            Assert.All(reached, n => Assert.True(EinsSeenByOldReader(view, n), $"object {n} not in use in the classic table"));
        }

        var (bytes, added) = EinsAppend(hybrid.Bytes, 1);
        Assert.Equal(hybrid.Bytes, bytes[..hybrid.Bytes.Length]);
        var (classic, newest, _) = EinsClassicView(bytes);
        Assert.Equal(new[] { 1, added[0] }, newest.Keys.Order());
        Assert.All(hybrid.Hidden, n => Assert.False(EinsSeenByOldReader(classic, n), $"hidden object {n} became visible"));
        using var updated = PdfDocument.Open(bytes);
        Assert.False(updated.WasRepaired);
        EinsAssertOptionalParts(updated);
    }

    /// <summary>The numbers of all objects reached from the catalogue over references (at most 10 000).</summary>
    private static HashSet<int> EinsReachable(PdfDocument doc)
    {
        var reached = new HashSet<int>();
        var pending = new Stack<PdfObject>();
        pending.Push(doc.Trailer.GetRaw(PdfName.Root)!);
        while (pending.Count > 0 && reached.Count < 10_000)
        {
            switch (pending.Pop())
            {
                case PdfReference reference:
                    if (reached.Add(reference.Id.Number)) pending.Push(doc.GetObject(reference.Id.Number));
                    break;
                case PdfArray array:
                    for (var i = 0; i < array.Count; i++) pending.Push(array[i]);
                    break;
                case PdfStream stream:
                    pending.Push(stream.Dictionary);
                    break;
                case PdfDictionary dictionary:
                    foreach (var (_, value) in dictionary.Entries) pending.Push(value);
                    break;
            }
        }
        return reached;
    }
}
