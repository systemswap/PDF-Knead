using System.Text;
using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Filters.Jbig2;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Rendering;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package d (ITU-T T.88 (08/2018); ISO 32000-2, 7.4.7): the gaps the readers of M2d found in the tests — code tables
/// beyond the length limit and table B.1 as a code table segment (Annex B), shared global segments on redaction, the combination operators of
/// text and halftone regions, the orientation of a bitmap on the page (5.6), MMR data of unknown length ending with EOFB (7.2.7, 6.2.6), and the
/// branches of the arithmetic encoder (Annex E.2). The expected values come from the sentences of the standards; the streams are built with
/// the helpers of the other parts of the package.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ helpers

    /// <summary>
    /// The data of a text region segment (ITU-T T.88, 7.4.3) of <paramref name="text"/>, at the top left of its page: region information, the flags
    /// (7.4.3.1.1), with <paramref name="codes"/> the Huffman flags <paramref name="huffmanFlags"/> (7.4.3.1.2), the number of instances and the
    /// coded data — as <see cref="D4TextPage"/> builds them, without the refinement (the region is used here without it).
    /// </summary>
    private static byte[] Td5TextRegion(D4Text text, D4Bitmap[] symbols, D4Codes? codes = null, int huffmanFlags = 0)
    {
        Assert.False(text.Refine);
        var flags = (codes is null ? 0 : 1) | text.LogStrips << 2 | text.RefCorner << 4 | (text.Transposed ? 0x40 : 0) | text.Operator << 7
            | (text.DefaultPixel ? 0x200 : 0) | (text.DsOffset & 0x1F) << 10;
        byte[] huffman = codes is null ? [] : [(byte)(huffmanFlags >> 8), (byte)huffmanFlags];
        var coded = codes is null ? D4Arithmetic(text, symbols) : D4Huffman(text, symbols, codes);
        return
        [
            .. D4RegionInfo(text.Width, text.Height), (byte)(flags >> 8), (byte)flags, .. huffman,
            .. D4U32(text.Strips.Sum(s => s.Instances.Length)), .. coded,
        ];
    }

    /// <summary>The data of a page information segment (ITU-T T.88, 7.4.8): the size, default pixel 0, operator OR, not striped.</summary>
    private static byte[] Td5PageInfo(int width, int height) => [.. D4U32(width), .. D4U32(height), .. new byte[8], 0, 0, 0];

    /// <summary>
    /// A code table segment (ITU-T T.88, 7.4.13, B.2) with HTPS 8 (prefix lengths up to 255), HTRS 1, no OOB, HTLOW 0 and HTHIGH 2: two lines of
    /// range length 0 — the value 0 with prefix length 1, the value 1 with prefix length <paramref name="prefixLength"/> —, and the lower and the
    /// upper range line with prefix length 0, which get no code (B.3). The codes of B.3: 0 for the value 0, and for the value 1 a 1 followed by
    /// prefixLength − 1 zeros (<see cref="Td5LongCode"/>).
    /// </summary>
    private static byte[] Td5LongCodeTable(int prefixLength) =>
    [
        (byte)((8 - 1) << 1 | (1 - 1) << 4), .. D4U32(0), .. D4U32(2),
        .. new D4Bits().Value(1, 8).Value(0, 1).Value(prefixLength, 8).Value(0, 1).Value(0, 8).Value(0, 8).ToArray(),
    ];

    /// <summary>The code of <paramref name="value"/> in the table of <see cref="Td5LongCodeTable"/>.</summary>
    private static string Td5LongCode(int prefixLength, long value) => value switch
    {
        0 => "0",
        1 => "1" + new string('0', prefixLength - 1),
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    /// <summary>A bitmap of <paramref name="width"/> × <paramref name="height"/> pixels of noise from <paramref name="seed"/>.</summary>
    private static D4Bitmap Td5Noise(int width, int height, uint seed)
    {
        var bitmap = new D4Bitmap(width, height);
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            seed = seed * 1103515245 + 12345;
            bitmap[x, y] = (seed >> 16 & 3) == 0;
        }
        return bitmap;
    }

    /// <summary>Decodes an image stream with its global segments, like <see cref="D4Decode"/>.</summary>
    private static (D4Bitmap Image, bool Truncated, SortedSet<string> Deviations) Td5Decode(byte[] data, int width, int height, byte[] globals)
    {
        var truncated = false;
        var deviations = new SortedSet<string>();
        var bits = Jbig2Decoder.Decode(data, globals, width, height, ref truncated, deviations);
        var image = new D4Bitmap(width, height);
        var rowBytes = (width + 7) / 8;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            image[x, y] = (bits[y * rowBytes + x / 8] >> (7 - x % 8) & 1) == 0;
        return (image, truncated, deviations);
    }

    /// <summary>The bits of a bitmap as the region data of an MMR generic region (<see cref="D1MmrRegion"/>) take them.</summary>
    private static bool[] Td5Bits(D4Bitmap bitmap) => D1Bitmap(bitmap.Width, bitmap.Height, (x, y) => bitmap[x, y]);

    // ------------------------------------------------------------ Annex B: code tables

    /// <summary>
    /// ITU-T T.88, B.2 and B.3, sentences 4–5: with HTPS up to 8 a prefix length may be up to 255, and B.3 assigns the codes for any of them;
    /// PDF-Knead reads codes up to <see cref="PdfLimits.MaxJbig2PrefixLength"/> (32) bits and takes a longer one as damage. A page of 16 × 8 with an
    /// MMR region in its lower half, a symbol dictionary, a code table segment for SBHUFFFS whose value 1 has a code of
    /// <paramref name="prefixLength"/> bits, and a Huffman text region in the upper half that places the flag at S = 1 with that code: up to 32 bits
    /// the region is read and the flag stands at x = 1; beyond, the page is shown up to the table — the MMR region — and reported as damaged, without
    /// an exception.
    /// </summary>
    [Theory]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(255)]
    public void Td5TableSegment_PrefixLengthAtAndBeyondTheLimit_ReadOrShownUpToThereAndReported(int prefixLength)
    {
        Assert.Equal(32, PdfLimits.MaxJbig2PrefixLength);
        var lower = Td5Noise(16, 4, 20261219);
        var text = new D4Text(16, 4, new D4Strip(0, new D4Instance(1, 0, 1))) { InitialStripT = 1 };
        var codes = D4StandardCodes with { Fs = v => Td5LongCode(prefixLength, v) };
        byte[] page =
        [
            .. D4Page(16, 8), .. D1MmrRegion(1, Td5Bits(lower), 16, 4, y: 4), .. D4Segment(2, 0, D4Dictionary(D4Symbols)),
            .. D4Segment(3, 53, Td5LongCodeTable(prefixLength)), .. D4Segment(4, 6, Td5TextRegion(text, D4Symbols, codes, huffmanFlags: 3), 2, 3),
        ];

        var within = prefixLength <= PdfLimits.MaxJbig2PrefixLength;
        var expected = new D4Bitmap(16, 8);
        D4Draw(expected, lower, 0, 4, 4);
        if (within) D4Draw(expected, D4Expected(text, D4Symbols), 0, 0, 0);
        var (image, truncated, _) = D4Decode(page, 16, 8);
        Assert.Equal(expected.ToString(), image.ToString());
        Assert.Equal(!within, truncated);
        if (within) Assert.True(image[1, 0] && !image[0, 0], "die Flagge steht nicht bei x = 1");
    }

    /// <summary>
    /// ITU-T T.88, B.4 (the example, sentences 16 ff.) with B.2 and B.3: table B.1 written as a code table segment. The bytes are built here from
    /// the lines of table B.1 (B.5) — (0, prefix length 1, range length 4), (16, 2, 8), (272, 3, 16), no lower range (prefix length 0), the upper
    /// range from 65 808 with prefix length 3, no OOB — in the format of B.2: the flags with HTPS and HTRS, HTLOW 0, HTHIGH 65 808 and the line
    /// fields, padded to a byte. With the smallest field widths (HTPS 2, HTRS 5) that is 13 bytes, seven of the last bits padding. Read with
    /// <see cref="Jbig2Huffman.FromSegment"/> it decodes every code as the standard table B.1 does — the lower range line, of prefix length 0,
    /// has no code, so no value below HTLOW comes out (B.3, sentence 3) —, and so does the same table written with wider fields (HTPS 3 and HTRS
    /// 6; HTPS and HTRS 8): the widths come from the flags.
    /// </summary>
    [Fact]
    public void Td5TableSegment_TableB1AsInB4_DecodesAsTheStandardTable()
    {
        (long Low, int Prefix, int Range)[] lines = [(0, 1, 4), (16, 2, 8), (272, 3, 16)];
        const int lowerPrefix = 0, upperPrefix = 3;
        long htLow = lines[0].Low, htHigh = lines[^1].Low + (1L << lines[^1].Range);
        Assert.Equal(65808, htHigh);
        static int BitsFor(int value)
        {
            var n = 1;
            while (value >> n != 0) n++;
            return n;
        }
        byte[] Segment(int htps, int htrs)
        {
            var bits = new D4Bits();
            foreach (var (_, prefix, range) in lines) bits.Value(prefix, htps).Value(range, htrs);
            bits.Value(lowerPrefix, htps).Value(upperPrefix, htps);
            return [(byte)((htps - 1) << 1 | (htrs - 1) << 4), .. D4U32(htLow), .. D4U32(htHigh), .. bits.ToArray()];
        }

        var smallest = (Htps: BitsFor(Math.Max(lines.Max(l => l.Prefix), Math.Max(lowerPrefix, upperPrefix))),
                        Htrs: BitsFor(lines.Max(l => l.Range)));
        Assert.Equal((2, 5), smallest);
        var b4 = Segment(smallest.Htps, smallest.Htrs);
        var lineBits = lines.Length * (smallest.Htps + smallest.Htrs) + 2 * smallest.Htps;
        Assert.Equal(13, b4.Length);
        Assert.Equal(7, (b4.Length - 9) * 8 - lineBits);
        Assert.Equal(0, b4[^1] & 0x7F);

        // the codes of table B.1 (B.5): 0, 10, 110 and, for the upper range, 111 — each followed by its range bits
        long[] values = [0, 1, 7, 15, 16, 17, 200, 271, 272, 273, 40000, 65807, 65808, 65809, 1L << 24, int.MaxValue];
        var code = new StringBuilder();
        foreach (var v in values)
        {
            code.Append(v < 16 ? "0" + D4Binary(v, 4) : v < 272 ? "10" + D4Binary(v - 16, 8) : v < 65808 ? "110" + D4Binary(v - 272, 16)
                : "111" + D4Binary(v - 65808, 32));
        }
        // and noise: every bit string decodes to the same values in both tables
        var noise = new StringBuilder();
        var state = 20261219u;
        for (var i = 0; i < 6000; i++)
        {
            state = state * 1103515245 + 12345;
            noise.Append((state >> 16 & 1) == 1 ? '1' : '0');
        }
        static Jbig2BitReader Reader(string bits)
        {
            var data = new byte[(bits.Length + 7) / 8];
            for (var i = 0; i < bits.Length; i++) if (bits[i] == '1') data[i / 8] |= (byte)(0x80 >> (i % 8));
            return new Jbig2BitReader(data, 0, data.Length);
        }
        static List<long> Read(Jbig2Huffman table, string bits, int count)
        {
            var reader = Reader(bits);
            var read = new List<long>();
            for (var i = 0; i < count; i++)
            {
                try
                {
                    read.Add(table.Value(reader));
                }
                catch (Jbig2Exception)
                {
                    read.Add(long.MinValue);   // a value beyond 2^31 − 1 (B.2, sentence 5): refused by both tables alike
                }
            }
            return read;
        }

        var standard = Jbig2Huffman.Standard(1);
        Assert.Equal(values, Read(standard, code.ToString(), values.Length));
        var fromNoise = Read(standard, noise.ToString(), 150);
        Assert.All(fromNoise.Where(v => v != long.MinValue), v => Assert.True(v >= htLow, $"Wert {v} unter HTLOW"));
        foreach (var (htps, htrs) in new[] { smallest, (3, 6), (8, 8) })
        {
            var segment = Segment(htps, htrs);
            var table = Jbig2Huffman.FromSegment(segment, 0, segment.Length, new Jbig2Budget());
            Assert.False(table.HasOob);
            Assert.Equal(values, Read(table, code.ToString(), values.Length));
            Assert.Equal(fromNoise, Read(table, noise.ToString(), 150));
        }
    }

    // ------------------------------------------------------------ ISO 32000-2, 7.4.7: shared global segments on redaction

    /// <summary>The image of the redaction tests: 24 × 8 pixels drawn at (4, 68) on a page of 200 × 200, eight units a pixel.</summary>
    private const string Td5Place = "q 192 0 0 64 4 68 cm /Im0 Do Q";

    /// <summary>The text of the image on page 1: the hook and the flag in two strips.</summary>
    private static readonly D4Text Td5FirstText = new(24, 8,
        new D4Strip(0, new D4Instance(1, 0, 1), new D4Instance(6, 0, 0), new D4Instance(10, 0, 1)),
        new D4Strip(4, new D4Instance(3, 4, 0), new D4Instance(14, 4, 1), new D4Instance(20, 4, 0)));

    /// <summary>The text of the image on page 2: other places, the same symbols.</summary>
    private static readonly D4Text Td5SecondText = new(24, 8,
        new D4Strip(1, new D4Instance(2, 1, 0), new D4Instance(9, 1, 1), new D4Instance(17, 1, 1)),
        new D4Strip(3, new D4Instance(5, 3, 1), new D4Instance(12, 3, 0), new D4Instance(21, 3, 0)));

    /// <summary>
    /// The global segments (page 0; ISO 32000-2, 7.4.7, sentences 28 and 29): the symbol dictionary of the hook and the flag as segment 1, and with
    /// <paramref name="breakBehind"/> a code table segment behind it whose prefix length the decoder refuses (<see cref="Td5LongCodeTable"/>).
    /// </summary>
    private static byte[] Td5Globals(bool breakBehind) =>
        [.. D5Segment(1, 0, 0, D4Dictionary(D4Symbols)), .. breakBehind ? D5Segment(2, 53, 0, Td5LongCodeTable(33)) : []];

    /// <summary>
    /// The image stream of a page (page 1; ISO 32000-2, 7.4.7, sentence 24): page information as segment 3 and the arithmetic text region as
    /// segment 4, referring to segment 1.
    /// </summary>
    private static byte[] Td5ImageStream(D4Text text) =>
        [.. D5Segment(3, 48, 1, Td5PageInfo(text.Width, text.Height)), .. D5Segment(4, 6, 1, Td5TextRegion(text, D4Symbols), 1)];

    /// <summary>
    /// Two pages, each drawing one JBIG2 image (objects 6 and 7) with /JBIG2Globals: both the stream 3, or with <paramref name="secondSharesThem"/>
    /// false the second its own copy of it (object 10).
    /// </summary>
    private static byte[] Td5TwoPagesWithGlobals(byte[] globals, bool secondSharesThem = true)
    {
        const string image = "/Type/XObject/Subtype/Image/Width 24/Height 8/ColorSpace/DeviceGray/BitsPerComponent 1/Filter/JBIG2Decode";
        var objects = new Dictionary<int, object>
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[4 0 R 5 0 R]/Count 2/MediaBox[0 0 200 200]>>",
            [3] = ("", Encoding.Latin1.GetString(globals)),
            [4] = "<</Type/Page/Parent 2 0 R/Contents 8 0 R/Resources<</XObject<</Im0 6 0 R>>>>>>",
            [5] = "<</Type/Page/Parent 2 0 R/Contents 9 0 R/Resources<</XObject<</Im0 7 0 R>>>>>>",
            [6] = (image + "/DecodeParms<</JBIG2Globals 3 0 R>>", Encoding.Latin1.GetString(Td5ImageStream(Td5FirstText))),
            [7] = (image + $"/DecodeParms<</JBIG2Globals {(secondSharesThem ? 3 : 10)} 0 R>>",
                 Encoding.Latin1.GetString(Td5ImageStream(Td5SecondText))),
            [8] = ("", Td5Place),
            [9] = ("", Td5Place),
        };
        if (!secondSharesThem) objects[10] = ("", Encoding.Latin1.GetString(globals));
        return TestFiles.Build(objects);
    }

    /// <summary>A redaction bar over the left third of the image on page 1, applied on saving.</summary>
    private static (byte[] File, PdfSaveResult Result) Td5RedactFirstPage(PdfDocument doc)
    {
        var items = PageItem.From(doc);
        items[0] = items[0].WithElements([new RedactionElement { Rect = new PdfRectangle(0, 60, 68, 140) }]);
        using var output = new MemoryStream();
        var result = PdfWriter.Write(doc, items, output,
            new PdfSaveOptions { ApplyRedactions = true, CompressStreams = false, ObjectStreams = false });
        return (output.ToArray(), result);
    }

    /// <summary>The image of a page as the image decoder of the document reads it: black where its grey is dark.</summary>
    private static D4Bitmap Td5ImageOfPage(PdfDocument doc, int page)
    {
        var source = Assert.Single(PageInterpreter.Build(doc, doc.Pages[page]).Images);
        var rgba = Assert.IsType<DecodedImage>(PdfImageDecoder.Decode(source, doc)).Rgba;
        var image = new D4Bitmap(24, 8);
        for (var y = 0; y < 8; y++)
        for (var x = 0; x < 24; x++)
            image[x, y] = rgba[(y * 24 + x) * 4] < 128;
        return image;
    }

    /// <summary>The page drawn at 72 dpi, its pixels.</summary>
    private static byte[] Td5Rendered(PdfDocument doc, int page)
    {
        using var bitmap = SkiaRenderer.RenderPage(PageInterpreter.Build(doc, doc.Pages[page]), doc, doc.Pages[page], 1, new ImageCache());
        return bitmap.GetPixelSpan().ToArray();
    }

    /// <summary>The image object of a page and its filter.</summary>
    private static PdfStream Td5ImageObject(PdfDocument doc, int page) =>
        Assert.IsType<PdfStream>(doc.Pages[page].Resources!.GetDictionary(PdfName.Get("XObject"))!.Get(PdfName.Get("Im0")));

    /// <summary>
    /// ISO 32000-2, 7.4.7, sentences 25–29: the stream of /JBIG2Globals holds the global segments and may be shared by several image XObjects. Two
    /// pages whose images share one with a symbol dictionary (the hook and the flag), each image a text region of these symbols; a bar over part
    /// of the image on page 1: the dictionary, which holds the shapes of the characters under the bar, leaves the file (docs/FEHLERGEDAECHTNIS.md,
    /// No. 353), and the image on page 2 is written without it — with the same pixels as before, the text region as ITU-T T.88, 6.4.5 draws it,
    /// and nothing reported as damaged.
    /// </summary>
    [Fact]
    public void Td5SharedGlobalsWithASymbolDictionary_Redacted_TheOtherImageKeepsItsPixels()
    {
        var globals = Td5Globals(breakBehind: false);
        var (decoded, truncated, deviations) = Td5Decode(Td5ImageStream(Td5SecondText), 24, 8, globals);
        Assert.Equal(D4Expected(Td5SecondText, D4Symbols).ToString(), decoded.ToString());
        Assert.False(truncated);
        Assert.Empty(deviations);

        using var doc = PdfDocument.Open(Td5TwoPagesWithGlobals(globals));
        var before = Td5ImageOfPage(doc, 1);
        Assert.Equal(D4Expected(Td5SecondText, D4Symbols).ToString(), before.ToString());
        var beforePixels = Td5Rendered(doc, 1);
        var (file, result) = Td5RedactFirstPage(doc);
        Assert.True(file.AsSpan().IndexOf(globals) < 0, "das gemeinsame Symbolwörterbuch steht noch in der Datei");
        Assert.Equal(0, result.DamagedDataRewritten);

        using var after = PdfDocument.Open(file);
        Assert.Null(Td5ImageObject(after, 1).Dictionary.Get(PdfName.DecodeParms) as PdfDictionary);
        Assert.Equal(before.ToString(), Td5ImageOfPage(after, 1).ToString());
        Assert.Equal(beforePixels, Td5Rendered(after, 1));
    }

    /// <summary>
    /// ISO 32000-2, 7.4.7, sentences 25–29, and the rule of docs/FEHLERGEDAECHTNIS.md, No. 1446 (what the copy has to write anew from damaged data it
    /// writes as it could be read, and says so): as before, but behind the dictionary the shared globals hold a code table segment at which the
    /// decoder stops (a prefix length over 32). The image on page 2 is drawn from what was read and reported as damaged; redacting page 1 writes it
    /// anew without the globals, with the pixels it showed, and the result counts it — one more rewritten part than when page 2 has its own copy of
    /// the globals and keeps its image as stored.
    /// </summary>
    [Fact]
    public void Td5SharedGlobalsThatBreakBehindTheDictionary_Redacted_TheOtherImageRewrittenAndSaid()
    {
        var globals = Td5Globals(breakBehind: true);
        var (_, truncated, _) = Td5Decode(Td5ImageStream(Td5SecondText), 24, 8, globals);
        Assert.True(truncated);

        int separately;
        using (var doc = PdfDocument.Open(Td5TwoPagesWithGlobals(globals, secondSharesThem: false)))
        {
            var (file, result) = Td5RedactFirstPage(doc);
            separately = result.DamagedDataRewritten;
            using var after = PdfDocument.Open(file);
            Assert.Equal("JBIG2Decode", Td5ImageObject(after, 1).Dictionary.GetName(PdfName.Filter)?.Value);
        }

        using (var doc = PdfDocument.Open(Td5TwoPagesWithGlobals(globals)))
        {
            var before = Td5ImageOfPage(doc, 1);
            Assert.Contains(D1DamagedNotice, doc.Problems);
            var beforePixels = Td5Rendered(doc, 1);
            var (file, result) = Td5RedactFirstPage(doc);
            Assert.True(result.DamagedDataRewritten > 0, "das Ergebnis sagt nichts vom neu geschriebenen Bild");
            Assert.Equal(separately + 1, result.DamagedDataRewritten);

            using var after = PdfDocument.Open(file);
            var rewritten = Td5ImageObject(after, 1);
            Assert.Equal("FlateDecode", rewritten.Dictionary.GetName(PdfName.Filter)?.Value);
            Assert.Null(rewritten.Dictionary.Get(PdfName.DecodeParms) as PdfDictionary);
            Assert.Equal(before.ToString(), Td5ImageOfPage(after, 1).ToString());
            Assert.Equal(beforePixels, Td5Rendered(after, 1));
        }
    }

    // ------------------------------------------------------------ ITU-T T.88, 4.3 with 6.4 and 6.6: the combination operators

    /// <summary>
    /// A text region of 7 × 6 whose instances overlap: the flag at (0, 0), the hook at (2, 0) over its right column, the hook at (1, 2) below.
    /// </summary>
    private static readonly D4Text Td5OverlappingText = new(7, 6,
        new D4Strip(0, new D4Instance(0, 0, 1), new D4Instance(2, 0, 0), new D4Instance(5, 0, 1)),
        new D4Strip(2, new D4Instance(1, 2, 0), new D4Instance(4, 2, 1)));

    /// <summary>
    /// ITU-T T.88, 7.4.3.1.1 (bits 7–8, SBCOMBOP: 0 OR, 1 AND, 2 XOR, 3 XNOR), 6.4.5 (step 1, sentence 54; step 4 c x, sentence 108) and
    /// 4.3: each instance is combined into the region with SBCOMBOP, onto SBDEFPIXEL. An arithmetically coded region whose instances overlap
    /// one another, onto a white and a black region: each pixel as the operator gives it, and the region differs from the one with any other
    /// operator (with a white region AND leaves it white, with a black one OR leaves it black: each operator shows on one of the two). REPLACE
    /// is no value of SBCOMBOP.
    /// </summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    public void Td5TextRegion_EachCombinationOperator_AsItsSentenceSays(int op, bool defaultPixel)
    {
        var text = Td5OverlappingText with { Operator = op, DefaultPixel = defaultPixel };
        D4AssertText(text, D4Symbols);
        var region = D4Expected(text, D4Symbols).ToString();
        var trivial = op == 0 && defaultPixel || op == 1 && !defaultPixel;
        Assert.Equal(trivial, region.All(c => c == '\n' || c == (defaultPixel ? 'X' : '.')));
        foreach (var other in Enumerable.Range(0, 4).Where(o => o != op && !trivial))
            Assert.NotEqual(D4Expected(text with { Operator = other }, D4Symbols).ToString(), region);
    }

    /// <summary>
    /// ITU-T T.88, 7.4.5.1.1 (bits 4–6, HCOMBOP: 0 OR, 1 AND, 2 XOR, 3 XNOR, 4 REPLACE), 6.6.5 (step 1, sentence 28), 6.6.5.2 (sentence 9)
    /// and 4.3: each pattern is combined into the region with HCOMBOP, onto HDEFPIXEL. A grid of 3 × 2 points three pixels apart — the
    /// patterns of four overlap by one column and one row —, onto a white and a black region: each pixel as the operator gives it (REPLACE:
    /// the later pattern, white pixels too), and the region differs from the one with any other operator wherever an operator is not trivial
    /// (AND on white, OR on black).
    /// </summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    public void Td5HalftoneRegion_EachCombinationOperator_AsItsSentenceSays(int op, bool defaultPixel)
    {
        var h = new D4Halftone(10, 7, new D4Grid(3, 2, 0, 0, 3 * 256, 0), [[3, 1, 2], [2, 3, 1]]) { Operator = op, DefaultPixel = defaultPixel };
        D4AssertHalftone(h, D4Patterns);
        var region = D4Expected(h, D4Patterns).ToString();
        var trivial = op == 0 && defaultPixel || op == 1 && !defaultPixel;
        Assert.Equal(trivial, region.All(c => c == '\n' || c == (defaultPixel ? 'X' : '.')));
        foreach (var other in Enumerable.Range(0, 5).Where(o => o != op && !trivial))
            Assert.NotEqual(D4Expected(h with { Operator = other }, D4Patterns).ToString(), region);
    }

    // ------------------------------------------------------------ ITU-T T.88, 5.6: the edges of a bitmap on the page

    /// <summary>A bitmap of 8 × 4 with its left column and the start of its top row black: no turn or mirror maps it onto itself.</summary>
    private static readonly bool[] Td5Corner = D1Bitmap(8, 4, (x, y) => x == 0 || y == 0 && x < 3);

    /// <summary>
    /// A page of <paramref name="width"/> × <paramref name="height"/> with /Rotate <paramref name="rotate"/> that draws the JBIG2 image of
    /// <see cref="Td5Corner"/> with <paramref name="place"/>.
    /// </summary>
    private static byte[] Td5OrientationFile(int width, int height, string place, int rotate = 0)
    {
        byte[] data = [.. D1Page(8, 4), .. D1MmrRegion(1, Td5Corner, 8, 4)];
        return DocumentStructureNormTests.FileOf(
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] /Rotate {rotate} " +
            "/Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {place.Length} >>\nstream\n{place}\nendstream",
            "<< /Type /XObject /Subtype /Image /Width 8 /Height 4 /ColorSpace /DeviceGray /BitsPerComponent 1 /Filter /JBIG2Decode " +
            $"/Length {data.Length} >>\nstream\n{Encoding.Latin1.GetString(data)}\nendstream");
    }

    /// <summary>
    /// ITU-T T.88, 5.6, sentences 9–11: left, right, top and bottom name the edges of the bitmap (Figure 2), not a physical side — printed, its
    /// left edge may lie along any edge of the paper. In PDF the decoded bitmap is an image like any other (ISO 32000-2, 7.4.7): where its edges
    /// go is decided by the image matrix (ISO 32000-2, 8.9.5) and by the turn of the page (/Rotate), on the screen and in printing alike. The case:
    /// a matrix that turns the image a quarter clockwise, and an upright image on a page turned by 90 — the left column of the bitmap lies along
    /// the top edge of the drawn page, its top row along the right edge. The counter case: the upright image on an upright page, the left column
    /// along the left edge. Each pixel of the bitmap is looked at in the middle of its cell (ten device pixels a bitmap pixel).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Td5Jbig2Image_ItsLeftEdgeLiesWhereTheImageMatrixAndThePagePutIt(bool forPrint)
    {
        string Seen(byte[] file, Func<int, int, (int X, int Y)> cell)
        {
            using var doc = PdfDocument.Open(file);
            var page = doc.Pages[0];
            using var bitmap = SkiaRenderer.RenderPage(PageInterpreter.Build(doc, page, forPrint: forPrint), doc, page, 1, new ImageCache());
            return D1Picture(D1Bitmap(8, 4, (i, j) =>
            {
                var (x, y) = cell(i, j);
                return bitmap.GetPixel(x, y).Red < 128;
            }), 8);
        }
        var picture = D1Picture(Td5Corner, 8);
        Assert.Equal(picture, Seen(Td5OrientationFile(80, 40, "q 80 0 0 40 0 0 cm /Im0 Do Q"), (i, j) => (10 * i + 5, 10 * j + 5)));
        Assert.Equal(picture, Seen(Td5OrientationFile(40, 80, "q 0 -80 40 0 0 80 cm /Im0 Do Q"), (i, j) => (35 - 10 * j, 10 * i + 5)));
        Assert.Equal(picture, Seen(Td5OrientationFile(80, 40, "q 80 0 0 40 0 0 cm /Im0 Do Q", rotate: 90), (i, j) => (35 - 10 * j, 10 * i + 5)));
    }

    // ------------------------------------------------------------ ITU-T T.88, 7.2.7 with 6.2.6: MMR of unknown length

    /// <summary>
    /// ITU-T T.88, 7.2.7, sentences 3 and 5–7, with 6.2.6, sentences 9 and 14–15: an immediate generic region may give its length as 0xFFFFFFFF; with
    /// MMR its data end with 0x00 0x00 and the row count, and since the byte count is not known, the MMR data end with EOFB. Generic regions of
    /// unknown length whose MMR data end with EOFB (the bits behind it in its last byte zero, at different places for the four widths), followed by
    /// the end sequence and a second region of known length below: each page is the same as with the length given, both regions drawn, nothing
    /// reported (Jbig2Decoder.FindGenericEnd; the cases without EOFB: Jbig2Tests.GenericRegionWithUnknownLength_EndsAtTheMarker).
    /// </summary>
    [Fact]
    public void Td5MmrRegionOfUnknownLength_EofbBeforeTheEndSequence_ReadAsWithItsLength()
    {
        const string eofb = "000000000001000000000001";
        var paddings = new SortedSet<int>();
        foreach (var (width, seed) in new[] { (16, 3u), (13, 5u), (21, 7u), (9, 11u), (30, 13u) })
        {
            var upper = Td5Noise(width, 8, seed);
            var lower = Td5Noise(width, 4, seed + 100);
            var mmr = D4Mmr(upper);
            var bits = string.Concat(mmr.Select(b => D4Binary(b, 8)));
            var last = bits.LastIndexOf('1');
            Assert.Equal(eofb, bits.Substring(last - 23, 24));
            paddings.Add(bits.Length - 1 - last);

            byte[] head = [.. D4RegionInfo(width, 8), 0x01];
            var second = D1MmrRegion(2, Td5Bits(lower), width, 4, y: 8);
            byte[] known = [.. D4Page(width, 12), .. D4Segment(1, 38, [.. head, .. mmr]), .. second];
            byte[] unknown = [.. D4Page(width, 12), 0, 0, 0, 1, 38, 0, 1, 0xFF, 0xFF, 0xFF, 0xFF,
                .. head, .. mmr, 0x00, 0x00, .. D4U32(8), .. second];

            var expected = new D4Bitmap(width, 12);
            D4Draw(expected, upper, 0, 0, 4);
            D4Draw(expected, lower, 0, 8, 4);
            var (withLength, truncated, deviations) = D4Decode(known, width, 12);
            Assert.Equal(expected.ToString(), withLength.ToString());
            Assert.False(truncated);
            Assert.Empty(deviations);
            (var image, truncated, deviations) = D4Decode(unknown, width, 12);
            Assert.Equal(expected.ToString(), image.ToString());
            Assert.False(truncated);
            Assert.Empty(deviations);
        }
        Assert.True(paddings.Count > 1, "EOFB endet bei jeder Breite an derselben Stelle im Byte");
    }

    // ------------------------------------------------------------ ITU-T T.88, Annex E.2: the arithmetic encoder

    /// <summary>
    /// The encoder of ITU-T T.88, E.2 written from its flow charts — CODEMPS (Figure E.7), CODELPS (Figure E.6), RENORME (Figure E.8), BYTEOUT
    /// (Figure E.9), INITENC (Figure E.10), FLUSH (Figure E.11) and SETBITS (Figure E.12) — with the values of Table E.1, counting the branches it
    /// takes. Its bytes are held against those of the program's encoder, so the branches counted are those the same input takes there.
    /// </summary>
    private sealed class Td5MqModel(int contexts)
    {
        // B at BPST − 1 (E.2.8): a byte before the data that is not 0xFF, so CT starts at 12
        private readonly List<byte> _bytes = [0];
        private readonly int[] _index = new int[contexts], _mps = new int[contexts];
        private uint _a = 0x8000, _c;
        private int _ct = 12;

        /// <summary>How often each branch was taken.</summary>
        public Dictionary<string, int> Branches { get; } = [];

        private void Count(string branch) => Branches[branch] = Branches.GetValueOrDefault(branch) + 1;

        /// <summary>ENCODE (E.2.2) with CODE1 and CODE0 (E.2.3): the decision is the MPS of its context or the LPS.</summary>
        public void Encode(int cx, int d)
        {
            var qe = (uint)MqDecoder.Qe[_index[cx]];
            _a -= qe;
            if (d == _mps[cx])
            {
                if ((_a & 0x8000) != 0)
                {
                    Count("CODEMPS ohne Renormierung");
                    _c += qe;
                    return;
                }
                if (_a < qe)
                {
                    Count("CODEMPS mit Tausch");
                    _a = qe;
                }
                else
                {
                    Count("CODEMPS ohne Tausch");
                    _c += qe;
                }
                _index[cx] = MqDecoder.Nmps[_index[cx]];
            }
            else
            {
                if (_a < qe)
                {
                    Count("CODELPS mit Tausch");
                    _c += qe;
                }
                else
                {
                    Count("CODELPS ohne Tausch");
                    _a = qe;
                }
                if (MqDecoder.Switch[_index[cx]])
                {
                    Count("CODELPS SWITCH");
                    _mps[cx] = 1 - _mps[cx];
                }
                _index[cx] = MqDecoder.Nlps[_index[cx]];
            }
            do
            {
                _a <<= 1;
                _c <<= 1;
                if (--_ct == 0) ByteOut();
            }
            while ((_a & 0x8000) == 0);
        }

        private void ByteOut()
        {
            if (_bytes[^1] == 0xFF)
            {
                Count("BYTEOUT nach 0xFF");
                if (_c >= 0x8000000) Count("BYTEOUT nach 0xFF, Stopfbit mit Übertrag");
                Stuffed();
            }
            else if (_c < 0x8000000)
            {
                Count("BYTEOUT ohne Übertrag");
                Plain();
            }
            else
            {
                _bytes[^1]++;
                if (_bytes[^1] == 0xFF)
                {
                    Count("BYTEOUT Übertrag macht 0xFF");
                    _c &= 0x7FFFFFF;
                    Stuffed();
                }
                else
                {
                    Count("BYTEOUT Übertrag");
                    Plain();
                }
            }
        }

        private void Plain()
        {
            _bytes.Add((byte)(_c >> 19 & 0xFF));   // B holds eight bits; a carry above them went into the byte before
            _c &= 0x7FFFF;
            _ct = 8;
        }

        private void Stuffed()
        {
            _bytes.Add(checked((byte)(_c >> 20)));
            _c &= 0xFFFFF;
            _ct = 7;
        }

        /// <summary>FLUSH with SETBITS, nothing trimmed, then the marker code 0xAC; the bytes from BPST on.</summary>
        public byte[] Flush()
        {
            var tempC = _c + _a;
            _c |= 0xFFFF;
            if (_c >= tempC)
            {
                Count("SETBITS mit Abzug von 0x8000");
                _c -= 0x8000;
            }
            else
            {
                Count("SETBITS ohne Abzug");
            }
            _c <<= _ct;
            ByteOut();
            _c <<= _ct;
            ByteOut();
            if (_bytes[^1] != 0xFF)
            {
                Count("FLUSH fügt 0xFF an");
                _bytes.Add(0xFF);
            }
            else
            {
                Count("FLUSH endet schon auf 0xFF");
            }
            _bytes.Add(0xAC);
            return [.. _bytes.Skip(1)];
        }
    }

    /// <summary>
    /// ITU-T T.88, E.2.4 and E.2.6 to E.2.9 (CODEMPS, CODELPS, RENORME, BYTEOUT, FLUSH, SETBITS) and E.3.4: 24 streams of 4 000 decisions in four
    /// contexts of different skew, from a fixed seed, through the program's encoder (MqEncoder) and through the encoder of the flow charts
    /// (<see cref="Td5MqModel"/>): the same bytes each time, and together they take every branch — among them the carry that turns the last byte
    /// into 0xFF, a carry into the stuff bit after a 0xFF, both ways of SETBITS and both ends of FLUSH. Checked without data of the standard: each
    /// stream decodes back to its decisions and the decoder ends on the marker; after every 0xFF before the marker comes a byte of at most 0x8F
    /// (E.3.4, sentences 9, 12 and 13: a higher one would be a marker code; the stuff bit, the top bit of that byte, holds any carry and may be
    /// 1 — it is 1 in one of these streams); the data end as FLUSH ends them, with one 0xFF and the marker code 0xAC.
    /// </summary>
    [Fact]
    public void Td5ArithmeticEncoder_EveryBranchOfE2_SameBytesAsTheFlowCharts_DecodedBack()
    {
        int[] ones = [2000, 20000, 45000, 32768];   // per context: decisions of 1 among 65 536
        var branches = new Dictionary<string, int>();
        var stuffBitsSet = 0;
        for (var seed = 1u; seed <= 24; seed++)
        {
            var decisions = new List<(int Cx, int D)>();
            var state = seed;
            for (var k = 0; k < 4000; k++)
            {
                state = state * 1103515245 + 12345;
                var cx = (int)(state >> 16) & 3;
                state = state * 1103515245 + 12345;
                decisions.Add((cx, (state >> 16) < ones[cx] ? 1 : 0));
            }
            var encoder = new MqEncoder();
            var model = new Td5MqModel(4);
            var contexts = new byte[4];
            foreach (var (cx, d) in decisions)
            {
                encoder.Encode(contexts, cx, d);
                model.Encode(cx, d);
            }
            var data = encoder.Finish();
            Assert.Equal(model.Flush(), data);
            foreach (var (branch, count) in model.Branches) branches[branch] = branches.GetValueOrDefault(branch) + count;

            Assert.Equal([0xFF, 0xAC], data[^2..]);
            Assert.NotEqual(0xFF, data[^3]);
            for (var i = 0; i < data.Length - 2; i++)
            {
                if (data[i] != 0xFF) continue;
                Assert.InRange(data[i + 1], 0, 0x8F);
                if (data[i + 1] >= 0x80) stuffBitsSet++;
            }
            var decoder = new MqDecoder(data, 0, data.Length);
            var read = new byte[4];
            foreach (var (cx, d) in decisions) Assert.Equal(d, decoder.Decode(read, cx));
            Assert.True(decoder.AtMarker, $"Saat {seed}: der Dekodierer endet nicht auf der Marke");
            Assert.Equal(0, decoder.PastEnd);
        }

        string[] all =
        [
            "CODEMPS ohne Renormierung", "CODEMPS mit Tausch", "CODEMPS ohne Tausch", "CODELPS mit Tausch", "CODELPS ohne Tausch", "CODELPS SWITCH",
            "BYTEOUT ohne Übertrag", "BYTEOUT Übertrag", "BYTEOUT Übertrag macht 0xFF",
            "BYTEOUT nach 0xFF", "BYTEOUT nach 0xFF, Stopfbit mit Übertrag",
            "SETBITS mit Abzug von 0x8000", "SETBITS ohne Abzug", "FLUSH fügt 0xFF an", "FLUSH endet schon auf 0xFF",
        ];
        Assert.All(all, branch => Assert.True(branches.GetValueOrDefault(branch) > 0, $"Zweig nicht erreicht: {branch}"));
        Assert.True(stuffBitsSet > 0, "kein Byte nach 0xFF trägt einen Übertrag im Stopfbit");
    }
}
