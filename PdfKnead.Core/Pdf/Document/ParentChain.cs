using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Core.Pdf.Document;

/// <summary>
/// The way up along /Parent — from a page through the page tree (inheritable page attributes, ISO 32000-2, 7.7.3.4), from a widget or field
/// through its parent fields (inheritable field attributes, 12.7.4.1; the fully qualified name, 12.7.4.2). The one walk of it: bounded
/// (<see cref="PdfLimits.MaxParentChain"/>) and each node once, so a node naming itself or an ancestor as its parent ends the walk. Before,
/// every reader of an inherited value had a loop of its own, with limits of 32, 64 or 128 levels.
/// </summary>
public static class ParentChain
{
    /// <summary>The node and its ancestors, the nearest first, each once.</summary>
    /// <param name="node">The page, widget or field to start at.</param>
    /// <param name="resolve">Resolves the value of /Parent as stored; null: as the dictionary resolves it itself.</param>
    public static IEnumerable<PdfDictionary> Of(PdfDictionary node, Func<PdfObject?, PdfObject?>? resolve = null)
    {
        var seen = new List<PdfDictionary>(4);
        for (var current = node; current is not null && seen.Count < PdfLimits.MaxParentChain; current = Parent(current, resolve))
        {
            foreach (var before in seen)
                if (ReferenceEquals(before, current)) yield break;
            seen.Add(current);
            yield return current;
        }
    }

    /// <summary>
    /// The value of an entry at the nearest node that has one — the node itself first, a node whose entry is missing or the null object
    /// passes the question on to its parent; null if no node has it.
    /// </summary>
    /// <param name="node">The page, widget or field to start at.</param>
    /// <param name="key">The entry.</param>
    public static PdfObject? Value(PdfDictionary node, PdfName key)
    {
        // without the list of nodes seen: a loop only repeats nodes that do not have the entry, and the depth ends it
        var current = node;
        for (var depth = 0; current is not null && depth < PdfLimits.MaxParentChain; depth++, current = Parent(current, null))
            if (current.Get(key) is { } value and not PdfNull) return value;
        return null;
    }

    /// <summary>
    /// The node at which the chain closes into a circle: the parent of the last node of <see cref="Of"/>, where that parent is a node of
    /// the chain already (a field naming itself or one of its kids as its parent); null if the chain ends, or goes on beyond the limit.
    /// </summary>
    /// <param name="node">The page, widget or field to start at.</param>
    public static PdfDictionary? Closing(PdfDictionary node)
    {
        PdfDictionary? last = null;
        var count = 0;
        foreach (var current in Of(node))
        {
            last = current;
            count++;
        }
        // the walk ends at a node without a parent, at the limit, or before a node it has seen: only the last has a parent to name
        return last is null || count >= PdfLimits.MaxParentChain ? null : Parent(last, null);
    }

    private static PdfDictionary? Parent(PdfDictionary node, Func<PdfObject?, PdfObject?>? resolve) =>
        resolve is null ? node.GetDictionary(PdfName.Parent) : resolve(node.GetRaw(PdfName.Parent))?.AsDictionary();
}
