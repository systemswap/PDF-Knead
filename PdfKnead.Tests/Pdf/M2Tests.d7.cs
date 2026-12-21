using System.Text;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters.Jbig2;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// ITU-T T.88 (08/2018), the text region segment (7.4.3), the pattern dictionary segment (7.4.4) and the halftone region segment (7.4.5):
/// read as coded, read from streams that break them, and kept byte for byte when a file holding such a stream is saved or compressed.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>Two symbols of the text regions of this part, in the order of their dictionary: 3 × 1, then 2 × 2.</summary>
    private static readonly D5Bitmap[] D7Symbols = [D5Bitmap.Of("#.#"), D5Bitmap.Of("##", "#.")];

    /// <summary>
    /// A page of <paramref name="width"/> × <paramref name="height"/>, the dictionary of <see cref="D7Symbols"/> and the text region
    /// <paramref name="text"/> referring to it.
    /// </summary>
    private static byte[] D7TextPage(int width, int height, byte[] text) =>
        [.. D5PageInfo(width, height), .. D5Segment(1, 0, D5Dictionary(D7Symbols)), .. D5Segment(2, 6, text, 1)];

    /// <summary>
    /// ITU-T T.88, 7.4.3.1.1, sentences 6–11, 13–21 and 24–27 (with 6.4.5): LOGSBSTRIPS 3 makes strips of 8 pixels; the start of each strip
    /// moves by DT × 8, and each instance lies at T = STRIPT + CURT with CURT coded by IAIT. Three instances in two strips, the reference
    /// corner at the top left, give the image as coded.
    /// </summary>
    [Fact]
    public void D7_TextRegion_StripsOfEightPixels_AsCoded()
    {
        var coder = new D5Arith();
        coder.Int("IADT", 0).Int("IADT", 0)
            .Int("IAFS", 1).Int("IAIT", 5).Id(1, 1)                       // the 2 × 2 symbol at (1, 5)
            .Int("IADS", 2).Int("IAIT", 7).Id(1, 0).Int("IADS", null)     // S 2 + 2: the 3 × 1 symbol at (4, 7)
            .Int("IADT", 1).Int("IAFS", 2).Int("IAIT", 3).Id(1, 1)        // STRIPT 8, S 1 + 2: the 2 × 2 symbol at (3, 11)
            .Int("IADS", null);
        byte[] text = [.. D5RegionInfo(16, 16), 0x00, 0x1C, .. D5U32(3), .. coder.Finish()];
        var expected = new D5Bitmap(16, 16).Draw(D7Symbols[1], 1, 5).Draw(D7Symbols[0], 4, 7).Draw(D7Symbols[1], 3, 11);
        var (image, truncated, deviations) = D5Decode(D7TextPage(16, 16, text), 16, 16);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(expected.PdfBits(), image);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.3.1.1, sentences 12 and 38–40, and 7.4.3.1.3, sentences 1–9: with SBREFINE 1 and SBRTEMPLATE 1 the refinement uses
    /// template 1, the header has no refinement AT field, and SBNUMINSTANCES follows the flags. A refined instance (RDW 1, the reference
    /// at GRREFERENCEDX 0) and a plain one give the image as coded.
    /// </summary>
    [Fact]
    public void D7_TextRegion_RefinementWithTemplateOne_AsCoded()
    {
        var refined = D5Bitmap.Of("###", "#.#");
        var coder = new D5Arith();
        coder.Int("IADT", 0).Int("IADT", 0).Int("IAFS", 0).Id(1, 1).Int("IARI", 1)
            .Int("IARDW", 1).Int("IARDH", 0).Int("IARDX", 0).Int("IARDY", 0).Refine(refined, D7Symbols[1], 0, 0, 1)
            .Int("IADS", 2).Id(1, 0).Int("IARI", 0).Int("IADS", null);
        byte[] text = [.. D5RegionInfo(16, 4), 0x80, 0x12, .. D5U32(2), .. coder.Finish()];
        var expected = new D5Bitmap(16, 4).Draw(refined, 0, 0).Draw(D7Symbols[0], 4, 0);
        var (image, truncated, deviations) = D5Decode(D7TextPage(16, 4, text), 16, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(expected.PdfBits(), image);
    }

    /// <summary>The instances of the text regions of <see cref="D7_TextRegion_RefinementTemplateWithoutRefinement_ChangesNothing"/>.</summary>
    private static readonly (int Id, int X)[] D7Line = [(1, 0), (0, 4), (1, 9)];

    /// <summary>
    /// ITU-T T.88, 7.4.3.1.1, sentences 12 and 38–40: SBRTEMPLATE has no meaning without refinement. Set with SBREFINE 0 it changes nothing:
    /// passed over (S-A A319), the image as without it.
    /// </summary>
    [Fact]
    public void D7_TextRegion_RefinementTemplateWithoutRefinement_ChangesNothing()
    {
        var (plain, _, _) = D5Decode(D7TextPage(16, 4, D5TextLine(16, 4, D7Symbols, D7Line)), 16, 4);
        Assert.Equal(D5Expected(16, 4, D7Symbols, D7Line), plain);
        var (image, truncated, _) = D5Decode(D7TextPage(16, 4, D5TextLine(16, 4, D7Symbols, D7Line, 0x8010)), 16, 4);
        Assert.False(truncated);
        Assert.Equal(plain, image);
    }

    /// <summary>The instance of <see cref="D6HuffmanText"/> with refinement: as <see cref="D6PlainInstance"/>, with RI 0 behind the ID.</summary>
    private const string D7InstanceWithoutRefinement = "0 0 000000000 0 0 01";

    /// <summary>
    /// ITU-T T.88, 7.4.3.1.2, sentences 25–30, 32–37, 39–44, 46–51 and 53–55: SBHUFFRDW, SBHUFFRDH, SBHUFFRDX and SBHUFFRDY take 0, 1 or 3, never
    /// 2. With the standard tables (0) the region is drawn; with 2 in one of them it is refused as damage — taken as a table segment, it
    /// would shift every later table onto another field.
    /// </summary>
    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    public void D7_HuffmanTextRegion_RefinementTableSelectionTwo_IsRefused(int shift)
    {
        byte[] Stream(int huffFlags) =>
            [.. D5PageInfo(8, 4), .. D5Segment(1, 0, D5BlackDot()), .. D5Segment(2, 6, D6HuffmanText(0x8013, huffFlags, D7InstanceWithoutRefinement), 1)];
        var (image, truncated, _) = D5Decode(Stream(0), 8, 4);
        Assert.False(truncated);
        Assert.Equal(0x7F, image[0]);

        (image, truncated, _) = D5Decode(Stream(2 << shift), 8, 4);
        Assert.True(truncated);
        Assert.All(image, b => Assert.Equal(0xFF, b));
    }

    /// <summary>
    /// ITU-T T.88, 7.4.3.1.2, sentences 31, 38, 45, 52, 56 and 57: without refinement the selections of the refinement tables and of
    /// SBHUFFRSIZE are 0, and bit 15 is reserved. Set — a selection 3 with a table segment referred to — they change nothing: passed over
    /// (S-A A319), the symbol drawn as without them.
    /// </summary>
    [Theory]
    [InlineData(0x00C0)]
    [InlineData(0x3F00)]
    [InlineData(0x4000)]
    [InlineData(0x8000)]
    public void D7_HuffmanTextRegion_RefinementFieldsWithoutRefinement_ChangeNothing(int added)
    {
        byte[] stream =
        [
            .. D5PageInfo(8, 4), .. D5Segment(1, 0, D5BlackDot()), .. D5Segment(2, 53, D6Table(0)),
            .. D5Segment(3, 6, D6HuffmanText(0x0011, added, D6PlainInstance), 1, 2),
        ];
        var (image, truncated, _) = D5Decode(stream, 8, 4);
        Assert.False(truncated);
        Assert.Equal(0x7F, image[0]);
    }

    /// <summary>
    /// Page 8 × 4, the dictionary of one black dot (segment 1), the table segments <paramref name="tables"/> (segments 2 on) and a Huffman text
    /// region referring to all of them with SBHUFFFS 3, its instance coding FS as <paramref name="fs"/>.
    /// </summary>
    private static byte[] D7PageOfTables(string fs, params byte[][] tables)
    {
        var segments = new List<byte>([.. D5PageInfo(8, 4), .. D5Segment(1, 0, D5BlackDot())]);
        for (var i = 0; i < tables.Length; i++) segments.AddRange(D5Segment(2 + i, 53, tables[i]));
        byte[] referred = [1, .. Enumerable.Range(2, tables.Length).Select(n => (byte)n)];
        segments.AddRange(D5Segment(2 + tables.Length, 6, D6HuffmanText(0x0011, 0x0003, $"0 0 {fs} 0 01"), referred));
        return [.. segments];
    }

    /// <summary>
    /// ITU-T T.88, 7.4.3.1.6, sentences 4, 14 and 15, and 7.3.1, sentence 5: the tables a text region selects with 3 are those of the table
    /// segments it refers to, in order, at most eight, the one for SBHUFFFS without OOB. The table as needed draws the symbol; tables
    /// beyond (nine in all) change nothing and are noted (S-A A319); a missing table and an OOB coded for FS are refused as damage. A table
    /// for DS without OOB: <see cref="Jbig2DeviationTests.TextRegion_DsTableWithoutOutOfBand_IsReported"/>.
    /// </summary>
    [Fact]
    public void D7_HuffmanTextRegion_TablesOfTheSegmentsReferredTo()
    {
        var (image, truncated, deviations) = D5Decode(D7PageOfTables("0", D6Table(0)), 8, 4);
        Assert.False(truncated);
        Assert.Empty(deviations);
        Assert.Equal(0x7F, image[0]);

        (image, truncated, deviations) = D5Decode(D7PageOfTables("0", [D6Table(0), .. Enumerable.Range(1, 8).Select(i => D6Table(i))]), 8, 4);
        Assert.False(truncated);
        Assert.Equal(["tables"], deviations);
        Assert.Equal(0x7F, image[0]);

        (_, truncated, _) = D5Decode(D7PageOfTables("0"), 8, 4);
        Assert.True(truncated);
        (_, truncated, _) = D5Decode(D7PageOfTables("1", D6Table(0, oob: true)), 8, 4);
        Assert.True(truncated);
    }

    /// <summary>The prefix codes of <paramref name="lengths"/> as ITU-T T.88, B.3 assigns them; null where the length is 0.</summary>
    private static string?[] D7Codes(int[] lengths)
    {
        var max = lengths.Max();
        var counts = new int[max + 1];
        foreach (var length in lengths)
            if (length > 0) counts[length]++;
        var codes = new string?[lengths.Length];
        long first = 0;
        for (var length = 1; length <= max; length++)
        {
            first = (first + counts[length - 1]) * 2;
            var code = first;
            for (var i = 0; i < lengths.Length; i++)
                if (lengths[i] == length) codes[i] = Convert.ToString(code++, 2).PadLeft(length, '0');
        }
        return codes;
    }

    /// <summary>
    /// Reads the symbol ID table <paramref name="table"/> of <paramref name="symbols"/> symbols (ITU-T T.88, 7.4.3.1.7) followed by the codes of
    /// every symbol with a code, and checks that the table ends on the byte boundary behind its bits and each code gives its symbol.
    /// </summary>
    private static void D7CheckSymbolIdTable(D5Bits table, int[] lengths)
    {
        var codes = D7Codes(lengths);
        var bits = table.ToArray();
        var symbolsWithCodes = Enumerable.Range(0, lengths.Length).Where(i => codes[i] is not null).ToArray();
        var data = new D5Bits();
        foreach (var i in symbolsWithCodes) data.Code(codes[i]!);
        byte[] stream = [.. bits, .. data.ToArray()];
        var reader = new Jbig2BitReader(stream, 0, stream.Length);
        var huffman = Jbig2Regions.SymbolIdTable(reader, lengths.Length);
        Assert.Equal(bits.Length, reader.BytePosition);
        foreach (var i in symbolsWithCodes) Assert.Equal(i, huffman.Value(reader));
    }

    /// <summary>
    /// ITU-T T.88 (08/2018), 7.4.3.1.7, Table 32 — Table 29 in the 2000 edition — (rows RUNCODE0 to RUNCODE19): each of the run codes 0 to 19 gives the symbol its value as its code
    /// length. Twenty symbols of the lengths 0 to 19, each from its run code, get the codes of B.3, and the length 0 none.
    /// </summary>
    [Fact]
    public void D7_SymbolIdTable_RunCodesZeroToNineteen_AreTheirLengths()
    {
        int[] runLengths = [.. Enumerable.Range(0, 35).Select(i => i < 20 ? 5 : 0)];
        var runCodes = D7Codes(runLengths);
        var table = new D5Bits();
        foreach (var length in runLengths) table.Value(length, 4);
        int[] lengths = [.. Enumerable.Range(0, 20)];
        foreach (var length in lengths) table.Code(runCodes[length]!);
        D7CheckSymbolIdTable(table, lengths);
    }

    /// <summary>
    /// ITU-T T.88 (08/2018), 7.4.3.1.7, Table 32 — Table 29 in the 2000 edition — (rows RUNCODE20 to RUNCODE34): the run codes 20 to 31 give the lengths 20 to 31; RUNCODE32 repeats the
    /// previous length 3 to 6 times, RUNCODE33 gives 3 to 10 and RUNCODE34 11 to 138 lengths 0, each with its extra bits. Each at its least
    /// and greatest count, the table ending inside a byte, gives the lengths of B.3 and the reader on the next byte boundary.
    /// </summary>
    [Fact]
    public void D7_SymbolIdTable_LongCodesAndRepeats()
    {
        int[] runLengths = [.. Enumerable.Range(0, 35).Select(i => i >= 20 ? 4 : 0)];
        var runCodes = D7Codes(runLengths);
        var table = new D5Bits();
        foreach (var length in runLengths) table.Value(length, 4);
        var lengths = new List<int>();
        table.Code(runCodes[20]!).Code(runCodes[32]!).Value(0, 2);   // 20, then three more
        lengths.AddRange(Enumerable.Repeat(20, 4));
        table.Code(runCodes[21]!).Code(runCodes[32]!).Value(3, 2);   // 21, then six more
        lengths.AddRange(Enumerable.Repeat(21, 7));
        for (var length = 22; length <= 31; length++)
        {
            table.Code(runCodes[length]!);
            lengths.Add(length);
        }
        table.Code(runCodes[33]!).Value(0, 3).Code(runCodes[33]!).Value(7, 3);    // 3 and 10 zeros
        table.Code(runCodes[34]!).Value(0, 7).Code(runCodes[34]!).Value(127, 7);  // 11 and 138 zeros
        lengths.AddRange(Enumerable.Repeat(0, 3 + 10 + 11 + 138));
        Assert.NotEqual(0, table.Count % 8);
        D7CheckSymbolIdTable(table, [.. lengths]);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.4.1.1, sentence 9: the bits 3–7 of the pattern dictionary flags are reserved. Set, they change nothing in the patterns:
    /// passed over (S-A A319), the halftone region as without them. Sentence 8 (HDTEMPLATE with HDMMR 1):
    /// <see cref="Jbig2DeviationTests.WhatChangesNothing_IsPassedOverInSilence"/>.
    /// </summary>
    [Theory]
    [InlineData(0x08)]
    [InlineData(0x80)]
    [InlineData(0xF8)]
    public void D7_PatternDictionary_ReservedBits_ChangeNothing(int added)
    {
        var (image, truncated, _) = D5Decode(D7HalftonePage(D6Patterns(0x01 | added), 0, 2, 1), 8, 4);
        Assert.False(truncated);
        Assert.Equal(0x03, image[0]);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.4.1.3, sentence 3: HDPH is greater than 0. Patterns of height 0 are empty, and a halftone region on them draws nothing
    /// of what was meant: reported (S-A A318). The width 0 (7.4.4.1.2, sentence 3):
    /// <see cref="Jbig2DeviationTests.Halftone_ValuesTheNormLeavesOpen_AreReported"/>.
    /// </summary>
    [Fact]
    public void D7_PatternDictionary_HeightZero_IsReported()
    {
        var (_, truncated, deviations) = D5Decode(D7HalftonePage(D6Patterns(height: 0), 0, 2, 1), 8, 4);
        Assert.True(truncated);
        Assert.Contains("pattern-size", deviations);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.5.1.1, sentences 11 and 14: with HMMR 1, HTEMPLATE and HENABLESKIP are 0 — the skip mask belongs to arithmetic coding.
    /// Set, on a grid with a cell outside the region, they change nothing: passed over (S-A A319), the region as without them.
    /// </summary>
    [Theory]
    [InlineData(0x02)]
    [InlineData(0x06)]
    [InlineData(0x08)]
    public void D7_Halftone_TemplateAndSkipWithMmr_ChangeNothing(int added)
    {
        byte[] Stream(int flags) => D7HalftonePage(D6Patterns(), flags, 2, 1, 2);
        var (plain, plainTruncated, _) = D5Decode(Stream(0), 8, 4);
        Assert.False(plainTruncated);
        Assert.Equal(0x03, plain[0]);
        var (image, truncated, _) = D5Decode(Stream(added), 8, 4);
        Assert.False(truncated);
        Assert.Equal(plain, image);
    }

    /// <summary>A JBIG2 stream of page 1 that breaks the rule named by <paramref name="rule"/>, and the size of its page.</summary>
    private static (byte[] Stream, int Width, int Height) D7Foreign(string rule) => rule switch
    {
        "7.4.3.1.1 SBRTEMPLATE" => (D7TextPage(16, 4, D5TextLine(16, 4, D7Symbols, D7Line, 0x8010)), 16, 4),
        "7.4.3.1.2 SBHUFFFS" => (D7HuffmanPage(0x0011, 0x0002, D6PlainInstance), 8, 4),
        "7.4.3.1.2 SBHUFFRDW" => (D7HuffmanPage(0x8013, 2 << 6, D7InstanceWithoutRefinement), 8, 4),
        "7.4.3.1.2 SBHUFFRDY" => (D7HuffmanPage(0x8013, 2 << 12, D7InstanceWithoutRefinement), 8, 4),
        "7.4.3.1.2 without refinement" => (D7HuffmanPage(0x0011, 0x80C0, D6PlainInstance), 8, 4),
        "7.4.3.1.6" => (D7PageOfTables("0"), 8, 4),
        "7.4.4.1.1" => (D7HalftonePage(D6Patterns(0xF9), 0, 2, 1), 8, 4),
        "7.4.4.1.2" => (D7HalftonePage(D6Patterns(width: 0), 0, 2, 1), 8, 4),
        "7.4.4.1.3" => (D7HalftonePage(D6Patterns(height: 0), 0, 2, 1), 8, 4),
        _ => (D7HalftonePage(D6Patterns(), 0x0A, 2, 1, 2), 8, 4),
    };

    /// <summary>Page 8 × 4, the dictionary of one black dot and a Huffman text region on it (<see cref="D6HuffmanText"/>).</summary>
    private static byte[] D7HuffmanPage(int flags, int huffFlags, string instance) =>
        [.. D5PageInfo(8, 4), .. D5Segment(1, 0, D5BlackDot()), .. D5Segment(2, 6, D6HuffmanText(flags, huffFlags, instance), 1)];

    /// <summary>Page 8 × 4, the pattern dictionary <paramref name="patterns"/> and a halftone region on it with the grey values <paramref name="grays"/>.</summary>
    private static byte[] D7HalftonePage(byte[] patterns, int halftoneFlags, params int[] grays) =>
        [.. D5PageInfo(8, 4), .. D5Segment(1, 16, patterns), .. D5Segment(2, 22, D6Halftone(halftoneFlags, grays), 1)];

    /// <summary>
    /// The foreign side of ITU-T T.88, 7.4.3.1.1 (sentences 12, 38–40), 7.4.3.1.2 (sentences 7–57), 7.4.3.1.6 (sentences 4, 14, 15), 7.4.4.1.1
    /// (sentences 8, 9), 7.4.4.1.2 and 7.4.4.1.3 (sentence 3 each) and 7.4.5.1.1 (sentences 11, 14): an image XObject whose JBIG2 stream breaks
    /// the rule is kept byte for byte, with its filter, when the file is saved and when it is compressed.
    /// </summary>
    [Theory]
    [InlineData("7.4.3.1.1 SBRTEMPLATE")]
    [InlineData("7.4.3.1.2 SBHUFFFS")]
    [InlineData("7.4.3.1.2 SBHUFFRDW")]
    [InlineData("7.4.3.1.2 SBHUFFRDY")]
    [InlineData("7.4.3.1.2 without refinement")]
    [InlineData("7.4.3.1.6")]
    [InlineData("7.4.4.1.1")]
    [InlineData("7.4.4.1.2")]
    [InlineData("7.4.4.1.3")]
    [InlineData("7.4.5.1.1")]
    public void D7_ForeignJbig2Stream_IsKeptByteForByte(string rule)
    {
        var (stream, width, height) = D7Foreign(rule);
        const string place = "q 100 0 0 100 50 50 cm /Im0 Do Q";
        var file = DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {place.Length} >>\nstream\n{place}\nendstream",
            $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceGray /BitsPerComponent 1 /Filter /JBIG2Decode " +
            $"/Length {stream.Length} >>\nstream\n{Encoding.Latin1.GetString(stream)}\nendstream");
        PdfSaveOptions[] saves =
        [
            new(),
            new() { Compression = CompressionSettings.For(CompressionPreset.Lossless), ImageCodec = Rendering.SkiaImageCodec.Instance },
            new() { Compression = CompressionSettings.For(CompressionPreset.Screen), ImageCodec = Rendering.SkiaImageCodec.Instance },
        ];
        foreach (var options in saves)
        {
            using var original = PdfDocument.Open(file);
            using var output = new MemoryStream();
            PdfWriter.Write(original, PageItem.From(original), output, options);
            using var copy = PdfDocument.Open(output.ToArray());
            var image = Assert.IsType<PdfStream>(copy.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im0")));
            Assert.Equal("JBIG2Decode", image.Dictionary.GetName(PdfName.Filter)?.Value);
            Assert.Equal(stream, copy.GetRawStreamData(image));
        }
    }
}
