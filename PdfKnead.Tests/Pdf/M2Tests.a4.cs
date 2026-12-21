using System.IO.Compression;
using PdfKnead.Core.Fonts;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Scanning;
using PdfKnead.Core.Scanning.Escl;
using PdfKnead.Core.Scanning.Wia;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package a4 (ISO/IEC 15948, 4.2 to 5.6: colour spaces, alpha separation, chunk naming and ordering): tests written
/// from the sentences of the standard — chunks of the colour space change no sample, an opaque image is written without alpha, an unknown
/// critical chunk is reported to the user on every way that reads a PNG, two chunks of the colour space that should not stand together are
/// read. The PNG helpers are those of package a3.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary>An iCCP chunk with a profile of zero bytes packed by zlib (the reader does not use the profile).</summary>
    private static byte[] A4Iccp()
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true)) z.Write(new byte[128]);
        return A3Chunk("iCCP", [.. "Probe"u8, 0, 0, .. output.ToArray()]);
    }

    /// <summary>gAMA of 1.0, cHRM of made-up chromaticities, sRGB with intent 0 (perceptual).</summary>
    private static readonly byte[] A4Gamma = A3Chunk("gAMA", [0, 1, 0x86, 0xA0]);

    private static readonly byte[] A4Chromaticities = A3Chunk("cHRM", [0, 0, 0x7A, 0x26, 0, 0, 0x80, 0x84, 0, 0, 0xFA, 0, 0, 0, 0x80, 0xE8, 0, 0, 0x75, 0x30,
        0, 0, 0xEA, 0x60, 0, 0, 0x3A, 0x98, 0, 0, 0x17, 0x70]);

    private static readonly byte[] A4Srgb = A3Chunk("sRGB", [0]);

    private static readonly byte[] A4Samples = [10, 20, 30, 0, 40, 50, 60, 128, 70, 80, 90, 255, 200, 150, 100, 7];

    // ------------------------------------------------------------ 4.2: colour spaces

    /// <summary>
    /// ISO/IEC 15948, 4.2, sentences 1–13 (reader): the colour space of the samples may be given by an ICC profile, by sRGB or by gamma and
    /// chromaticities; gamma never applies to alpha, which stays a linear fraction of opacity. PDF-Knead passes these chunks over: an RGBA
    /// image with gAMA, cHRM, iCCP or sRGB (each on its own) gives exactly the samples and the opacity of the same file without them.
    /// </summary>
    [Fact]
    public void A4_ColourSpaceChunks_PassedOver_SamplesAndAlphaUnchanged()
    {
        var plain = PngDecoder.Decode(A3Rgb(2, 2, A4Samples, true)).Pixels;
        Assert.Equal(A4Samples, plain);
        foreach (var chunk in new[] { A4Gamma, A4Chromaticities, A4Iccp(), A4Srgb })
            Assert.Equal(plain, PngDecoder.Decode(A3Rgb(2, 2, A4Samples, true, chunk)).Pixels);
    }

    // ------------------------------------------------------------ 4.3.2: alpha separation

    /// <summary>
    /// ISO/IEC 15948, 4.3.2, sentences 1 and 2 (writer, the condition met): when every alpha sample is at its maximum the alpha channel may
    /// be left out. An image of PDF-Knead that is opaque everywhere is written without one — with more than 256 colours as RGB (colour type
    /// 2), with three colours as a palette without tRNS — and reads back with every pixel opaque.
    /// </summary>
    [Fact]
    public void A4_OpaqueRgbaImage_WrittenWithoutAlphaChannel()
    {
        var cases = new (int Width, byte[] Pixels, int Type)[]
        {
            (20, A3ManyColours(20 * 15, alpha: true), 2),
            (4, [10, 20, 30, 255, 40, 50, 60, 255, 70, 80, 90, 255, 10, 20, 30, 255], 3),
        };
        foreach (var (width, pixels, type) in cases)
        {
            var exported = ImageExport.Export(new RgbaImage(width, pixels.Length / 4 / width, pixels));
            var chunks = A3Chunks(exported.Data);
            Assert.Equal(type, chunks[0].Body[9]);
            Assert.DoesNotContain(chunks, c => c.Type == "tRNS");
            Assert.Equal(pixels, PngDecoder.Decode(exported.Data).Pixels);
        }
    }

    // ------------------------------------------------------------ 5.4: an unknown critical chunk

    /// <summary>A true colour PNG of 8 × 8 pixels with the critical chunk „CRIT“ (unknown to every decoder) before the image data.</summary>
    private static byte[] A4WithUnknownCriticalChunk()
    {
        var samples = new byte[8 * 8 * 3];
        for (var i = 0; i < samples.Length; i++) samples[i] = (byte)(i * 5);
        return A3Rgb(8, 8, samples, false, A3Chunk("CRIT", [1, 2, 3]));
    }

    /// <summary>
    /// ISO/IEC 15948, 5.4, sentences 15–28 and 30 (reader, way „Scannen“): an unknown chunk whose ancillary bit is 0 means the image holds
    /// something the decoder cannot interpret safely, and the user is told. A scanner page with such a chunk is refused with the message of
    /// a damaged or unknown image — over eSCL and over WIA — and never taken as a page.
    /// </summary>
    [Fact]
    public void A4_UnknownCriticalChunk_ScannedPage_RefusedWithAMessage()
    {
        var file = A4WithUnknownCriticalChunk();
        var escl = Assert.ThrowsAny<ScanException>(() => EsclImage.Decode(file, "image/png", 300));
        Assert.False(string.IsNullOrWhiteSpace(escl.Message));
        var wia = Assert.ThrowsAny<ScanException>(() => WiaImage.Decode(new ArrayPageData(file), 300, false));
        Assert.False(string.IsNullOrWhiteSpace(wia.Message));
    }

    // ------------------------------------------------------------ 5.6: chunk ordering

    /// <summary>
    /// ISO/IEC 15948, 5.6, sentences 12 and 13 (reader, the case the ordering rules advise against): iCCP and sRGB should not stand in one
    /// file. One that has both, in either order, is read like the same file without them — the reader uses neither, and both together are no
    /// error.
    /// </summary>
    [Fact]
    public void A4_IccpAndSrgbTogether_ReadAsWithout()
    {
        var plain = PngDecoder.Decode(A3Rgb(2, 2, A4Samples, true)).Pixels;
        var iccp = A4Iccp();
        Assert.Equal(plain, PngDecoder.Decode(A3Rgb(2, 2, A4Samples, true, iccp, A4Srgb)).Pixels);
        Assert.Equal(plain, PngDecoder.Decode(A3Rgb(2, 2, A4Samples, true, A4Srgb, iccp)).Pixels);
    }

    /// <summary>
    /// ISO/IEC 15948, 5.4, sentences 15–28 and 30 (reader, way „Anmerkungen und Formulare bearbeiten“): a colour glyph image with an unknown
    /// critical chunk holds something the decoder cannot interpret safely, and the user is to be told. The glyph images of a signature font
    /// reach PDF-Knead when the user imports the font; a font whose glyph images (sbix, CBDT, SVG) all carry such a chunk is reported there,
    /// not taken in silently with its outlines in place of the images.
    /// </summary>
    [Theory]
    [InlineData(A3GlyphTable.Sbix)]
    [InlineData(A3GlyphTable.Cbdt)]
    [InlineData(A3GlyphTable.Svg)]
    public void A4_ColourGlyphWithUnknownCriticalChunk_ImportTellsTheUser(A3GlyphTable table)
    {
        var data = A3ColourFont(table, A4WithUnknownCriticalChunk(), 8, 8);
        var font = OpenTypeFont.Parse(data);
        Assert.NotNull(ColorGlyphs.For(font));
        var folder = Directory.CreateTempSubdirectory("pdfk-m2-a4-");
        try
        {
            var file = Path.Combine(folder.FullName, "Farbschrift mit unbekanntem Block.ttf");
            File.WriteAllBytes(file, data);
            var result = SignatureFonts.Import(file, [Path.Combine(folder.FullName, "ziel")]);
            Assert.True(result.Error is not null, $"{table}: die Schrift wurde ohne Hinweis übernommen ({result.File})");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// ISO/IEC 15948, 5.4, the example: the hypothetical chunk type „cHNk“ is ancillary (first letter lower case), public, of the reserved bit 0
    /// and safe to copy. A decoder that does not know it passes it over and shows the image; written with a capital first letter it is
    /// critical, and the decoder refuses the image as one it cannot safely interpret — marked so that the import of a colour font can say why
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1432).
    /// </summary>
    [Fact]
    public void A4_ExampleChunkTypeCHNk_AncillaryPassedOver_ItsCriticalFormRefused()
    {
        Assert.Equal(A8GreyPixels, PngDecoder.Decode(A8Grey([A8Chunk("cHNk", [1, 2, 3])])).Pixels);
        var error = Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(A8Grey([A8Chunk("CHNk", [1, 2, 3])])));
        Assert.True(PngDecoder.IsUnknownCriticalChunk(error));
    }
}
