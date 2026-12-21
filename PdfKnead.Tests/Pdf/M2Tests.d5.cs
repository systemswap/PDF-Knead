using PdfKnead.Core.Pdf.Filters.Jbig2;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// ITU-T T.88 (08/2018), symbol dictionaries (6.5) and the colour palette segment (6.8.4); the helpers of this part build JBIG2 streams with
/// their own coder (segments, generic and refinement templates, symbol dictionaries, text regions) and are used by the parts d6 and d7.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// A segment header (ITU-T T.88, 7.2) with a one-byte number and one-byte references, the page, the data length, then the data; the count
    /// of referred-to segments in the short form up to four, in the long form beyond (ITU-T T.88, 7.2.4: the count 7, 29 bits of count, the retain bits).
    /// </summary>
    private static byte[] D5Segment(int number, int type, int page, byte[] data, params byte[] referred) =>
    [
        0, 0, 0, (byte)number, (byte)type, .. D5ReferredCount(referred.Length), .. referred, (byte)page, .. D5U32(data.Length), .. data,
    ];

    private static byte[] D5ReferredCount(int count) =>
        count <= 4 ? [(byte)(count << 5)] : [(byte)(0xE0 | count >> 24), (byte)(count >> 16), (byte)(count >> 8), (byte)count, .. new byte[(count + 8) / 8]];

    /// <summary>A segment of page 1 (<see cref="D5Segment(int, int, int, byte[], byte[])"/>).</summary>
    private static byte[] D5Segment(int number, int type, byte[] data, params byte[] referred) => D5Segment(number, type, 1, data, referred);

    private static byte[] D5U32(long value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    /// <summary>A page information segment (ITU-T T.88, 7.4.8), segment 0, with the page flags <paramref name="flags"/> and no striping.</summary>
    private static byte[] D5PageInfo(int width, int height, byte flags = 0) =>
        D5Segment(0, 48, [.. D5U32(width), .. D5U32(height), 0, 0, 0, 0, 0, 0, 0, 0, flags, 0, 0]);

    /// <summary>The region segment information field (ITU-T T.88, 7.4.1).</summary>
    private static byte[] D5RegionInfo(int width, long height, int x = 0, int y = 0, byte flags = 0) =>
        [.. D5U32(width), .. D5U32(height), .. D5U32(x), .. D5U32(y), flags];

    private static (byte[] Image, bool Truncated, SortedSet<string> Deviations) D5Decode(byte[] data, int width, int height, byte[]? globals = null)
    {
        var truncated = false;
        var deviations = new SortedSet<string>();
        var image = Jbig2Decoder.Decode(data, globals, width, height, ref truncated, deviations);
        return (image, truncated, deviations);
    }

    /// <summary>The nominal AT pixels of generic template 0 (ITU-T T.88, 6.2.5.4).</summary>
    private static readonly int[] D5NominalAt = [3, -1, -3, -1, 2, -2, -2, -2];

    /// <summary>The least number of bits that can hold <paramref name="count"/> different values (SBSYMCODELEN, ITU-T T.88, 6.5.8.2.3, 7.4.3.2).</summary>
    private static int D5CodeLength(int count)
    {
        var bits = 0;
        while (1 << bits < count) bits++;
        return bits;
    }

    /// <summary>A bilevel bitmap of the test: 1 is black, pixels outside it are 0 (ITU-T T.88, 6.2.5.2).</summary>
    private sealed class D5Bitmap(int width, int height)
    {
        private readonly bool[] _pixels = new bool[width * height];

        public int Width { get; } = width;

        public int Height { get; } = height;

        public int this[int x, int y]
        {
            get => (uint)x < (uint)Width && (uint)y < (uint)Height && _pixels[y * Width + x] ? 1 : 0;
            set => _pixels[y * Width + x] = value != 0;
        }

        /// <summary>A bitmap from rows of '#' (black) and '.' (white).</summary>
        public static D5Bitmap Of(params string[] rows)
        {
            var bitmap = new D5Bitmap(rows[0].Length, rows.Length);
            for (var y = 0; y < rows.Length; y++)
                for (var x = 0; x < rows[y].Length; x++) bitmap[x, y] = rows[y][x] == '#' ? 1 : 0;
            return bitmap;
        }

        /// <summary>A bitmap of pseudo-random pixels, about half of them black.</summary>
        public static D5Bitmap Noise(int width, int height, uint seed)
        {
            var bitmap = new D5Bitmap(width, height);
            var state = seed * 2654435761u + 1;
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    state = state * 1103515245 + 12345;
                    bitmap[x, y] = (int)(state >> 16 & 1);
                }
            return bitmap;
        }

        /// <summary>Draws <paramref name="symbol"/> with its top left pixel at (<paramref name="x"/>, <paramref name="y"/>), combined with OR.</summary>
        public D5Bitmap Draw(D5Bitmap symbol, int x, int y)
        {
            for (var j = 0; j < symbol.Height; j++)
                for (var i = 0; i < symbol.Width; i++)
                    if (symbol[i, j] != 0 && (uint)(x + i) < (uint)Width && (uint)(y + j) < (uint)Height) this[x + i, y + j] = 1;
            return this;
        }

        /// <summary>The image as PDF samples of one bit: 0 is black, rows padded to whole bytes with 1.</summary>
        public byte[] PdfBits()
        {
            var rowBytes = (Width + 7) / 8;
            var bits = Enumerable.Repeat((byte)0xFF, rowBytes * Height).ToArray();
            for (var y = 0; y < Height; y++)
                for (var x = 0; x < Width; x++)
                    if (this[x, y] != 0) bits[y * rowBytes + x / 8] &= (byte)~(0x80 >> (x % 8));
            return bits;
        }

        public bool SameAs(Jbig2Bitmap other)
        {
            if (other.Width != Width || other.Height != Height) return false;
            for (var y = 0; y < Height; y++)
                for (var x = 0; x < Width; x++)
                    if (other.Get(x, y) != this[x, y]) return false;
            return true;
        }
    }

    /// <summary>Bits written most significant first, the last byte filled with zeros.</summary>
    private sealed class D5Bits
    {
        private readonly List<int> _bits = [];

        public int Count => _bits.Count;

        public D5Bits Code(string code)
        {
            _bits.AddRange(code.Where(ch => ch is '0' or '1').Select(ch => ch - '0'));
            return this;
        }

        public D5Bits Value(long value, int count)
        {
            for (var i = count - 1; i >= 0; i--) _bits.Add((int)(value >> i & 1));
            return this;
        }

        public byte[] ToArray()
        {
            var bits = new List<int>(_bits);
            while (bits.Count % 8 != 0) bits.Add(0);
            return [.. Enumerable.Range(0, bits.Count / 8).Select(i => (byte)Enumerable.Range(0, 8).Sum(k => bits[i * 8 + k] << (7 - k)))];
        }
    }

    /// <summary>
    /// The pixels of the generic templates 0 to 3 (ITU-T T.88, 6.2.5.3, Figures 3 to 6) without the AT pixels, as offsets from the pixel
    /// coded. The order of the bits in a context is free: every pattern of neighbours has its own context either way.
    /// </summary>
    private static readonly (int X, int Y)[][] D5GenericTemplate =
    [
        [(-1, -2), (0, -2), (1, -2), (-2, -1), (-1, -1), (0, -1), (1, -1), (2, -1), (-4, 0), (-3, 0), (-2, 0), (-1, 0)],
        [(-1, -2), (0, -2), (1, -2), (2, -2), (-2, -1), (-1, -1), (0, -1), (1, -1), (2, -1), (-3, 0), (-2, 0), (-1, 0)],
        [(-1, -2), (0, -2), (1, -2), (-2, -1), (-1, -1), (0, -1), (1, -1), (-2, 0), (-1, 0)],
        [(-3, -1), (-2, -1), (-1, -1), (0, -1), (1, -1), (-4, 0), (-3, 0), (-2, 0), (-1, 0)],
    ];

    /// <summary>The pixels of the refinement templates (ITU-T T.88, 6.3.5.3, Figures 12 and 13) in the bitmap being coded, without RA1.</summary>
    private static readonly (int X, int Y)[][] D5RefinedTemplate = [[(-1, 0), (0, -1), (1, -1)], [(-1, -1), (0, -1), (1, -1), (-1, 0)]];

    /// <summary>The pixels of the refinement templates in the reference bitmap, without RA2.</summary>
    private static readonly (int X, int Y)[][] D5ReferenceTemplate =
    [
        [(0, -1), (1, -1), (-1, 0), (0, 0), (1, 0), (-1, 1), (0, 1), (1, 1)],
        [(0, -1), (-1, 0), (0, 0), (1, 0), (0, 1), (1, 1)],
    ];

    /// <summary>
    /// An arithmetic coder of the test (ITU-T T.88, Annex E, through the program's MQ encoder) with named context arrays: the integer
    /// coders (Annex A.2, 512 contexts each), IAID (A.3), the generic region (GB) and the refinement (GR).
    /// </summary>
    private sealed class D5Arith
    {
        private readonly MqEncoder _encoder = new();
        private readonly Dictionary<string, byte[]> _contexts = [];

        public byte[] Contexts(string name, int size = 512)
        {
            if (!_contexts.TryGetValue(name, out var contexts)) _contexts[name] = contexts = new byte[size];
            return contexts;
        }

        /// <summary>Starts with a copy of the statistics <paramref name="contexts"/> (ITU-T T.88, E.3.8).</summary>
        public D5Arith Keep(string name, byte[] contexts)
        {
            _contexts[name] = (byte[])contexts.Clone();
            return this;
        }

        /// <summary>An integer, null for OOB.</summary>
        public D5Arith Int(string name, int? value)
        {
            _encoder.EncodeInt(Contexts(name), value);
            return this;
        }

        public D5Arith Id(int codeLength, int id)
        {
            _encoder.EncodeId(Contexts("IAID" + codeLength, 1 << (codeLength + 1)), codeLength, id);
            return this;
        }

        /// <summary>A generic region (ITU-T T.88, 6.2.5) without typical prediction and skip, the AT pixels as pairs (x, y).</summary>
        public D5Arith Generic(D5Bitmap bitmap, int template, int[] at)
        {
            var contexts = Contexts("GB", 1 << 16);
            for (var y = 0; y < bitmap.Height; y++)
                for (var x = 0; x < bitmap.Width; x++)
                {
                    var context = 0;
                    foreach (var (dx, dy) in D5GenericTemplate[template]) context = context << 1 | bitmap[x + dx, y + dy];
                    for (var k = 0; k < at.Length; k += 2) context = context << 1 | bitmap[x + at[k], y + at[k + 1]];
                    _encoder.Encode(contexts, context, bitmap[x, y]);
                }
            return this;
        }

        /// <summary>
        /// A refinement (ITU-T T.88, 6.3.5) of <paramref name="bitmap"/> from <paramref name="reference"/>, the pixel (x, y) over the reference
        /// pixel (x − <paramref name="dx"/>, y − <paramref name="dy"/>), without typical prediction; <paramref name="at"/> holds RA1 and RA2 for template 0.
        /// </summary>
        public D5Arith Refine(D5Bitmap bitmap, D5Bitmap reference, int dx, int dy, int template, int[]? at = null)
        {
            var contexts = Contexts("GR", 1 << 13);
            at ??= [-1, -1, -1, -1];
            for (var y = 0; y < bitmap.Height; y++)
                for (var x = 0; x < bitmap.Width; x++)
                {
                    var context = 0;
                    foreach (var (ox, oy) in D5RefinedTemplate[template]) context = context << 1 | bitmap[x + ox, y + oy];
                    if (template == 0) context = context << 1 | bitmap[x + at[0], y + at[1]];
                    foreach (var (ox, oy) in D5ReferenceTemplate[template]) context = context << 1 | reference[x - dx + ox, y - dy + oy];
                    if (template == 0) context = context << 1 | reference[x - dx + at[2], y - dy + at[3]];
                    _encoder.Encode(contexts, context, bitmap[x, y]);
                }
            return this;
        }

        public byte[] Finish() => _encoder.Finish();
    }

    /// <summary>
    /// An arithmetic symbol dictionary without refinement (ITU-T T.88, 6.5, 7.4.2) with the flags <paramref name="flags"/> (SDTEMPLATE in bits
    /// 10 and 11) and the AT pixels <paramref name="at"/>: a new height class wherever the height changes, every symbol coded as a generic
    /// region; the <paramref name="inputs"/> input symbols not exported, every new one exported.
    /// </summary>
    private static byte[] D5Dictionary(D5Arith coder, int flags, int[] at, int inputs, params D5Bitmap[] symbols)
    {
        var template = flags >> 10 & 3;
        int height = 0, i = 0;
        while (i < symbols.Length)
        {
            var classHeight = symbols[i].Height;
            coder.Int("IADH", classHeight - height);
            height = classHeight;
            var width = 0;
            for (; i < symbols.Length && symbols[i].Height == classHeight; i++)
            {
                coder.Int("IADW", symbols[i].Width - width);
                width = symbols[i].Width;
                coder.Generic(symbols[i], template, at);
            }
            coder.Int("IADW", null);
        }
        coder.Int("IAEX", inputs).Int("IAEX", symbols.Length);
        return [(byte)(flags >> 8), (byte)flags, .. at.Select(v => (byte)(sbyte)v), .. D5U32(symbols.Length), .. D5U32(symbols.Length), .. coder.Finish()];
    }

    /// <summary>An arithmetic symbol dictionary of <paramref name="symbols"/> with template 0 and its nominal AT pixels.</summary>
    private static byte[] D5Dictionary(params D5Bitmap[] symbols) => D5Dictionary(new D5Arith(), 0, D5NominalAt, 0, symbols);

    /// <summary>
    /// An arithmetic text region (ITU-T T.88, 6.4, 7.4.3) of <paramref name="width"/> × <paramref name="height"/> at the top left of the page,
    /// with the flags <paramref name="flags"/> (by default reference corner top left, one strip, no refinement): the symbols placed in one
    /// strip at T 0, each at its S; <paramref name="symbols"/> are those of the dictionaries the region refers to.
    /// </summary>
    private static byte[] D5TextLine(int width, int height, IReadOnlyList<D5Bitmap> symbols, (int Id, int X)[] placed, int flags = 0x0010)
    {
        var coder = new D5Arith();
        var codeLength = D5CodeLength(symbols.Count);
        coder.Int("IADT", 0).Int("IADT", 0);
        long curS = 0;
        for (var k = 0; k < placed.Length; k++)
        {
            var (id, x) = placed[k];
            if (k == 0) coder.Int("IAFS", x);
            else coder.Int("IADS", (int)(x - curS));
            coder.Id(codeLength, id);
            curS = x + symbols[id].Width - 1;
        }
        coder.Int("IADS", null);
        return [.. D5RegionInfo(width, height), (byte)(flags >> 8), (byte)flags, .. D5U32(placed.Length), .. coder.Finish()];
    }

    /// <summary>The page a <see cref="D5TextLine"/> draws, as PDF samples.</summary>
    private static byte[] D5Expected(int width, int height, IReadOnlyList<D5Bitmap> symbols, params (int Id, int X)[] placed)
    {
        var page = new D5Bitmap(width, height);
        foreach (var (id, x) in placed) page.Draw(symbols[id], x, 0);
        return page.PdfBits();
    }

    /// <summary>
    /// An arithmetic immediate generic region (ITU-T T.88, 7.4.6) of <paramref name="bitmap"/> at the top left, template 0 with its nominal AT
    /// pixels, with the data's end marker 0xFF 0xAC.
    /// </summary>
    private static byte[] D5GenericRegion(D5Bitmap bitmap) =>
        [.. D5RegionInfo(bitmap.Width, bitmap.Height), 0x00, .. D5NominalAt.Select(v => (byte)(sbyte)v), .. new D5Arith().Generic(bitmap, 0, D5NominalAt).Finish()];

    /// <summary>
    /// A Huffman symbol dictionary (ITU-T T.88, 7.4.2, tables B.4, B.2 and B.1) of one black symbol of 1 × 1 pixels, stored uncompressed
    /// (BMSIZE 0) and exported, with the flags <paramref name="flags"/>.
    /// </summary>
    private static byte[] D5BlackDot(int flags = 0x0001)
    {
        var head = new D5Bits().Code("0").Code("10").Code("111111").Code("0").Value(0, 4).ToArray();   // HCDH 1, DW 1, OOB, BMSIZE 0
        var exports = new D5Bits().Code("0").Value(0, 4).Code("0").Value(1, 4).ToArray();
        return [(byte)(flags >> 8), (byte)flags, .. D5U32(1), .. D5U32(1), .. head, 0x80, .. exports];
    }

    /// <summary>The AT pixels of each generic template: the nominal ones, and ones moved elsewhere in the part already coded.</summary>
    private static int[] D5At(int template, bool moved) => (template, moved) switch
    {
        (0, false) => D5NominalAt,
        (0, true) => [4, -1, -4, -2, 0, -3, -6, 0],
        (1, false) => [3, -1],
        (1, true) => [-3, -2],
        (2, false) => [2, -1],
        (2, true) => [-4, 0],
        (3, false) => [2, -1],
        _ => [3, -2],
    };

    /// <summary>
    /// ITU-T T.88, 6.5.4, sentences 16–23, and 6.5.8.1, sentences 4–18: a symbol dictionary without refinement codes each symbol as a generic
    /// region of its width and the height of its class, with the template SDTEMPLATE and the AT pixels of the header (four pairs with
    /// template 0, one otherwise), without typical prediction and skip, the statistics shared by all its symbols. Each template, with the
    /// nominal AT pixels and with AT pixels elsewhere, gives the symbols as coded, without a deviation.
    /// </summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    public void D5_SymbolDictionary_GenericSymbolsOfEachTemplate_AsCoded(int template, bool moved)
    {
        D5Bitmap[] symbols = [D5Bitmap.Noise(6, 5, 1), D5Bitmap.Noise(9, 5, 2), D5Bitmap.Noise(4, 7, 3), D5Bitmap.Noise(11, 7, 4)];
        var data = D5Dictionary(new D5Arith(), template << 10, D5At(template, moved), 0, symbols);
        var budget = new Jbig2Budget();
        var dictionary = Jbig2Regions.SymbolDictionary(data, 0, data.Length, [], new Queue<Jbig2Huffman>(), null, budget);
        Assert.Empty(budget.Deviations);
        Assert.Equal(symbols.Length, dictionary.Symbols.Count);
        for (var i = 0; i < symbols.Length; i++) Assert.True(symbols[i].SameAs(dictionary.Symbols[i]), $"symbol {i}");
    }

    /// <summary>
    /// The stream of <see cref="D5_SymbolDictionary_RefinedSymbols_FromKnownSymbolsOnly"/>: page 16 × 4, a dictionary of the input symbol,
    /// a dictionary with refinement (SDREFAGG 1, SDRTEMPLATE 1) whose first new symbol refines symbol <paramref name="firstReference"/> and
    /// whose second refines the first one in a lower height class (HCDH −1, RDX 1), and a text region drawing both new symbols.
    /// </summary>
    private static (byte[] Stream, byte[] Expected) D5RefinedSymbols(int firstReference)
    {
        var input = D5Bitmap.Of("##.", "#.#", ".##");
        var first = D5Bitmap.Of("##.#", "#.##", ".###");
        var second = D5Bitmap.Of("#.##.", ".####");
        var coder = new D5Arith();
        const int codeLength = 2;   // SBSYMCODELEN: one input and two new symbols (ITU-T T.88, 6.5.8.2.3)
        coder.Int("IADH", 3).Int("IADW", 4).Int("IAAI", 1).Id(codeLength, firstReference).Int("IARDX", 0).Int("IARDY", 0)
            .Refine(first, input, 0, 0, 1).Int("IADW", null);
        coder.Int("IADH", -1).Int("IADW", 5).Int("IAAI", 1).Id(codeLength, 1).Int("IARDX", 1).Int("IARDY", 0)
            .Refine(second, first, 1, 0, 1).Int("IADW", null);
        coder.Int("IAEX", 1).Int("IAEX", 2);
        byte[] refining = [0x10, 0x02, .. D5NominalAt.Select(v => (byte)(sbyte)v), .. D5U32(2), .. D5U32(2), .. coder.Finish()];
        D5Bitmap[] drawn = [first, second];
        (int, int)[] placed = [(0, 1), (1, 7)];
        byte[] stream =
        [
            .. D5PageInfo(16, 4), .. D5Segment(1, 0, D5Dictionary(input)), .. D5Segment(2, 0, refining, 1),
            .. D5Segment(3, 6, D5TextLine(16, 4, drawn, placed), 2),
        ];
        return (stream, D5Expected(16, 4, drawn, placed));
    }

    /// <summary>
    /// ITU-T T.88, 6.5.5, sentences 5–7 and 32–33: the height of a class and the width of a symbol change by signed differences, and a refined
    /// symbol of a dictionary with refinement (REFAGGNINST 1) refers to a symbol already known — an input symbol or a new one decoded before
    /// it. Both are drawn as coded; a reference to a symbol still to come is refused as damage, and the page stays without the region.
    /// </summary>
    [Fact]
    public void D5_SymbolDictionary_RefinedSymbols_FromKnownSymbolsOnly()
    {
        var (stream, expected) = D5RefinedSymbols(0);
        var (image, truncated, deviations) = D5Decode(stream, 16, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(expected, image);

        (stream, _) = D5RefinedSymbols(2);
        (image, truncated, _) = D5Decode(stream, 16, 4);
        Assert.True(truncated);
        Assert.All(image, b => Assert.Equal(0xFF, b));
    }

    /// <summary>
    /// The stream of <see cref="D5_SymbolDictionary_HuffmanRefinement_EndsAtItsNamedSize"/>: page 8 × 4, a dictionary of the input symbol, a
    /// Huffman dictionary with refinement (SDHUFF 1, SDREFAGG 1, SDRTEMPLATE 1) of one symbol refining it, its refinement data followed by
    /// <paramref name="padding"/> zero bytes and its size given as their length plus <paramref name="extra"/>, and a text region drawing the
    /// new symbol; the data of the dictionary end where the coding ends.
    /// </summary>
    private static (byte[] Stream, byte[] Expected) D5HuffmanRefinement(int padding, int extra)
    {
        var input = D5Bitmap.Of("##.", "#.#", ".##");
        var refined = D5Bitmap.Of("##.#", "#.##", ".###");
        byte[] data = [.. new D5Arith().Refine(refined, input, 0, 0, 1).Finish(), .. new byte[padding]];
        // ITU-T T.88, Annex B: HCDH 3 (B.4), DW 4 (B.2), REFAGGNINST 1 (B.1), the ID in one bit, RDX 0 and RDY 0 (B.15), BMSIZE (B.1), then byte aligned
        var head = new D5Bits().Code("110").Code("1110").Value(1, 3).Code("0").Value(1, 4).Code("0").Code("0").Code("0")
            .Code("0").Value(data.Length + extra, 4).ToArray();
        var tail = new D5Bits().Code("111111").Code("0").Value(1, 4).Code("0").Value(1, 4).ToArray();   // ITU-T T.88: OOB (B.2), export runs 1 and 1 (B.1)
        byte[] dictionary = [0x10, 0x03, .. D5U32(1), .. D5U32(1), .. head, .. data, .. (extra > 0 ? [] : tail)];
        D5Bitmap[] drawn = [refined];
        (int, int)[] placed = [(0, 2)];
        byte[] stream =
        [
            .. D5PageInfo(8, 4), .. D5Segment(1, 0, D5Dictionary(input)), .. D5Segment(2, 0, dictionary, 1),
            .. D5Segment(3, 6, D5TextLine(8, 4, drawn, placed), 2),
        ];
        return (stream, D5Expected(8, 4, drawn, placed));
    }

    /// <summary>
    /// ITU-T T.88, 6.5.8.2.2, sentence 20: with Huffman coding the refinement of a symbol takes BMSIZE bytes, and the next field follows behind
    /// them. Refinement data of just that size and data shorter than the size named (padded behind their end) give the same symbol and
    /// the fields behind, undamaged — the padding noted (S-A A319); a size beyond the segment is refused as damage, the page without the region.
    /// </summary>
    [Fact]
    public void D5_SymbolDictionary_HuffmanRefinement_EndsAtItsNamedSize()
    {
        var (stream, expected) = D5HuffmanRefinement(0, 0);
        var (image, truncated, deviations) = D5Decode(stream, 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(expected, image);

        (stream, _) = D5HuffmanRefinement(3, 0);
        (image, truncated, deviations) = D5Decode(stream, 8, 4);
        Assert.False(truncated);
        Assert.Equal(["fill"], deviations);
        Assert.Equal(expected, image);

        (stream, _) = D5HuffmanRefinement(0, 5);
        (image, truncated, _) = D5Decode(stream, 8, 4);
        Assert.True(truncated);
        Assert.All(image, b => Assert.Equal(0xFF, b));
    }

    /// <summary>
    /// ITU-T T.88, 6.8.4, sentences 1–3: a colour palette segment (type 54) only matters for regions with the colour extension, which PDF does
    /// not allow (ISO 32000-2, 7.4.7). One before a bilevel generic region is passed over: the page is the same as without it, undamaged, the
    /// segment noted (S-A A319).
    /// </summary>
    [Fact]
    public void D5_ColourPaletteSegment_BeforeABilevelRegion_IsPassedOver()
    {
        var bitmap = D5Bitmap.Noise(16, 8, 7);
        // the header of ITU-T T.88, 7.4.16.1 (flags, CPNCOMP 3, CPCOMPLEN 1, CPNVALS 2), then two colour values of three one-byte components each
        byte[] palette = [0x00, 3, 1, .. D5U32(2), 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF];
        var (plain, plainTruncated, _) = D5Decode([.. D5PageInfo(16, 8), .. D5Segment(1, 38, D5GenericRegion(bitmap))], 16, 8);
        Assert.False(plainTruncated);
        Assert.Equal(bitmap.PdfBits(), plain);

        var (image, truncated, deviations) =
            D5Decode([.. D5PageInfo(16, 8), .. D5Segment(1, 54, palette), .. D5Segment(2, 38, D5GenericRegion(bitmap))], 16, 8);
        Assert.False(truncated);
        Assert.Equal(["palette"], deviations);
        Assert.Equal(plain, image);
    }
}
