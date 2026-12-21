using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.IO;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Parsing;
using PdfKnead.Core.Pdf.Security;
using PdfKnead.Core.Pdf.Text;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M3, package p1: ISO 32000-2, 7.5.1 to 7.5.5 (the organisation of the file, its header, the cross-reference table and
/// the trailer) and Annex I.2 (version numbers) — what a reader takes, what PDF-Knead writes, and what becomes of a foreign part that breaks a
/// rule; written from the sentences of the standard.
/// </summary>
public sealed partial class M3NormTests
{
    // ------------------------------------------------------------ helpers of the package

    /// <summary>Header line and binary comment (ISO 32000-2, 7.5.2).</summary>
    private const string P1Head = "%PDF-1.7\n%âãÏÓ\n";

    /// <summary>The entry of object 0, head of the list of free objects (ISO 32000-2, 7.5.4), 20 bytes.</summary>
    private const string P1Free0 = "0000000000 65535 f \n";

    /// <summary>The bytes of a text of one character per byte (Latin-1).</summary>
    private static byte[] P1Bytes(string text) => Encoding.Latin1.GetBytes(text);

    /// <summary>The entry of an object in use at <paramref name="offset"/>, generation 0, 20 bytes (ISO 32000-2, 7.5.4).</summary>
    private static string P1InUse(long offset) => offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n";

    /// <summary>A file as text: <paramref name="head"/>, then each object (number and body) on lines of its own; where each object begins.</summary>
    private static (StringBuilder Text, Dictionary<int, long> At) P1Objects(string head, params (int Number, string Body)[] objects)
    {
        var text = new StringBuilder(head);
        var at = new Dictionary<int, long>();
        foreach (var (number, body) in objects)
        {
            at[number] = text.Length;
            text.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n{body}\nendobj\n");
        }
        return (text, at);
    }

    /// <summary>
    /// The catalogue (1), the page tree (2) and one page (3); each carries /Probe with its own number, so that a test sees which definition a
    /// reader took.
    /// </summary>
    /// <param name="catalogueExtra">Further entries of the catalogue.</param>
    private static (int Number, string Body)[] P1ThreeObjects(string catalogueExtra = "") =>
    [
        (1, $"<< /Type /Catalog /Pages 2 0 R /Probe 1{catalogueExtra} >>"),
        (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /Probe 2 >>"),
        (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Probe 3 >>"),
    ];

    /// <summary>
    /// Ends the file with one classic cross-reference section of a single subsection from 0 (every number up to the highest; a number without
    /// object free), its trailer, „startxref“ and „%%EOF“.
    /// </summary>
    /// <param name="trailer">The entries of the trailer; null: /Size one above the highest number and /Root 1 0 R.</param>
    private static byte[] P1WithTable(StringBuilder text, Dictionary<int, long> at, string? trailer = null)
    {
        var last = at.Keys.Max();
        var xref = text.Length;
        text.Append(CultureInfo.InvariantCulture, $"xref\n0 {last + 1}\n").Append(P1Free0);
        for (var n = 1; n <= last; n++) text.Append(at.TryGetValue(n, out var offset) ? P1InUse(offset) : P1Free0);
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< {trailer ?? $"/Size {last + 1} /Root 1 0 R"} >>\nstartxref\n{xref}\n%%EOF\n");
        return P1Bytes(text.ToString());
    }

    /// <summary>The value of /Probe of an object of the document; null if it is no dictionary or has none.</summary>
    private static long? P1Probe(PdfDocument doc, int number) => (doc.GetObject(number) as PdfDictionary)?.GetInteger(PdfName.Get("Probe"));

    /// <summary>
    /// The cross-references of <paramref name="file"/> name each object 1 to <paramref name="last"/> at the place it was written, and the document
    /// reads it there: as stated, not repaired, the /Probe of each object its number, one page.
    /// </summary>
    private static void P1EachAtItsPlace(byte[] file, Dictionary<int, long> at, int last)
    {
        using (var source = PdfSource.FromBytes(file))
        {
            var table = XRefReader.Read(source, 0);
            for (var n = 1; n <= last; n++) Assert.Equal(new XRefEntry(XRefEntryType.InFile, at[n], 0), table.Entries[n]);
        }
        using var doc = PdfDocument.Open(file);
        Assert.False(doc.WasRepaired, string.Join(" | ", doc.Problems));
        for (var n = 1; n <= last; n++) Assert.Equal(n, P1Probe(doc, n));
        Assert.Equal(1, doc.PageCount);
    }

    /// <summary>
    /// An output that counts every byte written and keeps only the last ones: a writer can run past 10^10 bytes into it without a file of that
    /// size and without the data being held anywhere.
    /// </summary>
    private sealed class P1Sink(int keep = 1 << 16) : Stream
    {
        private readonly byte[] _tail = new byte[keep];
        private int _held;

        /// <summary>All bytes written.</summary>
        public long Written { get; private set; }

        /// <summary>The last bytes written (at most the number kept), as text of one character per byte.</summary>
        public string Tail => Encoding.Latin1.GetString(_tail, keep - _held, _held);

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

    /// <summary>
    /// The file of three objects saved without object streams as <paramref name="version"/> into a sink; its catalogue names, as /Daten, ten
    /// streams of 1.05 · 10^9 bytes each (one block of memory that is never filled — the writer only passes it on), so that the file grows past
    /// 10^10 bytes.
    /// </summary>
    private static (Exception? Refused, P1Sink Sink) P1SavedBeyondTheTableLimit(string version)
    {
        var (text, at) = P1Objects(P1Head, P1ThreeObjects());
        using var doc = PdfDocument.Open(P1WithTable(text, at));
        var data = GC.AllocateUninitializedArray<byte>(1_050_000_000);
        var streams = new PdfArray();
        for (var i = 0; i < 10; i++) streams.Add(new PdfStream(new PdfDictionary(), data));
        doc.Catalog!.Set(PdfName.Get("Daten"), streams);
        var sink = new P1Sink();
        var refused = Record.Exception(() => PdfWriter.Write(doc, PageItem.From(doc), sink, new PdfSaveOptions
        {
            Version = version,
            ObjectStreams = false,
            CompressStreams = false,
            ModificationTime = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
        }));
        return (refused, sink);
    }

    /// <summary>The value behind the last „startxref“ of a written file's end.</summary>
    private static long P1StartXRef(string tail)
    {
        var match = Regex.Match(tail, @"startxref\s+(\d+)\s+%%EOF\s*\z");
        Assert.True(match.Success, "the file ends with startxref, its offset and %%EOF");
        return long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    // ------------------------------------------------------------ 7.5.1: lines

    /// <summary>
    /// ISO 32000-2, 7.5.1, sentences 4 and 5: the tokens of a file stand on lines by convention, and a file with binary data may have lines of
    /// any length. Here the body — catalogue, page tree, page, a string of 1.2 million characters and the dictionary of the content stream —
    /// stands on one line of more than 1 MB, and the data of the content stream are one line of more than 1 MB as well. The file is read as
    /// written: not repaired, no notice; the string has its length, and the text at the very end of the content is found. The cross-reference
    /// table keeps its ends of line, as each of its entries ends with one (7.5.4), and so do „stream“ and the data before „endstream“ (7.3.8).
    /// </summary>
    [Fact]
    public void Reader_LinesOfMoreThanOneMegabyte_ReadWithoutRepairOrNotice()
    {
        const int Long = 1_200_000;
        var content = new StringBuilder("0 0 1 rg ");
        while (content.Length < Long) content.Append("10 10 5 5 re f ");
        content.Append("BT /F1 12 Tf 20 100 Td (Ende) Tj ET");
        var text = new StringBuilder(P1Head);
        var at = new Dictionary<int, long>();
        void Object(int number, string body)
        {
            at[number] = text.Length;
            text.Append(CultureInfo.InvariantCulture, $"{number} 0 obj {body} endobj ");
        }
        Object(1, "<< /Type /Catalog /Pages 2 0 R /Probe 5 0 R >>");
        Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 " +
                  "/BaseFont /Helvetica /Encoding /WinAnsiEncoding >> >> >> /Contents 4 0 R >>");
        Object(5, "(" + new string('A', Long) + ")");
        at[4] = text.Length;
        text.Append(CultureInfo.InvariantCulture, $"4 0 obj << /Length {content.Length} >> stream\n").Append(content).Append("\nendstream endobj\n");
        Assert.Equal(2, text.ToString().Split('\n').Count(line => line.Length > 1 << 20));
        var file = P1WithTable(text, at);

        using var doc = PdfDocument.Open(file);
        Assert.False(doc.WasRepaired);
        Assert.Empty(doc.Problems);
        Assert.Equal(Long, Assert.IsType<PdfString>(doc.GetObject(5)).Bytes.Length);
        Assert.Contains("Ende", PageText.Create(PageInterpreter.BuildText(doc, doc.Pages[0]), 0).Text);
    }

    // ------------------------------------------------------------ 7.5.2: the header

    /// <summary>
    /// ISO 32000-2, 7.5.2, sentence 13: the header is „%PDF-1.n“ or „%PDF-2.n“ with a single digit n, followed by one end of line. A foreign file
    /// whose header says „%PDF-1.10“ is read (a reader tries any file, I.2 sentence 10) and is written again with a header of one digit behind
    /// the point — in the version the program saves such a file in (<see cref="PdfWriter.WritableVersion"/> of its version) and with the
    /// defaults of saving.
    /// </summary>
    [Fact]
    public void Header_OneDotTen_IsRead_AndWrittenWithOneDigitBehindThePoint()
    {
        var (text, at) = P1Objects("%PDF-1.10\n%âãÏÓ\n", P1ThreeObjects());
        using var doc = PdfDocument.Open(P1WithTable(text, at));
        Assert.False(doc.WasRepaired);
        Assert.Equal(1, doc.PageCount);
        Assert.Equal(3, P1Probe(doc, 3));
        foreach (var options in new[] { new PdfSaveOptions { Version = PdfWriter.WritableVersion(doc.Version) }, new PdfSaveOptions() })
        {
            using var output = new MemoryStream();
            PdfWriter.Write(doc, PageItem.From(doc), output, options);
            var written = output.ToArray();
            Assert.Matches(@"\A%PDF-[12]\.[0-9](\r\n|\r|\n)%", Encoding.Latin1.GetString(written, 0, 16));
            using var saved = PdfDocument.Open(written);
            Assert.False(saved.WasRepaired);
            Assert.Equal(1, saved.PageCount);
        }
    }

    // ------------------------------------------------------------ 7.5.4: the cross-reference table as read

    /// <summary>
    /// ISO 32000-2, 7.5.4, sentence 11 (a file never updated has one subsection, numbered from 0), sentences 18 and 19 (the line of a subsection
    /// names its first number and its count): a table whose first subsection begins at 1 although its first entry is that of object 0
    /// („0000000000 65535 f“) — a common writer's error. The entry is recognised as that of object 0 (S-A A05): every object is read at the place
    /// its entry names, without repair.
    /// </summary>
    [Fact]
    public void Table_FirstSubsectionFromOneWithTheEntryOfObjectZero_EachObjectAtItsPlace()
    {
        var (text, at) = P1Objects(P1Head, P1ThreeObjects());
        var xref = text.Length;
        text.Append("xref\n1 4\n").Append(P1Free0);
        for (var n = 1; n <= 3; n++) text.Append(P1InUse(at[n]));
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 4 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        P1EachAtItsPlace(P1Bytes(text.ToString()), at, 3);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.4, sentence 12 (no comment between „xref“ and „trailer“; likewise 7.5.8.4, sentence 77): a foreign table with a comment
    /// line between its entries. It is read token by token, the comment skipped (S-A A79): every object is read at the place its entry names,
    /// without repair.
    /// </summary>
    [Fact]
    public void Table_CommentBetweenTheEntries_EachObjectAtItsPlace()
    {
        var (text, at) = P1Objects(P1Head, P1ThreeObjects());
        var xref = text.Length;
        text.Append("xref\n0 4\n").Append(P1Free0).Append(P1InUse(at[1])).Append("% Kommentar zwischen den Einträgen\n")
            .Append(P1InUse(at[2])).Append(P1InUse(at[3]));
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 4 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        P1EachAtItsPlace(P1Bytes(text.ToString()), at, 3);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.4, sentences 9 and 10 (a section begins with the line „xref“, its subsections may stand in any order), 16 to 19 (each a
    /// contiguous range, introduced by its first number and its count) and 23 (no number in two subsections of one section): an update whose
    /// section has two subsections in descending order — first object 3, then object 1. The reader takes the newest copy of both at the places
    /// the update names (7.5.6, sentence 19) and the page tree from the original section, without repair.
    /// </summary>
    [Fact]
    public void Table_SubsectionsInDescendingOrder_EachObjectAtItsPlace()
    {
        var (text, at) = P1Objects(P1Head, P1ThreeObjects());
        var first = text.Length;
        text.Append("xref\n0 4\n").Append(P1Free0);
        for (var n = 1; n <= 3; n++) text.Append(P1InUse(at[n]));
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 4 /Root 1 0 R >>\nstartxref\n{first}\n%%EOF\n");
        var newer = new Dictionary<int, long>();
        foreach (var (number, body) in new[]
                 {
                     (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Probe 33 >>"),
                     (1, "<< /Type /Catalog /Pages 2 0 R /Probe 11 >>"),
                 })
        {
            newer[number] = text.Length;
            text.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n{body}\nendobj\n");
        }
        var second = text.Length;
        text.Append("xref\n3 1\n").Append(P1InUse(newer[3])).Append("1 1\n").Append(P1InUse(newer[1]));
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 4 /Root 1 0 R /Prev {first} >>\nstartxref\n{second}\n%%EOF\n");
        var file = P1Bytes(text.ToString());

        using (var source = PdfSource.FromBytes(file))
        {
            var table = XRefReader.Read(source, 0);
            Assert.Equal(new XRefEntry(XRefEntryType.InFile, newer[1], 0), table.Entries[1]);
            Assert.Equal(new XRefEntry(XRefEntryType.InFile, at[2], 0), table.Entries[2]);
            Assert.Equal(new XRefEntry(XRefEntryType.InFile, newer[3], 0), table.Entries[3]);
        }
        using var doc = PdfDocument.Open(file);
        Assert.False(doc.WasRepaired);
        Assert.Equal(11, P1Probe(doc, 1));
        Assert.Equal(2, P1Probe(doc, 2));
        Assert.Equal(33, P1Probe(doc, 3));
        Assert.Equal(300, Assert.Single(doc.Pages).Width);
    }

    // ------------------------------------------------------------ 7.5.4: ten digits per offset

    /// <summary>
    /// ISO 32000-2, 7.5.4, sentences 24 to 40, the other branch: saved as PDF 1.4 — no cross-reference stream exists in this version — the file
    /// that would grow past 9 999 999 999 bytes is refused with a message; it is never finished with a classic table whose offsets would need
    /// more than ten digits, nor with a shortened entry. No file of this size: the bytes go into a sink that counts them.
    /// </summary>
    [Fact]
    public void Writer_In14_BeyondTheLimitOfTheClassicTable_IsRefused()
    {
        var (refused, sink) = P1SavedBeyondTheTableLimit("1.4");
        var limit = Assert.IsType<PdfLimitException>(refused);
        Assert.False(string.IsNullOrWhiteSpace(limit.Message));
        Assert.DoesNotContain("%%EOF", sink.Tail);
    }

    // ------------------------------------------------------------ 7.5.5: the trailer

    /// <summary>
    /// ISO 32000-2, 7.5.5, sentences 8 to 11 (Table 15, /Size: required, not an indirect reference, one above the highest object number): a
    /// foreign trailer whose /Size is an indirect reference, and one without /Size. Both are read without repair; written anew and with an update
    /// appended, the trailer PDF-Knead writes has a direct /Size one above the highest number of the file.
    /// </summary>
    [Theory]
    [InlineData("/Size 4 0 R /Root 1 0 R")]
    [InlineData("/Root 1 0 R")]
    public void Trailer_SizeIndirectOrMissing_ReadWithoutRepair_WrittenDirect(string trailer)
    {
        var (text, at) = P1Objects(P1Head, [.. P1ThreeObjects(), (4, "5")]);
        using var doc = PdfDocument.Open(P1WithTable(text, at, trailer));
        Assert.False(doc.WasRepaired);
        Assert.Equal(3, P1Probe(doc, 3));
        Assert.Equal(1, doc.PageCount);

        using (var output = new MemoryStream())
        {
            PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { Version = "1.4" });
            using var saved = PdfDocument.Open(output.ToArray());
            var size = Assert.IsType<PdfInteger>(saved.NewestTrailer!.GetRaw(PdfName.Size));
            Assert.Equal(saved.HighestObjectNumber + 1, size.Value);
        }
        var update = new IncrementalUpdate(doc);
        var added = update.Add(TestPdf.Dict(("Probe", PdfInteger.Of(5))));
        using (var output = new MemoryStream())
        {
            update.WriteTo(output);
            using var appended = PdfDocument.Open(output.ToArray());
            Assert.False(appended.WasRepaired);
            var size = Assert.IsType<PdfInteger>(appended.NewestTrailer!.GetRaw(PdfName.Size));
            Assert.Equal(added.Id.Number + 1, size.Value);
            Assert.Equal(appended.HighestObjectNumber + 1, size.Value);
        }
    }

    /// <summary>
    /// ISO 32000-2, 7.5.5, sentences 13 and 14 (Table 15, /Prev: present only with more than one section, a direct object, the offset of the
    /// previous section): a foreign file of two sections whose newer trailer names /Prev as an indirect reference to an integer with the right
    /// offset. The older section holds catalogue, page tree and page, the newer one an information dictionary. The objects of the older section
    /// are there; either the reader followed the reference, or the cross-references were taken as damaged and the bar „Probleme“ says so —
    /// today the latter: the chain of /Prev stops at the reference, the older objects are missing below /Size, the cross-references are rebuilt
    /// with a notice.
    /// </summary>
    [Fact]
    public void Trailer_PrevAsAnIndirectReference_TheOlderSectionIsReadOrReported()
    {
        var (text, at) = P1Objects(P1Head, P1ThreeObjects());
        var first = text.Length;
        text.Append("xref\n0 4\n").Append(P1Free0);
        for (var n = 1; n <= 3; n++) text.Append(P1InUse(at[n]));
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 4 /Root 1 0 R >>\nstartxref\n{first}\n%%EOF\n");
        at[4] = text.Length;
        text.Append("4 0 obj\n<< /Title (Nachtrag) >>\nendobj\n");
        at[5] = text.Length;
        text.Append(CultureInfo.InvariantCulture, $"5 0 obj\n{first}\nendobj\n");
        var second = text.Length;
        text.Append("xref\n4 2\n").Append(P1InUse(at[4])).Append(P1InUse(at[5]));
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 6 /Root 1 0 R /Info 4 0 R /Prev 5 0 R >>\nstartxref\n{second}\n%%EOF\n");

        using var doc = PdfDocument.Open(P1Bytes(text.ToString()));
        Assert.Equal(1, P1Probe(doc, 1));
        Assert.Equal(3, P1Probe(doc, 3));
        Assert.Equal(1, doc.PageCount);
        Assert.Equal("Nachtrag", (doc.GetObject(4) as PdfDictionary)?.GetString(PdfName.Get("Title"))?.ToText());
        Assert.True(!doc.WasRepaired || doc.Problems.Count > 0, "wiederaufgebaut, ohne es zu melden");
    }

    /// <summary>
    /// A file of one page encrypted by the standard security handler with <paramref name="cipher"/> (RC4: revision 3, AES-128: revision 4) and an
    /// empty user password, whose /ID has a first string of <paramref name="firstId"/> — the key of these revisions is derived with it (ISO
    /// 32000-2, 7.6.4.3.2). The page shows „Geheimtext“, the information dictionary has the title „Probe“; strings and streams are encrypted.
    /// </summary>
    private static byte[] P1EncryptedWithIdentifier(PdfCipher cipher, byte[] firstId)
    {
        var (encrypt, security) = StandardSecurityHandler.Create(cipher, "", "eigner", PdfPermissions.Print, firstId);
        var font = TestPdf.Dict(("Type", TestPdf.N("Font")), ("Subtype", TestPdf.N("Type1")), ("BaseFont", TestPdf.N("Helvetica")),
            ("Encoding", TestPdf.N("WinAnsiEncoding")));
        PdfObject[] objects =
        [
            TestPdf.Dict(("Type", TestPdf.N("Catalog")), ("Pages", TestPdf.Ref(2))),
            TestPdf.Dict(("Type", TestPdf.N("Pages")), ("Kids", new PdfArray([TestPdf.Ref(3)])), ("Count", PdfInteger.Of(1))),
            TestPdf.Dict(("Type", TestPdf.N("Page")), ("Parent", TestPdf.Ref(2)), ("MediaBox", TestPdf.Box(0, 0, 200, 200)),
                ("Resources", TestPdf.Dict(("Font", TestPdf.Dict(("F1", font))))), ("Contents", TestPdf.Ref(4))),
            new PdfStream(new PdfDictionary(), "BT /F1 12 Tf 20 100 Td (Geheimtext) Tj ET"u8.ToArray()),
            TestPdf.Dict(("Title", new PdfString("Probe"u8.ToArray()))),
            encrypt,
        ];
        var output = new MemoryStream();
        output.Write(P1Bytes(P1Head));
        var at = new List<long>();
        for (var i = 0; i < objects.Length; i++)
        {
            var id = new PdfObjectId(i + 1, 0);
            Func<byte[], byte[]>? strings = objects[i] == encrypt ? null : bytes => security.EncryptString(id, bytes);
            at.Add(output.Position);
            output.Write(P1Bytes($"{i + 1} 0 obj\n"));
            if (objects[i] is PdfStream stream)
            {
                var data = security.EncryptStream(id, stream.RawData!);
                stream.Dictionary.Set(PdfName.Length, PdfInteger.Of(data.Length));
                PdfSerializer.Write(stream.Dictionary, output, strings);
                output.Write("\nstream\n"u8);
                output.Write(data);
                output.Write("\nendstream\nendobj\n"u8);
            }
            else
            {
                PdfSerializer.Write(objects[i], output, strings);
                output.Write("\nendobj\n"u8);
            }
        }
        var xref = output.Position;
        var table = new StringBuilder("xref\n0 7\n").Append(P1Free0);
        foreach (var offset in at) table.Append(P1InUse(offset));
        var hex = Convert.ToHexString(firstId);
        table.Append(CultureInfo.InvariantCulture,
            $"trailer\n<< /Size 7 /Root 1 0 R /Info 5 0 R /Encrypt 6 0 R /ID [<{hex}> <{hex}>] >>\nstartxref\n{xref}\n%%EOF\n");
        output.Write(P1Bytes(table.ToString()));
        return output.ToArray();
    }

    /// <summary>The first identifier of eight bytes the tests of an encrypted foreign file use.</summary>
    private static readonly byte[] P1ShortId = [0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88];

    /// <summary>
    /// ISO 32000-2, 7.5.5, sentences 26 to 36 (Table 15, /ID: required in 2.0 and with /Encrypt; each string at least 16 bytes; with /Encrypt
    /// direct and unencrypted): a foreign file encrypted with revision 3 whose first identifier has only eight bytes, written anew with its
    /// encryption kept. The key of revisions 2 to 4 is derived from the first identifier (7.6.4.3.2), so the kept encryption needs it unchanged:
    /// the foreign part passes through as it is (docs/FEHLERGEDAECHTNIS.md, No. 746, the exception named there) — the copy has the same eight
    /// bytes, direct and unencrypted in its trailer, and opens with its text and title readable. This is a deviation from sentence 33 for the
    /// kept key; the test holds what it does.
    /// </summary>
    [Fact]
    public void Writer_KeptEncryptionWithAFirstIdentifierOfEightBytes_PassesItOn_TheCopyOpens()
    {
        using var doc = PdfDocument.Open(P1EncryptedWithIdentifier(PdfCipher.Rc4, P1ShortId));
        Assert.Equal(3, doc.Security!.Revision);
        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { Version = "1.4", ObjectStreams = false });
        var written = output.ToArray();

        using var copy = PdfDocument.Open(written);
        Assert.True(copy.IsEncrypted);
        Assert.Equal(3, copy.Security!.Revision);
        var id = Assert.IsType<PdfArray>(copy.NewestTrailer!.GetRaw(PdfName.ID));
        Assert.Equal(P1ShortId, Assert.IsType<PdfString>(id[0]).Bytes);
        Assert.Contains($"<{Convert.ToHexString(P1ShortId)}", Encoding.Latin1.GetString(written), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Geheimtext", PageText.Create(PageInterpreter.BuildText(copy, copy.Pages[0]), 0).Text);
        Assert.Equal("Probe", copy.Info.Title);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.5, sentences 26 to 36, appending: an update to a foreign file encrypted with revision 4 (AES-128; an update to an RC4 file
    /// is refused anyway, ETSI EN 319 142-1, 5.5) whose first identifier has eight bytes. The existing objects are encrypted with the key derived
    /// from it, so the update keeps it unchanged and adds a new second string of 16 bytes; both direct and unencrypted. The appended file opens,
    /// the new object decrypts to its text.
    /// </summary>
    [Fact]
    public void Append_EncryptedWithAFirstIdentifierOfEightBytes_PassesItOn_TheUpdateOpens()
    {
        using var doc = PdfDocument.Open(P1EncryptedWithIdentifier(PdfCipher.Aes128, P1ShortId));
        Assert.Equal(4, doc.Security!.Revision);
        var update = new IncrementalUpdate(doc);
        var added = update.Add(TestPdf.Dict(("Text", new PdfString("Neu im Nachtrag"u8.ToArray()))));
        using var output = new MemoryStream();
        update.WriteTo(output);

        using var appended = PdfDocument.Open(output.ToArray());
        Assert.False(appended.WasRepaired);
        var id = Assert.IsType<PdfArray>(appended.NewestTrailer!.GetRaw(PdfName.ID));
        Assert.Equal(P1ShortId, Assert.IsType<PdfString>(id[0]).Bytes);
        Assert.Equal(16, Assert.IsType<PdfString>(id[1]).Bytes.Length);
        Assert.Equal("Neu im Nachtrag", (appended.GetObject(added.Id.Number) as PdfDictionary)?.GetString(PdfName.Get("Text"))?.ToText());
        Assert.Contains("Geheimtext", PageText.Create(PageInterpreter.BuildText(appended, appended.Pages[0]), 0).Text);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.5, sentences 26 to 36, the other branch: the same foreign file with a first identifier of eight bytes, written anew
    /// without its encryption — nothing needs the old identifier, so both strings of the copy's /ID have at least 16 bytes (sentence 33).
    /// </summary>
    [Fact]
    public void Writer_EncryptionNotKept_AFirstIdentifierOfEightBytesIsNotPassedOn()
    {
        using var doc = PdfDocument.Open(P1EncryptedWithIdentifier(PdfCipher.Rc4, P1ShortId));
        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { KeepEncryption = false });
        using var copy = PdfDocument.Open(output.ToArray());
        Assert.False(copy.IsEncrypted);
        var id = Assert.IsType<PdfArray>(copy.NewestTrailer!.GetRaw(PdfName.ID));
        Assert.Equal(2, id.Count);
        Assert.All(id, s => Assert.True(Assert.IsType<PdfString>(s).Bytes.Length >= 16));
        Assert.Contains("Geheimtext", PageText.Create(PageInterpreter.BuildText(copy, copy.Pages[0]), 0).Text);
    }

    // ------------------------------------------------------------ I.2: version numbers

    /// <summary>An output whose memory runs out after <paramref name="after"/> bytes: the next write throws <see cref="OutOfMemoryException"/>.</summary>
    private sealed class P1MemoryRunsOut(Stream inner, long after) : Stream
    {
        private long _written;

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (_written + buffer.Length > after) throw new OutOfMemoryException();
            inner.Write(buffer);
            _written += buffer.Length;
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void WriteByte(byte value) => Write([value]);

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => _written;

        public override long Position
        {
            get => _written;
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>
    /// ISO 32000-2, I.2, sentences 12 and 13 (after the first error of an unknown feature, further ones need not be reported — but some errors
    /// are always reported, among them out-of-memory errors and a command that failed; processing goes on where it can): saving over a file
    /// while the memory runs out midway. The error reaches the caller, who reports it (it is not swallowed as a saved file); the file at the
    /// target is unchanged and no temporary file is left beside it; the document stays open — its pages are there, and saving it again works.
    /// </summary>
    [Fact]
    public void Save_MemoryRunsOutMidway_ErrorReported_TargetUnchanged_DocumentStaysOpen()
    {
        var path = TestFiles.Write(TestFiles.MinimalPdfBytes(), "ziel.pdf");
        var folder = Path.GetDirectoryName(path)!;
        try
        {
            var before = File.ReadAllBytes(path);
            using var doc = PdfDocument.Open(TestPdf.Simple(2).Build());
            var thrown = Record.Exception(() => PdfFileSaver.Save(path, output =>
                PdfWriter.Write(doc, PageItem.From(doc), new P1MemoryRunsOut(output, 400), new PdfSaveOptions())));
            Assert.IsType<OutOfMemoryException>(thrown);
            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.Equal(["ziel.pdf"], Directory.GetFiles(folder).Select(Path.GetFileName));

            Assert.Equal(2, doc.PageCount);
            PdfFileSaver.Save(doc, PageItem.From(doc), path);
            using var saved = PdfDocument.Open(path);
            Assert.Equal(2, saved.PageCount);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// ISO 32000-2, I.2, sentence 11, its second case (requirements of the document, 12.11, that the reader cannot meet: the user is told that
    /// showing, changing or saving the document may go wrong): a file whose catalogue
    /// names, in /Requirements, a requirement of a kind PDF-Knead does not know. The file is read, and the bar „Probleme“ carries a notice; the
    /// same file without /Requirements has none (docs/FEHLERGEDAECHTNIS.md, No. 1382).
    /// </summary>
    [Fact]
    public void Requirements_OfAnUnknownKind_TheUserIsWarned()
    {
        var (plainText, plainAt) = P1Objects(P1Head, P1ThreeObjects());
        using (var plain = PdfDocument.Open(P1WithTable(plainText, plainAt))) Assert.Empty(plain.Problems);

        var (text, at) = P1Objects(P1Head, P1ThreeObjects(" /Requirements [<< /Type /Requirement /S /ProbeUnbekannt >>]"));
        using var doc = PdfDocument.Open(P1WithTable(text, at));
        Assert.False(doc.WasRepaired);
        Assert.Equal(1, doc.PageCount);
        Assert.NotEmpty(doc.Problems);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.4, sentences 24 to 40: an entry of the classic table is exactly 20 bytes, its offset ten digits — a file whose parts lie
    /// beyond 9 999 999 999 bytes cannot have such a table. Saved as PDF 1.7 without object streams (cross-reference streams exist from PDF 1.5,
    /// 7.5.8.1 sentence 1; their fields take any offset), a document whose file grows past that size is written with a cross-reference
    /// stream instead of a classic table — the save is not refused. No file of this size: the bytes go into a sink
    /// that counts them (docs/FEHLERGEDAECHTNIS.md, No. 1376).
    /// </summary>
    [Fact]
    public void Writer_From15_BeyondTheLimitOfTheClassicTable_WritesACrossReferenceStream()
    {
        var (refused, sink) = P1SavedBeyondTheTableLimit("1.7");
        Assert.Null(refused);
        Assert.True(sink.Written > PdfLimits.MaxTableOffset, $"nur {sink.Written} Bytes: die Lage ist nicht hergestellt");
        var tail = sink.Tail;
        Assert.DoesNotMatch(@"(?m)^xref\r?$", tail);
        Assert.Matches(@"/Type ?/XRef\b", tail);
        Assert.True(P1StartXRef(tail) > PdfLimits.MaxTableOffset);
    }

    /// <summary>
    /// ISO 32000-2, I.2, sentences 2, 16 and 17: a file is labelled with the version whose features it uses; a writer may raise the version of
    /// an older file where the changes use newer features; a document into which the contents of another file are inserted should be saved in
    /// the more recent of the two versions. Two files of PDF 1.4 merged as the command line `zusammenfuegen` does without --version (the version
    /// from <see cref="PdfWriter.SaveVersion"/>, then <see cref="PdfWriter.Write(PdfDocument, IReadOnlyList{PageItem}, Stream, PdfSaveOptions?, CancellationToken)"/>):
    /// the result is PDF 1.4 — the more recent of 1.4 and 1.4, and nothing of a later version was added
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1384).
    /// </summary>
    [Fact]
    public void Merge_TwoFilesOf14WithoutAChosenVersion_WrittenAs14()
    {
        using var first = PdfDocument.Open(TestPdf.Simple(1).Build(version: "1.4"));
        using var second = PdfDocument.Open(TestPdf.Simple(2).Build(version: "1.4"));
        Assert.Equal(PdfVersion.V14, first.Version);
        Assert.Equal(PdfVersion.V14, second.Version);
        var version = PdfWriter.SaveVersion([first.Version, second.Version]);
        using var output = new MemoryStream();
        var saved = PdfWriter.Write(first, [.. PageItem.From(first), .. PageItem.From(second)], output, new PdfSaveOptions { Version = version });
        Assert.Equal("1.4", saved.Version);
        Assert.StartsWith("%PDF-1.4", Encoding.Latin1.GetString(output.ToArray(), 0, 8));
        using var merged = PdfDocument.Open(output.ToArray());
        Assert.Equal(PdfVersion.V14, merged.Version);
        Assert.Equal(3, merged.PageCount);
    }
}
