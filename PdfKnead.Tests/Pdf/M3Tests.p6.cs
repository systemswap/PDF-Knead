using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

public sealed partial class M3NormTests
{
    /// <summary>
    /// A one-page file with one embedded file (object 6) under the given /Subtype entry (written as in the file, empty for none) and data,
    /// listed in /Names /EmbeddedFiles and associated in the catalogue's /AF, as a hybrid invoice does it.
    /// </summary>
    private static byte[] P6File(string subtype, string data, string name = "daten.txt") => TestFiles.Build(new Dictionary<int, object>
    {
        [1] = $"<</Type/Catalog/Pages 2 0 R/Names<</EmbeddedFiles<</Names[({name}) 5 0 R]>>>>/AF[5 0 R]>>",
        [2] = "<</Type/Pages/Kids[3 0 R]/Count 1>>",
        [3] = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 4 0 R/Resources<<>>>>",
        [4] = ("", "0 0 1 rg 72 600 200 100 re f"),
        [5] = $"<</Type/Filespec/F({name})/UF({name})/AFRelationship/Data/EF<</F 6 0 R/UF 6 0 R>>>>",
        [6] = ($"/Type/EmbeddedFile{subtype}/Params<</ModDate(D:20261115120000+01'00')>>", data),
    });

    /// <summary>The embedded file of a copy: the first entry of /Names /EmbeddedFiles, its /EF /F.</summary>
    private static PdfStream P6Embedded(PdfDocument doc)
    {
        var names = doc.Catalog!.GetDictionary(PdfName.Get("Names"))!.GetDictionary(PdfName.Get("EmbeddedFiles"))!.GetArray(PdfName.Get("Names"))!;
        var spec = Assert.IsType<PdfDictionary>(names.Get(1));
        return Assert.IsType<PdfStream>(spec.GetDictionary(PdfName.Get("EF"))!.Get(PdfName.Get("F")));
    }

    /// <summary>The file written on a way: „1.7“ or „2.0“ saved as that version, „A3b“ as a PDF/A-3b copy.</summary>
    private static byte[] P6Written(byte[] file, string way)
    {
        using var doc = PdfDocument.Open(file);
        if (way == "A3b") return PdfAExport.Write(doc, PageItem.From(doc), PdfAConformance.A3b).Bytes;
        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { Version = way });
        return output.ToArray();
    }

    /// <summary>
    /// RFC 2046, 1, sentence 16 (side Lesen): a reader of media types ignores a parameter whose name it does not know. The PDF/A check
    /// reads the /Subtype of an embedded file as its media type (ISO 19005-3, 6.8): a type and subtype followed by a parameter of an unknown
    /// name — also the type of an invoice XML, which the check of the e-invoice way runs as well (BR-HYBRID-02) — still names a media type,
    /// so the check does not report the kind as missing. Controls: without a /Subtype it does report it, a bare type and subtype it does not
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1386).
    /// </summary>
    [Theory]
    [InlineData("/Subtype/text#2Fplain#3Bx-probe#3D1", "daten.txt")]
    [InlineData("/Subtype/application#2Fjson#3Bx-unbekannt#3Dja", "daten.json")]
    [InlineData("/Subtype/text#2Fxml#3Bx-probe#3D1", "factur-x.xml")]
    public void P6_MediaTypeWithUnknownParameter_PdfACheckIgnoresTheParameter(string subtype, string name)
    {
        var rule = Assert.IsType<string>(PdfARules.AttachmentMime.Id(PdfAConformance.A3b));
        using (var missing = PdfDocument.Open(P6File("", "Rechnungsdaten", name)))
            Assert.Contains(PdfACheck.Check(missing, PdfAConformance.A3b), v => v.Id == rule);
        using (var bare = PdfDocument.Open(P6File(subtype[..subtype.IndexOf("#3B", StringComparison.Ordinal)], "Rechnungsdaten", name)))
            Assert.DoesNotContain(PdfACheck.Check(bare, PdfAConformance.A3b), v => v.Id == rule);
        using var doc = PdfDocument.Open(P6File(subtype, "Rechnungsdaten", name));
        Assert.DoesNotContain(PdfACheck.Check(doc, PdfAConformance.A3b), v => v.Id == rule);
    }

    /// <summary>
    /// RFC 2046, 1, sentence 16 (side Schreiben): an embedded file whose /Subtype is a type and subtype with a parameter of an unknown name
    /// keeps its media type when PDF-Knead writes it — saved as 2.0 and as a PDF/A-3 copy it names the same type and subtype, without the
    /// parameter, not „unknown data“. Ignoring the parameter means the type is still known (docs/FEHLERGEDAECHTNIS.md, No. 1386).
    /// </summary>
    [Theory]
    [InlineData("2.0")]
    [InlineData("A3b")]
    public void P6_MediaTypeWithUnknownParameter_KeptByTheWriter(string way)
    {
        using var copy = PdfDocument.Open(P6Written(P6File("/Subtype/text#2Fplain#3Bx-probe#3D1", "Rechnungsdaten"), way));
        var subtype = P6Embedded(copy).Dictionary.GetName(PdfName.Subtype)?.Value;
        Assert.NotNull(subtype);
        Assert.Equal("text/plain", subtype);
    }

    /// <summary>
    /// RFC 2046, 4.1, sentence 12: formatted textual data, readable without the program that interprets it, is represented with a subtype of
    /// „text“. Where PDF-Knead names the kind of an embedded file that has none — saved as 2.0 (ISO 32000-2, 7.11.4, Table 44) or as a
    /// PDF/A-3 copy (ISO 19005-3, 6.8) — an XML file (marked-up text) gets a subtype of text; data that is no text (Gegenfall) stays unknown
    /// data, application/octet-stream (docs/FEHLERGEDAECHTNIS.md, No. 1386).
    /// </summary>
    [Theory]
    [InlineData("2.0", true)]
    [InlineData("A3b", true)]
    [InlineData("2.0", false)]
    [InlineData("A3b", false)]
    public void P6_TextFileWithoutMediaType_GetsATextSubtype(string way, bool text)
    {
        var data = text
            ? "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<rechnung><nummer>RE-2026-0001</nummer><kunde>Max Mustermann</kunde></rechnung>\r\n"
            : "\u0001\u0002\u00ff\u00fe\u0000\u0007\u0003\u0004\u0005\u0006\u0008\u000e\u000f\u0010\u0011";
        using var copy = PdfDocument.Open(P6Written(P6File("", data, text ? "daten.xml" : "daten.bin"), way));
        var subtype = P6Embedded(copy).Dictionary.GetName(PdfName.Subtype)?.Value;
        Assert.NotNull(subtype);
        if (text) Assert.Equal("text/xml", subtype);
        else Assert.Equal("application/octet-stream", subtype);
    }
}
