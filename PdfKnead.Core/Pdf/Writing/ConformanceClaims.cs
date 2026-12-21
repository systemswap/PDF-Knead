using System.Xml;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Core.Pdf.Writing;

/// <summary>
/// What a file says about itself in the XMP of its catalogue (docs/ABLAUFPLAN.md, 6.1 step 6; docs/FEHLERGEDAECHTNIS.md, No. 614): the PDF/A
/// identification (ISO 19005), the PDF/UA identification (ISO 14289, clause 5), the PDF Declarations (<c>pdfd:conformsTo</c>) and the
/// identification of the further subset standards — PDF/X, PDF/E and PDF/VT, the first also where the document information dictionary
/// carries it (docs/FEHLERGEDAECHTNIS.md, No. 1391) — the file's own statements, not checked.
/// </summary>
/// <param name="PdfA">The PDF/A part and level declared; null if none.</param>
/// <param name="PdfUaPart">The PDF/UA part; null if none.</param>
/// <param name="Declarations">The URIs of the declarations, as written (trimmed).</param>
/// <param name="Subsets">The identifiers of PDF/X, PDF/E and PDF/VT the file names, as written (such as „PDF/X-4“), each once.</param>
public sealed record ConformanceClaims(PdfAConformance? PdfA, int? PdfUaPart, IReadOnlyList<string> Declarations, IReadOnlyList<string> Subsets)
{
    /// <summary>The longest version an identifier of a subset standard may carry after its name („1a:2001“, „5pg“, „2s“).</summary>
    private const int MaxSubsetVersion = 12;

    /// <summary>
    /// Where the further subset standards put their identification: the namespace and the property of the XMP, and the name every value
    /// begins with — PDF/X (ISO 15930; the later parts in a namespace of their own, the earlier ones in the namespace that mirrors the
    /// document information dictionary), PDF/E (ISO 24517) and PDF/VT (ISO 16612-2).
    /// </summary>
    private static readonly (string Namespace, string Property, string Name)[] SubsetProperties =
    [
        ("http://www.npes.org/pdfx/ns/id/", "GTS_PDFXVersion", "PDF/X-"),
        ("http://ns.adobe.com/pdfx/1.3/", "GTS_PDFXVersion", "PDF/X-"),
        ("http://ns.adobe.com/pdfx/1.3/", "GTS_PDFXConformance", "PDF/X-"),
        ("http://www.aiim.org/pdfe/ns/id/", "ISO_PDFEVersion", "PDF/E-"),
        ("http://www.npes.org/pdfvt/ns/id/", "GTS_PDFVTVersion", "PDF/VT-"),
    ];

    /// <summary>The keys of the document information dictionary that carry the identification of the earlier parts of PDF/X.</summary>
    private static readonly string[] SubsetInfoKeys = ["GTS_PDFXVersion", "GTS_PDFXConformance"];

    /// <summary>Reads the claims of a document; null if it makes none (or its XMP cannot be read).</summary>
    /// <param name="doc">The document.</param>
    /// <returns>The claims.</returns>
    public static ConformanceClaims? Read(PdfDocument doc)
    {
        XmlDocument? xmp = null;
        if (doc.Catalog?.Get(PdfName.Metadata) is PdfStream { DataLength: <= 16 << 20 } stream)
        {
            try
            {
                xmp = PdfAXmp.Read(doc.GetStreamData(stream));
            }
            catch (PdfException)
            {
            }
        }
        var found = xmp is null ? null : AccessibilityClaims.Read(xmp);
        var subsets = ReadSubsets(xmp, doc.Trailer.GetDictionary(PdfName.Info));
        var pdfA = PdfACheck.Declared(doc);
        if (pdfA is null && found is not { PdfUaPart: not null } && found is not { ConformsTo.Count: > 0 } && subsets.Count == 0) return null;
        return new ConformanceClaims(pdfA, found?.PdfUaPart, found?.ConformsTo ?? [], subsets);
    }

    /// <summary>
    /// The identifiers of PDF/X, PDF/E and PDF/VT, from the XMP (element or attribute form) and from the document information dictionary,
    /// in the order of <see cref="SubsetProperties"/>, each value once. Only a value of the form the standards write — the name of the
    /// standard, a hyphen, a short version of letters, digits and a colon — is taken: the row names identifiers, not any text of the file.
    /// </summary>
    private static List<string> ReadSubsets(XmlDocument? xmp, PdfDictionary? info)
    {
        var found = new List<string>();
        void Take(string? value, string name)
        {
            if (value?.Trim() is not { } v || !v.StartsWith(name, StringComparison.Ordinal) || found.Contains(v)) return;
            var version = v.AsSpan(name.Length);
            if (version.Length is < 1 or > MaxSubsetVersion) return;
            foreach (var c in version)
                if (!char.IsAsciiLetterOrDigit(c) && c != ':') return;
            found.Add(v);
        }
        if (xmp is not null)
        {
            var elements = xmp.GetElementsByTagName("*").OfType<XmlElement>().ToList();
            foreach (var (ns, property, name) in SubsetProperties)
                foreach (var element in elements)
                {
                    if (element.NamespaceURI == ns && element.LocalName == property) Take(element.InnerText, name);
                    if (element.GetAttributeNode(property, ns) is { } attribute) Take(attribute.Value, name);
                }
        }
        if (info is not null)
            foreach (var key in SubsetInfoKeys) Take(info.GetString(PdfName.Get(key))?.ToText(), "PDF/X-");
        return found;
    }

    /// <summary>
    /// The name of a declaration the user knows (WTPDF, WCAG, ISO/TS 32005), read tolerantly like <see cref="AccessibilityClaims.IsAccessibility"/>;
    /// null for another.
    /// </summary>
    /// <param name="uri">The URI.</param>
    /// <returns>The name, or null.</returns>
    public static string? Label(string uri)
    {
        var u = uri.Trim().ToLowerInvariant().Replace("/#", "#", StringComparison.Ordinal);
        if (u.EndsWith("declarations/wtpdf#accessibility1.0", StringComparison.Ordinal)) return Tr.T("WTPDF 1.0 barrierefrei");
        if (u.EndsWith("declarations/wtpdf#reuse1.0", StringComparison.Ordinal)) return Tr.T("WTPDF 1.0 wiederverwendbar");
        if (u.EndsWith("#iso32005", StringComparison.Ordinal)) return "ISO/TS 32005";
        // #wcag22aa → WCAG 2.2 AA (the fragment WTPDF uses as its example)
        var hash = u.LastIndexOf("#wcag", StringComparison.Ordinal);
        if (hash >= 0 && u[(hash + 5)..] is { Length: >= 3 } rest && char.IsAsciiDigit(rest[0]) && char.IsAsciiDigit(rest[1]) && rest[2..].All(c => c == 'a'))
            return $"WCAG {rest[0]}.{rest[1]} {rest[2..].ToUpperInvariant()}";
        return null;
    }

    /// <summary>
    /// The claims in one line, such as „PDF/A-2b · PDF/UA-1 · PDF/X-4 · WTPDF 1.0 barrierefrei · 1 weitere“ (unknown declarations counted).
    /// </summary>
    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (PdfA is { } pdfA) parts.Add(pdfA.Name());
            if (PdfUaPart is { } ua) parts.Add($"PDF/UA-{ua}");
            parts.AddRange(Subsets);
            var unknown = 0;
            foreach (var uri in Declarations)
            {
                if (Label(uri) is { } label) parts.Add(label);
                else unknown++;
            }
            if (unknown > 0) parts.Add(Tr.T("{0} weitere", unknown));
            return string.Join(" · ", parts);
        }
    }

    /// <summary>
    /// The value of the row „Kennzeichnungen“, the same in the properties of the window and on the command line: <see cref="Summary"/>
    /// with the note that these are statements of the file, not checked.
    /// </summary>
    public string NotChecked => Tr.T("{0} — Angaben der Datei, nicht geprüft", Summary);
}
