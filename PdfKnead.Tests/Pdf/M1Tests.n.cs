using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M1, after the independent review: proofs for what was settled for the rows of docs/normabgleich/M1-syntax.md
/// that the review left to be decided.
/// </summary>
public sealed partial class M1NormTests
{
    /// <summary>A form with /NeedAppearances whose text field has a value and a stored appearance that shows an older text.</summary>
    private static byte[] FormWithAStaleAppearance(string version)
    {
        const string field = "<</Type/Annot/Subtype/Widget/FT/Tx/T(Feld)/V(Neuer Wert)/DA(/Helv 12 Tf 0 g)/F 4/Rect[100 600 300 620]/P 3 0 R/AP<</N 6 0 R>>>>";
        var file = PdfARuleCases.WithAnnotation(field, "/AcroForm<</Fields[5 0 R]/NeedAppearances true/DR<</Font<</Helv 9 0 R>>>>>>", "",
            PdfARuleCases.Stream(6, "/Type/XObject/Subtype/Form/BBox[0 0 200 20]/Resources<</Font<</Helv 9 0 R>>>>",
                "/Tx BMC q BT /Helv 12 Tf 0 g 2 6 Td (Alter Text) Tj ET Q EMC"),
            PdfARuleCases.Obj(9, "<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>"))();
        Assert.Equal("%PDF-1.7"u8.ToArray(), file[..8]);
        System.Text.Encoding.ASCII.GetBytes("%PDF-" + version).CopyTo(file, 0);   // the same length: the offsets of the table stay right
        return file;
    }

    private static PdfDictionary FirstAnnotation(PdfDocument doc) => (PdfDictionary)doc.Pages[0].Dictionary.GetArray(PdfName.Get("Annots"))!.Get(0);

    /// <summary>
    /// ISO 32000-2, 3.15 sentence 1 (a processor should ignore what PDF 2.0 has deprecated) with 12.7.3, Table 224 (/NeedAppearances is
    /// deprecated in PDF 2.0), kept on purpose the other way (S-B B63): in a file of version 2.0 the flag is followed as in a file up to
    /// 1.7 — the field is drawn from its value, not with its stored appearance, and it is not named as a field whose look differs from its
    /// value. Passing the flag over would show a filled-in field with a stale or an empty appearance without its value
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1369).
    /// </summary>
    [Theory]
    [InlineData("1.7")]
    [InlineData("2.0")]
    public void Reader_NeedAppearancesInAFileOfVersion20_IsFollowedAsUpTo17_TheFieldIsDrawnFromItsValue(string version)
    {
        using var doc = PdfDocument.Open(FormWithAStaleAppearance(version));
        Assert.Equal(new PdfVersion(version), doc.Version);
        // the display: the typeset value instead of the stored appearance
        var laidOut = FieldAppearance.TextAppearance(doc, FirstAnnotation(doc));
        Assert.NotNull(laidOut);
        Assert.False(laidOut.Value.OverAppearance);
        Assert.Equal("Neuer Wert", FieldAppearance.ConstructedValue(FirstAnnotation(doc), doc.Catalog!.GetDictionary(PdfName.Get("AcroForm"))));
        Assert.Empty(FieldMismatch.Of(PageItem.From(doc)[0]));
    }

    /// <summary>
    /// The same when the file is written as PDF 2.0, where a writer should not write the deprecated flag (3.15 sentence 1): the copy of a
    /// file of version 2.0 that carried it has the appearance of the field built from its value, as the copy of a file up to 1.7 has, and
    /// its form no longer has the flag — every reader shows the value. A copy that only dropped the flag would show the stale appearance
    /// in every reader (S-B B63).
    /// </summary>
    [Theory]
    [InlineData("2.0")]
    [InlineData("1.7")]
    public void Writer_ACopyAs20OfAFileWithNeedAppearances_HasTheFieldBuiltFromItsValue_AndDropsTheFlag(string source)
    {
        using var doc = PdfDocument.Open(FormWithAStaleAppearance(source));
        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { Version = "2.0" });
        using var copy = PdfDocument.Open(output.ToArray());
        Assert.Equal(PdfVersion.V20, copy.Version);
        var normal = Assert.IsType<PdfStream>(FirstAnnotation(copy).GetDictionary(PdfName.Get("AP"))?.Get(PdfName.Get("N")));
        Assert.DoesNotContain("Alter Text", System.Text.Encoding.Latin1.GetString(copy.GetStreamData(normal)));
        Assert.False(copy.Catalog!.GetDictionary(PdfName.Get("AcroForm"))!.ContainsKey(PdfName.Get("NeedAppearances")));
        Assert.Equal("Neuer Wert", FormField.Of(FirstAnnotation(copy))?.StoredValue);   // the value itself stays
    }

    /// <summary>
    /// ISO 32000-2, 3.15 sentence 1 with 4.2 sentences 22 and 24 (the character collections Adobe-Korea1 and Adobe-Japan2 are deprecated),
    /// kept on purpose the other way (S-B B60): a font of the collection Adobe-Korea1 in a file of version 2.0 is read as in a file up to
    /// 1.7 — its text is the text of the page. Passing it over would leave the text of such a file unreadable and unsearchable.
    /// </summary>
    [Theory]
    [InlineData("1.7")]
    [InlineData("2.0")]
    public void Reader_AFontOfTheCollectionKorea1_GivesItsTextInAFileOfVersion20AsUpTo17(string version)
    {
        const string content = "BT /F1 24 Tf 100 700 Td <B0A1> Tj ET";
        var file = CraftedFileTests.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1/MediaBox[0 0 595 842]>>",
            [3] = "<</Type/Page/Parent 2 0 R/Resources<</Font<</F1 5 0 R>>>>/Contents 4 0 R>>",
            [4] = $"<</Length {content.Length}>>\nstream\n{content}\nendstream",
            [5] = "<</Type/Font/Subtype/Type0/BaseFont/Muster-KSC-EUC-H/Encoding/KSC-EUC-H/DescendantFonts[6 0 R]>>",
            [6] = "<</Type/Font/Subtype/CIDFontType0/BaseFont/Muster/CIDSystemInfo<</Registry(Adobe)/Ordering(Korea1)/Supplement 2>>/FontDescriptor 7 0 R/DW 1000>>",
            [7] = "<</Type/FontDescriptor/FontName/Muster/Flags 4/FontBBox[0 -200 1000 900]/ItalicAngle 0/Ascent 900/Descent -200/CapHeight 700/StemV 80>>",
        });
        Assert.Equal("%PDF-1.7"u8.ToArray(), file[..8]);
        System.Text.Encoding.ASCII.GetBytes("%PDF-" + version).CopyTo(file, 0);   // the same length: the offsets of the table stay right

        using var doc = PdfDocument.Open(file);
        Assert.Equal(new PdfVersion(version), doc.Version);
        var text = PdfKnead.Core.Pdf.Text.PageText.Create(PdfKnead.Core.Pdf.Content.PageInterpreter.BuildText(doc, doc.Pages[0])).Text;
        Assert.Contains("\uAC00", text);   // the first syllable of the Hangul block, code B0A1h in KS X 1001
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentence 34 (a page is at most 14 400 by 14 400 units), kept on purpose the other way for PDF/A-1 (S-B B61): PDF/A-2
    /// and PDF/A-3 bring a larger page below the limit through the unit of the page; PDF 1.4, on which PDF/A-1 builds, has no such unit,
    /// and PDF/A-1 itself sets no limit — the page of a PDF/A-1 copy keeps its size and gets no unit.
    /// </summary>
    [Fact]
    public void Writer_PdfA1_APageOf20000Units_KeepsItsSizeAndGetsNoUnit()
    {
        const string content = "0 0 1 rg 0 0 7200 7200 re f";
        var file = DocumentStructureNormTests.FileOf("<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 20000 20000] /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        using var saved = PdfDocument.Open(P3tSave(file, new PdfSaveOptions { PdfA = PdfAConformance.A1b }));
        var page = saved.Pages[0];
        Assert.False(page.Dictionary.ContainsKey(PdfName.Get("UserUnit")));
        Assert.Equal(new PdfRectangle(0, 0, 20000, 20000), page.MediaBox);
        Assert.Equal((20000.0, 20000.0), (page.Width, page.Height));
    }
}
