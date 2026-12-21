using System.Text;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters.Jpeg;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Rendering;
using SkiaSharp;
using static PdfKnead.Tests.Pdf.TestPdf;
using W = PdfKnead.Tests.Pdf.TestJpegWriter;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, part M2e, the proofs the review of its rows found missing on the side of writing: what every way PDF-Knead writes
/// a JPEG gives (<see cref="E4WrittenJpegs"/>: the codec itself, scanning, the page image, pages as image, the print sheet, the cut parts of
/// „Bereinigen“ and of „Text und Bilder bearbeiten“) — one baseline scan with its blocks in the order of ITU-T T.81, A.2.3, the Huffman codes
/// of Annex C, the zero runs of F.1.2.2, the quantisation tables of Adobe TN 5116, 16 and 16.1, no application segment but JFIF (T.81,
/// B.2.4.6) —, the colour transform of the codec (TN 5116, 13.2), the quantisers a cut part keeps (TN 5116, 24), the Adobe marker a cut part
/// does not get (TN 5116, 18), /ColorTransform of a JPEG written anew (ISO 32000-2, 7.4.8, Table 13), and the data saving keeps
/// (ISO 32000-2, 7.4.8). Written from the sentences of the standards.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>The JPEGs of every way of writing (<see cref="E4WrittenJpegs"/>), collected once for the tests of this list.</summary>
    private static readonly Lazy<List<(string Name, byte[] Jpeg)>> Edv3Written = new(E4WrittenJpegs);

    /// <summary>A block as a sequential Huffman scan codes it: the index of its component in the frame and its AC symbols RRRRSSSS in order
    /// (ZRL X'F0', the EOB X'00' where it ends one).</summary>
    private sealed record Edv3Block(int Component, byte[] Symbols);

    /// <summary>
    /// Reads the first scan of a sequential Huffman JPEG block by block (ITU-T T.81, F.1.2; the MCUs of A.2.2 and A.2.3, restart markers where
    /// DRI asks for them) and gives each block with its AC symbols; the additional bits are read and passed over. Every deviation fails.
    /// </summary>
    private static List<Edv3Block> Edv3Blocks(byte[] jpeg, string name)
    {
        var tables = new Dictionary<(int Class, int Dest), Dictionary<(int Length, int Code), byte>>();
        var frame = new List<(int Id, int H, int V)>();
        int width = 0, height = 0, interval = 0, at = 2;
        List<(int Index, int Td, int Ta)>? scan = null;
        while (scan is null)
        {
            Assert.True(at + 3 < jpeg.Length && jpeg[at] == 0xFF, $"{name}: keine Marke an {at}");
            var marker = jpeg[at + 1];
            if (marker == 0xFF)
            {
                at++;
                continue;
            }
            var length = jpeg[at + 2] << 8 | jpeg[at + 3];
            var s = jpeg[(at + 4)..(at + 2 + length)];
            switch (marker)
            {
                case 0xC4:
                    for (var p = 0; p < s.Length;)
                    {
                        var table = new Dictionary<(int, int), byte>();
                        int code = 0, k = p + 17;
                        for (var l = 1; l <= 16; l++, code <<= 1)
                            for (var i = 0; i < s[p + l]; i++) table[(l, code++)] = s[k++];
                        tables[(s[p] >> 4, s[p] & 15)] = table;
                        p = k;
                    }
                    break;
                case 0xC0 or 0xC1:
                    (height, width) = (s[1] << 8 | s[2], s[3] << 8 | s[4]);
                    for (var i = 0; i < s[5]; i++) frame.Add((s[6 + 3 * i], s[7 + 3 * i] >> 4, s[7 + 3 * i] & 15));
                    break;
                case 0xDD:
                    interval = s[0] << 8 | s[1];
                    break;
                case 0xDA:
                    scan = [.. Enumerable.Range(0, s[0]).Select(i => (frame.FindIndex(c => c.Id == s[1 + 2 * i]), s[2 + 2 * i] >> 4, s[2 + 2 * i] & 15))];
                    break;
            }
            at += 2 + length;
        }
        Assert.DoesNotContain(scan, c => c.Index < 0);

        int bitPos = 0, current = 0;
        bool Bit()
        {
            if (bitPos == 0)
            {
                Assert.True(at < jpeg.Length, $"{name}: Daten zu Ende");
                current = jpeg[at++];
                if (current == 0xFF)
                {
                    Assert.True(jpeg[at] == 0x00, $"{name}: Marke X'FF{jpeg[at]:X2}' mitten in den Daten an {at - 1}");
                    at++;
                }
                bitPos = 8;
            }
            return (current >> --bitPos & 1) == 1;
        }
        int Read(int n)
        {
            var v = 0;
            for (var i = 0; i < n; i++) v = v << 1 | (Bit() ? 1 : 0);
            return v;
        }
        byte Symbol((int, int) table)
        {
            Assert.True(tables.TryGetValue(table, out var codes), $"{name}: Tabelle {table} fehlt");
            for (int length = 1, code = Read(1); ; length++, code = code << 1 | Read(1))
            {
                Assert.True(length <= 16, $"{name}: kein Code nach 16 Bit");
                if (codes.TryGetValue((length, code), out var symbol)) return symbol;
            }
        }

        var single = scan.Count == 1;
        int hMax = frame.Max(c => c.H), vMax = frame.Max(c => c.V);
        var mcus = single
            ? (width + 7) / 8 * ((height + 7) / 8)
            : (width + 8 * hMax - 1) / (8 * hMax) * ((height + 8 * vMax - 1) / (8 * vMax));
        var blocks = new List<Edv3Block>();
        var restarts = 0;
        for (var m = 0; m < mcus; m++)
        {
            if (interval > 0 && m > 0 && m % interval == 0)
            {
                bitPos = 0;
                Assert.True(jpeg[at] == 0xFF && jpeg[at + 1] == 0xD0 + restarts++ % 8, $"{name}: RST fehlt vor MCU {m}");
                at += 2;
            }
            foreach (var (index, td, ta) in scan)
                for (var b = 0; b < (single ? 1 : frame[index].H * frame[index].V); b++)
                {
                    Read(Symbol((0, td)));
                    var symbols = new List<byte>();
                    for (var k = 1; k < 64;)
                    {
                        var rs = Symbol((1, ta));
                        symbols.Add(rs);
                        int r = rs >> 4, size = rs & 15;
                        if (size == 0)
                        {
                            if (r != 15) break;   // EOB
                            k += 16;
                            continue;
                        }
                        k += r;
                        Assert.True(k <= 63, $"{name}: Koeffizient hinter 63");
                        Read(size);
                        k++;
                    }
                    blocks.Add(new Edv3Block(index, [.. symbols]));
                }
        }
        return blocks;
    }

    /// <summary>The number of restart markers (X'FFD0' … X'FFD7') in the entropy-coded data behind the first scan header.</summary>
    private static int Edv3RestartMarkers(byte[] jpeg)
    {
        var at = 2;
        while (at + 3 < jpeg.Length && jpeg[at + 1] != 0xDA) at += jpeg[at + 1] == 0xFF ? 1 : 2 + (jpeg[at + 2] << 8 | jpeg[at + 3]);
        at += 2 + (jpeg[at + 2] << 8 | jpeg[at + 3]);
        var count = 0;
        for (; at + 1 < jpeg.Length; at++)
            if (jpeg[at] == 0xFF && jpeg[at + 1] is >= 0xD0 and <= 0xD7) count++;
        return count;
    }

    /// <summary>The 64 quantisers (zig-zag order) of the table each frame component names, in the order of the frame header.</summary>
    private static List<byte[]> Edv3ComponentTables(byte[] jpeg)
    {
        var segments = E2Segments(jpeg);
        var tables = new Dictionary<int, byte[]>();
        foreach (var (_, dqt) in segments.Where(s => s.Marker == 0xDB))
            for (var at = 0; at + 65 <= dqt.Length; at += 65)
                tables[dqt[at] & 15] = dqt[(at + 1)..(at + 65)];
        var frame = segments.Single(s => s.Marker is 0xC0 or 0xC1).Content;
        return [.. Enumerable.Range(0, frame[5]).Select(i => tables[frame[8 + 3 * i]])];
    }

    /// <summary>
    /// A square DCT image of <paramref name="size"/> samples in the colour space, with the /DecodeParms where given and, where
    /// <paramref name="masked"/>, a soft mask of twice its size, opaque but for its last eighth of columns.
    /// </summary>
    private static PdfStream Edv3DctImage(TestPdf pdf, byte[] jpeg, int size, string space, bool masked, PdfDictionary? parms)
    {
        var dict = Dict(("Type", N("XObject")), ("Subtype", N("Image")), ("Width", PdfInteger.Of(size)), ("Height", PdfInteger.Of(size)),
            ("ColorSpace", N(space)), ("BitsPerComponent", PdfInteger.Of(8)), ("Filter", N("DCTDecode")));
        if (parms is not null) dict.Set(PdfName.DecodeParms, parms);
        if (masked)
        {
            var fine = 2 * size;
            var alpha = new byte[fine * fine];
            for (var i = 0; i < alpha.Length; i++) alpha[i] = (byte)(i % fine < fine - fine / 8 ? 255 : 0);
            var mask = pdf.Add(FlateStream(alpha, Dict(("Type", N("XObject")), ("Subtype", N("Image")), ("Width", PdfInteger.Of(fine)),
                ("Height", PdfInteger.Of(fine)), ("ColorSpace", N("DeviceGray")), ("BitsPerComponent", PdfInteger.Of(8)))));
            dict.Set(PdfName.Get("SMask"), Ref(mask));
        }
        return new PdfStream(dict, jpeg);
    }

    /// <summary>What a way wrote for a cut image: its /Width, the /ColorTransform of its /DecodeParms (null without one) and its data.</summary>
    private readonly record struct Edv3Cut(long Width, long? ColorTransform, byte[] Data);

    /// <summary>
    /// The image drawn 200 × 200 with its right half kept by the clip, cleaned with „Verdeckte Teile von Bildern“ — without a mask the
    /// decoded way (<c>ContentObjectEditor.CutStream</c>), with the finer mask the JPEG cut in its own samples (<c>ImageCut.CutEncoded</c>).
    /// </summary>
    private static Edv3Cut Edv3HiddenPartCut(byte[] jpeg, int size, string space, bool masked, PdfDictionary? parms = null)
    {
        var pdf = Simple(1);
        var image = pdf.Add(Edv3DctImage(pdf, jpeg, size, space, masked, parms));
        pdf.Replace(4, FlateStream(Encoding.ASCII.GetBytes("q 200 400 100 200 re W n q 200 0 0 200 100 400 cm /P Do Q Q\n")));
        ((PdfDictionary)pdf.Get(5)).Set(PdfName.Resources, Dict(("XObject", Dict(("P", Ref(image))))));
        using var doc = PdfDocument.Open(pdf.Build());
        using var output = new MemoryStream();
        var result = PdfWriter.Write(doc, PageItem.From(doc), output,
            new PdfSaveOptions { Cleanup = CleanupItems.HiddenImageParts, ImageCodec = SkiaImageCodec.Instance });
        Assert.Empty(result.ImagePartsKept);
        using var cleaned = PdfDocument.Open(output.ToArray());
        var written = Enumerable.Range(1, cleaned.ObjectCount + 8).Select(cleaned.GetObject).OfType<PdfStream>()
            .Single(s => s.Dictionary.GetName(PdfName.Filter)?.Value == "DCTDecode");
        return new Edv3Cut(written.Dictionary.GetInteger(PdfName.Get("Width")) ?? 0,
            written.Dictionary.GetDictionary(PdfName.DecodeParms)?.GetInteger(PdfName.Get("ColorTransform")), cleaned.GetRawStreamData(written));
    }

    /// <summary>The image drawn 200 × 200, cut to its right half in „Text und Bilder bearbeiten“.</summary>
    private static Edv3Cut Edv3Cropped(byte[] jpeg, int size, string space, bool masked, PdfDictionary? parms = null)
    {
        var pdf = Simple(1);
        var image = pdf.Add(Edv3DctImage(pdf, jpeg, size, space, masked, parms));
        pdf.Replace(4, FlateStream("q 200 0 0 200 100 100 cm /P Do Q"u8.ToArray()));
        ((PdfDictionary)pdf.Get(5)).Set(PdfName.Resources, Dict(("XObject", Dict(("P", Ref(image))))));
        using var doc = PdfDocument.Open(pdf.Build());
        var item = PageItem.From(doc)[0];
        var objects = ContentObjectEditor.ObjectsOf(item);
        var (_, streams) = ContentObjectEditor.Crop(item, [objects[0].Key], RectD.FromLtrb(200, 100, 300, 300), SkiaImageCodec.Instance);
        var cut = streams.Single(s => s.Dictionary.GetName(PdfName.Filter)?.Value == "DCTDecode");
        return new Edv3Cut(cut.Dictionary.GetInteger(PdfName.Get("Width")) ?? 0,
            cut.Dictionary.GetDictionary(PdfName.DecodeParms)?.GetInteger(PdfName.Get("ColorTransform")), cut.RawData!);
    }

    /// <summary>
    /// A baseline JPEG of three components with the identifiers 1, 2 and 3 that carry R, G and B as they are — no JFIF marker, no Adobe marker,
    /// so that only /ColorTransform 0 says they are not YCbCr —, in four flat quadrants (top left, top right, bottom left, bottom right);
    /// width and height multiples of 16, every block with its DC only.
    /// </summary>
    private static byte[] Edv3RgbJpeg(int width, int height, (int R, int G, int B)[] quadrants)
    {
        int columns = width / 8, rows = height / 8;
        var comps = Enumerable.Range(0, 3).Select(c => new W.Component(c + 1, 1, 1, 0, 0, 0,
            [.. Enumerable.Range(0, rows).Select(by => Enumerable.Range(0, columns).Select(bx =>
            {
                var (r, g, b) = quadrants[(by < rows / 2 ? 0 : 2) + (bx < columns / 2 ? 0 : 1)];
                var zz = new short[64];
                zz[0] = (short)((c == 0 ? r : c == 1 ? g : b) - 128);   // quantiser 8: a sample of 128 + DC
                return zz;
            }).ToArray())])).ToArray();
        return W.Baseline(width, height, comps, E9FlatQuant, withTables: true);
    }

    /// <summary>The samples of a JPEG as ISO 32000-2, 7.4.8, Table 13 has them read: the Adobe marker decides, otherwise /ColorTransform,
    /// otherwise 1 for three components.</summary>
    private static JpegImage Edv3Read(byte[] jpeg, long? colorTransform) =>
        JpegDecoder.Decode(jpeg, new JpegOptions(JpegOptions.Transform(colorTransform)));

    /// <summary>Each of <paramref name="points"/> of the image has its colour within <paramref name="tolerance"/> per channel.</summary>
    private static void Edv3AssertColours(JpegImage image, string what, int tolerance, params (int X, int Y, (int R, int G, int B) Colour)[] points)
    {
        Assert.Equal(3, image.Channels);
        foreach (var (x, y, (r, g, b)) in points)
        {
            var at = (y * image.Width + x) * 3;
            var read = (image.Samples[at], image.Samples[at + 1], image.Samples[at + 2]);
            Assert.True(Math.Abs(read.Item1 - r) <= tolerance && Math.Abs(read.Item2 - g) <= tolerance && Math.Abs(read.Item3 - b) <= tolerance,
                $"{what}: bei ({x}, {y}) gelesen {read}, erwartet ({r}, {g}, {b})");
        }
    }

    /// <summary>The application and comment segments of a JPEG are its JFIF marker alone.</summary>
    private static void Edv3AssertOnlyJfif(string name, byte[] jpeg)
    {
        var tagged = E2Segments(jpeg).Where(s => s.Marker is >= 0xE0 and <= 0xEF or 0xFE).ToList();
        Assert.True(tagged.Count == 1 && tagged[0].Marker == 0xE0 && tagged[0].Content.AsSpan().StartsWith("JFIF\0"u8),
            $"{name}: Segmente {string.Join(", ", tagged.Select(s => $"X'FF{s.Marker:X2}'"))}");
    }

    // ------------------------------------------------------------ ITU-T T.81, A.2, A.2.3, B.2.3, B.2.5, E.1.4

    /// <summary>
    /// ITU-T T.81, A.2, sentence 6, and B.2.3, sentences 19 and 20 (the components of a scan in the order of the frame header, and the MCU of
    /// an interleaved scan Cs1 first, Cs2 second …), A.2.3 (an MCU of Hk × Vk blocks of each component), B.2.5 (no DNL unless Y is 0) and
    /// E.1.4, sentence 14 (the entropy-coded segment padded with 1-bits to a whole byte before the marker). Every JPEG of every way of writing
    /// (<see cref="E4WrittenJpegs"/>, the codec itself, the scanned page, the page image, pages as image, the print sheet and the cut parts of
    /// „Bereinigen“ and „Text und Bilder bearbeiten“): one frame header SOF0 with its lines, one scan whose components are those of the frame
    /// header in its order, no DRI, no RSTm and no DNL; read block by block (<see cref="E6Walk"/>) the scan holds the blocks of every MCU in
    /// the order of A.2.3 — Σ Hk × Vk per MCU, the MCUs over the whole frame —, its last byte filled with 1-bits and EOI right behind it.
    /// </summary>
    [Fact]
    public void TeJpegsOfEveryWayOfWriting_OneBaselineScanBlocksInOrderWithoutRestartOrDnl()
    {
        var ways = 0;
        foreach (var (name, jpeg) in Edv3Written.Value)
        {
            var segments = E2Segments(jpeg);
            var frames = segments.Where(s => s.Marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC)).ToList();
            Assert.True(frames.Count == 1 && frames[0].Marker == 0xC0, $"{name}: Bildköpfe {string.Join(", ", frames.Select(f => $"X'FF{f.Marker:X2}'"))}");
            var frame = frames[0].Content;
            int height = frame[1] << 8 | frame[2], width = frame[3] << 8 | frame[4];
            Assert.True(height > 0, $"{name}: Y = 0");
            var frameIds = Enumerable.Range(0, frame[5]).Select(i => frame[6 + 3 * i]).ToArray();
            var scans = segments.Where(s => s.Marker == 0xDA).ToList();
            Assert.True(scans.Count == 1, $"{name}: {scans.Count} Scans");
            var scan = scans[0].Content;
            var scanIds = Enumerable.Range(0, scan[0]).Select(i => scan[1 + 2 * i]).ToArray();
            Assert.True(scanIds.SequenceEqual(frameIds), $"{name}: Scan {string.Join(",", scanIds)}, Bildkopf {string.Join(",", frameIds)}");
            Assert.DoesNotContain(segments, s => s.Marker is 0xDD or 0xDC);
            Assert.Equal(0, Edv3RestartMarkers(jpeg));

            var walked = E6Walk(jpeg, name);
            var factors = Enumerable.Range(0, frame[5]).Select(i => (H: frame[7 + 3 * i] >> 4, V: frame[7 + 3 * i] & 15)).ToList();
            int hMax = factors.Max(f => f.H), vMax = factors.Max(f => f.V);
            var expected = frame[5] == 1
                ? (width + 7) / 8 * ((height + 7) / 8)
                : (width + 8 * hMax - 1) / (8 * hMax) * ((height + 8 * vMax - 1) / (8 * vMax)) * factors.Sum(f => f.H * f.V);
            Assert.True(walked.Blocks == expected, $"{name}: {walked.Blocks} Blöcke, nach dem Bildkopf {expected}");
            ways++;
        }
        Assert.True(ways >= 19, $"{ways} JPEG");
    }

    // ------------------------------------------------------------ ITU-T T.81, Annex C

    /// <summary>
    /// ITU-T T.81, Annex C, sentences 6–10 and 15: a Huffman table is given by BITS and HUFFVAL, the codes follow by Figures C.1 and C.2, and
    /// they are generated so that the code of all 1-bits of any length is reserved as a prefix of longer codes (F.1.2.2.1, sentence 23: no
    /// code consists entirely of 1-bits). Every DHT table of every JPEG of every way of writing (<see cref="E4WrittenJpegs"/>): 1 to 256
    /// symbols, each code fits its length, and none is made of 1-bits only.
    /// </summary>
    [Fact]
    public void TeJpegsOfEveryWayOfWriting_NoHuffmanCodeOfOnlyOnes()
    {
        foreach (var (name, jpeg) in Edv3Written.Value)
        {
            var tables = 0;
            foreach (var (_, content) in E2Segments(jpeg).Where(s => s.Marker == 0xC4))
                for (var at = 0; at < content.Length;)
                {
                    var bits = content[(at + 1)..(at + 17)];
                    var total = bits.Sum(b => b);
                    Assert.InRange(total, 1, 256);
                    var sizes = Enumerable.Range(1, 16).SelectMany(l => Enumerable.Repeat(l, bits[l - 1])).ToList();
                    int code = 0, size = sizes[0];
                    foreach (var length in sizes)
                    {
                        while (size < length)
                        {
                            code <<= 1;
                            size++;
                        }
                        Assert.True(code < 1 << length, $"{name}: Code {code} passt nicht in {length} Bit");
                        Assert.True(code != (1 << length) - 1, $"{name}: Code aus lauter 1-Bits der Länge {length} (Tabelle {content[at]:X2})");
                        code++;
                    }
                    tables++;
                    at += 17 + total;
                }
            Assert.True(tables >= 2, $"{name}: {tables} Huffman-Tabellen");
        }
    }

    // ------------------------------------------------------------ ITU-T T.81, F.1.2.2

    /// <summary>
    /// ITU-T T.81, F.1.2.2.1, sentences 3 and 4, and F.1.2.2.3, sentences 2–6 (Figures F.2, F.3): X'F0' (ZRL) codes a run of sixteen zeros on
    /// the way to the next non-zero coefficient, and the end of block codes the rest of the block when it is all zero — the procedure appends
    /// a ZRL only when a non-zero coefficient follows. In every block of every JPEG of every way of writing (<see cref="E4WrittenJpegs"/>) a
    /// ZRL stands only where a symbol of a non-zero coefficient follows it in the block; a ZRL before the end of block, or as the last symbol
    /// of a block, would code zeros the end of block codes. The JPEGs hold ZRLs at all.
    /// </summary>
    [Fact]
    public void TeJpegsOfEveryWayOfWriting_ZeroRunOnlyBeforeANonZeroCoefficient()
    {
        var runs = 0;
        foreach (var (name, jpeg) in Edv3Written.Value)
        {
            var blocks = Edv3Blocks(jpeg, name);
            for (var n = 0; n < blocks.Count; n++)
            {
                var symbols = blocks[n].Symbols;
                var lastRun = Array.LastIndexOf(symbols, (byte)0xF0);
                if (lastRun < 0) continue;
                runs += symbols.Count(s => s == 0xF0);
                Assert.True(symbols.Skip(lastRun + 1).Any(s => (s & 15) != 0),
                    $"{name}: Block {n} (Komponente {blocks[n].Component + 1}) mit ZRL ohne folgenden Koeffizienten: {Convert.ToHexString(symbols)}");
            }
        }
        Assert.True(runs > 0, "kein ZRL in den geschriebenen JPEG");
    }

    // ------------------------------------------------------------ ITU-T T.81, A.3.1

    /// <summary>
    /// ITU-T T.81, A.3.1, sentence 1: before the FDCT the encoder shifts the samples by 2^(P−1) — 128 at 8 bits —, the decoder adds it back
    /// after the IDCT. The JPEGs of the codec itself among the ways of writing (<see cref="E4WrittenJpegs"/>, the entries „Codec“: compressing and
    /// the cut parts write through it; grey and colour at three qualities), whose samples hold dark areas, read by the own decoder as they
    /// stand (/ColorTransform 0: Y, Cb and Cr not converted), keep dark samples of Y; without the shift no Y would fall below 128.
    /// </summary>
    [Fact]
    public void Edv3_CodecJpegsOfTheWaysOfWriting_SamplesShiftedBeforeTheTransform()
    {
        var codec = Edv3Written.Value.Where(j => j.Name.StartsWith("Codec", StringComparison.Ordinal)).ToList();
        Assert.Equal(6, codec.Count);
        foreach (var (name, jpeg) in codec)
        {
            var image = JpegDecoder.Decode(jpeg, new JpegOptions(ColorTransform: 0));
            var darkest = 255;
            for (var i = 0; i < image.Samples.Length; i += image.Channels)
                darkest = Math.Min(darkest, image.Samples[i]);
            Assert.True(darkest < 64, $"{name}: das dunkelste Y hat {darkest}");
        }
    }

    // ------------------------------------------------------------ ITU-T T.81, B.2.4.6

    /// <summary>
    /// ITU-T T.81, B.2.4.6, sentence 13 (Soll): what an APPn segment means is up to each application, so a writer that hands the data on
    /// to another application environment should leave such segments out. Every JPEG of every way of writing (<see cref="E4WrittenJpegs"/>) carries no
    /// application segment but its JFIF marker and no comment; and a JPEG with an Exif segment, an APP2 segment without a colour profile, an
    /// APP13 segment and a comment, cut by „Bereinigen“ („Verdeckte Teile von Bildern“, without and with a finer soft mask) and by „Text und
    /// Bilder bearbeiten“, comes out with its JFIF marker alone: none of the four segments, none of their bytes.
    /// </summary>
    [Fact]
    public void Edv3_JpegsOfEveryWayOfWriting_NoApplicationSegmentButJfifAndNoComment()
    {
        foreach (var (name, jpeg) in Edv3Written.Value) Edv3AssertOnlyJfif(name, jpeg);

        var plain = E9EncoderJpeg(40, 40, 3);
        var behindJfif = 4 + (plain[4] << 8 | plain[5]);
        byte[][] words = [[.. "EDV3KAMERA"u8], [.. "EDV3BILDER"u8], [.. "EDV3STICHWORT"u8], [.. "EDV3KOMMENTAR"u8]];
        byte[] tagged =
        [
            .. plain[..behindJfif],
            .. E9Segment(0xE1, [.. "Exif\0\0MM\0*"u8, 0, 0, 0, 8, 0, 0, 0, 0, 0, 0, .. words[0]]),
            .. E9Segment(0xE2, [.. "MPF\0"u8, .. words[1]]),
            .. E9Segment(0xED, [.. "APP13\0"u8, .. words[2]]),
            .. E9Segment(0xFE, words[3]),
            .. plain[behindJfif..],
        ];
        Assert.False(JpegDecoder.Decode(tagged).Damaged);
        foreach (var (way, cut) in new[]
                 {
                     ("Bereinigen, ohne Maske", Edv3HiddenPartCut(tagged, 40, "DeviceRGB", false)),
                     ("Bereinigen, mit Maske", Edv3HiddenPartCut(tagged, 40, "DeviceRGB", true)),
                     ("Text und Bilder bearbeiten, ohne Maske", Edv3Cropped(tagged, 40, "DeviceRGB", false)),
                     ("Text und Bilder bearbeiten, mit Maske", Edv3Cropped(tagged, 40, "DeviceRGB", true)),
                 })
        {
            Assert.Equal(20, cut.Width);
            Edv3AssertOnlyJfif(way, cut.Data);
            foreach (var word in words) Assert.True(cut.Data.AsSpan().IndexOf(word) < 0, $"{way}: {Encoding.ASCII.GetString(word)} geschrieben");
        }
    }

    // ------------------------------------------------------------ Adobe TN 5116, 6

    /// <summary>
    /// Adobe TN 5116, 6, sentence 33 (other applications read a JPEG best when it keeps strictly to the baseline process) with the limits of the baseline process
    /// the section lists (at most two DC and two AC tables; Σ H × V ≤ 10, ITU-T T.81, B.2.3, sentence 21). Every JPEG of every way of writing
    /// (<see cref="E4WrittenJpegs"/>; the codec itself and the cut parts of „Bereinigen“ and „Text und Bilder bearbeiten“ among them): the
    /// frame header SOF0 with 8 bits, sampling factors 1–4 and Σ H × V ≤ 10, quantisation tables in 0–3; Huffman tables only in the
    /// destinations 0 and 1 of each class; every scan header naming the tables 0 or 1 with Ss 0, Se 63, Ah 0, Al 0; and the blocks per MCU
    /// those of the sampling factors (read block by block, <see cref="E6Walk"/>).
    /// </summary>
    [Fact]
    public void Edv3_JpegsOfEveryWayOfWriting_StrictlyBaseline()
    {
        foreach (var (name, jpeg) in Edv3Written.Value)
        {
            var segments = E2Segments(jpeg);
            var frame = segments.Single(s => s.Marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC));
            Assert.True(frame.Marker == 0xC0, $"{name}: X'FF{frame.Marker:X2}'");
            Assert.Equal(8, frame.Content[0]);
            var sum = 0;
            for (var i = 0; i < frame.Content[5]; i++)
            {
                int h = frame.Content[7 + 3 * i] >> 4, v = frame.Content[7 + 3 * i] & 15;
                Assert.InRange(h, 1, 4);
                Assert.InRange(v, 1, 4);
                Assert.InRange(frame.Content[8 + 3 * i], 0, 3);
                sum += h * v;
            }
            Assert.True(frame.Content[5] == 1 || sum <= 10, $"{name}: Σ H × V = {sum}");
            foreach (var (_, dht) in segments.Where(s => s.Marker == 0xC4))
                for (var at = 0; at < dht.Length; at += 17 + dht[(at + 1)..(at + 17)].Sum(b => b))
                {
                    Assert.True(dht[at] >> 4 is 0 or 1, $"{name}: Tabellenklasse {dht[at] >> 4}");
                    Assert.True((dht[at] & 15) is 0 or 1, $"{name}: Huffman-Tabelle im Ziel {dht[at] & 15}");
                }
            foreach (var (_, scan) in segments.Where(s => s.Marker == 0xDA))
            {
                for (var i = 0; i < scan[0]; i++) Assert.True(scan[2 + 2 * i] is 0x00 or 0x01 or 0x10 or 0x11, $"{name}: Td/Ta {scan[2 + 2 * i]:X2}");
                var at = 1 + 2 * scan[0];
                Assert.True((scan[at], scan[at + 1], scan[at + 2]) == (0, 63, 0), $"{name}: Ss {scan[at]}, Se {scan[at + 1]}, Ah/Al {scan[at + 2]:X2}");
            }
            var walked = E6Walk(jpeg, name);
            Assert.All(walked.Destinations, d => Assert.InRange(d, 0, 1));
            int width = frame.Content[3] << 8 | frame.Content[4], height = frame.Content[1] << 8 | frame.Content[2];
            var hMax = Enumerable.Range(0, frame.Content[5]).Max(i => frame.Content[7 + 3 * i] >> 4);
            var vMax = Enumerable.Range(0, frame.Content[5]).Max(i => frame.Content[7 + 3 * i] & 15);
            var mcus = frame.Content[5] == 1 ? (width + 7) / 8 * ((height + 7) / 8) : (width + 8 * hMax - 1) / (8 * hMax) * ((height + 8 * vMax - 1) / (8 * vMax));
            Assert.True(walked.Blocks == mcus * (frame.Content[5] == 1 ? 1 : sum), $"{name}: {walked.Blocks} Blöcke in {mcus} MCU, Σ H × V = {sum}");
        }
    }

    // ------------------------------------------------------------ Adobe TN 5116, 13.2

    /// <summary>
    /// Adobe TN 5116, 13.2, sentence 2: the coefficients of the RGB-to-YCC transform of the filters (those of the computation below; Cb and
    /// Cr centred on 128). Flat areas of 16 × 16 pixels in a grey, a middle red, green and blue and a mixed colour
    /// (no value at 0 or 255), written by the codec at quality 100 (<c>SkiaImageCodec.Jpeg</c> directly, and <c>EncodeJpeg</c>, which clamps
    /// to its own range) and read without the colour transform (/ColorTransform 0, the stored Y, Cb and Cr): every sample is the value of the
    /// relations within one step for the rounding of the encoder.
    /// </summary>
    [Fact]
    public void Edv3_CodecFlatColours_StoredAsTheYCbCrOfTheTransform()
    {
        (int R, int G, int B)[] colours = [(100, 100, 100), (180, 40, 40), (40, 180, 40), (40, 40, 180), (150, 90, 200)];
        foreach (var (r, g, b) in colours)
        {
            var samples = new byte[16 * 16 * 3];
            for (var p = 0; p < 256; p++) (samples[p * 3], samples[p * 3 + 1], samples[p * 3 + 2]) = ((byte)r, (byte)g, (byte)b);
            byte[] direct;
            using (var bitmap = new SKBitmap(new SKImageInfo(16, 16, SKColorType.Rgba8888, SKAlphaType.Opaque)))
            {
                bitmap.Erase(new SKColor((byte)r, (byte)g, (byte)b));
                using var image = SKImage.FromBitmap(bitmap);
                direct = SkiaImageCodec.Jpeg(image, 100)!;
            }
            int[] expected =
            [
                (int)Math.Round(0.299 * r + 0.587 * g + 0.114 * b),
                (int)Math.Round(-0.168736 * r - 0.331264 * g + 0.5 * b + 128),
                (int)Math.Round(0.5 * r - 0.4186876 * g - 0.08131241 * b + 128),
            ];
            foreach (var (way, jpeg) in new[] { ("Jpeg, Qualität 100", direct), ("EncodeJpeg, Qualität 100", SkiaImageCodec.Instance.EncodeJpeg(16, 16, 3, samples, 100)!) })
            {
                var stored = JpegDecoder.Decode(jpeg, new JpegOptions(ColorTransform: 0));
                Assert.Equal(3, stored.Channels);
                for (var p = 0; p < 256; p++)
                    for (var c = 0; c < 3; c++)
                        Assert.True(Math.Abs(stored.Samples[p * 3 + c] - expected[c]) <= 1,
                            $"({r}, {g}, {b}), {way}: Komponente {c + 1} gespeichert {stored.Samples[p * 3 + c]}, nach der Umrechnung {expected[c]}");
            }
        }
    }

    // ------------------------------------------------------------ Adobe TN 5116, 16 and 16.1

    /// <summary>
    /// Adobe TN 5116, 16, sentence 2: every quantiser of the tables in the compressed data is one unsigned byte of 1 to 255. Every DQT
    /// segment of every JPEG of every way of writing (<see cref="E4WrittenJpegs"/>; the cut parts of „Bereinigen“ and „Text und Bilder
    /// bearbeiten“ among them): each table with the precision 0 (one byte, ITU-T T.81, B.2.4.1) and 64 values of 1–255, and a table for every
    /// destination the frame header names.
    /// </summary>
    [Fact]
    public void Edv3_JpegsOfEveryWayOfWriting_QuantisationTablesOfOneByteFrom1To255()
    {
        foreach (var (name, jpeg) in Edv3Written.Value)
        {
            var segments = E2Segments(jpeg);
            var destinations = new HashSet<int>();
            foreach (var (_, dqt) in segments.Where(s => s.Marker == 0xDB))
                for (var at = 0; at < dqt.Length; at += 65)
                {
                    Assert.True(dqt[at] >> 4 == 0, $"{name}: Genauigkeit {dqt[at] >> 4}");
                    Assert.True(at + 65 <= dqt.Length, $"{name}: Tabelle kürzer als 64 Werte");
                    Assert.All(dqt[(at + 1)..(at + 65)], q => Assert.InRange(q, 1, 255));
                    destinations.Add(dqt[at] & 15);
                }
            var frame = segments.Single(s => s.Marker == 0xC0).Content;
            for (var i = 0; i < frame[5]; i++) Assert.True(destinations.Contains(frame[8 + 3 * i]), $"{name}: keine Tabelle {frame[8 + 3 * i]}");
        }
    }

    /// <summary>
    /// Adobe TN 5116, 16.1, sentence 15 (Soll), with sentences 12–14 and 17: the quantisers should follow how much each coefficient matters to
    /// the eye — the DC term and the low-frequency AC terms at the start of the zig-zag order matter most, the high-frequency terms
    /// at its end least. Every table of every JPEG of every way of writing (<see cref="E4WrittenJpegs"/>: the qualities below 100 the program
    /// takes — the codec at 50, 90 and 98, scanning, the page image, pages as image, the print sheet, the cut parts), grey and colour: the
    /// quantiser of the DC term is not larger than any of the last six, and the mean of the first six (zig-zag order) is smaller than that of
    /// the last six.
    /// </summary>
    [Fact]
    public void Edv3_JpegsOfEveryWayOfWriting_QuantisersRiseFromLowToHighFrequencies()
    {
        foreach (var (name, jpeg) in Edv3Written.Value)
            foreach (var (_, dqt) in E2Segments(jpeg).Where(s => s.Marker == 0xDB))
                for (var at = 0; at + 65 <= dqt.Length; at += 65)
                {
                    var q = dqt[(at + 1)..(at + 65)];
                    double low = q[..6].Average(v => v), high = q[58..].Average(v => v);
                    Assert.True(q[0] <= q[58..].Min() && low < high,
                        $"{name}, Tabelle {dqt[at] & 15}: Anfang {string.Join(" ", q[..6])}, Ende {string.Join(" ", q[58..])}");
                }
    }

    // ------------------------------------------------------------ Adobe TN 5116, 18

    /// <summary>
    /// Adobe TN 5116, 18, sentences 8–9 (Soll): applications need not imitate the Adobe marker, and one that does should agree it with its
    /// publisher; of PDF-Knead's ways only the image export writes it (S-B B80). „Bereinigen“ with „Verdeckte Teile von Bildern“ of a page with a
    /// colour JPEG in /DeviceRGB that carries an Adobe marker (transform 1), its right half hidden by the clip, with a finer soft mask (the
    /// JPEG cut in its own samples) and without one: the image is written anew — half its width, other data — and its data carry no APP14
    /// segment.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Edv3_HiddenPartOfAJpegWithAnAdobeMarker_WrittenAnewWithoutOne(bool masked)
    {
        var jpeg = E9EncoderJpeg(40, 40, 3);
        var behindJfif = 4 + (jpeg[4] << 8 | jpeg[5]);
        byte[] marked = [.. jpeg[..behindJfif], .. EvAdobe(1), .. jpeg[behindJfif..]];
        Assert.Single(E2Segments(marked), s => s.Marker == 0xEE);

        var cut = Edv3HiddenPartCut(marked, 40, "DeviceRGB", masked);
        Assert.Equal(20, cut.Width);
        Assert.Equal(20, JpegDecoder.ReadFrame(cut.Data)!.Value.Width);
        Assert.DoesNotContain(E2Segments(cut.Data), s => s.Marker == 0xEE);
    }

    // ------------------------------------------------------------ Adobe TN 5116, 24

    /// <summary>
    /// Adobe TN 5116, 24, sentences 4–5: an image compressed again and again settles only if every cycle quantises with the same tables; other
    /// quantisers add losses. A JPEG the codec wrote at quality 75, grey and colour, cut to its right half by „Text
    /// und Bilder bearbeiten“ and by „Bereinigen“ („Verdeckte Teile von Bildern“, with a finer soft mask, the JPEG cut in its own samples):
    /// the new JPEG quantises each component of the source with the same 64 quantisers as the source — the table of the luminance and, in
    /// colour, that of the chrominance (the quality is estimated from the source, <c>ImageInspector.JpegQuality</c>).
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Edv3_CutJpegOfQualitySeventyFive_QuantisedWithTheTablesOfItsSource(int components)
    {
        var samples = new byte[40 * 40 * components];
        for (var p = 0; p < 1600; p++)
            for (var c = 0; c < components; c++) samples[p * components + c] = (byte)(128 + 90 * Math.Sin(p % 40 / (5.0 + c)) * Math.Cos(p / 40 / 4.0));
        var source = SkiaImageCodec.Instance.EncodeJpeg(40, 40, components, samples, 75)!;
        var space = components == 3 ? "DeviceRGB" : "DeviceGray";
        var before = Edv3ComponentTables(source);
        Assert.Equal(components, before.Count);
        foreach (var (way, cut) in new[]
                 {
                     ("Text und Bilder bearbeiten, zugeschnitten", Edv3Cropped(source, 40, space, false)),
                     ("Bereinigen, verdeckter Teil, mit Maske", Edv3HiddenPartCut(source, 40, space, true)),
                 })
        {
            Assert.Equal(20, cut.Width);
            var after = Edv3ComponentTables(cut.Data);
            Assert.True(after.Count >= components, $"{way}: {after.Count} Komponenten");
            for (var c = 0; c < components; c++)
                Assert.True(before[c].SequenceEqual(after[c]),
                    $"{way}, Komponente {c + 1}: Quelle {string.Join(" ", before[c])}; neu {string.Join(" ", after[c])}");
        }
    }

    // ------------------------------------------------------------ ISO 32000-2, 7.4.8, Table 13

    /// <summary>The four colours of the RGB images of the /ColorTransform tests: top left, top right, bottom left, bottom right.</summary>
    private static readonly (int R, int G, int B)[] Edv3Quadrants = [(200, 60, 40), (40, 160, 70), (50, 80, 200), (120, 120, 120)];

    /// <summary>
    /// ISO 32000-2, 7.4.8, sentence 12 and Table 13, sentences 25T–39T: /ColorTransform 0 says the samples are not transformed; without an
    /// Adobe marker the entry decides, without both a three-component image counts as YCbCr. Compressing a page with a DCT image of three
    /// components that carry R, G and B as they are (no JFIF, no Adobe marker; identifiers 1, 2, 3), /DecodeParms &lt;&lt; /ColorTransform 0
    /// &gt;&gt;, drawn at 640 ppi so that the compressor packs it anew at 150 ppi: the new image — the codec writes YCbCr — has no
    /// /ColorTransform 0 in its dictionary (the default 1 fits its data), and read as Table 13 has it, its four quadrants show the colours of
    /// the source. The source itself shows them with the entry and other colours without it.
    /// </summary>
    [Fact]
    public void Edv3_CompressedJpegOfRgbWithColorTransformZero_WrittenWithoutTheEntryInItsColours()
    {
        const int width = 640, height = 480;
        var jpeg = Edv3RgbJpeg(width, height, Edv3Quadrants);
        (int, int, (int, int, int))[] Centres(int w, int h) =>
            [(w / 4, h / 4, Edv3Quadrants[0]), (3 * w / 4, h / 4, Edv3Quadrants[1]), (w / 4, 3 * h / 4, Edv3Quadrants[2]), (3 * w / 4, 3 * h / 4, Edv3Quadrants[3])];
        Edv3AssertColours(Edv3Read(jpeg, 0), "Quelle mit /ColorTransform 0", 1, Centres(width, height));
        var unconverted = Edv3Read(jpeg, null);
        Assert.True(Math.Abs(unconverted.Samples[(height / 4 * width + width / 4) * 3 + 1] - Edv3Quadrants[0].G) > 30, "Quelle ohne Eintrag wie mit ihm");

        var image = new PdfStream(Dict(("Type", N("XObject")), ("Subtype", N("Image")), ("Width", PdfInteger.Of(width)), ("Height", PdfInteger.Of(height)),
            ("BitsPerComponent", PdfInteger.Of(8)), ("ColorSpace", N("DeviceRGB")), ("Filter", N("DCTDecode")),
            ("DecodeParms", Dict(("ColorTransform", PdfInteger.Of(0))))), jpeg);
        using var original = PdfDocument.Open(ImageInfoTests.OnePage("q 72 0 0 54 100 500 cm /Im Do Q", ("Im", image)));
        using var output = new MemoryStream();
        PdfWriter.Write(original, PageItem.From(original), output,
            new PdfSaveOptions { Compression = CompressionSettings.For(CompressionPreset.EBook), ImageCodec = SkiaImageCodec.Instance });
        using var doc = PdfDocument.Open(output.ToArray());
        var stream = (PdfStream)doc.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im"))!;
        var dict = stream.Dictionary;
        Assert.Equal("DCTDecode", dict.GetName(PdfName.Filter)?.Value);
        var w = (int)dict.GetInteger(PdfName.Get("Width"))!;
        var h = (int)dict.GetInteger(PdfName.Get("Height"))!;
        Assert.True(w < width, $"nicht neu gepackt: Breite {w}");
        var data = doc.GetRawStreamData(stream);
        var transform = dict.GetDictionary(PdfName.DecodeParms)?.GetInteger(PdfName.Get("ColorTransform"));
        Assert.True(JpegOptions.Transform(transform) is null or 1, $"/ColorTransform {transform} über YCbCr");
        Assert.DoesNotContain(E2Segments(data), s => s.Marker == 0xEE);
        Edv3AssertColours(Edv3Read(data, transform), "komprimiert", 6, Centres(w, h));
    }

    /// <summary>
    /// ISO 32000-2, 7.4.8, sentence 12 and Table 13, sentences 25T–39T, on the ways that cut a JPEG and write the part anew: the image of the
    /// test above at 32 × 32 with /DecodeParms &lt;&lt; /ColorTransform 0 &gt;&gt;, its right half kept — „Bereinigen“ with „Verdeckte Teile
    /// von Bildern“ (without a mask the decoded way, with a finer soft mask the JPEG cut in its own samples) and „Text und Bilder bearbeiten“,
    /// without and with the mask: the written image is 16 wide, has no /ColorTransform 0 over the YCbCr of the codec and no Adobe marker,
    /// and read as Table 13 has it, its two quadrants show the colours of the source.
    /// </summary>
    [Theory]
    [InlineData("Bereinigen", false)]
    [InlineData("Bereinigen", true)]
    [InlineData("Text und Bilder bearbeiten", false)]
    [InlineData("Text und Bilder bearbeiten", true)]
    public void Edv3_CutJpegOfRgbWithColorTransformZero_WrittenWithoutTheEntryInItsColours(string way, bool masked)
    {
        var jpeg = Edv3RgbJpeg(32, 32, Edv3Quadrants);
        var parms = Dict(("ColorTransform", PdfInteger.Of(0)));
        var cut = way == "Bereinigen" ? Edv3HiddenPartCut(jpeg, 32, "DeviceRGB", masked, parms) : Edv3Cropped(jpeg, 32, "DeviceRGB", masked, parms);
        var what = $"{way}, {(masked ? "mit" : "ohne")} Maske";
        Assert.Equal(16, cut.Width);
        Assert.True(JpegOptions.Transform(cut.ColorTransform) is null or 1, $"{what}: /ColorTransform {cut.ColorTransform} über YCbCr");
        Assert.DoesNotContain(E2Segments(cut.Data), s => s.Marker == 0xEE);
        var read = Edv3Read(cut.Data, cut.ColorTransform);
        Assert.Equal((16, 32), (read.Width, read.Height));
        Edv3AssertColours(read, what, 6, (6, 8, Edv3Quadrants[1]), (6, 24, Edv3Quadrants[3]));
    }

    // ------------------------------------------------------------ ISO 32000-2, 7.4.8, sentences 6–8

    /// <summary>
    /// ISO 32000-2, 7.4.8, sentences 6–8: JPEG data in PDF hold samples of one, three or four components, one byte per component. Saving
    /// (and saving as PDF 1.4 and 2.0) a file with DCT images beyond them — one of 12 bits (SOF1) and one of two components (in a
    /// DeviceN space of two colorants), each also with bytes before its SOI — changes none of their data: they go byte for byte, only the bytes
    /// before the SOI are left out (S-A A14).
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("1.4")]
    [InlineData("2.0")]
    public void Edv3_SavedJpegsOfTwelveBitsAndOfTwoComponents_KeptByteForByte(string version)
    {
        var twelve = W.Baseline(24, 16, W.Components(24, 16, 3, 2, 2, E1Quant), E1Quant, withTables: true, destinations: 2);
        var sof = E1Segments(twelve).Single(s => s.Marker == 0xC1).Start;
        Assert.Equal(8, twelve[sof + 4]);
        twelve[sof + 4] = 12;
        var two = W.Baseline(24, 16, W.Components(24, 16, 2, 1, 1, E1Quant), E1Quant, withTables: true);
        byte[] before = [.. "\r\n  "u8, 0, 1, 2, 3];

        var pdf = new TestPdf();
        static PdfArray Pairs(int n) => new(Enumerable.Range(0, 2 * n).Select(i => (PdfObject)PdfInteger.Of(i % 2)).ToList());
        var tint = pdf.Add(new PdfStream(Dict(("FunctionType", PdfInteger.Of(4)), ("Domain", Pairs(2)), ("Range", Pairs(4))), "{ 0 0 }"u8.ToArray()));
        PdfStream Image(byte[] data, PdfObject space) => new(Dict(("Type", N("XObject")), ("Subtype", N("Image")), ("Width", PdfInteger.Of(24)),
            ("Height", PdfInteger.Of(16)), ("BitsPerComponent", PdfInteger.Of(8)), ("ColorSpace", space), ("Filter", N("DCTDecode"))), data);
        PdfArray TwoColorants() => new([N("DeviceN"), new PdfArray([N("Cyan"), N("Magenta")]), N("DeviceCMYK"), Ref(tint)]);
        (string Name, byte[] Stored, byte[] Expected)[] images =
        [
            ("Zwoelf", twelve, twelve), ("ZwoelfDavor", [.. before, .. twelve], twelve),
            ("Zwei", two, two), ("ZweiDavor", [.. before, .. two], two),
        ];
        var file = ImageInfoTests.OnePage("q 48 0 0 32 50 50 cm /Zwoelf Do Q q 48 0 0 32 150 50 cm /ZwoelfDavor Do Q "
            + "q 48 0 0 32 50 150 cm /Zwei Do Q q 48 0 0 32 150 150 cm /ZweiDavor Do Q",
            [.. images.Select(i => (i.Name, Image(i.Stored, i.Name.StartsWith("Zwoelf", StringComparison.Ordinal) ? N("DeviceRGB") : TwoColorants())))], pdf);

        var options = version switch
        {
            "1.4" => new PdfSaveOptions { Version = PdfVersion.V14 },
            "2.0" => new PdfSaveOptions { Version = PdfVersion.V20 },
            _ => new PdfSaveOptions(),
        };
        using var saved = DocumentStructureNormTests.Saved(file, options);
        var xobjects = saved.Pages[0].Resources!.GetDictionary(PdfName.Get("XObject"))!;
        foreach (var (name, _, expected) in images)
        {
            var stream = (PdfStream)xobjects.Get(PdfName.Get(name))!;
            Assert.Equal("DCTDecode", stream.Dictionary.GetName(PdfName.Filter)?.Value);
            Assert.True(expected.AsSpan().SequenceEqual(saved.GetRawStreamData(stream)), $"{name}, Fassung {version}: Bilddaten geändert");
        }
    }
}
