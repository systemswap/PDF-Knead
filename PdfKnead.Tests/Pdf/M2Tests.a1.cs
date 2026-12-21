using System.IO.Compression;
using System.Text;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list a1: ISO 32000-2, 7.4.4.2 (LZW), 7.4.4.3 (the parameters of LZW and Flate) and 7.4.4.4 (the predictors) —
/// written from the sentences of the standard. The encoders here follow the standard's description, independently of PDF-Knead's code.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    private static PdfDictionary A1Dict(params (string Key, PdfObject Value)[] entries)
    {
        var d = new PdfDictionary();
        foreach (var (k, v) in entries) d.Set(PdfName.Get(k), v);
        return d;
    }

    private static readonly PdfDictionary A1LzwFilter = A1Dict(("Filter", PdfName.Get("LZWDecode")));

    private static string A1Latin1(byte[] bytes) => Encoding.Latin1.GetString(bytes);

    private static byte[] A1Zlib(byte[] data, CompressionLevel level = CompressionLevel.Optimal)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, level, leaveOpen: true)) z.Write(data);
        return output.ToArray();
    }

    /// <summary>Random letters and digits: each LZW code stands for few bytes, so the table fills and the codes grow.</summary>
    private static byte[] A1Letters(int length, int seed)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        var rng = new Random(seed);
        return [.. Enumerable.Range(0, length).Select(_ => (byte)alphabet[rng.Next(alphabet.Length)])];
    }

    /// <summary>
    /// The LZW encoder as ISO 32000-2, 7.4.4.2 describes it: a clear code first; for each longest sequence already in the table its code and
    /// a new entry for that sequence and the next character; one bit more as soon as the next entry needs it (/EarlyChange 1: one code early,
    /// ISO 32000-2, Table 8); a clear code when entry 4095 has been made; the end code 257 and zero bits to the end of the byte. With
    /// <paramref name="clearAfter"/> it issues a clear code after that many codes already (sentence 56), with <paramref name="twice"/> two clear
    /// codes in a row each time.
    /// </summary>
    private static byte[] A1LzwEncode(byte[] data, int earlyChange, int clearAfter = 0, bool twice = false)
    {
        var bits = new List<bool>();
        var codeLength = 9;
        void Emit(int code)
        {
            for (var b = codeLength - 1; b >= 0; b--) bits.Add(((code >> b) & 1) == 1);
        }
        var table = new Dictionary<string, int>(StringComparer.Ordinal);
        int next = 258, since = 0;
        void Reset()
        {
            table.Clear();
            for (var c = 0; c < 256; c++) table[((char)c).ToString()] = c;
            (codeLength, next, since) = (9, 258, 0);
        }
        void Clear()
        {
            Emit(256);
            Reset();
            if (twice) Emit(256);   // read with 9 bits: the first clear code has reset both sides
        }
        Reset();
        Emit(256);
        var w = "";
        foreach (var b in data)
        {
            var wc = w + (char)b;
            if (table.ContainsKey(wc))
            {
                w = wc;
                continue;
            }
            Emit(table[w]);
            since++;
            if (next < 4096)
            {
                table[wc] = next++;
                if (next + earlyChange > (1 << codeLength) && codeLength < 12) codeLength++;
            }
            if (next == 4096 || clearAfter > 0 && since >= clearAfter) Clear();
            w = ((char)b).ToString();
        }
        if (w.Length > 0)
        {
            Emit(table[w]);
            if (next < 4096 && ++next + earlyChange > (1 << codeLength) && codeLength < 12) codeLength++;
        }
        Emit(257);
        while (bits.Count % 8 != 0) bits.Add(false);
        var output = new byte[bits.Count / 8];
        for (var i = 0; i < bits.Count; i++)
            if (bits[i]) output[i >> 3] |= (byte)(0x80 >> (i & 7));
        return output;
    }

    /// <summary>Codes of 9 bits, packed high-order bit first (ISO 32000-2, 7.4.4.2, sentences 49 and 50), the last byte filled with zero bits.</summary>
    private static byte[] A1NineBitCodes(IReadOnlyList<int> codes)
    {
        var output = new byte[(codes.Count * 9 + 7) / 8];
        for (var i = 0; i < codes.Count; i++)
            for (var b = 0; b < 9; b++)
                if (((codes[i] >> (8 - b)) & 1) == 1) output[(i * 9 + b) >> 3] |= (byte)(0x80 >> ((i * 9 + b) & 7));
        return output;
    }

    /// <summary>
    /// PNG predictor rows (ISO 32000-2, 7.4.4.4, Table 9) of one byte per sample: each row the tag 1 („Sub“) and the difference of each byte
    /// to the byte on its left (0 left of the row). A last row shorter than <paramref name="columns"/> keeps its tag and its bytes.
    /// </summary>
    private static byte[] A1PngSub(byte[] raw, int columns)
    {
        var output = new List<byte>();
        for (var start = 0; start < raw.Length; start += columns)
        {
            output.Add(1);
            for (var i = start; i < Math.Min(start + columns, raw.Length); i++) output.Add((byte)(raw[i] - (i > start ? raw[i - 1] : 0)));
        }
        return [.. output];
    }

    /// <summary>TIFF predictor 2 (ISO 32000-2, 7.4.4.4) for one component of 8 bits: each byte minus the one on its left within its row.</summary>
    private static byte[] A1Tiff2(byte[] raw, int columns)
    {
        var output = new byte[raw.Length];
        for (var i = 0; i < raw.Length; i++) output[i] = (byte)(raw[i] - (i % columns > 0 ? raw[i - 1] : 0));
        return output;
    }

    /// <summary>A file of one page of 200 × 200 whose content is the given streams (each a whole object text), with Helvetica as /F1.</summary>
    private static byte[] A1PageWithContents(params string[] contents)
    {
        var refs = string.Join(" ", Enumerable.Range(0, contents.Length).Select(i => $"{5 + i} 0 R"));
        return DocumentStructureNormTests.FileOf(
        [
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Font << /F1 4 0 R >> >> /Contents [{refs}] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", .. contents,
        ]);
    }

    /// <summary>The streams of the page's /Contents, in their order.</summary>
    private static List<PdfStream> A1ContentParts(PdfDocument doc) =>
        doc.Pages[0].Dictionary.Get(PdfName.Contents) switch
        {
            PdfArray parts => [.. Enumerable.Range(0, parts.Count).Select(parts.Get).OfType<PdfStream>()],
            PdfStream single => [single],
            _ => [],
        };

    private static string A1Text(PdfDocument doc) => string.Concat(PageInterpreter.BuildText(doc, doc.Pages[0]).Select(g => g.Text));

    // ------------------------------------------------------------ 7.4.4.2 LZW

    /// <summary>
    /// ISO 32000-2, 7.4.4.2, sentences 1–9, 11 and 56 (side Fremdes): a code stands for a character, the clear code, the end code or an entry
    /// made before; the table grows one entry per code. A foreign LZW content stream of literal codes, then a code one above the next free
    /// entry, stands for nothing there: the data before it are read, the stream counts as damaged and nothing behind it is shown. The next
    /// free entry itself is valid (the entry being made). Saved as it is and saved with lossless compression, the damaged stream passes
    /// through unchanged (it is neither repaired nor packed anew).
    /// </summary>
    [Fact]
    public void Lzw_CodeAboveTheNextFreeEntry_DataBeforeIt_Damaged_PassedThroughOnSaving()
    {
        var text = Encoding.ASCII.GetBytes("q 0.2 0.4 0.8 rg 20 20 160 160 re f Q\nq 0.9 0.1 0.1 rg 60 60 80 80 re f Q\n");
        var rest = "q 0 g 0 0 10 10 re f Q\n"u8.ToArray();
        // after the clear code each literal code but the first makes an entry: the next free one is 258 + text.Length − 1
        var free = 258 + text.Length - 1;
        List<int> Codes(int extra) => [256, .. text.Select(b => (int)b), extra, .. rest.Select(b => (int)b), 257];

        var invalid = A1NineBitCodes(Codes(free + 1));
        var result = StreamFilters.Decode(invalid, A1LzwFilter);
        Assert.Equal(text, result.Data);
        Assert.True(result.Truncated);

        var last = text[^1];
        var valid = StreamFilters.Decode(A1NineBitCodes(Codes(free)), A1LzwFilter);
        Assert.Equal([.. text, last, last, .. rest], valid.Data);
        Assert.False(valid.Truncated);

        var file = A1PageWithContents($"<< /Length {invalid.Length} /Filter /LZWDecode >>\nstream\n{A1Latin1(invalid)}\nendstream");
        foreach (var options in new[]
                 {
                     new PdfSaveOptions(),
                     new PdfSaveOptions { Compression = CompressionSettings.For(CompressionPreset.Lossless) },
                 })
        {
            using var saved = DocumentStructureNormTests.Saved(file, options);
            var part = Assert.Single(A1ContentParts(saved));
            Assert.Equal("LZWDecode", part.Dictionary.GetName(PdfName.Filter)?.Value);
            Assert.Equal(invalid, saved.GetRawStreamData(part));
        }
    }

    /// <summary>
    /// ISO 32000-2, 7.4.4.2, sentences 10, 56–58 (side Lesen, Gegenfall): the encoder must issue a clear code when the table is full and may
    /// do so sooner, at any point; the decoder then starts again with the 258 fixed entries and codes of 9 bits. Data cleared after every
    /// code, after 100 codes, after 300 and 700 codes (the codes have grown to 10 bits by then), with two clear codes in a row, with
    /// /EarlyChange 1 and 0, read back whole and without damage. The other cases of the sentences — a table cleared when full, data without
    /// a clear code in front, a full table not cleared — are <see cref="FilterNormTests.Lzw_AgainstTheNormsEncoder"/>,
    /// <see cref="FilterNormTests.Lzw_FrameOfTheCodes_ReadWithoutNote"/> and <see cref="FilterNormTests.Lzw_FullTableWithoutClearCode_ReadOn_Damaged"/>.
    /// </summary>
    [Theory]
    [InlineData(1, 1, false)]
    [InlineData(100, 1, false)]
    [InlineData(300, 1, false)]
    [InlineData(700, 1, false)]
    [InlineData(300, 1, true)]
    [InlineData(300, 0, false)]
    [InlineData(700, 0, true)]
    public void Lzw_ClearCodeBeforeTheTableIsFull_DecoderStartsAgain(int clearAfter, int earlyChange, bool twice)
    {
        var data = A1Letters(6000, 56);
        var filter = earlyChange == 1 ? A1LzwFilter : A1Dict(("Filter", PdfName.Get("LZWDecode")), ("DecodeParms", A1Dict(("EarlyChange", PdfInteger.Of(0)))));
        var result = StreamFilters.Decode(A1LzwEncode(data, earlyChange, clearAfter, twice), filter);
        Assert.Equal(data, result.Data);
        Assert.False(result.Truncated);
    }

    // ------------------------------------------------------------ 7.4.4.3 parameters

    /// <summary>
    /// ISO 32000-2, 7.4.4.3, Table 8, sentences 13–25 (side Schreiben, Gegenfall): /Colors, /BitsPerComponent and /Columns may be used only
    /// if /Predictor is greater than 1. What PDF-Knead packs with Flate without a predictor carries none of them: a content stream without a
    /// filter, packed on saving; a foreign content stream with a PNG predictor and all three entries, which lossless compression unpacks
    /// and packs again without a predictor; two grey images without a filter (a smooth one and a noisy one), which lossless compression packs
    /// with or without its own predictor — in every stream of both files the three entries stand only beside a predictor greater than 1,
    /// the page reading as before.
    /// </summary>
    [Fact]
    public void Writer_FlateWithoutPredictor_WritesNoColorsBitsPerComponentColumns()
    {
        var plain = "q 64 0 0 64 120 20 cm /Im0 Do Q q 64 0 0 64 120 100 cm /Im1 Do Q 0.9 0.2 0.2 rg 20 20 80 80 re f\n";
        var text = Encoding.ASCII.GetBytes("BT /F1 12 Tf 20 180 Td (Vorhersage) Tj ET".PadRight(48) + "\n".PadLeft(16));
        var predicted = A1Zlib(A1PngSub(text, 16), CompressionLevel.NoCompression);
        var smooth = new byte[32 * 32];
        for (var i = 0; i < smooth.Length; i++) smooth[i] = (byte)(i % 32 * 4 + i / 32 * 2);
        var noisy = new byte[32 * 32];
        new Random(743).NextBytes(noisy);
        static string Image(byte[] pixels) =>
            $"<< /Type /XObject /Subtype /Image /Width 32 /Height 32 /ColorSpace /DeviceGray /BitsPerComponent 8 /Length {pixels.Length} >>\n" +
            $"stream\n{A1Latin1(pixels)}\nendstream";
        var file = DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Font << /F1 4 0 R >> /XObject << /Im0 7 0 R /Im1 8 0 R >> >> " +
            "/Contents [5 0 R 6 0 R] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {plain.Length} >>\nstream\n{plain}\nendstream",
            $"<< /Length {predicted.Length} /Filter /FlateDecode /DecodeParms << /Predictor 12 /Colors 1 /BitsPerComponent 8 /Columns 16 >> >>\n" +
            $"stream\n{A1Latin1(predicted)}\nendstream",
            Image(smooth), Image(noisy));
        using (var source = PdfDocument.Open(file)) Assert.Equal(text, source.DecodeStream(A1ContentParts(source)[1]).Data);

        static void NoPredictorEntriesWithoutAPredictor(PdfDocument doc)
        {
            var streams = 0;
            for (var n = 1; n <= doc.HighestObjectNumber; n++)
            {
                if (doc.GetObject(n) is not PdfStream stream) continue;
                streams++;
                foreach (var (_, parms) in StreamFilters.Chain(stream.Dictionary))
                    if (parms is not null && (parms.GetInteger(PdfName.Get("Predictor")) ?? 1) <= 1)
                        foreach (var key in new[] { "Colors", "BitsPerComponent", "Columns" })
                            Assert.False(parms.ContainsKey(PdfName.Get(key)), $"Objekt {n}: {key}");
            }
            Assert.True(streams >= 4, $"{streams} Ströme");
        }

        static void ImagesAsBefore(PdfDocument doc, byte[] first, byte[] second)
        {
            var images = Enumerable.Range(1, doc.HighestObjectNumber).Select(doc.GetObject).OfType<PdfStream>()
                .Where(s => s.Dictionary.GetName(PdfName.Get("Subtype"))?.Value == "Image").Select(s => doc.DecodeStream(s).Data).ToList();
            Assert.Equal(2, images.Count);
            Assert.Contains(images, d => d.AsSpan().SequenceEqual(first));
            Assert.Contains(images, d => d.AsSpan().SequenceEqual(second));
        }

        using (var saved = DocumentStructureNormTests.Saved(file))
        {
            NoPredictorEntriesWithoutAPredictor(saved);
            ImagesAsBefore(saved, smooth, noisy);
            var parts = A1ContentParts(saved);
            var packed = Assert.Single(parts, p => saved.DecodeStream(p).Data.AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(plain)));
            Assert.Equal("FlateDecode", packed.Dictionary.GetName(PdfName.Filter)?.Value);
            Assert.Null(packed.Dictionary.Get(PdfName.DecodeParms).AsDictionary());
        }

        using (var compressed = DocumentStructureNormTests.Saved(file, new PdfSaveOptions { Compression = CompressionSettings.For(CompressionPreset.Lossless) }))
        {
            NoPredictorEntriesWithoutAPredictor(compressed);
            ImagesAsBefore(compressed, smooth, noisy);
            var parts = A1ContentParts(compressed);
            var repacked = Assert.Single(parts, p => Encoding.ASCII.GetString(compressed.DecodeStream(p).Data).Contains("(Vorhersage)"));
            Assert.Equal("FlateDecode", repacked.Dictionary.GetName(PdfName.Filter)?.Value);
            Assert.True((StreamFilters.Chain(repacked.Dictionary)[0].Parms?.GetInteger(PdfName.Get("Predictor")) ?? 1) <= 1, "noch mit Prädiktor");
            Assert.Contains("Vorhersage", A1Text(compressed));
        }
    }

    /// <summary>
    /// ISO 32000-2, 7.4.4.3, Table 8, sentences 18–21 and the sentence a correction adds behind sentence 21: /BitsPerComponent of the
    /// predictor is not related to the entry of the same name in the image dictionary — absent from /DecodeParms, the predictor counts 8
    /// bits, also for an image of 1 bit. A 1-bit grey image of 16 × 4 pixels (rows of two bytes) with /DecodeParms &lt;&lt; /Predictor 12
    /// /Columns 2 &gt;&gt;, its rows predicted with „Sub“ from the byte on the left: the whole stream, the image rows and the decoded image
    /// give the rows as they were (counted with 1 bit, a row would be one byte and the data would fall apart).
    /// </summary>
    [Fact]
    public void Predictor_ImageOfOneBit_PredictorWithoutBitsPerComponent_CountsEightBits()
    {
        byte[] rows = [0xF0, 0x0F, 0xAA, 0x55, 0xFF, 0x00, 0x81, 0x7E];
        var zlib = A1Zlib(A1PngSub(rows, 2));
        var image = "<< /Type /XObject /Subtype /Image /Width 16 /Height 4 /ColorSpace /DeviceGray /BitsPerComponent 1 /Filter /FlateDecode " +
                    $"/DecodeParms << /Predictor 12 /Columns 2 >> /Length {zlib.Length} >>\nstream\n{A1Latin1(zlib)}\nendstream";
        const string content = "q 160 0 0 40 20 20 cm /Im0 Do Q";
        using var doc = PdfDocument.Open(DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream", image));
        var stream = Assert.IsType<PdfStream>(doc.GetObject(5));

        var whole = doc.DecodeStream(stream);
        Assert.Equal(rows, whole.Data);
        Assert.False(whole.Truncated);

        using (var reader = Assert.IsType<ImageRows>(ImageRows.Open(doc, stream, 2)))
        {
            var read = new byte[rows.Length];
            for (var y = 0; y < 4; y++) Assert.True(reader.Read(read.AsSpan(y * 2, 2)));
            Assert.Equal(rows, read);
            Assert.False(reader.Truncated);
        }

        var page = PageInterpreter.Build(doc, doc.Pages[0]);
        var decoded = Assert.IsType<DecodedImage>(PdfImageDecoder.Decode(Assert.Single(page.Images), doc));
        for (var y = 0; y < 4; y++)
            for (var x = 0; x < 16; x++)
            {
                var white = (rows[y * 2 + x / 8] >> (7 - x % 8) & 1) == 1;
                Assert.Equal(white ? 255 : 0, decoded.Rgba[(y * 16 + x) * 4]);
            }
    }

    // ------------------------------------------------------------ 7.4.4.4 predictors

    /// <summary>
    /// ISO 32000-2, 7.4.4.4, sentences 5 and 31: TIFF predictor 2 predicts each colour component from the same component of the sample on
    /// its left, by the bits per component and the components per sample. Table 8 bounds /Colors and /Columns one by one: 129 components
    /// of 8 bits, or 65 of 16 bits, in 2^24 columns make a row of more than 2^31 bytes. A thousand bytes of such a row — the one row of the
    /// data — are reversed component by component across 129 bytes (16 bits: components of two bytes across 130 bytes, with the carry) and
    /// read at once, without damage (a short row, S-A A314; docs/FEHLERGEDAECHTNIS.md, No. 1406 and 1414). PDF-Knead writes no TIFF
    /// predictor into a PDF itself (its own predictor is PNG 15).
    /// </summary>
    [Trait(TestKind.Name, TestKind.Time)]
    [Theory]
    [InlineData(129, 8)]
    [InlineData(65, 16)]
    public async Task Tiff2_RowAbove2To31Bytes_EachComponentFromItsLeftNeighbour_ReadAtOnce(int colors, int bits)
    {
        Assert.True((long)colors * bits * (1 << 24) / 8 > int.MaxValue);
        var data = new byte[1000];
        new Random(colors).NextBytes(data);
        var expected = (byte[])data.Clone();
        if (bits == 8)
        {
            for (var i = colors; i < expected.Length; i++) expected[i] += expected[i - colors];
        }
        else
        {
            for (var c = colors; c < expected.Length / 2; c++)
            {
                var sum = (expected[2 * c] << 8 | expected[2 * c + 1]) + (expected[2 * (c - colors)] << 8 | expected[2 * (c - colors) + 1]);
                (expected[2 * c], expected[2 * c + 1]) = ((byte)(sum >> 8), (byte)sum);
            }
        }
        var dict = A1Dict(("Filter", PdfName.Get("FlateDecode")), ("DecodeParms", A1Dict(("Predictor", PdfInteger.Of(2)),
            ("Colors", PdfInteger.Of(colors)), ("BitsPerComponent", PdfInteger.Of(bits)), ("Columns", PdfInteger.Of(1 << 24)))));
        var read = Task.Run(() => StreamFilters.Decode(A1Zlib(data), dict));
        Assert.True(await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(2 * TestKind.Factor))) == read, "hängt");
        var result = await read;
        Assert.Equal(expected, result.Data);
        Assert.False(result.Truncated);
    }

    /// <summary>
    /// ISO 32000-2, 7.4.4.4, sentences 1–4, 9 and 26–28 (side Fremdes): both groups of predictors assume rows from the top, each a whole
    /// number of bytes. A foreign content stream whose last predictor row is shorter than /Columns (16), with PNG predictor 12 and with TIFF
    /// predictor 2, is read as far as its bytes go and is not damaged (S-A A314; docs/FEHLERGEDAECHTNIS.md, No. 1414). Saved as it is, the
    /// stream passes through unchanged; compressed losslessly, it is unpacked and packed again without a predictor — its last line is still
    /// on the page either way.
    /// </summary>
    [Theory]
    [InlineData(12)]
    [InlineData(2)]
    public void Predictor_ShortLastRowOfAForeignStream_KeptOnSaving(int predictor)
    {
        var text = Encoding.ASCII.GetBytes("BT /F1 12 Tf 20 150 Td (Erste Zeile) Tj ET\nBT /F1 12 Tf 20 120 Td (Letzte Zeile) Tj ET");
        Assert.NotEqual(0, text.Length % 16);
        var rows = predictor == 2 ? A1Tiff2(text, 16) : A1PngSub(text, 16);
        var zlib = A1Zlib(rows, CompressionLevel.NoCompression);
        var file = A1PageWithContents($"<< /Length {zlib.Length} /Filter /FlateDecode /DecodeParms << /Predictor {predictor} /Columns 16 >> >>\n" +
                                      $"stream\n{A1Latin1(zlib)}\nendstream");
        using (var source = PdfDocument.Open(file))
        {
            var read = source.DecodeStream(Assert.Single(A1ContentParts(source)));
            Assert.Equal(text, read.Data);
            Assert.False(read.Truncated);
        }

        using (var saved = DocumentStructureNormTests.Saved(file))
        {
            var part = Assert.Single(A1ContentParts(saved));
            Assert.Equal(zlib, saved.GetRawStreamData(part));
            Assert.Equal(text, saved.DecodeStream(part).Data);
            Assert.Contains("Letzte Zeile", A1Text(saved));
        }

        using (var compressed = DocumentStructureNormTests.Saved(file, new PdfSaveOptions { Compression = CompressionSettings.For(CompressionPreset.Lossless) }))
        {
            var part = Assert.Single(A1ContentParts(compressed));
            Assert.False(compressed.DecodeStream(part).Truncated);
            Assert.Contains("Erste Zeile", A1Text(compressed));
            Assert.Contains("Letzte Zeile", A1Text(compressed));
        }
    }
}
