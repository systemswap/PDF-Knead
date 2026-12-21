namespace PdfKnead.Core.Pdf.Filters.Jbig2;

/// <summary>
/// Work limit against malicious files (nonsensical sizes, endless loops on 0xFF padding). Sized by the image size in the
/// PDF file — a real image needs a few passes over its area — and by the encoded data: every symbol costs a base price, and a
/// dictionary of 262 144 tiny symbols for a small image (a stress test of a reference reader) ran out of a budget sized by the image
/// alone, while 300 bytes of crafted data must still not keep the decoder busy for 40 s (found by fuzzing); so each byte of data buys
/// 64 units of work (docs/FEHLERGEDAECHTNIS.md, No. 437). With a fixed limit of 2 gigapixels there was no bound at all.
/// </summary>
/// <param name="imagePixels">Pixels of the image in the PDF file.</param>
/// <param name="dataLength">Bytes of encoded data (globals and the image's own).</param>
internal sealed class Jbig2Budget(long imagePixels = 1L << 26, long dataLength = 0)
{
    private readonly long _limit = Math.Clamp(16 * imagePixels + (16L << 20) + 64 * Math.Max(0, dataLength), 0, 1L << 31);
    private readonly long _maxBitmap = Math.Clamp(4 * imagePixels + (16L << 20), 0, 1L << 31);
    private long _spent;

    /// <summary>Checks whether a bitmap of this size may be allocated; if it is too large for the image, aborts before the memory is taken.</summary>
    public void Allocate(long width, long height)
    {
        if (width * height > _maxBitmap) throw new Jbig2Exception("JBIG2: Bitmap größer als das Bild");
    }

    /// <summary>The most rows a bitmap <paramref name="width"/> pixels wide may have (<see cref="Allocate"/>).</summary>
    public long MaxRows(long width) => width <= 0 ? long.MaxValue : _maxBitmap / width;

    /// <summary>Charges work for <paramref name="pixels"/> pixels plus a base price per call (region, symbol, placement); otherwise
    /// millions of empty symbols would cost nothing and keep the decoder busy for 40 s.</summary>
    public void Spend(long pixels)
    {
        _spent += Math.Max(0, pixels) + 64;
        if (_spent > _limit) throw new Jbig2Exception("JBIG2: zu viel Arbeit");
    }

    /// <summary>
    /// Charges a context array of <paramref name="bytes"/> bytes (ITU-T T.88, 6.2.5.1, 6.3.5.1, A.3), eight bytes like one pixel; one a symbol
    /// dictionary keeps for the next (7.4.2.1.1, bit 9) stays until the image is decoded and costs eight times a byte. Unpaid, a stream of
    /// cheap regions allocated 64 KB each, and dictionaries that kept their contexts held 72 KB each (docs/FEHLERGEDAECHTNIS.md, No. 1450).
    /// </summary>
    public void Contexts(long bytes, bool kept = false) => Spend(kept ? bytes * 8 : bytes / 8);

    private int _tableLines;

    /// <summary>
    /// Charges <paramref name="lines"/> lines of a code table segment (ITU-T T.88, 7.4.13, B.2): all tables of the image together hold at
    /// most <see cref="PdfLimits.MaxJbig2TableLines"/> lines, since they stay until the image is decoded (docs/FEHLERGEDAECHTNIS.md, No. 1450).
    /// </summary>
    public void TableLines(int lines)
    {
        _tableLines += lines;
        if (_tableLines > PdfLimits.MaxJbig2TableLines) throw new Jbig2Exception("JBIG2: zu viele Tabellenzeilen");
        Spend(lines);
    }

    /// <summary>
    /// What the decoder met that ITU-T T.88 does not allow, by a short code each. ITU-T T.88, 6.1 leaves a decoder free there; this one decodes on
    /// as each place says, and it reports the image as damaged where the result may differ from what the data meant (S-A A318), but passes
    /// over in silence what changes nothing in the image (S-A A319).
    /// </summary>
    public HashSet<string> Deviations { get; } = [];

    /// <summary>Whether a deviation reported as damage was met (<see cref="Deviate"/>).</summary>
    public bool Damaged { get; private set; }

    /// <summary>Notes the deviation <paramref name="code"/>; with <paramref name="damage"/> the image is reported as damaged.</summary>
    public void Deviate(string code, bool damage)
    {
        Deviations.Add(code);
        Damaged |= damage;
    }

    /// <summary>
    /// At the end of the arithmetically coded data of a segment: did the decoder run past them (<see cref="MqDecoder.PastEnd"/>)? Then data
    /// were cut off — the segment shorter than its length, the stream shorter than the segment — and what was decoded from 1-bits
    /// beyond is no part of the image: the image is reported as damaged, not counted as whole (ITU-T T.88, E.3.6; docs/FEHLERGEDAECHTNIS.md,
    /// No. 1450). Data that do not end at a marker where the decoder stops are in error as well (E.3.6), and are
    /// reported the same (No. 1463).
    /// </summary>
    public void ArithmeticEnd(MqDecoder decoder)
    {
        // where the data stop before their end, the decoder stands on the 0xFF of the terminating marker (ITU-T T.88, E.3.6): otherwise the
        // data are in error — read as decoded, reported as damage (S-A A318)
        if (decoder.PastEnd > ArithmeticSlack || decoder.PastEnd == 0 && !decoder.AtMarker) Deviate("arithmetic-end", damage: true);
    }

    /// <summary>Bytes of 1-bits past the end that data without their end marker may need (<see cref="ArithmeticEnd"/>).</summary>
    private const int ArithmeticSlack = 2;
}

/// <summary>Exported symbols of a symbol dictionary, plus the retained contexts if any and how it was coded (ITU-T T.88, 7.4.2.1.1, 7.4.2.2).</summary>
internal sealed record Jbig2SymbolDictionary(List<Jbig2Bitmap> Symbols, byte[]? Gb, byte[]? Gr, Jbig2DictionaryCoding Coding);

/// <summary>
/// The settings a dictionary that uses the retained contexts of another must share with it (ITU-T T.88, 7.4.2.2): SDHUFF, SDREFAGG,
/// SDTEMPLATE, SDRTEMPLATE and the AT pixels of both templates, each set packed a byte per value.
/// </summary>
internal readonly record struct Jbig2DictionaryCoding(bool Huffman, bool RefAgg, int Template, int RefineTemplate, long At, long RefineAt)
{
    /// <summary>The AT values <paramref name="values"/> packed a byte each, the first in the highest byte.</summary>
    public static long Pack(int[] values)
    {
        long packed = 0;
        foreach (var v in values) packed = (packed << 8) | (byte)v;
        return packed;
    }
}

/// <summary>Settings of a text region (ITU-T T.88, 6.4.2); also used for aggregate symbols in the dictionary.</summary>
internal sealed class Jbig2TextParams
{
    public bool Huffman;
    public bool Refine;
    public int Width;
    public int Height;
    public int Instances;
    public int LogStrips;
    public IReadOnlyList<Jbig2Bitmap> Symbols = [];
    public int SymbolCodeLength;
    public Jbig2Huffman? SymbolTable;   // null with Huffman: symbol IDs of fixed length (aggregate in the dictionary)
    public int DefaultPixel;
    public int Operator;
    public bool Transposed;
    public int RefCorner;
    public int DsOffset;
    public int RefineTemplate;
    public int[] RefineAt = [-1, -1, -1, -1];
    public Jbig2Huffman? Fs, Ds, Dt, Rdw, Rdh, Rdx, Rdy, RSize;
}

/// <summary>The decoding procedures of ITU-T T.88, clause 6.</summary>
internal static class Jbig2Regions
{
    // Context for SLTP with TPGDON (ITU-T T.88, 6.2.5.7), in the bit order of 6.2.5.3
    private static readonly int[] TpgdonContexts = [0x9B25, 0x0795, 0x00E5, 0x0195];

    /// <summary>
    /// Context for SLTP with the extended template (ITU-T T.88, 6.2.5.7, GBTEMPLATE 0 and EXTTEMPLATE 1): Figure 8 gives the pixel values of the
    /// template of GBTEMPLATE 0 — rows −2, −1, 0 with 5, 7 and 4 pixels, „10011“, „0110010“, „0101“ from left to right —; Figure 3(b) has the
    /// same shape, so each value goes to the pixel of Figure 3(b) at the same place, the AT pixels at their nominal places (6.2.5.7, NOTE: the
    /// same values wherever the AT pixels are). In the bit order of <see cref="ExtendedRow"/>: 0x5749. No conformance data covers it; the
    /// sample software of the norm forms it otherwise. Decided on 20.11.2026: after Figure 8 rather than refused
    /// (docs/normabgleich/sonderregeln.md, S-B B50; docs/FEHLERGEDAECHTNIS.md, No. 990).
    /// </summary>
    internal static readonly int ExtendedTpgdonContext = ExtendedSltp();

    private static int ExtendedSltp()
    {
        string[] figure8 = ["10011", "0110010", "0101"];
        int Value(int dx, int dy)
        {
            var (row, left) = dy switch { -2 => (figure8[0], -2), -1 => (figure8[1], -3), _ => (figure8[2], -4) };
            return row[dx - left] - '0';
        }
        (int X, int Y)[] fixedPixels = [(-1, 0), (1, -1), (0, -1), (-1, -1)];
        (int X, int Y)[] nominal = [(-2, 0), (0, -2), (-2, -1), (-1, -2), (1, -2), (2, -1), (-3, 0), (-4, 0), (2, -2), (3, -1), (-2, -2), (-3, -1)];
        var context = 0;
        for (var k = 0; k < 4; k++) context |= Value(fixedPixels[k].X, fixedPixels[k].Y) << k;
        for (var k = 0; k < 12; k++) context |= Value(nominal[k].X, nominal[k].Y) << (k + 4);
        return context;
    }

    /// <summary>Context for SLTP with TPGRON (ITU-T T.88, 6.3.5.6) per template, in the bit order of <see cref="Refine"/>.</summary>
    internal static readonly int[] TpgronContexts = [0x0100, 0x0080];

    /// <summary>
    /// An adaptive pixel must lie above the current row, or in it to the left of the current pixel (ITU-T T.88, 6.2.5.4, 6.3.5.3, Figure 7):
    /// one elsewhere reads pixels not yet decoded. They are read as 0, as a decoder that starts from a cleared bitmap finds them, but decoders
    /// differ there (one measured refuses the image, one reads other values), so the image is reported as damaged (S-A A318).
    /// </summary>
    private static void CheckAt(int x, int y, Jbig2Budget budget)
    {
        if (y > 0 || y == 0 && x >= 0) budget.Deviate("at", damage: true);
    }

    private static int P(byte[] data, int row, int x, int width) =>
        row >= 0 && (uint)x < (uint)width ? (data[row + (x >> 3)] >> (7 - (x & 7))) & 1 : 0;

    // ------------------------------------------------------------ 6.2 Generic region

    /// <summary>
    /// Generic region, arithmetic (ITU-T T.88, 6.2.5). The context is formed per row from three
    /// shift registers (rows −2, −1, 0) and the AT pixels, in the bit order of
    /// Figures 3–6 of the standard; otherwise the fixed SLTP contexts would not match.
    /// With <paramref name="extended"/> (template 0 only, ITU-T T.88, 6.2.5.3): the template of Figure 3(b), see <see cref="ExtendedRow"/>.
    /// </summary>
    public static Jbig2Bitmap Generic(MqDecoder dec, byte[] cx, int width, int height, int template, bool tpgdon,
        Jbig2Bitmap? skip, int[] at, Jbig2Budget budget, bool extended = false)
    {
        var atCount = extended ? 12 : template == 0 ? 4 : 1;
        if (at.Length < atCount * 2 || extended && template != 0) throw new Jbig2Exception("JBIG2: AT-Pixel");
        for (var k = 0; k < atCount; k++) CheckAt(at[2 * k], at[2 * k + 1], budget);
        budget.Allocate(width, height);
        budget.Spend((long)width * height);
        var bm = new Jbig2Bitmap(width, height);
        var data = bm.Data;
        var stride = bm.Stride;
        Span<int> atRow = stackalloc int[12];
        // AT pixels at the usual positions (almost always): they then lie right next to the fixed
        // pixels, and the whole context comes from three shift registers
        var nominal = skip is null && !extended && template switch
        {
            0 => at is [3, -1, -3, -1, 2, -2, -2, -2],
            1 => at is [3, -1],
            _ => at is [2, -1],
        };
        var ltp = 0;
        for (var y = 0; y < height; y++)
        {
            var row = y * stride;
            if (tpgdon)
            {
                ltp ^= dec.Decode(cx, extended ? ExtendedTpgdonContext : TpgdonContexts[template]);
                if (ltp != 0)
                {
                    // Row equal to the one above (the first one: empty)
                    if (y > 0) Array.Copy(data, row - stride, data, row, stride);
                    continue;
                }
            }
            if (width == 0) continue;
            if (extended)
            {
                ExtendedRow(dec, cx, data, stride, y, width, at, atRow, skip);
                continue;
            }
            int r1 = y >= 1 ? row - stride : -1, r2 = y >= 2 ? row - 2 * stride : -1;
            if (nominal)
            {
                switch (template)
                {
                    case 0: NominalRow(dec, cx, data, row, r1, r2, width, 4, 3, 7, 4, 2, 5, 11); break;
                    case 1: NominalRow(dec, cx, data, row, r1, r2, width, 3, 3, 6, 3, 2, 4, 9); break;
                    case 2: NominalRow(dec, cx, data, row, r1, r2, width, 2, 2, 5, 2, 1, 3, 7); break;
                    default: NominalRow(dec, cx, data, row, r1, r2, width, 4, 2, 6, 4, -1, 0, 0); break;
                }
                continue;
            }
            for (var k = 0; k < atCount; k++)
            {
                var ay = y + at[2 * k + 1];
                atRow[k] = ay >= 0 && ay <= y ? ay * stride : -1;
            }
            int a0x = at[0], r0 = atRow[0];
            switch (template)
            {
                case 0:
                {
                    int a1x = at[2], a2x = at[4], a3x = at[6], ra1 = atRow[1], ra2 = atRow[2], ra3 = atRow[3];
                    int w0 = 0, w1 = P(data, r1, 0, width) << 2 | P(data, r1, 1, width) << 1 | P(data, r1, 2, width);
                    var w2 = P(data, r2, 0, width) << 1 | P(data, r2, 1, width);
                    for (var x = 0; x < width; x++)
                    {
                        var bit = skip is not null && skip.Get(x, y) != 0 ? 0 : dec.Decode(cx,
                            w2 << 12 | w1 << 5 | w0 | P(data, r0, x + a0x, width) << 4 | P(data, ra1, x + a1x, width) << 10
                            | P(data, ra2, x + a2x, width) << 11 | P(data, ra3, x + a3x, width) << 15);
                        if (bit != 0) data[row + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                        w0 = (w0 << 1 | bit) & 0xF;
                        w1 = (w1 << 1 | P(data, r1, x + 3, width)) & 0x1F;
                        w2 = (w2 << 1 | P(data, r2, x + 2, width)) & 0x7;
                    }
                    break;
                }
                case 1:
                {
                    int w0 = 0, w1 = P(data, r1, 0, width) << 2 | P(data, r1, 1, width) << 1 | P(data, r1, 2, width);
                    var w2 = P(data, r2, 0, width) << 2 | P(data, r2, 1, width) << 1 | P(data, r2, 2, width);
                    for (var x = 0; x < width; x++)
                    {
                        var bit = skip is not null && skip.Get(x, y) != 0 ? 0
                            : dec.Decode(cx, w2 << 9 | w1 << 4 | P(data, r0, x + a0x, width) << 3 | w0);
                        if (bit != 0) data[row + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                        w0 = (w0 << 1 | bit) & 0x7;
                        w1 = (w1 << 1 | P(data, r1, x + 3, width)) & 0x1F;
                        w2 = (w2 << 1 | P(data, r2, x + 3, width)) & 0xF;
                    }
                    break;
                }
                case 2:
                {
                    int w0 = 0, w1 = P(data, r1, 0, width) << 1 | P(data, r1, 1, width);
                    var w2 = P(data, r2, 0, width) << 1 | P(data, r2, 1, width);
                    for (var x = 0; x < width; x++)
                    {
                        var bit = skip is not null && skip.Get(x, y) != 0 ? 0
                            : dec.Decode(cx, w2 << 7 | w1 << 3 | P(data, r0, x + a0x, width) << 2 | w0);
                        if (bit != 0) data[row + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                        w0 = (w0 << 1 | bit) & 0x3;
                        w1 = (w1 << 1 | P(data, r1, x + 2, width)) & 0xF;
                        w2 = (w2 << 1 | P(data, r2, x + 2, width)) & 0x7;
                    }
                    break;
                }
                default:
                {
                    int w0 = 0, w1 = P(data, r1, 0, width) << 1 | P(data, r1, 1, width);
                    for (var x = 0; x < width; x++)
                    {
                        var bit = skip is not null && skip.Get(x, y) != 0 ? 0
                            : dec.Decode(cx, w1 << 5 | P(data, r0, x + a0x, width) << 4 | w0);
                        if (bit != 0) data[row + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                        w0 = (w0 << 1 | bit) & 0xF;
                        w1 = (w1 << 1 | P(data, r1, x + 2, width)) & 0x1F;
                    }
                    break;
                }
            }
        }
        return bm;
    }

    /// <summary>
    /// One row with the extended template (ITU-T T.88, 6.2.5.3, Figure 3(b); 6.2.5.4): four fixed pixels — the current row at x − 1 and the row
    /// above at x + 1, x, x − 1, in bits 0 to 3 — and the twelve AT pixels A1 … A12 in bits 4 to 15. The order of the bits is free (6.2.5.3:
    /// consistent, independent of the AT positions); the SLTP context <see cref="ExtendedTpgdonContext"/> is formed in the same order. The
    /// positions are checked with the conformance stream TT7 of Annex K (docs/FEHLERGEDAECHTNIS.md, No. 966).
    /// </summary>
    private static void ExtendedRow(MqDecoder dec, byte[] cx, byte[] data, int stride, int y, int width, int[] at, Span<int> atRow, Jbig2Bitmap? skip)
    {
        var row = y * stride;
        var r1 = y >= 1 ? row - stride : -1;
        for (var k = 0; k < 12; k++)
        {
            var ay = y + at[2 * k + 1];
            atRow[k] = ay >= 0 && ay <= y ? ay * stride : -1;
        }
        // row above: x − 1, x, x + 1 in the lowest three bits; current row: x − 1
        int w1 = P(data, r1, 0, width) << 1 | P(data, r1, 1, width), w0 = 0;
        for (var x = 0; x < width; x++)
        {
            var bit = 0;
            if (skip is null || skip.Get(x, y) == 0)
            {
                var context = (w1 & 7) << 1 | w0;
                for (var k = 0; k < 12; k++) context |= P(data, atRow[k], x + at[2 * k], width) << (k + 4);
                bit = dec.Decode(cx, context);
            }
            if (bit != 0) data[row + (x >> 3)] |= (byte)(0x80 >> (x & 7));
            w0 = bit;
            w1 = (w1 << 1 | P(data, r1, x + 2, width)) & 7;
        }
    }

    /// <summary>
    /// Decodes one row with the AT pixels at the usual positions: row −1 as the window [x − (bits1 − right1 − 1), x + right1],
    /// row −2 as [.., x + right2], the current row with <paramref name="bits0"/> pixels to the left of x.
    /// </summary>
    private static void NominalRow(MqDecoder dec, byte[] cx, byte[] data, int row, int r1, int r2, int width,
        int bits0, int right1, int bits1, int shift1, int right2, int bits2, int shift2)
    {
        int m0 = (1 << bits0) - 1, m1 = (1 << bits1) - 1, m2 = (1 << bits2) - 1;
        int w0 = 0, w1 = 0, w2 = 0;
        for (var k = 0; k <= right1; k++) w1 = w1 << 1 | P(data, r1, k, width);
        for (var k = 0; k <= right2; k++) w2 = w2 << 1 | P(data, r2, k, width);
        // The next bits of the rows above come byte by byte from a 24-bit window (bit 23 = x = 8i) instead of P() per pixel; 0 beyond the row.
        // Bits beyond the width in the last byte are 0 in finished rows (only bits within the width are set).
        var stride = (width + 7) >> 3;
        int s1 = 23 - (right1 + 1), s2 = 23 - (right2 + 1);
        for (var i = 0; i < stride; i++)
        {
            int win1 = Window(data, r1, i, stride), win2 = right2 >= 0 ? Window(data, r2, i, stride) : 0;
            var end = Math.Min(8, width - i * 8);
            var b = 0;
            for (var k = 0; k < end; k++)
            {
                var bit = dec.Decode(cx, w2 << shift2 | w1 << shift1 | w0);
                b |= bit << (7 - k);
                w0 = (w0 << 1 | bit) & m0;
                w1 = (w1 << 1 | (win1 >> (s1 - k)) & 1) & m1;
                w2 = (w2 << 1 | (win2 >> (s2 - k)) & 1) & m2;
            }
            data[row + i] |= (byte)b;
        }
    }

    /// <summary>Three bytes of a row from byte <paramref name="i"/> (bit 23 = first pixel), 0 beyond the row; row −1 = all 0.</summary>
    private static int Window(byte[] data, int row, int i, int stride) => row < 0 ? 0
        : data[row + i] << 16 | (i + 1 < stride ? data[row + i + 1] << 8 : 0) | (i + 2 < stride ? data[row + i + 2] : 0);

    /// <summary>
    /// Generic region with MMR (ITU-T T.88, 6.2.6), using Group 4 from the CCITT filter. The uncompressed mode of ITU-T T.6, which 6.2.6
    /// does not allow there, is read as ITU-T T.6 says, the image reported as damaged (S-A A318). Data that hold fewer than
    /// <paramref name="height"/> whole rows — a code ITU-T T.6 does not know, another extension, data or an EOFB that end before the last
    /// row — leave the rows from there on white or as read, and the image is reported as damaged as well (S-A A318); unreported, the
    /// cleanup cut such an image as whole and wrote the white rows as its content (docs/FEHLERGEDAECHTNIS.md, No. 1503). Where the length of
    /// the data is not known — the bit planes of a halftone region, a generic region found by its end sequence — they end with an EOFB
    /// (6.2.6, sentences 13, 14): data without one are read as they stand and noted (S-A A319).
    /// </summary>
    public static Jbig2Bitmap Mmr(byte[] data, int start, int end, int width, int height, out int endByte, Jbig2Budget budget,
        bool lengthUnknown = false)
    {
        budget.Allocate(width, height);
        budget.Spend((long)width * height / 8);
        endByte = start;
        if (width == 0 || height == 0) return new Jbig2Bitmap(width, height);
        var bits = CcittFax.DecodeMmr(data, start, end, width, height, out endByte, out var uncompressed, out var damaged, out var endOfBlock);
        if (uncompressed) budget.Deviate("mmr-uncompressed", damage: true);
        if (damaged) budget.Deviate("mmr", damage: true);
        if (lengthUnknown && !endOfBlock) budget.Deviate("eofb", damage: false);
        return new Jbig2Bitmap(width, height, bits);
    }

    // ------------------------------------------------------------ 6.3 Refinement

    /// <summary>
    /// Refinement (ITU-T T.88, 6.3.5): a new bitmap from a reference bitmap (shifted by dx, dy) and the
    /// neighbours already decoded. Template 0: 13 context bits with two AT pixels; template 1: 10.
    /// </summary>
    public static Jbig2Bitmap Refine(MqDecoder dec, byte[] cx, int width, int height, int template, Jbig2Bitmap reference,
        int dx, int dy, bool tpgron, int[] at, Jbig2Budget budget)
    {
        budget.Allocate(width, height);
        budget.Spend((long)width * height);
        if (template == 0) CheckAt(at[0], at[1], budget);
        var bm = new Jbig2Bitmap(width, height);
        var ltp = 0;
        for (var y = 0; y < height; y++)
        {
            if (tpgron) ltp ^= dec.Decode(cx, TpgronContexts[template]);
            var ry = y - dy;
            for (var x = 0; x < width; x++)
            {
                var rx = x - dx;
                if (ltp != 0)
                {
                    // TPGRPIX: neighbourhood in the reference bitmap uniform → copy the pixel, decode nothing
                    var v = reference.Get(rx, ry);
                    if (Uniform(reference, rx, ry, v))
                    {
                        if (v != 0) bm.Set(x, y);
                        continue;
                    }
                }
                int context;
                if (template == 0)
                {
                    context = bm.Get(x - 1, y) | bm.Get(x + 1, y - 1) << 1 | bm.Get(x, y - 1) << 2 | bm.Get(x + at[0], y + at[1]) << 3
                        | reference.Get(rx + 1, ry + 1) << 4 | reference.Get(rx, ry + 1) << 5 | reference.Get(rx - 1, ry + 1) << 6
                        | reference.Get(rx + 1, ry) << 7 | reference.Get(rx, ry) << 8 | reference.Get(rx - 1, ry) << 9
                        | reference.Get(rx + 1, ry - 1) << 10 | reference.Get(rx, ry - 1) << 11 | reference.Get(rx + at[2], ry + at[3]) << 12;
                }
                else
                {
                    context = bm.Get(x - 1, y) | bm.Get(x + 1, y - 1) << 1 | bm.Get(x, y - 1) << 2 | bm.Get(x - 1, y - 1) << 3
                        | reference.Get(rx + 1, ry + 1) << 4 | reference.Get(rx, ry + 1) << 5 | reference.Get(rx + 1, ry) << 6
                        | reference.Get(rx, ry) << 7 | reference.Get(rx - 1, ry) << 8 | reference.Get(rx, ry - 1) << 9;
                }
                if (dec.Decode(cx, context) != 0) bm.Set(x, y);
            }
        }
        return bm;
    }

    private static bool Uniform(Jbig2Bitmap reference, int x, int y, int v)
    {
        for (var j = -1; j <= 1; j++)
        for (var i = -1; i <= 1; i++)
            if (reference.Get(x + i, y + j) != v) return false;
        return true;
    }

    // ------------------------------------------------------------ 6.5 Symbol dictionary

    /// <summary>Decodes a symbol dictionary segment (ITU-T T.88, 6.5, 7.4.2).</summary>
    public static Jbig2SymbolDictionary SymbolDictionary(byte[] d, int p, int end, List<Jbig2Bitmap> input, Queue<Jbig2Huffman> custom,
        Jbig2SymbolDictionary? previous, Jbig2Budget budget)
    {
        var flags = Jbig2Read.U16(d, p, end);
        p += 2;
        var huff = (flags & 1) != 0;
        var refagg = (flags & 2) != 0;
        var template = (flags >> 10) & 3;
        var refineTemplate = (flags >> 12) & 1;
        // bits 13 to 15 are reserved; the table selections without Huffman coding, the template with it, the context bits with Huffman coding
        // and without refinement (only the refinement is coded arithmetically then) and the refinement template without refinement have no
        // meaning (ITU-T T.88, 7.4.2.1.1): passed over (S-A A319)
        if ((flags & 0xE000) != 0) budget.Deviate("reserved", damage: false);
        if (huff ? (flags & 0x0C00) != 0 || !refagg && (flags & 0x0380) != 0 : (flags & 0x00FC) != 0) budget.Deviate("unused", damage: false);
        if (!refagg && (flags & 0x1000) != 0) budget.Deviate("unused", damage: false);
        var at = new int[huff ? 0 : template == 0 ? 8 : 2];
        for (var i = 0; i < at.Length; i++) at[i] = Jbig2Read.I8(d, p++, end);
        int[] rat = [-1, -1, -1, -1];
        if (refagg && refineTemplate == 0)
            for (var i = 0; i < 4; i++) rat[i] = Jbig2Read.I8(d, p++, end);
        var numExported = Jbig2Read.Count(Jbig2Read.U32(d, p, end), 2 * PdfLimits.MaxJbig2Symbols);
        var numNew = Jbig2Read.Count(Jbig2Read.U32(d, p + 4, end), PdfLimits.MaxJbig2SymbolSize);
        p += 8;

        Jbig2Huffman? tableDh = null, tableDw = null, tableBmSize = null, tableAgg = null;
        if (huff)
        {
            tableDh = ((flags >> 2) & 3) switch { 0 => Jbig2Huffman.Standard(4), 1 => Jbig2Huffman.Standard(5), 3 => Next(custom), _ => throw Bad() };
            tableDw = ((flags >> 4) & 3) switch { 0 => Jbig2Huffman.Standard(2), 1 => Jbig2Huffman.Standard(3), 3 => Next(custom), _ => throw Bad() };
            tableBmSize = (flags & 0x40) == 0 ? Jbig2Huffman.Standard(1) : Next(custom);
            // SDHUFFAGGINST has a meaning with refinement or aggregation only (ITU-T T.88, 7.4.2.1.1): without, no table is taken for it (S-A A319)
            tableAgg = !refagg || (flags & 0x80) == 0 ? Jbig2Huffman.Standard(1) : Next(custom);
            // a table taken for SDHUFFDH, SDHUFFBMSIZE or SDHUFFAGGINST cannot code the out-of-band value (ITU-T T.88, 7.4.2.1.6,
            // sentence 11); one that can is read as written while the data never code it — the codes are those of the table, the image
            // the same — and passed over (S-A A319); an out-of-band value coded there is damage (Jbig2Huffman.Value)
            if (tableDh.HasOob || tableBmSize.HasOob || tableAgg.HasOob) budget.Deviate("oob-unused", damage: false);
        }

        budget.Contexts(Jbig2Contexts.Bytes);
        var cx = new Jbig2Contexts();
        var coding = new Jbig2DictionaryCoding(huff, refagg, template, refineTemplate, Jbig2DictionaryCoding.Pack(at), Jbig2DictionaryCoding.Pack(rat));
        if ((flags & 0x100) != 0 && (!huff || refagg))
        {
            // the contexts of the last dictionary referred to (ITU-T T.88, 7.4.2.2, sentences 6, 7; with Huffman coding and without refinement
            // the bit has no meaning, see above): it retained them and was coded with the
            // same SDHUFF, SDREFAGG, SDTEMPLATE, SDRTEMPLATE and AT pixels; otherwise those there are taken (fresh ones where it retained none),
            // and the image is reported as damaged (S-A A318)
            if (previous is not { Gb: not null, Gr: not null } || previous.Coding != coding) budget.Deviate("contexts", damage: true);
            if (previous is { Gb: { } gb, Gr: { } gr })
            {
                cx.Gb = (byte[])gb.Clone();
                cx.Gr = (byte[])gr.Clone();
            }
        }
        var dec = huff ? null : new MqDecoder(d, p, end);
        var hr = huff ? new Jbig2BitReader(d, p, end) : null;

        var all = new List<Jbig2Bitmap>(input.Count + numNew);
        all.AddRange(input);
        // SBSYMCODELEN of an aggregation (ITU-T T.88, 6.5.8.2.3): with Huffman at least 1
        var symbolCodeLength = Jbig2Read.CeilLog2((long)input.Count + numNew);
        if (huff) symbolCodeLength = Math.Max(1, symbolCodeLength);
        var newCount = 0;
        var heightClassHeight = 0;
        var widths = new List<int>();
        while (newCount < numNew)
        {
            budget.Spend(0);   // height classes without a symbol make no progress, so they cost too
            heightClassHeight = Bounded(heightClassHeight + (long)(huff ? tableDh!.Value(hr!) : dec!.Int(cx.Iadh)), PdfLimits.MaxJbig2SymbolSize);
            var symbolWidth = 0;
            // TOTWIDTH is a 32-bit unsigned value (ITU-T T.88, 6.5.4): summed in an int it overflowed — 4 096 symbols of width 2^20 gave 0,
            // the collective bitmap passed the budget empty, and cutting the symbols from it took 32 GB from a stream under 1 KB
            // (docs/FEHLERGEDAECHTNIS.md, No. 1448)
            long totalWidth = 0;
            widths.Clear();
            while (true)
            {
                var dw = huff ? tableDw!.Decode(hr!) : dec!.DecodeInt(cx.Iadw);
                if (dw is null) break;
                if (newCount >= numNew) throw Bad();
                symbolWidth = Bounded(symbolWidth + (long)dw.Value, PdfLimits.MaxJbig2SymbolSize);
                totalWidth += symbolWidth;
                if (totalWidth > int.MaxValue) throw Bad();
                newCount++;
                if (huff && !refagg)
                {
                    widths.Add(symbolWidth);   // follows as a collective bitmap
                    continue;
                }
                Jbig2Bitmap symbol;
                if (!refagg)
                {
                    symbol = Generic(dec!, cx.Gb, symbolWidth, heightClassHeight, template, false, null, at, budget);
                }
                else
                {
                    var instances = huff ? tableAgg!.Value(hr!) : dec!.Int(cx.Iaai);
                    if (instances <= 0 || instances > PdfLimits.MaxJbig2SymbolSize) throw Bad();
                    if (instances > 1)
                    {
                        // Aggregate: a small text region made of symbols already known (ITU-T T.88, 6.5.8.2.1)
                        var text = new Jbig2TextParams
                        {
                            Huffman = huff, Refine = true, Width = symbolWidth, Height = heightClassHeight, Instances = instances,
                            Symbols = all, SymbolCodeLength = symbolCodeLength, Operator = Jbig2Bitmap.Or, RefCorner = 1,
                            RefineTemplate = refineTemplate, RefineAt = rat,
                            Fs = Jbig2Huffman.Standard(6), Ds = Jbig2Huffman.Standard(8), Dt = Jbig2Huffman.Standard(11),
                            Rdw = Jbig2Huffman.Standard(15), Rdh = Jbig2Huffman.Standard(15), Rdx = Jbig2Huffman.Standard(15),
                            Rdy = Jbig2Huffman.Standard(15), RSize = Jbig2Huffman.Standard(1),
                        };
                        symbol = Text(text, dec, cx, hr, d, end, budget);
                    }
                    else if (huff)
                    {
                        // One refined symbol, refinement coded arithmetically in BMSIZE bytes (ITU-T T.88, 6.5.8.2.2)
                        var id = (int)hr!.ReadBits(symbolCodeLength);
                        var rdx = Jbig2Huffman.Standard(15).Value(hr);
                        var rdy = Jbig2Huffman.Standard(15).Value(hr);
                        var size = Size(Jbig2Huffman.Standard(1).Value(hr));
                        hr.Align();
                        var start = hr.BytePosition;
                        var refDec = new MqDecoder(d, start, (int)Math.Min(end, (long)start + size));
                        symbol = Refine(refDec, cx.Gr, symbolWidth, heightClassHeight, refineTemplate, Symbol(all, id), Shift(rdx), Shift(rdy), false, rat, budget);
                        budget.ArithmeticEnd(refDec);
                        // the refinement takes BMSIZE bytes (ITU-T T.88, 6.5.8.2.2, sentence 20): bytes behind its end marker up to that size
                        // are passed over, the next field follows behind them — noted (S-A A319; docs/FEHLERGEDAECHTNIS.md, No. 1506)
                        if (refDec.AtMarker && refDec.Position + 2 < (long)start + size) budget.Deviate("fill", damage: false);
                        hr.SkipBytes(size);
                    }
                    else
                    {
                        var id = dec!.DecodeId(cx.Iaid(symbolCodeLength, budget), symbolCodeLength);
                        var rdx = dec.Int(cx.Iardx);
                        var rdy = dec.Int(cx.Iardy);
                        symbol = Refine(dec, cx.Gr, symbolWidth, heightClassHeight, refineTemplate, Symbol(all, id), Shift(rdx), Shift(rdy), false, rat, budget);
                    }
                }
                all.Add(symbol);
            }

            if (huff && !refagg)
            {
                // Collective bitmap of the height class: uncompressed or MMR, then split into symbols (ITU-T T.88, 6.5.9)
                var size = Size(tableBmSize!.Value(hr!));
                hr!.Align();
                var start = hr.BytePosition;
                Jbig2Bitmap collective;
                if (size == 0)
                {
                    budget.Allocate(totalWidth, heightClassHeight);
                    collective = new Jbig2Bitmap((int)totalWidth, heightClassHeight);
                    var bytes = collective.Data.Length;
                    if ((long)start + bytes > end) throw Bad();
                    Array.Copy(d, start, collective.Data, 0, bytes);
                    collective.ClearPadding();
                    hr.SkipBytes(bytes);
                }
                else
                {
                    collective = Mmr(d, start, (int)Math.Min(end, (long)start + size), (int)totalWidth, heightClassHeight, out _, budget);
                    hr.SkipBytes(size);
                }
                var x = 0;
                foreach (var w in widths)
                {
                    // every symbol cut from it is paid for, as one decoded on its own
                    budget.Spend((long)w * heightClassHeight);
                    all.Add(collective.Crop(x, 0, w, heightClassHeight));
                    x += w;
                }
            }
        }

        // Exported symbols: alternating runs of "not exported" / "exported" (ITU-T T.88, 6.5.10). Runs of length 0 make no progress — an
        // endless stream of them would keep the decoder busy (found by fuzzing) — so each run is paid for; two zero runs in a row are
        // allowed (docs/FEHLERGEDAECHTNIS.md, No. 1450). Step 5 comes after the first run: a dictionary without symbols has one run as well,
        // of length 0 — without it, the fields behind would be read one value early (No. 1508)
        var exported = new List<Jbig2Bitmap>(Math.Min(numExported, all.Count));
        var exportFlag = false;
        var index = 0;
        do
        {
            budget.Spend(0);
            var run = huff ? Jbig2Huffman.Standard(1).Value(hr!) : dec!.Int(cx.Iaex);
            if (run < 0 || run > all.Count - index) throw Bad();
            if (exportFlag) exported.AddRange(all.GetRange(index, run));
            index += run;
            exportFlag = !exportFlag;
        } while (index < all.Count);
        if (dec is not null) budget.ArithmeticEnd(dec);
        // exactly SDNUMEXSYMS symbols are exported (ITU-T T.88, 6.5.10, step 5): otherwise the symbol numbers of every region that refers to this
        // dictionary and to one after it are off — read as they come, the image reported as damaged (S-A A318)
        if (exported.Count != numExported) budget.Deviate("exported", damage: true);
        // the contexts are kept for the next dictionary only where there are any: with Huffman coding only those of the refinement
        // (ITU-T T.88, 7.4.2.1.1, 7.4.2.2)
        var retain = (flags & 0x200) != 0 && (!huff || refagg);
        if (retain) budget.Contexts(cx.Gb.Length + cx.Gr.Length, kept: true);
        return new Jbig2SymbolDictionary(exported, retain ? cx.Gb : null, retain ? cx.Gr : null, coding);
    }

    /// <summary>
    /// <paramref name="value"/> as a size between 0 and <paramref name="max"/>; anything else is damage. Sums of decoded differences are
    /// formed in 64 bits, as the decoded values are exact (docs/FEHLERGEDAECHTNIS.md, No. 1450).
    /// </summary>
    internal static int Bounded(long value, int max) => value is >= 0 && value <= max ? (int)value : throw Bad();

    /// <summary>
    /// A byte count read from a table (BMSIZE, the size of a refinement in Huffman coding; ITU-T T.88, 6.5.9, 6.4.11.1): a negative one, which
    /// only a table of the file can give, led the reader back into data already read (docs/FEHLERGEDAECHTNIS.md, No. 1450) and is damage.
    /// </summary>
    private static int Size(int value) => value >= 0 ? value : throw Bad();

    /// <summary>
    /// A shift of a reference bitmap held within ±2^30: one beyond lies wholly beside any bitmap of the limits, as does the bound, and the
    /// arithmetic of the refinement stays within 32 bits (the values of a table or of the integer decoder are exact).
    /// </summary>
    private static int Shift(long value) => (int)Math.Clamp(value, -(1L << 30), 1L << 30);

    private static Jbig2Bitmap Symbol(IReadOnlyList<Jbig2Bitmap> symbols, int id) =>
        (uint)id < (uint)symbols.Count ? symbols[id] : throw Bad();

    private static Jbig2Huffman Next(Queue<Jbig2Huffman> custom) => custom.Count > 0 ? custom.Dequeue() : throw Bad();

    private static Jbig2Exception Bad() => new("JBIG2: ungültige Daten");

    // ------------------------------------------------------------ 6.4 Text region

    /// <summary>
    /// Text region (ITU-T T.88, 6.4.5): places symbols side by side in strips, optionally refined.
    /// Arithmetic via <paramref name="dec"/> or Huffman via <paramref name="hr"/>.
    /// </summary>
    public static Jbig2Bitmap Text(Jbig2TextParams p, MqDecoder? dec, Jbig2Contexts cx, Jbig2BitReader? hr, byte[] data, int dataEnd, Jbig2Budget budget)
    {
        budget.Allocate(p.Width, p.Height);
        var bm = new Jbig2Bitmap(p.Width, p.Height, p.DefaultPixel);
        var strips = 1 << p.LogStrips;
        int Value(Jbig2Huffman? table, byte[] contexts) => p.Huffman ? table!.Value(hr!) : dec!.Int(contexts);

        var stripT = -(long)Value(p.Dt, cx.Iadt) * strips;
        var firstS = 0L;
        var instances = 0;
        while (instances < p.Instances)
        {
            stripT += (long)Value(p.Dt, cx.Iadt) * strips;
            var first = true;
            var curS = 0L;
            while (true)
            {
                if (first)
                {
                    firstS += Value(p.Fs, cx.Iafs);
                    curS = firstS;
                    first = false;
                }
                else
                {
                    var ds = p.Huffman ? p.Ds!.Decode(hr!) : dec!.DecodeInt(cx.Iads);
                    if (ds is null) break;   // OOB: end of the strip
                    if (instances >= p.Instances)
                    {
                        // a strip that gives a value instead of the out-of-band value after the last instance (ITU-T T.88, 6.4.5,
                        // step 4 c ii) ends there: the region has all its instances, and what would follow is no part of it (S-A A319)
                        budget.Deviate("strip-end", damage: false);
                        break;
                    }
                    curS += (long)ds.Value + p.DsOffset;
                }

                var curT = strips == 1 ? 0 : p.Huffman ? (int)hr!.ReadBits(p.LogStrips) : dec!.Int(cx.Iait);
                var t = stripT + curT;
                var id = p.Huffman
                    ? p.SymbolTable is { } table ? table.Value(hr!) : (int)hr!.ReadBits(p.SymbolCodeLength)
                    : dec!.DecodeId(cx.Iaid(p.SymbolCodeLength, budget), p.SymbolCodeLength);
                var symbol = Symbol(p.Symbols, id);

                if (p.Refine && (p.Huffman ? hr!.ReadBit() : dec!.Int(cx.Iari)) != 0)
                {
                    long rdw = Value(p.Rdw, cx.Iardw), rdh = Value(p.Rdh, cx.Iardh), rdx = Value(p.Rdx, cx.Iardx), rdy = Value(p.Rdy, cx.Iardy);
                    int w = Bounded(symbol.Width + rdw, PdfLimits.MaxJbig2Size), h = Bounded(symbol.Height + rdh, PdfLimits.MaxJbig2Size);
                    int gdx = Shift((rdw >> 1) + rdx), gdy = Shift((rdh >> 1) + rdy);
                    if (p.Huffman)
                    {
                        var size = Size(p.RSize!.Value(hr!));
                        hr!.Align();
                        var start = hr.BytePosition;
                        var refDec = new MqDecoder(data, start, (int)Math.Min(dataEnd, (long)start + size));
                        symbol = Refine(refDec, cx.Gr, w, h, p.RefineTemplate, symbol, gdx, gdy, false, p.RefineAt, budget);
                        budget.ArithmeticEnd(refDec);
                        hr.SkipBytes(size);
                    }
                    else
                    {
                        symbol = Refine(dec!, cx.Gr, w, h, p.RefineTemplate, symbol, gdx, gdy, false, p.RefineAt, budget);
                    }
                }

                // Reference corner: 0 bottom left, 1 top left, 2 bottom right, 3 top right
                int wi = symbol.Width, hi = symbol.Height;
                var right = p.RefCorner >= 2;
                var bottom = (p.RefCorner & 1) == 0;
                if (!p.Transposed && right) curS += wi - 1;
                else if (p.Transposed && bottom) curS += hi - 1;
                long x = p.Transposed ? t : curS, y = p.Transposed ? curS : t;
                if (right) x -= wi - 1;
                if (bottom) y -= hi - 1;
                budget.Spend((long)wi * hi / 8 + 1);
                bm.Compose(symbol, x, y, p.Operator);
                if (!p.Transposed && !right) curS += wi - 1;
                else if (p.Transposed && !bottom) curS += hi - 1;
                instances++;
            }
        }
        return bm;
    }

    /// <summary>Reads the run-length coded Huffman table of the symbol IDs of a text region (ITU-T T.88, 7.4.3.1.7).</summary>
    public static Jbig2Huffman SymbolIdTable(Jbig2BitReader hr, int symbols)
    {
        var runLengths = new int[35];
        for (var i = 0; i < runLengths.Length; i++) runLengths[i] = (int)hr.ReadBits(4);
        var runTable = Jbig2Huffman.FromLengths(runLengths);
        var lengths = new int[symbols];
        for (var i = 0; i < symbols;)
        {
            var code = runTable.Value(hr);
            if (code < 32)
            {
                lengths[i++] = code;
                continue;
            }
            int length, count;
            switch (code)
            {
                case 32:
                    if (i == 0) throw Bad();
                    length = lengths[i - 1];
                    count = 3 + (int)hr.ReadBits(2);
                    break;
                case 33:
                    length = 0;
                    count = 3 + (int)hr.ReadBits(3);
                    break;
                default:
                    length = 0;
                    count = 11 + (int)hr.ReadBits(7);
                    break;
            }
            if (count > symbols - i) throw Bad();
            for (var k = 0; k < count; k++) lengths[i++] = length;
        }
        hr.Align();
        return Jbig2Huffman.FromLengths(lengths);
    }

    // ------------------------------------------------------------ 6.7 Patterns, 6.6 Halftone

    /// <summary>
    /// Decodes a pattern dictionary (ITU-T T.88, 6.7): the collective bitmap split into GRAYMAX + 1 patterns. Patterns of width or height 0
    /// (7.4.4.1.2, 7.4.4.1.3: both greater than 0) are made as they say, empty, and the image is reported as damaged — a halftone region on
    /// them draws nothing (S-A A318). The reserved bits 3 to 7 and the template with MMR are passed over (S-A A319).
    /// </summary>
    public static List<Jbig2Bitmap> PatternDictionary(byte[] d, int p, int end, Jbig2Budget budget)
    {
        var flags = Jbig2Read.U8(d, p, end);
        var mmr = (flags & 1) != 0;
        var template = (flags >> 1) & 3;
        if ((flags & 0xF8) != 0) budget.Deviate("reserved", damage: false);
        if (mmr && template != 0) budget.Deviate("unused", damage: false);
        var pw = Jbig2Read.U8(d, p + 1, end);
        var ph = Jbig2Read.U8(d, p + 2, end);
        if (pw == 0 || ph == 0) budget.Deviate("pattern-size", damage: true);
        // GRAYMAX + 1 patterns, at most PdfLimits.MaxJbig2Patterns (docs/FEHLERGEDAECHTNIS.md, No. 1507)
        var grayMax = Jbig2Read.Count(Jbig2Read.U32(d, p + 3, end), PdfLimits.MaxJbig2Patterns - 1);
        p += 7;
        var width = (grayMax + 1) * pw;
        int[] at = template == 0 ? [-pw, 0, -3, -1, 2, -2, -2, -2] : [-pw, 0];
        Jbig2Bitmap collective;
        if (mmr)
        {
            collective = Mmr(d, p, end, width, ph, out _, budget);   // the length is known (ITU-T T.88, 6.2.6, sentence 10)
        }
        else
        {
            budget.Contexts(1 << 16);
            var dec = new MqDecoder(d, p, end);
            collective = Generic(dec, new byte[1 << 16], width, ph, template, false, null, at, budget);
            budget.ArithmeticEnd(dec);
        }
        var patterns = new List<Jbig2Bitmap>(grayMax + 1);
        for (var i = 0; i <= grayMax; i++)
        {
            // every pattern cut from it is paid for, as a symbol cut from a height class: unpaid, dictionaries of 65 536 patterns of 1 × 1
            // pixel, a few bytes each, made bitmaps without end (docs/FEHLERGEDAECHTNIS.md, No. 1495)
            budget.Spend((long)pw * ph);
            patterns.Add(collective.Crop(i * pw, 0, pw, ph));
        }
        return patterns;
    }

    /// <summary>
    /// Decodes a halftone region (ITU-T T.88, 6.6). A combination operator 5 to 7 (7.4.5.1.1: only 0 to 4) composes as REPLACE and a grey
    /// value beyond HNUMPATS − 1 (6.6.5.2) takes the last pattern — both reported as damage (S-A A318); the template and HENABLESKIP with MMR
    /// have no meaning and are passed over (S-A A319), and no skip mask is made for MMR (6.6.5.1 applies to arithmetic coding only).
    /// </summary>
    public static Jbig2Bitmap Halftone(byte[] d, int p, int end, int width, int height,
        List<Jbig2Bitmap> patterns, Jbig2Budget budget)
    {
        var flags = Jbig2Read.U8(d, p, end);
        var mmr = (flags & 1) != 0;
        var template = (flags >> 1) & 3;
        var enableSkip = (flags & 8) != 0;
        var op = (flags >> 4) & 7;
        var defaultPixel = (flags >> 7) & 1;
        if (op > Jbig2Bitmap.Replace) budget.Deviate("operator", damage: true);
        if (mmr && (template != 0 || enableSkip)) budget.Deviate("unused", damage: false);
        var gw = Jbig2Read.Count(Jbig2Read.U32(d, p + 1, end), PdfLimits.MaxJbig2SymbolSize);
        var gh = Jbig2Read.Count(Jbig2Read.U32(d, p + 5, end), PdfLimits.MaxJbig2SymbolSize);
        long gx = Jbig2Read.I32(d, p + 9, end), gy = Jbig2Read.I32(d, p + 13, end);
        long rx = Jbig2Read.U16(d, p + 17, end), ry = Jbig2Read.U16(d, p + 19, end);
        p += 21;
        if (patterns.Count == 0) throw Bad();
        budget.Spend((long)gw * gh);
        budget.Allocate(width, height);
        budget.Allocate(gw, gh);

        var hbm = new Jbig2Bitmap(width, height, defaultPixel);
        int pw = patterns[0].Width, ph = patterns[0].Height;
        Jbig2Bitmap? skip = null;
        if (enableSkip && !mmr)
        {
            // Do not decode grid points whose pattern would lie completely outside (ITU-T T.88, 6.6.5.1)
            skip = new Jbig2Bitmap(gw, gh);
            for (var mg = 0; mg < gh; mg++)
            for (var ng = 0; ng < gw; ng++)
            {
                long x = (gx + mg * ry + ng * rx) >> 8, y = (gy + mg * rx - ng * ry) >> 8;
                if (x + pw <= 0 || x >= width || y + ph <= 0 || y >= height) skip.Set(ng, mg);
            }
        }

        // Greyscale image (ITU-T T.88, C.5): bit planes from the most significant bit down, Gray code
        var bpp = Jbig2Read.CeilLog2(patterns.Count);
        var planes = new Jbig2Bitmap[bpp];
        var dec = mmr ? null : new MqDecoder(d, p, end);
        if (!mmr) budget.Contexts(1 << 16);
        var gb = mmr ? [] : new byte[1 << 16];
        int[] at = template switch { 0 => [3, -1, -3, -1, 2, -2, -2, -2], 1 => [3, -1], _ => [2, -1] };
        var position = p;
        for (var j = bpp - 1; j >= 0; j--)
            planes[j] = mmr
                ? Mmr(d, position, end, gw, gh, out position, budget, lengthUnknown: true)
                : Generic(dec!, gb, gw, gh, template, false, skip, at, budget);
        if (dec is not null) budget.ArithmeticEnd(dec);
        for (var j = bpp - 2; j >= 0; j--)
        {
            var target = planes[j].Data;
            var source = planes[j + 1].Data;
            for (var i = 0; i < target.Length; i++) target[i] ^= source[i];
        }

        for (var mg = 0; mg < gh; mg++)
        for (var ng = 0; ng < gw; ng++)
        {
            var value = 0;
            for (var j = 0; j < bpp; j++) value |= planes[j].Get(ng, mg) << j;
            if (value >= patterns.Count)
            {
                budget.Deviate("gray", damage: true);
                value = patterns.Count - 1;
            }
            var pattern = patterns[value];
            long x = (gx + mg * ry + ng * rx) >> 8, y = (gy + mg * rx - ng * ry) >> 8;
            budget.Spend((long)pw * ph / 8 + 1);
            hbm.Compose(pattern, x, y, op);
        }
        return hbm;
    }
}
