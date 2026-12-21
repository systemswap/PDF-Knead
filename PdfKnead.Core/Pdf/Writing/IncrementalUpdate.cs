using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Core.Pdf.Writing;

/// <summary>
/// Appends an incremental update to a file (ISO 32000-2:2020, section 7.5.6): the original bytes stay exactly as they are, and
/// behind them come the changed and new objects and a cross-reference section whose /Prev points to the previous one. A digital
/// signature covers the bytes of the file as it was signed, so this is the only way to change a signed document without
/// invalidating its signatures.
/// </summary>
/// <remarks>
/// Objects keep their numbers: a replaced object is written under its old number and generation, references in the objects are
/// written as they are (to existing objects of the file or to objects added here). Streams must carry their data in memory. The
/// cross-reference section has the same form as the newest one of the file (table or stream). An encrypted file is updated with its own
/// key; <see cref="CanAppend"/> says whether a file qualifies. A file that asks for a MAC (ISO/TS 32004) gets one for the new revision where
/// MACs are written (<see cref="Security.PdfMac.WritingOn"/>): standalone in the trailer (6.5.1), or attached to the signature the update adds (6.5.2).
/// The objects the update adds pass the gate of the writer (<see cref="WriteGate"/>) against the version of the file; where they need a later
/// one, the catalogue of the update says so (<see cref="PassTheGate"/>). Beyond the size a classic table can name, the section is a
/// cross-reference stream where the version has one (<see cref="WriteCore"/>). A file without the comment line of binary bytes behind its
/// header gets an update of bytes below 128 only (<see cref="_sevenBit"/>), and an update to a hybrid-reference file takes along the
/// hidden objects its own objects must be able to reach (<see cref="TakeAlongWhatMustBeVisible"/>).
/// </remarks>
public sealed class IncrementalUpdate
{
    private const int CopyChunk = 1 << 20;

    private readonly PdfDocument _doc;
    private readonly SortedDictionary<int, (int Generation, PdfObject Value)> _objects = [];
    private readonly Dictionary<int, long> _offsets = [];
    private int _next;

    /// <summary>The first number the update gives out: objects from here on are new, those below replace objects of the file.</summary>
    private readonly int _firstNew;

    /// <summary>The new revision gets a MAC (ISO/TS 32004, 6.5): the file asks for one and MACs are written.</summary>
    private readonly bool _mac;

    /// <summary>
    /// The update holds no byte of 128 or more: the file has no comment line with binary bytes behind its header, which a file
    /// containing binary data shall have (ISO 32000-2, 7.5.2) — and the header of a file appended to cannot be changed. Streams get
    /// /ASCII85Decode as their outermost filter, strings are written in hexadecimal form; names and numbers never hold such bytes.
    /// Two kinds of stream are written without it: one that names /Crypt, which has to stay the first filter (7.4.10);
    /// and one the update encrypts, whose data is binary whatever its filters (7.4.1, NOTE 1) — an encrypted file holds such data in
    /// every encrypted stream already (docs/FEHLERGEDAECHTNIS.md, No. 1378, 1440).
    /// </summary>
    private readonly bool _sevenBit;

    /// <summary>The version of the document after the update: that of the file, or the later one its new objects need.</summary>
    private PdfVersion _version;

    /// <summary>Starts an update of a document.</summary>
    /// <param name="doc">The opened document; its file bytes are copied unchanged when writing.</param>
    /// <exception cref="NotAppendableException">The file does not qualify (see <see cref="CanAppend"/>).</exception>
    public IncrementalUpdate(PdfDocument doc) : this(doc, Security.PdfMac.WritingOn)
    {
    }

    /// <inheritdoc cref="IncrementalUpdate(PdfDocument)"/>
    /// <param name="doc">The opened document; its file bytes are copied unchanged when writing.</param>
    /// <param name="writeMac">Whether MACs are written (the tests switch it on per call).</param>
    internal IncrementalUpdate(PdfDocument doc, bool writeMac)
    {
        if (!CanAppend(doc, writeMac)) throw EncryptionRefusal(doc, writeMac) is { } refusal ? new NotAppendableException(refusal) : NotAppendable();
        _doc = doc;
        _mac = writeMac && MacAsked(doc.Security, doc.EncryptDictionary, doc.Trailer);
        // New numbers after the highest one the file uses: some files state a /Size below their own object numbers, and a new
        // object under such a number would hide an existing one (S-A A07)
        var size = doc.Trailer.GetInteger(PdfName.Get("Size")) ?? 0;
        _next = (int)Math.Clamp(Math.Max(size, doc.HighestObjectNumber + 1L), 1, PdfLimits.MaxObjectNumber);
        _firstNew = _next;
        _sevenBit = !BinaryCommentBehindTheHeader(doc);
        _version = doc.Version;
    }

    /// <summary>
    /// Whether the line behind the header is a comment with at least four bytes of 128 or more (ISO 32000-2, 7.5.2): the mark of a
    /// file that contains binary data.
    /// </summary>
    private static bool BinaryCommentBehindTheHeader(PdfDocument doc)
    {
        var head = doc.FileBytes(0, Math.Min(doc.FileSize, 256));
        var at = 0;
        while (at < head.Length && head[at] is not ((byte)'\n' or (byte)'\r')) at++;
        while (at < head.Length && head[at] is (byte)'\n' or (byte)'\r') at++;
        if (at >= head.Length || head[at] != (byte)'%') return false;
        var binary = 0;
        for (at++; at < head.Length && head[at] is not ((byte)'\n' or (byte)'\r'); at++)
            if (head[at] >= 128) binary++;
        return binary >= 4;
    }

    /// <summary>
    /// Whether an update can be appended: the cross-references were read as stated (not repaired), the header is at the start of the
    /// file, and an encryption, if any, is one an update can be written with (<see cref="EncryptionRefusal"/>).
    /// </summary>
    /// <param name="doc">The document.</param>
    /// <returns><see langword="true"/> if the file qualifies.</returns>
    public static bool CanAppend(PdfDocument doc) => CanAppend(doc, Security.PdfMac.WritingOn);

    /// <inheritdoc cref="CanAppend(PdfDocument)"/>
    /// <param name="doc">The document.</param>
    /// <param name="writeMac">Whether MACs are written.</param>
    internal static bool CanAppend(PdfDocument doc, bool writeMac) =>
        doc.NewestXRefSection is not null && doc.Trailer.GetRaw(PdfName.Root) is PdfReference && EncryptionRefusal(doc, writeMac) is null;

    /// <summary>The new revision writes a MAC — standalone, or attached to the signature it adds (<see cref="MacSignature"/>).</summary>
    internal bool WritesMac => _mac;

    /// <summary>
    /// The signature dictionary of the update whose CMS block will carry the MAC of the revision (ISO/TS 32004, 6.5.2: /AuthCode then says /AttachedToSig
    /// and names it); null: a standalone MAC in the trailer (6.5.1). Only where <see cref="WritesMac"/>.
    /// </summary>
    internal PdfReference? MacSignature { get; set; }

    /// <summary>
    /// Why an encrypted file takes no update, or null if it does (or is not encrypted): the update is encrypted with the file's own key
    /// (ISO 32000-2, 7.6; docs/FEHLERGEDAECHTNIS.md, No. 543) — not with RC4, which PAdES no longer recommends (ETSI EN 319 142-1, 5.5), and not
    /// where ISO/TS 32004 asks for a MAC per revision (bit 13 of /P cleared from revision 6, /KDFSalt, /AuthCode) while MACs are not written,
    /// or the file lacks what a new MAC needs (its /KDFSalt, the file key).
    /// </summary>
    /// <param name="doc">The document.</param>
    /// <returns>The reason (translated), or null.</returns>
    public static string? EncryptionRefusal(PdfDocument doc) => EncryptionRefusal(doc, Security.PdfMac.WritingOn);

    /// <inheritdoc cref="EncryptionRefusal(PdfDocument)"/>
    /// <param name="doc">The document.</param>
    /// <param name="writeMac">Whether MACs are written.</param>
    internal static string? EncryptionRefusal(PdfDocument doc, bool writeMac) =>
        EncryptionRefusal(doc.Security, doc.EncryptDictionary, doc.Trailer, writeMac);

    /// <inheritdoc cref="EncryptionRefusal(PdfDocument)"/>
    /// <param name="security">The file's security handler; null if it is not encrypted.</param>
    /// <param name="encrypt">Its /Encrypt dictionary.</param>
    /// <param name="trailer">Its trailer.</param>
    /// <param name="writeMac">Whether MACs are written.</param>
    internal static string? EncryptionRefusal(Security.StandardSecurityHandler? security, PdfDictionary? encrypt, PdfDictionary trailer, bool writeMac = false)
    {
        if (security is null) return null;
        if (security.StringCipher == Security.PdfCipher.Rc4 || security.StreamCipher == Security.PdfCipher.Rc4)
            return Tr.T("Mit RC4 verschlüsselte Dateien lassen sich nicht signieren. Bitte zuerst mit neuem Schutz (AES) speichern.");
        if (!MacAsked(security, encrypt, trailer)) return null;
        if (!writeMac) return Tr.T("Diese Datei ist zusätzlich gegen Veränderung geschützt (ISO/TS 32004); PDF-Knead kann sie noch nicht signieren.");
        // a new MAC needs the file key (not there while only the attachments are encrypted and locked) and the /KDFSalt of the file — /Encrypt
        // is the same in every revision (ISO 32000-2, 7.6.1), an update cannot give it one
        if (security.Revision < 6 || !security.HasFileKey || encrypt?.GetString(PdfName.Get("KDFSalt"))?.Bytes is not { Length: 32 })
            return Tr.T("Diese Datei ist zusätzlich gegen Veränderung geschützt (ISO/TS 32004), ihr fehlt aber, was ein neuer MAC braucht (Dateischlüssel, /KDFSalt); PDF-Knead kann sie so nicht fortschreiben.");
        return null;
    }

    /// <summary>Whether the file asks for a MAC per revision: bit 13 cleared from revision 6, /KDFSalt, or a MAC in the newest trailer.</summary>
    private static bool MacAsked(Security.StandardSecurityHandler? security, PdfDictionary? encrypt, PdfDictionary trailer) =>
        // bit 13 as sealed in /Perms where valid, else as in /P (No. 544): a /P edited afterwards does not hide the MAC requirement
        security is not null && (security.Revision >= 6 && (security.RawPermissions & (1 << 12)) == 0
                                 || encrypt?.HasValue(PdfName.Get("KDFSalt")) == true || trailer.HasValue(PdfName.Get("AuthCode")));

    /// <summary>Adds a new object under the next free number.</summary>
    /// <param name="value">The object; a stream must carry its data in memory.</param>
    /// <returns>A reference to the new object, to be used in other objects of the update.</returns>
    /// <exception cref="PdfLimitException">No object number is left.</exception>
    public PdfReference Add(PdfObject value)
    {
        if (_next >= PdfLimits.MaxObjectNumber) throw new PdfLimitException(Tr.T("Zu viele Objekte."));
        var number = _next++;
        _objects[number] = (0, Checked(value));
        return new PdfReference(new PdfObjectId(number, 0));
    }

    /// <summary>Replaces an object of the file; it keeps its number and generation.</summary>
    /// <param name="id">The object of the file.</param>
    /// <param name="value">The new content; a stream must carry its data in memory.</param>
    public void Replace(PdfObjectId id, PdfObject value) => _objects[id.Number] = (id.Generation, Checked(value));

    /// <summary>Number of objects in the update.</summary>
    public int Count => _objects.Count;

    /// <summary>After <see cref="WriteTo"/>: position of each written object in the output (also of the cross-reference stream).</summary>
    public IReadOnlyDictionary<int, long> Offsets => _offsets;

    /// <summary>Writes the original file followed by the update.</summary>
    /// <param name="output">The output; it must start empty (offsets are counted from its start).</param>
    /// <returns>The length of the written file.</returns>
    /// <exception cref="NotAppendableException">The document had to repair its cross-references while the update was built (an object
    /// listed at a wrong place is read only when needed); nothing is written, because the update would continue the wrong table.</exception>
    public long WriteTo(Stream output)
    {
        var trailer = Trailer();
        Prepare();
        for (long at = 0; at < _doc.FileSize; at += CopyChunk)
            output.Write(_doc.FileBytes(at, CopyChunk));
        return Write(output, trailer);
    }

    /// <summary>
    /// Writes only the update, the part that follows the original bytes: for callers that already hold those bytes (a file being saved
    /// in several appending steps) and need not copy them again.
    /// </summary>
    /// <param name="output">The output; positions in the update are counted as if the original bytes came first.</param>
    /// <returns>The length of the whole file (original bytes and update).</returns>
    /// <exception cref="NotAppendableException">As for <see cref="WriteTo"/>.</exception>
    public long WriteUpdateTo(Stream output)
    {
        var trailer = Trailer();
        Prepare();
        return Write(output, trailer);
    }

    /// <summary>
    /// Everything that can refuse the update or change its objects, before the first byte is written: an object that holds a stream
    /// as a direct value (it may have been filled after it was handed in), the gate of the writer, and the hidden objects of a
    /// hybrid-reference file the update has to take along.
    /// </summary>
    private void Prepare()
    {
        foreach (var (_, value) in _objects.Values) Checked(value);
        PassTheGate();
        TakeAlongWhatMustBeVisible();
    }

    /// <summary>
    /// An update to a hybrid-reference file writes its objects into a classic section, where a reader made for a version before PDF
    /// 1.5 sees them. Where such an object names a hidden object as an element of an array or as the value of a required key
    /// (<see cref="HybridVisibility"/>), that reader would find the null object in a place it has to follow (ISO 32000-1, 7.5.8.4):
    /// the hidden object is written in the update as well, under its own number, and so on for what it names in turn. Its number is
    /// free with generation 65535 in the table of the file, so that no other object takes it — here the object itself moves into
    /// view, unchanged (docs/FEHLERGEDAECHTNIS.md, No. 1379).
    /// </summary>
    private void TakeAlongWhatMustBeVisible()
    {
        if (!_doc.HasHiddenObjects) return;
        var open = new Queue<int>(_objects.Keys);
        var named = new List<int>();
        while (open.Count > 0)
        {
            named.Clear();
            HybridVisibility.Collect(_objects[open.Dequeue()].Value, named);
            foreach (var number in named)
            {
                if (_objects.ContainsKey(number) || !_doc.IsHidden(number)) continue;
                var value = _doc.GetObject(number);
                _objects[number] = (_doc.GenerationOf(number), value is PdfStream stream ? new PdfStream(stream.Dictionary, _doc.GetRawStreamData(stream)) : value);
                open.Enqueue(number);
            }
        }
    }

    /// <summary>
    /// The objects of the update through the gate of the writer (<see cref="WriteGate"/>), against the version of the file appended to: the
    /// whole chain over the objects the update adds; of a replaced catalogue only what it declares. A replaced object is otherwise written as
    /// it was handed in — its entries stood in the file before, and a signature covers them. Where the update needs a later version than
    /// the file has, its catalogue says so with /Version (ISO 32000-2, 7.5.2 and 7.7.2, Table 29: the entry is there for updates) — the
    /// catalogue the update writes anyway, or a copy of the file's (docs/FEHLERGEDAECHTNIS.md, No. 1340). The same holds where the update
    /// replaces the catalogue by one that states no /Version or an earlier one than the document has: the catalogue of an update does
    /// not lower the version, neither by the value of the entry nor by its absence (7.5.6; No. 1377).
    /// </summary>
    private void PassTheGate()
    {
        var target = WriteTarget.OfFile(_doc);
        var needed = target.Version;
        var context = new GateContext(target, (version, _) => needed = PdfVersion.Max(needed, version));
        var root = _doc.Trailer.GetRaw(PdfName.Root) as PdfReference;
        foreach (var number in _objects.Keys.ToList())
        {
            var (generation, value) = _objects[number];
            if (number >= _firstNew) _objects[number] = (generation, WriteGate.Pass(value, context));
            else if (number == root?.Id.Number) WriteGate.DeclaredExtensions(value, context);
        }
        _version = needed;
        if (root is null) return;
        var replaced = _objects.TryGetValue(root.Id.Number, out var handedIn) ? handedIn.Value as PdfDictionary : null;
        // what the document would be after the update as it stands: the header, raised by the catalogue that will be the newest
        var stated = replaced is null ? target.Version
            : replaced.GetName(PdfName.Version)?.Value is { } name && new PdfVersion(name) is { IsVersion: true } version
                ? PdfVersion.Max(_doc.HeaderVersion, version) : _doc.HeaderVersion;
        if (needed <= stated) return;
        var written = replaced ?? _doc.Catalog;
        if (written is null) return;
        var catalog = IncrementalParts.Copy(written);
        catalog.Set(PdfName.Version, PdfName.Get(needed.Text));
        _objects[root.Id.Number] = (root.Id.Generation, catalog);
    }

    private long Write(Stream output, PdfDictionary trailer)
    {
        if (!_mac) return WriteCore(output, trailer);
        if (MacSignature is { } signature)
        {
            // the token goes into the signature's CMS block, which the signer completes (ISO/TS 32004, 6.5.2)
            trailer.Set(PdfName.Get("AuthCode"), Security.PdfMac.AttachedAuthCode(signature));
            return WriteCore(output, trailer);
        }
        // standalone (ISO/TS 32004, 6.5.1): the update held back until its MAC, over the whole file, stands in the gap
        trailer.Set(PdfName.Get("AuthCode"), Security.PdfMac.StandalonePlaceholder());
        using var held = new MemoryStream();
        var length = WriteCore(held, trailer);
        var update = held.ToArray();
        using var prefix = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (long at = 0; at < _doc.FileSize; at += CopyChunk) prefix.AppendData(_doc.FileBytes(at, (int)Math.Min(CopyChunk, _doc.FileSize - at)));
        Security.PdfMac.FillStandalone(update, _doc.FileSize, prefix, Security.PdfMac.KekOf(_doc));
        output.Write(update);
        return length;
    }

    private long WriteCore(Stream output, PdfDictionary trailer)
    {
        _offsets.Clear();
        var counter = new CountingStream(output, _doc.FileSize);
        var last = _doc.FileSize > 0 ? _doc.FileBytes(_doc.FileSize - 1, 1)[0] : (byte)'\n';
        if (last is not ((byte)'\n' or (byte)'\r')) counter.Write("\n"u8);

        var documentXmp = DocumentXmpNumber();
        foreach (var (number, (generation, value)) in _objects)
        {
            _offsets[number] = counter.Position;
            WriteObject(counter, number, generation, value, _doc.Security, number == documentXmp, _sevenBit);
        }

        long section;
        // the section has the form of the newest one of the file. Beyond the offsets a classic table can name it is a cross-reference
        // stream all the same, where the version of the document has one — its /Prev names the table before it, as that of a trailer
        // would; below that version the update is refused with a message (ISO 32000-2, 7.5.4 and 7.5.8.1;
        // docs/FEHLERGEDAECHTNIS.md, No. 1376)
        if (_doc.NewestXRefIsStream || (counter.Position > PdfLimits.MaxTableOffset && PdfFeatures.Has(PdfFeature.CrossReferenceStreams, _version)))
        {
            var number = _next++;
            section = counter.Position;
            _offsets[number] = section;
            trailer.Set(PdfName.Get("Size"), PdfInteger.Of(_next));
            WriteXRefStream(counter, number, trailer);
        }
        else
        {
            // the appended table lies within the size a file with a classic table may have (docs/FEHLERGEDAECHTNIS.md, No. 1363)
            section = PdfLimits.TableOffset(counter.Position);
            trailer.Set(PdfName.Get("Size"), PdfInteger.Of(_next));
            WriteXRefTable(counter, trailer);
        }
        counter.Write(Encoding.ASCII.GetBytes($"startxref\n{section.ToString(CultureInfo.InvariantCulture)}\n%%EOF\n"));
        return counter.Position;
    }

    private static NotAppendableException NotAppendable() => new(Tr.T("An diese Datei lässt sich nichts anhängen."));

    /// <summary>
    /// What an update cannot write is refused when it is handed in, and again before the first byte is written: a stream without its
    /// data in memory, and an object that holds a stream as a direct value — a stream is an indirect object (ISO 32000-2, 7.3.8.1).
    /// The serializer refuses the latter too, but only when the bytes of the file and the head of the object are already written
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1344 and 1380).
    /// </summary>
    private static PdfObject Checked(PdfObject value)
    {
        if (value is PdfStream { RawData: null }) throw new ArgumentException(Tr.T("Ein angehängter Datenstrom muss seine Daten im Speicher haben."), nameof(value));
        if (HoldsAStream(value is PdfStream stream ? stream.Dictionary : value, 0))
            throw new InvalidOperationException("A stream cannot be written as a direct object; it needs an object number of its own (ISO 32000-2, 7.3.8.1).");
        return value;
    }

    private static bool HoldsAStream(PdfObject value, int depth)
    {
        // deeper nesting is refused when the object is written
        if (depth > PdfLimits.MaxNesting) return false;
        switch (value)
        {
            case PdfStream:
                return true;
            case PdfArray array:
                for (var i = 0; i < array.Count; i++)
                    if (HoldsAStream(array[i], depth + 1)) return true;
                return false;
            case PdfDictionary dictionary:
                foreach (var (_, entry) in dictionary.Entries)
                    if (HoldsAStream(entry, depth + 1)) return true;
                return false;
            default:
                return false;
        }
    }

    /// <summary>
    /// What a trailer of the update does not carry on from the newest one: the standard leaves out only /Prev — the other exceptions belong
    /// to the previous section: its cross-reference stream (/Type, /W, /Index, the stream keys), its size and /ID (formed anew below);
    /// /XRefStm, which names the stream of its own section (ISO 32000-2, 7.5.8.4), and /AuthCode, the MAC of its own revision
    /// (ISO/TS 32004, 6.5) — narrower sentences than the one of 7.5.6 about the entries of the previous trailer, read as going first.
    /// S-B B65: /DocChecksum is not carried on either, although 7.5.6 has no exception for it — no edition of the standard defines
    /// the entry, and a checksum of the previous state would be wrong for the file after the update.
    /// </summary>
    private static readonly HashSet<string> NotCarried =
    [
        "Prev", "XRefStm", "Size", "Type", "W", "Index", "Length", "Filter", "DecodeParms", "F", "FFilter", "FDecodeParms", "DL",
        "DocChecksum", "AuthCode", "ID",
    ];

    /// <summary>
    /// Whether an entry of a trailer belongs to another program: a key that is none of those every writer forms itself — /Root, /Info,
    /// /Encrypt and what <see cref="NotCarried"/> lists, the entries of the previous state and of a cross-reference stream. An update
    /// carries such entries on (ISO 32000-2, 7.5.6), and so does the main writer (7.5.5: second-class names in the trailer).
    /// </summary>
    /// <param name="key">The key of the entry.</param>
    /// <returns>True for a second-class name or any other key Table 15 does not define.</returns>
    internal static bool IsForeignTrailerKey(PdfName key) => !NotCarried.Contains(key.Value) && key.Value is not ("Root" or "Info" or "Encrypt");

    /// <summary>
    /// Trailer of the update: every entry of the newest trailer as read — keys of other programs and a direct /Info included — except
    /// <see cref="NotCarried"/>; /Root and /Info, where a later trailer leaves them out, from the older ones; /Encrypt and the first part of /ID
    /// as before, a new second part, /Prev to the last section (ISO 32000-2, 7.5.6; /Encrypt the same in every trailer, 7.6.1;
    /// docs/FEHLERGEDAECHTNIS.md, No. 548). /Size follows when writing, never below the previous one.
    /// </summary>
    private PdfDictionary Trailer()
    {
        var old = _doc.Trailer;
        var trailer = new PdfDictionary();
        if (_doc.NewestTrailer is { } newest)
            foreach (var (key, value) in newest.Entries)
                if (!NotCarried.Contains(key.Value)) trailer.Set(key, value);
        if (!trailer.ContainsKey(PdfName.Root)) trailer.Set(PdfName.Root, old.GetRaw(PdfName.Root)!);
        if (!trailer.ContainsKey(PdfName.Get("Info")) && old.GetRaw(PdfName.Get("Info")) is PdfReference info) trailer.Set(PdfName.Get("Info"), info);
        trailer.Remove(PdfName.Encrypt);
        if (_doc.Security is not null && old.GetRaw(PdfName.Encrypt) is { } encrypt and not PdfNull) trailer.Set(PdfName.Encrypt, encrypt);
        var changing = RandomNumberGenerator.GetBytes(16);
        // an encrypted file keeps the identifier its key was derived with — also an empty one, where it had none (docs/FEHLERGEDAECHTNIS.md,
        // No. 345; S-B B66: also where it is shorter than the 16 bytes of Table 15)
        // a shorter one is no identifier in the sense of the standard (ISO 32000-2, Table 15: at least 16 bytes; No. 746)
        var permanent = _doc.Security is { } security ? security.FileId
            : old.GetArray(PdfName.Get("ID")) is { Count: 2 } id && id.Get(0) is PdfString { Bytes.Length: >= 16 } first ? first.Bytes : changing;
        trailer.Set(PdfName.Get("ID"), new PdfArray { new PdfString(permanent, isHex: true), new PdfString(changing, isHex: true) });
        trailer.Set(PdfName.Prev, PdfInteger.Of(_doc.NewestXRefSection ?? throw NotAppendable()));
        return trailer;
    }

    /// <summary>The number of the document's metadata stream after the update (its catalogue replaced or not); null without.</summary>
    private int? DocumentXmpNumber()
    {
        var root = (_doc.Trailer.GetRaw(PdfName.Root) as PdfReference)?.Id.Number;
        var catalog = root is { } r && _objects.TryGetValue(r, out var replaced) ? replaced.Value as PdfDictionary : _doc.Catalog;
        return (catalog?.GetRaw(PdfName.Metadata) as PdfReference)?.Id.Number;
    }

    /// <summary>
    /// Writes one object; in an encrypted file its strings and its stream data with the file's key and the object's number and generation —
    /// the plain /Contents of a signature dictionary left out (ISO 32000-2, 7.6.2), a metadata stream left plain where the file says so (/EncryptMetadata
    /// false), and a stream that names its own crypt filter encrypted with it (docs/FEHLERGEDAECHTNIS.md, No. 543, 1460).
    /// </summary>
    /// <param name="documentXmp">The object is the document's metadata stream: plain where the file says so (/EncryptMetadata false; that of
    /// pages and images is encrypted all the same, docs/FEHLERGEDAECHTNIS.md, No. 551).</param>
    private static void WriteObject(CountingStream output, int number, int generation, PdfObject value, Security.StandardSecurityHandler? security,
        bool documentXmp, bool sevenBit)
    {
        output.Write(Encoding.ASCII.GetBytes($"{number} {generation} obj\n"));
        var id = new PdfObjectId(number, generation);
        // strings handed through this function are written in hexadecimal form: encrypted ones, and every one where the update
        // holds no byte of 128 or more
        Func<byte[], byte[]>? encryptString = security is not null ? bytes => security.EncryptString(id, bytes) : sevenBit ? Plain : null;
        if (value is PdfStream stream)
        {
            var data = stream.RawData!;
            // the data handed in are plain (IncrementalParts.Graft decrypts what it copies): a stream with a crypt filter of its own is
            // encrypted with that filter, /Identity leaves it plain, one that cannot be chosen goes with /StmF — as the reader reads it
            // (ISO 32000-2, 7.4.10, 7.6.6; docs/FEHLERGEDAECHTNIS.md, No. 1460); the contents of an external file are not encrypted (7.6.2)
            var crypt = Filters.StreamFilters.OwnCryptFilter(stream.Dictionary) is not null;
            var cipher = security is null || Filters.StreamFilters.HasExternalFile(stream.Dictionary) ||
                         documentXmp && stream.Dictionary.IsType(PdfName.Get("Metadata")) && !security.EncryptMetadata
                ? Security.PdfCipher.None : security.OwnCryptCipher(stream.Dictionary, out _) ?? security.StreamCipher;
            var encrypted = cipher != Security.PdfCipher.None;
            if (encrypted)
                data = security!.EncryptStream(id, data, cipher);
            var dictionary = new PdfDictionary(stream.Dictionary.Count + 1);
            foreach (var (key, entry) in stream.Dictionary.Entries) dictionary.Set(key, entry);
            // encrypted data is binary whatever filters it went through, so an ASCII filter would only make it longer (ISO 32000-2,
            // 7.4.1, NOTE 1) — and a reader decrypts before it decodes (7.6.2), so the filter could not stand outside the encryption
            // (docs/FEHLERGEDAECHTNIS.md, No. 1440)
            if (sevenBit && !crypt && !encrypted)
            {
                data = Filters.Ascii85.Encode(data);
                // the abbreviations first: an /F with a filter name would no longer count beside the new /Filter, a /DP not beside an array
                // of /DecodeParms (docs/FEHLERGEDAECHTNIS.md, No. 1468)
                Filters.StreamFilters.WriteFullNames(dictionary);
                WithAscii85(dictionary);
            }
            dictionary.Set(PdfName.Get("Length"), PdfInteger.Of(data.Length));
            // the data comes from memory, the decoded length as a hint is not vouched for (ISO 32000-2, 7.3.8.2; docs/FEHLERGEDAECHTNIS.md, No. 726)
            dictionary.Remove(PdfName.Get("DL"));
            PdfSerializer.Write(dictionary, output, encryptString);
            output.Write("\nstream\n"u8);
            output.Write(data);
            output.Write("\nendstream"u8);
        }
        else
        {
            PdfSerializer.Write(value, output, encryptString);
        }
        output.Write("\nendobj\n"u8);
    }

    private static byte[] Plain(byte[] bytes) => bytes;

    /// <summary>
    /// Puts /ASCII85Decode before the filters of a stream dictionary; where it has /DecodeParms, a null object for the new filter
    /// (ISO 32000-2, 7.3.8.2, Table 5).
    /// </summary>
    private static void WithAscii85(PdfDictionary dictionary)
    {
        var filter = PdfName.Get("Filter");
        var parms = PdfName.Get("DecodeParms");
        var ascii = PdfName.Get("ASCII85Decode");
        var had = dictionary.Get(filter);
        var hadParms = dictionary.Get(parms);
        switch (had)
        {
            case PdfArray filters:
                dictionary.Set(filter, new PdfArray(filters.Prepend(ascii)));
                if (hadParms is PdfArray each) dictionary.Set(parms, new PdfArray(each.Prepend(PdfNull.Instance)));
                else if (hadParms is PdfDictionary && filters.Count == 1) dictionary.Set(parms, new PdfArray { PdfNull.Instance, dictionary.GetRaw(parms)! });
                break;
            case PdfName one:
                dictionary.Set(filter, new PdfArray { ascii, one });
                if (hadParms is PdfDictionary) dictionary.Set(parms, new PdfArray { PdfNull.Instance, dictionary.GetRaw(parms)! });
                else if (hadParms is PdfArray single) dictionary.Set(parms, new PdfArray(single.Prepend(PdfNull.Instance)));
                break;
            default:
                dictionary.Set(filter, ascii);
                dictionary.Remove(parms);
                break;
        }
    }

    /// <summary>Classic table: one subsection per run of consecutive numbers, 20 bytes per entry (ISO 32000-2, 7.5.4).</summary>
    private void WriteXRefTable(CountingStream output, PdfDictionary trailer)
    {
        var text = new StringBuilder("xref\n");
        foreach (var run in Runs(_offsets.Keys))
        {
            text.Append(run.First).Append(' ').Append(run.Count).Append('\n');
            for (var number = run.First; number < run.First + run.Count; number++)
                text.Append(PdfLimits.TableOffset(_offsets[number]).ToString("D10", CultureInfo.InvariantCulture)).Append(' ')
                    .Append(_objects[number].Generation.ToString("D5", CultureInfo.InvariantCulture)).Append(" n\r\n");
        }
        text.Append("trailer\n");
        output.Write(Encoding.ASCII.GetBytes(text.ToString()));
        PdfSerializer.Write(trailer, output, _sevenBit ? Plain : null);
        output.Write("\n"u8);
    }

    /// <summary>
    /// Cross-reference stream, fields 1/8/2 bytes wide (ISO 32000-2, 7.5.8), Flate-encoded as 7.5.8.4 recommends (before 21.11.2026 it was
    /// written uncompressed; docs/FEHLERGEDAECHTNIS.md, No. 1001). /Filter stands directly in it, as 7.5.8.2 asks. /Metadata and /AF of
    /// the previous trailer are not carried into it: in the dictionary of a stream they would describe this stream, and 7.5.8.2 keeps
    /// them out of a cross-reference stream (No. 1381).
    /// </summary>
    private void WriteXRefStream(CountingStream output, int number, PdfDictionary trailer)
    {
        var numbers = _offsets.Keys.OrderBy(n => n).ToList();
        var index = new PdfArray();
        foreach (var run in Runs(numbers))
        {
            index.Add(PdfInteger.Of(run.First));
            index.Add(PdfInteger.Of(run.Count));
        }
        var data = new byte[numbers.Count * 11];
        for (var i = 0; i < numbers.Count; i++)
        {
            var row = data.AsSpan(i * 11, 11);
            row[0] = 1;
            BinaryPrimitives.WriteInt64BigEndian(row[1..9], _offsets[numbers[i]]);
            var generation = numbers[i] == number ? 0 : _objects[numbers[i]].Generation;
            BinaryPrimitives.WriteUInt16BigEndian(row[9..11], (ushort)generation);
        }
        trailer.Remove(PdfName.Metadata);
        trailer.Remove(PdfName.Get("AF"));
        trailer.Set(PdfName.Type, PdfName.Get("XRef"));
        trailer.Set(PdfName.Get("W"), new PdfArray { PdfInteger.Of(1), PdfInteger.Of(8), PdfInteger.Of(2) });
        trailer.Set(PdfName.Get("Index"), index);
        var packed = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true)) z.Write(data);
        data = packed.ToArray();
        trailer.Set(PdfName.Get("Filter"), PdfName.Get("FlateDecode"));
        if (_sevenBit)
        {
            data = Filters.Ascii85.Encode(data);
            WithAscii85(trailer);
        }
        trailer.Set(PdfName.Get("Length"), PdfInteger.Of(data.Length));
        output.Write(Encoding.ASCII.GetBytes($"{number} 0 obj\n"));
        PdfSerializer.Write(trailer, output, _sevenBit ? Plain : null);
        output.Write("\nstream\n"u8);
        output.Write(data);
        output.Write("\nendstream\nendobj\n"u8);
    }

    private static IEnumerable<(int First, int Count)> Runs(IEnumerable<int> numbers)
    {
        int? first = null;
        var count = 0;
        foreach (var number in numbers.OrderBy(n => n))
        {
            if (first is { } start && number == start + count)
            {
                count++;
                continue;
            }
            if (first is { } done) yield return (done, count);
            first = number;
            count = 1;
        }
        if (first is { } last) yield return (last, count);
    }

    /// <summary>Counts the written bytes, so that offsets need no seekable output.</summary>
    private sealed class CountingStream(Stream inner, long start) : Stream
    {
        private long _written = start;

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            inner.Write(buffer);
            _written += buffer.Length;
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => _written;

        public override long Position
        {
            get => _written;
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
