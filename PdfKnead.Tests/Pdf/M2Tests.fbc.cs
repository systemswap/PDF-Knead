using System.Buffers.Binary;
using PdfKnead.Core.Pdf.Filters.Jpx;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// ITU-T T.800 (06/2019), Annexes A and B: the findings of the readers of part M2f on the codestream that changed the code, built with the
/// helpers of part f2.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// The first segment of <paramref name="marker"/> in the headers of <paramref name="cs"/>: where it starts and the SOT of its tile-part (−1 in
    /// the main header).
    /// </summary>
    private static (int At, int Sot) FbFind(byte[] cs, int marker)
    {
        var p = 2;
        var sot = -1;
        while (p + 4 <= cs.Length)
        {
            var m = cs[p] << 8 | cs[p + 1];
            if (m == marker) return (p, sot);
            if (m == 0xFF93)
            {
                var psot = BinaryPrimitives.ReadInt32BigEndian(cs.AsSpan(sot + 6));
                if (psot == 0) break;
                p = sot + psot;
                continue;
            }
            if (m == 0xFF90) sot = p;
            p += 2 + (cs[p + 2] << 8 | cs[p + 3]);
        }
        throw new ArgumentException($"no segment 0x{marker:X4}");
    }

    /// <summary><paramref name="cs"/> with its first segment of <paramref name="marker"/> replaced by <paramref name="segments"/>; Psot follows.</summary>
    private static byte[] FbReplace(byte[] cs, int marker, byte[] segments)
    {
        var (at, sot) = FbFind(cs, marker);
        var old = 2 + (cs[at + 2] << 8 | cs[at + 3]);
        byte[] result = [.. cs[..at], .. segments, .. cs[(at + old)..]];
        if (sot >= 0)
        {
            var psot = BinaryPrimitives.ReadInt32BigEndian(result.AsSpan(sot + 6));
            BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(sot + 6), psot + segments.Length - old);
        }
        return result;
    }

    /// <summary>The body of the first segment of <paramref name="marker"/> in <paramref name="cs"/>.</summary>
    private static byte[] FbBody(byte[] cs, int marker)
    {
        var (at, _) = FbFind(cs, marker);
        return cs[(at + 4)..(at + 2 + (cs[at + 2] << 8 | cs[at + 3]))];
    }

    /// <summary>
    /// <paramref name="cs"/> with its first PPM or PPT segment split in two, the second one with the next index, <paramref name="cut"/> bytes
    /// of its data (behind the index) in the first one.
    /// </summary>
    private static byte[] FbSplit(byte[] cs, int marker, int cut)
    {
        var data = FbBody(cs, marker)[1..];
        return FbReplace(cs, marker, [.. F2Seg(marker, [0, .. data[..cut]]), .. F2Seg(marker, [1, .. data[cut..]])]);
    }

    /// <summary><paramref name="cs"/> with the segment of <paramref name="marker"/> of its main header moved between SOC and SIZ.</summary>
    private static byte[] FbBeforeSiz(byte[] cs, int marker)
    {
        var (at, _) = FbFind(cs, marker);
        var segment = cs[at..(at + 2 + (cs[at + 2] << 8 | cs[at + 3]))];
        byte[] rest = [.. cs[..at], .. cs[(at + segment.Length)..]];
        return [.. rest[..2], .. segment, .. rest[2..]];
    }

    /// <summary>The codestreams of <see cref="Fb_Codestream_RuleBroken_ReadAsItsCounterpartAndReported"/>.</summary>
    private static byte[] FbCodestream(string kind)
    {
        var plain = F2Codestream(new F2Image());
        var parts = F2Pieces(new F2Image()).Parts;
        byte[] Tlm(byte[] entries, int stlm = 0) => F2Seg(0xFF55, [0, (byte)stlm, .. entries]);
        byte[] Main(params byte[][] segments) => F2Codestream(new F2Image { MainMarkers = [.. segments] });
        byte[] InTilePart(byte[] segments) => F2Codestream(new F2Image { PartMarkers = _ => segments });
        byte[] Patched(byte[] cs, int at, byte value)
        {
            var copy = (byte[])cs.Clone();
            copy[at] = value;
            return copy;
        }
        byte[] WithoutLength(byte[] cs)
        {
            var copy = (byte[])cs.Clone();
            BinaryPrimitives.WriteInt32BigEndian(copy.AsSpan(FbFind(cs, 0xFF90).At + 6), 0);
            return copy;
        }
        var twoParts = F2Codestream(new F2Image { Split = [3, 3] });
        var header0 = F2Packets(new F2Image())[0].Header.Length;
        byte[] Poc(int layers) => F2Seg(0xFF5F, 0, 0, 0, (byte)layers, 2, 3, 0);
        byte[] Pocs(int[] split) => F2Codestream(new F2Image { Layers = 2, Split = split, PartMarkers = i => i switch { 0 => Poc(1), 1 => Poc(2), _ => [] } });
        var withSop = F2Codestream(new F2Image { Scod = 2 });
        var irreversible = F2Codestream(new F2Image { Reversible = false });
        var flat = F2Codestream(new F2Image { Exponents = [8], Reversible = false });
        var empty = F2Codestream(new F2Image { Empty = true, Levels = 2, Reversible = false });
        byte[] Derived(byte[] cs, params int[] exponents) =>
            FbReplace(cs, 0xFF5C, F2Seg(0xFF5C, [0x41, .. exponents.SelectMany(x => F2Be16(x << 11))]));
        return kind switch
        {
            "plain" => plain,
            // ITU-T T.800, A.5 and A.5.1: SIZ right behind SOC (S-A A147)
            "COD before SIZ" => FbBeforeSiz(plain, 0xFF52),
            "QCD before SIZ" => FbBeforeSiz(plain, 0xFF5C),
            "TLM before SIZ" => FbBeforeSiz(Main(Tlm(F2Be32(parts[0].Length), 0x40)), 0xFF55),
            "TLM behind SIZ" => Main(Tlm(F2Be32(parts[0].Length), 0x40)),
            "PLM before SIZ" => FbBeforeSiz(Main(F2Seg(0xFF57, 0, 0)), 0xFF57),
            "PLM behind SIZ" => Main(F2Seg(0xFF57, 0, 0)),
            // ITU-T T.800, A.5.2: CAP right behind SIZ
            "CAP behind COD" => F2Codestream(new F2Image { Rsiz = 0x4000, MainMarkers = [F2Seg(0xFF50, 0, 2, 0, 0, 0, 0)] }),
            "CAP right behind SIZ" => F2Codestream(new F2Image { Rsiz = 0x4000, AfterSiz = [F2Seg(0xFF50, 0, 2, 0, 0, 0, 0)] }),
            // ITU-T T.800, A.6.1 to A.6.5, Equations A-2 to A-5: the segments of coding and quantization hold all their fields and nothing more
            // (S-A A127)
            "COD in the tile-part header without its precinct sizes" => InTilePart(F2Seg(0xFF52, 1, 0, 0, 1, 0, 1, 4, 4, 0, 1)),
            "COC without its precinct sizes" => Main(F2Seg(0xFF53, 0, 1, 1, 4, 4, 0, 1)),
            "COC with a byte too many" => Main(F2Seg(0xFF53, 0, 0, 1, 4, 4, 0, 1, 0)),
            "COC as COD" => Main(F2Seg(0xFF53, 0, 0, 1, 4, 4, 0, 1)),
            "COD with a byte too many" => FbReplace(plain, 0xFF52, F2Seg(0xFF52, [.. FbBody(plain, 0xFF52), 0])),
            "QCC of style 2 without a value" => Main(F2Seg(0xFF5D, 0, 0x42)),
            "QCD with a value beyond the sub-bands" => F2Codestream(new F2Image { Exponents = [8, 9, 9, 10, 10] }),
            "QCD of style 2 with an odd byte" => FbReplace(irreversible, 0xFF5C, F2Seg(0xFF5C, [.. FbBody(irreversible, 0xFF5C), 0])),
            "irreversible" => irreversible,
            "QCD of style 1 with two values" => Derived(flat, 8, 8),
            "QCD of style 1" => Derived(flat, 8),
            // ITU-T T.800, E.1.1.1, Equation E-5: a derived exponent is not below 0
            "derived exponent below 0" => Derived(empty, 0),
            "derived exponents from 0" => Derived(empty, 1),
            "RGN with a byte too many" => Main(F2Seg(0xFF5E, 0, 0, 0, 0)),
            "RGN" => Main(F2Seg(0xFF5E, 0, 0, 0)),
            // ITU-T T.800, Table A.17: the multiple component transformation needs three components
            "component transformation with two components" => F2Codestream(new F2Image { Components = 2, Mct = 1 }),
            "two components" => F2Codestream(new F2Image { Components = 2 }),
            // ITU-T T.800, A.7.1, Tables A.33 to A.35, A.37, A.42, A.43: the lengths of the segments, the entries of TLM
            "TLM of 5 bytes" => Main(Tlm([0])),
            "TLM of 6 bytes" => Main(Tlm(F2Be16(parts[0].Length))),
            "TLM with part of an entry" => Main(Tlm([0, 0], 0x10)),
            "TLM with whole entries" => Main(Tlm([0, .. F2Be16(parts[0].Length)], 0x10)),
            "TLM with ST 3" => Main(Tlm([0, .. F2Be16(parts[0].Length)], 0x30)),
            "PLM of 3 bytes" => Main(F2Seg(0xFF57, 0)),
            "PLM of 4 bytes" => Main(F2Seg(0xFF57, 0, 0)),
            "PLT of 3 bytes" => InTilePart(F2Seg(0xFF58, 0)),
            "PLT of 4 bytes" => InTilePart(F2Seg(0xFF58, 0, 5)),
            "COM of 4 bytes" => Main(F2Seg(0xFF64, 0, 1)),
            "COM of 4 bytes in a tile-part header" => InTilePart(F2Seg(0xFF64, 0, 1)),
            "COM of 5 bytes" => Main(F2Seg(0xFF64, 0, 1, 0x41)),
            "COM of 5 bytes in a tile-part header" => InTilePart(F2Seg(0xFF64, 0, 1, 0x41)),
            "CRG of 6 bytes" => Main(F2Seg(0xFF63, 0, 1, 0, 1)),
            "CRG of 2 + 4 · Csiz bytes" => Main(F2Seg(0xFF63, [.. Enumerable.Repeat((byte)0, 12)])),
            // ITU-T T.800, A.4.2 and Table A.5: Psot 0 only in the last tile-part of the codestream; TPsot from 0 to 254
            "Psot 0 in the first of two tile-parts" => WithoutLength(twoParts),
            "two tile-parts" => twoParts,
            "256 tile-parts" => F2Codestream(new F2Image { Split = [6, .. Enumerable.Repeat(0, 255)] }),
            "255 tile-parts" => F2Codestream(new F2Image { Split = [6, .. Enumerable.Repeat(0, 254)] }),
            // ITU-T T.800, A.8.1 and Table A.40: SOP only where Scod allows it, Lsop 4
            "SOP without the bit of Scod" => Patched(withSop, FbFind(withSop, 0xFF52).At + 4, 0),
            "SOP of length 5" => Patched(withSop, Array.IndexOf(withSop, (byte)0x91, FbFind(withSop, 0xFF93).At + 2) + 2, 5),
            "SOP" => withSop,
            // ITU-T T.800, A.7.4 and A.7.5: each PPM and each PPT segment ends with a complete packet header — and with a complete Nppm
            "PPM ending inside a packet header" => FbSplit(F2Codestream(new F2Image { Headers = 2 }), 0xFF60, 4 + header0 - 1),
            "PPM ending inside Nppm" => FbSplit(F2Codestream(new F2Image { Headers = 2 }), 0xFF60, 2),
            "PPM ending behind a packet header" => FbSplit(F2Codestream(new F2Image { Headers = 2 }), 0xFF60, 4 + header0),
            "PPT ending inside a packet header" => FbSplit(F2Codestream(new F2Image { Headers = 1 }), 0xFF61, header0 - 1),
            "PPT ending behind a packet header" => FbSplit(F2Codestream(new F2Image { Headers = 1 }), 0xFF61, header0),
            // ITU-T T.800, B.12.3: a progression order change stands in the header of a tile-part before the packets it describes
            "POC behind the first packet of its volume" => Pocs([7, 5]),
            "POC before the packets of its volume" => Pocs([6, 6]),
            _ => throw new ArgumentException(kind),
        };
    }

    /// <summary>
    /// ITU-T T.800, A.4.2 to A.9.2, B.12.3 and E.1.1.1: a codestream breaks a rule of its segments the decoder can read past — it is read as the
    /// codestream that keeps the rule and reported as damaged (S-A A127, S-A A147, S-A A321). Before, a segment of coding or quantization between SOC
    /// and SIZ refused the codestream, a COD, COC or QCC without its precinct sizes or step sizes refused it or was read with the bytes behind
    /// it, Psot 0 before the last tile-part took the next tile-parts into its body, and the other breaks counted as whole. Where the drawing
    /// changes, the three reference readers were measured (tools/normabgleich/proben/lesetoleranzen_m2f_codestrom.py: one draws the segments
    /// before SIZ and the short COD and COC as here, two refuse them; two lose parts of the image with Psot 0 in front or SOP without the bit of
    /// Scod); none of these codestreams occurs in the test collection (docs/FEHLERGEDAECHTNIS.md, No. 1549).
    /// </summary>
    [Theory]
    [InlineData("COD before SIZ", "plain")]
    [InlineData("QCD before SIZ", "plain")]
    [InlineData("TLM before SIZ", "TLM behind SIZ")]
    [InlineData("PLM before SIZ", "PLM behind SIZ")]
    [InlineData("CAP behind COD", "CAP right behind SIZ")]
    [InlineData("COD in the tile-part header without its precinct sizes", "plain")]
    [InlineData("COC without its precinct sizes", "plain")]
    [InlineData("COC with a byte too many", "COC as COD")]
    [InlineData("COD with a byte too many", "plain")]
    [InlineData("QCC of style 2 without a value", "plain")]
    [InlineData("QCD with a value beyond the sub-bands", "plain")]
    [InlineData("QCD of style 2 with an odd byte", "irreversible")]
    [InlineData("QCD of style 1 with two values", "QCD of style 1")]
    [InlineData("derived exponent below 0", "derived exponents from 0")]
    [InlineData("RGN with a byte too many", "RGN")]
    [InlineData("component transformation with two components", "two components")]
    [InlineData("TLM of 5 bytes", "TLM of 6 bytes")]
    [InlineData("TLM with part of an entry", "TLM with whole entries")]
    [InlineData("TLM with ST 3", "TLM with whole entries")]
    [InlineData("PLM of 3 bytes", "PLM of 4 bytes")]
    [InlineData("PLT of 3 bytes", "PLT of 4 bytes")]
    [InlineData("COM of 4 bytes", "COM of 5 bytes")]
    [InlineData("COM of 4 bytes in a tile-part header", "COM of 5 bytes in a tile-part header")]
    [InlineData("CRG of 6 bytes", "CRG of 2 + 4 · Csiz bytes")]
    [InlineData("Psot 0 in the first of two tile-parts", "two tile-parts")]
    [InlineData("256 tile-parts", "255 tile-parts")]
    [InlineData("SOP without the bit of Scod", "SOP")]
    [InlineData("SOP of length 5", "SOP")]
    [InlineData("PPM ending inside a packet header", "PPM ending behind a packet header")]
    [InlineData("PPM ending inside Nppm", "PPM ending behind a packet header")]
    [InlineData("PPT ending inside a packet header", "PPT ending behind a packet header")]
    [InlineData("POC behind the first packet of its volume", "POC before the packets of its volume")]
    public void Fb_Codestream_RuleBroken_ReadAsItsCounterpartAndReported(string broken, string kept)
    {
        var expected = F2Clean(FbCodestream(kept));
        var read = F2Decode(FbCodestream(broken));
        Assert.NotNull(read);
        Assert.Equal(expected, read.Value.Planes);
        Assert.True(read.Value.Truncated);
    }

    /// <summary>
    /// ITU-T T.800, B.11, sentences 4–6: a codestream may be cut inside its last packets; where the packet headers stand in the bit stream the
    /// data of a code-block simply ends — read and not reported. Where they stand in PPT, the header still promises the bytes cut away: reported
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1549).
    /// </summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void Fb_LastPacketCut_HeadersInTheBitStream_NotReported_InPpt_Reported(int headers, bool reported)
    {
        var (main, parts) = F2Pieces(new F2Image { Headers = headers });
        var last = parts[^1][..^2];
        BinaryPrimitives.WriteInt32BigEndian(last.AsSpan(6), last.Length);
        var read = F2Decode([.. main, .. last, 0xFF, 0xD9]);
        Assert.NotNull(read);
        Assert.Equal(reported, read.Value.Truncated);
    }
}
