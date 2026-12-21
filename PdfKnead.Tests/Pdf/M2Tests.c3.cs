using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list c3: ITU-T T.4, 4.2.1.3.2 and 4.2.1.3.3 (the modes of two-dimensional coding and their choice), the coding
/// examples of Figures 10 to 12, and ITU-T T.6, 2.2.3.1 and 2.2.4 (pass mode) — written from the sentences of the standard. Each case gives
/// a reference row and a coding row; PDF-Knead's encoder codes both, and the bits of the coding row are compared with the modes the standard
/// prescribes for it, then read back with the decoder.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>The codes of the two-dimensional modes (ITU-T T.4, Table 4).</summary>
    private static readonly Dictionary<string, string> C3Mode = new(StringComparer.Ordinal)
    {
        ["P"] = "0001",
        ["H"] = "001",
        ["V0"] = "1",
        ["VR1"] = "011",
        ["VR2"] = "000011",
        ["VR3"] = "0000011",
        ["VL1"] = "010",
        ["VL2"] = "000010",
        ["VL3"] = "0000010",
    };

    private const string C3Eofb = "000000000001" + "000000000001";

    /// <summary>A row with black = 1: the given pixel ranges (first and last pixel, counted from 0) black, the rest white.</summary>
    private static byte[] C3Row(int width, params (int From, int To)[] black)
    {
        var row = new byte[(width + 7) / 8];
        foreach (var (from, to) in black)
            for (var x = from; x <= to; x++) row[x >> 3] |= (byte)(0x80 >> (x & 7));
        return row;
    }

    /// <summary>A row from a picture of its pixels: „B“ black, „W“ white.</summary>
    private static byte[] C3Row(string pixels) =>
        C3Row(pixels.Length, [.. pixels.Select((c, i) => (c, i)).Where(p => p.c == 'B').Select(p => (p.i, p.i))]);

    private static string C3BitString(byte[] data) =>
        string.Concat(data.Select(b => Convert.ToString(b, 2).PadLeft(8, '0')));

    /// <summary>The codes of the named modes, with the run codes of a horizontal mode given as bits.</summary>
    private static string C3Codes(params string[] parts) =>
        string.Concat(parts.Select(p => C3Mode.TryGetValue(p, out var code) ? code : p));

    /// <summary>
    /// Codes the reference row and the coding row with PDF-Knead's Group 4 encoder and returns the bits that stand for the coding row: the
    /// bits behind those of the reference row coded alone, up to the EOFB. Also checks that the decoder reads both rows back as they were.
    /// </summary>
    private static string C3CodingRowBits(int width, byte[] reference, byte[] coding)
    {
        var rowBytes = (width + 7) / 8;
        byte[] both = [.. reference, .. coding];
        var alone = C3BitString(CcittEncoder.EncodeG4(reference, width, 1, rowBytes, blackIs1: true));
        var encoded = CcittEncoder.EncodeG4(both, width, 2, rowBytes, blackIs1: true);
        var two = C3BitString(encoded);
        var referenceLength = alone.IndexOf(C3Eofb, StringComparison.Ordinal);
        Assert.True(referenceLength >= 0, "kein EOFB hinter der Bezugszeile");
        Assert.StartsWith(alone[..referenceLength], two, StringComparison.Ordinal);
        var end = two.IndexOf(C3Eofb, referenceLength, StringComparison.Ordinal);
        Assert.True(end >= 0, "kein EOFB hinter der Kodierzeile");

        var d = new PdfDictionary();
        d.Set(PdfName.Filter, PdfName.Get("CCITTFaxDecode"));
        d.Set(PdfName.DecodeParms, TestPdf.Dict(("K", PdfInteger.Of(-1)), ("Columns", PdfInteger.Of(width)), ("Rows", PdfInteger.Of(2)),
            ("BlackIs1", PdfBoolean.True)));
        var read = StreamFilters.Decode(encoded, d);
        Assert.Equal(both, read.Data);
        Assert.False(read.Truncated);
        return two[referenceLength..end];
    }

    // ------------------------------------------------------------ pass mode

    /// <summary>
    /// ITU-T T.4, 4.2.1.3.2, sentences 1–14, and 4.2.1.3.3, sentences 18–28 and 31–36; ITU-T T.6, 2.2.3.1, sentences 1 and 2, and 2.2.4,
    /// sentences 1–5 (side Schreiben, Fall): where b2 lies to the left of a1 the pass mode is coded (0001), a0 then moves to the pixel below b2
    /// and keeps its colour, and the coding goes on from there. Rows of 8 pixels: under a black run 2–3 a white row codes as P, V(0); under two
    /// black runs 2–3 and 5–6 a white row as P, P, V(0); under the black run 2–3 a row black at 6–7 as P, VL(2), V(0) — the last only if a0
    /// stays white below b2.
    /// </summary>
    [Fact]
    public void C3_PassMode_CodedWhereB2LiesLeftOfA1()
    {
        Assert.Equal(C3Codes("P", "V0"), C3CodingRowBits(8, C3Row(8, (2, 3)), C3Row(8)));
        Assert.Equal(C3Codes("P", "P", "V0"), C3CodingRowBits(8, C3Row(8, (2, 3), (5, 6)), C3Row(8)));
        Assert.Equal(C3Codes("P", "VL2", "V0"), C3CodingRowBits(8, C3Row(8, (2, 3)), C3Row(8, (6, 7))));
    }

    // ------------------------------------------------------------ Figures 10 to 12

    /// <summary>
    /// ITU-T T.4, 4.2.5, sentences 1–3, with the coding examples of Figures 10 to 12 (the sentences counted with them under 4.4, sentences
    /// 5–8, 9–15 and 16–30, and 4.4.3, sentences 2–17) (side Schreiben): each example's reference and coding row, coded by PDF-Knead's
    /// encoder, give the modes the figure shows — vertical modes, pass mode and horizontal mode with its white and black run codes, at the start
    /// of a row (Figure 10), at the end of a row of 1728 pixels (Figure 11) and in the middle of rows (Figure 12) — and the decoder reads the
    /// codes back to the same pixels. Pixels are counted from 0.
    /// </summary>
    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    public void C3_CodingExamplesOfFigures10To12_TheModesTheFiguresShow(int figure)
    {
        const int w = 1728;
        var examples = figure switch
        {
            10 => new (int Width, byte[] Reference, byte[] Coding, string Expected)[]
            {
                (6, C3Row(6, (0, 5)), C3Row(6, (0, 5)), C3Codes("V0", "V0")),
                (5, C3Row(5, (1, 4)), C3Row(5, (0, 4)), C3Codes("VL1", "V0")),
                (7, C3Row(7, (0, 2)), C3Row(7), C3Codes("P", "V0")),
                (5, C3Row(5, (0, 4)), C3Row(5, (2, 4)), C3Codes("VR2", "V0")),
                // H: white run 0 (00110101), black run 3 (10)
                (11, C3Row(11, (9, 10)), C3Row(11, (0, 2), (10, 10)), C3Codes("H", "00110101", "10", "VR1", "V0")),
            },
            11 =>
            [
                (w, C3Row(w, (1724, 1727)), C3Row(w, (1724, 1727)), C3Codes("V0", "V0")),
                (w, C3Row(w, (1724, 1725)), C3Row(w, (1724, 1727)), C3Codes("V0", "VR2")),
                (w, C3Row(w, (1722, 1722)), C3Row(w, (1722, 1722), (1726, 1727)), C3Codes("V0", "V0", "VL2", "V0")),
                (w, C3Row(w, (1724, 1727)), C3Row(w, (1724, 1725)), C3Codes("V0", "VL2", "V0")),
                (w, C3Row(w, (1722, 1722), (1725, 1727)), C3Row(w, (1722, 1722)), C3Codes("V0", "V0", "VR3")),
                (w, C3Row(w, (1725, 1726)), C3Row(w), C3Codes("P", "V0")),
                // H: white 1718 (make-up 1664 011000, terminating 54 00100101), black 2 (11); H: white 2 (0111), black 6 (0010)
                (w, C3Row(w, (1700, 1727)), C3Row(w, (1718, 1719), (1722, 1727)),
                    C3Codes("H", "011000", "00100101", "11", "H", "0111", "0010")),
                // H: white 7 (1111), black 0 (0000110111)
                (w, C3Row(w, (1719, 1720), (1723, 1727)), C3Row(w, (1719, 1720)), C3Codes("V0", "V0", "H", "1111", "0000110111")),
            ],
            _ =>
            [
                (12, C3Row(12, (2, 4), (7, 9), (11, 11)), C3Row(12, (5, 7), (11, 11)), C3Codes("VR3", "VL2", "V0", "V0")),
                // H: white 0 (00110101), black 2 (11); H: white 7 (1111), black 2 (11)
                (12, C3Row(12, (4, 10)), C3Row(12, (0, 1), (9, 10)), C3Codes("H", "00110101", "11", "H", "1111", "11", "V0")),
                // H: white 3 (1000), black 4 (011)
                (25, C3Row("WBBWWBBWWWBBWWWWWWWWBBBBW"), C3Row("WBWWWWWWWBBBWWWBBBBWWWWWW"),
                    C3Codes("V0", "VL1", "P", "VL1", "V0", "H", "1000", "011", "P", "V0")),
            ],
        };
        for (var n = 0; n < examples.Length; n++)
        {
            var (width, reference, coding, expected) = examples[n];
            var actual = C3CodingRowBits(width, reference, coding);
            Assert.True(actual == expected, $"Abbildung {figure}, Beispiel {n + 1}: {actual} statt {expected}");
        }
    }
}
