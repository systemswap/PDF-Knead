using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// Damage inside compressed data keeps every byte decoded before it (RFC 1951, 3.2.3; S-A A09): the decoders of the .NET base class
/// library throw at the damage without counting the bytes they had written in the same call, so the data before it are recovered by a second
/// pass (<see cref="DecoderInput"/>; docs/FEHLERGEDAECHTNIS.md, No. 1426). Checked for the whole stream, the pooled one, the rows of a large
/// image and Brotli.
/// </summary>
public sealed class DecoderSalvageTests
{
    private static readonly PdfDictionary FlateFilter = TestPdf.Dict(("Filter", PdfName.Get("FlateDecode")));
    private static readonly PdfDictionary BrotliFilter = TestPdf.Dict(("Filter", PdfName.Get("BrotliDecode")));

    private static byte[] Sample(int length, int seed)
    {
        var rng = new Random(seed);
        var b = new byte[length];
        rng.NextBytes(b);
        return b;
    }

    /// <summary>
    /// Intact Deflate data — stored blocks of <paramref name="data"/> (RFC 1951, 3.2.4) — followed by a fault: a block of type 11, or a block
    /// with fixed codes holding the literal „A“ and then a copy whose distance code is 30, which 3.2.5 does not assign. In a zlib frame with
    /// the sum of the data (RFC 1950, 2.2).
    /// </summary>
    private static byte[] DamagedBehind(byte[] data, string fault)
    {
        var bytes = new List<byte> { 0x78, 0x01 };
        for (var at = 0; at < data.Length; at += 65535)
        {
            var length = Math.Min(65535, data.Length - at);
            bytes.AddRange([0, (byte)length, (byte)(length >> 8), (byte)~length, (byte)(~length >> 8)]);
            bytes.AddRange(data.AsSpan(at, length).ToArray());
        }
        var bits = new List<int>();
        void Value(int v, int n) { for (var i = 0; i < n; i++) bits.Add(v >> i & 1); }
        void Code(int c, int n) { for (var i = n - 1; i >= 0; i--) bits.Add(c >> i & 1); }
        Value(1, 1);
        if (fault == "BTYPE 11") Value(3, 2);
        else
        {
            Value(1, 2);
            Code(0x30 + 'A', 8);   // literal 65 of the fixed code (RFC 1951, 3.2.6)
            Code(1, 7);            // length 3
            Code(30, 5);           // distance code 30
        }
        for (var i = 0; i < 16; i++) bits.Add(0);
        var tail = new byte[(bits.Count + 7) / 8];
        for (var i = 0; i < bits.Count; i++) tail[i / 8] |= (byte)(bits[i] << (i % 8));
        bytes.AddRange(tail);
        var sum = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(sum, Flate.Adler32(data));
        bytes.AddRange(sum);
        return [.. bytes];
    }

    /// <summary>
    /// 21 bytes, and 200 000 bytes — several reads of the decoder, so the second pass feeds byte by byte only from shortly before the damage —
    /// stored, then the fault: the whole stream and the pooled one give every byte before it (with the fixed block also its literal „A“) and
    /// count as damaged; before, a small stream gave nothing, a large one lost what the last read of the decoder had written.
    /// </summary>
    [Theory]
    [InlineData(21, "BTYPE 11")]
    [InlineData(21, "Abstandscode 30")]
    [InlineData(200_000, "BTYPE 11")]
    [InlineData(200_000, "Abstandscode 30")]
    public void Flate_FaultBehindIntactData_EveryByteBeforeItKept(int length, string fault)
    {
        var data = Sample(length, length);
        byte[] expected = fault == "BTYPE 11" ? data : [.. data, (byte)'A'];
        var stream = DamagedBehind(data, fault);
        var whole = StreamFilters.Decode(stream, FlateFilter);
        using var pooled = StreamFilters.DecodePooled(stream, FlateFilter, out var pooledDamage);
        Assert.True(whole.Truncated);
        Assert.True(pooledDamage);
        Assert.Equal(expected.Length, whole.Data.Length);
        Assert.Equal(expected, whole.Data);
        Assert.Equal(expected, pooled.Span.ToArray());
    }

    /// <summary>
    /// A large grey image read row by row (<c>ImageRows</c>): 300 of 512 bytes stored, then a block of type 11 — the four whole rows and 44
    /// bytes of the fifth come out as the whole stream gives them, the rest is 0, and the document notes the damage; before, the fifth row was
    /// lost.
    /// </summary>
    [Fact]
    public void ImageRows_FaultInsideARow_ItsBytesBeforeTheFaultKept()
    {
        const int width = 64, height = 8;
        var data = Sample(300, 3);
        var zlib = DamagedBehind(data, "BTYPE 11");
        using var doc = Core.Pdf.Document.PdfDocument.Open(DocumentStructureNormTests.FileOf(
            ["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
             "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>",
             "<< /Length 0 >>\nstream\n\nendstream",
             $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode " +
             $"/Length {zlib.Length} >>\nstream\n{Encoding.Latin1.GetString(zlib)}\nendstream"]));
        var read = new byte[width * height];
        using (var rows = Assert.IsType<Core.Pdf.Graphics.ImageRows>(Core.Pdf.Graphics.ImageRows.Open(doc, Assert.IsType<PdfStream>(doc.GetObject(5)), width)))
            for (var y = 0; y < height && rows.Read(read.AsSpan(y * width, width)); y++) { }
        Assert.Equal(data, read[..300]);
        Assert.All(read[300..], b => Assert.Equal(0, b));
        Assert.Contains(Tr.T("Mindestens ein Datenstrom ist beschädigt und nur teilweise lesbar."), doc.Problems);
        Assert.Equal(data, StreamFilters.Decode(zlib, FlateFilter).Data);
    }

    /// <summary>
    /// Brotli with a damaged byte near its end: the whole stream and the pooled one give exactly what a decoder fed one byte at a time hands
    /// back before it throws — the most that comes before the damage — and count as damaged.
    /// </summary>
    [Fact]
    public void Brotli_DamageNearTheEnd_AsMuchAsADecoderFedByteByByteGives()
    {
        var text = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, 6000).Select(i => $"Zeile {i * 7919 % 10007} ")));
        using var packed = new MemoryStream();
        using (var brotli = new BrotliStream(packed, CompressionLevel.Fastest, leaveOpen: true)) brotli.Write(text);
        var stream = packed.ToArray();
        byte[]? expected = null;
        for (var at = stream.Length - 8; at > stream.Length / 2 && expected is null; at--)
        {
            var damaged = (byte[])stream.Clone();
            damaged[at] ^= 0xFF;
            expected = ByteByByte(damaged);
            if (expected is not null) stream = damaged;
        }
        Assert.NotNull(expected);
        Assert.NotEmpty(expected);
        var whole = StreamFilters.Decode(stream, BrotliFilter);
        using var pooled = StreamFilters.DecodePooled(stream, BrotliFilter, out var pooledDamage);
        Assert.True(whole.Truncated);
        Assert.True(pooledDamage);
        Assert.Equal(expected, whole.Data);
        Assert.Equal(expected, pooled.Span.ToArray());
    }

    /// <summary>What a Brotli decoder fed one input byte at a time gives before it throws; null where it does not throw.</summary>
    private static byte[]? ByteByByte(byte[] stream)
    {
        var output = new List<byte>();
        try
        {
            using var decoder = new BrotliStream(new OneByOne(stream), CompressionMode.Decompress);
            var buffer = new byte[4096];
            int read;
            while ((read = decoder.Read(buffer, 0, buffer.Length)) > 0) output.AddRange(buffer.AsSpan(0, read).ToArray());
            return null;
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException)
        {
            return [.. output];
        }
    }

    /// <summary>A stream that hands out one byte per read.</summary>
    private sealed class OneByOne(byte[] data) : Stream
    {
        private int _at;

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_at >= data.Length || count == 0) return 0;
            buffer[offset] = data[_at++];
            return 1;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _at; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
