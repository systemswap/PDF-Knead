using PdfKnead.Core.Pdf.Filters.Jpx;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// ITU-T T.800, Annexes B, D and F: a whole codestream with decomposition levels against the image it was made from, in the normal test run
/// (docs/FEHLERGEDAECHTNIS.md, No. 1554).
/// </summary>
public sealed partial class JpxTests
{
    /// <summary>
    /// A lossless codestream written here after the standard decodes to exactly the samples it was made from: the forward 5-3 transform of
    /// ITU-T T.800, F.4.8 (per level the columns, then the rows, with the symmetric extension of F.3.7), one code-block per sub-band coded with
    /// the block coder of these tests (Annex D), one packet per resolution (B.10). It covers in one image what the unit tests check part by
    /// part — the inverse transform and the order of its steps, the layout of the sub-bands, packet headers over three sub-bands, the block
    /// decoder; the odd sizes the extension at both ends, style 47 every switch of the code-block style but the predictable termination
    /// (Table A.19). The comparison with the reference images of ITU-T T.803 needs their data and runs in the checks of a module, not here.
    /// </summary>
    [Theory]
    [InlineData(8, 8, 1, 0)]
    [InlineData(13, 9, 2, 0)]
    [InlineData(13, 9, 3, 47)]
    public void Fb_WholeCodestream_Lossless_DecodesToTheSamplesItWasMadeFrom(int width, int height, int levels, int style)
    {
        var random = new Random(width * 100 + levels);
        var samples = Enumerable.Range(0, width * height).Select(i => (i % width * 9 + i / width * 5 + random.Next(40)) & 0xFF).ToArray();
        var codestream = FbLossless(width, height, levels, style, samples);
        var planes = JpxDecoder.DecodePlanes(codestream, long.MaxValue);
        Assert.False(planes.Truncated);
        Assert.Equal(samples.Select(v => (ushort)v), planes.Planes[0]);
    }

    /// <summary>
    /// ITU-T T.800, F.4.8.2 (1D_SD) for a signal starting at an even index: the high-pass coefficients at the odd places (F-9), then the
    /// low-pass ones at the even places (F-10), the signal extended symmetrically at both ends (F.3.7); a single sample stays as it is.
    /// </summary>
    private static int[] FbLift(int[] x)
    {
        var n = x.Length;
        if (n == 1) return [x[0]];
        int At(int[] a, int i) => a[i < 0 ? -i : i >= n ? 2 * (n - 1) - i : i];
        var y = (int[])x.Clone();
        for (var i = 1; i < n; i += 2) y[i] = x[i] - ((At(x, i - 1) + At(x, i + 1)) >> 1);
        for (var i = 0; i < n; i += 2) y[i] = x[i] + ((At(y, i - 1) + At(y, i + 1) + 2) >> 2);
        return y;
    }

    /// <summary>
    /// The codestream of <see cref="Fb_WholeCodestream_Lossless_DecodesToTheSamplesItWasMadeFrom"/>: one 8-bit component, the 5-3 filter
    /// without quantization (exponents 8, 9 and 10 for LL, HL and LH, HH; two guard bits), LRCP, one layer, one precinct per resolution.
    /// </summary>
    private static byte[] FbLossless(int width, int height, int levels, int style, int[] samples)
    {
        const int guard = 2;
        var a = samples.Select(v => v - 128).ToArray();   // the DC level shift (G.1.2)
        var bands = new List<(int Width, int Height, int[] Values, int Orientation)>();
        int w = width, h = height;
        for (var level = 1; level <= levels; level++)
        {
            for (var x = 0; x < w; x++)
            {
                var column = FbLift([.. Enumerable.Range(0, h).Select(y => a[y * width + x])]);
                for (var y = 0; y < h; y++) a[y * width + x] = column[y];
            }
            for (var y = 0; y < h; y++)
            {
                var row = FbLift(a[(y * width)..(y * width + w)]);
                row.CopyTo(a, y * width);
            }
            // F.4.8.1, 2D_DEINTERLEAVE: HL from the odd columns of the even rows, LH from the even columns of the odd rows, HH from both odd
            int[] Band(int dx, int dy, int bw, int bh) =>
                [.. Enumerable.Range(0, bw * bh).Select(i => a[(2 * (i / bw) + dy) * width + 2 * (i % bw) + dx])];
            int lw = (w + 1) / 2, lh = (h + 1) / 2;
            bands.InsertRange(0,
                [(w / 2, lh, Band(1, 0, w / 2, lh), 1), (lw, h / 2, Band(0, 1, lw, h / 2), 2), (w / 2, h / 2, Band(1, 1, w / 2, h / 2), 3)]);
            var low = Band(0, 0, lw, lh);
            for (var i = 0; i < low.Length; i++) a[i / lw * width + i % lw] = low[i];
            (w, h) = (lw, lh);
        }
        bands.Insert(0, (w, h, a.Where((_, i) => i % width < w && i / width < h).ToArray(), 0));

        var exponents = bands.Select(b => 8 + b.Orientation switch { 0 => 0, 3 => 2, _ => 1 }).ToArray();
        var body = new List<byte>();
        for (var r = 0; r <= levels; r++)
        {
            int[] inPacket = r == 0 ? [0] : [3 * r - 2, 3 * r - 1, 3 * r];
            var header = new AnnexDE.RawWriter();
            var data = new List<byte>();
            header.Bit(1);   // the packet is not empty
            foreach (var k in inPacket)
            {
                var (bw, bh, values, orientation) = bands[k];
                var magnitude = values.Length == 0 ? 0 : values.Max(v => Math.Abs(v));
                if (magnitude == 0)
                {
                    header.Bit(0);   // inclusion: a tag tree of one leaf, not in this layer
                    continue;
                }
                var top = AnnexDE.FloorLog2(magnitude);
                var mb = guard + exponents[k] - 1;
                Assert.True(top < mb);
                var coder = new AnnexDE.Coder(bw, bh, values, orientation, style, top).Encode();
                header.Bit(1);
                for (var z = 0; z < mb - 1 - top; z++) header.Bit(0);   // zero bit planes (B.10.5)
                header.Bit(1);
                AnnexDE.PassCount(header, coder.Segments.Sum(s => s.Passes));
                var lblock = 3;
                var need = coder.Segments.Max(s => AnnexDE.BitLength(s.Data.Length) - AnnexDE.FloorLog2(s.Passes));
                for (; lblock < need; lblock++) header.Bit(1);
                header.Bit(0);
                foreach (var (segment, passes) in coder.Segments)
                {
                    header.Bits(segment.Length, lblock + AnnexDE.FloorLog2(passes));
                    data.AddRange(segment);
                }
            }
            body.AddRange(header.Finish(header: true));
            body.AddRange(data);
        }
        return AnnexDE.Codestream(width, height, 8, levels, true, style, guard, 0, [.. exponents.Select(e => (e, 0))], [.. body]);
    }
}
