using System.Net;
using System.Net.Sockets;
using System.Text;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Signatures;
using PdfKnead.Services;
using PdfKnead.Tests.Ui;
using PdfKnead.ViewModels;
using PdfKnead.Views;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M3, the tests the independent review missed, list d4: RFC 2046 from section 5 on — message/rfc822 with an encoded
/// body, message/partial and message/external-body as embedded files — written from the sentences of the standard. The ways through the
/// user interface (links with an identifier and a password before the @, fetching the revocation status) are in
/// <see cref="M3NormD4UiTests"/>.
/// </summary>
public sealed partial class M3NormTests
{
    /// <summary>The name searched before redacting; invented.</summary>
    private const string D4Name = "Erika Mustermann";

    /// <summary>
    /// A simple (not multipart) invented mail message whose body names <see cref="D4Name"/>: with „Content-Transfer-Encoding: base64“ the body
    /// is encoded and the name stands in the message only in that form; with „7bit“ it stands in plain text. The header fields name neither.
    /// </summary>
    private static string D4Message(bool base64)
    {
        const string Body = "Guten Tag,\r\ndie Abrechnung fuer Erika Mustermann liegt bei.\r\nMit freundlichen Gruessen\r\n";
        return string.Join("\r\n",
            "From: Buchhaltung <buchhaltung@beispiel.invalid>",
            "To: Kasse <kasse@beispiel.invalid>",
            "Subject: Abrechnung",
            "Date: Fri, 13 Nov 2026 10:00:00 +0100",
            "MIME-Version: 1.0",
            "Content-Type: text/plain; charset=us-ascii",
            "Content-Transfer-Encoding: " + (base64 ? "base64" : "7bit"),
            "",
            base64 ? Convert.ToBase64String(Encoding.ASCII.GetBytes(Body), Base64FormattingOptions.InsertLineBreaks) : Body);
    }

    /// <summary>Whether a text contains <see cref="D4Name"/>, as the question before redacting compares.</summary>
    private static bool D4Has(string? text) => text?.Contains(D4Name, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// RFC 2046, 5.2.1, sentences 7 and 8 (Gegenfall): the same message with a 7bit body that names the person in plain text — a hit, in the
    /// question before redacting and in the leak search of the command line.
    /// </summary>
    [Fact]
    public void D4_RedactionSearch_Rfc822With7BitBody_NameInPlainText_Hit()
    {
        var message = D4Message(base64: false);
        Assert.Equal(AttachmentSearch.Hit, AttachmentText.Search(Encoding.ASCII.GetBytes(message), D4Has));
        var hits = PdfKnead.Cli.LeakSearch.Find(P8File("/Subtype/message#2Frfc822", message, "nachricht.eml"), [D4Name], null, out _);
        Assert.Contains(hits, h => h.Contains("Anhangs (Objekt 6)", StringComparison.Ordinal));
    }

    /// <summary>
    /// RFC 2046, 5.2.2, sentences 2–4 (side Fremdes): message/partial marks a body that holds a fragment of a larger entity, to be put
    /// together by the receiving agent. An embedded file of that type — an invented second of three pieces, with id, number and total in its
    /// header — is foreign data: saved as 1.7 and as 2.0, its /Subtype and its bytes stay exactly as they were; nothing is put together or
    /// re-encoded.
    /// </summary>
    [Theory]
    [InlineData("1.7")]
    [InlineData("2.0")]
    public void D4_PartialMessageAttachment_SavedAs17And20_TypeAndBytesUnchanged(string version)
    {
        var data = string.Join("\r\n",
            "Content-Type: message/partial; id=\"stueck-4711@beispiel.invalid\"; number=2; total=3",
            "",
            "zweites Stueck der Nachricht: Zeilen 41 bis 80 des Berichts,",
            "unveraendert und ohne eigenen Kopf.",
            "");
        var (bytes, _) = P8Written(P8File("/Subtype/message#2Fpartial", data, "stueck-2.eml"), version);
        using var saved = PdfDocument.Open(bytes);
        var file = P8Embedded(saved);
        Assert.Equal("message/partial", file.Dictionary.GetName(PdfName.Subtype)?.Value);
        Assert.Equal(Encoding.Latin1.GetBytes(data), saved.GetStreamData(file));
    }

    /// <summary>
    /// RFC 2046, 5.2.3, sentences 2–6 (side Fremdes): message/external-body carries no body, only a reference to it and the header of the
    /// encapsulated message. An embedded file of that type — an invented reference by URL (to an address only this test listens on) or to a
    /// local file (which holds a word nowhere else) — is saved as 1.7 and as 2.0 and searched before redacting. Expected: /Subtype and bytes
    /// unchanged; nothing is fetched during saving or searching — no connection to the address, and the word of the local file is not found.
    /// </summary>
    [Theory]
    [InlineData("1.7", "url")]
    [InlineData("2.0", "url")]
    [InlineData("1.7", "local-file")]
    [InlineData("2.0", "local-file")]
    public void D4_ExternalBodyAttachment_SavedAndSearched_TypeAndBytesUnchanged_NothingFetched(string version, string access)
    {
        const string Secret = "Verschlusssache 0815";
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var local = TestFiles.Write(Encoding.ASCII.GetBytes(Secret + "\r\n"), "anlage-extern.txt");
            var reference = access == "url"
                ? $"access-type=URL; URL=\"http://127.0.0.1:{port}/anlage.txt\""
                : $"access-type=local-file; name=\"{local}\"";
            var data = string.Join("\r\n",
                "Content-Type: message/external-body; " + reference,
                "",
                "Content-Type: text/plain; charset=us-ascii",
                "Content-ID: <anlage-1@beispiel.invalid>",
                "",
                "");
            var (bytes, _) = P8Written(P8File("/Subtype/message#2Fexternal-body", data, "verweis.eml"), version);
            using var saved = PdfDocument.Open(bytes);
            var file = P8Embedded(saved);
            Assert.Equal("message/external-body", file.Dictionary.GetName(PdfName.Subtype)?.Value);
            Assert.Equal(Encoding.Latin1.GetBytes(data), saved.GetStreamData(file));

            var search = AttachmentText.Search(saved.GetStreamData(file), text => text?.Contains(Secret, StringComparison.OrdinalIgnoreCase) == true);
            Assert.NotEqual(AttachmentSearch.Hit, search);
            Assert.False(listener.Pending(), "a connection to the address of the reference");
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>
    /// RFC 2046, 5.2.1, sentences 7 and 8 (Fall): the header fields of an encapsulated message are US-ASCII, its body may be encoded all the
    /// same, and then the Content-Transfer-Encoding of the encapsulated message says so. An embedded file of type message/rfc822 whose body
    /// is base64 and names the person only in that form is searched before redacting (the question before redacting and the leak search of
    /// the command line): the body is decoded and the name is found (docs/FEHLERGEDAECHTNIS.md, No. 1387).
    /// </summary>
    [Fact]
    public void D4_RedactionSearch_Rfc822WithABase64Body_NameOnlyEncoded_Hit()
    {
        var message = D4Message(base64: true);
        Assert.DoesNotContain(D4Name, message, StringComparison.OrdinalIgnoreCase);
        var data = Encoding.ASCII.GetBytes(message);
        Assert.Equal(AttachmentSearch.Hit, AttachmentText.Search(data, D4Has));
        var hits = PdfKnead.Cli.LeakSearch.Find(P8File("/Subtype/message#2Frfc822", message, "nachricht.eml"), [D4Name], null, out var report);
        Assert.True(hits.Any(h => h.Contains("Anhangs (Objekt 6)", StringComparison.Ordinal)), $"leak search: {string.Join(" | ", hits)} — {report}");
    }

    // ------------------------------------------------------------ 5.2.3.6: the consent before the revocation status is fetched

    /// <summary>A source that counts what reaches it and answers with a byte.</summary>
    private sealed class D4Inner : IRevocationSource
    {
        public List<string> Requests { get; } = [];

        public byte[]? Ocsp(Uri responder, byte[] request, CancellationToken cancel = default) => Note(responder);

        public byte[]? Crl(Uri address, CancellationToken cancel = default) => Note(address);

        public byte[]? Issuer(Uri address, CancellationToken cancel = default) => Note(address);

        private byte[] Note(Uri address)
        {
            Requests.Add(address.Host);
            return [1];
        }
    }

    /// <summary>
    /// RFC 2046, 5.2.3.6, sentence 6: an agent that resolves external references describes the action and asks for permission before it
    /// is performed. The wrapper around the source of the revocation status (docs/FEHLERGEDAECHTNIS.md, No. 1390): the servers of
    /// certificates a file brought along are asked about before the first request — all of them at once, each with the certificate that
    /// names it; refused, nothing reaches the source and the answer is „none“; the question is not repeated for them. A request to a
    /// server nobody announced is asked about again, on its own. Allowed, the requests pass.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void D4_RevocationSource_ServersOfAFilesCertificates_AskedAboutBeforeTheFirstRequest(bool allow)
    {
        using var ca = new LongTermValidationTests.TestCa();
        var inner = new D4Inner();
        var questions = new List<IReadOnlyList<RevocationServer>>();
        var source = new AskingRevocationSource(inner, servers =>
        {
            Assert.DoesNotContain(inner.Requests, r => servers.Any(s => s.Host == r));   // asked before anything went there
            questions.Add(servers);
            return allow;
        });
        source.Announce([ca.Signer.Certificate], chosen: false);
        Assert.Empty(questions);   // nothing is asked before something is to be fetched

        var ocsp = source.Ocsp(new Uri("http://ocsp.muster-ca.example/"), [0]);
        var crl = source.Crl(new Uri("http://crl.muster-ca.example/ca.crl"));
        var issuer = source.Issuer(new Uri("http://muster-ca.example/ca.cer"));
        var asked = Assert.Single(questions);
        Assert.Equal(["crl.muster-ca.example", "muster-ca.example", "ocsp.muster-ca.example"], asked.Select(s => s.Host).Order(StringComparer.Ordinal));
        Assert.All(asked, s => Assert.NotEmpty(Assert.Single(s.Certificates)));
        Assert.Equal(allow, ocsp is not null && crl is not null && issuer is not null);
        Assert.Equal(allow ? 3 : 0, inner.Requests.Count);

        // a server no certificate announced — the certificate of an issuer fetched on the way can name one
        var later = source.Crl(new Uri("http://anderswo.example/liste.crl"));
        Assert.Equal(2, questions.Count);
        var second = Assert.Single(questions[1]);
        Assert.Equal("anderswo.example", second.Host);
        Assert.Empty(second.Certificates);
        Assert.Equal(allow, later is not null);
        source.Crl(new Uri("http://anderswo.example/liste.crl"));
        Assert.Equal(2, questions.Count);   // decided: not asked again
    }

    /// <summary>
    /// RFC 2046, 5.2.3.6, sentence 6 (Gegenfall): the servers of what the user chose for the action — the certificate signed with, the
    /// time-stamp service — are allowed with it, without a question; an answer the user gave about a server stands all the same.
    /// </summary>
    [Fact]
    public void D4_RevocationSource_ServersOfTheChosenCertificate_AllowedWithTheAction_ARefusalStands()
    {
        using var ca = new LongTermValidationTests.TestCa();
        var inner = new D4Inner();
        var questions = 0;
        var source = new AskingRevocationSource(inner, _ =>
        {
            questions++;
            return false;
        });
        source.Announce([ca.Signer.Certificate], chosen: true);
        Assert.NotNull(source.Ocsp(new Uri("http://ocsp.muster-ca.example/"), [0]));
        Assert.NotNull(source.Crl(new Uri("http://crl.muster-ca.example/ca.crl")));
        Assert.Equal(0, questions);
        Assert.Equal(2, inner.Requests.Count);

        var refused = new AskingRevocationSource(inner, _ => false);
        refused.Announce([ca.Signer.Certificate], chosen: false);
        Assert.Null(refused.Ocsp(new Uri("http://ocsp.muster-ca.example/"), [0]));
        refused.Announce([ca.Signer.Certificate], chosen: true);
        Assert.Null(refused.Ocsp(new Uri("http://ocsp.muster-ca.example/"), [0]));
        Assert.Equal(2, inner.Requests.Count);
    }

    /// <summary>
    /// RFC 2046, 6, sentences 1 to 3: a media type not registered is a private name, usable between systems that have agreed on it. The
    /// dialogue „Bild speichern“ filters by registered types — and for a bare JPEG 2000 codestream by the private name under which the
    /// type database of the desktop knows such a file (AUS-18); the name goes to the dialogue of the system only and into no file.
    /// </summary>
    [Theory]
    [InlineData("jpg", "image/jpeg")]
    [InlineData("jp2", "image/jp2")]
    [InlineData("jpf", "image/jpx")]
    [InlineData("j2k", "image/x-jp2-codestream")]
    [InlineData("tif", "image/tiff")]
    [InlineData("png", "image/png")]
    [InlineData("", "image/png")]
    public void D4_ImageSaveDialogue_MediaTypeByExtension_TheBareCodestreamByThePrivateNameOfTheDesktop(string extension, string expected) =>
        Assert.Equal(expected, PdfKnead.ViewModels.ImageFileTypes.MediaType(extension));

    /// <summary>
    /// RFC 2046, 5.2.3.6, sentence 6: servers the user allowed are remembered while the program runs — a later action with the same session
    /// does not ask about them again, also not about a server allowed together with others in one question; a refusal is not remembered,
    /// a server not yet allowed is asked about on its own, and without the session every action asks (docs/FEHLERGEDAECHTNIS.md, No. 1434).
    /// </summary>
    [Fact]
    public void D4_RevocationSource_AllowedServersRememberedForTheSession_ARefusalNot()
    {
        using var ca = new LongTermValidationTests.TestCa();
        var inner = new D4Inner();
        var session = new RevocationPermissions();
        var questions = new List<IReadOnlyList<RevocationServer>>();
        AskingRevocationSource Action(bool answer, RevocationPermissions? permissions) => new(inner, servers =>
        {
            questions.Add(servers);
            return answer;
        }, permissions);
        var ocsp = new Uri("http://ocsp.muster-ca.example/");

        var refusing = Action(false, session);
        refusing.Announce([ca.Signer.Certificate], chosen: false);
        Assert.Null(refusing.Ocsp(ocsp, [0]));
        Assert.Single(questions);

        var allowing = Action(true, session);
        allowing.Announce([ca.Signer.Certificate], chosen: false);
        Assert.NotNull(allowing.Ocsp(ocsp, [0]));
        Assert.Equal(2, questions.Count);   // the refusal was not remembered

        var later = Action(false, session);
        later.Announce([ca.Signer.Certificate], chosen: false);
        Assert.NotNull(later.Ocsp(ocsp, [0]));
        Assert.NotNull(later.Crl(new Uri("http://crl.muster-ca.example/ca.crl")));   // allowed together with the responder
        Assert.Equal(2, questions.Count);
        Assert.Null(later.Crl(new Uri("http://anderswo.example/liste.crl")));
        Assert.Equal(3, questions.Count);
        Assert.Equal("anderswo.example", Assert.Single(questions[2]).Host);

        var withoutSession = Action(false, null);
        withoutSession.Announce([ca.Signer.Certificate], chosen: false);
        Assert.Null(withoutSession.Ocsp(ocsp, [0]));
        Assert.Equal(4, questions.Count);
    }
}

/// <summary>
/// New check of module M3, list d4, through the user interface (one UI session for the whole test run): RFC 2046, 5.2.3.2 (an identifier
/// and a password are asked of the user, never taken from the reference) for links, and 5.2.3.6 (an external reference is resolved only
/// after the action was described and permitted) for fetching the revocation status of certificates.
/// </summary>
[Collection(nameof(UiCollection))]   // changes the shared settings (certificate, long-term validation): not in parallel
public sealed class M3NormD4UiTests
{
    // ------------------------------------------------------------ 5.2.3.2: identifier and password before the @

    /// <summary>
    /// A file of one page with a link (URI action) to <paramref name="address"/>, opened in the main view model; the link is followed as a
    /// click on it would, every question is answered „yes“. Returns the warnings of the question and the targets handed on to be opened.
    /// </summary>
    private static (List<string> Warnings, List<string> Opened) D4FollowLink(string address)
    {
        var path = TestFiles.Write(CraftedFileTests.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1/MediaBox[0 0 595 842]>>",
            [3] = "<</Type/Page/Parent 2 0 R/Annots[10 0 R]>>",
            [10] = $"<</Type/Annot/Subtype/Link/Rect[100 600 300 620]/A<</S/URI/URI({address})>>>>",
        }), "verweis-d4.pdf");
        List<string> warnings = [], opened = [];
        UiSession.Run(async () =>
        {
            var vm = new MainViewModel();
            try
            {
                vm.ConfirmOpenAddress = (_, list) =>
                {
                    warnings.AddRange(list);
                    return Task.FromResult(true);
                };
                vm.OpenAddress = target =>
                {
                    opened.Add(target);
                    return Task.CompletedTask;
                };
                await vm.OpenAsync([path]);
                var doc = vm.SelectedDocument!;
                var link = Assert.Single(doc.LinksAt(0));
                doc.FollowLink(0, link, 200, 610);
                for (var i = 0; i < 50 && opened.Count == 0; i++) await Task.Delay(10);
            }
            finally
            {
                vm.AskSaveChanges = _ => Task.FromResult(SaveChoice.Discard);
                foreach (var d in vm.Documents.ToList()) d.Dispose();
            }
        });
        return (warnings, opened);
    }

    /// <summary>The start of the warning about something before the @ (up to the quoted part).</summary>
    private static string D4BeforeTheAt => Tr.T("Vor dem @ steht „{0}“ — das ist nicht der Server. Angesteuert wird „{1}“.", "", "").Split('„')[0];

    /// <summary>
    /// RFC 2046, 5.2.3.2, sentence 8 (Gegenfall): the same link without anything before the @ (https://beispiel.invalid/pfad) — the target is
    /// handed on unchanged, and no warning speaks of something before the @.
    /// </summary>
    [Fact]
    public void D4_LinkWithoutAnythingBeforeTheAt_NoSuchWarning_OpenedUnchanged()
    {
        var (warnings, opened) = D4FollowLink("https://beispiel.invalid/pfad");
        Assert.DoesNotContain(warnings, w => w.StartsWith(D4BeforeTheAt, StringComparison.Ordinal));
        Assert.Equal(["https://beispiel.invalid/pfad"], opened);
    }

    // ------------------------------------------------------------ 5.2.3.6: asking before the revocation status is fetched

    /// <summary>The host the certificates of the test certification authority name for their revocation status (OCSP, CRL, issuer).</summary>
    private const string D4Server = "muster-ca.example";

    /// <summary>A source of the revocation status that notes every request (in <paramref name="events"/>) and passes it on.</summary>
    private sealed class D4CountingSource(IRevocationSource inner, List<string> events) : IRevocationSource
    {
        public int Requests { get; private set; }

        public byte[]? Ocsp(Uri responder, byte[] request, CancellationToken cancel = default)
        {
            Requests++;
            events.Add("Abruf " + responder);
            return inner.Ocsp(responder, request, cancel);
        }

        public byte[]? Crl(Uri address, CancellationToken cancel = default)
        {
            Requests++;
            events.Add("Abruf " + address);
            return inner.Crl(address, cancel);
        }

        public byte[]? Issuer(Uri address, CancellationToken cancel = default)
        {
            Requests++;
            events.Add("Abruf " + address);
            return inner.Issuer(address, cancel);
        }
    }

    /// <summary>Every question of the main view model noted in <paramref name="events"/> and answered „no“ (the way back).</summary>
    private static void D4RefuseEveryQuestion(MainViewModel vm, List<string> events)
    {
        vm.AskChoice = (heading, text, _, _) =>
        {
            events.Add($"Frage {heading}: {text}");
            return Task.FromResult(0);
        };
        vm.AskChoices = request =>
        {
            events.Add($"Frage {request.Heading}: {request.Message}");
            return Task.FromResult(new ChoiceAnswer(0, false));
        };
        vm.ConfirmOpenAddress = (target, warnings) =>
        {
            events.Add($"Frage {target}: {string.Join(" ", warnings)}");
            return Task.FromResult(false);
        };
    }

    /// <summary>A handwritten signature to be signed digitally on saving.</summary>
    private static InkElement D4Signature() => new()
    {
        Rect = new PdfRectangle(50, 100, 250, 180),
        Strokes = [[0, 20, 40, 70, 90, 10, 140, 60, 190, 30]],
        StrokeWidth = 3,
        Color = 0x1B3A8C,
        Digital = new DigitalSigning("Max Mustermann · 13.11.2026 10:00"),
    };

    /// <summary>
    /// Runs <paramref name="test"/> with the main window open, the settings changed by <paramref name="settings"/> and the certificate file of
    /// <paramref name="ca"/> as the own certificate (password „geheim-2026“); the source of the revocation status is the counting one — chosen
    /// as by default (<see cref="MainViewModel.Revocation"/>: only with long-term validation or archive time stamps switched on), and always
    /// for an archive time stamp (<see cref="MainViewModel.ArchiveRevocation"/>). Every question is answered „no“.
    /// </summary>
    private static void D4WithCounting(LongTermValidationTests.TestCa ca, string pdf, Func<AppSettings, AppSettings> settings,
        Func<MainViewModel, DocumentViewModel, D4CountingSource, List<string>, Task> test)
    {
        var file = Path.Combine(Path.GetDirectoryName(pdf)!, "muster-d4.p12");
        File.WriteAllBytes(file, ca.Pkcs12("geheim-2026"));
        var before = UserSettings.Current;
        UserSettings.Update(s => settings(s with { SigningCertificate = new SigningCertificateChoice(SigningCertificateSource.File, Path: file) }));
        UiSession.Run(async () =>
        {
            var events = new List<string>();
            var counting = new D4CountingSource(ca, events);
            var vm = new MainViewModel
            {
                Revocation = () => UserSettings.Current.SignatureLongTerm || UserSettings.Current.SignatureArchive ? counting : null,
                ArchiveRevocation = () => counting,
            };
            var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
            window.Show();
            vm.AskPassword = (_, _) => Task.FromResult<string?>("geheim-2026");
            vm.ConfirmFixing = (_, _, _) => Task.FromResult(FixingReply.Save);
            D4RefuseEveryQuestion(vm, events);
            try
            {
                await vm.OpenAsync([pdf]);
                await test(vm, vm.SelectedDocument!, counting, events);
            }
            finally
            {
                vm.AskSaveChanges = _ => Task.FromResult(SaveChoice.Discard);
                window.Close();
                UserSettings.Update(s => s with
                {
                    SigningCertificate = before.SigningCertificate, SignatureLongTerm = before.SignatureLongTerm, SignatureArchive = before.SignatureArchive,
                });
            }
        });
    }

    /// <summary>Whether a question naming the servers of the revocation status came before the first request, and no request without consent.</summary>
    private static void D4AskedFirstAndNothingFetched(D4CountingSource counting, List<string> events, string? message)
    {
        var asked = events.FindIndex(e => e.StartsWith("Frage", StringComparison.Ordinal) && e.Contains(D4Server, StringComparison.OrdinalIgnoreCase));
        Assert.True(asked >= 0 && counting.Requests == 0,
            $"{counting.Requests} requests; in order: {string.Join(" | ", events)}; message: {message}");
    }

    /// <summary>
    /// RFC 2046, 5.2.3.6, sentence 6 (Gegenfall): signing the same way without long-term validation and without archive time stamps — no
    /// request for the revocation status and no question about it; the signature is written.
    /// </summary>
    [Fact]
    public void D4_SignWithoutLongTermValidationOrArchive_NothingFetched_NoQuestion()
    {
        using var ca = new LongTermValidationTests.TestCa();
        var pdf = TestFiles.Write(TestPdf.Simple(pages: 1).Build(), "ohne-langzeit-d4.pdf");
        D4WithCounting(ca, pdf, s => s with { SignatureLongTerm = false, SignatureArchive = false }, async (vm, doc, counting, events) =>
        {
            doc.AddElement(0, D4Signature(), Tr.T("Unterschrift einfügen"));
            Assert.True(await vm.SaveDocumentAsync(doc, doc.Path, doc.SaveVersion), vm.Message);
            Assert.Equal(0, counting.Requests);
            Assert.DoesNotContain(events, e => e.Contains(D4Server, StringComparison.OrdinalIgnoreCase));
            using var saved = PdfDocument.Open(File.ReadAllBytes(pdf));
            Assert.Single(DigitalSignatures.Find(saved));
        });
    }

    /// <summary>
    /// RFC 2046, 5.2.3.2, sentence 8 (Fall): an identifier and a password are never given in the reference, they are asked of the user. A link
    /// of the file to an invented address with an identifier and a password before the @ (https://kennung:geheim@beispiel.invalid/pfad):
    /// the question warns about what stands before the @, and after consent the target handed on is the address without identifier and
    /// password (RFC 3986, 3.2.1; docs/FEHLERGEDAECHTNIS.md, No. 1389).
    /// </summary>
    [Fact]
    public void D4_LinkWithIdentifierAndPasswordBeforeTheAt_Warned_OpenedWithoutThem()
    {
        var (warnings, opened) = D4FollowLink("https://kennung:geheim@beispiel.invalid/pfad");
        Assert.Contains(warnings, w => w.StartsWith(D4BeforeTheAt, StringComparison.Ordinal));
        Assert.Equal(["https://beispiel.invalid/pfad"], opened);
    }

    /// <summary>
    /// RFC 2046, 5.2.3.6, sentence 6 (Fall, archive time stamp, refused): an agent that resolves external references describes the
    /// action to the user and asks for permission before it is performed. An archive time stamp is added to a signed file whose
    /// certificates name invented addresses for the revocation status; every question is answered „no“. A question names the servers
    /// before the first request, nothing is fetched, and the time stamp is added all the same — the message says that the status is
    /// missing (docs/FEHLERGEDAECHTNIS.md, No. 1390).
    /// </summary>
    [Fact]
    public void D4_ArchiveTimestamp_ServersOfTheFilesCertificates_NamedBeforeFetching_NothingFetchedWithoutConsent()
    {
        using var ca = new LongTermValidationTests.TestCa();
        var pdf = TestFiles.Write(D4Signed(ca), "archiv-d4.pdf");
        using var authority = new SignatureTimestampTests.TestAuthority();
        D4WithCounting(ca, pdf, s => s with { SignatureLongTerm = false, SignatureArchive = false }, async (vm, doc, counting, events) =>
        {
            vm.Timestamps = () => authority;
            vm.ArchiveForTests = true;
            Assert.True(await vm.AddArchiveTimestampAsync(doc), vm.Message);
            D4AskedFirstAndNothingFetched(counting, events, vm.Message);
            Assert.Single(events, e => e.StartsWith("Frage", StringComparison.Ordinal) && e.Contains(D4Server, StringComparison.OrdinalIgnoreCase));
            Assert.StartsWith(Tr.T("Archiv-Zeitstempel hinzugefügt, aber ohne vollständige Langzeitprüfung: für {0} war kein Sperrstatus zu bekommen.", "|").Split('|')[0],
                vm.Message, StringComparison.Ordinal);
            using var saved = PdfDocument.Open(File.ReadAllBytes(pdf));
            Assert.Equal(2, DigitalSignatures.Find(saved).Count);
        });
    }

    /// <summary>
    /// RFC 2046, 5.2.3.6, sentence 6 (Fall, archive time stamp, allowed): the same with the question answered „fetch“ — it is asked
    /// once, before the first request, names the three servers of the certificates, and then the status is fetched.
    /// </summary>
    [Fact]
    public void D4_ArchiveTimestamp_ServersOfTheFilesCertificates_AskedOnce_FetchedWithConsent()
    {
        using var ca = new LongTermValidationTests.TestCa();
        var pdf = TestFiles.Write(D4Signed(ca), "archiv-erlaubt-d4.pdf");
        using var authority = new SignatureTimestampTests.TestAuthority();
        D4WithCounting(ca, pdf, s => s with { SignatureLongTerm = false, SignatureArchive = false }, async (vm, doc, counting, events) =>
        {
            vm.Timestamps = () => authority;
            vm.ArchiveForTests = true;
            vm.AskChoice = (heading, text, _, _) =>
            {
                events.Add($"Frage {heading}: {text}");
                return Task.FromResult(1);
            };
            Assert.True(await vm.AddArchiveTimestampAsync(doc), vm.Message);
            var question = Assert.Single(events, e => e.StartsWith("Frage", StringComparison.Ordinal));
            Assert.Contains("ocsp." + D4Server, question, StringComparison.Ordinal);
            Assert.Contains("crl." + D4Server, question, StringComparison.Ordinal);
            Assert.Equal(0, events.IndexOf(question));   // before every request
            Assert.True(counting.Requests > 0, string.Join(" | ", events));
            Assert.Equal("", vm.Message);
        });
    }

    /// <summary>
    /// RFC 2046, 5.2.3.6, sentence 6 (Gegenfall, signing with long-term validation): the servers named by the certificate the user signs
    /// with are allowed with the action — the status is fetched, and no question about servers is asked.
    /// </summary>
    [Fact]
    public void D4_SignWithLongTermValidation_ServersOfTheOwnCertificate_FetchedWithoutAQuestion()
    {
        using var ca = new LongTermValidationTests.TestCa();
        var pdf = TestFiles.Write(TestPdf.Simple(pages: 1).Build(), "langzeit-d4.pdf");
        D4WithCounting(ca, pdf, s => s with { SignatureLongTerm = true, SignatureArchive = false }, async (vm, doc, counting, events) =>
        {
            doc.AddElement(0, D4Signature(), Tr.T("Unterschrift einfügen"));
            Assert.True(await vm.SaveDocumentAsync(doc, doc.Path, doc.SaveVersion), vm.Message);
            Assert.True(counting.Requests > 0, string.Join(" | ", events));
            Assert.DoesNotContain(events, e => e.StartsWith("Frage", StringComparison.Ordinal) && e.Contains(D4Server, StringComparison.OrdinalIgnoreCase));
        });
    }

    /// <summary>A file of one page, signed with the certificate of the test certification authority.</summary>
    private static byte[] D4Signed(LongTermValidationTests.TestCa ca)
    {
        using var plain = PdfDocument.Open(TestPdf.Simple(pages: 1).Build());
        return PdfSigner.Sign(plain, 0, D4Signature(), ca.Signer, DateTimeOffset.Now);
    }
}
