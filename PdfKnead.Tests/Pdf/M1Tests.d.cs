using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Document;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M1, independent review: proofs for places a row of docs/normabgleich/M1-syntax.md names and no test of the
/// row reached.
/// </summary>
public sealed partial class M1NormTests
{
    /// <summary>
    /// ISO 32000-2, 3.15, against the rule kept on purpose (S-B B47): the information dictionary is deprecated in PDF 2.0, and PDF-Knead
    /// still reads it there — a file that names version 2.0 gives its title and author from /Info.
    /// </summary>
    [Fact]
    public void Reader_AFileOfVersion20_StillGivesTheTitleAndAuthorOfItsInformationDictionary()
    {
        var file = CraftedFileTests.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1/MediaBox[0 0 595 842]>>",
            [3] = "<</Type/Page/Parent 2 0 R>>",
            [4] = "<</Title(Muster)/Author(Max Mustermann)>>",
        }, "/Info 4 0 R");
        Assert.Equal("%PDF-1.7"u8.ToArray(), file[..8]);
        "%PDF-2.0"u8.CopyTo(file);   // the same length: the offsets of the table stay right

        using var doc = PdfDocument.Open(file);
        Assert.Equal(PdfVersion.V20, doc.HeaderVersion);
        Assert.Equal("Muster", doc.Info.Title);
        Assert.Equal("Max Mustermann", doc.Info.Author);
    }
}
