using System.Text;
using PdfKnead.Core.Fonts;
using PdfKnead.Core.Fonts.Layout;
using PdfKnead.Core.Imaging;
using PdfKnead.Tests.Fonts;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package v2 of the review of M2a (ISO/IEC 15948, clauses 1 and 4): significant bits recorded beside the image data
/// and passed over by the reader, and the media type of PNG named in a data address of a colour glyph in any case. The PNG files are built
/// with the helpers of package a8 (prefix A8); the image loader reads them from files of their own (helpers with the prefix V2).
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ 4.1: significant bits

    /// <summary>
    /// ISO/IEC 15948, 4.1, sentence 22 (its second part: the number of significant bits of each channel of the reference image may be
    /// recorded), with 11.3.3.4 and 12.5 (side Lesen): an sBIT chunk tells how many bits of each channel were significant in the source, and
    /// the reader does not use it (Teilbereich PNG-4). A grey image of 8 bits with sBIT 5, a palette image with sBIT standing before its
    /// PLTE, and a true colour image with alpha with four values — and each of them with a value of 0 and with one above the sample depth,
    /// which 11.3.3.4 does not allow — give exactly the pixels of the same datastream without sBIT, from the decoder and from the image
    /// loader that „Bild ersetzen“ uses.
    /// </summary>
    [Theory]
    [InlineData("grau", new byte[] { 5 })]
    [InlineData("grau", new byte[] { 0 })]
    [InlineData("grau", new byte[] { 9 })]
    [InlineData("palette", new byte[] { 5, 6, 5 })]
    [InlineData("palette", new byte[] { 0, 6, 5 })]
    [InlineData("palette", new byte[] { 5, 9, 5 })]
    [InlineData("rgba", new byte[] { 5, 6, 5, 4 })]
    [InlineData("rgba", new byte[] { 0, 6, 5, 4 })]
    [InlineData("rgba", new byte[] { 5, 6, 5, 9 })]
    public void V2_SignificantBits_PassedOver_SamePixelsAsWithout(string kind, byte[] significant)
    {
        var plain = V2SbitImage(kind, null);
        var marked = V2SbitImage(kind, significant);
        Assert.NotEqual(plain, marked);
        var expected = PngDecoder.Decode(plain);
        var decoded = PngDecoder.Decode(marked);
        Assert.Equal((expected.Width, expected.Height, false), (decoded.Width, decoded.Height, decoded.Damaged));
        Assert.Equal(expected.Pixels, decoded.Pixels);
        Assert.Equal(expected.Pixels, V2Loaded(plain).Pixels);
        Assert.Equal(expected.Pixels, V2Loaded(marked).Pixels);
    }

    /// <summary>
    /// A small image of the kind with an sBIT chunk of <paramref name="significant"/> before the image data (before PLTE for the palette
    /// image), or without sBIT for null: grey 3 × 2 of 8 bits, a palette image 3 × 1 of 8 bits with three entries, RGBA 2 × 2 of 8 bits.
    /// </summary>
    private static byte[] V2SbitImage(string kind, byte[]? significant)
    {
        byte[][] sbit = significant is null ? [] : [A8Chunk("sBIT", significant)];
        return kind switch
        {
            "grau" => A8Png([A8Chunk("IHDR", A8Header(3, 2, 8, 0)), .. sbit, A8Chunk("IDAT", A8Zlib([0, 8, 120, 248, 0, 16, 136, 255])),
                A8Chunk("IEND", [])]),
            "palette" => A8Png([A8Chunk("IHDR", A8Header(3, 1, 8, 3)), .. sbit, A8Chunk("PLTE", [200, 16, 32, 8, 160, 48, 24, 40, 232]),
                A8Chunk("IDAT", A8Zlib([0, 2, 0, 1])), A8Chunk("IEND", [])]),
            _ => A8Png([A8Chunk("IHDR", A8Header(2, 2, 8, 6)), .. sbit,
                A8Chunk("IDAT", A8Zlib([0, 248, 4, 136, 240, 8, 252, 16, 32, 0, 64, 128, 192, 16, 200, 100, 50, 25])), A8Chunk("IEND", [])]),
        };
    }

    /// <summary>The image the image loader gives for <paramref name="png"/> as a file of its own (the way of „Bild einfügen“ and „Bild ersetzen“).</summary>
    private static RgbaImage V2Loaded(byte[] png)
    {
        var folder = Directory.CreateTempSubdirectory("pdfk-m2-v2-");
        try
        {
            var path = Path.Combine(folder.FullName, "bild.png");
            File.WriteAllBytes(path, png);
            var image = Services.ImageLoader.Load(path, Services.ImageLoader.MaxPictureSide);
            Assert.NotNull(image);
            return image;
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // ------------------------------------------------------------ 1: the media type image/png

    /// <summary>
    /// ISO/IEC 15948, 1, sentence 8 (side Lesen, Fall; way „Anmerkungen und Formulare bearbeiten“, the colour glyphs of a signature): the
    /// norm defines the media type „image/png“. Type and subtype of a media type are not case-sensitive (RFC 2045, 5.1), nor is the scheme of
    /// an address (RFC 3986, 3.1). A colour font with an SVG table whose glyph images stand as data addresses — once written
    /// „DATA:IMAGE/PNG;BASE64,“ and once „data:Image/PNG;base64,“ — gives every glyph the image and position it has with the address in
    /// lower case, and a name composes to the same image.
    /// </summary>
    [Theory]
    [InlineData("DATA:IMAGE/PNG;BASE64,")]
    [InlineData("data:Image/PNG;base64,")]
    public void V2_SvgGlyphImage_MediaTypeInAnyCase_SameImage(string prefix)
    {
        var original = ColorFontBuilder.Build(ColorFontBuilder.Kind.SvgShared, 64);
        var changed = V2Replaced(original, "data:image/png;base64,"u8.ToArray(), Encoding.ASCII.GetBytes(prefix));
        Assert.NotEqual(original, changed);
        var plain = OpenTypeFont.Parse(original);
        var font = OpenTypeFont.Parse(changed);
        var reference = ColorGlyphs.For(plain)!;
        var colour = ColorGlyphs.For(font);
        Assert.True(colour is not null, $"„{prefix}“: die Schrift hat keine Farbzeichen mehr");
        foreach (var letter in "AaZ")
        {
            var glyph = plain.GlyphForUnicode(letter);
            var expected = reference.Glyph(glyph)!.Value;
            var actual = colour.Glyph(glyph);
            Assert.True(actual is not null, $"„{prefix}“: das Zeichen {letter} hat kein Bild");
            Assert.Equal((expected.X, expected.Y, expected.Image.Width, expected.Image.Height),
                (actual.Value.X, actual.Value.Y, actual.Value.Image.Width, actual.Value.Image.Height));
            Assert.Equal(expected.Image.Pixels, actual.Value.Image.Pixels);
        }
        var name = reference.Compose(TextShaper.For(plain).Shape("Aa"), plain.UnitsPerEm)!;
        var composed = colour.Compose(TextShaper.For(font).Shape("Aa"), font.UnitsPerEm);
        Assert.NotNull(composed);
        Assert.Equal(name.Pixels, composed.Pixels);
    }

    /// <summary><paramref name="data"/> with every <paramref name="from"/> replaced by <paramref name="to"/> of the same length.</summary>
    private static byte[] V2Replaced(byte[] data, byte[] from, byte[] to)
    {
        Assert.Equal(from.Length, to.Length);
        var copy = (byte[])data.Clone();
        for (var at = 0; copy.AsSpan(at).IndexOf(from) is var i and >= 0; at += i + from.Length) to.CopyTo(copy, at + i);
        return copy;
    }
}
