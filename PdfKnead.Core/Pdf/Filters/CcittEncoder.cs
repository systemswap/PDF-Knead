namespace PdfKnead.Core.Pdf.Filters;

/// <summary>
/// Encodes CCITT Group 4 (ITU-T T.6, "MMR"), for black-and-white images when compressing. Lossless; scans typically shrink to a tenth or
/// less. Written from the standard: the two-dimensional coding of ITU-T T.4, 4.2 (the changing elements a0, a1, a2, b1, b2 of 4.2.1.3.1,
/// the three modes of 4.2.1.3.2 and the coding procedure of 4.2.1.3.3 with the codes of Table 4) as ITU-T T.6, 2.2 uses it — every line
/// against the line above, the first against an imaginary white line, no EOL between lines, EOFB at the end. Run lengths with the codes of
/// ITU-T T.4, 4.1.1 (Tables 2, 3a and 3b), shared with the decoder (<see cref="CcittFax"/>). No code of another encoder was used
/// (docs/LIZENZPRUEFUNG.md).
/// </summary>
public static class CcittEncoder
{
    /// <summary>
    /// Encodes 1-bit rows (most significant bit first, <paramref name="rowBytes"/> per row). Black is a bit equal to 1 if
    /// <paramref name="blackIs1"/> is set, otherwise 0, matching /BlackIs1 in the /DecodeParms (/K -1, /Columns, /Rows).
    /// </summary>
    /// <remarks>
    /// The time is linear in the number of pixels: every row is first turned into the list of its changing elements, and the search for
    /// a1, b1 and b2 walks these lists forward. A search from a0 on every step took time quadratic in the width on a row with many changes
    /// under a row with long runs (docs/FEHLERGEDAECHTNIS.md, No. 1480).
    /// </remarks>
    /// <param name="bits">The rows.</param>
    /// <param name="width">Width in px (/Columns).</param>
    /// <param name="height">Number of rows (/Rows).</param>
    /// <param name="rowBytes">Bytes per row in <paramref name="bits"/>.</param>
    /// <param name="blackIs1">Whether a 1 bit is black.</param>
    /// <param name="byteAlign">Pad every row to whole bytes (/EncodedByteAlign true; only for testing the decoder).</param>
    /// <param name="cancel">Checked before every row.</param>
    /// <returns>The encoded data, terminated by EOFB.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancel"/> was cancelled.</exception>
    public static byte[] EncodeG4(ReadOnlySpan<byte> bits, int width, int height, int rowBytes, bool blackIs1, bool byteAlign = false,
        CancellationToken cancel = default)
    {
        var writer = new BitWriter(Math.Max(64, bits.Length / 8));
        // the changing elements of the reference and the coding line, each list closed by two elements at the end of the line
        var reference = new int[width + 2];
        var coding = new int[width + 2];
        var referenceCount = Changes(default, width, blackIs1, reference);   // initially a white row
        for (var y = 0; y < height; y++)
        {
            cancel.ThrowIfCancellationRequested();
            var codingCount = Changes(bits.Slice(y * rowBytes, rowBytes), width, blackIs1, coding);
            EncodeRow(ref writer, coding, reference, referenceCount, width);
            if (byteAlign) writer.Align();
            (reference, coding, referenceCount) = (coding, reference, codingCount);
        }
        // EOFB: two EOLs
        writer.Write("000000000001");
        writer.Write("000000000001");
        return writer.ToArray();
    }

    /// <summary>
    /// The changing elements of one row (ITU-T T.4, 4.2.1.3.1): the positions whose colour differs from that of the element before them
    /// (before the first element an imaginary white one), then <paramref name="width"/> twice; an empty <paramref name="row"/> is white.
    /// Changes alternate in colour: the one at an even index is black, the one at an odd index white.
    /// </summary>
    /// <returns>The number of changing elements in the row, without the two at the end.</returns>
    private static int Changes(ReadOnlySpan<byte> row, int width, bool blackIs1, int[] changes)
    {
        var count = 0;
        var previous = 0;
        if (!row.IsEmpty)
            for (var x = 0; x < width; x++)
            {
                var black = (((row[x >> 3] >> (7 - (x & 7))) & 1) == 1) == blackIs1 ? 1 : 0;
                if (black != previous) changes[count++] = x;
                previous = black;
            }
        changes[count] = width;
        changes[count + 1] = width;
        return count;
    }

    /// <summary>The codes of the vertical mode (ITU-T T.4, Table 4), for a1 − b1 from −3 (VL3) to +3 (VR3).</summary>
    private static readonly string[] Vertical = ["0000010", "000010", "010", "1", "011", "000011", "0000011"];

    private const string Pass = "0001", Horizontal = "001";

    /// <summary>
    /// One coding line against its reference line, both as lists of changing elements, as ITU-T T.4, 4.2.1.3.2 to 4.2.1.3.4 describe it:
    /// a0 starts on an imaginary white changing element just before the first element. From a0: a1 the next changing element on the
    /// coding line, b1 the first changing element on the reference line to the right of a0 whose colour is opposite to that of a0, b2 the
    /// next one after b1. If b2 lies to the left of a1, pass mode, and a0 moves to below b2 (its colour stays). Otherwise, if a1 is at most
    /// three elements from b1, vertical mode, and a0 moves to a1; else horizontal mode with the runs a0a1 and a1a2 (a2 the next changing
    /// element after a1), and a0 moves to a2. Beyond the line imaginary changing elements stand at its end. The line is done when a0
    /// reaches its end.
    /// </summary>
    /// <remarks>
    /// a0 only moves right, so the index of a1 only grows. The index of b1 steps back at most two places: between a0 and b1 lies at most
    /// one changing element of the reference line (the colours alternate), and a0 moves at most three elements to the left of b1.
    /// </remarks>
    private static void EncodeRow(ref BitWriter writer, int[] coding, int[] reference, int referenceCount, int width)
    {
        int a0 = -1, colour = 0;   // the imaginary white element before the line
        int i = 0, j = 0;          // the index of a1 on the coding line, of b1 on the reference line
        while (a0 < width)
        {
            while (coding[i] <= a0) i++;
            var a1 = coding[i];
            while (j > 0 && reference[j - 1] > a0) j--;
            while (reference[j] <= a0) j++;
            // b1 has the colour opposite to that of a0: a black change (even index) after white, a white one (odd index) after black
            if (j < referenceCount && (j & 1) != colour) j++;
            var b1 = reference[j];
            var b2 = j < referenceCount ? reference[j + 1] : width;
            if (b2 < a1)
            {
                writer.Write(Pass);
                a0 = b2;
            }
            else if (Math.Abs(a1 - b1) <= 3)
            {
                writer.Write(Vertical[a1 - b1 + 3]);
                a0 = a1;
                colour ^= 1;
            }
            else
            {
                var a2 = coding[i + 1];
                writer.Write(Horizontal);
                // the run a0a1 in the colour of a0 — at the start of the line, where a0 is the imaginary element, one shorter (ITU-T T.4, 4.2.1.3.4)
                WriteRun(ref writer, a1 - Math.Max(a0, 0), white: colour == 0);
                WriteRun(ref writer, a2 - a1, white: colour != 0);
                a0 = a2;
            }
        }
    }

    /// <summary>
    /// A run length (ITU-T T.4, 4.1.1 and the note to Table 3b): from 2560 on, the make-up code of 2560 as often as needed; then a make-up
    /// code for a multiple of 64 if the rest is 64 or more (Tables 3a and 3b, the extended ones of 3b from 1792 on, which both colours
    /// share); then the terminating code of the rest (Table 2).
    /// </summary>
    private static void WriteRun(ref BitWriter writer, int run, bool white)
    {
        var terminating = white ? CcittFax.WhiteTerminating : CcittFax.BlackTerminating;
        var makeup = white ? CcittFax.WhiteMakeup : CcittFax.BlackMakeup;
        while (run >= 2560)
        {
            writer.Write(CcittFax.ExtendedMakeup[^1]);
            run -= 2560;
        }
        if (run >= 64)
        {
            var m = run / 64 * 64;
            writer.Write(m <= 1728 ? makeup[m / 64 - 1] : CcittFax.ExtendedMakeup[(m - 1792) / 64]);
            run -= m;
        }
        writer.Write(terminating[run]);
    }

    private struct BitWriter(int capacity)
    {
        private byte[] _data = new byte[capacity];
        private int _length;
        private int _bit;   // bits used in the last byte

        public void Write(string code)
        {
            foreach (var c in code)
            {
                if (_bit == 0)
                {
                    if (_length == _data.Length) Array.Resize(ref _data, _data.Length * 2);
                    _data[_length++] = 0;
                }
                if (c == '1') _data[_length - 1] |= (byte)(0x80 >> _bit);
                _bit = (_bit + 1) & 7;
            }
        }

        /// <summary>Fills the remaining bits of the byte with zeros (/EncodedByteAlign).</summary>
        public void Align() => _bit = 0;

        public readonly byte[] ToArray() => _data[.._length];
    }
}
