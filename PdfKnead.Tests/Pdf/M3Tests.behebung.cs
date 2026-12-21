using System.Diagnostics;
using System.Globalization;
using System.Text;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.IO;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Parsing;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M3: tests of the corrections that followed it and have no test among those written from the sentences of the
/// standard — limits against crafted files and the cases beside a corrected rule.
/// </summary>
public sealed partial class M3NormTests
{
    /// <summary>
    /// ISO 32000-2, I.2, sentence 12 (after the first error further ones need not be reported; S-B B64: every different message is shown
    /// once, up to a limit): a document on which far more different problems are noticed than <see cref="PdfLimits.MaxProblems"/> keeps
    /// that many, each once, and the list ends with one line saying that further ones are not shown; the time does not grow with the
    /// square of their number (docs/FEHLERGEDAECHTNIS.md, No. 1375).
    /// </summary>
    [Fact]
    public void Problems_FarMoreDifferentOnesThanTheLimit_KeptUpToTheLimit_LastLineSaysSo()
    {
        using var doc = PdfDocument.Open(TestPdf.Simple(1).Build());
        Assert.Empty(doc.Problems);
        var watch = Stopwatch.StartNew();
        for (var round = 0; round < 2; round++)
            for (var i = 0; i < 200_000; i++) doc.AddProblem("Probe " + i);
        watch.Stop();
        var problems = doc.Problems;
        Assert.Equal(PdfLimits.MaxProblems + 1, problems.Count);
        Assert.Equal(problems.Count, problems.Distinct().Count());
        Assert.Equal("Probe 0", problems[0]);
        Assert.DoesNotContain("Probe", problems[^1]);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed.TotalSeconds:0.0} s für 400 000 Meldungen");
    }

    /// <summary>
    /// ISO 32000-2, I.2, sentence 13 (some errors are always reported): a notice that must never go unreported — parts changed after
    /// encrypting, a violated integrity protection — is kept although the limit of the list is reached, once, before the closing line.
    /// </summary>
    [Fact]
    public void Problems_BeyondTheLimit_WhatMustAlwaysBeReportedIsStillKept()
    {
        using var doc = PdfDocument.Open(TestPdf.Simple(1).Build());
        for (var i = 0; i < PdfLimits.MaxProblems + 10; i++) doc.AddProblem("Probe " + i);
        doc.AddProblem("Immer", always: true);
        doc.AddProblem("Immer", always: true);
        var problems = doc.Problems;
        Assert.Equal(PdfLimits.MaxProblems + 2, problems.Count);
        Assert.Equal("Immer", problems[^2]);
        Assert.DoesNotContain("Probe", problems[^1]);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.8.2, Table 17 (/W): a field of nine bytes whose leading byte is not zero names a value no file can hold. The
    /// entry counts as free and the following entries are read at their place — nothing is read shifted
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1374).
    /// </summary>
    [Fact]
    public void XRefStream_AFieldOfNineBytesWithAValueBeyondAnyFile_ThatEntryIsFree_TheOthersAtTheirPlace()
    {
        var text = new StringBuilder(P2Head);
        var at = new Dictionary<int, long>();
        P2Object(text, at, 1, "<< /Type /Catalog /Pages 2 0 R /Probe 1 >>");
        P2Object(text, at, 2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /Probe 2 >>");
        P2Object(text, at, 3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Probe 3 >>");
        P2Object(text, at, 5, "<< /Probe 5 >>");
        at[4] = text.Length;
        int[] widths = [1, 9, 2];
        var rows = P2Rows(widths, P2RowsOf(at, 0, 5));
        // the row of object 5 is the last one: its offset field gets a leading byte that is not zero
        rows[^11] = 0x7F;
        var data = P2Flate(rows);
        text.Append(CultureInfo.InvariantCulture, $"4 0 obj\n<< /Type /XRef /Size 6 /Root 1 0 R /W [1 9 2] /Filter /FlateDecode /Length {data.Length} >>\nstream\n")
            .Append(data).Append(CultureInfo.InvariantCulture, $"\nendstream\nendobj\nstartxref\n{at[4]}\n%%EOF\n");
        using var source = PdfSource.FromBytes(P2Bytes(text));
        var entries = XRefReader.Read(source, 0).Entries;
        for (var n = 1; n <= 3; n++) Assert.Equal(new XRefEntry(XRefEntryType.InFile, at[n], 0), entries.GetValueOrDefault(n));
        Assert.NotEqual(XRefEntryType.InFile, entries.GetValueOrDefault(5).Type);
    }
    /// <summary>
    /// ISO 32000-2, 7.3.8.1 (a stream is an indirect object) with 7.5.6: an object handed to an incremental update that holds a
    /// stream as a direct value — in a dictionary, in an array inside it, in the dictionary of a stream — is refused when it is handed
    /// in. One that got the stream after it was handed in is refused when the update is written, before the first byte: the output
    /// stays empty (docs/FEHLERGEDAECHTNIS.md, No. 1380).
    /// </summary>
    [Fact]
    public void Update_ObjectHoldingAStreamAsADirectValue_RefusedBeforeTheFirstByte()
    {
        using var doc = PdfDocument.Open(TestPdf.Simple(1).Build());
        var direct = new PdfStream(new PdfDictionary(), "Hallo"u8.ToArray());
        var update = new IncrementalUpdate(doc);
        Assert.Throws<InvalidOperationException>(() => update.Add(TestPdf.Dict(("Daten", direct))));
        Assert.Throws<InvalidOperationException>(() => update.Add(TestPdf.Dict(("Liste", new PdfArray { PdfInteger.Of(1), direct }))));
        Assert.Throws<InvalidOperationException>(() => update.Add(new PdfStream(TestPdf.Dict(("Maske", direct)), "x"u8.ToArray())));
        Assert.Throws<InvalidOperationException>(() => update.Replace(new PdfObjectId(1, 0), TestPdf.Dict(("Daten", direct))));

        var later = new IncrementalUpdate(doc);
        var filled = new PdfDictionary();
        later.Add(filled);
        filled.Set(PdfName.Get("Daten"), direct);
        using var output = new MemoryStream();
        Assert.Throws<InvalidOperationException>(() => later.WriteTo(output));
        Assert.Equal(0, output.Length);
    }

    /// <summary>
    /// ISO 32000-2, 7.5.8.2 (entries such as /Metadata and /AF do not belong in the dictionary of a cross-reference stream): a foreign
    /// file whose cross-reference stream carries /Metadata, /AF and a key of another program gets an update. The new cross-reference
    /// stream carries the foreign key on, as 7.5.6 asks for the entries of the previous trailer, but neither /Metadata nor /AF
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1381).
    /// </summary>
    [Fact]
    public void Update_CrossReferenceStreamWithMetadataAndAf_NotCarriedIntoTheNewStream()
    {
        var text = new StringBuilder(P2Head);
        var at = new Dictionary<int, long>();
        P2Object(text, at, 1, "<< /Type /Catalog /Pages 2 0 R >>");
        P2Object(text, at, 2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        P2Object(text, at, 3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>");
        P2Object(text, at, 4, "<< /Type /Metadata /Subtype /XML /Length 4 >>\nstream\n<x/>\nendstream");
        P2Object(text, at, 5, "<< /Type /Filespec /F (a.txt) >>");
        P2XRefStream(text, at, 6, "/Size 7 /Root 1 0 R /W [1 4 2] /Metadata 4 0 R /AF [5 0 R] /XXXX_Probe 7", [1, 4, 2], own =>
        {
            at[6] = own;
            return P2RowsOf(at, 0, 6);
        });
        using var doc = PdfDocument.Open(P2Bytes(text));
        Assert.False(doc.WasRepaired);
        Assert.NotNull(doc.NewestTrailer!.GetRaw(PdfName.Metadata));
        var update = new IncrementalUpdate(doc);
        update.Add(TestPdf.Dict(("Probe", PdfInteger.Of(1))));
        using var output = new MemoryStream();
        update.WriteTo(output);

        using var after = PdfDocument.Open(output.ToArray());
        Assert.False(after.WasRepaired);
        Assert.True(after.NewestXRefIsStream);
        var newest = after.NewestTrailer!;
        Assert.Equal(7, newest.GetInteger(PdfName.Get("XXXX_Probe")));
        Assert.Null(newest.GetRaw(PdfName.Metadata));
        Assert.Null(newest.GetRaw(PdfName.Get("AF")));
    }

    /// <summary>
    /// ISO 32000-2, 7.5.2 (a file with binary data has the comment line behind its header) on the way of an update with strings and a
    /// cross-reference stream: a file of bytes below 128 only, without that line, whose newest section is a cross-reference stream
    /// written with /ASCIIHexDecode, gets an update with a string of bytes above 127 and a stream that already has a filter with
    /// parameters. The update holds no byte of 128 or more; the string and the data of the stream read as they were handed in.
    /// The same update to a file that has the comment line is written with the packed bytes as they are
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1378).
    /// </summary>
    [Fact]
    public void Update_ToAFileWithoutBinaryComment_StringsStreamsAndTheCrossReferenceStreamStayBelow128()
    {
        byte[] Updated(string head, out byte[] file)
        {
            var text = new StringBuilder(head);
            var at = new Dictionary<int, long>();
            P2Object(text, at, 1, "<< /Type /Catalog /Pages 2 0 R >>");
            P2Object(text, at, 2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
            P2Object(text, at, 3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>");
            at[4] = text.Length;
            var rows = Convert.ToHexString(P2Rows([1, 4, 2], P2RowsOf(at, 0, 4)));
            text.Append(CultureInfo.InvariantCulture, $"4 0 obj\n<< /Type /XRef /Size 5 /Root 1 0 R /W [1 4 2] /Filter /ASCIIHexDecode /Length {rows.Length + 1} >>\nstream\n{rows}>\nendstream\nendobj\nstartxref\n{at[4]}\n%%EOF\n");
            file = P2Bytes(text);
            using var doc = PdfDocument.Open(file);
            Assert.False(doc.WasRepaired);
            var update = new IncrementalUpdate(doc);
            var packed = new MemoryStream();
            using (var z = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
                z.Write(Enumerable.Range(0, 600).Select(i => (byte)(i * 7)).ToArray());
            var stream = new PdfStream(TestPdf.Dict(("Filter", TestPdf.N("FlateDecode")),
                ("DecodeParms", TestPdf.Dict(("Predictor", PdfInteger.Of(1))))), packed.ToArray());
            var data = update.Add(stream);
            update.Replace(new PdfObjectId(1, 0), TestPdf.Dict(("Type", TestPdf.N("Catalog")), ("Pages", TestPdf.Ref(2)),
                ("Probe", new PdfString([0x80, 0xFF, 0x41, 0x00])), ("Daten", data)));
            using var output = new MemoryStream();
            update.WriteTo(output);
            return output.ToArray();
        }

        var plain = Updated("%PDF-1.7\n", out var before);
        Assert.DoesNotContain(before, b => b >= 128);
        Assert.DoesNotContain(plain, b => b >= 128);
        using (var after = PdfDocument.Open(plain))
        {
            Assert.False(after.WasRepaired);
            Assert.True(after.NewestXRefIsStream);
            Assert.Equal(new byte[] { 0x80, 0xFF, 0x41, 0x00 }, after.Catalog!.GetString(PdfName.Get("Probe"))!.Bytes);
            var read = Assert.IsType<PdfStream>(after.Catalog.Get(PdfName.Get("Daten")));
            Assert.Equal(Enumerable.Range(0, 600).Select(i => (byte)(i * 7)).ToArray(), after.GetStreamData(read));
        }

        var marked = Updated(P2Head, out var withComment);
        Assert.Contains(withComment, b => b >= 128);
        Assert.DoesNotContain("ASCII85Decode", Encoding.Latin1.GetString(marked));
    }

    /// <summary>
    /// ISO 32000-2, 7.4.1, NOTE 1 with 7.6.2 on the way of an update to an encrypted file without the comment line of binary bytes:
    /// the stream the update adds is encrypted, so its data is binary whatever its filters. It is written without /ASCII85Decode and
    /// reads as it was handed in; a string of the update stays hexadecimal (docs/FEHLERGEDAECHTNIS.md, No. 1440).
    /// </summary>
    [Fact]
    public void Update_ToAnEncryptedFileWithoutBinaryComment_TheNewStreamReads()
    {
        var file = TestPdf.Simple(1).Build(cipher: Core.Pdf.Security.PdfCipher.Aes256, user: "", permissions: Core.Pdf.Security.PdfPermissions.All);
        var comment = Encoding.Latin1.GetString(file, 0, 32).IndexOf("\n%", StringComparison.Ordinal) + 2;
        for (var i = 0; i < 4; i++) file[comment + i] = (byte)'A';   // the line keeps its length, no offset moves
        var expected = Enumerable.Range(0, 600).Select(i => (byte)(i * 7)).ToArray();
        byte[] updated;
        using (var doc = PdfDocument.Open(file))
        {
            Assert.False(doc.WasRepaired);
            var update = new IncrementalUpdate(doc);
            var packed = new MemoryStream();
            using (var z = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
                z.Write(expected);
            var data = update.Add(new PdfStream(TestPdf.Dict(("Filter", TestPdf.N("FlateDecode"))), packed.ToArray()));
            var catalog = new PdfDictionary();
            foreach (var (key, entry) in doc.Catalog!.Entries) catalog.Set(key, entry);
            catalog.Set(PdfName.Get("Probe"), new PdfString([0x80, 0xFF, 0x41, 0x00]));
            catalog.Set(PdfName.Get("Daten"), data);
            update.Replace(((PdfReference)doc.Trailer.GetRaw(PdfName.Root)!).Id, catalog);
            using var output = new MemoryStream();
            update.WriteTo(output);
            updated = output.ToArray();
        }
        using (var after = PdfDocument.Open(updated))
        {
            Assert.True(after.IsEncrypted);
            Assert.False(after.WasRepaired);
            Assert.Equal(new byte[] { 0x80, 0xFF, 0x41, 0x00 }, after.Catalog!.GetString(PdfName.Get("Probe"))!.Bytes);
            Assert.Equal(expected, after.GetStreamData(Assert.IsType<PdfStream>(after.Catalog.Get(PdfName.Get("Daten")))));
        }
        Assert.DoesNotContain("ASCII85Decode", Encoding.Latin1.GetString(updated, file.Length, updated.Length - file.Length));
    }

    // ------------------------------------------------------------ 7.5.7: the catalogue and the object streams

    /// <summary>
    /// ISO 32000-2, 7.5.7 (as corrected: with the catalogue in an object stream a reader reaches the version, the extensions and the
    /// metadata only after unpacking it, which speaks against putting it there): a document of three pages saved with object streams and
    /// without encryption has compressed objects, but its catalogue stands outside every object stream — an entry of type 1 — and the
    /// file opens with its pages (docs/FEHLERGEDAECHTNIS.md, No. 1383).
    /// </summary>
    [Theory]
    [InlineData("1.7")]
    [InlineData("2.0")]
    public void Writer_ObjectStreamsWithoutEncryption_TheCatalogueStandsOutsideThem(string version)
    {
        using var doc = PdfDocument.Open(TestPdf.Simple(3).Build());
        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { Version = version, ObjectStreams = true });
        var written = output.ToArray();

        using var saved = PdfDocument.Open(written);
        Assert.False(saved.WasRepaired);
        Assert.Equal(3, saved.PageCount);
        using var source = PdfSource.FromBytes(written);
        var entries = XRefReader.Read(source, 0).Entries;
        Assert.Contains(entries.Values, e => e.Type == XRefEntryType.Compressed);
        var root = Assert.IsType<PdfReference>(saved.NewestTrailer!.GetRaw(PdfName.Root));
        Assert.Equal(XRefEntryType.InFile, entries[root.Id.Number].Type);
    }

    // ------------------------------------------------------------ 7.5.5: entries of other programs in the trailer

    /// <summary>A file of one page whose trailer carries <paramref name="trailerExtra"/>; object 4 is a stream with the text „Quelle“.</summary>
    private static byte[] BehebungFileWithTrailer(string trailerExtra) => TestFiles.Build(new Dictionary<int, object>
    {
        [1] = "<</Type/Catalog/Pages 2 0 R>>",
        [2] = "<</Type/Pages/Kids[3 0 R]/Count 1>>",
        [3] = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>",
        [4] = ("", "Quelle"),
    }, trailerExtra);

    /// <summary>
    /// ISO 32000-2, 7.5.5 (second-class names in the trailer) with the rule PDF-Knead has for the data of other programs: entries of
    /// another program in the trailer are kept on saving like /PieceInfo in the catalogue — and go where that data goes: with
    /// „Bereinigen → Daten anderer Programme“, where a redaction is applied and in a part of the document saved on its own. The search of what a file hides names
    /// them, so that the question before signing lists them (docs/FEHLERGEDAECHTNIS.md, No. 1385).
    /// </summary>
    [Fact]
    public void Save_ForeignTrailerEntries_GoWhereTheDataOfOtherProgramsGoes_AndAreNamedByTheSearch()
    {
        var probe = PdfName.Get("XXXX_Probe");
        using var doc = PdfDocument.Open(BehebungFileWithTrailer("/XXXX_Probe[/Entwurf 4 0 R]"));
        Assert.Contains(DocumentCleanup.Inspect(doc, PageItem.From(doc)), f => f.Item == CleanupItems.PrivateData && f.Count == 1);

        PdfDocument Saved(PdfSaveOptions options)
        {
            var output = new MemoryStream();
            // with a redaction mark where redactions are applied
            var pages = options.ApplyRedactions
                ? [PageItem.From(doc)[0].WithElements([new RedactionElement { Rect = new PdfRectangle(60, 50, 120, 100) }])]
                : PageItem.From(doc);
            PdfWriter.Write(doc, pages, output, options);
            return PdfDocument.Open(output.ToArray());
        }

        using (var kept = Saved(new PdfSaveOptions()))
        {
            Assert.True(kept.Trailer.ContainsKey(probe));
            Assert.Contains(DocumentCleanup.Inspect(kept, PageItem.From(kept)), f => f.Item == CleanupItems.PrivateData);
        }
        // kept as well in another version and in an archive copy, which stays one (the data of other programs is allowed there)
        using (var other = Saved(new PdfSaveOptions { Version = "2.0" })) Assert.True(other.Trailer.ContainsKey(probe));
        using (var archive = PdfDocument.Open(PdfAExport.Write(doc, PageItem.From(doc), PdfAConformance.A2b).Bytes))
        {
            Assert.True(archive.Trailer.ContainsKey(probe));
            Assert.Empty(PdfACheck.Check(archive, PdfAConformance.A2b));
        }
        foreach (var options in new[] { new PdfSaveOptions { Cleanup = CleanupItems.PrivateData }, new PdfSaveOptions { PartOfDocument = true }, new PdfSaveOptions { ApplyRedactions = true } })
        {
            using var without = Saved(options);
            Assert.False(without.Trailer.ContainsKey(probe));
            // the stream the entry named is not written either
            Assert.DoesNotContain(without.ObjectNumbers, n => without.GetObject(n) is PdfStream s && Encoding.Latin1.GetString(without.GetStreamData(s)) == "Quelle");
            Assert.DoesNotContain(DocumentCleanup.Inspect(without, PageItem.From(without)), f => f.Item == CleanupItems.PrivateData);
        }
    }

    /// <summary>
    /// ISO 32000-2, 7.5.5 and 7.5.8.2: what a trailer holds of the previous state of the file is no entry of another program — a
    /// checksum of that state and the MAC of its revision are not passed on by the main writer either —, and /Metadata and /AF, foreign
    /// entries in a classic trailer, are left out where the copy has a cross-reference stream, whose dictionary they would describe
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1385 and 1381).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_TrailerEntriesOfThePreviousState_NotPassedOn_MetadataOnlyIntoAClassicTrailer(bool crossReferenceStream)
    {
        using var doc = PdfDocument.Open(BehebungFileWithTrailer("/DocChecksum/ABCDEF/Metadata 4 0 R/XXXX_Probe(bleibt)"));
        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { ObjectStreams = crossReferenceStream });

        using var saved = PdfDocument.Open(output.ToArray());
        Assert.False(saved.WasRepaired);
        Assert.Equal(crossReferenceStream, saved.NewestXRefIsStream);
        Assert.Equal("bleibt", saved.Trailer.GetString(PdfName.Get("XXXX_Probe"))?.ToText());
        Assert.False(saved.Trailer.ContainsKey(PdfName.Get("DocChecksum")));
        Assert.Equal(!crossReferenceStream, saved.Trailer.Get(PdfName.Get("Metadata")) is PdfStream);
    }

    // ------------------------------------------------------------ media types of embedded files

    /// <summary>
    /// RFC 2045, 5.1 and RFC 2046, 1: a media type is a type, „/“ and a subtype — tokens of US-ASCII characters, compared without regard
    /// to case —, and parameters may follow behind „;“. Read from the /Subtype of an embedded file (ISO 32000-2, 7.11.4.1, Table 44):
    /// type and subtype in lower case without the parameters; a character outside US-ASCII or a separator makes the value no media type
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1386).
    /// </summary>
    [Theory]
    [InlineData("text/xml", "text/xml")]
    [InlineData("Text/XML; charset=UTF-8", "text/xml")]
    [InlineData("application/json;x-unbekannt=ja", "application/json")]
    [InlineData("a!b/c#$&^", "a!b/c#$&^")]
    [InlineData("application/vnd.oasis.opendocument.spreadsheet", "application/vnd.oasis.opendocument.spreadsheet")]
    [InlineData("täxt/plain", null)]
    [InlineData("text", null)]
    [InlineData("text/", null)]
    [InlineData("/plain", null)]
    [InlineData("text/pl ain", null)]
    [InlineData("text/plain/more", null)]
    [InlineData("", null)]
    public void MediaType_TypeAndSubtype_WithoutParameters_OnlyTokensOfAscii(string value, string? expected) =>
        Assert.Equal(expected, MediaType.TypeAndSubtype(value));

    /// <summary>
    /// What data shows by itself (RFC 2046, 4.1: marked-up text is a subtype of text; XML 1.0, Annex F: the encodings told by the first
    /// bytes): an XML declaration at the start — UTF-8 or UTF-16, with a byte order mark or without — names an XML document, the header
    /// of a PDF file within the bytes the reader searches a PDF file, anything else unknown data — also a text without a declaration and
    /// a processing instruction that only begins like one.
    /// </summary>
    [Fact]
    public void MediaType_OfContent_XmlByItsDeclaration_PdfAsTheReaderTakesIt_ElseUnknown()
    {
        const string Declaration = "<?xml version=\"1.0\"?><a/>";
        Assert.Equal(MediaType.Xml, MediaType.OfContent(Encoding.UTF8.GetBytes(Declaration)));
        Assert.Equal(MediaType.Xml, MediaType.OfContent([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(Declaration)]));
        Assert.Equal(MediaType.Xml, MediaType.OfContent([0xFF, 0xFE, .. Encoding.Unicode.GetBytes(Declaration)]));
        Assert.Equal(MediaType.Xml, MediaType.OfContent([0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(Declaration)]));
        Assert.Equal(MediaType.Xml, MediaType.OfContent(Encoding.Unicode.GetBytes(Declaration)));
        Assert.Equal(MediaType.Xml, MediaType.OfContent(Encoding.BigEndianUnicode.GetBytes(Declaration)));
        // an XML document that mentions the marker of a PDF file stays an XML document
        Assert.Equal(MediaType.Xml, MediaType.OfContent(Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><a>%PDF-1.7</a>")));

        Assert.Equal(MediaType.Pdf, MediaType.OfContent("%PDF-1.7\n"u8));
        Assert.Equal(MediaType.Pdf, MediaType.OfContent([.. new byte[1000], .. "%PDF-1.7\n"u8]));
        Assert.Equal(MediaType.Unknown, MediaType.OfContent([.. new byte[PdfHeader.SearchLength], .. "%PDF-1.7\n"u8]));

        Assert.Equal(MediaType.Unknown, MediaType.OfContent("<a/>"u8));
        Assert.Equal(MediaType.Unknown, MediaType.OfContent("<?xml-stylesheet href=\"a\"?>"u8));
        Assert.Equal(MediaType.Unknown, MediaType.OfContent("<?xml"u8));
        Assert.Equal(MediaType.Unknown, MediaType.OfContent("Rechnungsdaten"u8));
        Assert.Equal(MediaType.Unknown, MediaType.OfContent([]));
    }

    /// <summary>
    /// ISO 32000-2, 7.5.2 with S-A A03 (the header within the first 1 024 bytes): an attached PDF file with ten bytes before its header is
    /// one file to every part of the program — the search before a redaction opens it and searches its pages, and saved as PDF 2.0 the
    /// file is named application/pdf (docs/FEHLERGEDAECHTNIS.md, No. 1386).
    /// </summary>
    [Fact]
    public void AttachedPdfWithBytesBeforeItsHeader_SearchedAsAPdf_AndNamedOne()
    {
        byte[] attached = [.. "0123456789"u8, .. TestPdf.Simple(1).Build()];
        // read as a PDF file: its pages are searched and hold nothing of the kind — data of an unknown kind could not be searched
        Assert.Equal(AttachmentSearch.NoHit, AttachmentText.Search(attached, text => text?.Contains("kommt nicht vor", StringComparison.Ordinal) == true));
        Assert.Equal(MediaType.Pdf, MediaType.ForEmbeddedFile(null, attached));

        using var doc = PdfDocument.Open(P6File("", Encoding.Latin1.GetString(attached), "anlage.pdf"));
        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, new PdfSaveOptions { Version = "2.0" });
        using var copy = PdfDocument.Open(output.ToArray());
        Assert.Equal(MediaType.Pdf, P6Embedded(copy).Dictionary.GetName(PdfName.Subtype)?.Value);
    }

    /// <summary>
    /// ISO 32000-2, 7.3.4.2 (a literal string ends at its balanced closing parenthesis) and 7.5.3 (an indirect object ends with endobj, the
    /// next one follows): a crafted file whose many objects each open a literal string that is never closed. Each object is read at most up
    /// to where the next object begins — with a valid cross-reference table, when the table is rebuilt (the same number again and again, or
    /// a new number each time), and for the trailer dictionaries the rebuild looks for —, so opening the file and reading every object takes
    /// time in proportion to the file, not to its square: four times the objects take less than eight times as long. The catalogue before
    /// them and the page tree stay readable (docs/FEHLERGEDAECHTNIS.md, No. 1401).
    /// </summary>
    [Theory]
    [Trait(TestKind.Name, TestKind.Time)]
    [InlineData("tabelle")]
    [InlineData("gleich")]
    [InlineData("verschieden")]
    [InlineData("trailer")]
    public void Reader_ManyObjectsWithALiteralStringNeverClosed_EachReadUpToTheNextObject_InLinearTime(string kind)
    {
        ReadEveryObject(kind, 500);   // the code paths compiled before the clock runs
        // the fastest of three runs each: one pause of the machine (a collection, a test running beside) is no growth
        // (docs/FEHLERGEDAECHTNIS.md, Nos. 1441 and 1493)
        var small = Enumerable.Range(0, 3).Min(_ => ReadEveryObject(kind, 4_000));
        var large = Enumerable.Range(0, 3).Min(_ => ReadEveryObject(kind, 16_000));
        Assert.True(large < 8 * small + TimeSpan.FromMilliseconds(200), $"{kind}: 4 000 Objekte {small.TotalMilliseconds:0} ms, 16 000 {large.TotalMilliseconds:0} ms");
    }

    // a file with the page tree and then count objects (or trailers) that open a literal string and never close it; opened and every object
    // read, the time it took
    private static TimeSpan ReadEveryObject(string kind, int count)
    {
        var text = new StringBuilder("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n");
        var offsets = new SortedDictionary<int, long>();
        void Obj(int number, string body)
        {
            offsets[number] = text.Length;
            text.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n{body}\nendobj\n");
        }
        Obj(1, "<< /Type /Catalog /Pages 2 0 R >>");
        Obj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Obj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>");
        for (var i = 0; i < count; i++)
        {
            if (kind == "trailer") text.Append("trailer\n<< /Size 4 /Info (offen >>\n");
            else Obj(kind == "gleich" ? 4 : 4 + i, "<< /Wert (offen >>");
        }
        if (kind == "tabelle")
        {
            var xref = text.Length;
            text.Append(CultureInfo.InvariantCulture, $"xref\n0 {count + 4}\n0000000000 65535 f \n");
            foreach (var (_, at) in offsets) text.Append(CultureInfo.InvariantCulture, $"{at:D10} 00000 n \n");
            text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {count + 4} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        }
        else text.Append("%%EOF\n");
        var file = Encoding.Latin1.GetBytes(text.ToString());

        var watch = Stopwatch.StartNew();
        using var doc = PdfDocument.Open(file);
        Assert.Equal(kind != "tabelle", doc.WasRepaired);
        Assert.Equal(1, doc.PageCount);
        for (var n = 1; n <= doc.HighestObjectNumber; n++)
        {
            try
            {
                doc.GetObject(n);
            }
            catch (PdfException)
            {
                // an object that cannot be read is no fault here; the time is
            }
        }
        return watch.Elapsed;
    }

    /// <summary>
    /// ISO 32000-2, 7.5.3 (an indirect object ends with endobj, the next one follows) and 7.3.8.1 (the data of a stream end where /Length
    /// says, „endstream“ follows): a text like an object head inside an object is no object, and the object around it is read whole — the
    /// data of an embedded file stored without filter that is itself a PDF, a literal string of the catalogue that names „5 0 obj“, a trailer
    /// whose string holds the word „trailer“; in a rebuilt file, where the search for objects finds the head inside, and over a table whose
    /// damaged entry points at it (docs/FEHLERGEDAECHTNIS.md, No. 1403).
    /// </summary>
    [Theory]
    [InlineData("strom")]
    [InlineData("zeichenkette")]
    [InlineData("tabelle")]
    [InlineData("trailer")]
    public void Reader_TextLikeAnObjectHeadInsideAnObject_TheObjectReadWhole(string kind)
    {
        const string inner = "%PDF-1.4\n7 0 obj\n<< /Type /Innen >>\nendobj\ntrailer\n<< /Size 8 >>\n%%EOF\n";
        var text = new StringBuilder("%PDF-1.7\n%\xE2\xE3\xCF\xD3\n");
        var offsets = new SortedDictionary<int, long>();
        void Obj(int number, string body)
        {
            offsets[number] = text.Length;
            text.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n{body}\nendobj\n");
        }
        Obj(1, kind switch
        {
            "strom" => "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(a.pdf) 5 0 R] >> >> >>",
            "trailer" => "<< /Type /Catalog /Pages 2 0 R >>",
            _ => "<< /Type /Catalog /Lang (siehe 5 0 obj) /Pages 2 0 R >>",
        });
        Obj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Obj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>");
        if (kind == "strom")
        {
            Obj(4, $"<< /Type /EmbeddedFile /Length {inner.Length} >>\nstream\n{inner}\nendstream");
            Obj(5, "<< /Type /Filespec /F (a.pdf) /EF << /F 4 0 R >> >>");
        }
        else Obj(4, "<< /Title (Beispiel) >>");
        if (kind == "tabelle")
        {
            // entry 5 of the table points at the text inside the string of the catalogue
            var head = text.ToString().IndexOf("5 0 obj", StringComparison.Ordinal);
            var xref = text.Length;
            text.Append("xref\n0 6\n0000000000 65535 f \n");
            foreach (var (_, at) in offsets) text.Append(CultureInfo.InvariantCulture, $"{at:D10} 00000 n \n");
            text.Append(CultureInfo.InvariantCulture, $"{head:D10} 00000 n \n");
            text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 6 /Root 1 0 R /Info 4 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        }
        else text.Append(kind switch
        {
            "strom" => "trailer\n<< /Size 6 /Root 1 0 R >>\n%%EOF\n",
            "trailer" => "trailer\n<< /X (siehe trailer) /Root 1 0 R /Info 4 0 R >>\n%%EOF\n",
            _ => "trailer\n<< /Size 6 /Root 1 0 R /Info 4 0 R >>\n%%EOF\n",
        });
        var file = Encoding.Latin1.GetBytes(text.ToString());

        using var doc = PdfDocument.Open(file);
        Assert.Equal(kind != "tabelle", doc.WasRepaired);
        Assert.IsType<PdfReference>(doc.Catalog!.GetRaw(PdfName.Pages));
        Assert.Equal(1, doc.PageCount);
        if (kind == "strom")
        {
            var data = Assert.IsType<PdfStream>(doc.GetObject(4));
            Assert.Equal(inner, Encoding.Latin1.GetString(file, (int)data.DataOffset, (int)data.DataLength));
            return;
        }
        Assert.Equal("Beispiel", doc.Info.Title);
        if (kind != "trailer") Assert.Equal("siehe 5 0 obj", Encoding.Latin1.GetString(doc.Catalog.GetString(PdfName.Get("Lang"))!.Bytes));
    }

    /// <summary>
    /// ISO 32000-2, 7.5.5 (the trailer names the catalogue with /Root): when the /Root of the newest trailer of a damaged file is no
    /// catalogue, the rebuilt table takes the newest older trailer whose /Root is one — each object named there is read once. Thousands of
    /// trailers that name the same damaged object at the end of the file made it be read again for each of them; a file of 900 KB from the
    /// fuzz of attachments took 8 s (docs/FEHLERGEDAECHTNIS.md, No. 1404).
    /// </summary>
    [Fact]
    [Trait(TestKind.Name, TestKind.Time)]
    public void Reader_ManyTrailersNamingTheSameDamagedObject_EachObjectLookedAtOnce_InLinearTime()
    {
        OpenWithTrailers(500);   // the code paths compiled before the clock runs
        // the fastest of three runs each: one pause of the machine (a collection, a test running beside) is no growth
        // (docs/FEHLERGEDAECHTNIS.md, No. 1441)
        var small = Enumerable.Range(0, 3).Min(_ => OpenWithTrailers(4_000));
        var large = Enumerable.Range(0, 3).Min(_ => OpenWithTrailers(16_000));
        Assert.True(large < 8 * small + TimeSpan.FromMilliseconds(200), $"4 000 Trailer {small.TotalMilliseconds:0} ms, 16 000 {large.TotalMilliseconds:0} ms");
    }

    // the page tree with its catalogue 4 named by a trailer, then object 1 that opens a literal string and never closes it — the last object
    // of the file — and count trailers that name it; opened, the time it took
    private static TimeSpan OpenWithTrailers(int count)
    {
        var text = new StringBuilder("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n");
        text.Append("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        text.Append("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>\nendobj\n");
        text.Append("4 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        text.Append("trailer\n<< /Size 5 /Root 4 0 R >>\n");
        text.Append("1 0 obj\n<< /Wert (offen >>\nendobj\n");
        for (var i = 0; i < count; i++) text.Append("trailer\n<< /Size 5 /Root 1 0 R >>\n");
        text.Append("%%EOF\n");
        var file = Encoding.Latin1.GetBytes(text.ToString());

        var watch = Stopwatch.StartNew();
        using var doc = PdfDocument.Open(file);
        Assert.True(doc.WasRepaired);
        Assert.Equal(1, doc.PageCount);
        return watch.Elapsed;
    }
}
