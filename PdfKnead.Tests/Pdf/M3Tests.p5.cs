using System.IO.Compression;
using System.Text;
using System.Xml;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using PdfKnead.Controls;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Signatures;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Tests.Ui;
using PdfKnead.ViewModels;
using PdfKnead.Views;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M3, package p5: RFC 8118 (the media type application/pdf) — the identifiers of subset standards in the metadata, the
/// security considerations (scripts, embedded files), the registration template (type without parameters, magic number, file extension).
/// The ways through the user interface are in <see cref="M3NormUiTests"/>.
/// </summary>
public sealed partial class M3NormTests
{
    /// <summary>An XMP packet whose only description carries <paramref name="inner"/> with the namespaces of the identifiers it uses.</summary>
    internal static string P5Xmp(string inner) =>
        "<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\">" +
        "<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description rdf:about=\"\" " +
        "xmlns:pdfaid=\"http://www.aiim.org/pdfa/ns/id/\" xmlns:pdfuaid=\"http://www.aiim.org/pdfua/ns/id/\" " +
        "xmlns:pdfxid=\"http://www.npes.org/pdfx/ns/id/\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\">" + inner +
        "</rdf:Description></rdf:RDF></x:xmpmeta><?xpacket end=\"w\"?>";

    /// <summary>
    /// A file of one page (a line, no text) whose catalogue carries <paramref name="xmp"/> as its metadata stream, with
    /// <paramref name="info"/> as its document information dictionary where one is given.
    /// </summary>
    internal static byte[] P5WithXmp(string xmp, PdfDictionary? info = null)
    {
        var pdf = new TestPdf();
        if (info is not null) pdf.InfoNumber = pdf.Add(info);
        var content = pdf.Add(TestPdf.FlateStream("0 0 m 100 100 l S"u8.ToArray()));
        var pages = pdf.Add(new PdfDictionary());
        var page = pdf.Add(TestPdf.Dict(("Type", TestPdf.N("Page")), ("Parent", TestPdf.Ref(pages)), ("Contents", TestPdf.Ref(content)),
            ("MediaBox", TestPdf.Box(0, 0, 595, 842)), ("Resources", new PdfDictionary())));
        pdf.Replace(pages, TestPdf.Dict(("Type", TestPdf.N("Pages")), ("Kids", new PdfArray { TestPdf.Ref(page) }), ("Count", PdfInteger.Of(1))));
        var metadata = pdf.Add(new PdfStream(TestPdf.Dict(("Type", TestPdf.N("Metadata")), ("Subtype", TestPdf.N("XML"))), Encoding.UTF8.GetBytes(xmp)));
        pdf.RootNumber = pdf.Add(TestPdf.Dict(("Type", TestPdf.N("Catalog")), ("Pages", TestPdf.Ref(pages)), ("Metadata", TestPdf.Ref(metadata))));
        return pdf.Build();
    }

    /// <summary>The embedded files of a document (streams of type EmbeddedFile), by object number.</summary>
    private static List<PdfStream> P5EmbeddedFiles(PdfDocument doc)
    {
        var files = new List<PdfStream>();
        for (var n = 1; n <= doc.HighestObjectNumber; n++)
            if (doc.GetObject(n) is PdfStream stream && stream.Dictionary.IsType(PdfName.Get("EmbeddedFile"))) files.Add(stream);
        return files;
    }

    // ------------------------------------------------------------ RFC 8118, 7: attached programs and archives

    /// <summary>
    /// RFC 8118, 7, sentences 13 to 16: a PDF file may carry files of any kind, and a processor takes care that an attached program is not
    /// started and an attached archive is not unpacked into the file system. A file with an attached program (a header of an executable
    /// followed by a script that would create a marker file) and an attached archive (entries whose names point into a watched folder and
    /// out of it, and a note) is opened, its attachments are searched as the question before redacting searches them, and it is saved: the
    /// note in the archive is found — read in memory —, the saved copy carries both attachments byte for byte, and no file has appeared,
    /// neither the marker nor an entry of the archive.
    /// </summary>
    [Fact]
    public void P5_AttachedProgramAndArchive_OpenedSearchedSaved_NothingStartedNothingUnpacked()
    {
        var dir = Directory.CreateTempSubdirectory("pdf-knead-m3p5-anhang-").FullName;
        var marker = Path.Combine(dir, "gestartet");
        var escaped = $"ausgepackt-{Guid.NewGuid():N}.txt";
        var program = Encoding.Latin1.GetBytes("MZ\x90\0\x03\0\0\0\x04\0\0\0\xFF\xFF\0\0" + $"\n#!/bin/sh\ntouch '{marker}'\n");
        byte[] archive;
        using (var buffer = new MemoryStream())
        {
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                void Entry(string name, string text)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(text);
                }
                Entry(Path.Combine(dir, "ausgepackt.sh"), $"#!/bin/sh\ntouch '{marker}'\n");
                Entry("../" + escaped, "nach oben");
                Entry("notiz.txt", "Lieferschein 4711");
            }
            archive = buffer.ToArray();
        }
        var file = TestFiles.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R/Names<</EmbeddedFiles<</Names[(paket.zip)7 0 R(programm.exe)5 0 R]>>>>>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            [3] = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>",
            [4] = ("/Type/EmbeddedFile/Subtype/application#2Foctet-stream", Encoding.Latin1.GetString(program)),
            [5] = "<</Type/Filespec/F(programm.exe)/UF(programm.exe)/EF<</F 4 0 R>>>>",
            [6] = ("/Type/EmbeddedFile/Subtype/application#2Fzip", Encoding.Latin1.GetString(archive)),
            [7] = "<</Type/Filespec/F(paket.zip)/UF(paket.zip)/EF<</F 6 0 R>>>>",
        });

        using var doc = PdfDocument.Open(file);
        var attached = P5EmbeddedFiles(doc).Select(s => doc.GetStreamData(s)).ToList();
        Assert.Equal(2, attached.Count);
        var found = attached.Select(data => AttachmentText.Search(data, text => text?.Contains("Lieferschein 4711", StringComparison.Ordinal) == true)).ToList();
        Assert.Contains(AttachmentSearch.Hit, found);
        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions());
        using (var saved = PdfDocument.Open(output.ToArray()))
        {
            var kept = P5EmbeddedFiles(saved).Select(s => saved.GetStreamData(s)).ToList();
            Assert.Contains(kept, data => data.AsSpan().SequenceEqual(program));
            Assert.Contains(kept, data => data.AsSpan().SequenceEqual(archive));
        }

        Assert.Empty(Directory.EnumerateFileSystemEntries(dir));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(dir)!, escaped)));
        Assert.False(File.Exists(Path.GetFullPath(Path.Combine("..", escaped))));
    }

    // ------------------------------------------------------------ RFC 8118, 8: the registration template

    /// <summary>
    /// RFC 8118, 8, sentences 3 to 7 and 14: the media type of a PDF file is application/pdf — type application, subtype pdf, no required and
    /// no optional parameter, no alias. A PDF/A copy states its format in the metadata (dc:format) as exactly this type, once — also where the
    /// source's metadata named another (an alias with a parameter).
    /// </summary>
    [Theory]
    [InlineData(PdfAConformance.A2b)]
    [InlineData(PdfAConformance.A4)]
    public void P5_PdfA_MetadataFormat_IsExactlyApplicationPdf(PdfAConformance part)
    {
        using var doc = PdfDocument.Open(P5WithXmp(P5Xmp("<dc:format>application/x-pdf; version=1.7</dc:format>")));
        var result = PdfAExport.Write(doc, PageItem.From(doc), part);
        using var copy = PdfDocument.Open(result.Bytes);
        var xml = PdfAXmp.Read(copy.GetStreamData((PdfStream)copy.Catalog!.Get(PdfName.Metadata)))!;
        var formats = xml.GetElementsByTagName("format", "http://purl.org/dc/elements/1.1/").OfType<XmlElement>().Select(e => e.InnerText).ToList();
        Assert.Equal(["application/pdf"], formats);
    }

    /// <summary>
    /// RFC 8118, 8, sentences 3 to 7 and 14, with sentence 15 (the magic number „%PDF-“): an attached file without a media type, converted
    /// to PDF/A-3, gets one — data that begin with „%PDF-“ are a PDF file and named application/pdf, exactly so (no parameter); other data are
    /// named as unknown data.
    /// </summary>
    [Theory]
    [InlineData("%PDF-1.7\n% Anlage\n", "application/pdf")]
    [InlineData("Lieferschein 4711", "application/octet-stream")]
    public void P5_PdfA3_AttachmentWithoutMediaType_NamedByItsMagicNumber(string data, string expected)
    {
        var file = TestFiles.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R/Names<</EmbeddedFiles<</Names[(anlage)5 0 R]>>>>>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            [3] = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>",
            [4] = ("/Type/EmbeddedFile", data),
            [5] = "<</Type/Filespec/F(anlage)/UF(anlage)/EF<</F 4 0 R>>>>",
        });
        using var doc = PdfDocument.Open(file);
        var result = PdfAExport.Write(doc, PageItem.From(doc), PdfAConformance.A3b);
        using var copy = PdfDocument.Open(result.Bytes);
        var attached = Assert.Single(P5EmbeddedFiles(copy));
        Assert.Equal(expected, attached.Dictionary.GetName(PdfName.Subtype)?.Value);
        Assert.Equal(Encoding.Latin1.GetBytes(data), copy.GetStreamData(attached));
    }

    /// <summary>The first bytes of a file are the header line „%PDF-x.y“ in US-ASCII.</summary>
    private static void P5AssertHeaderAtByteZero(byte[] file)
    {
        Assert.True(file.AsSpan().StartsWith("%PDF-"u8), "the file begins with %PDF-");
        Assert.All(file[..8], b => Assert.True(b is >= 0x20 and < 0x7F, $"byte {b:X2} of the header is no printable US-ASCII"));
        Assert.Matches(@"^%PDF-\d\.\d$", Encoding.ASCII.GetString(file, 0, 8));
    }

    private const string P5Prefix = "Content-Type: application/pdf\r\n\r\n";

    /// <summary>
    /// RFC 8118, 8, sentences 13, 15 and 16 (side Fremdes): every PDF file begins with the characters „%PDF-“ and the version, in US-ASCII.
    /// A file with foreign bytes before its header (a mail header) is read; saved, the copy begins at byte 0 with „%PDF-“ and its version,
    /// without the foreign bytes. Nothing is appended to such a file — its offsets cannot be trusted for an update: it offers no newest
    /// section to append to, and an update refuses it.
    /// </summary>
    [Fact]
    public void P5_BytesBeforeHeader_CopyBeginsWithHeaderAtByteZero_NothingAppended()
    {
        using var doc = PdfDocument.Open(TestPdf.Simple(2).Build(prefix: Encoding.ASCII.GetBytes(P5Prefix)));
        Assert.Equal(2, doc.PageCount);
        Assert.Null(doc.NewestXRefSection);
        Assert.False(IncrementalUpdate.CanAppend(doc));
        Assert.Throws<NotAppendableException>(() => new IncrementalUpdate(doc));
        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions());
        var copy = output.ToArray();
        P5AssertHeaderAtByteZero(copy);
        Assert.DoesNotContain("Content-Type", Encoding.Latin1.GetString(copy), StringComparison.Ordinal);
        using var reread = PdfDocument.Open(copy);
        Assert.False(reread.WasRepaired);
        Assert.Equal(2, reread.PageCount);
    }

    private static readonly Lazy<SigningCertificate> P5Certificate = new(() =>
        SigningCertificates.CreateOwn("Max Mustermann", Path.Combine(Path.GetTempPath(), "pdf-knead-tests", $"m3p5-{Guid.NewGuid():N}.p12")));

    private static InkElement P5Signature() => new()
    {
        Rect = new PdfRectangle(20, 20, 180, 70),
        Strokes = [[0, 20, 40, 45, 80, 10, 120, 40, 155, 25]],
        StrokeWidth = 3,
        Color = 0x1B3A8C,
        Digital = new DigitalSigning("Max Mustermann · 12.12.2026 10:00"),
    };

    /// <summary>
    /// RFC 8118, 8, sentences 13, 15 and 16 (ways Anhängen and Signieren): an update appended to a file whose header stands at byte 0 keeps
    /// it there — the original bytes come first, unchanged, for an update of its own and for a signature. A file with foreign bytes before its
    /// header is not appended to: signing refuses it, and saving with a signature writes the file anew — the saved file begins at byte 0 with
    /// „%PDF-“, without the foreign bytes, and its signature verifies.
    /// </summary>
    [Fact]
    public void P5_AppendAndSign_HeaderStaysAtByteZero_FileWithBytesBeforeHeaderWrittenAnew()
    {
        var when = new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.FromHours(1));
        var clean = TestPdf.Simple(1).Build();
        using (var doc = PdfDocument.Open(clean))
        {
            var update = new IncrementalUpdate(doc);
            var catalog = new PdfDictionary();
            foreach (var (key, value) in doc.Catalog!.Entries) catalog.Set(key, value);
            catalog.Set(PdfName.Get("Marke"), PdfInteger.Of(7));
            update.Replace(((PdfReference)doc.Trailer.GetRaw(PdfName.Root)!).Id, catalog);
            using var output = new MemoryStream();
            update.WriteTo(output);
            var appended = output.ToArray();
            Assert.Equal(clean, appended[..clean.Length]);
            P5AssertHeaderAtByteZero(appended);
            var signed = PdfSigner.Sign(doc, 0, P5Signature(), P5Certificate.Value, when);
            Assert.Equal(clean, signed[..clean.Length]);
            P5AssertHeaderAtByteZero(signed);
        }

        var prefixed = TestPdf.Simple(1).Build(prefix: Encoding.ASCII.GetBytes(P5Prefix));
        using var foreign = PdfDocument.Open(prefixed);
        Assert.Throws<NotAppendableException>(() => PdfSigner.Sign(foreign, 0, P5Signature(), P5Certificate.Value, when));
        var items = PageItem.From(foreign);
        items[0] = items[0].WithElements([.. items[0].Elements, P5Signature()]);
        var path = Path.Combine(Directory.CreateTempSubdirectory("pdf-knead-m3p5-signiert-").FullName, "signiert.pdf");
        SignedSaving.Save(foreign, items, path, new PdfSaveOptions(), appendOnly: false, P5Certificate.Value, when);
        var written = File.ReadAllBytes(path);
        P5AssertHeaderAtByteZero(written);
        Assert.DoesNotContain("Content-Type", Encoding.Latin1.GetString(written), StringComparison.Ordinal);
        using var reread = PdfDocument.Open(written);
        Assert.False(reread.WasRepaired);
        Assert.Equal(SignatureOutcome.ValidIdentityUnknown, SignatureVerifier.Verify(reread, null, [], CancellationToken.None).Single().Outcome);
    }

    /// <summary>
    /// RFC 8118, 4, sentence 20b: the identifiers of the further subset standards the section names — PDF/X, PDF/E, PDF/VT — are read
    /// where the standards put them: in the metadata, as an element or an attribute, and for the earlier parts of PDF/X in the document
    /// information dictionary. They stand in a fixed order behind PDF/A and PDF/UA, a value found in both places once. A value that is no
    /// identifier — the name of another standard, a name without a version, a text behind the version, an overlong version — is not
    /// taken: a file with nothing else makes no claim.
    /// </summary>
    [Fact]
    public void P5_Claims_IdentifiersOfPrepressEngineeringAndVariablePrint_ReadFromMetadataAndInformationDictionary()
    {
        const string engineering = "<pdfe:ISO_PDFEVersion xmlns:pdfe=\"http://www.aiim.org/pdfe/ns/id/\">PDF/E-1</pdfe:ISO_PDFEVersion>";
        const string print = "<pdfvtid:GTS_PDFVTVersion xmlns:pdfvtid=\"http://www.npes.org/pdfvt/ns/id/\">PDF/VT-1</pdfvtid:GTS_PDFVTVersion>";
        using (var doc = PdfDocument.Open(P5WithXmp(P5Xmp(print + engineering +
                   "<pdfxid:GTS_PDFXVersion> PDF/X-4 </pdfxid:GTS_PDFXVersion><pdfuaid:part>1</pdfuaid:part>"))))
        {
            var claims = ConformanceClaims.Read(doc)!;
            Assert.Equal(["PDF/X-4", "PDF/E-1", "PDF/VT-1"], claims.Subsets);
            Assert.Equal("PDF/UA-1 · PDF/X-4 · PDF/E-1 · PDF/VT-1", claims.Summary);
            Assert.Equal(Tr.T("{0} — Angaben der Datei, nicht geprüft", claims.Summary), claims.NotChecked);
        }

        const string attribute = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
            "<rdf:Description rdf:about=\"\" xmlns:pdfxid=\"http://www.npes.org/pdfx/ns/id/\" pdfxid:GTS_PDFXVersion=\"PDF/X-6\"/></rdf:RDF></x:xmpmeta>";
        using (var doc = PdfDocument.Open(P5WithXmp(attribute)))
            Assert.Equal(["PDF/X-6"], ConformanceClaims.Read(doc)!.Subsets);

        static PdfDictionary Info(params (string Key, string Value)[] entries)
        {
            var info = new PdfDictionary();
            foreach (var (key, value) in entries) info.Set(PdfName.Get(key), new PdfString(Encoding.ASCII.GetBytes(value)));
            return info;
        }
        var plain = P5Xmp("<dc:format>application/pdf</dc:format>");
        using (var doc = PdfDocument.Open(P5WithXmp(plain, Info(("GTS_PDFXVersion", "PDF/X-1:2001"), ("GTS_PDFXConformance", "PDF/X-1a:2001")))))
            Assert.Equal("PDF/X-1:2001 · PDF/X-1a:2001", ConformanceClaims.Read(doc)!.Summary);
        using (var doc = PdfDocument.Open(P5WithXmp(P5Xmp("<pdfxid:GTS_PDFXVersion>PDF/X-3:2002</pdfxid:GTS_PDFXVersion>"), Info(("GTS_PDFXVersion", "PDF/X-3:2002")))))
            Assert.Equal(["PDF/X-3:2002"], ConformanceClaims.Read(doc)!.Subsets);

        foreach (var value in new[] { "PDF/A-1b", "PDF/X-", "PDF/X-4 und ein langer Text der Datei", "PDF/X-1234567890123", "PDF/X-4<b>", "Geheim", "" })
        {
            using var inMetadata = PdfDocument.Open(P5WithXmp(P5Xmp($"<pdfxid:GTS_PDFXVersion>{System.Security.SecurityElement.Escape(value)}</pdfxid:GTS_PDFXVersion>")));
            Assert.Null(ConformanceClaims.Read(inMetadata));
            using var inInfo = PdfDocument.Open(P5WithXmp(plain, Info(("GTS_PDFXVersion", value))));
            Assert.Null(ConformanceClaims.Read(inInfo));
        }
    }

    /// <summary>
    /// RFC 8118, 4, sentence 20a, on the command line (Fall and Gegenfall): the command <c>info</c> prints the row „Kennzeichnungen“ with
    /// the identifiers for archiving and accessibility and the note that they are statements of the file, not checked — the value the
    /// properties of the window show; for a file without an identifier it prints its other rows and no such row.
    /// </summary>
    [Fact]
    public void P5_InfoCommand_Identifiers_NamedAsNotChecked_NoRowWithout()
    {
        using (var doc = PdfDocument.Open(P5WithXmp(P5Xmp(
                   "<pdfaid:part>2</pdfaid:part><pdfaid:conformance>B</pdfaid:conformance><pdfuaid:part>1</pdfuaid:part>"))))
        {
            var row = Assert.Single(PdfKnead.Cli.DocumentInfo.Rows(doc), r => r.Label == Tr.T("Kennzeichnungen"));
            Assert.Equal(Tr.T("{0} — Angaben der Datei, nicht geprüft", "PDF/A-2b · PDF/UA-1"), row.Value);
        }
        using var plain = PdfDocument.Open(P5WithXmp(P5Xmp("<dc:format>application/pdf</dc:format>")));
        var rows = PdfKnead.Cli.DocumentInfo.Rows(plain);
        Assert.Contains(rows, r => r.Label == Tr.T("PDF-Version"));
        Assert.DoesNotContain(rows, r => r.Label == Tr.T("Kennzeichnungen"));
    }
}

/// <summary>
/// New check of module M3, package p5, through the user interface (one UI session for the whole test run): RFC 8118, 4 (the identifiers of
/// subset standards in „Eigenschaften“), 7 (scripts are never run) and 8 (suggested file names end in .pdf).
/// </summary>
[Collection(nameof(UiCollection))]
public sealed class M3NormUiTests
{
    /// <summary>The rows of „Eigenschaften“ of a file opened in a document view.</summary>
    private static List<PropertyRow> P5Properties(string path)
    {
        List<PropertyRow> rows = [];
        UiSession.Run(async () =>
        {
            var doc = new DocumentViewModel(path, PdfDocument.Open(path));
            try
            {
                rows = [.. doc.Properties];
            }
            finally
            {
                await doc.Renderer.WaitUntilUnused([doc.Document]).WaitAsync(TimeSpan.FromSeconds(10));
                doc.Dispose();
            }
        });
        return rows;
    }

    private static string P5NotChecked(string summary) => Tr.T("{0} — Angaben der Datei, nicht geprüft", summary);

    /// <summary>
    /// RFC 8118, 4, sentence 20a (Fall and Gegenfall): a processor looks into the document's metadata for the identifiers of subset standards
    /// and, presenting the document, names them. A file that says it is PDF/A-2b and PDF/UA-1 shows one row „Kennzeichnungen“ in
    /// „Eigenschaften“ naming both, marked as the file's own statement, not checked; a file without an identifier has no such row.
    /// </summary>
    [Fact]
    public void P5_Properties_ArchiveAndAccessibilityIdentifiers_NamedAsNotChecked_NoRowWithout()
    {
        var claimed = TestFiles.Write(M3NormTests.P5WithXmp(M3NormTests.P5Xmp(
            "<pdfaid:part>2</pdfaid:part><pdfaid:conformance>B</pdfaid:conformance><pdfuaid:part>1</pdfuaid:part>")), "kennzeichnungen.pdf");
        var row = Assert.Single(P5Properties(claimed), r => r.Label == "Kennzeichnungen");
        Assert.Equal(P5NotChecked("PDF/A-2b · PDF/UA-1"), row.Value);

        var plain = TestFiles.Write(M3NormTests.P5WithXmp(M3NormTests.P5Xmp("<dc:format>application/pdf</dc:format>")), "ohne-kennung.pdf");
        Assert.DoesNotContain(P5Properties(plain), r => r.Label == "Kennzeichnungen");
    }

    /// <summary>
    /// RFC 8118, 7, sentences 9 and 10, with sentences 20 and 21: a PDF file may carry scripts meant to be run by the processor, and a
    /// processor that runs them must keep untrusted code in a protected environment. PDF-Knead runs no script at all. A file whose open
    /// action is a script that would turn to page 2 and open an address, with a link on page 1 whose action is such a script: after opening
    /// the view stays on page 1 and no address is asked for or opened; a click on the link runs nothing either — the view stays, no address —
    /// and says that the script is not carried out.
    /// </summary>
    [Fact]
    public void P5_ScriptsInOpenActionAndLink_NeverRun_ClickNamesTheScript()
    {
        var path = TestFiles.Write(CraftedFileTests.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R/OpenAction<</S/JavaScript/JS(this.pageNum = 1; app.launchURL(\"https://example.org/start\");)>>>>",
            [2] = "<</Type/Pages/Kids[3 0 R 4 0 R]/Count 2/MediaBox[0 0 595 842]>>",
            [3] = "<</Type/Page/Parent 2 0 R/Annots[10 0 R]>>",
            [4] = "<</Type/Page/Parent 2 0 R>>",
            [10] = "<</Type/Annot/Subtype/Link/Rect[100 500 300 520]/A<</S/JavaScript/JS(this.pageNum = 1; app.launchURL(\"https://example.org/klick\");)>>>>",
        }), "skripte.pdf");
        UiSession.Run(async () =>
        {
            var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
            window.Show();
            try
            {
                var asked = new List<string>();
                var opened = new List<string>();
                vm.ConfirmOpenAddress = (target, _) => { asked.Add(target); return Task.FromResult(true); };
                vm.OpenAddress = target => { opened.Add(target); return Task.CompletedTask; };
                await vm.OpenAsync([path]);
                var doc = vm.SelectedDocument!;
                vm.FitPageCommand.Execute(null);
                doc.ScrollToPage(0);
                UiSession.Capture(window);
                Assert.Equal(0, doc.CurrentPage?.Index);
                Assert.Empty(asked);
                Assert.Empty(opened);

                var view = window.GetVisualDescendants().OfType<DocumentViewer>().Single().View;
                var at = view.TranslatePoint(view.PagePointToView(0, 200, 510), window)!.Value;
                doc.Tool = ViewTool.Pan;
                window.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
                window.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
                UiSession.Capture(window);
                Assert.Contains(Tr.T("Wird aus Sicherheitsgründen nicht ausgeführt: {0}", "JavaScript"), vm.Message ?? "", StringComparison.Ordinal);
                Assert.Equal(0, doc.CurrentPage?.Index);
                Assert.Empty(asked);
                Assert.Empty(opened);
            }
            finally
            {
                vm.AskSaveChanges = _ => Task.FromResult(SaveChoice.Discard);
                window.Close();
            }
        });
    }

    /// <summary>Opens a file in the main window, runs <paramref name="test"/> and closes the window without saving.</summary>
    private static void P5InMainWindow(string path, Func<MainViewModel, DocumentViewModel, Task> test) => UiSession.Run(async () =>
    {
        var vm = new MainViewModel();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        try
        {
            await vm.OpenAsync([path]);
            await test(vm, vm.SelectedDocument!);
        }
        finally
        {
            vm.AskSaveChanges = _ => Task.FromResult(SaveChoice.Discard);
            window.Close();
        }
    });

    /// <summary>
    /// RFC 8118, 8, sentences 17 and 18: the file extension of a PDF file is .pdf. The names PDF-Knead suggests for the new files it writes
    /// from an open document end in .pdf — extracting pages, exporting as images, saving as PDF/A and saving the redacted document as a new
    /// file —, also where the opened file's extension is written in capitals. (Each dialogue is cancelled; nothing is written.)
    /// </summary>
    [Fact]
    public void P5_SuggestedNames_ExtractExportPdfARedactedCopy_EndInPdf()
    {
        var path = TestFiles.Write(TestPdf.Simple(2).Build(), "Bericht.PDF");
        P5InMainWindow(path, async (vm, doc) =>
        {
            var suggested = new List<(string Title, string Name)>();
            vm.PickSavePath = (title, name, _) =>
            {
                suggested.Add((title, name));
                return Task.FromResult<string?>(null);
            };
            doc.Pages[0].IsSelected = true;
            await vm.ExtractPagesCommand.ExecuteAsync(null);
            vm.PickExportRaster = _ => Task.FromResult<PdfKnead.Rendering.RasterSettings?>(new PdfKnead.Rendering.RasterSettings(72));
            await vm.ExportImagePdfCommand.ExecuteAsync(null);
            vm.PickPdfA = _ => Task.FromResult<PdfAResult?>(new PdfAResult([], []));
            await vm.ExportPdfACommand.ExecuteAsync(null);
            vm.ConfirmRedaction = _ => Task.FromResult(new RedactionReply(RedactionAnswer.Apply));
            vm.ConfirmFixing = (_, _, _) => Task.FromResult(FixingReply.Save);
            doc.AddElement(0, new RedactionElement { Rect = new PdfRectangle(60, 60, 200, 120) }, "Test");
            await vm.ApplyRedactionsCommand.ExecuteAsync(null);
            vm.ConfirmRedactedSave = _ => Task.FromResult(RedactedSaveAnswer.SaveAsNew);
            await vm.SaveCommand.ExecuteAsync(null);

            Assert.Equal(
                new[] { Tr.T("Seiten extrahieren"), Tr.T("PDF als Bild exportieren"), Tr.T("Als PDF/A speichern"), Tr.T("Speichern unter") },
                suggested.Select(s => s.Title).ToArray());
            Assert.All(suggested, s => Assert.EndsWith(".pdf", s.Name, StringComparison.Ordinal));
        });
    }

    /// <summary>
    /// RFC 8118, 8, sentences 17 and 18 (ways Speichern and Speichern als andere Fassung): saving a new document suggests its name, which
    /// ends in .pdf („Unbenannt 1.pdf“); „Speichern unter“ — also for another version of the format — suggests the name of the opened
    /// file, a .pdf file. (The names of merged and scanned documents and of the copy of a signed file have tests of their own.)
    /// </summary>
    [Fact]
    public void P5_SuggestedNames_SaveNewDocumentAndSaveAs_EndInPdf()
    {
        var path = TestFiles.Write(TestPdf.Simple(1).Build(), "bericht.pdf");
        P5InMainWindow(path, async (vm, doc) =>
        {
            var suggested = new List<string>();
            vm.PickSavePath = (_, name, _) =>
            {
                suggested.Add(name);
                return Task.FromResult<string?>(null);
            };
            await vm.SaveAsCommand.ExecuteAsync(null);
            vm.SelectedVersion = vm.VersionOptions.First(v => v != vm.SelectedVersion);
            await vm.SaveAsCommand.ExecuteAsync(null);
            Assert.Equal(doc, vm.SelectedDocument);
            var created = vm.CreateDocument(new PageSetup());
            await vm.SaveCommand.ExecuteAsync(null);

            Assert.Equal(new[] { "bericht.pdf", "bericht.pdf", created.FileName }, suggested.ToArray());
            Assert.All(suggested, name => Assert.EndsWith(".pdf", name, StringComparison.Ordinal));
        });
    }

    /// <summary>
    /// RFC 8118, 4, sentence 20b (Lesen, Fall): the identifiers looked for are those of every subset standard the section names, PDF/X among
    /// them (sentences 3 to 5), whose identification stands in the metadata as pdfxid:GTS_PDFXVersion. A file that says it is PDF/X-4 shows
    /// the row „Kennzeichnungen“ naming PDF/X-4, marked as not checked — also where this identifier is the only claim of the file
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1391).
    /// </summary>
    [Fact]
    public void P5_Properties_PrepressIdentifier_Named()
    {
        var path = TestFiles.Write(M3NormTests.P5WithXmp(M3NormTests.P5Xmp("<pdfxid:GTS_PDFXVersion>PDF/X-4</pdfxid:GTS_PDFXVersion>")), "druckvorstufe.pdf");
        var row = Assert.Single(P5Properties(path), r => r.Label == "Kennzeichnungen");
        Assert.Contains("PDF/X-4", row.Value, StringComparison.Ordinal);
        Assert.EndsWith(P5NotChecked(""), row.Value, StringComparison.Ordinal);
    }
}
