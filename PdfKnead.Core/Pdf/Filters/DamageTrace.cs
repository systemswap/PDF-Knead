namespace PdfKnead.Core.Pdf.Filters;

/// <summary>
/// Counts, per thread, the damaged data the decoders read past: a stream that was only partly readable (<see
/// cref="StreamFilters.DecodeResult.Truncated"/>), a JPEG or JPEG 2000 image decoded past damage. A writer that has to write a part of a
/// copy anew from what it decoded (a PDF/A copy, a redaction, cutting away hidden parts of images, removing metadata from image data) takes
/// <see cref="Count"/> before and compares it after: the part then holds only what could be read, and the user is told
/// (<see cref="Writing.PdfSaveResult.DamagedDataRewritten"/>; docs/FEHLERGEDAECHTNIS.md, No. 1446).
/// </summary>
/// <remarks>
/// Per thread and not per document: the same document may be drawn on another thread while a copy is written, and what the display
/// decodes there must not count for the copy. Every decoder that reads past damage notes it here once per decode; the writer only
/// compares, so a damage noted twice counts once.
/// </remarks>
internal static class DamageTrace
{
    [ThreadStatic] private static long t_count;

    /// <summary>Notes that a decode on this thread read past damaged data.</summary>
    internal static void Note() => t_count++;

    /// <summary>How many damaged decodes this thread has noted so far; only differences of it mean anything.</summary>
    internal static long Count => t_count;

    /// <summary>
    /// Takes back what was noted since <paramref name="mark"/> (a <see cref="Count"/> taken just before): the data decoded since then are
    /// written nowhere — cleaning up leaves a damaged image whole (docs/FEHLERGEDAECHTNIS.md, No. 1509).
    /// </summary>
    /// <param name="mark">The count taken before the decodes to take back.</param>
    internal static void Forget(long mark) => t_count = Math.Min(t_count, mark);
}
