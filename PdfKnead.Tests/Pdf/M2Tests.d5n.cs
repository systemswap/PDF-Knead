using PdfKnead.Core.Pdf.Filters.Jbig2;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list d5, tests written from the sentences of ITU-T T.88 (08/2018) where the tests of the list d5 leave a part of a
/// sentence open: the MMR-coded collective bitmap of a height class (6.5.9), the export of input symbols (6.5.10) and a colour palette segment
/// whose data break 6.8.4. The streams are built with the helpers of the lists d4 and d5.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>
    /// <paramref name="mmr"/> (MMR data of <see cref="D4Mmr"/>, ending with EOFB) without its EOFB: the bytes up to the last bit of the last row.
    /// The bits behind it in the last byte are the leading zeros of EOFB, as the padding of ITU-T T.88, 6.2.6 would be.
    /// </summary>
    private static byte[] D5nWithoutEofb(byte[] mmr)
    {
        var last = mmr.Length * 8 - 1;
        while ((mmr[last / 8] >> (7 - last % 8) & 1) == 0) last--;   // EOFB ends with a 1 bit
        var rowBits = last + 1 - 24;
        return mmr[..((rowBits + 7) / 8)];
    }

    /// <summary>
    /// A symbol dictionary segment (ITU-T T.88, 7.4.2, 6.5) with Huffman coding and no refinement whose height classes come in the order given,
    /// heights growing (table B.4), the widths of a class growing (table B.2, OOB at its end), each class's collective bitmap MMR-coded and its
    /// size in BMSIZE (table B.1), the next field on the byte behind it (6.5.9 steps 2 and 5); every symbol exported (runs 0 and n, 6.5.10).
    /// With <paramref name="eofb"/> false the MMR data end without EOFB.
    /// </summary>
    private static byte[] D5nMmrDictionary(bool eofb, params D4Bitmap[][] classes)
    {
        var bits = new D4Bits();
        int height = 0, count = 0;
        foreach (var symbols in classes)
        {
            var classHeight = symbols[0].Height;
            bits.Code(D4B4(classHeight - height));
            height = classHeight;
            var width = 0;
            foreach (var symbol in symbols)
            {
                Assert.Equal(classHeight, symbol.Height);
                bits.Code(D4B2(symbol.Width - width));
                width = symbol.Width;
            }
            bits.Code(D4B2Oob);
            var collective = new D4Bitmap(symbols.Sum(s => s.Width), classHeight);
            var x = 0;
            foreach (var symbol in symbols)
            {
                D4Draw(collective, symbol, x, 0, 4);
                x += symbol.Width;
            }
            var mmr = eofb ? D4Mmr(collective) : D5nWithoutEofb(D4Mmr(collective));
            Assert.InRange(mmr.Length, 1, 271);
            bits.Code(D4B1(mmr.Length)).Bytes(mmr);
            count += symbols.Length;
        }
        bits.Code(D4B1(0)).Code(D4B1(count));
        return [0x00, 0x01, .. D4U32(count), .. D4U32(count), .. bits.ToArray()];
    }

    /// <summary>
    /// ITU-T T.88, 6.5.9, sentences 1–14 and 19: in a Huffman symbol dictionary without refinement a BMSIZE other than 0 says that the collective
    /// bitmap of the height class is MMR-coded in BMSIZE bytes (Table 19: GBW TOTWIDTH, GBH HCHEIGHT); its symbols are its columns by their
    /// widths, and the next height class starts on the byte behind those BMSIZE bytes. Two height classes of two symbols each, both MMR-coded,
    /// once with EOFB and once without it, as ITU-T T.88, 6.2.6 allows where the byte count is known: the four symbols as coded, no deviation.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void D5nSymbolDictionary_MmrCollectiveBitmaps_SplitByTheWidths(bool eofb)
    {
        D4Bitmap[] low = [D4Bitmap.Of("X..X", ".XX.", "XX.X"), D4Bitmap.Of("XXX..X", "X.X.X.", "..XXXX")];
        D4Bitmap[] high =
        [
            D4Bitmap.Of("X.X", ".X.", "XXX", "..X", "X.."),
            D4Bitmap.Of("XX..X.X", ".X.X.X.", "X..XXX.", "XXXX..X", ".....XX"),
        ];
        var data = D5nMmrDictionary(eofb, low, high);
        var budget = new Jbig2Budget();
        var dictionary = Jbig2Regions.SymbolDictionary(data, 0, data.Length, [], new Queue<Jbig2Huffman>(), null, budget);
        Assert.Empty(budget.Deviations);
        D4Bitmap[] expected = [.. low, .. high];
        Assert.Equal(expected.Length, dictionary.Symbols.Count);
        for (var i = 0; i < expected.Length; i++)
        {
            var symbol = dictionary.Symbols[i];
            Assert.Equal((expected[i].Width, expected[i].Height), (symbol.Width, symbol.Height));
            var rows = string.Join('\n', Enumerable.Range(0, symbol.Height).Select(y =>
                string.Concat(Enumerable.Range(0, symbol.Width).Select(x => symbol.Get(x, y) == 1 ? 'X' : '.'))));
            Assert.Equal(expected[i].ToString(), rows);
        }
    }

    /// <summary>
    /// ITU-T T.88, 6.5.10, sentences 1–5: a dictionary may export its input symbols as well as its new ones, one export flag for each of them
    /// in the order input symbols, then new symbols, 1 for exported. A dictionary with one input symbol and two new ones whose flags are 1, 0,
    /// 1 (the runs 0, 1, 1, 1) exports the input symbol and the second new symbol, SDNUMEXSYMS 2; a text region that refers to it alone draws
    /// them as its symbols 0 and 1, and nothing is reported.
    /// </summary>
    [Fact]
    public void D5nSymbolDictionary_ExportsAnInputSymbol_AndLeavesANewOneOut()
    {
        var input = D5Bitmap.Of("##.", "#.#", ".##");
        var left = D5Bitmap.Of("#..#", ".##.", "#..#");
        var kept = D5Bitmap.Of("###.#", "#...#", "#.###");
        var coder = new D5Arith();
        coder.Int("IADH", 3).Int("IADW", 4).Generic(left, 0, D5NominalAt).Int("IADW", 1).Generic(kept, 0, D5NominalAt).Int("IADW", null);
        coder.Int("IAEX", 0).Int("IAEX", 1).Int("IAEX", 1).Int("IAEX", 1);
        byte[] dictionary = [0x00, 0x00, .. D5NominalAt.Select(v => (byte)(sbyte)v), .. D5U32(2), .. D5U32(2), .. coder.Finish()];
        D5Bitmap[] exported = [input, kept];
        (int, int)[] placed = [(0, 1), (1, 6)];
        byte[] stream =
        [
            .. D5PageInfo(16, 4), .. D5Segment(1, 0, D5Dictionary(input)), .. D5Segment(2, 0, dictionary, 1),
            .. D5Segment(3, 6, D5TextLine(16, 4, exported, placed), 2),
        ];
        var (image, truncated, deviations) = D5Decode(stream, 16, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(D5Expected(16, 4, exported, placed), image);
    }

    /// <summary>
    /// ITU-T T.88, 6.8.4, sentences 1–3: the data of a colour palette segment are CPNVALS colour values of CPNCOMP fields of CPCOMPLEN bytes each.
    /// A palette that names three values of three one-byte components but holds the bytes of two breaks this; the segment only matters for
    /// regions with the colour extension, which PDF does not allow (ISO 32000-2, 7.4.7): passed over, the bilevel generic region behind it the
    /// same as without it, undamaged, the segment noted (S-A A319).
    /// </summary>
    [Fact]
    public void D5nColourPalette_FewerValuesThanItNames_IsPassedOver()
    {
        var bitmap = D5Bitmap.Noise(16, 8, 11);
        byte[] palette = [0x00, 3, 1, .. D5U32(3), 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF];   // 7.4.16.1: flags, CPNCOMP, CPCOMPLEN, CPNVALS 3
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
