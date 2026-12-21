using System.Text;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M3, the tests the independent review missed, list d2: ISO 32000-2, F.3.3 (the linearization parameter dictionary)
/// as the PDF/A check reads a linearized file whose cross-references are streams — written from the sentences of the standard. The entries
/// of the list that belong to the e-invoice module are in its own test project (M3InvoiceNormTests).
/// </summary>
public sealed partial class M3NormTests
{
    /// <summary>
    /// A linearized file of two pages with object streams and cross-reference streams in place of tables (ISO 32000-2, F.3.1 and F.3.4,
    /// sentence 5): first the linearization parameter dictionary (7, wholly within the first 1 024 bytes, /L the length of the file), then the
    /// first-page cross-reference stream (8) with /Prev to the main one, the catalogue (9), the first page (10), its content (11), a hint stream
    /// (12) and an object stream (13) holding the resources of the first page (14); behind them page tree (1), second page (2), its content
    /// (3), an object stream (5) holding the resources of the second page (6) and the main cross-reference stream (4), the last one of the file.
    /// </summary>
    /// <param name="firstPageId">The /ID entry of the first-page cross-reference stream („/ID [&lt;…&gt; &lt;…&gt;]“), empty for none.</param>
    /// <param name="lastId">The /ID entry of the main cross-reference stream, empty for none.</param>
    private static byte[] D2LinearizedWithStreams(string firstPageId, string lastId)
    {
        var (draft, positions) = Build([]);
        var (final, _) = Build(positions);
        Assert.Equal(draft.Length, final.Length);
        return final;

        (byte[] File, Dictionary<int, long> Offsets) Build(Dictionary<int, long> known)
        {
            var output = new MemoryStream();
            void Text(string s) => output.Write(Encoding.Latin1.GetBytes(s));
            var offsets = new Dictionary<int, long>();
            long At(int n) => known.GetValueOrDefault(n);
            void Obj(int number, string body)
            {
                offsets[number] = output.Position;
                Text($"{number} 0 obj\n{body}\nendobj\n");
            }
            void Stream(int number, string dict, byte[] data)
            {
                offsets[number] = output.Position;
                Text($"{number} 0 obj\n<< {dict} /Length {data.Length} >>\nstream\n");
                output.Write(data);
                Text("\nendstream\nendobj\n");
            }
            static byte[] Rows(params (byte Type, long F2, int F3)[] rows) =>
                [.. rows.SelectMany(r => new[] { r.Type, (byte)(r.F2 >> 16), (byte)(r.F2 >> 8), (byte)r.F2, (byte)r.F3 })];
            const string Width = "/W [1 3 1]";
            const string Resources1 = "<< /ExtGState << /G1 << /CA 0.5 >> >> >>", Resources2 = "<< /ExtGState << /G2 << /CA 0.25 >> >> >>";

            Text("%PDF-1.7\n%\xE2\xE3\xCF\xD3\n");
            Obj(7, $"<< /Linearized 1 /L {known.GetValueOrDefault(-1):D10} /H [{At(12):D10} {At(13) - At(12):D10}] /O 10 /E {At(1):D10} /N 2 " +
                   $"/T {At(4):D10} >>");
            Stream(8, $"/Type /XRef /Size 15 /Index [7 8] {Width} /Root 9 0 R {firstPageId} /Prev {At(4):D10}",
                Rows((1, At(7), 0), (1, At(8), 0), (1, At(9), 0), (1, At(10), 0), (1, At(11), 0), (1, At(12), 0), (1, At(13), 0), (2, 13, 0)));
            Text("startxref\n0\n%%EOF\n");
            Obj(9, "<< /Type /Catalog /Pages 1 0 R >>");
            Obj(10, "<< /Type /Page /Parent 1 0 R /MediaBox [0 0 200 200] /Resources 14 0 R /Contents 11 0 R >>");
            Obj(11, "<< /Length 18 >>\nstream\n/G1 gs 0 0 m 1 1 l\nendstream");
            Stream(12, "/S 0", [0, 0, 0, 99, 0, 0, 0, 7, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0]);
            var first = Encoding.Latin1.GetBytes("14 0 " + Resources1);
            Stream(13, $"/Type /ObjStm /N 1 /First {first.Length - Resources1.Length}", first);

            Obj(1, "<< /Type /Pages /Kids [10 0 R 2 0 R] /Count 2 >>");
            Obj(2, "<< /Type /Page /Parent 1 0 R /MediaBox [0 0 300 300] /Resources 6 0 R /Contents 3 0 R >>");
            Obj(3, "<< /Length 18 >>\nstream\n/G2 gs 0 0 m 2 2 l\nendstream");
            var second = Encoding.Latin1.GetBytes("6 0 " + Resources2);
            Stream(5, $"/Type /ObjStm /N 1 /First {second.Length - Resources2.Length}", second);
            offsets[4] = output.Position;
            Stream(4, $"/Type /XRef /Size 15 /Index [0 7] {Width} {lastId}",
                Rows((0, 0, 255), (1, At(1), 0), (1, At(2), 0), (1, At(3), 0), (1, At(4), 0), (1, At(5), 0), (2, 5, 0)));
            Text($"startxref\n{At(8):D10}\n%%EOF\n");
            offsets[-1] = output.Position;
            return (output.ToArray(), offsets);
        }
    }

    /// <summary>The /ID entry of a cross-reference stream with two equal strings of 16 bytes, each byte the given hexadecimal pair.</summary>
    private static string D2Id(string pair) => $"/ID [<{string.Concat(Enumerable.Repeat(pair, 16))}> <{string.Concat(Enumerable.Repeat(pair, 16))}>]";

    /// <summary>
    /// ISO 32000-2, F.3.3, sentences 1 and 4 (the first object of the body is the linearization parameter dictionary, wholly within the first
    /// 1 024 bytes), as the PDF/A check of part 2 reads a linearized file whose first-page cross-references are a stream (Fall): the dictionary
    /// of that stream is the first-page trailer. It has no /ID, the last cross-reference stream has one. Expected (ISO 19005-2, 6.1.3;
    /// docs/FEHLERGEDAECHTNIS.md, No. 498): a message of the rule FileId about the first-page trailer.
    /// </summary>
    [Fact]
    public void D2_PdfA2Check_LinearizedWithStreams_FirstPageStreamWithoutId_FileIdOfTheFirstPage()
    {
        var file = D2LinearizedWithStreams("", D2Id("AB"));
        using var doc = PdfDocument.Open(file);
        Assert.False(doc.WasRepaired);
        Assert.Equal(2, doc.PageCount);
        Assert.True(Encoding.Latin1.GetString(file).IndexOf("endobj", StringComparison.Ordinal) + 6 <= 1024, "the dictionary within the first 1 024 bytes");
        var violations = PdfACheck.Check(doc, PdfAConformance.A2b);
        var fileId = PdfARules.FileId.Id(PdfAConformance.A2b);
        Assert.Contains(violations, v => v.Id == fileId && v.Text == Tr.T("Der Trailer der ersten Seite hat keine Kennung (/ID)."));
    }

    /// <summary>
    /// ISO 32000-2, F.3.3, sentences 1 and 4, PDF/A check of part 2 (Gegenfall): the same file, its first-page cross-reference stream with
    /// the same /ID as the last one. Expected: no message of the rules FileId and FileIdLinearized.
    /// </summary>
    [Fact]
    public void D2_PdfA2Check_LinearizedWithStreams_FirstPageStreamWithTheSameId_NoFileIdMessage()
    {
        var file = D2LinearizedWithStreams(D2Id("AB"), D2Id("AB"));
        using var doc = PdfDocument.Open(file);
        Assert.False(doc.WasRepaired);
        Assert.Equal(2, doc.PageCount);
        var violations = PdfACheck.Check(doc, PdfAConformance.A2b);
        var fileId = PdfARules.FileId.Id(PdfAConformance.A2b);
        Assert.DoesNotContain(violations, v => v.Id == fileId);
        Assert.DoesNotContain(violations, v => v.Text == Tr.T("Die Kennung (/ID) im Trailer der ersten Seite und im letzten Trailer sind verschieden."));
    }
}
