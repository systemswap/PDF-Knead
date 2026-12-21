using System.Diagnostics;
using System.Text;
using System.Xml;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

public sealed partial class M3NormTests
{
    /// <summary>
    /// A one-page file with one embedded file (object 6) of the given /Subtype entry (as in the file, empty for none) and data, listed in
    /// /Names /EmbeddedFiles and associated in the catalogue's /AF; more objects from 7 on, the catalogue with <paramref name="catalogue"/>.
    /// </summary>
    private static byte[] P8File(string subtype, string data, string name = "anlage.dat", string catalogue = "",
        Dictionary<int, object>? more = null)
    {
        var objects = new Dictionary<int, object>
        {
            [1] = $"<</Type/Catalog/Pages 2 0 R/Names<</EmbeddedFiles<</Names[({name}) 5 0 R]>>>>/AF[5 0 R]{catalogue}>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            [3] = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 4 0 R/Resources<<>>>>",
            [4] = ("", "0 0 1 rg 72 600 200 100 re f"),
            [5] = $"<</Type/Filespec/F({name})/UF({name})/AFRelationship/Data/EF<</F 6 0 R/UF 6 0 R>>>>",
            [6] = ($"/Type/EmbeddedFile{subtype}/Params<</ModDate(D:20261115120000+01'00')>>", data),
        };
        if (more is not null)
            foreach (var (number, obj) in more) objects[number] = obj;
        return TestFiles.Build(objects);
    }

    /// <summary>The embedded file of a file: the first entry of /Names /EmbeddedFiles, its /EF /F.</summary>
    private static PdfStream P8Embedded(PdfDocument doc)
    {
        var names = doc.Catalog!.GetDictionary(PdfName.Get("Names"))!.GetDictionary(PdfName.Get("EmbeddedFiles"))!.GetArray(PdfName.Get("Names"))!;
        var spec = Assert.IsType<PdfDictionary>(names.Get(1));
        return Assert.IsType<PdfStream>(spec.GetDictionary(PdfName.Get("EF"))!.Get(PdfName.Get("F")));
    }

    /// <summary>The file written on a way — „1.7“ or „2.0“ saved as that version, „A3b“ as a PDF/A-3b copy — and the PDF/A check of the copy.</summary>
    private static (byte[] Bytes, IReadOnlyList<PdfAViolation> Violations) P8Written(byte[] file, string way)
    {
        using var doc = PdfDocument.Open(file);
        if (way == "A3b")
        {
            var result = PdfAExport.Write(doc, PageItem.From(doc), PdfAConformance.A3b);
            return (result.Bytes, result.Violations);
        }
        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { Version = way });
        return (output.ToArray(), []);
    }

    /// <summary>
    /// RFC 2046, 5.2.4, sentences 1–4: a subtype of „message“ a program does not know is treated like application/octet-stream — data passed
    /// on as it is. Embedded files of type message/rfc822 and of an unknown subtype of message (with bytes above 127) are foreign data:
    /// saved as 1.7 and as 2.0, their /Subtype and their bytes stay exactly as they were, nothing is taken apart or re-encoded.
    /// </summary>
    [Theory]
    [InlineData("message#2Frfc822", "message/rfc822", "1.7")]
    [InlineData("message#2Frfc822", "message/rfc822", "2.0")]
    [InlineData("message#2Fx-unbekannt", "message/x-unbekannt", "1.7")]
    [InlineData("message#2Fx-unbekannt", "message/x-unbekannt", "2.0")]
    public void P8_MessageAttachments_SavedAs17And20_TypeAndBytesUnchanged(string written, string expected, string version)
    {
        var data = expected == "message/rfc822"
            ? "From: Max Mustermann <max@example.org>\r\nTo: Erika Mustermann <erika@example.org>\r\nSubject: Probe\r\nMIME-Version: 1.0\r\n" +
              "Content-Type: text/plain; charset=us-ascii\r\n\r\nGuten Tag.\r\n"
            : "Kopf: Wert\r\n\r\n\u00e4\u00f6\u00fc\u00df\u0080\u00ff\u0001 Daten in acht Bit\r\n";
        var (bytes, _) = P8Written(P8File("/Subtype/" + written, data, "nachricht.eml"), version);
        using var saved = PdfDocument.Open(bytes);
        var file = P8Embedded(saved);
        Assert.Equal(expected, file.Dictionary.GetName(PdfName.Subtype)?.Value);
        Assert.Equal(Encoding.Latin1.GetBytes(data), saved.GetStreamData(file));
    }

    /// <summary>
    /// RFC 2046, 6, sentences 1–3: a value with „X-“ is private; a value that has a public definition never begins with „X-“. The XMP of a
    /// PDF/A copy names the format of the file as application/pdf — the registered public type, no private value — for every part, also
    /// where the source's packet named a private format itself (that one is not carried over).
    /// </summary>
    [Theory]
    [InlineData(PdfAConformance.A1b)]
    [InlineData(PdfAConformance.A2b)]
    [InlineData(PdfAConformance.A3b)]
    [InlineData(PdfAConformance.A4)]
    public void P8_PdfACopy_XmpNamesTheRegisteredFormat(PdfAConformance part)
    {
        const string packet = "<?xpacket begin=\"\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\">" +
                              "<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description rdf:about=\"\" " +
                              "xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:format>application/x-eigen</dc:format></rdf:Description>" +
                              "</rdf:RDF></x:xmpmeta><?xpacket end=\"w\"?>";
        var source = P8File("/Subtype/application#2Fpdf", "%PDF-1.7 Anlage", "anlage.pdf", "/Metadata 7 0 R",
            new() { [7] = ("/Type/Metadata/Subtype/XML", packet) });
        using var doc = PdfDocument.Open(source);
        var copy = PdfAExport.Write(doc, PageItem.From(doc), part);
        using var written = PdfDocument.Open(copy.Bytes);
        var xml = new XmlDocument { XmlResolver = null };
        xml.LoadXml(Encoding.UTF8.GetString(written.GetStreamData((PdfStream)written.Catalog!.Get(PdfName.Metadata))).TrimStart('\uFEFF'));
        var formats = xml.GetElementsByTagName("format", "http://purl.org/dc/elements/1.1/").OfType<XmlElement>().Select(e => e.InnerText.Trim()).ToList();
        Assert.Equal(["application/pdf"], formats);
        Assert.DoesNotContain(formats, f => f.StartsWith("x-", StringComparison.OrdinalIgnoreCase) || f.Contains("/x-", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// RFC 2046, 6, sentences 1–3 (side Lesen, the ways 1.7, 2.0 and PDF/A-3): a private media type — a top-level type or a subtype with
    /// „X-“ — is a media type by agreement of those who use it. An embedded file of such a type keeps it exactly when saved as 1.7, as 2.0
    /// and as a PDF/A-3 copy; it is neither replaced by „unknown data“ nor rewritten, and the PDF/A check of the copy accepts it as the
    /// file's media type (ISO 19005-3, 6.8).
    /// </summary>
    [Theory]
    [InlineData("X-Eigen#2FDaten", "X-Eigen/Daten", "1.7")]
    [InlineData("X-Eigen#2FDaten", "X-Eigen/Daten", "2.0")]
    [InlineData("X-Eigen#2FDaten", "X-Eigen/Daten", "A3b")]
    [InlineData("application#2Fx-eigen", "application/x-eigen", "1.7")]
    [InlineData("application#2Fx-eigen", "application/x-eigen", "2.0")]
    [InlineData("application#2Fx-eigen", "application/x-eigen", "A3b")]
    public void P8_PrivateMediaType_KeptOnEveryWay(string written, string expected, string way)
    {
        const string data = "Eigene Daten, nach Absprache gelesen.";
        var (bytes, violations) = P8Written(P8File("/Subtype/" + written, data), way);
        using var saved = PdfDocument.Open(bytes);
        var file = P8Embedded(saved);
        Assert.Equal(expected, file.Dictionary.GetName(PdfName.Subtype)?.Value);
        Assert.Equal(Encoding.Latin1.GetBytes(data), saved.GetStreamData(file));
        Assert.DoesNotContain(violations, v => v.Id == PdfARules.AttachmentMime.Id(PdfAConformance.A3b));
    }

    /// <summary>
    /// RFC 2046, 6, sentences 1–3 (side Lesen): an embedded file of a private media type (top-level type or subtype with „X-“, in either
    /// case) is read with its type unchanged, and the PDF/A check counts it as a media type — it does not report the kind as missing
    /// (ISO 19005-3, 6.8). Control: a /Subtype that is no media type at all is reported.
    /// </summary>
    [Theory]
    [InlineData("X-Eigen#2FDaten", "X-Eigen/Daten")]
    [InlineData("x-eigen#2Fdaten", "x-eigen/daten")]
    [InlineData("application#2Fx-eigen", "application/x-eigen")]
    [InlineData("application#2FX-Eigen", "application/X-Eigen")]
    public void P8_PrivateMediaType_ReadUnchanged_CountsAsMediaTypeInThePdfACheck(string written, string expected)
    {
        var rule = Assert.IsType<string>(PdfARules.AttachmentMime.Id(PdfAConformance.A3b));
        using (var none = PdfDocument.Open(P8File("/Subtype/Eigen", "Eigene Daten")))
            Assert.Contains(PdfACheck.Check(none, PdfAConformance.A3b), v => v.Id == rule);
        using var doc = PdfDocument.Open(P8File("/Subtype/" + written, "Eigene Daten"));
        Assert.Equal(expected, P8Embedded(doc).Dictionary.GetName(PdfName.Subtype)?.Value);
        Assert.DoesNotContain(PdfACheck.Check(doc, PdfAConformance.A3b), v => v.Id == rule);
    }

    private static bool P8Has(string? text) => text is not null && text.Contains("Geheim 4711", StringComparison.OrdinalIgnoreCase);

    /// <summary>An XML file whose document type declares an external entity naming a local file, and whose element refers to it.</summary>
    private static byte[] P8XmlWithExternalEntity(string marked) =>
        Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE rechnung [<!ENTITY anhang SYSTEM \"{new Uri(marked).AbsoluteUri}\">]>\n" +
                               "<rechnung><kunde>Max Mustermann</kunde><notiz>&anhang;</notiz></rechnung>\n");

    /// <summary>
    /// RFC 2046, 9, sentences 1–4: data whose type can make the receiving program act on its own needs special care. An embedded XML file
    /// that declares an external entity naming a local file holding the redacted words is searched for them before redacting: nothing is
    /// loaded — the words of that file are not found in the attachment — and the search ends with the same fixed result each time. Control:
    /// words in the XML itself are still found.
    /// </summary>
    [Fact]
    public void P8_XmlAttachmentWithExternalEntity_NothingLoaded_FixedResult()
    {
        var marked = TestFiles.Write("Konto: Geheim 4711"u8.ToArray(), "quelle.txt");
        var xml = P8XmlWithExternalEntity(marked);
        var first = AttachmentText.Search(xml, P8Has);
        Assert.NotEqual(AttachmentSearch.Hit, first);
        Assert.Equal(first, AttachmentText.Search(xml, P8Has));
        var own = Encoding.UTF8.GetString(xml).Replace("Max Mustermann", "Geheim 4711", StringComparison.Ordinal);
        Assert.Equal(AttachmentSearch.Hit, AttachmentText.Search(Encoding.UTF8.GetBytes(own), P8Has));
    }

    /// <summary>
    /// RFC 2046, 9, sentences 1–4: an embedded XML file with nested internal entities (each ten times the one before, nine levels) is not
    /// expanded by the search for redacted text: it ends at once with a fixed result instead of building a text of a thousand million
    /// characters.
    /// </summary>
    [Fact]
    [Trait(TestKind.Name, TestKind.Time)]
    public void P8_XmlAttachmentWithEntityExpansion_NotExpanded_EndsInTime()
    {
        var sb = new StringBuilder("<?xml version=\"1.0\"?><!DOCTYPE r [<!ENTITY e0 \"ab\">");
        for (var i = 1; i <= 9; i++)
            sb.Append($"<!ENTITY e{i} \"").Append(string.Concat(Enumerable.Repeat($"&e{i - 1};", 10))).Append("\">");
        sb.Append("]><r>&e9;</r>");
        var data = Encoding.UTF8.GetBytes(sb.ToString());
        var watch = Stopwatch.StartNew();
        var first = AttachmentText.Search(data, P8Has);
        Assert.True(watch.ElapsedMilliseconds < 2000 * TestKind.Factor, $"{watch.ElapsedMilliseconds} ms");
        Assert.NotEqual(AttachmentSearch.Hit, first);
        Assert.Equal(first, AttachmentText.Search(data, P8Has));
    }

    /// <summary>
    /// RFC 2046, 9, sentences 1–4 (way Schwärzen, the leak search of the redaction check): a file whose embedded XML declares an external
    /// entity naming a local file with the redacted words — the check loads nothing and finds nothing of that file, neither in the content of
    /// the attachment nor elsewhere.
    /// </summary>
    [Fact]
    public void P8_RedactionLeakSearch_XmlAttachmentWithExternalEntity_NothingLoaded()
    {
        var marked = TestFiles.Write("Konto: Geheim 4711"u8.ToArray(), "quelle.txt");
        var file = P8File("/Subtype/text#2Fxml", Encoding.Latin1.GetString(P8XmlWithExternalEntity(marked)), "rechnung.xml");
        var hits = PdfKnead.Cli.LeakSearch.Find(file, ["Geheim 4711"], null, out _);
        Assert.Empty(hits);
    }

    /// <summary>
    /// RFC 2046, 9, sentences 1–4: a mail link in a file can make the mail program act — add a hidden blind copy, attach a local file, or add
    /// a header line through a line break in the subject. A link (URI action) with a mailto address carrying a blind copy, an attachment and
    /// a header line in the subject hands over only what the question before opening shows — recipient, subject as one line, text — and warns
    /// about what is left out, as a mail address read from a code does (`BarcodeMeaningTests.MailAddress_OnlyWhatIsShown_IsHandedOver`;
    /// both read the address through `MailtoAddress`, docs/FEHLERGEDAECHTNIS.md, No. 1388). A mail address without a recipient is not
    /// opened, and the question says why.
    /// </summary>
    [Fact]
    public void P8_MailLink_OnlyWhatTheQuestionShows_IsHandedOver()
    {
        const string address = "mailto:info@example.org?subject=Angebot%0D%0ABcc:%20dieb@example.net&bcc=dieb@example.net&attach=~/.ssh/id_ed25519&body=Guten%20Tag";
        var file = TestFiles.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            [3] = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 4 0 R/Resources<<>>/Annots[5 0 R]>>",
            [4] = ("", "0 0 1 rg 72 600 200 100 re f"),
            [5] = $"<</Type/Annot/Subtype/Link/Rect[72 600 272 700]/A<</S/URI/URI({address})>>>>",
        });
        using var doc = PdfDocument.Open(file);
        var link = Assert.IsType<AddressLink>(Assert.Single(PageLinks.Of(doc, 0)).Target);
        var target = Assert.IsType<string>(link.OpenTarget);
        Assert.StartsWith("mailto:info@example.org", target, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("bcc=", target, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("attach", target, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("%0D", target, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("%0A", target, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(link.Check.Warnings, w => w.Contains("dieb@example.net", StringComparison.Ordinal));
        Assert.Contains(link.Check.Warnings, w => w.Contains("id_ed25519", StringComparison.Ordinal));
        Assert.Equal("mailto:info@example.org?subject=Angebot%20%20Bcc%3A%20dieb%40example.net&body=Guten%20Tag", target);

        var nobody = PdfKnead.Core.Security.AddressCheck.Check("mailto:?subject=Hallo&bcc=dieb@example.net");
        Assert.Null(nobody.Target);
        Assert.Equal(2, nobody.Warnings.Count);
        var plain = PdfKnead.Core.Security.AddressCheck.Check("mailto:info@example.org");
        Assert.Equal("mailto:info@example.org", plain.Target);
        Assert.Empty(plain.Warnings);
    }
}
