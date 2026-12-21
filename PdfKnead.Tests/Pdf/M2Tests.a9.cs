using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Scanning;
using PdfKnead.Core.Scanning.Processing;
using PdfKnead.Rendering;
using Xunit;
using static PdfKnead.Tests.Pdf.TestPdf;

namespace PdfKnead.Tests.Pdf;

// M2, TIFF 6.0, sections 1 and 2 (package a9): the files the two TIFF writers produce and the reader of the Exif directory of a JPEG, which
// reads a TIFF structure; each test is written from the sentences it names. The helpers of this file (directories of a written TIFF file, the
// TIFF files of every path, an Exif block built entry by entry) serve the packages a10 and a11 as well.
public sealed partial class M2NormTests
{
    /// <summary>
    /// TIFF 6.0, section 1, sentences 9–10 (with section 8, sentences 106–111 and 197): a feature the specification marks as not recommended
    /// for general interchange makes a file an extension. No TIFF file of PDF-Knead — pages of every kind and a CMYK image from the writer
    /// itself, pages drawn and an image saved by „Export als Bild“, scanned pages saved as images — carries FreeOffsets (288) or
    /// FreeByteCounts (289), and none has PlanarConfiguration 2.
    /// </summary>
    [Theory]
    [InlineData("Seiten")]
    [InlineData("Cmyk")]
    [InlineData("Bild")]
    [InlineData("Scan")]
    public void Tiff_NoFieldNotRecommendedForInterchange_OnEveryPath(string path)
    {
        var files = A9Files(path);
        Assert.NotEmpty(files);
        foreach (var file in files)
            foreach (var directory in A9Directories(file))
            {
                Assert.DoesNotContain(directory, f => f.Tag is 288 or 289);
                if (directory.FirstOrDefault(f => f.Tag == 284) is { } planar) Assert.Equal([1u], A9Values(file, planar));
            }
    }

    /// <summary>
    /// TIFF 6.0, section 2, sentences 1–17: a TIFF file cannot grow beyond 2^32 bytes, since every offset in the header and in a directory
    /// takes four bytes. Pages that together pack to more than that (40 pages of 21 000 × 2 000 RGB pixels of incompressible content, about
    /// 5 GB) end in an ArgumentException before the page that would cross the limit is written; what was written stays below 2^32 bytes —
    /// no offset is cut to 32 bits.
    /// </summary>
    [Trait(TestKind.Name, TestKind.Time)]
    [Fact]
    public void TiffPages_Beyond4Gigabytes_EndInAnException_NotInALongerFile()
    {
        const int width = 21_000, height = 2_000, pages = 40;
        var row = new byte[width * 3];
        new Random(42).NextBytes(row);
        var output = new A9CountingStream();
        var watch = Stopwatch.StartNew();
        var asked = 0;
        Assert.Throws<ArgumentException>(() => TiffEncoder.EncodePages(pages, _ =>
        {
            asked++;
            return new TiffPage(width, height, TiffPageKind.Rgb, 300, (_, line) => row.CopyTo(line));
        }, output));
        Assert.True(output.Written > 0 && output.Written < 1L << 32, $"{output.Written} Bytes geschrieben");
        Assert.True(asked < pages, $"alle {asked} Seiten verlangt");
        Assert.True(watch.Elapsed.TotalSeconds < 60 * TestKind.Factor, $"{watch.Elapsed.TotalSeconds:0} s");
    }

    /// <summary>
    /// TIFF 6.0, section 2, sentences 1–17: offsets take four bytes, so a file cannot grow beyond 2^32 bytes. The CMYK writer holds its
    /// strips until the directory is known; a CMYK image whose strips would take the file beyond its limit ends in an ArgumentException as
    /// soon as they reach it — before half of its rows are asked for and packed, and before anything is written. The limit is made small
    /// here (1 MB for 4 MB of incompressible samples); saving uses 4 GB less room for the directory (docs/FEHLERGEDAECHTNIS.md, No. 1435).
    /// </summary>
    [Fact]
    public void CmykImage_BeyondTheLimit_EndsInAnException_BeforeAllRowsAndWithoutAFile()
    {
        const int width = 1_000, height = 1_000;
        var random = new Random(42);
        var output = new A9CountingStream();
        var asked = 0;
        Assert.Throws<ArgumentException>(() => TiffEncoder.EncodeCmyk(width, height, 8, false, (_, line) =>
        {
            asked++;
            random.NextBytes(line);
        }, null, output, null, limit: 1 << 20));
        Assert.Equal(0, output.Written);
        Assert.True(asked < height / 2, $"{asked} Zeilen verlangt");
    }

    /// <summary>
    /// TIFF 6.0, section 2, sentences 18–22: a directory can stand at any place behind the header, also after the data it describes, and a
    /// reader goes where the offsets point. An Exif block whose first directory stands behind its values and whose GPS directory stands
    /// before the first directory gives the same device, software, date, resolution, orientation and place as a block in the usual layout.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Exif_DirectoryBehindItsValues_GpsDirectoryBeforeIt_SameValues(bool little)
    {
        var exif = new A9Exif(little);
        var gps = exif.Directory([exif.Ascii(1, "N"), exif.Rational(2, (51, 1), (30, 1), (36, 1)), exif.Ascii(3, "W"),
            exif.Rational(4, (7, 1), (15, 1), (18, 1))], valuesFirst: true);
        var first = exif.Directory([.. A9UsualEntries(exif), exif.Long(0x8825, gps)], valuesFirst: true);
        exif.First(first);
        Assert.True(gps < first);
        var meta = ImageMetadata.FromJpeg(exif.Jpeg())!;
        A9AssertUsualValues(meta);
        Assert.Equal(51.51, meta.Gps!.Value.Latitude, 5);
        Assert.Equal(-7.255, meta.Gps.Value.Longitude, 5);
    }

    /// <summary>
    /// TIFF 6.0, section 2, sentences 43–52 (sentence 45: at least one directory, each with at least one entry): without a page there is no
    /// TIFF file — the page writer throws before it writes a byte, and saving no scanned or drawn page as TIFF, in one file or one per
    /// page, gives an empty list and leaves the folder empty.
    /// </summary>
    [Fact]
    public void NoPage_NoTiffFile_OnBothWays()
    {
        using var output = new MemoryStream();
        Assert.Throws<ArgumentException>(() => TiffEncoder.EncodePages(0, _ => throw new InvalidOperationException("keine Seite"), output));
        Assert.Equal(0, output.Length);
        var folder = Directory.CreateTempSubdirectory("pdf-knead-m2-a9-").FullName;
        try
        {
            Func<int, ScannedImage> none = _ => throw new InvalidOperationException("keine Seite");
            foreach (var oneFile in new[] { true, false })
            {
                var written = PageImageWriter.Write(0, none, folder, "Leer", new PageImageSettings(PageImageFormat.Tiff, OneFile: oneFile));
                Assert.Empty(written);
            }
            Assert.Empty(Directory.GetFileSystemEntries(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// TIFF 6.0, section 2, sentences 53–65 (sentence 57: the entries sorted in ascending order by tag): an Exif directory whose entries stand
    /// in descending order, its values in another order again, is read alike — device, software, date, resolution and orientation as from
    /// the sorted directory.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Exif_EntriesOutOfOrder_ReadAlike(bool little)
    {
        var exif = new A9Exif(little);
        var entries = A9UsualEntries(exif);
        exif.First(exif.Directory([.. entries.OrderByDescending(e => e.Tag)]));
        A9AssertUsualValues(ImageMetadata.FromJpeg(exif.Jpeg())!);
    }

    /// <summary>
    /// TIFF 6.0, section 2, sentences 70–71 and 78–84: the last byte of an ASCII value is to be NUL, and its count includes it. A value without
    /// the closing NUL is read up to its count, not into the bytes behind it: a make of twelve characters stored at an offset with the model
    /// right behind it, and a software name of four characters stored in the entry itself. (Several strings in one field are read by
    /// <c>ImageInfoTests.Exif_AsciiWithSeveralStrings_AllOfThem</c>.)
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Exif_AsciiWithoutClosingNul_ReadUpToItsCount(bool little)
    {
        var exif = new A9Exif(little);
        exif.First(exif.Directory([exif.Ascii(0x010F, "Beispielwerk", nul: false), exif.Ascii(0x0110, "Scanner 100"),
            exif.Ascii(0x0131, "Abcd", nul: false), exif.Short(0x0112, 6)]));
        var meta = ImageMetadata.FromJpeg(exif.Jpeg())!;
        Assert.Equal("Beispielwerk", meta.Make);
        Assert.Equal("Scanner 100", meta.Model);
        Assert.Equal("Abcd", meta.Software);
        Assert.Equal(6, meta.Orientation);
    }

    /// <summary>
    /// TIFF 6.0, section 2, sentences 86–88: beyond 65 535 rows or columns only LONG can hold ImageWidth and ImageLength, and it is required
    /// there. Both
    /// writers store ImageWidth (256) and ImageLength (257) as LONG with one value, the size of the image — for pages of every kind and CMYK
    /// images wider or longer than 65 535 pixels as for small ones.
    /// </summary>
    [Theory]
    [InlineData("Gray", 70_000, 2)]
    [InlineData("Gray", 2, 70_000)]
    [InlineData("BlackWhite", 70_000, 8)]
    [InlineData("Rgb", 5, 3)]
    [InlineData("Cmyk", 70_000, 1)]
    [InlineData("Cmyk", 1, 70_000)]
    [InlineData("Cmyk", 6, 4)]
    public void ImageWidthAndLength_AsLong_AlsoAbove65535(string kind, int width, int height)
    {
        var file = kind == "Cmyk"
            ? A9Cmyk(width, height, 8, false)
            : A9EncodePages(A9Page(Enum.Parse<TiffPageKind>(kind), width, height, 1));
        var directory = Assert.Single(A9Directories(file));
        foreach (var (tag, value) in new[] { (256, width), (257, height) })
        {
            var field = directory.Single(f => f.Tag == tag);
            Assert.Equal((4, 1u), (field.Type, field.Count));
            Assert.Equal([(uint)value], A9Values(file, field));
        }
    }

    /// <summary>
    /// TIFF 6.0, section 2, sentences 86–88, the side of the reader: a field usually SHORT may come as LONG. In the Exif directory of a JPEG
    /// the orientation (6) and the resolution unit (3, centimetres, with 118.11 pixels each way) stored as LONG are read as their SHORT
    /// would be: orientation 6 and 300 dpi.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Exif_ShortFieldsAsLong_Read(bool little)
    {
        var exif = new A9Exif(little);
        exif.First(exif.Directory([exif.Ascii(0x010F, "Mustermarke"), exif.Long(0x0112, 6), exif.Rational(0x011A, (11811, 100)),
            exif.Rational(0x011B, (11811, 100)), exif.Long(0x0128, 3)]));
        var meta = ImageMetadata.FromJpeg(exif.Jpeg())!;
        Assert.Equal(6, meta.Orientation);
        Assert.Equal(300, meta.StoredDpi!.Value.X, 2);
        Assert.Equal(300, meta.StoredDpi.Value.Y, 2);
    }

    /// <summary>
    /// TIFF 6.0, section 2, sentences 85, 89–90 and 107–108: a reader looks at the type before it takes a value; an unsigned integer may come
    /// as BYTE, SHORT or LONG, and a field whose type is not one the reader expects is passed over. In the Exif directory: the make as
    /// SHORT, the orientation as SSHORT and with a type above 12 (99) give no value and no exception, while the other fields of the
    /// directory are read; the orientation as LONG is read (as BYTE: <c>ImageInfoTests.Exif_UnsignedNumberAsByte</c>).
    /// </summary>
    [Theory]
    [InlineData("MakeAsShort", true)]
    [InlineData("MakeAsShort", false)]
    [InlineData("OrientationAsSShort", true)]
    [InlineData("OrientationAsSShort", false)]
    [InlineData("OrientationOfType99", true)]
    [InlineData("OrientationOfType99", false)]
    [InlineData("OrientationAsLong", true)]
    [InlineData("OrientationAsLong", false)]
    public void Exif_UnexpectedType_NoValueNoException(string variant, bool little)
    {
        var exif = new A9Exif(little);
        var make = variant == "MakeAsShort" ? exif.Short(0x010F, 77, 88) : exif.Ascii(0x010F, "Mustermarke");
        var orientation = variant switch
        {
            "OrientationAsSShort" => exif.Raw(0x0112, 8, 1, exif.U16(6)),
            "OrientationOfType99" => exif.Raw(0x0112, 99, 1, exif.U16(6)),
            "OrientationAsLong" => exif.Long(0x0112, 6),
            _ => exif.Short(0x0112, 6),
        };
        exif.First(exif.Directory([make, exif.Ascii(0x0110, "Mustermarke Scan 100"), orientation, exif.Rational(0x011A, (300, 1)),
            exif.Rational(0x011B, (300, 1)), exif.Short(0x0128, 2)]));
        var meta = ImageMetadata.FromJpeg(exif.Jpeg())!;
        Assert.Equal(variant == "MakeAsShort" ? null : "Mustermarke", meta.Make);
        Assert.Equal(variant is "OrientationAsSShort" or "OrientationOfType99" ? null : (int?)6, meta.Orientation);
        Assert.Equal("Mustermarke Scan 100", meta.Model);
        Assert.Equal((300.0, 300.0), meta.StoredDpi);
    }

    /// <summary>
    /// TIFF 6.0, section 2, sentences 91–106: the field types 6 to 12 (SBYTE, UNDEFINED, SSHORT, SLONG, SRATIONAL, FLOAT, DOUBLE), in the byte
    /// order of the header. An Exif block with such fields — in the Exif sub-directory the version as UNDEFINED, exposure values as
    /// SRATIONAL and a maker note, besides private fields of the other types, short ones inside their entry and long ones at an offset —
    /// gives the device, software, date, resolution and orientation unchanged.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Exif_FieldsOfTypes6To12_OtherValuesUnchanged(bool little)
    {
        var exif = new A9Exif(little);
        byte[] Bytes(int count, int seed)
        {
            var b = new byte[count];
            new Random(seed).NextBytes(b);
            return b;
        }
        var sub = exif.Directory([
            exif.Raw(0x9000, 7, 4, "0230"u8.ToArray()),
            exif.Ascii(0x9003, "2019:06:15 09:30:00"),
            exif.Raw(0x9201, 10, 1, [.. exif.U32(-6), .. exif.U32(1)]),
            exif.Raw(0x9204, 10, 1, [.. exif.U32(-1), .. exif.U32(3)]),
            exif.Raw(0x927C, 7, 40, Bytes(40, 1)),
            exif.Raw(0xC001, 6, 3, [0xFF, 0x80, 0x01]),
            exif.Raw(0xC002, 6, 9, Bytes(9, 2)),
            exif.Raw(0xC003, 8, 1, exif.U16(-2)),
            exif.Raw(0xC004, 8, 5, Bytes(10, 3)),
            exif.Raw(0xC005, 9, 1, exif.U32(-70_000)),
            exif.Raw(0xC006, 9, 3, Bytes(12, 4)),
            exif.Raw(0xC007, 11, 1, exif.U32(BitConverter.SingleToInt32Bits(1.5f))),
            exif.Raw(0xC008, 11, 2, Bytes(8, 5)),
            exif.Raw(0xC009, 12, 1, Bytes(8, 6)),
            exif.Raw(0xC00A, 12, 2, Bytes(16, 7)),
        ]);
        exif.First(exif.Directory([.. A9UsualEntries(exif).Where(e => e.Tag != 0x0132), exif.Long(0x8769, sub)]));
        A9AssertUsualValues(ImageMetadata.FromJpeg(exif.Jpeg())!);
    }

    /// <summary>
    /// TIFF 6.0, section 2, sentences 109–115: several directories are allowed in a file, and only the first is required of a Baseline
    /// reader.
    /// An Exif block whose first directory points to a second one (the thumbnail, with another make, 72 dpi and orientation 3) gives the
    /// values of the first directory only — its make and 300 dpi, and no orientation, which only the second has.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Exif_SecondDirectory_OnlyTheFirstCounts(bool little)
    {
        var exif = new A9Exif(little);
        var thumbnail = exif.Directory([exif.Ascii(0x010F, "Vorschauwerk"), exif.Short(0x0103, 6), exif.Short(0x0112, 3),
            exif.Rational(0x011A, (72, 1)), exif.Rational(0x011B, (72, 1)), exif.Short(0x0128, 2)]);
        exif.First(exif.Directory([exif.Ascii(0x010F, "Mustermarke"), exif.Rational(0x011A, (300, 1)), exif.Rational(0x011B, (300, 1)),
            exif.Short(0x0128, 2)], next: thumbnail));
        var meta = ImageMetadata.FromJpeg(exif.Jpeg())!;
        Assert.Equal("Mustermarke", meta.Make);
        Assert.Equal((300.0, 300.0), meta.StoredDpi);
        Assert.Null(meta.Orientation);
    }

    // ------------------------------------------------------------ helpers (also used by the packages a10 and a11)

    /// <summary>A field of a directory of a written TIFF file: tag, type, count and where its value lies.</summary>
    private sealed record A9Field(int Tag, int Type, uint Count, int ValueAt);

    /// <summary>The bytes of one value of a field type (TIFF 6.0, section 2: types 1–12).</summary>
    private static int A9TypeSize(int type) => type switch
    {
        1 or 2 or 6 or 7 => 1,
        3 or 8 => 2,
        4 or 9 or 11 => 4,
        5 or 10 or 12 => 8,
        _ => throw new InvalidDataException($"Feldtyp {type}"),
    };

    /// <summary>The directories of a TIFF file written by PDF-Knead (big-endian), one after the other, each a list of its fields.</summary>
    private static List<List<A9Field>> A9Directories(byte[] file)
    {
        Assert.True(file.AsSpan(0, 4).SequenceEqual((byte[])[(byte)'M', (byte)'M', 0, 42]));
        var directories = new List<List<A9Field>>();
        for (var at = (long)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(4)); at != 0;)
        {
            Assert.True(at + 2 <= file.Length && directories.Count < 1000, $"Verzeichnis bei {at}");
            var count = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan((int)at));
            var fields = new List<A9Field>();
            for (var i = 0; i < count; i++)
            {
                var e = (int)at + 2 + 12 * i;
                int tag = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(e)), type = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(e + 2));
                var n = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(e + 4));
                var size = A9TypeSize(type) * (long)n;
                fields.Add(new A9Field(tag, type, n, size <= 4 ? e + 8 : (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(e + 8))));
            }
            directories.Add(fields);
            at = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)at + 2 + 12 * count));
        }
        return directories;
    }

    /// <summary>The values of a BYTE, SHORT or LONG field; of a RATIONAL field numerator and denominator one after the other.</summary>
    private static uint[] A9Values(byte[] file, A9Field f) =>
        [.. Enumerable.Range(0, (int)f.Count * (f.Type == 5 ? 2 : 1)).Select(k => f.Type switch
        {
            3 => BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(f.ValueAt + 2 * k)),
            4 or 5 => BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(f.ValueAt + 4 * k)),
            _ => (uint)file[f.ValueAt + k],
        })];

    /// <summary>A page of the given kind with random content (black and white packed with 1 = black).</summary>
    private static TiffPage A9Page(TiffPageKind kind, int width, int height, int seed, double dpi = 300)
    {
        var rowBytes = kind switch { TiffPageKind.BlackWhite => (width + 7) / 8, TiffPageKind.Gray => width, _ => width * 3 };
        var data = new byte[(long)rowBytes * height];
        new Random(seed).NextBytes(data);
        return new TiffPage(width, height, kind, dpi, (y, row) => data.AsSpan((int)((long)y * rowBytes), rowBytes).CopyTo(row));
    }

    /// <summary>The given pages in one file of the page writer.</summary>
    private static byte[] A9EncodePages(params TiffPage[] pages)
    {
        using var output = new MemoryStream();
        TiffEncoder.EncodePages(pages.Length, i => pages[i], output);
        return output.ToArray();
    }

    /// <summary>A CMYK image with random content from the CMYK writer, with a small profile.</summary>
    private static byte[] A9Cmyk(int width, int height, int depth, bool alpha, (double X, double Y)? dpi = null)
    {
        var rowBytes = width * (alpha ? 5 : 4) * depth / 8;
        var data = new byte[(long)rowBytes * height];
        new Random(width ^ height).NextBytes(data);
        using var output = new MemoryStream();
        TiffEncoder.EncodeCmyk(width, height, depth, alpha, (y, row) => data.AsSpan((int)((long)y * rowBytes), rowBytes).CopyTo(row),
            [1, 2, 3, 4, 5, 6, 7], output, dpi);
        return output.ToArray();
    }

    /// <summary>
    /// The TIFF files of a path: „Seiten“ — pages of each kind in one file of the page writer; „Cmyk“ — CMYK images of 8 bits and of 16
    /// bits with alpha from the CMYK writer; „Bild“ — „Export als Bild“: two drawn pages of a document in one file and one per page, and a
    /// CMYK image of a PDF saved from the image info; „Scan“ — scanned pages (black and white made by the scan processing, greyscale,
    /// colour) saved as images in one file and one per page.
    /// </summary>
    private static List<byte[]> A9Files(string path)
    {
        switch (path)
        {
            case "Seiten":
                return [A9EncodePages(A9Page(TiffPageKind.BlackWhite, 203, 117, 1), A9Page(TiffPageKind.Gray, 150, 90, 2),
                    A9Page(TiffPageKind.Rgb, 120, 80, 3))];
            case "Cmyk":
                return [A9Cmyk(40, 30, 8, false), A9Cmyk(12, 7, 16, true)];
            case "Bild":
            {
                var files = A9InFolder(folder =>
                {
                    using var doc = PdfDocument.Open(Simple(2).Build());
                    var items = doc.Pages.Select(p => new PageItem(doc, p)).ToList();
                    RasterExport.WriteImages(items, folder, "Dokument", new PageImageSettings(PageImageFormat.Tiff, OneFile: true, Dpi: 72));
                    RasterExport.WriteImages(items, folder, "Seite", new PageImageSettings(PageImageFormat.Tiff, Dpi: 72));
                });
                var raw = new byte[10 * 3 * 4];
                new Random(8).NextBytes(raw);
                var image = FlateStream(raw, Dict(("Type", N("XObject")), ("Subtype", N("Image")), ("Width", PdfInteger.Of(10)),
                    ("Height", PdfInteger.Of(3)), ("BitsPerComponent", PdfInteger.Of(8)), ("ColorSpace", N("DeviceCMYK"))));
                using var pdf = PdfDocument.Open(ImageInfoTests.OnePage("q 10 0 0 3 100 100 cm /Im Do Q", ("Im", image)));
                var list = PageInterpreter.Build(pdf, pdf.Pages[0]);
                var item = list.Items.Span.ToArray().First(i => i.Kind == DisplayItemKind.Image);
                var exported = ImageExport.Export(pdf, list.Images[item.Image], ImageExport.DrawnSize(list.Matrices[item.Matrix]));
                Assert.Equal(ImageExportFormat.Tiff, exported.Format);
                files.Add(exported.Data);
                return files;
            }
            case "Scan":
            {
                var grey = new byte[160 * 100];
                for (var i = 0; i < grey.Length; i++) grey[i] = (byte)(i % 160 * 255 / 159 ^ i / 160 % 16);
                var colour = new byte[120 * 80 * 3];
                new Random(9).NextBytes(colour);
                var greyPage = new ScannedImage(160, 100, 1, 200, grey);
                ScannedImage[] pages = [ScanProcessor.Apply(greyPage, new ScanAdjustments(BlackWhite: true)), greyPage, new ScannedImage(120, 80, 3, 150, colour)];
                Assert.True(pages[0].BlackWhite);
                return A9InFolder(folder =>
                {
                    PageImageWriter.Write(pages.Length, i => pages[i], folder, "Scan", new PageImageSettings(PageImageFormat.Tiff, OneFile: true));
                    PageImageWriter.Write(pages.Length, i => pages[i], folder, "Blatt", new PageImageSettings(PageImageFormat.Tiff));
                });
            }
            default:
                throw new ArgumentException(path);
        }
    }

    /// <summary>Lets <paramref name="write"/> write into an empty folder of its own and returns the files it wrote, in name order.</summary>
    private static List<byte[]> A9InFolder(Action<string> write)
    {
        var folder = Directory.CreateTempSubdirectory("pdf-knead-m2-a9-").FullName;
        try
        {
            write(folder);
            return [.. Directory.GetFiles(folder).Order(StringComparer.Ordinal).Select(File.ReadAllBytes)];
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Make, model, orientation 6, 300 dpi, software and date of an Exif directory in the usual sorted order.</summary>
    private static List<A9Entry> A9UsualEntries(A9Exif exif) =>
    [
        exif.Ascii(0x010F, "Mustermarke"),
        exif.Ascii(0x0110, "Mustermarke Scan 100"),
        exif.Short(0x0112, 6),
        exif.Rational(0x011A, (300, 1)),
        exif.Rational(0x011B, (600, 2)),
        exif.Short(0x0128, 2),
        exif.Ascii(0x0131, "Scanprogramm 3.0"),
        exif.Ascii(0x0132, "2019:06:15 09:30:00"),
    ];

    /// <summary>The values of <see cref="A9UsualEntries"/> as the image info gives them.</summary>
    private static void A9AssertUsualValues(ImageMetadata meta)
    {
        Assert.Equal("Mustermarke", meta.Make);
        Assert.Equal("Mustermarke Scan 100", meta.Model);
        Assert.Equal("Scanprogramm 3.0", meta.Software);
        Assert.Equal(new DateTime(2019, 6, 15, 9, 30, 0), meta.Taken);
        Assert.Equal((300.0, 300.0), meta.StoredDpi);
        Assert.Equal(6, meta.Orientation);
    }

    /// <summary>An entry of an Exif directory: tag, type, count and the bytes of its value in the byte order of the block.</summary>
    private sealed record A9Entry(int Tag, int Type, int Count, byte[] Value);

    /// <summary>
    /// Builds the TIFF block of an Exif segment piece by piece: directories and values where the test puts them, in either byte order —
    /// values longer than four bytes at an offset on a word boundary, shorter ones left-justified in their entry.
    /// </summary>
    private sealed class A9Exif
    {
        private readonly bool _little;
        private readonly List<byte> _data = [];

        public A9Exif(bool little)
        {
            _little = little;
            _data.AddRange(little ? "II"u8.ToArray() : "MM"u8.ToArray());
            _data.AddRange(U16(42));
            _data.AddRange(U32(0));
        }

        public byte[] U16(int v)
        {
            var b = new byte[2];
            if (_little) BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)v);
            else BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)v);
            return b;
        }

        public byte[] U32(long v)
        {
            var b = new byte[4];
            if (_little) BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)v);
            else BinaryPrimitives.WriteUInt32BigEndian(b, (uint)v);
            return b;
        }

        public A9Entry Ascii(int tag, string text, bool nul = true)
        {
            var bytes = Encoding.Latin1.GetBytes(nul ? text + "\0" : text);
            return new A9Entry(tag, 2, bytes.Length, bytes);
        }

        public A9Entry Short(int tag, params int[] values) => new(tag, 3, values.Length, [.. values.SelectMany(U16)]);

        public A9Entry Long(int tag, params long[] values) => new(tag, 4, values.Length, [.. values.SelectMany(U32)]);

        public A9Entry Rational(int tag, params (long N, long D)[] values) =>
            new(tag, 5, values.Length, [.. values.SelectMany(v => U32(v.N).Concat(U32(v.D)))]);

        public A9Entry Raw(int tag, int type, int count, byte[] value) => new(tag, type, count, value);

        /// <summary>Writes a directory with its entries in the given order and returns its offset.</summary>
        /// <param name="valuesFirst">The long values before the directory instead of behind it.</param>
        /// <param name="next">The offset of the next directory, or 0.</param>
        public int Directory(IReadOnlyList<A9Entry> entries, int next = 0, bool valuesFirst = false)
        {
            Align();
            var offsets = new int[entries.Count];
            int at;
            if (valuesFirst)
            {
                for (var i = 0; i < entries.Count; i++) if (entries[i].Value.Length > 4) offsets[i] = Put(entries[i].Value);
                Align();
                at = _data.Count;
            }
            else
            {
                at = _data.Count;
                var value = at + 2 + 12 * entries.Count + 4;
                for (var i = 0; i < entries.Count; i++)
                {
                    if (entries[i].Value.Length <= 4) continue;
                    offsets[i] = value;
                    value += entries[i].Value.Length + (entries[i].Value.Length & 1);
                }
            }
            _data.AddRange(U16(entries.Count));
            for (var i = 0; i < entries.Count; i++)
            {
                var (tag, type, count, bytes) = entries[i];
                _data.AddRange(U16(tag));
                _data.AddRange(U16(type));
                _data.AddRange(U32(count));
                if (bytes.Length <= 4) _data.AddRange([.. bytes, .. new byte[4 - bytes.Length]]);
                else _data.AddRange(U32(offsets[i]));
            }
            _data.AddRange(U32(next));
            if (!valuesFirst)
                for (var i = 0; i < entries.Count; i++)
                    if (entries[i].Value.Length > 4) Assert.Equal(offsets[i], Put(entries[i].Value));
            return at;
        }

        /// <summary>Names the first directory in the header.</summary>
        public void First(int offset)
        {
            var b = U32(offset);
            for (var i = 0; i < 4; i++) _data[4 + i] = b[i];
        }

        /// <summary>The block as an APP1 segment in a small JPEG, right after SOI.</summary>
        public byte[] Jpeg()
        {
            byte[] body = [.. "Exif\0\0"u8, .. _data];
            var length = body.Length + 2;
            return ImageInfoTests.WithSegments(ImageInfoTests.Jpeg(32, 32, 80), [0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. body]);
        }

        private int Put(byte[] bytes)
        {
            Align();
            var at = _data.Count;
            _data.AddRange(bytes);
            return at;
        }

        private void Align()
        {
            if (_data.Count % 2 == 1) _data.Add(0);
        }
    }

    /// <summary>A stream that only counts what is written to it.</summary>
    private sealed class A9CountingStream : Stream
    {
        public long Written { get; private set; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => Written;

        public override long Position
        {
            get => Written;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Written += count;
        public override void Write(ReadOnlySpan<byte> buffer) => Written += buffer.Length;
        public override void WriteByte(byte value) => Written++;
    }
}
