using System.Globalization;
using System.Text;
using PdfKnead.Core.Localization;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.EInvoice.Tests;

/// <summary>
/// New check of module M3 for the e-invoice module, the tests the independent review missed, list d2: ISO 32000-2, F.3.4, sentences 13 and
/// 14 (the first-page trailer of a linearized file may end with startxref, an integer and %%EOF; that information is ignored) as the check of
/// the e-invoice reads the revisions of a linearized file — written from the sentences of the standard. Only invented invoices and names.
/// </summary>
public sealed partial class M3InvoiceNormTests
{
    /// <summary>
    /// A linearized file of one page (ISO 32000-2, Annex F) whose first-page trailer is followed by „startxref“, an integer and „%%EOF“.
    /// First part: the linearization parameter dictionary (11), the first-page cross-references (a table for 11 to 15, or a stream 12 for 11
    /// to 16) with the first-page trailer, then the catalogue, the page, its content and a hint stream; behind them the main part: the page
    /// tree, and with the invoice its file specification (listed in the catalogue's name tree and /AF), the invoice XML and the XMP, then the
    /// main cross-references, whose „startxref“ names the first-page ones. With cross-reference streams the page tree and the file
    /// specification stand in an object stream.
    /// </summary>
    /// <param name="invoice">Whether the main part holds the invoice (the catalogue names it).</param>
    /// <param name="firstStartXref">What follows „startxref“ behind the first-page trailer: „0“, or „Versatz“ for the offset of the
    /// first-page cross-references.</param>
    /// <param name="streams">Cross-reference streams and object streams in place of tables.</param>
    private static byte[] D2Linearized(bool invoice, string firstStartXref, bool streams)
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
            string D10(long value) => value.ToString("D10", CultureInfo.InvariantCulture);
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

            // the numbers of the first part: with streams one more (the first-page cross-reference stream)
            int catalogue = streams ? 13 : 12, page = catalogue + 1, content = page + 1, hint = content + 1, size = hint + 1;
            const string Id = "/ID [<0123456789ABCDEF0123456789ABCDEF> <0123456789ABCDEF0123456789ABCDEF>]";
            var names = invoice ? " /Names << /EmbeddedFiles << /Names [(factur-x.xml) 2 0 R] >> >> /AF [2 0 R] /Metadata 4 0 R" : "";
            var mainXref = streams ? At(6) : known.GetValueOrDefault(-3);
            var firstXref = streams ? At(12) : known.GetValueOrDefault(-2);
            var startxref = firstStartXref == "0" ? "0" : D10(firstXref);

            Text("%PDF-1.7\n%\xE2\xE3\xCF\xD3\n");
            Obj(11, $"<< /Linearized 1 /L {D10(known.GetValueOrDefault(-1))} /H [{D10(At(hint))} {D10(known.GetValueOrDefault(-4) - At(hint))}] " +
                    $"/O {page} /E {D10(known.GetValueOrDefault(-5))} /N 1 /T {D10(mainXref)} >>");
            if (streams)
            {
                Stream(12, $"/Type /XRef /Size {size} /Index [11 6] /W [1 3 1] /Root {catalogue} 0 R {Id} /Prev {D10(mainXref)}",
                    Rows((1, At(11), 0), (1, At(12), 0), (1, At(13), 0), (1, At(14), 0), (1, At(15), 0), (1, At(16), 0)));
            }
            else
            {
                offsets[-2] = output.Position;
                Text("xref\n11 5\n" + string.Concat(Enumerable.Range(11, 5).Select(n => D10(At(n)) + " 00000 n \n")));
                Text($"trailer\n<< /Size {size} /Root {catalogue} 0 R {Id} /Prev {D10(mainXref)} >>\n");
            }
            Text($"startxref\n{startxref}\n%%EOF\n");
            Obj(catalogue, $"<< /Type /Catalog /Pages 1 0 R{names} >>");
            Obj(page, $"<< /Type /Page /Parent 1 0 R /MediaBox [0 0 595 842] /Contents {content} 0 R /Resources << >> >>");
            Stream(content, "", "0 0 1 rg 10 10 20 20 re f"u8.ToArray());
            Stream(hint, "/S 0", [0, 0, 0, 1, 0, 0, 0, 7, 0, 0, 0, 0, 0, 0, 0, 0]);
            offsets[-4] = output.Position;
            offsets[-5] = output.Position;

            const string Pages = "<< /Type /Pages /Kids [{0} 0 R] /Count 1 >>";
            const string Spec = "<< /Type /Filespec /F (factur-x.xml) /UF (factur-x.xml) /AFRelationship /Alternative /EF << /F 3 0 R /UF 3 0 R >> >>";
            var xml = Encoding.UTF8.GetBytes(InvoiceKindTests.Cii("urn:cen.eu:en16931:2017"));
            var xmp = Encoding.UTF8.GetBytes(InvoiceLocatorTests.Xmp());
            if (!streams)
            {
                Obj(1, string.Format(CultureInfo.InvariantCulture, Pages, page));
                if (invoice)
                {
                    Obj(2, Spec);
                    Stream(3, "/Type /EmbeddedFile /Subtype /text#2Fxml", xml);
                    Stream(4, "/Type /Metadata /Subtype /XML", xmp);
                }
                var last = invoice ? 4 : 1;
                offsets[-3] = output.Position;
                Text($"xref\n0 {last + 1}\n0000000000 65535 f \n" + string.Concat(Enumerable.Range(1, last).Select(n => D10(At(n)) + " 00000 n \n")));
                Text($"trailer\n<< /Size {size} >>\nstartxref\n{D10(firstXref)}\n%%EOF\n");
            }
            else
            {
                if (invoice)
                {
                    Stream(3, "/Type /EmbeddedFile /Subtype /text#2Fxml", xml);
                    Stream(4, "/Type /Metadata /Subtype /XML", xmp);
                }
                // the page tree (1) and, with the invoice, its file specification (2) in an object stream
                string[] bodies = invoice ? [string.Format(CultureInfo.InvariantCulture, Pages, page), Spec] : [string.Format(CultureInfo.InvariantCulture, Pages, page)];
                var header = new StringBuilder();
                var body = new StringBuilder();
                for (var i = 0; i < bodies.Length; i++)
                {
                    header.Append(CultureInfo.InvariantCulture, $"{i + 1} {body.Length} ");
                    body.Append(bodies[i]).Append(' ');
                }
                Stream(5, $"/Type /ObjStm /N {bodies.Length} /First {header.Length}", Encoding.Latin1.GetBytes(header.ToString() + body));
                offsets[6] = output.Position;
                Stream(6, $"/Type /XRef /Size {size} /Index [0 7] /W [1 3 1]",
                    Rows((0, 0, 255), (2, 5, 0), invoice ? ((byte)2, 5L, 1) : ((byte)0, 0L, 0), invoice ? ((byte)1, At(3), 0) : ((byte)0, 0L, 0),
                        invoice ? ((byte)1, At(4), 0) : ((byte)0, 0L, 0), (1, At(5), 0), (1, At(6), 0)));
                Text($"startxref\n{D10(firstXref)}\n%%EOF\n");
            }
            offsets[-1] = output.Position;
            return (output.ToArray(), offsets);
        }
    }

    /// <summary>The findings of the check of the e-invoice for a file as it is opened.</summary>
    private static IReadOnlyList<InvoiceFinding> D2Findings(byte[] file)
    {
        using var doc = PdfDocument.Open(file);
        Assert.False(doc.WasRepaired);
        Assert.Equal(1, doc.PageCount);
        var location = InvoiceLocator.Locate(doc);
        Assert.Equal("factur-x.xml", location.File?.DisplayName);
        return location.Findings;
    }

    /// <summary>
    /// ISO 32000-2, F.3.4, sentences 13 and 14 (Fall): the first-page trailer may end with startxref, an integer and %%EOF, as an ordinary
    /// trailer does, and that information is ignored. A linearized file with the invoice XML in its main part (an attachment of the
    /// catalogue's name tree), never updated, whose first-page trailer is followed by startxref and %%EOF — once with 0, once with the offset
    /// of the first-page cross-references, each with tables and with cross-reference and object streams — is one saved state, not two.
    /// ERWARTUNG VORGEGEBEN: no finding of the kind LaterRevision and none of the kind OutsideSignature.
    /// </summary>
    [Theory]
    [InlineData("0", false)]
    [InlineData("Versatz", false)]
    [InlineData("0", true)]
    [InlineData("Versatz", true)]
    public void D2_LinearizedWithInvoice_FirstPageTrailerEndsWithStartxref_NoLaterRevision(string firstStartXref, bool streams)
    {
        var findings = D2Findings(D2Linearized(invoice: true, firstStartXref, streams));
        Assert.DoesNotContain(findings, f => f.Kind is InvoiceFindingKind.LaterRevision or InvoiceFindingKind.OutsideSignature);
    }

    /// <summary>A name object.</summary>
    private static PdfName D2Name(string name) => PdfName.Get(name);

    /// <summary>A dictionary of the entries given.</summary>
    private static PdfDictionary D2Dict(params (string Key, PdfObject Value)[] entries)
    {
        var dict = new PdfDictionary();
        foreach (var (key, value) in entries) dict.Set(PdfName.Get(key), value);
        return dict;
    }

    /// <summary>
    /// ISO 32000-2, F.3.4, sentences 13 and 14 (Gegenfall): the same linearized file without the invoice XML, and an incremental update that
    /// attaches it (the XML, its file specification and the XMP added, the catalogue replaced by one that names them). ERWARTUNG
    /// VORGEGEBEN: exactly one note of the kind LaterRevision, which speaks of two saved states (revision 2 of 2) — the part up to the
    /// end-of-file marker behind the first-page trailer is no saved state of its own, and its end-of-file marker does not count in the
    /// numbering either (docs/FEHLERGEDAECHTNIS.md, No. 1395).
    /// </summary>
    [Theory]
    [InlineData("0", false)]
    [InlineData("Versatz", false)]
    [InlineData("0", true)]
    [InlineData("Versatz", true)]
    public void D2_LinearizedWithoutInvoice_InvoiceAppendedInAnUpdate_LaterRevisionTwoOfTwo(string firstStartXref, bool streams)
    {
        var file = D2Linearized(invoice: false, firstStartXref, streams);
        byte[] updated;
        using (var doc = PdfDocument.Open(file))
        {
            Assert.False(doc.WasRepaired);
            var update = new IncrementalUpdate(doc);
            var xml = update.Add(new PdfStream(D2Dict(("Type", D2Name("EmbeddedFile")), ("Subtype", D2Name("text/xml"))),
                Encoding.UTF8.GetBytes(InvoiceKindTests.Cii("urn:cen.eu:en16931:2017"))));
            var xmp = update.Add(new PdfStream(D2Dict(("Type", D2Name("Metadata")), ("Subtype", D2Name("XML"))), Encoding.UTF8.GetBytes(InvoiceLocatorTests.Xmp())));
            var name = new PdfString(Encoding.ASCII.GetBytes("factur-x.xml"));
            var spec = update.Add(D2Dict(("Type", D2Name("Filespec")), ("F", name), ("UF", name), ("AFRelationship", D2Name("Alternative")),
                ("EF", D2Dict(("F", xml), ("UF", xml)))));
            var root = (PdfReference)doc.Trailer.GetRaw(PdfName.Get("Root"))!;
            var pages = doc.Catalog!.GetRaw(PdfName.Get("Pages"))!;
            update.Replace(root.Id, D2Dict(("Type", D2Name("Catalog")), ("Pages", pages),
                ("Names", D2Dict(("EmbeddedFiles", D2Dict(("Names", new PdfArray([name, spec])))))), ("AF", new PdfArray([spec])), ("Metadata", xmp)));
            using var output = new MemoryStream();
            update.WriteTo(output);
            updated = output.ToArray();
        }

        var later = Assert.Single(D2Findings(updated), f => f.Kind == InvoiceFindingKind.LaterRevision);
        Assert.Equal(InvoiceFindingWeight.Note, later.Weight);
        Assert.Equal(Tr.T("Die Rechnungs-XML kam mit einer späteren Revision der Datei hinzu (Revision {0} von {1}); die Fassungen davor enthalten keine.", 2, 2),
            later.Text);
    }
}
