using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Core.Pdf.Document;

/// <summary>
/// The flags of an annotation (/F; ISO 32000-2, 12.5.3), each bit under its name. Read and written through <see cref="AnnotationFlagSet"/>
/// only: a number at the place of use says nothing, and the same question — shown on screen, printed — was asked with its own mask at a
/// dozen places.
/// </summary>
[Flags]
public enum AnnotationFlags : long
{
    /// <summary>No flag set.</summary>
    None = 0,

    /// <summary>Not shown where there is no handler for the annotation's type.</summary>
    Invisible = 1,

    /// <summary>Neither shown nor printed, no interaction.</summary>
    Hidden = 2,

    /// <summary>Printed.</summary>
    Print = 4,

    /// <summary>The appearance does not scale with the page.</summary>
    NoZoom = 8,

    /// <summary>The appearance does not turn with the page.</summary>
    NoRotate = 16,

    /// <summary>Not shown on screen, no interaction; printed if <see cref="Print"/> is set.</summary>
    NoView = 32,

    /// <summary>No interaction with the user.</summary>
    ReadOnly = 64,

    /// <summary>Not to be deleted or moved; its contents may change.</summary>
    Locked = 128,

    /// <summary><see cref="NoView"/> is inverted for certain events.</summary>
    ToggleNoView = 256,

    /// <summary>Its contents are not to be changed.</summary>
    LockedContents = 512,
}

/// <summary>Reading and writing the flags of an annotation (<see cref="AnnotationFlags"/>), and the questions asked of them.</summary>
public static class AnnotationFlagSet
{
    /// <summary>The flags an annotation gives; null if it has no /F (PDF/A asks for the entry itself).</summary>
    /// <param name="annot">The annotation dictionary.</param>
    public static AnnotationFlags? Given(PdfDictionary annot) => annot.GetInteger(PdfName.F) is { } flags ? (AnnotationFlags)flags : null;

    /// <summary>The flags of an annotation; none if it has no /F (the default, ISO 32000-2, 12.5.2).</summary>
    /// <param name="annot">The annotation dictionary.</param>
    public static AnnotationFlags Of(PdfDictionary annot) => Given(annot) ?? AnnotationFlags.None;

    /// <summary>Whether one of the given flags is set.</summary>
    public static bool Any(this AnnotationFlags flags, AnnotationFlags of) => (flags & of) != 0;

    /// <summary>Not shown on screen: Hidden or NoView.</summary>
    public static bool HiddenOnScreen(this AnnotationFlags flags) => flags.Any(AnnotationFlags.Hidden | AnnotationFlags.NoView);

    /// <summary>Printed: Print set and Hidden not — an annotation with NoView and Print is printed.</summary>
    public static bool Printed(this AnnotationFlags flags) => (flags & (AnnotationFlags.Hidden | AnnotationFlags.Print)) == AnnotationFlags.Print;

    /// <summary>The flags as the value of /F.</summary>
    public static PdfInteger ToPdf(this AnnotationFlags flags) => PdfInteger.Of((long)flags);
}
