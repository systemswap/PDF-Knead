using System.Buffers.Binary;
using PdfKnead.Core.Pdf.Graphics.Icc;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Core.Pdf.Filters.Jpx;

/// <summary>Colour space of the decoded channels, from the Colour Specification boxes of the JP2/JPX wrapper.</summary>
internal enum JpxColor
{
    /// <summary>Not specified, or nothing supported (raw codestream): determined by the number of channels (ISO 32000-2, 7.4.9).</summary>
    Unknown,
    Gray,
    Rgb,
    Cmyk,

    /// <summary>
    /// An ICC profile (<see cref="JpxImage.IccProfile"/>): embedded, or built from the definition of an enumerated colour space that has no
    /// PDF equivalent (ROMM-RGB).
    /// </summary>
    Icc,

    /// <summary>
    /// CIELab (ITU-T T.801, Table M.25, value 14): the channels already in the encoding of a PDF /Lab colour space with the range
    /// <see cref="JpxImage.LabRange"/> — L* 0…100 as 0…255, a* and b* over their range — under <see cref="JpxImage.WhitePoint"/>.
    /// </summary>
    Lab,
}

/// <summary>Decoded image: colour channels interleaved at 8 bits, opacity separate.</summary>
internal sealed class JpxImage
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int Channels { get; init; }
    public required byte[] Samples { get; init; }
    public byte[]? Alpha { get; init; }

    /// <summary>The colours are already multiplied by the opacity (channel type 2).</summary>
    public bool PremultipliedAlpha { get; init; }

    public JpxColor Color { get; init; }
    public byte[]? IccProfile { get; init; }

    /// <summary>
    /// The colour channels once more at 16 bits (big-endian, laid out as a PDF image of 16 bits per component) where the image is in the wide
    /// working space (<see cref="JpxParameterized.WideProfile"/>): its 8-bit steps are coarser than those of sRGB, and drawn from 8 bits the
    /// ITU-T T.803 files 2 and 3 came out up to 7 steps from their reference (Table G.1 allows 4); the display draws from these
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1092). Null otherwise.
    /// </summary>
    public byte[]? Fine { get; init; }

    /// <summary>The white point of <see cref="JpxColor.Lab"/> (CIE XYZ, Y = 1); D50 unless the parameters name another illuminant.</summary>
    public double[] WhitePoint { get; init; } = [0.96422, 1, 0.82521];

    /// <summary>
    /// The range of a* and b* of <see cref="JpxColor.Lab"/> (a* min, max, b* min, max), as /Range of the PDF colour space: −128 to 127, wider
    /// where the ranges and offsets of the channels reach beyond (<see cref="JpxLab"/>).
    /// </summary>
    public double[] LabRange { get; init; } = [-128, 127, -128, 127];

    /// <summary>The codestream is incomplete or damaged; what could be decoded is shown.</summary>
    public bool Truncated { get; init; }

    /// <summary>The bit depth of the components the decoder hands out where all have the same, otherwise 0.</summary>
    public int Depth { get; init; }

    /// <summary>Number of resolution levels by which the image was decoded smaller (width and height halved per level).</summary>
    public int Reduced { get; init; }

    /// <summary>Features the Reader Requirements box asks for to display the image that the decoder lacks (<see cref="JpxRequirements.Missing"/>);
    /// empty without such a box or when nothing is missing.</summary>
    public int[] MissingFeatures { get; init; } = [];

    /// <summary>
    /// The colour space of the channels as a PDF object, for drawing and for writing them into a new image: /ICCBased with the profile,
    /// /Lab with the white point; null for the others, which follow the number of channels (grey, RGB, CMYK).
    /// </summary>
    public PdfObject? SpaceObject()
    {
        switch (Color)
        {
            case JpxColor.Icc when IccProfile is { } icc:
                var stream = new PdfDictionary();
                stream.Set(PdfName.Get("N"), PdfInteger.Of(Channels));
                return new PdfArray([PdfName.Get("ICCBased"), new PdfStream(stream, icc)]);
            case JpxColor.Lab:
                var lab = new PdfDictionary();
                lab.Set(PdfName.Get("WhitePoint"), new PdfArray([.. WhitePoint.Select(v => (PdfObject)new PdfReal(v))]));
                lab.Set(PdfName.Get("Range"), new PdfArray([.. LabRange.Select(v => (PdfObject)PdfInteger.Of((int)v))]));
                return new PdfArray([PdfName.Get("Lab"), lab]);
            default:
                return null;
        }
    }

    /// <summary>
    /// The image for a PDF page: where no colour fits its colour channels — not the /ColorSpace (<paramref name="declaredComponents"/>), not
    /// a colour specification of the data, not 1, 3 or 4 channels (ISO 32000-2, 7.4.9 names grey, RGB and CMYK only for those) — the first
    /// channel as grey (two channels) or the first four as CMYK (five and more), the rest passed over (S-A A115); otherwise the image itself. Before all
    /// channels went through RGB, and the image came out in stripes (docs/FEHLERGEDAECHTNIS.md, No. 996).
    /// </summary>
    /// <param name="declaredComponents">The number of components of the image's /ColorSpace; null without one.</param>
    internal JpxImage Fitted(int? declaredComponents)
    {
        if (Channels is not (2 or > 4) || declaredComponents == Channels || Color != JpxColor.Unknown) return this;
        var k = Channels == 2 ? 1 : 4;
        var count = Samples.Length / Channels;
        var samples = new byte[(long)count * k];
        for (long i = 0, s = 0, d = 0; i < count; i++, s += Channels, d += k)
            Array.Copy(Samples, s, samples, d, k);
        return new JpxImage
        {
            Width = Width, Height = Height, Channels = k, Samples = samples, Alpha = Alpha, PremultipliedAlpha = PremultipliedAlpha,
            Color = Color, IccProfile = IccProfile, WhitePoint = WhitePoint, LabRange = LabRange, Truncated = Truncated, Reduced = Reduced,
        };
    }
}

/// <summary>
/// JPEG 2000 (JPXDecode, ISO 32000-2, 7.4.9; ITU-T T.800): raw codestream (J2K) or JP2 wrapper. Large images are
/// decoded at a reduced resolution level until they are below <c>maxPixels</c>; the finer levels are then not
/// decoded at all. Damaged data: what could be read, and <see cref="JpxImage.Truncated"/>.
/// </summary>
internal static class JpxDecoder
{
    /// <summary>Maximum width and height each, and maximum area (as in <see cref="Graphics.PdfImageDecoder"/>).</summary>
    private const int MaxSide = 1 << 20;
    private const long MaxArea = 4_000_000_000;

    /// <summary>Maximum number of colour channels (DeviceN allows up to 32 colourants).</summary>
    private const int MaxChannels = 32;

    /// <summary>Decodes a JPEG 2000 image.</summary>
    /// <param name="data">Codestream or JP2 file.</param>
    /// <param name="maxPixels">Area limit; the image is reduced by resolution levels until it fits.</param>
    /// <param name="applyPalette">Apply a pclr palette; false if the PDF page supplies the palette itself (/Indexed).</param>
    /// <param name="ownColour">
    /// Given the number of colour channels, whether the colour specifications of the data count; false where the image dictionary has a
    /// /ColorSpace that fits them — then that one determines the samples and the specifications are ignored (ISO 32000-2, 7.4.9): stretched
    /// to 8 bits as they are. Null: always.
    /// </param>
    /// <param name="indexDecode">With <paramref name="applyPalette"/> false (/Indexed of the page): the /Decode array of the image, which maps
    /// the raw indices (ISO 32000-2, 7.4.9 with 8.9.5.2); null for none.</param>
    /// <param name="smaskInData">/SMaskInData of the image dictionary (1: opacity, 2: premultiplied opacity in the data; 0: none) — for data
    /// without a channel definition (<see cref="OpacityLast"/>).</param>
    /// <param name="declaredComponents">The number of components of the image's /ColorSpace; null without one.</param>
    /// <returns>The image.</returns>
    /// <exception cref="JpxException">The data contains no usable codestream, or the image is too large.</exception>
    public static JpxImage Decode(byte[] data, long maxPixels, bool applyPalette = true, Func<int, bool>? ownColour = null, double[]? indexDecode = null,
        int smaskInData = 0, int? declaredComponents = null)
    {
        var p = DecodePlanes(data, maxPixels, indices: !applyPalette);
        var (view, shown, planeX0, planeY0) = Displayed(p);
        p = shown;
        return Assemble(view, p.Boxes, p.Planes, p.PlaneWidth, p.PlaneHeight, planeX0, planeY0, p.Width, p.Height, p.Reduce,
            applyPalette, ownColour, p.Truncated, p.Budget, indexDecode, p, smaskInData, declaredComponents);
    }

    /// <summary>
    /// The greatest common divisor M of the subsampling factors of all decoded components (ITU-T T.800, Equation I-1): where every
    /// component is subsampled by a common factor, the image is shown at the size Equation I-2 gives, ⌈Xsiz/M⌉ − ⌈XOsiz/M⌉ by
    /// ⌈Ysiz/M⌉ − ⌈YOsiz/M⌉ (I.5.3.1.1) — before at the size of the image area on the reference grid, M times as wide and high, every sample
    /// repeated (docs/FEHLERGEDAECHTNIS.md, No. 1054).
    /// </summary>
    internal static int CommonSubsampling(JpxCodestream cs)
    {
        var m = 0;
        foreach (var c in cs.Output) m = Gcd(Gcd(m, c.Dx), c.Dy);
        return Math.Max(1, m);

        static int Gcd(int a, int b)
        {
            while (b != 0) (a, b) = (b, a % b);
            return a;
        }
    }

    /// <summary>
    /// The codestream, the planes and their positions as the assembly sees them: on the grid of the shown image (divided by
    /// <see cref="CommonSubsampling"/>), and moved towards the origin so that the assembly, which counts in 32 bits, reaches every pixel — the
    /// reference grid reaches 2^32 − 1 (docs/FEHLERGEDAECHTNIS.md, No. 1051). Every sample keeps its place: see <see cref="Along"/>.
    /// </summary>
    private static (JpxCodestream View, JpxPlanes Planes, int[] PlaneX0, int[] PlaneY0) Displayed(JpxPlanes p)
    {
        var cs = p.Codestream;
        var m = CommonSubsampling(cs);
        var view = cs.Moved(0, 0);
        (view.X0, view.X1, view.Y0, view.Y1) = (JpxTile.CeilDiv(cs.X0, m), JpxTile.CeilDiv(cs.X1, m), JpxTile.CeilDiv(cs.Y0, m), JpxTile.CeilDiv(cs.Y1, m));
        var output = cs.Output.Select(c => c with { Dx = c.Dx / m, Dy = c.Dy / m }).ToArray();
        var empty = Enumerable.Range(0, output.Length).Select(c => p.PlaneWidth[c] == 0 || p.PlaneHeight[c] == 0).ToArray();
        var x = Along(view.X0, p.Width, [.. output.Select(c => c.Dx)], p.PlaneX0, p.PlaneWidth, empty, p.Reduce, p.Budget);
        var y = Along(view.Y0, p.Height, [.. output.Select(c => c.Dy)], p.PlaneY0, p.PlaneHeight, empty, p.Reduce, p.Budget);
        view = view.Moved(x.Shift, y.Shift);
        view.Output = [.. output.Select((c, i) => c with { Dx = x.Factor[i], Dy = y.Factor[i] })];
        if (!x.Map.Any(map => map is not null) && !y.Map.Any(map => map is not null)) return (view, p, x.Start, y.Start);

        // components resampled onto a finer step of the grid (Along): the same sample at every pixel, from a plane of its own
        var planes = (ushort[][])p.Planes.Clone();
        var planeW = (int[])p.PlaneWidth.Clone();
        var planeH = (int[])p.PlaneHeight.Clone();
        var raw = p.Raw.Length == planes.Length ? (int[]?[])p.Raw.Clone() : p.Raw;
        var numbers = p.Numbers.Length == planes.Length ? (float[]?[])p.Numbers.Clone() : p.Numbers;
        for (var c = 0; c < planes.Length; c++)
        {
            int[]? cols = x.Map[c], rows = y.Map[c];
            if (cols is null && rows is null) continue;
            int w = cols?.Length ?? planeW[c], h = rows?.Length ?? planeH[c];
            var size = (long)w * h;
            var withRaw = raw.Length == planes.Length && raw[c] is not null;
            var withNumbers = numbers.Length == planes.Length && numbers[c] is not null;
            var bytes = 2 + (withRaw ? 4 : 0) + (withNumbers ? 4 : 0);
            if (size > Array.MaxLength) throw new JpxException("JPX: Bild zu groß");
            p.Budget.Reserve(size * bytes);
            var source = planes[c];
            var target = new ushort[size];
            var sourceRaw = withRaw ? raw[c]! : null;
            var targetRaw = withRaw ? new int[size] : null;
            var sourceNumbers = withNumbers ? numbers[c]! : null;
            var targetNumbers = withNumbers ? new float[size] : null;
            for (var r = 0; r < h; r++)
            {
                long from = (long)(rows?[r] ?? r) * planeW[c], to = (long)r * w;
                for (var k = 0; k < w; k++)
                {
                    var at = from + (cols?[k] ?? k);
                    target[to + k] = source[at];
                    if (targetRaw is not null) targetRaw[to + k] = sourceRaw![at];
                    if (targetNumbers is not null) targetNumbers[to + k] = sourceNumbers![at];
                }
            }
            p.Budget.Release(source.LongLength * bytes);
            (planes[c], planeW[c], planeH[c]) = (target, w, h);
            if (withRaw) raw[c] = targetRaw;
            if (withNumbers) numbers[c] = targetNumbers;
        }
        return (view, p with { Planes = planes, PlaneWidth = planeW, PlaneHeight = planeH, Raw = raw, Numbers = numbers }, x.Start, y.Start);
    }

    /// <summary>The longest period, on the grid of the reduced image, by which <see cref="Along"/> moves the image towards the origin.</summary>
    private const long MaxPeriod = 1L << 30;

    /// <summary>What <see cref="Along"/> gives the assembly for one direction.</summary>
    /// <param name="Shift">How far the image moves towards the origin, on the grid of the shown image at full resolution.</param>
    /// <param name="Start">The first sample of each plane, counted as the assembly counts it (plane position in samples of <paramref name="Factor"/>).</param>
    /// <param name="Factor">The step of each component on the grid as the assembly sees it: its subsampling factor, or a divisor of it where
    /// the plane is resampled.</param>
    /// <param name="Map">For a resampled plane, the sample of the decoded plane each new sample repeats; null where the plane stays.</param>
    private readonly record struct AxisView(long Shift, int[] Start, int[] Factor, int[]?[] Map);

    /// <summary>
    /// One direction of <see cref="Displayed"/>. The assembly takes, for pixel x of the reduced image, the sample ⌊(x0 + x) / f⌋ − start of a
    /// component with factor f, in 32 bits; the reference grid reaches 2^32 − 1. Moving the image by a multiple D of f towards the origin keeps
    /// that sample; D is chosen as a multiple of the least common multiple L of the factors, as long as L stays within
    /// <see cref="MaxPeriod"/> — then x0 ends below L. Factors that would carry L beyond it (with four or more components their least common
    /// multiple reaches 255 · 254 · 253 · 251, far above 2^31) are left out of L, and where the image has to move all the same, each such
    /// component is resampled onto the step g = gcd(f, L), which divides D: every block of g pixels lies inside one block of f, so the new
    /// plane repeats the very sample the assembly would have taken at each pixel. Before such codestreams were refused as soon as a coordinate
    /// exceeded 2^31 − 1, although ITU-T T.800 Table A.9 allows the factors 1 to 255 with coordinates up to 2^32 − 1 (docs/FEHLERGEDAECHTNIS.md,
    /// No. 1060). The new planes are at most as long as the shown image in that direction (one more sample); they and the tables of which
    /// sample each repeats count against the memory budget, and components with the same factor share one table.
    /// </summary>
    /// <param name="origin">XOsiz (or YOsiz) on the grid of the shown image.</param>
    /// <param name="size">Width (or height) of the shown image at the reduced resolution.</param>
    /// <param name="factors">The subsampling factor of each component on the grid of the shown image.</param>
    /// <param name="planeStart">The first sample of each decoded plane, ⌈⌈origin / f⌉ / 2^reduce⌉.</param>
    /// <param name="planeSize">The number of samples of each decoded plane in this direction.</param>
    /// <param name="empty">Components without samples: nothing to resample.</param>
    /// <param name="reduce">The number of resolution levels left out.</param>
    /// <param name="budget">The memory budget of the image.</param>
    private static AxisView Along(long origin, int size, int[] factors, long[] planeStart, int[] planeSize, bool[] empty, int reduce, JpxDecodeState budget)
    {
        var n = factors.Length;
        var first = JpxTile.CeilDiv(origin, 1L << reduce);   // x0 of the assembly before moving
        long lcm = 1;
        var inPeriod = new bool[n];
        for (var c = 0; c < n; c++)
        {
            var next = lcm / Gcd(lcm, factors[c]) * factors[c];   // at most 2^30 · 255
            if (next > MaxPeriod && !empty[c]) continue;
            if (next <= MaxPeriod) lcm = next;
            inPeriod[c] = true;
        }
        var all = inPeriod.All(k => k);
        // with every factor in the period the image always moves (as before); otherwise only where the assembly would not reach it
        var moved = all || first + Math.Max(1, size) > int.MaxValue ? (origin >> reduce) / lcm * lcm : 0;
        var x0 = first - moved;   // at most lcm, so x0 + size stays far below 2^31
        if (x0 + Math.Max(1, size) > int.MaxValue) throw new JpxException("JPX: Koordinate zu groß");
        var start = new int[n];
        var factor = new int[n];
        var map = new int[]?[n];
        var shared = new Dictionary<(int Factor, long Start, int Size), int[]>();
        for (var c = 0; c < n; c++)
        {
            if (empty[c])
            {
                (start[c], factor[c]) = (0, factors[c]);
                continue;
            }
            if (inPeriod[c] || moved == 0)
            {
                (start[c], factor[c]) = ((int)(planeStart[c] - moved / factors[c]), factors[c]);
                continue;
            }
            var g = (int)Gcd(lcm, factors[c]);
            var s = x0 / g;
            if (!shared.TryGetValue((factors[c], planeStart[c], planeSize[c]), out var samples))
            {
                var count = (x0 + Math.Max(1, size) - 1) / g - s + 1;   // at most size + 1
                budget.Reserve(count * 4);
                samples = new int[count];
                for (var j = 0; j < count; j++)
                    samples[j] = (int)Math.Clamp(((s + j) * g + moved) / factors[c] - planeStart[c], 0, planeSize[c] - 1);
                shared[(factors[c], planeStart[c], planeSize[c])] = samples;
            }
            (start[c], factor[c], map[c]) = ((int)s, g, samples);
        }
        return new AxisView(moved << reduce, start, factor, map);

        static long Gcd(long a, long b)
        {
            while (b != 0) (a, b) = (b, a % b);
            return a;
        }
    }

    /// <summary>
    /// Whether, in data without a channel definition (a bare codestream cannot carry one), the last of <paramref name="channels"/> channels
    /// is the opacity channel /SMaskInData announces: where the colour that applies fits all channels but the last and not all of them —
    /// /ColorSpace where present, otherwise the colour specification of the data, otherwise grey, RGB or CMYK by 1, 3 or 4 channels
    /// (ISO 32000-2, 7.4.9). Without a channel definition every channel is an ordinary one, and a /ColorSpace must have as many components
    /// as there are (7.4.9): the file does not conform, and the image dictionary says what the extra channel is (S-A A114). Before it was a colour,
    /// and an image of grey and opacity came out in stripes (docs/FEHLERGEDAECHTNIS.md, No. 996).
    /// </summary>
    /// <param name="channels">The number of channels.</param>
    /// <param name="declaredComponents">The number of components of the image's /ColorSpace; null without one.</param>
    /// <param name="specs">The colour specifications of the data, best first (none for a bare codestream).</param>
    internal static bool OpacityLast(int channels, int? declaredComponents, IReadOnlyList<JpxColourSpec> specs)
    {
        if (channels < 2 || declaredComponents == channels) return false;
        if (declaredComponents == channels - 1) return true;
        // a /ColorSpace that fits neither is ignored when drawing (PdfImageDecoder.JpxSpace): the data decide, as without one
        if (Choose(specs, channels).Color != JpxColor.Unknown) return false;
        if (Choose(specs, channels - 1).Color != JpxColor.Unknown) return true;
        return channels is not (1 or 3 or 4) && channels - 1 is 1 or 3 or 4;
    }

    /// <summary>
    /// The memory decoding at full size needs, from the header alone (the planes of all components at 16 bits, the 8-bit result and, for a
    /// colour specification of the parameterized path, the colours at 16 bits) — to decide before allocating whether it fits.
    /// </summary>
    /// <param name="data">Codestream or JP2 file.</param>
    /// <returns>Bytes; null if the header cannot be read.</returns>
    internal static long? FullSizeBytes(byte[] data)
    {
        try
        {
            var box = JpxBoxes.Read(data);
            var cs = JpxCodestream.Parse(box.Data, box.Start, box.End);
            // checked: width and height reach 2^32 − 1 each (an overflow counts as a header that cannot be used)
            // a colour specification read through the parameterized path can add its colours at 16 bits (FillParameterized): two bytes more
            // per value — before the estimate left them out and lay up to 5/3 below what was taken (docs/FEHLERGEDAECHTNIS.md, No. 1461)
            var perValue = box.Colours.Exists(c => c.Method == 5 || c.Method == 1 && JpxParameterized.Enumerated(c.EnumCs) is not null) ? 5 : 3;
            return checked(cs.Width * cs.Height * Math.Max(1, Math.Max(cs.Components.Length, cs.Output.Length)) * perValue);
        }
        catch (Exception e) when (e is JpxException or IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>Decodes the components separately, raw values after the level shift (for comparison with reference images, tests).</summary>
    /// <param name="data">Codestream or JP2 file.</param>
    /// <param name="maxPixels">Area limit used to choose the reduction.</param>
    /// <param name="fixedReduce">Reduce by exactly this many levels; if not given, according to <paramref name="maxPixels"/>.</param>
    /// <param name="indices">The samples are palette indices of the PDF page (/Indexed): reduced as those of a Palette box are.</param>
    /// <remarks>
    /// Palette indices are reduced by taking every 2^r-th sample of the full resolution, not through the coarser levels of the wavelet
    /// transform: a coarser level holds a weighted mean of neighbouring indices, which the palette turns into colours of other entries
    /// (ITU-T T.800, I.5.3.4; docs/FEHLERGEDAECHTNIS.md, No. 1553). Their tiles are decoded at full resolution one at a time, the planes
    /// keep the reduced size.
    /// </remarks>
    internal static JpxPlanes DecodePlanes(byte[] data, long maxPixels, int? fixedReduce = null, bool indices = false)
    {
        var box = JpxBoxes.Read(data);
        var cs = JpxCodestream.Parse(box.Data, box.Start, box.End);
        long width = cs.Width, height = cs.Height;
        if (width > MaxSide || height > MaxSide || width * height > MaxArea) throw new JpxException("JPX: Bild zu groß");

        // Reduce until it fits (at most as far as the decomposition levels allow)
        var minLevels = cs.Main.Coding!.Levels;
        foreach (var coc in cs.Main.ComponentCoding)
            if (coc is not null) minLevels = Math.Min(minLevels, coc.Levels);
        var reduce = fixedReduce is { } r ? Math.Clamp(r, 0, minLevels) : 0;
        while (fixedReduce is null && reduce < minLevels && Area(cs, reduce) > Math.Max(1, maxPixels)) reduce++;
        // If the levels are not enough (huge image without decomposition): do not allocate it at full size
        if (fixedReduce is null && maxPixels < long.MaxValue / 4 && Area(cs, reduce) > 4 * Math.Max(1, maxPixels))
            throw new JpxException("JPX: Bild zu groß");

        // the size of the shown image (Equation I-2, with the common subsampling factor M)
        var m = CommonSubsampling(cs);
        var outW = (int)(JpxTile.CeilDiv(cs.X1, (long)m << reduce) - JpxTile.CeilDiv(cs.X0, (long)m << reduce));
        var outH = (int)(JpxTile.CeilDiv(cs.Y1, (long)m << reduce) - JpxTile.CeilDiv(cs.Y0, (long)m << reduce));
        var pixels = (long)outW * outH;
        // palette indices: the tiles at full resolution, sampled into the planes (see remarks)
        var sampled = fixedReduce is null && reduce > 0 && (indices || box.Palette is not null && box.Mapping is { Count: > 0 });
        var tileReduce = sampled ? 0 : reduce;
        var decoded = sampled ? Area(cs, 0) : pixels;
        // Work: a generous 400 coefficient passes per decoded pixel and component; memory: up to 16 bytes per decoded pixel for at most
        // 5 components (colour and opacity); more components only while the image is small
        var components = Math.Min(Math.Max(cs.Components.Length, cs.Output.Length), 5);
        var state = new JpxDecodeState(
            workBudget: Math.Max(50_000_000, 400 * decoded * components),
            // the image's own need, within the budget of the machine (No. 743)
            memoryBudget: Math.Min(Math.Max(64L << 20, 16 * decoded * components), PdfLimits.Budget(8L << 30)),
            blockBudget: 1 << 24);

        // Decoded components at output size (after the multiple component transformation of ITU-T T.801, if any), raw values after the
        // level shift (up to 16 bits)
        var planes = new ushort[cs.Output.Length][];
        var planeW = new int[planes.Length];
        var planeH = new int[planes.Length];
        var planeX0 = new long[planes.Length];
        var planeY0 = new long[planes.Length];
        for (var c = 0; c < planes.Length; c++)
        {
            var comp = cs.Output[c];
            planeX0[c] = JpxTile.CeilDiv(JpxTile.CeilDiv(cs.X0, comp.Dx), 1L << reduce);
            planeY0[c] = JpxTile.CeilDiv(JpxTile.CeilDiv(cs.Y0, comp.Dy), 1L << reduce);
            planeW[c] = (int)(JpxTile.CeilDiv(JpxTile.CeilDiv(cs.X1, comp.Dx), 1L << reduce) - planeX0[c]);
            planeH[c] = (int)(JpxTile.CeilDiv(JpxTile.CeilDiv(cs.Y1, comp.Dy), 1L << reduce) - planeY0[c]);
            var size = (long)planeW[c] * planeH[c];
            if (size > Array.MaxLength) throw new JpxException("JPX: Bild zu groß");
            state.Reserve(size * 2);
            planes[c] = new ushort[size];
        }

        // The Pixel Format box (ITU-T T.801, M.11.7.8) names channels: a component directly, or a palette column through the Component
        // Mapping box. Fixed and floating point components are turned into levels while the tiles are stored; mantissa and exponent
        // components keep their integers for the assembly, which puts each pair together (docs/FEHLERGEDAECHTNIS.md, No. 969)
        var (formats, paletteFormats) = FormatsOf(box, planes.Length);
        var raw = new int[planes.Length][];
        var numbers = new float[planes.Length][];
        if (box.PixelFormats is not null)
        {
            for (var c = 0; c < planes.Length; c++)
            {
                if (formats[c] == 0) continue;
                if (!JpxPixelFormat.Fits(formats[c], cs.Output[c].Precision)) throw new JpxException("JPX: Pixelformat passt nicht zur Bittiefe");
                if (JpxPixelFormat.Kind(formats[c]) is JpxPixelFormat.Mantissa or JpxPixelFormat.Exponent)
                {
                    state.Reserve(planes[c].LongLength * 4);
                    raw[c] = new int[planes[c].Length];
                }
                else if (JpxPixelFormat.IsNumber(formats[c]) && KeepsNumbers(box))
                {
                    state.Reserve(planes[c].LongLength * 4);
                    numbers[c] = new float[planes[c].Length];
                }
            }
        }

        for (var t = 0; t < cs.Tiles.Length; t++)
        {
            if (cs.Tiles[t] is not { } tileData) continue;
            if (state.OverBudget) break;
            var tile = new JpxTile(cs, t, tileData, tileReduce, state);
            try
            {
                tile.Decode();
            }
            catch (Exception e) when (e is JpxException or IndexOutOfRangeException or ArgumentException or OverflowException)
            {
                state.Truncated = true;
                if (tile.Components.Length == 0 || tile.Components.Any(tc => tc is null)) continue;
            }
            Store(cs, tile, planes, planeW, planeH, planeX0, planeY0, reduce, formats, raw, numbers);
            foreach (var tc in tile.Components) state.Release(tc.Bytes);
        }

        // a channel of the component mapping that names a component the codestream does not have (ITU-T T.800, I.5.3.5, CMPi):
        // Assemble takes the last one, as before, and the image counts as damaged (docs/FEHLERGEDAECHTNIS.md, No. 1050; S-A A136)
        if (box.Mapping is { } named2 && named2.Any(m2 => m2.Component >= cs.Output.Length)) box.Damaged = true;
        // a codestream whose Rsiz names profile 0 or 1 (ITU-T T.800 Table A.10) but which breaks a restriction Table A.45 sets for it: decoded as any
        // codestream, and reported (decided on 23.11.2026: read and report; before it was read silently, docs/FEHLERGEDAECHTNIS.md, No. 1077;
        // S-A A154).
        // The check reads the marker segments once more, the packet data not at all; other codestreams are not walked
        var profileBroken = cs.Rsiz is 1 or 2 && JpxProfile.Check(box.Data.AsSpan(box.Start, box.End - box.Start)) == JpxProfileResult.Broken;
        return new JpxPlanes(cs, box, planes, planeW, planeH, planeX0, planeY0, outW, outH, reduce,
            state.Truncated || cs.Truncated || box.Damaged || profileBroken)
        {
            Budget = state, Formats = formats, PaletteFormats = paletteFormats, Raw = raw, Numbers = numbers,
        };
    }

    /// <summary>The largest component depth of ITU-T T.800, Table A.11 (Ssiz 0x25); deeper values of SIZ are reserved.</summary>
    private const int MaxDepth = JpxCodestream.MaxDepth;

    /// <summary>The area of the shown image (Equation I-2) at <paramref name="reduce"/> levels less.</summary>
    private static long Area(JpxCodestream cs, int reduce)
    {
        var step = (long)CommonSubsampling(cs) << reduce;
        return (JpxTile.CeilDiv(cs.X1, step) - JpxTile.CeilDiv(cs.X0, step)) * (JpxTile.CeilDiv(cs.Y1, step) - JpxTile.CeilDiv(cs.Y0, step));
    }

    /// <summary>
    /// Component transformation, level shift, non-linearity, clamping; then copies the tile to its place in the image. With the array-based
    /// multiple component transformation of ITU-T T.801 (Annex J) the reconstructed components come from <see cref="JpxPart2.Transform"/>
    /// and no level shift applies (its offsets take the place of it, J.1); a non-linearity of Annex K follows on the reconstructed values.
    /// </summary>
    private static void Store(JpxCodestream cs, JpxTile tile, ushort[][] planes, int[] planeW, int[] planeH, long[] planeX0, long[] planeY0, int reduce,
        int[] formats, int[]?[] raw, float[]?[] numbers)
    {
        var tcs = tile.Components;
        var own = tile.OwnHeader.Part2;
        // a wavelet-based multiple component transformation in the COD of a tile-part header is refused as in the main header (SetOutput) —
        // before the tile was decoded the ordinary way, level-shifted and without a transformation: a wrong image without a word (M2, ITU-T T.801 J.3.2,
        // 23.11.2026)
        if (JpxPart2.MultipleComponent(cs.Rsiz) && (tile.ComponentTransform & 4) != 0)
            throw new JpxException("JPX: Wavelet-Komponenten-Transformation nicht unterstützt");
        if (JpxPart2.MultipleComponent(cs.Rsiz) && (tile.ComponentTransform & 2) != 0 && (own.Order ?? cs.Main.Part2.Order) is { Length: > 0 })
        {
            // CBD gives the depth for every tile, made for the largest of them (ITU-T T.801, J.2.1): where all tile-components are coded with
            // the 5-3 filter the reconstructed values are exact, and one beyond the range of its depth by more than the rounding of the
            // decorrelation is limited, as before, and reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1461)
            var lossless = Array.TrueForAll(tcs, tc => tc.Coding.Reversible);
            // each tile-component at its own size: components of different subsampling go to different collections (ITU-T T.801, J.2.3), and
            // a reconstructed component is placed with the geometry of the component it came from (docs/FEHLERGEDAECHTNIS.md, No. 1550)
            var samples = new int[tcs.Length];
            for (var c = 0; c < tcs.Length; c++)
            {
                var r = tcs[c].Resolutions[tcs[c].Keep];
                samples[c] = r.Width * r.Height;
                if (tcs[c].Length < samples[c]) throw new JpxException("JPX: Komponenten verschieden groß");
            }
            int[] origins;
            // one component with the exact store: all of them in double precision, so its integers above 2^24 reach the decorrelation unrounded
            if (tcs.Any(tc => tc.Exact is not null))
            {
                foreach (var tc in tcs) tc.Widen(tile.State);
                var wide = tcs.Select((tc, c) => tc.Exact!.Length == samples[c] ? tc.Exact : tc.Exact[..samples[c]]).ToArray();
                var exactOutputs = JpxPart2.TransformExact(own, cs.Main.Part2, wide, cs.Output.Length, tile.State, out origins);
                for (var c = 0; c < exactOutputs.Length; c++)
                    Put(c, [], exactOutputs[c], At(origins[c]), tcs[origins[c]], Placed(c, origins[c]), shift: 0, checkRange: lossless);
                return;
            }
            var inputs = new float[tcs.Length][];
            for (var c = 0; c < tcs.Length; c++)
                inputs[c] = tcs[c].Data.Length == samples[c] ? tcs[c].Data : tcs[c].Data[..samples[c]];
            var outputs = JpxPart2.Transform(own, cs.Main.Part2, inputs, cs.Output.Length, tile.State, out origins);
            for (var c = 0; c < outputs.Length; c++)
                Put(c, outputs[c], null, At(origins[c]), tcs[origins[c]], Placed(c, origins[c]), shift: 0, checkRange: lossless);
            return;
        }
        if (tile.MultipleComponentTransform && tcs.Length >= 3)
        {
            // the component transformation joins three components of the same separation and bit depth, the reversible one coded with the 5-3
            // filter, the irreversible one with the 9-7 filter (ITU-T T.800, G.2, G.3): out of these rules it is applied as before where the
            // sizes fit, and the image is reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1461)
            for (var c = 1; c < 3; c++)
                if (cs.Components[c].Dx != cs.Components[0].Dx || cs.Components[c].Dy != cs.Components[0].Dy
                    || cs.Components[c].Precision != cs.Components[0].Precision || tcs[c].Coding.Reversible != tcs[0].Coding.Reversible)
                    tile.State.Truncated = true;
            var a = tcs[0].Resolutions[tcs[0].Keep];
            var b = tcs[1].Resolutions[tcs[1].Keep];
            var d = tcs[2].Resolutions[tcs[2].Keep];
            if (a.Width == b.Width && a.Width == d.Width && a.Height == b.Height && a.Height == d.Height)
            {
                // one of the three with the exact store: the transform in double precision for all three (the RCT exact, G.2)
                if (tcs[0].Exact is not null || tcs[1].Exact is not null || tcs[2].Exact is not null)
                {
                    for (var c = 0; c < 3; c++) tcs[c].Widen(tile.State);
                    JpxWavelet.InverseColor(tcs[0].Exact!, tcs[1].Exact!, tcs[2].Exact!, a.Width * a.Height, tcs[0].Coding.Reversible);
                }
                else JpxWavelet.InverseColor(tcs[0].Data, tcs[1].Data, tcs[2].Data, a.Width * a.Height, tcs[0].Coding.Reversible);
            }
        }
        for (var c = 0; c < tcs.Length && c < planes.Length; c++)
        {
            var comp = cs.Components[c];
            // the DC level shift of unsigned components (ITU-T T.800, G.1.2): 2^(depth − 1) for every depth of Table A.11, up to 2^37 — before it was
            // capped at 2^29, and components of 31 to 38 bits came out far too dark (docs/FEHLERGEDAECHTNIS.md, No. 1046)
            Put(c, tcs[c].Data, tcs[c].Exact, tcs[c].Resolutions[tcs[c].Keep], tcs[c], comp,
                shift: comp.Signed ? 0 : 1L << (Math.Min(comp.Precision, MaxDepth) - 1));
        }

        // the resolution of a tile-component that is drawn
        JpxResolution At(int c) => tcs[c].Resolutions[tcs[c].Keep];

        // reconstructed component c, which has the size of tile-component `from`: where the stages of the tile give it another subsampling than
        // the stages of the main header gave its plane (JpxPart2.Sampling), it is placed as far as it fits, and the image is reported (S-A A321;
        // docs/FEHLERGEDAECHTNIS.md, No. 1550)
        JpxComponent Placed(int c, int from)
        {
            if (cs.Components[from].Dx != cs.Reconstructed[c].Dx || cs.Components[from].Dy != cs.Reconstructed[c].Dy) tile.State.Truncated = true;
            return cs.Reconstructed[c];
        }

        // reconstructed component c (bit depth and sign of its input) → its plane; signed values are shown shifted by half the range. The
        // samples come from the single-precision store, or from the exact one where it is given.
        void Put(int c, float[] data, double[]? exact, JpxResolution res, JpxTileComponent geometry, JpxComponent input, long shift,
            bool checkRange = false)
        {
            var output = cs.Output[c];
            var nlt = JpxPart2.Extended(cs.Rsiz) ? JpxPart2.NonLinearityOf(tile.OwnHeader.Part2, cs.Main.Part2, c) : null;
            // a tile that switches off the non-linearity the main header gives (Tnlt 0): its component keeps its bit depth (ITU-T T.801, K.1.3)
            // and is brought to the depth of the output the main header gives the others — before its values went unscaled into that depth
            // (docs/FEHLERGEDAECHTNIS.md, No. 1461)
            var switchedOff = nlt is null && JpxPart2.Extended(cs.Rsiz) && JpxPart2.NonLinearityOf(new JpxPart2Header(), cs.Main.Part2, c) is not null
                && (input.Precision != output.Precision || input.Signed != output.Signed);
            // more table values than the input has values (ITU-T T.801, K.2.2: at most 2^b_y): computed as given, and reported
            // (docs/FEHLERGEDAECHTNIS.md, No. 1049; S-A A141)
            if (nlt?.Table is { } lut && lut.Length - 1 >> Math.Min(input.Precision, 30) != 0) tile.State.Truncated = true;
            // all depths of ITU-T T.800, Table A.11 in 64 bits: before the range was capped at 30 bits (docs/FEHLERGEDAECHTNIS.md, No. 1046)
            var precision = Math.Min(output.Precision, MaxDepth);
            var max = (1L << precision) - 1;
            var display = output.Signed ? 1L << (precision - 1) : 0;
            // at most the 38 bits of ITU-T T.800, Table A.11: a reserved depth of SIZ (up to 128) ran the shifts below over (probe of ITU-T T.801, B17)
            var down = Math.Max(0, precision - 16);
            // the reconstructed values within their own range, before a non-linearity
            var inBits = Math.Min(input.Precision, MaxDepth);
            long low = input.Signed ? -(1L << (inBits - 1)) : 0, high = input.Signed ? (1L << (inBits - 1)) - 1 : (1L << inBits) - 1;
            // Fewer levels than requested, or palette indices decoded at full resolution: this tile comes out larger and is subsampled —
            // the sample at every 2^extra-th place of its grid, the place of the plane's sample on the reference grid. Each sample of the plane
            // has exactly one; before the last of each group was taken, and two rows of a group, filled by different threads, raced for it
            // (docs/FEHLERGEDAECHTNIS.md, No. 1553)
            var extra = reduce - (geometry.Coding.Levels - geometry.Keep);
            var skip = extra > 0 ? (1L << extra) - 1 : 0;
            var plane = planes[c];
            var format = formats[c];
            var rawPlane = raw[c];
            var numberPlane = numbers[c];
            // a fixed or floating point channel: its integer within the range of its bit depth, read as that number, as a level of up to 16
            // bits (what Fill expects for this component); a signed one keeps its negative half, in 16 bits shifted by half the range like a
            // signed integer channel (JpxPixelFormat.SignedLevel; docs/FEHLERGEDAECHTNIS.md, No. 1067)
            var bits = precision;
            long outLow = output.Signed ? -(1L << (bits - 1)) : 0, outHigh = output.Signed ? (1L << (bits - 1)) - 1 : (1L << bits) - 1;
            var levels = (1 << Math.Min(bits, 16)) - 1;
            var signedNumber = output.Signed && JpxPixelFormat.IsNumber(format);
            int pw = planeW[c], ph = planeH[c];
            var y0 = planeY0[c];
            var x0 = planeX0[c];
            var beyond = false;
            Rows(res.Height, (long)res.Width * res.Height, y =>
            {
                if (((res.Y0 + y) & skip) != 0) return;
                var py = ((res.Y0 + y) >> extra) - y0;
                if ((ulong)py >= (ulong)ph) return;
                var src = y * res.Width;
                var dst = (int)py * pw;
                for (var x = 0; x < res.Width; x++)
                {
                    if (((res.X0 + x) & skip) != 0) continue;
                    var lx = ((res.X0 + x) >> extra) - x0;
                    if ((ulong)lx >= (ulong)pw) continue;
                    var px = (int)lx;
                    long v = (exact is not null ? (long)Math.Round(exact[src + x]) : (long)MathF.Round(data[src + x])) + shift;
                    if (checkRange && (v < low - 1 || v > high + 1)) beyond = true;
                    if (nlt is not null)
                        v = (long)Math.Round(JpxPart2.ToDepth(JpxPart2.Apply(nlt, Math.Clamp(v, low, high), input.Precision, input.Signed),
                            nlt.Bits, nlt.Signed, output.Precision, output.Signed));
                    else if (switchedOff)
                        v = (long)Math.Round(JpxPart2.ToDepth(Math.Clamp(v, low, high), input.Precision, input.Signed, output.Precision, output.Signed));
                    if (format != 0)
                    {
                        v = Math.Clamp(v, outLow, outHigh);
                        // scRGB: the number as it is, for the assembly (KeepsNumbers); the level below for every other colour
                        if (numberPlane is not null) numberPlane[dst + px] = (float)JpxPixelFormat.Value(v, bits, format);
                        if (rawPlane is not null) rawPlane[dst + px] = (int)v;
                        else if (signedNumber) plane[dst + px] = JpxPixelFormat.SignedLevel(JpxPixelFormat.Value(v, bits, format));
                        else plane[dst + px] = JpxPixelFormat.Level(JpxPixelFormat.Value(v, bits, format), levels);
                        continue;
                    }
                    v += display;
                    v = v < 0 ? 0 : v > max ? max : v;
                    plane[dst + px] = (ushort)(v >> down);
                }
            });
            if (beyond) tile.State.Truncated = true;
        }
    }

    private static JpxImage Assemble(JpxCodestream cs, JpxBoxes box, ushort[][] planes, int[] planeW, int[] planeH, int[] planeX0, int[] planeY0,
        int width, int height, int reduce, bool applyPalette, Func<int, bool>? ownColour, bool truncated, JpxDecodeState budget, double[]? indexDecode = null,
        JpxPlanes? decoded = null, int smaskInData = 0, int? declaredComponents = null)
    {
        var formats = decoded?.Formats is { Length: > 0 } f ? f : new int[planes.Length];
        // the bits of each plane: up to 16; a signed fixed or floating point component came as a 16-bit level (Store)
        var precision = cs.Output.Select((c, i) =>
            i < formats.Length && JpxPixelFormat.IsNumber(formats[i]) ? JpxPixelFormat.LevelBits(c.Precision, c.Signed) : Math.Min(16, c.Precision)).ToArray();
        var raw = decoded?.Raw is { Length: > 0 } r ? r : new int[planes.Length][];
        var numbers = decoded?.Numbers is { Length: > 0 } nb && nb.Length == planes.Length ? (float[]?[])nb.Clone() : new float[planes.Length][];
        var paletteFormats = decoded?.PaletteFormats ?? [];
        var count = (long)width * height;
        var x0 = (int)JpxTile.CeilDiv(cs.X0, 1L << reduce);
        var y0 = (int)JpxTile.CeilDiv(cs.Y0, 1L << reduce);

        // Sample of a component at an image pixel (subsampling: nearest neighbour). Column tables only for components that are drawn,
        // and identical tables shared: one full image row per component would take 20 GB for a crafted file (8000 × 1 million)
        var shared = new Dictionary<(int Dx, int X0, int W), int[]>();
        int[] Columns(int c)
        {
            var dx = cs.Output[c].Dx;
            if (shared.TryGetValue((dx, planeX0[c], planeW[c]), out var cols)) return cols;
            budget.Reserve(width * 4L);
            cols = new int[width];
            for (var x = 0; x < width; x++) cols[x] = Math.Clamp((x0 + x) / dx - planeX0[c], 0, Math.Max(0, planeW[c] - 1));
            return shared[(dx, planeX0[c], planeW[c])] = cols;
        }
        int Row(int c, int y) => Math.Clamp((y0 + y) / cs.Output[c].Dy - planeY0[c], 0, Math.Max(0, planeH[c] - 1));

        // the channels, their colours and their opacity, as the colour of the file is chosen for them (Layout, FileColour)
        var layout = Layout(box, planes.Length, applyPalette, smaskInData, declaredComponents);
        var channels = layout.Channels;
        var definitions = layout.Definitions;
        var colorChannels = layout.ColourChannels;
        var alphaChannel = layout.Alpha;
        var premultiplied = layout.Premultiplied;
        // an opacity channel is unsigned (ITU-T T.800, I.5.3.6): one from a signed component is drawn as before, and reported
        foreach (var channel in layout.OpacityChannels)
            if (channels[channel].PaletteColumn < 0 && channels[channel].Component < cs.Output.Length && cs.Output[channels[channel].Component].Signed)
                truncated = true;
        // in PDF at most one channel is opacity, and it applies to all colour channels (ISO 32000-2, 7.4.9): a second one is passed over, one
        // for a single colour of several still counts for the whole image, as before — and the image is reported (S-A A321;
        // docs/FEHLERGEDAECHTNIS.md, No. 1461)
        if (layout.SeveralOpacities) truncated = true;

        // Mantissa and exponent channels (ITU-T T.801, M.11.7.8, Table M.35bis): each mantissa channel takes the exponent channel of
        // its colour, else the one for the whole image (association 0), as the Channel Definition box associates them; the number
        // V = mantissa · 2^(exponent − 136) becomes the level of the mantissa channel, and exponent channels are no colours — their type
        // in the Channel Definition box is ignored (docs/FEHLERGEDAECHTNIS.md, No. 969)
        if (raw.Any(p => p is not null))
        {
            int KindOf(int channel) => channels[channel].PaletteColumn < 0 ? JpxPixelFormat.Kind(formats[channels[channel].Component]) : 0;
            if (definitions is not { Count: > 0 }) throw new JpxException("JPX: Mantisse und Exponent ohne Kanaldefinition");
            var association = definitions.Where(d => d.Channel < channels.Count).GroupBy(d => d.Channel).ToDictionary(g => g.Key, g => g.First().Association);
            var exponents = Enumerable.Range(0, channels.Count).Where(ch => KindOf(ch) == JpxPixelFormat.Exponent).ToList();
            foreach (var ch in Enumerable.Range(0, channels.Count).Where(ch => KindOf(ch) == JpxPixelFormat.Mantissa))
            {
                var own = association.GetValueOrDefault(ch, -1);
                var e = exponents.Where(x => association.GetValueOrDefault(x, -1) == own).Concat(exponents.Where(x => association.GetValueOrDefault(x, -1) == 0))
                    .Cast<int?>().FirstOrDefault() ?? throw new JpxException("JPX: Mantisse ohne Exponent");
                int mc = channels[ch].Component, ec = channels[e].Component;
                if (planes[mc].Length != planes[ec].Length || planeW[mc] != planeW[ec]) throw new JpxException("JPX: Mantisse und Exponent verschieden groß");
                var mantissa = raw[mc]!;
                var exponent = raw[ec]!;
                var plane = planes[mc];
                for (var i = 0; i < plane.Length; i++) plane[i] = JpxPixelFormat.Level(JpxPixelFormat.Combined(mantissa[i], exponent[i]), 65535);
                precision[mc] = 16;
                // scRGB: the number as it is as well (KeepsNumbers)
                if (KeepsNumbers(box) && numbers[mc] is null)
                {
                    budget.Reserve(plane.LongLength * 4);
                    var kept = new float[plane.Length];
                    for (var i = 0; i < kept.Length; i++) kept[i] = (float)JpxPixelFormat.Combined(mantissa[i], exponent[i]);
                    numbers[mc] = kept;
                }
            }
            colorChannels.RemoveAll(ch => KindOf(ch) == JpxPixelFormat.Exponent);
            if (alphaChannel >= 0 && KindOf(alphaChannel) == JpxPixelFormat.Exponent) alphaChannel = -1;
        }

        // Assembly uses the same memory budget as decoding; the channel count from cmap/cdef is limited (crafted files:
        // thousands of channels, up to 2 GB in one array); without any colour channel (opacity only) there is nothing to draw
        var n = colorChannels.Count;
        if (n is 0 or > MaxChannels) throw new JpxException("JPX: Kanäle");
        if (count * n > Array.MaxLength) throw new JpxException("JPX: Bild zu groß");
        budget.Reserve(count * n + (alphaChannel >= 0 ? count : 0));

        // Colour: the supported specification of the highest precedence (ISO 32000-2, 7.4.9; ITU-T T.801, M.11.7.2) — an ICC profile that
        // cannot be used, or a colour space the colour channels do not fit, gives way to the next; none: by the number of channels. With
        // /Indexed from the PDF page the indices stay as they are and the colour of the page applies, and so does a /ColorSpace of the page
        // that fits the channels (ISO 32000-2, 7.4.9).
        // how each colour channel is a number, for the specifications that map signed channels (Forms)
        var forms = Forms(box, cs.Output, channels, colorChannels, formats, paletteFormats, c => raw.ElementAtOrDefault(c) is not null);
        var colourOfTheFile = applyPalette && (ownColour?.Invoke(n) ?? true);
        var choice = colourOfTheFile ? Choose(box.Colours, n, forms) : default;
        // sRGB, greyscale and sYCC of a JP2 file have unsigned components (ITU-T T.800, I.5.3.3, Table I.10): signed ones are read from the
        // value of no light as in a JPX file (Choose), and the image is reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1557)
        if (colourOfTheFile && box.PlainJp2File && forms.Any(f => f.Signed) && box.Colours.FirstOrDefault() is { Method: 1, EnumCs: 16 or 17 or 18 })
            truncated = true;
        // CIELab under an illuminant the decoder does not know — a colour temperature outside the daylight locus of 4 000 to 25 000 K, an unknown
        // code (ITU-T T.801, M.11.7.4.1, Table M.29): drawn under D50 as before, and reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1461)
        if (choice.Color == JpxColor.Lab && box.Colours.FirstOrDefault(sp => sp is { Method: 1, EnumCs: 14 }) is { Parameters: { Length: >= 28 } labEp }
            && !KnownIlluminant(U32(labEp, 24)))
            truncated = true;
        // the parameters of CIELab are all seven fields or none (ITU-T T.801, M.11.7.4.1, Table M.29: RL, OL, Ra, Oa, Rb, Ob and IL): with
        // fewer the ranges and offsets given are read and the rest taken from Table M.29bis, with more the first seven — and the image is
        // reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1547)
        if (choice.Color == JpxColor.Lab && box.Colours.FirstOrDefault(sp => sp is { Method: 1, EnumCs: 14 }) is { Parameters: { Length: not 28 } })
            truncated = true;
        // e-sRGB is encoded in 10, 12 or 16 bits per channel (PIMA 7667, 4.1): another depth is read with the offset and scale of the formula
        // at its own depth, and the image is reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1547)
        if (choice.Parameterized is { IsESrgb: true } && forms.Any(f => f.Number || f.Depth is not (10 or 12 or 16)))
            truncated = true;
        // signed channels through an ICC profile (ITU-T T.800, I.5.3.3 sentences 36 and 37): clipped to the range of the profile's curve
        // before it, negative values to 0 — not shifted by half the range as for display (decided on 20.11.2026; before they were
        // shifted, docs/FEHLERGEDAECHTNIS.md, No. 979); a signed fixed or floating point channel the same with MAX 1.0 (No. 1067)
        if (choice.Color == JpxColor.Icc && choice.Parameterized is null && forms.Any(s => s.Signed))
        {
            var inner = choice.Map;
            choice.Map = (k, value, bits, down) =>
            {
                if (k >= forms.Length || !forms[k].Signed) return inner?.Invoke(k, value, bits, down) ?? Stretch(value, bits);
                var max = Math.ScaleB(1.0, bits - 1) - 1;
                return (byte)Math.Round(Math.Clamp(value - Math.ScaleB(1.0, bits - 1), 0, max) * 255 / Math.Max(1, max));
            };
        }
        var samples = new byte[count * n];
        byte[]? fine = null;
        // colours beyond the primaries kept in the wide working space where the image has any (docs/FEHLERGEDAECHTNIS.md, No. 1056)
        if (choice.Parameterized is { } parameterized)
        {
            if (FillParameterized(parameterized)) (choice.Color, choice.Icc) = parameterized.Space(n, true);
        }
        else
            for (var k = 0; k < n; k++)
            {
                var map = choice.Map;
                var channel = k;
                Fill(samples, k, n, channels[colorChannels[k]], map is null ? null : (value, bits, down) => map(channel, value, bits, down));
            }
        byte[]? alpha = null;
        if (alphaChannel >= 0)
        {
            alpha = new byte[count];
            Fill(alpha, 0, 1, channels[alphaChannel], null);
        }

        var color = choice.Color;

        if (truncated) DamageTrace.Note();
        return new JpxImage
        {
            Width = width,
            Height = height,
            Channels = n,
            Samples = samples,
            Alpha = alpha,
            PremultipliedAlpha = premultiplied,
            Color = color,
            IccProfile = choice.Icc,
            Fine = fine,
            WhitePoint = choice.Lab?.White ?? Illuminant(0x00443530),
            LabRange = choice.Lab?.Range ?? [-128, 127, -128, 127],
            Truncated = truncated,
            Reduced = reduce,
            Depth = cs.Output.Length > 0 && Array.TrueForAll(cs.Output, c => c.Precision == cs.Output[0].Precision) ? cs.Output[0].Precision : 0,
            // scRGB (ITU-T T.801, Table M.14, value 83) is provided where the image is drawn as scRGB: the box evaluated again with it
            // (JpxRequirements.ScRgb).
            // Where the PDF gives the colour space (ISO 32000-2, 7.4.9: /ColorSpace, or an indexed space), the colour specification of the file
            // does not count, and neither do the colour spaces its Reader Requirements name — before they were reported as missing all the same
            MissingFeatures = JpxRequirements.WithoutColourSpaces(choice.Parameterized is { IsScRgb: true } && box.Requirements is { } rreq
                ? JpxRequirements.Missing(rreq, 0, rreq.Length, scRgbDrawn: true)
                : box.MissingFeatures, colourOfTheFile),
        };

        // The Parameterized colour specification (ITU-T T.801, M.11.7.3.4; ITU-T H.273) and the enumerated spaces read the same way (sYCC,
        // e-sYCC, YCbCr, e-sRGB, YPbPr, YCCK): the colour channels of a pixel together, from their codes at full bit depth (a component above
        // 16 bits came shifted down: shifted back up; a palette column with its depth Bi) in double precision to 8 bits — no 8-bit step in
        // between (docs/FEHLERGEDAECHTNIS.md, No. 1044, 1057 and 1072). Signed channels arrive shifted by half their range (Store, JpxPalette)
        // and are mapped from their value of no light (JpxParameterized.FromZero; No. 1066; the Parameterized method too since No. 1076 — before
        // its signed components were read as offset binary codes; YCCK, without a unique value of no light, keeps them shifted). Where colours
        // may lie beyond the primaries, a first pass looks for one that does — only then is the image written in the wide working space, so
        // that an image without such colours stays as before (No. 1056); written so, it gets its colours at 16 bits as well (Fine; No. 1092).
        // True: written so.
        bool FillParameterized(JpxParameterized parameterized)
        {
            var sources = new (ushort[] Plane, int[] Cols, int Component, double[]? Palette, int Shift, float[]? Numbers)[n];
            var bits = new int[n];
            var fromZero = new bool[n];
            for (var k = 0; k < n; k++)
            {
                var (c, column) = channels[colorChannels[k]];
                // scRGB: a fixed or floating point channel is linear light itself, given to it as the 16-bit code of that light
                // (JpxParameterized.NumberCode) — from the number as it is (Numbers), not from the level of 0 … 1 the other colours read
                var number = parameterized.ReadsNumbers && forms[k].Number;
                if (column >= 0)
                {
                    var format = paletteFormats.GetValueOrDefault(column);
                    if (number)
                    {
                        sources[k] = (planes[c], Columns(c), c, [.. box.Palette!.Numbers(column, format).Select(JpxParameterized.NumberCode)], 0, null);
                        bits[k] = 16;
                        continue;
                    }
                    var (codes, depth) = box.Palette!.Codes(column, format);
                    sources[k] = (planes[c], Columns(c), c, [.. codes.Select(v => (double)v)], 0, null);
                    bits[k] = depth;
                }
                else if (number && numbers.ElementAtOrDefault(c) is { } kept)
                {
                    sources[k] = (planes[c], Columns(c), c, null, 0, kept);
                    bits[k] = 16;
                    continue;
                }
                else
                {
                    // mantissa and exponent put together are a level of 16 bits, so is a signed fixed or floating point number; any other
                    // component has its own precision
                    var shift = raw.ElementAtOrDefault(c) is null && !(forms[k].Signed && forms[k].Number) ? Math.Max(0, cs.Output[c].Precision - 16) : 0;
                    sources[k] = (planes[c], Columns(c), c, null, shift, null);
                    bits[k] = precision[c] + shift;
                }
                fromZero[k] = forms[k].Signed && parameterized.MapsSigned;
            }
            var outside = 0;
            if (parameterized.MayLeaveGamut(n))
                Rows(height, count, y =>
                {
                    if (Volatile.Read(ref outside) != 0) return;
                    Span<double> codes = stackalloc double[n];
                    Span<int> rows = stackalloc int[n];
                    RowsOf(y, rows);
                    for (var x = 0; x < width; x++)
                    {
                        CodesAt(x, rows, codes);
                        if (!parameterized.Outside(codes, bits)) continue;
                        Volatile.Write(ref outside, 1);
                        return;
                    }
                });
            var wide = outside != 0;
            // outside the wide working space, three channels of more than 8 bits through a profile of their own primaries: their colours at 16 bits
            // as well (JpxParameterized.OwnPrimaries; docs/FEHLERGEDAECHTNIS.md, No. 1461)
            var own = !wide && n == 3 && parameterized.OwnPrimaries && System.Array.Exists(bits, b => b > 8);
            // the exact samples beside the 8-bit ones, two bytes each: counted in the budget of the decoding as every other buffer, and above
            // the largest array refused as too large — before they were taken beside the budget, and above 2^31 bytes the array itself failed
            // (docs/FEHLERGEDAECHTNIS.md, No. 1461)
            byte[]? precise = null;
            if (wide || own)
            {
                if ((long)count * n * 2 > Array.MaxLength) throw new JpxException("JPX: Bild zu groß");
                budget.Reserve((long)count * n * 2);
                precise = new byte[(long)count * n * 2];
            }
            Rows(height, count, y =>
            {
                Span<double> codes = stackalloc double[n];
                Span<byte> pixel = stackalloc byte[n];
                Span<ushort> exact = stackalloc ushort[n];
                Span<int> rows = stackalloc int[n];
                RowsOf(y, rows);
                var at = (long)y * width * n;
                for (var x = 0; x < width; x++, at += n)
                {
                    CodesAt(x, rows, codes);
                    if (precise is null)
                        parameterized.Pixel(codes, bits, pixel, wide);
                    else
                    {
                        if (wide) parameterized.WidePixel(codes, bits, pixel, exact);
                        else parameterized.OwnPixel(codes, bits, pixel, exact);
                        for (var k = 0; k < n; k++) (precise[(at + k) * 2], precise[(at + k) * 2 + 1]) = ((byte)(exact[k] >> 8), (byte)exact[k]);
                    }
                    for (var k = 0; k < n; k++) samples[at + k] = pixel[k];
                }
            });
            fine = precise;
            return wide;

            // the start of image row y in the plane of each channel
            void RowsOf(int y, Span<int> rows)
            {
                for (var k = 0; k < n; k++) rows[k] = Row(sources[k].Component, y) * planeW[sources[k].Component];
            }

            // the codes of the channels at column x; a signed channel as the code its value stands for
            void CodesAt(int x, ReadOnlySpan<int> rows, Span<double> codes)
            {
                for (var k = 0; k < n; k++)
                {
                    var source = sources[k];
                    if (source.Plane.Length == 0)
                    {
                        codes[k] = 0;
                        continue;
                    }
                    var at = rows[k] + source.Cols[x];
                    if (source.Numbers is { } kept)
                    {
                        codes[k] = JpxParameterized.NumberCode(kept[at]);
                        continue;
                    }
                    var value = source.Plane[at];
                    codes[k] = source.Palette is { } palette ? palette[Math.Min(value, palette.Length - 1)] : (long)value << source.Shift;
                    if (fromZero[k]) codes[k] = parameterized.FromZero(k, n, codes[k], bits[k]);
                }
            }
        }

        // map: raw value with its bits (and the bits a component above 16 was shifted down by) → 8 bits; null: stretched
        void Fill(byte[] target, int offset, int stride, (int Component, int PaletteColumn) channel, Func<int, int, int, byte>? map)
        {
            var c = channel.Component;
            var plane = planes[c];
            var cols = Columns(c);
            var bits = precision[c];
            if (plane.Length == 0) return;
            var down = Math.Max(0, cs.Output[c].Precision - 16);
            // /Indexed from the PDF page: indices unchanged (up to 255); a palette column; otherwise the component stretched to 8 bits
            var lookup = !applyPalette ? RawTable(bits, indexDecode)
                : channel.PaletteColumn >= 0 ? box.Palette!.Table(channel.PaletteColumn, map, paletteFormats.GetValueOrDefault(channel.PaletteColumn))
                : Table(bits, map is null ? null : v => map(v, bits, down));
            var last = lookup.Length - 1;
            // Without subsampling the component row lies exactly under the image row
            var direct = planeW[c] == width && cols.Length > 0 && cols[0] == 0 && cols[^1] == width - 1;
            Rows(height, count, y =>
            {
                var row = Row(c, y) * planeW[c];
                var at = (long)y * width * stride + offset;
                if (direct)
                {
                    for (var x = 0; x < width; x++, at += stride) target[at] = lookup[Math.Min(plane[row + x], last)];
                    return;
                }
                for (var x = 0; x < width; x++, at += stride) target[at] = lookup[Math.Min(plane[row + cols[x]], last)];
            });
        }
    }

    /// <summary>Table raw value → 8 bits: stretched, or through <paramref name="map"/>.</summary>
    internal static byte[] Table(int bits, Func<int, byte>? map = null)
    {
        var table = new byte[1 << bits];
        for (var v = 0; v < table.Length; v++) table[v] = map?.Invoke(v) ?? Stretch(v, bits);
        return table;
    }

    /// <summary>A value of <paramref name="bits"/> bits stretched to 8 bits (from 8 bits on the upper eight).</summary>
    internal static byte Stretch(int value, int bits) =>
        bits >= 8 ? (byte)(value >> (bits - 8)) : (byte)(value * 255 / Math.Max(1, (1 << bits) - 1));

    // ---- Channels of the first compositing layer and the colour of the file

    /// <summary>
    /// The format of each component and palette column the Pixel Format box names (ITU-T T.801, M.11.7.8): a channel is a component directly,
    /// or a palette column through the Component Mapping box; 0 for an integer, the box's format otherwise.
    /// </summary>
    /// <param name="box">The boxes of the file.</param>
    /// <param name="components">The number of components the codestream hands out.</param>
    /// <returns>The format per component and per palette column (only the columns named).</returns>
    /// <exception cref="JpxException">A palette column is a mantissa or an exponent, which the decoder does not support.</exception>
    private static (int[] Formats, Dictionary<int, int> PaletteFormats) FormatsOf(JpxBoxes box, int components)
    {
        var formats = new int[components];
        var paletteFormats = new Dictionary<int, int>();
        if (box.PixelFormats is not { } named) return (formats, paletteFormats);
        foreach (var (channel, format) in named)
        {
            if (box.Palette is not null && box.Mapping is { Count: > 0 } mapping)
            {
                if (channel >= mapping.Count) continue;
                var (component, type, column) = mapping[channel];
                if (type == 1)
                {
                    if (JpxPixelFormat.Kind(format) is JpxPixelFormat.Mantissa or JpxPixelFormat.Exponent)
                        throw new JpxException("JPX: Mantisse und Exponent aus einer Palette werden nicht unterstützt");
                    paletteFormats[column] = format;
                }
                else if (component < formats.Length) formats[component] = format;
            }
            else if (channel < formats.Length) formats[channel] = format;
        }
        return (formats, paletteFormats);
    }

    /// <summary>
    /// The channels of the first compositing layer and which of them are colours: each channel a component directly or a palette column through
    /// the Component Mapping box (ITU-T T.800, I.5.3.4, I.5.3.5); the colour channels in the order of their association, the opacity apart, as
    /// the Channel Definition box says (I.5.3.6) — or the Opacity box of the first compositing layer, which says the same in short: the last
    /// channel is opacity (type 0) or premultiplied opacity (type 1), the others are colours in their order; a chroma key (type 2) is ignored
    /// in PDF (ITU-T T.801, M.11.7.6; ISO 32000-2, 7.4.9). Without either, /SMaskInData and one channel more than the colour: the last is the
    /// opacity the image dictionary announces, for all colour channels (ISO 32000-2, 7.4.9; docs/FEHLERGEDAECHTNIS.md, No. 996). The decoder
    /// draws by this and the colour of the file is chosen for it (<see cref="FileColour"/>), so the image, its information and its PDF/A copy
    /// count the same colour channels.
    /// </summary>
    /// <param name="box">The boxes of the file.</param>
    /// <param name="components">The number of components the codestream hands out.</param>
    /// <param name="applyPalette">False where the PDF page supplies the palette itself (/Indexed): the indices stay one channel.</param>
    /// <param name="smaskInData">/SMaskInData of the image dictionary (0, 1 or 2).</param>
    /// <param name="declaredComponents">The number of components of the image's /ColorSpace; null without one.</param>
    /// <returns>The channels and their roles.</returns>
    internal static JpxChannelLayout Layout(JpxBoxes box, int components, bool applyPalette, int smaskInData, int? declaredComponents)
    {
        var channels = new List<(int Component, int PaletteColumn)>();
        if (box.Palette is { } palette && box.Mapping is { Count: > 0 } mapping && applyPalette)
        {
            // S-A A136: a channel that names a component the codestream does not have takes the last one (reported in DecodePlanes)
            foreach (var (component, type, column) in mapping)
                channels.Add((Math.Min(component, components - 1), type == 1 && column < palette.Columns ? column : -1));
        }
        else if (box.Mapping is { Count: > 0 } direct && !applyPalette)
        {
            // The PDF page supplies the palette itself (/Indexed): keep the indices unchanged
            channels.Add((Math.Min(direct[0].Component, components - 1), -1));
        }
        else
        {
            for (var c = 0; c < components; c++) channels.Add((c, -1));
        }

        var colourChannels = Enumerable.Range(0, channels.Count).ToList();
        var alpha = -1;
        var premultiplied = false;
        var opacityChannels = new HashSet<int>();
        var severalOpacities = false;
        List<(int Channel, int Type, int Association)>? definitions = box.OpacityType is 0 or 1 && channels.Count >= 2
            ? [.. Enumerable.Range(0, channels.Count - 1).Select(i => (i, 0, i + 1)), (channels.Count - 1, box.OpacityType.Value + 1, 0)]
            : box.Definitions;
        if (definitions is not { Count: > 0 } && smaskInData is 1 or 2 && applyPalette && OpacityLast(channels.Count, declaredComponents, box.Colours))
            definitions = [.. Enumerable.Range(0, channels.Count - 1).Select(i => (i, 0, i + 1)), (channels.Count - 1, smaskInData, 0)];
        if (definitions is { Count: > 0 } defs)
        {
            var colours = new List<(int Channel, int Association)>();
            var opacityFor = new HashSet<int>();
            foreach (var (channel, type, association) in defs)
            {
                if (channel >= channels.Count) continue;
                if (type == 0) colours.Add((channel, association == 0 ? int.MaxValue : association));
                else if (type is 1 or 2)
                {
                    // a channel may have several descriptions (ITU-T T.800, I.5.3.6): it is one opacity channel for all the colours it names
                    opacityChannels.Add(channel);
                    if (alpha < 0 || alpha == channel) opacityFor.Add(association);
                    if (alpha >= 0) continue;
                    alpha = channel;
                    premultiplied = type == 2;
                }
            }
            severalOpacities = opacityChannels.Count > 1
                               || opacityChannels.Count == 1 && !opacityFor.Contains(0) && colours.Exists(c => !opacityFor.Contains(c.Association));
            if (colours.Count > 0) colourChannels = [.. colours.OrderBy(c => c.Association).Select(c => c.Channel)];
            else colourChannels.Remove(alpha);
        }
        return new JpxChannelLayout(channels, definitions, colourChannels, alpha, premultiplied, opacityChannels, severalOpacities);
    }

    /// <summary>
    /// How each colour channel is a number (ITU-T T.801, Table M.24bis): signed or not — a component by Ssiz, a palette column by Bi, both alike
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1070) —, an integer or a fixed or floating point number, and its bit depth; the colour specifications map
    /// signed channels from them (<see cref="Choose"/>).
    /// </summary>
    /// <param name="box">The boxes of the file (its palette).</param>
    /// <param name="output">The components the codestream hands out.</param>
    /// <param name="channels">The channels (<see cref="Layout"/>).</param>
    /// <param name="colourChannels">The colour channels among them.</param>
    /// <param name="formats">The format per component (<see cref="FormatsOf"/>).</param>
    /// <param name="paletteFormats">The format per palette column.</param>
    /// <param name="combined">Whether a component is a mantissa put together with its exponent: a number of 0 … 1 as an unsigned level of 16 bits.</param>
    /// <returns>One form per colour channel.</returns>
    private static JpxChannelForm[] Forms(JpxBoxes box, JpxComponent[] output, List<(int Component, int PaletteColumn)> channels, List<int> colourChannels,
        int[] formats, Dictionary<int, int> paletteFormats, Func<int, bool> combined) =>
        [.. colourChannels.Select(ch =>
        {
            var (c, column) = channels[ch];
            if (column >= 0)
                return new JpxChannelForm(box.Palette!.Signed(column), JpxPixelFormat.IsNumber(paletteFormats.GetValueOrDefault(column)),
                    box.Palette.Depth(column));
            if (combined(c)) return new JpxChannelForm(false, true, 16);
            return new JpxChannelForm(output[c].Signed, JpxPixelFormat.IsNumber(formats[c]), Math.Min(output[c].Precision, MaxDepth));
        })];

    /// <summary>
    /// The colour a JPEG 2000 file gives its image, from its boxes and the main header of its codestream (<see cref="JpxCodestream.ParseHeader"/>
    /// — also where the decoder refuses the code-blocks of the extended capabilities of ISO/IEC 15444-15), without decoding it: the colour
    /// specification the decoder chooses (<see cref="Choose"/>: the supported one of the highest precedence and best approximation that fits;
    /// ITU-T T.801, M.11.7.2; ISO 32000-2, 7.4.9) for the colour channels it draws (<see cref="Layout"/>, the exponent channels of the Pixel
    /// Format box are none). The one place that decides which specification counts and how many colour channels there are — for the image as
    /// drawn, its information and its PDF/A copy; before, the image information named the first specification of the JP2 Header box, and the
    /// PDF/A copy counted every channel as a colour and, of several specifications none of which was marked with APPROX 1, took the first, so
    /// either could name another colour than the image was drawn in (docs/FEHLERGEDAECHTNIS.md, No. 1545). The colour is taken as encoded,
    /// not adapted to viewing conditions other than the reference conditions of its space (PIMA 7667, 4.3.4; S-B B84).
    /// </summary>
    /// <param name="data">The JPEG 2000 data, a JP2/JPX file or a bare codestream (its start up to the main header of the codestream is enough).</param>
    /// <param name="smaskInData">/SMaskInData of the image dictionary (0, 1 or 2), as the decoder takes it.</param>
    /// <returns>The colour, the specification it comes from (null where none counts: the colour by the number of channels), the number of
    /// colour channels and the specifications in effect in the order the decoder considers them; null where the data cannot be read that far.</returns>
    internal static JpxFileColour? FileColour(byte[] data, int smaskInData = 0)
    {
        try
        {
            var box = JpxBoxes.Read(data);
            var output = JpxCodestream.ParseHeader(box.Data, box.Start, box.End).Output;
            if (output.Length == 0) return null;
            var layout = Layout(box, output.Length, applyPalette: true, smaskInData, declaredComponents: null);
            var (formats, paletteFormats) = FormatsOf(box, output.Length);
            bool Combined(int c) => JpxPixelFormat.Kind(formats[c]) is JpxPixelFormat.Mantissa or JpxPixelFormat.Exponent;
            var colours = layout.ColourChannels.Where(ch => layout.Channels[ch].PaletteColumn >= 0
                                                            || JpxPixelFormat.Kind(formats[layout.Channels[ch].Component]) != JpxPixelFormat.Exponent).ToList();
            if (colours.Count is 0 or > MaxChannels) return null;
            var forms = Forms(box, output, layout.Channels, colours, formats, paletteFormats, Combined);
            foreach (var spec in box.Colours)
                if (Choose([spec], colours.Count, forms).Color is var colour and not JpxColor.Unknown)
                    return new JpxFileColour(colour, spec, colours.Count, box.Colours);
            return new JpxFileColour(JpxColor.Unknown, null, colours.Count, box.Colours);
        }
        catch (Exception e) when (e is JpxException or IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            return null;
        }
    }

    // ---- Colour specifications (ITU-T T.800, I.5.3.3; ITU-T T.801, M.11.7.2–M.11.7.4)

    /// <summary>
    /// The colour of <paramref name="n"/> colour channels: the first of <paramref name="specs"/> (best first) that is supported and fits them —
    /// the JPX baseline set of ITU-T T.801, M.9.2.4, that ISO 32000-2, 7.4.9 requires, except CIEJab, which PDF excludes; also CMYK (which
    /// PDF allows) and the two bi-level spaces; and the Parameterized specification with the ITU-T H.273 codes it can read (M.11.7.3.4). Map:
    /// per colour channel the raw value → 8 bits where the space needs more than stretching; Parameterized: the channels of a pixel together.
    /// <paramref name="forms"/>: how each colour channel is a number (signed, fixed or floating point, depth), for the mapping of M.11.7.2.
    /// </summary>
    internal static (JpxColor Color, byte[]? Icc, JpxLab? Lab, Func<int, int, int, int, byte>? Map, JpxParameterized? Parameterized) Choose(
        IReadOnlyList<JpxColourSpec> specs, int n, JpxChannelForm[]? forms = null)
    {
        // signed channels of sRGB and sRGB-grey (ITU-T T.801 M.11.7.2 sentence 16; ITU-T T.800 I.5.3.3 sentences 13 and 14): from the value of no light,
        // Dzero = Lzero = 0 — d = Dmax·x / MAX, MAX = 2^(n−1) − 1 (Table M.24bis; a signed fixed or floating point channel came as 16 bits of
        // the same coding, MAX standing for 1.0), the negative values below black. Before they were shown shifted by half their range, 0 as
        // mid-grey (docs/FEHLERGEDAECHTNIS.md, No. 1066). The mapping is that of ITU-T T.801 (06/2021); the edition ISO 32000-2 refers to
        // sets none (S-B B86)
        var fromZero = forms is not null && forms.Any(f => f.Signed) ? (Func<int, int, int, int, byte>)((k, v, b, _) =>
            k < forms.Length && forms[k].Signed ? FromZero(v, b) : Stretch(v, b)) : null;
        foreach (var spec in specs)
        {
            switch (spec.Method)
            {
                case 1:
                    switch (spec.EnumCs, n)
                    {
                        case (16, 3): return (JpxColor.Rgb, null, null, fromZero, null);               // sRGB
                        case (17, 1): return (JpxColor.Gray, null, null, fromZero, null);              // sRGB-grey
                        // sYCC, e-sYCC (PIMA 7667, Annex B; No. 944), e-sRGB, YCbCr(2), YCbCr(1), YCbCr(3), YPbPr(1125/60), YPbPr(1250/50): read
                        // in double precision by Assemble, as the Parameterized specification (docs/FEHLERGEDAECHTNIS.md, No. 1057, No. 1071)
                        case (18 or 24 or 20 or 3 or 1 or 4 or 22 or 23, 3):
                            var enumerated = JpxParameterized.Enumerated(spec.EnumCs)!;
                            var (enumeratedSpace, enumeratedProfile) = enumerated.Space(n);
                            return (enumeratedSpace, enumeratedProfile, null, null, enumerated);
                        case (21, 3): return (JpxColor.Icc, CalibratedProfile.RommRgb(), null, null, null);  // ROMM-RGB
                        case (14, 3):                                                                  // CIELab
                            var (lab, labMap) = Lab(spec.Parameters, forms);
                            return (JpxColor.Lab, null, lab, labMap, null);
                        case (12, 4): return (JpxColor.Cmyk, null, null, null, null);                  // CMYK
                        // ITU-T T.801, Table M.25 (decided on 23.11.2026; before passed over): YCbCr(2) full range with the matrix of ITU-R BT.601 — the same
                        // conversion as sYCC; YCbCr(1) and YCbCr(3) in the limited range of ITU-R BT.601 (Y 16–235, Cb and Cr 16–240 at 8 bits,
                        // scaled with the bits), the same matrix (both above); CMY inverted (0 no ink, 2^BPS − 1 full ink); YCCK as YCbCr(2)
                        // of the inverted C, M, Y, K unchanged — in double precision like sYCC, without the 8-bit fixed point step it had
                        // before (No. 1072). Their signed channels stay shifted by half the range: the colour of no light has no unique values
                        // in them (CMY: Dmax itself; CMYK and YCCK: full ink of every kind or black alone), so M.11.7.2 gives no Dzero
                        case (11, 3): return (JpxColor.Rgb, null, null, (_, v, b, _) => (byte)(255 - Stretch(v, b)), null);   // CMY
                        case (13, 4): return (JpxColor.Cmyk, null, null, null, JpxParameterized.Enumerated(13));               // YCCK
                        // scRGB (25), linear, after the ICC Colour Encoding Registry (decided on 23.11.2026; before passed over, No. 1071):
                        // 16-bit codes and fixed or floating point channels, read in double precision by Assemble — other channels are
                        // passed over, the next specification counts (JpxParameterized.Enumerated; S-B B53)
                        case (25, 3) when ScRgbFits(forms):
                            var scrgb = JpxParameterized.Enumerated(25)!;
                            var (scrgbSpace, scrgbProfile) = scrgb.Space(n);
                            return (scrgbSpace, scrgbProfile, null, null, scrgb);
                        case (15, 1): return (JpxColor.Gray, null, null, null, null);                  // bi-level(2): 1 is white
                        case (0, 1): return (JpxColor.Gray, null, null, (_, v, b, _) => (byte)(255 - Stretch(v, b)), null);   // bi-level: 1 is black
                        // not read, the next specification counts: PhotoYCC (9) — its encoding is given only in Kodak's Photo CD documents
                        // (ITU-T T.801, Table M.25: Part No. DC1200R, PCD045), which are not at hand;
                        // scRGB grey (26) — Table M.25 refers to IEC 61966-2-2
                        // for it, which is not at hand, and the ICC Colour Encoding Registry, which fixes scRGB itself, does not register a
                        // grey: neither its codes nor whether it is linear or non-linear are known — so it is not guessed
                    }
                    break;
                case 2 or 3 when spec.Profile is { } icc && IccProfile.Parse(icc) is { } profile && profile.Channels == n:
                    return (JpxColor.Icc, icc, null, null, null);
                // ITU-T H.273 codes (decided on 23.11.2026; before passed over): read in double precision by Assemble, written with the
                // sRGB tone curve; codes that are not applicable give way to the next specification
                case 5 when JpxParameterized.Fits(n) && JpxParameterized.Read(spec.Parameters) is { } parameterized:
                    var (space, profileOfPrimaries) = parameterized.Space(n);
                    return (space, profileOfPrimaries, null, null, parameterized);
            }
        }
        return (JpxColor.Unknown, null, null, null, null);
    }

    /// <summary>
    /// Whether the colour channels can be read as scRGB (<see cref="JpxParameterized.Enumerated"/>, value 25): each an unsigned integer of 16
    /// bits or a fixed or floating point number — the encodings the ICC Colour Encoding Registry fixes. Without the forms (the count of
    /// channels alone, <see cref="OpacityLast"/>) the three channels fit.
    /// </summary>
    private static bool ScRgbFits(JpxChannelForm[]? forms) =>
        forms is null || forms.Length == 3 && forms.All(f => f.Number || !f.Signed && f.Depth == 16);

    /// <summary>
    /// Whether fixed and floating point channels are kept as the numbers they are besides their levels of 0 … 1 (<see cref="JpxPlanes.Numbers"/>):
    /// for an image with an scRGB colour specification, whose numbers are linear light up to 7.5 and down to −0.5. Every other image is stored
    /// as before.
    /// </summary>
    internal static bool KeepsNumbers(JpxBoxes box) => box.Colours.Any(s => s is { Method: 1, EnumCs: 25 });

    /// <summary>⌈log2 m⌉ for m ≥ 1 (Equation M-18); 0 for m below 2.</summary>
    private static int CeilLog2(long m) => m <= 1 ? 0 : 64 - (int)long.LeadingZeroCount(m - 1);

    /// <summary>
    /// A signed channel from its value of no light 0 (ITU-T T.801 M.11.7.2: d = Dzero + (Dmax − Dzero)·x / MAX with Dzero 0): the sample of
    /// <paramref name="bits"/> bits shifted by half its range (Store) → x, 8 bits = 255·x / (2^(bits−1) − 1), the negative values 0.
    /// </summary>
    internal static byte FromZero(int value, int bits)
    {
        var half = Math.ScaleB(1.0, bits - 1);
        return (byte)Math.Round(Math.Clamp(value - half, 0, Math.Max(1, half - 1)) * 255 / Math.Max(1, half - 1));
    }

    /// <summary>
    /// CIELab (ITU-T T.801, M.11.7.4.1, Equation M-18 solved for L*, a*, b*): L* = RL·(N − 2^⌈log2 MAX⌉·OL / 2^n) / MAX, a* and b* the same
    /// with their range and offset, n the bit depth of the channel; MAX after Table M.24bis — 2^n − 1 for unsigned and 2^(n−1) − 1 for signed
    /// integers, 1.0 for fixed and floating point numbers. So an offset counts as itself for unsigned integers, as half of it for signed ones
    /// and as O / 2^n of 1.0 for numbers. Without parameters the ranges 100, 170, 200 and the offsets of Table M.29bis: 0, 2^(n−1),
    /// 2^(n−2) + 2^(n−3) for unsigned channels, 0 for signed ones; under D50. Written in the encoding of <see cref="JpxColor.Lab"/>: a* and b*
    /// over the range the codes of their channel span, at least −128 to 127, which the map notes in <see cref="JpxLab.Range"/> — before values
    /// beyond ±128 were cut (docs/FEHLERGEDAECHTNIS.md, No. 1553).
    /// Before signed channels were read like unsigned ones (docs/FEHLERGEDAECHTNIS.md, No. 974); before 23.11.2026 an offset given in EP counted
    /// in full on signed integers, and as an integer on numbers (No. 1068), and signed numbers lost their negative half (No. 1067).
    /// </summary>
    private static (JpxLab Lab, Func<int, int, int, int, byte> Map) Lab(byte[]? ep, JpxChannelForm[]? forms = null)
    {
        uint[]? fields = ep is { Length: >= 24 } ? [.. Enumerable.Range(0, 6).Select(i => U32(ep, i * 4))] : null;
        var lab = new JpxLab(Illuminant(ep is { Length: >= 28 } ? U32(ep, 24) : 0x00443530), [-128, 127, -128, 127]);
        return (lab, (k, value, bits, down) =>
        {
            var v = Value(k, value, bits, down);
            if (k == 0) return (byte)Math.Clamp(Math.Round(v * 255 / 100), 0, 255);
            // a* and b* over the range their channel spans, at least −128 to 127 (docs/FEHLERGEDAECHTNIS.md, No. 1553): the values of the
            // lowest and the highest code, as the mapping rises with the code
            k = Math.Min(k, 2);
            var low = Math.Min(-128, Math.Floor(Value(k, 0, bits, down)));
            var high = Math.Max(127, Math.Ceiling(Value(k, (1 << bits) - 1, bits, down)));
            (lab.Range[2 * k - 2], lab.Range[2 * k - 1]) = (low, high);
            return (byte)Math.Clamp(Math.Round(high - low == 255 ? v - low : (v - low) * 255 / (high - low)), 0, 255);
        });

        // L*, a* or b* of channel k from its stored value
        double Value(int k, int value, int bits, int down)
        {
            var form = forms is not null && k < forms.Length ? forms[k] : new JpxChannelForm(false, false, bits + down);
            k = Math.Min(k, 2);
            double range = fields?[2 * k] ?? k switch { 0 => 100, 1 => 170, _ => 200 };
            // the stored sample and MAX in its units (Table M.24bis): a signed sample came shifted by half its range (Store, JpxPalette) — N is
            // the value less that half; a number came as a level whose top (unsigned) or top above the middle (signed) is 1.0
            var half = Math.ScaleB(1.0, bits - 1);
            var sample = form.Signed ? value - half : value;
            var max = Math.Max(1, form.Signed ? half - 1 : 2 * half - 1);
            // the offset O (EP or Table M.29bis), by Equation M-18 2^⌈log2 MAX⌉·O / 2^n — with MAX of n bits for an integer, 1.0 for a number
            // —, then in the units of the sample: an integer of n bits was stored with its top bits (n − bits fewer)
            var n = Math.Clamp(form.Depth, 1, MaxDepth);
            var given = fields is not null ? fields[2 * k + 1]
                : form.Signed ? 0
                : k switch { 0 => 0, 1 => Math.ScaleB(1.0, n - 1), _ => Math.ScaleB(1.0, n - 2) + Math.ScaleB(1.0, n - 3) };
            var offset = form.Number ? given / Math.ScaleB(1.0, n) * max
                : given * Math.ScaleB(1.0, CeilLog2(form.Signed ? (1L << (n - 1)) - 1 : (1L << n) - 1) - n) / Math.ScaleB(1.0, Math.Max(0, n - bits));
            return (sample - offset) * range / max;
        }
    }

    /// <summary>
    /// The white point (CIE XYZ, 2° observer, Y = 1) of the illuminant field IL (ITU-T T.801, Table M.29; ITU-T T.4, Annex E): a standard
    /// illuminant, or „CT“ with a colour temperature (CIE daylight locus, 4 000–25 000 K); anything else D50.
    /// </summary>
    internal static double[] Illuminant(uint il)
    {
        if (!KnownIlluminant(il)) return [0.96422, 1, 0.82521];
        switch (il)
        {
            case 0x00443530: return [0.96422, 1, 0.82521];   // D50
            case 0x00443635: return [0.95047, 1, 1.08883];   // D65
            case 0x00443735: return [0.94972, 1, 1.22638];   // D75
            case 0x00005341: return [1.09850, 1, 0.35585];   // A
            case 0x00005343: return [0.98074, 1, 1.18232];   // C
            case 0x00004632: return [0.99186, 1, 0.67393];   // F2
            case 0x00004637: return [0.95041, 1, 1.08747];   // F7
            case 0x00463131: return [1.00962, 1, 0.64350];   // F11
        }
        if (il >> 16 == 0x4354 && (il & 0xFFFF) is var t)
        {
            double k = t, x = t <= 7000
                ? -4.6070e9 / (k * k * k) + 2.9678e6 / (k * k) + 0.09911e3 / k + 0.244063
                : -2.0064e9 / (k * k * k) + 1.9018e6 / (k * k) + 0.24748e3 / k + 0.237040;
            var y = -3.000 * x * x + 2.870 * x - 0.275;
            return [x / y, 1, (1 - x - y) / y];
        }
        return [0.96422, 1, 0.82521];
    }

    /// <summary>
    /// Whether <see cref="Illuminant"/> knows the illuminant field IL: one of its standard illuminants, or „CT“ from 4 000 to 25 000 K.
    /// </summary>
    internal static bool KnownIlluminant(uint il) =>
        il is 0x00443530 or 0x00443635 or 0x00443735 or 0x00005341 or 0x00005343 or 0x00004632 or 0x00004637 or 0x00463131
        || il >> 16 == 0x4354 && (il & 0xFFFF) is >= 4000 and <= 25000;

    private static uint U32(byte[] d, int i) => (uint)(d[i] << 24 | d[i + 1] << 16 | d[i + 2] << 8 | d[i + 3]);

    /// <summary>
    /// The raw indices for an /Indexed colour space of the page (up to 255) — with its /Decode mapped as ISO 32000-2, 8.9.5.2 asks, with the
    /// bits of the JPEG 2000 component (Table 90: [0 2^n − 1] by default): a /ColorSpace is present, so /Decode counts for JPEG 2000 too
    /// (7.4.9). Before /Decode was passed over for /Indexed (S-A A78; docs/FEHLERGEDAECHTNIS.md, No. 945). Display and blacking out read
    /// the same mapped indices.
    /// </summary>
    private static byte[] RawTable(int bits, double[]? decode = null)
    {
        var table = new byte[1 << bits];
        var max = (1 << bits) - 1;
        for (var v = 0; v < table.Length; v++)
            table[v] = decode is [var low, var high, ..] && max > 0
                ? (byte)Math.Clamp(Math.Round(low + v * (high - low) / max), 0, 255)
                : (byte)Math.Min(v, 255);
        return table;
    }

    /// <summary>Runs over the rows [0, rows); from 64 K values on, distributed over the cores.</summary>
    private static void Rows(int rows, long values, Action<int> body)
    {
        if (values < 1 << 16)
        {
            for (var y = 0; y < rows; y++) body(y);
            return;
        }
        Parallel.For(0, rows, body);
    }
}

/// <summary>
/// CIELab as the decoder writes it (ITU-T T.801, M.11.7.4.1): the white point (CIE XYZ, Y = 1) and the range of a* and b* (a* min, max, b* min,
/// max) its 8-bit codes span — −128 to 127, wider where the codes of a channel reach beyond; the map that writes the codes sets it.
/// </summary>
internal sealed record JpxLab(double[] White, double[] Range);

/// <summary>Decoded components at output size (raw values up to 16 bits), before palette and channel mapping.</summary>
internal sealed record JpxPlanes(JpxCodestream Codestream, JpxBoxes Boxes, ushort[][] Planes, int[] PlaneWidth, int[] PlaneHeight, long[] PlaneX0,
    long[] PlaneY0, int Width, int Height, int Reduce, bool Truncated)
{
    /// <summary>Memory budget of decoding; assembly continues to count against it.</summary>
    public JpxDecodeState Budget { get; init; } = null!;

    /// <summary>The pixel format of each component (ITU-T T.801, M.11.7.8); 0 for integers.</summary>
    public int[] Formats { get; init; } = [];

    /// <summary>The pixel format of palette columns, by column.</summary>
    public Dictionary<int, int> PaletteFormats { get; init; } = [];

    /// <summary>The integers of mantissa and exponent components (null for the others), for <c>Assemble</c> to put each pair together.</summary>
    public int[]?[] Raw { get; init; } = [];

    /// <summary>
    /// The numbers of fixed and floating point components as they are, beyond 0 … 1 too (null for the others, and for every image without an
    /// scRGB colour specification; see <see cref="JpxDecoder.KeepsNumbers"/>).
    /// </summary>
    public float[]?[] Numbers { get; init; } = [];
}

/// <summary>
/// How the values of a colour channel are numbers (ITU-T T.801, M.11.7.2, Table M.24bis): signed or not (Ssiz of a component, Bi of a
/// palette column), a fixed or floating point number (Pixel Format box; MAX 1.0) or an integer (MAX 2^n − 1, signed 2^(n−1) − 1), and the bit
/// depth n of the channel.
/// </summary>
internal readonly record struct JpxChannelForm(bool Signed, bool Number, int Depth);

/// <summary>The channels of the first compositing layer and their roles (<see cref="JpxDecoder.Layout"/>).</summary>
/// <param name="Channels">Per channel the component and, through the palette, the column (−1: the component directly).</param>
/// <param name="Definitions">The channel definitions that count (Channel Definition box, Opacity box or /SMaskInData); null without.</param>
/// <param name="ColourChannels">The colour channels in the order of their colours.</param>
/// <param name="Alpha">The opacity channel; −1 without.</param>
/// <param name="Premultiplied">Whether the opacity is premultiplied.</param>
/// <param name="OpacityChannels">Every channel described as opacity.</param>
/// <param name="SeveralOpacities">More than one opacity channel, or one for a single colour of several (ISO 32000-2, 7.4.9 allows one for all).</param>
internal sealed record JpxChannelLayout(List<(int Component, int PaletteColumn)> Channels, List<(int Channel, int Type, int Association)>? Definitions,
    List<int> ColourChannels, int Alpha, bool Premultiplied, HashSet<int> OpacityChannels, bool SeveralOpacities);

/// <summary>The colour of a JPEG 2000 file as the decoder draws it (<see cref="JpxDecoder.FileColour"/>).</summary>
/// <param name="Color">The colour space; <see cref="JpxColor.Unknown"/> where no specification counts and the number of channels decides.</param>
/// <param name="Spec">The colour specification it comes from; null where none counts.</param>
/// <param name="Channels">The number of colour channels.</param>
/// <param name="Specs">The colour specifications in effect — of the first compositing layer, else of the JP2 Header box — by precedence,
/// approximation and order, as the decoder considers them.</param>
internal sealed record JpxFileColour(JpxColor Color, JpxColourSpec? Spec, int Channels, IReadOnlyList<JpxColourSpec> Specs);

/// <summary>One Colour Specification box (ITU-T T.800, I.5.3.3; ITU-T T.801, M.11.7.2).</summary>
/// <param name="Method">METH: 1 enumerated, 2 restricted ICC, 3 any ICC, 4 vendor, 5 parameterized.</param>
/// <param name="Precedence">PREC (signed).</param>
/// <param name="Approx">APPROX: 1 accurate … 4 poor; 0 in JP2.</param>
/// <param name="EnumCs">EnumCS of the enumerated method.</param>
/// <param name="Parameters">EP of the enumerated method (CIELab); METHDAT of the parameterized method; null without.</param>
/// <param name="Profile">The ICC profile of the ICC methods.</param>
/// <param name="Order">Position in the file.</param>
internal sealed record JpxColourSpec(int Method, int Precedence, int Approx, uint EnumCs, byte[]? Parameters, byte[]? Profile, int Order);

/// <summary>One box as its header gives it (ITU-T T.800, I.4; <see cref="JpxBoxes.Next"/>).</summary>
/// <param name="Type">TBox.</param>
/// <param name="At">Where the box begins (its LBox).</param>
/// <param name="Start">Where its contents begin: behind LBox and TBox, and behind XLBox where LBox is 1.</param>
/// <param name="End">Where it ends; the end of the range where its length reaches beyond it or cannot be.</param>
/// <param name="LengthField">Where its length is written and in how many bytes (4: LBox, 8: XLBox); null with LBox 0, which gives none.</param>
/// <param name="ToEnd">LBox 0: the box reaches to the end of the range.</param>
/// <param name="Fault">LBox 2 to 7, XLBox below 16, or a length beyond the end of the range: the box is cut to that end.</param>
internal readonly record struct JpxBox(uint Type, int At, int Start, int End, (int Position, int Size)? LengthField, bool ToEnd, bool Fault);

/// <summary>The Image Header box (ITU-T T.800, I.5.3.1, Table I.5) as far as it is read.</summary>
/// <param name="Components">NC: the number of components.</param>
/// <param name="Depth">BPC as stored: bit 7 signed, the lower bits the depth less 1; 255 where the depths differ (Bits Per Component box).</param>
/// <param name="Compression">C: the compression type (7 for a JPEG 2000 codestream); −1 where the box ends before it.</param>
internal readonly record struct JpxImageHeader(int Components, int Depth, int Compression);

/// <summary>
/// JP2/JPX wrapper (ITU-T T.800, Annex I; ITU-T T.801, Annex M, as far as JPX baseline needs it, M.9.2): where the first codestream lies
/// (a Contiguous Codestream box or a Fragment Table box), and for the first compositing layer the colour specifications, palette, component
/// mapping, channel definition and opacity.
/// </summary>
internal sealed class JpxBoxes
{
    private const uint Jp2c = 0x6A703263, Jp2h = 0x6A703268, Jpch = 0x6A706368, Jplh = 0x6A706C68, Grp = 0x67727020, Cgrp = 0x63677270, Colr = 0x636F6C72, Pclr = 0x70636C72,
        Cmap = 0x636D6170, Cdef = 0x63646566, Opct = 0x6F706374, Ftbl = 0x6674626C, Flst = 0x666C7374, Cref = 0x63726566, Pxfm = 0x7078666D, Rreq = 0x72726571,
        Ihdr = 0x69686472, Bpcc = 0x62706363, SignatureBox = 0x6A502020, FileType = 0x66747970, Mdat = 0x6D646174;

    /// <summary>The array the codestream lies in: the data itself, or its fragments put together.</summary>
    public byte[] Data = [];
    public int Start;
    public int End;

    /// <summary>The colour specifications of the first compositing layer, best first: precedence, then approximation, then file order.</summary>
    public List<JpxColourSpec> Colours = [];
    public JpxPalette? Palette;
    public List<(int Component, int Type, int Column)>? Mapping;
    public List<(int Channel, int Type, int Association)>? Definitions;

    /// <summary>Otyp of the Opacity box of the first compositing layer (ITU-T T.801, M.11.7.6); null without.</summary>
    public int? OpacityType;

    /// <summary>The Pixel Format box of the JP2 Header box or the first compositing layer (ITU-T T.801, M.11.7.8): channel → format, only
    /// the formats other than integers; null without.</summary>
    public Dictionary<int, int>? PixelFormats;

    /// <summary>The Image Header box of the first codestream (ITU-T T.800, I.5.3.1; ITU-T T.801, M.11.6); null without one.</summary>
    public JpxImageHeader? ImageHeader;

    /// <summary>The Bits Per Component box of the first codestream (ITU-T T.800, I.5.3.2): one byte per component, coded as BPC; null without one.</summary>
    public byte[]? ComponentDepths;

    /// <summary>What the Reader Requirements box asks for to display the image and the decoder lacks (ITU-T T.801, M.6.3); empty without one.</summary>
    public int[] MissingFeatures = [];

    /// <summary>The contents of the Reader Requirements box, for its evaluation once the colour is chosen (scRGB, <see cref="JpxRequirements.ScRgb"/>);
    /// null without one.</summary>
    public byte[]? Requirements;

    /// <summary>
    /// A box had a reserved or invalid value the decoder reads past (docs/FEHLERGEDAECHTNIS.md, No. 1050): a reserved box length (LBox 2 to 7,
    /// ITU-T T.800, I.4), a palette column deeper than 38 bits (Table I.13), a component mapping type MTYP of 2 to 255 (Table I.14) or a component the
    /// codestream does not have (CMPi), a colour channel without an associated colour (Tables I.16, I.17: type 0 with association 2^16 − 1), a
    /// colour specification method other than 1 and 2 in a JP2 file (Table I.9), a reserved one (0, 6 to 255) in a JPX file (ITU-T T.801 Table M.22;
    /// see <see cref="ColourSpec"/>). The image is shown as before, and counts as damaged.
    /// </summary>
    public bool Damaged;

    /// <summary>
    /// Whether the file is a JP2 file and not a JPX file: brand „jp2 “ in the File Type box, and „jpx “ not among its compatible brands
    /// (ITU-T T.800 I.5.2; a JPX file lists „jpx “, ITU-T T.801 M.2.1). Only there are the colour specification methods of ITU-T T.801 reserved.
    /// </summary>
    private bool _plainJp2;

    /// <summary>The file is a JP2 file and not a JPX file (<see cref="_plainJp2"/>).</summary>
    internal bool PlainJp2File => _plainJp2;

    private const uint Jp2Brand = 0x6A703220, JpxBrand = 0x6A707820;

    public static JpxBoxes Read(byte[] data)
    {
        var boxes = new JpxBoxes { Data = data, Start = 0, End = data.Length };
        // S-A A75: a bare codestream without the JP2/JPX wrapper is read as it is, as common readers show it
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0x4F) return boxes;
        // neither a codestream (SOC) nor a JP2/JPX file whose boxes name one: no image, as ISO 32000-2, 7.4.9 and the three reference readers
        // have it — before, the first 4 KB were searched for the start of a codestream behind other bytes or a damaged wrapper, and PDF-Knead
        // showed an image no other reader showed; no file of the collections needs it (S-A A11; docs/FEHLERGEDAECHTNIS.md, No. 939)
        // a JP2/JPX file begins with the signature box and the file type box (ITU-T T.800, I.5.1, I.5.2); without them the three
        // reference readers show no image, and PDF-Knead read the boxes anyway (S-A A112; docs/FEHLERGEDAECHTNIS.md, No. 970)
        if (!Signed(data)) throw new JpxException("JPX: keine JP2-Datei (Signatur- oder Dateityp-Box fehlt)");
        boxes._plainJp2 = PlainJp2(data);
        if (!boxes.ReadFile(data)) throw new JpxException("JPX: kein Datenstrom");
        return boxes;
    }

    /// <summary>The fixed signature box of 12 bytes first, the file type box right after it (ITU-T T.800, I.5.1, I.5.2).</summary>
    private static bool Signed(byte[] d) =>
        d.Length >= 20 && U32(d, 0) == 12 && U32(d, 4) == 0x6A502020 && U32(d, 8) == 0x0D0A870A && U32(d, 16) == 0x66747970;

    /// <summary>
    /// Brand „jp2 “ and no „jpx “ among the compatible brands of the File Type box right behind the signature (<see cref="Signed"/>): BR at
    /// byte 20, CL from byte 28 to the end of the box (ITU-T T.800, I.5.2, Table I.3). A box length below its 16 fixed bytes (also 0 and 1)
    /// gives no list.
    /// </summary>
    private static bool PlainJp2(byte[] d)
    {
        if (d.Length < 24 || U32(d, 20) != Jp2Brand) return false;
        long length = U32(d, 12);
        var end = length < 16 ? 28 : (int)Math.Min(d.Length, 12 + length);
        for (var i = 28; i + 4 <= end; i += 4)
            if (U32(d, i) == JpxBrand) return false;
        return true;
    }

    private static uint U32(byte[] d, int i) => (uint)(d[i] << 24 | d[i + 1] << 16 | d[i + 2] << 8 | d[i + 3]);

    /// <summary>
    /// The box at <paramref name="pos"/> of the range [pos, end) — the one reading of box headers for every walker of a JP2/JPX file: the
    /// decoder, the PDF/A check, the image information, the cleaner and the repair of /Width and /Height. LBox and TBox, and XLBox where LBox
    /// is 1 (ITU-T T.800, I.4). LBox 0 reaches to the end of the range, in a superbox to the end of the superbox. A length that cannot be —
    /// LBox 2 to 7, XLBox below 16 — or that reaches beyond the end of the range is cut to that end and marked as a fault (S-A A134,
    /// S-A A321); what a fault means is up to the walker. Compared without adding: an XLBox near 2^63 made pos + length run over, the position
    /// jumped back and the walk never ended (docs/FEHLERGEDAECHTNIS.md, No. 1030). Before each walker read the header itself, with its own tolerance and its own depth
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1546).
    /// </summary>
    /// <param name="d">The data.</param>
    /// <param name="pos">Where the box begins.</param>
    /// <param name="end">The end of the range the box lies in (of the data, or of the superbox).</param>
    /// <param name="box">The box.</param>
    /// <returns>False where no box header fits: fewer than 8 bytes left, or fewer than 16 with XLBox.</returns>
    internal static bool Next(ReadOnlySpan<byte> d, int pos, int end, out JpxBox box)
    {
        box = default;
        if (pos < 0 || end > d.Length || end - pos < 8) return false;
        long length = BinaryPrimitives.ReadUInt32BigEndian(d[pos..]);
        var type = BinaryPrimitives.ReadUInt32BigEndian(d[(pos + 4)..]);
        var header = 8;
        (int, int)? field = (pos, 4);
        if (length == 1)
        {
            if (end - pos < 16) return false;
            length = (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(d[(pos + 8)..]), (ulong)long.MaxValue);
            header = 16;
            field = (pos + 8, 8);
        }
        else if (length == 0)
        {
            length = end - pos;
            field = null;
        }
        var fault = length < header || length > end - pos;
        if (fault) length = end - pos;
        box = new JpxBox(type, pos, pos + header, (int)(pos + length), field, field is null, fault);
        return true;
    }

    /// <summary>
    /// The boxes in [pos, end): type and contents (<see cref="Next"/>). A box whose length cannot be or reaches beyond the end is read to the
    /// end, and marks <paramref name="owner"/> damaged (S-A A134, S-A A321), as do bytes behind the last box that form no box header
    /// (ITU-T T.800, I.2.2, I.4: the boxes fill their range up to its last byte; docs/FEHLERGEDAECHTNIS.md, No. 1461).
    /// </summary>
    private static IEnumerable<(uint Type, int Start, int End)> Children(byte[] d, int pos, int end, JpxBoxes? owner = null)
    {
        while (pos < end)
        {
            if (!Next(d, pos, end, out var box))
            {
                if (owner is not null) owner.Damaged = true;
                yield break;
            }
            if (box.Fault && owner is not null) owner.Damaged = true;
            // LBox 0 reaches to the end of the file, and a superbox around such a box has length 0 too (ITU-T T.800, I.4): one inside a
            // superbox of its own length is read to the end of that superbox, and the image is reported (S-A A321; docs/FEHLERGEDAECHTNIS.md,
            // No. 1547)
            if (box.ToEnd && end != d.Length && owner is not null) owner.Damaged = true;
            yield return (box.Type, box.Start, box.End);
            pos = box.End;
        }
    }

    /// <summary>
    /// The boxes of the top level, the contents of Grouping boxes in their place: what a Grouping box holds counts as if it stood at its level
    /// (ITU-T T.801 06/2021, M.11.25 — a box the edition ISO 32000-2 refers to does not know, S-B B76; docs/FEHLERGEDAECHTNIS.md, No. 968);
    /// nested at most eight deep.
    /// </summary>
    private IEnumerable<(uint Type, int Start, int End, int Depth)> TopLevel(byte[] d, int s, int e, int depth)
    {
        foreach (var box in Children(d, s, e, this))
        {
            if (box.Type == Grp && depth < PdfLimits.MaxJpxBoxNesting)
            {
                foreach (var inner in TopLevel(d, box.Start, box.End, depth + 1)) yield return inner;
            }
            else
            {
                yield return (box.Type, box.Start, box.End, depth);
            }
        }
    }

    /// <summary>Reads the top level; false if there is no codestream in it.</summary>
    private bool ReadFile(byte[] d)
    {
        var codestream = false;
        var firstCodestreamSeen = false;
        var header = new List<JpxColourSpec>();
        List<JpxColourSpec>? layer = null;
        List<(int, int, int)>? layerDefinitions = null;
        var firstLayer = true;
        var firstCodestreamHeader = true;
        var order = 0;
        int codestreams = 0, codestreamHeaders = 0, signatures = 0, fileTypes = 0, headers = 0;
        // the boxes of the first Codestream Header box, laid over the defaults of the JP2 Header box once all are read
        var codestreamHeader = new JpxBoxes { _plainJp2 = _plainJp2 };
        List<(int Offset, int Length)>? fragments = null;
        var media = new List<(int Start, int End)>();
        Dictionary<int, int>? layerPixelFormats = null;
        foreach (var (type, s, e, depth) in TopLevel(d, 0, d.Length, 0))
        {
            if (type is Jp2c or Ftbl) codestreams++;
            if (type == Jpch) codestreamHeaders++;
            if (type == SignatureBox) signatures++;
            if (type == FileType) fileTypes++;
            if (type == Jp2h) headers++;
            if (type == Mdat) media.Add((s, e));
            // the JP2 Header box stands at the top level of the file, never inside another box (ITU-T T.801, M.8), and in a JP2 file before the
            // codestream (ITU-T T.800, I.5.4): one inside a Grouping box, or behind the codestream, is read as before (M.11.25: the boxes of a
            // Grouping box count as if they stood at its level), and the image is reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1461)
            if (type == Jp2h && (depth > 0 || _plainJp2 && firstCodestreamSeen)) Damaged = true;
            switch (type)
            {
                // the first codestream: in a Contiguous Codestream box, or in fragments listed by a Fragment Table box, which counts the same
                // (ITU-T T.801, M.11.3); the JPX baseline file has its fragments in the file itself (M.9.2.5)
                // only the first one: when its fragments cannot be put together (a fragment in another file), no later codestream takes its
                // place — the image is the first codestream's (M.9.2.2 sentence 5; before a later Contiguous Codestream box was shown,
                // docs/FEHLERGEDAECHTNIS.md, No. 985)
                case Jp2c when !firstCodestreamSeen:
                    firstCodestreamSeen = true;
                    (Start, End, codestream) = (s, e, true);
                    break;
                case Ftbl when !firstCodestreamSeen:
                    firstCodestreamSeen = true;
                    fragments = [];
                    if (Fragments(d, s, e, parts: fragments) is { } joined) (Data, Start, End, codestream) = (joined, 0, joined.Length, true);
                    break;
                case Jp2h:
                    var once = new HashSet<uint>();
                    var position = 0;
                    var colourRun = 0;
                    foreach (var (inner, si, ei) in Children(d, s, e, this))
                    {
                        // the Colour Specification boxes of the JP2 Header box stand one behind the other (ITU-T T.800, I.5.3): ones with
                        // other boxes between them are read in their order, as before, and the image is reported (S-A A321;
                        // docs/FEHLERGEDAECHTNIS.md, No. 1557)
                        if (inner == Colr) { if (colourRun == 2) Damaged = true; colourRun = 1; }
                        else if (colourRun == 1) colourRun = 2;
                        // the Image Header box is the first box of the JP2 Header box (ITU-T T.800, I.5.3; ITU-T T.801, M.11.5): one further
                        // back is read all the same, and the image is reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1547)
                        if (inner == Ihdr && position > 0) Damaged = true;
                        position++;
                        // at most one Palette, Component Mapping and Channel Definition box in the JP2 Header box (ITU-T T.800, I.5.3.4 to
                        // I.5.3.6): a further one takes the place of the first, as before, and the image is reported (S-A A321; No. 1461)
                        if (inner is Pclr or Cmap or Cdef && !once.Add(inner)) Damaged = true;
                        ReadHeaderBox(d, inner, si, ei, header, ref order);
                    }
                    break;
                // the Reader Requirements box (ITU-T T.801, M.11.1): tested against what the decoder can do and reported, the image still shown
                // (decided on 23.11.2026; before it was passed over)
                case Rreq:
                    MissingFeatures = JpxRequirements.Missing(d, s, e);
                    Requirements = d[s..e];
                    break;
                // the Codestream Header box of the first codestream: its boxes add to those of the JP2 Header box, or take their place
                // (ITU-T T.801, M.5.2.1); the JPX baseline only forbids the same box in both (M.9.2) — before, it was passed over and a palette
                // in it was lost (docs/FEHLERGEDAECHTNIS.md, No. 968)
                case Jpch when firstCodestreamHeader:
                    firstCodestreamHeader = false;
                    foreach (var (child, cs, ce) in Children(d, s, e, this))
                        if (Resolve(d, d, child, cs, ce) is { } box)
                            codestreamHeader.ReadHeaderBox(box.Data, box.Type, box.Start, box.End, header, ref order);
                    break;
                // the first Compositing Layer Header box: its colour group replaces the colour specifications of the JP2 Header box, its channel
                // definition the default, and an Opacity box takes the place of both channel definitions (ITU-T T.801, M.11.7, M.9.2.2)
                case Jplh when firstLayer:
                    firstLayer = false;
                    int opacityBoxes = 0, definitionBoxes = 0;
                    foreach (var (child, cs, ce) in Children(d, s, e, this))
                    {
                        if (Resolve(d, d, child, cs, ce) is not { } box) continue;
                        var (inner, b, si, ei) = box;
                        switch (inner)
                        {
                            case Cgrp:
                                // its Colour Specification boxes, each also given by a Cross-Reference box (M.5.2.2, M.11.4 — the conformance file
                                // reboxing.jpx of ITU-T T.803 has one; before it was passed over, docs/FEHLERGEDAECHTNIS.md, No. 975)
                                layer ??= [];
                                foreach (var (member, sm, em) in Children(b, si, ei, this))
                                    if (Resolve(d, b, member, sm, em) is { Type: Colr } colr && ColourSpec(colr.Data, colr.Start, colr.End, order++) is { } spec)
                                        layer.Add(spec);
                                break;
                            case Opct:
                                opacityBoxes++;
                                if (ei > si) OpacityType = b[si];
                                break;
                            case Cdef:
                                definitionBoxes++;
                                layerDefinitions = Channels(b, si, ei);
                                ColourWithoutAssociation(layerDefinitions);
                                break;
                            case Pxfm:
                                layerPixelFormats = PixelFormatOf(b, si, ei);
                                break;
                        }
                    }
                    // at most one Opacity box, and none beside a Channel Definition box in the same header
                    // (ITU-T T.801 (08/2002), M.11.7 sentences 36 and 41, M.11.7.6): the Opacity box read last counts and takes the place of
                    // the channel definition, as before, and the image is reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1547)
                    if (opacityBoxes > 1 || opacityBoxes > 0 && definitionBoxes > 0) Damaged = true;
                    break;
                default:
                    // misplaced at the top level by some producers: read like inside the JP2 Header box, as the three reference readers
                    // do (S-A A111)
                    ReadHeaderBox(d, type, s, e, header, ref order);
                    break;
            }
        }
        // the boxes of the first Codestream Header box take the place of the defaults of the JP2 Header box, box by box, wherever in the file
        // either stands (ITU-T T.801 (08/2002), M.11.6 sentences 44 to 46; M.11.5 sentence 5 lets the JP2 Header box stand behind) — not
        // the box read last (docs/FEHLERGEDAECHTNIS.md, No. 1547)
        Palette = codestreamHeader.Palette ?? Palette;
        Mapping = codestreamHeader.Mapping ?? Mapping;
        Definitions = codestreamHeader.Definitions ?? Definitions;
        PixelFormats = codestreamHeader.PixelFormats ?? PixelFormats;
        ImageHeader = codestreamHeader.ImageHeader ?? ImageHeader;
        ComponentDepths = codestreamHeader.ComponentDepths ?? ComponentDepths;
        Damaged |= codestreamHeader.Damaged;
        if (layerPixelFormats is not null) PixelFormats = layerPixelFormats;
        // a Component Mapping box with a palette and only with one (ITU-T T.800, I.5.3.4, I.5.3.5), and a Codestream Header box for each
        // codestream where there are any (ITU-T T.801, M.11.6): otherwise read as before, and the image is reported (S-A A321; No. 1461)
        if ((Palette is null) != (Mapping is null) || codestreamHeaders > 0 && codestreamHeaders != codestreams) Damaged = true;
        // read as before, and the image reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1547): a second signature or file type box
        // (ITU-T T.800, I.5.1, I.5.2: one each, at the start); a JP2 Header box twice, or none in a JP2 file (ITU-T T.800, I.2.2, Table I.2 — a
        // JPX file may leave it out, ITU-T T.801, M.11.5); no image header, in the JP2 Header box or the Codestream Header box (ITU-T T.801,
        // M.11.6); no colour specification (ITU-T T.800, I.5.3) — the codestream gives size and components, the number of channels the colour
        // (ISO 32000-2, 7.4.9); a palette column a channel is mapped to that the palette does not have (ITU-T T.800, I.5.3.5: the channel is
        // read from the component, as the column were absent); the fragments of the codestream outside the Media Data boxes
        // (ITU-T T.801 (08/2002), M.4 sentence 10)
        if (signatures > 1 || fileTypes > 1 || headers > 1 || _plainJp2 && headers == 0 || ImageHeader is null) Damaged = true;
        if (Palette is { } palette && Mapping is { } mapping && mapping.Any(m => m.Type == 1 && m.Column >= palette.Columns)) Damaged = true;
        if (fragments is not null && fragments.Any(f => !media.Any(m => f.Offset >= m.Start && f.Offset + (long)f.Length <= m.End))) Damaged = true;
        var colours = layer is { Count: > 0 } ? layer : header;
        if (colours.Count == 0) Damaged = true;
        // the first colour specification of a JP2 file names sRGB, greyscale or sYCC (ITU-T T.800, I.5.3.3, Table I.10): another one, of
        // ITU-T T.801, is read as in a JPX file and the image reported, as a method of ITU-T T.801 is (S-A A150, S-A A321; No. 1547)
        if (_plainJp2 && colours.MinBy(c => c.Order) is { Method: 1, EnumCs: not (16 or 17 or 18) }) Damaged = true;
        // in a JP2 file the colour specifications count in their order and PREC and APPROX are passed over (ITU-T T.800, I.5.3.3: a JP2 reader
        // takes the first; the fields are to be written 0 and ignored) — a later one only where the one before cannot be used, as ISO 32000-2,
        // 7.4.9 asks for an unsupported profile; in a JPX file precedence, then approximation, then order (ITU-T T.801, M.11.7.2; ISO 32000-2,
        // 7.4.9). A later specification with a higher PREC does not take the place of the first in a JP2 file, as with two of the three
        // reference readers (AUS-80; docs/FEHLERGEDAECHTNIS.md, No. 1547)
        Colours = _plainJp2 ? [.. colours.OrderBy(c => c.Order)] : [.. colours.OrderByDescending(c => c.Precedence).ThenBy(c => c.Approx).ThenBy(c => c.Order)];
        if (layerDefinitions is not null) Definitions = layerDefinitions;
        if (OpacityType is not null) Definitions = null;
        return codestream && End > Start;
    }

    /// <summary>
    /// A box inside a header superbox as it counts: a Cross-Reference box stands for the box its fragments make up — Rtyp its type, the fragments
    /// its contents (of a superbox: its boxes) — within the file only (ITU-T T.801, M.9.2.6), never another Cross-Reference box (M.11.4; No. 949);
    /// null if it cannot be resolved. The offsets of the fragments count from the start of the file (M.11.3), also for a Cross-Reference box inside a
    /// box that itself came from fragments (before they were read in the copied bytes of that box). All the boxes resolved in a file together
    /// are never larger than it: a crafted file with thousands of Cross-Reference boxes over the same large range made a copy of up to the
    /// file size for each (probe of ITU-T T.801, 23.11.2026, B15).
    /// </summary>
    /// <param name="file">The whole file, where the fragments lie.</param>
    /// <param name="d">The data holding the box (the file, or the contents of a box resolved before).</param>
    private (uint Type, byte[] Data, int Start, int End)? Resolve(byte[] file, byte[] d, uint type, int s, int e)
    {
        if (type != Cref) return (type, d, s, e);
        if (e - s < 4 || U32(d, s) == Cref || Fragments(d, s + 4, e, file, file.Length - _resolvedBytes) is not { } referenced) return null;
        _resolvedBytes += referenced.Length;
        return (U32(d, s), referenced, 0, referenced.Length);
    }

    /// <summary>The bytes of all boxes resolved from Cross-Reference boxes so far (<see cref="Resolve"/>).</summary>
    private long _resolvedBytes;

    /// <summary>A box of the JP2 Header box: colour specification, palette, component mapping, channel definition.</summary>
    private void ReadHeaderBox(byte[] d, uint type, int s, int e, List<JpxColourSpec> colours, ref int order)
    {
        switch (type)
        {
            case Colr when ColourSpec(d, s, e, order++) is { } spec:
                colours.Add(spec);
                break;
            case Pclr:
                Palette = JpxPalette.Read(d, s, e);
                if (Palette is { Reserved: true } or { Incomplete: true }) Damaged = true;
                break;
            case Cmap:
                Mapping = [];
                for (var i = s; i + 4 <= e; i += 4) Mapping.Add((d[i] << 8 | d[i + 1], d[i + 2], d[i + 3]));
                // MTYP 2 to 255 is reserved (ITU-T T.800, Table I.14): the channel is read from the component directly, as with 0, and
                // reported (S-A A137);
                // a channel read directly has PCOL 0 (Table I.14): another column is passed over, and reported (S-A A321; No. 1461)
                if (Mapping.Any(m => m.Type > 1 || m.Type == 0 && m.Column != 0)) Damaged = true;
                break;
            case Cdef:
                Definitions = Channels(d, s, e);
                ColourWithoutAssociation(Definitions);
                break;
            case Pxfm:
                PixelFormats = PixelFormatOf(d, s, e);
                break;
            // the image header and the bit depths: not needed to decode (the codestream gives both), read for the PDF/A check
            // (ISO 19005-2, 6.2.8.3), which takes them from here — before it walked the boxes itself (docs/FEHLERGEDAECHTNIS.md, No. 1546)
            case Ihdr:
                if (e - s >= 11) ImageHeader = new JpxImageHeader(d[s + 8] << 8 | d[s + 9], d[s + 10], e - s >= 12 ? d[s + 11] : -1);
                // 14 bytes with the compression type 7 of a JPEG 2000 codestream (ITU-T T.800, I.5.3.1; ITU-T T.801, M.11.5.1, Table M.19):
                // a shorter box or another type before a codestream is read as before, and the image reported (S-A A321; No. 1547)
                if (e - s < 14 || d[s + 11] != 7) Damaged = true;
                break;
            case Bpcc:
                ComponentDepths = d[s..e];
                break;
        }
    }

    /// <summary>
    /// A Pixel Format box (ITU-T T.801, M.11.7.8): per channel how its bit patterns are read — integers, mantissas, exponents, fixed or
    /// floating point numbers (<see cref="JpxPixelFormat"/>); null if it names only integers, what the decoder does anyway. A reserved format
    /// is refused: its numbers would be shown with meaningless values (docs/FEHLERGEDAECHTNIS.md, No. 969). The box is one of ITU-T T.801
    /// (06/2021) that the edition ISO 32000-2 refers to does not know; it is read as the later edition defines it (S-B B85).
    /// </summary>
    private static Dictionary<int, int>? PixelFormatOf(byte[] d, int s, int e)
    {
        if (e - s < 2) return null;
        var n = d[s] << 8 | d[s + 1];
        Dictionary<int, int>? formats = null;
        for (var i = 0; i < n && s + 6 + 4 * i <= e; i++)
        {
            int channel = d[s + 2 + 4 * i] << 8 | d[s + 3 + 4 * i], format = d[s + 4 + 4 * i] << 8 | d[s + 5 + 4 * i];
            if (!JpxPixelFormat.Known(format)) throw new JpxException("JPX: Pixelformat unbekannt");
            if (format != 0) (formats ??= [])[channel] = format;
        }
        return formats;
    }

    /// <summary>
    /// A Colour Specification box; null if it is too short to say anything. In a JP2 file (<see cref="_plainJp2"/>) ITU-T T.800 Table I.9 reserves
    /// every method but 1 and 2: such a box — the ICC profile of any kind (3), a vendor method (4), the parameterized one (5) of ITU-T T.801 —
    /// is read as in a JPX file, as before, and the image counts as damaged (decided on 23.11.2026: read and report; before without a word,
    /// docs/FEHLERGEDAECHTNIS.md, No. 1061; S-A A150). In a JPX file the methods 0 and 6 to 255 are reserved (ITU-T T.801 Table M.22): such a box
    /// is passed over as the table asks — never chosen, the image unchanged — and the image counts as damaged (decided on 23.11.2026: read and
    /// report; before without a word, No. 1073; S-A A153).
    /// </summary>
    private JpxColourSpec? ColourSpec(byte[] d, int s, int e, int order)
    {
        if (e - s < 3) return null;
        int method = d[s], precedence = (sbyte)d[s + 1], approx = d[s + 2];
        if (_plainJp2 ? method is not (1 or 2) : method is not (>= 1 and <= 5)) Damaged = true;
        // APPROX 0 is not allowed in a JPX file (ITU-T T.801, M.11.7.2): ordered as before, before 1, and the image reported (S-A A321;
        // docs/FEHLERGEDAECHTNIS.md, No. 1547)
        if (!_plainJp2 && approx == 0) Damaged = true;
        // the restricted ICC method takes a monochrome or three-component matrix-based input or display profile into PCSXYZ (ITU-T T.800,
        // I.5.3.3; ITU-T T.801, M.11.7.2): another profile is read through as with method 3, as before, and the image counts as damaged
        // (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1461)
        if (method == 2 && e - s > 3 && !Restricted(d.AsSpan((s + 3)..e))) Damaged = true;
        return method switch
        {
            1 when e - s >= 7 => new JpxColourSpec(1, precedence, approx, U32(d, s + 3), e - s > 7 ? d[(s + 7)..e] : null, null, order),
            2 or 3 when e - s > 3 => new JpxColourSpec(method, precedence, approx, 0, null, d[(s + 3)..e], order),
            // Parameterized (ITU-T T.801 06/2021, M.11.7.3.4; reserved in the edition ISO 32000-2 refers to, read as the later one defines
            // it, S-B B75): METHDAT kept as the parameters, read by JpxParameterized (shorter than 7 bytes: not understood, never chosen)
            5 => new JpxColourSpec(5, precedence, approx, 0, d[(s + 3)..e], null, order),
            _ => new JpxColourSpec(method, precedence, approx, 0, null, null, order),   // not understood: kept in order, never chosen
        };
    }

    /// <summary>
    /// Whether an ICC profile is of the kind the restricted ICC method allows (ITU-T T.800, I.3.2, I.5.3.3): an input or display profile into
    /// PCSXYZ, monochrome — grey with its tone curve (grayTRCTag, „kTRC“) — or three-component matrix-based — RGB with its three colorant
    /// columns and three tone curves (ISO 15076-1, 8.3.2, 8.3.3). Another profile is read as with method 3, and the image is reported as
    /// damaged (S-A A321). Before only class, colour space and PCS were looked at, so a profile of RGB built from tables alone passed as
    /// restricted (docs/FEHLERGEDAECHTNIS.md, No. 1545).
    /// </summary>
    private static bool Restricted(ReadOnlySpan<byte> profile)
    {
        if (profile.Length < 132 || !(profile.Slice(12, 4).SequenceEqual("scnr"u8) || profile.Slice(12, 4).SequenceEqual("mntr"u8)) ||
            !profile.Slice(20, 4).SequenceEqual("XYZ "u8))
            return false;
        ReadOnlySpan<uint> grey = [0x6B545243], rgb = [0x7258595A, 0x6758595A, 0x6258595A, 0x72545243, 0x67545243, 0x62545243];
        var needed = profile.Slice(16, 4).SequenceEqual("GRAY"u8) ? grey : profile.Slice(16, 4).SequenceEqual("RGB "u8) ? rgb : [];
        if (needed.IsEmpty) return false;
        // the tag table: its count, then twelve bytes per tag beginning with the signature (ISO 15076-1, 7.3)
        var count = (long)BinaryPrimitives.ReadUInt32BigEndian(profile[128..]);
        var tags = new HashSet<uint>();
        for (long i = 0; i < count && 132 + 12 * i + 4 <= profile.Length; i++)
            tags.Add(BinaryPrimitives.ReadUInt32BigEndian(profile[(int)(132 + 12 * i)..]));
        foreach (var signature in needed)
            if (!tags.Contains(signature)) return false;
        return true;
    }

    /// <summary>
    /// A colour channel (type 0) whose association says it belongs to no colour (2^16 − 1, ITU-T T.800, Table I.17: no colour;
    /// type 0 is colour image data, Table I.16): it stays a colour channel, as before, and the image counts as damaged (S-A A138).
    /// </summary>
    private void ColourWithoutAssociation(List<(int Channel, int Type, int Association)>? definitions)
    {
        if (definitions is not null && definitions.Any(d => d.Type == 0 && d.Association == 65535)) Damaged = true;
        // no two channels with the same type and association (ITU-T T.800, I.5.3.6) — two green channels, two opacities for the whole image:
        // read as before, and reported (S-A A321; docs/FEHLERGEDAECHTNIS.md, No. 1461)
        if (definitions is not null && definitions.Where(d => d.Type is 0 or 1 or 2 && d.Association != 65535).GroupBy(d => (d.Type, d.Association)).Any(g => g.Count() > 1))
            Damaged = true;
    }

    /// <summary>A Channel Definition box: channel, type, association.</summary>
    private static List<(int, int, int)>? Channels(byte[] d, int s, int e)
    {
        if (e - s < 2) return null;
        var list = new List<(int, int, int)>();
        var n = d[s] << 8 | d[s + 1];
        for (var i = 0; i < n && s + 2 + 6 * i + 6 <= e; i++)
        {
            var p = s + 2 + 6 * i;
            list.Add((d[p] << 8 | d[p + 1], d[p + 2] << 8 | d[p + 3], d[p + 4] << 8 | d[p + 5]));
        }
        return list;
    }

    /// <summary>
    /// The fragments of a Fragment List box put together in their order: the codestream of a Fragment Table box (ITU-T T.801, M.11.3), the
    /// contents of the box a Cross-Reference box stands for (M.11.4). Null if one lies in another file (data reference not 0: not followed,
    /// JPX baseline keeps them in the file, M.9.2.5, M.9.2.6), outside the file, or together larger than <paramref name="limit"/>.
    /// </summary>
    /// <param name="d">The data holding the Fragment List box.</param>
    /// <param name="s">Start of the contents of the box holding the list.</param>
    /// <param name="e">End of those contents.</param>
    /// <param name="file">The whole file, where the fragments lie; null: <paramref name="d"/> is the file.</param>
    /// <param name="limit">The most bytes the fragments may make up together (beyond the file size, which they never exceed).</param>
    /// <param name="parts">Where given, the fragments as offset and length, also where they are not put together.</param>
    private static byte[]? Fragments(byte[] d, int s, int e, byte[]? file = null, long limit = long.MaxValue, List<(int Offset, int Length)>? parts = null)
    {
        file ??= d;
        foreach (var (type, fs, fe) in Children(d, s, e))
        {
            if (type != Flst || fe - fs < 2) continue;
            var n = d[fs] << 8 | d[fs + 1];
            if (n == 0 || fe - fs < 2 + 14L * n) return null;
            var list = new (int Offset, int Length)[n];
            long total = 0;
            for (var i = 0; i < n; i++)
            {
                var p = fs + 2 + 14 * i;
                var offset = (ulong)U32(d, p) << 32 | U32(d, p + 4);
                var length = U32(d, p + 8);
                var reference = d[p + 12] << 8 | d[p + 13];
                // a fragment begins behind the signature box at the earliest (ITU-T T.801, Table M.17: OFF at least 12) — before one could point into it
                // (M2, ITU-T T.801 M.11.3.1, 23.11.2026)
                if (reference != 0 || offset < 12 || offset > (ulong)file.Length || offset + length > (ulong)file.Length) return null;
                list[i] = ((int)offset, (int)length);
                total += length;
            }
            parts?.AddRange(list);
            // the fragments are parts of this file: together never larger than it (crafted lists: the same large range many times over)
            if (total == 0 || total > file.Length || total > limit) return null;
            var joined = new byte[total];
            var at = 0;
            foreach (var (offset, length) in list)
            {
                Array.Copy(file, offset, joined, at, length);
                at += length;
            }
            return joined;
        }
        return null;
    }
}

/// <summary>
/// Palette (pclr): one value per column for each entry, any bit depth up to 38 (stored with at most 16 bits). The entries of a signed column
/// (Bi with its top bit) are kept shifted by half their range, as the samples of a signed component are (decided on 23.11.2026: palette
/// columns as components; before their two's complement bits were read as an unsigned value, −1 as the brightest, docs/FEHLERGEDAECHTNIS.md,
/// No. 1070).
/// </summary>
internal sealed class JpxPalette
{
    private readonly int[][] _values;
    private readonly int[] _bits;

    /// <summary>The entries with all their bits as integers (signed where Bi says so), for a column with a pixel format
    /// (ITU-T T.801, M.11.7.8).</summary>
    private readonly long[][] _integers;

    /// <summary>The bit depth of each column as Bi gives it (up to 38).</summary>
    private readonly int[] _depth;

    /// <summary>Whether each column is signed (Bi, ITU-T T.800, Table I.13).</summary>
    private readonly bool[] _signed;

    private JpxPalette(int[][] values, int[] bits, long[][] integers, int[] depth, bool[] signed)
    {
        _values = values;
        _bits = bits;
        _integers = integers;
        _depth = depth;
        _signed = signed;
    }

    public int Columns => _bits.Length;

    /// <summary>Whether a column is signed (Bi).</summary>
    public bool Signed(int column) => _signed[column];

    /// <summary>The bit depth of a column (Bi, up to 38).</summary>
    public int Depth(int column) => _depth[column];

    /// <summary>A column had a reserved depth of 39 to 128 bits (ITU-T T.800, Table I.13): read with its top 38 bits.</summary>
    public bool Reserved { get; private init; }

    /// <summary>
    /// The palette gave more than 1 024 entries, or the box ends before its last entry (ITU-T T.800, I.5.3.4: NE from 1 to 1 024, each entry
    /// with all its columns): read with the first 1 024 entries and the missing bytes as 0, as the image would otherwise lose its colours.
    /// </summary>
    public bool Incomplete { get; private init; }

    public static JpxPalette? Read(byte[] d, int s, int e)
    {
        if (e - s < 3) return null;
        var given = d[s] << 8 | d[s + 1];
        var entries = Math.Min(1024, given);
        var columns = d[s + 2];
        if (entries == 0 || columns == 0 || e - s < 3 + columns) return null;
        var bits = new int[columns];
        var signed = new bool[columns];
        // the bytes each entry of a column takes as stored: Bi + 1 bits rounded up, also for a reserved depth (ITU-T T.800, Table I.13: 39 to 128 bits)
        var storedBytes = new int[columns];
        var reserved = false;
        for (var c = 0; c < columns; c++)
        {
            bits[c] = (d[s + 3 + c] & 0x7F) + 1;
            signed[c] = (d[s + 3 + c] & 0x80) != 0;
            storedBytes[c] = (bits[c] + 7) / 8;
            // a reserved depth: the column is read with its top 38 bits, a value as with a column of 38 bits — before the entry ran over the
            // 64-bit register and the shifts by more than 63 bits wrapped round (docs/FEHLERGEDAECHTNIS.md, No. 1050; S-A A135)
            if (bits[c] > 38)
            {
                bits[c] = 38;
                reserved = true;
            }
        }
        var incomplete = given > 1024 || e - s < 3 + columns + (long)entries * storedBytes.Sum();
        var depth = (int[])bits.Clone();
        var values = new int[columns][];
        var integers = new long[columns][];
        for (var c = 0; c < columns; c++)
        {
            values[c] = new int[entries];
            integers[c] = new long[entries];
        }
        var p = s + 3 + columns;
        for (var i = 0; i < entries; i++)
        for (var c = 0; c < columns; c++)
        {
            var bytes = storedBytes[c];
            UInt128 wide = 0;
            for (var b = 0; b < bytes; b++) wide = wide << 8 | (uint)(p < e ? d[p++] : 0);
            // the top 38 of a reserved depth (its bit depth as given, (Bi & 0x7F) + 1)
            var stated = (d[s + 3 + c] & 0x7F) + 1;
            var v = (long)(stated > bits[c] ? wide >> (stated - bits[c]) : wide);
            values[c][i] = (int)(bits[c] > 16 ? v >> (bits[c] - 16) : v);
            integers[c][i] = signed[c] && (v >> (bits[c] - 1) & 1) != 0 ? v - (1L << bits[c]) : v;
        }
        // an entry above the depth Bi gives (ITU-T T.800, I.5.3.4: Bi bits) — a faulty file: the column is read with the width its entries
        // are stored in; in the file that showed it the /Indexed palette of the PDF holds the same bytes, so these are the colours meant
        // (S-A A113). Before such a value was stretched as if it had Bi bits and ran over into wrong colours
        for (var c = 0; c < columns; c++)
        {
            var stored = (bits[c] + 7) / 8 * 8;
            if (stored > bits[c] && bits[c] <= 16 && values[c].Any(v => v >> bits[c] != 0)) bits[c] = depth[c] = stored;
        }
        for (var c = 0; c < columns; c++) bits[c] = Math.Min(16, bits[c]);
        // a signed column shifted by half its range: its top bit turned over (the stored values keep the upper 16 bits of a deeper column)
        for (var c = 0; c < columns; c++)
        {
            if (!signed[c]) continue;
            var top = 1 << (bits[c] - 1);
            for (var i = 0; i < entries; i++) values[c][i] ^= top;
        }
        return new JpxPalette(values, bits, integers, depth, signed) { Reserved = reserved, Incomplete = incomplete };
    }

    /// <summary>
    /// The entries of a column as codes with their bit depth: the depth Bi (up to 38) with all stored bits; with a fixed or floating point
    /// <paramref name="format"/> (ITU-T T.801, M.11.7.8) each entry read as that number, as a level of 16 bits (a signed column: 2^15 + (2^15 − 1)·x,
    /// <see cref="JpxPixelFormat.SignedLevel"/>). For the Parameterized colour specification.
    /// </summary>
    public (long[] Codes, int Bits) Codes(int column, int format = 0)
    {
        var values = _values[column];
        var codes = new long[values.Length];
        if (format != 0)
        {
            if (!JpxPixelFormat.Fits(format, _depth[column])) throw new JpxException("JPX: Pixelformat passt nicht zur Bittiefe");
            for (var i = 0; i < values.Length; i++) codes[i] = Level(column, i, format);
            return (codes, 16);
        }
        // the stored values keep the upper 16 bits of a deeper column: shifted back up to its depth
        var shift = Math.Max(0, _depth[column] - _bits[column]);
        for (var i = 0; i < values.Length; i++) codes[i] = (long)values[i] << shift;
        return (codes, _depth[column]);
    }

    /// <summary>
    /// The entries of a column read as the numbers of a fixed or floating point <paramref name="format"/> (ITU-T T.801, M.11.7.8), as they are,
    /// beyond 0 … 1 too. For scRGB, whose numbers are linear light (<see cref="JpxParameterized.NumberCode"/>).
    /// </summary>
    public double[] Numbers(int column, int format)
    {
        if (!JpxPixelFormat.Fits(format, _depth[column])) throw new JpxException("JPX: Pixelformat passt nicht zur Bittiefe");
        var integers = _integers[column];
        var numbers = new double[integers.Length];
        for (var i = 0; i < numbers.Length; i++) numbers[i] = JpxPixelFormat.Value(integers[i], _depth[column], format);
        return numbers;
    }

    /// <summary>
    /// Returns a column as a table index → 8 bits: stretched, or through <paramref name="map"/> (raw value, bits, 0). With a fixed or floating
    /// point <paramref name="format"/> (ITU-T T.801, M.11.7.8) each entry is read as that number first, as a level of 16 bits.
    /// </summary>
    public byte[] Table(int column, Func<int, int, int, byte>? map = null, int format = 0)
    {
        var values = _values[column];
        var bits = _bits[column];
        var table = new byte[values.Length];
        if (format != 0)
        {
            if (!JpxPixelFormat.Fits(format, _depth[column])) throw new JpxException("JPX: Pixelformat passt nicht zur Bittiefe");
            for (var i = 0; i < values.Length; i++)
            {
                var level = Level(column, i, format);
                table[i] = map?.Invoke(level, 16, 0) ?? JpxDecoder.Stretch(level, 16);
            }
            return table;
        }
        for (var i = 0; i < values.Length; i++)
            table[i] = map?.Invoke(values[i], bits, 0) ?? JpxDecoder.Stretch(values[i], bits);
        return table;
    }

    /// <summary>Entry <paramref name="i"/> of a column read as the number of a fixed or floating point <paramref name="format"/>, as 16 bits.</summary>
    private ushort Level(int column, int i, int format)
    {
        var value = JpxPixelFormat.Value(_integers[column][i], _depth[column], format);
        return _signed[column] ? JpxPixelFormat.SignedLevel(value) : JpxPixelFormat.Level(value, 65535);
    }
}
