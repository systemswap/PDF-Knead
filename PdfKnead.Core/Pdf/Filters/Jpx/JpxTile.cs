namespace PdfKnead.Core.Pdf.Filters.Jpx;

/// <summary>Codeword segment of a code-block: coding passes and data pieces (from one or more packets).</summary>
internal sealed class JpxSegment
{
    public int Passes;
    public int MaxPasses;
    public List<(byte[] Data, int Start, int Length)>? Pieces;
    public int Length;

    public byte[] Join()
    {
        if (Pieces is null) return [];
        if (Pieces.Count == 1 && Pieces[0].Start == 0 && Pieces[0].Length == Pieces[0].Data.Length) return Pieces[0].Data;
        var all = new byte[Length];
        var at = 0;
        foreach (var (data, start, length) in Pieces)
        {
            Buffer.BlockCopy(data, start, all, at, length);
            at += length;
        }
        return all;
    }
}

internal sealed class JpxCodeBlock
{
    public long X0, Y0, X1, Y1;
    public bool Included;
    public int ZeroPlanes;
    public int Lblock = 3;
    public List<JpxSegment>? Segments;
}

/// <summary>Code-blocks of a sub-band within a precinct, with the two tag trees.</summary>
internal sealed class JpxPrecinctBand(int blocksX, int blocksY, JpxCodeBlock[] blocks)
{
    public readonly int BlocksX = blocksX;
    public readonly JpxCodeBlock[] Blocks = blocks;
    public readonly JpxTagTree Inclusion = new(blocksX, blocksY);
    public readonly JpxTagTree ZeroPlanes = new(blocksX, blocksY);
}

internal sealed class JpxBand
{
    /// <summary>0 LL, 1 HL, 2 LH, 3 HH.</summary>
    public int Orientation;
    public long X0, Y0, X1, Y1;

    /// <summary>Precinct and code-block size in the sub-band (powers of two).</summary>
    public int PrecinctWidth, PrecinctHeight, BlockWidth, BlockHeight;

    /// <summary>Quantisation step (9/7) and number of magnitude bit planes Mb.</summary>
    public float Step;
    public int MagnitudeBits;

    /// <summary>Position in the buffer of the tile-component (the sub-bands lie there in quadrants).</summary>
    public int OffsetX, OffsetY;
}

internal sealed class JpxResolution
{
    /// <summary>The resolution on its own grid; up to 2^32 − 1 like the reference grid (docs/FEHLERGEDAECHTNIS.md, No. 1051).</summary>
    public long X0, Y0, X1, Y1;
    public int PrecinctWidth, PrecinctHeight;
    public int PrecinctsX, PrecinctsY;
    public long FirstPrecinctX, FirstPrecinctY;
    public JpxBand[] Bands = [];
    public JpxPrecinctBand?[]?[] Precincts = [];
    public int[] NextLayer = [];

    /// <summary>Width and height, at most <see cref="int.MaxValue"/> (larger ones are refused by the area limit before anything is allocated).</summary>
    public int Width => (int)Math.Min(X1 - X0, int.MaxValue);

    /// <inheritdoc cref="Width"/>
    public int Height => (int)Math.Min(Y1 - Y0, int.MaxValue);
    public int PrecinctCount => PrecinctsX * PrecinctsY;
}

internal sealed class JpxTileComponent
{
    public int Component;
    public long X0, Y0, X1, Y1;
    public JpxCoding Coding = null!;
    public JpxQuantization Quantization = null!;
    public int Roi;
    public JpxResolution[] Resolutions = [];

    /// <summary>Highest decoded resolution (less than <see cref="JpxCoding.Levels"/> when decoding at reduced size).</summary>
    public int Keep;

    /// <summary>Coefficients; after the wavelet transform, the samples of resolution <see cref="Keep"/>. Empty while <see cref="Exact"/> holds them.</summary>
    public float[] Data = [];

    /// <summary>
    /// The coefficients and samples in double precision instead of <see cref="Data"/>; null for the single-precision store. Set for a
    /// reversible tile-component with more than <see cref="MaxSingleBitPlanes"/> magnitude bit-planes: there coefficients, lifting sums and
    /// samples reach 2^24 and beyond, where a float no longer holds every integer, while the 5-3 transform and the RCT must be exact
    /// (ITU-T T.800, F.3.8.1 and G.2). A double holds every integer up to 2^53, far above the 38-bit samples of Table A.11.
    /// </summary>
    public double[]? Exact;

    /// <summary>
    /// The most magnitude bit-planes Mb with which the single-precision store stays exact for the reversible path: coefficients below 2^23,
    /// the sums of two of them in the lifting steps (F-5, F-6) and in the RCT (G-6) at most 2^24, which a float still holds exactly.
    /// </summary>
    public const int MaxSingleBitPlanes = 23;

    /// <summary>Number of samples of the store in use.</summary>
    public int Length => Exact?.Length ?? Data.Length;

    /// <summary>Bytes of the store in use (for the memory budget).</summary>
    public long Bytes => Exact is not null ? Exact.Length * 8L : Data.Length * 4L;

    /// <summary>
    /// Moves the single-precision store into a double-precision one (values unchanged), for a component transform that has to run exact
    /// together with a component that already needs it; <paramref name="state"/> counts the larger store before it is allocated.
    /// </summary>
    public void Widen(JpxDecodeState state)
    {
        if (Exact is not null) return;
        state.Reserve(Data.Length * 8L);
        var exact = new double[Data.Length];
        for (var i = 0; i < exact.Length; i++) exact[i] = Data[i];
        state.Release(Data.Length * 4L);
        Exact = exact;
        Data = [];
    }
}

/// <summary>
/// Decodes one tile (tier 2 and reconstruction): read packet headers (ITU-T T.800, B.10), collect code-block data, decode the blocks,
/// dequantise, inverse wavelet transform (F.3) and component transform (G). As in common implementations, the sub-bands lie in
/// quadrants in the buffer of the tile-component; the wavelet transform works in it level by level.
/// </summary>
internal sealed class JpxTile
{
    /// <summary>Limits against crafted files: precincts per tile, code-blocks in total, iterations of the packet loop.</summary>
    private const int MaxPrecincts = 1 << 22, MaxBlocks = 1 << 24, MaxPacketSteps = 50_000_000;

    private readonly JpxCodestream _cs;
    private readonly JpxTileData _data;
    private readonly int _reduce;
    private readonly JpxDecodeState _state;

    /// <summary>The shared limits of the image (also for the component transformation of ITU-T T.801).</summary>
    public JpxDecodeState State => _state;
    private long _tx0, _ty0, _tx1, _ty1;
    private JpxTileComponent[] _components = [];
    private int _layers;
    private int _order;

    /// <summary>Scod bit 2 of the COD that holds for the tile: EPH behind each packet header (ITU-T T.800, Table A.13).</summary>
    private bool _eph;

    /// <summary>Scod bit 1 of the COD that holds for the tile: SOP may stand before each packet (ITU-T T.800, Table A.13).</summary>
    private bool _sop;
    private bool _mct;
    private int _componentTransform;
    private byte[] _body = [];
    private int _bodyPos;
    private JpxBits? _headers;
    private int _blocks;

    public JpxTile(JpxCodestream cs, int index, JpxTileData data, int reduce, JpxDecodeState state)
    {
        _cs = cs;
        _data = data;
        _reduce = reduce;
        _state = state;
        var p = index % cs.TilesX;
        var q = index / cs.TilesX;
        _tx0 = Math.Max(cs.TileX0 + p * cs.TileWidth, cs.X0);
        _ty0 = Math.Max(cs.TileY0 + q * cs.TileHeight, cs.Y0);
        _tx1 = Math.Min(cs.TileX0 + (p + 1) * cs.TileWidth, cs.X1);
        _ty1 = Math.Min(cs.TileY0 + (q + 1) * cs.TileHeight, cs.Y1);
    }

    public JpxTileComponent[] Components => _components;
    public bool MultipleComponentTransform => _mct;

    /// <summary>The multiple component transformation field of SGcod for this tile (ITU-T T.801, Table A.8).</summary>
    public int ComponentTransform => _componentTransform;

    /// <summary>The values of the tile's own header (first tile-part), among them the marker segments of ITU-T T.801.</summary>
    public JpxHeaderValues OwnHeader => _data.Header;

    public static long CeilDiv(long a, long b) => a >= 0 ? (a + b - 1) / b : -(-a / b);

    // ------------------------------------------------------------ Structure

    public void Decode()
    {
        Setup();
        ReadPackets();
        DecodeBlocks();
        foreach (var tc in _components) JpxWavelet.Inverse(tc, _state);
    }

    internal void Setup()
    {
        var main = _cs.Main;
        var tile = _data.Header;
        var header = tile.HasCod ? tile : main;
        _layers = Math.Max(1, header.Layers);
        _order = header.Order;
        _eph = (header.Scod & 4) != 0;
        _sop = (header.Scod & 2) != 0;
        _mct = header.MultipleComponentTransform;
        _componentTransform = header.ComponentTransform;

        _components = new JpxTileComponent[_cs.Components.Length];
        long precincts = 0;
        var most = new Dictionary<JpxQuantization, int>(ReferenceEqualityComparer.Instance);
        for (var c = 0; c < _components.Length; c++)
        {
            var comp = _cs.Components[c];
            var coding = JpxHeaderValues.At(tile.ComponentCoding, c, true) ?? tile.Coding ?? main.ComponentCoding[c] ?? main.Coding!;
            var tileQcc = JpxHeaderValues.At(tile.ComponentQuantization, c, true);
            var mainQcc = main.ComponentQuantization[c];
            var quant = tileQcc ?? tile.Quantization ?? mainQcc ?? main.Quantization!;
            var tc = new JpxTileComponent
            {
                Component = c,
                X0 = CeilDiv(_tx0, comp.Dx),
                Y0 = CeilDiv(_ty0, comp.Dy),
                X1 = CeilDiv(_tx1, comp.Dx),
                Y1 = CeilDiv(_ty1, comp.Dy),
                Coding = coding,
                Quantization = quant,
                // SPrgn in its whole range of 0 to 255 (ITU-T T.800, Table A.26): before it was capped at 30 (docs/FEHLERGEDAECHTNIS.md, No. 1052)
                Roi = JpxHeaderValues.At(tile.RoiShift, c) ?? main.RoiShift[c] ?? 0,
            };
            var levels = coding.Levels;
            // without quantization or expounded, QCD and QCC give a value for every sub-band of the tile-component (ITU-T T.800, A.6.4,
            // Table A.30): with fewer the last stands for the rest, as before, and the image is reported (S-A A321;
            // docs/FEHLERGEDAECHTNIS.md, No. 1461)
            if (quant.Style != 1 && quant.Exponents.Length < 3 * levels + 1) _state.Truncated = true;
            // the levels the values of the segment may be counted for (Equations A-4, A-5): those of the coding its header gives — a QCC's of its
            // component there, a QCD's of the COD there — or those of a component of this tile that takes it, whichever are more (checked below)
            var counted = tileQcc is not null ? levels
                : tile.Quantization is null && mainQcc is not null ? (main.ComponentCoding[c] ?? main.Coding!).Levels
                : ReferenceEquals(quant, tile.Quantization) ? (tile.Coding ?? main.Coding!).Levels : main.Coding!.Levels;
            most[quant] = Math.Max(most.GetValueOrDefault(quant), Math.Max(counted, levels));
            // derived quantization gives sub-band b the exponent εo − NL + nb (ITU-T T.800, Equation E-5), never below 0 in a conforming
            // codestream: an εo below NL − 1 gives the sub-bands of the finest level a negative one, taken as 0 (JpxQuantization.Band), as
            // before, and the image is reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1549)
            if (quant.Style == 1 && quant.Exponents.Length > 0 && quant.Exponents[0] < levels - 1) _state.Truncated = true;
            tc.Keep = levels - Math.Min(_reduce, levels);
            tc.Resolutions = new JpxResolution[levels + 1];
            for (var r = 0; r <= levels; r++)
            {
                var res = BuildResolution(tc, comp, r);
                tc.Resolutions[r] = res;
                precincts += res.PrecinctCount;
                if (precincts > MaxPrecincts) throw new JpxException("JPX: zu viele Bereiche");
            }
            var top = tc.Resolutions[tc.Keep];
            var size = (top.X1 - top.X0) * (top.Y1 - top.Y0);
            if (size > Array.MaxLength) throw new JpxException("JPX: Kachel zu groß");
            if (NeedsExact(tc))
            {
                // only where the single-precision store would not be exact: the same memory and time for every other image
                _state.Reserve(size * 8);
                tc.Exact = new double[size];
            }
            else
            {
                _state.Reserve(size * 4);
                tc.Data = new float[size];
            }
            _components[c] = tc;
        }
        // more values than the sub-bands they may be counted for: the values the sub-bands need are taken, as before, and the image is
        // reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1549)
        foreach (var (quant, levels) in most)
            if (quant.Style != 1 && quant.Exponents.Length > 3 * levels + 1) _state.Truncated = true;
    }

    /// <summary>
    /// Whether a tile-component needs the double-precision store: reversible (5-3), and a sub-band of a decoded resolution with more than
    /// <see cref="JpxTileComponent.MaxSingleBitPlanes"/> magnitude bit-planes.
    /// </summary>
    internal static bool NeedsExact(JpxTileComponent tc)
    {
        if (!tc.Coding.Reversible) return false;
        for (var r = 0; r <= tc.Keep; r++)
            foreach (var band in tc.Resolutions[r].Bands)
                if (band.MagnitudeBits > JpxTileComponent.MaxSingleBitPlanes) return true;
        return false;
    }

    private JpxResolution BuildResolution(JpxTileComponent tc, JpxComponent comp, int r)
    {
        var levels = tc.Coding.Levels;
        var shift = levels - r;
        var res = new JpxResolution
        {
            X0 = CeilDiv(tc.X0, 1L << shift),
            Y0 = CeilDiv(tc.Y0, 1L << shift),
            X1 = CeilDiv(tc.X1, 1L << shift),
            Y1 = CeilDiv(tc.Y1, 1L << shift),
            PrecinctWidth = tc.Coding.PrecinctWidth(r),
            PrecinctHeight = tc.Coding.PrecinctHeight(r),
        };
        if (r > 0 && (res.PrecinctWidth == 0 || res.PrecinctHeight == 0)) throw new JpxException("JPX: Bereichsgröße");
        if (res.X1 > res.X0 && res.Y1 > res.Y0)
        {
            res.FirstPrecinctX = res.X0 >> res.PrecinctWidth;
            res.FirstPrecinctY = res.Y0 >> res.PrecinctHeight;
            var px = CeilDiv(res.X1, 1L << res.PrecinctWidth) - res.FirstPrecinctX;
            var py = CeilDiv(res.Y1, 1L << res.PrecinctHeight) - res.FirstPrecinctY;
            if (px * py > MaxPrecincts) throw new JpxException("JPX: zu viele Bereiche");
            res.PrecinctsX = (int)px;
            res.PrecinctsY = (int)py;
        }
        res.Precincts = new JpxPrecinctBand?[]?[res.PrecinctCount];
        res.NextLayer = new int[res.PrecinctCount];

        var precision = comp.Precision;
        var quant = tc.Quantization;
        if (r == 0)
        {
            res.Bands = [Band(tc, res, 0, levels, 0, precision, quant, r)];
        }
        else
        {
            res.Bands = new JpxBand[3];
            for (var o = 1; o <= 3; o++) res.Bands[o - 1] = Band(tc, res, o, levels - r + 1, 1 + 3 * (r - 1) + o - 1, precision, quant, r);
        }
        return res;
    }

    private static JpxBand Band(JpxTileComponent tc, JpxResolution res, int orientation, int nb, int quantIndex, int precision, JpxQuantization quant, int r)
    {
        var band = new JpxBand { Orientation = orientation };
        if (orientation == 0)
        {
            (band.X0, band.Y0, band.X1, band.Y1) = (res.X0, res.Y0, res.X1, res.Y1);
        }
        else
        {
            long xo = orientation & 1, yo = orientation >> 1;
            var half = 1L << (nb - 1);
            var full = 1L << nb;
            band.X0 = CeilDiv(tc.X0 - half * xo, full);
            band.Y0 = CeilDiv(tc.Y0 - half * yo, full);
            band.X1 = CeilDiv(tc.X1 - half * xo, full);
            band.Y1 = CeilDiv(tc.Y1 - half * yo, full);
        }
        band.PrecinctWidth = r == 0 ? res.PrecinctWidth : res.PrecinctWidth - 1;
        band.PrecinctHeight = r == 0 ? res.PrecinctHeight : res.PrecinctHeight - 1;
        band.BlockWidth = Math.Min(tc.Coding.BlockWidth, band.PrecinctWidth);
        band.BlockHeight = Math.Min(tc.Coding.BlockHeight, band.PrecinctHeight);

        var (exponent, mantissa) = quant.Band(quantIndex, tc.Coding.Levels, orientation == 0 ? tc.Coding.Levels : nb);
        band.MagnitudeBits = quant.GuardBits + exponent - 1;
        // Gain of the sub-band: LL 0, HL/LH 1, HH 2 (E-3)
        var gain = orientation == 0 ? 0 : orientation == 3 ? 2 : 1;
        band.Step = tc.Coding.Reversible ? 1f : (float)(Math.Pow(2, precision + gain - exponent) * (1 + mantissa / 2048.0));
        return band;
    }

    // ------------------------------------------------------------ Packets

    internal void ReadPackets()
    {
        // Concatenate the tile-parts; packet headers from PPM/PPT, otherwise in the codestream
        var length = _data.Bodies.Sum(b => (long)(b.End - b.Start));
        if (length > Array.MaxLength) throw new JpxException("JPX: Kachel zu groß");
        _body = new byte[length];
        var at = 0;
        _partEnds = new int[_data.Bodies.Count];
        for (var i = 0; i < _data.Bodies.Count; i++)
        {
            var (start, end) = _data.Bodies[i];
            Buffer.BlockCopy(_cs.Data, start, _body, at, end - start);
            at += end - start;
            _partEnds[i] = at;
        }
        byte[]? headers = null;
        // where a PPM or PPT segment ends among the joined headers, and where the headers of a tile-part end (ReadPacket)
        var cuts = new List<int>();
        if (_data.PpmChunks.Count > 0)
        {
            headers = [.. _data.PpmChunks.SelectMany(c => c)];
            var start = 0;
            for (var i = 0; i < _data.PpmChunks.Count; i++)
            {
                if (i < _data.PpmCuts.Count) cuts.AddRange(_data.PpmCuts[i].Select(c => start + c));
                cuts.Add(start += _data.PpmChunks[i].Length);
            }
        }
        // Zppt counts within each tile-part header (ITU-T T.800, A.7.5): the tile-parts in their order, in each its PPT by Zppt — before all
        // PPT of the tile were ordered by Zppt alone, and with several tile-parts the packet headers were mixed (M2, ITU-T T.800 A.7.5, 23.11.2026)
        else if (_data.Ppt.Count > 0)
        {
            var ordered = _data.Ppt.OrderBy(p => p.Part).ThenBy(p => p.Index).ToList();
            headers = [.. ordered.SelectMany(p => p.Data)];
            var start = 0;
            foreach (var segment in ordered) cuts.Add(start += segment.Data.Length);
        }
        if (headers is not null) _headers = new JpxBits(headers, 0, headers.Length);
        _cuts = [.. cuts];

        // a PPT stands in a tile-part header no later than the data of its packets (ITU-T T.800, A.7.5): headers only in a later tile-part
        // while the first one has data are read as before, and reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1461)
        if (_data.Ppt.Count > 0 && !_data.Ppt.Exists(p => p.Part == 0) && _data.Bodies is [var (firstStart, firstEnd), ..] && firstEnd > firstStart)
            _state.Truncated = true;
        try
        {
            var steps = 0;
            var walked = true;
            foreach (var (layer, c, r, p) in Packets())
            {
                if (++steps > MaxPacketSteps || Exhausted)
                {
                    walked = false;
                    break;
                }
                // a progression order volume is described in a tile-part header before its first packet (ITU-T T.800, B.12.3): a packet in an
                // earlier tile-part than the POC of its volume is read as before, and the image is reported (S-A A321;
                // docs/FEHLERGEDAECHTNIS.md, No. 1549)
                if (_volumePart > 0 && PartAt(_bodyPos) < _volumePart) _state.Truncated = true;
                ReadPacket(layer, _components[c], r, p);
            }
            // every packet of the tile is described by the progression (ITU-T T.800, B.12.3): with POC the volumes may leave packets out, which
            // then are not read — reported; and with the headers in PPT or PPM the bit stream holds the data of the packets only (A.7.4, A.7.5):
            // bytes left over are headers or markers in the bit stream as well, read as data — reported (S-A A321;
            // docs/FEHLERGEDAECHTNIS.md, No. 1461)
            if (walked && (LeftOut() || _headers is not null && _bodyPos < _body.Length)) _state.Truncated = true;
        }
        catch (Exception e) when (e is JpxException or IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            // Damaged packet data: what has been read so far is drawn
            _state.Truncated = true;
        }
    }

    private bool Exhausted => _bodyPos >= _body.Length && (_headers is null || _headers.Ended);

    /// <summary>Where each tile-part ends in <see cref="_body"/>, and the first of them not behind the packets read so far.</summary>
    private int[] _partEnds = [];
    private int _nextPartEnd;

    /// <summary>The tile-part a packet starting at <paramref name="position"/> of <see cref="_body"/> stands in (past the last: their count).</summary>
    private int PartAt(int position)
    {
        var i = _nextPartEnd;
        while (i < _partEnds.Length && _partEnds[i] <= position) i++;
        return i;
    }

    /// <summary>
    /// Where a PPM or PPT segment, or the packet headers of a tile-part in PPM, end in <see cref="_headers"/>: each of them ends with a completed
    /// packet header (ITU-T T.800, A.7.4, A.7.5); and the first not before the packets read so far.
    /// </summary>
    private int[] _cuts = [];
    private int _nextCut;

    /// <summary>The tile-part whose header describes the progression order volume <see cref="Packets"/> walks (0 for the main header and COD).</summary>
    private int _volumePart;

    /// <summary>Whether a precinct of the tile has packets the progression did not reach (layers below the number of layers).</summary>
    private bool LeftOut()
    {
        foreach (var tc in _components)
            foreach (var res in tc.Resolutions)
                if (Array.Exists(res.NextLayer, next => next < _layers)) return true;
        return false;
    }

    private readonly List<(JpxSegment Segment, int Length)> _contributions = [];

    private void ReadPacket(int layer, JpxTileComponent tc, int r, int precinctIndex)
    {
        var res = tc.Resolutions[r];
        var packetStart = _bodyPos;
        var headerStart = _headers?.Position ?? 0;
        // SOP before the packet: only where Scod bit 1 allows it (ITU-T T.800, A.8.1), of length 4 (Table A.40) — passed over either way, as
        // before, and reported where not (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1549)
        if (_bodyPos + 6 <= _body.Length && _body[_bodyPos] == 0xFF && _body[_bodyPos + 1] == 0x91)
        {
            if (!_sop || _body[_bodyPos + 2] != 0 || _body[_bodyPos + 3] != 4) _state.Truncated = true;
            _bodyPos += 6;
        }
        // with the headers in PPT or PPM, EPH follows them there and not in the bit stream (ITU-T T.800, A.8.2): one in the bit stream is passed
        // over and reported — before it was read as packet data (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1461)
        if (_headers is not null && _bodyPos + 2 <= _body.Length && _body[_bodyPos] == 0xFF && _body[_bodyPos + 1] == 0x92)
        {
            _bodyPos += 2;
            _state.Truncated = true;
        }
        var bits = _headers ?? new JpxBits(_body, _bodyPos, _body.Length);
        var precinct = res.Precincts[precinctIndex] ??= BuildPrecinct(res, precinctIndex);
        _contributions.Clear();
        var style = tc.Coding.Style;

        if (bits.Bit() != 0)
        {
            foreach (var band in precinct)
            {
                if (band is null) continue;
                for (var k = 0; k < band.Blocks.Length; k++)
                {
                    var block = band.Blocks[k];
                    int x = k % band.BlocksX, y = k / band.BlocksX;
                    var included = block.Included ? bits.Bit() != 0 : band.Inclusion.Decode(bits, x, y, layer + 1);
                    if (!included) continue;
                    if (!block.Included)
                    {
                        // at most all the bit-planes a code-block can have (JpxBlockDecoder.MaxBitPlanes); before 74, too few with an ROI shift
                        block.ZeroPlanes = band.ZeroPlanes.Value(bits, x, y, JpxBlockDecoder.MaxBitPlanes);
                        block.Included = true;
                    }
                    var passes = Passes(bits);
                    while (bits.Bit() != 0)
                        if (++block.Lblock > 32) throw new JpxException("JPX: Lblock");

                    block.Segments ??= [];
                    var segment = block.Segments.Count > 0 && block.Segments[^1].Passes < block.Segments[^1].MaxPasses ? block.Segments[^1] : null;
                    while (passes > 0)
                    {
                        if (segment is null)
                        {
                            segment = new JpxSegment { MaxPasses = MaxPasses(style, block.Segments) };
                            block.Segments.Add(segment);
                        }
                        var take = Math.Min(segment.MaxPasses - segment.Passes, passes);
                        var lengthBits = block.Lblock + FloorLog2(take);
                        if (lengthBits > 31) throw new JpxException("JPX: Segmentlänge");
                        _contributions.Add((segment, bits.Bits(lengthBits)));
                        segment.Passes += take;
                        passes -= take;
                        if (segment.Passes >= segment.MaxPasses) segment = null;
                    }
                }
            }
        }
        bits.Align();
        // EPH behind each packet header if and only if Scod bit 2 says so (ITU-T T.800, A.6.1, A.8.2): read either way, as before, and
        // reported where they differ (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1461)
        if (bits.SkipMarker(0xFF92) != _eph) _state.Truncated = true;
        if (_headers is null) _bodyPos = bits.Position;
        else
        {
            // a PPM or PPT segment, or the headers of a tile-part in PPM, that ends inside this packet header (ITU-T T.800, A.7.4, A.7.5): the
            // header is read across, as before, and the image is reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1549)
            while (_nextCut < _cuts.Length && _cuts[_nextCut] <= headerStart) _nextCut++;
            if (_nextCut < _cuts.Length && _cuts[_nextCut] < _headers.Position) _state.Truncated = true;
        }

        var keep = r <= tc.Keep;
        foreach (var (segment, length) in _contributions)
        {
            var available = Math.Max(0, Math.Min(length, _body.Length - _bodyPos));
            // a tile may end inside its last packet (ITU-T T.800, B.11): with the headers in the bit stream a contribution cut by the end of the
            // tile's data is such a truncation, which Psot reflects — the cut itself is no damage; a codestream cut short is reported where its
            // tile-parts are read (JpxCodestream.Read). With the headers in PPM or PPT the headers name data the tile does not have: reported
            // (docs/FEHLERGEDAECHTNIS.md, No. 1549)
            if (available < length && _headers is not null) _state.Truncated = true;
            if (keep && available > 0)
            {
                (segment.Pieces ??= []).Add((_body, _bodyPos, available));
                segment.Length += available;
            }
            _bodyPos += available;
        }
        // tile-parts are divided at packet boundaries (ITU-T T.800, B.11): a tile-part that ends inside the packet is read on as before, and
        // the image is reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1461)
        while (_nextPartEnd < _partEnds.Length && _partEnds[_nextPartEnd] <= packetStart) _nextPartEnd++;
        if (_nextPartEnd < _partEnds.Length && _partEnds[_nextPartEnd] < _bodyPos) _state.Truncated = true;
    }

    internal static int Passes(JpxBits bits)
    {
        if (bits.Bit() == 0) return 1;
        if (bits.Bit() == 0) return 2;
        var v = bits.Bits(2);
        if (v < 3) return 3 + v;
        v = bits.Bits(5);
        if (v < 31) return 6 + v;
        return 37 + bits.Bits(7);
    }

    internal static int MaxPasses(int style, List<JpxSegment> segments)
    {
        if ((style & JpxBlockDecoder.TerminateAll) != 0) return 1;
        if ((style & JpxBlockDecoder.Bypass) != 0)
        {
            if (segments.Count == 0) return 10;
            return segments[^1].MaxPasses is 1 or 10 ? 2 : 1;
        }
        // all coding passes of a code-block in one segment: 3 · Mb − 2 = 109 without an ROI shift (ITU-T T.800, B.10.7.1, note), up to 874 with one
        // — before the limit was 109, and a code-block with more passes was split into a second segment with a new MQ decoder
        // (docs/FEHLERGEDAECHTNIS.md, No. 1052)
        return JpxBlockDecoder.MaxCodingPasses;
    }

    private static int FloorLog2(int v) => 31 - int.LeadingZeroCount(v);

    private JpxPrecinctBand?[] BuildPrecinct(JpxResolution res, int index)
    {
        var kx = res.FirstPrecinctX + index % res.PrecinctsX;
        var ky = res.FirstPrecinctY + index / res.PrecinctsX;
        var bands = new JpxPrecinctBand?[res.Bands.Length];
        for (var b = 0; b < bands.Length; b++)
        {
            var band = res.Bands[b];
            var x0 = Math.Max(band.X0, kx << band.PrecinctWidth);
            var y0 = Math.Max(band.Y0, ky << band.PrecinctHeight);
            var x1 = Math.Min(band.X1, (kx + 1) << band.PrecinctWidth);
            var y1 = Math.Min(band.Y1, (ky + 1) << band.PrecinctHeight);
            if (x1 <= x0 || y1 <= y0) continue;
            var bx0 = x0 >> band.BlockWidth;
            var by0 = y0 >> band.BlockHeight;
            var bw = (int)(CeilDiv(x1, 1L << band.BlockWidth) - bx0);
            var bh = (int)(CeilDiv(y1, 1L << band.BlockHeight) - by0);
            _blocks += bw * bh;
            if (_blocks > MaxBlocks || !_state.CountBlocks(bw * bh)) throw new JpxException("JPX: zu viele Code-Blöcke");
            var blocks = new JpxCodeBlock[bw * bh];
            for (var j = 0; j < bh; j++)
            for (var i = 0; i < bw; i++)
            {
                var cx = bx0 + i;
                var cy = by0 + j;
                blocks[j * bw + i] = new JpxCodeBlock
                {
                    X0 = Math.Max(x0, cx << band.BlockWidth),
                    Y0 = Math.Max(y0, cy << band.BlockHeight),
                    X1 = Math.Min(x1, (cx + 1) << band.BlockWidth),
                    Y1 = Math.Min(y1, (cy + 1) << band.BlockHeight),
                };
            }
            bands[b] = new JpxPrecinctBand(bw, bh, blocks);
        }
        return bands;
    }

    // ------------------------------------------------------------ Order of the packets (ITU-T T.800, B.12)

    internal IEnumerable<(int Layer, int Component, int Resolution, int Precinct)> Packets()
    {
        var maxResolutions = _components.Max(c => c.Coding.Levels) + 1;
        var own = _data.Header.Progressions;
        var progressions = own ?? _cs.Main.Progressions
            ?? [new JpxProgression(0, 0, _layers, maxResolutions, _components.Length, _order)];
        for (var volume = 0; volume < progressions.Count; volume++)
        {
            var prog = progressions[volume];
            _volumePart = own is not null && volume < _data.ProgressionParts.Count ? _data.ProgressionParts[volume] : 0;
            var lye = Math.Min(prog.LayerEnd, _layers);
            var re = Math.Min(prog.ResolutionEnd, maxResolutions);
            var ce = Math.Min(prog.ComponentEnd, _components.Length);
            var rs = prog.ResolutionStart;
            var cs = prog.ComponentStart;
            if (lye <= 0 || re <= rs || ce <= cs) continue;
            switch (prog.Order)
            {
                case 0:   // LRCP
                case 1:   // RLCP
                    // Only walk resolutions that have precincts and count every step: otherwise components without precincts and many
                    // layers produce billions of empty iterations (a crafted file: more than 20 s, 14.7 GB allocated)
                    var withPrecincts = new List<(int C, JpxResolution Res)>[re - rs];
                    for (var r = rs; r < re; r++)
                    {
                        withPrecincts[r - rs] = [];
                        for (var c = cs; c < ce; c++)
                        {
                            // every pair looked at counts: thousands of progression order changes over all components cost as much as their
                            // packets (docs/FEHLERGEDAECHTNIS.md, No. 1053)
                            Visit();
                            if (r <= _components[c].Coding.Levels && _components[c].Resolutions[r].PrecinctCount > 0)
                                withPrecincts[r - rs].Add((c, _components[c].Resolutions[r]));
                        }
                    }
                    for (var outer = 0; outer < (prog.Order == 0 ? lye : re - rs); outer++)
                    for (var inner = 0; inner < (prog.Order == 0 ? re - rs : lye); inner++)
                    {
                        var (l, r) = prog.Order == 0 ? (outer, rs + inner) : (inner, rs + outer);
                        Visit();
                        foreach (var (c, res) in withPrecincts[r - rs])
                        for (var p = 0; p < res.PrecinctCount; p++)
                        {
                            Visit();
                            if (res.NextLayer[p] != l) continue;
                            res.NextLayer[p]++;
                            yield return (l, c, r, p);
                        }
                    }
                    break;
                default:  // RPCL, PCRL, CPRL: by position of the precincts on the reference grid
                    // RPCL and PCRL want XRsiz and YRsiz powers of two for each component (ITU-T T.800, B.12.1.3, B.12.1.4): with others the
                    // packets are walked as before, and the image is reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1461)
                    if (prog.Order is 2 or 3)
                        for (var c = cs; c < ce; c++)
                            if (!int.IsPow2(_cs.Components[c].Dx) || !int.IsPow2(_cs.Components[c].Dy)) _state.Truncated = true;
                    foreach (var (c, r, p) in ByPosition(prog.Order, rs, re, cs, ce, lye))
                    {
                        var res = _components[c].Resolutions[r];
                        for (var l = res.NextLayer[p]; l < lye; l++)
                        {
                            res.NextLayer[p]++;
                            yield return (l, c, r, p);
                        }
                    }
                    break;
            }
        }
    }

    /// <summary>One step of the packet loop; too many (crafted file): abort, and what was read is drawn.</summary>
    private void Visit()
    {
        if (++_visits > MaxPacketSteps) throw new JpxException("JPX: zu viele Paketschritte");
    }

    private long _visits;

    /// <summary>
    /// Precincts in the order in which the loop over the reference grid (ITU-T T.800, B.12.1.3–5) meets them: at their upper left
    /// corner, the first partial one at the tile edge. Sorted instead of walking every grid position. Precincts whose layers up to
    /// <paramref name="lye"/> are all read are left out, and every precinct looked at counts as a step: a crafted file with many progression
    /// order changes over the same finished area would otherwise sort all precincts again for each of them (probe of 23.11.2026, B7).
    /// </summary>
    private List<(int C, int R, int P)> ByPosition(int order, int rs, int re, int cs, int ce, int lye)
    {
        var list = new List<(long Y, long X, int C, int R, int P)>();
        for (var c = cs; c < ce; c++)
        {
            var tc = _components[c];
            var comp = _cs.Components[c];
            for (var r = rs; r < Math.Min(re, tc.Coding.Levels + 1); r++)
            {
                Visit();
                var res = tc.Resolutions[r];
                var shift = tc.Coding.Levels - r;
                for (var p = 0; p < res.PrecinctCount; p++)
                {
                    Visit();
                    if (res.NextLayer[p] >= lye) continue;
                    var kx = res.FirstPrecinctX + p % res.PrecinctsX;
                    var ky = res.FirstPrecinctY + p / res.PrecinctsX;
                    var sx = kx << res.PrecinctWidth;
                    var sy = ky << res.PrecinctHeight;
                    var x = sx < res.X0 ? _tx0 : sx * comp.Dx << shift;
                    var y = sy < res.Y0 ? _ty0 : sy * comp.Dy << shift;
                    list.Add((y, x, c, r, p));
                }
            }
        }
        Comparison<(long Y, long X, int C, int R, int P)> compare = order switch
        {
            2 => (a, b) => a.R != b.R ? a.R.CompareTo(b.R) : a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X != b.X ? a.X.CompareTo(b.X) : a.C.CompareTo(b.C),
            3 => (a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X != b.X ? a.X.CompareTo(b.X) : a.C != b.C ? a.C.CompareTo(b.C) : a.R.CompareTo(b.R),
            // S-A A129: CPRL (4), and a reserved progression order (5 to 255) read like it — reported where the header is read
            _ => (a, b) => a.C != b.C ? a.C.CompareTo(b.C) : a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X != b.X ? a.X.CompareTo(b.X) : a.R.CompareTo(b.R),
        };
        list.Sort(compare);
        return list.ConvertAll(e => (e.C, e.R, e.P));
    }

    // ------------------------------------------------------------ Blocks

    private void DecodeBlocks()
    {
        var jobs = new List<(JpxTileComponent Tc, JpxResolution Res, JpxBand Band, JpxCodeBlock Block)>();
        foreach (var tc in _components)
        {
            for (var r = 0; r <= tc.Keep; r++)
            {
                var res = tc.Resolutions[r];
                PlaceBands(tc, r);
                foreach (var precinct in res.Precincts)
                {
                    if (precinct is null) continue;
                    for (var b = 0; b < precinct.Length; b++)
                    {
                        if (precinct[b] is not { } pb) continue;
                        foreach (var block in pb.Blocks)
                            if (block.Segments is { Count: > 0 }) jobs.Add((tc, res, res.Bands[b], block));
                    }
                }
            }
        }
        if (jobs.Count == 0) return;

        // Blocks are independent: distributed over the cores, one decoder per thread
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, jobs.Count, Math.Max(1, jobs.Count / (Environment.ProcessorCount * 4))),
            () => new JpxBlockDecoder(),
            (range, loop, decoder) =>
            {
                for (var j = range.Item1; j < range.Item2 && !_state.OverBudget; j++)
                {
                    var (tc, _, band, block) = jobs[j];
                    try
                    {
                        DecodeBlock(decoder, tc, band, block);
                    }
                    catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or OverflowException)
                    {
                        // A damaged block stays empty; the rest is drawn
                        _state.Truncated = true;
                    }
                }
                return decoder;
            },
            _ => { });
    }

    /// <summary>Position of the sub-bands of a resolution in the buffer (quadrants: low-pass left/top, high-pass right/bottom).</summary>
    private static void PlaceBands(JpxTileComponent tc, int r)
    {
        if (r == 0) return;
        var lower = tc.Resolutions[r - 1];
        foreach (var band in tc.Resolutions[r].Bands)
        {
            band.OffsetX = (band.Orientation & 1) != 0 ? lower.Width : 0;
            band.OffsetY = (band.Orientation & 2) != 0 ? lower.Height : 0;
        }
    }

    private void DecodeBlock(JpxBlockDecoder decoder, JpxTileComponent tc, JpxBand band, JpxCodeBlock block)
    {
        var top = band.MagnitudeBits - 1 - block.ZeroPlanes + tc.Roi;
        if (top < 0) return;
        var segments = new List<(byte[] Data, int Passes)>(block.Segments!.Count);
        foreach (var s in block.Segments!) segments.Add((s.Join(), s.Passes));
        int w = (int)(block.X1 - block.X0), h = (int)(block.Y1 - block.Y0);
        // more bit-planes than 32-bit magnitudes hold: the wide decoder, which also puts the region of an ROI back in place (ITU-T T.800, H.1) — before
        // such blocks were left empty and the image reported incomplete (docs/FEHLERGEDAECHTNIS.md, No. 1052)
        var wide = top > JpxBlockDecoder.MaxNarrowPlane;
        var work = decoder.Decode(w, h, segments, band.Orientation, tc.Coding.Style, top, wide ? tc.Roi : -1);
        _state.AddWork(work);
        if (decoder.Damaged) _state.Truncated = true;

        var stride = tc.Resolutions[tc.Keep].Width;
        var data = tc.Data;
        var exact = tc.Exact;
        var roi = tc.Roi;
        var reversible = tc.Coding.Reversible;
        var half = band.Step * 0.5f;
        var baseX = (int)(block.X0 - band.X0) + band.OffsetX;
        var baseY = (int)(block.Y0 - band.Y0) + band.OffsetY;
        if (wide)
        {
            // magnitudes up to 2^37 × 2 (Mb at most 37), the region already scaled down
            for (var y = 0; y < h; y++)
            {
                var row = (baseY + y) * stride + baseX;
                for (var x = 0; x < w; x++)
                {
                    var v = decoder.AtWide(x, y);
                    if (v == 0) continue;
                    var m = Math.Abs(v);
                    if (exact is not null)
                    {
                        double whole = m >> 1;
                        exact[row + x] = v < 0 ? -whole : whole;
                        continue;
                    }
                    float value = reversible ? m >> 1 : m * half;
                    data[row + x] = v < 0 ? -value : value;
                }
            }
            return;
        }
        for (var y = 0; y < h; y++)
        {
            var row = (baseY + y) * stride + baseX;
            for (var x = 0; x < w; x++)
            {
                var v = decoder.At(x, y);
                if (v == 0) continue;
                var m = Math.Abs(v);
                // ROI (Maxshift): the coefficients of the region were scaled up by 2^roi; with a shift above 30 the 32-bit magnitudes (planes up
                // to 29) hold only background — and 1 << roi would wrap round
                if (roi is > 0 and <= 30 && m >> 1 >= 1 << roi) m >>= roi;
                if (exact is not null)
                {
                    // only reversible tile-components have the exact store: the integer magnitude as it is
                    double whole = m >> 1;
                    exact[row + x] = v < 0 ? -whole : whole;
                    continue;
                }
                float value = reversible ? m >> 1 : m * half;
                data[row + x] = v < 0 ? -value : value;
            }
        }
    }
}

/// <summary>Shared state of an image across all tiles: limits for memory and work, abort.</summary>
internal sealed class JpxDecodeState(long workBudget, long memoryBudget, long blockBudget)
{
    private long _work;
    private long _memory;
    private long _blocks;

    public bool Truncated;

    public bool OverBudget => Interlocked.Read(ref _work) > workBudget;

    public void AddWork(long work)
    {
        if (Interlocked.Add(ref _work, work) > workBudget) Truncated = true;
    }

    /// <summary>The most memory reserved at one time.</summary>
    public long Peak { get; private set; }

    public void Reserve(long bytes)
    {
        _memory += bytes;
        Peak = Math.Max(Peak, _memory);
        if (_memory > memoryBudget) throw new JpxException("JPX: zu groß");
    }

    public void Release(long bytes) => _memory -= bytes;

    public bool CountBlocks(int count) => (_blocks += count) <= blockBudget;
}
