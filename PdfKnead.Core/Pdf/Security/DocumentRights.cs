using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Core.Pdf.Security;

/// <summary>
/// What a file lets the one who opened it do: the permissions of its encryption (ISO 32000-2, 7.6.4.2, Table 22; opened with a
/// certificate: ISO 32000-2, 7.6.5.2, Table 24), read by one rule.
/// </summary>
/// <remarks>
/// Everything is allowed without encryption, with the owner password (for a recipient: full access), where the file grants every
/// permission, and once the restrictions have been lifted in the open document. Otherwise each question asks for the bits of what the
/// action writes into the file or takes out of it. Bits 9 to 12 count from revision 3 only: revision 2 does not know them, whatever the
/// file sets (docs/FEHLERGEDAECHTNIS.md, No. 1111). The questions stand here and nowhere else (docs/normabgleich/AUFBAU.md, B6):
/// before, the interface asked the bits command by command, signing read them a second way and the notes on merging a third
/// (docs/FEHLERGEDAECHTNIS.md, No. 1332). The value <c>default</c> grants nothing.
/// </remarks>
public readonly struct DocumentRights
{
    /// <summary>Bits 9 to 12 of /P, which revision 2 does not know.</summary>
    private const PdfPermissions FromRevision3 =
        PdfPermissions.FillForms | PdfPermissions.Accessibility | PdfPermissions.Assemble | PdfPermissions.PrintHighQuality;

    private readonly PdfPermissions _bits;
    private readonly int _revision;

    private DocumentRights(bool all, PdfPermissions bits, int revision)
    {
        All = all;
        _bits = bits;
        _revision = revision;
    }

    /// <summary>Every right: a file without encryption.</summary>
    public static DocumentRights Everything { get; } = new(true, PdfPermissions.All, 0);

    /// <summary>The rights of an open document.</summary>
    /// <param name="document">The document.</param>
    /// <param name="lifted">The restrictions have been lifted in the open document („Einschränkungen entfernen“): everything is allowed.</param>
    /// <returns>Its rights.</returns>
    public static DocumentRights Of(PdfDocument document, bool lifted = false) => Of(document.Security, lifted);

    /// <summary>The rights an encryption grants as it was opened.</summary>
    /// <param name="security">The security handler of the document; null: the file is not encrypted.</param>
    /// <param name="lifted">The restrictions have been lifted in the open document: everything is allowed.</param>
    /// <returns>The rights.</returns>
    public static DocumentRights Of(StandardSecurityHandler? security, bool lifted = false) =>
        security is null || lifted || security.IsOwner || (security.Permissions & PdfPermissions.All) == PdfPermissions.All
            ? Everything
            : new DocumentRights(false, security.Permissions & PdfPermissions.All, security.Revision);

    /// <summary>
    /// What the file grants one who opens it without the owner password — asked also of a file that is open with the owner password or
    /// whose restrictions have been lifted here, where <see cref="Of(PdfDocument, bool)"/> allows everything. For showing what a file
    /// allows: the effect of its bits by the one rule, not the bits themselves — a file that allows annotating lets its forms be filled
    /// in also where it clears bit 9, and revision 2 does not know bits 9 to 12, whatever the file sets (before, the list of the
    /// permissions showed each bit as allowed or locked; docs/FEHLERGEDAECHTNIS.md, No. 1342).
    /// </summary>
    /// <param name="document">The document.</param>
    /// <returns>The rights; every right for a file without encryption.</returns>
    public static DocumentRights OfFile(PdfDocument document) =>
        document.Security is not { } security ? Everything
        : FileBits(document) is var bits && bits == PdfPermissions.All ? Everything
        : new DocumentRights(false, bits, security.Revision);

    /// <summary>
    /// The permission bits the file itself sets (/P) — also when it is opened with the owner password, where everything is allowed.
    /// Encrypted for recipients there is no /P: the permissions of the recipient list that opened it count (ISO 32000-2, 7.6.5.2;
    /// docs/FEHLERGEDAECHTNIS.md, No. 1119). A value to edit bit by bit; what may be done is asked of <see cref="Of(PdfDocument, bool)"/>, what the
    /// file allows of <see cref="OfFile"/>.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <returns>The bits; all of them for a file without encryption or without /P.</returns>
    public static PdfPermissions FileBits(PdfDocument document) =>
        document.Security is { IsPublicKey: true } recipient ? recipient.Permissions & PdfPermissions.All
        : document.EncryptDictionary?.GetInteger(PdfName.Get("P")) is { } p ? (PdfPermissions)(int)p & PdfPermissions.All
        : PdfPermissions.All;

    /// <summary>Whether everything is allowed: no encryption, the owner password, every permission granted, or the restrictions lifted.</summary>
    public bool All { get; }

    /// <summary>Whether a bit of /P is granted; bits 9 to 12 only from revision 3.</summary>
    private bool Grants(PdfPermissions bit) => All || _bits.HasFlag(bit) && (_revision >= 3 || (bit & FromRevision3) == 0);

    /// <summary>
    /// Bit 4: changing the document other than by annotations, form fields and the page sequence — text and pictures of the page content,
    /// layers of the content, the scale of a page, signatures fixed in the page.
    /// </summary>
    public bool ModifyContent => Grants(PdfPermissions.Modify);

    /// <summary>Bit 6: adding and changing annotations.</summary>
    public bool Annotate => Grants(PdfPermissions.Annotate);

    /// <summary>Filling in form fields, signature fields included: bit 6, or from revision 3 bit 9 without it.</summary>
    public bool FillForms => Annotate || Grants(PdfPermissions.FillForms);

    /// <summary>Creating and changing form fields, signature fields included: bits 6 and 4 together (ISO 32000-2, Table 22, bit 6).</summary>
    public bool DesignForms => Annotate && ModifyContent;

    /// <summary>
    /// Redaction: the marks are saved as annotations (bit 6), and applying them removes page content (bit 4) — both are needed.
    /// </summary>
    public bool Redact => Annotate && ModifyContent;

    /// <summary>Inserting, rotating, deleting and reordering pages: bit 4, or from revision 3 bit 11 without it.</summary>
    public bool EditPages => ModifyContent || Grants(PdfPermissions.Assemble);

    /// <summary>
    /// Bit 5: copying text and graphics out of the document — also taking its pages into another document, where they fall under that
    /// document's permissions.
    /// </summary>
    public bool Copy => Grants(PdfPermissions.Copy);

    /// <summary>Bit 3: printing.</summary>
    public bool Print => Grants(PdfPermissions.Print);

    /// <summary>
    /// Printing is limited to a low resolution: from revision 3, bit 12 is clear (ISO 32000-2, Table 22). Says nothing about whether
    /// printing is allowed at all (<see cref="Print"/>).
    /// </summary>
    public bool PrintLowResolutionOnly => !All && _revision >= 3 && !_bits.HasFlag(PdfPermissions.PrintHighQuality);
}
