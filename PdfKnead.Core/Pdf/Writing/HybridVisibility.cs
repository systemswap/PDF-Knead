using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Core.Pdf.Writing;

/// <summary>
/// What an object written into a classic cross-reference section of a hybrid-reference file must be able to reach there
/// (ISO 32000-1, 7.5.8.4): a reader made for a version before PDF 1.5 does not see the objects listed only in the cross-reference
/// stream behind /XRefStm — it takes a reference to one of them as the null object. That is harmless where an entry is optional,
/// and breaks the file for such a reader where an element of an array or the value of a required key is concerned.
/// </summary>
internal static class HybridVisibility
{
    /// <summary>
    /// Keys whose value is required where an appended update writes them: the page tree and the fields of a form (/Pages, /Kids,
    /// /Parent, /Fields), the pointers between the nodes of an outline and of a structure tree (/First, /Last, /Next, /Prev, /P), the
    /// data of a font (/FontDescriptor, /Widths) and the length of a stream — ISO 32000-1, 7.5.8.4 names the page tree, fonts, font
    /// descriptors, width tables and the pointers of an outline. A key of this list that is optional in another kind of dictionary
    /// makes one more object visible there, which is always allowed. /Resources is treated apart: everything below it counts.
    /// </summary>
    private static readonly HashSet<string> RequiredKeys = new(StringComparer.Ordinal)
    {
        "Pages", "Kids", "Parent", "Fields", "First", "Last", "Next", "Prev", "P", "FontDescriptor", "Widths", "Length",
    };

    /// <summary>
    /// The numbers of the objects that <paramref name="value"/> names at a place a reader before PDF 1.5 has to follow: every
    /// element of an array, the value of a required key, and everything a resource dictionary names — a content stream is taken to
    /// use its resources.
    /// </summary>
    /// <param name="value">An object as it will be written (references stay references).</param>
    /// <param name="found">Receives the object numbers; one may occur several times.</param>
    public static void Collect(PdfObject value, List<int> found) => Collect(value, found, required: false, resources: false, 0);

    private static void Collect(PdfObject value, List<int> found, bool required, bool resources, int depth)
    {
        // deeper nesting is refused when the object is written
        if (depth > PdfLimits.MaxNesting) return;
        switch (value)
        {
            case PdfReference reference:
                if (required) found.Add(reference.Id.Number);
                break;
            case PdfArray array:
                for (var i = 0; i < array.Count; i++) Collect(array[i], found, required: true, resources, depth + 1);
                break;
            case PdfStream stream:
                Collect(stream.Dictionary, found, required: false, resources, depth + 1);
                break;
            case PdfDictionary dictionary:
                foreach (var (key, entry) in dictionary.Entries)
                {
                    var below = resources || key.Value == "Resources";
                    Collect(entry, found, below || RequiredKeys.Contains(key.Value), below, depth + 1);
                }
                break;
        }
    }
}
