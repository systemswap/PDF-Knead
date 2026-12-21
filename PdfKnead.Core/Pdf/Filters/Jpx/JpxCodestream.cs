namespace PdfKnead.Core.Pdf.Filters.Jpx;

/// <summary>Damaged or unsupported JPEG 2000 codestream.</summary>
internal sealed class JpxException(string message) : PdfException(message);

/// <summary>One image component according to SIZ: bit depth, signedness, subsampling.</summary>
internal readonly record struct JpxComponent(int Precision, bool Signed, int Dx, int Dy);

/// <summary>Coding of a component (COD/COC, ITU-T T.800, A.6.1/A.6.2).</summary>
internal sealed class JpxCoding
{
    /// <summary>Number of decomposition levels (NL).</summary>
    public int Levels;

    /// <summary>Code-block size as a power of two.</summary>
    public int BlockWidth, BlockHeight;

    /// <summary>Code-block style (bypass, context reset, termination on each pass, vertically causal, segmentation symbols).</summary>
    public int Style;

    /// <summary>5/3 (reversible, lossless) instead of 9/7.</summary>
    public bool Reversible;

    /// <summary>Per resolution: PPx (lower 4 bits) and PPy (upper 4 bits); 15/15 if not given.</summary>
    public byte[] Precincts = [];

    public int PrecinctWidth(int r) => r < Precincts.Length ? Precincts[r] & 15 : 15;

    public int PrecinctHeight(int r) => r < Precincts.Length ? Precincts[r] >> 4 : 15;
}

/// <summary>Quantisation of a component (QCD/QCC, ITU-T T.800, A.6.4/A.6.5).</summary>
internal sealed class JpxQuantization
{
    /// <summary>0 none, 1 derived (only LL given), 2 expounded (per sub-band).</summary>
    public int Style;

    public int GuardBits;
    public int[] Exponents = [];
    public int[] Mantissas = [];

    /// <summary>Exponent and mantissa of the sub-band with QCD index <paramref name="band"/> (LL = 0, then HL, LH, HH per level).</summary>
    public (int Exponent, int Mantissa) Band(int band, int levels, int decompositionLevel)
    {
        if (Style == 1)
        {
            // Derived (ITU-T T.800, equation E-5): from the LL value, one exponent less per level
            var e0 = Exponents.Length > 0 ? Exponents[0] : 0;
            var m0 = Mantissas.Length > 0 ? Mantissas[0] : 0;
            return (Math.Max(0, e0 - levels + decompositionLevel), m0);
        }
        if (Exponents.Length == 0) return (0, 0);
        var i = Math.Min(band, Exponents.Length - 1);
        return (Exponents[i], Mantissas[i]);
    }
}

/// <summary>One entry of POC (progression order change, ITU-T T.800, A.6.6).</summary>
internal readonly record struct JpxProgression(int ResolutionStart, int ComponentStart, int LayerEnd, int ResolutionEnd, int ComponentEnd, int Order);

/// <summary>Values from the main header or a tile header; whatever is missing comes from the main header.</summary>
internal sealed class JpxHeaderValues
{
    public JpxCoding? Coding;
    public JpxCoding?[] ComponentCoding = [];
    public JpxQuantization? Quantization;
    public JpxQuantization?[] ComponentQuantization = [];
    public int?[] RoiShift = [];
    public List<JpxProgression>? Progressions;

    // From COD (Scod/SGcod): apply to the whole tile
    public bool HasCod;
    public int Scod;
    public int Order;
    public int Layers = 1;

    /// <summary>The component transformation of ITU-T T.800 (RCT or ICT on components 0, 1, 2).</summary>
    public bool MultipleComponentTransform;

    /// <summary>The multiple component transformation field of SGcod as written (ITU-T T.801, Table A.8: 2 array-based, 4 wavelet-based).</summary>
    public int ComponentTransform;

    /// <summary>The marker segments of ITU-T T.801 in this header (MCT, MCC, MCO, NLT).</summary>
    public readonly JpxPart2Header Part2 = new();

    /// <summary>The value of component <paramref name="c"/> in a per-component array; null where the header names none (tile headers get
    /// their arrays only with a COC, QCC or RGN).</summary>
    public static T? At<T>(T?[] values, int c) where T : struct => c < values.Length ? values[c] : null;

    /// <inheritdoc cref="At{T}(T?[], int)"/>
    public static T? At<T>(T?[] values, int c, bool _ = false) where T : class => c < values.Length ? values[c] : null;

    public void Init(int components)
    {
        ComponentCoding = new JpxCoding?[components];
        ComponentQuantization = new JpxQuantization?[components];
        RoiShift = new int?[components];
    }
}

/// <summary>What a tile needs from its tile-parts.</summary>
internal sealed class JpxTileData
{
    public readonly JpxHeaderValues Header = new();
    public readonly List<(int Start, int End)> Bodies = [];
    /// <summary>The PPT segments of the tile: the tile-part they stand in, Zppt and their packet headers.</summary>
    public readonly List<(int Part, int Index, byte[] Data)> Ppt = [];
    public readonly List<byte[]> PpmChunks = [];

    /// <summary>
    /// For each entry of <see cref="PpmChunks"/>: where a PPM segment ends inside it — every segment ends with a completed packet header
    /// (ITU-T T.800, A.7.4).
    /// </summary>
    public readonly List<int[]> PpmCuts = [];

    /// <summary>For each progression order change of the tile's own POC segments: the tile-part whose header describes it (ITU-T T.800, B.12.3).</summary>
    public readonly List<int> ProgressionParts = [];
    public int Parts;
    /// <summary>The number of tile-parts a TNsot other than 0 states for the tile (ITU-T T.800, A.4.2, Table A.6); 0 without.</summary>
    public int StatedParts;
}

/// <summary>
/// JPEG 2000 codestream (ITU-T T.800, Annex A): main header and tile-parts. The data of the tile-parts is only
/// recorded (start, end); it is decoded only when the tile is decoded.
/// </summary>
internal sealed class JpxCodestream
{
    /// <summary>At most this many components (as in the standard); the decoder limits the memory.</summary>
    private const int MaxComponents = 16384;

    public readonly byte[] Data;

    /// <summary>
    /// The image area and the tiling on the reference grid (ITU-T T.800, Table A.9): sizes up to 2^32 − 1, offsets up to 2^32 − 2 — in
    /// 64 bits, as everything derived from them; before every value above 2^31 − 1 was refused (docs/FEHLERGEDAECHTNIS.md, No. 1051).
    /// </summary>
    public long X0, Y0, X1, Y1;

    /// <inheritdoc cref="X0"/>
    public long TileWidth, TileHeight, TileX0, TileY0;
    public int TilesX, TilesY;
    public JpxComponent[] Components = [];

    /// <summary>Rsiz of SIZ: the capabilities a decoder needs (ITU-T T.800, Table A.10; ITU-T T.801, Table A.2).</summary>
    public int Rsiz;

    /// <summary>
    /// The reconstructed image components (ITU-T T.801, J.2): those of CBD where the multiple component transformation is used, otherwise
    /// <see cref="Components"/>.
    /// </summary>
    public JpxComponent[] Reconstructed = [];

    /// <summary>The decoded components: <see cref="Reconstructed"/> with the bit depth and sign a non-linearity gives them (ITU-T T.801, Annex K).</summary>
    public JpxComponent[] Output = [];

    public readonly JpxHeaderValues Main = new();
    public JpxTileData?[] Tiles = [];
    public bool Truncated;

    /// <summary>
    /// CAP is present and the second most significant bit of Rsiz is set (ITU-T T.800, A.5.2): then the bits of Scod and of the code-block
    /// style a decoder may otherwise ignore (Tables A.13 and A.19, the sentence below each) carry a meaning the decoder does not know.
    /// </summary>
    private bool _extendedCapabilities;

    /// <summary>Whether a COD or COC read so far set such bits (they count once CAP turns up behind them).</summary>
    private bool _ignoredBits;

    /// <summary>
    /// Only the main header is read (<see cref="ParseHeader"/>): the extended capabilities are not refused there — they change how the
    /// code-blocks are decoded, not the components the codestream gives.
    /// </summary>
    private bool _headerOnly;

    private JpxCodestream(byte[] data) => Data = data;

    public long Width => X1 - X0;
    public long Height => Y1 - Y0;

    /// <summary>A copy with the image area and the tiling moved by (−<paramref name="dx"/>, −<paramref name="dy"/>) on the reference grid.</summary>
    internal JpxCodestream Moved(long dx, long dy)
    {
        var moved = (JpxCodestream)MemberwiseClone();
        (moved.X0, moved.X1, moved.TileX0) = (X0 - dx, X1 - dx, TileX0 - dx);
        (moved.Y0, moved.Y1, moved.TileY0) = (Y0 - dy, Y1 - dy, TileY0 - dy);
        return moved;
    }

    public static JpxCodestream Parse(byte[] data, int start, int end)
    {
        var cs = new JpxCodestream(data);
        cs.Read(start, end);
        return cs;
    }

    /// <summary>
    /// The main header of a codestream alone, up to the first tile-part: the image area, the components of SIZ and the ones the decoder gives
    /// (<see cref="Output"/>), for what needs no samples — the colour of a file (<see cref="JpxDecoder.FileColour"/>). The extended capabilities
    /// of ISO/IEC 15444-15, which the decoder refuses (ITU-T T.800, A.5.2), do not stop it: they leave the components as SIZ gives them.
    /// </summary>
    /// <param name="data">The array the codestream lies in.</param>
    /// <param name="start">Where the codestream starts (SOC).</param>
    /// <param name="end">Where it ends; the bytes up to the first tile-part are enough.</param>
    /// <returns>The codestream with its main header read and no tiles.</returns>
    /// <exception cref="JpxException">The main header is incomplete or not readable.</exception>
    public static JpxCodestream ParseHeader(byte[] data, int start, int end)
    {
        var cs = new JpxCodestream(data) { _headerOnly = true };
        cs.Read(start, end);
        return cs;
    }

    private int U8(int i) => Data[i];
    private int U16(int i) => Data[i] << 8 | Data[i + 1];
    private long U32(int i) => (long)Data[i] << 24 | (long)Data[i + 1] << 16 | (long)Data[i + 2] << 8 | Data[i + 3];

    private void Read(int pos, int end)
    {
        if (end - pos < 4 || U16(pos) != 0xFF4F) throw new JpxException("JPX: kein Datenstrom");
        pos += 2;
        var ppm = new List<(int Index, byte[] Data)>();
        var sawSiz = false;
        var sawEoc = false;
        var mainPocs = 0;
        var cbds = 0;
        var crgs = 0;
        // the segments of the main header behind SIZ so far, apart from CAP: PRF stands right behind SIZ and CAP (ITU-T T.800, A.5.3)
        var behindSiz = 0;
        JpxComponentDepth[]? cbd = null;
        // segments between SOC and SIZ: SIZ follows SOC directly (ITU-T T.800, A.5, A.5.1, A.2), so each is kept and read right behind SIZ,
        // where everything it depends on (Rsiz, the component count and with it the width of a component index) is known, and the codestream
        // is reported as damaged — every kind alike, the segments of coding and quantization as COM, CAP, TLM or PRF (S-A A147;
        // docs/FEHLERGEDAECHTNIS.md, No. 1549)
        var beforeSiz = new List<(int Marker, int Start, int End)>();

        // Main header up to the first tile-part
        while (true)
        {
            if (pos + 4 > end) throw new JpxException("JPX: Kopf unvollständig");
            var marker = U16(pos);
            if (marker == 0xFF90) break;
            if (marker is >= 0xFF30 and <= 0xFF3F)
            {
                // Reserved markers without a length: skip (ITU-T T.800, A.1.2, sentence 4, and A.1.3, sentences 4 and 5)
                pos += 2;
                continue;
            }
            if (marker == 0xFFD9) throw new JpxException("JPX: keine Kacheln");
            // SOC and SOD are delimiting markers without a length, SOC the first marker only (ITU-T T.800, A.4, A.4.1): inside the main header
            // passed over as two bytes, and reported — before a length was read behind them and the image refused (S-A A321;
            // docs/FEHLERGEDAECHTNIS.md, No. 1461)
            if (marker is 0xFF4F or 0xFF93)
            {
                Truncated = true;
                pos += 2;
                continue;
            }
            NotAMarker(marker);
            var length = U16(pos + 2);
            if (length < 2 || pos + 2 + length > end) throw new JpxException("JPX: Markerlänge");
            var s = pos + 4;
            var e = pos + 2 + length;
            if (marker == 0xFF51)
            {
                if (sawSiz)
                {
                    // a second SIZ (ITU-T T.800, A.5.1: one per codestream): passed over, the first one holds, and reported (S-A A148) — before it
                    // replaced the image size, the tiling and the components read so far without a word
                    Truncated = true;
                }
                else
                {
                    ReadSiz(s, e);
                    sawSiz = true;
                    foreach (var (early, es, ee) in beforeSiz)
                    {
                        MainSegment(early, es, ee);
                        if (early != 0xFF50) behindSiz++;
                    }
                }
            }
            else if (!sawSiz)
            {
                beforeSiz.Add((marker, s, e));
                Truncated = true;
            }
            else
            {
                MainSegment(marker, s, e);
                if (marker != 0xFF50) behindSiz++;
            }
            pos = e;
        }
        if (!sawSiz) throw new JpxException("JPX: SIZ fehlt");
        if (Main.Coding is null || Main.Quantization is null) throw new JpxException("JPX: COD/QCD fehlt");
        SetOutput(cbd);
        if (_headerOnly) return;

        // One segment of the main header behind SIZ.
        void MainSegment(int marker, int s, int e)
        {
            CheckLength(marker, s, e);
            if (marker == 0xFF60)
            {
                if (e > s) ppm.Add((U8(s), Data[(s + 1)..e]));
            }
            else if (marker == 0xFF50)
            {
                // CAP stands right behind SIZ, before every other segment of the main header (ITU-T T.800, A.5, A.5.2): one further back is
                // read all the same, and reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1549)
                if (behindSiz > 0) Truncated = true;
                // CAP (ITU-T T.800, A.5.2): extended capabilities, e.g. the block coder of ISO/IEC 15444-15, signalled by the bits otherwise ignored
                if ((Rsiz & 0x4000) != 0)
                {
                    _extendedCapabilities = true;
                    if (_ignoredBits && !_headerOnly) throw new JpxException("JPX: erweiterte Fähigkeiten (CAP) werden nicht unterstützt");
                }
            }
            else if (marker == 0xFF56)
            {
                // PRF (ITU-T T.800, A.5.3): only where Rsiz says the profile is given in PRF (not 0 to 0x0FFE), right behind SIZ and CAP, its last
                // word not 0 (so PRFnum is not 0 to 4095, Table A.55); it does not change decoding — out of these rules passed over as before,
                // and reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1461)
                if ((Rsiz & 0x8000) == 0 && Rsiz <= 0x0FFE || behindSiz > 0 || e - s < 2 || (e - s) % 2 != 0 || U16(e - 2) == 0) Truncated = true;
            }
            else if (marker == 0xFF63)
            {
                // CRG (ITU-T T.800, A.9.1): no effect on decoding, at most one in the main header — a second one is reported, as is one whose
                // length is not 2 + 4 · Csiz (Table A.42)
                if (++crgs > 1 || e - s != 4L * Components.Length) Truncated = true;
            }
            else if (marker == 0xFF78 && JpxPart2.MultipleComponent(Rsiz))
            {
                // CBD: main header only, at most one (ITU-T T.801, A.3.6) — a further one is read as before (the last holds) and reported (S-A A149).
                // It means something only with the multiple component capability in Rsiz: without it the code is passed over as any other the
                // codestream does not know, damaged or not (docs/FEHLERGEDAECHTNIS.md, No. 1550)
                if (++cbds > 1) Truncated = true;
                cbd = JpxPart2.ReadCbd(Data, s, e, out var excess);
                // damaged or reserved values: passed over, and reported (No. 1049; S-A A143); bytes beyond its fields: read, and reported (S-A A321)
                if (cbd is null || excess) Truncated = true;
            }
            else if (marker is 0xFF58 or 0xFF61)
            {
                // PLT and PPT belong in a tile-part header (ITU-T T.800, A.2, Table A.2; A.7.3, A.7.5); in the main header they are passed over as
                // before, and reported (S-A A157)
                Truncated = true;
            }
            else
            {
                // at most one POC in a header (ITU-T T.800, A.6.6): a second one is read all the same and reported — before it went
                // without a word (decided on 23.11.2026: read and report; S-A A155)
                if (marker == 0xFF5F && ++mainPocs > 1) Truncated = true;
                ReadCommon(Main, marker, s, e);
            }
        }

        // PPM: packet headers of all tile-parts, each tile-part preceded by Nppm (4 bytes)
        Queue<(byte[] Headers, int[] Cuts)>? ppmChunks = null;
        if (ppm.Count > 0)
        {
            var ordered = ppm.OrderBy(p => p.Index).ToList();
            var all = ordered.SelectMany(p => p.Data).ToArray();
            // where each PPM segment ends in the joined series: every segment ends with a completed packet header, and the next one goes on
            // with an Nppm or with the packet headers of the same tile-part (ITU-T T.800, A.7.4)
            var ends = new int[ordered.Count];
            for (int k = 0, sum = 0; k < ordered.Count; k++) ends[k] = sum += ordered[k].Data.Length;
            var next = 0;
            ppmChunks = new Queue<(byte[], int[])>();
            var i = 0;
            for (; i + 4 <= all.Length;)
            {
                var stated = (long)all[i] << 24 | (long)all[i + 1] << 16 | (long)all[i + 2] << 8 | all[i + 3];
                var n = (int)Math.Min(all.Length - i - 4, stated);
                // an Nppm beyond the bytes there are (ITU-T T.800, Table A.38), or a segment that ends inside an Nppm: the headers there are,
                // as before, and reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1549)
                if (stated > n) Truncated = true;
                while (next < ends.Length && ends[next] <= i) next++;
                if (next < ends.Length && ends[next] < i + 4) Truncated = true;
                var cuts = new List<int>();
                for (var k = next; k < ends.Length && ends[k] < i + 4 + n; k++)
                    if (ends[k] > i + 4) cuts.Add(ends[k] - i - 4);
                ppmChunks.Enqueue((all[(i + 4)..(i + 4 + n)], [.. cuts]));
                i += 4 + n;
            }
            // bytes left over that make no Nppm
            if (i < all.Length) Truncated = true;
        }

        // Tile-parts
        while (pos + 12 <= end && U16(pos) == 0xFF90)
        {
            var lsot = U16(pos + 2);
            var tile = U16(pos + 4);
            var psot = U32(pos + 6);
            if (lsot != 10 || tile >= Tiles.Length)
            {
                Truncated = true;
                break;
            }
            var data = Tiles[tile] ??= NewTile();
            var first = data.Parts == 0;
            // the tile-parts of a tile in the order of TPsot from 0 (ITU-T T.800, A.4.2): read in the order of the codestream, as before, and
            // reported where TPsot is not the next index or is 255 (Table A.5: 0 to 254); TNsot is the number of tile-parts of the tile or 0
            // (Table A.6), checked below
            if (U8(pos + 10) != data.Parts || U8(pos + 10) == 255) Truncated = true;
            if (U8(pos + 11) != 0) data.StatedParts = U8(pos + 11);
            data.Parts++;
            var partEnd = psot == 0 ? end : (int)Math.Min(end, pos + psot);
            var p = pos + 12;
            var sod = false;
            var partPocs = 0;
            while (p + 2 <= partEnd)
            {
                var marker = U16(p);
                if (marker is >= 0xFF30 and <= 0xFF3F)
                {
                    p += 2;
                    continue;
                }
                if (marker == 0xFF93)
                {
                    p += 2;
                    sod = true;
                    break;
                }
                if (p + 4 > partEnd) break;
                NotAMarker(marker);
                var length = U16(p + 2);
                if (length < 2 || p + 2 + length > partEnd) break;
                var s = p + 4;
                var e = p + 2 + length;
                CheckLength(marker, s, e);
                if (marker == 0xFF61)
                {
                    // with a PPM in the main header no PPT (ITU-T T.800, A.7.5): the PPM holds (JpxTile.ReadPackets) and the PPT is passed over
                    // as before, now reported (S-A A157)
                    if (ppm.Count > 0) Truncated = true;
                    if (e > s) data.Ppt.Add((data.Parts - 1, U8(s), Data[(s + 1)..e]));
                }
                else if (MainHeaderOnly(marker))
                {
                    // SIZ, CAP, TLM, PRF, PLM, PPM, CRG (and CBD of ITU-T T.801) belong in the main header (ITU-T T.800, A.2, Table A.2; A.7.4): in a
                    // tile-part header passed over as before, and reported (S-A A157)
                    Truncated = true;
                }
                else if (first || marker == 0xFF5F)
                {
                    // COD, COC, QCD, QCC, RGN only in the first tile-part; POC in every one, at most one per tile-part header (ITU-T T.800, A.6.6) — a
                    // second one in the same header is read all the same and reported (S-A A155). A tile with POC has one in its first tile-part
                    // header (B.12.3): one only in a later one is read and reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1461)
                    if (marker == 0xFF5F && ++partPocs > 1) Truncated = true;
                    if (marker == 0xFF5F && !first && data.Header.Progressions is null) Truncated = true;
                    var entries = data.Header.Progressions?.Count ?? 0;
                    ReadCommon(data.Header, marker, s, e);
                    // the tile-part each progression order volume is described in: a volume is described before its first packet
                    // (ITU-T T.800, B.12.3; JpxTile.ReadPackets)
                    for (var k = entries; k < (data.Header.Progressions?.Count ?? 0); k++) data.ProgressionParts.Add(data.Parts - 1);
                }
                else if (FirstTilePartOnly(marker))
                {
                    // in a later tile-part of the tile (ITU-T T.800, A.6.1 to A.6.5; ITU-T T.801, A.3.7 to A.3.10: main and first tile-part header
                    // only): passed over as before, now reported (S-A A156)
                    Truncated = true;
                }
                p = e;
            }
            if (!sod)
            {
                Truncated = true;
                break;
            }
            // Without a length (Psot 0) the last tile-part extends up to EOC (ITU-T T.800, A.4.2): the first EOC behind its header — no code of
            // 0xFF90 or more stands inside the packets (A.1.1) —, bytes behind it are no data of the tile-part; before they were read as packet
            // data (docs/FEHLERGEDAECHTNIS.md, No. 1461). Psot 0 belongs to the last tile-part only (A.4.2): an SOT before that EOC begins
            // the next tile-part, which is read as such, and the codestream is reported — before the tile-parts behind it were read as packet
            // data of this one (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1549)
            var bodyEnd = partEnd;
            if (psot == 0 && EndOfLastPart(p, partEnd) is var (stop, nextPart))
            {
                bodyEnd = stop;
                if (nextPart) Truncated = true;
            }
            data.Bodies.Add((p, bodyEnd));
            if (ppmChunks is { Count: > 0 })
            {
                var (headers, cuts) = ppmChunks.Dequeue();
                data.PpmChunks.Add(headers);
                data.PpmCuts.Add(cuts);
            }
            if (psot != 0 && pos + psot > end) Truncated = true;
            pos = partEnd;
            if (psot == 0 && bodyEnd < partEnd) pos = bodyEnd;
            if (pos + 2 <= end && U16(pos) == 0xFFD9)
            {
                sawEoc = true;
                break;
            }
        }
        // the codestream ends with EOC (ITU-T T.800, A.4, A.4.4), and a TNsot other than 0 is the number of tile-parts of its tile (Table A.6):
        // read as far as it goes, as before, and reported where EOC is missing or a tile has fewer tile-parts than TNsot states (data of the
        // tile is missing; S-A A321); more tile-parts than stated are read without a report, because a common encoder states one too few
        // and the image is whole (S-A A322; docs/FEHLERGEDAECHTNIS.md, No. 1461)
        if (!sawEoc || Array.Exists(Tiles, t => t is { StatedParts: > 0 } && t.StatedParts > t.Parts)) Truncated = true;
        // each tile has at least one tile-part (ITU-T T.800, B.11): a tile without one stays empty, as before, and is reported
        if (Array.Exists(Tiles, t => t is null)) Truncated = true;
    }

    /// <summary>
    /// Where the data of a tile-part without a length (Psot 0) ends: at the first EOC or SOT behind its header, whichever comes first — inside
    /// the packets no code of 0xFF90 or more stands (ITU-T T.800, A.1.1) but SOP and EPH, which are neither.
    /// </summary>
    /// <param name="p">Where the data begins (behind SOD).</param>
    /// <param name="end">Where the codestream ends.</param>
    /// <returns>The end and whether an SOT stands there; null where neither comes before <paramref name="end"/>.</returns>
    private (int Stop, bool NextPart)? EndOfLastPart(int p, int end)
    {
        var span = Data.AsSpan(p, end - p);
        for (var i = span.IndexOf((byte)0xFF); i >= 0 && i + 1 < span.Length;)
        {
            if (span[i + 1] == 0xD9) return (p + i, false);
            if (span[i + 1] == 0x90) return (p + i, true);
            var k = span[(i + 1)..].IndexOf((byte)0xFF);
            if (k < 0) break;
            i += 1 + k;
        }
        return null;
    }

    /// <summary>
    /// The lengths ITU-T T.800 gives the marker segments the decoder passes over or joins: a TLM, PLM, PLT, PPM, PPT or COM shorter than its
    /// table allows (Tables A.33, A.35, A.37, A.38, A.39, A.43), or a TLM whose entries do not fill it (Equation A-7, with a size of Ttlm Table
    /// A.34 names), is read as before, and the codestream is reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1549).
    /// </summary>
    private void CheckLength(int marker, int s, int e)
    {
        // the bytes behind the length field: the length of the table less 2
        var body = e - s;
        var broken = marker switch
        {
            0xFF55 => body < 4 || (U8(s + 1) >> 4 & 3) == 3 || (body - 2) % ((U8(s + 1) >> 4 & 3) + ((U8(s + 1) & 0x40) != 0 ? 4 : 2)) != 0,
            0xFF57 or 0xFF58 or 0xFF61 => body < 2,
            0xFF60 => body < 5,
            0xFF64 => body < 3,
            _ => false,
        };
        if (broken) Truncated = true;
    }

    /// <summary>
    /// The marker segments of the main header only (ITU-T T.800, A.2, Table A.2): CAP, SIZ, TLM, PRF, PLM, PPM, CRG, and CBD where Rsiz gives
    /// it a meaning (ITU-T T.801, A.3.6).
    /// </summary>
    private bool MainHeaderOnly(int marker) => marker is 0xFF50 or 0xFF51 or 0xFF55 or 0xFF56 or 0xFF57 or 0xFF60 or 0xFF63
        || marker == 0xFF78 && JpxPart2.MultipleComponent(Rsiz);

    /// <summary>
    /// The marker segments that stand only in the main header and the first tile-part header of a tile: COD, COC, QCD, QCC, RGN (ISO/IEC
    /// 15444-1, A.6.1 to A.6.5) and, where Rsiz gives them a meaning, MCT, MCC, MCO (ITU-T T.801, A.3.7 to A.3.9) and NLT (A.3.10).
    /// </summary>
    private bool FirstTilePartOnly(int marker) => marker switch
    {
        0xFF52 or 0xFF53 or 0xFF5C or 0xFF5D or 0xFF5E => true,
        0xFF74 or 0xFF75 or 0xFF77 => JpxPart2.MultipleComponent(Rsiz),
        0xFF76 => JpxPart2.Extended(Rsiz),
        _ => false,
    };

    /// <summary>
    /// The components the decoder hands out (ITU-T T.801, J.2 and K.1.2): with the multiple component transformation the ones of CBD, which
    /// takes their number and bit depths from SIZ, each with the subsampling the stages of the main header give it (<see cref="JpxPart2.Sampling"/>):
    /// the inputs of a collection share their size (J.2.3), the components of the codestream need not — before every difference in
    /// subsampling refused the codestream, even without a stage (docs/FEHLERGEDAECHTNIS.md, No. 1550); then the bit depth after a
    /// non-linearity of the main header.
    /// </summary>
    private void SetOutput(JpxComponentDepth[]? cbd)
    {
        Reconstructed = Components;
        _hasCbd = cbd is not null;
        if (JpxPart2.MultipleComponent(Rsiz))
        {
            if ((Main.ComponentTransform & 4) != 0) throw new JpxException("JPX: Wavelet-Komponenten-Transformation nicht unterstützt");
            // the array-based transformation without CBD, which ITU-T T.801, K.1.2 asks for with every component transformation: decoded
            // with the components of SIZ, and reported (docs/FEHLERGEDAECHTNIS.md, No. 1049; S-A A146)
            if (cbd is null && (Main.ComponentTransform & 2) != 0) Truncated = true;
            if (cbd is not null)
            {
                var sampling = JpxPart2.Sampling(Main.Part2, [.. Components.Select(c => (c.Dx, c.Dy))], cbd.Length);
                // stages that cannot be read leave decoding to name the fault; with one subsampling for all the components keep it
                if (sampling is null && Components.All(c => c.Dx == Components[0].Dx && c.Dy == Components[0].Dy))
                    sampling = [.. cbd.Select(_ => (Components[0].Dx, Components[0].Dy))];
                if (sampling is null) throw new JpxException("JPX: Komponenten-Transformation mit Unterabtastung");
                Reconstructed = [.. cbd.Select((d, i) => new JpxComponent(d.Bits, d.Signed, sampling[i].Dx, sampling[i].Dy))];
            }
        }
        Output = [.. Reconstructed];
        if (!JpxPart2.Extended(Rsiz)) return;
        var none = new JpxPart2Header();
        for (var c = 0; c < Output.Length; c++)
            if (JpxPart2.NonLinearityOf(none, Main.Part2, c) is { } nlt) Output[c] = Output[c] with { Precision = nlt.Bits, Signed = nlt.Signed };
    }

    /// <summary>
    /// A tile's data; its per-component arrays come with the first COC, QCC or RGN of its header (<see cref="ComponentArrays"/>) — before each
    /// tile got three arrays of Csiz entries at once: 16 384 components in 65 535 tiles took about 25 GB while the header was read (M2, ITU-T T.800 A.5.1,
    /// 23.11.2026).
    /// </summary>
    private static JpxTileData NewTile() => new();

    /// <summary>The per-component arrays of a header, made on first use.</summary>
    private void ComponentArrays(JpxHeaderValues h)
    {
        if (h.ComponentCoding.Length == 0) h.Init(Components.Length);
    }

    /// <summary>Most components times tiles: every tile is set up with all its components (memory and time grow with the product).</summary>
    private const long MaxComponentTiles = 1L << 22;

    /// <summary>The largest component depth of ITU-T T.800, Table A.11 (Ssiz 0x25); 39 to 128 bits are reserved.</summary>
    internal const int MaxDepth = 38;

    /// <summary>Whether the codestream has a CBD segment (ITU-T T.801, A.3.6; main header only).</summary>
    private bool _hasCbd;

    /// <summary>
    /// A code in a header that is no marker — 0xFF followed by 0x01 to 0xFE (ITU-T T.800, A.1): read on as a segment of unknown meaning,
    /// as before, but the codestream counts as damaged (docs/FEHLERGEDAECHTNIS.md, No. 1048; S-A A124).
    /// </summary>
    private void NotAMarker(int code)
    {
        if (code >> 8 != 0xFF || (code & 0xFF) is 0x00 or 0xFF) Truncated = true;
    }

    /// <summary>
    /// Rsiz of a codestream of ITU-T T.800 (most significant bit 0) that Table A.10 names: 0 to 7, the broadcast profiles 0x010w and
    /// 0x020w (main level w up to 11, Table A.49), 0x0306 and 0x0307, the IMF profiles 0x04yw to 0x09yw (sublevel y up to 9, main level w up to
    /// 11, Tables A.53 and A.54) and 0x0FFF; bit 14 announces CAP (A.5.2) beside any of them. Everything else is reserved.
    /// </summary>
    internal static bool KnownRsiz(int rsiz)
    {
        if ((rsiz & 0x8000) != 0) return true;   // ITU-T T.801, Table A.2: its own capability bits
        var v = rsiz & 0x3FFF;
        int family = v >> 8, sub = v >> 4 & 15, main = v & 15;
        return v <= 7 || v == 0x0FFF || v is 0x0306 or 0x0307
            || family is 1 or 2 && sub == 0 && main <= 11
            || family is >= 4 and <= 9 && sub <= 9 && main <= 11;
    }

    private void ReadSiz(int s, int e)
    {
        if (e - s < 36) throw new JpxException("JPX: SIZ zu kurz");
        Rsiz = U16(s);
        if (JpxPart2.Unsupported(Rsiz)) throw new JpxException("JPX: Fähigkeit von ISO/IEC 15444-2 wird nicht unterstützt");
        // a reserved capability value: decoded as a codestream of ITU-T T.800 without restrictions, and reported (No. 1048; S-A A125)
        if (!KnownRsiz(Rsiz)) Truncated = true;
        X1 = U32(s + 2);
        Y1 = U32(s + 6);
        X0 = U32(s + 10);
        Y0 = U32(s + 14);
        TileWidth = U32(s + 18);
        TileHeight = U32(s + 22);
        TileX0 = U32(s + 26);
        TileY0 = U32(s + 30);
        var count = U16(s + 34);
        if (count is < 1 or > MaxComponents || e - s < 36 + 3 * count) throw new JpxException("JPX: Komponenten");
        // Lsiz is 38 + 3 · Csiz (ITU-T T.800, A.5.1, Equation A-1): a longer SIZ is read with the components it names, and reported
        // (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1461)
        if (e - s > 36 + 3 * count) Truncated = true;
        if (X1 <= X0 || Y1 <= Y0 || TileWidth <= 0 || TileHeight <= 0 || TileX0 > X0 || TileY0 > Y0
            || (long)TileX0 + TileWidth <= X0 || (long)TileY0 + TileHeight <= Y0)
            throw new JpxException("JPX: Bildgröße");
        Components = new JpxComponent[count];
        for (var c = 0; c < count; c++)
        {
            var ssiz = U8(s + 36 + 3 * c);
            var dx = U8(s + 37 + 3 * c);
            var dy = U8(s + 38 + 3 * c);
            if (dx == 0 || dy == 0) throw new JpxException("JPX: Unterabtastung");
            // a reserved depth of 39 to 128 bits: decoded as 38 bits throughout — the step sizes of the 9-7 path follow the depth (E-3), so the
            // image comes out as with the depth given, scaled to its range — and reported; before the step sizes took the depth given and
            // the level shift and the range 38 bits, and the image came out wrong without a word (docs/FEHLERGEDAECHTNIS.md, No. 1048; S-A A126)
            var depth = (ssiz & 0x7F) + 1;
            if (depth > MaxDepth)
            {
                depth = MaxDepth;
                Truncated = true;
            }
            Components[c] = new JpxComponent(depth, (ssiz & 0x80) != 0, dx, dy);
        }
        var tilesX = (X1 - TileX0 + TileWidth - 1) / TileWidth;
        var tilesY = (Y1 - TileY0 + TileHeight - 1) / TileHeight;
        // Isot has 16 bits, so there cannot be more tiles
        if (tilesX * tilesY > 65535) throw new JpxException("JPX: zu viele Kacheln");
        // crafted files: all components in every tile (see NewTile) — 16 384 components in 65 535 tiles from a header of about a megabyte
        if (tilesX * tilesY * count > MaxComponentTiles) throw new JpxException("JPX: zu viele Kacheln für so viele Komponenten");
        TilesX = (int)tilesX;
        TilesY = (int)tilesY;
        Tiles = new JpxTileData?[TilesX * TilesY];
        Main.Init(count);
    }

    private void ReadCommon(JpxHeaderValues h, int marker, int s, int e)
    {
        var wideIndex = Components.Length >= 257;
        int Index(ref int p)
        {
            var c = wideIndex ? U16(p) : U8(p);
            p += wideIndex ? 2 : 1;
            return c;
        }

        switch (marker)
        {
            case 0xFF52:   // COD
            {
                // too short (Equation A-2: at least 10 bytes after the length): passed over as before, and reported (No. 1048; S-A A127)
                if (e - s < 10)
                {
                    Truncated = true;
                    return;
                }
                var scod = U8(s);
                // ITU-T T.801, Table A.5: offsets of the code-block anchor and the block coder extensions (SXcod) are not implemented
                if (JpxPart2.Extended(Rsiz) && (scod & 0x38) != 0) throw new JpxException("JPX: Codierstil von ISO/IEC 15444-2 wird nicht unterstützt");
                Ignorable(scod & (JpxPart2.Extended(Rsiz) ? 0xC0 : 0xF8));
                // a COD without all its precinct sizes is passed over, as one too short (ReadCoding)
                if (ReadCoding(scod, s + 5, e) is not { } coding) return;
                // one COD per header (ITU-T T.800, A.6.1): a second one is read as before (the last holds) and reported (S-A A149)
                if (h.HasCod) Truncated = true;
                h.HasCod = true;
                h.Scod = scod;
                // the reserved values of ITU-T T.800, Table A.16 (5 to 255) are read like CPRL (JpxTile.Packets; S-A A129), zero layers like one (Table A.14 allows 1 to
                // 65 535; S-A A128): both as before, now reported (No. 1048)
                h.Order = U8(s + 1);
                if (h.Order > 4) Truncated = true;
                h.Layers = U16(s + 2);
                if (h.Layers == 0)
                {
                    h.Layers = 1;
                    Truncated = true;
                }
                // ITU-T T.800: any value means RCT/ICT; with the multiple component capability of ITU-T T.801 bit 0 alone does, bit 1
                // is the array-based and bit 2 the wavelet-based transformation (Table A.8)
                h.ComponentTransform = U8(s + 4);
                h.MultipleComponentTransform = JpxPart2.MultipleComponent(Rsiz) ? (h.ComponentTransform & 1) != 0 : h.ComponentTransform != 0;
                // the component transformation joins components 0, 1 and 2 (ITU-T T.800, G.2, G.3; Table A.17): with fewer components it is
                // not applied, as before, and the codestream is reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1549)
                if (h.MultipleComponentTransform && Components.Length < 3) Truncated = true;
                // reserved: 2 to 255 in ITU-T T.800 (Table A.17, read like 1), and with the multiple component capability everything but
                // 0, 1, 2, 4 and 6 (ITU-T T.801, Table A.8; S-A A130)
                if (JpxPart2.MultipleComponent(Rsiz) ? h.ComponentTransform is not (0 or 1 or 2 or 4 or 6) : h.ComponentTransform > 1) Truncated = true;
                // the array-based transformation in a tile without CBD (ITU-T T.801, K.1.2; CBD stands in the main header only) (No. 1049; S-A A146)
                if (!ReferenceEquals(h, Main) && JpxPart2.MultipleComponent(Rsiz) && (h.ComponentTransform & 2) != 0 && !_hasCbd) Truncated = true;
                h.Coding = coding;
                return;
            }
            // ITU-T T.801: only with the capability in Rsiz; in a codestream of ITU-T T.800 these codes mean nothing
            case 0xFF74 when JpxPart2.MultipleComponent(Rsiz):   // MCT
                JpxPart2.ReadMct(h.Part2, Data, s, e);
                if (h.Part2.Damaged) Truncated = true;   // too short for its fields (ITU-T T.801, A.3.7): passed over and reported (S-A A158)
                return;
            case 0xFF75 when JpxPart2.MultipleComponent(Rsiz):   // MCC
                JpxPart2.ReadMcc(h.Part2, Data, s, e);
                if (h.Part2.Damaged) Truncated = true;   // too short for its fields (ITU-T T.801, A.3.8): passed over and reported (S-A A158)
                return;
            case 0xFF77 when JpxPart2.MultipleComponent(Rsiz):   // MCO
                // at most one per header (ITU-T T.801, A.3.9): a further one is read as before (the last holds) and reported (S-A A149)
                if (h.Part2.Order is not null) Truncated = true;
                JpxPart2.ReadMco(h.Part2, Data, s, e);
                if (h.Part2.Damaged) Truncated = true;
                return;
            case 0xFF76 when JpxPart2.Extended(Rsiz):            // NLT
                JpxPart2.ReadNlt(h.Part2, Data, s, e);
                // an NLT where Rsiz does not announce the non-linearity (bit 9, ITU-T T.801, K.1): applied as before, and reported (No. 1049; S-A A139)
                if (!JpxPart2.NonLinear(Rsiz)) Truncated = true;
                if (h.Part2.Damaged) Truncated = true;
                return;
            case 0xFF53:   // COC
            {
                var p = s;
                // too short (Equation A-3), or a component that is not there: passed over as before, and reported (No. 1048; S-A A127)
                if (e - p < (wideIndex ? 2 : 1) + 6)
                {
                    Truncated = true;
                    return;
                }
                var c = Index(ref p);
                ComponentArrays(h);
                if (c >= h.ComponentCoding.Length)
                {
                    Truncated = true;
                    return;
                }
                var scoc = U8(p);
                // ITU-T T.800, Table A.23 defines Scoc 0 and 1 (the precincts); every other value is reserved, and unlike Scod (Table A.13) no sentence lets
                // a decoder ignore those bits: read by bit 0 alone, as before, and reported (docs/FEHLERGEDAECHTNIS.md, No. 1062; S-A A151)
                if ((scoc & 0xFE) != 0) Truncated = true;
                // no more than one COC per component in a header (ITU-T T.800, A.6.2): a second one is read as before
                // (it replaces the first) and reported (S-A A149)
                if (h.ComponentCoding[c] is not null) Truncated = true;
                if (ReadCoding(scoc, p + 1, e) is { } componentCoding) h.ComponentCoding[c] = componentCoding;
                return;
            }
            case 0xFF5C:   // QCD
                // one QCD per header (ITU-T T.800, A.6.4): a second one is read as before (the last holds) and reported (S-A A149)
                if (h.Quantization is not null) Truncated = true;
                if (ReadQuantization(s, e) is { } quantization) h.Quantization = quantization;
                return;
            case 0xFF5D:   // QCC
            {
                var p = s;
                // too short (Equation A-5), or a component that is not there: passed over as before, and reported (No. 1048; S-A A127)
                if (e - p < (wideIndex ? 3 : 2))
                {
                    Truncated = true;
                    return;
                }
                var c = Index(ref p);
                ComponentArrays(h);
                // no more than one QCC per component in a header (ITU-T T.800, A.6.5): a second one is read as before
                // (it replaces the first) and reported (S-A A149)
                if (c < h.ComponentQuantization.Length)
                {
                    if (h.ComponentQuantization[c] is not null) Truncated = true;
                    if (ReadQuantization(p, e) is { } componentQuantization) h.ComponentQuantization[c] = componentQuantization;
                }
                else Truncated = true;
                return;
            }
            case 0xFF5E:   // RGN
            {
                var p = s;
                // too short, a component that is not there, or a reserved style Srgn (ITU-T T.800, Table A.25: only 0): passed over as before, and
                // reported (No. 1048; S-A A127)
                if (e - p < (wideIndex ? 4 : 3))
                {
                    Truncated = true;
                    return;
                }
                // Lrgn is 5 or 6 (ITU-T T.800, Table A.24): bytes beyond Srgn and SPrgn are passed over, and reported (S-A A321;
                // docs/FEHLERGEDAECHTNIS.md, No. 1549)
                if (e - p > (wideIndex ? 4 : 3)) Truncated = true;
                var c = Index(ref p);
                ComponentArrays(h);
                // at most one RGN per component in a header (ITU-T T.800, A.6.3): a second one is read as before (it replaces the first) and reported (S-A A149)
                if (c < h.RoiShift.Length && U8(p) == 0)
                {
                    if (h.RoiShift[c] is not null) Truncated = true;
                    h.RoiShift[c] = U8(p + 1);
                }
                else Truncated = true;
                return;
            }
            case 0xFF5F:   // POC
            {
                var p = s;
                var entry = wideIndex ? 9 : 7;
                h.Progressions ??= [];
                while (e - p >= entry && h.Progressions.Count < MaxProgressions)
                {
                    var rs = U8(p++);
                    var cs = Index(ref p);
                    var lye = U16(p);
                    p += 2;
                    var re = U8(p++);
                    var ce = Index(ref p);
                    var order = U8(p++);
                    // CEpoc 0 is interpreted as 256 (ITU-T T.800, Table A.32), with 8-bit and with 16-bit indices alike: the table names 0 among the
                    // values of both sizes and gives the one interpretation for both (S-A A133; docs/FEHLERGEDAECHTNIS.md, No. 1549)
                    if (ce == 0) ce = 256;
                    // a reserved progression order (5 to 255): read like CPRL, as in COD, and reported (No. 1048; S-A A129)
                    if (order > 4) Truncated = true;
                    h.Progressions.Add(new JpxProgression(rs, cs, lye, re, ce, order));
                }
                // entries beyond the limit are left out: the image is incomplete, and says so — before they went without a word (M2, ITU-T T.800
                // B.12.2, 23.11.2026); bytes left over that make no whole entry (Equation A-6) count the same
                if (e - p > 0) Truncated = true;
                // a POC without any progression (ITU-T T.800, A.6.6: at least one entry) describes no packet: read as without it — the
                // order of COD, or of the main header — and reported; before no packet of the tile was read, without a word (S-A A321;
                // docs/FEHLERGEDAECHTNIS.md, No. 1461)
                if (h.Progressions.Count == 0)
                {
                    h.Progressions = null;
                    Truncated = true;
                }
                return;
            }
        }
    }

    /// <summary>
    /// The most progression order changes one header keeps: what one POC segment can hold — Lpoc has 16 bits, so at most (65 535 − 2) / 7 = 9 361
    /// entries (with 16-bit component indices (65 535 − 2) / 9 = 7 281), and ITU-T T.800, A.6.6 allows one POC segment per header. Before the limit was
    /// 1 024 and a longer segment was cut (docs/FEHLERGEDAECHTNIS.md, No. 1053). The packet loop counts every entry it looks at
    /// (<see cref="JpxTile.Packets"/>), so the work stays bounded however many there are.
    /// </summary>
    internal const int MaxProgressions = (65535 - 2) / 7;

    /// <summary>
    /// SPcod or SPcoc (ITU-T T.800, Tables A.15 and A.23). The length of COD and COC follows from their fields (Equations A-2, A-3): a segment
    /// without all the precinct sizes its style announces gives null — it is passed over like one too short for its fixed fields (S-A A127) —,
    /// bytes beyond the fields are passed over; either way the codestream is reported. Before the first refused the image and the second went
    /// without a word (docs/FEHLERGEDAECHTNIS.md, No. 1549).
    /// </summary>
    /// <param name="style">Scod or Scoc: bit 0 announces the precinct sizes.</param>
    /// <param name="p">Where SPcod or SPcoc begins.</param>
    /// <param name="e">Where the segment ends.</param>
    /// <returns>The coding, or null where the segment is passed over.</returns>
    /// <exception cref="JpxException">A value outside the range of Table A.15 the decoder cannot work with.</exception>
    private JpxCoding? ReadCoding(int style, int p, int e)
    {
        if (e - p < 5)
        {
            Truncated = true;
            return null;
        }
        var coding = new JpxCoding
        {
            Levels = U8(p),
            BlockWidth = U8(p + 1) + 2,
            BlockHeight = U8(p + 2) + 2,
            Style = U8(p + 3),
            Reversible = U8(p + 4) == 1,
        };
        // a reserved wavelet (ITU-T T.800, Table A.20: 2 to 255; ITU-T T.801 gives them to ATK, a capability that is refused with its Rsiz bit): read
        // as the 9-7 filter as before, and reported (No. 1048; S-A A131)
        if (U8(p + 4) > 1) Truncated = true;
        Ignorable(coding.Style & 0xC0);
        if (coding.Levels > 32 || coding.BlockWidth > 10 || coding.BlockHeight > 10 || coding.BlockWidth + coding.BlockHeight > 12)
            throw new JpxException("JPX: Codierung");
        var count = (style & 1) != 0 ? coding.Levels + 1 : 0;
        if (e - p - 5 < count)
        {
            Truncated = true;
            return null;
        }
        if (e - p - 5 > count) Truncated = true;
        if (count > 0) coding.Precincts = Data[(p + 5)..(p + 5 + count)];
        return coding;
    }

    /// <summary>
    /// Bits a decoder may ignore unless extended capabilities are signalled (ITU-T T.800, Tables A.13 and A.19): with them, their meaning
    /// is unknown to the decoder — refused rather than decoded wrongly (docs/FEHLERGEDAECHTNIS.md, No. 967).
    /// </summary>
    private void Ignorable(int bits)
    {
        if (bits == 0) return;
        if (_extendedCapabilities && !_headerOnly) throw new JpxException("JPX: erweiterte Fähigkeiten (CAP) werden nicht unterstützt");
        _ignoredBits = true;
    }

    /// <summary>
    /// Sqcd and SPqcd, or Sqcc and SPqcc (ITU-T T.800, Tables A.28 to A.30). A segment without one step size — Sqcd alone, or one byte of a
    /// pair (Equations A-4, A-5) — gives null and is passed over like the other segments too short for their fields (S-A A127); a byte left
    /// over from the pairs, or more than the one pair of derived quantization, is passed over; either way the codestream is reported. Before the
    /// first refused the image where a pair was missing and the second went without a word (docs/FEHLERGEDAECHTNIS.md, No. 1549).
    /// </summary>
    /// <param name="s">Where Sqcd or Sqcc stands.</param>
    /// <param name="e">Where the segment ends.</param>
    /// <returns>The quantization, or null where the segment is passed over.</returns>
    private JpxQuantization? ReadQuantization(int s, int e)
    {
        if (e - s < 2)
        {
            Truncated = true;
            return null;
        }
        var sq = U8(s);
        var q = new JpxQuantization { Style = sq & 0x1F, GuardBits = sq >> 5 };
        // a reserved style (ITU-T T.800, Table A.28: 3 to 31; ITU-T T.801, Table A.12 names 9 and 10 for trellis coded quantization, which a decoder
        // may pass over): read like 2 as before, and reported (No. 1048; S-A A132)
        if (q.Style > 2 && !(JpxPart2.Extended(Rsiz) && q.Style is 9 or 10)) Truncated = true;
        var p = s + 1;
        if (q.Style == 0)
        {
            var n = e - p;
            q.Exponents = new int[n];
            q.Mantissas = new int[n];
            for (var i = 0; i < n; i++) q.Exponents[i] = U8(p + i) >> 3;
        }
        else
        {
            var n = (e - p) / 2;
            if (n == 0)
            {
                Truncated = true;
                return null;
            }
            if ((e - p) % 2 != 0 || q.Style == 1 && n > 1) Truncated = true;
            q.Exponents = new int[n];
            q.Mantissas = new int[n];
            for (var i = 0; i < n; i++)
            {
                var v = U16(p + 2 * i);
                q.Exponents[i] = v >> 11;
                q.Mantissas[i] = v & 0x7FF;
            }
        }
        return q;
    }
}
