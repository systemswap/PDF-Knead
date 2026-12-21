using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Core.Printing;
using PdfKnead.Rendering;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M1, package ed: ISO 32000-1, Annex C (C.1 and C.2, the limits of the first edition) — what PDF-Knead writes stays
/// within them, what a reader takes up to them, and what a foreign part that breaks them becomes; written from the sentences of the annex.
/// </summary>
public sealed partial class M1NormTests
{
    // ------------------------------------------------------------ helpers of the package

    /// <summary>
    /// An output that counts every byte written and keeps only the last ones: a writer can run past 10^10 bytes into it without a file of
    /// that size and without the data being held anywhere.
    /// </summary>
    private sealed class EdSink(int keep = 1 << 16) : Stream
    {
        private readonly byte[] _tail = new byte[keep];
        private int _held;

        /// <summary>All bytes written.</summary>
        public long Written { get; private set; }

        /// <summary>The last bytes written (at most the number kept).</summary>
        public byte[] Tail => _tail[(keep - _held)..];

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Written += buffer.Length;
            if (buffer.Length >= keep)
            {
                buffer[^keep..].CopyTo(_tail);
                _held = keep;
                return;
            }
            var stay = Math.Min(_held, keep - buffer.Length);
            Buffer.BlockCopy(_tail, keep - stay, _tail, keep - stay - buffer.Length, stay);
            buffer.CopyTo(_tail.AsSpan(keep - buffer.Length));
            _held = stay + buffer.Length;
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void WriteByte(byte value) => Write([value]);

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => Written;

        public override long Position
        {
            get => Written;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>A block of memory a writer only passes on: never filled, never read — it costs no memory until it is touched.</summary>
    private static byte[] EdUnread(int length) => GC.AllocateUninitializedArray<byte>(length);

    /// <summary>The offsets of the entries in use and the value behind startxref of the last classic table in <paramref name="tail"/>; null without one.</summary>
    private static (List<long> Entries, long Start)? EdClassicTable(byte[] tail)
    {
        var text = Encoding.Latin1.GetString(tail);
        var tables = Regex.Matches(text, @"(?m)^xref\r?\n");
        if (tables.Count == 0) return null;
        var table = text[tables[^1].Index..];
        var entries = Regex.Matches(table[..table.IndexOf("trailer", StringComparison.Ordinal)], @"(\d+) (\d{5}) n")
            .Select(m => long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
        var start = Regex.Match(table, @"startxref\s+(\d+)");
        return (entries, start.Success ? long.Parse(start.Groups[1].Value, CultureInfo.InvariantCulture) : -1);
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentences 2 and 3 as the writer has to keep them: a file that ran past 10^10 bytes was either refused with a message,
    /// or it ends with cross-references the limit does not apply to (a stream) — never with a classic table.
    /// </summary>
    private static void EdNoClassicTableBeyondTheLimit(Exception? refused, EdSink sink, long before = 0)
    {
        Assert.True(before + sink.Written > 10_000_000_000 || refused is not null, $"nur {before + sink.Written} Bytes: die Lage ist nicht hergestellt");
        if (refused is not null)
        {
            var limit = Assert.IsType<PdfLimitException>(refused);
            Assert.False(string.IsNullOrWhiteSpace(limit.Message));
            return;
        }
        if (EdClassicTable(sink.Tail) is not var (entries, start)) return;
        Assert.Fail($"{before + sink.Written} Bytes mit klassischer Tabelle geschrieben: startxref {start}, {entries.Count} Einträge, der größte {entries.Max()} " +
                    $"({entries.Max().ToString(CultureInfo.InvariantCulture).Length} Ziffern)");
    }

    /// <summary>The places of <paramref name="file"/> where an object identifier, „endobj“ or „endstream“ does not begin a line.</summary>
    /// <param name="offsets">The offsets of the objects to look at (as their cross-reference entries name them).</param>
    private static List<string> EdNotAtTheStartOfALine(byte[] file, IEnumerable<long> offsets)
    {
        var text = Encoding.Latin1.GetString(file);
        static bool LineStart(string text, int at) => at == 0 || text[at - 1] is '\n' or '\r';
        var wrong = new List<string>();
        foreach (var offset in offsets.Order())
        {
            var at = (int)offset;
            var identifier = Regex.Match(text[at..Math.Min(text.Length, at + 40)], @"^(\d+) (\d+) obj");
            if (!identifier.Success)
            {
                wrong.Add($"bei {at} steht keine Kennung");
                continue;
            }
            var name = identifier.Value;
            if (!LineStart(text, at)) wrong.Add($"„{name}“ mitten in der Zeile");
            var end = text.IndexOf("endobj", at, StringComparison.Ordinal);
            var stream = Regex.Match(text[at..end], @">>\s*stream\r?\n");
            if (stream.Success)
            {
                var endstream = text.LastIndexOf("endstream", end, StringComparison.Ordinal);
                if (!LineStart(text, endstream)) wrong.Add($"„endstream“ von „{name}“ mitten in der Zeile");
            }
            if (!LineStart(text, end)) wrong.Add($"„endobj“ von „{name}“ mitten in der Zeile");
        }
        return wrong;
    }

    /// <summary>The offsets of the objects a file with one classic table names as in use.</summary>
    private static List<long> EdObjectOffsets(byte[] file)
    {
        var table = EdClassicTable(file);
        Assert.NotNull(table);
        return table.Value.Entries;
    }

    // ------------------------------------------------------------ C.2, sentences 2 and 3: 10^10 bytes with a classic table

    /// <summary>
    /// The file of three objects saved with classic cross-references into a sink; its catalogue names, as /Daten, nine streams in memory of
    /// <paramref name="large"/> and then one of <paramref name="last"/> — data the writer only passes on.
    /// </summary>
    private static (Exception? Refused, EdSink Sink) EdSavedWithLargeStreams(byte[] large, byte[] last)
    {
        using var doc = PdfDocument.Open(DocumentStructureNormTests.FileOf("<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>"));
        var streams = new PdfArray();
        for (var i = 0; i < 9; i++) streams.Add(new PdfStream(new PdfDictionary(), large));
        streams.Add(new PdfStream(new PdfDictionary(), last));
        doc.Catalog!.Set(PdfName.Get("Daten"), streams);
        var sink = new EdSink();
        var refused = Record.Exception(() => PdfWriter.Write(doc, PageItem.From(doc), sink, new PdfSaveOptions
        {
            ObjectStreams = false,
            CompressStreams = false,
            ModificationTime = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
        }));
        return (refused, sink);
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentences 2 and 3 (saving with a classic table): every entry of the table names its object in ten digits, but the
    /// table itself would begin beyond 10^10 bytes — the file would be larger than a file with such a table may be. A first save measures where
    /// the last object lands; the second one makes it begin at the last offset of ten digits, so that only the table lies beyond. The save is
    /// refused with a message (or written with a cross-reference stream), not finished as a file of more than 10^10 bytes with a classic table.
    /// No file of this size: the bytes go into a sink that counts them.
    /// </summary>
    [Fact]
    public void Writer_AClassicTableBeginningBeyondTenDigits_IsRefused_ThoughEveryEntryHasTen()
    {
        var large = EdUnread(1_000_000_000);
        var (measuredRefused, measured) = EdSavedWithLargeStreams(large, EdUnread(100_000_000));
        Assert.Null(measuredRefused);
        var (entries, start) = EdClassicTable(measured.Tail) ?? throw new InvalidOperationException("keine klassische Tabelle");
        Assert.True(entries.Max() < PdfLimits.MaxTableOffset && start < PdfLimits.MaxTableOffset, $"{entries.Max()}, {start}");

        var (refused, sink) = EdSavedWithLargeStreams(large, EdUnread(100_000_000 + (int)(PdfLimits.MaxTableOffset - entries.Max())));
        if (refused is null && EdClassicTable(sink.Tail) is var (written, _))
            Assert.True(written.Max() <= PdfLimits.MaxTableOffset, $"ein Eintrag mit mehr als zehn Ziffern: {written.Max()}");
        EdNoClassicTableBeyondTheLimit(refused, sink);
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentences 2 and 3 (appending with a classic table): ten new streams of 1.1 GB each are appended to a small file —
    /// each begins within ten digits, the last one at about 9.9 · 10^9; the table of the update would begin beyond 10^10 bytes. The update is
    /// refused with a message (or written with a cross-reference stream), not finished with a classic table behind the limit. No file of
    /// this size: the bytes go into a sink that counts them.
    /// </summary>
    [Fact]
    public void Append_AClassicTableBeginningBeyondTenDigits_IsRefused_ThoughEveryEntryHasTen()
    {
        // with the comment line of binary bytes behind the header (7.5.2): an update to a file without it encodes its streams as text,
        // and the unread blocks would shrink to a line of „z“ (docs/FEHLERGEDAECHTNIS.md, No. 1378)
        using var doc = PdfDocument.Open(TestFiles.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            [3] = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>",
        }));
        Assert.False(doc.NewestXRefIsStream);
        var update = new IncrementalUpdate(doc);
        var data = EdUnread(1_100_000_000);
        for (var i = 0; i < 10; i++) update.Add(new PdfStream(new PdfDictionary(), data));
        var sink = new EdSink();
        var refused = Record.Exception(() => update.WriteTo(sink));
        // every new stream begins within ten digits; only the cross-reference stream written in place of the table lies beyond
        Assert.All(update.Offsets.Where(o => o.Key <= 13).Select(o => o.Value), offset => Assert.True(offset <= PdfLimits.MaxTableOffset, $"{offset}"));
        EdNoClassicTableBeyondTheLimit(refused, sink);
    }

    /// <summary>A file of one page whose single content stream holds <paramref name="length"/> bytes that are never read.</summary>
    private static byte[] EdFileWithLargeContent(int length)
    {
        var head = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<long>();
        foreach (var body in (string[])["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                     "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>"])
        {
            offsets.Add(head.Length);
            head.Append(CultureInfo.InvariantCulture, $"{offsets.Count} 0 obj\n{body}\nendobj\n");
        }
        offsets.Add(head.Length);
        head.Append(CultureInfo.InvariantCulture, $"4 0 obj\n<< /Length {length} >>\nstream\n");
        var tail = new StringBuilder("\nendstream\nendobj\n");
        var table = head.Length + length + tail.Length;
        tail.Append("xref\n0 5\n0000000000 65535 f \n");
        foreach (var offset in offsets) tail.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        tail.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
        var file = EdUnread(head.Length + length + tail.Length);
        Encoding.Latin1.GetBytes(head.ToString()).CopyTo(file, 0);
        Encoding.Latin1.GetBytes(tail.ToString()).CopyTo(file, head.Length + length);
        return file;
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentences 2 and 3 (the classic table the print job writes of its own, the end of <see cref="SheetPdf"/>): ten pages of
    /// 1 GB content each on one sheet — the objects of the sheet after them begin beyond ten digits. The sheets are refused with a message (or
    /// written with a cross-reference stream), not given a classic table whose entries or start lie beyond 10^10. No file of this size: the
    /// source lies in memory that is never filled, the sheets go into a sink that counts them.
    /// </summary>
    [Fact]
    public void PrintSheets_AnObjectBeyondTenDigits_IsNotNamedInTheirClassicTable()
    {
        using var doc = PdfDocument.Open(EdFileWithLargeContent(1 << 30));
        PrintPage[] pages = [.. Enumerable.Repeat(new PrintPage(doc, doc.Pages[0]), 10)];
        var sheet = new PrintSheet(595, 842, [.. Enumerable.Range(0, 10).Select(i => new SheetPlacement(i, 0, 0, 1, 200, 200))]);
        var sink = new EdSink();
        var refused = Record.Exception(() => SheetPdf.Write(pages, [sheet], null, sink));
        EdNoClassicTableBeyondTheLimit(refused, sink);
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentences 2 and 3 (the classic table of „Als Bild sichern“, <see cref="RasterPdfBuilder.Finish"/>): ten page images of
    /// 1 GiB each — the objects after them begin beyond ten digits. The file is refused with a message (or written with a cross-reference
    /// stream), not given a classic table whose entries or start lie beyond 10^10. No file of this size: the images lie in memory that is
    /// never filled, the file goes into a sink that counts it.
    /// </summary>
    [Fact]
    public void ImagePdf_AnObjectBeyondTenDigits_IsNotNamedInItsClassicTable()
    {
        var image = EdUnread(1 << 30);
        var sink = new EdSink();
        var builder = new RasterPdfBuilder(sink);
        for (var i = 0; i < 10; i++) builder.AddPage(10, 10, image, "DCTDecode", 1, 1);
        var refused = Record.Exception(builder.Finish);
        EdNoClassicTableBeyondTheLimit(refused, sink);
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentences 2 and 3 (a foreign file) with S-A A79 (the entries of a classic table are read as tokens, also where an entry
    /// is not 20 bytes long): the entry of object 4 names its offset in eleven digits with a leading zero — a small offset. Object 4 stands twice
    /// in the file: at that offset, and once more further on, where a rebuild of the table would find it last. The object read is the one at
    /// the offset of the entry, and the table is not rebuilt.
    /// </summary>
    [Fact]
    public void Foreign_AnEntryOfElevenDigitsWithALeadingZero_ReadsTheObjectAtItsOffset_NotTheOneARebuildFinds()
    {
        var text = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        foreach (var body in (string[])["<< /Type /Catalog /Pages 2 0 R /Wert 4 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                     "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>", "(aus der Tabelle)"])
        {
            offsets.Add(text.Length);
            text.Append(CultureInfo.InvariantCulture, $"{offsets.Count} 0 obj\n{body}\nendobj\n");
        }
        text.Append("4 0 obj\n(aus dem Neuaufbau)\nendobj\n");
        var table = text.Length;
        text.Append("xref\n0 5\n0000000000 65535 f \n");
        for (var i = 0; i < 3; i++) text.Append(CultureInfo.InvariantCulture, $"{offsets[i]:D10} 00000 n \n");
        text.Append(CultureInfo.InvariantCulture, $"0{offsets[3]:D10} 00000 n \n");
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");

        using var doc = PdfDocument.Open(Encoding.Latin1.GetBytes(text.ToString()));
        Assert.False(doc.WasRepaired);
        Assert.Equal(1, doc.PageCount);
        Assert.Equal("aus der Tabelle", doc.Catalog!.GetString(PdfName.Get("Wert"))?.ToText());
    }

    // ------------------------------------------------------------ C.2, sentence 39 (writing): no line of the metadata begins with endstream

    /// <summary>The title of <see cref="Writer_ATitleWithALineBeginningWithEndstream_LeavesNoSuchLineInTheMetadataStream"/>.</summary>
    private const string EdTitle = "Erste Zeile\nendstream zweite Zeile";

    /// <summary>A metadata packet with a title and a metadata date of 2020.</summary>
    private const string EdXmp =
        "<?xpacket begin=\"\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
        "<rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\">" +
        "<dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">Alter Titel</rdf:li></rdf:Alt></dc:title><xmp:MetadataDate>2020-01-01T00:00:00Z</xmp:MetadataDate>" +
        "</rdf:Description></rdf:RDF></x:xmpmeta>\n<?xpacket end=\"w\"?>";

    /// <summary>
    /// ISO 32000-1, C.2, sentence 39 (inside the data of a stream, only its closing line starts with the keyword endstream), for the
    /// metadata stream PdfKnead writes: a title with a line break whose second line begins with the word endstream, given in the properties of
    /// the document — saved normally into a file without metadata (a new packet) and into one with a packet (the title set in it), taken from
    /// an information dictionary that is in force over the packet, and saved as PDF/A-2b (the packet built from the information). No line of
    /// the stored data of the metadata stream begins with endstream, and the title read from the packet is the one given, line break included.
    /// </summary>
    [Theory]
    [InlineData("neu")]
    [InlineData("im Paket")]
    [InlineData("aus dem Informationsverzeichnis")]
    [InlineData("PDF/A")]
    public void Writer_ATitleWithALineBeginningWithEndstream_LeavesNoSuchLineInTheMetadataStream(string way)
    {
        var objects = new Dictionary<int, object>
        {
            [1] = way == "neu" || way == "PDF/A" ? "<</Type/Catalog/Pages 2 0 R>>" : "<</Type/Catalog/Pages 2 0 R/Metadata 5 0 R>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            [3] = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]/Resources<<>>/Contents 4 0 R>>",
            [4] = ("", "0 0 1 rg 20 20 60 60 re f"),
            [5] = ("/Type/Metadata/Subtype/XML", EdXmp),
            [6] = "<</Title(Erste Zeile\\nendstream zweite Zeile)/ModDate(D:20250101000000Z)>>",
        };
        var file = TestFiles.Build(objects, way == "aus dem Informationsverzeichnis" ? "/Info 6 0 R" : "");
        var options = way switch
        {
            "aus dem Informationsverzeichnis" => new PdfSaveOptions(),
            "PDF/A" => new PdfSaveOptions { DocumentTitle = EdTitle, PdfA = PdfAConformance.A2b },
            _ => new PdfSaveOptions { DocumentTitle = EdTitle },
        };
        using var saved = PdfDocument.Open(P3tSave(file, options));
        var xmp = Assert.IsType<PdfStream>(saved.Catalog!.Get(PdfName.Get("Metadata")));
        var stored = saved.GetRawStreamData(xmp);
        var lines = Encoding.UTF8.GetString(stored).Split(['\r', '\n']);
        Assert.DoesNotContain(lines, line => line.StartsWith("endstream", StringComparison.Ordinal));
        Assert.Equal(EdTitle, XmpEditor.ReadInfo(saved.GetStreamData(xmp))?.Title?.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------ C.2, sentence 5 (second part): the writer stays within Table C.1

    /// <summary>
    /// ISO 32000-1, C.2, sentence 5 (second part) with the row of the string in a content stream (32 767 bytes; it binds content streams only):
    /// a new single-line text field holding 20 000 times the same character, no break, saved. No string in the content of its appearance is longer
    /// than 32 767 bytes; the strings together still show all 20 000 glyphs (two bytes each).
    /// </summary>
    [Fact]
    public void Writer_ASingleLineTextFieldOf20000Characters_ShowsNoStringLongerThan32767Bytes()
    {
        var spec = new FieldSpec { Kind = FormFieldKind.Text, Name = "Eingabe", FontSize = 10 };
        var field = new FieldElement { Rect = new PdfRectangle(20, 700, 580, 720), Value = new string('x', 20000), Spec = spec };
        using var saved = PdfDocument.Open(P3tSave(P3tOnePage(), null, doc => [PageItem.From(doc)[0].WithElements([field])]));
        var annots = Assert.IsType<PdfArray>(saved.Pages[0].Dictionary.Get(PdfName.Get("Annots")));
        var widget = Enumerable.Range(0, annots.Count).Select(i => annots.Get(i) as PdfDictionary)
            .Single(a => a?.GetName(PdfName.Get("Subtype"))?.Value == "Widget")!;
        var appearance = Assert.IsType<PdfStream>(widget.GetDictionary(PdfName.Get("AP"))!.Get(PdfName.Get("N")));

        var strings = new List<int>();
        void Collect(PdfObject? operand)
        {
            if (operand is PdfString s) strings.Add(s.Bytes.Length);
            else if (operand is PdfArray array)
                for (var i = 0; i < array.Count; i++) Collect(array[i]);
        }
        var parser = new ContentParser(saved.GetStreamData(appearance));
        for (var op = parser.Next(); op is not null; op = parser.Next())
            if (op is "Tj" or "TJ" or "'" or "\"")
                foreach (var operand in parser.Operands) Collect(operand.Object);
        Assert.NotEmpty(strings);
        Assert.True(strings.Max() <= 32767, $"die längste Zeichenkette hat {strings.Max()} Bytes");
        Assert.True(strings.Sum() >= 2 * 20000, $"{strings.Sum()} Bytes in allen Zeichenketten");
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentence 5 (second part) with the row of the real (Table C.1), on the way „Drucken als PDF“ (<see cref="SheetPdf.Save"/>):
    /// the content of the page printed holds, as the operand of w, a number of 40 digits — beyond the table. Decided for M1 (keeping the file goes
    /// before the recommendation): a foreign value stays as saving keeps it. In the content of the page on the saved sheet the operand still has
    /// the value 10^39.
    /// </summary>
    [Fact]
    public void PrintAsPdf_ANumberBeyondTheTableInThePageContent_KeepsItsValueOnTheSheet()
    {
        var content = "0 G 1" + new string('0', 39) + " w 20 20 60 60 re S";
        using var original = PdfDocument.Open(DocumentStructureNormTests.FileOf("<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream"));
        Assert.False(original.WasRepaired);
        PrintPage[] pages = [new(original, original.Pages[0])];
        var sheet = new PrintSheet(200, 200, [new SheetPlacement(0, 0, 0, 1, 200, 200)]);
        var path = Path.Combine(Directory.CreateTempSubdirectory("pdf-knead-test-").FullName, "bogen.pdf");
        SheetPdf.Save(pages, [sheet], null, path);

        using var saved = PdfDocument.Open(File.ReadAllBytes(path));
        var xobjects = saved.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!;
        var form = Assert.IsType<PdfStream>(xobjects.Get(Assert.Single(xobjects.Entries).Key));
        var parser = new ContentParser(saved.GetStreamData(form));
        double? width = null;
        for (var op = parser.Next(); op is not null; op = parser.Next())
            if (op == "w") width = parser.Operands[0].Number;
        Assert.Equal(1e39, width);
    }

    // ------------------------------------------------------------ C.2, Table C.1: the integer and the real

    /// <summary>The digits of ±3.403 · 10^38 written out (39 digits before the point).</summary>
    private static readonly string EdLargestReal = "3403" + new string('0', 35) + ".0";

    /// <summary>The digits of ±1.175 · 10^−38 written out (37 zeros after the point, then 1175).</summary>
    private static readonly string EdSmallestReal = "0." + new string('0', 37) + "1175";

    /// <summary>
    /// ISO 32000-1, C.2, sentences 7–15, 23 and 24 (Table C.1: the integer from −2 147 483 648 to 2 147 483 647; the real up to about
    /// ±3.403 · 10^38, the nonzero real closest to 0 about ±1.175 · 10^−38, about five significant decimal digits) with sentence 4 (a reader
    /// takes these): a dictionary holds the two integers at the limits, the four reals at the limits written out without an exponent, and a real
    /// with five decimal places. Each is read with its kind — integer or real — and its value; the reals closest to 0 are not taken for 0.
    /// </summary>
    [Fact]
    public void Reader_TheNumbersAtTheLimitsOfTableC1_AreReadWithTheirKindAndValue()
    {
        var dict = Assert.IsType<PdfDictionary>(P3tParse(
            $"<< /A 2147483647 /B -2147483648 /C {EdLargestReal} /D -{EdLargestReal} /E {EdSmallestReal} /F -{EdSmallestReal} /G 3.14159 >>"));
        PdfObject? Get(string key) => dict.Get(PdfName.Get(key));
        Assert.Equal(2147483647L, Assert.IsType<PdfInteger>(Get("A")).Value);
        Assert.Equal(-2147483648L, Assert.IsType<PdfInteger>(Get("B")).Value);
        var wrong = new List<string>();
        foreach (var (key, expected) in (ReadOnlySpan<(string, double)>)[("C", 3.403e38), ("D", -3.403e38), ("E", 1.175e-38), ("F", -1.175e-38), ("G", 3.14159)])
        {
            if (Get(key) is not PdfReal real) wrong.Add($"/{key}: {Get(key)?.GetType().Name}");
            else if (Math.Abs(real.Value - expected) > Math.Abs(expected) * 1e-9) wrong.Add($"/{key}: {real.Value.ToString("R", CultureInfo.InvariantCulture)}");
        }
        Assert.True(wrong.Count == 0, string.Join("; ", wrong));
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentences 7–15, 23 and 24 (Table C.1) with sentence 5 (second part: a writer stays within it): a real at a limit of the
    /// table — ±3.403 · 10^38, ±1.175 · 10^−38 — and one with five decimal places, written by the serializer and read again. The text has no
    /// exponent (PDF knows none) and is a real or an integer within the integer limits — a written-out real beyond 2^31 without a point would
    /// be an integer beyond the table; read again it is the value to the five significant digits the table gives.
    /// </summary>
    [Theory]
    [InlineData(3.403e38)]
    [InlineData(-3.403e38)]
    [InlineData(1.175e-38)]
    [InlineData(-1.175e-38)]
    [InlineData(3.14159)]
    public void Writer_TheRealsAtTheLimitsOfTableC1_AreWrittenAsRealsAndReadBackWithTheirValue(double value)
    {
        var text = PdfSerializer.FormatReal(value);
        Assert.DoesNotContain('E', text.ToUpperInvariant());
        Assert.True(text.Contains('.') || long.TryParse(text, CultureInfo.InvariantCulture, out var integer) && integer is >= int.MinValue and <= int.MaxValue,
            $"„{(text.Length > 24 ? text[..24] + "…" : text)}“ ({text.Length} Zeichen) ist ohne Punkt eine ganze Zahl außerhalb der Grenzen der Tabelle");
        var read = P3tParse(text);
        var back = read switch { PdfReal r => r.Value, PdfInteger i => i.Value, _ => double.NaN };
        Assert.True(Math.Abs(back - value) <= Math.Abs(value) * 1e-5, $"„{text}“ gelesen als {back.ToString("R", CultureInfo.InvariantCulture)}");
    }

    // ------------------------------------------------------------ C.2, Table C.1: the indirect object

    /// <summary>
    /// ISO 32000-1, C.2, sentences 16–19 and 25–29 (Table C.1: at most 8 388 607 indirect objects) at the limit itself: the catalogue refers to an
    /// object numbered 8 388 607, named in a classic table with a subsection of its own at that number, or in a cross-reference stream whose
    /// /Index has the same subsection. The object is read; the table is not rebuilt.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reader_AnObjectNumbered8388607_IsRead(bool stream)
    {
        const int number = PdfLimits.MaxObjectNumber;
        var file = new MemoryStream();
        void W(string s) => file.Write(Encoding.Latin1.GetBytes(s));
        W("%PDF-1.7\n");
        var offsets = new List<long>();
        foreach (var body in (string[])[$"<< /Type /Catalog /Pages 2 0 R /Wert {number} 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                     "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>"])
        {
            offsets.Add(file.Position);
            W($"{offsets.Count} 0 obj\n{body}\nendobj\n");
        }
        var last = file.Position;
        W($"{number} 0 obj\n(am Rand)\nendobj\n");
        var table = file.Position;
        if (!stream)
        {
            W("xref\n0 4\n0000000000 65535 f \n");
            foreach (var offset in offsets) W($"{offset:D10} 00000 n \n");
            W($"{number} 1\n{last:D10} 00000 n \n");
            W($"trailer\n<< /Size {number + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
        }
        else
        {
            var rows = new MemoryStream();
            void Row(int type, long field2, int field3)
            {
                rows.WriteByte((byte)type);
                for (var k = 3; k >= 0; k--) rows.WriteByte((byte)(field2 >> (8 * k)));
                rows.WriteByte((byte)(field3 >> 8));
                rows.WriteByte((byte)field3);
            }
            Row(0, 0, 65535);
            foreach (var offset in offsets) Row(1, offset, 0);
            Row(1, table, 0);
            Row(1, last, 0);
            W($"4 0 obj\n<< /Type /XRef /Size {number + 1} /Index [0 5 {number} 1] /W [1 4 2] /Root 1 0 R /Length {rows.Length} >>\nstream\n");
            file.Write(rows.ToArray());
            W($"\nendstream\nendobj\nstartxref\n{table}\n%%EOF\n");
        }

        using var doc = PdfDocument.Open(file.ToArray());
        Assert.False(doc.WasRepaired);
        Assert.Equal(stream, doc.NewestXRefIsStream);
        Assert.Equal("am Rand", doc.Catalog!.GetString(PdfName.Get("Wert"))?.ToText());
    }

    // ------------------------------------------------------------ C.2, sentence 38: identifiers, endobj and endstream at the start of a line

    /// <summary>
    /// ISO 32000-1, C.2, sentence 38 (a line begins with each object identifier, each endobj and each endstream), for the main writer: a file
    /// with objects with and without a stream, saved without packing and without object streams. Before every object identifier „n g obj“ the
    /// cross-reference table names, before its „endobj“ and before the „endstream“ of a stream stands an end of line.
    /// </summary>
    [Fact]
    public void Writer_EveryObjectIdentifierEndobjAndEndstream_BeginsALine()
    {
        var copy = P3tSave(P3tOnePage("/S 6 0 R", "/Font", "<< /Length 6 >>\nstream\nabcdef\nendstream", "<< /Leer true >>"),
            new PdfSaveOptions { CompressStreams = false, ObjectStreams = false });
        var offsets = EdObjectOffsets(copy);
        Assert.True(offsets.Count >= 6);
        Assert.Contains(offsets, o => Regex.IsMatch(Encoding.Latin1.GetString(copy, (int)o, Math.Min(400, copy.Length - (int)o)), @"^\d+ \d+ obj[\s\S]*?\bstream\r?\n"));
        var wrong = EdNotAtTheStartOfALine(copy, offsets);
        Assert.True(wrong.Count == 0, string.Join("; ", wrong));
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentence 38, for appending (<see cref="IncrementalUpdate.WriteTo"/>): a stream and a dictionary appended to a file whose
    /// last byte is no end of line (it ends with „%%EOF“). The first identifier of the update begins a line of its own, and so do every other
    /// identifier, „endobj“ and „endstream“ of the new objects; the file reads without being rebuilt.
    /// </summary>
    [Fact]
    public void Append_ToAFileWithoutAFinalEndOfLine_IdentifiersEndobjAndEndstreamBeginALine()
    {
        var full = DocumentStructureNormTests.FileOf("<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>");
        var original = full[..^1];
        Assert.Equal((byte)'F', original[^1]);
        byte[] updated;
        IReadOnlyDictionary<int, long> offsets;
        using (var doc = PdfDocument.Open(original))
        {
            var update = new IncrementalUpdate(doc);
            update.Add(new PdfStream(TestPdf.Dict(("Type", TestPdf.N("Probe"))), "Anhang"u8.ToArray()));
            update.Add(TestPdf.Dict(("Art", TestPdf.N("Ohne"))));
            using var output = new MemoryStream();
            update.WriteTo(output);
            updated = output.ToArray();
            offsets = update.Offsets;
        }
        var wrong = EdNotAtTheStartOfALine(updated, offsets.Values);
        Assert.True(wrong.Count == 0, string.Join("; ", wrong));
        using var reopened = PdfDocument.Open(updated);
        Assert.False(reopened.WasRepaired);
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentence 38 (a foreign part): a file in which identifier, value and endobj of an object stand in one line, two objects
    /// share a line, and endstream follows the data of a stream in the same line. Saved without packing and without object streams, the copy has
    /// every identifier, endobj and endstream at the start of a line, and the stream keeps its data.
    /// </summary>
    [Fact]
    public void Foreign_IdentifiersEndobjAndEndstreamWithinALine_BeginALineInTheCopy()
    {
        var text = new StringBuilder("%PDF-1.7\n");
        var offsets = new long[6];
        void Object(int n, string body, bool newLine = true)
        {
            offsets[n] = text.Length;
            text.Append(CultureInfo.InvariantCulture, $"{n} 0 obj {body} endobj").Append(newLine ? "\n" : " ");
        }
        Object(1, "<< /Type /Catalog /Pages 2 0 R /S 4 0 R /Zahl 5 0 R >>");
        Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", newLine: false);
        Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>");
        Object(4, "<< /Length 6 >> stream\nabcdef endstream");
        Object(5, "42");
        var table = text.Length;
        text.Append("xref\n0 6\n0000000000 65535 f \n");
        for (var i = 1; i <= 5; i++) text.Append(CultureInfo.InvariantCulture, $"{offsets[i]:D10} 00000 n \n");
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
        var file = Encoding.Latin1.GetBytes(text.ToString());
        using (var doc = PdfDocument.Open(file))
            Assert.False(doc.WasRepaired);

        var copy = P3tSave(file, new PdfSaveOptions { CompressStreams = false, ObjectStreams = false });
        var wrong = EdNotAtTheStartOfALine(copy, EdObjectOffsets(copy));
        Assert.True(wrong.Count == 0, string.Join("; ", wrong));
        using var saved = PdfDocument.Open(copy);
        Assert.Equal("abcdef"u8.ToArray(), saved.GetStreamData(saved.Catalog!.GetStream(PdfName.Get("S"))!));
        Assert.Equal(42, saved.Catalog!.GetInteger(PdfName.Get("Zahl")));
    }

    // ------------------------------------------------------------ C.1, sentence 4: an intermediate result beyond the largest real

    /// <summary>
    /// ISO 32000-1, C.1, sentence 4 (a computation whose intermediate results exceed a limit is an error), with the tolerance decided for it: a
    /// calculator function multiplies its input twice by 10^300 — beyond the largest real — and subtracts the result from itself; it shades a
    /// page from left to right. The function gives a finite value within its /Range for every input, the page is drawn without an exception, and
    /// the reader reports nothing.
    /// </summary>
    [Fact]
    public void Reader_ACalculatorFunctionWhoseIntermediateResultOverflows_GivesAFiniteValueInItsRange_AndThePageIsDrawn()
    {
        var huge = "1" + new string('0', 300);
        var file = TestFiles.Build(new()
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            [3] = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 100 100]/Resources<</Shading<</Sh0 6 0 R>>>>/Contents 4 0 R>>",
            [4] = ("", "/Sh0 sh"),
            [5] = ("/FunctionType 4/Domain[0 1]/Range[0 1]", $"{{ {huge} mul {huge} mul dup sub }}"),
            [6] = "<</ShadingType 2/ColorSpace/DeviceGray/Coords[0 0 100 0]/Function 5 0 R/Extend[true true]>>",
        });
        using var doc = PdfDocument.Open(file);
        var function = PdfFunction.Create(doc.GetObject(5)!, doc);
        Assert.NotNull(function);
        var output = new double[1];
        foreach (var x in (double[])[0, 1e-6, 0.5, 1])
        {
            function.Evaluate([x], output);
            Assert.True(double.IsFinite(output[0]) && output[0] is >= 0 and <= 1, $"f({x}) = {output[0]}");
        }
        using var drawn = E1tDrawn(doc);
        Assert.Equal(100, drawn.Width);
        Assert.Empty(doc.Problems);
    }

    // ------------------------------------------------------------ C.2, sentences 34 and 35: the size of the page and its unit

    /// <summary>
    /// ISO 32000-1, C.2, sentence 34 (the minimum page size is 3 by 3 units, the maximum 14 400 by 14 400, and a reader takes files that keep
    /// it): a page of 3 by 3 and one of 14 400 by 14 400 units, the left half filled red. Each is read with its size and drawn at it — the image
    /// has the size of the page at the scale, its left half red and its right half white.
    /// </summary>
    [Theory]
    [InlineData(3.0, 20.0)]
    [InlineData(14400.0, 0.01)]
    public void Reader_APageOf3Or14400Units_IsReadAndDrawnAtItsSize(double side, double scale)
    {
        var half = side / 2;
        var content = string.Create(CultureInfo.InvariantCulture, $"1 0 0 rg 0 0 {half} {side} re f");
        using var doc = PdfDocument.Open(DocumentStructureNormTests.FileOf("<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            string.Create(CultureInfo.InvariantCulture, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {side} {side}] /Contents 4 0 R >>"),
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream"));
        var page = doc.Pages[0];
        Assert.Equal((side, side), (page.Width, page.Height));
        using var drawn = SkiaRenderer.RenderPage(PageInterpreter.Build(doc, page), doc, page, scale, new ImageCache());
        var pixels = (int)Math.Round(side * scale);
        Assert.InRange(drawn.Width, pixels - 1, pixels + 1);
        Assert.InRange(drawn.Height, pixels - 1, pixels + 1);
        var left = drawn.GetPixel(drawn.Width / 4, drawn.Height / 2);
        var right = drawn.GetPixel(drawn.Width * 3 / 4, drawn.Height / 2);
        Assert.True(left is { Red: > 200, Green: < 60, Blue: < 60 }, $"links {left}");
        Assert.True(right is { Red: > 200, Green: > 200, Blue: > 200 }, $"rechts {right}");
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentence 35 (a file older than PDF 1.6 has no other unit than 1/72 inch), with the tolerance decided for it
    /// (measured at the reference readers: the unit acts in every version of the file): a file with the header %PDF-1.5 whose page of 300 by 200
    /// has /UserUnit 2. The page is read twice as large as its media box, 600 by 400.
    /// </summary>
    [Fact]
    public void Reader_UserUnitInAFileOfVersion15_MakesThePageThatManyTimesItsBox()
    {
        var file = DocumentStructureNormTests.FileOf("<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 200] /UserUnit 2 >>");
        "%PDF-1.5"u8.CopyTo(file);
        using var doc = PdfDocument.Open(file);
        Assert.Equal("1.5", doc.HeaderVersion.ToString());
        var page = doc.Pages[0];
        Assert.Equal(2, page.UserUnit);
        Assert.Equal((600.0, 400.0), (page.Width, page.Height));
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentence 34 (the largest page is 14 400 by 14 400 units) at the limit itself, for the PDF/A-2 copy: a page of exactly
    /// 14 400 by 14 400 units with a crop box of the same size. The copy keeps the unit (no /UserUnit other than 1) and both boxes as they were —
    /// only a page beyond the limit is given a larger unit.
    /// </summary>
    [Fact]
    public void Writer_PdfA2_APageOfExactly14400Units_KeepsItsUnitAndItsBoxes()
    {
        const string content = "0 0 1 rg 0 0 7200 7200 re f";
        var file = DocumentStructureNormTests.FileOf("<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 14400 14400] /CropBox [0 0 14400 14400] /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        using var saved = PdfDocument.Open(P3tSave(file, new PdfSaveOptions { PdfA = PdfAConformance.A2b }));
        var page = saved.Pages[0];
        Assert.Equal(1, page.UserUnit);
        Assert.Equal(new PdfRectangle(0, 0, 14400, 14400), page.MediaBox);
        Assert.Equal(new PdfRectangle(0, 0, 14400, 14400), page.CropBox);
        Assert.Equal((14400.0, 14400.0), (page.Width, page.Height));
    }

    // ------------------------------------------------------------ C.2, sentence 39 (reading): a line beginning with endstream in the data

    /// <summary>
    /// ISO 32000-1, C.2, sentence 39 (inside the data of a stream, only its closing line starts with the keyword endstream — so that a reader
    /// that has to find the end without a usable /Length finds it at such a line), for a reader faced with a file that breaks it: a stream with a
    /// wrong /Length whose second line of data begins with endstream. The data read end before that line (its end of line not counted); the
    /// object after the stream and the page are read as they stand.
    /// </summary>
    [Fact]
    public void Reader_AStreamWithAWrongLength_EndsAtTheFirstLineBeginningWithEndstream()
    {
        var file = P3tOnePage("/S 6 0 R /Nach 7 0 R", "/Font", "<< /Length 999 >>\nstream\nerste Zeile\nendstream mitten in den Daten\nletzte Zeile\nendstream",
            "<< /Gelesen true >>");
        using var doc = PdfDocument.Open(file);
        Assert.Equal("erste Zeile"u8.ToArray(), doc.GetStreamData(doc.Catalog!.GetStream(PdfName.Get("S"))!));
        Assert.Equal(true, doc.Catalog!.GetDictionary(PdfName.Get("Nach"))?.GetBoolean(PdfName.Get("Gelesen")));
        Assert.Equal("Hallo", P3tText(doc));
    }
}
