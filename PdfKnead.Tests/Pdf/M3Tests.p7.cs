using System.Text;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

public sealed partial class M3NormTests
{
    /// <summary>
    /// A mail message of type multipart/mixed (line ends CRLF): a preamble, a plain text part, and a second text part encoded as base64 that
    /// carries „Konto: Geheim 4711“ — the words appear in the message only in base64 form; the closing boundary after the last part.
    /// </summary>
    private static string P7Multipart()
    {
        var secret = Convert.ToBase64String(Encoding.UTF8.GetBytes("Konto: Geheim 4711\r\nBitte vertraulich behandeln.\r\n"));
        return string.Join("\r\n",
            "MIME-Version: 1.0",
            "From: Max Mustermann <max@example.org>",
            "To: Erika Mustermann <erika@example.org>",
            "Subject: Unterlagen",
            "Content-Type: multipart/mixed; boundary=\"grenze-abc\"",
            "",
            "Vorspann, den ein Leser von Nachrichten nicht zeigt.",
            "--grenze-abc",
            "Content-Type: text/plain; charset=us-ascii",
            "",
            "Guten Tag, anbei die Unterlagen.",
            "--grenze-abc",
            "Content-Type: text/plain; charset=utf-8",
            "Content-Transfer-Encoding: base64",
            "",
            secret,
            "--grenze-abc--",
            "");
    }

    /// <summary>A one-page file with one embedded file (object 6) of the given /Subtype entry (as in the file) and data.</summary>
    private static byte[] P7File(string subtype, string data) => TestFiles.Build(new Dictionary<int, object>
    {
        [1] = "<</Type/Catalog/Pages 2 0 R/Names<</EmbeddedFiles<</Names[(nachricht.eml) 5 0 R]>>>>>>",
        [2] = "<</Type/Pages/Kids[3 0 R]/Count 1>>",
        [3] = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 4 0 R/Resources<<>>>>",
        [4] = ("", "0 0 1 rg 72 600 200 100 re f"),
        [5] = "<</Type/Filespec/F(nachricht.eml)/UF(nachricht.eml)/EF<</F 6 0 R>>>>",
        [6] = ($"/Type/EmbeddedFile{subtype}", data),
    });

    /// <summary>The embedded file of a file: the first entry of /Names /EmbeddedFiles, its /EF /F.</summary>
    private static PdfStream P7Embedded(PdfDocument doc)
    {
        var names = doc.Catalog!.GetDictionary(PdfName.Get("Names"))!.GetDictionary(PdfName.Get("EmbeddedFiles"))!.GetArray(PdfName.Get("Names"))!;
        var spec = Assert.IsType<PdfDictionary>(names.Get(1));
        return Assert.IsType<PdfStream>(spec.GetDictionary(PdfName.Get("EF"))!.Get(PdfName.Get("F")));
    }

    /// <summary>
    /// RFC 2046, 5.1, sentences 1–3 (Fremdes): a multipart entity names a multipart type and holds its parts between boundary lines, the last
    /// one closed. An embedded file of that kind (/Subtype multipart/mixed, two parts, the second in base64) is foreign data to PDF-Knead:
    /// saved as 1.7 and as 2.0, its type and its bytes stay exactly as they were — the parts are neither taken apart nor decoded nor
    /// rewritten.
    /// </summary>
    [Theory]
    [InlineData("1.7")]
    [InlineData("2.0")]
    public void P7_MultipartAttachment_SavedAs17And20_TypeAndBytesUnchanged(string version)
    {
        var message = P7Multipart();
        using var doc = PdfDocument.Open(P7File("/Subtype/multipart#2Fmixed", message));
        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { Version = version });
        using var saved = PdfDocument.Open(output.ToArray());
        var file = P7Embedded(saved);
        Assert.Equal("multipart/mixed", file.Dictionary.GetName(PdfName.Subtype)?.Value);
        Assert.Equal(Encoding.Latin1.GetBytes(message), saved.GetStreamData(file));
    }

    /// <summary>
    /// RFC 2046, 5.1, sentences 27–28: a multipart entity itself is only 7bit, 8bit or binary, but each of its parts can carry its own
    /// transfer encoding (base64 for one part). Searched for redacted text before redacting, an attached message of type multipart/mixed
    /// whose base64 part holds the redacted words is taken apart, the part is decoded and the words are found — never „searched, not
    /// there“, which would let the words leave with the redacted copy unnoticed (docs/FEHLERGEDAECHTNIS.md, No. 1387).
    /// </summary>
    [Fact]
    public void P7_MultipartMessageWithBase64Part_Found()
    {
        static bool Has(string? text) => text is not null && text.Contains("Geheim 4711", StringComparison.OrdinalIgnoreCase);
        var message = Encoding.ASCII.GetBytes(P7Multipart());
        Assert.False(Has(Encoding.ASCII.GetString(message)));   // as raw text the words are not there
        Assert.Equal(AttachmentSearch.Hit, AttachmentText.Search(message, Has));
    }
}
