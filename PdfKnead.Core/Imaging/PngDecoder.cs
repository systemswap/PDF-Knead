using System.Buffers.Binary;
using System.IO.Compression;
using PdfKnead.Core.Pdf.Filters;

namespace PdfKnead.Core.Imaging;

/// <summary>Image with 8 bits per channel, RGBA, not premultiplied, rows from the top.</summary>
/// <param name="width">Width in px.</param>
/// <param name="height">Height in px.</param>
/// <param name="pixels">The pixels, <paramref name="width"/> × <paramref name="height"/> × 4 bytes; used directly, not copied.</param>
public sealed class RgbaImage(int width, int height, byte[] pixels)
{
    /// <summary>Width in px.</summary>
    public int Width { get; } = width;

    /// <summary>Height in px.</summary>
    public int Height { get; } = height;

    /// <summary>R, G, B, A per pixel.</summary>
    public byte[] Pixels { get; } = pixels;

    /// <summary>
    /// The file had an error the reader read past (a palette index beyond the palette, ISO/IEC 15948, 11.2.3: read as opaque black, as the reference
    /// implementation does); callers that need a whole image (a scanned page) refuse it (docs/FEHLERGEDAECHTNIS.md, No. 1013).
    /// </summary>
    public bool Damaged { get; internal set; }

    /// <summary>Creates a fully transparent image.</summary>
    /// <param name="width">Width in px.</param>
    /// <param name="height">Height in px.</param>
    /// <returns>The new image.</returns>
    /// <exception cref="OverflowException">The byte size does not fit into an int.</exception>
    public static RgbaImage Blank(int width, int height) => new(width, height, new byte[checked(width * height * 4)]);

    /// <summary>
    /// Puts the image on white paper: every pixel is mixed with white by its alpha and becomes opaque — a fully transparent one white, a
    /// partly transparent one blended, an opaque one unchanged. ISO/IEC 15948, 13.16 has an image with transparency shown against a
    /// background; for a scanned page that is the paper. Before, the scanner paths dropped the alpha, and a transparent pixel showed the
    /// colour stored under it (docs/FEHLERGEDAECHTNIS.md, No. 1421).
    /// </summary>
    public void OnWhite()
    {
        for (long at = 0, end = (long)Width * Height * 4; at < end; at += 4)
        {
            var alpha = Pixels[at + 3];
            if (alpha == 255) continue;
            for (var k = 0; k < 3; k++) Pixels[at + k] = (byte)((Pixels[at + k] * alpha + 255 * (255 - alpha) + 127) / 255);
            Pixels[at + 3] = 255;
        }
    }

    /// <summary>
    /// Composites <paramref name="source"/> onto this image (source over destination, with alpha), with its upper left corner at
    /// (<paramref name="left"/>, <paramref name="top"/>); whatever sticks out is clipped.
    /// </summary>
    /// <param name="source">The image to draw.</param>
    /// <param name="left">X of the upper left corner in px.</param>
    /// <param name="top">Y of the upper left corner in px.</param>
    public void Draw(RgbaImage source, int left, int top)
    {
        for (var sy = 0; sy < source.Height; sy++)
        {
            var y = top + sy;
            if (y < 0 || y >= Height) continue;
            for (var sx = 0; sx < source.Width; sx++)
            {
                var x = left + sx;
                if (x < 0 || x >= Width) continue;
                var s = (sy * source.Width + sx) * 4;
                var sa = source.Pixels[s + 3];
                if (sa == 0) continue;
                var d = (y * Width + x) * 4;
                if (sa == 255 || Pixels[d + 3] == 0)
                {
                    Array.Copy(source.Pixels, s, Pixels, d, 4);
                    continue;
                }
                // Source over destination, not premultiplied (S-B B51)
                double a = sa / 255.0, b = Pixels[d + 3] / 255.0 * (1 - a), outA = a + b;
                for (var k = 0; k < 3; k++)
                    Pixels[d + k] = (byte)Math.Round((source.Pixels[s + k] * a + Pixels[d + k] * b) / outA);
                Pixels[d + 3] = (byte)Math.Round(outA * 255);
            }
        }
    }
}

/// <summary>
/// Reads PNG (ISO/IEC 15948): all colour types, 1–16 bits, palette with tRNS, row filters 0–4, Adam7 interlacing. Used for colour
/// glyphs (sbix, CBDT, SVG) and images that serve as signatures. What ISO/IEC 15948 asks of a decoder is checked and refused with an error: an
/// unknown critical chunk, a method field it does not know, a colour type 3 without palette, an unknown row filter, a critical chunk with
/// a wrong CRC, IHDR not first, a second palette or one after the image data, image data not in one run — any chunk between them ends the
/// run (docs/FEHLERGEDAECHTNIS.md, No. 940, 1417). Ancillary chunks it does not use, or with a wrong CRC or in a wrong place, are passed over
/// (ISO/IEC 15948, 13.2, 13.3); the tolerances of order and values are S-A A315 and S-A A316.
/// </summary>
/// <remarks>16-bit samples are scaled to 8 bits by the rounded linear equation of ISO/IEC 15948, 13.12; tRNS is applied to greyscale, RGB (8 and 16 bits, the key taken to
/// the bit depth and compared with the full sample) and palette images, and passed over beside an alpha channel (S-A A316).</remarks>
public static class PngDecoder
{
    // marks the error of an unknown critical chunk among the other errors of InvalidDataException, a sealed type
    private const string UnknownChunkMark = "PngUnknownCriticalChunk";

    /// <summary>
    /// Whether an error of <see cref="Decode"/> is a critical chunk the decoder does not know (ISO/IEC 15948, 5.4): the image holds something that
    /// cannot be interpreted safely, and a caller that can tell the user does so (13.5, sentences 4–6).
    /// </summary>
    /// <param name="error">The exception thrown.</param>
    /// <returns>True for an unknown critical chunk.</returns>
    public static bool IsUnknownCriticalChunk(Exception error) => error is InvalidDataException && error.Data.Contains(UnknownChunkMark);

    private static InvalidDataException UnknownChunk()
    {
        var error = new InvalidDataException("PNG: unbekannter kritischer Chunk");
        error.Data[UnknownChunkMark] = true;
        return error;
    }

    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Checks the PNG signature.</summary>
    /// <param name="data">The file data.</param>
    /// <returns>True if the data starts with the PNG signature and has more bytes after it.</returns>
    public static bool IsPng(ReadOnlySpan<byte> data) => data.Length > 8 && data[..8].SequenceEqual(Signature);

    /// <summary>Width and height from the header (IHDR, the first chunk) without decoding the image.</summary>
    /// <param name="data">The file data.</param>
    /// <returns>The size, or null if the data do not begin with a PNG signature and an IHDR chunk.</returns>
    public static (long Width, long Height)? Size(ReadOnlySpan<byte> data) =>
        data.Length >= 24 && IsPng(data) && data[12..16].SequenceEqual("IHDR"u8)
            ? (System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data[16..]), System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data[20..]))
            : null;

    /// <summary>Decodes a PNG image.</summary>
    /// <param name="data">The file data.</param>
    /// <param name="complete">
    /// Whether the image data must cover the whole image (a scanner page): then data that unpack to less are damaged — refused before the
    /// image is allocated, a header naming a huge image over a few bytes of data takes no memory (docs/FEHLERGEDAECHTNIS.md, No. 965; as
    /// No. 958 for JPEG). Without it (glyphs of fonts, signatures) a truncated image shows what it has, as other readers show it.
    /// </param>
    /// <param name="maxPixels">The most pixels read: <see cref="MaxPixels"/> for glyphs, signatures and scanned pages; a picture the
    /// user inserts may have more.</param>
    /// <returns>The image; rows missing at the end of truncated data stay transparent. It is marked <see cref="RgbaImage.Damaged"/> where
    /// the image data end without their Adler-32 sum or with a wrong one (RFC 1950, 2.3).</returns>
    /// <exception cref="InvalidDataException">The data is not a PNG, the header or the zlib header is invalid, the image exceeds
    /// <paramref name="maxPixels"/>, there is no image data, or (<paramref name="complete"/>) less than the image needs.</exception>
    public static RgbaImage Decode(ReadOnlySpan<byte> data, bool complete = false, long maxPixels = MaxPixels)
    {
        if (!IsPng(data)) throw new InvalidDataException("kein PNG");
        int width = 0, height = 0, depth = 0, colorType = 0, interlace = 0;
        byte[]? palette = null, transparency = null;
        bool header = false, inData = false, afterData = false;
        using var idat = new MemoryStream();
        for (var at = 8; at + 12 <= data.Length;)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
            // cut short: what came before is read; in 64 bits — a length just below 2^31 overflowed the sum, passed and failed in the slice
            // (docs/FEHLERGEDAECHTNIS.md, No. 1407)
            if (length < 0 || (long)at + 12 + length > data.Length) break;
            var type = data.Slice(at + 4, 4);
            var body = data.Slice(at + 8, length);
            at += 12 + length;
            // the type code by a literal comparison of four bytes, critical by bit 5 of its first byte (ISO/IEC 15948, 5.4)
            var critical = (type[0] & 0x20) == 0;
            if (!header && !type.SequenceEqual("IHDR"u8)) throw new InvalidDataException("PNG: IHDR nicht zuerst");
            // any chunk ends the run of image data, also an ancillary one with a wrong CRC: before, that one was passed over and the image
            // data went on behind it, while an intact one ended them (docs/FEHLERGEDAECHTNIS.md, No. 1417)
            if (inData && !type.SequenceEqual("IDAT"u8)) (inData, afterData) = (false, true);
            var stored = BinaryPrimitives.ReadUInt32BigEndian(data[(at - 4)..]);
            if ((Crc32.Update(Crc32.Update(0xFFFFFFFF, type), body) ^ 0xFFFFFFFF) != stored)
            {
                if (critical) throw new InvalidDataException("PNG: Prüfsumme eines kritischen Chunks falsch");
                continue;   // an ancillary chunk with a wrong CRC is passed over (ISO/IEC 15948, 13.2)
            }
            if (type.SequenceEqual("IHDR"u8))
            {
                // 13 bytes; compression and filter method 0, interlace method 0 or 1 (ISO/IEC 15948, 11.2.2, 13.3)
                if (header) throw new InvalidDataException("PNG: zweiter Kopf");
                if (body.Length != 13) throw new InvalidDataException("PNG-Kopf mit falscher Länge");
                if (body[10] != 0 || body[11] != 0 || body[12] > 1) throw new InvalidDataException("PNG: unbekanntes Verfahren im Kopf");
                header = true;
                width = (int)BinaryPrimitives.ReadUInt32BigEndian(body);
                height = (int)BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
                depth = body[8];
                colorType = body[9];
                interlace = body[12];
            }
            else if (type.SequenceEqual("PLTE"u8))
            {
                // one, before the image data, a whole number of entries, at most 256 (ISO/IEC 15948, 11.2.3). More entries than the bit depth can
                // index, and a palette beside greyscale (ISO/IEC 15948, 11.2.3: neither shall be), are read: the extra entries are never
                // indexed, greyscale never uses a palette — as the reference readers read both (S-A A316)
                if (palette is not null || inData || afterData || length == 0 || length % 3 != 0 || length > 768)
                    throw new InvalidDataException("PNG: Palette ungültig");
                palette = body.ToArray();
            }
            else if (type.SequenceEqual("tRNS"u8))
            {
                // after the image data it is in a wrong place: passed over; before the palette or a second time (ISO/IEC 15948, 5.6) it
                // counts, the last one before the image data (S-A A315)
                if (!inData && !afterData) transparency = body.ToArray();
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                if (afterData) throw new InvalidDataException("PNG: Bilddaten nicht zusammenhängend");
                inData = true;
                idat.Write(body);
            }
            else if (type.SequenceEqual("IEND"u8)) break;   // without IEND the chunks end with the data (ISO/IEC 15948, 5.6: IEND last; S-A A315)
            else if (critical) throw UnknownChunk();   // ISO/IEC 15948, 5.4: cannot be shown safely
        }
        if (width <= 0 || height <= 0 || (long)width * height > maxPixels) throw new InvalidDataException("PNG-Größe ungültig");
        var channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new InvalidDataException("PNG-Farbart") };
        if (colorType == 3 && palette is null) throw new InvalidDataException("PNG: Palette fehlt");
        // tRNS of an unexpected length is passed over as a whole (ISO/IEC 15948, 13.3: an unexpected value in an ancillary chunk; 11.3.2.1: two
        // bytes for grey, six for RGB); one longer than the palette (11.3.2.1: it shall not be) is cut to it, as one of the reference readers
        // does — the other passes it over; one beside an alpha channel (11.3.2.1: it shall not appear) is passed over, as one of them does —
        // the other refuses the file (S-A A316)
        transparency = colorType switch
        {
            0 => transparency is { Length: 2 } ? transparency : null,
            2 => transparency is { Length: 6 } ? transparency : null,
            3 when transparency is not null && palette is not null => transparency[..Math.Min(transparency.Length, palette.Length / 3)],
            _ => null,
        };
        // Allowed bit depths per colour type (ISO/IEC 15948, 11.2.2); any other (such as 0) would later divide by zero
        var depthOk = colorType switch
        {
            0 => depth is 1 or 2 or 4 or 8 or 16,
            3 => depth is 1 or 2 or 4 or 8,
            _ => depth is 8 or 16,
        };
        if (!depthOk) throw new InvalidDataException("PNG-Bittiefe");
        var bitsPerPixel = channels * depth;
        var bytesPerPixel = Math.Max(1, bitsPerPixel / 8);

        // the zlib header: a method other than 8, a wrong FCHECK, a preset dictionary (RFC 1950, 2.2, 2.3) and a window above 32 KB
        // (ISO/IEC 15948, 10.1) are errors
        var zlib = idat.GetBuffer().AsSpan(0, (int)idat.Length);
        var skip = Flate.DataStart(zlib, out var wideWindow);
        if (skip < 0 || wideWindow) throw new InvalidDataException("PNG: zlib-Kopf ungültig");
        var damaged = false;

        // Inflate at most up to the size the image needs (against decompression bombs), and allocate the image
        // only afterwards, not for a claimed huge size without data
        idat.Position = skip;
        var expected = RawSize(width, height, bitsPerPixel, interlace != 0);
        using var inflated = new MemoryStream((int)Math.Min(expected, 1 << 20));
        using var deflate = new DeflateStream(idat, CompressionMode.Decompress);
        var buffer = new byte[81920];
        var ended = false;
        try
        {
            while (inflated.Length < expected)
            {
                var n = deflate.Read(buffer, 0, (int)Math.Min(buffer.Length, expected - inflated.Length));
                if (n == 0)
                {
                    ended = true;
                    break;
                }
                inflated.Write(buffer, 0, n);
            }
        }
        catch (IOException e)
        {
            // damaged compressed data: the inflater throws its own exception (an IOException) — callers know only InvalidDataException
            // (Fehlergedächtnis 958)
            throw new InvalidDataException("PNG-Daten beschädigt", e);
        }
        if (inflated.Length == 0) throw new InvalidDataException("PNG ohne Bilddaten");

        // the Adler-32 sum, checked here and not by the inflater: a zlib inflater checks it only when it reads past the image data, and the
        // last read throws away the bytes it produced; up to MaxTail bytes the image does not need are unpacked to reach it (RFC 1950, 2.3;
        // docs/FEHLERGEDAECHTNIS.md, No. 1428), by the rule of the Flate filter (S-A A71, S-A A108)
        var adler = Flate.Adler32(inflated.GetBuffer().AsSpan(0, (int)inflated.Length));
        try
        {
            for (var left = MaxTail; !ended && left > 0;)
            {
                var n = deflate.Read(buffer, 0, Math.Min(buffer.Length, left));
                if (n == 0) ended = true;
                adler = Flate.Adler32(buffer.AsSpan(0, n), adler);
                left -= n;
            }
        }
        catch (InvalidDataException)
        {
            damaged = true;
        }
        if (ended && !Flate.Checked(zlib, adler)) damaged = true;
        if (complete && inflated.Length < expected) throw new InvalidDataException("PNG: weniger Bilddaten, als das Bild braucht");
        var raw = inflated.GetBuffer().AsSpan(0, (int)inflated.Length);

        var image = RgbaImage.Blank(width, height);
        var offset = 0;
        if (interlace == 0)
        {
            Pass(raw, ref offset, image, 0, 0, 1, 1, width, height, depth, colorType, bitsPerPixel, bytesPerPixel, palette, transparency);
        }
        else
        {
            // Adam7: seven passes, each with its own grid
            foreach (var (x0, y0, dx, dy) in Adam7)
            {
                var w = (width - x0 + dx - 1) / dx;
                var h = (height - y0 + dy - 1) / dy;
                if (w > 0 && h > 0) Pass(raw, ref offset, image, x0, y0, dx, dy, w, h, depth, colorType, bitsPerPixel, bytesPerPixel, palette, transparency);
            }
        }
        if (damaged) image.Damaged = true;
        return image;
    }

    /// <summary>At most this many bytes behind the image data are unpacked to reach the Adler-32 sum (as the image rows of a PDF read it).</summary>
    private const int MaxTail = 64 << 10;

    /// <summary>Largest image read by default: 2^25 pixels (about 33.5 million, 128 MB as RGBA); glyphs, signatures and scanned pages are
    /// much smaller, a picture the user inserts has its own bound.</summary>
    public const long MaxPixels = 1L << 25;

    private static readonly (int X, int Y, int Dx, int Dy)[] Adam7 = [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)];

    /// <summary>Bytes of the inflated image data (one filter byte per row, per pass when interlaced).</summary>
    private static long RawSize(int width, int height, int bitsPerPixel, bool interlaced)
    {
        static long Size(long w, long h, int bits) => w > 0 && h > 0 ? h * (1 + (w * bits + 7) / 8) : 0;
        if (!interlaced) return Size(width, height, bitsPerPixel);
        long total = 0;
        foreach (var (x0, y0, dx, dy) in Adam7) total += Size((width - x0 + dx - 1) / dx, (height - y0 + dy - 1) / dy, bitsPerPixel);
        return total;
    }

    private static void Pass(Span<byte> raw, ref int offset, RgbaImage image, int x0, int y0, int dx, int dy, int w, int h,
        int depth, int colorType, int bitsPerPixel, int bytesPerPixel, byte[]? palette, byte[]? transparency)
    {
        var stride = (w * bitsPerPixel + 7) / 8;
        var previous = new byte[stride];
        var line = new byte[stride];
        for (var row = 0; row < h; row++)
        {
            if (offset + 1 + stride > raw.Length) return;   // truncated: the rest stays transparent
            var filter = raw[offset];
            raw.Slice(offset + 1, stride).CopyTo(line);
            offset += 1 + stride;
            Unfilter(filter, line, previous, bytesPerPixel);
            var y = y0 + row * dy;
            for (var col = 0; col < w; col++)
                SetPixel(image, x0 + col * dx, y, line, col, depth, colorType, palette, transparency);
            (previous, line) = (line, previous);
        }
    }

    private static void Unfilter(byte filter, byte[] line, byte[] previous, int bpp)
    {
        switch (filter)
        {
            case 0:
                break;
            case > 4:
                throw new InvalidDataException("PNG: unbekannter Zeilenfilter");   // filter method 0 knows the types 0 to 4 (ISO/IEC 15948, 9.2)
            case 1:
                for (var i = bpp; i < line.Length; i++) line[i] += line[i - bpp];
                break;
            case 2:
                for (var i = 0; i < line.Length; i++) line[i] += previous[i];
                break;
            case 3:
                for (var i = 0; i < line.Length; i++) line[i] += (byte)(((i >= bpp ? line[i - bpp] : 0) + previous[i]) / 2);
                break;
            case 4:
                for (var i = 0; i < line.Length; i++)
                {
                    int a = i >= bpp ? line[i - bpp] : 0, b = previous[i], c = i >= bpp ? previous[i - bpp] : 0;
                    int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                    line[i] += (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
                }
                break;
        }
    }

    /// <summary>Sample number <paramref name="index"/> of the row at <paramref name="depth"/> bits, scaled to 8 bits (raw: the unscaled value, e.g. a palette index).</summary>
    private static int Sample(byte[] line, int index, int depth, bool raw)
    {
        switch (depth)
        {
            case 8:
                return line[index];
            case 16:
                // the most accurate scaling, ROUND(v · 255 / 65535), not the upper byte, which is up to one step off (ISO/IEC 15948, 13.12)
                return ((line[index * 2] << 8 | line[index * 2 + 1]) * 255 + 32767) / 65535;
            default:
                var bit = index * depth;
                var value = (line[bit >> 3] >> (8 - depth - (bit & 7))) & ((1 << depth) - 1);
                return raw ? value : value * 255 / ((1 << depth) - 1);
        }
    }

    /// <summary>Sample number <paramref name="index"/> unscaled, at 16 bits with both bytes (for comparing with the tRNS key).</summary>
    private static int Exact(byte[] line, int index, int depth) => depth == 16 ? line[index * 2] << 8 | line[index * 2 + 1] : Sample(line, index, depth, raw: true);

    /// <summary>A two-byte value of the tRNS chunk (big-endian).</summary>
    private static int Key(byte[] transparency, int at) => transparency[at] << 8 | transparency[at + 1];

    private static void SetPixel(RgbaImage image, int x, int y, byte[] line, int col, int depth, int colorType, byte[]? palette, byte[]? transparency)
    {
        if (x >= image.Width || y >= image.Height) return;
        int r, g, b, a = 255;
        switch (colorType)
        {
            case 0:
                r = g = b = Sample(line, col, depth, raw: false);
                // the key (ISO/IEC 15948, 11.3.2.1) is compared with the whole sample, at 16 bits with both bytes
                if (transparency is { Length: >= 2 } && Exact(line, col, depth) == (Key(transparency, 0) & ((1 << depth) - 1))) a = 0;
                break;
            case 2:
                r = Sample(line, col * 3, depth, false);
                g = Sample(line, col * 3 + 1, depth, false);
                b = Sample(line, col * 3 + 2, depth, false);
                // the key to the bit depth, as for greyscale and as the reference readers compare it: before, bits above the depth made a
                // key of 8 bits match no pixel (docs/FEHLERGEDAECHTNIS.md, No. 1416)
                var mask = (1 << depth) - 1;
                if (transparency is { Length: >= 6 } && Exact(line, col * 3, depth) == (Key(transparency, 0) & mask) &&
                    Exact(line, col * 3 + 1, depth) == (Key(transparency, 2) & mask) && Exact(line, col * 3 + 2, depth) == (Key(transparency, 4) & mask))
                    a = 0;
                break;
            case 3:
                var index = Sample(line, col, depth, raw: true);
                // an index beyond the palette is an error (ISO/IEC 15948, 11.2.3): opaque black as the reference implementation draws it (the
                // palette filled up to 256 entries with black), the image reported as damaged (docs/FEHLERGEDAECHTNIS.md, No. 1013)
                if (palette is null || index * 3 + 2 >= palette.Length)
                {
                    image.Damaged = true;
                    (r, g, b) = (0, 0, 0);
                }
                else
                {
                    r = palette[index * 3];
                    g = palette[index * 3 + 1];
                    b = palette[index * 3 + 2];
                }
                if (transparency is not null && index < transparency.Length) a = transparency[index];
                break;
            case 4:
                r = g = b = Sample(line, col * 2, depth, false);
                a = Sample(line, col * 2 + 1, depth, false);
                break;
            default:
                r = Sample(line, col * 4, depth, false);
                g = Sample(line, col * 4 + 1, depth, false);
                b = Sample(line, col * 4 + 2, depth, false);
                a = Sample(line, col * 4 + 3, depth, false);
                break;
        }
        var d = (y * image.Width + x) * 4;
        image.Pixels[d] = (byte)r;
        image.Pixels[d + 1] = (byte)g;
        image.Pixels[d + 2] = (byte)b;
        image.Pixels[d + 3] = (byte)a;
    }
}
