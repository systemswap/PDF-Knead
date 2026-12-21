using System.Buffers.Binary;
using System.IO.Compression;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Localization;
using PdfKnead.Core.Scanning;
using PdfKnead.Core.Scanning.Escl;
using PdfKnead.Core.Scanning.Wia;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// New check of module M2, package v3 of the review of M2a (ISO/IEC 15948, clauses 5, 9, 10 and 11): an unknown critical chunk on a scanned
/// page, the size and the pairs of colour type and bit depth on both sides, the length of the palette, the alpha channel through the row
/// filters, the physical pixel size of a scanned page and the check value of the zlib data behind the image rows. The PNG files are built
/// with the helpers of package a8 (prefix A8); own helpers have the prefix V3.
/// </summary>
public sealed partial class M2NormTests
{
    /// <summary><paramref name="chunk"/> (as <see cref="A8Chunk"/> gives it) with a spoilt CRC.</summary>
    private static byte[] V3WithWrongCrc(byte[] chunk)
    {
        var copy = (byte[])chunk.Clone();
        copy[^1] ^= 0x01;
        return copy;
    }

    // ------------------------------------------------------------ 5.4: an unknown critical chunk on a scanned page

    /// <summary>
    /// ISO/IEC 15948, 5.4, sentence 15 (side Lesen, Fall; way „Scannen“): a decoder that meets an unknown chunk type whose ancillary bit is 0
    /// tells the user that the image holds information it cannot interpret safely. A scanned page as PNG with the critical chunk „CRIT“
    /// (right CRC) before the image data is refused over eSCL and over WIA with the message an inserted image with such a chunk gets
    /// („Das Bild enthält unbekannte Daten und lässt sich nicht sicher anzeigen.“), and gives no page. A damaged page — the CRC of IDAT
    /// wrong — keeps the message it has on each way.
    /// </summary>
    [Fact]
    public void V3_ScannedPngWithUnknownCriticalChunk_TheUserIsToldWhy()
    {
        var unknown = A8Grey([A8Chunk("CRIT", [1, 2, 3])]);
        var told = Tr.T("Das Bild enthält unbekannte Daten und lässt sich nicht sicher anzeigen.");
        Assert.Equal(told, Assert.ThrowsAny<ScanException>(() => EsclImage.Decode(unknown, "image/png", 300)).Message);
        Assert.Equal(told, Assert.ThrowsAny<ScanException>(() => WiaImage.Decode(new ArrayPageData(unknown), 300, gray: false)).Message);

        var damaged = A8Png(A8Chunk("IHDR", A8Header(2, 1, 8, 0)), V3WithWrongCrc(A8Chunk("IDAT", A8Zlib([0, 10, 200]))), A8Chunk("IEND", []));
        Assert.Equal(Tr.T("Der Scanner hat ein unvollständiges oder beschädigtes Bild geliefert."),
            Assert.ThrowsAny<ScanException>(() => EsclImage.Decode(damaged, "image/png", 300)).Message);
        Assert.Equal(Tr.T("Der Scanner liefert ein unbekanntes Bildformat."),
            Assert.ThrowsAny<ScanException>(() => WiaImage.Decode(new ArrayPageData(damaged), 300, gray: false)).Message);
    }

    // ------------------------------------------------------------ 11.2.2: size, colour type and bit depth

    /// <summary>
    /// ISO/IEC 15948, 11.2.2, sentences 1–8 (side Schreiben, Gegenfall): width and height are the dimensions in pixels, and zero is an invalid
    /// value. A grey image of 8 bits with width 0, with height 0, and with both 0, each written into an empty stream: the writer refuses it
    /// with an ArgumentException before the signature, and the stream stays empty.
    /// </summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(0, 0)]
    public void V3_Writer_ZeroWidthOrHeight_RefusedBeforeAnyByte(int width, int height)
    {
        using var output = new MemoryStream();
        Assert.Throws<ArgumentException>(() => PngEncoder.Encode(width, height, 8, PngColorType.Gray, (_, row) => row.Fill(7), output));
        Assert.Equal(0, output.Length);
    }

    /// <summary>The pairs of colour type and bit depth Table 11.1 of ISO/IEC 15948 does not allow, one per colour type.</summary>
    public static TheoryData<PngColorType, int> V3DisallowedPairs => new()
    {
        { PngColorType.Gray, 3 },
        { PngColorType.Rgb, 4 },
        { PngColorType.Palette, 16 },
        { PngColorType.GrayAlpha, 2 },
        { PngColorType.Rgba, 1 },
    };

    /// <summary>
    /// ISO/IEC 15948, 11.2.2, sentences 9–18 with Table 11.1 (side Schreiben, Gegenfall): only the allowed pairs of colour type and bit depth.
    /// Grey with 3 bits, true colour with 4, a palette image with 16, grey with alpha with 2, true colour with alpha with 1: the writer
    /// refuses each with an ArgumentException before the signature, the stream stays empty.
    /// </summary>
    [Theory]
    [MemberData(nameof(V3DisallowedPairs))]
    public void V3_Writer_PairNotInTable11_1_RefusedBeforeAnyByte(PngColorType type, int depth)
    {
        using var output = new MemoryStream();
        Assert.Throws<ArgumentException>(() =>
            PngEncoder.Encode(2, 1, depth, type, (_, row) => row.Clear(), output, palette: type == PngColorType.Palette ? [0, 0, 0, 255, 255, 255] : null));
        Assert.Equal(0, output.Length);
    }

    /// <summary>
    /// ISO/IEC 15948, 11.2.2, sentences 9–18 with Table 11.1 (side Schreiben, Gegenfall: colour type 3 needs a PLTE chunk) and 11.2.3 (1 to 256
    /// entries of three bytes): a palette image of 8 bits without a palette, with one of 0 bytes, of 5 bytes (no whole entry) and of 771
    /// bytes (257 entries) is refused with an ArgumentException before the signature, the stream stays empty.
    /// </summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(771)]
    public void V3_Writer_PaletteImageWithoutAValidPalette_RefusedBeforeAnyByte(int paletteBytes)
    {
        using var output = new MemoryStream();
        var palette = paletteBytes < 0 ? null : new byte[paletteBytes];
        Assert.Throws<ArgumentException>(() => PngEncoder.Encode(2, 1, 8, PngColorType.Palette, (_, row) => row.Clear(), output, palette: palette));
        Assert.Equal(0, output.Length);
    }

    /// <summary>The 15 pairs of colour type and bit depth Table 11.1 of ISO/IEC 15948 allows.</summary>
    public static TheoryData<int, int> V3AllowedPairs()
    {
        var data = new TheoryData<int, int>();
        foreach (var (type, depths) in new (int, int[])[] { (0, [1, 2, 4, 8, 16]), (2, [8, 16]), (3, [1, 2, 4, 8]), (4, [8, 16]), (6, [8, 16]) })
            foreach (var depth in depths) data.Add(type, depth);
        return data;
    }

    /// <summary>
    /// ISO/IEC 15948, 11.2.2, sentences 9–18 with Table 11.1 (side Schreiben, the comparison to the refused pairs): every allowed pair of colour
    /// type and bit depth is written — IHDR names the depth and the colour type given, and the file reads back with the width and height
    /// written.
    /// </summary>
    [Theory]
    [MemberData(nameof(V3AllowedPairs))]
    public void V3_Writer_EveryAllowedPair_Written(int colorType, int depth)
    {
        var type = (PngColorType)colorType;
        using var output = new MemoryStream();
        PngEncoder.Encode(3, 2, depth, type, (y, row) => row.Fill((byte)(y * 0x41)), output,
            palette: type == PngColorType.Palette ? [.. Enumerable.Range(0, 3 << depth).Select(i => (byte)(i * 7))] : null);
        var file = output.ToArray();
        Assert.Equal("IHDR", System.Text.Encoding.ASCII.GetString(file, 12, 4));
        Assert.Equal(((byte)depth, (byte)type), (file[24], file[25]));
        var image = PngDecoder.Decode(file);
        Assert.Equal((3, 2), (image.Width, image.Height));
    }

    /// <summary>
    /// ISO/IEC 15948, 11.2.2, sentences 1–8 (side Lesen, Gegenfall): zero is an invalid value for width and height. A grey image of 8 bits whose
    /// IHDR names height 0 (width 1), and one with width and height 0 — refused like width 0 in
    /// <c>PngIso15948Tests.Refused_AsTheNormAsks</c>: the decoder throws an InvalidDataException, and the image loader of „Bild einfügen“ gives
    /// no image.
    /// </summary>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 0)]
    public void V3_Reader_HeightOrBothZero_Refused(int width, int height)
    {
        var file = A8Png(A8Chunk("IHDR", A8Header(width, height, 8, 0)), A8Chunk("IDAT", A8Zlib([0, 10])), A8Chunk("IEND", []));
        Assert.Equal(((long)width, (long)height), PngDecoder.Size(file));
        Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(file));
        var folder = Directory.CreateTempSubdirectory("pdfk-m2-v3-");
        try
        {
            var path = Path.Combine(folder.FullName, "leer.png");
            File.WriteAllBytes(path, file);
            Assert.Null(Services.ImageLoader.Load(path, Services.ImageLoader.MaxPictureSide));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // ------------------------------------------------------------ 11.2.3: the length of the palette

    /// <summary>
    /// ISO/IEC 15948, 11.2.3, sentences 1–6, 9 and 10 (side Lesen, Gegenfall): PLTE holds 1 to 256 entries of three bytes, their number taken
    /// from the chunk length; the first is pixel value 0, the second 1, and so on. A palette image of 8 bits with a PLTE without data and
    /// with 771 bytes (257 entries) is refused like the palette of 5 bytes (InvalidDataException); the same image with 768 bytes (256
    /// entries) reads, each index the colour of its entry.
    /// </summary>
    [Fact]
    public void V3_Reader_PaletteOfNoneOr257Entries_Refused_256Read()
    {
        byte[] indices = [0, 1, 100, 200, 255];
        byte[] PaletteImage(int entries)
        {
            var palette = new byte[entries * 3];
            for (var i = 0; i < palette.Length; i++) palette[i] = (byte)(i * 11 + i / 3);
            return A8Png(A8Chunk("IHDR", A8Header(indices.Length, 1, 8, 3)), A8Chunk("PLTE", palette), A8Chunk("IDAT", A8Zlib([0, .. indices])),
                A8Chunk("IEND", []));
        }
        Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(PaletteImage(0)));
        Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(PaletteImage(257)));
        var image = PngDecoder.Decode(PaletteImage(256));
        Assert.False(image.Damaged);
        for (var x = 0; x < indices.Length; x++)
        {
            var p = indices[x] * 3;
            Assert.Equal(new[] { (byte)(p * 11 + p / 3), (byte)((p + 1) * 11 + (p + 1) / 3), (byte)((p + 2) * 11 + (p + 2) / 3), (byte)255 },
                image.Pixels[(x * 4)..(x * 4 + 4)]);
        }
    }

    // ------------------------------------------------------------ 9.2: the alpha channel through the filters

    /// <summary>
    /// ISO/IEC 15948, 9.2, sentence 4 (side Lesen, Fall): the alpha data of an image with an alpha channel are filtered in the same way as the
    /// colour data — byte by byte, with the distance of a whole pixel including alpha. Grey with alpha and true colour with alpha, each with 8
    /// and with 16 bits, 7 × 8 pixels of random samples (alpha independent of the colours), the rows filtered here with Sub, Up, Average and
    /// Paeth in turn — chosen so that in every row the reconstruction of some alpha byte passes 255: every pixel comes back with its alpha
    /// (at 16 bits scaled to 8 by ISO/IEC 15948, 13.12).
    /// </summary>
    [Theory]
    [InlineData(4, 8)]
    [InlineData(4, 16)]
    [InlineData(6, 8)]
    [InlineData(6, 16)]
    public void V3_AlphaChannel_FilteredAsTheColours(int colorType, int depth)
    {
        const int width = 7, height = 8;
        var channels = colorType == 4 ? 2 : 4;
        var bpp = channels * depth / 8;
        var random = new Random(9204 + colorType * 100 + depth);
        var rows = Enumerable.Range(0, height).Select(_ =>
        {
            var row = new byte[width * bpp];
            random.NextBytes(row);
            return row;
        }).ToArray();
        static int Paeth(int a, int b, int c)
        {
            int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
        var data = new List<byte>();
        for (var y = 0; y < height; y++)
        {
            var type = 1 + y % 4;
            data.AddRange(A8Filtered(rows[y], y > 0 ? rows[y - 1] : null, type, bpp));
            // the alpha bytes of the row: one at least whose reconstruction Filt(x) + predictor exceeds 255
            var alphaFrom = (channels - 1) * depth / 8;
            var carry = false;
            for (var i = 0; i < rows[y].Length; i++)
            {
                if (i % bpp < alphaFrom) continue;
                int a = i >= bpp ? rows[y][i - bpp] : 0, b = y > 0 ? rows[y - 1][i] : 0, c = i >= bpp && y > 0 ? rows[y - 1][i - bpp] : 0;
                var predicted = type switch { 1 => a, 2 => b, 3 => (a + b) / 2, _ => Paeth(a, b, c) };
                carry |= (byte)(rows[y][i] - predicted) + predicted > 255;
            }
            Assert.True(carry, $"Zeile {y}: kein Übertrag in den Alphabytes");
        }
        var image = PngDecoder.Decode(A8Png(A8Chunk("IHDR", A8Header(width, height, depth, colorType)), A8Chunk("IDAT", A8Zlib([.. data])),
            A8Chunk("IEND", [])));
        int Sample(int y, int x, int c) => depth == 8
            ? rows[y][x * channels + c]
            : ((rows[y][(x * channels + c) * 2] << 8 | rows[y][(x * channels + c) * 2 + 1]) * 255 + 32767) / 65535;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var expected = colorType == 4
                    ? new[] { Sample(y, x, 0), Sample(y, x, 0), Sample(y, x, 0), Sample(y, x, 1) }
                    : [Sample(y, x, 0), Sample(y, x, 1), Sample(y, x, 2), Sample(y, x, 3)];
                var at = (y * width + x) * 4;
                Assert.Equal(expected, image.Pixels[at..(at + 4)].Select(v => (int)v));
            }
    }

    // ------------------------------------------------------------ 11.3.5.3: the physical pixel size of a scanned page

    /// <summary>A grey 2 × 1 page with pHYs of <paramref name="perMetre"/> pixels per metre on both axes, unit metre.</summary>
    private static byte[] V3PageWithPhys(uint perMetre)
    {
        var phys = new byte[9];
        BinaryPrimitives.WriteUInt32BigEndian(phys, perMetre);
        BinaryPrimitives.WriteUInt32BigEndian(phys.AsSpan(4), perMetre);
        phys[8] = 1;
        return A8Grey([A8Chunk("pHYs", phys)]);
    }

    /// <summary>
    /// ISO/IEC 15948, 11.3.5.3, sentences 1–8 (side Lesen, Gegenfall: the stored size is not taken; way „Scannen“): pHYs gives the intended
    /// pixel size, in pixels per metre with unit 1. A scanned page over eSCL with 2 835 pixels per metre (72 dpi) or 3 780 (96 dpi) gets
    /// that resolution only when it was asked for, else the one asked for (scanners write those values as a mere default); a page with 20
    /// dpi (787 per metre) or above the highest resolution offered (200 000 per metre, 5 080 dpi) gets the one asked for; 600 dpi (23 622
    /// per metre) count as 600.
    /// </summary>
    [Theory]
    [InlineData(2835u, 72, 72)]
    [InlineData(2835u, 300, 300)]
    [InlineData(3780u, 96, 96)]
    [InlineData(3780u, 300, 300)]
    [InlineData(787u, 300, 300)]
    [InlineData(200_000u, 300, 300)]
    [InlineData(23_622u, 300, 600)]
    public void V3_ScannedPngOverEscl_PhysTakenOnlyWherePlausible(uint perMetre, int asked, int dpi)
    {
        Assert.True(200_000 * 0.0254 > ResolutionChoices.Max);
        Assert.Equal(dpi, EsclImage.Decode(V3PageWithPhys(perMetre), "image/png", asked).Dpi);
    }

    /// <summary>
    /// ISO/IEC 15948, 11.3.5.3, sentences 1–8 (side Lesen, Gegenfall; way „Scannen“ over WIA): a page as PNG with pHYs for 600 dpi from a driver
    /// set to 300 dpi gets 300 — the resolution of the device, the pHYs chunk is passed over; the pixels are those of the page.
    /// </summary>
    [Fact]
    public void V3_ScannedPngOverWia_ResolutionOfTheDevice()
    {
        var page = WiaImage.Decode(new ArrayPageData(V3PageWithPhys(23_622)), 300, gray: false);
        Assert.Equal((2, 1, 1, 300), (page.Width, page.Height, page.Channels, page.Dpi));
        Assert.Equal(new byte[] { 10, 200 }, page.Pixels);
    }

    // ------------------------------------------------------------ 10.1: the check value behind the image rows

    /// <summary>
    /// ISO/IEC 15948, 10.1, sentences 13–19 (side Lesen, Gegenfall): the zlib data are a series of blocks ended by a marked last block, and
    /// the check value behind them is computed over all the uncompressed data. A grey image of 4 × 10 pixels whose zlib data carry, in
    /// stored blocks behind the image rows, 70 000 bytes the image does not need: behind more than 64 KB the check value is not sought, and
    /// the image reads without damage with the right and with a wrong sum (the bound of docs/FEHLERGEDAECHTNIS.md, No. 1428). With 60 000
    /// such bytes the sum is checked: right, no damage; wrong, the image is damaged. The pixels are those of the rows each time.
    /// </summary>
    [Theory]
    [InlineData(70_000, false, false)]
    [InlineData(70_000, true, false)]
    [InlineData(60_000, false, false)]
    [InlineData(60_000, true, true)]
    public void V3_CheckValue_SoughtUpTo64KbBehindTheImageRows(int extra, bool wrongSum, bool damaged)
    {
        const int width = 4, height = 10;
        var raw = new byte[height * (width + 1) + extra];
        new Random(1950 + extra).NextBytes(raw.AsSpan(height * (width + 1)));
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++) raw[y * (width + 1) + 1 + x] = (byte)(y * 20 + x * 3 + 1);
        using var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.NoCompression, leaveOpen: true)) z.Write(raw);
        var zlib = packed.ToArray();
        Assert.Equal(0, zlib[2] >> 1 & 3);   // the first block is stored (BTYPE 00, RFC 1951, 3.2.3)
        if (wrongSum) zlib[^1] ^= 0x5A;
        var image = PngDecoder.Decode(A8Png(A8Chunk("IHDR", A8Header(width, height, 8, 0)), A8Chunk("IDAT", zlib), A8Chunk("IEND", [])));
        Assert.Equal(damaged, image.Damaged);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++) Assert.Equal((byte)(y * 20 + x * 3 + 1), image.Pixels[(y * width + x) * 4]);
    }
}
