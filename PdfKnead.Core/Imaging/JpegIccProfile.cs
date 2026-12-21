namespace PdfKnead.Core.Imaging;

/// <summary>
/// The ICC profile of a JPEG in APP2 segments „ICC_PROFILE“ (ITU-T T.872, 6.5.2; ICC.1, B.4): each segment carries a zero byte, its sequence
/// number from 1 and the number of segments, the profile is their data in the order of the numbers. The image information, Clean up and the
/// export take the same segments as one profile (docs/FEHLERGEDAECHTNIS.md, No. 1523).
/// </summary>
internal static class JpegIccProfile
{
    /// <summary>The bytes of an APP2 segment before its part of the profile: marker, length, „ICC_PROFILE\0“, number and count.</summary>
    internal const int SegmentHead = 2 + 2 + 14;

    /// <summary>The most profile bytes an APP2 segment carries: a length field of 65,535 less itself, „ICC_PROFILE\0“, number and count.</summary>
    private const int Chunk = 0xFFFF - 2 - 14;

    /// <summary>Whether the data of an APP2 segment (behind its length field) are a part of a profile.</summary>
    /// <param name="body">The data of the segment.</param>
    internal static bool IsPart(ReadOnlySpan<byte> body) => body.Length >= 14 && body.StartsWith("ICC_PROFILE\0"u8);

    /// <summary>
    /// The profile of the segments, or null where they make none: a number twice or missing, a count that differs from the number of segments
    /// (ITU-T T.872, 6.5.2), more bytes than <paramref name="maxBytes"/>, or bytes that are no profile (shorter than its header of 128 bytes and
    /// tag count, or without the signature „acsp“, ICC.1, 7.2.9).
    /// </summary>
    /// <param name="data">The JPEG.</param>
    /// <param name="parts">The segments: where each starts (its marker) and ends, its sequence number and count.</param>
    /// <param name="maxBytes">The most bytes the profile may have.</param>
    /// <returns>The profile, or null.</returns>
    internal static byte[]? Whole(ReadOnlySpan<byte> data, IReadOnlyList<(int Start, int End, int Number, int Count)> parts, long maxBytes)
    {
        if (parts.Count == 0 || parts.Any(p => p.Count != parts.Count)
            || !parts.Select(p => p.Number).Order().SequenceEqual(Enumerable.Range(1, parts.Count)))
            return null;
        var length = parts.Sum(p => (long)p.End - p.Start - SegmentHead);
        if (length < 132 || length > maxBytes) return null;
        var whole = new byte[length];
        var at = 0;
        foreach (var (start, end, _, _) in parts.OrderBy(p => p.Number))
        {
            data[(start + SegmentHead)..end].CopyTo(whole.AsSpan(at));
            at += end - start - SegmentHead;
        }
        return whole.AsSpan(36, 4).SequenceEqual("acsp"u8) ? whole : null;
    }

    /// <summary>
    /// The profile as APP2 segments (ITU-T T.872, 6.5.2): „ICC_PROFILE“, a zero byte, the sequence number from 1 and the number of segments,
    /// then up to 65,519 bytes of the profile each; none for an empty profile or one past 255 segments.
    /// </summary>
    /// <param name="profile">The profile.</param>
    /// <returns>The segments with their markers.</returns>
    internal static List<byte[]> Segments(ReadOnlySpan<byte> profile)
    {
        var count = (profile.Length + Chunk - 1) / Chunk;
        var segments = new List<byte[]>();
        if (count is < 1 or > 255) return segments;
        for (var i = 0; i < count; i++)
        {
            var part = profile.Slice(i * Chunk, Math.Min(Chunk, profile.Length - i * Chunk));
            var length = 2 + 14 + part.Length;
            segments.Add([0xFF, 0xE2, (byte)(length >> 8), (byte)length, .. "ICC_PROFILE\0"u8, (byte)(i + 1), (byte)count, .. part]);
        }
        return segments;
    }
}
