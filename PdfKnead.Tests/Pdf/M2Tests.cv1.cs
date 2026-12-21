using System.Text;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Rendering;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, follow-up list cv1: ISO 32000-2, 7.4.6 (Rows and EndOfBlock of what PDF-Knead writes, the parameters of a cut
/// stencil mask, EncodedByteAlign with and without EOL) and ITU-T T.6, 2.2.4 (make-up codes in horizontal mode) — written from the sentences
/// of the standards, with rows coded by hand from the code tables of ITU-T T.4 (Tables 2, 3a, 3b) and the helpers of list c1. Helpers have
/// the prefix Cv1.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>EOFB: two EOLs (ITU-T T.6, 2.4.1.1; ISO 32000-2, 7.4.6, Table 11, EndOfBlock).</summary>
    private const string Cv1Eofb = C1Eol + C1Eol;

    private static string Cv1Bits(byte[] data) => string.Concat(data.Select(b => Convert.ToString(b, 2).PadLeft(8, '0')));

    /// <summary>A CCITTFaxDecode filter with exactly the given parameters (no /Columns added).</summary>
    private static PdfDictionary Cv1Filter(PdfDictionary parms)
    {
        var d = new PdfDictionary();
        d.Set(PdfName.Filter, PdfName.Get("CCITTFaxDecode"));
        d.Set(PdfName.DecodeParms, parms);
        return d;
    }

    /// <summary>A copy of the parameters with <paramref name="change"/> applied.</summary>
    private static PdfDictionary Cv1Copy(PdfDictionary parms, Action<PdfDictionary> change)
    {
        var copy = new PdfDictionary();
        foreach (var (key, value) in parms.Entries) copy.Set(key, value);
        change(copy);
        return copy;
    }

    /// <summary>Compares two images of 1-bit rows, ignoring the pad bits behind the last pixel of each row.</summary>
    private static void Cv1AssertSameRows(byte[] expected, byte[] actual, int width, int height)
    {
        var rowBytes = (width + 7) / 8;
        Assert.Equal(rowBytes * height, actual.Length);
        var lastMask = width % 8 == 0 ? 0xFF : (0xFF << (8 - width % 8)) & 0xFF;
        for (var y = 0; y < height; y++)
            for (var i = 0; i < rowBytes; i++)
            {
                var mask = i == rowBytes - 1 ? lastMask : 0xFF;
                Assert.True((expected[y * rowBytes + i] & mask) == (actual[y * rowBytes + i] & mask), $"Zeile {y}, Byte {i}");
            }
    }

    /// <summary>1-bit samples (1 = white with the default decoding): black bars that move by a pixel every few rows.</summary>
    private static byte[] Cv1Samples(int width, int height)
    {
        var rowBytes = (width + 7) / 8;
        var bits = new byte[rowBytes * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                if ((x + y / 5) % 13 >= 4) bits[y * rowBytes + (x >> 3)] |= (byte)(0x80 >> (x & 7));
        return bits;
    }

    // ------------------------------------------------------------ 7.4.6 Rows and EndOfBlock (writing)

    /// <summary>
    /// ISO 32000-2, 7.4.6, Table 11, sentences 41T–51T (side Schreiben, Fall): Rows is the height of the image in scan lines; with Rows 0
    /// or absent the data end with the end-of-block pattern; with EndOfBlock true (the default, which the writer leaves) the data end with
    /// EOFB for a negative K; with false the filter stops after Rows. Compressing a 1-bit image of 61 × 40 pixels as Group 4: the written
    /// /Columns and /Rows are its /Width and /Height, its data end with EOFB and zeros up to the byte boundary, and they decode to all 40
    /// rows, undamaged, as written, with EndOfBlock false and without /Rows — each time without the size of the image.
    /// </summary>
    [Fact]
    public void Cv1_CompressedAsGroup4_RowsAndColumnsOfTheImage_DataEndWithEofb()
    {
        const int w = 61, h = 40;
        var samples = Cv1Samples(w, h);
        var pdf = TestPdf.Simple(1, null);
        var image = pdf.Add(new PdfStream(TestPdf.Dict(("Type", TestPdf.N("XObject")), ("Subtype", TestPdf.N("Image")), ("Width", PdfInteger.Of(w)),
            ("Height", PdfInteger.Of(h)), ("ColorSpace", TestPdf.N("DeviceGray")), ("BitsPerComponent", PdfInteger.Of(1))), samples));
        var content = pdf.Add(TestPdf.FlateStream(Encoding.ASCII.GetBytes("q 61 0 0 40 72 100 cm /Im0 Do Q")));
        var page = (PdfDictionary)pdf.Get(5);
        page.Set(PdfName.Contents, TestPdf.Ref(content));
        page.Set(PdfName.Resources, TestPdf.Dict(("XObject", TestPdf.Dict(("Im0", TestPdf.Ref(image))))));
        using var original = PdfDocument.Open(pdf.Build());

        using var output = new MemoryStream();
        PdfWriter.Write(original, PageItem.From(original), output, new PdfSaveOptions
            { Compression = CompressionSettings.For(CompressionPreset.Lossless) with { BilevelCodec = BilevelMethod.G4 } });
        using var compressed = PdfDocument.Open(output.ToArray());
        var written = (PdfStream)compressed.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im0"))!;
        Assert.Equal("CCITTFaxDecode", written.Dictionary.GetName(PdfName.Filter)?.Value);
        var parms = written.Dictionary.GetDictionary(PdfName.DecodeParms)!;
        Assert.True(parms.GetInteger(PdfName.Get("K")) < 0);
        Assert.Equal(written.Dictionary.GetInteger(PdfName.Get("Width")), parms.GetInteger(PdfName.Get("Columns")));
        Assert.Equal(written.Dictionary.GetInteger(PdfName.Get("Height")), parms.GetInteger(PdfName.Get("Rows")));
        Assert.Equal(w, parms.GetInteger(PdfName.Get("Columns")));
        Assert.Equal(h, parms.GetInteger(PdfName.Get("Rows")));
        Assert.False(parms.Get(PdfName.Get("EndOfBlock")) is PdfBoolean { Value: false });

        // the end of the data: EOFB, then fewer than eight zeros up to the byte boundary
        var data = compressed.GetRawStreamData(written);
        var bits = Cv1Bits(data);
        var trimmed = bits.TrimEnd('0');
        Assert.True(bits.Length - trimmed.Length < 8, $"{bits.Length - trimmed.Length} Nullbits am Ende");
        Assert.EndsWith(Cv1Eofb, trimmed, StringComparison.Ordinal);

        foreach (var variant in new[]
                 {
                     parms,
                     Cv1Copy(parms, p => p.Set(PdfName.Get("EndOfBlock"), PdfBoolean.False)),
                     Cv1Copy(parms, p => p.Remove(PdfName.Get("Rows"))),
                 })
        {
            var read = StreamFilters.Decode(data, Cv1Filter(variant));
            Assert.False(read.Truncated);
            Cv1AssertSameRows(samples, read.Data, w, h);
        }
    }

    // ------------------------------------------------------------ 7.4.6 sentences 64 and 65 (a cut stencil mask)

    /// <summary>
    /// ISO 32000-2, 7.4.6, sentences 64 and 65 (side Schreiben, Fall): the values of the optional parameters of Table 11 given to the filter
    /// match those the data were encoded with. Cleaning up the hidden parts of images on a stencil mask of 20 × 12 bits drawn in a frame that
    /// shows its lower left quarter: the part is written anew as Group 4 — /K negative, /Columns and /Rows its /Width and /Height, /BlackIs1
    /// false — and its data, decoded with these values and EndOfBlock false, give all its rows, undamaged, with the bits of that quarter.
    /// </summary>
    [Fact]
    public void Cv1_CutStencilMask_ParametersMatchTheWrittenData()
    {
        const int w = 20, h = 12;
        var samples = Cv1Samples(w, h);
        var pdf = TestPdf.Simple(1, null);
        var mask = pdf.Add(new PdfStream(TestPdf.Dict(("Type", TestPdf.N("XObject")), ("Subtype", TestPdf.N("Image")), ("Width", PdfInteger.Of(w)),
            ("Height", PdfInteger.Of(h)), ("ImageMask", PdfBoolean.True), ("BitsPerComponent", PdfInteger.Of(1))), samples));
        pdf.Replace(4, TestPdf.FlateStream(Encoding.ASCII.GetBytes("q 300 100 50 50 re W n 0 0 1 rg q 100 0 0 100 300 100 cm /M Do Q Q\n")));
        ((PdfDictionary)pdf.Get(5)).Set(PdfName.Resources, TestPdf.Dict(("XObject", TestPdf.Dict(("M", TestPdf.Ref(mask))))));
        using var doc = PdfDocument.Open(pdf.Build());

        using var output = new MemoryStream();
        var result = PdfWriter.Write(doc, PageItem.From(doc), output,
            new PdfSaveOptions { Cleanup = CleanupItems.HiddenImageParts, ImageCodec = SkiaImageCodec.Instance });
        Assert.Empty(result.ImagePartsKept);
        using var cleaned = PdfDocument.Open(output.ToArray());
        var cut = Assert.Single(Enumerable.Range(1, cleaned.ObjectCount - 1).Select(n => cleaned.GetObject(n)).OfType<PdfStream>(),
            s => s.Dictionary.Get(PdfName.Get("ImageMask")) is PdfBoolean { Value: true });
        Assert.Equal("CCITTFaxDecode", cut.Dictionary.GetName(PdfName.Filter)?.Value);
        int cw = (int)cut.Dictionary.GetInteger(PdfName.Get("Width"))!, ch = (int)cut.Dictionary.GetInteger(PdfName.Get("Height"))!;
        Assert.Equal((10, 6), (cw, ch));   // 50 of 100 pt: the left 10 of 20 columns, the lower 6 of 12 rows
        var parms = cut.Dictionary.GetDictionary(PdfName.DecodeParms)!;
        Assert.True(parms.GetInteger(PdfName.Get("K")) < 0);
        Assert.Equal(cw, parms.GetInteger(PdfName.Get("Columns")));
        Assert.Equal(ch, parms.GetInteger(PdfName.Get("Rows")));
        Assert.False(parms.Get(PdfName.Get("BlackIs1")) is PdfBoolean { Value: true });

        var noEndOfBlock = Cv1Copy(parms, p => p.Set(PdfName.Get("EndOfBlock"), PdfBoolean.False));
        var read = StreamFilters.Decode(cleaned.GetRawStreamData(cut), Cv1Filter(noEndOfBlock));
        Assert.False(read.Truncated);
        int rowBytes = (w + 7) / 8, cutRow = (cw + 7) / 8;
        var quarter = new byte[cutRow * ch];
        for (var y = 0; y < ch; y++)
            for (var x = 0; x < cw; x++)
                if ((samples[(h - ch + y) * rowBytes + (x >> 3)] & (0x80 >> (x & 7))) != 0)
                    quarter[y * cutRow + (x >> 3)] |= (byte)(0x80 >> (x & 7));
        Cv1AssertSameRows(quarter, read.Data, cw, ch);
    }

    // ------------------------------------------------------------ 7.4.6 EncodedByteAlign (reading)

    /// <summary>
    /// ISO 32000-2, 7.4.6, sentence 12 and Table 11, sentences 30T–35T (side Lesen, Fall): with EncodedByteAlign true the filter expects zero
    /// bits before each encoded line so that the line begins on a byte boundary, and skips them. Group 3 without EOL, one-dimensional (/K 0)
    /// and mixed (/K 2, the tag bit counts to the line), three rows each beginning on a byte boundary with zeros before it: the same rows as
    /// the data without the zeros and without the entry, undamaged.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Cv1_Group3WithoutEol_EncodedByteAlign_EachRowOnAByteBoundary_SameRows(int k)
    {
        string[] rows = [C1RowBits(k, 0), C1RowBits(k, 1), C1RowBits(k, 0)];
        var aligned = new StringBuilder();
        foreach (var row in rows)
        {
            while (aligned.Length % 8 != 0) aligned.Append('0');
            aligned.Append(row);
        }
        var plain = string.Concat(rows);
        Assert.NotEqual(plain.Length, aligned.Length);

        var withoutFill = StreamFilters.Decode(C1Pack(plain), C1Filter(("K", PdfInteger.Of(k)), ("Rows", PdfInteger.Of(3))));
        var withFill = StreamFilters.Decode(C1Pack(aligned.ToString()),
            C1Filter(("K", PdfInteger.Of(k)), ("Rows", PdfInteger.Of(3)), ("EncodedByteAlign", PdfBoolean.True)));
        Assert.Equal([C1Row, C1Row, C1Row], withoutFill.Data);
        Assert.False(withoutFill.Truncated);
        Assert.Equal(withoutFill.Data, withFill.Data);
        Assert.False(withFill.Truncated);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.6, sentence 12 and Table 11, sentences 30T–35T (side Lesen, Fall): Group 3 with an EOL before each line, one-dimensional
    /// (/K 0) and mixed (/K 2), EncodedByteAlign true and the zeros set so that every EOL — also each of the RTC — begins on a byte boundary,
    /// the data of the line right behind the EOL (with /K 2 behind its tag bit), not aligned: the same rows as the data without the zeros and
    /// without the entry, undamaged (the reader takes an EOL that ends or begins on the byte boundary; docs/normabgleich/auslegungen.md,
    /// AUS-24).
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Cv1_Group3WithEol_EncodedByteAlign_EolBeginsOnAByteBoundary_SameRows(int k)
    {
        var eol = k == 0 ? C1Eol : C1Eol + "1";
        string[] rows = [C1RowBits(k, 0), C1RowBits(k, 1)];
        var aligned = new StringBuilder();
        var plain = new StringBuilder();
        // C1RowBits holds the tag bit of /K 2 in front of the row's codes
        foreach (var bits in rows.Select(r => C1Eol + r).Concat(Enumerable.Repeat(eol, 6)))
        {
            while (aligned.Length % 8 != 0) aligned.Append('0');
            aligned.Append(bits);
            plain.Append(bits);
        }
        Assert.NotEqual(plain.Length, aligned.Length);

        var withoutFill = StreamFilters.Decode(C1Pack(plain.ToString()), C1Filter(("K", PdfInteger.Of(k))));
        var withFill = StreamFilters.Decode(C1Pack(aligned.ToString()), C1Filter(("K", PdfInteger.Of(k)), ("EncodedByteAlign", PdfBoolean.True)));
        Assert.Equal([C1Row, C1Row], withoutFill.Data);
        Assert.False(withoutFill.Truncated);
        Assert.Equal(withoutFill.Data, withFill.Data);
        Assert.False(withFill.Truncated);
    }

    // ------------------------------------------------------------ ITU-T T.6, 2.2.4 make-up codes in horizontal mode

    /// <summary>
    /// ITU-T T.6, 2.2.4, sentences 8–16 (side Lesen, Gegenfall): in horizontal mode a run of 64 to 2 623 pixels is one make-up code and the
    /// terminating code; only from 2 624 on the make-up code of 2 560 repeats. Group 4, one row in horizontal mode over the white reference
    /// row: white as the make-up codes of 64 and 128 one after the other and the terminating code of 0, black 8, then V(0) to the end of the
    /// row of 256 — read as the sum (white 192), and reported as damaged (S-A A325); white as the make-up code of 2 560 twice and the
    /// terminating code of 0, black 8, V(0) on a row of 5 200 — read as white 5 120, undamaged.
    /// </summary>
    [Fact]
    public void Cv1_Group4HorizontalMode_MakeUpCodeAfterMakeUpCode_SumRead_DamagedBelow2560Only()
    {
        // ITU-T T.4, Table 3a: white 64 11011, white 128 10010; Table 2: white 0 00110101, black 8 000101; Table 3b: 2 560 000000011111
        var below = StreamFilters.Decode(C1Pack("001" + "11011" + "10010" + "00110101" + "000101" + "1" + Cv1Eofb),
            C1Filter(("K", PdfInteger.Of(-1)), ("Columns", PdfInteger.Of(256))), 32);
        Assert.Equal([.. Enumerable.Repeat((byte)0xFF, 24), 0x00, .. Enumerable.Repeat((byte)0xFF, 7)], below.Data);
        Assert.True(below.Truncated);

        var twice2560 = StreamFilters.Decode(C1Pack("001" + "000000011111" + "000000011111" + "00110101" + "000101" + "1" + Cv1Eofb),
            C1Filter(("K", PdfInteger.Of(-1)), ("Columns", PdfInteger.Of(5200))), 650);
        Assert.Equal([.. Enumerable.Repeat((byte)0xFF, 640), 0x00, .. Enumerable.Repeat((byte)0xFF, 9)], twice2560.Data);
        Assert.False(twice2560.Truncated);
    }
}
