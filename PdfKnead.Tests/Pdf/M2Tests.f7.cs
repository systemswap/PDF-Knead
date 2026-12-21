using PdfKnead.Core.Pdf.Filters.Jbig2;
using PdfKnead.Core.Pdf.Filters.Jpx;

namespace PdfKnead.Tests.Pdf;

// M2, ITU-T T.800, E.1, G.2 and G.3 (package f7): the reconstruction of coefficients whose code-block ends inside a bit-plane, and the component
// transformations with inputs that do not fit them; each test is written from the sentences it names.
public sealed partial class M2NormTests
{
    /// <summary>
    /// The coding passes of a code-block of one row in the LL sub-band (ITU-T T.800, D.3: cleanup of the top plane, then significance, refinement
    /// and cleanup per plane; contexts of Tables D.1, D.3 and D.4 for a row without vertical and diagonal neighbours), coded with the MQ coder,
    /// and for each coefficient the lowest bit-plane it was coded in.
    /// </summary>
    private sealed class F7Coder
    {
        public readonly bool[] Significant;
        public readonly int[] Last;
        public readonly byte[] Data;

        public F7Coder(int[] values, int top, int passes)
        {
            var n = values.Length;
            Significant = new bool[n];
            Last = new int[n];
            var refined = new bool[n];
            var visited = new bool[n];
            var contexts = JpxBlockDecoder.InitialContexts();
            var mq = new MqEncoder();
            int Neighbours(int x) => (x > 0 && Significant[x - 1] ? 1 : 0) + (x + 1 < n && Significant[x + 1] ? 1 : 0);
            int Sign(int x) => x < 0 || x >= n || !Significant[x] ? 0 : values[x] < 0 ? -1 : 1;
            void Code(int x, int plane)
            {
                var bit = Math.Abs(values[x]) >> plane & 1;
                mq.Encode(contexts, Neighbours(x) switch { 2 => 8, 1 => 5, _ => 0 }, bit);
                Last[x] = plane;
                if (bit == 0) return;
                var h = Math.Sign(Sign(x - 1) + Sign(x + 1));   // ITU-T T.800, Table D.2: opposite signs cancel
                var (context, xor) = h switch { 1 => (12, 0), -1 => (12, 1), _ => (9, 0) };
                mq.Encode(contexts, context, (values[x] < 0 ? 1 : 0) ^ xor);
                Significant[x] = true;
            }
            int p = top, type = 2;
            for (var pass = 0; pass < passes; pass++)
            {
                for (var x = 0; x < n; x++)
                {
                    switch (type)
                    {
                        case 0 when !Significant[x] && Neighbours(x) > 0:
                            visited[x] = true;
                            Code(x, p);
                            break;
                        case 1 when Significant[x] && !visited[x]:
                            mq.Encode(contexts, refined[x] ? 16 : Neighbours(x) > 0 ? 15 : 14, Math.Abs(values[x]) >> p & 1);
                            refined[x] = true;
                            Last[x] = p;
                            break;
                        case 2 when !Significant[x] && !visited[x]:
                            Code(x, p);
                            break;
                    }
                }
                if (type == 2)
                {
                    Array.Clear(visited);
                    type = 0;
                    p--;
                }
                else type++;
            }
            var raw = mq.Finish();
            var length = raw.Length - 1;
            if (length > 0 && raw[length - 1] == 0xFF) length--;
            Data = raw[..length];
        }
    }

    /// <summary>
    /// A codestream of one tile of <paramref name="width"/> × 1 samples, one component of 8 bits, no decomposition levels, one code-block coded
    /// by <paramref name="coder"/> in <paramref name="passes"/> passes from plane 3: the 5-3 filter (guard bits 1, exponent 4: no zero bit
    /// planes) or the 9-7 filter (guard bits 1, exponent 9, mantissa 0: five zero bit planes, step 0.5, ITU-T T.800, E.1.1.1).
    /// </summary>
    private static byte[] F7Codestream(int width, F7Coder coder, int passes, bool reversible)
    {
        var bits = new F2Bits();
        bits.Bit(1);
        bits.Bit(1);
        for (var z = 0; z < (reversible ? 0 : 5); z++) bits.Bit(0);
        bits.Bit(1);
        bits.Passes(passes);
        var floorLog = 31 - int.LeadingZeroCount(passes);
        var need = 32 - int.LeadingZeroCount(coder.Data.Length);
        var extra = Math.Max(0, need - 3 - floorLog);
        for (var i = 0; i < extra; i++) bits.Bit(1);
        bits.Bit(0);
        bits.Bits(coder.Data.Length, 3 + extra + floorLog);
        byte[] body = [.. bits.Finish(), .. coder.Data];
        byte[] main =
        [
            0xFF, 0x4F,
            .. F2Seg(0xFF51, [0, 0, .. F2Be32(width), .. F2Be32(1), .. F2Be32(0), .. F2Be32(0), .. F2Be32(width), .. F2Be32(1), .. F2Be32(0), .. F2Be32(0), 0, 1, 7, 1, 1]),
            .. F2Seg(0xFF52, 0, 0, 0, 1, 0, 0, 4, 4, 0, (byte)(reversible ? 1 : 0)),
            .. reversible ? F2Seg(0xFF5C, 0x20, 4 << 3) : F2Seg(0xFF5C, [0x22, .. F2Be16(9 << 11)]),
        ];
        return [.. main, .. F2TilePart(0, 1, [], body), 0xFF, 0xD9];
    }

    /// <summary>The coefficients of the only tile-component, before the level shift (no levels: no wavelet transform).</summary>
    private static float[] F7Tile(byte[] codestream)
    {
        var cs = JpxCodestream.Parse(codestream, 0, codestream.Length);
        var state = new JpxDecodeState(1L << 40, 1L << 40, 1 << 24);
        var tile = new JpxTile(cs, 0, cs.Tiles[0]!, 0, state);
        tile.Decode();
        Assert.False(state.Truncated || cs.Truncated, "als beschädigt gemeldet");
        return tile.Components[0].Data;
    }

    /// <summary>
    /// ITU-T T.800, E.1, sentence 13 (with Equations E-6 and E-8, r = 1/2): the number of decoded bit-planes Nb may differ from coefficient to
    /// coefficient of a code-block. A block of seven coefficients from plane 3 decoded after each of its ten passes — ending after a significance
    /// or a refinement pass as well as after a cleanup — through the tile: each coefficient is reconstructed with half a step of the lowest
    /// plane coded for it (one that became significant in the significance pass of plane p from plane p, one only refined down to the plane
    /// above from that plane), for the 9-7 filter (step 0.5) and the 5-3 filter (rounded towards 0).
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
    public void F7_BlockEndingInsideABitPlane_EachCoefficientItsOwnHalfStep(int passes)
    {
        int[] values = [11, -11, 0, 10, 1, 6, -3];
        var coder = new F7Coder(values, 3, passes);
        foreach (var reversible in new[] { false, true })
        {
            var expected = new float[values.Length];
            for (var i = 0; i < values.Length; i++)
            {
                if (!coder.Significant[i]) continue;
                var low = coder.Last[i];
                var doubled = 2 * (Math.Abs(values[i]) >> low << low) + (1 << low);
                var magnitude = reversible ? doubled >> 1 : doubled / 2f * 0.5f;
                expected[i] = values[i] < 0 ? -magnitude : magnitude;
            }
            Assert.Equal(expected, F7Tile(F7Codestream(values.Length, coder, passes, reversible)));
        }
    }

    /// <summary>
    /// ITU-T T.800, G.2, sentences 2, 4 and 5, and G.3, sentences 3 and 5: the reversible component transformation is used only with the 5-3
    /// filter, the irreversible one only with the 9-7 filter, and the three components it joins have the same separation and the same bit
    /// depth. With the transformation signalled in COD, a first component of the one filter and a second of the other (COC and QCC), a second
    /// component of XRsiz 2, or one of 10 bits beside two of 8 are each reported as damaged; three that fit, under either filter, are not.
    /// </summary>
    [Theory]
    [InlineData(true, "filter")]
    [InlineData(true, "subsampling")]
    [InlineData(true, "depth")]
    [InlineData(true, "none")]
    [InlineData(false, "filter")]
    [InlineData(false, "subsampling")]
    [InlineData(false, "depth")]
    [InlineData(false, "none")]
    public void F7_ComponentTransform_InputsThatDoNotFit_Reported(bool reversible, string mismatch)
    {
        var image = new F2Image { Empty = true, Mct = 1, Reversible = reversible };
        switch (mismatch)
        {
            case "filter":
                image.MainMarkers.Add(F2Seg(0xFF53, 1, 0, 1, 4, 4, 0, (byte)(reversible ? 0 : 1)));
                image.MainMarkers.Add(reversible
                    ? F2Seg(0xFF5D, [1, 0x42, .. new[] { 8, 9, 9, 10 }.SelectMany(e => F2Be16(e << 11))])
                    : F2Seg(0xFF5D, [1, 0x40, .. new[] { 8, 9, 9, 10 }.Select(e => (byte)(e << 3))]));
                break;
            case "subsampling":
                image.Dx = [1, 2, 1];
                break;
            case "depth":
                image.Depths = [8, 10, 8];
                break;
        }
        var read = F2Decode(F2Codestream(image));
        Assert.NotNull(read);
        Assert.Equal(mismatch != "none", read.Value.Truncated);
    }
}
