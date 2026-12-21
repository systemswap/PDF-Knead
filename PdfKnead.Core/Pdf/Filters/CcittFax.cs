using System.Numerics;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Core.Pdf.Filters;

/// <summary>
/// CCITTFaxDecode (ISO 32000-2, 7.4.6; ITU-T T.4 and ITU-T T.6): Group 3 one-dimensional (K = 0),
/// Group 3 mixed one-/two-dimensional (K &gt; 0) and Group 4 (K &lt; 0). Output like an
/// unfiltered 1-bit image: rows padded to whole bytes, black = 0 (black = 1 with /BlackIs1 true).
/// Typical for scans and for logos that printer drivers embed as black-and-white images.
/// </summary>
internal static class CcittFax
{
    /// <summary>Decodes a CCITTFaxDecode stream.</summary>
    /// <param name="data">The encoded data.</param>
    /// <param name="parms">The /DecodeParms, or null for the defaults.</param>
    /// <param name="truncated">Set to true if the data is damaged or ends early; rows that could not be decoded stay white.</param>
    /// <param name="sizeHint">Expected size in bytes (image rows × row bytes); determines the row count without /Rows.</param>
    /// <returns>The image rows.</returns>
    public static byte[] Decode(byte[] data, PdfDictionary? parms, ref bool truncated, int sizeHint = 0)
    {
        var k = (int)Math.Clamp(parms?.GetInteger(PdfName.Get("K")) ?? 0, int.MinValue, int.MaxValue);
        var columns = (int)Math.Clamp(parms?.GetInteger(PdfName.Get("Columns")) ?? 1728, 1, PdfLimits.MaxCcittColumns);
        var rows = (int)Math.Clamp(parms?.GetInteger(PdfName.Get("Rows")) ?? 0, 0, int.MaxValue);
        var byteAlign = parms?.GetBoolean(PdfName.Get("EncodedByteAlign")) ?? false;
        var blackIs1 = parms?.GetBoolean(PdfName.Get("BlackIs1")) ?? false;
        var endOfBlock = parms?.GetBoolean(PdfName.Get("EndOfBlock")) ?? true;
        var endOfLine = parms?.GetBoolean(PdfName.Get("EndOfLine")) ?? false;
        var rowBytes = (columns + 7) / 8;

        // Row count: with /EndOfBlock true (the default) the data end with EOFB or RTC, which overrides /Rows (ISO 32000-2, 7.4.6, Table 11) —
        // then up to the image height; with false, /Rows. Stopping at a smaller /Rows left the rest of the image white, where widely used
        // readers show it (docs/FEHLERGEDAECHTNIS.md, No. 729). Missing rows stay white. Every row needs at least one bit, so more rows than
        // the data has bits make no sense.
        var expected = endOfBlock
            ? sizeHint > 0 ? Math.Max(Math.Max(1, sizeHint / rowBytes), rows) : rows
            : rows > 0 ? rows : sizeHint > 0 ? Math.Max(1, sizeHint / rowBytes) : 0;
        expected = (int)Math.Min(expected, (long)data.Length * 8 + 64);
        // Image size known: do not allocate more rows than it needs (otherwise /Rows and /Columns from the file could request up to 1 GB)
        if (sizeHint > 0) expected = (int)Math.Min(expected, (long)sizeHint * 2 / rowBytes + 1);
        // Without the image size the row count comes from /Rows and the length of the data alone: start with at most 4 MB and grow with the
        // rows decoded — before, a kilobyte of data with a large /Columns and /Rows took nearly a gigabyte at once (docs/FEHLERGEDAECHTNIS.md,
        // No. 961)
        var first = sizeHint > 0 ? expected : (int)Math.Min(expected, Math.Max(16, (4 << 20) / rowBytes));
        if (endOfBlock && sizeHint <= 0)
        {
            // without the image size the rows run to the EOFB or RTC, which overrides /Rows (ISO 32000-2, 7.4.6, Table 11) — before they
            // stopped at /Rows, and the rows below it were lost on every way that decodes without the size (docs/FEHLERGEDAECHTNIS.md,
            // No. 1464)
            var flagged = false;
            // at least the rows of the first allocation, white below the end mark as with /Rows known (bounded as in
            // docs/FEHLERGEDAECHTNIS.md, No. 961)
            var decoded = Run(data, 0, data.Length, k, columns, 0, byteAlign, blackIs1, ref flagged, out _, out _, out var whole, out _, first, first,
                needed: rows, endOfLine: endOfLine);
            // data without EOFB or RTC read up to /Rows, as with EndOfBlock false: bits behind the rows of /Rows that are no rows (fill or
            // padding) leave that image without a report — the rows before them are the same in this one run; damage within /Rows is
            // reported
            if (flagged && expected > 0 && whole >= expected) return decoded[..(expected * rowBytes)];
            truncated |= flagged;
            return decoded;
        }
        // the rows the data must hold when they end without an end mark: those of the image, and with /EndOfBlock true only up to /Rows
        var height = sizeHint > 0 ? Math.Max(1, sizeHint / rowBytes) : 0;
        var needed = !endOfBlock ? expected : rows > 0 && height > 0 ? Math.Min(rows, height) : Math.Max(rows, height);
        return Run(data, 0, data.Length, k, columns, expected, byteAlign, blackIs1, ref truncated, out _, out _, out _, out _, first, needed: needed,
            endOfLine: endOfLine);
    }

    /// <summary>
    /// MMR for JBIG2 (ITU-T T.88, 6.2.6): Group 4 with exactly <paramref name="height"/> rows, black = 1.
    /// A following EOFB is consumed as well; <paramref name="endByte"/> is the first byte after it
    /// (halftones: several bit planes in a row).
    /// </summary>
    internal static byte[] DecodeMmr(byte[] data, int start, int end, int width, int height, out int endByte) =>
        DecodeMmr(data, start, end, width, height, out endByte, out _, out _, out _);

    /// <summary>
    /// As <see cref="DecodeMmr(byte[], int, int, int, int, out int)"/>, and what the data hold besides the rows.
    /// </summary>
    /// <param name="uncompressed">Whether the data use the uncompressed mode (ITU-T T.6, 2.3.1), which MMR data in JBIG2 must not (ITU-T T.88,
    /// 6.2.6) — read all the same.</param>
    /// <param name="damaged">Whether the data hold fewer than <paramref name="height"/> whole rows: a code ITU-T T.6 does not know, an
    /// extension other than the uncompressed mode, data or an EOFB that end before the last row, or a deviation of S-A A325 (the rows from
    /// there on are white or as read).</param>
    /// <param name="endOfBlock">Whether an EOFB ends the data (ITU-T T.6, 2.4.1.1).</param>
    internal static byte[] DecodeMmr(byte[] data, int start, int end, int width, int height, out int endByte, out bool uncompressed,
        out bool damaged, out bool endOfBlock)
    {
        var truncated = false;
        var result = Run(data, start, end, -1, width, height, false, true, ref truncated, out var endBit, out uncompressed, out var whole,
            out endOfBlock, needed: height);
        endByte = (int)Math.Min(end, (endBit + 7) >> 3);
        damaged = truncated || whole < height;
        return result;
    }

    /// <summary>
    /// Decodes the rows: <paramref name="expected"/> of them, or with 0 up to the end mark or the end of the data; <paramref name="whole"/>
    /// is the number of rows before the first damaged one (all rows if none is), <paramref name="endMark"/> whether an RTC or EOFB ends the
    /// rows. <paramref name="firstRows"/> are allocated at once; with
    /// <paramref name="expected"/> 0 at least <paramref name="keepRows"/> are returned, white below the rows decoded.
    /// </summary>
    /// <remarks>
    /// Data that break ITU-T T.4 or ITU-T T.6 where the rows still have one reading are read on and reported as damaged (S-A A325): a run or a
    /// changing element beyond the end of the row (cut at the row end), a changing element of vertical mode at or left of a0 (taken at a0),
    /// a make-up code after a make-up code other than 2 560 (added up), a first row coded two-dimensionally with /K > 0 (read against a
    /// white row; ITU-T T.4, 4.2.2), data that end without RTC or EOFB before <paramref name="needed"/> rows (white below), and a row without
    /// an EOL in front of it where <paramref name="endOfLine"/> says the rows have one (ISO 32000-2, 7.4.6, Table 11, EndOfLine; read as
    /// without the entry). None of these occurs in the 5 787 CCITT images of the test collection, none of which has /EndOfLine true
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1481, No. 1484). More two-dimensional rows in a row than /K − 1 are read as their tag bits say,
    /// without a report (S-A A324).
    /// </remarks>
    private static byte[] Run(byte[] data, int start, int end, int k, int columns, int expected, bool byteAlign, bool blackIs1,
        ref bool truncated, out long endBit, out bool uncompressed, out int whole, out bool endMark, int firstRows = 0, int keepRows = 0, int needed = 0,
        bool endOfLine = false)
    {
        var rowBytes = (columns + 7) / 8;
        var maxRows = expected > 0 ? expected : int.MaxValue;
        var white = blackIs1 ? (byte)0 : (byte)0xFF;
        // the rows allocated at once: those asked for (the size of the image is known), at most firstRows; the rest as they are decoded
        var size = (long)(firstRows > 0 ? firstRows : expected > 0 ? expected : 64) * rowBytes;
        StreamFilters.CheckSize(size);
        var output = new byte[size];
        output.AsSpan().Fill(white);

        var firstDamaged = -1;
        var reader = new BitReader(data, start, end);
        // Changing elements (colour changes) of the reference row and the current row, each with end markers
        var reference = new int[columns + 4];
        var current = new int[columns + 4];
        reference[0] = reference[1] = reference[2] = columns;
        var count = 0;
        var row = 0;
        var previousDamaged = false;
        endMark = false;
        // the uncompressed mode running on into the next row (Group 4, ITU-T T.6, 2.3.1)
        var carry = new UncompressedCarry();
        while (row < maxRows && (!reader.AtEnd || carry.Active))
        {
            // Start of row: fill bits and EOL (Group 3); two EOLs in a row = end (RTC / EOFB)
            var eols = 0;
            var tag = -1;
            // Group 4 with EncodedByteAlign: align to the byte boundary first, then look for EOFB; otherwise the fill zeros plus the start
            // of the next code look like an EOL and the image ends after a few rows (test file issue16485; other readers do the same; S-A A10)
            if (carry is { Active: true, Whites: 0, Black: false, Exit: false } && reader.Peek(11) == 0) carry = default;
            if (byteAlign && k < 0 && row > 0 && !carry.Active) reader.Align();
            while (!carry.Active && reader.TryEol())
            {
                eols++;
                if (k > 0) tag = reader.ReadBit();
            }
            endMark = eols >= 2;
            if (eols >= 2 || (reader.AtEnd && !carry.Active)) break;
            if (endOfLine && eols == 0 && !carry.Active) reader.Deviates = true;
            if (eols == 0 && byteAlign && !carry.Active) reader.Align();
            if (k > 0 && tag < 0) tag = reader.ReadBit();

            var twoD = k < 0 || (k > 0 && tag == 0);
            if (row == 0 && k > 0 && twoD) reader.Deviates = true;
            var ok = twoD
                ? Decode2D(ref reader, reference, current, out count, columns, ref carry, k < 0)
                : Decode1D(ref reader, current, out count, columns);

            if (output.Length < (long)(row + 1) * rowBytes)
            {
                StreamFilters.CheckSize((long)output.Length * 2);
                var old = output.Length;
                Array.Resize(ref output, (int)Math.Min((long)output.Length * 2, Array.MaxLength));
                output.AsSpan(old).Fill(white);
            }
            Paint(output.AsSpan(row * rowBytes, rowBytes), current, count, columns, !blackIs1);
            if (reader.Deviates && firstDamaged < 0) firstDamaged = row;
            row++;

            // The current row becomes the reference row
            (reference, current) = (current, reference);
            reference[count] = reference[count + 1] = reference[count + 2] = columns;

            if (ok)
            {
                previousDamaged = false;
                continue;
            }
            truncated = true;
            if (firstDamaged < 0) firstDamaged = row - 1;
            // Group 4 depends on the damaged row and stops
            if (k < 0) break;
            // Group 3 resynchronises at the next EOL. The damaged row is replaced by the previous row if that one was not damaged, else by a
            // white row, and the replacement is the reference row of what follows (ISO 32000-2, 7.4.6, Table 11, DamagedRowsBeforeError;
            // docs/FEHLERGEDAECHTNIS.md, No. 776; S-A A72), also without /EndOfLine true; the part decoded up to the fault is neither painted nor
            // referred to
            var damagedRow = output.AsSpan((row - 1) * rowBytes, rowBytes);
            if (row >= 2 && !previousDamaged)
            {
                output.AsSpan((row - 2) * rowBytes, rowBytes).CopyTo(damagedRow);
                (reference, current) = (current, reference);   // the changes of the previous row are the reference again
            }
            else
            {
                damagedRow.Fill(white);
                reference[0] = reference[1] = reference[2] = columns;   // an all-white reference row
            }
            previousDamaged = true;
            if (!reader.SeekEol()) break;
        }

        // An exit code of the uncompressed mode (without pixels) after a last row the mode filled, and an EOFB after the last row, still belong
        // to the data
        if (row == maxRows && carry is { Active: true, Whites: 0, Black: false, Exit: false } && reader.Peek(8) >> 1 == 1) reader.Skip(8);
        // An end mark is two EOLs: the EOFB (ITU-T T.6, 2.4.1.1) or the start of an RTC (ITU-T T.4, 4.1.4). One EOL alone is none: zero fill
        // bits and the first bits of whatever follows — the next bitplane of a JBIG2 halftone region without its EOFB (ITU-T T.88, C.5) —
        // can look like one, and taking it would put the end past the start of that plane; the end then stays before it
        // (docs/FEHLERGEDAECHTNIS.md, No. 1503)
        if (row == maxRows)
        {
            var beforeTheMark = reader.Position;
            if (reader.TryEol())
            {
                endMark = reader.TryEol();
                if (!endMark && !reader.AtEnd) reader.Seek(beforeTheMark);
            }
        }
        endBit = reader.Position;
        uncompressed = reader.Uncompressed;

        if (reader.Deviates || (!endMark && row < needed)) truncated = true;
        whole = firstDamaged < 0 ? row : firstDamaged;
        var rows = Math.Max(row, keepRows);
        if (expected == 0 && output.Length != (long)rows * rowBytes)
        {
            var old = output.Length;
            Array.Resize(ref output, rows * rowBytes);
            if (output.Length > old) output.AsSpan(old).Fill(white);
        }
        return output;
    }

    // ------------------------------------------------------------ Rows

    private static bool Decode1D(ref BitReader reader, int[] changes, out int count, int columns)
    {
        count = 0;
        var a0 = 0;
        var color = 0;   // 0 = white (every row starts white), 1 = black
        while (a0 < columns)
        {
            // the entrance to the uncompressed mode in place of a run (ITU-T T.4, Table 5: 000000001111)
            if (reader.Peek(12) == 0b0000_0000_1111)
            {
                reader.Skip(12);
                var none = new UncompressedCarry();
                if (!Uncompressed(ref reader, changes, ref count, ref a0, out color, columns, ref none, false)) return false;
                continue;
            }
            var run = ReadRun(ref reader, color);
            if (run < 0) return false;
            a0 += run;
            if (a0 > columns) reader.Deviates = true;
            Add(changes, ref count, a0, columns);
            color ^= 1;
        }
        return true;
    }

    /// <summary>Two-dimensional coding (ITU-T T.4, 4.2 / ITU-T T.6): changing elements relative to the row above.</summary>
    private static bool Decode2D(ref BitReader reader, int[] reference, int[] changes, out int count, int columns, ref UncompressedCarry carry,
        bool runsOn)
    {
        count = 0;
        var a0 = -1;     // imaginary white pixel before the row
        var color = 0;
        var bi = 0;
        if (carry.Active)
        {
            // the uncompressed mode from the row before: its rest of a pattern first, then on in the mode unless it ended there
            var position = 0;
            var exit = carry.Exit;
            var tag = carry.Tag;
            carry.Active = false;
            if (!Emit(changes, ref count, ref position, carry.Whites, carry.Black, columns, ref carry, runsOn, exit, tag)) return false;
            if (carry.Active) return true;
            if (!exit && position == columns)
            {
                carry = new UncompressedCarry { Active = true };
                return true;
            }
            if (exit)
            {
                color = tag;
                if ((count & 1) != color) Add(changes, ref count, position, columns);
            }
            else if (!Uncompressed(ref reader, changes, ref count, ref position, out color, columns, ref carry, runsOn)) return false;
            if (carry.Active) return true;
            a0 = position;
        }
        while (a0 < columns)
        {
            // b1: first changing element of the reference row to the right of a0 with the opposite colour of a0;
            // even indices change to black, odd ones to white
            while (bi > 0 && reference[bi - 1] > a0) bi--;
            while (reference[bi] <= a0) bi++;
            if ((bi & 1) != color) bi++;
            int b1 = reference[bi], b2 = reference[bi + 1];

            // the entrance to the uncompressed mode in place of a mode code (ITU-T T.4, Table 4 extension 0000001 with 111; Table 5)
            if (reader.Peek(10) == 0b00_0000_1111)
            {
                reader.Skip(10);
                var position = Math.Max(a0, 0);
                if (!Uncompressed(ref reader, changes, ref count, ref position, out color, columns, ref carry, runsOn)) return false;
                if (carry.Active) return true;   // the row ended inside the mode: it runs on into the next row
                a0 = position;
                continue;
            }
            var mode = ModeTable[reader.Peek(7)];
            if (mode == 0) return false;
            reader.Skip(mode & 0xF);
            switch (mode >> 4)
            {
                case Pass:
                    a0 = b2;
                    break;
                case Horizontal:
                    var run1 = ReadRun(ref reader, color);
                    var run2 = run1 < 0 ? -1 : ReadRun(ref reader, color ^ 1);
                    if (run2 < 0) return false;
                    var a1 = Math.Max(a0, 0) + run1;
                    if (a1 + run2 > columns) reader.Deviates = true;
                    Add(changes, ref count, a1, columns);
                    a0 = a1 + run2;
                    Add(changes, ref count, a0, columns);
                    break;
                case >= VerticalLeft3 and <= VerticalRight3:
                    // a1 lies right of a0 (on the imaginary element before the row: at 0 or right of it) and within the row
                    var vertical = b1 + (mode >> 4) - Vertical0;
                    if (vertical > columns || (a0 < 0 ? vertical < 0 : vertical <= a0)) reader.Deviates = true;
                    a0 = Math.Max(vertical, Math.Max(a0, 0));
                    Add(changes, ref count, a0, columns);
                    color ^= 1;
                    break;
                default:
                    return false;   // not reached: ModeTable has no other codes (the other extensions are not defined, mode 0 above)
            }
        }
        return true;
    }

    /// <summary>
    /// The uncompressed mode (ITU-T T.4, 4.2.1.3.3, Table 5; ITU-T T.6, 2.3.1, Table 4), entered at <paramref name="position"/>: the pixels follow one
    /// by one — k zeros and a one are k white pixels and a black one (k = 0 … 4), 000001 five white ones; 6 to 10 zeros and a one leave the mode
    /// after k − 6 white pixels, and the tag bit after it is the colour of the next run (1 black). The colour so far is that of the changing
    /// elements (white at an even count). In Group 4 (<paramref name="runsOn"/>) the last pixels of a row and the first of the next form one
    /// pattern (ITU-T T.6, 2.3.1): what does not fit goes into <paramref name="carry"/>, the row ends, and the next row goes on in the mode; in Group 3
    /// a row ends with its EOL, so pixels beyond it make the row damaged. At 11 zeros or more (an EOL, or the end of the data) the row ends
    /// without taking them: complete where the mode filled it in Group 3, otherwise damaged (false). The reading of the mode is the one
    /// decided in docs/ENTSCHEIDUNGEN.md (docs/FEHLERGEDAECHTNIS.md, No. 1020).
    /// </summary>
    private static bool Uncompressed(ref BitReader reader, int[] changes, ref int count, ref int position, out int color, int columns,
        ref UncompressedCarry carry, bool runsOn)
    {
        color = count & 1;
        reader.Uncompressed = true;
        while (true)
        {
            // the zeros of the code, counted without taking them: 11 or more are an EOL (or the end of the data), which stays for the
            // resynchronisation of Group 3 — a row the mode filled ends there complete, any other is damaged
            var zeros = BitOperations.LeadingZeroCount((uint)reader.Peek(11)) - 21;
            if (zeros > 10) return position == columns && !runsOn;
            reader.Skip(zeros + 1);   // the zeros and the one that ends the code
            var whites = zeros <= 5 ? zeros : zeros - 6;
            var black = zeros <= 4;
            var exit = zeros >= 6;
            var tag = exit ? reader.ReadBit() : 0;
            if (!Emit(changes, ref count, ref position, whites, black, columns, ref carry, runsOn, exit, tag)) return false;
            if (carry.Active) return true;
            if (!exit)
            {
                // a full row with the mode still on: it goes on in the next row
                if (position == columns && runsOn)
                {
                    carry = new UncompressedCarry { Active = true };
                    return true;
                }
                continue;
            }
            // exit: the tag bit gives the colour from here on
            color = tag;
            if ((count & 1) != color) Add(changes, ref count, position, columns);
            return true;
        }
    }

    /// <summary>
    /// The pixels of one pattern of the uncompressed mode: <paramref name="whites"/> white ones, then a black one if <paramref name="black"/>.
    /// Where the row ends first, the rest goes into <paramref name="carry"/> (Group 4) or the row is damaged (false).
    /// </summary>
    private static bool Emit(int[] changes, ref int count, ref int position, int whites, bool black, int columns, ref UncompressedCarry carry,
        bool runsOn, bool exit, int tag)
    {
        var pixels = whites + (black ? 1 : 0);
        for (var i = 0; i < pixels; i++)
        {
            if (position >= columns)
            {
                if (!runsOn) return false;
                var left = pixels - i;
                carry = new UncompressedCarry { Active = true, Whites = Math.Max(0, whites - i), Black = black, Exit = exit, Tag = tag };
                if (left == 1 && black) carry.Whites = 0;
                return true;
            }
            var value = black && i == pixels - 1 ? 1 : 0;
            if ((count & 1) != value) Add(changes, ref count, position, columns);
            position++;
        }
        return true;
    }

    /// <summary>The uncompressed mode carried over the end of a row (Group 4): the rest of a pattern and whether it was the exit.</summary>
    private struct UncompressedCarry
    {
        public bool Active;
        public int Whites;
        public bool Black;
        public bool Exit;
        public int Tag;
    }

    /// <summary>Appends a changing element; a second one at the same or an earlier position cancels the previous one (run of length 0).</summary>
    private static void Add(int[] changes, ref int count, int position, int columns)
    {
        if (position > columns) position = columns;
        if (count > 0 && position <= changes[count - 1])
        {
            count--;
            return;
        }
        changes[count++] = position;
    }

    /// <summary>Paints a row from the changing elements: black between an even and the following odd element.</summary>
    private static void Paint(Span<byte> row, int[] changes, int count, int columns, bool blackIsZero)
    {
        for (var i = 0; i < count; i += 2)
        {
            var from = changes[i];
            var to = i + 1 < count ? changes[i + 1] : columns;
            if (from >= to) continue;
            int first = from >> 3, last = (to - 1) >> 3;
            var firstMask = (byte)(0xFF >> (from & 7));
            var lastMask = (byte)(0xFF << (7 - ((to - 1) & 7)));
            if (first == last)
            {
                Set(ref row[first], (byte)(firstMask & lastMask), blackIsZero);
                continue;
            }
            Set(ref row[first], firstMask, blackIsZero);
            row[(first + 1)..last].Fill(blackIsZero ? (byte)0 : (byte)0xFF);
            Set(ref row[last], lastMask, blackIsZero);
        }
    }

    private static void Set(ref byte target, byte mask, bool clear)
    {
        if (clear) target &= (byte)~mask;
        else target |= mask;
    }

    /// <summary>
    /// Reads the run length of one colour: make-up codes (≥ 64) up to the terminating code; −1 for an invalid code or a sum beyond
    /// <see cref="PdfLimits.MaxCcittRun"/>.
    /// </summary>
    private static int ReadRun(ref BitReader reader, int color)
    {
        var table = color == 0 ? WhiteTable : BlackTable;
        var bits = color == 0 ? WhiteBits : BlackBits;
        var total = 0;
        var makeup = 0;
        while (true)
        {
            var entry = table[reader.Peek(bits)];
            if (entry == 0) return -1;
            reader.Skip(entry & 0xF);
            var run = entry >> 4;
            // a make-up code follows a make-up code only after 2 560 (ITU-T T.4, 4.1.1 and the note to Table 3b)
            if (run >= 64)
            {
                if (makeup is not (0 or 2560)) reader.Deviates = true;
                makeup = run;
            }
            total += run;
            if (run < 64) return total;
            if (total > PdfLimits.MaxCcittRun) return -1;
        }
    }

    // ------------------------------------------------------------ Bits

    private struct BitReader(byte[] data, int start, int end)
    {
        private readonly long _end = (long)end * 8;
        private long _pos = (long)start * 8;

        /// <summary>Whether the uncompressed mode was entered.</summary>
        public bool Uncompressed { get; set; }

        /// <summary>Whether the data broke ITU-T T.4 or ITU-T T.6 where the rows still have one reading (see <see cref="Run"/>).</summary>
        public bool Deviates { get; set; }

        public readonly bool AtEnd => _pos >= _end;

        public readonly long Position => Math.Min(_pos, _end);

        /// <summary>Next <paramref name="n"/> bits (≤ 16), zeros beyond the end.</summary>
        public readonly int Peek(int n)
        {
            var i = (int)(_pos >> 3);
            var window = (uint)(Byte(i) << 16 | Byte(i + 1) << 8 | Byte(i + 2));
            return (int)((window << (int)(_pos & 7)) >> (24 - n)) & ((1 << n) - 1);
        }

        private readonly int Byte(int i) => (uint)i < (uint)end ? data[i] : 0;

        public void Skip(int n) => _pos += n;

        /// <summary>Goes back to a position <see cref="Position"/> gave.</summary>
        public void Seek(long position) => _pos = position;

        public int ReadBit()
        {
            var bit = Peek(1);
            _pos++;
            return bit;
        }

        public void Align() => _pos = (_pos + 7) & ~7L;

        /// <summary>
        /// Skips an EOL (at least 11 zeros, then a 1, including fill bits before it).
        /// If the zeros run to the end, they are padding and the reader is placed at the end.
        /// </summary>
        public bool TryEol()
        {
            var p = _pos;
            while (p < _end && Bit(p) == 0) p++;
            if (p >= _end)
            {
                _pos = _end;   // only zeros left: padding up to the end
                return false;
            }
            if (p - _pos < 11) return false;
            _pos = p + 1;
            return true;
        }

        /// <summary>Advances to the start of the next EOL (after a damaged row in Group 3).</summary>
        public bool SeekEol()
        {
            var zeros = 0;
            for (var p = _pos; p < _end; p++)
            {
                if (Bit(p) == 0)
                {
                    zeros++;
                    continue;
                }
                if (zeros >= 11)
                {
                    _pos = p - zeros;
                    return true;
                }
                zeros = 0;
            }
            _pos = _end;
            return false;
        }

        private readonly int Bit(long p) => (data[(int)(p >> 3)] >> (7 - (int)(p & 7))) & 1;
    }

    // ------------------------------------------------------------ Code tables (ITU-T T.4, Tables 2, 3a, 3b and 4)

    private const int Pass = 1, Horizontal = 2, VerticalLeft3 = 3, Vertical0 = 6, VerticalRight3 = 9;

    private const int WhiteBits = 12, BlackBits = 13;

    // The codes come before the lookup tables because static fields are initialised in textual order

    internal static readonly string[] WhiteTerminating =
    [
        "00110101", "000111", "0111", "1000", "1011", "1100", "1110", "1111",
        "10011", "10100", "00111", "01000", "001000", "000011", "110100", "110101",
        "101010", "101011", "0100111", "0001100", "0001000", "0010111", "0000011", "0000100",
        "0101000", "0101011", "0010011", "0100100", "0011000", "00000010", "00000011", "00011010",
        "00011011", "00010010", "00010011", "00010100", "00010101", "00010110", "00010111", "00101000",
        "00101001", "00101010", "00101011", "00101100", "00101101", "00000100", "00000101", "00001010",
        "00001011", "01010010", "01010011", "01010100", "01010101", "00100100", "00100101", "01011000",
        "01011001", "01011010", "01011011", "01001010", "01001011", "00110010", "00110011", "00110100",
    ];

    /// <summary>Make-up codes for 64, 128, … 1728.</summary>
    internal static readonly string[] WhiteMakeup =
    [
        "11011", "10010", "010111", "0110111", "00110110", "00110111", "01100100", "01100101",
        "01101000", "01100111", "011001100", "011001101", "011010010", "011010011", "011010100", "011010101",
        "011010110", "011010111", "011011000", "011011001", "011011010", "011011011", "010011000", "010011001",
        "010011010", "011000", "010011011",
    ];

    internal static readonly string[] BlackTerminating =
    [
        "0000110111", "010", "11", "10", "011", "0011", "0010", "00011",
        "000101", "000100", "0000100", "0000101", "0000111", "00000100", "00000111", "000011000",
        "0000010111", "0000011000", "0000001000", "00001100111", "00001101000", "00001101100", "00000110111", "00000101000",
        "00000010111", "00000011000", "000011001010", "000011001011", "000011001100", "000011001101", "000001101000", "000001101001",
        "000001101010", "000001101011", "000011010010", "000011010011", "000011010100", "000011010101", "000011010110", "000011010111",
        "000001101100", "000001101101", "000011011010", "000011011011", "000001010100", "000001010101", "000001010110", "000001010111",
        "000001100100", "000001100101", "000001010010", "000001010011", "000000100100", "000000110111", "000000111000", "000000100111",
        "000000101000", "000001011000", "000001011001", "000000101011", "000000101100", "000001011010", "000001100110", "000001100111",
    ];

    internal static readonly string[] BlackMakeup =
    [
        "0000001111", "000011001000", "000011001001", "000001011011", "000000110011", "000000110100", "000000110101", "0000001101100",
        "0000001101101", "0000001001010", "0000001001011", "0000001001100", "0000001001101", "0000001110010", "0000001110011", "0000001110100",
        "0000001110101", "0000001110110", "0000001110111", "0000001010010", "0000001010011", "0000001010100", "0000001010101", "0000001011010",
        "0000001011011", "0000001100100", "0000001100101",
    ];

    /// <summary>Extended make-up codes for both colours: 1792, 1856, … 2560.</summary>
    internal static readonly string[] ExtendedMakeup =
    [
        "00000001000", "00000001100", "00000001101", "000000010010", "000000010011", "000000010100", "000000010101",
        "000000010110", "000000010111", "000000011100", "000000011101", "000000011110", "000000011111",
    ];

    /// <summary>Entry per possible bit sequence: (run length &lt;&lt; 4) | code length, 0 = invalid.</summary>
    private static readonly int[] WhiteTable = Build(WhiteBits, WhiteTerminating, WhiteMakeup);

    private static readonly int[] BlackTable = Build(BlackBits, BlackTerminating, BlackMakeup);

    /// <summary>Mode codes, looking 7 bits ahead: (mode &lt;&lt; 4) | code length.</summary>
    private static readonly int[] ModeTable = BuildModes();

    private static int[] Build(int bits, string[] terminating, string[] makeup)
    {
        var table = new int[1 << bits];
        for (var i = 0; i < terminating.Length; i++) Fill(table, bits, terminating[i], i);
        for (var i = 0; i < makeup.Length; i++) Fill(table, bits, makeup[i], (i + 1) * 64);
        for (var i = 0; i < ExtendedMakeup.Length; i++) Fill(table, bits, ExtendedMakeup[i], 1792 + i * 64);
        return table;
    }

    private static int[] BuildModes()
    {
        var table = new int[128];
        Fill(table, 7, "0001", Pass);
        Fill(table, 7, "001", Horizontal);
        Fill(table, 7, "1", Vertical0);
        Fill(table, 7, "011", Vertical0 + 1);
        Fill(table, 7, "000011", Vertical0 + 2);
        Fill(table, 7, "0000011", Vertical0 + 3);
        Fill(table, 7, "010", Vertical0 - 1);
        Fill(table, 7, "000010", Vertical0 - 2);
        Fill(table, 7, "0000010", Vertical0 - 3);
        return table;
    }

    /// <summary>Sets all bit sequences that start with the code to (value, length).</summary>
    private static void Fill(int[] table, int bits, string code, int value)
    {
        var prefix = Convert.ToInt32(code, 2) << (bits - code.Length);
        var span = 1 << (bits - code.Length);
        for (var i = 0; i < span; i++) table[prefix + i] = (value << 4) | code.Length;
    }
}
