using System.Text;
using System.Text.RegularExpressions;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M3: rules of the file structure whose code places the tests of their rows did not reach — the cross-reference stream
/// of an update appended to a file with cross-reference streams, and changes appended to a linearized file on the way of saving appended
/// changes; written from the sentences of the standard.
/// </summary>
public sealed partial class M3NormTests
{
    /// <summary>
    /// ISO 32000-2, 7.5.8.2, Table 17 (/Type is required and is XRef) and sentences 11 to 13 (/Size is one greater than the highest object
    /// number of this section and of every section it updates, and equals /Size of the trailer): PDF-Knead appends an update with one new
    /// object to a file whose newest section is a cross-reference stream; the update section is a cross-reference stream again, of type
    /// XRef, its /Size one above the highest number of the file — the new object or the cross-reference stream, which is an object of the
    /// section itself — and never below /Size of the older section, and the file reads from its end without repair with that /Size in its
    /// trailer.
    /// </summary>
    [Fact]
    public void XRefStreamUpdate_TypeXRef_SizeOneAboveTheHighestOfAllSections()
    {
        using var simple = PdfDocument.Open(TestPdf.Simple(pages: 2).Build());
        using var compact = new MemoryStream();
        PdfWriter.Write(simple, compact, new PdfSaveOptions { Version = "1.7", ObjectStreams = true });
        var original = compact.ToArray();

        using var source = PdfDocument.Open(original);
        Assert.True(source.NewestXRefIsStream);
        var sizeBefore = source.Trailer.GetInteger(PdfName.Get("Size"));
        var root = ((PdfReference)source.Trailer.GetRaw(PdfName.Get("Root"))!).Id;
        var update = new IncrementalUpdate(source);
        var added = update.Add(new PdfString(Encoding.ASCII.GetBytes("Gegenprobe")));
        var catalog = new PdfDictionary();
        foreach (var (key, value) in source.Catalog!.Entries) catalog.Set(key, value);
        catalog.Set(PdfName.Get("Marke"), added);
        update.Replace(root, catalog);
        using var output = new MemoryStream();
        update.WriteTo(output);
        var bytes = output.ToArray();
        Assert.Equal(original, bytes[..original.Length]);

        var text = Encoding.Latin1.GetString(bytes);
        var startxref = Regex.Matches(text, @"startxref\s+(\d+)").Last();
        var at = int.Parse(startxref.Groups[1].Value);
        Assert.True(at >= original.Length);
        var section = text[at..text.IndexOf("stream", at, StringComparison.Ordinal)];
        Assert.Matches(@"/Type\s*/XRef\b", section);
        var size = int.Parse(Regex.Match(section, @"/Size\s+(\d+)").Groups[1].Value);
        var stream = int.Parse(Regex.Match(section, @"^(\d+)\s+0\s+obj\b").Groups[1].Value);
        Assert.Equal(Math.Max(added.Id.Number, stream) + 1, size);
        Assert.True(size >= sizeBefore);

        using var after = PdfDocument.Open(bytes);
        Assert.False(after.WasRepaired);
        Assert.True(after.NewestXRefIsStream);
        Assert.Equal(size, after.Trailer.GetInteger(PdfName.Get("Size")));
        Assert.Equal(2, after.PageCount);
    }

    /// <summary>
    /// ISO 32000-2, F.1, sentences 13a and 13b: a linearized file may receive an update, and is then no longer linearized but an ordinary
    /// file. Saving appended changes (a new image on the first page, kept as an annotation) to a linearized file makes no exception for it:
    /// the bytes of the file stay, the update follows them, and the file reads from its end without repair — with both pages, the new
    /// annotation and a linearization dictionary whose /L no longer is the length of the file.
    /// </summary>
    [Fact]
    public void LinearizedFile_ChangesAppended_ReadAsAnOrdinaryFile()
    {
        var file = FileStructureNormTests.LinearizedFile();
        using var doc = PdfDocument.Open(file);
        Assert.False(doc.WasRepaired);
        var saved = PageItem.From(doc);
        var pixels = new byte[20 * 10 * 4];
        for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 3]) = (230, 255);
        var withImage = saved[0].WithElements([.. saved[0].Elements,
            new ImageElement { Rect = new PdfRectangle(100, 600, 200, 650), Image = new RgbaImage(20, 10, pixels) }]);
        Assert.True(AppendedChanges.CanAppend(doc, saved, [withImage, .. saved.Skip(1)]));

        var appended = AppendedChanges.Apply(doc, [withImage, .. saved.Skip(1)], new PdfSaveOptions());
        Assert.True(appended.Length > file.Length);
        Assert.Equal(file, appended[..file.Length]);
        Assert.Contains("/Subtype/Stamp", Encoding.Latin1.GetString(appended, file.Length, appended.Length - file.Length).Replace(" ", ""));

        using var after = PdfDocument.Open(appended);
        Assert.False(after.WasRepaired);
        Assert.Equal(2, after.PageCount);
        Assert.NotEmpty(after.Pages[0].Dictionary.GetArray(PdfName.Get("Annots"))!);
        Assert.NotEqual(appended.Length, after.GetObject(4)!.AsDictionary()!.GetInteger(PdfName.Get("L")));
    }
}
