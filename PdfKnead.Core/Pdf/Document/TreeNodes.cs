using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Core.Pdf.Document;

/// <summary>What a walk through a name or number tree left out, and why.</summary>
public enum TreeLimit
{
    /// <summary>A node named a second time (a loop, or a node shared by two parents): read once.</summary>
    Loop,

    /// <summary>A node deeper than the walk goes.</summary>
    Depth,

    /// <summary>More kids in one node than the walk takes.</summary>
    Kids,

    /// <summary>More pairs and kids than the budget of the walk.</summary>
    Budget,
}

/// <summary>
/// The one walk through the nodes of a name tree or a number tree (ISO 32000-2, 7.9.6, 7.9.7), behind <see cref="NameTree"/> and
/// <see cref="NumberTree"/>: depth first in the order of the tree, each node once, to a fixed depth, the kids of a node up to a fixed
/// number, pairs and kids together within a budget. A walk of its own elsewhere misses one of these limits sooner or later
/// (docs/FEHLERGEDAECHTNIS.md, No. 1264, No. 1329).
/// </summary>
internal static class TreeNodes
{
    private static readonly PdfName Kids = PdfName.Get("Kids");

    /// <summary>The places of all pairs — the array of pairs of a node and the index of the key.</summary>
    /// <param name="root">The root node.</param>
    /// <param name="pairsKey">The key of the pairs in a node (/Names or /Nums).</param>
    /// <param name="resolve">Resolves nodes and arrays; null: as the dictionaries resolve them themselves.</param>
    /// <param name="budget">At most this many pairs and kids.</param>
    /// <param name="skip">Kids not to go into (by their /Limits); null: every kid.</param>
    /// <param name="left">Told what the walk left out; null: not told.</param>
    public static IEnumerable<(PdfArray Pairs, int Index)> Slots(PdfDictionary root, PdfName pairsKey, Func<PdfObject?, PdfObject?>? resolve, int budget,
        Func<PdfDictionary, bool>? skip, Action<TreeLimit>? left)
    {
        PdfObject? Entry(PdfDictionary owner, PdfName key) => resolve is null ? owner.Get(key) : resolve(owner.GetRaw(key));
        PdfObject? Item(PdfArray array, int index) => resolve is null ? array.Get(index) : resolve(array[index]);
        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(PdfDictionary Node, int Depth)>();
        stack.Push((root, 0));
        while (stack.TryPop(out var item))
        {
            if (item.Depth > PdfLimits.MaxTreeDepth)
            {
                left?.Invoke(TreeLimit.Depth);
                continue;
            }
            if (!seen.Add(item.Node))
            {
                left?.Invoke(TreeLimit.Loop);
                continue;
            }
            if (Entry(item.Node, pairsKey) is PdfArray pairs)
                for (var i = 0; i + 1 < pairs.Count; i += 2)
                {
                    if (budget-- <= 0)
                    {
                        left?.Invoke(TreeLimit.Budget);
                        yield break;
                    }
                    yield return (pairs, i);
                }
            if (Entry(item.Node, Kids) is not PdfArray kids) continue;
            var count = kids.Count;
            if (count > PdfLimits.MaxTreeKids)
            {
                left?.Invoke(TreeLimit.Kids);
                count = PdfLimits.MaxTreeKids;
            }
            if (count > budget)
            {
                left?.Invoke(TreeLimit.Budget);
                count = Math.Max(budget, 0);
            }
            budget -= count;
            // pushed in reverse so that the first kid is read first (the order of the tree)
            for (var i = count - 1; i >= 0; i--)
                if (Item(kids, i) is PdfDictionary kid && (skip is null || !skip(kid))) stack.Push((kid, item.Depth + 1));
        }
    }
}
