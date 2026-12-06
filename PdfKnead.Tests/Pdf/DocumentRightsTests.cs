using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Editing;
using PdfKnead.Core.Pdf.Security;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// <see cref="DocumentRights"/>: the one place that reads the permissions of an encrypted file (ISO 32000-2, 7.6.4.2, Table 22) — what
/// counts as everything, which bits each question asks for, and that bits 9 to 12 count from revision 3 only.
/// </summary>
public sealed class DocumentRightsTests
{
    private const PdfPermissions None = PdfPermissions.None;

    /// <summary>A one-page file of revision 3 (RC4, 128 bits) that opens without a password and grants <paramref name="permissions"/>.</summary>
    private static PdfDocument Revision3(PdfPermissions permissions) =>
        PdfDocument.Open(TestPdf.Simple(1).Build(cipher: PdfCipher.Rc4, user: "", permissions: permissions));

    /// <summary>A one-page file of revision 2 whose /P has exactly the bits <paramref name="permissions"/> of bits 3 to 12.</summary>
    private static PdfDocument Revision2(PdfPermissions permissions) =>
        PdfDocument.Open(EncryptionNormTests.Revision2File(unchecked((int)0xFFFFF0C0) | (int)permissions));

    [Fact]
    public void WithoutEncryption_Everything()
    {
        using var doc = PdfDocument.Open(TestPdf.Simple(1).Build());
        var rights = DocumentRights.Of(doc);
        Assert.True(rights.All);
        Assert.True(rights is { ModifyContent: true, Annotate: true, FillForms: true, DesignForms: true, Redact: true, EditPages: true, Copy: true, Print: true });
        Assert.False(rights.PrintLowResolutionOnly);
        Assert.Equal(PdfPermissions.All, DocumentRights.FileBits(doc));
    }

    /// <summary>The value without a document grants nothing: a right is never assumed.</summary>
    [Fact]
    public void Default_GrantsNothing()
    {
        var rights = default(DocumentRights);
        Assert.False(rights.All || rights.ModifyContent || rights.Annotate || rights.FillForms || rights.DesignForms || rights.Redact
                     || rights.EditPages || rights.Copy || rights.Print);
    }

    [Fact]
    public void OwnerPassword_Everything_TheBitsOfTheFileStay()
    {
        var file = TestPdf.Simple(1).Build(cipher: PdfCipher.Rc4, user: "", owner: "besitzer", permissions: PdfPermissions.Print);
        using var doc = PdfDocument.Open(file, "besitzer");
        Assert.True(doc.Security!.IsOwner);
        Assert.True(DocumentRights.Of(doc).All);
        Assert.False(DocumentRights.Of(doc).PrintLowResolutionOnly);
        Assert.False(DocumentRights.FileBits(doc).HasFlag(PdfPermissions.Copy));
    }

    [Fact]
    public void RestrictionsLifted_Everything()
    {
        using var doc = Revision3(None);
        Assert.False(DocumentRights.Of(doc).All);
        Assert.True(DocumentRights.Of(doc, lifted: true).All);
        Assert.True(DocumentRights.Of(doc, lifted: true).Copy);
    }

    [Fact]
    public void EveryBitGranted_Everything()
    {
        using var doc = Revision3(PdfPermissions.All);
        Assert.False(doc.Security!.IsOwner);
        Assert.True(DocumentRights.Of(doc).All);
    }

    /// <summary>Each question by its bits, revision 3: the bit alone, and what it does not give.</summary>
    [Theory]
    [InlineData(PdfPermissions.Modify, "ModifyContent EditPages")]
    [InlineData(PdfPermissions.Annotate, "Annotate FillForms")]
    [InlineData(PdfPermissions.FillForms, "FillForms")]
    [InlineData(PdfPermissions.Assemble, "EditPages")]
    [InlineData(PdfPermissions.Copy, "Copy")]
    [InlineData(PdfPermissions.Print, "Print PrintLowResolutionOnly")]
    [InlineData(PdfPermissions.Print | PdfPermissions.PrintHighQuality, "Print")]
    [InlineData(PdfPermissions.Modify | PdfPermissions.Annotate, "ModifyContent Annotate FillForms DesignForms Redact EditPages")]
    [InlineData(PdfPermissions.None, "")]
    public void Revision3_EachQuestionByItsBits(PdfPermissions permissions, string granted)
    {
        using var doc = Revision3(permissions);
        Assert.Equal(3, doc.Security!.Revision);
        var expected = granted.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        // without bit 12, printing is limited — whether or not it is allowed
        if (!permissions.HasFlag(PdfPermissions.PrintHighQuality)) expected.Add("PrintLowResolutionOnly");
        Assert.Equal(expected.Order(), Granted(DocumentRights.Of(doc)).Order());
    }

    /// <summary>
    /// Revision 2 does not know bits 9 to 12: set, they give nothing; cleared, they take nothing — forms are filled by bit 6, pages
    /// assembled by bit 4, and printing is never limited to a low resolution.
    /// </summary>
    [Theory]
    [InlineData(PdfPermissions.FillForms | PdfPermissions.Assemble | PdfPermissions.PrintHighQuality, "")]
    [InlineData(PdfPermissions.Annotate, "Annotate FillForms")]
    [InlineData(PdfPermissions.Modify, "ModifyContent EditPages")]
    [InlineData(PdfPermissions.Print, "Print")]
    [InlineData(PdfPermissions.Copy | PdfPermissions.FillForms, "Copy")]
    public void Revision2_BitsNineToTwelveDoNotCount(PdfPermissions permissions, string granted)
    {
        using var doc = Revision2(permissions);
        Assert.Equal(2, doc.Security!.Revision);
        Assert.Equal(granted.Split(' ', StringSplitOptions.RemoveEmptyEntries).Order(), Granted(DocumentRights.Of(doc)).Order());
    }

    private static List<string> Granted(DocumentRights rights)
    {
        Assert.False(rights.All);
        var names = new List<string>();
        if (rights.ModifyContent) names.Add(nameof(rights.ModifyContent));
        if (rights.Annotate) names.Add(nameof(rights.Annotate));
        if (rights.FillForms) names.Add(nameof(rights.FillForms));
        if (rights.DesignForms) names.Add(nameof(rights.DesignForms));
        if (rights.Redact) names.Add(nameof(rights.Redact));
        if (rights.EditPages) names.Add(nameof(rights.EditPages));
        if (rights.Copy) names.Add(nameof(rights.Copy));
        if (rights.Print) names.Add(nameof(rights.Print));
        if (rights.PrintLowResolutionOnly) names.Add(nameof(rights.PrintLowResolutionOnly));
        return names;
    }

    // ------------------------------------------------------------ The notes on merging read the same rule

    private static List<string> Notes(PdfDocument source) =>
        MergeNotes.For(source, openedWithPassword: false, [source.Pages[0]], keepBookmarks: true, new HashSet<string>());

    /// <summary>
    /// A file that lets annotate lets fill in forms as well (bit 6), though bit 9 is clear: merging loses no such restriction
    /// (docs/FEHLERGEDAECHTNIS.md, No. 1332). Before, the note read bit 9 alone and named a restriction the file does not have.
    /// </summary>
    [Fact]
    public void MergeNotes_AnnotatingAllowed_NoNoteOnFillingForms()
    {
        using var doc = Revision3(PdfPermissions.Annotate | PdfPermissions.Print | PdfPermissions.PrintHighQuality);
        var notes = Notes(doc);
        Assert.DoesNotContain(Tr.T("Formulare ausfüllen gesperrt → gilt nicht mehr"), notes);
        Assert.DoesNotContain(Tr.T("Kommentieren gesperrt → gilt nicht mehr"), notes);
        Assert.Contains(Tr.T("Kopieren gesperrt → gilt nicht mehr"), notes);
    }

    /// <summary>
    /// Revision 2: bit 12 cleared limits no printing, and bit 9 set fills no forms without bit 6 (docs/FEHLERGEDAECHTNIS.md, No. 1332).
    /// Before, the notes read both bits whatever the revision.
    /// </summary>
    [Fact]
    public void MergeNotes_Revision2_BitsNineToTwelveDoNotCount()
    {
        using var doc = Revision2(PdfPermissions.Print | PdfPermissions.Copy | PdfPermissions.Modify | PdfPermissions.FillForms);
        var notes = Notes(doc);
        Assert.DoesNotContain(Tr.T("Drucken nur in niedriger Auflösung → gilt nicht mehr"), notes);
        Assert.DoesNotContain(Tr.T("Drucken gesperrt → gilt nicht mehr"), notes);
        Assert.Contains(Tr.T("Kommentieren gesperrt → gilt nicht mehr"), notes);
        Assert.Contains(Tr.T("Formulare ausfüllen gesperrt → gilt nicht mehr"), notes);
    }

    /// <summary>Revision 3 without bit 12: the limit on the resolution is named, as before.</summary>
    [Fact]
    public void MergeNotes_Revision3_LowResolutionIsNamed()
    {
        using var doc = Revision3(PdfPermissions.Print | PdfPermissions.Annotate);
        Assert.Contains(Tr.T("Drucken nur in niedriger Auflösung → gilt nicht mehr"), Notes(doc));
    }
}
