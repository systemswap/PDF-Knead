using PdfKnead.Core.Imaging;
using PdfKnead.Core.Localization;
using PdfKnead.Core.Scanning.Escl;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package v5 of the review of M2a (TIFF 6.0, sections 2 and 7; ISO/IEC 15948, 15.2.3): the Exif directory of a
/// JPEG — unequal resolutions, a directory without entries, fields of an unexpected type — as the image info and a scanned page read it,
/// and chunk types with the reserved bit set. The Exif blocks are built with the builder of package a9 (<c>A9Exif</c>), the PNG files with
/// the helpers of package a8; own helpers have the prefix V5.
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ TIFF 6.0, section 7: unequal resolutions

    /// <summary>
    /// TIFF 6.0, section 7, sentence 67 (side Lesen, Fall): X and Y resolution may be unequal, and a reader handles that. An Exif block with
    /// XResolution 300/1, YResolution 150/1 and ResolutionUnit 2 (inch), and one with ResolutionUnit 3 and 11 811/100 and 59 055/1 000 pixels
    /// per centimetre, in both byte orders: the image info reads 300 dpi across and 150 dpi down.
    /// </summary>
    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 2)]
    [InlineData(true, 3)]
    [InlineData(false, 3)]
    public void V5_Exif_UnequalResolutions_BothAxesRead(bool little, int unit)
    {
        var exif = new A9Exif(little);
        var (x, y) = unit == 2 ? ((300L, 1L), (150L, 1L)) : ((11_811L, 100L), (59_055L, 1_000L));
        exif.First(exif.Directory([exif.Ascii(0x010F, "Mustermarke"), exif.Rational(0x011A, x), exif.Rational(0x011B, y), exif.Short(0x0128, unit)]));
        var dpi = ImageMetadata.FromJpeg(exif.Jpeg())!.StoredDpi;
        Assert.NotNull(dpi);
        Assert.Equal(300, dpi.Value.X, 2);
        Assert.Equal(150, dpi.Value.Y, 2);
    }

    /// <summary>
    /// TIFF 6.0, section 7, sentence 67 (side Lesen, Gegenfall; way „Scannen“ over eSCL): a scanned page as JPEG whose Exif block names
    /// 300/1 across and 150/1 down (inch), asked for at 200 dpi, gets the resolution asked for — a page has one resolution, and the
    /// unequal one of the device is not taken; the same page with 300/1 both ways gets 300 dpi.
    /// </summary>
    [Theory]
    [InlineData(true, 150, 200)]
    [InlineData(false, 150, 200)]
    [InlineData(true, 300, 300)]
    [InlineData(false, 300, 300)]
    public void V5_ScannedJpeg_UnequalResolutionInExif_TheOneAskedFor(bool little, int down, int dpi)
    {
        var exif = new A9Exif(little);
        exif.First(exif.Directory([exif.Rational(0x011A, (300, 1)), exif.Rational(0x011B, (down, 1)), exif.Short(0x0128, 2)]));
        Assert.Equal(dpi, EsclImage.Decode(exif.Jpeg(), "image/jpeg", 200).Dpi);
    }

    // ------------------------------------------------------------ TIFF 6.0, section 2: a directory without entries

    /// <summary>
    /// TIFF 6.0, section 2, sentence 45 (side Lesen, Gegenfall: a directory breaks the rule of at least one entry): an Exif block whose first
    /// directory has no entries (and the offset 0 behind it) is read without an exception and gives no value — the image info is that of the
    /// same JPEG without the block; an Exif block whose first directory holds make, resolution and orientation and points to an Exif
    /// directory without entries gives those values. Both byte orders.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void V5_Exif_DirectoryWithoutEntries_NoValueNoException(bool little)
    {
        var plain = ImageMetadata.FromJpeg(ImageInfoTests.Jpeg(32, 32, 80))!;
        var empty = new A9Exif(little);
        empty.First(empty.Directory([]));
        var none = ImageMetadata.FromJpeg(empty.Jpeg());
        Assert.NotNull(none);
        Assert.Equal((plain.Make, plain.Model, plain.Software, plain.Taken, plain.Orientation, plain.StoredDpi, plain.Gps),
            (none.Make, none.Model, none.Software, none.Taken, none.Orientation, none.StoredDpi, none.Gps));

        var exif = new A9Exif(little);
        var sub = exif.Directory([]);
        exif.First(exif.Directory([exif.Ascii(0x010F, "Mustermarke"), exif.Short(0x0112, 6), exif.Rational(0x011A, (300, 1)),
            exif.Rational(0x011B, (300, 1)), exif.Short(0x0128, 2), exif.Long(0x8769, sub)]));
        var meta = ImageMetadata.FromJpeg(exif.Jpeg())!;
        Assert.Equal("Mustermarke", meta.Make);
        Assert.Equal(6, meta.Orientation);
        Assert.Equal((300.0, 300.0), meta.StoredDpi);
    }

    // ------------------------------------------------------------ TIFF 6.0, section 2: fields of an unexpected type

    /// <summary>
    /// TIFF 6.0, section 2, sentences 85, 89 and 108 (side Lesen, Gegenfall): a reader checks the type of a field; an unsigned integer may
    /// come as BYTE, SHORT or LONG, and a field of a type it does not expect is skipped. Orientation and ResolutionUnit are integers (SHORT);
    /// as RATIONAL they are skipped: Orientation 13/2 gives no orientation; ResolutionUnit 4/2 and 6/2 give the resolution in the default
    /// unit, inch (TIFF 6.0, section 8) — 300 dpi for XResolution and YResolution 300/1, not the 762 dpi of 6/2 read as centimetres. Both
    /// fields as SHORT (6 and 2) give orientation 6 and 300 dpi. Both byte orders.
    /// </summary>
    [Theory]
    [InlineData("Ausrichtung13/2", true)]
    [InlineData("Ausrichtung13/2", false)]
    [InlineData("Einheit4/2", true)]
    [InlineData("Einheit4/2", false)]
    [InlineData("Einheit6/2", true)]
    [InlineData("Einheit6/2", false)]
    [InlineData("SHORT", true)]
    [InlineData("SHORT", false)]
    public void V5_Exif_IntegerFieldAsRational_Skipped(string variant, bool little)
    {
        var exif = new A9Exif(little);
        var orientation = variant == "Ausrichtung13/2" ? exif.Rational(0x0112, (13, 2)) : exif.Short(0x0112, 6);
        var unit = variant switch
        {
            "Einheit4/2" => exif.Rational(0x0128, (4, 2)),
            "Einheit6/2" => exif.Rational(0x0128, (6, 2)),
            _ => exif.Short(0x0128, 2),
        };
        exif.First(exif.Directory([exif.Ascii(0x010F, "Mustermarke"), orientation, exif.Rational(0x011A, (300, 1)), exif.Rational(0x011B, (300, 1)), unit]));
        var meta = ImageMetadata.FromJpeg(exif.Jpeg())!;
        Assert.Equal("Mustermarke", meta.Make);
        Assert.Equal(variant == "Ausrichtung13/2" ? null : (int?)6, meta.Orientation);
        Assert.Equal((300.0, 300.0), meta.StoredDpi);
    }

    /// <summary>
    /// TIFF 6.0, section 2, sentences 85 and 108 (side Lesen, Gegenfall): XResolution and YResolution are RATIONAL; a reader that checks the
    /// type skips them as SHORT or LONG. Exif blocks in both byte orders with both fields as SHORT 300 and as LONG 300 (ResolutionUnit 2):
    /// the image info has no stored resolution, and the same JPEG as a scanned page over eSCL, asked for at 200 dpi, gets 200; with both as
    /// RATIONAL 300/1 the image info reads 300 dpi and the page gets 300.
    /// </summary>
    [Theory]
    [InlineData(3, true)]
    [InlineData(3, false)]
    [InlineData(4, true)]
    [InlineData(4, false)]
    [InlineData(5, true)]
    [InlineData(5, false)]
    public void V5_Exif_ResolutionAsInteger_Skipped(int type, bool little)
    {
        var exif = new A9Exif(little);
        A9Entry Resolution(int tag) => type switch { 3 => exif.Short(tag, 300), 4 => exif.Long(tag, 300), _ => exif.Rational(tag, (300, 1)) };
        exif.First(exif.Directory([Resolution(0x011A), Resolution(0x011B), exif.Short(0x0128, 2)]));
        var jpeg = exif.Jpeg();
        Assert.Equal(type == 5 ? (300.0, 300.0) : ((double X, double Y)?)null, ImageMetadata.FromJpeg(jpeg)!.StoredDpi);
        Assert.Equal(type == 5 ? 300 : 200, EsclImage.Decode(jpeg, "image/jpeg", 200).Dpi);
    }

    // ------------------------------------------------------------ ISO/IEC 15948, 15.2.3: the reserved bit

    /// <summary>
    /// ISO/IEC 15948, 15.2.3, sentences 10 and 11 (side Lesen, Fall): a chunk type with the reserved bit set is an unknown chunk type, and
    /// an unknown one with the ancillary bit 0 is an error when the image is extracted. A grey image 2 × 1 of 8 bits with a chunk „IDaT“
    /// (first letter upper case, third lower case, right CRC, three bytes) between IHDR and IDAT: the decoder refuses it as an unknown
    /// critical chunk, and the image loader of „Bild einfügen“ gives no image and says why.
    /// </summary>
    [Fact]
    public void V5_CriticalChunkWithTheReservedBit_UnknownCriticalChunk()
    {
        var file = A8Grey([A8Chunk("IDaT", [7, 8, 9])]);
        Assert.True(PngDecoder.IsUnknownCriticalChunk(Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(file))));
        var folder = Directory.CreateTempSubdirectory("pdfk-m2-v5-");
        try
        {
            var path = Path.Combine(folder.FullName, "reserviert.png");
            File.WriteAllBytes(path, file);
            var image = Services.ImageLoader.Load(path, Services.ImageLoader.MaxPictureSide, out var refusal);
            Assert.Null(image);
            Assert.Equal(Tr.T("Das Bild enthält unbekannte Daten und lässt sich nicht sicher anzeigen."), refusal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// ISO/IEC 15948, 15.2.3, sentence 11 (side Lesen, Gegenfall): „tRnS“ (third letter lower case) is not tRNS but another, unknown chunk
    /// type; it is ancillary and passed over. A palette image 2 × 1 of 2 bits with two entries: with tRNS (255, 128) before IDAT the second
    /// pixel has opacity 128; with the same contents under „tRnS“ both pixels are opaque.
    /// </summary>
    [Fact]
    public void V5_TransparencyChunkWithTheReservedBit_AnotherType_PassedOver()
    {
        byte[] Image(string type) => A8Png(A8Chunk("IHDR", A8Header(2, 1, 2, 3)), A8Chunk("PLTE", [255, 0, 0, 0, 255, 0]), A8Chunk(type, [255, 128]),
            A8Chunk("IDAT", A8Zlib([0, 0b0001_0000])), A8Chunk("IEND", []));
        Assert.Equal(new byte[] { 255, 0, 0, 255, 0, 255, 0, 128 }, PngDecoder.Decode(Image("tRNS")).Pixels);
        Assert.Equal(new byte[] { 255, 0, 0, 255, 0, 255, 0, 255 }, PngDecoder.Decode(Image("tRnS")).Pixels);
    }
}
