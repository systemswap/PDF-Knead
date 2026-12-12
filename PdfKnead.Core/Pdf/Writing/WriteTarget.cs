using PdfKnead.Core.Pdf.Document;

namespace PdfKnead.Core.Pdf.Writing;

/// <summary>
/// What a file is written as: the version of the format and the profile it is to meet. Every rule that shapes an object because of what
/// is written asks this one value.
/// </summary>
/// <remarks>
/// The profile is the PDF/A conformance, the only profile the writer converts to. The two options of a caller
/// (<see cref="PdfSaveOptions.Version"/>, <see cref="PdfSaveOptions.PdfA"/>) make the target of a file written anew; an incremental update
/// has the target of the file it is appended to (<see cref="OfFile"/>).
/// </remarks>
/// <param name="Version">The version written.</param>
/// <param name="Profile">The PDF/A conformance converted to; <see cref="PdfAConformance.None"/> without.</param>
internal readonly record struct WriteTarget(PdfVersion Version, PdfAConformance Profile = PdfAConformance.None)
{
    /// <summary>Whether the file is converted to PDF/A: its version is fixed by the part, nothing raises it.</summary>
    public bool IsPdfA => Profile != PdfAConformance.None;

    /// <summary>Whether the version written has a feature (<see cref="PdfFeatures.Has"/>).</summary>
    /// <param name="feature">The feature.</param>
    /// <returns>True if the version has it.</returns>
    public bool Has(PdfFeature feature) => PdfFeatures.Has(feature, Version);

    /// <summary>Whether the version written has deprecated a feature or has it no longer (<see cref="PdfFeatures.Outdated"/>).</summary>
    /// <param name="feature">The feature.</param>
    /// <returns>True if the version has left it behind.</returns>
    public bool Outdated(PdfFeature feature) => PdfFeatures.Outdated(feature, Version);

    /// <summary>The same target in another version.</summary>
    /// <param name="version">The version.</param>
    /// <returns>The target with that version and the same profile.</returns>
    public WriteTarget In(PdfVersion version) => this with { Version = version };

    /// <summary>
    /// The target of an incremental update: the version of the file appended to (the header's, or the catalogue's /Version where it is
    /// later), and no profile — an update converts nothing.
    /// </summary>
    /// <param name="doc">The file appended to.</param>
    /// <returns>Its target.</returns>
    public static WriteTarget OfFile(PdfDocument doc) => new(doc.Version);
}
