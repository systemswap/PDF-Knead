namespace PdfKnead.Core.Pdf;

/// <summary>
/// A fact of the file format that hangs on the version of PDF: something a version brought, deprecated or took away, or a rule that
/// holds from a version on. One member per fact, not per place in the code — places that ask the same thing share it. What each one
/// means for a version stands in <see cref="PdfFeatures"/>.
/// </summary>
public enum PdfFeature
{
    // ---- file structure and syntax

    /// <summary>Objects kept in object streams.</summary>
    ObjectStreams,

    /// <summary>Cross-reference streams in place of cross-reference tables.</summary>
    CrossReferenceStreams,

    /// <summary>Text strings in UTF-8.</summary>
    Utf8TextStrings,

    /// <summary>A date whose time zone ends without the closing apostrophe.</summary>
    DateWithoutFinalApostrophe,

    /// <summary>/UF of a file specification, the file name as a text string.</summary>
    FileSpecificationUnicodeName,

    /// <summary>An embedded file names its kind in /Subtype where it is an associated file.</summary>
    EmbeddedFileSubtypeRequired,

    /// <summary>The document information dictionary (beyond its two dates).</summary>
    DocumentInformation,

    /// <summary>/NeedsRendering of the catalogue.</summary>
    NeedsRendering,

    /// <summary>/ProcSet of a resource dictionary.</summary>
    ProcSet,

    /// <summary>/Tabs of a page, the tab order of its annotations.</summary>
    PageTabOrder,

    /// <summary>/UserUnit of a page, the size of a unit of default user space.</summary>
    UserUnit,

    // ---- filters

    /// <summary>The JPXDecode filter (JPEG 2000).</summary>
    Jpeg2000,

    /// <summary>The Crypt filter of a stream.</summary>
    CryptFilter,

    // ---- extensions

    /// <summary>/Extensions of the catalogue, the developer extensions a file declares.</summary>
    DeveloperExtensions,

    /// <summary>The prefix „ISO_“ of an extension an ISO specification defines.</summary>
    IsoExtensionPrefix,

    /// <summary>Several extension dictionaries under one prefix, as an array.</summary>
    ExtensionArrays,

    /// <summary>/URL of an extension dictionary.</summary>
    ExtensionUrl,

    // ---- encryption

    /// <summary>Encryption of a document at all (the 40-bit key).</summary>
    Encryption,

    /// <summary>Encryption keys longer than 40 bits.</summary>
    EncryptionKeysOver40Bit,

    /// <summary>AES with a 128-bit key.</summary>
    EncryptionAes128,

    /// <summary>AES with a 256-bit key — as this program writes it: from 1.7 on, there as a declared extension.</summary>
    EncryptionAes256,

    /// <summary>AES with a 256-bit key as part of the standard itself (no extension to declare).</summary>
    EncryptionAes256InStandard,

    /// <summary>AES-GCM (ISO/TS 32003).</summary>
    EncryptionAesGcm,

    /// <summary>Revisions 2 to 5 of the standard security handler.</summary>
    SecurityRevisionsBelow6,

    /// <summary>/Length of the encryption dictionary.</summary>
    EncryptionLengthKey,

    /// <summary>The integrity protection of a document by a MAC (ISO/TS 32004).</summary>
    IntegrityProtection,

    // ---- graphics

    /// <summary>Optional content (layers).</summary>
    OptionalContent,

    /// <summary>/VE of an optional content membership dictionary, the visibility expression.</summary>
    VisibilityExpressions,

    /// <summary>/Locked of an optional content configuration.</summary>
    LockedLayers,

    /// <summary>Image samples of 16 bits per component.</summary>
    SixteenBitSamples,

    /// <summary>/UseBlackPtComp of a graphics state.</summary>
    BlackPointCompensationKey,

    /// <summary>/HTO of a graphics state, the halftone origin.</summary>
    HalftoneOriginKey,

    /// <summary>/TR and /TR2 of a graphics state, the transfer functions.</summary>
    TransferFunctions,

    /// <summary>A blend mode given as an array of choices.</summary>
    BlendModeArray,

    /// <summary>The blend mode /Compatible.</summary>
    BlendModeCompatible,

    /// <summary>The colour space family CalCMYK.</summary>
    CalCmyk,

    /// <summary>An NChannel colour space whose process space is Lab.</summary>
    NChannelLabProcess,

    /// <summary>ICC profiles as ICC.1:2010 describes them (profile version 4.3).</summary>
    IccProfilesOf2010,

    /// <summary>A stitching function whose first or last bound lies on the edge of its domain.</summary>
    StitchingBoundsAtDomainEdge,

    /// <summary>PostScript XObjects.</summary>
    PostScriptXObjects,

    /// <summary>/PS and /Subtype2 of a form XObject, PostScript beside the form.</summary>
    FormPostScript,

    /// <summary>/OPI of images and forms.</summary>
    OpiDictionaries,

    /// <summary>/Name of an image or form XObject.</summary>
    XObjectName,

    /// <summary>/L of an inline image, the length of its data.</summary>
    InlineImageLength,

    /// <summary>The upper bound on the data of an inline image.</summary>
    InlineImageSizeLimit,

    // ---- fonts

    /// <summary>OpenType font programs (/FontFile3 with /Subtype /OpenType).</summary>
    OpenTypeFontFiles,

    /// <summary>/FontDescriptor of a Type 3 font.</summary>
    Type3FontDescriptor,

    /// <summary>/Name of a font other than Type 3.</summary>
    FontName,

    /// <summary>/CharSet of a font descriptor.</summary>
    FontDescriptorCharSet,

    /// <summary>/CIDSet of a font descriptor.</summary>
    FontDescriptorCidSet,

    /// <summary>A standard font carries /FirstChar, /LastChar, /Widths and /FontDescriptor like every simple font.</summary>
    StandardFontMetricsRequired,

    /// <summary>An embedded Type 2 CIDFont names its /CIDToGIDMap.</summary>
    CidToGidMapRequired,

    // ---- annotations, forms, signatures

    /// <summary>Every annotation of some area has an appearance stream.</summary>
    AppearanceStreamRequired,

    /// <summary>/IT /StampImage of a stamp annotation.</summary>
    StampImageIntent,

    /// <summary>/Path of a polygon or polyline annotation, its outline with curves.</summary>
    PolygonPath,

    /// <summary>The field flags of PDF 1.5 (bits 25 to 27): Comb, RichText, RadiosInUnison, CommitOnSelChange.</summary>
    FieldFlagsOf15,

    /// <summary>XFA forms.</summary>
    XfaForms,

    /// <summary>/Prop_Build of a signature dictionary as the profile for 2.0 signatures recommends it.</summary>
    SignatureBuildProperties,

    /// <summary>The signature formats and validation data of PAdES as part of the standard itself (no extension to declare).</summary>
    PadesInStandard,

    // ---- logical structure

    /// <summary>Structure destinations.</summary>
    StructureDestinations,

    /// <summary>Namespaces of the logical structure.</summary>
    StructureNamespaces,

    /// <summary>The standard structure types THead, TBody, TFoot and Annot.</summary>
    StructureTypesOf15,

    /// <summary>The attribute of a form field's state spelled /Checked (before: /checked).</summary>
    PrintFieldCheckedCapitalised,

    /// <summary>/Suspects of the mark information dictionary.</summary>
    Suspects,
}

/// <summary>
/// The limits an implementation of a version is held to (its annex on implementation limits), as far as this program asks for them.
/// </summary>
/// <param name="Real">The largest magnitude of a real number.</param>
/// <param name="String">The length of a string in bytes.</param>
/// <param name="Colourants">The most colourants of a DeviceN space.</param>
/// <param name="IccMajor">The highest major version of an ICC profile.</param>
/// <param name="ArrayItems">The most items of an array.</param>
internal readonly record struct PdfVersionLimits(double Real, int String, int Colourants, int IccMajor, int ArrayItems);

/// <summary>
/// The table of what hangs on the version of PDF: for each <see cref="PdfFeature"/> the version it exists from, the version that
/// deprecates it and the version that no longer has it, with the place in the norm that says so. The one place a fixed version is
/// compared with the version of a file to decide what the format has (docs/normabgleich/AUFBAU.md, U8); arithmetic on versions — the
/// newer of two, the version a profile fixes, what the header says — stays with <see cref="PdfVersion"/>.
/// </summary>
/// <remarks>
/// The versions are those the code decided by before the table existed; where the norm gives no first version or it has not been
/// read yet, „since“ is empty and the feature counts as present from the start. The place in the norm is written as the tools name
/// it: the rule set, the clause, and where there is one the table and the key.
/// </remarks>
public static class PdfFeatures
{
    private readonly record struct Row(PdfVersion? Since, PdfVersion? Deprecated, PdfVersion? Removed, string Norm);

    private static readonly Row[] Table = Build();

    private static Row[] Build()
    {
        var rows = new Row?[Enum.GetValues<PdfFeature>().Length];
        void Since(PdfFeature feature, PdfVersion version, string norm) => rows[(int)feature] = new Row(version, null, null, norm);
        void Deprecated(PdfFeature feature, PdfVersion? since, PdfVersion version, string norm) => rows[(int)feature] = new Row(since, version, null, norm);
        void Removed(PdfFeature feature, PdfVersion? since, PdfVersion version, string norm) => rows[(int)feature] = new Row(since, null, version, norm);

        Since(PdfFeature.ObjectStreams, PdfVersion.V15, "iso32000-2 7.5.7");
        Since(PdfFeature.CrossReferenceStreams, PdfVersion.V15, "iso32000-2 7.5.8");
        Since(PdfFeature.Utf8TextStrings, PdfVersion.V20, "iso32000-2 7.9.2.2");
        Since(PdfFeature.DateWithoutFinalApostrophe, PdfVersion.V20, "iso32000-2 7.9.4");
        Since(PdfFeature.FileSpecificationUnicodeName, PdfVersion.V17, "iso32000-2 7.11.3, Tabelle 43, UF");
        Since(PdfFeature.EmbeddedFileSubtypeRequired, PdfVersion.V20, "iso32000-2 7.11.4.1, Tabelle 44, Subtype");
        Deprecated(PdfFeature.DocumentInformation, null, PdfVersion.V20, "iso32000-2 14.3.3");
        Deprecated(PdfFeature.NeedsRendering, null, PdfVersion.V20, "iso32000-2 7.7.2, Tabelle 29, NeedsRendering");
        Deprecated(PdfFeature.ProcSet, null, PdfVersion.V20, "iso32000-2 7.8.3, Tabelle 34, ProcSet");
        Since(PdfFeature.PageTabOrder, PdfVersion.V15, "iso32000-2 7.7.3.3, Tabelle 31, Tabs");
        Since(PdfFeature.UserUnit, PdfVersion.V16, "iso32000-2 7.7.3.3, Tabelle 31, UserUnit");

        Since(PdfFeature.Jpeg2000, PdfVersion.V15, "iso32000-2 7.4.9");
        Since(PdfFeature.CryptFilter, PdfVersion.V15, "iso32000-2 7.4.10");

        Since(PdfFeature.DeveloperExtensions, PdfVersion.V17, "iso32000-2 7.12.1");
        Since(PdfFeature.IsoExtensionPrefix, PdfVersion.V20, "iso32000-2 7.12.2");
        Since(PdfFeature.ExtensionArrays, PdfVersion.V20, "iso32000-2 7.12.2");
        Since(PdfFeature.ExtensionUrl, PdfVersion.V20, "iso32000-2 7.12.3, Tabelle 49, URL");

        Since(PdfFeature.Encryption, PdfVersion.V11, "iso32000-2 7.6.1");
        Since(PdfFeature.EncryptionKeysOver40Bit, PdfVersion.V14, "iso32000-2 7.6.2, Tabelle 20, V");
        Since(PdfFeature.EncryptionAes128, PdfVersion.V16, "iso32000-2 7.6.6");
        Since(PdfFeature.EncryptionAes256, PdfVersion.V17, "iso32000-2 7.6.6");
        Since(PdfFeature.EncryptionAes256InStandard, PdfVersion.V20, "iso32000-2 7.6.6");
        Since(PdfFeature.EncryptionAesGcm, PdfVersion.V20, "ts32003 4");
        Deprecated(PdfFeature.SecurityRevisionsBelow6, null, PdfVersion.V20, "iso32000-2 7.6.4.2, Tabelle 21, R");
        Deprecated(PdfFeature.EncryptionLengthKey, null, PdfVersion.V20, "iso32000-2 7.6.2, Tabelle 20, Length");
        Since(PdfFeature.IntegrityProtection, PdfVersion.V20, "ts32004 6");

        Since(PdfFeature.OptionalContent, PdfVersion.V15, "iso32000-2 8.11.1");
        Since(PdfFeature.VisibilityExpressions, PdfVersion.V16, "iso32000-2 8.11.2.2");
        Since(PdfFeature.LockedLayers, PdfVersion.V16, "iso32000-2 8.11.4.3");
        Since(PdfFeature.SixteenBitSamples, PdfVersion.V15, "iso32000-2 8.9.5.1, Tabelle 87, BitsPerComponent");
        Since(PdfFeature.BlackPointCompensationKey, PdfVersion.V20, "iso32000-2 8.4.5, Tabelle 57, UseBlackPtComp");
        Since(PdfFeature.HalftoneOriginKey, PdfVersion.V20, "iso32000-2 8.4.5, Tabelle 57, HTO");
        Deprecated(PdfFeature.TransferFunctions, null, PdfVersion.V20, "iso32000-2 8.4.5, Tabelle 57, TR");
        Deprecated(PdfFeature.BlendModeArray, null, PdfVersion.V20, "iso32000-2 11.3.5");
        Deprecated(PdfFeature.BlendModeCompatible, null, PdfVersion.V20, "iso32000-2 11.3.5.2");
        Removed(PdfFeature.CalCmyk, PdfVersion.V11, PdfVersion.V20, "iso32000-2 8.6.5.1");
        Removed(PdfFeature.NChannelLabProcess, null, PdfVersion.V20, "iso32000-2 8.6.6.5");
        Since(PdfFeature.IccProfilesOf2010, PdfVersion.V20, "iso32000-2 8.6.5.5");
        Since(PdfFeature.StitchingBoundsAtDomainEdge, PdfVersion.V20, "iso32000-2 7.10.4, Tabelle 41, Bounds");
        Deprecated(PdfFeature.PostScriptXObjects, null, PdfVersion.V20, "iso32000-2 8.8.1");
        Deprecated(PdfFeature.FormPostScript, null, PdfVersion.V20, "iso32000-2 8.10.2");
        Deprecated(PdfFeature.OpiDictionaries, PdfVersion.V12, PdfVersion.V20, "iso32000-2 8.9.5.1, Tabelle 87, OPI");
        Deprecated(PdfFeature.XObjectName, null, PdfVersion.V20, "iso32000-2 8.9.5.1, Tabelle 87, Name");
        Since(PdfFeature.InlineImageLength, PdfVersion.V20, "iso32000-2 8.9.7, Tabelle 91, L");
        Since(PdfFeature.InlineImageSizeLimit, PdfVersion.V20, "iso32000-2 8.9.7");

        Since(PdfFeature.OpenTypeFontFiles, PdfVersion.V16, "iso32000-2 9.9.1");
        Since(PdfFeature.Type3FontDescriptor, PdfVersion.V15, "iso32000-2 9.6.4, Tabelle 110, FontDescriptor");
        Deprecated(PdfFeature.FontName, null, PdfVersion.V20, "iso32000-2 9.6.2.1, Tabelle 109, Name");
        Deprecated(PdfFeature.FontDescriptorCharSet, null, PdfVersion.V20, "iso32000-2 9.8.1, Tabelle 120, CharSet");
        Deprecated(PdfFeature.FontDescriptorCidSet, null, PdfVersion.V20, "iso32000-2 9.8.3.1, Tabelle 122, CIDSet");
        Since(PdfFeature.StandardFontMetricsRequired, PdfVersion.V20, "iso32000-2 9.6.2.1, Tabelle 109, FirstChar");
        Since(PdfFeature.CidToGidMapRequired, PdfVersion.V20, "iso32000-2 9.7.4.1, Tabelle 115, CIDToGIDMap");

        Since(PdfFeature.AppearanceStreamRequired, PdfVersion.V20, "iso32000-2 12.5.5");
        Since(PdfFeature.StampImageIntent, PdfVersion.V20, "iso32000-2 12.5.6.12, Tabelle 184, IT");
        Since(PdfFeature.PolygonPath, PdfVersion.V20, "iso32000-2 12.5.6.9, Tabelle 181, Path");
        Since(PdfFeature.FieldFlagsOf15, PdfVersion.V15, "iso32000-2 12.7.5.3, Tabelle 231");
        Deprecated(PdfFeature.XfaForms, PdfVersion.V15, PdfVersion.V20, "iso32000-2 K.1");
        Since(PdfFeature.SignatureBuildProperties, PdfVersion.V20, "iso32000-2 12.8.1, Tabelle 255, Prop_Build");
        Since(PdfFeature.PadesInStandard, PdfVersion.V20, "iso32000-2 12.8.3.4");

        Since(PdfFeature.StructureDestinations, PdfVersion.V20, "iso32000-2 12.3.2.3");
        Since(PdfFeature.StructureNamespaces, PdfVersion.V20, "iso32000-2 14.7.4");
        Since(PdfFeature.StructureTypesOf15, PdfVersion.V15, "iso32000-2 14.8.4.8.3");
        Since(PdfFeature.PrintFieldCheckedCapitalised, PdfVersion.V20, "iso32000-2 14.8.5.6");
        Deprecated(PdfFeature.Suspects, null, PdfVersion.V20, "iso32000-2 14.7.1, Tabelle 353, Suspects");

        for (var i = 0; i < rows.Length; i++)
            if (rows[i] is null) throw new InvalidOperationException($"No row for {(PdfFeature)i}.");
        return [.. rows.Select(r => r!.Value)];
    }

    /// <summary>Whether a version has a feature: it is there from its first version on and until the version that takes it away.</summary>
    /// <param name="feature">The feature.</param>
    /// <param name="version">The version of the file read or written.</param>
    /// <returns>True from „since“ on (from the start where none is given) and below „removed“; a deprecated feature is still there.</returns>
    public static bool Has(PdfFeature feature, PdfVersion version)
    {
        var row = Table[(int)feature];
        return (row.Since is not { } since || version >= since) && !(row.Removed is { } removed && version >= removed);
    }

    /// <summary>Whether a version has left a feature behind: it deprecates it or no longer has it.</summary>
    /// <param name="feature">The feature.</param>
    /// <param name="version">The version of the file read or written.</param>
    /// <returns>True from the version that deprecates or removes the feature on.</returns>
    public static bool Outdated(PdfFeature feature, PdfVersion version)
    {
        var row = Table[(int)feature];
        return row.Deprecated is { } deprecated && version >= deprecated || row.Removed is { } removed && version >= removed;
    }

    /// <summary>The first version that has a feature.</summary>
    /// <param name="feature">The feature.</param>
    /// <returns>The version.</returns>
    /// <exception cref="InvalidOperationException">The table gives no first version for the feature.</exception>
    public static PdfVersion Since(PdfFeature feature) =>
        Table[(int)feature].Since ?? throw new InvalidOperationException($"The table gives no first version for {feature}.");

    /// <summary>Every row of the table, for the tests that hold it against the norm.</summary>
    /// <returns>Feature, first version, deprecating version, removing version and the place in the norm.</returns>
    public static IEnumerable<(PdfFeature Feature, PdfVersion? Since, PdfVersion? Deprecated, PdfVersion? Removed, string Norm)> Rows() =>
        Table.Select((row, i) => ((PdfFeature)i, row.Since, row.Deprecated, row.Removed, row.Norm));

    /// <summary>The limits of PDF 1.4: reals within ±32 767, strings of 65 535 bytes, 8 colourants, ICC version 2, arrays of 8 191 items.</summary>
    private static readonly PdfVersionLimits Limits14 = new(32767, 65535, 8, 2, 8191);

    /// <summary>The limits of PDF 1.7 (ISO 32000-1, Annex C): reals up to 3.403 × 10^38, strings of 32 767 bytes, 32 colourants, ICC version 4.</summary>
    private static readonly PdfVersionLimits Limits17 = new(3.403e38, 32767, 32, 4, int.MaxValue);

    /// <summary>The implementation limits a version sets, as far as this program asks for them.</summary>
    /// <param name="version">The version.</param>
    /// <returns>Up to PDF 1.4 its limits, above them those of PDF 1.7.</returns>
    internal static PdfVersionLimits LimitsOf(PdfVersion version) => version <= PdfVersion.V14 ? Limits14 : Limits17;
}
