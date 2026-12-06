using System.Globalization;

namespace PdfKnead.Core.Pdf;

/// <summary>
/// A version of the PDF format as a file states it in its header or in the catalogue's /Version, or as a file is to be written: two
/// integers, major and minor (ISO 32000-2, 7.5.2; Annex I.2; 7.12.5 for BaseVersion). The text is kept as it was read — a damaged file may
/// state something that is no version —, and every comparison goes through this type, never through the text.
/// </summary>
/// <remarks>
/// Order: two versions of the form „M.m“ are compared as pairs of integers, so „1.10“ comes after „1.9“. A text that is no such version is
/// compared as a number where both sides are numbers, else ordinally — the order a damaged /Version has always had here, kept so that
/// reading such a file does not change. Equality follows the order.
/// </remarks>
public readonly struct PdfVersion : IComparable<PdfVersion>, IEquatable<PdfVersion>
{
    private readonly string? _text;
    private readonly int _major, _minor;
    private readonly bool _isVersion;

    /// <summary>PDF 1.0.</summary>
    public static readonly PdfVersion V10 = new("1.0");
    /// <summary>PDF 1.1.</summary>
    public static readonly PdfVersion V11 = new("1.1");
    /// <summary>PDF 1.2.</summary>
    public static readonly PdfVersion V12 = new("1.2");
    /// <summary>PDF 1.3.</summary>
    public static readonly PdfVersion V13 = new("1.3");
    /// <summary>PDF 1.4.</summary>
    public static readonly PdfVersion V14 = new("1.4");
    /// <summary>PDF 1.5.</summary>
    public static readonly PdfVersion V15 = new("1.5");
    /// <summary>PDF 1.6.</summary>
    public static readonly PdfVersion V16 = new("1.6");
    /// <summary>PDF 1.7 (ISO 32000-1).</summary>
    public static readonly PdfVersion V17 = new("1.7");
    /// <summary>PDF 2.0 (ISO 32000-2).</summary>
    public static readonly PdfVersion V20 = new("2.0");

    /// <summary>Creates the version a text states.</summary>
    /// <param name="text">The text, such as „1.7“; kept as it is, also where it is no version.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public PdfVersion(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _text = text;
        var dot = text.IndexOf('.');
        _isVersion = dot > 0 && int.TryParse(text.AsSpan(0, dot), NumberStyles.None, CultureInfo.InvariantCulture, out _major) &&
                     int.TryParse(text.AsSpan(dot + 1), NumberStyles.None, CultureInfo.InvariantCulture, out _minor);
        if (!_isVersion) (_major, _minor) = (0, 0);
    }

    /// <summary>The text as the file states it or as it is written into a header („1.7“).</summary>
    public string Text => _text ?? "";

    /// <summary>Whether the text is a version of the form „M.m“ (digits only on both sides of one full stop).</summary>
    public bool IsVersion => _isVersion;

    /// <summary>
    /// Whether the text is a number at all („1.7“, also „1.70“ or „2“) — what counts when the newest of several files is sought: a
    /// /Version that is no number raises nothing.
    /// </summary>
    public bool IsNumber => double.TryParse(Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _);

    /// <summary>The major part; 0 where <see cref="IsVersion"/> is false.</summary>
    public int Major => _major;

    /// <summary>The minor part; 0 where <see cref="IsVersion"/> is false.</summary>
    public int Minor => _minor;

    /// <summary>Reads a version of the form „M.m“.</summary>
    /// <param name="text">The text.</param>
    /// <param name="version">The version; the text kept as it is where the result is false.</param>
    /// <returns>Whether the text is such a version.</returns>
    public static bool TryParse(string? text, out PdfVersion version)
    {
        version = new PdfVersion(text ?? "");
        return version._isVersion;
    }

    /// <summary>The later of two versions; the first where both are equal.</summary>
    /// <param name="a">The first version.</param>
    /// <param name="b">The second version.</param>
    /// <returns>The later one.</returns>
    public static PdfVersion Max(PdfVersion a, PdfVersion b) => b > a ? b : a;

    /// <inheritdoc/>
    public int CompareTo(PdfVersion other)
    {
        if (_isVersion && other._isVersion) return (_major, _minor).CompareTo((other._major, other._minor));
        return double.TryParse(Text, CultureInfo.InvariantCulture, out var p) && double.TryParse(other.Text, CultureInfo.InvariantCulture, out var q)
            ? p.CompareTo(q)
            : string.CompareOrdinal(Text, other.Text);
    }

    /// <inheritdoc/>
    public bool Equals(PdfVersion other) => CompareTo(other) == 0;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is PdfVersion other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() =>
        double.TryParse(Text, CultureInfo.InvariantCulture, out var number) ? number.GetHashCode() : string.GetHashCode(Text, StringComparison.Ordinal);

    /// <summary>The text of the version, as it stands in a header.</summary>
    public override string ToString() => Text;

    /// <summary>Reads the version a text states, so that a version can be given as „1.7“ where one is expected.</summary>
    /// <param name="text">The text.</param>
    public static implicit operator PdfVersion(string text) => new(text);

    /// <summary>Whether two versions are the same.</summary>
    public static bool operator ==(PdfVersion a, PdfVersion b) => a.Equals(b);
    /// <summary>Whether two versions differ.</summary>
    public static bool operator !=(PdfVersion a, PdfVersion b) => !a.Equals(b);
    /// <summary>Whether the first version is earlier.</summary>
    public static bool operator <(PdfVersion a, PdfVersion b) => a.CompareTo(b) < 0;
    /// <summary>Whether the first version is later.</summary>
    public static bool operator >(PdfVersion a, PdfVersion b) => a.CompareTo(b) > 0;
    /// <summary>Whether the first version is earlier or the same.</summary>
    public static bool operator <=(PdfVersion a, PdfVersion b) => a.CompareTo(b) <= 0;
    /// <summary>Whether the first version is later or the same.</summary>
    public static bool operator >=(PdfVersion a, PdfVersion b) => a.CompareTo(b) >= 0;
}
