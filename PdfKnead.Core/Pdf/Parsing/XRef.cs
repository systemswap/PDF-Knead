using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.IO;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Core.Pdf.Parsing;

/// <summary>Type of a cross-reference entry.</summary>
public enum XRefEntryType : byte
{
    /// <summary>Free entry; the object does not exist.</summary>
    Free,
    /// <summary>The object lies directly in the file at <see cref="XRefEntry.Offset"/>.</summary>
    InFile,
    /// <summary>The object lies in object stream number <see cref="XRefEntry.Offset"/> at index <see cref="XRefEntry.Generation"/>.</summary>
    Compressed,
}

/// <summary>A cross-reference entry.</summary>
/// <param name="Type">The entry type.</param>
/// <param name="Offset">For <see cref="XRefEntryType.InFile"/>, the byte position of the object; for
/// <see cref="XRefEntryType.Compressed"/>, the number of the object stream.</param>
/// <param name="Generation">For <see cref="XRefEntryType.InFile"/>, the generation number; for
/// <see cref="XRefEntryType.Compressed"/>, the index within the object stream.</param>
public readonly record struct XRefEntry(XRefEntryType Type, long Offset, int Generation);

/// <summary>Cross-references: where each object lies, plus the (merged) trailer.</summary>
/// <remarks>Not thread-safe.</remarks>
public sealed class XRefTable
{
    /// <summary>Entries by object number.</summary>
    public Dictionary<int, XRefEntry> Entries { get; } = [];

    /// <summary>The trailer dictionary.</summary>
    public PdfDictionary Trailer { get; set; } = new();

    /// <summary>
    /// The trailer of the newest section as read, before older ones were merged into <see cref="Trailer"/> (an appended section carries
    /// all its entries on, ISO 32000-2, 7.5.6); <see langword="null"/> after a rebuild.
    /// </summary>
    public PdfDictionary? NewestTrailer { get; internal set; }

    /// <summary>True if the table was obtained by scanning the file instead of being read.</summary>
    public bool Rebuilt { get; init; }

    /// <summary>
    /// Offset of the newest section as stated after „startxref“ (what an appended section names as /Prev); -1 if unknown,
    /// for example after a rebuild.
    /// </summary>
    public long NewestSection { get; internal set; } = -1;

    /// <summary>Whether the newest section is a cross-reference stream (otherwise a classic table).</summary>
    public bool NewestIsStream { get; internal set; }

    /// <summary>After a rebuild: the object streams found, whose contents still have to be registered.</summary>
    public List<int> ObjectStreams { get; } = [];

    /// <summary>
    /// Most entries a table may hold: the object numbers of ISO 32000-2, Annex C (8,388,607 indirect objects), and no more than the memory budget
    /// of the machine allows (64 bytes per entry within at most 512 MB; docs/FEHLERGEDAECHTNIS.md, No. 744).
    /// </summary>
    internal static int MaxEntries => (int)Math.Min(PdfLimits.MaxObjectNumber + 1L, PdfLimits.Budget(512L << 20) / 64);

    /// <summary>Sets an entry only if it is still missing; newer sections are read first.</summary>
    /// <exception cref="PdfLimitException">More entries than <see cref="MaxEntries"/>: the table is not believed, the file gets rebuilt.</exception>
    /// <returns>Whether the entry was set.</returns>
    internal bool AddIfMissing(int number, XRefEntry entry)
    {
        if (Entries.Count >= MaxEntries && !Entries.ContainsKey(number))
            throw new PdfLimitException(Tr.T("Mehr Querverweise als Objekte möglich ({0}).", MaxEntries));
        // object 0 heads the free list and is never an object (ISO 32000-2, 7.3.10, 7.5.4) — also where a table or stream lists it as in use
        // (docs/FEHLERGEDAECHTNIS.md, No. 1008)
        if (number == 0 && entry.Type != XRefEntryType.Free) entry = new XRefEntry(XRefEntryType.Free, 0, 0);
        return Entries.TryAdd(number, entry);
    }

    /// <summary>Sets the entry of a number that already has one: the cross-reference stream behind /XRefStm lists in use what the table of
    /// its own section lists as free (S-A A309).</summary>
    internal void Replace(int number, XRefEntry entry) => Entries[number] = entry;

    /// <summary>
    /// The objects of a hybrid-reference file that only a cross-reference stream behind /XRefStm lists in use: a reader made for a
    /// version before PDF 1.5 does not see them (ISO 32000-1, 7.5.8.4). Null in a file without such objects.
    /// </summary>
    internal HashSet<int>? Hidden { get; private set; }

    /// <summary>Notes an object as listed only behind /XRefStm (<see cref="Hidden"/>).</summary>
    internal void MarkHidden(int number) => (Hidden ??= []).Add(number);

    // free entries of the oldest section: they hide nothing, but they say the object is deleted (null, ISO 32000-2, 7.5.4) rather than missing
    // (which would start a repair) — kept as bits, at most 1 MB for all numbers of Annex C, instead of millions of entries (No. 744)
    private System.Collections.BitArray? _free;

    /// <summary>Bytes of cross-reference streams decoded while reading the table (No. 749).</summary>
    internal long DecodedBytes { get; set; }

    /// <summary>The highest number marked free by <see cref="MarkFree"/>; -1 if none.</summary>
    internal int HighestFree { get; private set; } = -1;

    /// <summary>Notes a free entry of the oldest section, unless a newer section already has an entry for the number.</summary>
    /// <param name="number">The object number, at most <see cref="PdfLimits.MaxObjectNumber"/>.</param>
    internal void MarkFree(int number)
    {
        if (number is < 0 or > PdfLimits.MaxObjectNumber || Entries.ContainsKey(number)) return;
        if (_free is null) _free = new System.Collections.BitArray(Math.Max(1024, number + 1));
        else if (number >= _free.Length) _free.Length = (int)Math.Min(PdfLimits.MaxObjectNumber + 1L, Math.Max(number + 1L, _free.Length * 2L));
        _free[number] = true;
        if (number > HighestFree) HighestFree = number;
    }

    /// <summary>Whether the cross-references mark the object as deleted (a free entry), as opposed to having no entry for it.</summary>
    /// <param name="number">The object number.</param>
    /// <returns>True for a free entry.</returns>
    public bool IsFree(int number) => Entries.TryGetValue(number, out var entry)
        ? entry.Type == XRefEntryType.Free
        : _free is { } free && number >= 0 && number < free.Length && free[number];

    /// <summary>Takes over the trailer keys of an older section that the newer one does not have.</summary>
    internal void MergeTrailer(PdfDictionary older)
    {
        foreach (var (key, value) in older.Entries)
            if (!Trailer.ContainsKey(key)) Trailer.Set(key, value);
    }
}

/// <summary>
/// Reads the cross-references starting at "startxref": classic tables, cross-reference streams (PDF 1.5), hybrid
/// files (/XRefStm) and the /Prev chain of incremental updates. Throws <see cref="PdfException"/> if anything is
/// wrong; <see cref="XRefRebuilder"/> then rebuilds the table from the file.
/// </summary>
public static class XRefReader
{
    private static readonly byte[] StartXRef = "startxref"u8.ToArray();

    /// <summary>Reads the cross-references of a file.</summary>
    /// <param name="source">The file contents.</param>
    /// <param name="headerOffset">Bytes before "%PDF-"; some files count their offsets without them.</param>
    /// <returns>The table with the trailer of the newest section, completed by older ones.</returns>
    /// <exception cref="PdfException">"startxref" is missing within the last 64 KiB, a section is not at the stated
    /// position or damaged, or the trailer has no /Root.</exception>
    /// <remarks>A loop in /Prev or more than <see cref="PdfLimits.MaxXRefSections"/> sections end the chain.</remarks>
    public static XRefTable Read(PdfSource source, long headerOffset)
    {
        var at = source.LastIndexOf(StartXRef, source.Length, 1 << 16);
        if (at < 0) throw new PdfException(Tr.T("„startxref“ fehlt."));

        var lexer = new PdfLexer(source, at + StartXRef.Length);
        var token = lexer.Next();
        if (token.Kind != PdfTokenKind.Integer || token.Integer < 0)
            throw new PdfException(Tr.T("Nach „startxref“ steht keine Position."));

        var table = new XRefTable();
        var visited = new HashSet<long>();
        long? next = token.Integer;
        var first = true;
        while (next is { } offset)
        {
            if (visited.Count >= PdfLimits.MaxXRefSections || !visited.Add(offset)) break;   // loop in /Prev
            offset = Locate(source, offset, headerOffset);
            var trailer = ReadSection(source, offset, table, headerOffset);
            if (first)
            {
                table.Trailer = trailer;
                table.NewestTrailer = Copy(trailer);
                table.NewestSection = token.Integer;
                table.NewestIsStream = !IsTableAt(source, offset);
                first = false;
            }
            else
            {
                table.MergeTrailer(trailer);
            }
            next = trailer.GetRaw(PdfName.Prev) is PdfInteger { Value: >= 0 } prev ? prev.Value : null;
        }

        if (table.Trailer.GetRaw(PdfName.Root) is null)
            throw new PdfException(Tr.T("Im Trailer fehlt /Root."));
        return table;
    }

    private static PdfDictionary Copy(PdfDictionary dict)
    {
        var copy = new PdfDictionary(dict.Count);
        foreach (var (key, value) in dict.Entries) copy.Set(key, value);
        return copy;
    }

    /// <summary>
    /// Checks the offset: "xref" or "n g obj" must stand there. Offsets count from the "%" of "%PDF-" (ISO 32000-2, 7.5.2), so with bytes
    /// before the header that comes first; then, as some writers count them, from the start of the file (No. 747; S-A A04).
    /// </summary>
    private static long Locate(PdfSource source, long offset, long headerOffset)
    {
        if (headerOffset > 0 && StartsSection(source, offset + headerOffset)) return offset + headerOffset;
        if (StartsSection(source, offset)) return offset;
        throw new PdfException(Tr.T("Querverweise nicht an der angegebenen Stelle."));
    }

    private static bool IsTableAt(PdfSource source, long offset)
    {
        var lexer = new PdfLexer(source, offset);
        lexer.SkipWhitespace();
        return lexer.IsKeywordAt(lexer.Position, "xref");
    }

    private static bool StartsSection(PdfSource source, long offset)
    {
        if (offset < 0 || offset >= source.Length) return false;
        var lexer = new PdfLexer(source, offset);
        lexer.SkipWhitespace();
        if (lexer.IsKeywordAt(lexer.Position, "xref")) return true;
        var a = lexer.Next();
        var b = lexer.Next();
        var c = lexer.Next();
        return a.Kind == PdfTokenKind.Integer && b.Kind == PdfTokenKind.Integer && c.IsKeyword("obj");
    }

    private static PdfDictionary ReadSection(PdfSource source, long offset, XRefTable table, long headerOffset)
    {
        var lexer = new PdfLexer(source, offset);
        lexer.SkipWhitespace();
        if (!lexer.IsKeywordAt(lexer.Position, "xref"))
            return ReadStreamSection(source, offset, table);

        lexer.Next();
        var freed = ReadTable(lexer, table);
        var trailerToken = lexer.Next();
        if (!trailerToken.IsKeyword("trailer"))
            throw new PdfException(Tr.T("Nach der Querverweistabelle fehlt „trailer“."));
        if (new PdfParser(lexer).ParseObject() is not PdfDictionary trailer)
            throw new PdfException(Tr.T("Trailer ist kein Dictionary."));

        // Hybrid file: objects in object streams are listed in an additional cross-reference stream
        if (trailer.GetRaw(PdfName.XRefStm) is PdfInteger { Value: >= 0 } stm)
        {
            try
            {
                // the stream belongs to this section: its free entries hide older ones if the section has older ones (its /Prev stands in
                // the trailer of the table, the stream itself has none in a hybrid file; ISO 32000-2, 7.5.8.4). Also read where the section
                // is the main one of the file, whose trailer ISO 32000-1, 7.5.8.4 forbids to carry /XRefStm (S-A A309).
                ReadStreamSection(source, Locate(source, stm.Value, headerOffset), table, olderSections: trailer.ContainsKey(PdfName.Prev), hidden: true,
                    freedBySection: freed);
            }
            catch (PdfException)
            {
                // Only a supplement; without it, at most objects are missing that the repair finds later
            }
        }
        return trailer;
    }

    /// <summary>Classic table: subsections "start count", then "offset generation n|f" per object. Read token by token, so entries that are
    /// not exactly 20 bytes long, other line ends and comments between the entries are read as common writers produce them (S-A A79).</summary>
    /// <returns>The numbers this table set as free (no newer section had an entry for them); null if none.</returns>
    private static HashSet<int>? ReadTable(PdfLexer lexer, XRefTable table)
    {
        HashSet<int>? freed = null;
        var firstSection = true;
        while (true)
        {
            var position = lexer.Position;
            var startToken = lexer.Next();
            if (startToken.Kind != PdfTokenKind.Integer)
            {
                lexer.Position = position;
                return freed;
            }
            var countToken = lexer.Next();
            if (countToken.Kind != PdfTokenKind.Integer || countToken.Integer < 0)
                throw new PdfException(Tr.T("Querverweistabelle kaputt."));

            var start = startToken.Integer;
            for (long i = 0; i < countToken.Integer; i++)
            {
                var offsetToken = lexer.Next();
                var genToken = lexer.Next();
                var typeToken = lexer.Next();
                if (offsetToken.Kind != PdfTokenKind.Integer || genToken.Kind != PdfTokenKind.Integer || typeToken.Kind != PdfTokenKind.Keyword)
                    throw new PdfException(Tr.T("Querverweistabelle kaputt."));

                // Common error: the first subsection starts at 1 although the entry for object 0 is present (S-A A05)
                if (firstSection && i == 0 && start == 1 && typeToken.IsKeyword("f") && genToken.Integer == 65535)
                    start = 0;

                var number = start + i;
                if (number is < 0 or > PdfLimits.MaxObjectNumber) continue;
                var entry = typeToken.IsKeyword("n")
                    ? new XRefEntry(XRefEntryType.InFile, offsetToken.Integer, (int)Math.Clamp(genToken.Integer, 0, 65535))
                    : new XRefEntry(XRefEntryType.Free, 0, 0);
                // Offset 0 for "n" is nonsense (the header is there): treat it as free (S-A A79)
                if (entry.Type == XRefEntryType.InFile && entry.Offset <= 0) entry = new XRefEntry(XRefEntryType.Free, 0, 0);
                if (table.AddIfMissing((int)number, entry) && entry.Type == XRefEntryType.Free && number > 0) (freed ??= []).Add((int)number);
            }
            firstSection = false;
        }
    }

    /// <summary>Cross-reference stream (ISO 32000-2, 7.5.8): /W, /Index, entries of type 0/1/2.</summary>
    /// <param name="olderSections">Whether older sections follow this one (free entries hide theirs); null: the stream's own /Prev says so.</param>
    /// <param name="hidden">The stream stands behind /XRefStm of a hybrid-reference file: the objects it lists in use are noted as
    /// <see cref="XRefTable.Hidden"/>.</param>
    /// <param name="freedBySection">The numbers the table of the same section set as free (a stream behind /XRefStm only): an entry of the
    /// stream that lists such a number in use replaces the free one. ISO 32000-1, 7.5.8.4 has a hidden object carry a free entry in a table
    /// and its real one in the stream; it expects the free one in an older section, but a file that puts both into one section means the same,
    /// and a reader that let the free entry win would show none of the hidden objects — measured: a reference reader shows the page of such
    /// a file (S-A A309; docs/FEHLERGEDAECHTNIS.md, No. 1399). An entry the table lists in use stays before the stream's.</param>
    private static PdfDictionary ReadStreamSection(PdfSource source, long offset, XRefTable table, bool? olderSections = null, bool hidden = false,
        HashSet<int>? freedBySection = null)
    {
        var parsed = new PdfParser(new PdfLexer(source)).ParseIndirectObject(offset);
        if (parsed?.Value is not PdfStream stream || !stream.Dictionary.IsType(PdfName.XRef))
            throw new PdfException(Tr.T("Kein Querverweis-Stream an der angegebenen Stelle."));

        var dict = stream.Dictionary;
        // a damaged stream is no cross-reference section: its entries end where the damage begins, and the objects behind it would be
        // missing without a word — then the cross-references count as unreadable and are rebuilt from the file, as for any other damage
        // (ISO 32000-2, 7.5.8; S-A A06; docs/FEHLERGEDAECHTNIS.md, No. 797 — a file of a public test collection showed no page, other readers its one)
        var decoded = StreamFilters.Decode(source.ReadBytes(stream.DataOffset, stream.DataLength), dict);
        if (decoded.Truncated) throw new PdfException(Tr.T("Querverweis-Stream beschädigt."));
        var data = decoded.Data;
        // all sections together: no more than one stream may decode to, or 64 times the file — streams whose data overlap could otherwise
        // have the same decompression bomb decoded once per section (docs/FEHLERGEDAECHTNIS.md, No. 749); then the table is not believed
        table.DecodedBytes += data.Length;
        if (table.DecodedBytes > Math.Max(PdfLimits.MaxDecodedStreamBytes, 64 * source.Length))
            throw new PdfLimitException(Tr.T("Querverweis-Ströme entpacken zusammen zu groß ({0} MB).", table.DecodedBytes >> 20));

        var w = dict.GetArray(PdfName.W);
        if (w is null || w.Count < 3) throw new PdfException(Tr.T("Querverweis-Stream ohne gültiges /W."));
        int w1 = Width(w, 0), w2 = Width(w, 1), w3 = Width(w, 2);
        var entryLength = w1 + w2 + w3;
        if (entryLength == 0) throw new PdfException(Tr.T("Querverweis-Stream ohne gültiges /W."));

        var size = dict.GetInteger(PdfName.Size) ?? 0;
        var index = dict.GetArray(PdfName.Index);
        var ranges = new List<(long Start, long Count)>();
        // the pairs in the order they stand, also where they do not ascend (ISO 32000-2, 7.5.8.2, Table 17 asks for ascending ones;
        // read as common readers do, S-A A116); the writer always writes them ascending
        if (index is { Count: >= 2 })
        {
            for (var i = 0; i + 1 < index.Count; i += 2)
                ranges.Add(((long)(index.GetNumber(i) ?? 0), (long)(index.GetNumber(i + 1) ?? 0)));
        }
        else
        {
            ranges.Add((0, size));
        }

        // a free entry only hides the entry of an older section: without one there is nothing to hide (No. 744)
        var hidesOlder = olderSections ?? dict.ContainsKey(PdfName.Prev);
        long pos = 0;
        foreach (var (start, count) in ranges)
        {
            // object numbers beyond ISO 32000-2, Annex C do not exist: their entries are passed over in one step (a decompression bomb of
            // free entries took 2 GB from a file of 114 KB; docs/FEHLERGEDAECHTNIS.md, No. 744)
            var usable = start > PdfLimits.MaxObjectNumber || count <= 0 ? 0 : Math.Min(count, PdfLimits.MaxObjectNumber + 1L - Math.Max(0, start));
            for (long i = 0; i < usable && pos + entryLength <= data.Length; i++, pos += entryLength)
            {
                var at = (int)pos;
                var type = w1 == 0 ? 1 : Field(data, at, w1);
                var f2 = Field(data, at + w1, w2);
                var f3 = Field(data, at + w1 + w2, w3);
                var number = start + i;
                if (number is < 0 or > int.MaxValue) continue;
                var entry = type switch
                {
                    1 when f2 > 0 => new XRefEntry(XRefEntryType.InFile, f2, (int)Math.Clamp(f3, 0, 65535)),
                    2 when f2 >= 0 => new XRefEntry(XRefEntryType.Compressed, f2, (int)Math.Clamp(f3, 0, int.MaxValue)),
                    _ => new XRefEntry(XRefEntryType.Free, 0, 0),
                };
                if (entry.Type == XRefEntryType.Free && !hidesOlder)
                {
                    table.MarkFree((int)number);
                    continue;
                }
                // a number that two ranges of /Index name (ISO 32000-2, 7.5.8.2, Table 17: the ranges do not overlap) keeps the row read
                // first, as a number of a newer section keeps its entry (S-A A307)
                var replaces = entry.Type != XRefEntryType.Free && freedBySection?.Remove((int)number) == true;
                if (replaces) table.Replace((int)number, entry);
                if ((replaces || table.AddIfMissing((int)number, entry)) && hidden && entry.Type != XRefEntryType.Free) table.MarkHidden((int)number);
            }
            // the entries beyond ISO 32000-2, Annex C are passed over without multiplying the count of the file: a count near 2^62 made the
            // position negative and the next range read before the data (probe of M3, 23.11.2026, B11)
            if (count > usable && count - usable >= (data.Length - pos) / entryLength) break;
            if (count > usable) pos += (count - usable) * entryLength;
            if (pos >= data.Length) break;
        }
        return dict;
    }

    /// <summary>
    /// The width of a field in bytes (ISO 32000-2, 7.5.8.2, Table 17, /W). The standard sets no upper bound: a wider field is read at
    /// its width — cutting it to what a number holds made every following entry be read shifted (docs/FEHLERGEDAECHTNIS.md, No. 1374).
    /// Bounded only so that the three widths add up without overflow; an entry longer than the data yields no entry anyway.
    /// </summary>
    private static int Width(PdfArray w, int i) => (int)Math.Clamp(w.GetNumber(i) ?? 0, 0, int.MaxValue / 4);

    /// <summary>
    /// The value of a field, the high-order byte first. A field wider than eight bytes has leading zero bytes in any file that can
    /// exist; a value that does not fit is -1, which no entry accepts as an offset, a number or a type — the entry counts as free.
    /// </summary>
    private static long Field(byte[] data, int pos, int width)
    {
        long value = 0;
        for (var i = 0; i < width; i++)
        {
            if (value >> 55 != 0) return -1;
            value = (value << 8) | data[pos + i];
        }
        return value;
    }
}

/// <summary>
/// Rebuilds the cross-references when they are missing or wrong: searches the whole file for "n g obj", takes the
/// last occurrence of numbers that appear several times (later updates), collects trailers and cross-reference
/// streams for /Root, /Info, /Encrypt, /ID and /Size, and records the object streams (the document registers their
/// contents afterwards). Used only when the cross-references are unreadable or point to the wrong place (S-A A06).
/// </summary>
public static class XRefRebuilder
{
    private static readonly byte[] Obj = "obj"u8.ToArray();
    private static readonly byte[] Trailer = "trailer"u8.ToArray();

    /// <summary>Rebuilds the cross-references by scanning the file.</summary>
    /// <param name="source">The file contents.</param>
    /// <returns>The rebuilt table, with <see cref="XRefTable.Rebuilt"/> set; empty if no object was found.</returns>
    /// <remarks>Reads the whole file twice; the cost grows with the file size.</remarks>
    public static XRefTable Rebuild(PdfSource source)
    {
        var table = new XRefTable { Rebuilt = true };
        var objectStreams = new List<int>();
        PdfDictionary? lastTrailer = null;
        // every dictionary merged into the trailer, in that order (to fall back on an older one whose /Root is a catalogue, No. 813)
        var merged = new List<PdfDictionary>();

        // 1. All "n g obj"; a number found again takes the later definition, as for a later update (S-A A106)
        var starts = new List<long>();
        for (var at = source.IndexOf(Obj, 0); at >= 0; at = source.IndexOf(Obj, at + Obj.Length))
        {
            if (PdfLexer.IsRegular(source.At(at + 3)) || (at > 0 && PdfLexer.IsRegular(source.At(at - 1)) && !IsDigit(source.At(at - 1))))
                continue;
            if (FindObjectStart(source, at) is { } start && (starts.Count == 0 || start > starts[^1])) starts.Add(start);
        }
        // an object is read up to where the next one begins, and again over the whole file where it does not end there (ReadObject): a
        // literal string that is never closed would otherwise run to the end of the file once per object (docs/FEHLERGEDAECHTNIS.md,
        // No. 1401), and a text like a head inside a stream or a string is no object (No. 1403)
        var readPast = PdfLimits.ReadPastNextObject(source.Length);
        for (var i = 0; i < starts.Count; i++)
        {
            var start = starts[i];
            var lexer = new PdfLexer(source, start);
            var number = lexer.Next();
            var generation = lexer.Next();
            if (number.Integer is <= 0 or > int.MaxValue) continue;   // object 0 is no object (No. 1008)
            table.Entries[(int)number.Integer] = new XRefEntry(XRefEntryType.InFile, start, (int)Math.Clamp(generation.Integer, 0, 65535));

            // Cross-reference streams carry trailer keys, object streams carry further objects
            try
            {
                var parsed = ReadObject(source, starts, start, ref readPast, static l => new PdfParser(l));
                if (parsed?.Value is PdfStream s)
                {
                    if (s.Dictionary.IsType(PdfName.XRef))
                    {
                        lastTrailer = Merge(lastTrailer, s.Dictionary);
                        merged.Add(s.Dictionary);
                    }
                    else if (s.Dictionary.IsType(PdfName.ObjStm)) objectStreams.Add((int)number.Integer);
                }
                else if (parsed?.Value is PdfDictionary d && d.IsType(PdfName.Catalog) && lastTrailer?.GetRaw(PdfName.Root) is null)
                {
                    var lone = new PdfDictionary();
                    lone.Set(PdfName.Root, new PdfReference(parsed.Value.Id));
                    lastTrailer = Merge(lastTrailer, lone);
                    merged.Add(lone);
                }
            }
            catch (PdfException)
            {
                // Damaged object: it stays in the table; reading it then yields null
            }
        }

        // 2. All "trailer" dictionaries; the last one with /Root wins. Each is read up to the next "trailer", and again over the whole file
        // where it does not end there (ReadTrailer; No. 1401, 1403)
        for (var at = source.IndexOf(Trailer, 0); at >= 0;)
        {
            var from = at + Trailer.Length;
            var next = source.IndexOf(Trailer, from);
            at = next;
            try
            {
                if (ReadTrailer(source, from, next, ref readPast) is PdfDictionary d && d.GetRaw(PdfName.Root) is not null)
                {
                    lastTrailer = Merge(lastTrailer, d);
                    merged.Add(d);
                }
            }
            catch (PdfException)
            {
            }
        }

        // the /Root that wins must name a catalogue: in a damaged later update it can name an object of an older revision under the same
        // number (issue9418: the information dictionary) — then the newest trailer whose /Root is a catalogue wins, with its own /Info,
        // /Encrypt and /ID, as reference readers choose; before, the copy got the information as its catalogue and lost the outline (No. 813).
        // Each object is looked at once: thousands of trailers can name the same damaged object, which was otherwise read again for each of
        // them — over the rest of the file when it is the last object (No. 1404)
        var looked = new Dictionary<int, bool>();
        if (lastTrailer is not null && !NamesCatalogue(source, starts, table, lastTrailer.GetRaw(PdfName.Root), looked, ref readPast))
            for (var i = merged.Count - 2; i >= 0; i--)
            {
                if (merged[i].GetRaw(PdfName.Root) is not { } root || !NamesCatalogue(source, starts, table, root, looked, ref readPast)) continue;
                // up to the chosen one: older trailers fill what it leaves out, nothing comes from the newer revision that is not read
                lastTrailer = null;
                for (var k = 0; k <= i; k++) lastTrailer = Merge(lastTrailer, merged[k]);
                break;
            }

        table.Trailer = lastTrailer ?? new PdfDictionary();
        table.Trailer.Remove(PdfName.Prev);
        table.Trailer.Remove(PdfName.XRefStm);

        // 3. The document registers objects in object streams as soon as it can decrypt
        table.ObjectStreams.AddRange(objectStreams);
        return table;
    }

    /// <summary>Newer values of /Root, /Info, /Encrypt, /ID and /Size override older ones (the file is read from the start).</summary>
    private static PdfDictionary Merge(PdfDictionary? older, PdfDictionary newer)
    {
        var result = new PdfDictionary();
        if (older is not null)
            foreach (var (k, v) in older.Entries) result.Set(k, v);
        foreach (var key in new[] { PdfName.Root, PdfName.Info, PdfName.Encrypt, PdfName.ID, PdfName.Size })
            if (newer.GetRaw(key) is { } value) result.Set(key, value);
        return result;
    }

    /// <summary>
    /// /Root names a catalogue: a dictionary with /Type /Catalog or /Pages. An object that is not directly in the file (in an object stream,
    /// registered only later) cannot be looked at here and counts as one; a damaged object, a stream or anything else does not. The answer
    /// for an object read from the file is kept in <paramref name="looked"/> by its number, so that each object is read once
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1404).
    /// </summary>
    private static bool NamesCatalogue(PdfSource source, List<long> starts, XRefTable table, PdfObject? root, Dictionary<int, bool> looked,
        ref long readPast)
    {
        if (root is PdfDictionary direct) return IsCatalogue(direct);
        if (root is not PdfReference r) return false;
        if (!table.Entries.TryGetValue(r.Id.Number, out var entry) || entry.Type != XRefEntryType.InFile) return true;
        if (looked.TryGetValue(r.Id.Number, out var known)) return known;
        bool found;
        try
        {
            found = ReadObject(source, starts, entry.Offset, ref readPast, static l => new PdfParser(l))?.Value is PdfDictionary d && IsCatalogue(d);
        }
        catch (PdfException)
        {
            found = false;
        }
        looked[r.Id.Number] = found;
        return found;

        static bool IsCatalogue(PdfDictionary d) => d.IsType(PdfName.Catalog) || d.ContainsKey(PdfName.Pages);
    }

    private static bool IsDigit(int c) => c is >= '0' and <= '9';

    /// <summary>
    /// The source up to the first of the sorted <paramref name="starts"/> behind <paramref name="at"/>, or the whole source if none follows.
    /// Objects never overlap (ISO 32000-2, 7.5.3: each ends with endobj, the next follows), so an object read from the file ends at the
    /// latest where the next begins; read without that bound, a literal string that is never closed (7.3.4.2) runs to the end of the file —
    /// once per object, so that a crafted file of 1 MB took minutes (docs/FEHLERGEDAECHTNIS.md, No. 1401).
    /// </summary>
    /// <param name="source">The file.</param>
    /// <param name="starts">Places where an object head stands, in ascending order.</param>
    /// <param name="at">The place of the object to read.</param>
    /// <returns>The bounded source; disposing it releases nothing.</returns>
    internal static PdfSource UpTo(PdfSource source, IReadOnlyList<long> starts, long at)
    {
        int low = 0, high = starts.Count;
        while (low < high)
        {
            var middle = (low + high) >>> 1;
            if (starts[middle] <= at) low = middle + 1;
            else high = middle;
        }
        return low < starts.Count ? source.Prefix(starts[low]) : source;
    }

    /// <summary>
    /// Reads the object at <paramref name="at"/> up to the next of the <paramref name="starts"/> and, where it does not end there — with
    /// „endobj“, a stream also with „endstream“ behind its data —, again over the whole <paramref name="source"/> while
    /// <paramref name="readPast"/> lasts. Objects never overlap (ISO 32000-2, 7.5.3), but a text like an object head can stand inside one,
    /// in the data of a stream or in a literal string (an embedded PDF stored without filter); read only up to it, the object would lose
    /// what follows (docs/FEHLERGEDAECHTNIS.md, No. 1403). The allowance holds what the second readings read beyond the bound: a literal
    /// string that is never closed (7.3.4.2) reads to the end of the file, and once the allowance is spent such objects keep what stands
    /// up to the next head — read without the bound, a crafted file of 431 KB took 15 s (No. 1401).
    /// </summary>
    /// <param name="source">The file.</param>
    /// <param name="starts">Places where an object head stands, in ascending order.</param>
    /// <param name="at">The place of the object to read.</param>
    /// <param name="readPast">The bytes the objects of the file may still read beyond the bound (<see cref="PdfLimits.ReadPastNextObject"/>);
    /// lowered by what this reading takes, also from several threads.</param>
    /// <param name="parserOn">A parser over a lexer, with the resolver and the decryption of the caller.</param>
    /// <returns>The identifier and the object, or null if no indirect object starts there.</returns>
    /// <exception cref="PdfException">The object cannot be read.</exception>
    internal static (PdfObjectId Id, PdfObject Value)? ReadObject(PdfSource source, IReadOnlyList<long> starts, long at, ref long readPast,
        Func<PdfLexer, PdfParser> parserOn)
    {
        var bounded = UpTo(source, starts, at);
        if (bounded.Length >= source.Length) return parserOn(new PdfLexer(source)).ParseIndirectObject(at);
        try
        {
            var first = parserOn(new PdfLexer(bounded));
            var found = first.ParseIndirectObject(at);
            if (Interlocked.Read(ref readPast) <= 0) return found;
            if (found is { } f && (f.Value is not PdfStream s || PdfParser.EndsWithEndStream(bounded, s.DataOffset + s.DataLength))
                && first.Lexer.Next().IsKeyword("endobj"))
                return found;
        }
        catch (PdfException ex) when (ex is not PdfLimitException && Interlocked.Read(ref readPast) > 0)
        {
            // cut short by the bound, perhaps: read again without it
        }
        var whole = parserOn(new PdfLexer(source));
        try
        {
            return whole.ParseIndirectObject(at);
        }
        finally
        {
            Interlocked.Add(ref readPast, -Math.Max(0, whole.Lexer.Position - bounded.Length));
        }
    }

    /// <summary>The value behind „trailer“ at <paramref name="from"/>, read up to the next „trailer“ at <paramref name="next"/> (−1: none) and,
    /// where it does not end before it, again over the whole file while <paramref name="readPast"/> lasts — as <see cref="ReadObject"/>: the
    /// word inside a string of the dictionary is no trailer (docs/FEHLERGEDAECHTNIS.md, No. 1401 and 1403).</summary>
    private static PdfObject ReadTrailer(PdfSource source, long from, long next, ref long readPast)
    {
        if (next < from) return new PdfParser(new PdfLexer(source, from)).ParseObject();
        try
        {
            var first = new PdfLexer(source.Prefix(next), from);
            var value = new PdfParser(first).ParseObject();
            if (first.Position < next || Interlocked.Read(ref readPast) <= 0) return value;
        }
        catch (PdfException ex) when (ex is not PdfLimitException && Interlocked.Read(ref readPast) > 0)
        {
            // cut short by the bound, perhaps: read again without it
        }
        var whole = new PdfLexer(source, from);
        try
        {
            return new PdfParser(whole).ParseObject();
        }
        finally
        {
            Interlocked.Add(ref readPast, -Math.Max(0, whole.Position - next));
        }
    }

    /// <summary>Whether an object head "n g obj" stands at a place: digits, white space, digits, white space, "obj" and no regular character
    /// behind it — read byte by byte, so that no token behind the place is read (a literal string there would run on).</summary>
    /// <param name="source">The file.</param>
    /// <param name="at">The place.</param>
    /// <returns>True if the head stands there.</returns>
    internal static bool IsObjectHead(PdfSource source, long at)
    {
        if (at < 0) return false;
        var p = at;
        bool Digits(int most)
        {
            var begin = p;
            while (p - begin < most && IsDigit(source.At(p))) p++;
            return p > begin && !IsDigit(source.At(p));
        }
        bool Space()
        {
            var begin = p;
            while (p - begin < 64 && PdfLexer.IsWhitespace(source.At(p))) p++;
            return p > begin;
        }
        return Digits(10) && Space() && Digits(5) && Space()
               && source.At(p) == 'o' && source.At(p + 1) == 'b' && source.At(p + 2) == 'j' && !PdfLexer.IsRegular(source.At(p + 3));
    }

    /// <summary>Goes back from "obj" over "n g " and returns the start of n.</summary>
    private static long? FindObjectStart(PdfSource source, long objAt)
    {
        var p = objAt - 1;
        while (p >= 0 && PdfLexer.IsWhitespace(source.At(p))) p--;
        var genEnd = p;
        while (p >= 0 && IsDigit(source.At(p))) p--;
        if (p == genEnd || p < 0 || !PdfLexer.IsWhitespace(source.At(p))) return null;
        while (p >= 0 && PdfLexer.IsWhitespace(source.At(p))) p--;
        var numEnd = p;
        while (p >= 0 && IsDigit(source.At(p))) p--;
        if (p == numEnd) return null;
        if (p >= 0 && PdfLexer.IsRegular(source.At(p))) return null;
        return p + 1;
    }
}

/// <summary>Object streams (ISO 32000-2, 7.5.7): /N objects, with a header of "number offset" pairs; the objects start at /First.</summary>
public static class ObjectStreamReader
{
    /// <summary>Reads the header: number and position (relative to /First) of each object.</summary>
    /// <param name="data">The decoded stream data.</param>
    /// <param name="dict">The stream dictionary.</param>
    /// <returns>The pairs in header order; reading stops at the first pair that is not two integers and at /First, where the objects begin.</returns>
    /// <remarks>
    /// /N is clamped to 10,000,000 against crafted files. A stream whose /N is higher than the pairs its header holds is read with the pairs
    /// it has (ISO 32000-2, 7.5.7, Table 16 makes /N their number; S-A A306): the header ends at /First, so that an object made of
    /// integers is never taken for a further pair (docs/FEHLERGEDAECHTNIS.md, No. 1400).
    /// </remarks>
    public static List<(int Number, long Offset)> Header(byte[] data, PdfDictionary dict)
    {
        var n = (int)Math.Clamp(dict.GetInteger(PdfName.N) ?? 0, 0, 10_000_000);
        var first = dict.GetInteger(PdfName.First) is > 0 and var f ? f : long.MaxValue;
        var lexer = new PdfLexer(PdfSource.FromBytes(data));
        var result = new List<(int, long)>(Math.Min(n, 100_000));
        for (var i = 0; i < n; i++)
        {
            lexer.SkipWhitespace();
            if (lexer.Position >= first) break;
            var number = lexer.Next();
            var offset = lexer.Next();
            if (number.Kind != PdfTokenKind.Integer || offset.Kind != PdfTokenKind.Integer) break;
            if (number.Integer is < 0 or > int.MaxValue) continue;
            result.Add(((int)number.Integer, offset.Integer));
        }
        return result;
    }
}
