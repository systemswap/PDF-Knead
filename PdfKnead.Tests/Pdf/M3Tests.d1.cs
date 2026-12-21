using System.Text;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Core.Printing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M3, the tests the independent review missed, list d1: ISO 32000-2, 7.5.2 (the header), 7.5.5 (the trailer), 7.5.6
/// (incremental updates) and Annex I.2 (version numbers) — written from the sentences of the standard.
/// </summary>
public sealed partial class M3NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>The three objects of <see cref="P1ThreeObjects"/> behind <paramref name="head"/>, closed by a classic table.</summary>
    private static byte[] D1File(string head, string catalogueExtra = "")
    {
        var (text, at) = P1Objects(head, P1ThreeObjects(catalogueExtra));
        return P1WithTable(text, at);
    }

    /// <summary>Whether the line right behind the header line is a comment with at least four bytes of 128 or more (ISO 32000-2, 7.5.2).</summary>
    private static bool D1BinaryCommentBehindTheHeader(byte[] file)
    {
        var eol = Array.FindIndex(file, b => b is 10 or 13);
        if (eol < 0) return false;
        var at = eol + (file[eol] == 13 && eol + 1 < file.Length && file[eol + 1] == 10 ? 2 : 1);
        if (at >= file.Length || file[at] != '%') return false;
        var binary = 0;
        for (var i = at + 1; i < file.Length && file[i] is not (10 or 13); i++)
            if (file[i] >= 128) binary++;
        return binary >= 4;
    }

    /// <summary>The line behind the header line, as text of one character per byte (for messages).</summary>
    private static string D1SecondLine(byte[] file)
    {
        var text = Encoding.Latin1.GetString(file, 0, Math.Min(file.Length, 200));
        var lines = text.Split('\n', 3);
        return lines.Length > 1 ? lines[1] : "";
    }

    /// <summary>Saves the pages of <paramref name="source"/> as a sheet of print („Druckbögen als PDF speichern“), one page per sheet.</summary>
    private static byte[] D1PrintedAsPdf(byte[] source)
    {
        using var original = PdfDocument.Open(source);
        Assert.False(original.WasRepaired);
        PrintPage[] pages = [new(original, original.Pages[0])];
        var sheet = new PrintSheet(200, 200, [new SheetPlacement(0, 0, 0, 1, 200, 200)]);
        var path = Path.Combine(Directory.CreateTempSubdirectory("pdf-knead-test-").FullName, "boegen.pdf");
        SheetPdf.Save(pages, [sheet], null, path);
        return File.ReadAllBytes(path);
    }

    // ------------------------------------------------------------ 7.5.5: the trailer

    // ------------------------------------------------------------ I.2: the version of a document with inserted contents

    /// <summary>
    /// ISO 32000-2, I.2, sentence 17 (Gegenfall): the same with a file of the header %PDF-1.7 — the more recent of the two versions is 1.7, and
    /// the saved file is a 1.7 file, not one of a later version.
    /// </summary>
    [Fact]
    public void D1_PrintSheetsSavedAsPdf_From17File_Saved17()
    {
        var bytes = D1PrintedAsPdf(D1File("%PDF-1.7\n%\xE2\xE3\xCF\xD3\n"));
        using var saved = PdfDocument.Open(bytes);
        Assert.False(saved.WasRepaired);
        Assert.True(saved.Version == PdfVersion.V17,
            $"header {saved.HeaderVersion}, /Version of the catalogue {saved.Catalog?.GetName(PdfName.Version)?.Value ?? "—"}");
    }

    // ------------------------------------------------------------ 7.5.2: the header

    /// <summary>
    /// ISO 32000-2, 7.5.2, sentences 3–12: a reader accepts the headers %PDF-1.0 to %PDF-1.7 and %PDF-2.0. Each such file is read as written,
    /// and no notice names its version — a notice about the version is given only above 2.0 (docs/FEHLERGEDAECHTNIS.md, No. 998).
    /// </summary>
    [Theory]
    [InlineData("1.0")]
    [InlineData("1.1")]
    [InlineData("1.2")]
    [InlineData("1.3")]
    [InlineData("1.4")]
    [InlineData("1.5")]
    [InlineData("1.6")]
    [InlineData("1.7")]
    [InlineData("2.0")]
    public void D1_Reader_HeaderFrom10To20_ReadWithoutANoticeAboutTheVersion(string version)
    {
        using var doc = PdfDocument.Open(D1File($"%PDF-{version}\n%\xE2\xE3\xCF\xD3\n"));
        Assert.Equal(version, doc.HeaderVersion.Text);
        Assert.False(doc.WasRepaired);
        Assert.Equal(1, doc.PageCount);
        Assert.Equal(3, P1Probe(doc, 3));
        Assert.DoesNotContain(doc.Problems, p => p.Contains(version, StringComparison.Ordinal) || p.Contains("Fassung", StringComparison.Ordinal)
                                                 || p.Contains("version", StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------ 7.5.6: the version in an update


    /// <summary>
    /// ISO 32000-2, 7.5.2, sentence 22 (side Fremdes): a file that contains binary data has, right behind the header line, a comment line with
    /// at least four bytes of 128 or more. A foreign file of bytes below 128 only, without such a comment (it needs none), gets an incremental
    /// update with a new content stream packed with Flate — after that the file contains binary data. Expected: the file after the update
    /// either holds no byte of 128 or more (the update is written without binary data) or has the comment line behind the header
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1378).
    /// </summary>
    [Fact]
    public void D1_Update_PackedStreamToAFileWithoutBinaryComment_FileWithBinaryDataHasTheComment()
    {
        var file = D1File("%PDF-1.7\n");
        Assert.DoesNotContain(file, b => b >= 128);
        Assert.Equal("1 0 obj", D1SecondLine(file));
        using var doc = PdfDocument.Open(file);
        Assert.False(doc.WasRepaired);
        var update = new IncrementalUpdate(doc);
        var content = update.Add(TestPdf.FlateStream(Encoding.ASCII.GetBytes("0 0 1 rg 20 20 160 160 re f 1 0 0 rg 60 60 80 80 re f")));
        update.Replace(new PdfObjectId(3, 0), TestPdf.Dict(("Type", TestPdf.N("Page")), ("Parent", TestPdf.Ref(2)),
            ("MediaBox", TestPdf.Box(0, 0, 200, 200)), ("Contents", content), ("Probe", PdfInteger.Of(3))));
        using var output = new MemoryStream();
        update.WriteTo(output);
        var updated = output.ToArray();

        using (var after = PdfDocument.Open(updated))
        {
            Assert.False(after.WasRepaired);
            Assert.NotNull(after.Pages[0].Dictionary.GetRaw(PdfName.Contents));
        }
        var binary = updated.Count(b => b >= 128);
        Assert.True(binary == 0 || D1BinaryCommentBehindTheHeader(updated),
            $"{binary} bytes of 128 or more after the update; the line behind the header: „{D1SecondLine(updated)}“");
    }

    /// <summary>
    /// ISO 32000-2, 7.5.6, sentence 20, second part (as corrected): the catalogue of an incremental update shall not reduce the version of
    /// the document by the value, or the absence, of its /Version entry. A file with the header %PDF-1.4 whose catalogue says /Version /1.7 —
    /// a 1.7 document — gets an update that replaces the catalogue by a new dictionary without /Version. Expected: after the update the
    /// document is still 1.7 (the header stays 1.4, so the new catalogue says /Version /1.7 or later) (docs/FEHLERGEDAECHTNIS.md, No. 1377).
    /// </summary>
    [Fact]
    public void D1_Update_CatalogueReplacedWithoutVersion_TheVersionIsNotReduced()
    {
        var file = D1File("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n", " /Version /1.7");
        using var doc = PdfDocument.Open(file);
        Assert.False(doc.WasRepaired);
        Assert.Equal(PdfVersion.V17, doc.Version);
        var update = new IncrementalUpdate(doc);
        update.Replace(new PdfObjectId(1, 0), TestPdf.Dict(("Type", TestPdf.N("Catalog")), ("Pages", TestPdf.Ref(2)), ("Probe", PdfInteger.Of(1))));
        using var output = new MemoryStream();
        update.WriteTo(output);
        var updated = output.ToArray();

        Assert.Equal(file, updated[..file.Length]);
        using var after = PdfDocument.Open(updated);
        Assert.False(after.WasRepaired);
        Assert.Equal(1, P1Probe(after, 1));
        Assert.Equal("1.4", after.HeaderVersion.Text);
        Assert.True(after.Version >= PdfVersion.V17,
            $"after the update: header {after.HeaderVersion}, /Version of the catalogue {after.Catalog?.GetName(PdfName.Version)?.Value ?? "—"}");
    }

    /// <summary>
    /// ISO 32000-2, I.2, sentence 17 (Fall): a document modified by inserting the contents of another file is saved in the more recent of the
    /// two versions. „Druckbögen als PDF speichern“ inserts the pages of the open file into the sheets of a new document; from a file with the
    /// header %PDF-2.0 whose content needs nothing later than 1.7, the saved file is a 2.0 file (header or /Version of the catalogue;
    /// docs/FEHLERGEDAECHTNIS.md, No. 1384).
    /// </summary>
    [Fact]
    public void D1_PrintSheetsSavedAsPdf_From20File_Saved20()
    {
        var bytes = D1PrintedAsPdf(D1File("%PDF-2.0\n%\xE2\xE3\xCF\xD3\n"));
        using var saved = PdfDocument.Open(bytes);
        Assert.False(saved.WasRepaired);
        Assert.True(saved.Version == PdfVersion.V20,
            $"header {saved.HeaderVersion}, /Version of the catalogue {saved.Catalog?.GetName(PdfName.Version)?.Value ?? "—"}");
    }

    /// <summary>
    /// ISO 32000-2, 7.5.5, sentences 46 and 47: Table 15 lists the entries of the trailer, and the trailer may also contain any second-class
    /// name (Annex E). A foreign file whose trailer carries, beside the entries of Table 15, the second-class name /XXXX_Probe with a direct
    /// string and a foreign entry /Quelldatei whose value is an array of a name and a reference to a stream (a producer carrying the editable
    /// source of the document along) is saved unchanged by the main writer — once with a classic table, once with a cross-reference stream.
    /// Expected (keeping the data of the file): both entries stand in the trailer of the copy, and the reference leads to a stream with the
    /// same data (docs/FEHLERGEDAECHTNIS.md, No. 1385).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void D1_Save_TrailerWithASecondClassNameAndAForeignEntry_BothKept(bool crossReferenceStream)
    {
        const string Source = "Bearbeitbare Quelle des Dokuments, Fassung 3";
        var file = TestFiles.Build(new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            [3] = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>",
            [4] = ("", Source),
        }, "/XXXX_Probe(Probewert)/Quelldatei[/Entwurf 4 0 R]");
        using var doc = PdfDocument.Open(file);
        Assert.False(doc.WasRepaired);
        Assert.Equal("Probewert", doc.Trailer.GetString(PdfName.Get("XXXX_Probe"))?.ToText());
        var path = Path.Combine(Directory.CreateTempSubdirectory("pdf-knead-test-").FullName, "anhang-im-trailer.pdf");

        PdfFileSaver.Save(doc, PageItem.From(doc), path, new PdfSaveOptions { ObjectStreams = crossReferenceStream });

        using var saved = PdfDocument.Open(File.ReadAllBytes(path));
        Assert.False(saved.WasRepaired);
        Assert.Equal(crossReferenceStream, saved.NewestXRefIsStream);
        var keys = string.Join(" ", saved.Trailer.Entries.Select(e => "/" + e.Key.Value));
        Assert.True(saved.Trailer.GetString(PdfName.Get("XXXX_Probe"))?.ToText() == "Probewert", $"trailer of the copy: {keys}");
        var array = Assert.IsType<PdfArray>(saved.Trailer.Get(PdfName.Get("Quelldatei")));
        Assert.Equal(2, array.Count);
        Assert.Equal("Entwurf", Assert.IsType<PdfName>(array[0]).Value);
        var reference = Assert.IsType<PdfReference>(array[1]);
        var stream = Assert.IsType<PdfStream>(saved.GetObject(reference.Id.Number));
        Assert.Equal(Encoding.Latin1.GetBytes(Source), saved.GetStreamData(stream));
    }
}
