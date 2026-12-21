using System.Globalization;
using System.IO.Compression;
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
using PdfKnead.Core.Pdf.Signatures;
using PdfKnead.Core.Pdf.Text;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Core.Printing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M3, package p2: ISO 32000-2, 7.5.6 to 7.5.8 (incremental updates, object streams, cross-reference streams) — what a
/// reader takes, what PDF-Knead writes, and what becomes of a foreign part that breaks a rule; written from the sentences of the standard.
/// </summary>
public sealed partial class M3NormTests
{
    // ------------------------------------------------------------ helpers of the package

    /// <summary>Header line and binary comment (ISO 32000-2, 7.5.2).</summary>
    private const string P2Head = "%PDF-1.7\n%âãÏÓ\n";

    /// <summary>The entry of object 0 in a classic table (ISO 32000-2, 7.5.4), 20 bytes.</summary>
    private const string P2Free0 = "0000000000 65535 f \n";

    /// <summary>The entry of an object in use at <paramref name="offset"/> in a classic table, generation 0, 20 bytes.</summary>
    private static string P2InUse(long offset) => offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n";

    /// <summary>Appends an object with its number and body on lines of its own; records where it begins.</summary>
    private static void P2Object(StringBuilder text, Dictionary<int, long> at, int number, string body)
    {
        at[number] = text.Length;
        text.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n{body}\nendobj\n");
    }

    /// <summary>
    /// Catalogue, page tree and a page of A4 that shows „Seitentext“, numbered from <paramref name="first"/>; each carries /Probe with its own
    /// number, so that a test sees which definition a reader took.
    /// </summary>
    private static (StringBuilder Text, Dictionary<int, long> At) P2Page(string head = P2Head, int first = 1, string catalogueExtra = "")
    {
        var text = new StringBuilder(head);
        var at = new Dictionary<int, long>();
        int catalogue = first, pages = first + 1, page = first + 2, content = first + 3;
        const string Shown = "BT /F1 12 Tf 72 700 Td (Seitentext) Tj ET";
        P2Object(text, at, catalogue, $"<< /Type /Catalog /Pages {pages} 0 R /Probe {catalogue}{catalogueExtra} >>");
        P2Object(text, at, pages, $"<< /Type /Pages /Kids [{page} 0 R] /Count 1 /Probe {pages} >>");
        P2Object(text, at, page, $"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 595 842] /Probe {page} /Resources << /Font << /F1 << " +
                                 $"/Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >> >> >> /Contents {content} 0 R >>");
        P2Object(text, at, content, $"<< /Length {Shown.Length} >>\nstream\n{Shown}\nendstream");
        return (text, at);
    }

    /// <summary>Ends <paramref name="text"/> with a classic section of one subsection from 0 over every number up to the highest of <paramref name="at"/>.</summary>
    /// <param name="trailer">The entries of the trailer.</param>
    /// <param name="end">Whether the section ends with „%%EOF“.</param>
    /// <returns>The offset of the section.</returns>
    private static long P2Table(StringBuilder text, Dictionary<int, long> at, string trailer, bool end = true)
    {
        var last = at.Keys.Max();
        var xref = text.Length;
        text.Append(CultureInfo.InvariantCulture, $"xref\n0 {last + 1}\n").Append(P2Free0);
        for (var n = 1; n <= last; n++) text.Append(at.TryGetValue(n, out var offset) ? P2InUse(offset) : P2Free0);
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< {trailer} >>\nstartxref\n{xref}\n").Append(end ? "%%EOF\n" : "");
        return xref;
    }

    /// <summary>The bytes of a text of one character per byte (Latin-1).</summary>
    private static byte[] P2Bytes(StringBuilder text) => Encoding.Latin1.GetBytes(text.ToString());

    /// <summary>Data compressed for /FlateDecode (zlib, RFC 1950/1951), as text of one character per byte.</summary>
    private static string P2Flate(byte[] data)
    {
        var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(data);
        return Encoding.Latin1.GetString(packed.ToArray());
    }

    /// <summary>The rows of a cross-reference stream: each field big-endian in the width <paramref name="widths"/> gives it (a width above 8 with leading zero bytes).</summary>
    private static byte[] P2Rows(int[] widths, IEnumerable<(int Type, long Second, long Third)> rows)
    {
        var data = new List<byte>();
        foreach (var (type, second, third) in rows)
        {
            long[] fields = [type, second, third];
            for (var f = 0; f < 3; f++)
                for (var b = widths[f] - 1; b >= 0; b--) data.Add(b >= 8 ? (byte)0 : (byte)(fields[f] >> (8 * b)));
        }
        return [.. data];
    }

    /// <summary>
    /// Ends <paramref name="text"/> with a cross-reference stream as object <paramref name="number"/>, its „startxref“ and „%%EOF“. The rows are
    /// built from the offset the stream itself gets.
    /// </summary>
    /// <param name="dict">The entries of its dictionary besides /Type, /Length and /Filter.</param>
    /// <param name="filter">The value of /Filter.</param>
    private static long P2XRefStream(StringBuilder text, Dictionary<int, long> at, int number, string dict, int[] widths,
        Func<long, IEnumerable<(int Type, long Second, long Third)>> rows, string filter = "/FlateDecode")
    {
        var offset = text.Length;
        at[number] = offset;
        var data = P2Flate(P2Rows(widths, rows(offset)));
        text.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n<< /Type /XRef {dict} /Filter {filter} /Length {data.Length} >>\nstream\n")
            .Append(data).Append(CultureInfo.InvariantCulture, $"\nendstream\nendobj\nstartxref\n{offset}\n%%EOF\n");
        return offset;
    }

    /// <summary>The row of each number from 0 to <paramref name="last"/>: in use at its offset in <paramref name="at"/>, else free.</summary>
    private static IEnumerable<(int, long, long)> P2RowsOf(Dictionary<int, long> at, int from, int last)
    {
        for (var n = from; n <= last; n++)
            yield return n == 0 ? (0, 0, 65535) : at.TryGetValue(n, out var offset) ? (1, offset, 0) : (0, 0, 0);
    }

    /// <summary>
    /// An object stream as object <paramref name="number"/>: its header names each object of <paramref name="objects"/> at the offset given (from
    /// /First), the data follow after <paramref name="padding"/>. Compressed with /FlateDecode.
    /// </summary>
    /// <param name="dict">The entries of its dictionary besides /N, /First, /Length and /Filter; null for „/Type /ObjStm“.</param>
    /// <param name="n">The value of /N; null for the number of objects.</param>
    private static void P2ObjectStream(StringBuilder text, Dictionary<int, long> at, int number, (int Number, int Offset, string Body)[] objects,
        string? dict = null, int? n = null, string padding = "")
    {
        var header = string.Join(" ", objects.Select(o => $"{o.Number} {o.Offset}")) + " ";
        var body = new StringBuilder();
        foreach (var (_, offset, value) in objects.OrderBy(o => o.Offset))
        {
            while (body.Length < offset) body.Append(' ');
            body.Append(value);
        }
        var first = header.Length + padding.Length;
        var data = P2Flate(Encoding.Latin1.GetBytes(header + padding + body));
        P2Object(text, at, number, $"<< {dict ?? "/Type /ObjStm"} /N {n ?? objects.Length} /First {first} /Filter /FlateDecode /Length {data.Length} >>\n" +
                                   $"stream\n{data}\nendstream");
    }

    /// <summary>The value of /Probe of an object of the document; null if it is no dictionary or has none.</summary>
    private static long? P2Probe(PdfDocument doc, int number) => (doc.GetObject(number) as PdfDictionary)?.GetInteger(PdfName.Get("Probe"));

    /// <summary>The text of the first page.</summary>
    private static string P2Text(PdfDocument doc) => PageText.Create(PageInterpreter.BuildText(doc, doc.Pages[0]), 0).Text;

    /// <summary>A certificate of its own for the tests that sign (an invented name).</summary>
    private static readonly Lazy<SigningCertificate> P2Own = new(() =>
        SigningCertificates.CreateOwn("Max Mustermann", Path.Combine(Path.GetTempPath(), "pdf-knead-tests", $"m3p2-{Guid.NewGuid():N}.p12")));

    /// <summary>Signs page 1 of <paramref name="file"/> with a visible signature; the signed file.</summary>
    private static byte[] P2Signed(byte[] file)
    {
        using var doc = PdfDocument.Open(file);
        return PdfSigner.Sign(doc, 0, new InkElement
        {
            Rect = new PdfRectangle(350, 100, 530, 160),
            Strokes = [[0, 20, 40, 50, 90, 10, 140, 45, 175, 25]],
            StrokeWidth = 3,
            Color = 0x1B3A8C,
            Digital = new DigitalSigning("Max Mustermann · 12.12.2026 10:00"),
        }, P2Own.Value, new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.FromHours(1)));
    }

    /// <summary>The one signature of a file checks out: its bytes unchanged, the identity of the signer not trusted (an own certificate).</summary>
    private static void P2SignatureValid(byte[] signed)
    {
        using var doc = PdfDocument.Open(signed);
        Assert.False(doc.WasRepaired);
        Assert.Equal(SignatureOutcome.ValidIdentityUnknown, Assert.Single(SignatureVerifier.Verify(doc, null, [], CancellationToken.None)).Outcome);
    }

    // ------------------------------------------------------------ 7.5.6: incremental updates

    /// <summary>
    /// A file of two sections whose older section ends with „startxref“ and its offset but without „%%EOF“; the update replaces the catalogue
    /// (/Probe 11) and adds an information dictionary.
    /// </summary>
    private static byte[] P2OlderTrailerWithoutEndOfFile()
    {
        var (text, at) = P2Page();
        var first = P2Table(text, at, "/Size 5 /Root 1 0 R", end: false);
        var newer = new Dictionary<int, long>();
        P2Object(text, newer, 1, "<< /Type /Catalog /Pages 2 0 R /Probe 11 >>");
        P2Object(text, newer, 5, "<< /Title (Nachtrag) >>");
        var second = text.Length;
        text.Append("xref\n0 2\n").Append(P2Free0).Append(P2InUse(newer[1])).Append("5 1\n").Append(P2InUse(newer[5]));
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 6 /Root 1 0 R /Info 5 0 R /Prev {first} >>\nstartxref\n{second}\n%%EOF\n");
        return P2Bytes(text);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.6, sentence 12 (the added trailer ends, like the first, with „%%EOF“ — said of the update; the older trailer of a foreign
    /// file may lack it): a file whose older section has no „%%EOF“ after its „startxref“. The reader follows /Prev from the newest section and
    /// needs no end marker: both sections are read, nothing is rebuilt, no notice; the newer catalogue and the page of the older section are there.
    /// The same holds where the file is read to find an electronic invoice — the invoice module opens it through the same reader.
    /// </summary>
    [Fact]
    public void Update_OlderTrailerWithoutItsEndOfFileMarker_BothSectionsRead()
    {
        using var doc = PdfDocument.Open(P2OlderTrailerWithoutEndOfFile());
        Assert.False(doc.WasRepaired);
        Assert.Empty(doc.Problems);
        Assert.Equal(11, P2Probe(doc, 1));
        Assert.Equal(3, P2Probe(doc, 3));
        Assert.Equal("Nachtrag", doc.Info.Title);
        Assert.Equal(1, doc.PageCount);
        Assert.Contains("Seitentext", P2Text(doc));
    }

    /// <summary>
    /// ISO 32000-2, 7.5.6, sentence 12, where a signature is checked: the file whose older section has no „%%EOF“, signed with an update of its
    /// own (which ends with „%%EOF“). The signature checks out and the signed file opens without repair.
    /// </summary>
    [Fact]
    public void Sign_AFileWhoseOlderTrailerHasNoEndOfFileMarker_TheSignatureIsValid()
    {
        var file = P2OlderTrailerWithoutEndOfFile();
        var signed = P2Signed(file);
        Assert.Equal(file, signed.AsSpan(0, file.Length).ToArray());
        Assert.EndsWith("%%EOF\n", Encoding.Latin1.GetString(signed, signed.Length - 7, 7));
        P2SignatureValid(signed);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.6, sentences 20 and 21 (an update may raise the version through /Version in the catalogue; a version given there that is
    /// later than the header counts): a file with the header 1.4 whose catalogue says /Version <paramref name="version"/>, signed — the update
    /// replaces the catalogue to add the form. The new catalogue carries the same /Version, the file stays at that version, the declared
    /// extension of the signature lies at or below it, and the signature checks out.
    /// </summary>
    [Theory]
    [InlineData("1.7")]
    [InlineData("2.0")]
    public void Sign_Header14WithALaterVersionInTheCatalogue_TheReplacedCatalogueKeepsIt(string version)
    {
        var (text, at) = P2Page("%PDF-1.4\n%âãÏÓ\n", catalogueExtra: $" /Version /{version}");
        P2Table(text, at, "/Size 5 /Root 1 0 R");
        var file = P2Bytes(text);
        var signed = P2Signed(file);

        using (var source = PdfSource.FromBytes(signed))
            Assert.True(XRefReader.Read(source, 0).Entries[1].Offset >= file.Length, "the update replaced the catalogue");
        using var doc = PdfDocument.Open(signed);
        Assert.Equal("1.4", doc.HeaderVersion.Text);
        Assert.Equal(version, doc.Catalog!.GetName(PdfName.Version)?.Value);
        Assert.Equal(version, doc.Version.Text);
        if (doc.Catalog.GetDictionary(PdfName.Get("Extensions"))?.GetDictionary(PdfName.Get("ESIC"))?.GetName(PdfName.Get("BaseVersion")) is { } declared)
            Assert.True(PdfVersion.TryParse(declared.Value, out var declaredVersion) && declaredVersion <= doc.Version, $"BaseVersion {declared.Value} über {doc.Version.Text}");
        P2SignatureValid(signed);
    }

    // ------------------------------------------------------------ 7.5.7: object streams as written

    /// <summary>
    /// ISO 32000-2, 7.5.7, sentences 1, 5 to 7, 7+ and 11+ (corrected 2020) and 25: in an encrypted document the catalogue should not stand in an
    /// object stream (a reader needs it to find the rest), and the encryption dictionary and the strings of the trailer never do. PDF-Knead saves
    /// a document of three pages encrypted with object streams: there are compressed objects, but the catalogue, the information dictionary and
    /// the encryption dictionary are outside every object stream — entries of type 1, the encryption dictionary possibly direct in the
    /// trailer —, and the file opens with its pages.
    /// </summary>
    [Fact]
    public void Writer_EncryptedWithObjectStreams_TheCatalogueStandsOutsideThem()
    {
        using var doc = PdfDocument.Open(TestPdf.Simple(3).Build());
        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions
        {
            Version = "1.7",
            ObjectStreams = true,
            DocumentTitle = "Probe",
            Protection = new PdfProtection("", "eigner", PdfPermissions.Print),
        });
        var written = output.ToArray();

        using var saved = PdfDocument.Open(written);
        Assert.True(saved.IsEncrypted);
        Assert.Equal(3, saved.PageCount);
        using var source = PdfSource.FromBytes(written);
        var entries = XRefReader.Read(source, 0).Entries;
        Assert.Contains(entries.Values, e => e.Type == XRefEntryType.Compressed);
        foreach (var key in new[] { PdfName.Root, PdfName.Info })
        {
            var reference = Assert.IsType<PdfReference>(saved.NewestTrailer!.GetRaw(key));
            Assert.Equal(XRefEntryType.InFile, entries[reference.Id.Number].Type);
        }
        // the encryption dictionary may stand directly in the trailer — then it is in no object stream either
        if (saved.NewestTrailer!.GetRaw(PdfName.Encrypt) is PdfReference encrypt)
            Assert.Equal(XRefEntryType.InFile, entries[encrypt.Id.Number].Type);
        else
            Assert.IsType<PdfDictionary>(saved.NewestTrailer.GetRaw(PdfName.Encrypt));
    }

    /// <summary>
    /// ISO 32000-2, 7.5.7, sentence 7+ (corrected 2020: every value in the dictionary of an object stream is a direct object or a reference to an
    /// object outside object streams) and Table 16 (/Type, /N and /First required, /N and /First integers): every object stream PDF-Knead writes,
    /// unencrypted and encrypted, has /Type /ObjStm, /N and /First as direct integers, and no value of its dictionary is a reference to an object
    /// inside an object stream.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Writer_ObjectStreams_EveryValueOfTheirDictionaryDirectOrOutsideThem(bool encrypted)
    {
        using var doc = PdfDocument.Open(TestPdf.Simple(3).Build());
        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions
        {
            Version = "1.7",
            ObjectStreams = true,
            Protection = encrypted ? new PdfProtection("", "eigner", PdfPermissions.Print) : null,
        });
        var written = output.ToArray();
        using var saved = PdfDocument.Open(written);
        using var source = PdfSource.FromBytes(written);
        var entries = XRefReader.Read(source, 0).Entries;
        var streams = entries.Values.Where(e => e.Type == XRefEntryType.Compressed).Select(e => (int)e.Offset).Distinct().ToList();
        Assert.NotEmpty(streams);
        foreach (var number in streams)
        {
            var dict = Assert.IsType<PdfStream>(saved.GetObject(number)).Dictionary;
            Assert.True(dict.IsType(PdfName.ObjStm));
            Assert.IsType<PdfInteger>(dict.GetRaw(PdfName.N));
            Assert.IsType<PdfInteger>(dict.GetRaw(PdfName.First));
            foreach (var (key, value) in dict.Entries)
                if (value is PdfReference reference)
                    Assert.True(entries.TryGetValue(reference.Id.Number, out var entry) && entry.Type != XRefEntryType.Compressed,
                        $"/{key.Value} of object stream {number} names an object inside an object stream");
        }
    }

    // ------------------------------------------------------------ 7.5.7: object streams as read

    /// <summary>
    /// A file whose catalogue, page tree and page stand in the object stream 10 (and <paramref name="extra"/> with them), with a cross-reference
    /// stream as object 11 that lists them as compressed objects.
    /// </summary>
    /// <param name="dict">The entries of the object stream's dictionary besides /N, /First, /Length and /Filter; null for „/Type /ObjStm“.</param>
    /// <param name="n">The value of /N; null for the number of objects.</param>
    /// <param name="padding">Bytes between the header and the first object (/First points behind them).</param>
    /// <param name="offsets">The offset of each of the objects 1, 2, 3 and the extra ones from /First; null for one after the other.</param>
    private static byte[] P2InAnObjectStream(string? dict = null, int? n = null, string padding = "", int[]? offsets = null,
        params (int Number, string Body)[] extra)
    {
        (int Number, string Body)[] bodies =
        [
            (1, "<< /Type /Catalog /Pages 2 0 R /Probe 1 >>"),
            (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /Probe 2 >>"),
            (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Probe 3 >>"),
            .. extra,
        ];
        var placed = new List<(int, int, string)>();
        var next = 0;
        for (var i = 0; i < bodies.Length; i++)
        {
            var offset = offsets?[i] ?? next;
            placed.Add((bodies[i].Number, offset, bodies[i].Body));
            next = Math.Max(next, offset + bodies[i].Body.Length + 1);
        }
        var text = new StringBuilder(P2Head);
        var at = new Dictionary<int, long>();
        P2ObjectStream(text, at, 10, [.. placed], dict, n, padding);
        var last = bodies.Max(b => b.Number);
        var size = Math.Max(last, 11) + 1;
        var index = new Dictionary<int, int>();
        for (var i = 0; i < bodies.Length; i++) index[bodies[i].Number] = i;
        P2XRefStream(text, at, 11, $"/Size {size} /Root 1 0 R /W [1 4 2]", [1, 4, 2], own =>
            Enumerable.Range(0, size).Select(k => k switch
            {
                0 => (0, 0L, 65535L),
                10 => (1, at[10], 0L),
                11 => (1, own, 0L),
                _ when index.TryGetValue(k, out var i) => (2, 10L, (long)i),
                _ => (0, 0L, 0L),
            }));
        return P2Bytes(text);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.7, sentences 1, 5 and 6 (no stream object inside an object stream): a foreign object stream that holds an
    /// object written as a stream — a dictionary followed by „stream“, data and „endstream“ —, named by the catalogue as /Daten. The file opens
    /// without repair and its other objects are read; the object itself is not taken as a stream: what is read is its dictionary, the data
    /// behind „stream“ are not reachable.
    /// The tolerance is S-A A303.
    /// </summary>
    [Fact]
    public void ObjectStream_HoldingAStreamObject_NotTakenAsAStream_TheOthersRead()
    {
        var file = P2InAnObjectStream(extra: [(4, "<< /Length 5 >>\nstream\nHallo\nendstream")]);
        using var doc = PdfDocument.Open(file);
        Assert.Equal(1, doc.PageCount);
        Assert.Equal(3, P2Probe(doc, 3));
        Assert.False(doc.WasRepaired);
        Assert.Equal(5, Assert.IsType<PdfDictionary>(doc.GetObject(4)).GetInteger(PdfName.Length));
    }

    /// <summary>
    /// A file encrypted with AES-128 (empty user password) whose encryption dictionary, object 6, stands in the object stream 10; the strings of
    /// the information dictionary and the content of the page („Geheimtext“) are encrypted, the object stream itself is not (a reader could not
    /// decrypt it before it has the dictionary). A cross-reference stream (object 11) names everything.
    /// </summary>
    private static byte[] P2EncryptionDictionaryInAnObjectStream()
    {
        var firstId = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        var (encrypt, security) = StandardSecurityHandler.Create(PdfCipher.Aes128, "", "eigner", PdfPermissions.Print, firstId);
        using var encryptText = new MemoryStream();
        PdfSerializer.Write(encrypt, encryptText);
        var title = Convert.ToHexString(security.EncryptString(new PdfObjectId(5, 0), "Probe"u8.ToArray()));
        var shown = security.EncryptStream(new PdfObjectId(4, 0), "BT /F1 12 Tf 20 100 Td (Geheimtext) Tj ET"u8.ToArray());

        var text = new StringBuilder(P2Head);
        var at = new Dictionary<int, long>();
        P2Object(text, at, 1, "<< /Type /Catalog /Pages 2 0 R >>");
        P2Object(text, at, 2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        P2Object(text, at, 3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 " +
                              "/BaseFont /Helvetica >> >> >> /Contents 4 0 R >>");
        P2Object(text, at, 4, $"<< /Length {shown.Length} >>\nstream\n{Encoding.Latin1.GetString(shown)}\nendstream");
        P2Object(text, at, 5, $"<< /Title <{title}> >>");
        P2ObjectStream(text, at, 10, [(6, 0, Encoding.Latin1.GetString(encryptText.ToArray()))]);
        var hex = Convert.ToHexString(firstId);
        P2XRefStream(text, at, 11, $"/Size 12 /Root 1 0 R /Info 5 0 R /Encrypt 6 0 R /ID [<{hex}> <{hex}>] /W [1 4 2]", [1, 4, 2], own =>
            Enumerable.Range(0, 12).Select(k => k switch
            {
                0 => (0, 0L, 65535L),
                6 => (2, 10L, 0L),
                11 => (1, own, 0L),
                _ when at.TryGetValue(k, out var offset) => (1, offset, 0L),
                _ => (0, 0L, 0L),
            }));
        return P2Bytes(text);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.7, sentence 7 (the encryption dictionary never inside an object stream): a foreign file encrypted with AES-128
    /// whose encryption dictionary stands in an object stream; the strings of the information dictionary and the content of the page are
    /// encrypted, the object stream itself is not (a reader could not decrypt it before it has the dictionary). The reader takes the dictionary
    /// from the object stream as from anywhere else: the file opens without repair, encrypted, and its page shows the decrypted text.
    /// The tolerance is S-A A304.
    /// </summary>
    [Fact]
    public void ObjectStream_HoldingTheEncryptionDictionary_TheFileOpensAndDecrypts()
    {
        using var doc = PdfDocument.Open(P2EncryptionDictionaryInAnObjectStream());
        Assert.True(doc.IsEncrypted);
        Assert.False(doc.WasRepaired);
        Assert.Equal(1, doc.PageCount);
        Assert.Contains("Geheimtext", P2Text(doc));
    }

    /// <summary>
    /// ISO 32000-2, 7.5.7, sentence 12 and Table 16, sentences 13T to 24T (/Type required, its value ObjStm): a foreign object stream without
    /// /Type, and one whose /Type names another kind. The reader takes it as an object stream all the same — the cross-reference stream names it
    /// as such for each compressed object —: every object is read from it, nothing is rebuilt.
    /// The tolerance is S-A A305.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("/Type /XObject")]
    public void ObjectStream_WithoutTypeOrWithAnotherType_ItsObjectsRead(string dict)
    {
        using var doc = PdfDocument.Open(P2InAnObjectStream(dict));
        Assert.False(doc.WasRepaired);
        for (var n = 1; n <= 3; n++) Assert.Equal(n, P2Probe(doc, n));
        Assert.Equal(1, doc.PageCount);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.7, Table 16, sentences 13T to 24T (/N: the number of objects in the stream; the header holds /N pairs): a foreign object
    /// stream whose /N says 7 while its header has three pairs. The header is read pair by pair up to /First, where the objects begin, so
    /// the three objects are read at their offsets, nothing is rebuilt (S-A A306).
    /// </summary>
    [Fact]
    public void ObjectStream_NAboveThePairsOfItsHeader_TheObjectsReadAsTheHeaderNamesThem()
    {
        using var doc = PdfDocument.Open(P2InAnObjectStream(n: 7));
        Assert.False(doc.WasRepaired);
        for (var n = 1; n <= 3; n++) Assert.Equal(n, P2Probe(doc, n));
        Assert.Equal(1, doc.PageCount);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.7, Table 16, sentences 13T to 24T (/N, /First: the header holds /N pairs and ends where the first object begins): an
    /// object stream whose /N says 1000 while its header has two pairs, and whose objects are integers. The header ends at /First: the two
    /// integers behind it are the objects, not a third pair (S-A A306; docs/FEHLERGEDAECHTNIS.md, No. 1400). Without /First the header is
    /// read up to the first value that is not a number.
    /// </summary>
    [Fact]
    public void ObjectStreamHeader_NAboveThePairs_EndsAtFirst_ObjectsOfIntegersAreNoPair()
    {
        var data = Encoding.ASCII.GetBytes("11 0 12 3 41 42 ");
        var dictionary = new PdfDictionary();
        dictionary.Set(PdfName.N, PdfInteger.Of(1000));
        dictionary.Set(PdfName.First, PdfInteger.Of(10));
        Assert.Equal([(11, 0L), (12, 3L)], ObjectStreamReader.Header(data, dictionary));

        dictionary = new PdfDictionary();
        dictionary.Set(PdfName.N, PdfInteger.Of(1000));
        Assert.Equal([(11, 0L), (12, 3L), (41, 42L)], ObjectStreamReader.Header(data, dictionary));
        Assert.Equal([(11, 0L)], ObjectStreamReader.Header(Encoding.ASCII.GetBytes("11 0 << /A 1 >>"), dictionary));
    }

    /// <summary>
    /// ISO 32000-2, 7.5.7, sentences 32 to 35, 37, 39 and 47 (the pairs of the header in increasing order of offset; each object begins at its
    /// offset from /First): a foreign object stream whose header names its objects at falling offsets — object 1 last in the data, object 3
    /// first. Each object is read at the offset its pair names: its own value, nothing is rebuilt.
    /// </summary>
    [Fact]
    public void ObjectStream_OffsetsFalling_EachObjectReadAtItsOffset()
    {
        using var doc = PdfDocument.Open(P2InAnObjectStream(offsets: [140, 70, 0]));
        Assert.False(doc.WasRepaired);
        for (var n = 1; n <= 3; n++) Assert.Equal(n, P2Probe(doc, n));
        Assert.Equal(1, doc.PageCount);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.7, sentence 48 (the first object need not follow the header directly; /First gives where it begins): an object stream
    /// with bytes between its header and /First — a string „(falsch)“ and spaces that a reader starting right after the header would take as the
    /// first object. The first object is read at /First: the catalogue with its own value.
    /// </summary>
    [Fact]
    public void ObjectStream_BytesBetweenTheHeaderAndFirst_TheFirstObjectReadAtFirst()
    {
        using var doc = PdfDocument.Open(P2InAnObjectStream(padding: "(falsch)   "));
        Assert.False(doc.WasRepaired);
        Assert.IsType<PdfDictionary>(doc.GetObject(1));
        for (var n = 1; n <= 3; n++) Assert.Equal(n, P2Probe(doc, n));
        Assert.Equal(1, doc.PageCount);
    }

    // ------------------------------------------------------------ 7.5.8.1: cross-reference streams instead of the classic table (Z75)

    /// <summary>
    /// ISO 32000-2, 7.5.8.1, sentences 1, 4, 5 and 13 to 16 (from PDF 1.5 the cross-references may be a stream; its fields take offsets of any
    /// size), with 7.5.4 (the classic table's offsets have ten digits): an update appended to a file of PDF 1.7 with a classic table, whose new
    /// objects — ten streams of 1.05 · 10^9 bytes, one block of memory that is never filled — carry the file past 9 999 999 999 bytes. The update
    /// is written with a cross-reference stream instead of being refused. No file of this size: the bytes go into a
    /// sink that counts them. Writing a file anew: <see cref="Writer_From15_BeyondTheLimitOfTheClassicTable_WritesACrossReferenceStream"/> (docs/FEHLERGEDAECHTNIS.md, No. 1376).
    /// </summary>
    [Fact]
    public void Append_From15_BeyondTheLimitOfTheClassicTable_WritesACrossReferenceStream()
    {
        var (text, at) = P2Page();
        P2Table(text, at, "/Size 5 /Root 1 0 R");
        using var doc = PdfDocument.Open(P2Bytes(text));
        Assert.Equal(PdfVersion.V17, doc.Version);
        var update = new IncrementalUpdate(doc);
        var data = GC.AllocateUninitializedArray<byte>(1_050_000_000);
        for (var i = 0; i < 10; i++) update.Add(new PdfStream(new PdfDictionary(), data));
        var sink = new P1Sink();
        var refused = Record.Exception(() => update.WriteTo(sink));
        Assert.Null(refused);
        Assert.True(sink.Written > PdfLimits.MaxTableOffset, $"nur {sink.Written} Bytes: die Lage ist nicht hergestellt");
        var tail = sink.Tail;
        Assert.DoesNotMatch(@"(?m)^xref\r?$", tail);
        Assert.Matches(@"/Type ?/XRef\b", tail);
        Assert.True(P1StartXRef(tail) > PdfLimits.MaxTableOffset);
    }

    // ------------------------------------------------------------ 7.5.8.2: the dictionary of a cross-reference stream

    /// <summary>
    /// A file of catalogue, page tree, page and content (objects 5 to 8) with a cross-reference stream as object 9 whose /Index is [0 1 5 5] —
    /// a reader that ignores /Index takes the rows as objects 0 to 5 and finds no catalogue.
    /// </summary>
    private static byte[] P2NumberedFromFive(string w, string index, string filter = "/FlateDecode", string extraObject = "")
    {
        var (text, at) = P2Page(first: 5);
        if (extraObject.Length > 0) P2Object(text, at, 12, extraObject);
        P2XRefStream(text, at, 9, $"/Size {(extraObject.Length > 0 ? 13 : 10)} /Root 5 0 R {w} {index}", [1, 4, 2],
            _ => P2RowsOf(at, 0, 0).Concat(P2RowsOf(at, 5, 9)), filter);
        return P2Bytes(text);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.8.2, sentences 1 to 6 (the values of the stream's dictionary — /W and /Index among them — are direct objects; the stream
    /// is not encrypted and has no /Crypt filter): a foreign cross-reference stream whose /W, or whose /Index, is an indirect reference. The
    /// reader cannot use it — it reads the cross-references before any object —, takes the cross-references as damaged and rebuilds them from
    /// the objects of the file, which it says in „Probleme“: every object is found at its place, the page is there.
    /// </summary>
    [Theory]
    [InlineData("/W 12 0 R", "/Index [0 1 5 5]")]
    [InlineData("/W [1 4 2]", "/Index 12 0 R")]
    public void XRefStream_IndirectWOrIndex_RebuiltWithNotice_EachObjectAtItsPlace(string w, string index)
    {
        var value = w.Contains(" R", StringComparison.Ordinal) ? "[1 4 2]" : "[0 1 5 5]";
        using var doc = PdfDocument.Open(P2NumberedFromFive(w, index, extraObject: value));
        Assert.True(doc.WasRepaired);
        Assert.NotEmpty(doc.Problems);
        for (var n = 5; n <= 7; n++) Assert.Equal(n, P2Probe(doc, n));
        Assert.Equal(1, doc.PageCount);
        Assert.Contains("Seitentext", P2Text(doc));
    }

    /// <summary>
    /// ISO 32000-2, 7.5.8.2, sentences 1 to 6 (the cross-reference stream is not encrypted; 7.4.10: /Crypt only as the first filter of a chain),
    /// the case of a named /Crypt: a foreign cross-reference stream with /Filter [/Crypt /FlateDecode] in a file without encryption. /Crypt
    /// without parameters is the identity filter, so the data are read as they stand (S-A A308; S-A A109 is the same for /Crypt at a later place of the chain):
    /// the cross-references are read, nothing is rebuilt.
    /// </summary>
    [Fact]
    public void XRefStream_CryptFilterNamed_ReadAsIdentity_NothingRebuilt()
    {
        using var doc = PdfDocument.Open(P2NumberedFromFive("/W [1 4 2]", "/Index [0 1 5 5]", "[/Crypt /FlateDecode]"));
        Assert.False(doc.WasRepaired);
        Assert.Empty(doc.Problems);
        for (var n = 5; n <= 7; n++) Assert.Equal(n, P2Probe(doc, n));
        Assert.Equal(1, doc.PageCount);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.8.2, Table 17, sentences 16T to 18T (/Index: pairs of first number and count, ascending, the ranges do not overlap): a
    /// foreign cross-reference stream whose /Index is [0 5 2 1] — object 2 in both subsections, the first row at the page tree with /Probe 2,
    /// the second at another definition with /Probe 22. The first row read counts: object 2 is the page tree with /Probe 2, nothing is rebuilt.
    /// The tolerance is S-A A307.
    /// </summary>
    [Fact]
    public void XRefStream_ANumberInTwoSubsections_TheFirstRowCounts()
    {
        var text = new StringBuilder(P2Head);
        var at = new Dictionary<int, long>();
        P2Object(text, at, 1, "<< /Type /Catalog /Pages 2 0 R /Probe 1 >>");
        P2Object(text, at, 2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /Probe 2 >>");
        P2Object(text, at, 3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Probe 3 >>");
        var other = text.Length;
        text.Append("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 /Probe 22 >>\nendobj\n");
        P2XRefStream(text, at, 4, "/Size 5 /Root 1 0 R /W [1 4 2] /Index [0 5 2 1]", [1, 4, 2], own =>
        {
            at[4] = own;
            return P2RowsOf(at, 0, 4).Append((1, other, 0));
        });
        using var doc = PdfDocument.Open(P2Bytes(text));
        Assert.False(doc.WasRepaired);
        Assert.Equal(2, P2Probe(doc, 2));
        Assert.Equal(1, doc.PageCount);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.8.2, Table 17, sentences 26T, 28T and 30T to 34T (/W: the width of each field in bytes; an entry is as long as their sum):
    /// a cross-reference stream with /W [1 9 2] — an offset field of nine bytes, the leading one zero. The standard sets no upper bound for a
    /// width; the rows are twelve bytes long and are read at that length: every object at its place, nothing rebuilt (docs/FEHLERGEDAECHTNIS.md, No. 1374).
    /// </summary>
    [Fact]
    public void XRefStream_AFieldOfNineBytes_RowsReadAtTheirLength()
    {
        var text = new StringBuilder(P2Head);
        var at = new Dictionary<int, long>();
        P2Object(text, at, 1, "<< /Type /Catalog /Pages 2 0 R /Probe 1 >>");
        P2Object(text, at, 2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /Probe 2 >>");
        P2Object(text, at, 3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Probe 3 >>");
        P2XRefStream(text, at, 4, "/Size 5 /Root 1 0 R /W [1 9 2]", [1, 9, 2], own =>
        {
            at[4] = own;
            return P2RowsOf(at, 0, 4);
        });
        var file = P2Bytes(text);
        using (var source = PdfSource.FromBytes(file))
        {
            var entries = XRefReader.Read(source, 0).Entries;
            for (var n = 1; n <= 3; n++) Assert.Equal(new XRefEntry(XRefEntryType.InFile, at[n], 0), entries.GetValueOrDefault(n));
        }
        using var doc = PdfDocument.Open(file);
        Assert.False(doc.WasRepaired);
        for (var n = 1; n <= 3; n++) Assert.Equal(n, P2Probe(doc, n));
    }

    // ------------------------------------------------------------ 7.5.8.3: the entry of the stream itself

    /// <summary>A file of one A4 page whose cross-reference stream (object 5) has no row of its own: /Size 5, rows 0 to 4.</summary>
    private static byte[] P2XRefStreamWithoutItsOwnRow()
    {
        var (text, at) = P2Page();
        P2XRefStream(text, at, 5, "/Size 5 /Root 1 0 R /W [1 4 2]", [1, 4, 2], _ => P2RowsOf(at, 0, 4));
        return P2Bytes(text);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.8.3, sentences 29 and 30 (the cross-reference stream contains the entry of the stream itself; /Size counts it): a foreign
    /// cross-reference stream without a row of its own. Nothing refers to the stream, so nothing is missing: the file is read without repair and
    /// without notice, its page and text are there. The same holds where the file is read to find an electronic invoice — the invoice module
    /// opens it through the same reader.
    /// </summary>
    [Fact]
    public void XRefStream_WithoutARowOfItsOwn_ReadWithoutRepair()
    {
        using var doc = PdfDocument.Open(P2XRefStreamWithoutItsOwnRow());
        Assert.False(doc.WasRepaired);
        Assert.Empty(doc.Problems);
        for (var n = 1; n <= 3; n++) Assert.Equal(n, P2Probe(doc, n));
        Assert.Contains("Seitentext", P2Text(doc));
    }

    /// <summary>
    /// ISO 32000-2, 7.5.8.3, sentences 29 and 30, where a signature is checked: the file whose cross-reference stream has no row of its own,
    /// signed with an update. The update gives its first new object the number one above /Size — the number the old stream has without a row —,
    /// which an update may do; the signature checks out and the signed file opens without repair.
    /// </summary>
    [Fact]
    public void Sign_AFileWhoseCrossReferenceStreamHasNoRowOfItsOwn_TheSignatureIsValid()
    {
        var file = P2XRefStreamWithoutItsOwnRow();
        var signed = P2Signed(file);
        Assert.Equal(file, signed.AsSpan(0, file.Length).ToArray());
        P2SignatureValid(signed);
        using var doc = PdfDocument.Open(signed);
        Assert.Contains("Seitentext", P2Text(doc));
    }

    // ------------------------------------------------------------ 7.5.8.4: no comment in a classic table

    /// <summary>
    /// ISO 32000-2, 7.5.8.4, sentences 75 to 77 and 83 (no comment between the entries of a classic table — 7.5.4, sentence 12), where the
    /// program prints: the files it hands to the printer — the print sheets and the pages of images — have a classic table of 20-byte entries
    /// from „xref“ to „trailer“ with nothing else between them, no comment among them.
    /// </summary>
    [Fact]
    public void PrintFiles_TheirClassicTableHasNoComment()
    {
        static void TableWithoutComment(byte[] file)
        {
            var text = Encoding.Latin1.GetString(file);
            var from = text.LastIndexOf("\nxref", StringComparison.Ordinal) + 1;
            var to = text.IndexOf("trailer", from, StringComparison.Ordinal);
            Assert.True(from > 0 && to > from, "the file ends with a classic table");
            var table = text[from..to];
            Assert.DoesNotContain("%", table);
            Assert.Matches(@"\Axref\r?\n(\d+ \d+\r?\n(\d{10} \d{5} [nf](\r\n| \r| \n))+)+\z", table);
        }
        using var original = PdfDocument.Open(TestPdf.Simple(2).Build());
        using var flat = SheetPdf.Flatten(original, PageItem.From(original));
        int[] indices = [0, 1];
        var sheets = PrintLayout.Arrange([.. indices.Select(i => (flat.Pages[i].Width, flat.Pages[i].Height))],
            new PrintLayoutOptions { Scaling = PrintScaling.ActualSize, Margin = 0, PaperWidth = 612, PaperHeight = 792 });
        using (var sheet = new MemoryStream())
        {
            SheetPdf.Write(flat, indices, sheets, sheet);
            TableWithoutComment(sheet.ToArray());
        }
        using var raster = new MemoryStream();
        var builder = new RasterPdfBuilder(raster);
        builder.AddPage(100, 100, Encoding.Latin1.GetBytes(P2Flate(new byte[2 * 2 * 3])), "FlateDecode", 2, 2);
        builder.Finish();
        TableWithoutComment(raster.ToArray());
    }
}
