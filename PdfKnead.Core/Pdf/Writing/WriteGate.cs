using PdfKnead.Core.Pdf.Filters;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Core.Pdf.Writing;

/// <summary>What a rule of <see cref="WriteGate"/> knows about the file an object is written into.</summary>
/// <param name="Target">What is written (version and profile).</param>
/// <param name="Needs">
/// Takes what an object needs: a version above the target's, and what needs it (localised). Who runs the gate decides what follows — the
/// writer raises the version of the file where it may, an incremental update raises it in its catalogue.
/// </param>
/// <param name="TaggedCopy">The file written is tagged: a page's /Tabs /S (tab order of the structure) stays below PDF 1.5.</param>
internal readonly record struct GateContext(WriteTarget Target, Action<PdfVersion, string> Needs, bool TaggedCopy = false);

/// <summary>A rule of <see cref="WriteGate"/>: the object as the target has it — the object itself if nothing changes.</summary>
/// <param name="obj">The object about to be written.</param>
/// <param name="context">The file it is written into.</param>
/// <returns>The object to write.</returns>
internal delegate PdfObject GateRule(PdfObject obj, GateContext context);

/// <summary>
/// The gate every object passes before it is written: the rules that shape an object because of the version and profile written, as one
/// chain over one context. The writer of whole files and the incremental update run the same chain (docs/normabgleich/AUFBAU.md, U9).
/// </summary>
/// <remarks>
/// <para>
/// An incremental update runs the whole chain over each object it adds (<see cref="Pass"/>) — never over what it replaces: the entries
/// of a replaced object stood in the file before, and a signature covers them. Of a replaced catalogue it asks only what it declares
/// (<see cref="DeclaredExtensions"/>). The writer of whole files calls each rule where the object has the form it is written in: the
/// keys with each object it copies, the rule for streams with the dictionary a stream is finally written with (an image re-encoded on
/// the way no longer needs what its source needed), the declarations with the catalogue it has built.
/// </para>
/// <para>
/// What stays outside: the conversion to PDF/A, the choice of the encryption, and the parts the writer builds itself — they ask the
/// <see cref="WriteTarget"/> where they are built.
/// </para>
/// </remarks>
internal static class WriteGate
{
    private static readonly PdfName Bpc = PdfName.Get("BitsPerComponent");

    /// <summary>The newest version a stream can ask for (<see cref="StreamNeeds"/>): from it on that rule has nothing to say.</summary>
    private static readonly PdfVersion NewestStreamNeed = new[] { PdfFeature.Jpeg2000, PdfFeature.CryptFilter, PdfFeature.OpenTypeFontFiles, PdfFeature.SixteenBitSamples }
        .Select(PdfFeatures.Since).Aggregate(PdfVersion.Max);

    /// <summary>The rules in the order they run, each with its name.</summary>
    public static readonly IReadOnlyList<(string Name, GateRule Rule)> Rules =
    [
        ("keys of the version", KeysOfTheVersion),
        ("what a stream needs", StreamNeeds),
        ("declared extensions", DeclaredExtensions),
    ];

    /// <summary>Runs every rule over an object.</summary>
    /// <param name="obj">The object about to be written.</param>
    /// <param name="context">The file it is written into.</param>
    /// <returns>The object to write; the object itself if no rule changed it.</returns>
    public static PdfObject Pass(PdfObject obj, GateContext context)
    {
        foreach (var (_, rule) in Rules) obj = rule(obj, context);
        return obj;
    }

    /// <summary>
    /// Keys the version written does not have, or has left behind, go; what only a later version has is named to the context
    /// (<see cref="VersionKeys.Filter"/>; docs/FEHLERGEDAECHTNIS.md, No. 702).
    /// </summary>
    /// <param name="obj">The object about to be written.</param>
    /// <param name="context">The file it is written into.</param>
    /// <returns>The object without those keys; the object itself if it has none.</returns>
    public static PdfObject KeysOfTheVersion(PdfObject obj, GateContext context) =>
        VersionKeys.Filter(obj, context.Target.Version, context.Target.IsPdfA, context.Needs, context.TaggedCopy);

    /// <summary>
    /// What the data of a stream need above PDF 1.4: JPEG 2000 and crypt filters of their own (PDF 1.5), an OpenType font program (PDF 1.6),
    /// 16 bits per value in an image or a predictor (PDF 1.5; ISO 32000-2, 8.9.5.1 and 7.4.4.3, Table 8) — named to the context, the stream
    /// stays as it is (docs/FEHLERGEDAECHTNIS.md, No. 553, 943). Nothing for PDF/A, whose conversion has its own rules for each of them.
    /// </summary>
    /// <param name="obj">The object about to be written: a stream, or the dictionary a stream is written with.</param>
    /// <param name="context">The file it is written into.</param>
    /// <returns><paramref name="obj"/>.</returns>
    public static PdfObject StreamNeeds(PdfObject obj, GateContext context)
    {
        if (context.Target.IsPdfA || context.Target.Version >= NewestStreamNeed) return obj;
        if ((obj as PdfStream)?.Dictionary is not { } dict) return obj;
        StreamNeeds(dict, context);
        return obj;
    }

    /// <inheritdoc cref="StreamNeeds(PdfObject, GateContext)"/>
    /// <param name="dict">The dictionary a stream is written with.</param>
    /// <param name="context">The file it is written into.</param>
    public static void StreamNeeds(PdfDictionary dict, GateContext context)
    {
        if (context.Target.IsPdfA || context.Target.Version >= NewestStreamNeed) return;
        foreach (var (filter, _) in StreamFilters.Chain(dict))
            if (filter == "JPXDecode") context.Needs(PdfFeatures.Since(PdfFeature.Jpeg2000), Tr.T("JPEG 2000"));
            else if (filter == "Crypt") context.Needs(PdfFeatures.Since(PdfFeature.CryptFilter), Tr.T("eigene Kryptfilter"));
        if (dict.GetName(PdfName.Subtype)?.Value == "OpenType") context.Needs(PdfFeatures.Since(PdfFeature.OpenTypeFontFiles), Tr.T("OpenType-Schriften"));
        if (dict.GetInteger(Bpc) == 16 || StreamFilters.Chain(dict).Any(f => f.Parms?.GetInteger(Bpc) == 16))
            context.Needs(PdfFeatures.Since(PdfFeature.SixteenBitSamples), Tr.T("16-Bit-Bilder"));
    }

    /// <summary>
    /// A catalogue that declares an extension needs the version the extension is based on: the base version of a declaration lies at or
    /// below the version of the file (ISO 32000-2, 7.12.4, sentence 2) — named to the context, the catalogue stays as it is.
    /// </summary>
    /// <remarks>
    /// The writer of whole files has taken out before what lies above its version (<see cref="ExtensionDeclarations.DropAbove"/>), so
    /// there the rule has nothing to say. An incremental update that declares what it adds — a PAdES signature in a file below PDF 1.7 —
    /// learns here that its catalogue has to raise the version (docs/FEHLERGEDAECHTNIS.md, No. 1340).
    /// </remarks>
    /// <param name="obj">The object about to be written.</param>
    /// <param name="context">The file it is written into.</param>
    /// <returns><paramref name="obj"/>.</returns>
    public static PdfObject DeclaredExtensions(PdfObject obj, GateContext context)
    {
        if (context.Target.IsPdfA || obj is not PdfDictionary catalog || !catalog.IsType(PdfName.Catalog)) return obj;
        if (ExtensionDeclarations.Resolved(catalog.Get(ExtensionDeclarations.Key)) is not { } extensions) return obj;
        foreach (var version in ExtensionDeclarations.BaseVersions(extensions))
            if (version.IsNumber) context.Needs(version, Tr.T("Erweiterungen"));
        return obj;
    }
}
