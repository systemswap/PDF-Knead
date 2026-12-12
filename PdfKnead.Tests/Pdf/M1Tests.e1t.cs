using System.Globalization;
using System.Text;
using PdfKnead.Core.Fonts;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;
using PdfKnead.Rendering;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M1, package e1t: ISO 32000-1, C.2 (the architectural limits of the first edition, Table C.1 and the constraints
/// after it) — what a reader accommodates up to the limits, what the writer keeps within them, and what a foreign part beyond them becomes
/// when it is saved.
/// </summary>
public sealed partial class M1NormTests
{
    /// <summary>The file as PDF-Knead saves it, with the given pages (null: the pages of the file as they are).</summary>
    private static byte[] E1tSave(PdfDocument doc, IReadOnlyList<PageItem>? pages = null, PdfSaveOptions? options = null)
    {
        using var output = new MemoryStream();
        PdfWriter.Write(doc, pages ?? PageItem.From(doc), output, options ?? new PdfSaveOptions());
        return output.ToArray();
    }

    /// <summary>The content of a page as one stream: its parts in their order, an end of line between two.</summary>
    private static byte[] E1tContent(PdfDocument doc, PdfPage page)
    {
        var contents = page.Dictionary.Get(PdfName.Get("Contents"));
        using var all = new MemoryStream();
        foreach (var part in contents is PdfArray parts ? Enumerable.Range(0, parts.Count).Select(parts.Get) : [contents])
        {
            all.Write(doc.GetStreamData(Assert.IsType<PdfStream>(part)));
            all.WriteByte((byte)'\n');
        }
        return all.ToArray();
    }

    /// <summary>The deepest nesting of q and Q in a content stream (a Q without its q restores nothing).</summary>
    private static int E1tNesting(byte[] content)
    {
        var parser = new ContentParser(content);
        var (depth, deepest) = (0, 0);
        for (var op = parser.Next(); op is not null; op = parser.Next())
            if (op == "q") deepest = Math.Max(deepest, ++depth);
            else if (op == "Q") depth = Math.Max(0, depth - 1);
        return deepest;
    }

    /// <summary>The page drawn at one pixel per point.</summary>
    private static SkiaSharp.SKBitmap E1tDrawn(PdfDocument doc) =>
        SkiaRenderer.RenderPage(PageInterpreter.Build(doc, doc.Pages[0]), doc, doc.Pages[0], 1, new ImageCache());

    /// <summary>The colour of the pixel at a point of a page <paramref name="height"/> points high (y upwards, as on the page).</summary>
    private static (int R, int G, int B) E1tPixel(SkiaSharp.SKBitmap bitmap, double x, double y, double height)
    {
        var c = bitmap.GetPixel((int)x, (int)(height - y));
        return (c.Red, c.Green, c.Blue);
    }

    // ------------------------------------------------------------ the q/Q nesting a writer keeps

    /// <summary>
    /// ISO 32000-1, C.2, sentence 5 (second part: a writer stays within the limits of Table C.1) with the q/Q nesting of Table C.1 (28): the
    /// same page gets one more element fixed into its content in 30 rounds, each round opening the file the round before saved. The content
    /// of the page after the last round nests q and Q no deeper than 28 levels.
    /// </summary>
    [Fact]
    public void Writer_APageGivenOneElementInEachOf30Saves_NestsQNoDeeperThan28()
    {
        var file = TestFiles.Build(new()
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            [3] = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 400 400]/Resources<<>>/Contents 4 0 R>>",
            [4] = ("", "0 0 1 rg 20 20 60 60 re f"),
        });
        var pixels = RgbaImage.Blank(8, 4);
        for (var i = 0; i < 8 * 4; i++) ((byte[])[20, 40, (byte)(i * 7), 255]).CopyTo(pixels.Pixels, i * 4);
        var depths = new List<int>();
        for (var round = 1; round <= 30; round++)
        {
            using var doc = PdfDocument.Open(file);
            var page = PageItem.From(doc)[0];
            var x = 100 + round * 8;
            var signature = new ImageElement { Rect = new PdfRectangle(x, 300, x + 8, 304), Image = pixels, IsSignature = true };
            file = E1tSave(doc, [page.WithElements([.. page.Elements, signature])]);
            using var saved = PdfDocument.Open(file);
            depths.Add(E1tNesting(E1tContent(saved, saved.Pages[0])));
        }
        Assert.True(depths[^1] <= 28,
            $"Schachtelung nach Runde 1: {depths[0]}, 2: {depths[1]}, 28: {depths[27]}, 29: {depths[28]}, 30: {depths[29]}");
    }

    // ------------------------------------------------------------ numbers of a foreign part beyond the limits

    /// <summary>
    /// ISO 32000-1, C.2, sentences 7–15, 23 and 24 (Table C.1: the integer from −2³¹ to 2³¹ − 1, the real up to about 3.403 × 10³⁸ with
    /// about five decimal digits; a foreign part): a dictionary of a foreign file holds a real written out in digits that is larger than the
    /// largest real of the table (10³⁹) and the integer 2³¹, one above the largest integer. What a foreign file brings stays when it is
    /// saved — the bounds of the table bind only the values the writer makes itself: read again, the copy holds a number of the same size
    /// and the integer 2147483648, and it reads without a problem.
    /// </summary>
    [Fact]
    public void Foreign_NumbersBeyondTheTableOfLimits_KeepTheirValuesInTheCopy()
    {
        var real = "1" + new string('0', 39) + ".0";
        var file = DocumentStructureNormTests.FileOf(
            $"<< /Type /Catalog /Pages 2 0 R /Werte << /Reell {real} /Ganz 2147483648 >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>");
        static double Value(PdfObject? number) => number switch
        {
            PdfReal r => r.Value,
            PdfInteger i => i.Value,
            _ => double.NaN,
        };
        using (var doc = PdfDocument.Open(file))
        {
            var values = doc.Catalog!.GetDictionary(PdfName.Get("Werte"))!;
            Assert.Equal(1e39, Value(values.Get(PdfName.Get("Reell"))));
            Assert.Equal(2147483648L, Assert.IsType<PdfInteger>(values.Get(PdfName.Get("Ganz"))).Value);
        }

        using var copy = DocumentStructureNormTests.Saved(file);
        Assert.False(copy.WasRepaired);
        Assert.Empty(copy.Problems);
        Assert.Equal(1, copy.PageCount);
        var written = copy.Catalog!.GetDictionary(PdfName.Get("Werte"))!;
        Assert.Equal(1e39, Value(written.Get(PdfName.Get("Reell"))));
        Assert.Equal(2147483648L, Assert.IsType<PdfInteger>(written.Get(PdfName.Get("Ganz"))).Value);
    }

    // ------------------------------------------------------------ what a reader accommodates

    /// <summary>One of 29 colours that lie far apart from each other and from white (the digits of 1 … 29 in base 4, a third each).</summary>
    private static (int R, int G, int B) E1tLevelColour(int level)
    {
        var k = level + 1;
        return (k % 4 * 85, k / 4 % 4 * 85, k / 16 % 4 * 85);
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentences 18 and 19 (Table C.1, the row of the q/Q nesting: 28; its note is informative) with sentence 4 (a reader
    /// accommodates the limits of the table): a page nests 28 q, each level sets a fill colour of its own; a square is filled inside the
    /// deepest level and one after each Q. Every square is drawn in the colour of the level it is filled in — each Q restores the colour of
    /// the level it returns to.
    /// </summary>
    [Fact]
    public void Reader_TwentyEightNestedQ_EachQRestoresTheColourOfItsLevel()
    {
        const int levels = 28;
        static string Rgb(int level)
        {
            var (r, g, b) = E1tLevelColour(level);
            return string.Create(CultureInfo.InvariantCulture, $"{r / 255.0:0.######} {g / 255.0:0.######} {b / 255.0:0.######} rg");
        }
        static (double X, double Y) Place(int level) => (10 + level % 6 * 45, 10 + level / 6 * 45);
        string Square(int level)
        {
            var (x, y) = Place(level);
            return string.Create(CultureInfo.InvariantCulture, $"{x} {y} 20 20 re f\n");
        }

        var content = new StringBuilder(Rgb(0) + "\n");
        for (var level = 1; level <= levels; level++) content.Append("q ").Append(Rgb(level)).Append('\n');
        content.Append(Square(levels));
        for (var level = levels - 1; level >= 0; level--) content.Append("Q\n").Append(Square(level));
        var file = TestFiles.Build(new()
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            [3] = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 300]/Resources<<>>/Contents 4 0 R>>",
            [4] = ("", content.ToString()),
        });
        using var doc = PdfDocument.Open(file);
        Assert.Equal(levels, E1tNesting(E1tContent(doc, doc.Pages[0])));
        using var drawn = E1tDrawn(doc);
        var wrong = new List<string>();
        for (var level = 0; level <= levels; level++)
        {
            var (x, y) = Place(level);
            var pixel = E1tPixel(drawn, x + 10, y + 10, 300);
            var nearest = Enumerable.Range(0, levels + 1).MinBy(l =>
            {
                var (r, g, b) = E1tLevelColour(l);
                return (r - pixel.R) * (r - pixel.R) + (g - pixel.G) * (g - pixel.G) + (b - pixel.B) * (b - pixel.B);
            });
            if (nearest != level) wrong.Add($"Ebene {level}: {pixel} wie Ebene {nearest}");
        }
        Assert.True(wrong.Count == 0, string.Join("; ", wrong));
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentences 16, 17, 25–27 (Table C.1: a string in a content stream holds up to 32 767 bytes; the bound is for content
    /// streams only) with sentence 4: a page shows one literal string of exactly 32 767 bytes with Tj. The string is read whole, and the text
    /// read from the page is the string, byte for byte.
    /// </summary>
    [Fact]
    public void Reader_AStringOf32767BytesInAContentStream_IsReadWholeAsText()
    {
        var letters = new StringBuilder(32767);
        for (var i = 0; i < 32767; i++) letters.Append((char)('a' + i * 7 % 26));
        var shown = letters.ToString();
        var file = TestFiles.Build(new()
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            [3] = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 300]/Resources<</Font<</F1 5 0 R>>>>/Contents 4 0 R>>",
            [4] = ("", $"BT /F1 1 Tf 10 100 Td ({shown}) Tj ET"),
            [5] = "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
        });
        using var doc = PdfDocument.Open(file);

        var parser = new ContentParser(E1tContent(doc, doc.Pages[0]));
        byte[]? operand = null;
        for (var op = parser.Next(); op is not null; op = parser.Next())
            if (op == "Tj") operand = Assert.IsType<PdfString>(parser.Operands[0].Object).Bytes;
        Assert.Equal(32767, operand?.Length);

        var text = string.Concat(PageInterpreter.Build(doc, doc.Pages[0]).Text.Select(g => g.Text));
        Assert.Equal(shown.Length, text.Length);
        Assert.Equal(shown, text);
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentences 21, 22 and 33 (Table C.1: the largest CID is 65 535) with sentence 4: a composite font with Identity-H shows
    /// the two-byte code FFFF. It is CID 65 535: the glyph its CIDToGIDMap gives that CID is drawn, the width /W gives that CID moves the next
    /// character, and the text its ToUnicode gives the code is read — no exception on the way.
    /// </summary>
    [Fact]
    public void Reader_IdentityH_TheCodeFFFF_IsCid65535_DrawnWithItsWidthAndRead()
    {
        var program = EmbeddedFonts.LoadStandard("LiberationSans-Regular.ttf");
        var glyph = OpenTypeFont.Parse(program).GlyphForUnicode('Z');
        Assert.True(glyph > 0);
        var map = new byte[2 * 65536];
        map[^2] = (byte)(glyph >> 8);
        map[^1] = (byte)glyph;
        const string toUnicode = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /E1t def /CMapType 2 def\n" +
                                 "1 begincodespacerange <0000> <FFFF> endcodespacerange\n" +
                                 "2 beginbfchar <FFFF> <005A> <0041> <0041> endbfchar\nendcmap CMapName currentdict /CMap defineresource pop end end";
        var file = TestFiles.Build(new()
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            [3] = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]/Resources<</Font<</F1 5 0 R>>>>/Contents 4 0 R>>",
            [4] = ("", "BT /F1 40 Tf 20 100 Td <FFFF0041> Tj ET"),
            [5] = "<</Type/Font/Subtype/Type0/BaseFont/Muster/Encoding/Identity-H/DescendantFonts[6 0 R]/ToUnicode 9 0 R>>",
            [6] = "<</Type/Font/Subtype/CIDFontType2/BaseFont/Muster/CIDSystemInfo<</Registry(Adobe)/Ordering(Identity)/Supplement 0>>" +
                  "/DW 1000/W[65535[2000]]/CIDToGIDMap 8 0 R/FontDescriptor 7 0 R>>",
            [7] = "<</Type/FontDescriptor/FontName/Muster/Flags 32/FontBBox[0 -250 1000 1000]/ItalicAngle 0/Ascent 900/Descent -200/CapHeight 700" +
                  "/StemV 80/FontFile2 10 0 R>>",
            [8] = ("", Encoding.Latin1.GetString(map)),
            [9] = ("", toUnicode),
            [10] = ("", Encoding.Latin1.GetString(program)),
        });
        using var doc = PdfDocument.Open(file);
        var glyphs = PageInterpreter.Build(doc, doc.Pages[0]).Text;
        Assert.Equal(new[] { "Z", "A" }, glyphs.Select(g => g.Text));
        Assert.Equal(20, glyphs[0].X0, 2);
        Assert.Equal(20 + 2000 / 1000.0 * 40, glyphs[1].X0, 2);

        using var drawn = E1tDrawn(doc);
        var ink = 0;
        for (var y = 101; y < 128; y++)
            for (var x = 21; x < 50; x++)
                if (E1tPixel(drawn, x, y, 200).R < 128) ink++;
        Assert.True(ink > 40, $"{ink} Pixel Tinte im Feld des Zeichens");
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentences 20 and 32 (Table C.1: up to 32 colourants or tint components in a DeviceN colour space) with sentence 4: a
    /// DeviceN space of 32 colourants is drawn through its tint transform (here the first three values as red, green and blue). One of 33,
    /// beyond the table, is drawn without an exception, as the program fixes it for more components than it reads
    /// (<see cref="Core.Pdf.PdfLimits.MaxComponents"/>: the first value as grey); its PDF/A copy replaces it (tested in
    /// <see cref="M6NormTests.Pr_PdfACopy_ColourantSpacesWithoutSpecialAlternate"/>).
    /// </summary>
    [Theory]
    [InlineData(32)]
    [InlineData(33)]
    public void Reader_DeviceNOf32Colourants_IsDrawnThroughItsTintTransform_33WithoutAnException(int colourants)
    {
        var names = string.Join(" ", Enumerable.Range(1, colourants).Select(i => $"/F{i}"));
        var program = "{ " + string.Join(" ", Enumerable.Repeat("pop", colourants - 3)) + " }";
        var values = "0.2 0.6 0.9 " + string.Join(" ", Enumerable.Repeat("0", colourants - 3));
        var file = TestFiles.Build(new()
        {
            [1] = "<</Type/Catalog/Pages 2 0 R>>",
            [2] = "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            [3] = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 100 100]/Resources<</ColorSpace<</CS0[/DeviceN[" + names + "]/DeviceRGB 5 0 R]>>>>" +
                  "/Contents 4 0 R>>",
            [4] = ("", $"/CS0 cs {values} scn 20 20 60 60 re f"),
            [5] = ($"/FunctionType 4/Domain[{string.Join(" ", Enumerable.Repeat("0 1", colourants))}]/Range[0 1 0 1 0 1]", program),
        });
        using var doc = PdfDocument.Open(file);
        using var drawn = E1tDrawn(doc);
        var (r, g, b) = E1tPixel(drawn, 50, 50, 100);
        if (colourants == 32)
        {
            Assert.InRange(r, 51 - 8, 51 + 8);
            Assert.InRange(g, 153 - 8, 153 + 8);
            Assert.InRange(b, 230 - 8, 230 + 8);
        }
        else
        {
            Assert.Equal(r, g);
            Assert.Equal(g, b);
            Assert.InRange(r, 51 - 8, 51 + 8);
        }
    }

    // ------------------------------------------------------------ the constraints after Table C.1

    /// <summary>
    /// ISO 32000-1, C.2, sentence 34 (first part: a writer keeps the page between 3 by 3 and 14 400 by 14 400 units of default user space): a
    /// new blank page asked for with 1 by 1 point and with 20 000 by 20 000 points is written within that span — the nearest size within it.
    /// </summary>
    [Theory]
    [InlineData(1, 3)]
    [InlineData(20000, 14400)]
    public void Writer_ANewBlankPage_LiesBetween3And14400Units(double asked, double expected)
    {
        using var blank = BlankPage.CreateDocument(asked, asked, 1);
        using var copy = PdfDocument.Open(E1tSave(blank));
        var box = copy.Pages[0].MediaBox;
        Assert.InRange(box.Width, 3, 14400);
        Assert.InRange(box.Height, 3, 14400);
        Assert.Equal((expected, expected), (box.Width, box.Height));
        Assert.Equal(1.0, copy.Pages[0].UserUnit);
    }

    // ------------------------------------------------------------ a line beginning with endstream inside the data

    /// <summary>The data of the stream /S of <see cref="E1tStreamWithEndstreamLine"/>: one line of it begins with the word endstream.</summary>
    private const string E1tDataWithEndstreamLine = "erste Zeile\nendstream mitten in den Daten\nletzte Zeile";

    /// <summary>A file of one page whose catalogue names, as /S, a stream without filter that holds <see cref="E1tDataWithEndstreamLine"/>.</summary>
    private static byte[] E1tStreamWithEndstreamLine() => DocumentStructureNormTests.FileOf(
        "<< /Type /Catalog /Pages 2 0 R /S 4 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>",
        $"<< /Length {E1tDataWithEndstreamLine.Length} >>\nstream\n{E1tDataWithEndstreamLine}\nendstream");

    /// <summary>
    /// ISO 32000-1, C.2, sentence 39 (a stream should hold no line that begins with endstream but the one that ends it): a file whose stream
    /// holds such a line, with a /Length that counts the data. The stream is read to its length — its data whole, not cut at the line — and
    /// the file is not taken for damaged.
    /// </summary>
    [Fact]
    public void Reader_AStreamWithALineBeginningWithEndstream_IsReadToItsLength()
    {
        using var doc = PdfDocument.Open(E1tStreamWithEndstreamLine());
        Assert.False(doc.WasRepaired);
        Assert.Empty(doc.Problems);
        var stream = doc.Catalog!.GetStream(PdfName.Get("S"))!;
        Assert.Equal(E1tDataWithEndstreamLine.Length, stream.DataLength);
        Assert.Equal(Encoding.Latin1.GetBytes(E1tDataWithEndstreamLine), doc.GetStreamData(stream));
    }

    /// <summary>
    /// ISO 32000-1, C.2, sentence 39 (a foreign part): the same stream of a foreign file, saved. What a foreign file brings stays: read again, the
    /// data of the stream are the same byte for byte, and its /Length is a direct integer equal to the bytes stored, followed by an end of line
    /// and endstream.
    /// </summary>
    [Fact]
    public void Foreign_AStreamWithALineBeginningWithEndstream_KeepsItsDataAndItsLength()
    {
        var copy = P3tSave(E1tStreamWithEndstreamLine());
        using var saved = PdfDocument.Open(copy);
        Assert.False(saved.WasRepaired);
        Assert.Empty(saved.Problems);
        var stream = saved.Catalog!.GetStream(PdfName.Get("S"))!;
        Assert.Equal(Encoding.Latin1.GetBytes(E1tDataWithEndstreamLine), saved.GetStreamData(stream));
        P3tFramedAsAsked(copy, stream);
    }
}
