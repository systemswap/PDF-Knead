using System.Runtime.InteropServices;
using PdfKnead.Core.Imaging;
using PdfKnead.Core.Localization;
using SkiaSharp;

namespace PdfKnead.Services;

/// <summary>
/// Loads image files (PNG, JPEG, WebP, BMP, GIF) for inserted pictures, replaced images, signatures and stamps: PNG and JPEG with the
/// program's own readers, which do what ISO/IEC 15948 and ITU-T T.81 ask of a decoder and are tested against them (<see cref="PngDecoder"/>,
/// <see cref="JpegFile"/>, the decoder that reads the JPEG streams of a PDF too); the other formats with Skia, which the user interface
/// brings along anyway. Photos are rotated according to their EXIF orientation and scaled down. Takes
/// noticeable time for large photos: do not call it on the UI thread.
/// </summary>
public static class ImageLoader
{
    /// <summary>Maximum length of the longer side in pixels (a signature needs no more, and the file stays small).</summary>
    public const int MaxSide = 1600;

    /// <summary>
    /// Maximum longer side in pixels for inserted pictures (see KONZEPT.md, section 5.13): nearly full resolution, because saving scales
    /// down with Lanczos to 300 dpi at the final size and enough pixels must be available for that (A3 at 300 dpi: about 5,000 pixels).
    /// Not larger, to limit memory.
    /// </summary>
    public const int MaxPictureSide = 6000;

    /// <summary>
    /// The most pixels decoded at once (2^27: 512 MB as RGBA). PNG, BMP and GIF decode at full size before they are scaled down, and the
    /// size comes from the file: a header of a few bytes naming 30 000 × 30 000 pixels asked for 3.6 GB, past the largest array (an error
    /// the callers did not catch), 23 000 × 23 000 for 2 GB at once (docs/FEHLERGEDAECHTNIS.md, No. 1409). An A3 page scanned at 600 dpi
    /// has 70 million. ISO/IEC 15948, 0, sentence 14 asks a decoder to read every conforming image; this is the named bound below that.
    /// </summary>
    public const long MaxPixels = 1L << 27;

    /// <summary>Loads an image file, scaled down to <paramref name="maxSide"/> and oriented according to EXIF.</summary>
    /// <param name="path">Path of the image file.</param>
    /// <param name="maxSide">Maximum length of the longer side in pixels.</param>
    /// <returns>The image as unpremultiplied RGBA, or null if it cannot be read or decodes to more than <see cref="MaxPixels"/> pixels.</returns>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file may not be read.</exception>
    public static RgbaImage? Load(string path, int maxSide = MaxSide) => Load(path, maxSide, out _);

    /// <summary>
    /// Loads an image file, scaled down to <paramref name="maxSide"/> and oriented according to EXIF, and says why an image was refused
    /// where the user can be told more than that it cannot be read.
    /// </summary>
    /// <param name="path">Path of the image file.</param>
    /// <param name="maxSide">Maximum length of the longer side in pixels.</param>
    /// <param name="refusal">Null when the image was read or cannot be read at all; the translated reason for the user when a PNG or JPEG
    /// has more pixels than <see cref="MaxPixels"/> or is damaged, or a PNG holds a critical chunk the reader does not know (ISO/IEC 15948,
    /// 5.4: such an image cannot be shown safely; 13.5: a decoder that can tell the user does so).</param>
    /// <returns>The image as unpremultiplied RGBA, or null if it cannot be read or decodes to more than <see cref="MaxPixels"/> pixels.</returns>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file may not be read.</exception>
    public static RgbaImage? Load(string path, int maxSide, out string? refusal)
    {
        refusal = null;
        var head = Head(path);
        if (PngDecoder.IsPng(head)) return LoadPng(path, maxSide, out refusal);
        if (JpegFile.IsJpeg(head)) return LoadJpeg(path, maxSide, out refusal);
        using var codec = SKCodec.Create(path);
        if (codec is null) return null;
        // Decode large images at a reduced size straight away where the codec can: the smallest step that still has at least maxSide;
        // Downscale does the rest with good smoothing. Skia rounds a requested step down, hence the eighths are tried from the bottom up.
        var size = codec.Info.Size;
        if (Math.Max(size.Width, size.Height) > maxSide)
            for (var eighths = 1; eighths < 8; eighths++)
                if (codec.GetScaledDimensions(eighths / 8f) is var scaled && Math.Max(scaled.Width, scaled.Height) >= maxSide)
                {
                    size = scaled;
                    break;
                }
        if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > MaxPixels) return null;   // before the memory (No. 1409)
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var pixels = new byte[info.BytesSize];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            var result = codec.GetPixels(info, handle.AddrOfPinnedObject());
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) return null;
        }
        finally
        {
            handle.Free();
        }
        // Scale down first, then rotate: fewer pixels to move.
        return Orient(ImageTools.Downscale(new RgbaImage(info.Width, info.Height, pixels), maxSide), codec.EncodedOrigin);
    }

    /// <summary>
    /// A JPEG through the program's own decoder (<see cref="JpegFile"/>; docs/FEHLERGEDAECHTNIS.md, No. 1524): decoded smaller straight away
    /// where it is larger than needed (by 2, 4 or 8: the largest step that still has at least <paramref name="maxSide"/>), and refused with
    /// its size before the memory where even that has more than <see cref="MaxPixels"/> pixels; a damaged or cut-off image is refused with a
    /// reason, as a PNG (No. 1473); the colour profile of the file and CMYK are converted to sRGB; pixels that are not square become square;
    /// the EXIF orientation as Skia reads it.
    /// </summary>
    private static RgbaImage? LoadJpeg(string path, int maxSide, out string? refusal)
    {
        refusal = null;
        var data = File.ReadAllBytes(path);
        if (JpegFile.Size(data) is not { Width: > 0, Height: > 0 } size) return null;
        static int Ceil(int length, int scale) => (length + scale - 1) / scale;
        var scale = 1;
        while (scale < 8 && Math.Max(Ceil(size.Width, scale * 2), Ceil(size.Height, scale * 2)) >= maxSide) scale *= 2;
        var pixels = (long)Ceil(size.Width, scale) * Ceil(size.Height, scale);
        if (pixels > MaxPixels)   // before the memory (No. 1409)
        {
            refusal = Tr.T("Das Bild ist zu groß ({0} × {1} Pixel, höchstens {2} Millionen).", size.Width, size.Height, MaxPixels / 1_000_000);
            return null;
        }
        if (JpegFile.Decode(data, pixels) is not { } image) return null;
        if (image.Damaged)
        {
            refusal = Tr.T("Das Bild ist beschädigt oder unvollständig.");
            return null;
        }
        var origin = SKEncodedOrigin.TopLeft;
        using (var codec = SKCodec.Create(path))
            if (codec is not null) origin = codec.EncodedOrigin;
        // Scale down first, then rotate: fewer pixels to move.
        return Orient(ImageTools.Downscale(SquarePixels(image, data, maxSide), maxSide), origin);
    }

    /// <summary>
    /// A JPEG whose JFIF marker gives unequal horizontal and vertical densities has pixels that are not square (units 0: the densities give
    /// only the pixel aspect ratio; ITU-T T.871, 10.1; JFIF 1.02, 6): the axis with the higher density is drawn with fewer pixels per unit
    /// length. The image is resampled to square pixels, stretching the axis of the higher density up to <paramref name="maxSide"/> and
    /// <see cref="MaxPixels"/>, so the picture keeps the shape the file describes. Other files and square pixels stay as they are. The
    /// stored image is corrected before the EXIF orientation, because the densities belong to it.
    /// </summary>
    private static RgbaImage SquarePixels(RgbaImage image, ReadOnlySpan<byte> data, int maxSide)
    {
        if (ImageMetadata.FromJpeg(data) is not { JfifDensity: var (x, y) } || x == y) return image;
        double width = image.Width, height = image.Height;
        if (x > y) height *= (double)x / y;   // pixels higher than wide: more rows
        else width *= (double)y / x;          // pixels wider than high: more columns
        var shrink = Math.Max(1, Math.Max(Math.Max(width, height) / maxSide, Math.Sqrt(width * height / MaxPixels)));
        var w = (int)Math.Clamp(Math.Round(width / shrink), 1, int.MaxValue);
        var h = (int)Math.Clamp(Math.Round(height / shrink), 1, int.MaxValue);
        return Lanczos.Resize(image, w, h);
    }

    /// <summary>The first bytes of a file, enough to tell PNG and JPEG by their signatures.</summary>
    private static byte[] Head(string path)
    {
        var head = new byte[9];
        using var file = File.OpenRead(path);
        return head[..file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false)];
    }

    /// <summary>
    /// A PNG through the own reader: refused before the memory when the header names more than <see cref="MaxPixels"/> pixels, with its
    /// size as the reason (ISO/IEC 15948, 13.2, sentences 12–14); a damaged image is refused with a reason too (13.2, sentences 35–40) — a
    /// picture put into the document stays in the file, and one with wrong pixels would stay so without a word, as a scanned page is not
    /// taken either (docs/FEHLERGEDAECHTNIS.md, No. 1473). The EXIF orientation of a PNG (an eXIf chunk, which ISO/IEC 15948 does not define
    /// and the reader passes over as an unknown ancillary chunk) is taken as Skia reads it.
    /// </summary>
    private static RgbaImage? LoadPng(string path, int maxSide, out string? refusal)
    {
        refusal = null;
        var data = File.ReadAllBytes(path);
        if (PngDecoder.Size(data) is not { } size) return null;
        if (size.Width * size.Height > MaxPixels)   // before the memory (No. 1409)
        {
            refusal = Tr.T("Das Bild ist zu groß ({0} × {1} Pixel, höchstens {2} Millionen).", size.Width, size.Height, MaxPixels / 1_000_000);
            return null;
        }
        RgbaImage image;
        try
        {
            image = PngDecoder.Decode(data, maxPixels: MaxPixels);
        }
        catch (InvalidDataException e)
        {
            if (PngDecoder.IsUnknownCriticalChunk(e)) refusal = Tr.T("Das Bild enthält unbekannte Daten und lässt sich nicht sicher anzeigen.");
            return null;
        }
        if (image.Damaged)
        {
            refusal = Tr.T("Das Bild ist beschädigt oder unvollständig.");
            return null;
        }
        var origin = SKEncodedOrigin.TopLeft;
        using (var codec = SKCodec.Create(path))
            if (codec is not null) origin = codec.EncodedOrigin;
        return Orient(ImageTools.Downscale(image, maxSide), origin);
    }

    /// <summary>
    /// Applies the EXIF orientation (phone photos would otherwise appear sideways or mirrored), all eight cases. For each case, the
    /// source of the target pixel (x, y): sx = ax·x + bx·y + cx, sy = ay·x + by·y + cy.
    /// </summary>
    internal static RgbaImage Orient(RgbaImage image, SKEncodedOrigin origin)
    {
        int ws = image.Width - 1, hs = image.Height - 1;
        (int Ax, int Bx, int Cx, int Ay, int By, int Cy)? map = origin switch
        {
            SKEncodedOrigin.TopRight => (-1, 0, ws, 0, 1, 0),      // mirrored
            SKEncodedOrigin.BottomRight => (-1, 0, ws, 0, -1, hs), // 180°
            SKEncodedOrigin.BottomLeft => (1, 0, 0, 0, -1, hs),    // mirrored upside down
            SKEncodedOrigin.LeftTop => (0, 1, 0, 1, 0, 0),         // mirrored at the main diagonal
            SKEncodedOrigin.RightTop => (0, 1, 0, -1, 0, hs),      // 90° clockwise
            SKEncodedOrigin.RightBottom => (0, -1, ws, -1, 0, hs), // mirrored at the anti-diagonal
            SKEncodedOrigin.LeftBottom => (0, -1, ws, 1, 0, 0),    // 270°
            _ => null,
        };
        if (map is not { } m) return image;
        var turned = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var (w, h) = turned ? (image.Height, image.Width) : (image.Width, image.Height);
        var result = RgbaImage.Blank(w, h);
        var source = MemoryMarshal.Cast<byte, int>(image.Pixels.AsSpan());
        var target = MemoryMarshal.Cast<byte, int>(result.Pixels.AsSpan());
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                target[y * w + x] = source[(m.Ay * x + m.By * y + m.Cy) * image.Width + m.Ax * x + m.Bx * y + m.Cx];
        return result;
    }
}
