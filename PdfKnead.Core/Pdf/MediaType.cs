namespace PdfKnead.Core.Pdf;

/// <summary>
/// Media types as PDF uses them for the kind of an embedded file: the value of /Subtype of an embedded file stream is a media type name
/// of RFC 2046 (ISO 32000-2, 7.11.4.1, Table 44; ISO 19005-3, 6.8). One place reads such a value and names the kind of data that
/// states none, for every writer and check that needs it.
/// </summary>
public static class MediaType
{
    /// <summary>Data of an unknown kind (RFC 2046, 4.5.1).</summary>
    public const string Unknown = "application/octet-stream";

    /// <summary>A PDF file (RFC 8118).</summary>
    public const string Pdf = "application/pdf";

    /// <summary>An XML document, as marked-up text a subtype of text (RFC 2046, 4.1).</summary>
    public const string Xml = "text/xml";

    /// <summary>
    /// The type and subtype of a media type, in lower case and without its parameters: a media type is a type, „/“ and a subtype,
    /// both tokens of US-ASCII characters and compared without regard to case, and parameters may follow behind „;“ (RFC 2045, 5.1;
    /// RFC 2046, 1). A reader ignores parameters whose names it does not know, and PDF-Knead knows none.
    /// </summary>
    /// <param name="value">The value as stated, such as „text/xml; charset=UTF-8“.</param>
    /// <returns>Type and subtype, such as „text/xml“; null where the value is no media type.</returns>
    public static string? TypeAndSubtype(string value)
    {
        var end = value.IndexOf(';');
        var name = (end < 0 ? value : value[..end]).Trim(' ', '\t');
        var slash = name.IndexOf('/');
        if (slash <= 0 || slash == name.Length - 1) return null;
        for (var i = 0; i < name.Length; i++)
            if (i != slash && !IsTokenCharacter(name[i])) return null;
        return name.ToLowerInvariant();
    }

    /// <summary>Whether a value states a media type — with parameters or without (<see cref="TypeAndSubtype"/>).</summary>
    /// <param name="value">The value as stated.</param>
    /// <returns>True where a type and a subtype can be read from it.</returns>
    public static bool IsMediaType(string value) => TypeAndSubtype(value) is not null;

    /// <summary>
    /// The value to write as /Subtype of an embedded file: the stated one where it is a media type — unchanged without parameters, cut
    /// to type and subtype with them, as /Subtype is a name and names the kind only —, otherwise what the data shows
    /// (<see cref="OfContent"/>).
    /// </summary>
    /// <param name="stated">The value of /Subtype as read; null where the file has none.</param>
    /// <param name="data">The decoded data of the file.</param>
    /// <returns>The media type to write.</returns>
    public static string ForEmbeddedFile(string? stated, ReadOnlySpan<byte> data)
    {
        if (stated is null || TypeAndSubtype(stated) is not { } named) return OfContent(data);
        return stated.Contains(';') ? named : stated;
    }

    /// <summary>
    /// The kind data shows by itself, as far as PDF-Knead names one: an XML document that says so at its start, a PDF file as the
    /// reader takes one, anything else as unknown data. No more is read into the content — a guess would state a kind the file never
    /// claimed.
    /// </summary>
    /// <param name="data">The data.</param>
    /// <returns><see cref="Xml"/>, <see cref="Pdf"/> or <see cref="Unknown"/>.</returns>
    public static string OfContent(ReadOnlySpan<byte> data) => IsXml(data) ? Xml : PdfHeader.IsPdf(data) ? Pdf : Unknown;

    /// <summary>
    /// Whether data begins with an XML declaration, in one of the encodings an XML processor tells by the first bytes: UTF-8 and UTF-16,
    /// with a byte order mark or without (XML 1.0, 2.8 and its appendix on the autodetection of character encodings). A document without a declaration is not taken for XML.
    /// </summary>
    /// <param name="data">The data.</param>
    /// <returns>True for „&lt;?xml“ followed by white space at the start, behind a byte order mark if there is one.</returns>
    public static bool IsXml(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) return Declared(data[3..], 1, 0);
        if (data.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return Declared(data[2..], 2, 1);
        if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Declared(data[2..], 2, 0);
        return Declared(data, 1, 0) || Declared(data, 2, 1) || Declared(data, 2, 0);
    }

    /// <summary>Whether text of <paramref name="width"/> bytes a character, the low byte at <paramref name="low"/>, begins with the declaration.</summary>
    private static bool Declared(ReadOnlySpan<byte> data, int width, int low)
    {
        const string Start = "<?xml";
        if (data.Length < (Start.Length + 1) * width) return false;
        for (var i = 0; i <= Start.Length; i++)
        {
            var unit = data.Slice(i * width, width);
            if (width == 2 && unit[1 - low] != 0) return false;
            var c = (char)unit[low];
            if (i < Start.Length ? c != Start[i] : c is not (' ' or '\t' or '\r' or '\n')) return false;
        }
        return true;
    }

    /// <summary>A character of a token: US-ASCII without space, control characters and the separators (RFC 2045, 5.1).</summary>
    private static bool IsTokenCharacter(char c) => c is > ' ' and < (char)127 && "()<>@,;:\\\"/[]?=".IndexOf(c) < 0;
}
