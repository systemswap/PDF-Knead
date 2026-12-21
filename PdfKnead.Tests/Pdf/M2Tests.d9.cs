using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Filters.Jbig2;
using PdfKnead.Core.Pdf.Graphics;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package d9 (ITU-T T.88 (08/2018), Annexes A, C and D): the integer and symbol ID decoding procedures, the
/// gray-scale image of a halftone region, and the organisations of a JBIG2 file — each written from the sentences of the norm. Arithmetic
/// data are coded here with the decisions and contexts the norm prescribes, the stand-alone files and halftone regions built by hand.
/// </summary>
public sealed partial class M2NormTests
{
    private static byte[] D9U32(long value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    /// <summary>A segment header (ITU-T T.88, 7.2) with a one-byte number, one-byte references, page 1, and the data.</summary>
    private static byte[] D9Segment(int number, int type, byte[] data, params byte[] referred) =>
        [0, 0, 0, (byte)number, (byte)type, (byte)(referred.Length << 5), .. referred, 1, .. D9U32(data.Length), .. data];

    /// <summary>The end of file segment (ITU-T T.88, 7.4.11), which belongs to no page (page association 0), without data.</summary>
    private static byte[] D9EndOfFile(int number) => [0, 0, 0, (byte)number, 51, 0, 0, 0, 0, 0, 0];

    private static byte[] D9PageInfo(int width, int height, int number = 0) =>
        D9Segment(number, 48, [.. D9U32(width), .. D9U32(height), 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);

    private static byte[] D9RegionInfo(int width, int height, long y = 0) => [.. D9U32(width), .. D9U32(height), 0, 0, 0, 0, .. D9U32(y), 0];

    /// <summary>An immediate MMR generic region of 8 × 2 — twice „2 white, 3 black, 3 white“, in PDF bits 1100 0111 each row.</summary>
    private static byte[] D9MmrRegion(int number) => D9Segment(number, 38, [.. D9RegionInfo(8, 2), 0x01, 0x2F, 0x78]);

    private static readonly byte[] D9MmrImage = [0xC7, 0xC7];

    private static (byte[] Image, bool Truncated, SortedSet<string> Deviations) D9Decode(byte[] data, int width, int height)
    {
        var truncated = false;
        var deviations = new SortedSet<string>();
        var image = Jbig2Decoder.Decode(data, null, width, height, ref truncated, deviations);
        return (image, truncated, deviations);
    }

    /// <summary>Bits written most significant first, the last byte filled with zeros.</summary>
    private sealed class D9Bits
    {
        private readonly List<int> _bits = [];

        public D9Bits Code(string code)
        {
            _bits.AddRange(code.Where(ch => ch is '0' or '1').Select(ch => ch - '0'));
            return this;
        }

        public D9Bits Value(long value, int count)
        {
            for (var i = count - 1; i >= 0; i--) _bits.Add((int)(value >> i & 1));
            return this;
        }

        public byte[] ToArray()
        {
            while (_bits.Count % 8 != 0) _bits.Add(0);
            return [.. Enumerable.Range(0, _bits.Count / 8).Select(i => (byte)Enumerable.Range(0, 8).Sum(k => _bits[i * 8 + k] << (7 - k)))];
        }
    }

    // ---- Annex A: the integer and the symbol ID decoding procedures

    /// <summary>
    /// The bits of Table A.1 (ITU-T T.88, A.2) for <paramref name="value"/>, null for OOB (1000): the sign, then the prefix of the line — 0, 10,
    /// 110, 1110, 11110 or 11111 — and the value less the first of the line in 2, 4, 6, 8, 12 or 32 bits.
    /// </summary>
    private static string D9TableA1(long? value)
    {
        if (value is not { } v) return "1000";
        var magnitude = Math.Abs(v);
        var (prefix, bits, first) = magnitude switch
        {
            < 4 => ("0", 2, 0L),
            < 20 => ("10", 4, 4L),
            < 84 => ("110", 6, 20L),
            < 340 => ("1110", 8, 84L),
            < 4436 => ("11110", 12, 340L),
            _ => ("11111", 32, 4436L),
        };
        return (v < 0 ? "1" : "0") + prefix + Convert.ToString(magnitude - first, 2).PadLeft(bits, '0');
    }

    /// <summary>
    /// Codes <paramref name="bits"/> as one invocation of an integer decoding procedure (ITU-T T.88, A.2, steps 1 to 3): PREV starts at 1, each
    /// bit is coded in the context of the nine low bits of PREV, then PREV becomes (PREV &lt;&lt; 1) OR D below 256 and
    /// (((PREV &lt;&lt; 1) OR D) AND 511) OR 256 from there.
    /// </summary>
    private static void D9CodeAsA2(MqEncoder encoder, byte[] cx, string bits)
    {
        var prev = 1;
        foreach (var c in bits)
        {
            var d = c - '0';
            encoder.Encode(cx, prev & 511, d);
            prev = prev < 256 ? prev << 1 | d : ((prev << 1 | d) & 511) | 256;
        }
    }

    /// <summary>
    /// ITU-T T.88, A.2, sentences 16 to 23: after each bit PREV keeps the eight bits decoded last behind a leading 1, the bits read as Table A.1
    /// give the value, and each integer decoding procedure has a set of contexts of its own. The writing side: the integer encoder gives the
    /// same bytes as the decisions of Table A.1 coded with that rule by hand, for values of every line, 32-bit values (PREV past 256) and OOB.
    /// The reading side: IADH and IADW in turn, their bit strings beginning alike, decode to their values with the arrays of
    /// <see cref="Jbig2Contexts"/>; one array for both gives other values. The contexts are thirteen arrays of 512 bytes, none shared
    /// (sentences 52, 53).
    /// </summary>
    [Fact]
    public void D9IntegerProcedures_PrevAsA2_AndContextsOfTheirOwn()
    {
        long?[] values = [0, 3, -1, -2, -3, 4, 19, -19, 20, 83, -84, 339, 340, 4435, -4435, 4436, 1_000_000, -1_000_000, null, 7];
        MqEncoder own = new(), hand = new();
        byte[] ownCx = new byte[512], handCx = new byte[512];
        foreach (var v in values)
        {
            own.EncodeInt(ownCx, (int?)v);
            D9CodeAsA2(hand, handCx, D9TableA1(v));
        }
        Assert.Equal(hand.Finish(), own.Finish());

        var encoder = new MqEncoder();
        byte[] iadh = new byte[512], iadw = new byte[512];
        var expected = new List<int?>();
        for (var i = 0; i < 40; i++)
        {
            D9CodeAsA2(encoder, iadh, D9TableA1(1 + i % 2));
            D9CodeAsA2(encoder, iadw, D9TableA1(2 + i % 3));
            expected.AddRange([1 + i % 2, 2 + i % 3]);
        }
        var data = encoder.Finish();
        var contexts = new Jbig2Contexts();
        var decoder = new MqDecoder(data, 0, data.Length);
        Assert.Equal(expected, Enumerable.Range(0, 80).Select(i => decoder.DecodeInt(i % 2 == 0 ? contexts.Iadh : contexts.Iadw)));

        var shared = new byte[512];
        var together = new MqDecoder(data, 0, data.Length);
        var decodedTogether = new List<int?>();
        try
        {
            for (var i = 0; i < 80; i++) decodedTogether.Add(together.DecodeInt(shared));
        }
        catch (Jbig2Exception)
        {
            // a value beyond 32 bits: other values all the same
        }
        Assert.NotEqual(expected, decodedTogether);

        byte[][] arrays = [contexts.Iadh, contexts.Iadw, contexts.Iaex, contexts.Iaai, contexts.Iadt, contexts.Iafs, contexts.Iads, contexts.Iait,
            contexts.Iari, contexts.Iardw, contexts.Iardh, contexts.Iardx, contexts.Iardy];
        Assert.All(arrays, a => Assert.Equal(512, a.Length));
        Assert.Equal(13, arrays.Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    /// <summary>
    /// ITU-T T.88, A.2, Table A.1, lines 24 to 38: the last two lines code 4436 and more, −4436 and less, in a field of 32 bits — values beyond
    /// the 32-bit integers that the parameters of the decoding procedures have. Up to 2^31 − 1 the value is exact (field 2^31 − 4437); one
    /// field more, and the field of 32 ones, are refused as damage without an overflow; in an image the arithmetic symbol dictionary whose first
    /// height class difference is such a value ends the stream: what was drawn before stays, and the image is reported as damaged. The other
    /// lines of the table: Jbig2Tests.IntegerArithmeticDecoding_EveryLineOfTableA1.
    /// </summary>
    [Fact]
    public void D9Integer_BeyondThe32BitRange_RefusedAsDamage()
    {
        int? Decode(string bits)
        {
            var encoder = new MqEncoder();
            D9CodeAsA2(encoder, new byte[512], bits);
            var data = encoder.Finish();
            return new MqDecoder(data, 0, data.Length).DecodeInt(new byte[512]);
        }
        string Field(long v) => Convert.ToString(v, 2).PadLeft(32, '0');
        Assert.Equal(int.MaxValue, Decode("011111" + Field((1L << 31) - 4437)));
        Assert.Equal(-int.MaxValue, Decode("111111" + Field((1L << 31) - 4437)));
        Assert.Throws<Jbig2Exception>(() => Decode("011111" + Field((1L << 31) - 4436)));
        Assert.Throws<Jbig2Exception>(() => Decode("011111" + new string('1', 32)));
        Assert.Throws<Jbig2Exception>(() => Decode("111111" + new string('1', 32)));

        var coded = new MqEncoder();
        D9CodeAsA2(coded, new byte[512], "011111" + new string('1', 32));
        byte[] dictionary = [0x00, 0x00, 3, 0xFF, 0xFD, 0xFF, 2, 0xFE, 0xFE, 0xFE, .. D9U32(1), .. D9U32(1), .. coded.Finish()];
        var (image, truncated, _) = D9Decode([.. D9PageInfo(8, 2), .. D9MmrRegion(1), .. D9Segment(2, 0, dictionary)], 8, 2);
        Assert.True(truncated);
        Assert.Equal(D9MmrImage, image);
    }

    /// <summary>
    /// ITU-T T.88, A.3, sentences 1 to 20: IAID decodes SBSYMCODELEN bits, each in the context of all bits of PREV, PREV starting at 1 and
    /// growing by each bit, and the result is PREV less 2^SBSYMCODELEN. The decisions 0, 1, 0 of the example of the section, coded in the contexts
    /// 1, 10 and 101 by hand (not with the program's symbol ID encoder), give 2; a run of ten-bit IDs — PREV grows past the nine bits the
    /// other procedures keep — decodes to its IDs.
    /// </summary>
    [Fact]
    public void D9Iaid_TheExampleOfA3_AndIdsLongerThanNineBits()
    {
        byte[] Coded(int codeLength, params int[] ids)
        {
            var encoder = new MqEncoder();
            var cx = new byte[1 << (codeLength + 1)];
            foreach (var id in ids)
            {
                var prev = 1;
                for (var k = codeLength - 1; k >= 0; k--)
                {
                    var d = id >> k & 1;
                    encoder.Encode(cx, prev, d);
                    prev = prev << 1 | d;
                }
            }
            return encoder.Finish();
        }

        var example = Coded(3, 0b010);
        Assert.Equal(2, new MqDecoder(example, 0, example.Length).DecodeId(new Jbig2Contexts().Iaid(3, new Jbig2Budget()), 3));

        int[] ids = [0, 512, 1023, 513, 0, 1, 768, 256, 1022, 3, 512, 0];
        var data = Coded(10, ids);
        var decoder = new MqDecoder(data, 0, data.Length);
        var cx = new Jbig2Contexts().Iaid(10, new Jbig2Budget());
        Assert.Equal(ids, ids.Select(_ => decoder.DecodeId(cx, 10)));
    }

    /// <summary>
    /// ITU-T T.88, A.3 (the contexts of IAID, 2^(SBSYMCODELEN + 1) bytes as the decoder keeps them): a SBSYMCODELEN of 25, which would need 64 MB
    /// for the contexts, is refused as damage before the array is made — the refusal costs no more than a few bytes.
    /// </summary>
    [Fact]
    public void D9Iaid_CodeLength25_RefusedBeforeTheMemoryIsTaken()
    {
        var contexts = new Jbig2Contexts();
        var budget = new Jbig2Budget();
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<Jbig2Exception>(() => contexts.Iaid(25, budget));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1 << 20);
    }

    /// <summary>The code of a width difference 0 to 10 in table B.2 (ITU-T T.88, B.5): 0, 10, 110, then 1110 and the difference less 3 in three bits.</summary>
    private static string D9TableB2(int difference) => difference switch
    {
        0 => "0",
        1 => "10",
        2 => "110",
        _ => "1110" + Convert.ToString(difference - 3, 2).PadLeft(3, '0'),
    };

    /// <summary>
    /// A symbol dictionary with Huffman codes (ITU-T T.88, 7.4.2; tables B.4, B.2, B.1) of <paramref name="count"/> black bars of height 1, the
    /// first <paramref name="firstWidth"/> wide and each further one a pixel wider, as one uncompressed collective bitmap; all exported.
    /// </summary>
    private static byte[] D9Bars(int firstWidth, int count)
    {
        var bits = new D9Bits().Code("0").Code(D9TableB2(firstWidth));                // HCDH +1, the first width
        for (var i = 1; i < count; i++) bits.Code(D9TableB2(1));
        bits.Code("111111").Code("0").Value(0, 4);                                     // the end of the height class, BMSIZE 0
        var total = Enumerable.Range(firstWidth, count).Sum();
        var row = new D9Bits().Value((1L << total) - 1, total).ToArray();               // TOTWIDTH black pixels
        var exports = new D9Bits().Code("0").Value(0, 4).Code("0").Value(count, 4).ToArray();
        return [0x00, 0x01, .. D9U32(count), .. D9U32(count), .. bits.ToArray(), .. row, .. exports];
    }

    /// <summary>
    /// An arithmetic text region of 16 × 1 at row <paramref name="y"/> (ITU-T T.88, 7.4.3; 6.4), one strip, the reference corner at the top left,
    /// coded with fresh contexts as a new segment's are: STRIPT 0, DT 0, FIRSTS 0, then for each instance its symbol ID in
    /// <paramref name="codeLength"/> bits, the S difference before each further one, and OOB at the end of the strip.
    /// </summary>
    private static byte[] D9ArithmeticText(int number, int y, int codeLength, (int Id, int Gap)[] instances, params byte[] referred)
    {
        var encoder = new MqEncoder();
        byte[] iadt = new byte[512], iafs = new byte[512], iads = new byte[512], iaid = new byte[1 << (codeLength + 1)];
        encoder.EncodeInt(iadt, 0);
        encoder.EncodeInt(iadt, 0);
        encoder.EncodeInt(iafs, 0);
        for (var i = 0; i < instances.Length; i++)
        {
            if (i > 0) encoder.EncodeInt(iads, instances[i].Gap);
            encoder.EncodeId(iaid, codeLength, instances[i].Id);
        }
        encoder.EncodeInt(iads, null);
        return D9Segment(number, 6, [.. D9RegionInfo(16, 1, y), 0x00, 0x10, .. D9U32(instances.Length), .. encoder.Finish()], referred);
    }

    /// <summary>
    /// ITU-T T.88, A.3, sentences 31 and 32: SBSYMCODELEN stays the same within a segment and may change between segments, the contexts
    /// reset in between. Two arithmetic text regions in a row — the first refers to a dictionary of two bars (SBSYMCODELEN 1) and places bars 1
    /// and 0, the second to that one and a dictionary of five more (SBSYMCODELEN 3) and places bars 6 and 2 — both draw their bars where they
    /// belong.
    /// </summary>
    [Fact]
    public void D9TextRegions_WithAnotherSymbolCodeLengthEach_BothRight()
    {
        byte[] stream =
        [
            .. D9PageInfo(16, 2), .. D9Segment(1, 0, D9Bars(1, 2)), .. D9Segment(2, 0, D9Bars(3, 5)),
            .. D9ArithmeticText(3, 0, 1, [(1, 0), (0, 2)], 1),
            .. D9ArithmeticText(4, 1, 3, [(6, 0), (2, 2)], 1, 2),
        ];
        var (image, truncated, deviations) = D9Decode(stream, 16, 2);
        Assert.False(truncated);
        Assert.Empty(deviations);
        // row 0: widths 2 and 1 at x 0 and 3; row 1: widths 7 and 3 at x 0 and 8 (PDF: 0 = black)
        Assert.Equal([unchecked((byte)~0b1101_0000), 0xFF, unchecked((byte)~0b1111_1110), unchecked((byte)~0b1110_0000)], image);
    }

    // ---- Annex C: the gray-scale image of a halftone region

    /// <summary>
    /// The fixed pixels of the templates of ITU-T T.88, 6.2.5.3 (Figures 3(a), 4, 5 and 6), relative to the pixel coded, for GBTEMPLATE 0 to 3; the
    /// adaptive pixels follow them in the context. The encoder only needs the same neighbourhood as the decoder, not the same bit order.
    /// </summary>
    private static readonly (int X, int Y)[][] D9Templates =
    [
        [(-1, -2), (0, -2), (1, -2), (-2, -1), (-1, -1), (0, -1), (1, -1), (2, -1), (-4, 0), (-3, 0), (-2, 0), (-1, 0)],
        [(-1, -2), (0, -2), (1, -2), (2, -2), (-2, -1), (-1, -1), (0, -1), (1, -1), (2, -1), (-3, 0), (-2, 0), (-1, 0)],
        [(-1, -2), (0, -2), (1, -2), (-2, -1), (-1, -1), (0, -1), (1, -1), (-2, 0), (-1, 0)],
        [(-3, -1), (-2, -1), (-1, -1), (0, -1), (1, -1), (-4, 0), (-3, 0), (-2, 0), (-1, 0)],
    ];

    /// <summary>
    /// The adaptive pixels of a gray-scale bitplane (ITU-T T.88, C.5, Table C.4): GBATX1 3 for GSTEMPLATE 0 and 1, 2 for 2 and 3, GBATY1 −1; with
    /// GSTEMPLATE 0 also (−3, −1), (2, −2) and (−2, −2).
    /// </summary>
    private static (int X, int Y)[] D9TableC4(int template) =>
        template == 0 ? [(3, -1), (-3, -1), (2, -2), (-2, -2)] : [(template <= 1 ? 3 : 2, -1)];

    /// <summary>
    /// Codes a bitmap with the generic region decoding procedure (ITU-T T.88, 6.2.5) without TPGDON: each pixel in the context of
    /// <paramref name="neighbours"/>, row by row; a pixel of <paramref name="skip"/> is not coded and counts as 0 (6.2.5.6).
    /// </summary>
    private static void D9CodeGeneric(MqEncoder encoder, byte[] cx, int width, int height, Func<int, int, int> pixel, (int X, int Y)[] neighbours,
        Func<int, int, bool>? skip = null)
    {
        int At(int x, int y) => x >= 0 && x < width && y >= 0 && y < height && skip?.Invoke(x, y) != true ? pixel(x, y) : 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            if (skip?.Invoke(x, y) == true) continue;
            var context = 0;
            foreach (var (dx, dy) in neighbours) context = context << 1 | At(x + dx, y + dy);
            encoder.Encode(cx, context, At(x, y));
        }
    }

    /// <summary>
    /// A pattern dictionary (ITU-T T.88, 7.4.4) of six patterns of 3 × 3 (GRAYMAX 5), coded with MMR: the top row of pattern k shows k in three
    /// bits, the most significant on the left; the other rows are white.
    /// </summary>
    private static byte[] D9Patterns()
    {
        var rows = new byte[3 * 3];   // the collective bitmap, 18 × 3, pattern k at x = 3k
        for (var k = 0; k < 6; k++)
        for (var b = 0; b < 3; b++)
            if ((k >> (2 - b) & 1) != 0) rows[(3 * k + b) >> 3] |= (byte)(0x80 >> ((3 * k + b) & 7));
        return [0x01, 3, 3, .. D9U32(5), .. CcittEncoder.EncodeG4(rows, 18, 3, 3, blackIs1: true)];
    }

    /// <summary>
    /// A halftone region of 9 × 6 (ITU-T T.88, 7.4.5) on a grid of <paramref name="values"/> (rows of grid points), origin 0, vector (3, 0) —
    /// pattern (n, m) at (3n, 3m) — its gray-scale values coded in three Gray-coded bitplanes from the most significant down (C.5): with MMR
    /// (<paramref name="template"/> −1) each plane on its own, otherwise all planes with one arithmetic coder and one set of contexts, the
    /// template <paramref name="template"/> with the adaptive pixels of Table C.4. With <paramref name="skip"/> HENABLESKIP is set and the grid
    /// points whose pattern lies wholly outside the region are not coded (6.6.5.1).
    /// </summary>
    private static byte[] D9Halftone(int[,] values, int template, bool skip = false)
    {
        int gh = values.GetLength(0), gw = values.GetLength(1);
        bool Outside(int n, int m) => 3 * n + 3 <= 0 || 3 * n >= 9 || 3 * m + 3 <= 0 || 3 * m >= 6;
        int Plane(int n, int m, int j) => (values[m, n] ^ values[m, n] >> 1) >> j & 1;
        byte[] data;
        if (template < 0)
        {
            data = [.. new[] { 2, 1, 0 }.SelectMany(j =>
            {
                var rows = new byte[gh];
                for (var m = 0; m < gh; m++)
                for (var n = 0; n < gw; n++)
                    rows[m] |= (byte)(Plane(n, m, j) << (7 - n));
                return CcittEncoder.EncodeG4(rows, gw, gh, 1, blackIs1: true);
            })];
        }
        else
        {
            var encoder = new MqEncoder();
            var cx = new byte[1 << 16];
            for (var j = 2; j >= 0; j--)
            {
                var plane = j;
                D9CodeGeneric(encoder, cx, gw, gh, (n, m) => Plane(n, m, plane), [.. D9Templates[template], .. D9TableC4(template)],
                    skip ? Outside : null);
            }
            data = encoder.Finish();
        }
        var flags = (template < 0 ? 0x01 : template << 1) | (skip ? 0x08 : 0);
        return [.. D9RegionInfo(9, 6), (byte)flags, .. D9U32(gw), .. D9U32(gh), .. D9U32(0), .. D9U32(0), 0x03, 0x00, 0x00, 0x00, .. data];
    }

    /// <summary>The image of the halftone regions here: the grid values 0 to 5 in two rows of three, each its pattern (PDF bits, 0 = black).</summary>
    private static byte[] D9HalftoneImage()
    {
        var image = Enumerable.Repeat((byte)0xFF, 2 * 6).ToArray();
        for (var m = 0; m < 2; m++)
        for (var n = 0; n < 3; n++)
        for (var b = 0; b < 3; b++)
            if (((m * 3 + n) >> (2 - b) & 1) != 0) image[m * 3 * 2 + ((3 * n + b) >> 3)] &= (byte)~(0x80 >> ((3 * n + b) & 7));
        return image;
    }

    private static byte[] D9HalftonePage(byte[] halftone) =>
        [.. D9PageInfo(9, 6), .. D9Segment(1, 16, D9Patterns()), .. D9Segment(2, 22, halftone, 1)];

    /// <summary>
    /// ITU-T T.88, C.1 to C.5: the gray-scale image decoding procedure gives the index of the pattern at each grid point. Its parameters come
    /// from the halftone region — GSMMR, GSW and GSH from the grid (3 × 2), GSBPP from the number of patterns (six: three bits), GSTEMPLATE —;
    /// it decodes GSBPP bitplanes of GSW × GSH, the most significant first, each with the generic region procedure as Table C.4 says (TPGDON 0,
    /// the adaptive pixels of the template), undoes the Gray code from the top plane down — each plane XORed with the plane above as already
    /// undone, which the values 4 and 5 need — and joins the bits to the value. The grid values 0 to 5, coded with MMR and with each template:
    /// every pattern at its place.
    /// </summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void D9Halftone_GrayImageOfThreeBits_EachPatternAtItsPlace(int template)
    {
        var (image, truncated, deviations) = D9Decode(D9HalftonePage(D9Halftone(new[,] { { 0, 1, 2 }, { 3, 4, 5 } }, template)), 9, 6);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(D9HalftoneImage(), image);
    }

    /// <summary>
    /// ITU-T T.88, C.2, Table C.1, lines 5 and 10 (GSUSESKIP, GSKIP) with 6.6.5.1: with HENABLESKIP the grid points whose pattern would lie wholly
    /// outside the region are not coded. A grid of 4 × 3 on the region of 9 × 6 — the last column and the last row lie outside — coded
    /// arithmetically without those points: the image of the six inner values. The same data read without the skip mask (the bit cleared) put
    /// the coder's contexts out of step, and the image comes out otherwise.
    /// </summary>
    [Fact]
    public void D9Halftone_WithSkip_TheMaskKeepsTheContextsInStep()
    {
        var halftone = D9Halftone(new[,] { { 0, 1, 2, 0 }, { 3, 4, 5, 0 }, { 0, 0, 0, 0 } }, 0, skip: true);
        var (image, truncated, deviations) = D9Decode(D9HalftonePage(halftone), 9, 6);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(D9HalftoneImage(), image);

        halftone[17] &= 0xF7;   // HENABLESKIP off
        (image, _, _) = D9Decode(D9HalftonePage(halftone), 9, 6);
        Assert.NotEqual(D9HalftoneImage(), image);
    }

    // ---- Annex D: the organisations of a JBIG2 file

    private static readonly byte[] D9IdString = [0x97, 0x4A, 0x42, 0x32, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>The segments of one page as a stand-alone file needs them: page information, the MMR region, end of page, end of file.</summary>
    private static byte[][] D9FileSegments() => [D9PageInfo(8, 2), D9MmrRegion(1), D9Segment(2, 49, []), D9EndOfFile(3)];

    /// <summary>A stand-alone file in the sequential organisation (ITU-T T.88, D.1, D.4): the header, then each segment header with its data.</summary>
    private static byte[] D9Sequential(int flags, long? pages, byte[][] segments) =>
        [.. D9IdString, (byte)flags, .. pages is { } n ? D9U32(n) : [], .. segments.SelectMany(s => s)];

    /// <summary>
    /// A stand-alone file in the random-access organisation (ITU-T T.88, D.2): the header, all segment headers (eleven bytes each here), then
    /// the data in the same order.
    /// </summary>
    private static byte[] D9RandomAccess(int flags, long? pages, byte[][] segments) =>
        [.. D9IdString, (byte)flags, .. pages is { } n ? D9U32(n) : [], .. segments.SelectMany(s => s[..11]), .. segments.SelectMany(s => s[11..])];

    /// <summary>
    /// ITU-T T.88, D.1, sentence 7 (the writing side): the segments appear in increasing order of their numbers. The encoder writes the page
    /// information as segment 0 and the generic region as segment 1, for every image.
    /// </summary>
    [Fact]
    public void D9Encoder_SegmentNumbersIncrease()
    {
        foreach (var (width, height) in new[] { (1, 1), (8, 2), (37, 9) })
        {
            var bits = Enumerable.Range(0, (width + 7) / 8 * height).Select(i => (byte)(i * 37)).ToArray();
            var data = Jbig2Encoder.Generic(bits, width, height, (width + 7) / 8);
            var numbers = new List<uint>();
            for (var p = 0; p < data.Length;)
            {
                var (number, _, _, length) = Jbig2Decoder.SegmentHeader(data, ref p);
                numbers.Add(number);
                p += (int)length;
            }
            Assert.Equal([0u, 1u], numbers);
        }
    }

    /// <summary>
    /// ITU-T T.88, D.1, sentence 7 (the reading side), with D.3, sentence 3: a stand-alone sequential file must have its segments in increasing
    /// order, the embedded organisation has no defined order of its own — a PDF image uses the sequential one (ISO 32000-2, 7.4.7, sentence 22;
    /// AUS-68). Segments with decreasing numbers — the page information 9, the region 4 — are read in the order they stand, in the embedded
    /// stream and in a sequential file alike: the same image, undamaged, the order noted (S-A A319), in the file with its header and ends.
    /// </summary>
    [Fact]
    public void D9SegmentNumbersDecreasing_ReadInTheOrderTheyStand()
    {
        var (image, truncated, deviations) = D9Decode([.. D9PageInfo(8, 2, number: 9), .. D9MmrRegion(4)], 8, 2);
        Assert.False(truncated);
        Assert.Equal(["numbers"], deviations);
        Assert.Equal(D9MmrImage, image);

        (image, truncated, deviations) = D9Decode(
            D9Sequential(0x03, null, [D9PageInfo(8, 2, number: 9), D9MmrRegion(4), D9Segment(2, 49, []), D9EndOfFile(1)]), 8, 2);
        Assert.False(truncated);
        Assert.Equal(["end", "header", "numbers"], deviations);
        Assert.Equal(D9MmrImage, image);
    }

    /// <summary>The file of the sentence D.2, sentence 7 breaks: random access, the last segment header not that of an end of file segment.</summary>
    private static byte[] D9RandomAccessWithoutEndOfFile() => D9RandomAccess(0x02, null, D9FileSegments()[..3]);

    /// <summary>
    /// ITU-T T.88, D.2, sentences 7 and 8 (the case the last segment is not an end of file segment): in the random-access organisation the end of
    /// file segment ends the segment headers; without it the decoder cannot tell the last header. Such a file is reported as damaged, and
    /// nothing read from the data as if it were a header is drawn — no pixel is black that is not black in the page. (With the end of file
    /// segment: Jbig2Tests.StandAloneFile_SequentialAndRandomAccess.)
    /// </summary>
    [Fact]
    public void D9RandomAccessWithoutEndOfFile_ReportedAsDamaged()
    {
        var (image, truncated, _) = D9Decode(D9RandomAccessWithoutEndOfFile(), 8, 2);
        Assert.True(truncated);
        for (var i = 0; i < image.Length; i++) Assert.Equal(0xFF, image[i] | D9MmrImage[i]);
    }

    /// <summary>
    /// ITU-T T.88, D.3, sentences 4 to 9 and 12, with ISO 32000-2, 7.4.7: the markers 0xFF 0xAA and 0xFF 0xAB an embedding format may put around
    /// JBIG2 data are no part of them, and a PDF image has none. The encoder writes neither; a stream with them before and behind the segments
    /// is read without them — the image is the same, undamaged, the markers noted (S-A A319; docs/FEHLERGEDAECHTNIS.md, No. 1496); the same
    /// two-byte sequences by chance inside a segment — the horizontal resolution of the page 0xFFAAFFAB — are data like any other, and the
    /// image is the same.
    /// </summary>
    [Fact]
    public void D9EmbeddedStream_MarkersAreNoSegments()
    {
        var encoded = Jbig2Encoder.Generic([0b1100_0111, 0b1100_0111], 8, 2, 1);
        Assert.False(encoded[0] == 0xFF && encoded[1] == 0xAA);
        Assert.False(encoded[^2] == 0xFF && encoded[^1] == 0xAB);

        byte[] plain = [.. D9PageInfo(8, 2), .. D9MmrRegion(1)];
        var (image, truncated, _) = D9Decode([0xFF, 0xAA, .. plain, 0xFF, 0xAB], 8, 2);
        Assert.False(truncated);
        Assert.Equal(D9Decode(plain, 8, 2).Image, image);

        var page = D9PageInfo(8, 2);
        page[19] = 0xFF;
        page[20] = 0xAA;
        page[21] = 0xFF;
        page[22] = 0xAB;
        (image, truncated, var deviations) = D9Decode([.. page, .. D9MmrRegion(1)], 8, 2);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(D9MmrImage, image);
    }

    /// <summary>
    /// ITU-T T.88, D.4.1, sentences 1 and 2: the file header begins with the eight bytes 0x97 0x4A 0x42 0x32 0x0D 0x0A 0x1A 0x0A. A stream that
    /// begins with seven of them — the last or the first one different — is no file: its bytes are read as segments, and as they are none,
    /// the image stays white and is reported as damaged. With all eight the page is drawn.
    /// </summary>
    [Fact]
    public void D9IdString_SevenOfTheEightBytes_NoFileHeader()
    {
        var file = D9Sequential(0x03, null, D9FileSegments());
        var (image, truncated, _) = D9Decode(file, 8, 2);
        Assert.False(truncated);
        Assert.Equal(D9MmrImage, image);

        foreach (var (index, value) in new[] { (7, (byte)0x0B), (0, (byte)0x96) })
        {
            var other = (byte[])file.Clone();
            other[index] = value;
            (image, truncated, _) = D9Decode(other, 8, 2);
            Assert.True(truncated);
            Assert.Equal([0xFF, 0xFF], image);
        }
    }

    /// <summary>
    /// ITU-T T.88, D.4.2, sentences 1 to 6 and 8 to 10, and D.4.3, sentences 1 to 3 (the case bit 1 = 0): bit 0 of the file header flags chooses
    /// the organisation (1 sequential, 0 random access), and with bit 1 = 0 the number of pages follows in four bytes. The flags 0x01 and 0x00,
    /// each with the number of pages 1 for its one page: the segments after the field read right, the page as embedded, undamaged; the header
    /// and the ends of page and file, which a PDF image does not hold (ISO 32000-2, 7.4.7, sentences 21, 22), are noted (S-A A319).
    /// </summary>
    [Fact]
    public void D9StandAloneFile_KnownNumberOfPages_TheSegmentsAfterTheField()
    {
        var (embedded, _, _) = D9Decode([.. D9PageInfo(8, 2), .. D9MmrRegion(1)], 8, 2);
        foreach (var file in new[] { D9Sequential(0x01, 1, D9FileSegments()), D9RandomAccess(0x00, 1, D9FileSegments()) })
        {
            var (image, truncated, deviations) = D9Decode(file, 8, 2);
            Assert.False(truncated);
            Assert.Equal(["end", "header"], deviations);
            Assert.Equal(embedded, image);
        }
    }

    /// <summary>
    /// ITU-T T.88, D.4.3, sentence 3 (the case the number of pages is wrong): the field must equal the number of pages of the file. A PDF image
    /// holds one page, and the decoder reads the first only: a file of one page saying 5, 0 or 2^32 − 1 pages gives the same image, undamaged
    /// (the header and the ends noted as in any stand-alone file, S-A A319), and the value takes neither memory nor work (at most 1 MB
    /// allocated for the largest).
    /// </summary>
    [Theory]
    [InlineData(5L)]
    [InlineData(0L)]
    [InlineData(0xFFFFFFFFL)]
    public void D9StandAloneFile_WrongNumberOfPages_SameImage(long pages)
    {
        var file = D9Sequential(0x01, pages, D9FileSegments());
        var before = GC.GetAllocatedBytesForCurrentThread();
        var (image, truncated, deviations) = D9Decode(file, 8, 2);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1 << 20);
        Assert.False(truncated);
        Assert.Equal(["end", "header"], deviations);
        Assert.Equal(D9MmrImage, image);
    }

    /// <summary>
    /// An immediate generic region of 16 × 6 with the extended template (ITU-T T.88, 6.2.5.3, Figure 3(b); 7.4.6.2 EXTTEMPLATE, 7.4.6.3 with
    /// its 24 bytes of adaptive pixels): four fixed pixels and twelve adaptive ones, all above the row or to the left of the pixel; with its
    /// image (PDF bits).
    /// </summary>
    private static (byte[] Segment, byte[] Image) D9ExtendedRegion(int number)
    {
        const int width = 16, height = 6;
        int Pixel(int x, int y) => (x * 7 + y * 3) % 11 < 4 ? 1 : 0;
        sbyte[] at = [-2, 0, 0, -2, -2, -1, -1, -2, 1, -2, 2, -1, -3, 0, -4, 0, 2, -2, 3, -1, -2, -2, -3, -1];
        (int X, int Y)[] neighbours = [(-1, 0), (1, -1), (0, -1), (-1, -1), .. Enumerable.Range(0, 12).Select(k => ((int)at[2 * k], (int)at[2 * k + 1]))];
        var encoder = new MqEncoder();
        D9CodeGeneric(encoder, new byte[1 << 16], width, height, Pixel, neighbours);
        var image = new byte[2 * height];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            if (Pixel(x, y) == 0) image[y * 2 + (x >> 3)] |= (byte)(0x80 >> (x & 7));
        return (D9Segment(number, 38, [.. D9RegionInfo(width, height), 0x10, .. at.Select(v => (byte)v), .. encoder.Finish()]), image);
    }

    private static byte[] D9ExtendedFile(int flags)
    {
        var (region, _) = D9ExtendedRegion(1);
        return D9Sequential(flags, null, [D9PageInfo(16, 6), region, D9Segment(2, 49, []), D9EndOfFile(3)]);
    }

    /// <summary>
    /// ITU-T T.88, D.4.2, sentence 12: a file with a generic region on the template of twelve adaptive pixels has bit 2 of its header flags set.
    /// The case (bit 2 = 1) and the file that breaks it (bit 2 = 0): both give the image of the region as embedded, undamaged, with the same
    /// notes of any stand-alone file (its header and ends, S-A A319) — the bit only tells what the file holds, the region says it itself.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void D9StandAloneFile_ExtendedTemplate_AsEmbedded_WithAndWithoutBit2(bool bit2)
    {
        var (region, expected) = D9ExtendedRegion(1);
        var (embedded, embeddedTruncated, _) = D9Decode([.. D9PageInfo(16, 6), .. region], 16, 6);
        Assert.False(embeddedTruncated);
        Assert.Equal(expected, embedded);

        var (image, truncated, deviations) = D9Decode(D9ExtendedFile(0x03 | (bit2 ? 0x04 : 0)), 16, 6);
        Assert.False(truncated);
        Assert.Equal(["end", "header"], deviations);
        Assert.Equal(expected, image);
    }

    /// <summary>
    /// ITU-T T.88, D.4.2, sentence 15: bits 4 to 7 of the file header flags are reserved and 0. A sequential file with them set is read as with
    /// them 0 — they change nothing in the image —: the same page, not reported as damaged.
    /// </summary>
    [Fact]
    public void D9StandAloneFile_ReservedFlagBits_PassedOver()
    {
        var (image, truncated, _) = D9Decode(D9Sequential(0xF3, null, D9FileSegments()), 8, 2);
        Assert.False(truncated);
        Assert.Equal(D9MmrImage, image);
    }

    /// <summary>
    /// The ways that show, print, recognise, read codes from, edit and redact images all decode a JBIG2 image through the image decoder of
    /// the document (PdfImageDecoder): ITU-T T.88, D.2 sentences 7 and 8 (random access without end of file), D.4.2 sentence 12 (the extended
    /// template without bit 2), D.4.2 sentence 15 (reserved bits) and D.4.3 sentence 3 (a wrong number of pages) on that way. Each file as the
    /// stream of an image XObject: the pixels as the JBIG2 decoder gives them, and the document reports a damaged stream exactly for the file
    /// without its end of file segment.
    /// </summary>
    [Theory]
    [InlineData("random-access-without-end-of-file")]
    [InlineData("extended-template-without-bit-2")]
    [InlineData("reserved-bits")]
    [InlineData("wrong-number-of-pages")]
    public void D9StandAloneFiles_InAPdfImage_ReadAsTheDecoderReadsThem(string variant)
    {
        var (file, width, height, damaged) = variant switch
        {
            "random-access-without-end-of-file" => (D9RandomAccessWithoutEndOfFile(), 8, 2, true),
            "extended-template-without-bit-2" => (D9ExtendedFile(0x03), 16, 6, false),
            "reserved-bits" => (D9Sequential(0xF3, null, D9FileSegments()), 8, 2, false),
            _ => (D9Sequential(0x01, 5, D9FileSegments()), 8, 2, false),
        };
        var (bits, truncated, _) = D9Decode(file, width, height);
        Assert.Equal(damaged, truncated);

        var stream = System.Text.Encoding.Latin1.GetString(file);
        using var doc = PdfDocument.Open(DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 80 40] /Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>",
            "<< /Length 30 >>\nstream\nq 80 0 0 40 0 0 cm /Im0 Do Q   \nendstream",
            $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceGray /BitsPerComponent 1 /Filter /JBIG2Decode " +
            $"/Length {file.Length} >>\nstream\n{stream}\nendstream"));
        var source = Assert.Single(PageInterpreter.Build(doc, doc.Pages[0]).Images);
        var rgba = Assert.IsType<DecodedImage>(PdfImageDecoder.Decode(source, doc)).Rgba;
        var rowBytes = (width + 7) / 8;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            Assert.Equal((bits[y * rowBytes + (x >> 3)] >> (7 - (x & 7)) & 1) * 255, rgba[(y * width + x) * 4]);
        Assert.Equal(damaged, doc.Problems.Contains(Tr.T("Mindestens ein Datenstrom ist beschädigt und nur teilweise lesbar.")));
    }
}
