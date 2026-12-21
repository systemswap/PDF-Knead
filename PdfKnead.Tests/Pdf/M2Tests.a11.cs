using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Scanning;
using PdfKnead.Core.Scanning.Escl;
using PdfKnead.Core.Scanning.Processing;
using PdfKnead.Rendering;
using Xunit;

namespace PdfKnead.Tests.Pdf;

// M2, TIFF 6.0, section 8 (package a11): the Baseline fields as the TIFF writers store them on every path, and as the reader of the Exif
// directory of a JPEG takes them (image info, scanned pages); helpers in M2Tests.a9.cs.
public sealed partial class M2NormTests
{
    /// <summary>
    /// TIFF 6.0, section 8, sentence 11: a field that does not exist has its default for the reader. An Exif directory with XResolution and
    /// YResolution 300 but neither ResolutionUnit nor Orientation gives 300 dpi (the default unit, the inch) and no orientation (the default
    /// 1, the image as stored).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Exif_WithoutResolutionUnitAndOrientation_DefaultsAssumed(bool little)
    {
        var exif = new A9Exif(little);
        exif.First(exif.Directory([exif.Ascii(0x010F, "Mustermarke"), exif.Rational(0x011A, (300, 1)), exif.Rational(0x011B, (300, 1))]));
        var meta = ImageMetadata.FromJpeg(exif.Jpeg())!;
        Assert.Equal((300.0, 300.0), meta.StoredDpi);
        Assert.Null(meta.Orientation);
    }

    /// <summary>
    /// TIFF 6.0, section 8, sentence 11, on the path „Scannen“: a scanned JPEG page whose Exif directory gives 300 pixels each way without
    /// ResolutionUnit is a page of 300 dpi (the inch by default; as centimetres it would be 762 dpi), whatever resolution was asked for.
    /// </summary>
    [Fact]
    public void ScannedJpeg_ExifResolutionWithoutUnit_InInches()
    {
        var exif = new A9Exif(false);
        exif.First(exif.Directory([exif.Rational(0x011A, (300, 1)), exif.Rational(0x011B, (300, 1))]));
        Assert.Equal(300, EsclImage.Decode(exif.Jpeg(), "image/jpeg", 150).Dpi);
    }

    /// <summary>
    /// TIFF 6.0, section 8, sentences 16–17, 72–78, 135–138, 146–148 and 229–230: Artist, Copyright (the complete statement), Make, Model,
    /// Software and DateTime are ASCII fields, each ended by its NUL. A JPEG on a page whose Exif directory carries all six: the image info
    /// shows the author, the whole copyright statement, the device, the software and the date, each without the NUL and without anything
    /// behind it.
    /// </summary>
    [Fact]
    public void ImageInfo_ArtistCopyrightAndDevice_WithoutNul()
    {
        const string copyright = "Copyright Beispielverlag, 2024. Alle Rechte vorbehalten.";
        var exif = new A9Exif(false);
        exif.First(exif.Directory([exif.Ascii(0x010F, "Mustermarke"), exif.Ascii(0x0110, "Mustermarke Scan 100"),
            exif.Ascii(0x0131, "Scanprogramm 3.0"), exif.Ascii(0x0132, "2019:06:15 09:30:00"), exif.Ascii(0x013B, "Max Mustermann"),
            exif.Ascii(0x8298, copyright)]));
        using var doc = PdfDocument.Open(ImageInfoTests.OnePage("q 100 0 0 100 100 100 cm /Im Do Q", ("Im", ImageInfoTests.JpegImage(exif.Jpeg(), 32, 32))));
        var list = PageInterpreter.Build(doc, doc.Pages[0]);
        var info = ImageInspector.Inspect(doc, doc.Pages[0], list, Assert.Single(ImageInspector.ImagesAt(list, 150, 150)));
        Assert.Equal(("Max Mustermann", copyright), (info.Embedded!.Artist, info.Embedded.Copyright));
        Assert.Equal(new DateTime(2019, 6, 15, 9, 30, 0), info.Embedded.Taken);
        var stored = ImageInspector.Sections(info).Single(s => s.Title == Tr.T("Im Bild gespeichert")).Rows;
        Assert.Equal("Max Mustermann", stored.Single(r => r.Label == Tr.T("Urheber")).Value);
        Assert.Equal(copyright, stored.Single(r => r.Label == Tr.T("Copyright")).Value);
        Assert.Equal("Mustermarke Scan 100", stored.Single(r => r.Label == Tr.T("Gerät")).Value);
        Assert.Equal("Scanprogramm 3.0", stored.Single(r => r.Label == Tr.T("Software")).Value);
        Assert.All(stored, r => Assert.DoesNotContain('\0', r.Value));
    }

    /// <summary>
    /// TIFF 6.0, section 8, sentences 16–17, 72–78, 135–138, 146–148 and 229–230: Make and Model name the device that took the image, and an
    /// image made by a program is to leave Make out; Artist, Copyright, Software and DateTime are optional. No TIFF file of PDF-Knead — pages
    /// and CMYK images from the writers, drawn pages and a saved image („Export als Bild“), scanned pages („Scannen“) — carries Make (271),
    /// Model (272), Software (305), DateTime (306), Artist (315) or Copyright (33432).
    /// </summary>
    [Theory]
    [InlineData("Seiten")]
    [InlineData("Cmyk")]
    [InlineData("Bild")]
    [InlineData("Scan")]
    public void Tiff_NoMakeModelSoftwareDateTimeArtistCopyright_OnEveryPath(string path)
    {
        foreach (var file in A9Files(path))
            foreach (var directory in A9Directories(file))
                Assert.DoesNotContain(directory, f => f.Tag is 271 or 272 or 305 or 306 or 315 or 33432);
    }

    /// <summary>
    /// TIFF 6.0, section 8, sentences 25–29 with 253–256: CellLength and CellWidth describe the matrix of an ordered dither or halftone and
    /// belong to Threshholding 2 alone. PDF-Knead makes black and white pages by a threshold, without dithering — Threshholding 1, the
    /// default. No TIFF file — black and white pages from the page writer and from the scan processing, drawn pages and CMYK images —
    /// carries Threshholding (263), CellWidth (264) or CellLength (265).
    /// </summary>
    [Theory]
    [InlineData("Seiten")]
    [InlineData("Cmyk")]
    [InlineData("Bild")]
    [InlineData("Scan")]
    public void Tiff_NoCellLengthCellWidthOrThreshholding_OnEveryPath(string path)
    {
        foreach (var file in A9Files(path))
            foreach (var directory in A9Directories(file))
                Assert.DoesNotContain(directory, f => f.Tag is 263 or 264 or 265);
    }

    /// <summary>
    /// TIFF 6.0, section 8, sentences 99–105: FillOrder 2 only where BitsPerSample is 1 and the data is uncompressed or CCITT; the default is
    /// 1. Every directory whose BitsPerSample is not 1 — greyscale and RGB pages from the page writer, CMYK images, drawn pages and a saved
    /// CMYK image („Export als Bild“), greyscale and colour scans — has no FillOrder (266) or FillOrder 1.
    /// </summary>
    [Theory]
    [InlineData("Seiten")]
    [InlineData("Cmyk")]
    [InlineData("Bild")]
    [InlineData("Scan")]
    public void Tiff_FillOrderNotTwo_WhereBitsPerSampleAreNotOne(string path)
    {
        var checkedDirectories = 0;
        foreach (var file in A9Files(path))
            foreach (var directory in A9Directories(file))
            {
                if (A9Values(file, directory.Single(f => f.Tag == 258)).All(bits => bits == 1)) continue;
                checkedDirectories++;
                if (directory.FirstOrDefault(f => f.Tag == 266) is { } fill) Assert.Equal([1u], A9Values(file, fill));
            }
        Assert.True(checkedDirectories > 0);
    }

    /// <summary>
    /// TIFF 6.0, section 8, sentences 161–165: Orientation 1 (row 0 at the visual top, column 0 at the visual left) is the default. Every file
    /// stores its rows from the top as they are seen — pages and CMYK images from the writers, drawn pages and a saved image, scanned pages
    /// — and carries no Orientation (274).
    /// </summary>
    [Theory]
    [InlineData("Seiten")]
    [InlineData("Cmyk")]
    [InlineData("Bild")]
    [InlineData("Scan")]
    public void Tiff_NoOrientation_OnEveryPath(string path)
    {
        foreach (var file in A9Files(path))
            foreach (var directory in A9Directories(file))
                Assert.DoesNotContain(directory, f => f.Tag == 274);
    }

    /// <summary>
    /// TIFF 6.0, section 8, sentences 203–208: ResolutionUnit 1 means no absolute unit, 2 the inch, 3 the centimetre, and 2 is the default.
    /// An Exif directory with ResolutionUnit 1 gives no stored resolution; with 3 and 118.11 pixels each way it gives 300 dpi; with 2 or
    /// without ResolutionUnit and 300 pixels each way, 300 dpi.
    /// </summary>
    [Theory]
    [InlineData(1, 300, 1, false, 0.0)]
    [InlineData(3, 11811, 100, true, 300.0)]
    [InlineData(2, 300, 1, true, 300.0)]
    [InlineData(0, 300, 1, true, 300.0)]
    public void Exif_ResolutionUnit_NoneCentimetreOrInch(int unit, int numerator, int denominator, bool stored, double dpi)
    {
        foreach (var little in new[] { true, false })
        {
            var exif = new A9Exif(little);
            List<A9Entry> entries = [exif.Rational(0x011A, (numerator, denominator)), exif.Rational(0x011B, (numerator, denominator))];
            if (unit != 0) entries.Add(exif.Short(0x0128, unit));
            exif.First(exif.Directory(entries));
            var meta = ImageMetadata.FromJpeg(exif.Jpeg())!;
            Assert.Equal(stored, meta.StoredDpi is not null);
            if (!stored) continue;
            Assert.Equal(dpi, meta.StoredDpi!.Value.X, 2);
            Assert.Equal(dpi, meta.StoredDpi.Value.Y, 2);
        }
    }

    /// <summary>
    /// TIFF 6.0, section 8, sentences 203–208, on the path „Scannen“: a scanned JPEG page whose Exif directory gives 118.11 pixels per
    /// centimetre (ResolutionUnit 3) is a page of 300 dpi, whatever resolution was asked for.
    /// </summary>
    [Fact]
    public void ScannedJpeg_ExifResolutionInCentimetres_InDpi()
    {
        var exif = new A9Exif(true);
        exif.First(exif.Directory([exif.Rational(0x011A, (11811, 100)), exif.Rational(0x011B, (11811, 100)), exif.Short(0x0128, 3)]));
        Assert.Equal(300, EsclImage.Decode(exif.Jpeg(), "image/jpeg", 150).Dpi);
    }

    /// <summary>
    /// TIFF 6.0, section 8, sentences 209–219 and 221–223: RowsPerStrip may be SHORT or LONG, but older readers may insist on LONG;
    /// RowsPerStrip and ImageLength give the number of strips, floor((ImageLength + RowsPerStrip − 1) / RowsPerStrip); without the field the
    /// whole image would be one strip. Pages of every kind and CMYK images store RowsPerStrip as LONG with one value, and exactly that many
    /// StripOffsets and StripByteCounts.
    /// </summary>
    [Theory]
    [InlineData("Seiten")]
    [InlineData("Cmyk")]
    public void Tiff_RowsPerStripAsLong_StripsByTheEquation(string path)
    {
        foreach (var file in A9Files(path))
            foreach (var directory in A9Directories(file))
            {
                var rowsPerStrip = directory.Single(f => f.Tag == 278);
                Assert.Equal((4, 1u), (rowsPerStrip.Type, rowsPerStrip.Count));
                var (length, rows) = (A9Values(file, directory.Single(f => f.Tag == 257))[0], A9Values(file, rowsPerStrip)[0]);
                var strips = (length + rows - 1) / rows;
                Assert.Equal(strips, directory.Single(f => f.Tag == 273).Count);
                Assert.Equal(strips, directory.Single(f => f.Tag == 279).Count);
            }
    }

    /// <summary>
    /// TIFF 6.0, section 8, sentences 231–242 and 244–245: StripOffsets and StripByteCounts, one value per strip for PlanarConfiguration 1,
    /// may be SHORT or LONG, but older readers may insist on LONG offsets. Pages of every kind and CMYK images store both as LONG with one
    /// value per strip (PlanarConfiguration 1), each strip inside the file, counted from its beginning.
    /// </summary>
    [Theory]
    [InlineData("Seiten")]
    [InlineData("Cmyk")]
    public void Tiff_StripOffsetsAndByteCountsAsLong_OnePerStrip(string path)
    {
        foreach (var file in A9Files(path))
            foreach (var directory in A9Directories(file))
            {
                Assert.Equal([1u], A9Values(file, directory.Single(f => f.Tag == 284)));
                var offsets = directory.Single(f => f.Tag == 273);
                var counts = directory.Single(f => f.Tag == 279);
                Assert.Equal((4, 4), (offsets.Type, counts.Type));
                Assert.Equal(offsets.Count, counts.Count);
                foreach (var (offset, count) in A9Values(file, offsets).Zip(A9Values(file, counts)))
                    Assert.True(offset >= 8 && offset + (long)count <= file.Length, $"Streifen bei {offset} mit {count} Bytes");
            }
    }

    /// <summary>
    /// TIFF 6.0, section 8, sentences 253–264: Threshholding tells how grey was turned into black and white, 1 (no dithering) by default;
    /// XResolution and YResolution are RATIONAL, without a default. A black and white page of the page writer (300 dpi) and a scan made black
    /// and white by the scan processing (a threshold, 200 dpi) carry no Threshholding (263) and their resolution as RATIONAL on both axes.
    /// </summary>
    [Fact]
    public void BlackWhitePages_NoThreshholding_ResolutionAsRational()
    {
        var grey = new byte[90 * 60];
        for (var i = 0; i < grey.Length; i++) grey[i] = (byte)(i * 37 % 256);
        var scan = ScanProcessor.Apply(new ScannedImage(90, 60, 1, 200, grey), new ScanAdjustments(BlackWhite: true));
        Assert.True(scan.BlackWhite);
        var files = new List<(byte[] File, double Dpi)> { (A9EncodePages(A9Page(TiffPageKind.BlackWhite, 203, 117, 5)), 300) };
        files.AddRange(A9InFolder(folder => PageImageWriter.Write(1, _ => scan, folder, "Scan", new PageImageSettings(PageImageFormat.Tiff)))
            .Select(f => (f, 200.0)));
        foreach (var (file, dpi) in files)
        {
            var directory = Assert.Single(A9Directories(file));
            Assert.Equal([1u], A9Values(file, directory.Single(f => f.Tag == 258)));
            Assert.DoesNotContain(directory, f => f.Tag == 263);
            foreach (var tag in new[] { 282, 283 })
            {
                var resolution = directory.Single(f => f.Tag == tag);
                Assert.Equal((5, 1u), (resolution.Type, resolution.Count));
                var value = A9Values(file, resolution);
                Assert.Equal(dpi, value[0] / (double)value[1]);
            }
        }
    }

    /// <summary>
    /// TIFF 6.0, section 8, sentences 253–264, on the path „Scannen“: a scanned JPEG page whose Exif directory gives 400 dpi keeps that
    /// resolution — the page has 400 dpi although 150 were asked for, and saved as TIFF its XResolution and YResolution are 400 per inch.
    /// </summary>
    [Fact]
    public void ScannedJpeg_ExifResolution_KeptInTheTiff()
    {
        var exif = new A9Exif(false);
        exif.First(exif.Directory([exif.Rational(0x011A, (400, 1)), exif.Rational(0x011B, (400, 1)), exif.Short(0x0128, 2)]));
        var page = EsclImage.Decode(exif.Jpeg(), "image/jpeg", 150);
        Assert.Equal(400, page.Dpi);
        var file = Assert.Single(A9InFolder(folder => PageImageWriter.Write(1, _ => page, folder, "Scan", new PageImageSettings(PageImageFormat.Tiff))));
        var directory = Assert.Single(A9Directories(file));
        foreach (var tag in new[] { 282, 283 })
        {
            var value = A9Values(file, directory.Single(f => f.Tag == tag));
            Assert.Equal(400.0, value[0] / (double)value[1]);
        }
        Assert.Equal([2u], A9Values(file, directory.Single(f => f.Tag == 296)));
    }

    /// <summary>
    /// TIFF 6.0, section 8, sentences 220 and 243: an image is not to be one strip, and for old operating systems the list of strip offsets
    /// and each strip — packed and unpacked — are to stay within 64 KB. An RGB page of 1 500 × 20 000 pixels and one 21 846 pixels wide,
    /// a CMYK image of 1 100 × 20 000 pixels and one of 6 600 pixels at 16 bits with alpha: more than one strip, StripOffsets at most
    /// 65 536 bytes (at most 16 384 strips), each strip at most 65 536 bytes as stored and as raw rows; where a single row is larger, one row
    /// per strip (S-B B68; docs/FEHLERGEDAECHTNIS.md, No. 1430).
    /// </summary>
    [Theory]
    [InlineData("Rgb", 1500, 20000)]
    [InlineData("Rgb", 21846, 4)]
    [InlineData("Cmyk", 1100, 20000)]
    [InlineData("Cmyk16", 6600, 4)]
    public void LargeImages_StripOffsetsAndStripsAtMost64Kilobytes(string kind, int width, int height)
    {
        byte[] file;
        int rowBytes;
        if (kind == "Rgb")
        {
            rowBytes = width * 3;
            using var output = new MemoryStream();
            TiffEncoder.EncodePages(1, _ => new TiffPage(width, height, TiffPageKind.Rgb, 300, (y, row) =>
            {
                for (var x = 0; x < row.Length; x++) row[x] = (byte)(x / 3 + y);
            }), output);
            file = output.ToArray();
        }
        else
        {
            var (depth, channels) = kind == "Cmyk" ? (8, 4) : (16, 5);
            rowBytes = width * channels * depth / 8;
            using var output = new MemoryStream();
            TiffEncoder.EncodeCmyk(width, height, depth, channels == 5, (y, row) =>
            {
                for (var x = 0; x < row.Length; x++) row[x] = (byte)(x / channels + y);
            }, null, output);
            file = output.ToArray();
        }
        var directory = Assert.Single(A9Directories(file));
        var offsets = directory.Single(f => f.Tag == 273);
        var counts = A9Values(file, directory.Single(f => f.Tag == 279));
        var rowsPerStrip = (int)A9Values(file, directory.Single(f => f.Tag == 278))[0];
        Assert.True(counts.Length > 1, "ein einziger Streifen");
        Assert.True(offsets.Count * A9TypeSize(offsets.Type) <= 65536, $"StripOffsets mit {offsets.Count * A9TypeSize(offsets.Type)} Bytes");
        if (rowBytes > 65536)
        {
            // a single row over 64 KB: one row per strip, and that strip is larger (S-B B68)
            Assert.Equal(1, rowsPerStrip);
            return;
        }
        Assert.All(counts, n => Assert.True(n <= 65536, $"Streifen mit {n} Bytes gepackt"));
        Assert.True((long)Math.Min(rowsPerStrip, height) * rowBytes <= 65536, $"Streifen mit {(long)Math.Min(rowsPerStrip, height) * rowBytes} Bytes ungepackt");
    }
}
