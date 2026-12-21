using System.Globalization;
using PdfKnead.Core.Pdf.Filters.Jbig2;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package d (ITU-T T.88 (08/2018); ISO 32000-2, 7.4.7): the gaps the second reading of the package found in the tests —
/// the adaptive template pixels of generic regions, symbol dictionaries and refinements (6.2.5.4, 6.3.5.3, 7.4.2.1.2, 7.4.2.1.3, 7.4.6.3,
/// 7.4.7.3), typical prediction of generic regions and of refinements with the contexts of Figures 8 to 11, 14 and 15 (6.2.5.7, 6.3.5.5,
/// 6.3.5.6), the edge rule of refinements (6.3.5.2), the immediate lossless refinement region (7.4.7), an out-of-band value where none may
/// stand (A.1) and the codes of the standard Huffman tables (B.5). The streams are coded by a coder of this part in a context order of its own
/// (6.2.5.7 and 6.3.5.6 leave the order free); the template shapes and the contexts of SLTP are read from the figures as printed.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers: the templates as the figures show them

    /// <summary>
    /// The contexts of SLTP of the generic templates 0 to 3 (ITU-T T.88, 6.2.5.7, Figures 8 to 11), row by row: the row, the x of its first cell
    /// and the values from left to right. The cells are those of the templates of Figures 3(a), 4, 5 and 6 with the AT pixels at their nominal
    /// places (the NOTE under 6.2.5.7).
    /// </summary>
    private static readonly (int Y, int Left, string Values)[][] Dv4SltpFigures =
    [
        [(-2, -2, "10011"), (-1, -3, "0110010"), (0, -4, "0101")],
        [(-2, -1, "0011"), (-1, -2, "110010"), (0, -3, "101")],
        [(-2, -1, "001"), (-1, -2, "11001"), (0, -2, "01")],
        [(-1, -3, "011001"), (0, -4, "0101")],
    ];

    /// <summary>The nominal places of the AT pixels of the generic templates 0 to 3 as pairs (x, y) (ITU-T T.88, 6.2.5.4, Table 5).</summary>
    private static readonly int[][] Dv4NominalAt = [[3, -1, -3, -1, 2, -2, -2, -2], [3, -1], [2, -1], [2, -1]];

    /// <summary>The fixed pixels of each generic template: the cells of its figure without the nominal places of its AT pixels.</summary>
    private static readonly (int X, int Y)[][] Dv4Fixed = [.. Enumerable.Range(0, 4).Select(Dv4FixedOf)];

    private static (int X, int Y)[] Dv4FixedOf(int template)
    {
        var at = Dv4NominalAt[template];
        var cells = new List<(int X, int Y)>();
        foreach (var (row, left, values) in Dv4SltpFigures[template])
            for (var i = 0; i < values.Length; i++)
            {
                var isAt = false;
                for (var k = 0; k < at.Length; k += 2) isAt |= at[k] == left + i && at[k + 1] == row;
                if (!isAt) cells.Add((left + i, row));
            }
        return [.. cells];
    }

    /// <summary>The value of the cell (x, y) in the figure of <paramref name="template"/>; 0 where the figure has no cell.</summary>
    private static int Dv4FigureValue(int template, int x, int y)
    {
        foreach (var (row, left, values) in Dv4SltpFigures[template])
            if (row == y && x >= left && x < left + values.Length) return values[x - left] - '0';
        return 0;
    }

    /// <summary>
    /// The context of a generic template in the order of this part: the fixed pixels, then the AT pixels <paramref name="at"/> in their order
    /// (ITU-T T.88, 6.2.5.7, sentence 25: any order, consistent and independent of where the AT pixels lie).
    /// </summary>
    private static int Dv4GenericContext(int template, int[] at, Func<int, int, int> pixel)
    {
        var context = 0;
        foreach (var (x, y) in Dv4Fixed[template]) context = context << 1 | pixel(x, y);
        for (var k = 0; k < at.Length; k += 2) context = context << 1 | pixel(at[k], at[k + 1]);
        return context;
    }

    /// <summary>
    /// The context of SLTP of a generic template (ITU-T T.88, 6.2.5.7, sentences 7–12 and 30–33): the values of its figure, the AT pixels with the
    /// values of their nominal places wherever they lie (sentences 15–17).
    /// </summary>
    private static int Dv4GenericSltp(int template) =>
        Dv4GenericContext(template, Dv4NominalAt[template], (x, y) => Dv4FigureValue(template, x, y));

    /// <summary>
    /// The refinement templates (ITU-T T.88, 6.3.5.3, Figures 12 and 13) without the AT pixels: the pixels of the bitmap being decoded (left
    /// group) and those of the reference (right group), each relative to the circle.
    /// </summary>
    private static readonly (int X, int Y)[][] Dv4RefinedGroup = [[(0, -1), (1, -1), (-1, 0)], [(-1, -1), (0, -1), (1, -1), (-1, 0)]];

    private static readonly (int X, int Y)[][] Dv4ReferenceGroup =
    [
        [(0, -1), (1, -1), (-1, 0), (0, 0), (1, 0), (-1, 1), (0, 1), (1, 1)],
        [(0, -1), (-1, 0), (0, 0), (1, 0), (0, 1), (1, 1)],
    ];

    /// <summary>The nominal places of RA1 and RA2 (ITU-T T.88, 6.3.5.3, Figure 12).</summary>
    private static readonly int[] Dv4NominalRefineAt = [-1, -1, -1, -1];

    /// <summary>
    /// The context of a refinement template in the order of this part: the left group, RA1 (template 0), the right group, RA2 (template 0)
    /// (ITU-T T.88, 6.3.5.3, sentence 23; 6.3.5.6, sentence 16).
    /// </summary>
    private static int Dv4RefineContext(int template, int[] at, Func<int, int, int> refined, Func<int, int, int> reference)
    {
        var context = 0;
        foreach (var (x, y) in Dv4RefinedGroup[template]) context = context << 1 | refined(x, y);
        if (template == 0) context = context << 1 | refined(at[0], at[1]);
        foreach (var (x, y) in Dv4ReferenceGroup[template]) context = context << 1 | reference(x, y);
        if (template == 0) context = context << 1 | reference(at[2], at[3]);
        return context;
    }

    /// <summary>
    /// The context of SLTP of a refinement (ITU-T T.88, 6.3.5.6, sentences 6–9, Figures 14 and 15): every pixel of the left group 0, in the right
    /// group the circle 1 and the others 0, RA1 and RA2 at their nominal places (0 in Figure 14). With <paramref name="centre"/> 0 the context
    /// of a neighbourhood that is all white.
    /// </summary>
    private static int Dv4RefineSltp(int template, int centre = 1) =>
        Dv4RefineContext(template, Dv4NominalRefineAt, (_, _) => 0, (x, y) => x == 0 && y == 0 ? centre : 0);

    /// <summary>
    /// TPGRVAL where the 3 × 3 pixels of <paramref name="reference"/> centred at (x, y) are all alike (ITU-T T.88, 6.3.5.6, step 3 d i, Figure 16),
    /// else null; a pixel outside the reference is 0 (6.3.5.2, sentence 7).
    /// </summary>
    private static int? Dv4Predicted(D5Bitmap reference, int x, int y)
    {
        var value = reference[x, y];
        for (var j = -1; j <= 1; j++)
            for (var i = -1; i <= 1; i++)
                if (reference[x + i, y + j] != value) return null;
        return value;
    }

    /// <summary>
    /// The coder of this part: the MQ encoder of the program (ITU-T T.88, E.2) with named context arrays, the integer coders (A.2), IAID (A.3), the
    /// generic region procedure with typical prediction (6.2.5.7) and the refinement procedure with typical prediction (6.3.5.6), each in the
    /// context order of this part. A pixel not yet coded reads as 0, as one outside the bitmap does (6.2.5.2, 6.3.5.2).
    /// </summary>
    private sealed class Dv4Coder
    {
        private readonly MqEncoder _encoder = new();
        private readonly Dictionary<string, byte[]> _contexts = [];

        private byte[] Contexts(string name, int size = 512)
        {
            if (!_contexts.TryGetValue(name, out var contexts)) _contexts[name] = contexts = new byte[size];
            return contexts;
        }

        /// <summary>An integer with the procedure <paramref name="name"/> (ITU-T T.88, A.2); null codes OOB.</summary>
        public Dv4Coder Int(string name, int? value)
        {
            _encoder.EncodeInt(Contexts(name), value);
            return this;
        }

        /// <summary>A symbol ID of <paramref name="codeLength"/> bits (ITU-T T.88, A.3).</summary>
        public Dv4Coder Id(int codeLength, int id)
        {
            _encoder.EncodeId(Contexts("IAID" + codeLength, 1 << (codeLength + 1)), codeLength, id);
            return this;
        }

        /// <summary>
        /// A generic region (ITU-T T.88, 6.2.5) of <paramref name="image"/>. With TPGDON a row equal to the one above — the first: all 0 — is
        /// typical and coded by SLTP alone (6.2.5.7, step 3 b, c), SLTP in the context <paramref name="sltp"/>, by default that of the figure.
        /// </summary>
        public Dv4Coder Generic(D5Bitmap image, int template, int[] at, bool tpgdon = false, int? sltp = null)
        {
            var gb = Contexts("GB", 1 << 16);
            var coded = new D5Bitmap(image.Width, image.Height);
            var ltp = false;
            for (var y = 0; y < image.Height; y++)
            {
                if (tpgdon)
                {
                    var row = y;
                    var typical = Enumerable.Range(0, image.Width).All(x => image[x, row] == image[x, row - 1]);
                    _encoder.Encode(gb, sltp ?? Dv4GenericSltp(template), typical != ltp ? 1 : 0);
                    ltp = typical;
                    if (typical)
                    {
                        for (var x = 0; x < image.Width; x++) coded[x, y] = coded[x, y - 1];
                        continue;
                    }
                }
                for (var x = 0; x < image.Width; x++)
                {
                    int cx = x, cy = y;
                    _encoder.Encode(gb, Dv4GenericContext(template, at, (dx, dy) => coded[cx + dx, cy + dy]), image[x, y]);
                    coded[x, y] = image[x, y];
                }
            }
            return this;
        }

        /// <summary>
        /// A refinement (ITU-T T.88, 6.3.5) of <paramref name="target"/> against <paramref name="reference"/> shifted by (dx, dy). With
        /// <paramref name="typical"/> TPGRON is 1: before each row SLTP in the context <paramref name="sltp"/> (by default that of Figures 14 and
        /// 15), and in a typical row each typically predictable pixel is left to its prediction (6.3.5.6, step 3 d).
        /// </summary>
        public Dv4Coder Refine(D5Bitmap target, D5Bitmap reference, int dx, int dy, int template, int[] at, bool[]? typical = null, int? sltp = null)
        {
            var gr = Contexts("GR", 1 << 13);
            var coded = new D5Bitmap(target.Width, target.Height);
            var ltp = false;
            for (var y = 0; y < target.Height; y++)
            {
                if (typical is not null)
                {
                    _encoder.Encode(gr, sltp ?? Dv4RefineSltp(template), typical[y] != ltp ? 1 : 0);
                    ltp = typical[y];
                }
                for (var x = 0; x < target.Width; x++)
                {
                    int rx = x - dx, ry = y - dy, cx = x, cy = y;
                    if (ltp && Dv4Predicted(reference, rx, ry) is { } predicted)
                    {
                        Assert.Equal(predicted, target[x, y]);   // the test marks a row typical only where its predictable pixels hold
                        coded[x, y] = predicted;
                        continue;
                    }
                    var context = Dv4RefineContext(template, at, (ox, oy) => coded[cx + ox, cy + oy], (ox, oy) => reference[rx + ox, ry + oy]);
                    _encoder.Encode(gr, context, target[x, y]);
                    coded[x, y] = target[x, y];
                }
            }
            return this;
        }

        /// <summary>The coded bytes, ended with the marker 0xFF 0xAC (ITU-T T.88, E.2.9).</summary>
        public byte[] Finish() => _encoder.Finish();
    }

    // ------------------------------------------------------------ helpers: bitmaps and segments

    /// <summary>A bitmap of the tests whose pixel (x, y) is <paramref name="pixel"/>(x, y).</summary>
    private static D5Bitmap Dv4Bitmap(int width, int height, Func<int, int, int> pixel)
    {
        var bitmap = new D5Bitmap(width, height);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++) bitmap[x, y] = pixel(x, y);
        return bitmap;
    }

    /// <summary>The rows of PDF image samples (0 is black) in „X“ (black) and „.“: a failed comparison shows the picture.</summary>
    private static string Dv4Picture(byte[] samples, int width)
    {
        var rowBytes = (width + 7) / 8;
        return string.Join('\n', Enumerable.Range(0, samples.Length / rowBytes).Select(y =>
            string.Concat(Enumerable.Range(0, width).Select(x => (samples[y * rowBytes + x / 8] >> (7 - x % 8) & 1) == 0 ? 'X' : '.'))));
    }

    /// <summary>The AT field of a generic region or symbol dictionary (ITU-T T.88, 7.4.6.3, 7.4.2.1.2): one signed byte per coordinate.</summary>
    private static byte[] Dv4AtBytes(int[] at) => [.. at.Select(v => (byte)(sbyte)v)];

    /// <summary>
    /// A generic region segment (ITU-T T.88, 7.4.6), arithmetic, of <paramref name="image"/> at (x, y) with the external combination operator
    /// <paramref name="op"/>; its AT field holds <paramref name="at"/>. With <paramref name="unknownLength"/> the segment gives the length
    /// 0xFFFFFFFF and its data end with the marker of the coder and the row count (7.2.7).
    /// </summary>
    private static byte[] Dv4GenericRegion(int number, int type, D5Bitmap image, int template, int[] at, bool tpgdon = false, int x = 0, int y = 0,
        byte op = 0, int? sltp = null, bool unknownLength = false)
    {
        var coded = new Dv4Coder().Generic(image, template, at, tpgdon, sltp).Finish();
        byte[] data = [.. D5RegionInfo(image.Width, image.Height, x, y, op), (byte)(template << 1 | (tpgdon ? 8 : 0)), .. Dv4AtBytes(at), .. coded];
        return unknownLength
            ? [0, 0, 0, (byte)number, (byte)type, 0, 1, 0xFF, 0xFF, 0xFF, 0xFF, .. data, .. D5U32(image.Height)]
            : D5Segment(number, type, data);
    }

    /// <summary>
    /// A generic refinement region segment (ITU-T T.88, 7.4.7) of <paramref name="target"/> against <paramref name="reference"/> at (x, y) with
    /// the operator <paramref name="op"/>: GRTEMPLATE <paramref name="template"/>, TPGRON 1 where <paramref name="typical"/> is given. The data
    /// are coded with the AT pixels <paramref name="at"/>; the AT field holds <paramref name="written"/> where that is given.
    /// </summary>
    private static byte[] Dv4Refinement(int number, D5Bitmap target, D5Bitmap reference, int template, int[] at, bool[]? typical, int x = 0,
        int y = 0, byte op = 0, byte[]? referred = null, int type = 42, int? sltp = null, int[]? written = null)
    {
        var coded = new Dv4Coder().Refine(target, reference, 0, 0, template, at, typical, sltp).Finish();
        byte[] atField = template == 0 ? Dv4AtBytes(written ?? at) : [];
        byte[] data = [.. D5RegionInfo(target.Width, target.Height, x, y, op), (byte)(template | (typical is null ? 0 : 2)), .. atField, .. coded];
        return D5Segment(number, type, data, referred ?? []);
    }

    /// <summary>
    /// A bitmap refined from <paramref name="reference"/> for a refinement with TPGRON: in a row marked typical each typically predictable pixel
    /// has its predicted value (ITU-T T.88, 6.3.5.6, step 3 d) and the other pixels differ from their reference pixel here and there; in the
    /// other rows any pixel may differ.
    /// </summary>
    private static D5Bitmap Dv4Refined(D5Bitmap reference, bool[] typical, uint seed)
    {
        var a = D5Bitmap.Noise(reference.Width, reference.Height, seed);
        var b = D5Bitmap.Noise(reference.Width, reference.Height, seed + 100);
        return Dv4Bitmap(reference.Width, reference.Height, (x, y) =>
            typical[y] && Dv4Predicted(reference, x, y) is { } predicted ? predicted : reference[x, y] ^ (a[x, y] & b[x, y]));
    }

    /// <summary>An intermediate generic region (type 36) of <paramref name="reference"/> at the top left and a refinement (type 42) of it.</summary>
    private static byte[] Dv4RefinedIntermediate(D5Bitmap target, D5Bitmap reference, int template, int[] at, bool[]? typical, int? sltp = null,
        int[]? written = null) =>
    [
        .. D5PageInfo(target.Width, target.Height, 0x22), .. Dv4GenericRegion(1, 36, reference, 0, Dv4NominalAt[0]),
        .. Dv4Refinement(2, target, reference, template, at, typical, referred: [1], sltp: sltp, written: written),
    ];

    // ------------------------------------------------------------ ITU-T T.88, 6.2.5.4 and 7.4.6.3: the AT pixels of generic regions

    /// <summary>
    /// ITU-T T.88, 6.2.5.4, sentences 5 and 6, Figure 7: an AT pixel lies in the part already decoded, never on the current pixel. A generic region
    /// with template 0 whose A1 lies on the current pixel or two to its right, the other AT pixels at their nominal places, coded with those pixels
    /// read as 0: as S-A A318 sets, the pixels not yet decoded are read as 0 — the image as coded — and the image is reported as damaged („at“).
    /// </summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 0)]
    public void Dv4_GenericTemplate0_FirstAtPixelOnOrRightOfTheCurrentPixel_ReadAsZeroAndReported(int x, int y)
    {
        var image = D5Bitmap.Noise(24, 12, 41);
        byte[] data = [.. D5PageInfo(24, 12), .. Dv4GenericRegion(1, 38, image, 0, [x, y, -3, -1, 2, -2, -2, -2])];
        var (decoded, truncated, deviations) = D5Decode(data, 24, 12);
        Assert.Equal(Dv4Picture(image.PdfBits(), 24), Dv4Picture(decoded, 24));
        Assert.True(truncated);
        Assert.Equal(["at"], deviations);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.6.3, sentences 33–38: with GBTEMPLATE 1, 2 or 3 the AT field is two bytes, GBATX1 and GBATY1, behind the flags. A generic
    /// region of each template with an AT pixel of its own — known length; unknown length, where the end is searched behind the two bytes (7.2.7),
    /// also with data so short that a search starting further on would miss it — is decoded as coded, without a deviation.
    /// </summary>
    [Theory]
    [InlineData(1, -2, -2, false, false)]
    [InlineData(1, -2, -2, true, false)]
    [InlineData(1, -2, -2, true, true)]
    [InlineData(2, -3, 0, false, false)]
    [InlineData(2, -3, 0, true, false)]
    [InlineData(2, -3, 0, true, true)]
    [InlineData(3, 3, -1, false, false)]
    [InlineData(3, 3, -1, true, false)]
    [InlineData(3, 3, -1, true, true)]
    public void Dv4_GenericRegionTemplates1To3_AtPixelFromTheTwoBytesBehindTheFlags(int template, int x, int y, bool unknownLength, bool sparse)
    {
        var image = sparse ? Dv4Bitmap(20, 10, (i, j) => i == 7 && j == 4 ? 1 : 0) : D5Bitmap.Noise(20, 10, (uint)(29 + template));
        // the end marker lies within six bytes behind the AT field: a search that began eight bytes behind the flags would not find it
        if (sparse) Assert.True(new Dv4Coder().Generic(image, template, [x, y]).Finish().Length < 8);
        var data = Dv4GenericRegion(1, 38, image, template, [x, y], unknownLength: unknownLength);
        var (decoded, truncated, deviations) = D5Decode([.. D5PageInfo(20, 10), .. data], 20, 10);
        Assert.Equal(Dv4Picture(image.PdfBits(), 20), Dv4Picture(decoded, 20));
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.6.3, sentence 39 (with Figure 7): the AT coordinates are signed. A generic region of each template with an AT pixel to the
    /// left and above — (−3, −1), which with template 3 lies on a fixed pixel (6.2.5.4, sentence 29), and (−6, −2) — is decoded as coded, without
    /// a deviation.
    /// </summary>
    [Theory]
    [InlineData(1, -3, -1)]
    [InlineData(2, -3, -1)]
    [InlineData(3, -3, -1)]
    [InlineData(1, -6, -2)]
    [InlineData(2, -6, -2)]
    [InlineData(3, -6, -2)]
    public void Dv4_GenericRegionTemplates1To3_AtPixelWithNegativeCoordinates(int template, int x, int y)
    {
        var image = D5Bitmap.Noise(20, 10, (uint)(31 + template));
        var (decoded, truncated, deviations) = D5Decode([.. D5PageInfo(20, 10), .. Dv4GenericRegion(1, 38, image, template, [x, y])], 20, 10);
        Assert.Equal(Dv4Picture(image.PdfBits(), 20), Dv4Picture(decoded, 20));
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.6.3, sentence 39 (with 6.2.5.4, sentences 5 and 6 and Figure 7): an AT pixel of GBTEMPLATE 1, 2 or 3 on the current pixel or
    /// to its right in the same row, coded with those pixels read as 0: as S-A A318 sets, they are read as 0 — the image as coded — and the image is
    /// reported as damaged („at“).
    /// </summary>
    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(2, 1, 0)]
    [InlineData(3, 4, 0)]
    [InlineData(1, 3, 0)]
    public void Dv4_GenericRegionTemplates1To3_AtPixelOnOrRightOfTheCurrentPixel_ReadAsZeroAndReported(int template, int x, int y)
    {
        var image = D5Bitmap.Noise(20, 10, (uint)(37 + template));
        var (decoded, truncated, deviations) = D5Decode([.. D5PageInfo(20, 10), .. Dv4GenericRegion(1, 38, image, template, [x, y])], 20, 10);
        Assert.Equal(Dv4Picture(image.PdfBits(), 20), Dv4Picture(decoded, 20));
        Assert.True(truncated);
        Assert.Equal(["at"], deviations);
    }

    // ------------------------------------------------------------ ITU-T T.88, 6.2.5.7: TPGDON

    /// <summary>
    /// The AT pixels of the TPGDON tests: nominal, moved off the template, or moved onto a fixed pixel of other value in the figure.
    /// </summary>
    private static int[] Dv4TpgdonAt(int template, string placement) => (template, placement) switch
    {
        (_, "nominal") => Dv4NominalAt[template],
        (0, "moved") => [-4, -1, 4, -2, -5, 0, 3, -2],
        (0, _) => [3, -1, -3, -1, 0, -1, -2, -2],
        (1, "moved") => [-3, -2],
        (1, _) => [-1, -1],
        (2, "moved") => [-4, 0],
        (2, _) => [0, -1],
        (3, "moved") => [3, -2],
        _ => [1, -1],
    };

    /// <summary>
    /// An image of 40 × 24 for TPGDON: rows all 0, copies of the row above and rows of noise; in five rows the neighbourhood of three pixels is
    /// set to the figure of the template — its fixed pixels to the values of the figure, the AT pixels <paramref name="at"/> off the fixed ones to
    /// the values of their nominal places —, so that those pixels are coded in the context of SLTP (with an AT pixel on a fixed pixel: in the
    /// context SLTP would have if the AT pixel took the value there).
    /// </summary>
    private static D5Bitmap Dv4TpgdonImage(int template, int[] at)
    {
        const string kinds = "ZCNNSCCNNSCNNSCNNSCCNNSN";   // Z all 0, C copy of the row above, N noise, S noise with three neighbourhoods set
        var noise = D5Bitmap.Noise(40, kinds.Length, (uint)(7 + template));
        var image = new D5Bitmap(40, kinds.Length);
        var nominal = Dv4NominalAt[template];
        for (var y = 0; y < kinds.Length; y++)
        {
            for (var x = 0; x < 40; x++) image[x, y] = kinds[y] switch { 'Z' => 0, 'C' => image[x, y - 1], _ => noise[x, y] };
            if (kinds[y] != 'S') continue;
            foreach (var x0 in new[] { 6, 18, 30 })
            {
                foreach (var (fx, fy) in Dv4Fixed[template]) image[x0 + fx, y + fy] = Dv4FigureValue(template, fx, fy);
                for (var k = 0; k < at.Length; k += 2)
                    if (!Dv4Fixed[template].Contains((at[k], at[k + 1])))
                        image[x0 + at[k], y + at[k + 1]] = Dv4FigureValue(template, nominal[k], nominal[k + 1]);
            }
        }
        return image;
    }

    /// <summary>
    /// ITU-T T.88, 6.2.5.7, sentences 7–14, 18 and 30–33 (Figures 8 to 11), with sentences 15–17 and 6.2.5.4, sentence 29: with TPGDON 1 a bit SLTP
    /// comes before each row, in the context of the figure of the template — the AT pixels with the values of their nominal places wherever they lie
    /// —, and a typical row (LTP 1) repeats the row above, the first an empty row. Generic regions of each template with the AT pixels nominal,
    /// moved, and moved onto a fixed pixel, with typical and other rows and pixels coded in the same context as SLTP, are decoded as coded, without a
    /// deviation; the same images with SLTP coded in another context are not.
    /// </summary>
    [Theory]
    [InlineData(0, "nominal")]
    [InlineData(0, "moved")]
    [InlineData(0, "overlap")]
    [InlineData(1, "nominal")]
    [InlineData(1, "moved")]
    [InlineData(1, "overlap")]
    [InlineData(2, "nominal")]
    [InlineData(2, "moved")]
    [InlineData(2, "overlap")]
    [InlineData(3, "nominal")]
    [InlineData(3, "moved")]
    [InlineData(3, "overlap")]
    public void Dv4_GenericRegionWithTpgdon_EachTemplate_SltpInTheContextOfItsFigure(int template, string placement)
    {
        var at = Dv4TpgdonAt(template, placement);
        var image = Dv4TpgdonImage(template, at);
        var expected = Dv4Picture(image.PdfBits(), 40);
        byte[] Stream(int? sltp) => [.. D5PageInfo(40, 24), .. Dv4GenericRegion(1, 38, image, template, at, tpgdon: true, sltp: sltp)];
        var (decoded, truncated, deviations) = D5Decode(Stream(null), 40, 24);
        Assert.Equal(expected, Dv4Picture(decoded, 40));
        Assert.False(truncated);
        Assert.Empty(deviations);

        // another context: the figure read at the places the AT pixels have, or — where that is the same — with the pixel left of the circle turned
        var other = Dv4GenericContext(template, at, (x, y) => Dv4FigureValue(template, x, y));
        if (other == Dv4GenericSltp(template))
            other = Dv4GenericContext(template, Dv4NominalAt[template], (x, y) => Dv4FigureValue(template, x, y) ^ (x == -1 && y == 0 ? 1 : 0));
        Assert.NotEqual(expected, Dv4Picture(D5Decode(Stream(other), 40, 24).Image, 40));
    }

    // ------------------------------------------------------------ ITU-T T.88, 6.3.5.5, 6.3.5.6 and 7.4.7.2: TPGRON

    /// <summary>
    /// ITU-T T.88, 6.3.5.5, sentences 2–4, 6.3.5.6 and 7.4.7.2, sentences 8 and 9: with TPGRON 1 a bit before each row tells whether it is
    /// typical (LTP ← LTP XOR SLTP); in a typical row a pixel whose 3 × 3 reference pixels are alike takes their value, the others are decoded. A
    /// refinement of 16 × 10 — rows other, other, typical, typical, other, typical, other, typical, typical, other, so that LTP turns again and
    /// again; the reference with areas of 1, of 0 and of noise — with each template, of the page (type 42 without a reference, the part of the
    /// page as reference, black around it, which is outside the reference and so 0, 6.3.5.2 and 7.4.7.4; the page lets regions name their
    /// operator, 7.4.8.5) and of an intermediate region, is drawn as coded, without a deviation.
    /// </summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(0, false)]
    public void Dv4_RefinementWithTpgron_TypicalRowsInTurn_AsCoded(int template, bool ofThePage)
    {
        const int pw = 24, ph = 14, rx = 4, ry = 2, rw = 16, rh = 10;
        var noise = D5Bitmap.Noise(rw, rh, 3);
        var reference = Dv4Bitmap(rw, rh, (x, y) => x < 4 ? (y < 6 ? 1 : 0) : x < 8 ? 0 : noise[x, y]);
        bool[] typical = [false, false, true, true, false, true, false, true, true, false];
        var target = Dv4Refined(reference, typical, 11);
        bool Inside(int x, int y) => x >= rx && y >= ry && x < rx + rw && y < ry + rh;
        var page = Dv4Bitmap(pw, ph, (x, y) => !Inside(x, y) ? 1 : ofThePage ? reference[x - rx, y - ry] : 0);
        byte[] data = ofThePage
            ? [.. D5PageInfo(pw, ph, 0x42), .. Dv4GenericRegion(1, 38, page, 0, Dv4NominalAt[0]),
               .. Dv4Refinement(2, target, reference, template, Dv4NominalRefineAt, typical, rx, ry, op: 4)]
            : [.. D5PageInfo(pw, ph, 0x22), .. Dv4GenericRegion(1, 38, page, 0, Dv4NominalAt[0]),
               .. Dv4GenericRegion(2, 36, reference, 0, Dv4NominalAt[0], x: rx, y: ry),
               .. Dv4Refinement(3, target, reference, template, Dv4NominalRefineAt, typical, rx, ry, referred: [2])];
        var expected = Dv4Bitmap(pw, ph, (x, y) => Inside(x, y) ? target[x - rx, y - ry] : 1);
        var (decoded, truncated, deviations) = D5Decode(data, pw, ph);
        Assert.Equal(Dv4Picture(expected.PdfBits(), pw), Dv4Picture(decoded, pw));
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    /// <summary>
    /// ITU-T T.88, 6.3.5.6, sentences 1–18, and 7.4.7.3, sentences 2–10: GRTEMPLATE 0 with RA1 at (−3, −2) — in the field of Figure 7 — and RA2
    /// at (2, 1) on the reference, the four bytes GRATX1, GRATY1, GRATX2, GRATY2 behind the flags, TPGRON 1 with typical and other rows: drawn as
    /// coded, without a deviation. The same data with any one of the four bytes changed, or with the bytes of each pair swapped, give another
    /// bitmap.
    /// </summary>
    [Fact]
    public void Dv4_RefinementWithTpgronAndMovedAtPixels_EachCoordinateFromItsByte()
    {
        const int w = 24, h = 12;
        int[] at = [-3, -2, 2, 1];
        var noise = D5Bitmap.Noise(w, h, 5);
        var reference = Dv4Bitmap(w, h, (x, y) => x < 6 ? (y < 6 ? 1 : 0) : noise[x, y]);
        bool[] typical = [false, true, true, false, true, false, false, true, false, true, true, false];
        var target = Dv4Refined(reference, typical, 13);
        var expected = Dv4Picture(target.PdfBits(), w);
        var (decoded, truncated, deviations) = D5Decode(Dv4RefinedIntermediate(target, reference, 0, at, typical), w, h);
        Assert.Equal(expected, Dv4Picture(decoded, w));
        Assert.False(truncated);
        Assert.Empty(deviations);
        foreach (int[] written in new[] { new[] { -4, -2, 2, 1 }, [-3, -1, 2, 1], [-3, -2, 3, 1], [-3, -2, 2, 2], [-2, -3, 1, 2] })
        {
            var changed = D5Decode(Dv4RefinedIntermediate(target, reference, 0, at, typical, written: written), w, h);
            Assert.NotEqual(expected, Dv4Picture(changed.Image, w));
        }
    }

    /// <summary>
    /// ITU-T T.88, 6.3.5.6, sentences 20–27 (step 3 d): in a typical row a pixel whose 3 × 3 reference pixels are all 1 or all 0 takes that value
    /// without being decoded; one whose reference pixels are mixed is decoded, and may differ from its reference pixel. A refinement with each
    /// template, every row typical, with pixels of each kind — the mixed ones partly unlike their reference pixel — is drawn as coded, without a
    /// deviation.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Dv4_RefinementWithTpgron_TypicalRows_UniformPixelsPredictedMixedOnesCoded(int template)
    {
        const int w = 16, h = 12;
        var noise = D5Bitmap.Noise(w, h, 9);
        var reference = Dv4Bitmap(w, h, (x, y) => x < 6 ? (y < 7 ? 1 : 0) : x < 11 ? 0 : noise[x, y]);
        var typical = Enumerable.Repeat(true, h).ToArray();
        var target = Dv4Refined(reference, typical, 15);
        var kinds = Enumerable.Range(0, w * h)
            .Select(i => (Dv4Predicted(reference, i % w, i / w), target[i % w, i / w] != reference[i % w, i / w])).ToList();
        Assert.Contains((1, false), kinds);
        Assert.Contains((0, false), kinds);
        Assert.Contains((null, true), kinds);
        Assert.Contains((null, false), kinds);
        var (decoded, truncated, deviations) = D5Decode(Dv4RefinedIntermediate(target, reference, template, Dv4NominalRefineAt, typical), w, h);
        Assert.Equal(Dv4Picture(target.PdfBits(), w), Dv4Picture(decoded, w));
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    /// <summary>
    /// ITU-T T.88, 6.3.5.6, sentences 6–11 and 20–27 (Figures 14 and 15): the bit before a row is decoded in the
    /// context in which the template sees nothing but a 1 at the reference pixel of the current place — the context of a pixel over a lone black
    /// reference pixel. A refinement with each template whose reference holds lone black pixels every second row and column, the rows typical
    /// and other by turns, the pixels over them 1 or 0: drawn as coded, without a deviation; the same bitmap with the bit before each row coded
    /// in the context of a white neighbourhood is not.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Dv4_RefinementWithTpgron_PixelsInTheContextOfSltp_SharedStatistics(int template)
    {
        const int w = 20, h = 16;
        var reference = Dv4Bitmap(w, h, (x, y) => x < 14 && x % 2 == 0 && y % 2 == 0 ? 1 : 0);
        var target = Dv4Bitmap(w, h, (x, y) => reference[x, y] == 1 && (x / 2 + y / 2) % 3 != 0 ? 1 : 0);
        var typical = Enumerable.Range(0, h).Select(y => y % 2 == 0).ToArray();
        var expected = Dv4Picture(target.PdfBits(), w);
        var (decoded, truncated, deviations) = D5Decode(Dv4RefinedIntermediate(target, reference, template, Dv4NominalRefineAt, typical), w, h);
        Assert.Equal(expected, Dv4Picture(decoded, w));
        Assert.False(truncated);
        Assert.Empty(deviations);
        var other = D5Decode(Dv4RefinedIntermediate(target, reference, template, Dv4NominalRefineAt, typical, Dv4RefineSltp(template, 0)), w, h);
        Assert.NotEqual(expected, Dv4Picture(other.Image, w));
    }

    /// <summary>
    /// ITU-T T.88, 6.3.5.2, sentences 6 and 7: pixels outside the reference bitmap are 0. In typical rows the pixels of the first and last column
    /// and row, whose 3 × 3 reference pixels reach beyond the reference: with a reference that is 1 inside (but for a small square of 0 in the
    /// middle) they are mixed and decoded, as coded partly 0; with one that is 0 inside (but for a square of 1) they are alike and take 0. A
    /// refinement with each template is drawn as coded, without a deviation.
    /// </summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(1, 0)]
    public void Dv4_RefinementWithTpgron_EdgePixels_OutsideTheReferenceIsZero(int template, int inside)
    {
        const int w = 10, h = 8;
        var reference = Dv4Bitmap(w, h, (x, y) => x is 4 or 5 && y is 3 or 4 ? 1 - inside : inside);
        var typical = Enumerable.Repeat(true, h).ToArray();
        var target = Dv4Refined(reference, typical, 17);
        bool Edge(int x, int y) => x == 0 || y == 0 || x == w - 1 || y == h - 1;
        var edges = Enumerable.Range(0, w * h).Where(i => Edge(i % w, i / w)).ToList();
        Assert.All(edges, i => Assert.Equal(inside == 1 ? null : 0, Dv4Predicted(reference, i % w, i / w)));
        if (inside == 1) Assert.Contains(edges, i => target[i % w, i / w] == 0);
        var (decoded, truncated, deviations) = D5Decode(Dv4RefinedIntermediate(target, reference, template, Dv4NominalRefineAt, typical), w, h);
        Assert.Equal(Dv4Picture(target.PdfBits(), w), Dv4Picture(decoded, w));
        Assert.False(truncated);
        Assert.Empty(deviations);
    }

    // ------------------------------------------------------------ ITU-T T.88, 7.4.7: the immediate lossless refinement region

    /// <summary>
    /// ITU-T T.88, 7.4.7, sentence 2: the three types of generic refinement region segment have the same data part. An immediate lossless
    /// refinement (type 43) of an intermediate region (type 36) and one of a part of the page without a reference give the pixels the immediate
    /// refinement (type 42) gives in the same stream — the bitmap of the refinement at the region's place with its operator, or in place of the
    /// part of the page —, without a deviation.
    /// </summary>
    [Fact]
    public void Dv4_ImmediateLosslessRefinement_DrawnAsTheImmediateRefinement()
    {
        byte[] OfTheIntermediate(int type) =>
            [.. D1nPageWithSample(), .. D1nIntermediate(2, D1nDecoded, D1nXor), .. D1nRefinement(3, type, D1nSecond, D1nDecoded, D1nXor, 2)];
        var with42 = D1Decode(OfTheIntermediate(42), 16, 8);
        var with43 = D1Decode(OfTheIntermediate(43), 16, 8);
        Assert.Equal(D1Picture(D1nSampleXor(D1nSecond), 16), D1Picture(with43.Black, 16));
        Assert.Equal(D1Picture(with42.Black, 16), D1Picture(with43.Black, 16));
        Assert.False(with43.Truncated);
        Assert.Empty(with43.Deviations);

        const int width = 16, height = 8, rw = 8, rh = 4, rx = 5, ry = 3;
        var target = D1Bitmap(rw, rh, (x, y) => (x + y) % 3 != 0);
        byte[] OfThePage(int type) =>
        [
            .. D1Page(width, height, 0x04 | 0x02 | 0x40),
            .. D1Segment(1, type, [.. D1RegionInfo(rw, rh, rx, ry, 4), 0x01, .. D1RefineTemplate1(target, D1Bitmap(rw, rh, (_, _) => true), rw, rh)]),
        ];
        var expected = D1Bitmap(width, height, (x, y) => x < rx || y < ry || x >= rx + rw || y >= ry + rh || target[(y - ry) * rw + x - rx]);
        var page42 = D1Decode(OfThePage(42), width, height);
        var page43 = D1Decode(OfThePage(43), width, height);
        Assert.Equal(D1Picture(expected, width), D1Picture(page43.Black, width));
        Assert.Equal(D1Picture(page42.Black, width), D1Picture(page43.Black, width));
        Assert.False(page43.Truncated);
        Assert.Empty(page43.Deviations);
    }

    // ------------------------------------------------------------ ITU-T T.88, 7.4.2.1.2 and 7.4.2.1.3: the AT pixels of symbol dictionaries

    /// <summary>
    /// ITU-T T.88, 7.4.2.1.2, sentence 20 (with 6.2.5.4 and Figure 7): the AT coordinates of a symbol dictionary take the values Figure 7 permits.
    /// Arithmetic dictionaries without refinement of one symbol each — template 0 with SDATX1/SDATY1 at (0, 0), (1, 0) and (−1, 1), template 1 at
    /// (2, 0) —, coded with the pixels not yet decoded read as 0: as S-A A318 sets, they are read as 0 — the symbol as coded, placed by a text
    /// region — and the image is reported as damaged („at“).
    /// </summary>
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 1, 0)]
    [InlineData(0, -1, 1)]
    [InlineData(1, 2, 0)]
    public void Dv4_SymbolDictionary_AtPixelOutsideFigure7_IsReported(int template, int x, int y)
    {
        var symbol = D5Bitmap.Noise(6, 5, 19);
        int[] at = template == 0 ? [x, y, -3, -1, 2, -2, -2, -2] : [x, y];
        var coder = new Dv4Coder().Int("IADH", 5).Int("IADW", 6).Generic(symbol, template, at).Int("IADW", null).Int("IAEX", 0).Int("IAEX", 1);
        byte[] dictionary = [(byte)(template << 2), 0x00, .. Dv4AtBytes(at), .. D5U32(1), .. D5U32(1), .. coder.Finish()];
        byte[] data = [.. D5PageInfo(8, 5), .. D5Segment(1, 0, dictionary), .. D5Segment(2, 6, D5TextLine(8, 5, [symbol], [(0, 1)]), 1)];
        var (image, truncated, deviations) = D5Decode(data, 8, 5);
        Assert.Equal(Dv4Picture(D5Expected(8, 5, [symbol], (0, 1)), 8), Dv4Picture(image, 8));
        Assert.True(truncated);
        Assert.Equal(["at"], deviations);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.2.1.3, sentence 10 (with 6.3.5.3, sentences 17 and 18): RA1 of a refinement in a symbol dictionary lies in the field of
    /// Figure 7, RA2 anywhere from (−128, −128) to (127, 127) on the reference. An arithmetic dictionary with refinement (SDREFAGG 1, SDRTEMPLATE
    /// 0) of one symbol refined from the symbol of another dictionary: with SDRATX1/SDRATY1 at (0, 0), coded with the current pixel read as 0, the
    /// symbol as coded and the image reported as damaged („at“, S-A A318); with SDRATX2/SDRATY2 at (5, 5) the symbol as coded, without a
    /// deviation.
    /// </summary>
    [Theory]
    [InlineData(0, 0, -1, -1, true)]
    [InlineData(-1, -1, 5, 5, false)]
    public void Dv4_SymbolDictionary_RefinementAtOutside6353_IsReported(int x1, int y1, int x2, int y2, bool reported)
    {
        var input = D5Bitmap.Noise(10, 8, 21);
        var refined = Dv4Bitmap(10, 8, (x, y) => input[x, y] ^ ((3 * x + y) % 5 == 0 ? 1 : 0));
        int[] rat = [x1, y1, x2, y2];
        var first = new Dv4Coder().Int("IADH", 8).Int("IADW", 10).Generic(input, 0, Dv4NominalAt[0]).Int("IADW", null).Int("IAEX", 0).Int("IAEX", 1);
        var second = new Dv4Coder().Int("IADH", 8).Int("IADW", 10).Int("IAAI", 1).Id(1, 0).Int("IARDX", 0).Int("IARDY", 0)
            .Refine(refined, input, 0, 0, 0, rat).Int("IADW", null).Int("IAEX", 1).Int("IAEX", 1);
        byte[] data =
        [
            .. D5PageInfo(12, 8),
            .. D5Segment(1, 0, [0x00, 0x00, .. Dv4AtBytes(Dv4NominalAt[0]), .. D5U32(1), .. D5U32(1), .. first.Finish()]),
            .. D5Segment(2, 0, [0x00, 0x02, .. Dv4AtBytes(Dv4NominalAt[0]), .. Dv4AtBytes(rat), .. D5U32(1), .. D5U32(1), .. second.Finish()], 1),
            .. D5Segment(3, 6, D5TextLine(12, 8, [refined], [(0, 1)]), 2),
        ];
        var (image, truncated, deviations) = D5Decode(data, 12, 8);
        Assert.Equal(Dv4Picture(D5Expected(12, 8, [refined], (0, 1)), 12), Dv4Picture(image, 12));
        Assert.Equal(reported, truncated);
        Assert.Equal(reported ? ["at"] : [], deviations);
    }

    // ------------------------------------------------------------ ITU-T T.88, A.1: an out-of-band value where none may stand

    /// <summary>
    /// ITU-T T.88, A.1, sentence 18: the integer procedures decode values that may include OOB, but the height difference of a height class
    /// (IADH, 6.5.5, step 4 b) and the first S coordinate of a strip (IAFS, 6.4.5, step 4 c i) have no use for it, and the standard does not say
    /// what a decoder does with one. As the row of the report sets, the segment is given up and the image reported as damaged: a page with a
    /// generic region on top, a dictionary and a text region below, with OOB coded for the second IADH or for IAFS of the second strip, shows the
    /// generic region alone, with no deviation named; the same stream with a value there shows the text as well, undamaged.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Dv4_OutOfBandWhereNoneMayStand_SegmentAbortedAndReported(bool inTheText, bool outOfBand)
    {
        var top = D5Bitmap.Noise(16, 4, 23);
        D5Bitmap first = D5Bitmap.Of("##..", "#..#", ".##."), second = D5Bitmap.Of("#.#.", ".#.#", "####");
        var nominal = Dv4NominalAt[0];
        var dictionary = new Dv4Coder().Int("IADH", 3).Int("IADW", 4).Generic(first, 0, nominal).Int("IADW", null)
            .Int("IADH", !inTheText && outOfBand ? null : 0).Int("IADW", 4).Generic(second, 0, nominal).Int("IADW", null)
            .Int("IAEX", 0).Int("IAEX", 2);
        var text = new Dv4Coder().Int("IADT", 0)
            .Int("IADT", 0).Int("IAFS", 1).Id(1, 0).Int("IADS", 2).Id(1, 1).Int("IADS", null)
            .Int("IADT", 1).Int("IAFS", inTheText && outOfBand ? null : 9).Id(1, 1).Int("IADS", null);
        byte[] data =
        [
            .. D5PageInfo(16, 8), .. Dv4GenericRegion(1, 38, top, 0, nominal),
            .. D5Segment(2, 0, [0x00, 0x00, .. Dv4AtBytes(nominal), .. D5U32(2), .. D5U32(2), .. dictionary.Finish()]),
            .. D5Segment(3, 6, [.. D5RegionInfo(16, 4, 0, 4), 0x00, 0x10, .. D5U32(3), .. text.Finish()], 2),
        ];
        var expected = Dv4Bitmap(16, 8, (x, y) => y < 4 ? top[x, y] : 0);
        if (!outOfBand) expected.Draw(first, 1, 4).Draw(second, 6, 4).Draw(second, 10, 5);
        var (image, truncated, deviations) = D5Decode(data, 16, 8);
        Assert.Equal(Dv4Picture(expected.PdfBits(), 16), Dv4Picture(image, 16));
        Assert.Equal(outOfBand, truncated);
        Assert.Empty(deviations);
    }

    // ------------------------------------------------------------ ITU-T T.88, B.5: the codes of the standard tables

    /// <summary>
    /// Tables B.1 to B.15 (ITU-T T.88, B.5) as printed, line by line: VAL („a..b“, „..b“ for the lower range line, „a..“ for the upper one, „OOB“),
    /// PREFLEN, RANGELEN (none for OOB) and the prefix of the column „Encoding“. Table B.7, the line from −64 with RANGELEN 5: printed with the end
    /// −32; 32 values from −64 end at −33, and the next line begins at −32 (docs/normabgleich/auslegungen.md, AUS-64) — written here as −64..−33.
    /// </summary>
    private static readonly string[] Dv4PrintedTables =
    [
        "0..15 1 4 0 | 16..271 2 8 10 | 272..65807 3 16 110 | 65808.. 3 32 111",
        "0..0 1 0 0 | 1..1 2 0 10 | 2..2 3 0 110 | 3..10 4 3 1110 | 11..74 5 6 11110 | 75.. 6 32 111110 | OOB 6 111111",
        "-256..-1 8 8 11111110 | 0..0 1 0 0 | 1..1 2 0 10 | 2..2 3 0 110 | 3..10 4 3 1110 | 11..74 5 6 11110 | ..-257 8 32 11111111"
            + " | 75.. 7 32 1111110 | OOB 6 111110",
        "1..1 1 0 0 | 2..2 2 0 10 | 3..3 3 0 110 | 4..11 4 3 1110 | 12..75 5 6 11110 | 76.. 5 32 11111",
        "-255..0 7 8 1111110 | 1..1 1 0 0 | 2..2 2 0 10 | 3..3 3 0 110 | 4..11 4 3 1110 | 12..75 5 6 11110 | ..-256 7 32 1111111"
            + " | 76.. 6 32 111110",
        "-2048..-1025 5 10 11100 | -1024..-513 4 9 1000 | -512..-257 4 8 1001 | -256..-129 4 7 1010 | -128..-65 5 6 11101"
            + " | -64..-33 5 5 11110 | -32..-1 4 5 1011 | 0..127 2 7 00 | 128..255 3 7 010 | 256..511 3 8 011 | 512..1023 4 9 1100"
            + " | 1024..2047 4 10 1101 | ..-2049 6 32 111110 | 2048.. 6 32 111111",
        "-1024..-513 4 9 1000 | -512..-257 3 8 000 | -256..-129 4 7 1001 | -128..-65 5 6 11010 | -64..-33 5 5 11011 | -32..-1 4 5 1010"
            + " | 0..31 4 5 1011 | 32..63 5 5 11100 | 64..127 5 6 11101 | 128..255 4 7 1100 | 256..511 3 8 001 | 512..1023 3 9 010"
            + " | 1024..2047 3 10 011 | ..-1025 5 32 11110 | 2048.. 5 32 11111",
        "-15..-8 8 3 11111100 | -7..-6 9 1 111111100 | -5..-4 8 1 11111101 | -3..-3 9 0 111111101 | -2..-2 7 0 1111100 | -1..-1 4 0 1010"
            + " | 0..1 2 1 00 | 2..2 5 0 11010 | 3..3 6 0 111010 | 4..19 3 4 100 | 20..21 6 1 111011 | 22..37 4 4 1011 | 38..69 4 5 1100"
            + " | 70..133 5 6 11011 | 134..261 5 7 11100 | 262..389 6 7 111100 | 390..645 7 8 1111101 | 646..1669 6 10 111101"
            + " | ..-16 9 32 111111110 | 1670.. 9 32 111111111 | OOB 2 01",
        "-31..-16 8 4 11111100 | -15..-12 9 2 111111100 | -11..-8 8 2 11111101 | -7..-6 9 1 111111101 | -5..-4 7 1 1111100"
            + " | -3..-2 4 1 1010 | -1..0 3 1 010 | 1..2 3 1 011 | 3..4 5 1 11010 | 5..6 6 1 111010 | 7..38 3 5 100 | 39..42 6 2 111011"
            + " | 43..74 4 5 1011 | 75..138 4 6 1100 | 139..266 5 7 11011 | 267..522 5 8 11100 | 523..778 6 8 111100 | 779..1290 7 9 1111101"
            + " | 1291..3338 6 11 111101 | ..-32 9 32 111111110 | 3339.. 9 32 111111111 | OOB 2 00",
        "-21..-6 7 4 1111010 | -5..-5 8 0 11111100 | -4..-4 7 0 1111011 | -3..-3 5 0 11000 | -2..1 2 2 00 | 2..2 5 0 11001"
            + " | 3..3 6 0 110110 | 4..4 7 0 1111100 | 5..5 8 0 11111101 | 6..69 2 6 01 | 70..101 5 5 11010 | 102..133 6 5 110111"
            + " | 134..197 6 6 111000 | 198..325 6 7 111001 | 326..581 6 8 111010 | 582..1093 6 9 111011 | 1094..2117 6 10 111100"
            + " | 2118..4165 7 11 1111101 | ..-22 8 32 11111110 | 4166.. 8 32 11111111 | OOB 2 10",
        "1..1 1 0 0 | 2..3 2 1 10 | 4..4 4 0 1100 | 5..6 4 1 1101 | 7..8 5 1 11100 | 9..12 5 2 11101 | 13..16 6 2 111100 | 17..20 7 2 1111010"
            + " | 21..28 7 3 1111011 | 29..44 7 4 1111100 | 45..76 7 5 1111101 | 77..140 7 6 1111110 | 141.. 7 32 1111111",
        "1..1 1 0 0 | 2..2 2 0 10 | 3..4 3 1 110 | 5..5 5 0 11100 | 6..7 5 1 11101 | 8..9 6 1 111100 | 10..10 7 0 1111010"
            + " | 11..12 7 1 1111011 | 13..16 7 2 1111100 | 17..24 7 3 1111101 | 25..40 7 4 1111110 | 41..72 8 5 11111110 | 73.. 8 32 11111111",
        "1..1 1 0 0 | 2..2 3 0 100 | 3..3 4 0 1100 | 4..4 5 0 11100 | 5..6 4 1 1101 | 7..14 3 3 101 | 15..16 6 1 111010 | 17..20 6 2 111011"
            + " | 21..28 6 3 111100 | 29..44 6 4 111101 | 45..76 6 5 111110 | 77..140 7 6 1111110 | 141.. 7 32 1111111",
        "-2..-2 3 0 100 | -1..-1 3 0 101 | 0..0 1 0 0 | 1..1 3 0 110 | 2..2 3 0 111",
        "-24..-9 7 4 1111100 | -8..-5 6 2 111100 | -4..-3 5 1 11100 | -2..-2 4 0 1100 | -1..-1 3 0 100 | 0..0 1 0 0 | 1..1 3 0 101"
            + " | 2..2 4 0 1101 | 3..4 5 1 11101 | 5..8 6 2 111101 | 9..24 7 4 1111101 | ..-25 7 32 1111110 | 25.. 7 32 1111111",
    ];

    /// <summary>
    /// Decodes <paramref name="bits"/> with <paramref name="table"/>, the bits placed to end on a byte boundary: every bit is read — reading one
    /// more fails —, none beyond.
    /// </summary>
    private static long? Dv4DecodeExactly(Jbig2Huffman table, string bits)
    {
        var pad = (8 - bits.Length % 8) % 8;
        var data = new D5Bits().Code(new string('0', pad) + bits).ToArray();
        var reader = new Jbig2BitReader(data, 0, data.Length);
        reader.ReadBits(pad);
        var value = table.Decode(reader);
        Assert.Throws<Jbig2Exception>(() => reader.ReadBit());
        return value;
    }

    /// <summary>
    /// ITU-T T.88, B.5, sentences 6T–219T (with B.3 and B.4): each line of the standard tables B.1 to B.15 has the code printed in its column
    /// „Encoding“ — the printed prefix, as long as PREFLEN says, followed by RANGELEN bits, is read whole by the decoder's table and gives the
    /// lowest and the highest value of the line (the lower range line: its upper end and the one below, the upper range line: its lower end and
    /// the one above; OOB: no value).
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    public void Dv4_StandardTables_EveryLineHasThePrintedCode(int number)
    {
        var table = Jbig2Huffman.Standard(number);
        static string Offset(long value, int bits) => bits == 0 ? "" : Convert.ToString(value, 2).PadLeft(bits, '0');
        foreach (var line in Dv4PrintedTables[number - 1].Split('|', StringSplitOptions.TrimEntries))
        {
            var fields = line.Split(' ');
            var prefix = fields[^1];
            Assert.Equal(int.Parse(fields[1], CultureInfo.InvariantCulture), prefix.Length);
            if (fields[0] == "OOB")
            {
                Assert.Null(Dv4DecodeExactly(table, prefix));
                continue;
            }
            var rangeLength = int.Parse(fields[2], CultureInfo.InvariantCulture);
            var ends = fields[0].Split("..");
            if (ends[0].Length == 0)
            {
                var high = long.Parse(ends[1], CultureInfo.InvariantCulture);
                Assert.Equal(high, Dv4DecodeExactly(table, prefix + Offset(0, 32)));
                Assert.Equal(high - 1, Dv4DecodeExactly(table, prefix + Offset(1, 32)));
            }
            else if (ends[1].Length == 0)
            {
                var low = long.Parse(ends[0], CultureInfo.InvariantCulture);
                Assert.Equal(low, Dv4DecodeExactly(table, prefix + Offset(0, 32)));
                Assert.Equal(low + 1, Dv4DecodeExactly(table, prefix + Offset(1, 32)));
            }
            else
            {
                long low = long.Parse(ends[0], CultureInfo.InvariantCulture), high = long.Parse(ends[1], CultureInfo.InvariantCulture);
                Assert.Equal(1L << rangeLength, high - low + 1);
                Assert.Equal(low, Dv4DecodeExactly(table, prefix + Offset(0, rangeLength)));
                Assert.Equal(high, Dv4DecodeExactly(table, prefix + Offset(high - low, rangeLength)));
            }
        }
    }
}
