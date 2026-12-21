using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Signatures;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Core.Printing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list a2: RFC 1950 (the zlib container) and RFC 1951 (deflate) — written from the sentences of the RFCs. The
/// deflate data here are built bit by bit after RFC 1951, 3.2, independently of PDF-Knead's packer.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ deflate after RFC 1951, independently of the packer

    /// <summary>
    /// Bits into bytes as RFC 1951, 3.1.1 orders them: from the least significant bit of each byte; data elements other than Huffman codes
    /// from their least significant bit, Huffman codes from their most significant bit.
    /// </summary>
    private sealed class A2Bits
    {
        private readonly List<byte> _bytes = [];
        private int _bit;

        private void Bit(int b)
        {
            if (_bit == 0) _bytes.Add(0);
            if (b != 0) _bytes[^1] |= (byte)(1 << _bit);
            _bit = (_bit + 1) & 7;
        }

        /// <summary>A number of <paramref name="count"/> bits, least significant bit first.</summary>
        public void Value(int value, int count)
        {
            for (var i = 0; i < count; i++) Bit((value >> i) & 1);
        }

        /// <summary>A Huffman code of <paramref name="length"/> bits, most significant bit first.</summary>
        public void Code(int code, int length)
        {
            for (var i = length - 1; i >= 0; i--) Bit((code >> i) & 1);
        }

        /// <summary>A whole byte, starting at the next byte boundary (stored blocks, RFC 1951, 3.2.4).</summary>
        public void Byte(byte value)
        {
            _bit = 0;
            _bytes.Add(value);
        }

        public void Align() => _bit = 0;

        public byte[] ToArray() => [.. _bytes];
    }

    // RFC 1951, 3.2.5: base and extra bits of the length codes 257–285 and of the distance codes 0–29
    private static readonly int[] A2LengthBase = [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];
    private static readonly int[] A2LengthExtra = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];
    private static readonly int[] A2DistanceBase =
        [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577];
    private static readonly int[] A2DistanceExtra = [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];

    // RFC 1951, 3.2.7: the order of the code lengths of the code length alphabet
    private static readonly int[] A2CodeLengthOrder = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    private static readonly PdfDictionary A2FlateFilter = A2Filter();

    private static PdfDictionary A2Filter()
    {
        var d = new PdfDictionary();
        d.Set(PdfName.Filter, PdfName.Get("FlateDecode"));
        return d;
    }

    /// <summary>The canonical Huffman codes of the given lengths, in the three steps of RFC 1951, 3.2.2 (length 0: no code).</summary>
    private static int[] A2Codes(byte[] lengths)
    {
        var max = lengths.Length == 0 ? 0 : lengths.Max();
        var count = new int[max + 1];
        foreach (var l in lengths)
            if (l > 0) count[l]++;
        var next = new int[max + 1];
        var code = 0;
        for (var bits = 1; bits <= max; bits++)
        {
            code = (code + count[bits - 1]) << 1;
            next[bits] = code;
        }
        var codes = new int[lengths.Length];
        for (var n = 0; n < lengths.Length; n++)
            if (lengths[n] > 0) codes[n] = next[lengths[n]]++;
        return codes;
    }

    private static int A2Index(int[] bases, int value)
    {
        var i = bases.Length - 1;
        while (bases[i] > value) i--;
        return i;
    }

    /// <summary>One step of the compressed data: a literal byte, or a copy of <c>Length</c> bytes from <c>Distance</c> bytes back.</summary>
    private readonly record struct A2Step(int Literal, int Length = 0, int Distance = 0);

    private static A2Step A2Literal(char c) => new(c);

    private static A2Step A2Copy(int length, int distance) => new(-1, length, distance);

    private static IEnumerable<A2Step> A2Literals(string text) => text.Select(A2Literal);

    /// <summary>The fixed literal/length code of RFC 1951, 3.2.6: 8, 9, 7 and 8 bits for 0–143, 144–255, 256–279, 280–287.</summary>
    private static byte[] A2FixedLiteralLengths() => [.. Enumerable.Range(0, 288).Select(s => (byte)(s < 144 ? 8 : s < 256 ? 9 : s < 280 ? 7 : 8))];

    /// <summary>
    /// A block with Huffman codes (RFC 1951, 3.2.3): with fixed codes if <paramref name="lit"/> is null, otherwise with these code lengths
    /// of the literal/length and the distance alphabet (3.2.7), then the steps and the end of the block (256).
    /// </summary>
    private static void A2HuffmanBlock(A2Bits bits, bool final, byte[]? lit, byte[]? dist, IEnumerable<A2Step> steps)
    {
        bits.Value(final ? 1 : 0, 1);
        bits.Value(lit is null ? 1 : 2, 2);
        if (lit is not null) A2WriteTables(bits, lit, dist!);
        var litLengths = lit ?? A2FixedLiteralLengths();
        var distLengths = dist ?? [.. Enumerable.Repeat((byte)5, 30)];
        var litCodes = A2Codes(litLengths);
        var distCodes = A2Codes(distLengths);
        void Symbol(int s)
        {
            Assert.True(litLengths[s] > 0, $"Symbol {s} ohne Code");
            bits.Code(litCodes[s], litLengths[s]);
        }
        foreach (var step in steps)
        {
            if (step.Literal >= 0)
            {
                Symbol(step.Literal);
                continue;
            }
            var l = A2Index(A2LengthBase, step.Length);
            Symbol(257 + l);
            bits.Value(step.Length - A2LengthBase[l], A2LengthExtra[l]);
            var d = A2Index(A2DistanceBase, step.Distance);
            Assert.True(distLengths[d] > 0, $"Abstandscode {d} ohne Code");
            bits.Code(distCodes[d], distLengths[d]);
            bits.Value(step.Distance - A2DistanceBase[d], A2DistanceExtra[d]);
        }
        Symbol(256);
    }

    /// <summary>
    /// The header of a dynamic block (RFC 1951, 3.2.7): HLIT, HDIST, HCLEN, the code lengths of the code length alphabet in their order, then
    /// every code length of both alphabets as its own symbol. The code length code is complete: with n symbols in use and 2^(k−1) &lt; n ≤
    /// 2^k, 2^k − n of them get k − 1 bits and the rest k bits.
    /// </summary>
    private static void A2WriteTables(A2Bits bits, byte[] lit, byte[] dist)
    {
        byte[] sequence = [.. lit, .. dist];
        var used = sequence.Distinct().Order().ToList();
        if (used.Count == 1) used.Add((byte)(used[0] == 0 ? 1 : 0));
        var k = 0;
        while (1 << k < used.Count) k++;
        var shorter = (1 << k) - used.Count;
        var clen = new byte[19];
        for (var i = 0; i < used.Count; i++) clen[used[i]] = (byte)(i < shorter ? k - 1 : k);
        var hclen = 19;
        while (hclen > 4 && clen[A2CodeLengthOrder[hclen - 1]] == 0) hclen--;
        bits.Value(lit.Length - 257, 5);
        bits.Value(dist.Length - 1, 5);
        bits.Value(hclen - 4, 4);
        for (var i = 0; i < hclen; i++) bits.Value(clen[A2CodeLengthOrder[i]], 3);
        var clCodes = A2Codes(clen);
        foreach (var l in sequence) bits.Code(clCodes[l], clen[l]);
    }

    /// <summary>A stored block (RFC 1951, 3.2.4): header bits, to the byte boundary, LEN and NLEN, the bytes.</summary>
    private static void A2StoredBlock(A2Bits bits, bool final, ReadOnlySpan<byte> data)
    {
        bits.Value(final ? 1 : 0, 1);
        bits.Value(0, 2);
        bits.Align();
        var len = data.Length;
        bits.Byte((byte)len);
        bits.Byte((byte)(len >> 8));
        bits.Byte((byte)~len);
        bits.Byte((byte)(~len >> 8));
        foreach (var b in data) bits.Byte(b);
    }

    /// <summary>Adler-32 after RFC 1950, 2.2: two sums modulo 65521, s2 in the upper 16 bits.</summary>
    private static uint A2Adler32(ReadOnlySpan<byte> data)
    {
        uint s1 = 1, s2 = 0;
        foreach (var b in data)
        {
            s1 = (s1 + b) % 65521;
            s2 = (s2 + s1) % 65521;
        }
        return s2 << 16 | s1;
    }

    /// <summary>A zlib stream (RFC 1950, 2.2): CMF 0x78 (deflate, 32 K window), FLG 0x01, the deflate data, Adler-32 of the data most significant byte first.</summary>
    private static byte[] A2Zlib(byte[] deflate, ReadOnlySpan<byte> data)
    {
        var sum = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(sum, A2Adler32(data));
        return [0x78, 0x01, .. deflate, .. sum];
    }

    private static void A2DecodedWholeWithoutDamage(byte[] stream, byte[] expected)
    {
        var whole = StreamFilters.Decode(stream, A2FlateFilter);
        using var pooled = StreamFilters.DecodePooled(stream, A2FlateFilter, out var pooledDamage);
        Assert.Equal(expected, whole.Data);
        Assert.False(whole.Truncated, "ganzer Strom beschädigt");
        Assert.Equal(expected, pooled.Span.ToArray());
        Assert.False(pooledDamage, "gepoolt beschädigt");
    }

    // ------------------------------------------------------------ what PDF-Knead writes: whole zlib streams

    /// <summary>
    /// The zlib stream as RFC 1950, 2.2 lays it out and 2.3 asks of a compressor: CM 8, CINFO at most 7, CMF·256 + FLG a multiple of 31, no
    /// preset dictionary, deflate data a decompressor reads to the end, and behind them the Adler-32 of the uncompressed data, most significant
    /// byte first. The deflate data are read by the platform's inflater and by PDF-Knead's filter alike.
    /// </summary>
    private static void A2AssertWholeZlibStream(byte[] raw, string where)
    {
        Assert.True(raw.Length >= 6, $"{where}: {raw.Length} Byte");
        int cmf = raw[0], flg = raw[1];
        Assert.True((cmf & 0x0F) == 8, $"{where}: CM {cmf & 0x0F}");
        Assert.True(cmf >> 4 <= 7, $"{where}: CINFO {cmf >> 4}");
        Assert.True(((cmf << 8) | flg) % 31 == 0, $"{where}: FCHECK");
        Assert.True((flg & 0x20) == 0, $"{where}: FDICT");
        using var inflated = new MemoryStream();
        using (var deflate = new DeflateStream(new MemoryStream(raw, 2, raw.Length - 2), CompressionMode.Decompress)) deflate.CopyTo(inflated);
        var data = inflated.ToArray();
        Assert.True(BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(raw.Length - 4)) == A2Adler32(data), $"{where}: Adler-32");
        var own = StreamFilters.Decode(raw, A2FlateFilter);
        Assert.Equal(data, own.Data);
        Assert.False(own.Truncated, $"{where}: vom Filter als beschädigt gelesen");
    }

    /// <summary>Every stream of the document whose first filter is Flate, checked as a whole zlib stream; returns them.</summary>
    private static List<PdfStream> A2FlateStreamsAreWholeZlibStreams(PdfDocument doc)
    {
        var found = new List<PdfStream>();
        for (var n = 1; n <= doc.HighestObjectNumber; n++)
        {
            if (doc.GetObject(n) is not PdfStream stream) continue;
            var chain = StreamFilters.Chain(stream.Dictionary);
            if (chain.Count == 0 || chain[0].Name != "FlateDecode") continue;
            A2AssertWholeZlibStream(doc.GetRawStreamData(stream), $"Objekt {n}");
            Assert.False(doc.DecodeStream(stream).Truncated, $"Objekt {n}: beschädigt");
            found.Add(stream);
        }
        Assert.NotEmpty(found);
        return found;
    }

    /// <summary>The cross-reference streams of a file, found in its bytes (their dictionary as text and their raw data).</summary>
    private static List<(string Head, byte[] Raw)> A2CrossReferenceStreams(byte[] file)
    {
        var text = Encoding.Latin1.GetString(file);
        var found = new List<(string, byte[])>();
        foreach (Match m in Regex.Matches(text, @"\d+\s+\d+\s+obj\s*<<"))
        {
            var keyword = text.IndexOf("stream", m.Index + m.Length, StringComparison.Ordinal);
            if (keyword < 0) continue;
            var head = text[m.Index..keyword];
            if (head.Contains("endobj", StringComparison.Ordinal) || !Regex.IsMatch(head, @"/Type\s*/XRef\b")) continue;
            var length = int.Parse(Regex.Match(head, @"/Length\s+(\d+)").Groups[1].Value);
            var start = keyword + 6;
            if (text[start] == '\r') start++;
            if (text[start] == '\n') start++;
            found.Add((head, file[start..(start + length)]));
        }
        return found;
    }

    private static byte[] A2CompactFile()
    {
        using var source = PdfDocument.Open(TestPdf.Simple(pages: 1).Build());
        using var compact = new MemoryStream();
        PdfWriter.Write(source, compact, new PdfSaveOptions { Version = "1.7", ObjectStreams = true });
        return compact.ToArray();
    }

    private static void A2CrossReferenceStreamsAreWholeZlibStreams(byte[] file, int originalLength)
    {
        var streams = A2CrossReferenceStreams(file);
        Assert.True(streams.Count >= 2, $"{streams.Count} Querverweis-Ströme");
        Assert.True(file.AsSpan(originalLength).IndexOf("/XRef"u8) >= 0, "kein Querverweis-Strom im Nachtrag");
        foreach (var (head, raw) in streams)
        {
            Assert.Contains("/FlateDecode", head);
            A2AssertWholeZlibStream(raw, "Querverweis-Strom");
        }
    }

    /// <summary>
    /// RFC 1950, 1.4, sentences 1 and 2; 2.1, sentences 1–14; 2.2, sentences 1–38; 2.3, sentences 1, 2 and 4; RFC 1951, 6, sentences 1–6
    /// (side Geltung, way Drucken): the sheets for printing hold each page as a form, its content streams packed with Flate. Every Flate
    /// stream of the sheet document, and of the file the main writer makes of it, is a whole zlib stream with its Adler-32.
    /// </summary>
    [Fact]
    public void Rfc1950_SheetForPrinting_FlateStreamsAreWholeZlibStreams()
    {
        const string first = "0.8 0.1 0.1 rg 20 20 160 160 re f\n", second = "BT /F1 18 Tf 30 100 Td (Druckbogen) Tj ET\n";
        using var flat = PdfDocument.Open(DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Font << /F1 4 0 R >> >> /Contents [5 0 R 6 0 R] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {first.Length} >>\nstream\n{first}\nendstream", $"<< /Length {second.Length} >>\nstream\n{second}\nendstream"));
        PrintSheet[] sheets = [new(200, 200, [new SheetPlacement(0, 0, 0, 1, 200, 200)])];
        using var sheet = SheetPdf.Build(flat, [0], sheets);
        var streams = A2FlateStreamsAreWholeZlibStreams(sheet);
        Assert.Contains(streams, s => s.Dictionary.GetName(PdfName.Get("Subtype"))?.Value == "Form");

        using var output = new MemoryStream();
        PdfWriter.Write(sheet, PageItem.From(sheet), output, new PdfSaveOptions { NewFileId = true });
        using var written = PdfDocument.Open(output.ToArray());
        A2FlateStreamsAreWholeZlibStreams(written);
    }

    /// <summary>
    /// RFC 1950, 1.4, sentences 1 and 2; 2.1, sentences 1–14; 2.2, sentences 1–38; 2.3, sentences 1, 2 and 4; RFC 1951, 6, sentences 1–6
    /// (side Geltung, way Anhängen): a change appended to a file whose cross-reference section is a stream ends in a cross-reference stream
    /// of its own, packed with Flate. It and the one of the original are whole zlib streams, as is every Flate stream of the file.
    /// </summary>
    [Fact]
    public void Rfc1950_AppendedRevision_CrossReferenceStreamIsAWholeZlibStream()
    {
        var original = A2CompactFile();
        byte[] updated;
        using (var doc = PdfDocument.Open(original))
        {
            Assert.True(doc.NewestXRefIsStream);
            var update = new IncrementalUpdate(doc);
            var infoRef = (PdfReference)doc.Trailer.GetRaw(PdfName.Get("Info"))!;
            var info = new PdfDictionary();
            foreach (var (key, value) in ((PdfDictionary)doc.Resolve(infoRef.Id)).Entries) info.Set(key, value);
            info.Set(PdfName.Get("Title"), new PdfString(PdfTextEncoding.Encode("Neuer Stand")));
            info.Set(PdfName.Get("Extra"), update.Add(new PdfStream(TestPdf.Dict(("Type", TestPdf.N("Test"))), "Nachtrag"u8.ToArray())));
            update.Replace(infoRef.Id, info);
            using var output = new MemoryStream();
            update.WriteTo(output);
            updated = output.ToArray();
        }
        Assert.Equal(original, updated[..original.Length]);
        A2CrossReferenceStreamsAreWholeZlibStreams(updated, original.Length);
        using var reopened = PdfDocument.Open(updated);
        Assert.False(reopened.WasRepaired);
        A2FlateStreamsAreWholeZlibStreams(reopened);
    }

    private static readonly Lazy<SigningCertificate> A2Certificate = new(() =>
        SigningCertificates.CreateOwn("Max Mustermann", Path.Combine(Path.GetTempPath(), "pdf-knead-tests", $"m2a2-{Guid.NewGuid():N}.p12")));

    /// <summary>
    /// RFC 1950, 1.4, sentences 1 and 2; 2.1, sentences 1–14; 2.2, sentences 1–38; 2.3, sentences 1, 2 and 4; RFC 1951, 6, sentences 1–6
    /// (side Geltung, way Signieren): signing appends a revision with the appearance of the signature as a form packed with Flate and, behind
    /// a cross-reference stream, a cross-reference stream of its own. All of them are whole zlib streams.
    /// </summary>
    [Fact]
    public void Rfc1950_SignedRevision_FlateStreamsAreWholeZlibStreams()
    {
        var original = A2CompactFile();
        byte[] signed;
        using (var doc = PdfDocument.Open(original))
        {
            var signature = new InkElement
            {
                Rect = new PdfRectangle(20, 20, 180, 70),
                Strokes = [[0, 20, 40, 45, 80, 10, 120, 40, 155, 25]],
                StrokeWidth = 3,
                Color = 0x1B3A8C,
                Digital = new DigitalSigning("Max Mustermann · 14.12.2026 10:00"),
            };
            signed = PdfSigner.Sign(doc, 0, signature, A2Certificate.Value, new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.FromHours(1)));
        }
        Assert.Equal(original, signed[..original.Length]);
        A2CrossReferenceStreamsAreWholeZlibStreams(signed, original.Length);
        using var reopened = PdfDocument.Open(signed);
        Assert.False(reopened.WasRepaired);
        var streams = A2FlateStreamsAreWholeZlibStreams(reopened);
        Assert.Contains(streams, s => s.Dictionary.GetName(PdfName.Get("Subtype"))?.Value == "Form");
    }

    /// <summary>
    /// RFC 1950, 1.4, sentences 1 and 2; 2.1, sentences 1–14; 2.2, sentences 1–38; 2.3, sentences 1, 2 and 4; RFC 1951, 6, sentences 1–6
    /// (side Geltung, way Schwärzen): redaction rewrites the content of the page and blanks the covered part of an image. The written
    /// content and the blanked image are packed with Flate, as whole zlib streams.
    /// </summary>
    [Fact]
    public void Rfc1950_RedactedContentAndBlankedImage_AreWholeZlibStreams()
    {
        var pixels = new byte[20 * 10 * 3];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = (byte)(60 + i % 3 * 50 + i / 60);
        const string content = "q 100 0 0 50 20 120 cm /Im0 Do Q BT /F1 12 Tf 20 40 Td (Geheim und offen) Tj ET";
        var file = DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Font << /F1 4 0 R >> /XObject << /Im0 6 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            $"<< /Type /XObject /Subtype /Image /Width 20 /Height 10 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Length {pixels.Length} >>\n" +
            $"stream\n{Encoding.Latin1.GetString(pixels)}\nendstream");
        byte[] redacted;
        using (var doc = PdfDocument.Open(file))
        {
            var items = PageItem.From(doc);
            items[0] = items[0].WithElements([new RedactionElement { Rect = new PdfRectangle(20, 120, 60, 170) },
                                              new RedactionElement { Rect = new PdfRectangle(15, 35, 70, 55) }]);
            using var output = new MemoryStream();
            PdfWriter.Write(doc, items, output, new PdfSaveOptions { ApplyRedactions = true });
            redacted = output.ToArray();
        }
        using var after = PdfDocument.Open(redacted);
        var streams = A2FlateStreamsAreWholeZlibStreams(after);
        var image = Assert.Single(streams, s => s.Dictionary.GetName(PdfName.Get("Subtype"))?.Value == "Image");
        Assert.NotEqual(pixels, after.DecodeStream(image).Data);
        var parts = after.Pages[0].Dictionary.Get(PdfName.Contents) switch
        {
            PdfArray array => [.. Enumerable.Range(0, array.Count).Select(array.Get).OfType<PdfStream>()],
            PdfStream single => [single],
            _ => new List<PdfStream>(),
        };
        Assert.NotEmpty(parts);
        Assert.All(parts, p => Assert.Contains(p, streams));
    }

    // ------------------------------------------------------------ reading: header and sum

    private static byte[] A2PngChunk(string type, byte[] body)
    {
        var bytes = new byte[12 + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(bytes, body.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(bytes, 4);
        body.CopyTo(bytes, 8);
        var crc = Crc32.Update(Crc32.Update(0xFFFFFFFF, bytes.AsSpan(4, 4)), body) ^ 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8 + body.Length), crc);
        return bytes;
    }

    private static byte A2WithCheck(int cmf, int flg) => (byte)((flg & 0xE0) | (31 - ((cmf << 8) | (flg & 0xE0)) % 31) % 31);

    /// <summary>
    /// RFC 1950, 2.3, sentences 5, 6, 7 and 10; RFC 1951, 6, sentences 1–6 (side Lesen, Fall): a decompressor checks CMF, FLG and the
    /// Adler-32 and says so when one is wrong, refuses a method it does not know and a preset dictionary it does not have. A grey PNG page of
    /// 4 × 2 pixels, as a scanner delivers it, whose image data have a wrong sum, CM 7, a wrong FCHECK or FDICT set: reading it ends in the
    /// reader's error or marks the image as damaged, with and without the demand for complete data. Unchanged, the page reads as it is. The
    /// same check for a large image read row by row is <see cref="FilterNormTests.ImageRows_Adler32AsTheWholeStream_DamageReported"/> and
    /// <see cref="FilterNormTests.ImageRows_ZlibHeaderAsTheWholeStream"/>.
    /// </summary>
    [Theory]
    [InlineData("keiner", false)]
    [InlineData("keiner", true)]
    [InlineData("Summe", false)]
    [InlineData("Summe", true)]
    [InlineData("CM", false)]
    [InlineData("CM", true)]
    [InlineData("FCHECK", false)]
    [InlineData("FCHECK", true)]
    [InlineData("FDICT", false)]
    [InlineData("FDICT", true)]
    public void Rfc1950_PngWithAWrongZlibHeaderOrSum_ErrorOrDamage(string fault, bool complete)
    {
        byte[] rows = [0, 10, 20, 30, 40, 0, 50, 60, 70, 80];
        using var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(rows);
        var zlib = packed.ToArray();
        switch (fault)
        {
            case "Summe":
                zlib[^1] ^= 0x5A;
                break;
            case "CM":
                zlib[0] = 0x77;
                zlib[1] = A2WithCheck(zlib[0], zlib[1]);
                break;
            case "FCHECK":
                zlib[1] ^= 0x01;
                break;
            case "FDICT":
                var dictionary = new byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(dictionary, A2Adler32("Woerterbuch"u8));
                zlib = [zlib[0], A2WithCheck(zlib[0], zlib[1] | 0x20), .. dictionary, .. zlib.AsSpan(2)];
                break;
        }
        byte[] header = [0, 0, 0, 4, 0, 0, 0, 2, 8, 0, 0, 0, 0];
        byte[] png = [137, 80, 78, 71, 13, 10, 26, 10, .. A2PngChunk("IHDR", header), .. A2PngChunk("IDAT", zlib), .. A2PngChunk("IEND", [])];

        RgbaImage? image = null;
        var error = Record.Exception(() => image = PngDecoder.Decode(png, complete));
        if (fault == "keiner")
        {
            Assert.Null(error);
            Assert.False(image!.Damaged);
            return;
        }
        if (error is null) Assert.True(image!.Damaged, $"{fault}: ohne Fehler und ohne Schaden gelesen");
        else Assert.IsAssignableFrom<InvalidDataException>(error);
    }

    /// <summary>
    /// RFC 1950, 2.3, sentence 10 (side Lesen, Fall): the decompressor checks the Adler-32 also where the image needs no byte behind it. A
    /// grey PNG of 4 pixels per row whose image data are one stored block: once exactly as long as the image needs, so that the sum lies at
    /// byte 8 192 of the zlib data and behind (heights 1 637 and 1 638), once with bytes the image does not need before the sum (1 to
    /// 40 000). A wrong sum marks the image as damaged; with the right one it reads without damage (docs/FEHLERGEDAECHTNIS.md, No. 1428).
    /// </summary>
    [Theory]
    [InlineData(1637, 0)]
    [InlineData(1638, 0)]
    [InlineData(1637, 1)]
    [InlineData(10, 40_000)]
    public void Rfc1950_PngWhoseSumLiesBehindTheImageData_WrongSumDamaged(int height, int extra)
    {
        var rows = new byte[5 * height + extra];
        for (var i = 0; i < rows.Length; i++) rows[i] = i % 5 == 0 && i < 5 * height ? (byte)0 : (byte)(i * 7);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, 4);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        foreach (var wrong in new[] { false, true })
        {
            var sum = A2Adler32(rows) ^ (wrong ? 0x5A5Au : 0u);
            var length = (ushort)rows.Length;
            byte[] zlib = [0x78, 0x01, 1, (byte)length, (byte)(length >> 8), (byte)~length, (byte)(~length >> 8), .. rows,
                (byte)(sum >> 24), (byte)(sum >> 16), (byte)(sum >> 8), (byte)sum];
            byte[] png = [137, 80, 78, 71, 13, 10, 26, 10, .. A2PngChunk("IHDR", header), .. A2PngChunk("IDAT", zlib), .. A2PngChunk("IEND", [])];
            var image = PngDecoder.Decode(png, complete: true);
            Assert.Equal(wrong, image.Damaged);
            Assert.Equal(7, image.Pixels[0]);
        }
    }

    // ------------------------------------------------------------ reading deflate data

    /// <summary>
    /// RFC 1951, 3.3, sentence 4 (side Lesen): a decompressor takes any data set the format allows. A stored block of 65 535 bytes, then a
    /// block with fixed codes copying the longest length, 258, from the furthest distance, 32 768 (code 29 with all thirteen extra bits set),
    /// and one literal: the filter, whole and pooled, gives the data, without damage.
    /// </summary>
    [Fact]
    public void Rfc1951_LongestLengthFromTheFurthestDistance_ReadWithoutDamage()
    {
        var stored = new byte[65535];
        new Random(1951).NextBytes(stored);
        var bits = new A2Bits();
        A2StoredBlock(bits, false, stored);
        A2HuffmanBlock(bits, true, null, null, [A2Copy(258, 32768), A2Literal('E')]);
        byte[] expected = [.. stored, .. stored.AsSpan(65535 - 32768, 258), (byte)'E'];
        A2DecodedWholeWithoutDamage(A2Zlib(bits.ToArray(), expected), expected);
    }

    /// <summary>
    /// RFC 1951, 3.2.2, sentences 10–16, 18 and 19 (side Schreiben, Fall): the canonical codes of the packer follow from the code lengths in
    /// three steps. The example of the section, lengths 3, 3, 3, 3, 3, 2, 4, 4 for A to H, gives 010, 011, 100, 101, 110, 00, 1110, 1111 —
    /// from the packer (which keeps them bit-reversed, as they go into the stream from their most significant bit) and from the three steps
    /// written out here.
    /// </summary>
    [Fact]
    public void Rfc1951_CanonicalCodesOfTheExample_AsTheThreeStepsGiveThem()
    {
        byte[] lengths = [3, 3, 3, 3, 3, 2, 4, 4];
        string[] expected = ["010", "011", "100", "101", "110", "00", "1110", "1111"];
        var packer = StrongDeflate.Huffman.Codes(lengths);
        var steps = A2Codes(lengths);
        for (var s = 0; s < expected.Length; s++)
        {
            Assert.Equal(expected[s], string.Concat(Enumerable.Range(0, lengths[s]).Select(b => (packer[s] >> b & 1) == 1 ? '1' : '0')));
            Assert.Equal(expected[s], Convert.ToString(steps[s], 2).PadLeft(lengths[s], '0'));
        }
    }

    /// <summary>
    /// RFC 1951, 3.2.3, sentences 1–11, 13, 14 and 16 (side Lesen, Gegenfall): block type 11 is an error, and a distance never points back
    /// before the start of the output. A stored block of text, then a block of type 11 — or a block with fixed codes copying three bytes
    /// from 100 back, behind 21 bytes of output: the filter, whole and pooled, gives the text before the fault and counts the stream as
    /// damaged (S-A A09: what was unpacked stays).
    /// </summary>
    [Theory]
    [InlineData("BTYPE 11")]
    [InlineData("Abstand")]
    public void Rfc1951_BlockType11OrDistanceBeforeTheStart_DataBeforeIt_Damaged(string fault)
    {
        var text = "Bis hierher gelesen. "u8.ToArray();
        var bits = new A2Bits();
        A2StoredBlock(bits, false, text);
        if (fault == "BTYPE 11")
        {
            bits.Value(1, 1);
            bits.Value(3, 2);
            bits.Value(0, 13);
        }
        else
        {
            Assert.True(100 > text.Length);
            A2HuffmanBlock(bits, true, null, null, [A2Copy(3, 100)]);
        }
        var stream = A2Zlib(bits.ToArray(), text);
        var whole = StreamFilters.Decode(stream, A2FlateFilter);
        using var pooled = StreamFilters.DecodePooled(stream, A2FlateFilter, out var pooledDamage);
        Assert.True(whole.Truncated, "ganzer Strom nicht beschädigt");
        Assert.True(pooledDamage, "gepoolt nicht beschädigt");
        Assert.Equal(Encoding.ASCII.GetString(text), Encoding.ASCII.GetString(whole.Data));
        Assert.Equal(Encoding.ASCII.GetString(text), Encoding.ASCII.GetString(pooled.Span));
    }

    private delegate int A2RunLengthsFn(ReadOnlySpan<byte> lit, ReadOnlySpan<byte> dist, Span<byte> symbols, Span<byte> extras, out int hlit,
        out int hdist);

    /// <summary>
    /// RFC 1951, 3.2.7, sentences 1–8, 10 and 11 (side Schreiben, Fall): code lengths are run-length coded — 16 repeats the previous length
    /// 3 to 6 times by two extra bits, 17 and 18 repeat zero. The example of the section: twelve lengths of 8 become 8, 16 (extra bits 11), 16
    /// (extra bits 10). The packer writes exactly these symbols for them, and its whole sequence, expanded after the rules of the section,
    /// gives back the HLIT + 257 literal/length and HDIST + 1 distance code lengths.
    /// </summary>
    [Fact]
    public void Rfc1951_RunLengthsOfTheExample_EightAndTwiceSixteen()
    {
        var runLengths = typeof(StrongDeflate).GetMethod("RunLengths", BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate<A2RunLengthsFn>();
        var lit = new byte[286];
        var dist = new byte[30];
        for (var i = 0; i < 12; i++) lit[i] = 8;
        lit[256] = 8;
        dist[0] = dist[1] = 1;
        var symbols = new byte[316];
        var extras = new byte[316];
        var count = runLengths(lit, dist, symbols, extras, out var hlit, out var hdist);

        Assert.Equal([8, 16, 16], symbols[..3]);
        Assert.Equal([0, 3, 2], extras[..3]);

        var expanded = new List<byte>();
        for (var i = 0; i < count; i++)
        {
            switch (symbols[i])
            {
                case < 16:
                    expanded.Add(symbols[i]);
                    break;
                case 16:
                    Assert.InRange(extras[i], 0, 3);
                    expanded.AddRange(Enumerable.Repeat(expanded[^1], 3 + extras[i]));
                    break;
                case 17:
                    Assert.InRange(extras[i], 0, 7);
                    expanded.AddRange(new byte[3 + extras[i]]);
                    break;
                default:
                    Assert.Equal(18, symbols[i]);
                    Assert.InRange(extras[i], 0, 127);
                    expanded.AddRange(new byte[11 + extras[i]]);
                    break;
            }
        }
        Assert.Equal([.. lit[..hlit], .. dist[..hdist]], expanded);
    }

    /// <summary>
    /// RFC 1951, 3.2.7, sentences 1–8, 10 and 11 (side Lesen, Fall): if only one distance code is used, it is coded with one bit, not zero
    /// (an incomplete code). A foreign dynamic block with the literal/length codes of a, b, 256 and 264 (two bits each) and exactly one
    /// distance code length of 1: „a“, ten bytes from one back, „b“ — the filter, whole and pooled, gives eleven a and a b, without damage.
    /// </summary>
    [Fact]
    public void Rfc1951_DynamicBlockWithOneDistanceCodeOfOneBit_ReadWithoutDamage()
    {
        var lit = new byte[265];
        lit['a'] = lit['b'] = lit[256] = lit[264] = 2;
        var bits = new A2Bits();
        A2HuffmanBlock(bits, true, lit, [1], [A2Literal('a'), A2Copy(10, 1), A2Literal('b')]);
        var expected = "aaaaaaaaaaab"u8.ToArray();
        A2DecodedWholeWithoutDamage(A2Zlib(bits.ToArray(), expected), expected);
    }

    /// <summary>
    /// RFC 1951, 3.2.7, sentences 1–8, 10 and 11 (side Lesen, Gegenfall): one distance code of zero bits means no distance codes are used —
    /// the data are all literals. A foreign dynamic block with the codes of a, b, c and 256 (two bits each) and a single distance code
    /// length of 0, „abcabc“ as literals: the filter, whole and pooled, gives them, without damage.
    /// </summary>
    [Fact]
    public void Rfc1951_DynamicBlockWithOneDistanceCodeOfZeroBits_LiteralsOnly_ReadWithoutDamage()
    {
        var lit = new byte[257];
        lit['a'] = lit['b'] = lit['c'] = lit[256] = 2;
        var bits = new A2Bits();
        A2HuffmanBlock(bits, true, lit, [0], A2Literals("abcabc"));
        var expected = "abcabc"u8.ToArray();
        A2DecodedWholeWithoutDamage(A2Zlib(bits.ToArray(), expected), expected);
    }
}
