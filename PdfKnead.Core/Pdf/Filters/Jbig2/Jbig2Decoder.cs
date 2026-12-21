namespace PdfKnead.Core.Pdf.Filters.Jbig2;

/// <summary>
/// JBIG2Decode (ISO 32000-2, 7.4.7; ITU-T T.88): embedded segments (without file header), plus
/// the shared segments from /JBIG2Globals. Typical for scans from copiers and for PDF files
/// optimised for scans: text as symbol dictionary + text region, images as
/// generic or halftone region. Output like an unfiltered 1-bit image (0 = black).
/// </summary>
internal static class Jbig2Decoder
{
    /// <summary>
    /// Decodes the page and fits it to the image size (missing parts white). For damaged data the result is
    /// what was decoded up to that point, and <paramref name="truncated"/> is set.
    /// </summary>
    public static byte[] Decode(byte[] data, byte[]? globals, int width, int height, ref bool truncated) =>
        Decode(data, globals, width, height, ref truncated, null);

    /// <summary>
    /// <see cref="Decode(byte[], byte[], int, int, ref bool)"/>, and the codes of the deviations from ITU-T T.88 met on the way into
    /// <paramref name="deviations"/> (<see cref="Jbig2Budget.Deviations"/>): those of S-A A318 also set <paramref name="truncated"/>.
    /// </summary>
    internal static byte[] Decode(byte[] data, byte[]? globals, int width, int height, ref bool truncated, ISet<string>? deviations)
    {
        var document = new Document((long)Math.Max(0, width) * Math.Max(0, height), (globals?.Length ?? 0) + (long)data.Length);
        // damaged globals end only the globals: the image stream is still read, and regions that need nothing from the globals are drawn
        // (ISO 32000-2, 7.4.7: the globals are a stream of their own before the image stream; docs/FEHLERGEDAECHTNIS.md, No. 1451)
        if (globals is { Length: > 0 } && !Run(document, globals, true)) truncated = true;
        if (!Run(document, data, false)) truncated = true;
        document.Finish();
        // An extension the decoder does not know but that is necessary for the page (ITU-T T.88, 7.4.14, bit 31): the page is shown as decoded and
        // reported as incomplete, rather than passed over in silence (docs/FEHLERGEDAECHTNIS.md, No. 1021)
        if (document.MissesNecessaryExtension) truncated = true;
        // the image is as large as its dictionary says (ISO 32000-2, 8.9.5.1): a page smaller than that leaves the rest without data — it stays
        // white, and the image is reported as damaged, as data that end before the image does (S-A A318); a larger page is cut to the image,
        // what lies beyond is no part of it (S-A A319). Unchecked, both would pass in silence (docs/FEHLERGEDAECHTNIS.md, No. 1497).
        if (document.Page is { } drawn)
        {
            if (drawn.Width < width || document.PageHeight < height) document.Budget.Deviate("page-smaller", damage: true);
            else if (drawn.Width > width || document.PageHeight > height) document.Budget.Deviate("page-larger", damage: false);
        }
        if (document.Budget.Damaged) truncated = true;
        deviations?.UnionWith(document.Budget.Deviations);

        var rowBytes = (width + 7) >> 3;
        StreamFilters.CheckSize((long)rowBytes * height);
        var output = new byte[rowBytes * height];
        output.AsSpan().Fill(0xFF);
        if (document.Page is { } page)
        {
            var copy = Math.Min(rowBytes, page.Stride);
            for (var y = 0; y < Math.Min(height, document.PageHeight); y++)
            {
                var src = page.Data.AsSpan(y * page.Stride, copy);
                var dst = output.AsSpan(y * rowBytes, copy);
                // JBIG2: 1 = black; PDF image data: 0 = black
                for (var i = 0; i < copy; i++) dst[i] = (byte)~src[i];
            }
        }
        else
        {
            truncated = true;
        }
        return output;
    }

    /// <summary>Runs the segments of <paramref name="data"/>; false where they are damaged.</summary>
    private static bool Run(Document document, byte[] data, bool globals)
    {
        try
        {
            document.Run(data, globals);
            return true;
        }
        catch (Jbig2Exception)
        {
            return false;
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException or OverflowException)
        {
            // Nonsensical values that no check anticipated: treat them like damaged data
            return false;
        }
    }

    /// <summary>
    /// Reads one segment header (ITU-T T.88, 7.2) — for tests: number, type, referred-to segments and data length; <paramref name="p"/> ends
    /// behind the header.
    /// </summary>
    internal static (uint Number, int Type, uint[] Referred, long Length) SegmentHeader(byte[] d, ref int p)
    {
        var s = Document.ReadHeader(d, ref p, d.Length);
        return (s.Number, s.Type, s.Referred, s.Length);
    }

    private sealed record Segment(uint Number, int Type, uint[] Referred, long Length, uint Page = 1)
    {
        public int Start;
        public int End;
        public int RowCount = -1;   // unknown length (generic region): row count from the end marker
        public bool ReservedCount;  // 5 or 6 in the top three bits of the referred-to count (ITU-T T.88, 7.2.4: not allowed)
    }

    private sealed record RegionInfo(int Width, int Height, long X, long Y, int Operator);

    /// <summary>
    /// The operator a direct region is composed with (ITU-T T.88, 8.2 step 5): an immediate refinement region that refers to no other
    /// region refines a part of the page and replaces it (5 c; 7.4.7.5 sentence 4) — whatever the page says; otherwise the region's own
    /// operator where the page allows overriding (bit 6 of its flags), else the page's. A refinement of the page composed with the page
    /// operator could not clear a pixel under OR (docs/FEHLERGEDAECHTNIS.md, No. 976).
    /// </summary>
    internal static int OperatorFor(bool refinesThePage, bool overrideAllowed, int regionOperator, int pageOperator) =>
        refinesThePage ? Jbig2Bitmap.Replace : overrideAllowed ? regionOperator : pageOperator;

    private sealed class Document(long imagePixels, long dataLength)
    {
        private readonly Dictionary<uint, object> _results = [];
        private readonly Dictionary<uint, RegionInfo> _unrefined = [];   // the intermediate regions no refinement has taken yet
        private readonly Jbig2Budget _budget = new(imagePixels, dataLength);
        private bool _pageSeen;
        private bool _pageOfTheGlobals;   // the page was opened by a page information in the globals (Process, type 48)
        private bool _globals;
        private bool _unknownHeight;
        private long _lastEndRow = -1;   // the end row of the last end of stripe, −1 before the first
        private bool _striped;
        private int _maxStripe;
        private bool _mayRefine;
        private bool _auxiliary;
        private int _defaultPixel;
        private int _defaultOperator;
        private bool _operatorOverride;
        private long _lastNumber = -1;   // the number of the last segment of the stream, −1 before the first

        public Jbig2Bitmap? Page { get; private set; }

        /// <summary>The work limit of this image and the deviations from ITU-T T.88 met so far.</summary>
        public Jbig2Budget Budget => _budget;

        /// <summary>Whether an extension segment flagged necessary was passed over (ITU-T T.88, 7.4.14; no such type is known to this decoder).</summary>
        public bool MissesNecessaryExtension { get; private set; }

        /// <summary>
        /// Reads the segments of one stream. A stand-alone JBIG2 file (ITU-T T.88, D.4) in place of the embedded organisation PDF prescribes
        /// (ISO 32000-2, 7.4.7, sentences 21, 22) occurs: its header is skipped and noted, with the reserved bits 4 to 7 of its flags (D.4.2;
        /// S-A A319). In the random-access organisation (D.2) all headers come first, up to the end of file — without it the headers do not
        /// end, and the image is reported as damaged (S-A A318) —, then the data in the same order; a generic region of unknown length is
        /// found by its end sequence there as well (7.2.7). Where the page ends — an end of page, an end of file, a second page information —
        /// <see cref="AfterTheEnd"/> looks at what follows (docs/FEHLERGEDAECHTNIS.md, No. 1504).
        /// </summary>
        public void Run(byte[] d, bool globals = false)
        {
            _globals = globals;
            _lastNumber = -1;
            var p = 0;
            var end = d.Length;
            var randomAccess = false;
            if (d.Length >= 9 && d[0] == 0x97 && d[1] == 0x4A && d[2] == 0x42 && d[3] == 0x32 && d[4] == 0x0D && d[5] == 0x0A && d[6] == 0x1A && d[7] == 0x0A)
            {
                var flags = d[8];
                Budget.Deviate("header", damage: false);
                if ((flags & 0xF0) != 0) Budget.Deviate("reserved", damage: false);
                randomAccess = (flags & 1) == 0;
                p = 9 + ((flags & 2) == 0 ? 4 : 0);
            }

            if (randomAccess)
            {
                var segments = new List<Segment>();
                var closed = false;
                while (p < end && !closed)
                {
                    var s = ReadHeader(d, ref p, end);
                    segments.Add(s);
                    closed = s.Type == 51;
                }
                if (!closed) Budget.Deviate("file-end", damage: true);
                for (var i = 0; i < segments.Count; i++)
                {
                    var s = segments[i];
                    s.Start = p;
                    p = Place(s, d, end);
                    if (!Process(s, d)) continue;
                    for (var j = i + 1; j < segments.Count; j++)
                    {
                        segments[j].Start = p;
                        p = Belongs(segments[j]) ? -1 : Skip(segments[j], d, end);
                        if (p < 0)
                        {
                            Budget.Deviate("rest", damage: true);
                            return;
                        }
                    }
                    break;
                }
                Rest(d, p, end);
                return;
            }

            // the two-byte markers ITU-T T.88, D.3 suggests around embedded data, FF AA in front and FF AB behind, are no part of the data,
            // and PDF does not allow them (ISO 32000-2, 7.4.7, sentence 22): passed over (S-A A319) — a segment header hardly begins with
            // 0xFF (D.3, sentence 8); read as a header, the marker in front would lose the whole image (docs/FEHLERGEDAECHTNIS.md, No. 1496)
            if (end - p >= 2 && d[p] == 0xFF && d[p + 1] == 0xAA)
            {
                Budget.Deviate("marker", damage: false);
                p += 2;
            }
            while (p + 11 <= end)
            {
                var s = ReadHeader(d, ref p, end);
                s.Start = p;
                p = Place(s, d, end);
                if (!Process(s, d)) continue;
                AfterTheEnd(d, p, end);
                return;
            }
            Rest(d, p, end);
        }

        /// <summary>
        /// Where the data of <paramref name="s"/>, beginning at its start, end — at its length, or for a generic region of unknown length at
        /// its end sequence — and the position behind them, the row count of the end sequence included.
        /// </summary>
        private int Place(Segment s, byte[] d, int end)
        {
            if (s.Length == 0xFFFFFFFF) FindGenericEnd(s, d, end);
            else s.End = End(s.Start, s.Length, end);
            // only an immediate generic region may leave its length unknown (ITU-T T.88, 7.2.7); an intermediate one is found the same
            // way and changes nothing (S-A A319)
            if (s.Length == 0xFFFFFFFF && s.Type == 36) Budget.Deviate("length", damage: false);
            return s.RowCount >= 0 ? s.End + 6 : s.End;
        }

        /// <summary>
        /// What follows the end of the page — an end of page or end of file, which a PDF image does not hold (ISO 32000-2, 7.4.7, sentence 22),
        /// or a second page information, which begins another page (sentence 15) — from <paramref name="p"/> on, as the reading ends there:
        /// a further segment of the page (of page 1 in the image stream, of page 0 in the globals) is not read, and the image is reported as
        /// damaged, as for bytes that are no segment (S-A A318); an end of file, segments of other pages — a stand-alone file of several pages —
        /// and the end marker FF AB change nothing and are noted with the end (S-A A319). Left unchecked, segments behind the end fell away
        /// without a word (docs/FEHLERGEDAECHTNIS.md, No. 1504).
        /// </summary>
        private void AfterTheEnd(byte[] d, int p, int end)
        {
            while (p + 11 <= end)
            {
                var s = ReadHeader(d, ref p, end);
                s.Start = p;
                p = Belongs(s) ? -1 : Skip(s, d, end);
                if (p < 0)
                {
                    Budget.Deviate("rest", damage: true);
                    return;
                }
            }
            Rest(d, p, end);
        }

        /// <summary>Whether <paramref name="s"/>, behind the end of the page, still belongs to it (<see cref="AfterTheEnd"/>).</summary>
        private bool Belongs(Segment s) => s.Type != 51 && s.Page == (_globals ? 0u : 1u);

        /// <summary>The position behind the data of <paramref name="s"/>, which are not read; −1 where they run past the end of the stream.</summary>
        private static int Skip(Segment s, byte[] d, int end)
        {
            if (s.Length != 0xFFFFFFFF) return s.Start + s.Length <= end ? (int)(s.Start + s.Length) : -1;
            FindGenericEnd(s, d, end);
            return s.End + 6;
        }

        /// <summary>
        /// What is left behind the last segment, too short for a segment header: the end marker FF AB of ITU-T T.88, D.3 is passed over like
        /// the one in front (S-A A319); any other bytes are the start of a segment cut off, and the image is reported as damaged (7.2.7;
        /// S-A A318). Unchecked, both would pass in silence (docs/FEHLERGEDAECHTNIS.md, No. 1496).
        /// </summary>
        private void Rest(byte[] d, int p, int end)
        {
            if (p >= end) return;
            if (end - p == 2 && d[p] == 0xFF && d[p + 1] == 0xAB) Budget.Deviate("marker", damage: false);
            else Budget.Deviate("rest", damage: true);
        }

        /// <summary>
        /// The end of a segment's data: its length, but at most the end of the stream — a segment longer than what is left was cut off, and
        /// the image is reported as damaged (ITU-T T.88, 7.2.7); otherwise only what it decoded would show it (docs/FEHLERGEDAECHTNIS.md,
        /// No. 1450).
        /// </summary>
        private int End(int p, long length, int end)
        {
            if (p + length <= end) return (int)(p + length);
            Budget.Deviate("truncated", damage: true);
            return end;
        }

        // ------------------------------------------------------------ Segment header (ITU-T T.88, 7.2)

        internal static Segment ReadHeader(byte[] d, ref int p, int end)
        {
            var number = Jbig2Read.U32(d, p, end);
            var flags = Jbig2Read.U8(d, p + 4, end);
            p += 5;
            var count = Jbig2Read.U8(d, p, end) >> 5;
            var reservedCount = count is 5 or 6;
            if (count == 7)
            {
                count = Jbig2Read.Count(Jbig2Read.U32(d, p, end) & 0x1FFFFFFF, PdfLimits.MaxJbig2ReferredSegments);
                p += 4 + (count + 8) / 8;   // the count, then one retention bit per referred segment
            }
            else
            {
                p++;
            }
            // the retention bits (ITU-T T.88, 7.2.4) are passed over: every segment is kept until the image is decoded, so a reference to one
            // that says it is not retained (sentences 48–50) is resolved all the same, with the same image (S-A A319)
            var size = number <= 256 ? 1 : number <= 65536 ? 2 : 4;
            var referred = new uint[count];
            for (var i = 0; i < count; i++)
            {
                referred[i] = size switch
                {
                    1 => (uint)Jbig2Read.U8(d, p, end),
                    2 => (uint)Jbig2Read.U16(d, p, end),
                    _ => Jbig2Read.U32(d, p, end),
                };
                p += size;
            }
            var page = (flags & 0x40) != 0 ? Jbig2Read.U32(d, p, end) : (uint)Jbig2Read.U8(d, p, end);   // page association
            p += (flags & 0x40) != 0 ? 4 : 1;
            var length = Jbig2Read.U32(d, p, end);
            p += 4;
            return new Segment(number, flags & 0x3F, referred, length, page) { ReservedCount = reservedCount };
        }

        /// <summary>
        /// Generic region without a length (ITU-T T.88, 7.2.7): the end is 0xFF 0xAC (arithmetic) or 0x00 0x00 (MMR), followed by the row count,
        /// which is at most the height of the region (ITU-T T.88 (08/2018), 7.4.6.4, sentence 45; neither sequence occurs inside the coded data,
        /// NOTE there). An MMR region may have fewer rows than its height; asking for exactly its height would take one with fewer rows as
        /// damaged (docs/FEHLERGEDAECHTNIS.md, No. 977).
        /// </summary>
        private static void FindGenericEnd(Segment s, byte[] d, int end)
        {
            if (s.Type is not (36 or 38 or 39)) throw new Jbig2Exception("JBIG2: Länge fehlt");
            var info = ReadRegionInfo(d, s.Start, end);
            var flags = Jbig2Read.U8(d, s.Start + 17, end);
            var mmr = (flags & 1) != 0;
            var search = s.Start + 18 + AtBytes(flags);
            for (var i = search; i + 6 <= end; i++)
            {
                if (mmr ? d[i] != 0 || d[i + 1] != 0 : d[i] != 0xFF || d[i + 1] != 0xAC) continue;
                var rows = Jbig2Read.U32(d, i + 2, end);
                if (rows > (info.Height >= 0 ? (uint)info.Height : PdfLimits.MaxJbig2Size)) continue;
                s.End = i;
                s.RowCount = (int)rows;
                return;
            }
            throw new Jbig2Exception("JBIG2: Ende der Region fehlt");
        }

        /// <summary>
        /// Length of the AT field of a generic region (ITU-T T.88, 7.4.6.3): none with MMR; with template 0 eight bytes, or 24 with the extended
        /// template (EXTTEMPLATE, bit 4 of the flags, 7.4.6.2; Figure 50: twelve AT pixels — the text of 7.4.6.3 says a 32-byte field, the figure
        /// and the conformance stream TT7 have 24); two bytes with the other templates, for which the bit has no meaning
        /// (docs/FEHLERGEDAECHTNIS.md, No. 966).
        /// </summary>
        private static int AtBytes(int flags) =>
            (flags & 1) != 0 ? 0 : ((flags >> 1) & 3) != 0 ? 2 : (flags & 0x10) != 0 ? 24 : 8;

        /// <summary>
        /// The region segment information field (ITU-T T.88, 7.4.1); its reserved bits 4 to 7 are passed over (S-A A319), the combination
        /// operator is checked where the region is composed (<see cref="Region"/>).
        /// </summary>
        private static RegionInfo ReadRegionInfo(byte[] d, int p, int end, Jbig2Budget? budget = null)
        {
            var width = Jbig2Read.Count(Jbig2Read.U32(d, p, end), PdfLimits.MaxJbig2Size);
            var h = Jbig2Read.U32(d, p + 4, end);
            var height = h == 0xFFFFFFFF ? -1 : Jbig2Read.Count(h, PdfLimits.MaxJbig2Size);
            var flags = Jbig2Read.U8(d, p + 16, end);
            if ((flags & 0xF0) != 0) budget?.Deviate("reserved", damage: false);
            // the colour extension (ITU-T T.88, 7.4.1.5 bit 3; 6.2.7) adds data PDF does not allow (ISO 32000-2, 7.4.7): refused rather than
            // read wrongly (docs/FEHLERGEDAECHTNIS.md, No. 730)
            if ((flags & 0x08) != 0) throw new Jbig2Exception("JBIG2: Farberweiterung (in PDF nicht erlaubt)");
            return new RegionInfo(width, height, Jbig2Read.U32(d, p + 8, end), Jbig2Read.U32(d, p + 12, end), flags & 7);
        }

        // ------------------------------------------------------------ Segments (ITU-T T.88, 7.4)

        /// <summary>
        /// Processes one segment; true = the end of the page: an end of page, an end of file or a second page information in the image stream.
        /// A dictionary or region that refers to a segment without a result — missing, damaged, of a type that gives none — has its symbols,
        /// tables or patterns shifted: it is read on with what is there, and the image is reported as damaged (ITU-T T.88, 7.2.5; S-A A318);
        /// unreported, such a region would set other symbols without a word. A segment of a kind that refers to none (7.3.1: pattern
        /// dictionaries, generic regions, page information, ends, profiles, tables, colour palettes), and an extension that refers to a
        /// higher number (7.2.5), are read as if without the references, which change nothing, and noted (S-A A319); an extension may refer to
        /// any other segments (7.3.1, sentence 21). In a PDF image the segments of the image stream belong to page 1 and those of the globals
        /// to page 0 (ISO 32000-2, 7.4.7, sentences 24, 28, 29; the end of the file belongs to no page, ITU-T T.88, 7.4.11): a segment of
        /// another page is read as one of the image, and the image is reported as damaged (S-A A318; docs/FEHLERGEDAECHTNIS.md, No. 1451) — a
        /// profiles segment of page 0 in the image stream, which ITU-T T.88, 7.4.12 asks for and which changes nothing, only noted
        /// (S-A A319; No. 1506).
        /// </summary>
        private bool Process(Segment s, byte[] d)
        {
            int p = s.Start, end = s.End;
            // a second page information in the image stream begins another page; a PDF image holds only the first (ISO 32000-2, 7.4.7,
            // sentence 15): the reading ends there, whatever its page (Run looks at what follows; docs/FEHLERGEDAECHTNIS.md, No. 1504)
            if (s.Type == 48 && !_globals && _pageSeen && !_pageOfTheGlobals)
            {
                _budget.Deviate("end", damage: false);
                return true;
            }
            if (s.Page != (_globals || s.Type == 51 ? 0u : 1u))
            {
                if (s.Type == 52 && s.Page == 0 && !_globals) _budget.Deviate("profile-page", damage: false);
                else _budget.Deviate("page", damage: true);
            }
            // the segment numbers of a stream rise (ITU-T T.88, D.1, sentence 7; ISO 32000-2, 7.4.7, sentence 22; AUS-68): segments in
            // another order are read as they stand and noted (S-A A319) — a reference to a number read later is damage (below;
            // docs/FEHLERGEDAECHTNIS.md, No. 1506)
            if (_lastNumber >= 0 && s.Number <= _lastNumber) _budget.Deviate("numbers", damage: false);
            _lastNumber = s.Number;
            // the page information is the first segment of its page (ITU-T T.88, 7.4.8, sentence 25): dictionaries, tables, intermediate
            // regions and ends of stripe in the image stream before it are read as they come and change nothing in the page, noted
            // (S-A A319); a direct region there has no page and ends the image (Region; No. 1504)
            if (!_globals && (!_pageSeen || _pageOfTheGlobals) && s.Type is 0 or 4 or 16 or 20 or 36 or 40 or 50 or 53)
                _budget.Deviate("order", damage: false);
            if (s.Referred.Length > 0 && s.Type is 16 or 36 or 38 or 39 or 48 or 49 or 50 or 51 or 52 or 53 or 54
                || s.Type == 62 && Array.Exists(s.Referred, number => number >= s.Number))
                _budget.Deviate("references", damage: false);
            // the referred-to count takes 0 to 4 or 7 in its top three bits (ITU-T T.88, 7.2.4): 5 and 6, whose bytes behind have no defined
            // form, are read as the short form, and the image is reported as damaged (S-A A318)
            if (s.ReservedCount) _budget.Deviate("referred-count", damage: true);
            // a page that says it has no refinements or no intermediate regions (ITU-T T.88, 7.4.8.5, bits 1 and 5) and has them: they are
            // read, the bits only promise less work (S-A A319)
            if (_pageSeen && (s.Type is 40 or 42 or 43 && !_mayRefine || s.Type is 4 or 20 or 36 or 40 && !_auxiliary))
                _budget.Deviate("page-flags", damage: false);
            if (s.Type is 0 or 4 or 6 or 7 or 20 or 22 or 23 or 40 or 42 or 43)
                foreach (var number in s.Referred)
                    // a segment refers only to segments with lower numbers (ITU-T T.88, 7.2.5): one with a higher number that was read before
                    // is taken, and the image is reported as damaged like a reference to a segment without a result (S-A A318)
                    if (!_results.ContainsKey(number) || number >= s.Number)
                    {
                        _budget.Deviate("reference", damage: true);
                        break;
                    }
            // a symbol dictionary or a text region refers to symbol dictionaries and table segments only (ITU-T T.88, 7.3.1, sentences 4 and
            // 5): a further reference to a segment of another kind, such as a pattern dictionary or an intermediate region, changes nothing in
            // it and is passed over (S-A A319), as one of a halftone region or a refinement (docs/FEHLERGEDAECHTNIS.md, No. 1501)
            if (s.Type is 0 or 4 or 6 or 7 && RefersToOtherKinds(s)) _budget.Deviate("references", damage: false);
            switch (s.Type)
            {
                case 0:
                {
                    var input = SymbolsOf(s, out var last);
                    var tables = Tables(s);
                    _results[s.Number] = Jbig2Regions.SymbolDictionary(d, p, end, input, tables, last, _budget);
                    // a dictionary refers to up to four table segments, those its Huffman selections take in order (ITU-T T.88, 7.3.1,
                    // sentence 4; 7.4.2.1.6): table segments left over change nothing and are passed over (S-A A319), as in a text region
                    if (tables.Count > 0) _budget.Deviate("tables", damage: false);
                    break;
                }
                case 4 or 6 or 7:
                    Region(s, TextRegion(s, d, p, end, out var textInfo), textInfo);
                    break;
                case 16:
                    _results[s.Number] = Jbig2Regions.PatternDictionary(d, p, end, _budget);
                    break;
                case 20 or 22 or 23:
                {
                    // a halftone region has a height (ITU-T T.88, 7.2.7: only an immediate generic region may leave it open), as a text region
                    var info = ReadRegionInfo(d, p, end, _budget);
                    if (info.Height < 0) throw new Jbig2Exception("JBIG2: Höhe fehlt");
                    Region(s, Jbig2Regions.Halftone(d, p + 17, end, info.Width, info.Height, PatternsOf(s), _budget), info);
                    break;
                }
                case 36 or 38 or 39:
                    Region(s, GenericRegion(s, d, p, end, out var genericInfo), genericInfo);
                    break;
                case 40 or 42 or 43:
                {
                    var refined = RefinementRegion(s, d, p, end, out var refineInfo, out var ofThePage);
                    Region(s, refined, refineInfo, ofThePage);
                    break;
                }
                case 48:
                    // the page information of a PDF image lies in its own stream (ISO 32000-2, 7.4.7, sentences 23, 24); the globals hold the
                    // segments of no page (sentence 28). One in the globals is read, so that an image without its own still has a page, and the
                    // image is reported as damaged (S-A A318); the image stream's own then opens the page anew — ending the image there would
                    // leave nothing of the image stream drawn, without a word (docs/FEHLERGEDAECHTNIS.md, No. 1496). A second one in the image
                    // stream ends the reading (above).
                    if (_globals) _budget.Deviate("page", damage: true);
                    PageInformation(d, p, end);
                    _pageOfTheGlobals = _globals;
                    break;
                case 49 or 51:
                    // end of page and end of file have no place in a PDF image (ISO 32000-2, 7.4.7, sentence 22): the reading ends there, the
                    // segment is noted, and Run looks at what follows (S-A A319; docs/FEHLERGEDAECHTNIS.md, No. 1504); they have no data
                    // (ITU-T T.88, 7.4.9, 7.4.11), data there change nothing (S-A A319)
                    _budget.Deviate("end", damage: false);
                    if (end > p) _budget.Deviate("length", damage: false);
                    return true;
                case 50:
                    EndOfStripe(Jbig2Read.U32(d, p, end));
                    break;
                case 53:
                    _results[s.Number] = Jbig2Huffman.FromSegment(d, p, end, _budget);
                    break;
                case 62:
                    // Extension (ITU-T T.88, 7.4.14): the comments of 7.4.15 and every other known or unknown type are passed over; bit 31
                    // marks data the page needs. A necessary one has bit 29 set as well (sentence 18); one without it is taken as necessary all
                    // the same — the image is reported as incomplete rather than passed as whole (S-A A318)
                    // (a segment shorter than its type field is passed over like any unknown one)
                    if (end - p >= 4 && (Jbig2Read.U32(d, p, end) & 0x80000000) != 0) MissesNecessaryExtension = true;
                    break;
                case 52:
                    // profiles (ITU-T T.88, 7.4.12) change nothing in the image: passed over (S-A A319)
                    break;
                case 54:
                    // the colour palette of the colour extension (ITU-T T.88, 7.4.16), which PDF does not allow (ISO 32000-2, 7.4.7, sentence 3;
                    // its regions are refused, see ReadRegionInfo): passed over, it changes nothing in a page of bilevel regions, and noted
                    // (S-A A319; docs/FEHLERGEDAECHTNIS.md, No. 1506)
                    _budget.Deviate("palette", damage: false);
                    break;
                default:
                    // a reserved segment type (ITU-T T.88, 7.3, sentences 4, 31) may carry what the page needs: passed over by its length, and
                    // the image is reported as damaged (S-A A318)
                    _budget.Deviate("segment-type", damage: true);
                    break;
            }
            return false;
        }

        private IEnumerable<T> Referred<T>(Segment s) where T : class
        {
            foreach (var number in s.Referred)
                if (_results.TryGetValue(number, out var result) && result is T t)
                    yield return t;
        }

        /// <summary>Whether <paramref name="s"/> refers to a segment whose result is neither a symbol dictionary nor a table.</summary>
        private bool RefersToOtherKinds(Segment s)
        {
            foreach (var number in s.Referred)
                if (_results.TryGetValue(number, out var result) && result is not (Jbig2SymbolDictionary or Jbig2Huffman))
                    return true;
            return false;
        }

        /// <summary>
        /// The symbols of the dictionaries <paramref name="s"/> refers to, in the order of the references (ITU-T T.88, 6.5.5 step 1, 7.4.3.2),
        /// with the last of them (its retained contexts, 7.4.2.2). At most <see cref="PdfLimits.MaxJbig2Symbols"/> and paid for before the
        /// list grows: the same dictionary referred to again counts again (docs/FEHLERGEDAECHTNIS.md, No. 1449).
        /// </summary>
        private List<Jbig2Bitmap> SymbolsOf(Segment s, out Jbig2SymbolDictionary? last)
        {
            var symbols = new List<Jbig2Bitmap>();
            last = null;
            foreach (var r in Referred<Jbig2SymbolDictionary>(s))
            {
                if ((long)symbols.Count + r.Symbols.Count > PdfLimits.MaxJbig2Symbols) throw new Jbig2Exception("JBIG2: zu viele Symbole");
                _budget.Spend(r.Symbols.Count);
                symbols.AddRange(r.Symbols);
                last = r;
            }
            return symbols;
        }

        private Queue<Jbig2Huffman> Tables(Segment s) => new(Referred<Jbig2Huffman>(s));

        /// <summary>
        /// The patterns of the halftone region <paramref name="s"/>: it refers to exactly one segment, its pattern dictionary (ITU-T T.88, 7.3.1,
        /// sentence 8). One that refers to two takes the first, and the image is reported as damaged — which patterns the data mean is open, as
        /// with a reference to a segment without a result (S-A A318; docs/FEHLERGEDAECHTNIS.md, No. 1494). A further reference to a segment
        /// without patterns, such as a table, changes nothing and is passed over (S-A A319).
        /// </summary>
        private List<Jbig2Bitmap> PatternsOf(Segment s)
        {
            List<Jbig2Bitmap>? patterns = null;
            foreach (var dictionary in Referred<List<Jbig2Bitmap>>(s))
            {
                if (patterns is not null)
                {
                    _budget.Deviate("patterns", damage: true);
                    return patterns;
                }
                patterns = dictionary;
            }
            if (s.Referred.Length > 1) _budget.Deviate("references", damage: false);
            return patterns ?? throw new Jbig2Exception("JBIG2: Muster fehlen");
        }

        private void PageInformation(byte[] d, int p, int end)
        {
            var width = Jbig2Read.Count(Jbig2Read.U32(d, p, end), PdfLimits.MaxJbig2Size);
            var h = Jbig2Read.U32(d, p + 4, end);
            var flags = Jbig2Read.U8(d, p + 16, end);
            // bit 7 says the page may hold segments with the colour extension, which PDF does not allow (ITU-T T.88, 7.4.8.5; ISO 32000-2,
            // 7.4.7, sentence 3): regions with it are refused (ReadRegionInfo), and the background of the page is transparent whatever
            // bit 2 says (ITU-T T.88, 7.4.8.5, sentence 28) — in a 1-bit image the pixels nothing paints, 0; noted (S-A A319;
            // docs/FEHLERGEDAECHTNIS.md, No. 1506)
            var colour = (flags & 0x80) != 0;
            if (colour) _budget.Deviate("colour", damage: false);
            _defaultPixel = colour ? 0 : (flags >> 2) & 1;
            _defaultOperator = (flags >> 3) & 3;
            _operatorOverride = (flags & 0x40) != 0;
            _unknownHeight = h == 0xFFFFFFFF;
            _mayRefine = (flags & 0x02) != 0;
            _auxiliary = (flags & 0x20) != 0;
            var striping = end - p >= 19 ? Jbig2Read.U16(d, p + 17, end) : 0;
            _striped = (striping & 0x8000) != 0;
            _maxStripe = striping & 0x7FFF;
            // a page of unknown height is striped (ITU-T T.88, 7.4.8.6); its height still comes from its stripes (S-A A319)
            if (_unknownHeight && !_striped) _budget.Deviate("striping", damage: false);
            _lastEndRow = -1;
            _reached = 0;
            _budget.Allocate(width, _unknownHeight ? 0 : Jbig2Read.Count(h, PdfLimits.MaxJbig2Size));
            Page = new Jbig2Bitmap(width, _unknownHeight ? 0 : Jbig2Read.Count(h, PdfLimits.MaxJbig2Size), _defaultPixel);
            _pageSeen = true;
        }

        /// <summary>
        /// A page of unknown height grows to <paramref name="height"/> rows (ITU-T T.88, 8.2, sentences 17, 18). The bitmap grows by half
        /// at least and its rows are paid for (<see cref="Jbig2Budget.Spend"/>): grown by just what was needed, a stream of many stripe ends,
        /// each one row further, copied the whole page each time — work quadratic in its height for a few bytes each, without any bound
        /// (docs/FEHLERGEDAECHTNIS.md, No. 1447). <see cref="PageHeight"/> is the height reached; rows beyond it are not part of the page.
        /// </summary>
        private void EnsureHeight(long height)
        {
            if (Page is null || height <= _reached) return;
            if (height > PdfLimits.MaxJbig2Size) throw new Jbig2Exception("JBIG2: Seite zu hoch");
            if (height > Page.Height)
            {
                _budget.Allocate(Page.Width, height);
                var rows = Math.Max(height,
                    Math.Min(Math.Min(PdfLimits.MaxJbig2Size, _budget.MaxRows(Page.Width)), Page.Height + Page.Height / 2L + 64));
                _budget.Spend(Page.Width * rows);
                var grown = new Jbig2Bitmap(Page.Width, (int)rows, _defaultPixel);
                Array.Copy(Page.Data, grown.Data, Page.Data.Length);
                Page = grown;
            }
            _reached = (int)height;
        }

        /// <summary>Rows of a page of unknown height reached so far (<see cref="EnsureHeight"/>).</summary>
        private int _reached;

        /// <summary>
        /// The height of the page: as its information says, or for one of unknown height the end row of its last end of stripe plus one
        /// (ITU-T T.88, 7.4.10: the end of stripe tells the size of the page), and without one as far as its regions reach.
        /// </summary>
        public int PageHeight => Page is null ? 0 : !_unknownHeight ? Page.Height : _lastEndRow >= 0 ? (int)(_lastEndRow + 1) : _reached;

        /// <summary>
        /// An end of stripe (ITU-T T.88, 7.4.10): its end row lies below the previous one, and with an unknown page height the page grows up to
        /// it. A row that does not is passed over and the image reported as damaged (S-A A318); an end of stripe on a page that is not
        /// striped, or a stripe higher than the page information allows (7.4.8.6), changes nothing (S-A A319; docs/FEHLERGEDAECHTNIS.md,
        /// No. 1452).
        /// </summary>
        private void EndOfStripe(long row)
        {
            if (row <= _lastEndRow)
            {
                _budget.Deviate("stripe", damage: true);
                return;
            }
            if (!_striped || row - Math.Max(_lastEndRow, 0) > _maxStripe) _budget.Deviate("striping", damage: false);
            _lastEndRow = row;
            if (_unknownHeight) EnsureHeight(row + 1);
        }

        /// <summary>
        /// The end of the page: one of unknown height must have an end of stripe (ITU-T T.88, 7.4.10), and what its regions drew below the
        /// last end row lies outside it — both reported as damage (S-A A318).
        /// </summary>
        public void Finish()
        {
            // every intermediate region is refined before the page ends (ITU-T T.88, 8.2): one that is not never reaches the page (S-A A318)
            if (_unrefined.Count > 0) _budget.Deviate("unrefined", damage: true);
            if (Page is null || !_unknownHeight) return;
            if (_lastEndRow < 0 || _reached > _lastEndRow + 1) _budget.Deviate("stripe", damage: true);
        }

        /// <summary>Keeps an intermediate result (types 4, 20, 36, 40) or composes the region onto the page.</summary>
        private void Region(Segment s, Jbig2Bitmap bitmap, RegionInfo info, bool refinesThePage = false)
        {
            if (s.Type is 4 or 20 or 36 or 40)
            {
                _results[s.Number] = bitmap;
                _unrefined[s.Number] = info;
                return;
            }
            if (Page is null) throw new Jbig2Exception("JBIG2: Seiteninformation fehlt");
            // no segment after an end of stripe changes the rows down to its end row (ITU-T T.88, 7.4.10): composed as it comes, reported
            // (S-A A318)
            if (info.Y <= _lastEndRow) _budget.Deviate("stripe", damage: true);
            if (_unknownHeight) EnsureHeight(info.Y + bitmap.Height);
            // an external combination operator 5 to 7 (ITU-T T.88, 7.4.1.5: only 0 to 4) composes as REPLACE, the image reported as damaged
            // (S-A A318)
            if (!refinesThePage && _operatorOverride && info.Operator > Jbig2Bitmap.Replace) _budget.Deviate("operator", damage: true);
            // without bit 6 of the page flags every direct region, and every refinement of an intermediate region, uses the page's default
            // operator (ITU-T T.88, 7.4.8.5, sentences 24, 30): one that names another is composed with the page's; where the operator it
            // names would give other pixels, the image is reported as damaged — which operator the data mean is open (S-A A318) —, otherwise
            // only noted (S-A A319). In the test collection one image names XOR over a page of OR, with the same pixels either way
            // (docs/FEHLERGEDAECHTNIS.md, No. 1505).
            if (!refinesThePage && !_operatorOverride && info.Operator != _defaultOperator)
                _budget.Deviate("page-operator",
                    damage: Page.Differs(bitmap, info.X, info.Y, _defaultOperator, Math.Min(info.Operator, Jbig2Bitmap.Replace)));
            Page.Compose(bitmap, info.X, info.Y, OperatorFor(refinesThePage, _operatorOverride, info.Operator, _defaultOperator));
        }


        /// <summary>
        /// A generic region (ITU-T T.88, 7.4.6). Its reserved bits 5 to 7, and the template, TPGDON and EXTTEMPLATE with MMR, are passed over
        /// (S-A A319).
        /// </summary>
        private Jbig2Bitmap GenericRegion(Segment s, byte[] d, int p, int end, out RegionInfo info)
        {
            info = ReadRegionInfo(d, p, end, _budget);
            var flags = Jbig2Read.U8(d, p + 17, end);
            p += 18;
            var mmr = (flags & 1) != 0;
            var template = (flags >> 1) & 3;
            var tpgdon = (flags & 8) != 0;
            var extended = !mmr && template == 0 && (flags & 0x10) != 0;
            if ((flags & 0xE0) != 0) _budget.Deviate("reserved", damage: false);
            if (mmr && (flags & 0x1E) != 0) _budget.Deviate("unused", damage: false);
            var at = new int[AtBytes(flags)];
            for (var i = 0; i < at.Length; i++) at[i] = Jbig2Read.I8(d, p++, end);
            var height = info.Height;
            if (s.RowCount >= 0 && (height < 0 || s.RowCount < height)) height = s.RowCount;
            if (height < 0) throw new Jbig2Exception("JBIG2: Höhe fehlt");
            info = info with { Height = height };
            // MMR data of unknown length end with EOFB (ITU-T T.88, 6.2.6, sentences 13, 14)
            if (mmr) return Jbig2Regions.Mmr(d, p, end, info.Width, height, out _, _budget, lengthUnknown: s.Length == 0xFFFFFFFF);
            _budget.Contexts(1 << 16);
            var dec = new MqDecoder(d, p, end);
            var bitmap = Jbig2Regions.Generic(dec, new byte[1 << 16], info.Width, height, template, tpgdon, null, at, _budget, extended);
            _budget.ArithmeticEnd(dec);
            return bitmap;
        }

        /// <summary>
        /// A refinement region (ITU-T T.88, 7.4.7). Its reference is the intermediate region it refers to, otherwise the section of the page
        /// (7.4.7.5). One that refers to a segment without a bitmap (a table, a dictionary), or to a region of another size, breaks 7.4.7.4
        /// and 7.4.7.5 sentences 4 and 5: the first refines the page, the second its region as it lies — both reported as damage (S-A A318).
        /// The reserved bits 2 to 7 are passed over (S-A A319).
        /// </summary>
        private Jbig2Bitmap RefinementRegion(Segment s, byte[] d, int p, int end, out RegionInfo info, out bool ofThePage)
        {
            info = ReadRegionInfo(d, p, end, _budget);
            if (info.Height < 0) throw new Jbig2Exception("JBIG2: Höhe fehlt");
            var flags = Jbig2Read.U8(d, p + 17, end);
            p += 18;
            var template = flags & 1;
            var tpgron = (flags & 2) != 0;
            if ((flags & 0xFC) != 0) _budget.Deviate("reserved", damage: false);
            int[] at = [-1, -1, -1, -1];
            if (template == 0)
                for (var i = 0; i < 4; i++) at[i] = Jbig2Read.I8(d, p++, end);

            Jbig2Bitmap? reference = null;
            foreach (var number in s.Referred)
            {
                if (!_results.TryGetValue(number, out var result) || result is not Jbig2Bitmap bitmap) continue;
                reference = bitmap;
                // an intermediate region is refined once (ITU-T T.88, 8.2): a second refinement refines it again as it was decoded; the
                // refinement lies where it lies and is composed with the operator it has (7.4.7.5 step 1) — reported as damage (S-A A318)
                if (!_unrefined.Remove(number, out var intermediate)) _budget.Deviate("refinement-twice", damage: true);
                else if (intermediate.X != info.X || intermediate.Y != info.Y || intermediate.Operator != info.Operator)
                    _budget.Deviate("refinement-place", damage: true);
                break;
            }
            // an intermediate refinement region refers to the intermediate region it refines (ITU-T T.88, 7.3.1, sentence 11): one without a
            // reference refines the page like an immediate one, and the image is reported as damaged (S-A A318)
            if (reference is null && (s.Referred.Length > 0 || s.Type == 40)) _budget.Deviate("refinement-reference", damage: true);
            // it refers to one segment at most (ITU-T T.88, 7.3.1, sentences 11–14): a further one without a bitmap, such as a table, changes
            // nothing (S-A A319); a second intermediate region never reaches the page and is reported at the end of the page (Finish)
            if (s.Referred.Length > 1) _budget.Deviate("references", damage: false);
            if (reference is not null && (reference.Width != info.Width || reference.Height != info.Height))
                _budget.Deviate("refinement-size", damage: true);
            ofThePage = reference is null;
            // one that refines the page replaces it (ITU-T T.88, 7.4.7.5 step 1; 8.2 step 5 c): composed so whatever operator it names, but decoders
            // differ there (one measured composes with the operator named) — reported as damage (S-A A318)
            if (ofThePage && info.Operator != Jbig2Bitmap.Replace) _budget.Deviate("refinement-operator", damage: true);
            if (reference is null)
            {
                if (Page is null) throw new Jbig2Exception("JBIG2: Seiteninformation fehlt");
                if (_unknownHeight) EnsureHeight(info.Y + info.Height);
                reference = Page.Crop((int)Math.Min(info.X, int.MaxValue), (int)Math.Min(info.Y, int.MaxValue), info.Width, info.Height);
            }
            _budget.Contexts(1 << 13);
            var dec = new MqDecoder(d, p, end);
            var refined = Jbig2Regions.Refine(dec, new byte[1 << 13], info.Width, info.Height, template, reference, 0, 0, tpgron, at, _budget);
            _budget.ArithmeticEnd(dec);
            return refined;
        }

        private Jbig2Bitmap TextRegion(Segment s, byte[] d, int p, int end, out RegionInfo info)
        {
            info = ReadRegionInfo(d, p, end, _budget);
            if (info.Height < 0) throw new Jbig2Exception("JBIG2: Höhe fehlt");
            var flags = Jbig2Read.U16(d, p + 17, end);
            p += 19;
            var huff = (flags & 1) != 0;
            var refine = (flags & 2) != 0;
            // SBRTEMPLATE without refinement has no meaning (ITU-T T.88, 7.4.3.1.1): passed over (S-A A319)
            if (!refine && (flags & 0x8000) != 0) _budget.Deviate("unused", damage: false);
            var dsOffset = (flags >> 10) & 0x1F;
            if (dsOffset >= 16) dsOffset -= 32;
            var text = new Jbig2TextParams
            {
                Huffman = huff,
                Refine = refine,
                Width = info.Width,
                Height = info.Height,
                LogStrips = (flags >> 2) & 3,
                RefCorner = (flags >> 4) & 3,
                Transposed = (flags & 0x40) != 0,
                Operator = (flags >> 7) & 3,
                DefaultPixel = (flags >> 9) & 1,
                DsOffset = dsOffset,
                RefineTemplate = (flags >> 15) & 1,
            };
            var huffFlags = 0;
            if (huff)
            {
                huffFlags = Jbig2Read.U16(d, p, end);
                p += 2;
                // the reserved bit 15 and the selections of the refinement tables without refinement (ITU-T T.88, 7.4.3.1.2): passed over (S-A A319)
                if ((huffFlags & 0x8000) != 0) _budget.Deviate("reserved", damage: false);
                if (!refine && (huffFlags & 0x7FC0) != 0) _budget.Deviate("unused", damage: false);
            }
            if (refine && text.RefineTemplate == 0)
            {
                text.RefineAt = new int[4];
                for (var i = 0; i < 4; i++) text.RefineAt[i] = Jbig2Read.I8(d, p++, end);
            }
            text.Instances = Jbig2Read.Count(Jbig2Read.U32(d, p, end), PdfLimits.MaxJbig2Size);
            p += 4;

            var symbols = SymbolsOf(s, out _);
            text.Symbols = symbols;
            text.SymbolCodeLength = Jbig2Read.CeilLog2(symbols.Count);

            _budget.Contexts(Jbig2Contexts.Bytes);
            var cx = new Jbig2Contexts();
            if (!huff)
            {
                // arithmetic coding selects no table: table segments the region refers to change nothing and are passed over (S-A A319)
                if (Tables(s).Count > 0) _budget.Deviate("tables", damage: false);
                var dec = new MqDecoder(d, p, end);
                var bitmap = Jbig2Regions.Text(text, dec, cx, null, d, end, _budget);
                _budget.ArithmeticEnd(dec);
                return bitmap;
            }

            // Huffman tables (ITU-T T.88, 7.4.3.1.2, 7.4.3.1.6): a standard table, or (−1) the next table segment it refers to, in this order.
            // The selection 2 of SBHUFFFS and of the refinement tables is not allowed: refused as damage, as in a symbol dictionary — taken
            // as a table segment, it shifted every later table onto the wrong field (docs/FEHLERGEDAECHTNIS.md, No. 1450).
            var custom = Tables(s);
            Jbig2Huffman Pick(int selector, int[] tables) =>
                tables[selector] > 0 ? Jbig2Huffman.Standard(tables[selector])
                : tables[selector] == 0 ? throw new Jbig2Exception("JBIG2: Tabellenwahl")
                : custom.Count > 0 ? custom.Dequeue() : throw new Jbig2Exception("JBIG2: Tabelle fehlt");
            text.Fs = Pick(huffFlags & 3, [6, 7, 0, -1]);
            text.Ds = Pick((huffFlags >> 2) & 3, [8, 9, 10, -1]);
            text.Dt = Pick((huffFlags >> 4) & 3, [11, 12, 13, -1]);
            if (refine)
            {
                text.Rdw = Pick((huffFlags >> 6) & 3, [14, 15, 0, -1]);
                text.Rdh = Pick((huffFlags >> 8) & 3, [14, 15, 0, -1]);
                text.Rdx = Pick((huffFlags >> 10) & 3, [14, 15, 0, -1]);
                text.Rdy = Pick((huffFlags >> 12) & 3, [14, 15, 0, -1]);
                text.RSize = Pick((huffFlags >> 14) & 1, [1, -1]);
            }
            // the strips of a text region end with the out-of-band value of SBHUFFDS (ITU-T T.88, 6.4.5, step 3 c ii; 7.4.3.1.6): a table
            // segment without one lets every strip run to the last instance, and the symbols lie elsewhere (S-A A318); table segments left
            // over change nothing and are passed over (S-A A319). A table taken for another field that can code the out-of-band value
            // (7.4.3.1.6, sentence 15: none of them may) is read as written while the data never code it, and noted (S-A A319; an
            // out-of-band value coded there is damage, Jbig2Huffman.Value; docs/FEHLERGEDAECHTNIS.md, No. 1506)
            if (!text.Ds.HasOob) _budget.Deviate("table-oob", damage: true);
            if (text.Fs.HasOob || text.Dt.HasOob
                || refine && (text.Rdw!.HasOob || text.Rdh!.HasOob || text.Rdx!.HasOob || text.Rdy!.HasOob || text.RSize!.HasOob))
                _budget.Deviate("oob-unused", damage: false);
            if (custom.Count > 0) _budget.Deviate("tables", damage: false);
            var hr = new Jbig2BitReader(d, p, end);
            text.SymbolTable = Jbig2Regions.SymbolIdTable(hr, symbols.Count);
            return Jbig2Regions.Text(text, null, cx, hr, d, end, _budget);
        }
    }
}
