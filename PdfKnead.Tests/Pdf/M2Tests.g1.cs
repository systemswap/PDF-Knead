using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using PdfKnead.Core.Localization;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Security;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list g1: ISO 32000-2, 7.4.10 (the Crypt filter and its parameters, Table 14) — written from the sentences of the
/// standard. The files are written by hand: a crypt filter of their own („Eigen“) in /CF where a test needs one, each stream encrypted with
/// the method the file says for it.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    private static readonly byte[] G1Id = [.. Enumerable.Range(1, 16).Select(i => (byte)(i * 11))];

    /// <summary>A page content of about 140 bytes: a blue square, four times.</summary>
    private static readonly byte[] G1Plain = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("0.2 0.4 0.8 rg 20 20 160 160 re f\n", 4)));

    /// <summary>The stream's own crypt filter first, Flate behind it.</summary>
    private const string G1OwnChain = "/Filter [/Crypt /FlateDecode] /DecodeParms [<< /Type /CryptFilterDecodeParms /Name /Eigen >> null]";

    private static readonly PdfSaveOptions G1Compress = new() { Compression = CompressionSettings.For(CompressionPreset.Lossless) };

    private static byte[] G1Flate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true)) z.Write(data);
        return output.ToArray();
    }

    /// <summary>Adds the crypt filter „Eigen“ with the given method and key length to /CF.</summary>
    private static Action<PdfDictionary> G1OwnFilter(string method, int length) => encrypt =>
        encrypt.GetDictionary(PdfName.Get("CF"))!.Set(PdfName.Get("Eigen"),
            TestPdf.Dict(("Type", TestPdf.N("CryptFilter")), ("CFM", TestPdf.N(method)), ("Length", PdfInteger.Of(length))));

    /// <summary>Catalogue, page tree and page (objects 1 to 3); the texts are appended to the catalogue and the page.</summary>
    private static (string Body, byte[]? Data, PdfCipher StoredWith)[] G1Pages(string catalogue = "", string page = "") =>
    [
        ($"<< /Type /Catalog /Pages 2 0 R{catalogue} >>", null, PdfCipher.None),
        ("<< /Type /Pages /Kids [3 0 R] /Count 1 >>", null, PdfCipher.None),
        ($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200]{page} >>", null, PdfCipher.None),
    ];

    /// <summary>
    /// A file of the given objects (numbered from 1; object 1 the catalogue). An object with data is a stream — its body the entries of the
    /// dictionary without /Length, its data stored encrypted with the given method under the file's handler, or plain for
    /// <see cref="PdfCipher.None"/>. „$S(text)“ in a body stands for the text as a string, encrypted for its object. Without a cipher the file
    /// is not encrypted; with one, the handler of <see cref="StandardSecurityHandler.Create(PdfCipher, string, string, PdfPermissions, byte[], bool)"/>
    /// (no open password, owner password „Besitzer“, all permissions) encrypts it, <paramref name="patchEncrypt"/> changes /Encrypt first.
    /// </summary>
    private static byte[] G1File(PdfCipher cipher, Action<PdfDictionary>? patchEncrypt, string version,
        params (string Body, byte[]? Data, PdfCipher StoredWith)[] objects)
    {
        PdfDictionary? encrypt = null;
        StandardSecurityHandler? handler = null;
        if (cipher != PdfCipher.None)
        {
            (encrypt, handler) = StandardSecurityHandler.Create(cipher, "", "Besitzer", PdfPermissions.All, G1Id);
            patchEncrypt?.Invoke(encrypt);
        }
        var output = new MemoryStream();
        var offsets = new List<long>();
        void Write(string s) => output.Write(Encoding.Latin1.GetBytes(s));
        Write($"%PDF-{version}\n%\u00e2\u00e3\u00cf\u00d3\n");
        foreach (var (body, data, storedWith) in objects)
        {
            var id = new PdfObjectId(offsets.Count + 1, 0);
            var text = Regex.Replace(body, @"\$S\(([^)]*)\)", m =>
            {
                var bytes = Encoding.ASCII.GetBytes(m.Groups[1].Value);
                return "<" + Convert.ToHexString(handler is null ? bytes : handler.EncryptString(id, bytes)) + ">";
            });
            offsets.Add(output.Position);
            if (data is null)
            {
                Write($"{id.Number} 0 obj\n{text}\nendobj\n");
                continue;
            }
            var stored = storedWith == PdfCipher.None ? data : handler!.EncryptStream(id, data, storedWith);
            Write($"{id.Number} 0 obj\n<< {text} /Length {stored.Length} >>\nstream\n");
            output.Write(stored);
            Write("\nendstream\nendobj\n");
        }
        if (encrypt is not null)
        {
            offsets.Add(output.Position);
            Write($"{offsets.Count} 0 obj\n");
            PdfSerializer.Write(encrypt, output);
            Write("\nendobj\n");
        }
        var xref = output.Position;
        Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) Write($"{offset:D10} 00000 n \n");
        var fileId = "<" + Convert.ToHexString(G1Id) + ">";
        var encryptEntry = encrypt is null ? "" : $" /Encrypt {offsets.Count} 0 R";
        Write($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R{encryptEntry} /ID [{fileId} {fileId}] >>\nstartxref\n{xref}\n%%EOF\n");
        return output.ToArray();
    }

    /// <summary>A one-page file whose catalogue names the given streams in /Extra (objects 4 on).</summary>
    private static byte[] G1FileWithStreams(PdfCipher cipher, Action<PdfDictionary>? patchEncrypt, string version,
        params (string Body, byte[] Data, PdfCipher StoredWith)[] streams)
    {
        var extra = string.Join(" ", streams.Select((_, i) => $"{i + 4} 0 R"));
        return G1File(cipher, patchEncrypt, version, [.. G1Pages($" /Extra [{extra}]"), .. streams.Select(s => (s.Body, (byte[]?)s.Data, s.StoredWith))]);
    }

    private static PdfStream G1Extra(PdfDocument doc, int index) =>
        Assert.IsType<PdfStream>(doc.Catalog!.GetArray(PdfName.Get("Extra"))!.Get(index));

    private static byte[] G1Save(PdfDocument doc, PdfSaveOptions options)
    {
        using var output = new MemoryStream();
        PdfWriter.Write(doc, PageItem.From(doc), output, options);
        return output.ToArray();
    }

    private static List<string> G1Names(PdfStream stream) => [.. StreamFilters.Chain(stream.Dictionary).Select(f => f.Name)];

    // ------------------------------------------------------------ sentences 1–3: a filter of its own, applied first

    /// <summary>
    /// ISO 32000-2, 7.4.10, sentences 1–3 (side Schreiben, and Geltung Anhängen und Signieren), sentences 4 and 5T–11T (Geltung Anhängen und
    /// Signieren) and sentences 15 and 16 (Geltung Anhängen und Signieren): the Crypt filter applies the crypt filter its /Name selects, as
    /// the first filter of the chain, so a reader decrypts with it before it decodes. A field's appearance in an AES-256 file carries a filter
    /// of its own (AESV3); the file is saved with its encryption kept, and an update appends the appearance from that copy — the way the
    /// appended changes of a filled-in field take — to the original file. The appearance read from the appended file is the same as before.
    /// </summary>
    [Fact]
    public void G1_Append_AppearanceWithAnOwnCryptFilter_ReadsAsBefore()
    {
        var file = G1File(PdfCipher.Aes256, G1OwnFilter("AESV3", 32), "1.7",
        [
            .. G1Pages(page: " /Annots [4 0 R]"),
            ("<< /Type /Annot /Subtype /Widget /FT /Btn /Rect [20 20 120 50] /P 3 0 R /AP << /N 5 0 R >> >>", null, PdfCipher.None),
            ($"/Type /XObject /Subtype /Form /BBox [0 0 100 30] {G1OwnChain}", G1Flate(G1Plain), PdfCipher.Aes256),
        ]);
        using var doc = PdfDocument.Open(file);
        Assert.Equal(G1Plain, doc.DecodeStream(Assert.IsType<PdfStream>(doc.GetObject(5))).Data);

        using var rewritten = PdfDocument.Open(G1Save(doc, new PdfSaveOptions()));
        var widget = Assert.IsType<PdfDictionary>(rewritten.Pages[0].Dictionary.GetArray(PdfName.Get("Annots"))!.Get(0));
        var look = Assert.IsType<PdfReference>(widget.GetDictionary(PdfName.Get("AP"))!.GetRaw(PdfName.Get("N")));
        var lookStream = Assert.IsType<PdfStream>(rewritten.Resolve(look.Id));
        Assert.Equal("Crypt", G1Names(lookStream)[0]);
        Assert.Equal(G1Plain, rewritten.DecodeStream(lookStream).Data);

        var update = new IncrementalUpdate(doc);
        var grafted = Assert.IsType<PdfReference>(IncrementalParts.Graft(rewritten, update, look, new Dictionary<PdfObjectId, PdfReference>()));
        var changed = IncrementalParts.Copy(Assert.IsType<PdfDictionary>(doc.GetObject(4)));
        changed.Set(PdfName.Get("AP"), TestPdf.Dict(("N", grafted)));
        update.Replace(new PdfObjectId(4, 0), changed);
        using var output = new MemoryStream();
        update.WriteTo(output);

        using var appended = PdfDocument.Open(output.ToArray());
        var read = appended.DecodeStream(Assert.IsType<PdfStream>(appended.Resolve(grafted.Id)));
        Assert.Equal(G1Plain, read.Data);
        Assert.False(read.Truncated);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.10, sentences 1–3 (side Schreiben, and Geltung Komprimieren), sentences 4 and 5T–11T (Geltung Komprimieren) and
    /// sentences 15 and 16 (side Schreiben, Gegenfall, and Geltung Komprimieren): a stream with a crypt filter of its own keeps it where the
    /// encryption is kept; with AESV3 the key is the file key as it is, no key per object. An AES-256 file with a stream under its own filter
    /// (AESV3), saved with the encryption kept, without and with compression: the chain is still Crypt (/Name Eigen) and Flate, the data
    /// under the encryption are those of the source, the stored bytes are encrypted and decrypt with the file key under any object number,
    /// and the stream reads as before.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void G1_KeptEncryption_OwnAesv3Filter_StaysAndIsEncryptedWithTheFileKey(bool compress)
    {
        var flate = G1Flate(G1Plain);
        using var doc = PdfDocument.Open(G1FileWithStreams(PdfCipher.Aes256, G1OwnFilter("AESV3", 32), "1.7", (G1OwnChain, flate, PdfCipher.Aes256)));
        Assert.Equal(G1Plain, doc.DecodeStream(G1Extra(doc, 0)).Data);

        using var copy = PdfDocument.Open(G1Save(doc, compress ? G1Compress : new PdfSaveOptions()));
        var stream = G1Extra(copy, 0);
        Assert.Equal(["Crypt", "FlateDecode"], G1Names(stream));
        Assert.Equal("Eigen", StreamFilters.Chain(stream.Dictionary)[0].Parms?.GetName(PdfName.Name)?.Value);
        Assert.Equal(flate, copy.GetRawStreamData(stream));
        var stored = copy.StoredStreamData(stream).ToArray();
        Assert.NotEqual(flate, stored);
        Assert.Equal(flate, copy.Security!.DecryptStream(new PdfObjectId(1, 0), stored, PdfCipher.Aes256));
        Assert.Equal(G1Plain, copy.DecodeStream(stream).Data);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.10, sentences 1–3 (side Schreiben): the Crypt filter exists from PDF 1.5. A stream under a Crypt filter with /Name
    /// /Identity (stored plain) in a file encrypted with RC4 of PDF 1.4, saved as PDF 1.4 with the encryption kept: either the copy is of
    /// version 1.5 or later, or its chain holds no Crypt filter — and the stream reads as before.
    /// </summary>
    [Fact]
    public void G1_CryptChain_SavedAsPdf14_VersionRisesOrTheFilterGoes()
    {
        const string chain = "/Filter [/Crypt /FlateDecode] /DecodeParms [<< /Type /CryptFilterDecodeParms /Name /Identity >> null]";
        using var doc = PdfDocument.Open(G1FileWithStreams(PdfCipher.Rc4, null, "1.4", (chain, G1Flate(G1Plain), PdfCipher.None)));
        Assert.Equal(G1Plain, doc.DecodeStream(G1Extra(doc, 0)).Data);

        using var copy = PdfDocument.Open(G1Save(doc, new PdfSaveOptions { Version = PdfVersion.V14 }));
        var stream = G1Extra(copy, 0);
        Assert.True(copy.Version >= PdfVersion.V15 || !G1Names(stream).Contains("Crypt"),
            $"Fassung {copy.Version} mit der Kette {string.Join(" ", G1Names(stream))}");
        Assert.Equal(G1Plain, copy.DecodeStream(stream).Data);
    }

    /// <summary>The streams of a file with Crypt as the second filter: unencrypted, or AES-256 with the stream under the default filter.</summary>
    private static byte[] G1CryptSecond(bool encrypted)
    {
        const string chain = "/Filter [/FlateDecode /Crypt] /DecodeParms [null << /Type /CryptFilterDecodeParms /Name /Eigen >>]";
        return encrypted
            ? G1FileWithStreams(PdfCipher.Aes256, G1OwnFilter("AESV3", 32), "1.7", (chain, G1Flate(G1Plain), PdfCipher.Aes256))
            : G1FileWithStreams(PdfCipher.None, null, "1.7", (chain, G1Flate(G1Plain), PdfCipher.None));
    }

    /// <summary>
    /// ISO 32000-2, 7.4.10, sentences 1–3 (side Lesen): the Crypt filter must be the first filter of the chain. A stream with Crypt as the
    /// second filter, in an unencrypted file and in an AES-256 file (there the stream is encrypted with the default filter of the file), reads
    /// as if the misplaced filter were Identity (S-A A109): the data of the Flate stream, undamaged.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void G1_CryptAsSecondFilter_ReadAsIdentity(bool encrypted)
    {
        using var doc = PdfDocument.Open(G1CryptSecond(encrypted));
        var read = doc.DecodeStream(G1Extra(doc, 0));
        Assert.Equal(G1Plain, read.Data);
        Assert.False(read.Truncated);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.10, sentences 1–3 (side Fremdes): the Crypt filter must be the first filter of the chain. The files of
    /// <see cref="G1_CryptAsSecondFilter_ReadAsIdentity"/>, saved (the encrypted one with its encryption kept): the copy has no Crypt filter
    /// behind the first one, and the stream reads as before.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void G1_CryptAsSecondFilter_Saved_NoCryptBehindTheFirstFilter(bool encrypted)
    {
        using var doc = PdfDocument.Open(G1CryptSecond(encrypted));
        using var copy = PdfDocument.Open(G1Save(doc, new PdfSaveOptions()));
        var stream = G1Extra(copy, 0);
        Assert.DoesNotContain("Crypt", G1Names(stream).Skip(1));
        Assert.Equal(G1Plain, copy.DecodeStream(stream).Data);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.10, sentences 1–3 and 4, 5T–11T (side Fremdes): the crypt filter a stream names must be one of /CF. A stream naming a
    /// filter the file does not define („Fremd“), its bytes stored as the file's other streams are, saved with the encryption kept: either
    /// saving stops with a message, or the copy keeps the stored bytes and the filters (Crypt with /Name Fremd, then Flate) as they were.
    /// </summary>
    [Fact]
    public void G1_UnknownCryptFilterName_Saved_StoredAsItWasOrRefused()
    {
        const string chain = "/Filter [/Crypt /FlateDecode] /DecodeParms [<< /Type /CryptFilterDecodeParms /Name /Fremd >> null]";
        using var doc = PdfDocument.Open(G1FileWithStreams(PdfCipher.Aes256, null, "1.7", (chain, G1Flate(G1Plain), PdfCipher.Aes256)));
        var before = doc.StoredStreamData(G1Extra(doc, 0)).ToArray();
        byte[] saved;
        try
        {
            saved = G1Save(doc, new PdfSaveOptions());
        }
        catch (PdfException refused)
        {
            Assert.False(string.IsNullOrWhiteSpace(refused.Message));
            return;
        }
        using var copy = PdfDocument.Open(saved);
        var stream = G1Extra(copy, 0);
        Assert.Equal(["Crypt", "FlateDecode"], G1Names(stream));
        Assert.Equal("Fremd", StreamFilters.Chain(stream.Dictionary)[0].Parms?.GetName(PdfName.Name)?.Value);
        Assert.Equal(before, copy.StoredStreamData(stream).ToArray());
    }

    // ------------------------------------------------------------ sentences 4, 5T–11T: the parameters

    /// <summary>
    /// ISO 32000-2, 7.4.10, sentences 4 and 5T–11T (side Schreiben, Gegenfall): the crypt filter a stream names belongs to the encryption of
    /// the file. A stream under a filter of its own — AESV3 in an AES-256 file, V2 in an AES-128 file — saved with new protection: the copy has
    /// no Crypt filter left, the stream is stored encrypted and reads with the new default filter as before.
    /// </summary>
    [Theory]
    [InlineData(PdfCipher.Aes256, "AESV3", 32)]
    [InlineData(PdfCipher.Aes128, "V2", 16)]
    public void G1_NewProtection_OwnCryptFilter_GoesAndTheStreamReadsWithTheNewDefault(PdfCipher cipher, string method, int length)
    {
        var own = method == "V2" ? PdfCipher.Rc4 : PdfCipher.Aes256;
        using var doc = PdfDocument.Open(G1FileWithStreams(cipher, G1OwnFilter(method, length), "1.7", (G1OwnChain, G1Flate(G1Plain), own)));
        Assert.Equal(G1Plain, doc.DecodeStream(G1Extra(doc, 0)).Data);

        using var copy = PdfDocument.Open(G1Save(doc, new PdfSaveOptions { Protection = new PdfProtection("neu", "Besitzer2", PdfPermissions.All) }), "neu");
        var stream = G1Extra(copy, 0);
        Assert.DoesNotContain("Crypt", G1Names(stream));
        Assert.NotEqual(copy.GetRawStreamData(stream), copy.StoredStreamData(stream).ToArray());
        Assert.Equal(G1Plain, copy.DecodeStream(stream).Data);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.10, sentences 4 and 5T–11T (side Fremdes): the parameters of a Crypt filter are a dictionary whose /Type, if present,
    /// is CryptFilterDecodeParms and whose /Name is a name; where /Filter is an array, /DecodeParms is an array of the same length. A stream in an
    /// AES-256 file encrypted with its own filter (AESV3) whose parameters break one of these — /Type with another value, /Name as a string,
    /// a parameter dictionary beside a chain of two filters — is not taken silently as unencrypted (Identity): reading it adds a message
    /// beyond the one about damaged data, where the same stream with well-formed parameters reads without any.
    /// </summary>
    [Theory]
    [InlineData("typ")]
    [InlineData("name")]
    [InlineData("kette")]
    public void G1_MalformedCryptFilterParameters_SaidNotSilentlyIdentity(string fault)
    {
        var (body, data) = fault switch
        {
            "typ" => ("/Filter [/Crypt] /DecodeParms [<< /Type /Falsch /Name /Eigen >>]", G1Plain),
            "name" => ("/Filter [/Crypt] /DecodeParms [<< /Type /CryptFilterDecodeParms /Name $S(Eigen) >>]", G1Plain),
            _ => ("/Filter [/Crypt /FlateDecode] /DecodeParms << /Type /CryptFilterDecodeParms /Name /Eigen >>", G1Flate(G1Plain)),
        };
        var wellFormed = fault == "kette" ? G1OwnChain : "/Filter [/Crypt] /DecodeParms [<< /Type /CryptFilterDecodeParms /Name /Eigen >>]";

        using var control = PdfDocument.Open(G1FileWithStreams(PdfCipher.Aes256, G1OwnFilter("AESV3", 32), "1.7", (wellFormed, data, PdfCipher.Aes256)));
        Assert.Equal(G1Plain, control.DecodeStream(G1Extra(control, 0)).Data);
        var quiet = control.Problems.ToList();

        using var doc = PdfDocument.Open(G1FileWithStreams(PdfCipher.Aes256, G1OwnFilter("AESV3", 32), "1.7", (body, data, PdfCipher.Aes256)));
        doc.DecodeStream(G1Extra(doc, 0));
        var damaged = Tr.T("Mindestens ein Datenstrom ist beschädigt und nur teilweise lesbar.");
        Assert.Contains(doc.Problems.Except(quiet), p => p != damaged);
    }

    // ------------------------------------------------------------ sentences 12, 13: entries of its own

    /// <summary>
    /// ISO 32000-2, 7.4.10, sentences 12 and 13 (side Fremdes and Geltung): the parameter dictionary may hold further entries of the security
    /// handler. Two streams of an AES-256 file under their own filter (AESV3), one with a private entry (/ABCD_Stufe 3) in its parameters: it
    /// reads as its twin without the entry, without a message; on the ways of the writer — saving, as PDF 2.0, compressing, flattening,
    /// cleaning up, accessibility settings, pages twice, new protection and unlocking — it reads as its twin, and where the encryption is
    /// kept its parameters still hold the entry.
    /// </summary>
    [Theory]
    [InlineData("speichern")]
    [InlineData("fassung20")]
    [InlineData("komprimieren")]
    [InlineData("flachlegen")]
    [InlineData("bereinigen")]
    [InlineData("barrierefreiheit")]
    [InlineData("seiten")]
    [InlineData("schuetzen")]
    [InlineData("entsperren")]
    public void G1_PrivateEntryInTheParameters_ReadAsWithoutIt_KeptWithTheEncryption(string way)
    {
        const string withEntry = "/Filter [/Crypt /FlateDecode] /DecodeParms [<< /Type /CryptFilterDecodeParms /Name /Eigen /ABCD_Stufe 3 >> null]";
        var flate = G1Flate(G1Plain);
        using var doc = PdfDocument.Open(G1FileWithStreams(PdfCipher.Aes256, G1OwnFilter("AESV3", 32), "1.7",
            (G1OwnChain, flate, PdfCipher.Aes256), (withEntry, flate, PdfCipher.Aes256)), "Besitzer");
        var twin = doc.DecodeStream(G1Extra(doc, 0));
        var problems = doc.Problems.Count;
        Assert.Equal(twin.Data, doc.DecodeStream(G1Extra(doc, 1)).Data);
        Assert.Equal(G1Plain, twin.Data);
        Assert.Equal(problems, doc.Problems.Count);

        string? password = null;
        byte[] saved;
        switch (way)
        {
            case "schuetzen":
                saved = G1Save(doc, new PdfSaveOptions { Protection = new PdfProtection("neu", "Besitzer2", PdfPermissions.All) });
                password = "neu";
                break;
            case "entsperren":
                saved = G1Save(doc, new PdfSaveOptions { KeepEncryption = false });
                break;
            case "seiten":
                using (var output = new MemoryStream())
                {
                    PdfWriter.Write(doc, [.. PageItem.From(doc), .. PageItem.From(doc)], output, new PdfSaveOptions());
                    saved = output.ToArray();
                }
                break;
            default:
                saved = G1Save(doc, way switch
                {
                    "fassung20" => new PdfSaveOptions { Version = PdfVersion.V20 },
                    "komprimieren" => G1Compress,
                    "flachlegen" => new PdfSaveOptions { Flatten = true },
                    "bereinigen" => new PdfSaveOptions { Cleanup = CleanupItems.Metadata | CleanupItems.Scripts | CleanupItems.Thumbnails },
                    "barrierefreiheit" => new PdfSaveOptions { DocumentTitle = "Beispiel", DocumentLanguage = "de-DE" },
                    _ => new PdfSaveOptions(),
                });
                break;
        }

        using var copy = PdfDocument.Open(saved, password);
        var stream = G1Extra(copy, 1);
        Assert.Equal(copy.DecodeStream(G1Extra(copy, 0)).Data, copy.DecodeStream(stream).Data);
        Assert.Equal(G1Plain, copy.DecodeStream(stream).Data);
        if (way is not ("schuetzen" or "entsperren"))
        {
            var parms = StreamFilters.Chain(stream.Dictionary)[0].Parms;
            Assert.Equal(3L, parms?.GetInteger(PdfName.Get("ABCD_Stufe")));
            Assert.Equal("Eigen", parms?.GetName(PdfName.Name)?.Value);
        }
    }

    // ------------------------------------------------------------ sentences 15, 16: the key

    /// <summary>
    /// ISO 32000-2, 7.4.10, sentences 15 and 16 (Geltung PDF/A-Ausgabe): a stream under a crypt filter of its own is decrypted with that
    /// filter's method and key. The page content of an AES-128 file under its own filter with V2 (RC4), saved as PDF/A-2b (which has no
    /// encryption): the content of the copy reads as the source's — the blue square is still drawn.
    /// </summary>
    [Fact]
    public void G1_PdfACopy_ContentUnderAnOwnRc4Filter_ReadsInTheCopy()
    {
        var file = G1File(PdfCipher.Aes128, G1OwnFilter("V2", 16), "1.7",
            [.. G1Pages(page: " /Contents 4 0 R"), (G1OwnChain, G1Flate(G1Plain), PdfCipher.Rc4)]);
        using var doc = PdfDocument.Open(file);
        Assert.Equal(G1Plain, doc.DecodeStream(Assert.IsType<PdfStream>(doc.GetObject(4))).Data);

        using var copy = PdfDocument.Open(G1Save(doc, new PdfSaveOptions { PdfA = PdfAConformance.A2b }));
        Assert.Null(copy.Security);
        var content = copy.Pages[0].Dictionary.Get(PdfName.Contents) switch
        {
            PdfStream single => copy.DecodeStream(single).Data,
            PdfArray parts => [.. Enumerable.Range(0, parts.Count).Select(parts.Get).OfType<PdfStream>().SelectMany(p => copy.DecodeStream(p).Data)],
            _ => [],
        };
        Assert.Contains("160 160 re", Encoding.Latin1.GetString(content));
    }
}
