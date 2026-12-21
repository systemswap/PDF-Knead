using System.Text;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>Annex F (linearized files) as the PDF/A check reads them.</summary>
public sealed partial class PdfARuleTests
{
    /// <summary>
    /// ISO 32000-2, F.3.3, Table F.1 (/L, sentences 8 to 12; ISO 32000-1, F.3.3): /L is exactly the length of the file, and a file whose /L
    /// differs is no linearized file but an ordinary one — the check of PDF/A-1 does not compare the /ID of the first page's trailer with the
    /// last one there. The file of the case „FileIdLinearized“ with /L one byte too large (as many digits, so that nothing moves) has no such
    /// finding; with the right /L it has.
    /// </summary>
    [Fact]
    public void LinearizationLengthNotTheFileLength_NotReadAsLinearized()
    {
        var id = Catalogue.Single(c => c.Name == "FileIdLinearized").Rule.Id(PdfAConformance.A1b);
        var file = PdfARuleCases.LinearizedAfter("");
        var text = Encoding.Latin1.GetString(file);
        var at = text.IndexOf($"/L {file.Length:D10}", StringComparison.Ordinal);
        Assert.True(at >= 0);
        var wrong = (byte[])file.Clone();
        Encoding.ASCII.GetBytes($"{file.Length + 1:D10}").CopyTo(wrong, at + 3);
        using (var right = Core.Pdf.Document.PdfDocument.Open(file))
            Assert.Contains(PdfACheck.Check(right, PdfAConformance.A1b), v => v.Id == id);
        using var ordinary = Core.Pdf.Document.PdfDocument.Open(wrong);
        Assert.DoesNotContain(PdfACheck.Check(ordinary, PdfAConformance.A1b), v => v.Id == id);
    }

    /// <summary>
    /// ISO 32000-2, F.3.3, sentences 1 and 4 (ISO 32000-1, F.3.3): what lies within the first 1 024 bytes is the linearization dictionary,
    /// not the object around it. The file of the case „FileIdLinearized“ with a comment before the first object that puts the end of the
    /// dictionary at byte 1 022 and the end of „endobj“ behind byte 1 024 is a linearized file: the /ID of the first page's trailer is
    /// compared with the last one and the difference found. One byte more of comment, the dictionary ending behind the limit, and the
    /// file is an ordinary one.
    /// </summary>
    [Fact]
    public void LinearizationDictionaryEndsWithin1024Bytes_EndobjBehind_ReadAsLinearized()
    {
        var id = Catalogue.Single(c => c.Name == "FileIdLinearized").Rule.Id(PdfAConformance.A1b);
        const string close = ">>\nendobj";
        var plain = Encoding.Latin1.GetString(PdfARuleCases.LinearizedAfter("%"));
        var dictionaryEnd = plain.IndexOf(close, StringComparison.Ordinal) + 2;
        var within = PdfARuleCases.LinearizedAfter("%" + new string('x', 1022 - dictionaryEnd));
        var text = Encoding.Latin1.GetString(within);
        Assert.Equal(1022, text.IndexOf(close, StringComparison.Ordinal) + 2);
        Assert.True(text.IndexOf(close, StringComparison.Ordinal) + close.Length > 1024);
        using (var doc = Core.Pdf.Document.PdfDocument.Open(within))
            Assert.Contains(PdfACheck.Check(doc, PdfAConformance.A1b), v => v.Id == id);
        using var beyond = Core.Pdf.Document.PdfDocument.Open(PdfARuleCases.LinearizedAfter("%" + new string('x', 1025 - dictionaryEnd)));
        Assert.DoesNotContain(PdfACheck.Check(beyond, PdfAConformance.A1b), v => v.Id == id);
    }

    /// <summary>
    /// ISO 32000-2, F.3.3, sentence 1 (ISO 32000-1, F.3.3): the linearization dictionary is the first object of the file. A comment
    /// before it that looks like the head of an object („% 9 0 obj“) is a comment: the file of the case „FileIdLinearized“ with it is
    /// still read as linearized, and the differing /ID of the first page's trailer is found.
    /// </summary>
    [Fact]
    public void CommentThatLooksLikeAnObjectBeforeTheLinearizationDictionary_IsNoObject()
    {
        var id = Catalogue.Single(c => c.Name == "FileIdLinearized").Rule.Id(PdfAConformance.A1b);
        using var doc = Core.Pdf.Document.PdfDocument.Open(PdfARuleCases.LinearizedAfter("% 9 0 obj"));
        Assert.Contains(PdfACheck.Check(doc, PdfAConformance.A1b), v => v.Id == id);
    }
}
