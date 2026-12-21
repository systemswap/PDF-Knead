using PdfKnead.Core.Imaging;

namespace PdfKnead.Core.Fonts;

/// <summary>One source of colour glyph images in a font (one bitmap table); <see cref="ColorGlyphs"/> picks and caches.</summary>
internal interface IGlyphImages
{
    /// <summary>Pixels per em of the images that <see cref="Load"/> returns.</summary>
    int PixelsPerEm { get; }

    /// <summary>Decodes the image of a glyph.</summary>
    /// <param name="glyph">Glyph index, already checked against the glyph count of the font.</param>
    /// <returns>Position of the lower left corner relative to the glyph origin in px (y upwards) and the image; null if the glyph has none.</returns>
    (int X, int Y, RgbaImage Image)? Load(int glyph);

    /// <summary>
    /// Whether an image that <see cref="Load"/> met so far carried a critical chunk the PNG decoder does not know (ISO/IEC 15948, 5.4): that glyph
    /// has no image and shows its outline.
    /// </summary>
    bool UnknownCriticalChunk { get; }
}
