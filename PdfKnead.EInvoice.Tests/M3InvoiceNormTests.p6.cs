using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Tests;

namespace PdfKnead.EInvoice.Tests;

/// <summary>Tests of the norm check M3 for the way „E-Rechnung“ (the checks of the e-invoice module itself).</summary>
public sealed partial class M3InvoiceNormTests
{
    /// <summary>The identifiers the hybrid rules find for a PDF of <see cref="InvoiceHybridRulesTests.Pdf"/>, without BR-HYBRID-02.</summary>
    private static List<string> P6Ids(Dictionary<int, object> objects)
    {
        using var doc = PdfDocument.Open(TestFiles.Build(objects));
        var location = InvoiceLocator.Locate(doc);
        var data = InvoiceReader.Read(location.Xml!, location.Kind!)!;
        return [.. InvoiceHybridRules.Check(doc, location, data).Where(v => v.Rule.Id != "BR-HYBRID-02").Select(v => v.Rule.Id)];
    }

    /// <summary>
    /// RFC 2046, 1, sentence 16 (way E-Rechnung): a reader of media types ignores a parameter whose name it does not know. The invoice XML
    /// of a hybrid invoice whose /Subtype is text/xml followed by a parameter of an unknown name has the type text/xml: the check of the
    /// e-invoice neither hints that the type is not text/xml (PDFK-PDF-01) nor does the PDF/A check it runs (BR-HYBRID-02) report the kind
    /// of the attachment as missing. Controls: application/xml gets the hint, and without a /Subtype the PDF/A check does report the kind
    /// as missing — the second attachment of the sample names its kind here, so that the message can only mean the invoice
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1393).
    /// </summary>
    [Fact]
    public void P6_InvoiceXmlTypeWithUnknownParameter_IsTextXml()
    {
        Assert.Contains("PDFK-PDF-01", P6Ids(InvoiceHybridRulesTests.Pdf(subtype: "/Subtype/application#2Fxml")));
        Assert.DoesNotContain("PDFK-PDF-01", P6Ids(InvoiceHybridRulesTests.Pdf(subtype: "/Subtype/text#2Fxml#3Bx-probe#3D1")));
        Assert.True(KindMissing(""));
        Assert.False(KindMissing("/Subtype/text#2Fxml"));
        Assert.False(KindMissing("/Subtype/text#2Fxml#3Bx-probe#3D1"));

        static bool KindMissing(string subtype)
        {
            var objects = InvoiceHybridRulesTests.Pdf(subtype: subtype);
            objects[10] = ("/Type/EmbeddedFile/Subtype/text#2Fplain", "Lieferschein 1");
            using var doc = PdfDocument.Open(TestFiles.Build(objects));
            return PdfACheck.Check(doc, PdfAConformance.A3b).Any(v => v.Id == PdfARules.AttachmentMime.Id(PdfAConformance.A3b));
        }
    }
}
