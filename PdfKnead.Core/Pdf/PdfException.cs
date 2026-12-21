namespace PdfKnead.Core.Pdf;

/// <summary>
/// Thrown when a file is not a PDF or is so damaged that even the repair finds nothing usable.
/// The message is localised and can be shown to the user as it is.
/// </summary>
public class PdfException : Exception
{
    /// <summary>Creates the exception with a localised message.</summary>
    /// <param name="message">The localised message.</param>
    public PdfException(string message) : base(message) { }

    /// <summary>Creates the exception with a localised message and the exception that caused it.</summary>
    /// <param name="message">The localised message.</param>
    /// <param name="inner">The underlying exception.</param>
    public PdfException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>Thrown when the file is encrypted and needs a password, or the given password is wrong.</summary>
/// <param name="message">The localised message.</param>
/// <param name="wrongPassword">True if a password was given but does not match.</param>
public sealed class PdfPasswordException(string message, bool wrongPassword) : PdfException(message)
{
    /// <summary>True if a password was given but does not match; false if none was given.</summary>
    public bool WrongPassword { get; } = wrongPassword;
}

/// <summary>
/// Thrown when an attachment is encrypted with a password of its own (only the attachments are encrypted, /EFF with AuthEvent EFOpen) and
/// cannot be carried over without it: the caller may ask for that password (<see cref="Document.PdfDocument.UnlockAttachments"/>) and try
/// again (decided on 4.11.2026; docs/FEHLERGEDAECHTNIS.md, No. 459).
/// </summary>
/// <param name="message">The localised message.</param>
public sealed class PdfAttachmentsLockedException(string message) : PdfException(message);

/// <summary>
/// Thrown when a document is encrypted for recipients (a public-key handler, ISO 32000-2, 7.6.5) and no certificate at hand — in the user's
/// certificate store or given — opens it: the caller may ask for a certificate file with its private key and try again
/// (docs/FEHLERGEDAECHTNIS.md, No. 1117).
/// </summary>
/// <param name="filter">The name of the handler (/Filter).</param>
public sealed class PdfRecipientException(string filter)
    : PdfException(Localization.Tr.T("Diese Datei ist für bestimmte Empfänger verschlüsselt ({0}); ein passendes Zertifikat mit privatem Schlüssel wurde nicht gefunden.", filter))
{
    /// <summary>The name of the handler (/Filter).</summary>
    public string Filter { get; } = filter;
}

/// <summary>Thrown when a protective limit is exceeded (nesting depth, decoded size, …).</summary>
/// <param name="message">The localised message.</param>
public sealed class PdfLimitException(string message) : PdfException(message);

/// <summary>Limits that protect against damaged or malicious files.</summary>
public static class PdfLimits
{
    /// <summary>Maximum nesting depth of arrays and dictionaries.</summary>
    public const int MaxNesting = 256;

    private static long? _maxDecodedStreamBytes;

    /// <summary>Maximum size of a stream after decoding, in bytes (protection against decompression bombs).</summary>
    /// <remarks>
    /// <see cref="Budget"/> with the ceiling 1 GiB and at least 256 MiB (docs/FEHLERGEDAECHTNIS.md, No. 743); setting it fixes the value (tests).
    /// Exceeding it throws <see cref="PdfLimitException"/>.
    /// </remarks>
    public static long MaxDecodedStreamBytes
    {
        get => _maxDecodedStreamBytes ?? Budget(1L << 30, 256L << 20);
        set => _maxDecodedStreamBytes = value;
    }

    /// <summary>Makes <see cref="MaxDecodedStreamBytes"/> follow <see cref="Budget"/> again after a fixed value (tests).</summary>
    internal static void DynamicStreamLimit() => _maxDecodedStreamBytes = null;

    private static long? _maxDecodedBytesHeld;

    /// <summary>
    /// The most decoded data the program holds in large buffers at once, across all documents and threads: half of what the runtime gives the
    /// program, and at least twice <see cref="MaxDecodedStreamBytes"/> — a stream at its limit is decoded into a buffer that is doubled while
    /// needed, and the parts of /Contents are put together into one more (docs/FEHLERGEDAECHTNIS.md, No. 1003). Setting it fixes the value
    /// (tests). Exceeding it throws <see cref="PdfLimitException"/>, as a single stream above its limit does.
    /// </summary>
    public static long MaxDecodedBytesHeld
    {
        get => _maxDecodedBytesHeld ?? Math.Max(2 * MaxDecodedStreamBytes, Available() / 2);
        set => _maxDecodedBytesHeld = value;
    }

    /// <summary>Makes <see cref="MaxDecodedBytesHeld"/> follow the memory again after a fixed value (tests).</summary>
    internal static void DynamicHeldLimit() => _maxDecodedBytesHeld = null;

    /// <summary>
    /// The memory one large piece of work may take — an image at full size, a decoded stream, a stage of a transformation: a quarter of what the
    /// runtime gives the program (the memory of the machine, or a limit set for the process), between <paramref name="floor"/> and the fixed
    /// <paramref name="ceiling"/> of the purpose (decided on 11.11.2026: dynamic with a fixed ceiling; docs/FEHLERGEDAECHTNIS.md,
    /// No. 743). These are budgets for real, large data; what a crafted file claims is caught before by limits of the format.
    /// </summary>
    /// <param name="ceiling">The most, whatever the machine.</param>
    /// <param name="floor">The least, also on a small machine (not above the ceiling).</param>
    public static long Budget(long ceiling, long floor = 64L << 20) => Budget(ceiling, floor, Available());

    internal static long Budget(long ceiling, long floor, long available) => Math.Clamp(available / 4, Math.Min(floor, ceiling), ceiling);

    // what the runtime gives the program does not change while it runs (the machine's memory, or the limit the process was started with):
    // asked once — the budgets are read in loops, and asking each time made decoding a large stream several times slower. Before the first
    // collection the runtime does not report it: one collection of the youngest generation makes it known (about a millisecond, once). Before,
    // 8 GB were assumed until then — a file opened right after the start got the limits of a large machine, also on a small one or in a process
    // limited to 3.5 GB, which then ran out of memory (docs/FEHLERGEDAECHTNIS.md, No. 1003). 8 GB stay only where the runtime never tells
    private static long _available;

    private static long Available()
    {
        if (Interlocked.Read(ref _available) is > 0 and var known) return known;
        var available = Ask(() => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, () => GC.Collect(0, GCCollectionMode.Forced, blocking: true));
        if (available <= 0) return 8L << 30;
        Interlocked.Exchange(ref _available, available);
        return available;
    }

    /// <summary>What the runtime reports; where it reports nothing yet, again after one collection.</summary>
    internal static long Ask(Func<long> report, Action collect)
    {
        var available = report();
        if (available > 0) return available;
        collect();
        return report();
    }

    /// <summary>
    /// How many different problems noticed while reading a document are kept for the user; further ones are counted as „more“, not
    /// listed (ISO 32000-2, I.2, sentence 12). Far above what a damaged real file produces, and small enough for a list a person reads.
    /// </summary>
    public const int MaxProblems = 50;

    /// <summary>How many names taken from a file one notice lists (kinds of requirement, …).</summary>
    public const int MaxNamesInNotice = 8;

    /// <summary>How many entries of the catalogue's /Requirements are looked at when a file is opened.</summary>
    public const int MaxRequirementsRead = 1024;

    /// <summary>Maximum length of a chain of /Prev references (incremental updates).</summary>
    public const int MaxXRefSections = 4096;

    /// <summary>
    /// How far the objects of a file may be read, all together, beyond the place where the next object begins: this many times the length
    /// of the file, plus a megabyte (<see cref="ReadPastNextObject"/>). An object is read up to the next object head first; where it does
    /// not end there, a text like a head stands inside it — in a stream or a string — and it is read again over the whole file. A literal
    /// string that is never closed reads to the end of the file each time; once the allowance is spent, such an object keeps what stands up
    /// to the next head (docs/FEHLERGEDAECHTNIS.md, No. 1401 and 1403). A file whose objects hold such texts reads each of them about once.
    /// </summary>
    public const int ReadPastNextObjectFactor = 8;

    /// <summary>The allowance of <see cref="ReadPastNextObjectFactor"/> for a file of <paramref name="length"/> bytes.</summary>
    /// <param name="length">The length of the file in bytes.</param>
    /// <returns>The number of bytes the objects of the file may read beyond the next object head.</returns>
    public static long ReadPastNextObject(long length) => ReadPastNextObjectFactor * Math.Max(0, length) + (1L << 20);

    /// <summary>Highest object number an appended update may use (ISO 32000-2:2020, Annex C: at most 8,388,607 indirect objects).</summary>
    public const int MaxObjectNumber = 8_388_607;

    /// <summary>
    /// The largest byte offset an entry of a classic cross-reference table can name: ten decimal digits (ISO 32000-2, 7.5.4;
    /// ISO 32000-1, Annex C.2, where the limit of 10^10 bytes for a file with such a table is stated). A cross-reference stream
    /// has no such limit.
    /// </summary>
    public const long MaxTableOffset = 9_999_999_999;

    /// <summary>The byte offset of an object as an entry of a classic cross-reference table may name it.</summary>
    /// <param name="offset">The offset of the object from the start of the file.</param>
    /// <returns>The offset, unchanged.</returns>
    /// <exception cref="PdfLimitException">The offset has more than ten digits: the table cannot name it, and a shortened
    /// entry would point to another place of the file (docs/FEHLERGEDAECHTNIS.md, No. 1356).</exception>
    public static long TableOffset(long offset) => offset is >= 0 and <= MaxTableOffset
        ? offset
        : throw new PdfLimitException(Localization.Tr.T("Die Datei wird größer als 10 GB und lässt sich so nicht speichern: die Querverweistabelle fasst so große Abstände nicht."));

    /// <summary>
    /// The bytes of a string the program writes into a content stream itself: the length a reader has to take there
    /// (ISO 32000-1, Annex C.2, Table C.1; a longer text is written as several strings).
    /// </summary>
    public const int MaxOwnContentString = 32767;

    /// <summary>
    /// How many graphics states the operator q may save one above the other while a content stream runs; a q beyond it saves
    /// nothing, and neither does its Q restore. ISO 32000-1, Annex C.2 expects a reader to take 28.
    /// </summary>
    public const int MaxGraphicsStateDepth = 512;

    /// <summary>Maximum depth of the page tree.</summary>
    public const int MaxPageTreeDepth = 128;

    /// <summary>
    /// The most nodes read on the way up along /Parent, from a page through the page tree or from a widget through its fields
    /// (<see cref="Document.ParentChain"/>) — the depth of the page tree.
    /// </summary>
    public const int MaxParentChain = MaxPageTreeDepth;

    /// <summary>Maximum depth of a name tree or number tree below its root (ISO 32000-2, 7.9.6, 7.9.7).</summary>
    public const int MaxTreeDepth = 32;

    /// <summary>The most kids read from one node of a name tree or number tree.</summary>
    public const int MaxTreeKids = 100_000;

    /// <summary>The most pairs and kids a walk through a name tree or number tree reads, unless its caller sets less.</summary>
    public const int MaxTreeItems = 1_000_000;

    /// <summary>
    /// Maximum number of objects that depend on each other while being read (the /Length of a stream points
    /// to a stream whose /Length …). Without a limit, a chain of a few thousand objects would be enough for a
    /// stack overflow, which terminates the process.
    /// </summary>
    public const int MaxResolveDepth = 32;

    /// <summary>Maximum number of colour components (DeviceN) and of function inputs and outputs; the buffers
    /// for them are allocated on the stack.</summary>
    public const int MaxComponents = 32;

    // What follows bounds one thing at several places of the program; what a place does with what lies beyond the limit is its own
    // matter and stands there. A place that takes another number for the same thing has a constant of its own whose name ends in
    // Here: the difference is known and kept, not yet decided (docs/normabgleich/neupruefung/PLAN.md, find Z51).

    /// <summary>The deepest nesting of actions that is followed: along /Next, through arrays of actions and the objects an action names.</summary>
    public const int MaxActionChain = 8;

    /// <summary>The most entries of any one array a walk through all kinds of objects looks at.</summary>
    public const int MaxArrayItems = 100_000;

    /// <summary>The most entries of an /AF array (associated files) that are looked at.</summary>
    public const int MaxAssociatedFiles = 10_000;

    /// <summary>
    /// The widest row of a CCITT fax image that is read (/Columns of ISO 32000-2, 7.4.6, Table 11, an integer without an upper bound):
    /// 1 048 576 pixels; a larger value is read as this. Fax rows are 1 728 to 4 864 pixels wide at the metric resolutions
    /// (ITU-T T.4, 2.1) and 864 to 14 592 at the inch-based ones (ITU-T T.4, 2.2, Table 1).
    /// </summary>
    public const int MaxCcittColumns = 1 << 20;

    /// <summary>
    /// The longest run of one colour the CCITT reader adds up from make-up codes (ITU-T T.4, 4.1.1: the code of 2 560 may repeat):
    /// 1 048 576 pixels, the widest row that is read; a longer run is damage.
    /// </summary>
    public const int MaxCcittRun = MaxCcittColumns;

    /// <summary>
    /// The most operands a content stream parser keeps for the next operator; of more only the last are kept, so values
    /// without an operator do not accumulate. No operator of ISO 32000-2 takes more (the widest take the components of
    /// a colour, <see cref="MaxComponents"/>, and a pattern name).
    /// </summary>
    public const int MaxPendingOperands = 64;

    /// <summary>The deepest nesting of colour spaces (a colour space as the base or alternate of another) that is read.</summary>
    public const int MaxColorSpaceNesting = 8;

    /// <summary>The most streams of a /Contents array that are read.</summary>
    public const int MaxContentParts = 10_000;

    /// <summary>The most indirections followed while a destination is resolved (a named destination, a dictionary with /D).</summary>
    public const int MaxDestinationChain = 4;

    /// <summary>The most entries of /Fields or of the /Kids of one field that are looked at.</summary>
    public const int MaxFieldKids = 10_000;

    /// <summary>
    /// The highest resolution a page is drawn at into a file, in pixels per inch: the page images of the export and the raster of the
    /// command „raster“. A page of A4 at this resolution has about 140 million pixels.
    /// </summary>
    public const int MaxPageImageDpi = 1200;

    /// <summary>The most entries of a list of values or options of a field (/V, /DV, /Opt) that are read.</summary>
    public const int MaxFieldOptions = 10_000;

    /// <summary>The deepest level of the field tree (/Fields and the /Kids of fields) that is followed.</summary>
    public const int MaxFieldTreeDepth = 32;

    /// <summary>The deepest nesting of form XObjects (a form in the resources of a form) that is followed.</summary>
    public const int MaxFormNesting = 8;

    /// <summary>The deepest nesting of halftones (the halftones of the colourants of a type 5 halftone) that is looked at.</summary>
    public const int MaxHalftoneNesting = 4;

    /// <summary>The most entries of the tag table of an ICC profile that are accepted.</summary>
    public const int MaxIccTags = 1000;

    /// <summary>The deepest nesting of boxes of a JPEG 2000 file that is entered.</summary>
    public const int MaxJpxBoxNesting = 8;

    /// <summary>
    /// Symbols a JBIG2 symbol dictionary or text region takes from the dictionaries it refers to, together (ITU-T T.88, 7.4.2.2, 7.4.3.2): a
    /// segment may refer to up to 65 536 segments, the same one again and again, and each time its symbols count once more — a dictionary
    /// of 10 000 symbols referred to 65 536 times made a list of 655 million entries from 128 KB of headers (docs/FEHLERGEDAECHTNIS.md,
    /// No. 1449). Text pages use some thousands.
    /// </summary>
    public const int MaxJbig2Symbols = 1 << 20;

    /// <summary>
    /// The widest and highest JBIG2 page or region, the most rows of a region of unknown height and the most symbol instances of a text region
    /// that are read (ITU-T T.88, 7.4.1.1, 7.4.3.1.4, 7.4.8.1: 32-bit fields): 16 777 216, far beyond a page at 1 200 dpi; more is damage.
    /// </summary>
    public const int MaxJbig2Size = 1 << 24;

    /// <summary>
    /// The widest and highest JBIG2 symbol and height class, the most new symbols of a dictionary, the most instances of an aggregate symbol
    /// and the widest and highest grid of a halftone region that are read (ITU-T T.88, 6.5.5, 6.5.8.2, 7.4.2.1.5, 7.4.5.1.2): 1 048 576.
    /// </summary>
    public const int MaxJbig2SymbolSize = 1 << 20;

    /// <summary>
    /// The most patterns of a JBIG2 pattern dictionary (GRAYMAX + 1; ITU-T T.88, 7.4.4.1.4) that are read: 65 536, so GRAYMAX up to 65 535
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1507).
    /// </summary>
    public const int MaxJbig2Patterns = 1 << 16;

    /// <summary>
    /// The longest JBIG2 symbol code (SBSYMCODELEN; ITU-T T.88, 6.4.10, A.3) whose IAID contexts are made: 24 bits, contexts of 32 MB
    /// (2^(n + 1) bytes). <see cref="MaxJbig2Symbols"/> keeps real codes at 21 bits at most; the bound holds the memory before any symbol is
    /// counted (docs/FEHLERGEDAECHTNIS.md, No. 1450, No. 1507).
    /// </summary>
    public const int MaxJbig2SymbolCodeLength = 24;

    /// <summary>The most segments one JBIG2 segment may refer to that are read (ITU-T T.88, 7.2.4: a count of 29 bits): 65 536.</summary>
    public const int MaxJbig2ReferredSegments = 1 << 16;

    /// <summary>
    /// The most lines of all JBIG2 code table segments of one image together (ITU-T T.88, 7.4.13, B.2): the tables stay until the image is
    /// decoded, and a line costs two bits of input but some 40 bytes of memory — tables of zero bits behind a Flate filter would take
    /// gigabytes (docs/FEHLERGEDAECHTNIS.md, No. 1450). The standard tables have at most 22 lines.
    /// </summary>
    public const int MaxJbig2TableLines = 1 << 16;

    /// <summary>
    /// The longest Huffman code of a JBIG2 code table that is read (ITU-T T.88, B.3 sets no bound; PREFLEN may be up to 255): 32 bits. The
    /// tables of the norm stay below 10; a longer code needs a table more skewed than any encoder writes and is taken as damage.
    /// </summary>
    public const int MaxJbig2PrefixLength = 32;

    /// <summary>The most entries of /Configs (the alternate configurations of the layers) that are looked at.</summary>
    public const int MaxLayerConfigs = 1000;

    /// <summary>The most entries of one list of layers (/OCGs, /Order and its sub-lists, /ON, /OFF, /Locked) that are read.</summary>
    public const int MaxLayerGroups = 100_000;

    /// <summary>The deepest nesting of sub-lists in /Order (the order of the layers) that is read.</summary>
    public const int MaxLayerOrderDepth = 32;

    /// <summary>The most layers in the /OCGs of one membership dictionary that are looked at.</summary>
    public const int MaxMembershipLayers = 10_000;

    /// <summary>The deepest level of the outline that is read.</summary>
    public const int MaxOutlineDepth = 32;

    /// <summary>The most outline items that are read or counted, over all levels.</summary>
    public const int MaxOutlineItems = 100_000;

    /// <summary>The most entries of the /Annots of one page that are looked at.</summary>
    public const int MaxPageAnnotations = 10_000;

    /// <summary>The most steps of the search for the first page the content of a structure element lies on, along its /Pg and its kids.</summary>
    public const int MaxPageSearchSteps = 5000;

    /// <summary>
    /// The most resource dictionaries a walk through the resources of a page and of the forms, patterns and Type 3 fonts in them visits.
    /// </summary>
    public const int MaxResourceDictionaries = 10_000;

    /// <summary>The deepest level of the structure tree a walk follows.</summary>
    public const int MaxStructureDepth = 64;

    /// <summary>The most kids (/K) of one structure element that are looked at.</summary>
    public const int MaxStructureKids = 100_000;

    /// <summary>The most usage application dictionaries of /AS that are applied.</summary>
    public const int MaxUsageApplications = 1000;

    /// <summary>The deepest nesting of a visibility expression (/VE) that is followed.</summary>
    public const int MaxVisibilityExpressionDepth = 32;
}
