using PdfKnead.Core.Pdf.Filters.Jpeg;
using PdfKnead.Rendering;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, list e6: ITU-T T.81, F.1.1.5.2, F.1.2.1.3 and F.1.2.2.3 — the Huffman coding of the DC differences and of the AC
/// coefficients of a baseline block, end of block included — on the side of writing: the JPEGs PDF-Knead writes through the codec of the
/// graphics library (<see cref="E4WrittenJpegs"/>). <see cref="E6Walk"/> reads them with an own reading of F.1.2, independent of the decoder.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers of the list

    /// <summary>What <see cref="E6Walk"/> found: the frame marker and precision, the table destinations of the scan, the blocks read, of them
    /// those whose last coefficient ZZ(63) is not zero.</summary>
    private sealed record E6Walked(byte Frame, int Precision, int[] Destinations, int Blocks, int LastCoefficientBlocks);

    /// <summary>
    /// Reads a sequential Huffman JPEG of one scan block by block as ITU-T T.81, F.1.2 codes it: per block the Huffman code of the DC category
    /// SSSS and SSSS additional bits (F.1.2.1), then per non-zero AC coefficient the code of RRRRSSSS and SSSS bits, ZRL (X'F0') for sixteen
    /// zeros, EOB (X'00') when the rest of the block is zero — and no EOB after a block whose coefficient 63 is not zero (F.1.2.2). Restart
    /// markers where DRI asks for them; at the end only 1-bits fill the last byte (F.1.2.3) and the marker EOI follows. Every deviation fails.
    /// </summary>
    private static E6Walked E6Walk(byte[] jpeg, string name)
    {
        var tables = new Dictionary<(int Class, int Dest), Dictionary<(int Length, int Code), int>>();
        int width = 0, height = 0, precision = 0, interval = 0;
        byte frame = 0;
        var frameComponents = new List<(int Id, int H, int V)>();
        var at = 2;
        List<(int Index, int Td, int Ta)>? scan = null;
        while (scan is null)
        {
            Assert.True(jpeg[at] == 0xFF, $"{name}: keine Marke an {at}");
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
                        var table = new Dictionary<(int, int), int>();
                        int code = 0, k = p + 17;
                        for (var l = 1; l <= 16; l++, code <<= 1)
                            for (var i = 0; i < s[p + l]; i++) table[(l, code++)] = s[k++];
                        tables[(s[p] >> 4, s[p] & 15)] = table;
                        p = k;
                    }
                    break;
                case >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC):
                    (frame, precision, height, width) = (marker, s[0], s[1] << 8 | s[2], s[3] << 8 | s[4]);
                    for (var i = 0; i < s[5]; i++) frameComponents.Add((s[6 + 3 * i], s[7 + 3 * i] >> 4, s[7 + 3 * i] & 15));
                    break;
                case 0xDD:
                    interval = s[0] << 8 | s[1];
                    break;
                case 0xDA:
                    scan = [.. Enumerable.Range(0, s[0]).Select(i => (frameComponents.FindIndex(c => c.Id == s[1 + 2 * i]), s[2 + 2 * i] >> 4, s[2 + 2 * i] & 15))];
                    Assert.True((s[1 + 2 * s[0]], s[2 + 2 * s[0]], s[3 + 2 * s[0]]) == (0, 63, 0), $"{name}: kein sequenzieller Scan");
                    break;
            }
            at += 2 + length;
        }
        Assert.DoesNotContain(scan, c => c.Index < 0);
        Assert.Equal(frameComponents.Count, scan.Count);   // one scan with all components (sequential, interleaved)

        // the bits: a stuffed zero after every X'FF' passed over, the data end at a marker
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
        int Symbol((int, int) table)
        {
            Assert.True(tables.TryGetValue(table, out var codes), $"{name}: Tabelle {table} fehlt");
            for (int length = 1, code = Read(1); ; length++, code = code << 1 | Read(1))
            {
                Assert.True(length <= 16, $"{name}: kein Code nach 16 Bit");
                if (codes.TryGetValue((length, code), out var symbol)) return symbol;
            }
        }
        void EndOfSegment()
        {
            // only 1-bits fill the rest of the last byte
            for (; bitPos > 0;) Assert.True(Bit(), $"{name}: Füllbits nicht 1");
        }

        // interleaved: MCUs of Hk × Vk blocks of each component (A.2.3); one component alone: its own blocks, one per MCU (A.2.2)
        var single = scan.Count == 1;
        int hMax = frameComponents.Max(c => c.H), vMax = frameComponents.Max(c => c.V);
        int mcus = single
            ? (width + 7) / 8 * ((height + 7) / 8)
            : (width + 8 * hMax - 1) / (8 * hMax) * ((height + 8 * vMax - 1) / (8 * vMax));
        int blocks = 0, last = 0, restarts = 0;
        for (var m = 0; m < mcus; m++)
        {
            if (interval > 0 && m > 0 && m % interval == 0)
            {
                EndOfSegment();
                Assert.True(jpeg[at] == 0xFF && jpeg[at + 1] == 0xD0 + restarts++ % 8, $"{name}: RST fehlt vor MCU {m}");
                at += 2;
            }
            foreach (var (index, td, ta) in scan)
                for (var b = 0; b < (single ? 1 : frameComponents[index].H * frameComponents[index].V); b++)
                {
                    var t = Symbol((0, td));
                    Assert.InRange(t, 0, 11);   // DC categories of 8-bit samples (Table F.1)
                    Read(t);
                    var k = 1;
                    while (k < 64)
                    {
                        var rs = Symbol((1, ta));
                        int r = rs >> 4, size = rs & 15;
                        if (size == 0)
                        {
                            if (r == 15)
                            {
                                k += 16;
                                Assert.True(k < 64, $"{name}: ZRL über das Blockende");
                                continue;
                            }
                            Assert.True(r == 0, $"{name}: EOB{r} im sequenziellen Scan");
                            break;   // EOB
                        }
                        k += r;
                        Assert.True(k <= 63, $"{name}: Koeffizient hinter 63");
                        Assert.InRange(size, 1, 10);   // AC categories of 8-bit samples (Table F.2)
                        Read(size);
                        if (k == 63) last++;
                        k++;
                    }
                    blocks++;
                }
        }
        EndOfSegment();
        Assert.True(jpeg[at] == 0xFF && jpeg[at + 1] == 0xD9, $"{name}: nach dem letzten Block kein EOI, sondern {jpeg[at]:X2} {jpeg[at + 1]:X2}");
        return new E6Walked(frame, precision, [.. scan.SelectMany(c => new[] { c.Td, c.Ta })], blocks, last);
    }

    // ------------------------------------------------------------ F.1.1.5.2, F.1.2.2.3

    /// <summary>
    /// ITU-T T.81, F.1.1.5.2, sentences 1 and 2, and F.1.2.2.3, sentences 1–7 (Figures F.2, F.3): zero runs are coded as runs, ZRL for sixteen
    /// zeros, and EOB when the remaining coefficients of the block are all zero — if the last coefficient (K = 63) is not zero, EOB is bypassed.
    /// JPEGs of the codec at quality 98 over noise (so that many blocks keep their coefficient 63): read block by block, no EOB follows a block
    /// whose coefficient 63 is not zero (an EOB there would be read as the DC code of the next block, and the blocks would not end at EOI), and
    /// the own decoder reports nothing damaged.
    /// </summary>
    [Fact]
    public void E6CodecBlocksWithTheLastCoefficientNonZero_NoEndOfBlock()
    {
        var withLast = 0;
        foreach (var components in new[] { 1, 3 })
        {
            const int width = 96, height = 64;
            var rng = new Random(components);
            var samples = new byte[width * height * components];
            rng.NextBytes(samples);
            var jpeg = SkiaImageCodec.Instance.EncodeJpeg(width, height, components, samples, 98)!;
            var walked = E6Walk(jpeg, $"{components} Komponenten");
            withLast += walked.LastCoefficientBlocks;
            Assert.False(JpegDecoder.Decode(jpeg).Damaged);
        }
        Assert.True(withLast > 20, $"nur {withLast} Blöcke mit ZZ(63) ≠ 0");
    }

    // ------------------------------------------------------------ F.1.2.1.3 on the ways of writing

    /// <summary>
    /// ITU-T T.81, F.1.2.1.3, sentences 1–10: the DC difference of a block is coded as the Huffman code of its category followed by the
    /// additional bits that define it (XHUFCO, XHUFSI from EHUFCO, EHUFSI); in the baseline system with at most two DC and two AC tables. The
    /// JPEGs of printing as image, of an exported page image, of a page written as image (the way redaction writes a page as image) and of a
    /// scanned page: a baseline frame (SOF0) of 8 bits, the tables in destinations 0 and 1, every block coded as F.1.2 says (read by
    /// <see cref="E6Walk"/> to the end marker), and the own decoder reports nothing damaged.
    /// </summary>
    [Fact]
    public void E6JpegsOfPrintExportRedactionAndScan_BaselineCodingOfF12()
    {
        var checkedWays = 0;
        foreach (var (name, jpeg) in E4WrittenJpegs().Where(j => !j.Name.StartsWith("Codec", StringComparison.Ordinal)))
        {
            var walked = E6Walk(jpeg, name);
            Assert.True(walked.Frame == 0xC0, $"{name}: SOF{walked.Frame - 0xC0}");
            Assert.Equal(8, walked.Precision);
            Assert.All(walked.Destinations, d => Assert.InRange(d, 0, 1));
            Assert.True(walked.Blocks > 0, name);
            Assert.False(JpegDecoder.Decode(jpeg).Damaged, name);
            checkedWays++;
        }
        Assert.True(checkedWays >= 7, $"{checkedWays} Wege");
    }

    /// <summary>
    /// The ways of writing above share one encoder: the JPEG encoder of the graphics library is called in one place only,
    /// <see cref="SkiaImageCodec.Jpeg"/>, so that a change of the library's defaults (a progressive frame, other tables) reaches every way the
    /// tests read. No other source file of the program names the library's JPEG format.
    /// </summary>
    [Fact]
    public void E6EncoderOfTheLibrary_CalledInOnePlace()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(E6Here())!, "..", ".."));
        var callers = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar) is var parts
                        && parts[0].StartsWith("PdfKnead.", StringComparison.Ordinal) && !parts[0].EndsWith(".Tests", StringComparison.Ordinal)
                        && !parts.Contains("bin") && !parts.Contains("obj"))
            .SelectMany(f => File.ReadLines(f).Where(l => l.Contains("SKEncodedImageFormat.Jpeg", StringComparison.Ordinal))
                .Select(_ => Path.GetFileName(f)))
            .ToList();
        Assert.Equal(["SkiaImages.cs"], callers);
    }

    private static string E6Here([System.Runtime.CompilerServices.CallerFilePath] string here = "") => here;

    // ------------------------------------------------------------ values no encoder writes (docs/FEHLERGEDAECHTNIS.md, No. 1521)

    /// <summary>
    /// An image of one component, <paramref name="width"/> × 8 pixels, all quantisation steps 1, with one DC and one AC Huffman table whose
    /// symbols get the codes 00, 01, 10 in turn (two bits each, no code of only 1-bits), the given scans with their entropy-coded bytes, then
    /// EOI. <paramref name="frame"/> X'C0' is a baseline frame with one scan over the whole band, X'C2' a progressive one with the scans
    /// (Ss, Se, bytes) as given.
    /// </summary>
    private static byte[] E6Image(byte frame, int width, byte[] dcSymbols, byte[] acSymbols, params (int Ss, int Se, byte[] Data)[] scans)
    {
        var o = new List<byte> { 0xFF, 0xD8 };
        void Segment(byte marker, byte[] content)
        {
            o.AddRange([0xFF, marker, (byte)((content.Length + 2) >> 8), (byte)(content.Length + 2)]);
            o.AddRange(content);
        }
        byte[] Table(int tc, byte[] symbols) => [(byte)(tc << 4), 0, (byte)symbols.Length, .. new byte[14], .. symbols];
        Segment(0xDB, [0, .. Enumerable.Repeat((byte)1, 64)]);
        Segment(frame, [8, 0, 8, (byte)(width >> 8), (byte)width, 1, 1, 0x11, 0]);
        Segment(0xC4, Table(0, dcSymbols));
        if (acSymbols.Length > 0) Segment(0xC4, Table(1, acSymbols));
        foreach (var (ss, se, data) in scans)
        {
            Segment(0xDA, [1, 1, 0x00, (byte)ss, (byte)se, 0]);
            o.AddRange(data);
        }
        o.AddRange([0xFF, 0xD9]);
        return [.. o];
    }

    /// <summary>
    /// ITU-T T.81, F.1.2.1.1 and F.1.2.2.1 (Tables F.1 and F.2): with 8-bit samples the DC categories are 0 to 11 and the AC categories 1 to
    /// 10, the RS values with SSSS 0 and RRRR 1 to 14 are not defined, and a ZRL stands only before a non-zero coefficient (F.1.2.2.1;
    /// G.1.2.2 for the band of a progressive scan). Data with such a value are read as far as they go and the image is reported as damaged
    /// (S-A A326). Every case is the one of its pair in <see cref="E6LargestValuesAnEncoderWrites_NotDamaged"/> with one value past the limit.
    /// </summary>
    [Theory]
    [InlineData("DC-Kategorie 12")]
    [InlineData("AC-Kategorie 11")]
    [InlineData("RS X'10'")]
    [InlineData("ZRL über ZZ(63) hinaus")]
    [InlineData("progressiv: DC-Kategorie 12")]
    [InlineData("progressiv: ZRL über das Band hinaus")]
    public void E6ValuesNoEncoderWrites_ReadAndReportedDamaged(string what)
    {
        var jpeg = what switch
        {
            // DC 00 + twelve bits, EOB 00
            "DC-Kategorie 12" => E6Image(0xC0, 8, [12], [0x00], (0, 63, [0x00, 0x00])),
            // DC 00 (category 0), AC 01 = X'0B' + eleven bits, EOB 00, filled with 1-bits
            "AC-Kategorie 11" => E6Image(0xC0, 8, [0], [0x00, 0x0B], (0, 63, [0x10, 0x00, 0x7F])),
            // DC 00, AC 00 = X'10' (RRRR 1, SSSS 0)
            "RS X'10'" => E6Image(0xC0, 8, [0], [0x10], (0, 63, [0x0F])),
            // DC 00, four ZRL 00: after the fourth the next coefficient would be ZZ(65)
            "ZRL über ZZ(63) hinaus" => E6Image(0xC0, 8, [0], [0xF0], (0, 63, [0x00, 0x3F])),
            "progressiv: DC-Kategorie 12" => E6Image(0xC2, 8, [12], [], (0, 0, [0x00, 0x03])),
            // the DC scan, then a band 1–5 whose first symbol is a ZRL
            "progressiv: ZRL über das Band hinaus" => E6Image(0xC2, 8, [0], [0xF0], (0, 0, [0x3F]), (1, 5, [0x3F])),
            _ => throw new ArgumentException(what),
        };
        var image = JpegDecoder.Decode(jpeg);
        Assert.True(image.Damaged, what);
        Assert.Equal(8, image.Width);
    }

    /// <summary>
    /// A ZRL carries no further bits, so behind one that runs past ZZ(63) or past the band of a progressive scan the data still stand in step:
    /// the block ends there, the image is reported as damaged (S-A A326), and the next block is read — its DC difference of 255 (baseline) or
    /// its coefficient ZZ(1) of 255 (progressive) is in the samples, nothing of it set to zero until a restart marker.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void E6ZrlPastTheEnd_TheNextBlockIsRead(bool progressive)
    {
        var jpeg = progressive
            // DC scan: 00 00 (category 0 twice); band 1–5: block 1 ZRL 00, block 2 X'08' 01 + 11111111, EOB0 10
            ? E6Image(0xC2, 16, [0], [0xF0, 0x08, 0x00], (0, 0, [0x0F]), (1, 5, [0x1F, 0xFB]))
            // block 1: DC 00, ZRL 00 four times; block 2: DC 01 (category 8) + 11111111, EOB 01
            : E6Image(0xC0, 16, [0, 8], [0xF0, 0x00], (0, 63, [0x00, 0x1F, 0xF7]));
        var image = JpegDecoder.Decode(jpeg);
        Assert.True(image.Damaged);
        Assert.Equal(16, image.Width);
        Assert.Equal(128, image.Samples[0]);
        if (progressive) Assert.NotEqual(image.Samples[8], image.Samples[15]);
        else Assert.InRange(image.Samples[8], 150, 170);
    }

    /// <summary>
    /// ITU-T T.81, G.1.2.3: in a refining AC scan a run counts the coefficients with zero history up to a new coefficient, and a ZRL stands
    /// only before one. A run that leaves no place for its coefficient in the band, or a ZRL whose sixteen zeros reach the end of the band, is
    /// read as far as it goes and the image reported as damaged (S-A A326); the partners place their coefficient on the last place of the
    /// band or behind a ZRL and stay whole. The image: one block, a DC scan, a first AC scan of the band (Al 1, EOB at once), the refining
    /// scan (Ah 1, Al 0).
    /// </summary>
    [Theory]
    [InlineData("Lauf 5 im Band 1–5", true)]
    [InlineData("ZRL im Band 1–5", true)]
    [InlineData("ZRL bis ZZ(16) im Band 1–16", true)]
    [InlineData("Lauf 4 im Band 1–5", false)]
    [InlineData("ZRL vor einem Koeffizienten im Band 1–20", false)]
    public void E6RefiningRunWithoutPlace_ReportedDamaged(string what, bool damaged)
    {
        // AC codes 00 (EOB0), 01, 10 in turn; the refining data after the codes: the sign bit 1 of a new coefficient, filled with 1-bits
        var (se, symbols, data) = what switch
        {
            "Lauf 5 im Band 1–5" => (5, new byte[] { 0x00, 0x51 }, (byte)0x7F),          // 01 1
            "ZRL im Band 1–5" => (5, [0x00, 0xF0], (byte)0x7F),                            // 01
            "ZRL bis ZZ(16) im Band 1–16" => (16, [0x00, 0xF0], (byte)0x7F),               // 01
            "Lauf 4 im Band 1–5" => (5, [0x00, 0x41], (byte)0x7F),                         // 01 1
            "ZRL vor einem Koeffizienten im Band 1–20" => (20, [0x00, 0xF0, 0x01], (byte)0x69), // 01, 10 1, EOB0 00
            _ => throw new ArgumentException(what),
        };
        var jpeg = E6Image(0xC2, 8, [0], symbols, (0, 0, [0x3F]), (1, se, [0x3F]), (1, se, [data]));
        // the scan headers end with Ah/Al: the first AC scan Al 1, the refining one Ah 1 Al 0
        var sos = Enumerable.Range(0, jpeg.Length - 1).Where(i => jpeg[i] == 0xFF && jpeg[i + 1] == 0xDA).ToArray();
        jpeg[sos[1] + 9] = 0x01;
        jpeg[sos[2] + 9] = 0x10;
        var image = JpegDecoder.Decode(jpeg);
        Assert.Equal(damaged, image.Damaged);
        Assert.Equal(8, image.Width);
    }

    /// <summary>The partners of <see cref="E6ValuesNoEncoderWrites_ReadAndReportedDamaged"/> at the limits of Tables F.1 and F.2: whole.</summary>
    [Theory]
    [InlineData("DC-Kategorie 11")]
    [InlineData("AC-Kategorie 10")]
    [InlineData("drei ZRL vor einem Koeffizienten")]
    [InlineData("progressiv: DC-Kategorie 11")]
    public void E6LargestValuesAnEncoderWrites_NotDamaged(string what)
    {
        var jpeg = what switch
        {
            // DC 00 + eleven bits, EOB 00, one 1-bit to fill
            "DC-Kategorie 11" => E6Image(0xC0, 8, [11], [0x00], (0, 63, [0x00, 0x01])),
            // DC 00, AC 01 = X'0A' + ten bits, EOB 00
            "AC-Kategorie 10" => E6Image(0xC0, 8, [0], [0x00, 0x0A], (0, 63, [0x10, 0x00])),
            // DC 00, ZRL 00 three times (to ZZ(49)), X'01' 01 with the bit 1, EOB 10
            "drei ZRL vor einem Koeffizienten" => E6Image(0xC0, 8, [0], [0xF0, 0x01, 0x00], (0, 63, [0x00, 0x77])),
            "progressiv: DC-Kategorie 11" => E6Image(0xC2, 8, [11], [], (0, 0, [0x00, 0x07])),
            _ => throw new ArgumentException(what),
        };
        var image = JpegDecoder.Decode(jpeg);
        Assert.False(image.Damaged, what);
        Assert.Equal(8, image.Width);
    }
}
