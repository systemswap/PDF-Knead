using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Filters.Jbig2;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list d2: ITU-T T.88 (08/2018), 4.3 (the operators of the standard) — written from the sentences of the standard.
/// The halftone region is coded here with MMR (ITU-T T.6), so that no context order is involved.
/// </summary>
public sealed partial class M2NormTests
{
    private static byte[] D2U32(long value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    /// <summary>A segment (ITU-T T.88, 7.2): a one-byte number, the short form of up to four referred-to segments of one byte each, page 1.</summary>
    private static byte[] D2Segment(int number, int type, byte[] data, params byte[] referred) =>
    [
        0, 0, 0, (byte)number, (byte)type, (byte)(referred.Length << 5), .. referred, 1, .. D2U32(data.Length), .. data,
    ];

    /// <summary>A bitmap of <paramref name="width"/> × <paramref name="height"/> coded with MMR (ITU-T T.6); true is 1 (black).</summary>
    private static byte[] D2Mmr(int width, int height, Func<int, int, bool> black)
    {
        var rowBytes = (width + 7) / 8;
        var rows = new byte[rowBytes * height];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            if (black(x, y)) rows[y * rowBytes + x / 8] |= (byte)(0x80 >> (x % 8));
        return CcittEncoder.EncodeG4(rows, width, height, rowBytes, blackIs1: true);
    }

    /// <summary>Three patterns of 4 × 4: white, a hook in the top left corner, and a full square without its bottom right pixel.</summary>
    private static readonly string[][] D2Patterns =
    [
        ["....", "....", "....", "...."],
        ["XXX.", "X...", "X...", "...."],
        ["XXXX", "XXXX", "XXXX", "XXX."],
    ];

    /// <summary>
    /// ITU-T T.88, 4.3, sentences 16–22: of the operators of the standard, ⌈·⌉ gives the number of bitplanes, HBPP = ⌈log2 3⌉ = 2 for three
    /// patterns (6.6.5), and >>A shifts with the sign, so a negative value shifted right by 8 is rounded down, not towards zero. A halftone region
    /// whose grid origin is negative and not on a whole pixel — HGX −1.5 and HGY −0.5 pixels, step 3.5 pixels — puts its patterns at
    /// x = −2, 2, 5, 9 and y = −1, 3, 6 (cutting towards zero would give −1 and 0 for the first column and row).
    /// </summary>
    [Fact]
    public void D2Halftone_NegativeGridOrigin_ShiftedRightWithTheSign()
    {
        const int width = 14, height = 10, hgx = -384, hgy = -128, hrx = 896;
        int[][] values = [[1, 2, 1, 2], [2, 1, 2, 1], [1, 2, 2, 1]];
        var xs = Enumerable.Range(0, 4).Select(ng => (int)Math.Floor((hgx + ng * hrx) / 256.0)).ToArray();
        var ys = Enumerable.Range(0, 3).Select(mg => (int)Math.Floor((hgy + mg * hrx) / 256.0)).ToArray();
        Assert.Equal(new[] { -2, 2, 5, 9 }, xs);
        Assert.Equal(new[] { -1, 3, 6 }, ys);

        // the pattern dictionary (7.4.4): the three patterns side by side, MMR
        byte[] dictionary = [0x01, 4, 4, .. D2U32(2), .. D2Mmr(12, 4, (x, y) => D2Patterns[x / 4][y][x % 4] == 'X')];
        // the grey values as two Gray-coded bitplanes, the more significant first (Annex C.5), each with MMR
        byte[] Plane(int j) => D2Mmr(4, 3, (ng, mg) => ((values[mg][ng] ^ values[mg][ng] >> 1) >> j & 1) == 1);
        byte[] region =
        [
            .. D2U32(width), .. D2U32(height), .. new byte[8], 0,
            0x01, .. D2U32(4), .. D2U32(3), .. D2U32(hgx), .. D2U32(hgy), (byte)(hrx >> 8), (byte)(hrx & 0xFF), 0, 0,
            .. Plane(1), .. Plane(0),
        ];
        byte[] data =
        [
            .. D2Segment(0, 48, [.. D2U32(width), .. D2U32(height), .. new byte[8], 0, 0, 0]),
            .. D2Segment(1, 16, dictionary), .. D2Segment(2, 22, region, 1),
        ];

        var expected = new bool[width, height];
        for (var mg = 0; mg < 3; mg++)
        for (var ng = 0; ng < 4; ng++)
        for (var py = 0; py < 4; py++)
        for (var px = 0; px < 4; px++)
        {
            int x = xs[ng] + px, y = ys[mg] + py;
            if (x >= 0 && y >= 0 && x < width && y < height && D2Patterns[values[mg][ng]][py][px] == 'X') expected[x, y] = true;
        }
        var truncated = false;
        var deviations = new SortedSet<string>();
        var bits = Jbig2Decoder.Decode(data, null, width, height, ref truncated, deviations);
        var rowBytes = (width + 7) / 8;
        string Rows(Func<int, int, bool> black) => string.Join('\n', Enumerable.Range(0, height).Select(y =>
            string.Concat(Enumerable.Range(0, width).Select(x => black(x, y) ? 'X' : '.'))));
        Assert.Equal(Rows((x, y) => expected[x, y]), Rows((x, y) => (bits[y * rowBytes + x / 8] >> (7 - x % 8) & 1) == 0));
        Assert.False(truncated);
        Assert.Empty(deviations);
    }
}
