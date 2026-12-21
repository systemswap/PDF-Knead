using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Filters.Jpeg;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Graphics.Icc;

namespace PdfKnead.Core.Imaging;

/// <summary>
/// A JPEG file outside a PDF — a picture to insert, a page from a scanner, the glyph image of a colour font — in sRGB, through the program's
/// own decoder, which reads the JPEG streams of a PDF too (<see cref="JpegDecoder"/>):
/// <list type="bullet">
/// <item>three components are YCbCr unless an Adobe marker says RGB, four are CMYK or, where the Adobe marker says so, YCCK (ITU-T T.872,
/// 6.5.3; Adobe TN 5116, 18); four components behind an Adobe marker are complemented (ITU-T T.872, 6.5.3);</item>
/// <item>the colour profile of the file (APP2, ITU-T T.872, 6.5.2) decides the colours where its segments make one
/// (<see cref="JpegIccProfile.Whole"/>) for the components of the image; without one, grey and RGB are taken as sRGB, CMYK through the
/// bundled CMYK profile (<see cref="CmykProfile"/>), as DeviceCMYK in a PDF.</item>
/// </list>
/// The data is untrusted: the decoder keeps its limits, and an image is decoded smaller where it has more pixels than asked for
/// (docs/FEHLERGEDAECHTNIS.md, No. 1524).
/// </summary>
public static class JpegFile
{
    /// <summary>The most bytes of a profile taken from a file (4 MB, far above any profile of grey, RGB or CMYK).</summary>
    private const int MaxProfile = 4 << 20;

    /// <summary>Whether data begin as a JPEG: the start marker and the first byte of the next marker.</summary>
    /// <param name="data">The first bytes of a file.</param>
    public static bool IsJpeg(ReadOnlySpan<byte> data) => data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF;

    /// <summary>
    /// The size of the image: from the frame header, the number of lines from a DNL segment where there is one (ITU-T T.81, B.2.5).
    /// </summary>
    /// <param name="data">The file.</param>
    /// <returns>Width and height, or null without a frame header.</returns>
    public static (int Width, int Height)? Size(byte[] data) => JpegDecoder.ReadFrame(data) is { } frame ? (frame.Width, frame.Height) : null;

    /// <summary>Decodes a JPEG file to opaque sRGB pixels.</summary>
    /// <param name="data">The file.</param>
    /// <param name="maxPixels">The most pixels: a larger image is decoded smaller by 2, 4 or 8.</param>
    /// <returns>The image (<see cref="RgbaImage.Damaged"/> where its data were damaged or cut off — the rest grey), or null if it cannot be
    /// decoded (no JPEG, a process or a number of components the decoder does not read, beyond its limits).</returns>
    public static RgbaImage? Decode(byte[] data, long maxPixels = long.MaxValue)
    {
        if (Srgb(data, new JpegOptions(MaxPixels: maxPixels)) is not { } jpeg) return null;
        var image = RgbaImage.Blank(jpeg.Width, jpeg.Height);
        image.Damaged = jpeg.Damaged;
        var pixels = image.Pixels;
        var samples = jpeg.Samples;
        var n = jpeg.Channels;
        for (int i = 0, s = 0, d = 0; i < jpeg.Width * jpeg.Height; i++, s += n, d += 4)
        {
            pixels[d] = samples[s];
            pixels[d + 1] = samples[n == 3 ? s + 1 : s];
            pixels[d + 2] = samples[n == 3 ? s + 2 : s];
            pixels[d + 3] = 255;
        }
        return image;
    }

    /// <summary>
    /// Decodes a JPEG file to sRGB samples: one channel for grey, three for RGB and for CMYK, which is converted.
    /// </summary>
    /// <param name="data">The file.</param>
    /// <param name="options">The options of the decoder (/ColorTransform and /Height do not apply outside a PDF).</param>
    /// <returns>The image, or null if it cannot be decoded (no JPEG, two components, a process the decoder does not read, beyond its
    /// limits).</returns>
    internal static JpegImage? Srgb(byte[] data, JpegOptions options)
    {
        JpegImage jpeg;
        try
        {
            jpeg = JpegDecoder.Decode(data, options with { ColorTransform = null, PdfHeight = 0 });
        }
        catch (PdfException)
        {
            return null;
        }
        if (jpeg.Channels is not (1 or 3 or 4)) return null;
        var transform = Profile(data, jpeg.Channels);
        if (jpeg.Channels == 4)
        {
            if (JpegHeader.AdobeTransform(data) is not null)
                foreach (ref var b in jpeg.Samples.AsSpan()) b = (byte)~b;
            return Converted(jpeg, transform ?? CmykProfile.Default);
        }
        return transform is null ? jpeg : Converted(jpeg, transform);
    }

    /// <summary>The colour profile of the file as a transform to sRGB, or null without one that fits <paramref name="channels"/>.</summary>
    private static IccTransform? Profile(byte[] data, int channels)
    {
        var start = JpegDecoder.Start(data);
        if (start < 0) return null;
        var parts = new List<(int Start, int End, int Number, int Count)>();
        var frame = false;
        for (var at = JpegDecoder.NextSegment(data, start + 2, false); at >= 0; at = JpegDecoder.NextSegment(data, at, frame))
        {
            var marker = data[at + 1];
            var length = data[at + 2] << 8 | data[at + 3];
            if (marker == 0xDA || length < 2 || at + 2 + length > data.Length) break;
            frame |= JpegDecoder.IsFrame(marker);
            if (marker == 0xE2 && JpegIccProfile.IsPart(data.AsSpan(at + 4, length - 2)))
                parts.Add((at, at + 2 + length, data[at + 16], data[at + 17]));
            at += 2 + length;
        }
        if (JpegIccProfile.Whole(data, parts, MaxProfile) is not { } bytes || IccProfile.Parse(bytes) is not { } profile) return null;
        var transform = new IccTransform(profile);
        return transform.Channels == channels ? transform : null;
    }

    /// <summary>The samples through the transform: grey stays one channel (the lightness of the sRGB colour), the others become RGB.</summary>
    private static JpegImage Converted(JpegImage jpeg, IccTransform transform)
    {
        int width = jpeg.Width, height = jpeg.Height, n = jpeg.Channels;
        if (n == 1)
        {
            // 256 values through the profile, then a table
            Span<byte> table = stackalloc byte[256];
            Span<float> rgb = stackalloc float[3];
            for (var v = 0; v < 256; v++)
            {
                transform.ToSrgb([v / 255f], rgb);
                table[v] = (byte)Math.Clamp(MathF.Round(rgb[1] * 255), 0, 255);
            }
            var grey = new byte[jpeg.Samples.Length];
            for (var i = 0; i < grey.Length; i++) grey[i] = table[jpeg.Samples[i]];
            return Copy(jpeg, 1, grey);
        }
        var result = new byte[(long)width * height * 3];
        var rgba = new byte[width * 4];
        for (var y = 0; y < height; y++)
        {
            transform.Row8(jpeg.Samples.AsSpan(y * width * n, width * n), width, rgba);
            for (int x = 0, d = y * width * 3; x < width; x++, d += 3)
            {
                result[d] = rgba[x * 4];
                result[d + 1] = rgba[x * 4 + 1];
                result[d + 2] = rgba[x * 4 + 2];
            }
        }
        return Copy(jpeg, 3, result);
    }

    private static JpegImage Copy(JpegImage jpeg, int channels, byte[] samples) => new()
    {
        Width = jpeg.Width, Height = jpeg.Height, Channels = channels, Samples = samples, Damaged = jpeg.Damaged, Scale = jpeg.Scale,
    };
}
