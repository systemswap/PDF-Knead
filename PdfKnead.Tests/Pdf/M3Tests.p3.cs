using System.Text;
using System.Text.RegularExpressions;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.IO;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Parsing;
using PdfKnead.Core.Pdf.Signatures;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Core.Platform;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M3, package p3: ISO 32000-2, Annex F (F.3.1, F.3.4, F.3.11) — a linearized file whose cross-reference sections are
/// streams and whose objects partly lie in object streams, as a foreign file PDF-Knead appends to (an update of its own, a signature).
/// </summary>
public sealed partial class M3NormTests
{
    /// <summary>
    /// A linearized file of two pages with object streams and cross-reference streams in place of tables. Second group, numbered from 1: page
    /// tree (1), second page (2), its content (3), main cross-reference stream (4), an object stream (5) holding the resources of the second
    /// page (6). First group: linearization parameter dictionary (7), first-page cross-reference stream (8) with /Prev to the main one,
    /// catalogue (9), first page (10), its content (11), hint stream (12), an object stream (13) holding the resources of the first page (14) —
    /// the compressed objects with the highest numbers of their section. The last startxref names the first-page stream, the startxref after
    /// the first-page stream is 0.
    /// </summary>
    private static byte[] P3LinearizedWithStreams()
    {
        var (file, offsets) = Build([]);
        return Build(offsets).File is var second && second.Length == file.Length ? second : throw new InvalidOperationException("layout moved");

        static (byte[] File, Dictionary<int, long> Offsets) Build(Dictionary<int, long> known)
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
            static byte[] ObjStm(int number, string body) => Encoding.Latin1.GetBytes($"{number} 0 {body}");
            static byte[] Rows(params (byte Type, long F2, int F3)[] rows) =>
                [.. rows.SelectMany(r => new[] { r.Type, (byte)(r.F2 >> 16), (byte)(r.F2 >> 8), (byte)r.F2, (byte)r.F3 })];
            const string Width = "/W [1 3 1]";
            var length = known.GetValueOrDefault(-1);

            Text("%PDF-1.7\n%\xE2\xE3\xCF\xD3\n");
            Obj(7, $"<< /Linearized 1 /L {length:D10} /H [{At(12):D10} {16:D10}] /O 10 /E {At(1):D10} /N 2 /T {At(4):D10} >>");
            Stream(8, $"/Type /XRef /Size 15 /Index [7 8] {Width} /Root 9 0 R /ID [<{new string('C', 32)}> <{new string('C', 32)}>] /Prev {At(4):D10}",
                Rows((1, At(7), 0), (1, At(8), 0), (1, At(9), 0), (1, At(10), 0), (1, At(11), 0), (1, At(12), 0), (1, At(13), 0), (2, 13, 0)));
            Text("startxref\n0\n%%EOF\n");
            Obj(9, "<< /Type /Catalog /Pages 1 0 R >>");
            Obj(10, "<< /Type /Page /Parent 1 0 R /MediaBox [0 0 200 200] /Resources 14 0 R /Contents 11 0 R >>");
            Obj(11, "<< /Length 18 >>\nstream\n/G1 gs 0 0 m 1 1 l\nendstream");
            Stream(12, "/S 0", [0, 0, 0, 1, 0, 0, 0, 7, 0, 0, 0, 0, 0, 0, 0, 0]);
            const string firstBody = "<< /ExtGState << /G1 << /CA 0.5 >> >> >>";
            var first = ObjStm(14, firstBody);
            Stream(13, $"/Type /ObjStm /N 1 /First {first.Length - firstBody.Length}", first);

            Obj(1, "<< /Type /Pages /Kids [10 0 R 2 0 R] /Count 2 >>");
            Obj(2, "<< /Type /Page /Parent 1 0 R /MediaBox [0 0 300 300] /Resources 6 0 R /Contents 3 0 R >>");
            Obj(3, "<< /Length 18 >>\nstream\n/G2 gs 0 0 m 2 2 l\nendstream");
            const string secondBody = "<< /ExtGState << /G2 << /CA 0.25 >> >> >>";
            var second = ObjStm(6, secondBody);
            Stream(5, $"/Type /ObjStm /N 1 /First {second.Length - secondBody.Length}", second);
            Stream(4, $"/Type /XRef /Size 15 /Index [0 7] {Width}",
                Rows((0, 0, 255), (1, At(1), 0), (1, At(2), 0), (1, At(3), 0), (1, At(4), 0), (1, At(5), 0), (2, 5, 0)));
            Text($"startxref\n{At(8):D10}\n%%EOF\n");   // as wide as the final offset, so that nothing moves
            offsets[-1] = output.Position;
            return (output.ToArray(), offsets);
        }
    }

    /// <summary>The offset the last startxref of a file names.</summary>
    private static long P3LastStartXref(byte[] file) =>
        long.Parse(Regex.Matches(Encoding.Latin1.GetString(file), @"startxref\s+(\d+)")[^1].Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The file after an update: read from its end without repair, the newest section a cross-reference stream whose /Prev names
    /// <paramref name="firstPageSection"/>, both pages there with their resources out of the object streams of the linearized file.
    /// </summary>
    private static void P3AssertUpdatedFile(PdfDocument after, byte[] bytes, int originalLength, long firstPageSection)
    {
        Assert.False(after.WasRepaired);
        Assert.True(after.NewestXRefIsStream);
        var newest = P3LastStartXref(bytes);
        Assert.True(newest >= originalLength, "the newest section is part of the update");
        Assert.Equal(newest, after.NewestXRefSection);
        var trailer = after.NewestTrailer!;
        Assert.Equal("XRef", trailer.GetName(PdfName.Type)?.Value);
        Assert.Equal(firstPageSection, trailer.GetInteger(PdfName.Prev));
        Assert.True(trailer.GetInteger(PdfName.Get("Size")) >= 15, "/Size counts the objects of both groups");
        using (var source = PdfSource.FromBytes(bytes))
        {
            var table = XRefReader.Read(source, 0);
            Assert.Equal(new XRefEntry(XRefEntryType.Compressed, 13, 0), table.Entries[14]);
            Assert.Equal(new XRefEntry(XRefEntryType.Compressed, 5, 0), table.Entries[6]);
        }
        Assert.Equal(2, after.PageCount);
        Assert.Equal(200, after.Pages[0].MediaBox.Width);
        Assert.Equal(300, after.Pages[1].MediaBox.Width);
        double? Opacity(int page, string state) =>
            after.Pages[page].Resources!.GetDictionary(PdfName.Get("ExtGState"))!.GetDictionary(PdfName.Get(state))!.GetNumber(PdfName.Get("CA"));
        Assert.Equal(0.5, Opacity(0, "G1"));
        Assert.Equal(0.25, Opacity(1, "G2"));
    }

    /// <summary>
    /// ISO 32000-2, F.3.1, sentences 10, 13b, 14b and 15; F.3.4, sentences 5 and 6; F.3.11, sentences 7 and 8 (side Fremdes, way Anhängen):
    /// a linearized file may use object streams and cross-reference streams in place of tables, and the logic of the linearized layout stays —
    /// the last startxref names the first-page section, whose /Prev names the main one. PDF-Knead appends an update to such a file (the
    /// catalogue replaced): the bytes before it stay as they are, its section is a cross-reference stream like the newest one of the file,
    /// with /Prev to the first-page cross-reference stream; the file then reads from its end without repair, with both pages and the objects
    /// packed in the object streams of either group.
    /// </summary>
    [Fact]
    public void P3_LinearizedFileWithStreams_UpdateAppended_AsCrossReferenceStreamBehindTheFirstPageSection()
    {
        var file = P3LinearizedWithStreams();
        var firstPageSection = P3LastStartXref(file);
        Assert.StartsWith("8 0 obj", Encoding.Latin1.GetString(file, (int)firstPageSection, 7));
        using var source = PdfDocument.Open(file);
        Assert.False(source.WasRepaired);
        Assert.True(source.NewestXRefIsStream);
        Assert.True(IncrementalUpdate.CanAppend(source));
        var update = new IncrementalUpdate(source);
        var catalog = new PdfDictionary();
        foreach (var (key, value) in source.Catalog!.Entries) catalog.Set(key, value);
        catalog.Set(PdfName.Get("Marke"), PdfInteger.Of(7));
        update.Replace(new PdfObjectId(9, 0), catalog);
        using var output = new MemoryStream();
        update.WriteTo(output);
        var bytes = output.ToArray();
        Assert.Equal(file, bytes[..file.Length]);

        using var after = PdfDocument.Open(bytes);
        P3AssertUpdatedFile(after, bytes, file.Length, firstPageSection);
        Assert.Equal(7, after.Catalog!.GetInteger(PdfName.Get("Marke")));
    }

    private static readonly Lazy<SigningCertificate> P3Certificate = new(() =>
        SigningCertificates.CreateOwn("Max Mustermann", Path.Combine(Path.GetTempPath(), "pdf-knead-tests", $"m3p3-{Guid.NewGuid():N}.p12")));

    /// <summary>
    /// ISO 32000-2, F.3.1, sentences 10, 13b, 14b and 15; F.3.4, sentences 5 and 6; F.3.11, sentences 7 and 8 (way Signieren): signing the
    /// linearized file with object streams and cross-reference streams appends a revision in the same way — the bytes before it stay, its
    /// section is a cross-reference stream with /Prev to the first-page cross-reference stream, the file reads from its end without repair with
    /// both pages and the packed objects, and the signature verifies.
    /// </summary>
    [Fact]
    public void P3_LinearizedFileWithStreams_Signed_RevisionAsCrossReferenceStreamBehindTheFirstPageSection()
    {
        var file = P3LinearizedWithStreams();
        var firstPageSection = P3LastStartXref(file);
        byte[] signed;
        using (var doc = PdfDocument.Open(file))
        {
            Assert.True(IncrementalUpdate.CanAppend(doc));
            var signature = new InkElement
            {
                Rect = new PdfRectangle(20, 20, 180, 70),
                Strokes = [[0, 20, 40, 45, 80, 10, 120, 40, 155, 25]],
                StrokeWidth = 3,
                Color = 0x1B3A8C,
                Digital = new DigitalSigning("Max Mustermann · 12.12.2026 10:00"),
            };
            signed = PdfSigner.Sign(doc, 0, signature, P3Certificate.Value, new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.FromHours(1)));
        }
        Assert.Equal(file, signed[..file.Length]);

        using var after = PdfDocument.Open(signed);
        P3AssertUpdatedFile(after, signed, file.Length, firstPageSection);
        Assert.NotNull(after.Catalog!.GetDictionary(PdfName.Get("AcroForm")));
        Assert.Equal(SignatureOutcome.ValidIdentityUnknown, SignatureVerifier.Verify(after, null, [], CancellationToken.None).Single().Outcome);
    }
}
