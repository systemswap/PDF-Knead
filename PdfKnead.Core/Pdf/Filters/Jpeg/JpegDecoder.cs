using PdfKnead.Core.Pdf.Graphics;

namespace PdfKnead.Core.Pdf.Filters.Jpeg;

/// <summary>A JPEG that cannot be decoded (unsupported process, invalid header, too costly).</summary>
internal sealed class JpegException(string message) : PdfException(message);

/// <summary>A decoded JPEG: the components interleaved, 8 bits each, after the colour transform.</summary>
internal sealed class JpegImage
{
    public required int Width { get; init; }
    public required int Height { get; init; }

    /// <summary>1, 3 or 4 (2 in images PDF does not allow but TN 5116 does).</summary>
    public required int Channels { get; init; }

    public required byte[] Samples { get; init; }

    /// <summary>
    /// The data was damaged or cut off: the image holds what could be decoded, the rest grey (zero coefficients); the block in which the data end
    /// is read with zero bits behind them (S-A A333).
    /// </summary>
    public bool Damaged { get; init; }

    /// <summary>Decoded smaller by this factor (1, 2, 4 or 8) to stay within the pixels asked for.</summary>
    public int Scale { get; init; } = 1;
}

/// <summary>
/// What the frame header says (ITU-T T.81, B.2.2); <c>Height</c> is the number of lines of the DNL segment after the first scan where there is
/// one, as the decoder takes it (B.2.5; docs/FEHLERGEDAECHTNIS.md, No. 1467), else that of the header.
/// </summary>
internal readonly record struct JpegFrameInfo(int Width, int Height, int Components, bool Progressive, bool Arithmetic, int Precision, int Marker);

/// <summary>Options of one decoding.</summary>
/// <param name="ColorTransform">/ColorTransform of the filter's /DecodeParms as <see cref="Transform"/> reads it: 0, 1, or null if absent
/// (ISO 32000-2, 7.4.8, Table 13).</param>
/// <param name="PdfHeight">/Height of the image, for a header without the number of lines (0 if unknown).</param>
/// <param name="MaxPixels">The image is decoded smaller (by 2, 4 or 8) if it has more pixels; 0 for no limit.</param>
/// <param name="Budget">Memory the decoding may take in bytes; 0 for the budget of the machine for images.</param>
internal readonly record struct JpegOptions(int? ColorTransform = null, long PdfHeight = 0, long MaxPixels = long.MaxValue, long Budget = 0)
{
    /// <summary>
    /// The value of /ColorTransform as every way that reads a DCT image takes it. ISO 32000-2, 7.4.8, Table 13 knows 0 and 1; another positive
    /// integer counts as 1 and a negative one as no entry, so that the default of the table applies (1 for three components, 0 otherwise) — the
    /// three reference readers do the same where they follow the entry at all (S-A A330). The whole integer counts: a value of 2^32 is not 0.
    /// </summary>
    /// <param name="value">The integer of the entry (a real is rounded, S-A A69); null if there is none or it is no number.</param>
    /// <returns>0, 1, or null for no entry.</returns>
    internal static int? Transform(long? value) => value switch { null or < 0 => null, 0 => 0, _ => 1 };
}

/// <summary>
/// The own JPEG decoder (ISO 32000-2, 7.4.8 with ITU-T T.81 = ITU-T T.81, ITU-T T.871, Adobe TN 5116): 8-bit DCT images, sequential
/// (baseline and extended) and progressive, with Huffman or arithmetic coding, all sampling factors 1–4, restart markers, DNL, the
/// Adobe marker and /ColorTransform. Lossless and hierarchical processes and 12-bit samples are recognised and refused (PDF stores one
/// byte per component, ISO 32000-2, 7.4.8). Decided on 12.11.2026: one decoder for display, redaction and cutting, so that a blacked-out
/// copy looks exactly like the original outside the bar.
/// </summary>
/// <remarks>
/// Security (images are often crafted): every size from the data is checked before memory is taken — dimensions against
/// <see cref="PdfImageDecoder.MaxPixels"/> and <see cref="PdfImageDecoder.MaxSide"/>, all buffers (planes, the coefficients of a
/// progressive image, the output) against the budget, the coefficients of a progressive image against the length of its data
/// (docs/FEHLERGEDAECHTNIS.md, No. 742), blocks times scans against <see cref="MaxBlockScans"/>; segment lengths against the data,
/// table numbers, sampling factors, component selectors, spectral bands and approximation bits against ITU-T T.81; Huffman tables that
/// promise more codes than fit are refused. Damaged entropy-coded data ends the restart interval with zeros and is reported.
/// </remarks>
internal static class JpegDecoder
{
    /// <summary>
    /// Most 8 × 8 blocks times scans one image may take: 300 million — a valid progressive image of 100 megapixels needs about 25 million.
    /// (For the codec before it was 4 billion, No. 742; the fuzzer found crafted files repeating empty scans over large images that took
    /// seconds each.) Scans whose data is used up end at once (<see cref="JpegEntropy.Dead"/>), so only scans with data cost work.
    /// </summary>
    internal const long MaxBlockScans = 300_000_000;

    /// <summary>Coefficient memory above which a progressive JPEG must justify itself by the length of its data (No. 742).</summary>
    internal const long CostlyCoefficientBytes = 64L << 20;

    /// <summary>The number of lines at or above which the header holds a placeholder a scanner wrote (65,535, 65,280, 60,000; No. 457).</summary>
    internal const int PlaceholderLines = 60_000;

    /// <summary>
    /// The next marker segment at or behind <paramref name="at"/> as the decoder walks to the first scan: bytes between segments are passed
    /// over to the next marker (S-A A101); fill bytes X'FF', the markers that stand alone (TEM, RSTm) and SOI belong to no segment; an EOI
    /// before the frame ends table-specification data (ITU-T T.81, B.5) and is passed over too.
    /// </summary>
    /// <param name="data">The JPEG.</param>
    /// <param name="at">Where to look from.</param>
    /// <param name="behindFrame">The frame header lies behind: an EOI ends the data.</param>
    /// <returns>The position of the segment's marker, with its two length bytes inside the data; −1 at the end of the data or at an EOI behind the
    /// frame.</returns>
    internal static int NextSegment(ReadOnlySpan<byte> data, int at, bool behindFrame)
    {
        while (at + 1 < data.Length)
        {
            if (data[at] != 0xFF)
            {
                at = JpegBits.NextMarker(data, at, data.Length);
                if (at < 0) return -1;
                continue;
            }
            var m = data[at + 1];
            if (m == 0xFF)
            {
                at++;
                continue;
            }
            if (m == 0xD9 && behindFrame) return -1;
            if (m is 0x01 or >= 0xD0 and <= 0xD9)
            {
                at += 2;
                continue;
            }
            return at + 3 < data.Length ? at : -1;
        }
        return -1;
    }

    /// <summary>
    /// The DNL segment right after the first scan behind <paramref name="from"/> (the frame header lies before it). One of another length
    /// than Ld = 4 or of 0 lines (ITU-T T.81, B.2.5, Table B.10: NL from 1) defines no number of lines: it is found with 0 lines.
    /// </summary>
    /// <param name="data">The JPEG.</param>
    /// <param name="from">The position behind the frame header.</param>
    /// <returns>Its number of lines (0 where it defines none) and position; (−1, −1) if there is none.</returns>
    internal static (int Lines, int At) Dnl(ReadOnlySpan<byte> data, int from)
    {
        // to the first scan
        var at = from;
        while (true)
        {
            at = NextSegment(data, at, behindFrame: true);
            if (at < 0) return (-1, -1);
            var length = data[at + 2] << 8 | data[at + 3];
            if (length < 2) return (-1, -1);
            var marker = data[at + 1];
            at += 2 + length;
            if (marker == 0xDA) break;
        }
        // past its entropy-coded data and restart markers
        for (var p = JpegBits.NextMarker(data, at, data.Length); p >= 0; p = JpegBits.NextMarker(data, p + 2, data.Length))
        {
            var m = data[p + 1];
            if (m is >= 0xD0 and <= 0xD7) continue;
            if (m != 0xDC || p + 3 >= data.Length) return (-1, -1);
            return (data[p + 2] << 8 | data[p + 3]) == 4 && p + 5 < data.Length ? (data[p + 4] << 8 | data[p + 5], p) : (0, p);
        }
        return (-1, -1);
    }

    /// <summary>
    /// The number of lines the decoder takes: from a DNL segment after the first scan, which defines or redefines it (ITU-T T.81, B.2.5;
    /// docs/FEHLERGEDAECHTNIS.md, No. 1465); otherwise from the header, or the /Height of the PDF where the header has none (S-A A15) or a
    /// placeholder of a scanner larger than the PDF's (No. 457). 0 where there is none (a header of 0 lines, no DNL, no /Height).
    /// </summary>
    /// <param name="dnl">The number of lines of the DNL segment (<see cref="Dnl"/>); −1 if there is none.</param>
    /// <param name="header">The number of lines in the frame header.</param>
    /// <param name="pdfHeight">/Height of the image; 0 if unknown.</param>
    internal static int LinesOf(int dnl, int header, long pdfHeight)
    {
        if (dnl > 0) return dnl;
        var pdf = pdfHeight is > 0 and <= 0xFFFF ? (int)pdfHeight : 0;
        if (header == 0) return pdf;
        return header >= PlaceholderLines && pdf > 0 && header > pdf ? pdf : header;
    }

    /// <summary>The frame header as the decoder finds it (<see cref="NextSegment"/>), or null if there is none before the first scan.</summary>
    public static JpegFrameInfo? ReadFrame(ReadOnlySpan<byte> data)
    {
        var start = Start(data);
        if (start < 0) return null;
        for (var at = NextSegment(data, start + 2, behindFrame: false); at >= 0; at = NextSegment(data, at, behindFrame: false))
        {
            var marker = data[at + 1];
            var length = data[at + 2] << 8 | data[at + 3];
            if (length < 2 || at + 2 + length > data.Length) return null;
            if (IsFrame(marker))
            {
                if (length < 8) return null;
                // the lines of a DNL segment count, as in the decoder: a bound on width × height checked here holds for the image decoded
                var (dnl, _) = Dnl(data, at + 2 + length);
                return new JpegFrameInfo(data[at + 7] << 8 | data[at + 8], dnl > 0 ? dnl : data[at + 5] << 8 | data[at + 6], data[at + 9],
                    marker is 0xC2 or 0xC6 or 0xCA or 0xCE, marker >= 0xC9, data[at + 4], marker);
            }
            if (marker == 0xDA) return null;
            at += 2 + length;
        }
        return null;
    }

    /// <summary>
    /// The size of a component (ITU-T T.81, A.1.1): ⌈X × H / Hmax⌉ samples wide and ⌈Y × V / Vmax⌉ high, and the blocks a scan of it alone
    /// covers, ⌈width / 8⌉ × ⌈height / 8⌉ (A.2.2) — also where Hmax / H or Vmax / V is no whole number.
    /// </summary>
    /// <param name="width">The width of the image (X).</param>
    /// <param name="height">The number of lines of the image (Y).</param>
    /// <param name="h">The horizontal sampling factor of the component.</param>
    /// <param name="v">The vertical sampling factor of the component.</param>
    /// <param name="hMax">The largest horizontal sampling factor of the frame.</param>
    /// <param name="vMax">The largest vertical sampling factor of the frame.</param>
    /// <returns>Samples wide and high, blocks wide and high.</returns>
    internal static (int Width, int Height, int BlocksWide, int BlocksHigh) ComponentSize(int width, int height, int h, int v, int hMax, int vMax)
    {
        int w = (int)(((long)width * h + hMax - 1) / hMax), y = (int)(((long)height * v + vMax - 1) / vMax);
        return (w, y, (w + 7) / 8, (y + 7) / 8);
    }

    /// <summary>SOF0 … SOF15 except DHT (C4), JPG (C8), DAC (CC).</summary>
    internal static bool IsFrame(byte marker) => marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC);

    /// <summary>The start marker: bytes before it are passed over (S-A A14), within the first kilobyte; −1 if there is none.</summary>
    internal static int Start(ReadOnlySpan<byte> data) => data[..Math.Min(data.Length, 1024)].IndexOf([(byte)0xFF, (byte)0xD8]);

    /// <summary>Decodes a JPEG.</summary>
    /// <exception cref="JpegException">Not decodable: no JPEG, unsupported process, invalid header, beyond the limits.</exception>
    public static JpegImage Decode(byte[] data, JpegOptions options = default) => new State(data, options).Run();

    private sealed class Component
    {
        public int Id, H, V, Tq;
        public int Width, Height;               // samples of the component in the image (ITU-T T.81, A.1.1)
        public int BlocksWide, BlocksHigh;      // blocks a scan of this component alone covers (ITU-T T.81, A.2.2)
        public int PlaneBlocksWide, PlaneBlocksHigh;   // blocks of the interleaved grid (whole MCUs)
        public byte[] Plane = [];
        public int Stride;
        public short[]? Coefficients;           // progressive: quantised, natural order, 64 per block
        public int[]? Quant;                    // progressive: the table latched at the component's first scan
        public bool Seen;
        public int[]? Approximation;            // progressive: per coefficient the Al of its last scan, -1 before its first
    }

    private sealed class State(byte[] data, JpegOptions options)
    {
        private readonly int[]?[] _quant = new int[4][];
        private readonly bool[] _quantFaulty = new bool[4];   // per destination: the table has a step of 0 or 16-bit steps (Quantization)
        private readonly JpegHuffmanTable?[] _dcTables = new JpegHuffmanTable[4], _acTables = new JpegHuffmanTable[4];
        private readonly byte[] _arithDc = [0, 0, 0, 0], _arithDcU = [1, 1, 1, 1], _arithAcK = [5, 5, 5, 5];
        private Component[] _components = [];
        private int _restartInterval, _hMax = 1, _vMax = 1, _mcusWide, _mcusHigh, _width, _height, _scale = 1, _blockSize = 8;
        private bool _progressive, _arithmetic, _baseline, _damaged, _frame, _tablesEnded;
        private int _adobeTransform = -1;
        private bool _jfif;
        private long _blockScans, _blocks;

        public JpegImage Run()
        {
            var start = Start(data);
            if (start < 0) throw new JpegException("kein JPEG");
            var at = start + 2;
            var end = data.Length;
            var scans = 0;
            while (at < end)
            {
                if (data[at] != 0xFF)
                {
                    // bytes where a marker should be: passed over to the next marker (common after damaged scans; S-A A101)
                    var next = JpegBits.NextMarker(data, at, end);
                    if (next < 0) break;
                    _damaged |= _frame;
                    at = next;
                    continue;
                }
                if (at + 1 >= end) break;
                var marker = data[at + 1];
                if (marker == 0xFF)
                {
                    at++;
                    continue;
                }
                if (marker == 0xD9)
                {
                    // EOI ends the data; one before any frame ends table-specification data in the abbreviated format (ITU-T T.81, B.5): their
                    // tables stay installed for the image that follows in the abbreviated format (clause 7, sentence 6 b, c;
                    // docs/FEHLERGEDAECHTNIS.md, No. 1465)
                    if (_frame) break;
                    _tablesEnded = true;
                    at += 2;
                    continue;
                }
                if (marker == 0xD8)
                {
                    // SOI disables restart intervals (ITU-T T.81, B.2.4.4, sentence 15) and sets the arithmetic conditioning tables to their
                    // defaults (E.2.1, sentence 4; B.2.4.3, sentence 3): table-specification data carry quantisation and Huffman tables to the
                    // image behind them, no conditioning (B.5, sentence 2; docs/FEHLERGEDAECHTNIS.md, No. 1534). Behind the EOI of
                    // table-specification data it starts the image in the abbreviated format; any other second SOI breaks the order of the
                    // data (B.2.1): passed over, the image reported as damaged (S-A A328; docs/FEHLERGEDAECHTNIS.md, No. 1521)
                    _restartInterval = 0;
                    DefaultConditioning();
                    _damaged |= !_tablesEnded || _frame;
                    _tablesEnded = false;
                    at += 2;
                    continue;
                }
                // TEM, and a restart marker between segments — some encoders end the last interval with one —, change nothing: passed over
                if (marker is 0x01 or >= 0xD0 and <= 0xD7)
                {
                    at += 2;
                    continue;
                }
                if (at + 3 >= end) break;
                var length = data[at + 2] << 8 | data[at + 3];
                if (length < 2 || at + 2 + length > end)
                {
                    if (!_frame) throw new JpegException("Segment über das Datenende");
                    _damaged = true;
                    break;
                }
                var segment = data.AsSpan(at + 4, length - 2);
                if (IsFrame(marker))
                {
                    if (_frame) throw new JpegException("zweiter Bildkopf");
                    Frame(marker, segment, at + 2 + length);
                    at += 2 + length;
                    continue;
                }
                switch (marker)
                {
                    case 0xDE or 0xDF:
                        // DHP and EXP belong to the hierarchical process only (ITU-T T.81, B.3.2, B.3.3), which is no DCT image of PDF: refused
                        // like a hierarchical frame, also before a single frame (docs/FEHLERGEDAECHTNIS.md, No. 1465)
                        throw new JpegException("hierarchisches JPEG nicht unterstützt");
                    case 0xC4:
                        Huffman(segment);
                        break;
                    case 0xCC:
                        Conditioning(segment);
                        break;
                    case 0xDB:
                        Quantization(segment);
                        break;
                    case 0xDD:
                        if (segment.Length < 2) throw new JpegException("DRI zu kurz");
                        if (segment.Length > 2) _damaged = true;   // Lr = 4 (ITU-T T.81, Table B.7): a longer one read, reported (S-A A119)
                        _restartInterval = segment[0] << 8 | segment[1];
                        break;
                    // S-A A121: an APP14 segment beginning „Adobe“ is the Adobe marker whatever its sixth byte — the decoder follows Adobe
                    // TN 5116, which has a version number of two bytes there. The last one before the first scan decides; one behind it is
                    // passed over, as the three reference readers do (AUS-78; docs/FEHLERGEDAECHTNIS.md, No. 1537)
                    case 0xEE when scans == 0 && segment.Length >= 12 && segment[..5].SequenceEqual("Adobe"u8):
                        _adobeTransform = segment[11];
                        break;
                    // S-A A104: a JFIF marker counts wherever it stands in the data, not only right after SOI — three components are then YCbCr
                    // S-A A332: in front of two or four components (ITU-T T.871, 6.1 allows one or three) it changes nothing and is not reported
                    case 0xE0 when segment.Length >= 5 && segment[..5].SequenceEqual("JFIF\0"u8):
                        _jfif = true;
                        break;
                    case 0xDA:
                        if (!_frame) throw new JpegException("Scan vor dem Bildkopf");
                        at = Scan(segment, at + 2 + length);
                        scans++;
                        continue;
                }
                at += 2 + length;
            }
            // S-A A93: data that end without EOI are not reported as damaged for that alone — the image is whole when its scans are
            if (!_frame) throw new JpegException("kein Bildkopf");
            if (scans == 0) throw new JpegException("kein Scan");
            if (_progressive) Reconstruct();
            var planes = _components.Select(c => new JpegColor.Plane(c.Plane, c.Stride, Ceil(c.Width, _scale), Ceil(c.Height, _scale), c.H, c.V)).ToArray();
            int outW = Ceil(_width, _scale), outH = Ceil(_height, _scale);
            var samples = JpegColor.Assemble(planes, _hMax, _vMax, outW, outH, Transform());
            if (_damaged) DamageTrace.Note();
            return new JpegImage { Width = outW, Height = outH, Channels = _components.Length, Samples = samples, Damaged = _damaged, Scale = _scale };
        }

        private static int Ceil(int a, int b) => (int)(((long)a + b - 1) / b);

        /// <summary>ISO 32000-2, 7.4.8, Table 13: the Adobe marker decides, otherwise /ColorTransform, otherwise 1 for three components.</summary>
        private JpegTransform Transform()
        {
            var n = _components.Length;
            if (n is not (3 or 4)) return JpegTransform.None;
            int transform;
            // ITU-T T.872, 6.5.3 defines 0 and, for three components, 1 (YCbCr), for four 2 (YCCK); another value is the transform of the number
            // of components, as the reference readers read it, and not reported: Adobe TN 5116, 18 rejects a code a decoder cannot interpret only
            // when asked to be picky (S-A A329)
            if (_adobeTransform >= 0) transform = _adobeTransform;
            else if (options.ColorTransform is { } t) transform = t;
            else if (n == 3 && !_jfif && _components[0].Id == 'R' && _components[1].Id == 'G' && _components[2].Id == 'B') transform = 0;   // S-A A74
            else transform = n == 3 ? 1 : 0;
            if (transform == 0) return JpegTransform.None;
            return n == 3 ? JpegTransform.YCbCr : JpegTransform.Ycck;
        }

        private void Frame(byte marker, ReadOnlySpan<byte> s, int afterHeader)
        {
            if (s.Length < 6) throw new JpegException("Bildkopf zu kurz");
            var precision = s[0];
            if (precision != 8) throw new JpegException($"{precision} Bit je Abtastwert nicht unterstützt (PDF: ein Byte, 7.4.8)");
            // SOF0, 1, 2 (Huffman), 9, 10 (arithmetic); lossless (3, 11) and hierarchical (5–7, 13–15) are not DCT images of PDF.
            // SOF1, 9 and 10 go past the baseline and progressive processes ISO 32000-2, 7.4.8 names and are read as well (S-B B79)
            if (marker is not (0xC0 or 0xC1 or 0xC2 or 0xC9 or 0xCA)) throw new JpegException($"JPEG-Verfahren SOF{marker - 0xC0} nicht unterstützt");
            _progressive = marker is 0xC2 or 0xCA;
            _baseline = marker == 0xC0;
            _arithmetic = marker >= 0xC9;
            int lines = s[1] << 8 | s[2], width = s[3] << 8 | s[4], n = s[5];
            // two components as well: ISO 32000-2, 7.4.8 allows one, three or four, its first edition and Adobe TN 5116 two (S-A A331)
            if (n is < 1 or > 4) throw new JpegException($"{n} Komponenten");
            if (s.Length < 6 + 3 * n) throw new JpegException("Bildkopf zu kurz");
            // longer than Lf = 8 + 3 × Nf (ITU-T T.81, Table B.2): read by its length, reported (S-A A119, FG 1011)
            if (s.Length > 6 + 3 * n) _damaged = true;
            if (width == 0) throw new JpegException("Breite 0");
            _components = new Component[n];
            for (var i = 0; i < n; i++)
            {
                int id = s[6 + 3 * i], h = s[7 + 3 * i] >> 4, v = s[7 + 3 * i] & 15, tq = s[8 + 3 * i];
                if (h is < 1 or > 4 || v is < 1 or > 4) throw new JpegException("Abtastfaktor außerhalb 1–4");
                if (tq > 3) throw new JpegException("Quantisierungstabelle außerhalb 0–3");
                for (var j = 0; j < i; j++)
                    if (_components[j].Id == id) throw new JpegException("Komponentenkennung doppelt");
                _components[i] = new Component { Id = id, H = h, V = v, Tq = tq };
            }
            _height = Lines(lines, afterHeader);
            _width = width;
            if ((long)_width * _height > PdfImageDecoder.MaxPixels) throw new JpegException("Bild zu groß");
            _hMax = _components.Max(c => c.H);
            _vMax = _components.Max(c => c.V);
            _mcusWide = Ceil(_width, 8 * _hMax);
            _mcusHigh = Ceil(_height, 8 * _vMax);
            _scale = 1;
            // 0 (the default of the options) means no limit
            var maxPixels = options.MaxPixels > 0 ? options.MaxPixels : long.MaxValue;
            while (_scale < 8 && (long)Ceil(_width, _scale) * Ceil(_height, _scale) > maxPixels) _scale *= 2;
            _blockSize = 8 / _scale;

            // sizes and memory, all before anything is taken
            long planeBytes = 0, coefficientBytes = 0;
            _blocks = 0;
            foreach (var c in _components)
            {
                (c.Width, c.Height, c.BlocksWide, c.BlocksHigh) = ComponentSize(_width, _height, c.H, c.V, _hMax, _vMax);
                c.PlaneBlocksWide = n == 1 ? c.BlocksWide : _mcusWide * c.H;
                c.PlaneBlocksHigh = n == 1 ? c.BlocksHigh : _mcusHigh * c.V;
                long blocks = (long)c.PlaneBlocksWide * c.PlaneBlocksHigh;
                _blocks += (long)c.BlocksWide * c.BlocksHigh;
                planeBytes += blocks * _blockSize * _blockSize;
                if (_progressive) coefficientBytes += blocks * 128;
            }
            if (_progressive && coefficientBytes > CostlyCoefficientBytes && coefficientBytes > 2048L * data.Length)
                throw new JpegException("Koeffizienten weit über dem, was die Daten tragen können (präparierte Größe)");
            // blocks times scans, counted before anything is taken: an SOS marker cannot stand in entropy-coded data (FF there is followed by
            // 00 or a restart marker), so its occurrences bound the scans from above
            long scans = 0;
            for (var p = data.AsSpan(afterHeader).IndexOf([(byte)0xFF, (byte)0xDA]); p >= 0;)
            {
                scans++;
                var next = data.AsSpan(afterHeader + p + 2).IndexOf([(byte)0xFF, (byte)0xDA]);
                p = next < 0 ? -1 : p + 2 + next;
            }
            if (_blocks * Math.Max(1, scans) > MaxBlockScans) throw new JpegException("zu viele Scans für die Bildgröße");
            var outputBytes = (long)Ceil(_width, _scale) * Ceil(_height, _scale) * n;
            var budget = options.Budget > 0 ? options.Budget : PdfLimits.Budget(4L << 30);
            if (planeBytes + coefficientBytes + outputBytes > budget) throw new JpegException("JPEG über dem Speicherbudget");
            foreach (var c in _components)
            {
                c.Stride = c.PlaneBlocksWide * _blockSize;
                if ((long)c.Stride * c.PlaneBlocksHigh * _blockSize > Array.MaxLength) throw new JpegException("Komponente zu groß");
                c.Plane = new byte[c.Stride * c.PlaneBlocksHigh * _blockSize];
                // never decoded (a scan missing): grey, as zero coefficients give
                Array.Fill(c.Plane, (byte)128);
                if (_progressive)
                {
                    long count = (long)c.PlaneBlocksWide * c.PlaneBlocksHigh * 64;
                    if (count > Array.MaxLength) throw new JpegException("Komponente zu groß");
                    c.Coefficients = new short[count];
                }
            }
            _frame = true;
        }

        /// <summary>
        /// The number of lines (<see cref="LinesOf"/>); a header of 0 lines without DNL and without /Height is refused. A DNL segment that
        /// defines no number (<see cref="Dnl"/>) is not taken and the image reported as damaged (docs/FEHLERGEDAECHTNIS.md, No. 1536).
        /// </summary>
        private int Lines(int header, int afterHeader)
        {
            var (dnl, at) = Dnl(data, afterHeader);
            if (at >= 0 && dnl <= 0) _damaged = true;
            var lines = LinesOf(dnl, header, options.PdfHeight);
            return lines > 0 ? lines : throw new JpegException("Höhe 0 ohne DNL-Segment");
        }

        private void Quantization(ReadOnlySpan<byte> s)
        {
            for (var at = 0; at < s.Length;)
            {
                int pq = s[at] >> 4, tq = s[at] & 15;
                if (pq > 1 || tq > 3) throw new JpegException("DQT ungültig");
                // S-A A97: a table of 16-bit steps (Pq 1) is read with its values in the 8-bit process as well, which allows only Pq 0
                // (ITU-T T.81, B.2.4.1, sentence 46); a step of 0, which no table may have (B.2.4.1, Table B.4), is taken as 1 rather than losing
                // the coefficient. An image whose components take such a table is reported as damaged (docs/FEHLERGEDAECHTNIS.md, No. 1535)
                var size = pq == 0 ? 64 : 128;
                if (at + 1 + size > s.Length) throw new JpegException("DQT zu kurz");
                var table = new int[64];
                var faulty = pq != 0;
                for (var k = 0; k < 64; k++)
                {
                    var q = pq == 0 ? s[at + 1 + k] : s[at + 1 + 2 * k] << 8 | s[at + 2 + 2 * k];
                    faulty |= q == 0;
                    table[JpegEntropy.ZigZag[k]] = Math.Max(1, q);
                }
                _quant[tq] = table;
                _quantFaulty[tq] = faulty;
                at += 1 + size;
            }
        }

        private void Huffman(ReadOnlySpan<byte> s)
        {
            Span<int> counts = stackalloc int[17];
            for (var at = 0; at < s.Length;)
            {
                if (at + 17 > s.Length) throw new JpegException("DHT zu kurz");
                int tc = s[at] >> 4, th = s[at] & 15;
                if (tc > 1 || th > 3) throw new JpegException("DHT ungültig");
                var total = 0;
                for (var l = 1; l <= 16; l++) total += counts[l] = s[at + l];
                if (total > 256 || at + 17 + total > s.Length) throw new JpegException("DHT zu lang");
                var table = new JpegHuffmanTable(counts, s.Slice(at + 17, total).ToArray());
                if (tc == 0) _dcTables[th] = table;
                else _acTables[th] = table;
                at += 17 + total;
            }
        }

        /// <summary>DAC (ITU-T T.81, B.2.4.3): conditioning of arithmetic coding — L and U for DC, Kx for AC.</summary>
        private void Conditioning(ReadOnlySpan<byte> s)
        {
            // La = 2 + 2 × n (ITU-T T.81, Table B.6): a single byte at the end is read over, the image reported (S-A A119)
            if (s.Length % 2 != 0) _damaged = true;
            for (var at = 0; at + 1 < s.Length; at += 2)
            {
                int tc = s[at] >> 4, tb = s[at] & 15, cs = s[at + 1];
                if (tc > 1 || tb > 3) throw new JpegException("DAC ungültig");
                if (tc == 0)
                {
                    int l = cs & 15, u = cs >> 4;
                    if (l > u) throw new JpegException("DAC ungültig");
                    _arithDc[tb] = (byte)l;
                    _arithDcU[tb] = (byte)u;
                }
                else
                {
                    if (cs is < 1 or > 63) throw new JpegException("DAC ungültig");
                    _arithAcK[tb] = (byte)cs;
                }
            }
        }

        /// <summary>The default conditioning of every table: L = 0, U = 1 for DC, Kx = 5 for AC (ITU-T T.81, F.1.4.4.1.4, F.1.4.4.2.1).</summary>
        private void DefaultConditioning()
        {
            Array.Fill(_arithDc, (byte)0);
            Array.Fill(_arithDcU, (byte)1);
            Array.Fill(_arithAcK, (byte)5);
        }

        /// <summary>One scan (ITU-T T.81, B.2.3); returns the position of the marker after it.</summary>
        private unsafe int Scan(ReadOnlySpan<byte> s, int dataStart)
        {
            if (s.Length < 1) throw new JpegException("SOS zu kurz");
            int ns = s[0];
            if (ns is < 1 or > 4 || s.Length < 4 + 2 * ns) throw new JpegException("SOS ungültig");
            // longer than Ls = 6 + 2 × Ns (ITU-T T.81, Table B.3): read by its length, reported (S-A A119, FG 1011)
            if (s.Length > 4 + 2 * ns) _damaged = true;
            var comps = new Component[ns];
            var dc = new JpegHuffmanTable?[ns];
            var ac = new JpegHuffmanTable?[ns];
            var dcIndex = new int[ns];
            var acIndex = new int[ns];
            for (var i = 0; i < ns; i++)
            {
                int id = s[1 + 2 * i], td = s[2 + 2 * i] >> 4, ta = s[2 + 2 * i] & 15;
                // S-A A94: found by its identifier, so a scan that names its components in another order than the frame is read in its own order
                var c = _components.FirstOrDefault(x => x.Id == id) ?? throw new JpegException("Scan nennt eine unbekannte Komponente");
                if (Array.IndexOf(comps, c) >= 0) throw new JpegException("Komponente doppelt im Scan");
                if (td > 3 || ta > 3) throw new JpegException("Tabellennummer außerhalb 0–3");
                // a baseline frame has the destinations 0, 1 (ITU-T T.81, Table B.3): others read, reported (S-A A120, FG 1011)
                if (_baseline && (td > 1 || ta > 1)) _damaged = true;
                comps[i] = c;
                // a Huffman table no DHT segment defined: the typical table of ITU-T T.81, K.3 (Motion-JPEG; S-A A102)
                (dc[i], ac[i], dcIndex[i], acIndex[i]) = (_dcTables[td] ?? JpegHuffmanTable.Standard(false, td), _acTables[ta] ?? JpegHuffmanTable.Standard(true, ta), td, ta);
            }
            int ss = s[1 + 2 * ns], se = s[2 + 2 * ns], ah = s[3 + 2 * ns] >> 4, al = s[3 + 2 * ns] & 15;
            var end = data.Length;
            if (!_progressive)
            {
                // sequential: Ss, Se, Ah, Al have fixed values; others are passed over as common decoders do (S-A A96)
                (ss, se, ah, al) = (0, 63, 0, 0);
            }
            else if (ss > se || se > 63 || ah > 13 || al > 13 || (ss == 0) != (se == 0) || (ss > 0 && ns != 1) || (ah != 0 && ah != al + 1))
            {
                // an impossible progression (ITU-T T.81, G.1.1.1.1): the scan is passed over
                _damaged = true;
                return SkipScan(dataStart);
            }

            // tables the scan needs must be there (Huffman); for a sequential scan also the quantisation tables
            if (!_arithmetic)
                for (var i = 0; i < ns; i++)
                {
                    var needsDc = !_progressive || (ss == 0 && ah == 0);
                    var needsAc = !_progressive ? true : ss > 0;
                    if ((needsDc && dc[i] is null) || (needsAc && ac[i] is null))
                    {
                        _damaged = true;
                        return SkipScan(dataStart);
                    }
                }
            // sequential: each component in a single scan (ITU-T T.81, 3.1.116) — a repeated one is passed over, the first stays (crafted files repeat
            // empty scans over large images to cost time)
            if (!_progressive && Array.Exists(comps, c => c.Seen))
            {
                _damaged = true;
                return SkipScan(dataStart);
            }
            // progressive: a band is coded first once (Ah 0), and each further scan of it refines the next bit — its Ah is the Al of the scan
            // before (ITU-T T.81, G.1.1.1.1, G.1.1.1.2). A scan that codes a band again or refines a bit not next is passed over, the earlier
            // scans stay: crafted files repeat scans over large images to cost time, and the arithmetic decoder reads the zeros after its data
            // as data (D.1.8; docs/FEHLERGEDAECHTNIS.md, No. 1456)
            if (_progressive && Array.Exists(comps, c => !Continues(c, ss, se, ah)))
            {
                _damaged = true;
                return SkipScan(dataStart);
            }
            foreach (var c in comps)
            {
                if (_quant[c.Tq] is null)
                {
                    _damaged = true;
                    return SkipScan(dataStart);
                }
                // the table this scan takes for the component: every one of a sequential scan, the first of a progressive component
                if ((!_progressive || !c.Seen) && _quantFaulty[c.Tq]) _damaged = true;
                // S-A A103: a progressive component keeps the quantisation table of its first scan, also where a new table for its destination
                // comes between its scans — the coefficients of the earlier scans were quantised with that one
                if (_progressive && !c.Seen) c.Quant = (int[])_quant[c.Tq]!.Clone();
                c.Seen = true;
            }

            // work: blocks times scans (No. 742)
            long scanBlocks = 0;
            foreach (var c in comps) scanBlocks += (long)c.BlocksWide * c.BlocksHigh;
            _blockScans += scanBlocks;
            if (_blockScans > MaxBlockScans)
            {
                _damaged = true;
                return SkipScan(dataStart);
            }
            if (_progressive)
                foreach (var c in comps)
                    for (var k = ss; k <= se; k++) c.Approximation![k] = al;

            JpegEntropy entropy;
            if (_arithmetic)
                entropy = new JpegArithmetic(data, dataStart, end, dcIndex, acIndex, _arithDc, _arithDcU, _arithAcK);
            else
                entropy = new JpegHuffman(new JpegBits(data, dataStart, end), dc, ac);
            entropy.Reset();

            Span<short> block = stackalloc short[64];
            var coef = new int[64];
            // S-A A95: an MCU of more than ten blocks (the sum of H × V over the components of the scan) is read, as Adobe TN 5116 allows with SOF1
            var single = ns == 1;
            int mcusWide = single ? comps[0].BlocksWide : _mcusWide, mcusHigh = single ? comps[0].BlocksHigh : _mcusHigh;
            var mcus = (long)mcusWide * mcusHigh;
            var interval = _restartInterval;
            var restarts = 0;
            for (long m = 0; m < mcus; m++)
            {
                if (interval > 0 && m > 0 && m % interval == 0)
                {
                    if (!entropy.Restart(restarts++ & 7))
                    {
                        _damaged = true;
                        if (!_progressive) Grey(comps, single, mcusWide, m, mcus);
                        break;
                    }
                }
                if (entropy.Dead)
                {
                    // nothing more until the next restart marker: the blocks up to it have zero coefficients — grey in a sequential scan,
                    // unchanged in a progressive one — set at once instead of decoding each (crafted files repeat empty scans over large images);
                    // the block in which the data ended was read with zero bits behind them (S-A A333)
                    var to = interval > 0 ? Math.Min(mcus, (m / interval + 1) * interval) : mcus;
                    if (!_progressive) Grey(comps, single, mcusWide, m, to);
                    m = to - 1;
                    continue;
                }
                int mx = (int)(m % mcusWide), my = (int)(m / mcusWide);
                for (var i = 0; i < ns; i++)
                {
                    var c = comps[i];
                    int bw = single ? 1 : c.H, bh = single ? 1 : c.V;
                    for (var by = 0; by < bh; by++)
                        for (var bx = 0; bx < bw; bx++)
                        {
                            int x = mx * bw + bx, y = my * bh + by;
                            if (_progressive)
                            {
                                var target = c.Coefficients.AsSpan((int)(((long)y * c.PlaneBlocksWide + x) * 64), 64);
                                if (ss == 0)
                                {
                                    if (ah == 0) entropy.DcFirst(i, target, al);
                                    else entropy.DcRefine(target, al);
                                }
                                else if (ah == 0)
                                {
                                    // S-A A99: decoded also where it comes before the first DC scan of the component — the bands do not
                                    // depend on each other
                                    entropy.AcFirst(i, target, ss, se, al);
                                }
                                else
                                {
                                    entropy.AcRefine(i, target, ss, se, al);
                                }
                                continue;
                            }
                            entropy.Sequential(i, block);
                            // blocks outside the component (an interleaved MCU at the right or bottom edge) are decoded and dropped
                            if (x >= c.PlaneBlocksWide || y >= c.PlaneBlocksHigh)
                            {
                                block.Clear();
                                continue;
                            }
                            if (_scale == 1)
                            {
                                // at full size: dequantised inside the transform, straight into the plane
                                fixed (short* b = block)
                                fixed (int* q = _quant[c.Tq]!)
                                fixed (byte* plane = c.Plane)
                                    JpegIdct.TransformQuantised(b, q, plane + y * 8 * c.Stride + x * 8, c.Stride);
                            }
                            else
                            {
                                var q = _quant[c.Tq]!;
                                for (var k = 0; k < 64; k++) coef[k] = block[k] * q[k];
                                Output(c, x, y, coef);
                            }
                            block.Clear();
                        }
                }
            }
            var next = entropy.End();
            _damaged |= entropy.Damaged;
            return next;
        }

        /// <summary>
        /// The MCUs <paramref name="from"/> … <paramref name="to"/> (exclusive) of a sequential scan with zero coefficients: their blocks grey
        /// (128, what the inverse DCT of a zero block gives) — whole rows of MCUs at once, the rest block by block.
        /// </summary>
        private void Grey(Component[] comps, bool single, int mcusWide, long from, long to)
        {
            var bs = _blockSize;
            foreach (var c in comps)
            {
                int bw = single ? 1 : c.H, bh = single ? 1 : c.V;
                var planeRows = c.PlaneBlocksHigh * bs;
                for (var m = from; m < to;)
                {
                    long row = m / mcusWide;
                    var col = (int)(m % mcusWide);
                    var rowEnd = (row + 1) * mcusWide;
                    if (col == 0 && rowEnd <= to)
                    {
                        var y0 = (int)Math.Min(planeRows, row * bh * bs);
                        var y1 = (int)Math.Min(planeRows, (row + 1) * bh * bs);
                        if (y1 > y0) c.Plane.AsSpan(y0 * c.Stride, (y1 - y0) * c.Stride).Fill(128);
                        m = rowEnd;
                        continue;
                    }
                    for (var by = 0; by < bh; by++)
                        for (var bx = 0; bx < bw; bx++)
                        {
                            long x = (long)col * bw + bx, y = row * bh + by;
                            if (x >= c.PlaneBlocksWide || y >= c.PlaneBlocksHigh) continue;
                            for (var r = 0; r < bs; r++) c.Plane.AsSpan((int)((y * bs + r) * c.Stride + x * bs), bs).Fill(128);
                        }
                    m++;
                }
            }
        }

        /// <summary>
        /// Whether a progressive scan of the band <paramref name="ss"/> to <paramref name="se"/> with <paramref name="ah"/> continues the
        /// successive approximation of component <paramref name="c"/> (ITU-T T.81, G.1.1.1.1): a first scan of coefficients not coded yet, or a
        /// refinement of the bit that comes next.
        /// </summary>
        private static bool Continues(Component c, int ss, int se, int ah)
        {
            var approximation = c.Approximation ??= [.. Enumerable.Repeat(-1, 64)];
            for (var k = ss; k <= se; k++)
                if (ah == 0 ? approximation[k] != -1 : approximation[k] != ah) return false;
            return true;
        }

        /// <summary>Passes over the entropy-coded data of a scan that cannot be decoded.</summary>
        private int SkipScan(int from)
        {
            for (var p = JpegBits.NextMarker(data, from, data.Length); p >= 0; p = JpegBits.NextMarker(data, p + 2, data.Length))
                if (data[p + 1] is < 0xD0 or > 0xD7) return p;
            return data.Length;
        }

        /// <summary>Progressive: all blocks transformed with the tables latched at each component's first scan.</summary>
        private void Reconstruct()
        {
            var coef = new int[64];
            foreach (var c in _components)
            {
                if (c.Coefficients is not { } all || c.Quant is not { } q) continue;   // a component no scan named stays grey
                for (var y = 0; y < c.PlaneBlocksHigh; y++)
                    for (var x = 0; x < c.PlaneBlocksWide; x++)
                    {
                        var block = all.AsSpan((int)(((long)y * c.PlaneBlocksWide + x) * 64), 64);
                        for (var k = 0; k < 64; k++) coef[k] = block[k] * q[k];
                        Output(c, x, y, coef);
                    }
                c.Coefficients = null;
            }
        }

        /// <summary>The block at (<paramref name="bx"/>, <paramref name="by"/>) into the component's plane, reduced by the scale.</summary>
        private void Output(Component c, int bx, int by, int[] coef)
        {
            var bs = _blockSize;
            var offset = by * bs * c.Stride + bx * bs;
            switch (_scale)
            {
                case 1:
                    JpegIdct.Transform(coef, c.Plane, offset, c.Stride);
                    return;
                case 8:
                    c.Plane[offset] = JpegIdct.DcOnly(coef[0]);
                    return;
            }
            // 1/2 and 1/4: the full block, averaged
            Span<byte> full = stackalloc byte[64];
            JpegIdct.Transform(coef, full, 0, 8);
            var f = _scale;
            for (var y = 0; y < bs; y++)
                for (var x = 0; x < bs; x++)
                {
                    var sum = 0;
                    for (var j = 0; j < f; j++)
                        for (var i = 0; i < f; i++) sum += full[(y * f + j) * 8 + x * f + i];
                    c.Plane[offset + y * c.Stride + x] = (byte)((sum + f * f / 2) / (f * f));
                }
        }
    }
}
