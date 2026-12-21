using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Filters.Jbig2;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list d4: ITU-T T.88 (08/2018), 6.4.5 to 6.4.11.4 (the text region decoding procedure) and 6.6 (the halftone region
/// decoding procedure) — written from the sentences of the standard. The tests code their regions themselves: each field value is worked back
/// from the place the steps of the standard give a symbol instance or a pattern, and the expected bitmap is drawn here pixel by pixel from
/// those places. The arithmetic coder of the project only turns the decisions into bytes; the context of a pixel is formed in the bit order
/// the decoder uses (ITU-T T.88, 6.2.5.3 leaves the order free as long as it is the same throughout).
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>A bilevel bitmap of the tests: true is 1 (black in ITU-T T.88); a pixel outside reads as 0, a write outside is dropped.</summary>
    private sealed class D4Bitmap
    {
        private readonly bool[] _pixels;

        public D4Bitmap(int width, int height, bool fill = false)
        {
            Width = width;
            Height = height;
            _pixels = new bool[width * height];
            if (fill) Array.Fill(_pixels, true);
        }

        public int Width { get; }

        public int Height { get; }

        public bool this[long x, long y]
        {
            get => x >= 0 && y >= 0 && x < Width && y < Height && _pixels[y * Width + x];
            set
            {
                if (x >= 0 && y >= 0 && x < Width && y < Height) _pixels[y * Width + x] = value;
            }
        }

        public int Bit(long x, long y) => this[x, y] ? 1 : 0;

        /// <summary>A bitmap from rows of „X“ (1) and „.“ (0).</summary>
        public static D4Bitmap Of(params string[] rows)
        {
            var bitmap = new D4Bitmap(rows[0].Length, rows.Length);
            for (var y = 0; y < rows.Length; y++)
            for (var x = 0; x < rows[y].Length; x++)
                bitmap[x, y] = rows[y][x] == 'X';
            return bitmap;
        }

        /// <summary>The rows in „X“ and „.“, one line each: a failed comparison shows the picture.</summary>
        public override string ToString() => string.Join('\n', Enumerable.Range(0, Height).Select(y =>
            string.Concat(Enumerable.Range(0, Width).Select(x => this[x, y] ? 'X' : '.'))));
    }

    /// <summary>
    /// Combines <paramref name="source"/> into <paramref name="target"/> with its top left pixel at (<paramref name="x"/>, <paramref name="y"/>),
    /// pixel by pixel with the operator of ITU-T T.88, 4.3 (0 OR, 1 AND, 2 XOR, 3 XNOR, 4 REPLACE); parts outside the target are left out.
    /// </summary>
    private static void D4Draw(D4Bitmap target, D4Bitmap source, long x, long y, int op)
    {
        for (var sy = 0; sy < source.Height; sy++)
        for (var sx = 0; sx < source.Width; sx++)
        {
            long tx = x + sx, ty = y + sy;
            if (tx < 0 || ty < 0 || tx >= target.Width || ty >= target.Height) continue;
            bool a = target[tx, ty], b = source[sx, sy];
            target[tx, ty] = op switch { 0 => a | b, 1 => a & b, 2 => a ^ b, 3 => a == b, _ => b };
        }
    }

    /// <summary>⌊<paramref name="value"/> / 256⌋, the arithmetic shift right by 8 of ITU-T T.88, 4.3 written as a division.</summary>
    private static long D4Floor256(long value) => (long)Math.Floor(value / 256.0);

    /// <summary>⌈log2 <paramref name="n"/>⌉, 0 for n ≤ 1 (ITU-T T.88, 4.3).</summary>
    private static int D4CeilLog2(int n) => n <= 1 ? 0 : (int)Math.Ceiling(Math.Log2(n));

    private static byte[] D4U32(long value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    /// <summary>A segment (ITU-T T.88, 7.2): a one-byte number, the short form of up to four referred-to segments of one byte each, page 1.</summary>
    private static byte[] D4Segment(int number, int type, byte[] data, params byte[] referred) =>
    [
        0, 0, 0, (byte)number, (byte)type, (byte)(referred.Length << 5), .. referred, 1, .. D4U32(data.Length), .. data,
    ];

    /// <summary>Page information (ITU-T T.88, 7.4.8): the size, default pixel 0, combination operator OR, not striped.</summary>
    private static byte[] D4Page(int width, int height) => D4Segment(0, 48, [.. D4U32(width), .. D4U32(height), .. new byte[8], 0, 0, 0]);

    /// <summary>The region segment information field (ITU-T T.88, 7.4.1) of a region at the top left of the page, combined with OR.</summary>
    private static byte[] D4RegionInfo(int width, int height) => [.. D4U32(width), .. D4U32(height), .. new byte[8], 0];

    /// <summary>Decodes a page as the data of a PDF image of its size; the black pixels as a bitmap.</summary>
    private static (D4Bitmap Image, bool Truncated, SortedSet<string> Deviations) D4Decode(byte[] data, int width, int height)
    {
        var truncated = false;
        var deviations = new SortedSet<string>();
        var bits = Jbig2Decoder.Decode(data, null, width, height, ref truncated, deviations);
        var image = new D4Bitmap(width, height);
        var rowBytes = (width + 7) / 8;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            image[x, y] = (bits[y * rowBytes + x / 8] >> (7 - x % 8) & 1) == 0;   // PDF image data: 0 is black
        return (image, truncated, deviations);
    }

    /// <summary>Bits written most significant first; <see cref="Align"/> fills the last byte with zeros.</summary>
    private sealed class D4Bits
    {
        private readonly List<byte> _bytes = [];
        private int _used;   // bits used in the last byte, 0 when aligned

        public D4Bits Bit(int bit)
        {
            if (_used == 0) _bytes.Add(0);
            if (bit != 0) _bytes[^1] |= (byte)(0x80 >> _used);
            _used = (_used + 1) & 7;
            return this;
        }

        public D4Bits Code(string code)
        {
            foreach (var ch in code) Bit(ch - '0');
            return this;
        }

        public D4Bits Value(long value, int count)
        {
            for (var i = count - 1; i >= 0; i--) Bit((int)(value >> i & 1));
            return this;
        }

        public D4Bits Align()
        {
            _used = 0;
            return this;
        }

        public D4Bits Bytes(byte[] bytes)
        {
            Align();
            _bytes.AddRange(bytes);
            return this;
        }

        public byte[] ToArray() => [.. _bytes];
    }

    /// <summary><paramref name="value"/> in <paramref name="bits"/> binary digits, most significant first.</summary>
    private static string D4Binary(long value, int bits) =>
        string.Concat(Enumerable.Range(0, bits).Select(i => (value >> (bits - 1 - i) & 1) == 1 ? '1' : '0'));

    /// <summary>Table B.1 (ITU-T T.88, B.5): 0 … 15 behind the prefix 0, 16 … 271 behind 10.</summary>
    private static string D4B1(long value) => value < 16 ? "0" + D4Binary(value, 4) : "10" + D4Binary(value - 16, 8);

    /// <summary>Table B.2 (ITU-T T.88, B.5): 0, 1, 2, then 3 … 10 and 11 … 74 with range bits; OOB is <see cref="D4B2Oob"/>.</summary>
    private static string D4B2(long value) => value switch
    {
        0 => "0",
        1 => "10",
        2 => "110",
        < 11 => "1110" + D4Binary(value - 3, 3),
        _ => "11110" + D4Binary(value - 11, 6),
    };

    private const string D4B2Oob = "111111";

    /// <summary>Table B.4 (ITU-T T.88, B.5): 1, 2, 3, then 4 … 11 and 12 … 75 with range bits.</summary>
    private static string D4B4(long value) => value switch
    {
        1 => "0",
        2 => "10",
        3 => "110",
        < 12 => "1110" + D4Binary(value - 4, 3),
        _ => "11110" + D4Binary(value - 12, 6),
    };

    /// <summary>Table B.14 (ITU-T T.88, B.5): −2 … 2.</summary>
    private static string D4B14(long value) => value switch
    {
        0 => "0",
        -2 => "100",
        -1 => "101",
        1 => "110",
        2 => "111",
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    /// <summary>
    /// A code table segment (ITU-T T.88, 7.4.13, B.2) of one line: the values <paramref name="low"/> … low + 2^<paramref name="rangeBits"/> − 1
    /// with prefix length 1, no codes below or above, and with <paramref name="oob"/> an out-of-band value of prefix length 1. The codes of B.3
    /// follow the order of the lines: the line has the prefix 0 (<see cref="D4TableCode"/>), the out-of-band value 1.
    /// </summary>
    private static byte[] D4Table(long low, int rangeBits, bool oob = false) =>
    [
        (byte)((oob ? 1 : 0) | 2 << 4), .. D4U32(low), .. D4U32(low + (1L << rangeBits)),
        .. new D4Bits().Value(1, 1).Value(rangeBits, 3).Value(0, 1).Value(0, 1).Value(1, oob ? 1 : 0).ToArray(),
    ];

    /// <summary>The code of <paramref name="value"/> in a table of <see cref="D4Table"/>.</summary>
    private static string D4TableCode(long low, int rangeBits, long value)
    {
        Assert.InRange(value, low, low + (1L << rangeBits) - 1);
        return "0" + D4Binary(value - low, rangeBits);
    }

    /// <summary>
    /// A symbol dictionary segment (ITU-T T.88, 7.4.2, 6.5) with Huffman coding and no refinement: height classes by growing height (table B.4),
    /// the symbols of a class by growing width (table B.2, OOB at its end), each class's collective bitmap uncompressed (BMSIZE 0, table B.1;
    /// 6.5.9), and every symbol exported (the runs 0 and n, table B.1; 6.5.10). The symbols come in that order and are numbered by it.
    /// </summary>
    private static byte[] D4Dictionary(params D4Bitmap[] symbols)
    {
        var bits = new D4Bits();
        var height = 0;
        for (var i = 0; i < symbols.Length;)
        {
            var classHeight = symbols[i].Height;
            Assert.True(classHeight > height);
            bits.Code(D4B4(classHeight - height));
            height = classHeight;
            var first = i;
            var width = 0;
            for (; i < symbols.Length && symbols[i].Height == classHeight; i++)
            {
                Assert.True(symbols[i].Width >= Math.Max(width, 1));
                bits.Code(D4B2(symbols[i].Width - width));
                width = symbols[i].Width;
            }
            bits.Code(D4B2Oob).Code(D4B1(0)).Align();
            for (var y = 0; y < classHeight; y++)
            {
                for (var k = first; k < i; k++)
                for (var x = 0; x < symbols[k].Width; x++)
                    bits.Bit(symbols[k].Bit(x, y));
                bits.Align();
            }
        }
        bits.Code(D4B1(0)).Code(D4B1(symbols.Length));
        return [0x00, 0x01, .. D4U32(symbols.Length), .. D4U32(symbols.Length), .. bits.ToArray()];
    }

    /// <summary>
    /// Codes <paramref name="bitmap"/> with the generic region procedure (ITU-T T.88, 6.2.5), template 0 (Figure 3(a)) and TPGDON 0: four pixels of
    /// the row, five of the row above, three of the row above that, and the AT pixels <paramref name="at"/> (A1 … A4 as x, y pairs). A pixel the
    /// skip mask marks is not coded and is 0 (USESKIP, 6.2.5.7 step 3 c). The decoder's bit order: the row in bits 0 to 3 (x − 1 first), A1 in
    /// bit 4, the row above in bits 5 to 9 (x + 2 first), A2 and A3 in bits 10 and 11, the second row above in bits 12 to 14 (x + 1 first), A4 in
    /// bit 15. A pixel not coded yet reads as 0, as the decoder finds it.
    /// </summary>
    private static void D4EncodeGeneric(MqEncoder encoder, byte[] cx, D4Bitmap bitmap, int[] at, D4Bitmap? skip = null)
    {
        var coded = new D4Bitmap(bitmap.Width, bitmap.Height);
        for (var y = 0; y < bitmap.Height; y++)
        for (var x = 0; x < bitmap.Width; x++)
        {
            if (skip is not null && skip[x, y]) continue;
            var context = coded.Bit(x - 1, y) | coded.Bit(x - 2, y) << 1 | coded.Bit(x - 3, y) << 2 | coded.Bit(x - 4, y) << 3
                | coded.Bit(x + at[0], y + at[1]) << 4
                | coded.Bit(x + 2, y - 1) << 5 | coded.Bit(x + 1, y - 1) << 6 | coded.Bit(x, y - 1) << 7 | coded.Bit(x - 1, y - 1) << 8
                | coded.Bit(x - 2, y - 1) << 9 | coded.Bit(x + at[2], y + at[3]) << 10 | coded.Bit(x + at[4], y + at[5]) << 11
                | coded.Bit(x + 1, y - 2) << 12 | coded.Bit(x, y - 2) << 13 | coded.Bit(x - 1, y - 2) << 14 | coded.Bit(x + at[6], y + at[7]) << 15;
            encoder.Encode(cx, context, bitmap.Bit(x, y));
            coded[x, y] = bitmap[x, y];
        }
    }

    /// <summary>
    /// Codes <paramref name="target"/> with the generic refinement procedure (ITU-T T.88, 6.3.5) and TPGRON 0: the reference pixel of (x, y) is
    /// (x − <paramref name="dx"/>, y − <paramref name="dy"/>) of <paramref name="reference"/>. Template 0 (Figure 12): three pixels of the bitmap
    /// and A1, nine of the reference with A2; template 1 (Figure 13): four and six. In the decoder's bit order: the bitmap first, then the
    /// reference from the row below up.
    /// </summary>
    private static void D4EncodeRefinement(MqEncoder encoder, byte[] gr, D4Bitmap target, D4Bitmap reference, long dx, long dy, int template,
        sbyte[] at)
    {
        var coded = new D4Bitmap(target.Width, target.Height);
        for (var y = 0; y < target.Height; y++)
        for (var x = 0; x < target.Width; x++)
        {
            long rx = x - dx, ry = y - dy;
            var context = template == 0
                ? coded.Bit(x - 1, y) | coded.Bit(x + 1, y - 1) << 1 | coded.Bit(x, y - 1) << 2 | coded.Bit(x + at[0], y + at[1]) << 3
                  | reference.Bit(rx + 1, ry + 1) << 4 | reference.Bit(rx, ry + 1) << 5 | reference.Bit(rx - 1, ry + 1) << 6
                  | reference.Bit(rx + 1, ry) << 7 | reference.Bit(rx, ry) << 8 | reference.Bit(rx - 1, ry) << 9
                  | reference.Bit(rx + 1, ry - 1) << 10 | reference.Bit(rx, ry - 1) << 11 | reference.Bit(rx + at[2], ry + at[3]) << 12
                : coded.Bit(x - 1, y) | coded.Bit(x + 1, y - 1) << 1 | coded.Bit(x, y - 1) << 2 | coded.Bit(x - 1, y - 1) << 3
                  | reference.Bit(rx + 1, ry + 1) << 4 | reference.Bit(rx, ry + 1) << 5 | reference.Bit(rx + 1, ry) << 6
                  | reference.Bit(rx, ry) << 7 | reference.Bit(rx - 1, ry) << 8 | reference.Bit(rx, ry - 1) << 9;
            encoder.Encode(gr, context, target.Bit(x, y));
            coded[x, y] = target[x, y];
        }
    }

    // ------------------------------------------------------------ text regions

    /// <summary>A symbol instance as the test places it: its S and T coordinates, its symbol, and a refinement if any.</summary>
    private sealed record D4Instance(int S, int T, int Id, D4Refined? Refinement = null);

    /// <summary>
    /// The refinement of a symbol instance (ITU-T T.88, 6.4.11): the deltas and offsets, and the bitmap it makes, of size WO + RDW by HO + RDH;
    /// in Huffman coding <paramref name="Padding"/> bytes behind the refinement data, counted in BMSIZE.
    /// </summary>
    private sealed record D4Refined(int Rdw, int Rdh, int Rdx, int Rdy, D4Bitmap Bitmap, int Padding = 0);

    /// <summary>A strip at <paramref name="StripT"/> (a multiple of SBSTRIPS) with its instances in coding order.</summary>
    private sealed record D4Strip(int StripT, params D4Instance[] Instances);

    /// <summary>The settings of a text region (ITU-T T.88, 7.4.3.1.1) and its strips; the region lies at the top left of a page of its size.</summary>
    private sealed record D4Text(int Width, int Height, params D4Strip[] Strips)
    {
        public int LogStrips { get; init; }

        /// <summary>REFCORNER: 0 BOTTOMLEFT, 1 TOPLEFT, 2 BOTTOMRIGHT, 3 TOPRIGHT (ITU-T T.88, 7.4.3.1.1).</summary>
        public int RefCorner { get; init; } = 1;

        public bool Transposed { get; init; }

        public int Operator { get; init; }

        public bool DefaultPixel { get; init; }

        public int DsOffset { get; init; }

        public bool Refine { get; init; }

        public int RefineTemplate { get; init; } = 1;

        public sbyte[] RefineAt { get; init; } = [-1, -1, -1, -1];

        /// <summary>The value decoded first (ITU-T T.88, 6.4.5 step 2): STRIPT starts at its negation times SBSTRIPS.</summary>
        public int InitialStripT { get; init; }

        /// <summary>Strips coded behind the last one, beyond SBNUMINSTANCES.</summary>
        public D4Strip[] After { get; init; } = [];
    }

    private enum D4Field { Dt, Fs, Ds, Oob, Curt, Id, Ri, Rdw, Rdh, Rdx, Rdy, Bitmap }

    private sealed record D4Event(D4Field Field, long Value, D4Refined? Refined = null, D4Bitmap? Reference = null);

    /// <summary>
    /// The values a text region codes, in the order of ITU-T T.88, 6.4.5 steps 2 and 4 (Figures 17, 19 to 21), each worked back from the place
    /// the test gives the instance by the rules of steps 4 b) to 4 c) xi): STRIPT moves by DT × SBSTRIPS; the first instance of a strip moves
    /// FIRSTS by DFS, the others move CURS by IDS + SBDSOFFSET; TI = STRIPT + CURT; CURS moves by WI − 1 or HI − 1 before the instance for the
    /// right corners (not transposed) and the bottom corners (transposed), after it for the others; every strip ends with OOB.
    /// </summary>
    private static List<D4Event> D4Events(D4Text text, D4Bitmap[] symbols)
    {
        var strips = 1 << text.LogStrips;
        var right = text.RefCorner >= 2;
        var bottom = (text.RefCorner & 1) == 0;
        var events = new List<D4Event> { new(D4Field.Dt, text.InitialStripT) };
        long stripT = -(long)text.InitialStripT * strips, firstS = 0;
        foreach (var strip in text.Strips.Concat(text.After))
        {
            var dt = strip.StripT - stripT;
            Assert.Equal(0, dt % strips);
            events.Add(new(D4Field.Dt, dt / strips));
            stripT = strip.StripT;
            long curS = 0;
            var first = true;
            foreach (var instance in strip.Instances)
            {
                var bitmap = instance.Refinement?.Bitmap ?? symbols[instance.Id];
                var before = !text.Transposed && right ? bitmap.Width - 1 : text.Transposed && bottom ? bitmap.Height - 1 : 0;
                var cursor = instance.S - before;
                if (first)
                {
                    events.Add(new(D4Field.Fs, cursor - firstS));
                    firstS = cursor;
                    first = false;
                }
                else
                {
                    events.Add(new(D4Field.Ds, cursor - curS - text.DsOffset));
                }
                if (strips > 1)
                {
                    Assert.InRange(instance.T - stripT, 0, strips - 1);
                    events.Add(new(D4Field.Curt, instance.T - stripT));
                }
                else
                {
                    Assert.Equal(stripT, instance.T);
                }
                events.Add(new(D4Field.Id, instance.Id));
                if (text.Refine)
                {
                    events.Add(new(D4Field.Ri, instance.Refinement is null ? 0 : 1));
                    if (instance.Refinement is { } r)
                    {
                        Assert.Equal((symbols[instance.Id].Width + r.Rdw, symbols[instance.Id].Height + r.Rdh), (r.Bitmap.Width, r.Bitmap.Height));
                        events.Add(new(D4Field.Rdw, r.Rdw));
                        events.Add(new(D4Field.Rdh, r.Rdh));
                        events.Add(new(D4Field.Rdx, r.Rdx));
                        events.Add(new(D4Field.Rdy, r.Rdy));
                        events.Add(new(D4Field.Bitmap, 0, r, symbols[instance.Id]));
                    }
                }
                curS = instance.S + (!text.Transposed && !right ? bitmap.Width - 1 : text.Transposed && !bottom ? bitmap.Height - 1 : 0);
            }
            events.Add(new(D4Field.Oob, 0));
        }
        return events;
    }

    /// <summary>
    /// The text region as ITU-T T.88, 6.4.5 gives it: SBREG filled with SBDEFPIXEL (step 1); each instance's bitmap placed with the corner
    /// REFCORNER names on (SI, TI), or on (TI, SI) when TRANSPOSED (step 4 c viii), and combined with SBCOMBOP (step 4 c x); parts outside the
    /// region are left out. The strips behind SBNUMINSTANCES do not count.
    /// </summary>
    private static D4Bitmap D4Expected(D4Text text, D4Bitmap[] symbols)
    {
        var region = new D4Bitmap(text.Width, text.Height, text.DefaultPixel);
        foreach (var instance in text.Strips.SelectMany(s => s.Instances))
        {
            var bitmap = instance.Refinement?.Bitmap ?? symbols[instance.Id];
            long x = text.Transposed ? instance.T : instance.S, y = text.Transposed ? instance.S : instance.T;
            if (text.RefCorner >= 2) x -= bitmap.Width - 1;
            if ((text.RefCorner & 1) == 0) y -= bitmap.Height - 1;
            D4Draw(region, bitmap, x, y, text.Operator);
        }
        return region;
    }

    /// <summary>
    /// Codes a refinement as Table 12 of ITU-T T.88, 6.4.11.1 sets the refinement procedure: GRREFERENCE the symbol's bitmap, GRREFERENCEDX
    /// ⌊RDW / 2⌋ + RDX and GRREFERENCEDY ⌊RDH / 2⌋ + RDY, TPGRON 0, the template and AT pixels of the region.
    /// </summary>
    private static void D4Refine(MqEncoder encoder, byte[] gr, D4Refined refined, D4Bitmap reference, D4Text text) =>
        D4EncodeRefinement(encoder, gr, refined.Bitmap, reference, (long)Math.Floor(refined.Rdw / 2.0) + refined.Rdx,
            (long)Math.Floor(refined.Rdh / 2.0) + refined.Rdy, text.RefineTemplate, text.RefineAt);

    /// <summary>
    /// The data of an arithmetically coded text region (ITU-T T.88, 6.4, SBHUFF 0): the integers with IADT, IAFS, IADS, IAIT, IARI and IARDW …
    /// IARDY (Annex A.2), the symbol IDs with IAID of SBSYMCODELEN bits (A.3; 7.4.3.2, Table 34), the refinements in the GR contexts, all in one
    /// coder whose statistics start at zero (7.4.3.2 step 3).
    /// </summary>
    private static byte[] D4Arithmetic(D4Text text, D4Bitmap[] symbols)
    {
        var encoder = new MqEncoder();
        var codeLength = D4CeilLog2(symbols.Length);
        byte[] dt = new byte[512], fs = new byte[512], ds = new byte[512], it = new byte[512], ri = new byte[512];
        byte[] rdw = new byte[512], rdh = new byte[512], rdx = new byte[512], rdy = new byte[512];
        var id = new byte[1 << (codeLength + 1)];
        var gr = new byte[1 << 13];
        foreach (var e in D4Events(text, symbols))
        {
            switch (e.Field)
            {
                case D4Field.Dt: encoder.EncodeInt(dt, (int)e.Value); break;
                case D4Field.Fs: encoder.EncodeInt(fs, (int)e.Value); break;
                case D4Field.Ds: encoder.EncodeInt(ds, (int)e.Value); break;
                case D4Field.Oob: encoder.EncodeInt(ds, null); break;
                case D4Field.Curt: encoder.EncodeInt(it, (int)e.Value); break;
                case D4Field.Id: encoder.EncodeId(id, codeLength, (int)e.Value); break;
                case D4Field.Ri: encoder.EncodeInt(ri, (int)e.Value); break;
                case D4Field.Rdw: encoder.EncodeInt(rdw, (int)e.Value); break;
                case D4Field.Rdh: encoder.EncodeInt(rdh, (int)e.Value); break;
                case D4Field.Rdx: encoder.EncodeInt(rdx, (int)e.Value); break;
                case D4Field.Rdy: encoder.EncodeInt(rdy, (int)e.Value); break;
                default: D4Refine(encoder, gr, e.Refined!, e.Reference!, text); break;
            }
        }
        return encoder.Finish();
    }

    /// <summary>The codes of a Huffman text region: FS, DS (with its OOB) and DT as given, the refinement fields from B.14 and RSIZE from B.1 unless set.</summary>
    private sealed record D4Codes(Func<long, string> Fs, Func<long, string> Ds, string DsOob, Func<long, string> Dt)
    {
        public Func<long, string> Rdw { get; init; } = D4B14;

        public Func<long, string> Rdh { get; init; } = D4B14;

        public Func<long, string> Rdx { get; init; } = D4B14;

        public Func<long, string> Rdy { get; init; } = D4B14;

        public Func<long, string> RSize { get; init; } = D4B1;
    }

    /// <summary>
    /// The data of a Huffman text region (ITU-T T.88, 6.4, SBHUFF 1): the symbol ID table (7.4.3.1.7: of the run codes only RUNCODE n has a code,
    /// the length 1, and every symbol takes it — n = ⌈log2 SBNUMSYMS⌉ bits each, the codes in the order of the symbols, B.3), then the values;
    /// CURT in LOGSBSTRIPS bits (6.4.9), RI in one bit (6.4.11), each refinement behind RSIZE and the alignment, in its own coder over the
    /// region's GR contexts, followed by its padding (6.4.11 steps 5 to 7).
    /// </summary>
    private static byte[] D4Huffman(D4Text text, D4Bitmap[] symbols, D4Codes codes)
    {
        var codeLength = Math.Max(1, D4CeilLog2(symbols.Length));
        var bits = new D4Bits();
        for (var i = 0; i < 35; i++) bits.Value(i == codeLength ? 1 : 0, 4);
        foreach (var _ in symbols) bits.Code("0");
        bits.Align();
        var gr = new byte[1 << 13];
        foreach (var e in D4Events(text, symbols))
        {
            switch (e.Field)
            {
                case D4Field.Dt: bits.Code(codes.Dt(e.Value)); break;
                case D4Field.Fs: bits.Code(codes.Fs(e.Value)); break;
                case D4Field.Ds: bits.Code(codes.Ds(e.Value)); break;
                case D4Field.Oob: bits.Code(codes.DsOob); break;
                case D4Field.Curt: bits.Value(e.Value, text.LogStrips); break;
                case D4Field.Id: bits.Value(e.Value, codeLength); break;
                case D4Field.Ri: bits.Value(e.Value, 1); break;
                case D4Field.Rdw: bits.Code(codes.Rdw(e.Value)); break;
                case D4Field.Rdh: bits.Code(codes.Rdh(e.Value)); break;
                case D4Field.Rdx: bits.Code(codes.Rdx(e.Value)); break;
                case D4Field.Rdy: bits.Code(codes.Rdy(e.Value)); break;
                default:
                {
                    var encoder = new MqEncoder();
                    D4Refine(encoder, gr, e.Refined!, e.Reference!, text);
                    byte[] data = [.. encoder.Finish(), .. Enumerable.Range(0, e.Refined!.Padding).Select(i => (byte)(0x5A ^ i * 0x3B))];
                    bits.Code(codes.RSize(data.Length)).Bytes(data);
                    break;
                }
            }
        }
        return bits.ToArray();
    }

    /// <summary>
    /// A page holding the text region (ITU-T T.88, 7.4.3), immediate, of the page's size: the dictionary of the symbols is segment 1, the
    /// <paramref name="tables"/> follow as segments 2, 3, …, and the region refers to all of them. With <paramref name="codes"/> it is coded with
    /// Huffman codes and the table selections <paramref name="huffmanFlags"/> (7.4.3.1.2), otherwise arithmetically.
    /// </summary>
    private static byte[] D4TextPage(D4Text text, D4Bitmap[] symbols, D4Codes? codes = null, int huffmanFlags = 0, params byte[][] tables)
    {
        var flags = (codes is null ? 0 : 1) | (text.Refine ? 2 : 0) | text.LogStrips << 2 | text.RefCorner << 4 | (text.Transposed ? 0x40 : 0)
            | text.Operator << 7 | (text.DefaultPixel ? 0x200 : 0) | (text.DsOffset & 0x1F) << 10 | (text.Refine ? text.RefineTemplate << 15 : 0);
        var huffman = codes is null ? Array.Empty<byte>() : new[] { (byte)(huffmanFlags >> 8), (byte)huffmanFlags };
        var at = text.Refine && text.RefineTemplate == 0 ? text.RefineAt.Select(v => (byte)v).ToArray() : Array.Empty<byte>();
        var coded = codes is null ? D4Arithmetic(text, symbols) : D4Huffman(text, symbols, codes);
        byte[] region =
        [
            .. D4RegionInfo(text.Width, text.Height), (byte)(flags >> 8), (byte)flags, .. huffman, .. at,
            .. D4U32(text.Strips.Sum(s => s.Instances.Length)), .. coded,
        ];
        var page = new List<byte>([.. D4Page(text.Width, text.Height), .. D4Segment(1, 0, D4Dictionary(symbols))]);
        for (var i = 0; i < tables.Length; i++) page.AddRange(D4Segment(2 + i, 53, tables[i]));
        page.AddRange(D4Segment(2 + tables.Length, 6, region, [.. Enumerable.Range(1, 1 + tables.Length).Select(n => (byte)n)]));
        return [.. page];
    }

    /// <summary>Decodes the page of <see cref="D4TextPage"/> and checks it against the region the standard gives, pixel by pixel, undamaged.</summary>
    private static void D4AssertText(D4Text text, D4Bitmap[] symbols, D4Codes? codes = null, int huffmanFlags = 0, params byte[][] tables)
    {
        var (image, truncated, deviations) = D4Decode(D4TextPage(text, symbols, codes, huffmanFlags, tables), text.Width, text.Height);
        Assert.Equal(D4Expected(text, symbols).ToString(), image.ToString());
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    /// <summary>Custom tables for FS (−64 … 63), DS (−32 … 31 and OOB) and DT (−16 … 15): the selections 3 of 7.4.3.1.2, in this order.</summary>
    private static readonly byte[][] D4CustomTables = [D4Table(-64, 7), D4Table(-32, 6, oob: true), D4Table(-16, 5)];

    private static readonly D4Codes D4CustomCodes = new(v => D4TableCode(-64, 7, v), v => D4TableCode(-32, 6, v), "1", v => D4TableCode(-16, 5, v));

    private const int D4CustomSelections = 3 | 3 << 2 | 3 << 4;

    /// <summary>Codes of the standard tables of a region with one instance per strip: FS with B.6 (0 … 127), DS only OOB with B.8, DT 1 … 3 with B.11.</summary>
    private static readonly D4Codes D4StandardCodes = new(v => "00" + D4Binary(v, 7), _ => throw new ArgumentException("DS"), "01",
        v => v == 1 ? "0" : "10" + D4Binary(v - 2, 1));

    /// <summary>A symbol of 3 × 4 pixels that no turn or mirror maps onto itself, so a wrong corner or axis shows.</summary>
    private static readonly D4Bitmap D4Flag = D4Bitmap.Of("XXX", "X..", "XX.", "X..");

    /// <summary>A symbol of 2 × 2 pixels with one white corner.</summary>
    private static readonly D4Bitmap D4Hook = D4Bitmap.Of("XX", "X.");

    /// <summary>The symbols of most text regions here: the hook (ID 0) and the flag (ID 1).</summary>
    private static readonly D4Bitmap[] D4Symbols = [D4Hook, D4Flag];

    /// <summary>
    /// A symbol of 8 × 6 pixels for the refinement offsets: on a few pixels each context is used once, and a coder that takes the reference
    /// from a wrong place still reads the same bits; on this many the contexts repeat and a wrong place shows.
    /// </summary>
    private static readonly D4Bitmap D4Large = D4Bitmap.Of("XXXXXX..", "X....XX.", "X.....X.", "XXXXXX..", "X...XX..", "X.....XX");

    /// <summary><paramref name="reference"/> shifted by (<paramref name="dx"/>, <paramref name="dy"/>) into a bitmap of the given size.</summary>
    private static D4Bitmap D4Shifted(D4Bitmap reference, int width, int height, int dx, int dy)
    {
        var shifted = new D4Bitmap(width, height);
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            shifted[x, y] = reference[x - dx, y - dy];
        return shifted;
    }

    // ------------------------------------------------------------ 6.4.5: the text region

    /// <summary>
    /// ITU-T T.88, 6.4.5, sentences 1–6 and 8–12: with TRANSPOSED 1 the S axis is the Y axis of the bitmap and the T axis its X axis, and the
    /// instances are grouped into strips of SBSTRIPS (here 4) by their TI. An arithmetically coded region in two strips (STRIPT 0 and 8) with
    /// instances at TI 0 to 3 and 9 to 11 draws each instance with its top left pixel at (TI, SI).
    /// </summary>
    [Fact]
    public void D4Text_Transposed_InstancesAtTiSiInStripsOfFour()
    {
        var text = new D4Text(16, 16,
            new D4Strip(0, new D4Instance(1, 0, 1), new D4Instance(7, 3, 0), new D4Instance(10, 1, 1)),
            new D4Strip(8, new D4Instance(0, 9, 1), new D4Instance(6, 11, 0)))
        { LogStrips = 2, Transposed = true };
        D4AssertText(text, D4Symbols);
    }

    /// <summary>
    /// ITU-T T.88, 6.4.5, sentences 19, 20, 53 and 120: the initial STRIPT may put the first strip above the top of the region, and the
    /// parts of an instance outside the region are left out. Here STRIPT starts at −4 (decoded 2, SBSTRIPS 2), the first strip lies at −2 with an
    /// instance at TI −1 whose top row is above the region, and one at the right edge reaches beyond it; only the rows and columns inside are
    /// drawn.
    /// </summary>
    [Fact]
    public void D4Text_FirstStripAboveTheTop_OnlyThePartInsideDrawn()
    {
        var text = new D4Text(16, 12,
            new D4Strip(-2, new D4Instance(2, -1, 1), new D4Instance(14, -2, 1)),
            new D4Strip(4, new D4Instance(5, 5, 0)))
        { LogStrips = 1, InitialStripT = 2 };
        D4AssertText(text, D4Symbols);
        var image = D4Decode(D4TextPage(text, D4Symbols), 16, 12).Image;
        Assert.Equal("X..", string.Concat(Enumerable.Range(2, 3).Select(x => image[x, 0] ? 'X' : '.')));   // the second row of the flag on row 0
    }

    /// <summary>
    /// ITU-T T.88, 6.4.5, sentences 54–58 and 60–74: SBREG is filled with SBDEFPIXEL, STRIPT and FIRSTS start as step 2 says, each strip moves
    /// STRIPT by DT × SBSTRIPS, its first instance moves FIRSTS by DFS, each further one moves CURS by IDS + SBDSOFFSET — here SBDSOFFSET −2 —, OOB
    /// ends a strip, and the region ends when SBNUMINSTANCES instances are decoded. Three strips with the reference corner bottom left on a black
    /// default pixel (OR draws nothing new, so the operator is XOR); a fourth strip coded behind them is not part of the region.
    /// </summary>
    [Fact]
    public void D4Text_ThreeStripsWithNegativeDsOffset_EndsAfterTheLastInstance()
    {
        var text = new D4Text(16, 16,
            new D4Strip(3, new D4Instance(0, 3, 1), new D4Instance(5, 3, 0), new D4Instance(10, 3, 1)),
            new D4Strip(8, new D4Instance(1, 8, 0), new D4Instance(9, 8, 1)),
            new D4Strip(13, new D4Instance(4, 13, 1)))
        {
            RefCorner = 0, DsOffset = -2, DefaultPixel = true, Operator = 2, InitialStripT = -1,
            After = [new D4Strip(15, new D4Instance(12, 15, 1))],
        };
        D4AssertText(text, D4Symbols);
    }

    /// <summary>
    /// ITU-T T.88, 6.4.5, sentences 75 and 78–93: with the reference corner top right (TRANSPOSED 0), CURS moves by WI − 1 before an instance is
    /// placed (step 4 c vi) and not after it (step 4 c xi), so SI is its right column. Three instances of a symbol of width 3 with DFS 2 and IDS 3
    /// and 0: their right columns are 4, 9 (4 + 3 + 2) and 11 (9 + 0 + 2) — the third overlaps the second by one column.
    /// </summary>
    [Fact]
    public void D4Text_TopRightCorner_CursMovesByTheWidthBeforeTheInstance()
    {
        var text = new D4Text(16, 6, new D4Strip(1, new D4Instance(4, 1, 1), new D4Instance(9, 1, 1), new D4Instance(11, 1, 1))) { RefCorner = 3 };
        D4AssertText(text, D4Symbols);
        var events = D4Events(text, D4Symbols);
        Assert.Equal(new long[] { 2, 3, 0 }, events.Where(e => e.Field is D4Field.Fs or D4Field.Ds).Select(e => e.Value));
    }

    /// <summary>
    /// ITU-T T.88, 6.4.5, sentences 94–105: the corner REFCORNER names lies on (SI, TI), or on (TI, SI) when TRANSPOSED is 1 — each of the four
    /// corners with both axis settings, one flag symbol (no turn or mirror maps it onto itself) at S 5, T 6 in a region of 12 × 12.
    /// </summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void D4Text_EachReferenceCorner_LiesOnSiTi(int corner, bool transposed)
    {
        var text = new D4Text(12, 12, new D4Strip(6, new D4Instance(5, 6, 1))) { RefCorner = corner, Transposed = transposed };
        D4AssertText(text, D4Symbols);
        var image = D4Decode(D4TextPage(text, D4Symbols), 12, 12).Image;
        int cornerX = corner >= 2 ? 2 : 0, cornerY = (corner & 1) == 0 ? 3 : 0;
        Assert.Equal(D4Flag[cornerX, cornerY], transposed ? image[6, 5] : image[5, 6]);
    }

    // ------------------------------------------------------------ 6.4.9: the T coordinate

    /// <summary>
    /// ITU-T T.88, 6.4.9, sentences 1–5: with SBSTRIPS 4 the T coordinate of an instance is CURT, read as two bits with Huffman coding and with
    /// IAIT arithmetically, and TI = STRIPT + CURT. Two strips with CURT 0 to 3 in both codings give the same region.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void D4Text_StripsOfFour_CurtFromTwoBitsOrIait(bool huffman)
    {
        var text = new D4Text(16, 12,
            new D4Strip(0, new D4Instance(0, 0, 0), new D4Instance(3, 1, 1), new D4Instance(7, 2, 0), new D4Instance(10, 3, 1)),
            new D4Strip(4, new D4Instance(2, 7, 1), new D4Instance(8, 5, 0)))
        { LogStrips = 2 };
        if (huffman) D4AssertText(text, D4Symbols, D4CustomCodes, D4CustomSelections, D4CustomTables);
        else D4AssertText(text, D4Symbols);
    }

    // ------------------------------------------------------------ 6.4.11: the instance bitmap and its refinement

    /// <summary>
    /// ITU-T T.88, 6.4.11, sentences 1–18: with SBREFINE 1 each instance reads RI — one bit with Huffman coding, IARI arithmetically —; with RI 0
    /// the instance is the symbol, with RI 1 the refinement of the symbol with RDW, RDH, RDX and RDY (Table 12). Three instances, the middle one
    /// refined to a bitmap one column wider, in both codings.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void D4Text_RefinementBitZeroAndOne_SymbolOrRefinedBitmap(bool huffman)
    {
        var refined = D4Bitmap.Of("XXXX", "X..X", "XX.X", "X..X");
        var text = new D4Text(16, 8,
            new D4Strip(2, new D4Instance(0, 2, 1), new D4Instance(5, 2, 1, new D4Refined(1, 0, 0, 0, refined)), new D4Instance(11, 2, 1)))
        { Refine = true };
        if (huffman) D4AssertText(text, D4Symbols, D4CustomCodes, D4CustomSelections, D4CustomTables);
        else D4AssertText(text, D4Symbols);
    }

    /// <summary>
    /// ITU-T T.88, 6.4.11, sentences 19–27: with Huffman coding the refinement data take BMSIZE bytes behind the aligned RSIZE value, and the
    /// next value is read behind them — here the arithmetic data of the refinement end three bytes before BMSIZE (bytes that are no part of
    /// them follow), and the instance after it is read from the byte BMSIZE behind the start of the refinement.
    /// </summary>
    [Fact]
    public void D4Text_HuffmanRefinementShorterThanBmSize_NextInstanceReadBehindBmSize()
    {
        var refined = D4Bitmap.Of("XXX", "XXX", "XX.", "X..");
        var text = new D4Text(16, 8,
            new D4Strip(2, new D4Instance(0, 2, 1, new D4Refined(0, 0, 0, 0, refined, Padding: 3)), new D4Instance(6, 2, 0), new D4Instance(10, 2, 1)))
        { Refine = true };
        D4AssertText(text, D4Symbols, D4CustomCodes, D4CustomSelections, D4CustomTables);
    }

    /// <summary>
    /// ITU-T T.88, 6.4.11.1, sentences 1–5: the offsets of a refinement are in X and Y of the bitmap, not in S and T. A transposed region with a
    /// refinement of RDX 1: the reference is shifted one column (X), the refined bitmap is the symbol moved right — not moved down along S.
    /// </summary>
    [Fact]
    public void D4Text_TransposedRefinement_OffsetInXNotInS()
    {
        var moved = D4Shifted(D4Large, 8, 6, 1, 0);
        var text = new D4Text(12, 16, new D4Strip(2, new D4Instance(1, 2, 0, new D4Refined(0, 0, 1, 0, moved)), new D4Instance(9, 2, 0)))
        { Refine = true, Transposed = true };
        D4AssertText(text, [D4Large]);
    }

    /// <summary>
    /// ITU-T T.88, 6.4.11.1, sentences 6T–17T (Table 12): GRW = WO + RDW, GRH = HO + RDH, GRREFERENCEDX = ⌊RDW / 2⌋ + RDX and GRREFERENCEDY =
    /// ⌊RDH / 2⌋ + RDY, rounded down; GRTEMPLATE and the AT pixels those of the region, TPGRON 0. A symbol of 8 × 6 refined with RDW −3, RDX 1
    /// and RDH −1, RDY 0 — GRREFERENCEDX −1 and GRREFERENCEDY −1, where cutting towards zero gives 0 and 0 — with template 0 and the AT pixels
    /// (−2, −1) and (1, 1).
    /// </summary>
    [Fact]
    public void D4Text_RefinementWithNegativeDeltas_ReferenceOffsetRoundedDown()
    {
        var refined = D4Shifted(D4Large, 5, 5, -1, -1);
        var text = new D4Text(16, 8, new D4Strip(1, new D4Instance(1, 1, 0, new D4Refined(-3, -1, 1, 0, refined)), new D4Instance(7, 1, 0)))
        { Refine = true, RefineTemplate = 0, RefineAt = [-2, -1, 1, 1] };
        D4AssertText(text, [D4Large]);
    }

    /// <summary>
    /// ITU-T T.88, 6.4.11.1 sentence 4, 6.4.11.2, 6.4.11.3 and 6.4.11.4, sentences 1–3 each: with Huffman coding RDW, RDH, RDX and RDY come from
    /// the tables SBHUFFRDW, SBHUFFRDH, SBHUFFRDX and SBHUFFRDY. One of them is a table segment of a single value (code 0), the others are table
    /// B.14, where 0 also has the code 0: the refinement shows the value only if it came from its own table.
    /// </summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    [InlineData(3, -1)]
    public void D4Text_HuffmanRefinementField_FromItsOwnTable(int field, int value)
    {
        int rdw = field == 0 ? value : 0, rdh = field == 1 ? value : 0, rdx = field == 2 ? value : 0, rdy = field == 3 ? value : 0;
        var refined = D4Shifted(D4Flag, 3 + rdw, 4 + rdh, (int)Math.Floor(rdw / 2.0) + rdx, (int)Math.Floor(rdh / 2.0) + rdy);
        var text = new D4Text(10, 8, new D4Strip(0, new D4Instance(2, 0, 1, new D4Refined(rdw, rdh, rdx, rdy, refined)))) { Refine = true, InitialStripT = 1 };
        Func<long, string> own = v => D4TableCode(value, 0, v), b14 = D4B14;
        var codes = D4StandardCodes with
        {
            Rdw = field == 0 ? own : b14, Rdh = field == 1 ? own : b14, Rdx = field == 2 ? own : b14, Rdy = field == 3 ? own : b14,
        };
        D4AssertText(text, D4Symbols, codes, 3 << (6 + 2 * field), D4Table(value, 0));
    }

    /// <summary>
    /// ITU-T T.88, 6.4.11.1 sentence 5, 6.4.11.2, 6.4.11.3 and 6.4.11.4, sentence 3 each: with arithmetic coding RDW, RDH, RDX and RDY come from
    /// IARDW, IARDH, IARDX and IARDY, each with its own statistics (Annex A.2). Three refinements with other values in each field: a field read
    /// with the statistics of another decodes another value as soon as their statistics differ.
    /// </summary>
    [Fact]
    public void D4Text_ArithmeticRefinementFields_EachFromItsOwnStatistics()
    {
        D4Instance Refined(int s, int rdw, int rdh, int rdx, int rdy) => new(s, 0, 0, new D4Refined(rdw, rdh, rdx, rdy,
            D4Shifted(D4Large, 8 + rdw, 6 + rdh, (int)Math.Floor(rdw / 2.0) + rdx, (int)Math.Floor(rdh / 2.0) + rdy)));
        var text = new D4Text(40, 10, new D4Strip(0, Refined(0, 1, 2, -1, 0), Refined(13, 0, -1, 1, 1), Refined(26, 2, 0, 0, -1))) { Refine = true };
        D4AssertText(text, [D4Large]);
    }

    // ------------------------------------------------------------ 6.6: the halftone region

    /// <summary>Four patterns of 4 × 4 that grow from the top left corner: white, one, three and six pixels and more black.</summary>
    private static readonly D4Bitmap[] D4Patterns =
    [
        D4Bitmap.Of("....", "....", "....", "...."),
        D4Bitmap.Of("XX..", "X...", "....", "...."),
        D4Bitmap.Of("XXX.", "XX..", "X...", "...."),
        D4Bitmap.Of("XXXX", "XXX.", "XX..", "X..X"),
    ];

    /// <summary>
    /// A pattern dictionary segment (ITU-T T.88, 7.4.4, 6.7): the patterns side by side in the collective bitmap of (GRAYMAX + 1) × HDPW by HDPH,
    /// coded with MMR or with template 0 and the AT pixels of Table 27 (−HDPW, 0), (−3, −1), (2, −2), (−2, −2).
    /// </summary>
    private static byte[] D4PatternDictionary(D4Bitmap[] patterns, bool mmr)
    {
        int pw = patterns[0].Width, ph = patterns[0].Height;
        var collective = new D4Bitmap(patterns.Length * pw, ph);
        for (var i = 0; i < patterns.Length; i++) D4Draw(collective, patterns[i], i * pw, 0, 4);
        byte[] data;
        if (mmr)
        {
            data = D4Mmr(collective);
        }
        else
        {
            var encoder = new MqEncoder();
            D4EncodeGeneric(encoder, new byte[1 << 16], collective, [-pw, 0, -3, -1, 2, -2, -2, -2]);
            data = encoder.Finish();
        }
        return [(byte)(mmr ? 1 : 0), (byte)pw, (byte)ph, .. D4U32(patterns.Length - 1), .. data];
    }

    /// <summary>A bitmap coded with MMR (ITU-T T.6), ending with EOFB (ITU-T T.88, 6.2.6).</summary>
    private static byte[] D4Mmr(D4Bitmap bitmap)
    {
        var rowBytes = (bitmap.Width + 7) / 8;
        var rows = new byte[rowBytes * bitmap.Height];
        for (var y = 0; y < bitmap.Height; y++)
        for (var x = 0; x < bitmap.Width; x++)
            if (bitmap[x, y]) rows[y * rowBytes + x / 8] |= (byte)(0x80 >> (x % 8));
        return CcittEncoder.EncodeG4(rows, bitmap.Width, bitmap.Height, rowBytes, blackIs1: true);
    }

    /// <summary>The grid of a halftone region (ITU-T T.88, 7.4.5.1.2 and 7.4.5.1.3): HGW × HGH points, the origin and the vector in 1/256 pixel.</summary>
    private sealed record D4Grid(int Hgw, int Hgh, int Hgx, int Hgy, int Hrx, int Hry);

    /// <summary>A halftone region of <paramref name="Width"/> × <paramref name="Height"/> with its grid and grey values (GI[ng, mg] as <c>Values[mg][ng]</c>).</summary>
    private sealed record D4Halftone(int Width, int Height, D4Grid Grid, int[][] Values)
    {
        public bool Mmr { get; init; }

        public bool EnableSkip { get; init; }

        public int Operator { get; init; }

        public bool DefaultPixel { get; init; }
    }

    /// <summary>The place of the pattern of grid point (ng, mg) (ITU-T T.88, 6.6.5.1 and 6.6.5.2, step 1 a i): the origin plus mg and ng grid vectors, ⌊· / 256⌋.</summary>
    private static (long X, long Y) D4GridPoint(D4Grid g, int ng, int mg) =>
        (D4Floor256(g.Hgx + (long)mg * g.Hry + (long)ng * g.Hrx), D4Floor256(g.Hgy + (long)mg * g.Hrx - (long)ng * g.Hry));

    /// <summary>
    /// HSKIP (ITU-T T.88, 6.6.5.1): 1 where the pattern of the grid point lies wholly outside the region — x + HPW ≤ 0, x ≥ HBW, y + HPH ≤ 0 or
    /// y ≥ HBH.
    /// </summary>
    private static D4Bitmap D4Skip(D4Halftone h, int pw, int ph)
    {
        var skip = new D4Bitmap(h.Grid.Hgw, h.Grid.Hgh);
        for (var mg = 0; mg < h.Grid.Hgh; mg++)
        for (var ng = 0; ng < h.Grid.Hgw; ng++)
        {
            var (x, y) = D4GridPoint(h.Grid, ng, mg);
            skip[ng, mg] = x + pw <= 0 || x >= h.Width || y + ph <= 0 || y >= h.Height;
        }
        return skip;
    }

    /// <summary>
    /// A page with the pattern dictionary (segment 1) and the immediate halftone region (segment 2, ITU-T T.88, 7.4.5) referring to it. The grey
    /// values are coded as HBPP = ⌈log2 HNUMPATS⌉ Gray-coded bitplanes (Annex C.5: each coded plane is its value bit XOR the next more significant
    /// one), the most significant first, with MMR or in one arithmetic coder with template 0 and the AT pixels of Table C.4 — a grid point HSKIP
    /// marks is not coded.
    /// </summary>
    private static byte[] D4HalftonePage(D4Halftone h, D4Bitmap[] patterns)
    {
        var g = h.Grid;
        var bpp = D4CeilLog2(patterns.Length);
        var skip = h.EnableSkip && !h.Mmr ? D4Skip(h, patterns[0].Width, patterns[0].Height) : null;
        var planes = new D4Bitmap[bpp];
        for (var j = 0; j < bpp; j++)
        {
            planes[j] = new D4Bitmap(g.Hgw, g.Hgh);
            for (var mg = 0; mg < g.Hgh; mg++)
            for (var ng = 0; ng < g.Hgw; ng++)
            {
                var value = skip is not null && skip[ng, mg] ? 0 : h.Values[mg][ng];
                planes[j][ng, mg] = ((value ^ value >> 1) >> j & 1) == 1;
            }
        }
        byte[] data;
        if (h.Mmr)
        {
            data = [.. Enumerable.Range(0, bpp).Reverse().SelectMany(j => D4Mmr(planes[j]))];
        }
        else
        {
            var encoder = new MqEncoder();
            var cx = new byte[1 << 16];
            for (var j = bpp - 1; j >= 0; j--) D4EncodeGeneric(encoder, cx, planes[j], [3, -1, -3, -1, 2, -2, -2, -2], skip);
            data = encoder.Finish();
        }
        var flags = (h.Mmr ? 1 : 0) | (h.EnableSkip ? 8 : 0) | h.Operator << 4 | (h.DefaultPixel ? 0x80 : 0);
        byte[] region =
        [
            .. D4RegionInfo(h.Width, h.Height), (byte)flags, .. D4U32(g.Hgw), .. D4U32(g.Hgh), .. D4U32(g.Hgx), .. D4U32(g.Hgy),
            (byte)(g.Hrx >> 8), (byte)g.Hrx, (byte)(g.Hry >> 8), (byte)g.Hry, .. data,
        ];
        return [.. D4Page(h.Width, h.Height), .. D4Segment(1, 16, D4PatternDictionary(patterns, h.Mmr)), .. D4Segment(2, 22, region, 1)];
    }

    /// <summary>
    /// The halftone region as ITU-T T.88, 6.6.5 gives it: HTREG filled with HDEFPIXEL (step 1), then for each mg and ng in order the pattern
    /// HPATS[GI[ng, mg]] with its top left pixel at the grid point, combined with HCOMBOP; parts outside are left out (6.6.5.2).
    /// </summary>
    private static D4Bitmap D4Expected(D4Halftone h, D4Bitmap[] patterns)
    {
        var region = new D4Bitmap(h.Width, h.Height, h.DefaultPixel);
        for (var mg = 0; mg < h.Grid.Hgh; mg++)
        for (var ng = 0; ng < h.Grid.Hgw; ng++)
        {
            var (x, y) = D4GridPoint(h.Grid, ng, mg);
            D4Draw(region, patterns[h.Values[mg][ng]], x, y, h.Operator);
        }
        return region;
    }

    /// <summary>Decodes the page of <see cref="D4HalftonePage"/> and checks it against the region the standard gives, pixel by pixel, undamaged.</summary>
    private static void D4AssertHalftone(D4Halftone h, D4Bitmap[] patterns)
    {
        var (image, truncated, deviations) = D4Decode(D4HalftonePage(h, patterns), h.Width, h.Height);
        Assert.Equal(D4Expected(h, patterns).ToString(), image.ToString());
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    /// <summary>
    /// ITU-T T.88, 6.6.1 sentences 1–3, 6.6.2 sentences 1, 2, 3T–7T, 9T–12T and 14T–22T (Table 20), 6.6.3 sentences 1, 2, 3T, 4T (Table 21),
    /// 6.6.5 sentences 10 and 37 and 14T–24T (Table 22), 6.6.5.2 sentences 1–8: a halftone region of 14 × 10 with a pattern dictionary of four
    /// patterns of 4 × 4 and a grid of 3 × 2 points from (1, 1) in steps of four pixels, arithmetically coded (HTEMPLATE 0), HDEFPIXEL 1 and HCOMBOP
    /// XOR — HTREG is the bitmap of the patterns drawn at their grid points onto the black region, pixel by pixel.
    /// </summary>
    [Fact]
    public void D4Halftone_FourPatternsOnAGridOfThreeByTwo_PixelByPixel()
    {
        var h = new D4Halftone(14, 10, new D4Grid(3, 2, 256, 256, 4 * 256, 0), [[0, 1, 2], [3, 2, 1]]) { DefaultPixel = true, Operator = 2 };
        D4AssertHalftone(h, D4Patterns);
    }

    /// <summary>
    /// ITU-T T.88, 6.6.2 sentence 23T (Table 20, footnote a): HTEMPLATE and HENABLESKIP have no use when HMMR is 1. An MMR-coded region whose grid
    /// has points wholly outside, with HENABLESKIP set: every grey value is read from the MMR bitplanes as if the bit were 0, and the region is
    /// the same as without it.
    /// </summary>
    [Fact]
    public void D4Halftone_MmrWithEnableSkip_TheBitplanesAreReadWhole()
    {
        var h = new D4Halftone(10, 8, new D4Grid(5, 4, -6 * 256, -4 * 256, 4 * 256, 0),
            [[3, 3, 1, 2, 3], [3, 1, 2, 3, 3], [2, 3, 1, 0, 3], [3, 3, 3, 3, 3]]) { Mmr = true };
        D4AssertHalftone(h, D4Patterns);
        var (image, truncated, _) = D4Decode(D4HalftonePage(h with { EnableSkip = true }, D4Patterns), 10, 8);
        Assert.Equal(D4Expected(h, D4Patterns).ToString(), image.ToString());
        Assert.False(truncated);
    }

    /// <summary>
    /// ITU-T T.88, 6.6.5, sentences 1–7, 12 and 13: the grid origin (HGX, HGY) and the grid vector (HRX, HRY) carry eight fractional bits, and the
    /// pattern of (ng, mg) lies at ((HGX + mg × HRY + ng × HRX) >> 8, (HGY + mg × HRX − ng × HRY) >> 8). A turned grid (HRY 1.2 pixels) with an
    /// origin of (2.39, 1.78) and a step of 3.88 pixels: each pattern lies where the shifted, rounded down sums put it — the one of (2, 0) on
    /// row −1, where cutting towards zero would give row 0.
    /// </summary>
    [Fact]
    public void D4Halftone_TurnedGridWithFractionalOrigin_PlacesRoundedDown()
    {
        var h = new D4Halftone(20, 20, new D4Grid(3, 3, 2 * 256 + 100, 1 * 256 + 200, 4 * 256 - 30, 256 + 50), [[1, 2, 3], [3, 1, 2], [2, 3, 1]]);
        D4AssertHalftone(h, D4Patterns);
        Assert.Equal((10L, -1L), D4GridPoint(h.Grid, 2, 0));    // (612 + 1988) >> 8 and (456 − 612) >> 8: rounded down, not towards zero
    }

    /// <summary>
    /// ITU-T T.88, 6.6.5, sentences 27–36: HBPP = ⌈log2 HNUMPATS⌉ — with five patterns three bitplanes —, and each grid point draws the pattern of
    /// its grey value. Values 0 to 4 draw their patterns. A value of 7 names no pattern (HPATS has five); ITU-T T.88, 6.1 leaves the decoder free
    /// there, and PDF-Knead takes the last pattern and reports the image as damaged (S-A A318).
    /// </summary>
    [Fact]
    public void D4Halftone_FivePatternsThreeBitplanes_ValueBeyondReported()
    {
        D4Bitmap[] five = [.. D4Patterns, D4Bitmap.Of("X..X", ".XX.", ".XX.", "X..X")];
        var h = new D4Halftone(20, 8, new D4Grid(5, 2, 0, 0, 4 * 256, 0), [[0, 1, 2, 3, 4], [4, 3, 2, 1, 0]]);
        D4AssertHalftone(h, five);

        var beyond = h with { Values = [[0, 1, 7, 3, 4], [4, 3, 2, 1, 0]] };
        var (image, truncated, deviations) = D4Decode(D4HalftonePage(beyond, five), 20, 8);
        Assert.True(truncated);
        Assert.Contains("gray", deviations);
        Assert.Equal(D4Expected(h with { Values = [[0, 1, 4, 3, 4], [4, 3, 2, 1, 0]] }, five).ToString(), image.ToString());
    }

    /// <summary>
    /// ITU-T T.88, 6.6.5.1, sentences 1–11: with HENABLESKIP 1 the grid points whose pattern lies wholly outside the region — x + HPW ≤ 0,
    /// x ≥ HBW, y + HPH ≤ 0 or y ≥ HBH — are marked in HSKIP and not coded: a pattern that ends right at the edge of the region is skipped, one
    /// that reaches into it by one column or row is coded. Two grids on a region of 9 × 9 meet each of the four bounds. The region is the same
    /// as the one coded without skipping, whatever values the skipped points had there.
    /// </summary>
    [Theory]
    [InlineData(-4, -3, "X...X\nX...X\nX...X\nXXXXX")]
    [InlineData(-3, -4, "XXXXX\n...XX\n...XX\n...XX")]
    public void D4Halftone_EnableSkip_PointsWhollyOutsideNotCoded(int hgx, int hgy, string expectedSkip)
    {
        var h = new D4Halftone(9, 9, new D4Grid(5, 4, hgx * 256, hgy * 256, 4 * 256, 0),
            [[3, 3, 1, 2, 3], [3, 1, 2, 3, 3], [2, 3, 1, 0, 3], [3, 3, 3, 3, 3]]);
        var skip = D4Skip(h with { EnableSkip = true }, 4, 4);
        Assert.Equal(expectedSkip, skip.ToString());
        D4AssertHalftone(h, D4Patterns);
        D4AssertHalftone(h with { EnableSkip = true }, D4Patterns);
    }

    /// <summary>
    /// ITU-T T.88, 6.6.5.1, sentences 13T–21T (Table 23) with Annex C.5: the grey values are decoded as HBPP Gray-coded bitplanes with GSMMR =
    /// HMMR, GSW and GSH the grid, GSTEMPLATE = HTEMPLATE, and each value is the planes after the XOR with the next more significant one. The
    /// values 2 and 3, whose Gray codes are 11 and 10, draw their own patterns, with MMR and arithmetically.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void D4Halftone_GrayCodedBitplanes_ValuesAfterTheXor(bool mmr)
    {
        var h = new D4Halftone(16, 8, new D4Grid(4, 2, 0, 0, 4 * 256, 0), [[2, 3, 2, 3], [3, 2, 1, 0]]) { Mmr = mmr };
        D4AssertHalftone(h, D4Patterns);
    }

    /// <summary>
    /// ITU-T T.88, 6.6.5.2, sentences 9–11: each pattern pixel is combined with HCOMBOP into the region, and parts outside are left out. Patterns
    /// three pixels apart (they overlap by one column) from (−2, −1), reaching over the left, top and right edges, combined with XOR: overlapping
    /// black pixels cancel, the outside parts are dropped.
    /// </summary>
    [Fact]
    public void D4Halftone_PatternsOverTheEdgesWithXor_PixelByPixel()
    {
        var h = new D4Halftone(10, 6, new D4Grid(4, 2, -2 * 256, -1 * 256, 3 * 256, 0), [[3, 3, 2, 3], [1, 3, 3, 2]]) { Operator = 2 };
        D4AssertHalftone(h, D4Patterns);
    }
}
