using System.Text;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Security;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>Crypt filters of their own and /EFF (ISO 32000-2, 7.4.10 and 7.6.6; docs/FEHLERGEDAECHTNIS.md, No. 442).</summary>
public sealed class CryptFilterTests
{
    private static byte[] Save(PdfDocument doc, PdfSaveOptions options)
    {
        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, options);
        return output.ToArray();
    }

    private static List<PdfStream> Streams(PdfDocument doc)
    {
        var streams = new List<PdfStream>();
        for (var n = 1; n <= doc.HighestObjectNumber; n++)
        {
            try
            {
                if (doc.GetObject(n) is PdfStream stream) streams.Add(stream);
            }
            catch (PdfException)
            {
                // a free or unreadable entry
            }
        }
        return streams;
    }

    private static string Text(PdfDocument doc, PdfStream stream) => Encoding.Latin1.GetString(doc.DecodeStream(stream).Data);

    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(source)!); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "TestPDFs"))) return dir.FullName;
        return "";
    }

    /// <summary>
    /// The public test file with crypt filters of their own (V 4: /StmF AES-128, /StrF and the form and image RC4 by their own /Crypt
    /// filter, /EFF Identity, one attachment with a filter of its own): the form, the image and both attachments read as plain data, and
    /// they still do after saving — with the encryption kept (then without the RC4 filters of their own, S-B B46: FG 991), and without it (no
    /// /Crypt filter left then). Every stream was read with
    /// /StmF: the RC4 form came as garbage, the image empty, the unencrypted attachment as zero bytes, and saving destroyed it
    /// (docs/FEHLERGEDAECHTNIS.md, No. 442).
    /// </summary>
    [TestPdfsFact]
    public void CryptFilters_PdfJs_FormsImagesAndAttachmentsRead()
    {
        using var doc = PdfDocument.Open(Path.Combine(Root(), "TestPDFs", "pdfjs", "crypt_filters.pdf"));
        Assert.Equal("Embedded file: /EFF /Identity", Text(doc, (PdfStream)doc.GetObject(14)));
        Assert.StartsWith("% This comment", Text(doc, (PdfStream)doc.GetObject(6)));
        Assert.NotEmpty(doc.DecodeStream((PdfStream)doc.GetObject(10)).Data);
        var attachments = Streams(doc).Where(s => s.Dictionary.IsType(PdfName.Get("EmbeddedFile"))).Select(s => Text(doc, s)).Order().ToList();
        Assert.Equal(2, attachments.Count);
        Assert.All(attachments, a => Assert.True(a.All(c => c is >= ' ' and <= '~' or '\n' or '\r'), $"nicht lesbar: {a}"));

        foreach (var keep in new[] { true, false })
        {
            using var saved = PdfDocument.Open(Save(doc, new PdfSaveOptions { KeepEncryption = keep }));
            var files = Streams(saved).Where(s => s.Dictionary.IsType(PdfName.Get("EmbeddedFile"))).Select(s => Text(saved, s)).Order().ToList();
            Assert.Equal(attachments, files);
            if (!keep) Assert.DoesNotContain(Streams(saved), s => StreamFilters.Chain(s.Dictionary).Any(f => f.Name == "Crypt"));
            // ISO 32000-2, Table 14 (S-B B46, decided on 20.11.2026): no stream keeps a filter of its own with V2 or AESV2 — the RC4
            // form goes to the default filter of the document and still reads; the Identity filter of the attachments stays. The exception
            // (FG 991): the attachment with AES of its own keeps it, as /EFF is Identity — without it the copy would hold it unencrypted
            Assert.Contains(Streams(saved), s => Text(saved, s).StartsWith("% This comment", StringComparison.Ordinal));
            var keptOwn = 0;
            foreach (var s in Streams(saved))
                if (StreamFilters.Chain(s.Dictionary) is [("Crypt", var parms), ..] &&
                    saved.Security!.CipherNamed(parms?.GetName(PdfName.Name)) is PdfCipher.Rc4 or PdfCipher.Aes128)
                {
                    var file = s.Dictionary.IsType(PdfName.Get("EmbeddedFile"));
                    Assert.True(file && saved.Security.EmbeddedFileCipher == PdfCipher.None || !file && saved.Security.StreamCipher == PdfCipher.None,
                        $"eigener Kryptfilter {parms?.GetName(PdfName.Name)?.Value}");
                    keptOwn++;
                }
            Assert.Equal(keep ? 1 : 0, keptOwn);
        }
    }
    /// <summary>
    /// A one-page file whose only attachment („anlage.txt“ in the name tree) is encrypted with a password of its own, „Anhang“ (AES-128,
    /// /EFF with AuthEvent EFOpen; streams and strings Identity). <paramref name="line"/>: the text on the page, if any.
    /// </summary>
    internal static byte[] WithLockedAttachment(byte[] content, string? line = null)
    {
        var pdf = TestPdf.Simple(1);
        if (line is not null) pdf.Replace(4, TestPdf.FlateStream(Encoding.ASCII.GetBytes($"BT /F1 12 Tf 72 700 Td ({line}) Tj ET")));
        var file = pdf.Add(new PdfStream(TestPdf.Dict(("Type", TestPdf.N("EmbeddedFile"))), content));
        var spec = pdf.Add(TestPdf.Dict(("Type", TestPdf.N("Filespec")), ("F", new PdfString("anlage.txt"u8.ToArray())),
            ("EF", TestPdf.Dict(("F", TestPdf.Ref(file))))));
        ((PdfDictionary)pdf.Get(pdf.RootNumber)).Set(PdfName.Get("Names"),
            TestPdf.Dict(("EmbeddedFiles", TestPdf.Dict(("Names", new PdfArray([new PdfString("anlage.txt"u8.ToArray()), TestPdf.Ref(spec)]))))));
        return pdf.Build(cipher: Core.Pdf.Security.PdfCipher.Aes128, user: "Anhang", owner: "Anhang", attachmentsOnly: true);
    }

    /// <summary>
    /// Only the attachments encrypted with a password of their own (AES-128, /EFF with AuthEvent EFOpen; streams and strings Identity — as
    /// the public test file FRC_3.5_AuthEvent_EFOpen is built). The document opens without it and the attachment is locked; saving
    /// breaks off with the exception the program answers by asking for that password. A wrong one does not open it; with the right one the
    /// attachment reads, and the saved copy keeps it encrypted for the same password. Before, there was no way to give that password:
    /// saving broke off for good, and the search before redacting could only report the attachment as not searchable (design decision,
    /// 4.11.2026; docs/FEHLERGEDAECHTNIS.md, No. 459).
    /// </summary>
    [Fact]
    public void AttachmentsWithAPasswordOfTheirOwn_UnlockedWithIt_ReadAndCarriedOver()
    {
        var content = Encoding.ASCII.GetBytes("Anlage von Max Mustermann: Kontonummer 4711");
        using var doc = PdfDocument.Open(WithLockedAttachment(content));
        Assert.True(doc.Security!.AttachmentsLocked);
        var attachment = Assert.Single(Streams(doc), s => s.Dictionary.IsType(PdfName.Get("EmbeddedFile")));
        Assert.ThrowsAny<PdfException>(() => doc.DecodeStream(attachment));
        Assert.Throws<PdfAttachmentsLockedException>(() => Save(doc, new PdfSaveOptions()));

        Assert.Equal(PdfDocument.AttachmentUnlock.WrongPassword, doc.UnlockAttachments("falsch"));
        Assert.True(doc.Security!.AttachmentsLocked);
        Assert.Equal(PdfDocument.AttachmentUnlock.Opened, doc.UnlockAttachments("Anhang"));
        Assert.False(doc.Security!.AttachmentsLocked);
        Assert.Equal(content, doc.DecodeStream(attachment).Data);

        using var copy = PdfDocument.Open(Save(doc, new PdfSaveOptions()));
        Assert.True(copy.Security!.AttachmentsLocked);
        Assert.Equal(PdfDocument.AttachmentUnlock.Opened, copy.UnlockAttachments("Anhang"));
        var carried = Assert.Single(Streams(copy), s => s.Dictionary.IsType(PdfName.Get("EmbeddedFile")));
        Assert.Equal(content, copy.DecodeStream(carried).Data);
    }

    /// <summary>
    /// The public test file FRC_3.5_AuthEvent_EFOpen: the password „1“ matches the password check, but its attachment decrypts with no
    /// variant of the standard (the padding is never whole). Taken anyway, the garbage would be written anew and the attachment destroyed:
    /// it stays locked, and saving still breaks off (No. 459).
    /// </summary>
    [TestPdfsFact]
    public void AttachmentThatDoesNotDecryptWithTheRightPassword_StaysLocked()
    {
        using var doc = PdfDocument.Open(Path.Combine(Root(), "TestPDFs", "pdfium", "fx", "FRC_3.5_part1", "FRC_3.5_AuthEvent_EFOpen.pdf"));
        Assert.True(doc.Security!.AttachmentsLocked);
        Assert.Equal(PdfDocument.AttachmentUnlock.WrongPassword, doc.UnlockAttachments("2"));
        Assert.Equal(PdfDocument.AttachmentUnlock.NotDecryptable, doc.UnlockAttachments("1"));
        Assert.True(doc.Security!.AttachmentsLocked);
        Assert.Throws<PdfAttachmentsLockedException>(() => Save(doc, new PdfSaveOptions()));
    }

    /// <summary>
    /// S-B B46 (FG 991): a stream with an AES-128 filter of its own in a file whose default filter does not encrypt it (only the attachments are
    /// encrypted, /StmF Identity) keeps that filter when saved with the encryption kept — written without it, it would lie in the copy
    /// unencrypted. The stream: the page content, encrypted under the filter /StdCF of the attachments, read after unlocking them.
    /// </summary>
    [Fact]
    public void OwnFilter_WhereTheDefaultDoesNotEncrypt_KeptWhenSaved()
    {
        var pdf = TestPdf.Simple(1);
        var plain = "BT /F1 12 Tf 72 700 Td (geheim) Tj ET"u8.ToArray();
        byte[] firstId = [.. Enumerable.Range(1, 16).Select(i => (byte)(i * 7))];
        var (_, handler) = StandardSecurityHandler.Create(PdfCipher.Aes128, "Anhang", "Anhang", PdfPermissions.Print, firstId, true);
        var parms = TestPdf.Dict(("Type", TestPdf.N("CryptFilterDecodeParms")), ("Name", TestPdf.N("StdCF")));
        pdf.Replace(4, new PdfStream(TestPdf.Dict(("Filter", new PdfArray([TestPdf.N("Crypt")])), ("DecodeParms", new PdfArray([parms]))),
            handler.EncryptStream(new PdfObjectId(4, 0), plain)));
        using var doc = PdfDocument.Open(pdf.Build(cipher: PdfCipher.Aes128, user: "Anhang", owner: "Anhang", attachmentsOnly: true));
        Assert.Equal(PdfDocument.AttachmentUnlock.Opened, doc.UnlockAttachments("Anhang"));
        Assert.Equal(plain, doc.DecodeStream((PdfStream)doc.GetObject(4)).Data);

        using var copy = PdfDocument.Open(Save(doc, new PdfSaveOptions { KeepEncryption = true }));
        var content = (PdfStream)copy.Pages[0].Dictionary.Get(PdfName.Contents);
        Assert.Equal("Crypt", StreamFilters.Chain(content.Dictionary)[0].Name);
        Assert.False(copy.StoredStreamData(content).SequenceEqual(plain), "unverschlüsselt in der Kopie");
        Assert.Equal(PdfDocument.AttachmentUnlock.Opened, copy.UnlockAttachments("Anhang"));
        Assert.Equal(plain, copy.DecodeStream(content).Data);
    }
    /// <summary>
    /// A related file of an attachment (/RF of its file specification, a stream without /Type /EmbeddedFile) in a file that encrypts only its
    /// attachments: read with the method of the attachments after unlocking them, and saved with it — before, the writer took only /EF for
    /// an embedded file, wrote the related file with the default filter of the streams (Identity) and so in the clear, and the reader of
    /// the copy, decrypting it with /EFF, got garbage (ISO 32000-2, 7.6.6: /RF uses the filter of /EF; docs/FEHLERGEDAECHTNIS.md, No. 1100).
    /// </summary>
    [Fact]
    public void RelatedFileOfAnAttachment_EncryptedLikeTheAttachment_WhenSaved()
    {
        var plain = Encoding.ASCII.GetBytes("Zugehörige Datei: Gehaltsliste 2026");
        byte[] firstId = [.. Enumerable.Range(1, 16).Select(i => (byte)(i * 7))];
        var (_, handler) = StandardSecurityHandler.Create(PdfCipher.Aes128, "Anhang", "Anhang", PdfPermissions.Print, firstId, true);
        var pdf = TestPdf.Simple(1);
        var file = pdf.Add(new PdfStream(TestPdf.Dict(("Type", TestPdf.N("EmbeddedFile"))), "Anlage"u8.ToArray()));
        var related = pdf.Add(new PdfStream(new PdfDictionary(), []));
        pdf.Replace(related, new PdfStream(new PdfDictionary(), handler.EncryptStream(new PdfObjectId(related, 0), plain, PdfCipher.Aes128)));
        var spec = pdf.Add(TestPdf.Dict(("Type", TestPdf.N("Filespec")), ("F", new PdfString("anlage.txt"u8.ToArray())),
            ("EF", TestPdf.Dict(("F", TestPdf.Ref(file)))),
            ("RF", TestPdf.Dict(("F", new PdfArray([new PdfString("liste.txt"u8.ToArray()), TestPdf.Ref(related)]))))));
        ((PdfDictionary)pdf.Get(pdf.RootNumber)).Set(PdfName.Get("Names"),
            TestPdf.Dict(("EmbeddedFiles", TestPdf.Dict(("Names", new PdfArray([new PdfString("anlage.txt"u8.ToArray()), TestPdf.Ref(spec)]))))));
        using var doc = PdfDocument.Open(pdf.Build(cipher: PdfCipher.Aes128, user: "Anhang", owner: "Anhang", attachmentsOnly: true));
        Assert.Equal(PdfDocument.AttachmentUnlock.Opened, doc.UnlockAttachments("Anhang"));
        Assert.Equal(plain, doc.DecodeStream((PdfStream)doc.GetObject(related)).Data);

        using var copy = PdfDocument.Open(Save(doc, new PdfSaveOptions()));
        var rf = FindRelated(copy);
        Assert.False(copy.StoredStreamData(rf).IndexOf(plain) >= 0, "die zugehörige Datei steht unverschlüsselt in der Kopie");
        Assert.Equal(PdfDocument.AttachmentUnlock.Opened, copy.UnlockAttachments("Anhang"));
        Assert.Equal(plain, copy.DecodeStream(rf).Data);

        static PdfStream FindRelated(PdfDocument d)
        {
            var names = d.Catalog!.GetDictionary(PdfName.Get("Names"))!.GetDictionary(PdfName.Get("EmbeddedFiles"))!.GetArray(PdfName.Get("Names"))!;
            var specification = (PdfDictionary)names.Get(1);
            return (PdfStream)specification.GetDictionary(PdfName.Get("RF"))!.GetArray(PdfName.Get("F"))!.Get(1);
        }
    }

    /// <summary>
    /// A stream whose crypt filter of its own cannot be chosen — /CF lacks the name — in an RC4 file, which takes a key per object: read with
    /// /StmF. Where its bytes read whole with /StmF, the copy writes them under the default filter and the stream reads as before, with the
    /// encryption kept and without; where they do not, saving stops with a message instead of writing them decrypted with /StmF — before,
    /// the filter went and the garbage stood in the copy, the bytes lost (docs/FEHLERGEDAECHTNIS.md, No. 1460).
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void UnknownCryptFilter_ReadsWithTheDefaultOrSavingStops(bool readsWithTheDefault, bool keep)
    {
        var pdf = TestPdf.Simple(1);
        var plain = "0 0 1 rg 10 10 100 100 re f"u8.ToArray();
        var parms = TestPdf.Dict(("Type", TestPdf.N("CryptFilterDecodeParms")), ("Name", TestPdf.N("Fremd")));
        // under /StmF the bytes are Flate data, or what another filter left — no Flate data then
        var stored = readsWithTheDefault ? TestPdf.FlateStream(plain).RawData! : [.. Enumerable.Repeat((byte)0xA5, 64)];
        pdf.Replace(4, new PdfStream(TestPdf.Dict(("Filter", new PdfArray([TestPdf.N("Crypt"), TestPdf.N("FlateDecode")])),
            ("DecodeParms", new PdfArray([parms, PdfNull.Instance]))), stored));
        using var doc = PdfDocument.Open(pdf.Build(cipher: PdfCipher.Rc4));
        var content = (PdfStream)doc.GetObject(4);
        if (!readsWithTheDefault)
        {
            Assert.False(string.IsNullOrWhiteSpace(Assert.ThrowsAny<PdfException>(() => Save(doc, new PdfSaveOptions { KeepEncryption = keep })).Message));
            return;
        }
        Assert.Equal(plain, doc.DecodeStream(content).Data);
        using var copy = PdfDocument.Open(Save(doc, new PdfSaveOptions { KeepEncryption = keep }));
        var written = (PdfStream)copy.Pages[0].Dictionary.Get(PdfName.Contents);
        Assert.DoesNotContain(StreamFilters.Chain(written.Dictionary), f => f.Name == "Crypt");
        Assert.Equal(plain, copy.DecodeStream(written).Data);
        Assert.Equal(keep, copy.IsEncrypted);
    }

    /// <summary>
    /// /F with a filter name — the abbreviation of inline images in a stream dictionary, read as /Filter (S-A A181) — names no external file:
    /// in an encrypted file the stream's data are in the file and encrypted, and they are decrypted; the copy names the filter as /Filter,
    /// encrypted with the file. Before, /F of any kind counted as an external file, the stream was read without decrypting and came as
    /// garbage (ISO 32000-2, 7.3.8.2, Table 5; 7.6.2; docs/FEHLERGEDAECHTNIS.md, No. 1459).
    /// </summary>
    [Theory]
    [InlineData("FlateDecode", true)]
    [InlineData("Fl", true)]
    [InlineData("FlateDecode", false)]
    public void FilterNamedWithF_InAnEncryptedFile_DecryptedAndWrittenAsFilter(string name, bool keep)
    {
        var pdf = TestPdf.Simple(1);
        var plain = "0 1 0 rg 10 10 100 100 re f"u8.ToArray();
        pdf.Replace(4, new PdfStream(TestPdf.Dict(("F", TestPdf.N(name))), TestPdf.FlateStream(plain).RawData!));
        using var doc = PdfDocument.Open(pdf.Build(cipher: PdfCipher.Aes128));
        Assert.Equal(plain, doc.DecodeStream((PdfStream)doc.GetObject(4)).Data);

        using var copy = PdfDocument.Open(Save(doc, new PdfSaveOptions { KeepEncryption = keep }));
        var written = (PdfStream)copy.Pages[0].Dictionary.Get(PdfName.Contents);
        Assert.Null(written.Dictionary.GetRaw(PdfName.F));
        Assert.Equal("FlateDecode", written.Dictionary.GetName(PdfName.Filter)?.Value);
        Assert.Equal(plain, copy.DecodeStream(written).Data);
        if (keep) Assert.NotEqual(copy.GetRawStreamData(written), copy.StoredStreamData(written).ToArray());
    }

    /// <summary>
    /// An update of an encrypted file: a new stream whose contents are an external file (/F with a file specification) is not encrypted —
    /// its data are not part of the file (ISO 32000-2, 7.6.2) and a reader takes them as they stand; a stream with /F naming a filter is.
    /// Before, the update encrypted every stream, and the reader of the appended file got the encrypted bytes of the first one
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1459).
    /// </summary>
    [Fact]
    public void Update_StreamOfAnExternalFile_NotEncrypted_OneWithAFilterNamedWithF_Is()
    {
        using var doc = PdfDocument.Open(TestPdf.Simple(1).Build(cipher: PdfCipher.Aes256));
        var plain = "Daten im Strom"u8.ToArray();
        var update = new IncrementalUpdate(doc);
        var external = update.Add(new PdfStream(TestPdf.Dict(("F", new PdfString("daten.bin"u8.ToArray()))), plain));
        var flate = TestPdf.FlateStream(plain).RawData!;
        var named = update.Add(new PdfStream(TestPdf.Dict(("F", TestPdf.N("FlateDecode"))), flate));
        var catalog = IncrementalParts.Copy(doc.Catalog!);
        catalog.Set(PdfName.Get("Extra"), new PdfArray([external, named]));
        update.Replace(new PdfObjectId(1, 0), catalog);   // the catalogue of TestPdf.Simple
        using var output = new MemoryStream();
        update.WriteTo(output);

        using var appended = PdfDocument.Open(output.ToArray());
        var first = (PdfStream)appended.Resolve(external.Id);
        Assert.Equal(plain, appended.StoredStreamData(first).ToArray());
        var second = (PdfStream)appended.Resolve(named.Id);
        Assert.NotEqual(flate, appended.StoredStreamData(second).ToArray());
        Assert.Equal(plain, appended.DecodeStream(second).Data);
    }
}
