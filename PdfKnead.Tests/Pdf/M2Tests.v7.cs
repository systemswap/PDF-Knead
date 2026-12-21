using PdfKnead.Core.Imaging;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Scanning;
using PdfKnead.Rendering;
using static PdfKnead.Tests.Pdf.TestPdf;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package v7: the sentences of TIFF 6.0, sections 19 and 20 and of the supplement of the publisher about Deflate —
/// the TransferFunction, the SampleFormat, the Compression field and the size of an image segment — on every path that writes TIFF: the pages
/// of the scan window, „Seiten als Bilder“, „Bild speichern“ and the writer itself. The files are read field by field with the reader of
/// package a13 (<c>A13Directories</c>).
/// </summary>
public sealed partial class M2NormTests
{
    // ------------------------------------------------------------ section 20, TransferFunction

    /// <summary>
    /// TIFF 6.0, section 20, sentences 47–57: the TransferFunction (tag 301) is SHORT with {1 or 3} × 2^BitsPerSample values, 2^BitsPerSample
    /// per component table and 16 bits per entry; one table for all channels assumes they share one BitsPerSample. Every grey and colour page
    /// of 8 bits — scanned pages saved as TIFF (a file per page, all pages in one file), the pages of a document saved by „Seiten als Bilder“
    /// (one page alone, all in one file) — carries one table of 256 values, the sRGB curve; the separated image of „Bild speichern“, whose
    /// PhotometricInterpretation the field does not apply to, and the black and white pages of one bit carry none.
    /// </summary>
    [Fact]
    public void V7TransferFunction_OneTableOf256Values_WhereItApplies()
    {
        var files = new List<(string What, byte[] File)>(A14ScannedTiffs());
        files.AddRange(V7PageImageTiffs());
        files.Add(("CMYK über Bild speichern", V7CmykExported(40, 24)));
        var tables = 0;
        foreach (var (what, file) in files)
            foreach (var fields in A13Directories(file))
            {
                var bits = fields[258].Values;
                Assert.All(bits, v => Assert.Equal(bits[0], v));   // one BitsPerSample for every channel
                var photometric = fields[262].Values[0];
                if (!fields.TryGetValue(301, out var transfer))
                {
                    Assert.True(photometric == 5 || bits[0] == 1, $"{what}: keine TransferFunction bei {photometric}, {bits[0]} Bit");
                    continue;
                }
                Assert.True(photometric is 0 or 1 or 2 or 3 or 6, $"{what}: TransferFunction bei PhotometricInterpretation {photometric}");
                Assert.Equal((3, (uint)(1 << (int)bits[0])), (transfer.Type, transfer.Count));
                V7AssertSrgbCurve(what, transfer.Values);
                tables++;
            }
        Assert.True(tables >= 6, $"{tables} Verzeichnisse mit TransferFunction");
    }

    // ------------------------------------------------------------ section 19, SampleFormat

    /// <summary>
    /// TIFF 6.0, section 19, sentences 1–11 (side Schreiben, Gegenfall): SampleFormat (tag 339) says how a sample is to be read, and without
    /// it the samples are unsigned integers (its default 1). The scan window saves unsigned integers only: no directory of a scanned page
    /// saved as TIFF — grey, colour, black and white, a file per page and all pages in one file — carries field 339.
    /// </summary>
    [Fact]
    public void V7SampleFormat_NeverWritten_ScansSavedAsTiff()
    {
        foreach (var (what, file) in A14ScannedTiffs()) A14AssertAbsent(what, file, 339);
    }

    // ------------------------------------------------------------ the supplement about Deflate, section 1

    /// <summary>
    /// The supplement of the publisher about Deflate, section 1, sentences 1–9: the Compression field (tag 259) is SHORT with one value, and
    /// the value 8 means Deflate with the zlib data format. Every directory of every file of the two TIFF writers — pages of each kind alone
    /// and together, separated images of 8 and 16 bits with and without an alpha channel, and the files of „Seiten als Bilder“ and
    /// „Bild speichern“ — carries field 259 as SHORT with one value: 8, where its data are packed with Deflate, and 4 (Group 4) on the black
    /// and white pages of one bit.
    /// </summary>
    [Fact]
    public void V7Compression_ShortWithOneValue_EightForDeflate()
    {
        foreach (var (what, file) in A13EncodedTiffs().Concat(A13ExportedTiffs()))
            foreach (var fields in A13Directories(file))
            {
                var compression = fields[259];
                Assert.Equal((3, 1u), (compression.Type, compression.Count));
                var bilevel = fields[258].Values[0] == 1;
                Assert.Equal(bilevel ? 4u : 8u, Assert.Single(compression.Values));
            }
    }

    /// <summary>
    /// The supplement of the publisher about Deflate, section 1, sentence 21 (side Schreiben, Fall): larger image segments pack better, up to
    /// about 32 KB of uncompressed data. PDF-Knead keeps its segments at about 8 KB instead (S-B B69, decided by the user on 22.11.2026) and
    /// puts a single row into a strip where one row is larger. Scans of narrow rows and of rows above 8 KB saved as TIFF, the pages of a
    /// document saved by „Seiten als Bilder“ and a separated image of several strips from „Bild speichern“: every strip holds as many whole
    /// rows as fit into 8 KB unpacked, one where a row is larger, and the strips of a directory cover its rows. None of these images is tall
    /// enough to need more rows per strip to stay within 16 384 strips (S-B B68).
    /// </summary>
    [Fact]
    public void V7Strips_AboutEightKilobytesUnpacked_OneRowWhenLarger()
    {
        var files = new List<(string What, byte[] File)>(V7ScannedTiffs(
            new ScannedImage(100, 10, 1, 300, V7Pixels(100 * 10, 1)),
            new ScannedImage(3000, 6, 3, 300, V7Pixels(3000 * 6 * 3, 3)),
            new ScannedImage(10000, 4, 1, 300, V7Pixels(10000 * 4, 5))));
        files.AddRange(V7PageImageTiffs());
        files.Add(("CMYK über Bild speichern", V7CmykExported(500, 40)));
        var many = 0;
        foreach (var (what, file) in files)
            foreach (var fields in A13Directories(file))
            {
                int width = (int)fields[256].Values[0], height = (int)fields[257].Values[0];
                int samples = (int)fields[277].Values[0], bits = (int)fields[258].Values[0];
                Assert.True(bits >= 8, $"{what}: {bits} Bit");   // the segments of Group 4 data follow another rule (section 11)
                var rowBytes = width * samples * bits / 8;
                var rowsPerStrip = (int)fields[278].Values[0];
                var strips = fields[273].Values.Length;
                Assert.True(height <= 16 << 10, $"{what}: {height} Zeilen");
                if (rowBytes > 8 << 10)
                {
                    Assert.Equal(1, rowsPerStrip);
                }
                else
                {
                    Assert.True(rowsPerStrip * rowBytes <= 8 << 10, $"{what}: {rowsPerStrip} Zeilen × {rowBytes} Byte");
                    Assert.True(rowsPerStrip == height || (rowsPerStrip + 1) * rowBytes > 8 << 10,
                        $"{what}: {rowsPerStrip} von {height} Zeilen à {rowBytes} Byte");
                }
                Assert.Equal((height + rowsPerStrip - 1) / rowsPerStrip, strips);
                Assert.Equal(strips, fields[279].Values.Length);
                if (strips > 1) many++;
            }
        Assert.True(many >= 5, $"{many} Verzeichnisse mit mehreren Streifen");
    }

    // ------------------------------------------------------------ helpers of package v7

    /// <summary>The 16-bit entries of a TransferFunction against the curve of IEC 61966-2-1: 0 for the lowest value, 65535 for the highest, rising.</summary>
    private static void V7AssertSrgbCurve(string what, uint[] table)
    {
        for (var v = 0; v < table.Length; v++)
        {
            var c = v / (double)(table.Length - 1);
            var linear = c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            Assert.InRange((double)table[v], linear * 65535 - 0.51, linear * 65535 + 0.51);
        }
        Assert.Equal((0u, 65535u), (table[0], table[^1]));
        Assert.True(table.Zip(table.Skip(1)).All(p => p.First < p.Second), what);
    }

    private static byte[] V7Pixels(int length, int seed)
    {
        var pixels = new byte[length];
        new Random(700 + seed).NextBytes(pixels);
        return pixels;
    }

    /// <summary>Scanned pages saved as TIFF the way the scan window saves them: a file per page and all pages in one file.</summary>
    private static List<(string What, byte[] File)> V7ScannedTiffs(params ScannedImage[] scans)
    {
        var files = new List<(string, byte[])>();
        var folder = Directory.CreateTempSubdirectory("pdf-knead-m2-v7-").FullName;
        try
        {
            foreach (var path in PageImageWriter.Write(scans.Length, i => scans[i], folder, "Scan", new PageImageSettings(PageImageFormat.Tiff)))
                files.Add(($"Scan {Path.GetFileName(path)}", File.ReadAllBytes(path)));
            var one = PageImageWriter.Write(scans.Length, i => scans[i], folder, "Stapel", new PageImageSettings(PageImageFormat.Tiff, OneFile: true));
            files.Add(("Scans in einer Datei", File.ReadAllBytes(Assert.Single(one))));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
        return files;
    }

    /// <summary>
    /// „Seiten als Bilder“ as TIFF, at 72 dpi: a document of a grey and a colour page — the first page as a file of its own and both pages in
    /// one file.
    /// </summary>
    private static List<(string What, byte[] File)> V7PageImageTiffs()
    {
        var pdf = Simple(2);
        pdf.Replace(4, FlateStream("0.5 g 20 20 500 700 re f"u8.ToArray()));
        pdf.Replace(6, FlateStream("1 0 0 rg 20 20 500 500 re f"u8.ToArray()));
        var files = new List<(string, byte[])>();
        var folder = Directory.CreateTempSubdirectory("pdf-knead-m2-v7-").FullName;
        try
        {
            using var doc = PdfDocument.Open(pdf.Build());
            var pages = PageItem.From(doc);
            var single = RasterExport.WriteImages(pages, folder, "Seite", new PageImageSettings(PageImageFormat.Tiff, Dpi: 72), indices: [0]);
            files.Add(("Seite 1 von 2 als eigene Datei", File.ReadAllBytes(Assert.Single(single))));
            var all = RasterExport.WriteImages(pages, folder, "Alle", new PageImageSettings(PageImageFormat.Tiff, OneFile: true, Dpi: 72));
            files.Add(("beide Seiten in einer Datei", File.ReadAllBytes(Assert.Single(all))));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
        return files;
    }

    /// <summary>A CMYK image of the given size, saved by „Bild speichern“ as a separated TIFF.</summary>
    private static byte[] V7CmykExported(int width, int height)
    {
        var raw = V7Pixels(width * height * 4, 7);
        return A13ExportTiff(ImageInfoTests.OnePage($"q {width} 0 0 {height} 20 20 cm /Im Do Q",
            ("Im", FlateStream(raw, A13ImageDict(width, height, 8, N("DeviceCMYK"))))));
    }
}
