namespace PdfKnead.ViewModels;

/// <summary>The kinds of file „Bild speichern“ writes, by the extension of the proposed name.</summary>
public static class ImageFileTypes
{
    /// <summary>
    /// The media type the dialogue filters with. A bare JPEG 2000 codestream („.j2k“) goes by the private name the type database of the
    /// desktop knows it under: the dialogue and the desktop are the two systems that have agreed on it, and the name is written into no
    /// file (RFC 2046, 6; docs/normabgleich/auslegungen.md, AUS-18).
    /// </summary>
    /// <param name="extension">The extension without the full stop, in lower case.</param>
    /// <returns>The media type; that of PNG for an extension the dialogue does not know.</returns>
    public static string MediaType(string extension) => extension switch
    {
        "jpg" => "image/jpeg",
        "jp2" => "image/jp2",
        "jpf" => "image/jpx",
        "j2k" => "image/x-jp2-codestream",
        "tif" => "image/tiff",
        _ => "image/png",
    };
}
