using System.Text;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Filters.Jbig2;
using PdfKnead.Core.Pdf.Filters.Jpx;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

// M2, ITU-T T.800, A.1 to A.5 (package f2): the delimiting and fixed information marker segments of a codestream, read by the decoder and walked
// by the metadata cleaner; each test is written from the sentences it names. The helpers of this file (marker segments, boxes, a JP2 file, a
// codestream built packet by packet after Annex B with its headers in the bit stream, in PPT or in PPM) serve the packages f1, f3, f4, f5, f7,
// f8 and f9 as well.
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of package f2 (shared with f1 to f9)

    internal static byte[] F2Be16(int v) => [(byte)(v >> 8), (byte)v];

    internal static byte[] F2Be32(long v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];

    /// <summary>A marker segment: the marker, the length (its two bytes and the parameters), the parameters (ITU-T T.800, A.1.3).</summary>
    internal static byte[] F2Seg(int marker, params byte[] parameters) => [.. F2Be16(marker), .. F2Be16(parameters.Length + 2), .. parameters];

    /// <summary>A box with LBox, TBox and the contents joined (ITU-T T.800, I.4).</summary>
    internal static byte[] F2Box(string type, params byte[][] parts)
    {
        var contents = parts.SelectMany(p => p).ToArray();
        return [.. F2Be32(8 + contents.Length), .. Encoding.ASCII.GetBytes(type), .. contents];
    }

    /// <summary>The signature box and the file type box of a JP2 file (ITU-T T.800, I.5.1, I.5.2): brand „jp2 “, compatible with „jp2 “.</summary>
    internal static readonly byte[] F2Start =
        [0, 0, 0, 12, (byte)'j', (byte)'P', (byte)' ', (byte)' ', 0x0D, 0x0A, 0x87, 0x0A, .. F2Box("ftyp", "jp2 "u8.ToArray(), [0, 0, 0, 0], "jp2 "u8.ToArray())];

    /// <summary>The image header box (ITU-T T.800, I.5.3.1): height, width, components, bit depth, compression 7, colour space known.</summary>
    internal static byte[] F2Ihdr(int width, int height, int components, int depth = 8) =>
        F2Box("ihdr", F2Be32(height), F2Be32(width), F2Be16(components), [(byte)(depth - 1), 7, 0, 0]);

    /// <summary>An enumerated colour specification box (ITU-T T.800, I.5.3.3): 16 sRGB, 17 greyscale.</summary>
    internal static byte[] F2Colr(int enumerated) => F2Box("colr", [1, 0, 0], F2Be32(enumerated));

    /// <summary>A channel definition box (ITU-T T.800, I.5.3.6) with (channel, type, association) per channel.</summary>
    internal static byte[] F2Cdef(params (int Channel, int Type, int Association)[] channels) =>
        F2Box("cdef", [F2Be16(channels.Length), .. channels.Select(c => (byte[])[.. F2Be16(c.Channel), .. F2Be16(c.Type), .. F2Be16(c.Association)])]);

    /// <summary>
    /// A JP2 file: signature, file type, the JP2 header box (image header, colour specification for grey or sRGB by the number of components,
    /// <paramref name="header"/> behind them), <paramref name="before"/>, the contiguous codestream box, <paramref name="after"/>.
    /// </summary>
    internal static byte[] F2Jp2(byte[] codestream, int width = 8, int height = 4, int components = 3, byte[][]? header = null, byte[][]? before = null,
        byte[][]? after = null)
    {
        var jp2h = F2Box("jp2h", [F2Ihdr(width, height, components), F2Colr(components < 3 ? 17 : 16), .. header ?? []]);
        return [.. F2Start, .. jp2h, .. (before ?? []).SelectMany(b => b), .. F2Box("jp2c", codestream), .. (after ?? []).SelectMany(b => b)];
    }

    /// <summary>The bits of a packet header, highest first, with the bit stuffing of ITU-T T.800, B.10.1 (after 0xFF the next byte carries 7 bits).</summary>
    internal sealed class F2Bits
    {
        private readonly List<byte> _bytes = [];
        private int _value, _filled, _capacity = 8;

        public void Bit(int bit)
        {
            _value = _value << 1 | (bit & 1);
            if (++_filled < _capacity) return;
            _bytes.Add((byte)_value);
            _capacity = _value == 0xFF ? 7 : 8;
            _value = 0;
            _filled = 0;
        }

        public void Bits(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--) Bit(value >> i & 1);
        }

        /// <summary>The number of coding passes (ITU-T T.800, B.10.6, Table B.4).</summary>
        public void Passes(int n)
        {
            if (n == 1) Bit(0);
            else if (n == 2) Bits(0b10, 2);
            else if (n <= 5) Bits(0b1100 | (n - 3), 4);
            else if (n <= 36) Bits(0b1111 << 5 | (n - 6), 9);
            else Bits(0b111111111 << 7 | (n - 37), 16);
        }

        public byte[] Finish()
        {
            if (_filled > 0)
            {
                _bytes.Add((byte)(_value << (_capacity - _filled)));
                _filled = 0;
            }
            if (_bytes.Count > 0 && _bytes[^1] == 0xFF) _bytes.Add(0);
            return [.. _bytes];
        }
    }

    /// <summary>One packet of the single tile of an <see cref="F2Image"/>: its layer, resolution and component, its header and its body.</summary>
    internal sealed record F2Packet(int Layer, int Resolution, int Component, byte[] Header, byte[] Body);

    /// <summary>
    /// A codestream of one tile (ITU-T T.800, Annexes A and B): 64 × 64 code-blocks, one precinct per resolution, the 5-3 filter (or the 9-7 one
    /// with expounded steps of mantissa 0), guard bits 2. Each sub-band with an area has one code-block; in layer 0 it is included with the
    /// zero bit planes that put its top plane at 3 and one coding pass, the cleanup pass of <see cref="F2Cleanup"/>; later layers are empty.
    /// <see cref="Empty"/>: every packet empty.
    /// </summary>
    internal sealed class F2Image
    {
        public int Width = 8, Height = 4;
        public int Components = 3;
        public int Depth = 8;

        /// <summary>The bit depth of each component (null: <see cref="Depth"/> for all).</summary>
        public int[]? Depths;

        /// <summary>XRsiz and YRsiz of each component (null: 1).</summary>
        public int[]? Dx, Dy;

        public int Rsiz;
        public int Levels = 1, Layers = 1, Order, Scod, Mct;
        public bool Reversible = true;
        public bool Empty;

        /// <summary>The exponents of QCD (null: the depth plus the gain of each sub-band, ITU-T T.800, Table E.1).</summary>
        public int[]? Exponents;

        /// <summary>Segments right behind SIZ, and behind COD and QCD.</summary>
        public List<byte[]> AfterSiz = [], MainMarkers = [];

        /// <summary>Segments of the header of tile-part i.</summary>
        public Func<int, byte[]>? PartMarkers;

        /// <summary>Where the packet headers stand: 0 in the bit stream, 1 in PPT, 2 in PPM.</summary>
        public int Headers;

        /// <summary>With <see cref="Headers"/> 1: all PPT in the header of this tile-part.</summary>
        public int? PptPart;

        /// <summary>The headers in PPT or PPM and once more in the bit stream.</summary>
        public bool HeadersAlsoInStream;

        /// <summary>EPH behind each packet header where Scod bit 2 is set; <see cref="EphAlways"/> also without it.</summary>
        public bool Eph = true, EphAlways;

        /// <summary>With PPT or PPM: an EPH in the bit stream too, before the body of each packet.</summary>
        public bool EphInStream;

        /// <summary>The number of packets in each tile-part (null: one tile-part with all).</summary>
        public int[]? Split;

        /// <summary>The packets written, in place of those of the progression order (null: all of them).</summary>
        public Func<List<F2Packet>, List<F2Packet>>? Select;

        public bool Eoc = true;

        public int DepthOf(int c) => Depths?[c] ?? Depth;

        public int DxOf(int c) => Dx?[c] ?? 1;

        public int DyOf(int c) => Dy?[c] ?? 1;

        /// <summary>The exponent of sub-band b of a component in the order of QCD: LL, then HL, LH, HH per level from the lowest resolution.</summary>
        public int Exponent(int band)
        {
            if (Exponents is { } e) return e[Math.Min(band, e.Length - 1)];
            var gain = band == 0 ? 0 : (band - 1) % 3 switch { 0 or 1 => 1, _ => 2 };
            return Depth + gain;
        }
    }

    private static int F2Ceil(int value, int divisor) => (value + divisor - 1) / divisor;

    /// <summary>The sub-bands of resolution r of a component of width w and height h (ITU-T T.800, B.5): (index in QCD, width, height) for LL
    /// or HL, LH, HH.</summary>
    private static List<(int Band, int W, int H)> F2Bands(int w, int h, int levels, int r)
    {
        if (r == 0)
        {
            var n0 = 1 << levels;
            return [(0, F2Ceil(w, n0), F2Ceil(h, n0))];
        }
        var n = 1 << (levels - r + 1);
        int lowW = F2Ceil(w, n), lowH = F2Ceil(h, n), highW = F2Ceil(w, n / 2) - lowW, highH = F2Ceil(h, n / 2) - lowH;
        var first = 1 + 3 * (r - 1);
        return [(first, highW, lowH), (first + 1, lowW, highH), (first + 2, highW, highH)];
    }

    /// <summary>
    /// The cleanup pass of bit-plane 3 of a code-block of at most three rows (ITU-T T.800, D.3.4 without run length: fewer than four rows; the
    /// contexts of Tables D.1 to D.3), coded with the MQ coder and without its closing marker: the coefficients of a magnitude from 8 to 15
    /// become significant. Orientation 0 LL, 1 HL, 2 LH, 3 HH.
    /// </summary>
    internal static byte[] F2Cleanup(int w, int h, int orientation, Func<int, int, int> value)
    {
        Assert.True(h < 4);
        var sign = new int[w * h];
        int At(int x, int y) => x < 0 || y < 0 || x >= w || y >= h ? 0 : sign[y * w + x];
        var contexts = JpxBlockDecoder.InitialContexts();
        var mq = new MqEncoder();
        for (var x = 0; x < w; x++)
            for (var y = 0; y < h; y++)
            {
                int hs = Math.Abs(At(x - 1, y)) + Math.Abs(At(x + 1, y)), vs = Math.Abs(At(x, y - 1)) + Math.Abs(At(x, y + 1));
                var ds = Math.Abs(At(x - 1, y - 1)) + Math.Abs(At(x + 1, y - 1)) + Math.Abs(At(x - 1, y + 1)) + Math.Abs(At(x + 1, y + 1));
                if (orientation == 1) (hs, vs) = (vs, hs);
                var zero = orientation == 3
                    ? (hs + vs, ds) switch { (_, >= 3) => 8, (>= 1, 2) => 7, (0, 2) => 6, (>= 2, 1) => 5, (1, 1) => 4, (0, 1) => 3, (>= 2, 0) => 2, (1, 0) => 1, _ => 0 }
                    : (hs, vs, ds) switch { (2, _, _) => 8, (1, >= 1, _) => 7, (1, 0, >= 1) => 6, (1, 0, 0) => 5, (0, 2, _) => 4, (0, 1, _) => 3, (0, 0, >= 2) => 2, (0, 0, 1) => 1, _ => 0 };
                var v = value(x, y);
                var bit = Math.Abs(v) >> 3 & 1;
                mq.Encode(contexts, zero, bit);
                if (bit == 0) continue;
                var horizontal = Math.Sign(At(x - 1, y) + At(x + 1, y));
                var vertical = Math.Sign(At(x, y - 1) + At(x, y + 1));
                var (context, xor) = (horizontal, vertical) switch
                {
                    (1, 1) => (13, 0), (1, 0) => (12, 0), (1, -1) => (11, 0), (0, 1) => (10, 0), (0, 0) => (9, 0),
                    (0, -1) => (10, 1), (-1, 1) => (11, 1), (-1, 0) => (12, 1), _ => (13, 1),
                };
                mq.Encode(contexts, context, (v < 0 ? 1 : 0) ^ xor);
                sign[y * w + x] = v < 0 ? -1 : 1;
            }
        var raw = mq.Finish();
        var length = raw.Length - 1;
        if (length > 0 && raw[length - 1] == 0xFF) length--;
        return raw[..length];
    }

    /// <summary>The packets of the tile in the progression order of <see cref="F2Image.Order"/> (one precinct per resolution).</summary>
    internal static List<F2Packet> F2Packets(F2Image im)
    {
        var resolutions = im.Levels + 1;
        IEnumerable<(int L, int R, int C)> order = im.Order switch
        {
            0 => from l in Enumerable.Range(0, im.Layers) from r in Enumerable.Range(0, resolutions) from c in Enumerable.Range(0, im.Components) select (l, r, c),
            1 => from r in Enumerable.Range(0, resolutions) from l in Enumerable.Range(0, im.Layers) from c in Enumerable.Range(0, im.Components) select (l, r, c),
            2 => from r in Enumerable.Range(0, resolutions) from c in Enumerable.Range(0, im.Components) from l in Enumerable.Range(0, im.Layers) select (l, r, c),
            _ => from c in Enumerable.Range(0, im.Components) from r in Enumerable.Range(0, resolutions) from l in Enumerable.Range(0, im.Layers) select (l, r, c),
        };
        var packets = new List<F2Packet>();
        foreach (var (l, r, c) in order)
        {
            var bands = F2Bands(F2Ceil(im.Width, im.DxOf(c)), F2Ceil(im.Height, im.DyOf(c)), im.Levels, r).Where(b => b.W * b.H > 0).ToList();
            if (l > 0 || im.Empty || bands.Count == 0)
            {
                packets.Add(new F2Packet(l, r, c, [0], []));
                continue;
            }
            var bits = new F2Bits();
            bits.Bit(1);
            var body = new List<byte>();
            foreach (var (band, w, h) in bands)
            {
                var orientation = band == 0 ? 0 : 1 + (band - 1) % 3;
                int[] magnitudes = [0, 9, -12, 0, 14, -8, 0, 11];
                var data = F2Cleanup(w, h, orientation, (x, y) => magnitudes[(3 * x + 5 * y + 7 * c + 2 * band + r) % magnitudes.Length]);
                bits.Bit(1);   // included in layer 0: a tag tree of one leaf, value 0
                var zero = Math.Max(0, im.Exponent(band) - 3);   // Mb = 2 + ε − 1; top plane Mb − 1 − zero = 3
                for (var z = 0; z < zero; z++) bits.Bit(0);
                bits.Bit(1);
                bits.Passes(1);
                var extra = Math.Max(0, 32 - int.LeadingZeroCount(data.Length) - 3);
                for (var i = 0; i < extra; i++) bits.Bit(1);   // Lblock from 3 up as far as the length needs
                bits.Bit(0);
                bits.Bits(data.Length, 3 + extra);
                body.AddRange(data);
            }
            packets.Add(new F2Packet(l, r, c, bits.Finish(), [.. body]));
        }
        return im.Select is { } select ? select(packets) : packets;
    }

    /// <summary>The main header of <paramref name="im"/>: SOC, SIZ, the segments behind SIZ, COD, QCD, the further segments, PPM.</summary>
    private static byte[] F2MainHeader(F2Image im, byte[]? ppm)
    {
        var b = new List<byte> { 0xFF, 0x4F };
        var siz = new List<byte>();
        siz.AddRange(F2Be16(im.Rsiz));
        foreach (var v in new long[] { im.Width, im.Height, 0, 0, im.Width, im.Height, 0, 0 }) siz.AddRange(F2Be32(v));
        siz.AddRange(F2Be16(im.Components));
        for (var c = 0; c < im.Components; c++) siz.AddRange([(byte)(im.DepthOf(c) - 1), (byte)im.DxOf(c), (byte)im.DyOf(c)]);
        b.AddRange(F2Seg(0xFF51, [.. siz]));
        foreach (var m in im.AfterSiz) b.AddRange(m);
        b.AddRange(F2Seg(0xFF52, [(byte)im.Scod, (byte)im.Order, .. F2Be16(im.Layers), (byte)im.Mct, (byte)im.Levels, 4, 4, 0, (byte)(im.Reversible ? 1 : 0)]));
        var bands = 3 * im.Levels + 1;
        b.AddRange(im.Reversible
            ? F2Seg(0xFF5C, [0x40, .. Enumerable.Range(0, im.Exponents?.Length ?? bands).Select(i => (byte)(im.Exponent(i) << 3))])
            : F2Seg(0xFF5C, [0x42, .. Enumerable.Range(0, im.Exponents?.Length ?? bands).SelectMany(i => F2Be16(im.Exponent(i) << 11))]));
        foreach (var m in im.MainMarkers) b.AddRange(m);
        if (ppm is not null) b.AddRange(F2Seg(0xFF60, [0, .. ppm]));
        return [.. b];
    }

    /// <summary>A tile-part of tile 0: SOT with Psot (0 where <paramref name="noLength"/>), the header segments, SOD, the body.</summary>
    internal static byte[] F2TilePart(int index, int count, byte[] markers, byte[] body, bool noLength = false)
    {
        var length = noLength ? 0 : 12 + markers.Length + 2 + body.Length;
        return [0xFF, 0x90, 0, 10, 0, 0, .. F2Be32(length), (byte)index, (byte)count, .. markers, 0xFF, 0x93, .. body];
    }

    /// <summary>The main header and the tile-parts of <paramref name="im"/>.</summary>
    internal static (byte[] Main, List<byte[]> Parts) F2Pieces(F2Image im)
    {
        var packets = F2Packets(im);
        var split = im.Split ?? [packets.Count];
        var eph = (im.Scod & 4) != 0 && im.Eph || im.EphAlways;
        byte[] Header(F2Packet p) => [.. p.Header, .. eph ? (byte[])[0xFF, 0x92] : []];
        var partHeaders = new List<byte[]>();
        var partBodies = new List<byte[]>();
        var at = 0;
        foreach (var n in split)
        {
            var headers = new List<byte>();
            var body = new List<byte>();
            foreach (var p in packets.Skip(at).Take(n))
            {
                if ((im.Scod & 2) != 0) body.AddRange([0xFF, 0x91, 0, 4, .. F2Be16(packets.IndexOf(p))]);
                if (im.Headers == 0) body.AddRange(Header(p));
                else
                {
                    headers.AddRange(Header(p));
                    if (im.EphInStream) body.AddRange([0xFF, 0x92]);
                    if (im.HeadersAlsoInStream) body.AddRange(Header(p));
                }
                body.AddRange(p.Body);
            }
            partHeaders.Add([.. headers]);
            partBodies.Add([.. body]);
            at += n;
        }
        byte[]? ppm = im.Headers == 2 ? [.. partHeaders.SelectMany(h => (byte[])[.. F2Be32(h.Length), .. h])] : null;
        var parts = new List<byte[]>();
        for (var i = 0; i < split.Length; i++)
        {
            var markers = new List<byte>(im.PartMarkers?.Invoke(i) ?? []);
            if (im.Headers == 1)
            {
                byte[] ppt = im.PptPart is { } only ? (i == only ? [.. partHeaders.SelectMany(h => h)] : []) : partHeaders[i];
                if (ppt.Length > 0) markers.AddRange(F2Seg(0xFF61, [0, .. ppt]));
            }
            parts.Add(F2TilePart(i, split.Length, [.. markers], partBodies[i]));
        }
        return (F2MainHeader(im, ppm), parts);
    }

    /// <summary>The codestream of <paramref name="im"/>.</summary>
    internal static byte[] F2Codestream(F2Image im)
    {
        var (main, parts) = F2Pieces(im);
        return [.. main, .. parts.SelectMany(p => p), .. im.Eoc ? (byte[])[0xFF, 0xD9] : []];
    }

    /// <summary>The planes the decoder gives and whether it reports damage; null where it refuses the data.</summary>
    internal static (ushort[][] Planes, bool Truncated)? F2Decode(byte[] data)
    {
        try
        {
            var planes = JpxDecoder.DecodePlanes(data, long.MaxValue);
            return (planes.Planes, planes.Truncated);
        }
        catch (JpxException)
        {
            return null;
        }
    }

    /// <summary>The planes of data the decoder reads without damage.</summary>
    internal static ushort[][] F2Clean(byte[] data)
    {
        var decoded = F2Decode(data);
        Assert.NotNull(decoded);
        Assert.False(decoded.Value.Truncated, "die Vergleichsdaten gelten als beschädigt");
        return decoded.Value.Planes;
    }

    /// <summary>A one-page file whose page draws the image XObject /Im1 (object 6) with <paramref name="entries"/> and <paramref name="data"/> as stored.</summary>
    internal static byte[] F2PdfWithImage(byte[] data, params (string Key, PdfObject Value)[] entries)
    {
        var pdf = TestPdf.Simple(1);
        var image = pdf.Add(new PdfStream(TestPdf.Dict([("Type", TestPdf.N("XObject")), ("Subtype", TestPdf.N("Image")), ("Filter", TestPdf.N("JPXDecode")),
            .. entries]), data));
        var page = (PdfDictionary)pdf.Get(5);
        page.Set(PdfName.Resources, TestPdf.Dict(("XObject", TestPdf.Dict(("Im1", TestPdf.Ref(image))))));
        pdf.Replace(4, TestPdf.FlateStream("q 80 0 0 40 20 20 cm /Im1 Do Q"u8.ToArray()));
        return pdf.Build();
    }

    /// <summary>The image /Im1 of the first page of a saved file and its data as stored.</summary>
    internal static (PdfStream Image, byte[] Raw) F2SavedImage(PdfDocument doc)
    {
        var image = (PdfStream)doc.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im1"))!;
        Assert.Equal("JPXDecode", Assert.Single(StreamFilters.Chain(image.Dictionary)).Name);
        return (image, doc.GetRawStreamData(image));
    }

    /// <summary>Saves <paramref name="file"/> with <paramref name="options"/>.</summary>
    internal static byte[] F2Save(byte[] file, PdfSaveOptions? options = null)
    {
        using var doc = PdfDocument.Open(file);
        using var output = new MemoryStream();
        PdfWriter.Write(doc, output, options ?? new PdfSaveOptions());
        return output.ToArray();
    }

    /// <summary>A comment segment (ITU-T T.800, A.9.2) in Latin-1 (Rcom 1).</summary>
    internal static byte[] F2Com(string text) => F2Seg(0xFF64, [0, 1, .. Encoding.Latin1.GetBytes(text)]);

    // ------------------------------------------------------------ ITU-T T.800, A.1

    /// <summary>
    /// ITU-T T.800, A.1, sentences 11–16: the length of a marker segment counts its own two bytes, so it is at least 2; the decoder finds the
    /// next marker only through it. A comment segment with the length 0 or 1 in the main header leaves no way to the next segment: the
    /// codestream is refused. The same in a tile-part header ends that header: what was read is shown, and the codestream counts as damaged.
    /// The metadata cleaner walks both without an exception.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void F2_SegmentLengthBelowTwo_MainHeaderRefused_TilePartReported(int length)
    {
        byte[] bad = [0xFF, 0x64, 0, (byte)length, 0, 1, 0x41, 0x42];
        var main = F2Codestream(new F2Image { MainMarkers = [bad] });
        var tile = F2Codestream(new F2Image { Split = [3, 3], PartMarkers = i => i == 1 ? bad : [] });
        Assert.Null(F2Decode(main));
        var read = F2Decode(tile);
        Assert.NotNull(read);
        Assert.True(read.Value.Truncated);
        Assert.Null(Record.Exception(() => ObjectMetadata.Jpx(main)));
        Assert.Null(Record.Exception(() => ObjectMetadata.Jpx(tile)));
        Assert.Null(Record.Exception(() => ObjectMetadata.Jpx(F2Jp2(tile))));
    }

    // ------------------------------------------------------------ ITU-T T.800, A.1.2 and A.9.2

    /// <summary>
    /// ITU-T T.800, A.1.2, sentence 4, and A.9.2, sentences 1–4: the codes 0xFF30 to 0xFF3F are markers without a length, and comment segments
    /// may stand in the main header and in a tile-part header. A reserved marker (0xFF30, 0xFF3F) right before a comment, in the main header or
    /// in the header of the second tile-part, does not keep the metadata cleaner from the comment: it goes (the Psot of its tile-part shrinks
    /// with it), everything else stays, and the image is the same.
    /// </summary>
    [Theory]
    [InlineData(0xFF30, false)]
    [InlineData(0xFF3F, false)]
    [InlineData(0xFF30, true)]
    [InlineData(0xFF3F, true)]
    public void F2_MetadataRemoved_ReservedMarkerBeforeComment_CommentGoneImageSame(int reserved, bool inTilePart)
    {
        byte[] marker = [(byte)(reserved >> 8), (byte)reserved];
        F2Image Image(bool comment)
        {
            byte[] segments = [.. marker, .. comment ? F2Com("Max Mustermann") : []];
            return inTilePart
                ? new F2Image { Split = [3, 3], PartMarkers = i => i == 1 ? segments : [] }
                : new F2Image { MainMarkers = [segments] };
        }
        var with = F2Codestream(Image(comment: true));
        var without = F2Codestream(Image(comment: false));
        Assert.Equal(F2Clean(without), F2Clean(with));
        Assert.Equal(without, ObjectMetadata.Jpx(with));
        Assert.Equal(F2Jp2(without), ObjectMetadata.Jpx(F2Jp2(with)));
    }

    /// <summary>
    /// ITU-T T.800, A.1.2, sentence 4 (on the path „Bereinigen“): a JP2 image of a page whose codestream has a reserved marker before a comment
    /// segment in the main header and in a tile-part header — saved with „Metadaten entfernen“, the image keeps its data without both comments.
    /// </summary>
    [Fact]
    public void F2_Cleanup_ReservedMarkersBeforeComments_CommentsGone()
    {
        F2Image Image(bool comment) => new()
        {
            Split = [3, 3],
            MainMarkers = [[0xFF, 0x30, .. comment ? F2Com("Max Mustermann") : []]],
            PartMarkers = i => i == 1 ? [0xFF, 0x31, .. comment ? F2Com("Erika Musterfrau") : []] : [],
        };
        var file = F2PdfWithImage(F2Jp2(F2Codestream(Image(comment: true))), ("Width", PdfInteger.Of(8)), ("Height", PdfInteger.Of(4)));
        using var saved = PdfDocument.Open(F2Save(file, new PdfSaveOptions { Cleanup = CleanupItems.Metadata, CompressStreams = false }));
        Assert.Equal(F2Jp2(F2Codestream(Image(comment: false))), F2SavedImage(saved).Raw);
    }

    // ------------------------------------------------------------ ITU-T T.800, A.4, A.4.1, A.4.4

    /// <summary>
    /// ITU-T T.800, A.4, sentence 1, and A.4.4, sentences 5–6: every codestream ends with exactly one EOC. A codestream whose last tile-part ends
    /// without EOC is read as far as it goes — the same image as with EOC — and reported as damaged.
    /// </summary>
    [Fact]
    public void F2_WithoutEoc_ReadAndReported()
    {
        var plain = F2Clean(F2Codestream(new F2Image()));
        var read = F2Decode(F2Codestream(new F2Image { Eoc = false }));
        Assert.NotNull(read);
        Assert.Equal(plain, read.Value.Planes);
        Assert.True(read.Value.Truncated);
    }

    /// <summary>
    /// ITU-T T.800, A.4, sentence 4, and A.4.1, sentences 1–8 (one SOC, the first marker): SOC and SOD are markers without a length. A second SOC
    /// or an SOD between COD and QCD of the main header is passed over as a marker of two bytes: the image is the one without it, and the
    /// codestream is reported as damaged.
    /// </summary>
    [Theory]
    [InlineData(0xFF4F)]
    [InlineData(0xFF93)]
    public void F2_DelimitingMarkerInsideTheMainHeader_PassedOverAndReported(int marker)
    {
        var plain = F2Codestream(new F2Image());
        var cod = Enumerable.Range(2, plain.Length).First(i => plain[i] == 0xFF && plain[i + 1] == 0x52);
        var qcd = cod + 2 + (plain[cod + 2] << 8 | plain[cod + 3]);
        byte[] with = [.. plain[..qcd], (byte)(marker >> 8), (byte)marker, .. plain[qcd..]];
        var read = F2Decode(with);
        Assert.NotNull(read);
        Assert.Equal(F2Clean(plain), read.Value.Planes);
        Assert.True(read.Value.Truncated);
    }

    // ------------------------------------------------------------ ITU-T T.800, A.4.2

    /// <summary>
    /// ITU-T T.800, A.4.2, sentences 1–8, 19 and 24: the tile-parts of a tile follow in the order of TPsot. The tile split in two tile-parts, the
    /// first without packets, the second with all of them: in order the image is read without damage; with the tile-part of TPsot 1 before the
    /// one of TPsot 0 the same packets come in the same order, and the codestream is reported as damaged.
    /// </summary>
    [Fact]
    public void F2_TilePartsOfATile_OutOfTheirOrder_Reported()
    {
        var (main, parts) = F2Pieces(new F2Image { Split = [0, 6] });
        var plain = F2Clean([.. main, .. parts[0], .. parts[1], 0xFF, 0xD9]);
        var read = F2Decode([.. main, .. parts[1], .. parts[0], 0xFF, 0xD9]);
        Assert.NotNull(read);
        Assert.Equal(plain, read.Value.Planes);
        Assert.True(read.Value.Truncated);
    }

    /// <summary>The codestream of an <see cref="F2Image"/> in two tile-parts, the last one with Psot 0 (with a comment in its header, its body cut
    /// short by two bytes), followed by EOC and <paramref name="behind"/>.</summary>
    private static byte[] F2WithoutLength(bool comment, bool cut, byte[] behind)
    {
        var (main, parts) = F2Pieces(new F2Image { Split = [3, 3] });
        var body = parts[1][14..];
        if (cut) body = body[..^2];
        byte[] markers = comment ? F2Com("Max Mustermann") : [];
        return [.. main, .. parts[0], .. F2TilePart(1, 2, markers, body, noLength: true), 0xFF, 0xD9, .. behind];
    }

    private static readonly byte[] F2Behind = [0x12, 0x34, 0x56, 0x78, 0x9A, 0x00, 0x00, 0x00];

    /// <summary>
    /// ITU-T T.800, A.4.2, sentences 17, 18 and 20: Psot 0 is allowed only in the last tile-part and means that its data reach to EOC. With
    /// bytes behind EOC that tile-part is read up to EOC: complete packets give the same image without damage; a last packet cut short before
    /// EOC stays cut short, as without the bytes behind, and does not take them as its data — a tile may end inside its last packet (B.11),
    /// so neither counts as damaged (docs/FEHLERGEDAECHTNIS.md, No. 1549).
    /// </summary>
    [Fact]
    public void F2_LastTilePartWithoutLength_BytesBehindEoc_DataUpToEoc()
    {
        var plain = F2Clean(F2Codestream(new F2Image()));
        Assert.Equal(plain, F2Clean(F2WithoutLength(comment: false, cut: false, F2Behind)));
        var cutAlone = F2Decode(F2WithoutLength(comment: false, cut: true, []));
        var cutBehind = F2Decode(F2WithoutLength(comment: false, cut: true, F2Behind));
        Assert.False(cutAlone!.Value.Truncated);
        Assert.NotEqual(plain, cutAlone.Value.Planes);
        Assert.Equal(cutAlone.Value.Planes, cutBehind!.Value.Planes);
        Assert.False(cutBehind.Value.Truncated);
    }

    /// <summary>
    /// ITU-T T.800, A.4.2, sentences 17, 18 and 20 (what the metadata cleaner writes): from the last tile-part of Psot 0, with bytes behind EOC,
    /// the comment goes, the Psot stays 0 and the bytes behind EOC stay as they were.
    /// </summary>
    [Fact]
    public void F2_MetadataRemoved_LastTilePartWithoutLength_PsotStaysZero()
    {
        Assert.Equal(F2WithoutLength(comment: false, cut: false, F2Behind), ObjectMetadata.Jpx(F2WithoutLength(comment: true, cut: false, F2Behind)));
    }

    // ------------------------------------------------------------ ITU-T T.800, A.5.1

    /// <summary>
    /// ITU-T T.800, A.5.1, sentences 5, 7, 8 and 10–13 (Equation A-1): Lsiz is 38 + 3 · Csiz. A SIZ three bytes longer than its components ask
    /// is read with the components it names — the same image — and reported as damaged.
    /// </summary>
    [Fact]
    public void F2_SizLongerThanItsComponents_ReadAndReported()
    {
        var plain = F2Codestream(new F2Image());
        var siz = 2;
        var length = plain[siz + 2] << 8 | plain[siz + 3];
        byte[] longer = [.. plain[..(siz + 2)], .. F2Be16(length + 3), .. plain[(siz + 4)..(siz + 2 + length)], 0, 0, 0, .. plain[(siz + 2 + length)..]];
        var read = F2Decode(longer);
        Assert.NotNull(read);
        Assert.Equal(F2Clean(plain), read.Value.Planes);
        Assert.True(read.Value.Truncated);
    }

    // ------------------------------------------------------------ ITU-T T.800, A.5.3

    /// <summary>
    /// ITU-T T.800, A.5.3, sentences 1–6 and 12: PRF names a profile number where Rsiz says it is given there; it stands right behind SIZ (and
    /// CAP), PRFnum is above 4095, its last word is not 0. A PRF with Rsiz 0, with Pprf 0 (PRFnum 4095), with a last word 0, or behind COD and
    /// QCD is read past — the same image — and reported as damaged; a PRF as the sentences ask (Rsiz 0x0FFF, right behind SIZ, Pprf 1) is not.
    /// </summary>
    [Theory]
    [InlineData("rsiz0", true)]
    [InlineData("pprf0", true)]
    [InlineData("lastZero", true)]
    [InlineData("behindCod", true)]
    [InlineData("asAsked", false)]
    public void F2_ProfileSegment_OutOfItsRules_ReadAndReported(string kind, bool reported)
    {
        byte[] prf = kind switch
        {
            "pprf0" => F2Seg(0xFF56, 0, 0),
            "lastZero" => F2Seg(0xFF56, 0, 1, 0, 0),
            _ => F2Seg(0xFF56, 0, 1),
        };
        var image = new F2Image { Rsiz = kind == "rsiz0" ? 0 : 0x0FFF };
        if (kind == "behindCod") image.MainMarkers.Add(prf);
        else image.AfterSiz.Add(prf);
        var read = F2Decode(F2Codestream(image));
        Assert.NotNull(read);
        Assert.Equal(F2Clean(F2Codestream(new F2Image())), read.Value.Planes);
        Assert.Equal(reported, read.Value.Truncated);
    }
}
