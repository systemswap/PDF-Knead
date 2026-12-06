using PdfKnead.Core.Pdf;
using PdfKnead.Core.Pdf.Document;
using PdfKnead.Core.Pdf.Objects;
using PdfKnead.Core.Pdf.Writing;

namespace PdfKnead.Tests.Pdf;

/// <summary>
/// The shared small rules of the document model: the one walk through the nodes of a name or number tree (<see cref="TreeNodes"/>), the
/// way up along /Parent (<see cref="ParentChain"/>) and the flags of an annotation (<see cref="AnnotationFlagSet"/>).
/// </summary>
public sealed class SharedWalkTests
{
    private static readonly PdfName Nums = PdfName.Get("Nums"), Names = PdfName.Get("Names"), Kids = PdfName.Get("Kids"), Limits = PdfName.Get("Limits"),
        Ft = PdfName.Get("FT");

    private static PdfDictionary Node(PdfName key, PdfObject value)
    {
        var node = new PdfDictionary();
        node.Set(key, value);
        return node;
    }

    private static PdfArray Ints(params long[] values) => new(values.Select(v => (PdfObject)PdfInteger.Of(v)));

    private static List<long> Keys(IEnumerable<(PdfArray Pairs, int Index)> slots) => slots.Select(s => ((PdfInteger)s.Pairs[s.Index]).Value).ToList();

    /// <summary>The pairs of a node before those of its kids, the kids in their order; a node named twice is read once and reported.</summary>
    [Fact]
    public void Slots_OrderOfTheTree_AndANodeOnce()
    {
        var first = Node(Nums, Ints(2, 20, 3, 30));
        var second = Node(Nums, Ints(4, 40));
        var root = Node(Nums, Ints(1, 10));
        root.Set(Kids, new PdfArray([first, second, first, root]));
        var left = new List<TreeLimit>();
        Assert.Equal([1L, 2L, 3L, 4L], Keys(TreeNodes.Slots(root, Nums, null, PdfLimits.MaxTreeItems, null, left.Add)));
        Assert.Equal([TreeLimit.Loop, TreeLimit.Loop], left);
    }

    /// <summary>A chain of nodes deeper than the walk goes ends at the fixed depth and says so; the pairs down to there are read.</summary>
    [Fact]
    public void Slots_DepthEnds()
    {
        var root = Node(Nums, Ints(0, 0));
        var node = root;
        for (var depth = 1; depth <= PdfLimits.MaxTreeDepth + 5; depth++)
        {
            var kid = Node(Nums, Ints(depth, 0));
            node.Set(Kids, new PdfArray([kid]));
            node = kid;
        }
        var left = new List<TreeLimit>();
        var keys = Keys(TreeNodes.Slots(root, Nums, null, PdfLimits.MaxTreeItems, null, left.Add));
        Assert.Equal(Enumerable.Range(0, PdfLimits.MaxTreeDepth + 1).Select(i => (long)i), keys);
        Assert.Equal([TreeLimit.Depth], left);
    }

    /// <summary>The budget counts pairs and kids together: the walk stops at the pair beyond it and takes no more kids than it has left.</summary>
    [Fact]
    public void Slots_BudgetEnds()
    {
        var flat = Node(Nums, Ints(1, 0, 2, 0, 3, 0));
        var left = new List<TreeLimit>();
        Assert.Equal([1L, 2L], Keys(TreeNodes.Slots(flat, Nums, null, 2, null, left.Add)));
        Assert.Equal([TreeLimit.Budget], left);

        var root = Node(Kids, new PdfArray([Node(Nums, Ints(1, 0)), Node(Nums, Ints(2, 0)), Node(Nums, Ints(3, 0))]));
        left.Clear();
        // two of the three kids fit the budget; it is spent on them, so the first pair of the first kid is already beyond it
        Assert.Empty(Keys(TreeNodes.Slots(root, Nums, null, 2, null, left.Add)));
        Assert.Equal([TreeLimit.Budget, TreeLimit.Budget], left);

        left.Clear();
        Assert.Equal([1L, 2L, 3L], Keys(TreeNodes.Slots(root, Nums, null, 6, null, left.Add)));
        Assert.Empty(left);
    }

    /// <summary>More kids in one node than the walk takes: the first ones are read, the rest is reported.</summary>
    [Fact]
    public void Slots_KidsOfANodeEnd()
    {
        var leaf = Node(Nums, Ints(1, 0));
        var kids = new PdfArray();
        for (var i = 0; i <= PdfLimits.MaxTreeKids; i++) kids.Add(leaf);
        var left = new List<TreeLimit>();
        Assert.Equal([1L], Keys(TreeNodes.Slots(Node(Kids, kids), Nums, null, PdfLimits.MaxTreeItems, null, left.Add)));
        Assert.Contains(TreeLimit.Kids, left);
        Assert.DoesNotContain(TreeLimit.Budget, left);
    }

    /// <summary>A kid the caller rules out by its /Limits is not gone into; the root is never ruled out.</summary>
    [Fact]
    public void Slots_SkipLeavesKidsOut()
    {
        var low = Node(Names, new PdfArray([new PdfString("a"u8.ToArray()), PdfInteger.Of(1)]));
        low.Set(Limits, Ints(0, 1));
        var high = Node(Names, new PdfArray([new PdfString("z"u8.ToArray()), PdfInteger.Of(2)]));
        high.Set(Limits, Ints(5, 9));
        var root = Node(Kids, new PdfArray([low, high]));
        root.Set(Limits, Ints(0, 1));
        var slots = TreeNodes.Slots(root, Names, null, PdfLimits.MaxTreeItems, node => ((PdfInteger)node.GetArray(Limits)![0]).Value == 0, null).ToList();
        Assert.Equal(2L, ((PdfInteger)Assert.Single(slots).Pairs[1]).Value);
    }

    /// <summary>With a resolver, nodes and arrays are taken as the resolver gives them — also where the dictionary itself would not resolve them.</summary>
    [Fact]
    public void Slots_ResolverIsAsked()
    {
        var leaf = Node(Nums, Ints(7, 70));
        var marker = new PdfString("leaf"u8.ToArray());
        var root = Node(Kids, new PdfArray([marker]));
        Assert.Empty(TreeNodes.Slots(root, Nums, null, PdfLimits.MaxTreeItems, null, null));
        Assert.Equal([7L], Keys(TreeNodes.Slots(root, Nums, value => ReferenceEquals(value, marker) ? leaf : value, PdfLimits.MaxTreeItems, null, null)));
    }

    /// <summary>The chain is the node and its ancestors, the nearest first; a node naming an ancestor or itself as its parent ends it.</summary>
    [Fact]
    public void ParentChain_NearestFirst_AndALoopEnds()
    {
        var top = new PdfDictionary();
        var middle = Node(PdfName.Parent, top);
        var widget = Node(PdfName.Parent, middle);
        Assert.Equal([widget, middle, top], ParentChain.Of(widget));

        top.Set(PdfName.Parent, widget);
        Assert.Equal([widget, middle, top], ParentChain.Of(widget));

        var alone = new PdfDictionary();
        alone.Set(PdfName.Parent, alone);
        Assert.Equal([alone], ParentChain.Of(alone));
    }

    /// <summary>A chain longer than the limit ends at the limit.</summary>
    [Fact]
    public void ParentChain_EndsAtTheLimit()
    {
        var node = new PdfDictionary();
        var start = node;
        for (var i = 0; i < PdfLimits.MaxParentChain + 10; i++)
        {
            var parent = new PdfDictionary();
            node.Set(PdfName.Parent, parent);
            node = parent;
        }
        Assert.Equal(PdfLimits.MaxParentChain, ParentChain.Of(start).Count());
    }

    /// <summary>The parent as the resolver gives it — the caller that reads another revision of the file resolves the reference there.</summary>
    [Fact]
    public void ParentChain_ResolverIsAsked()
    {
        var other = new PdfDictionary();
        var stored = new PdfDictionary();
        var node = Node(PdfName.Parent, stored);
        Assert.Equal([node, other], ParentChain.Of(node, value => ReferenceEquals(value, stored) ? other : value));
        Assert.Equal([node], ParentChain.Of(node, _ => null));
    }

    /// <summary>
    /// The value of the nearest node that has the entry: the node itself before its parent; a missing entry and the null object pass the
    /// question on; a loop without the entry ends without a value.
    /// </summary>
    [Fact]
    public void ParentChain_Value_NearestNodeThatHasIt()
    {
        var top = Node(Ft, PdfName.Get("Tx"));
        var middle = Node(PdfName.Parent, top);
        var widget = Node(PdfName.Parent, middle);
        Assert.Equal("Tx", ((PdfName)ParentChain.Value(widget, Ft)!).Value);

        widget.Set(Ft, PdfNull.Instance);
        Assert.Equal("Tx", ((PdfName)ParentChain.Value(widget, Ft)!).Value);

        middle.Set(Ft, PdfName.Get("Btn"));
        Assert.Equal("Btn", ((PdfName)ParentChain.Value(widget, Ft)!).Value);

        widget.Set(Ft, PdfName.Get("Ch"));
        Assert.Equal("Ch", ((PdfName)ParentChain.Value(widget, Ft)!).Value);

        var a = new PdfDictionary();
        var b = Node(PdfName.Parent, a);
        a.Set(PdfName.Parent, b);
        Assert.Null(ParentChain.Value(a, Ft));
    }

    /// <summary>
    /// Where a chain closes into a circle: the node its last node names as parent — itself, or a node further down; none where the chain
    /// ends.
    /// </summary>
    [Fact]
    public void ParentChain_Closing_NamesTheNodeTheCircleReturnsTo()
    {
        var top = new PdfDictionary();
        var middle = Node(PdfName.Parent, top);
        var widget = Node(PdfName.Parent, middle);
        Assert.Null(ParentChain.Closing(widget));
        Assert.Null(ParentChain.Closing(top));

        top.Set(PdfName.Parent, middle);
        Assert.Same(middle, ParentChain.Closing(widget));
        Assert.Same(middle, ParentChain.Closing(middle));

        var alone = new PdfDictionary();
        alone.Set(PdfName.Parent, alone);
        Assert.Same(alone, ParentChain.Closing(alone));
    }

    /// <summary>
    /// The full name of a field: the names up the parents, the topmost first, a node without a name adding nothing; in a circle each node
    /// once and the node at which it closes once more in front — a name with a point, as of a field within another field.
    /// </summary>
    [Fact]
    public void FieldFullName_ThroughTheParents_AndInACircle()
    {
        static PdfDictionary Named(string name)
        {
            var field = new PdfDictionary();
            field.Set(PdfName.Get("T"), new PdfString(System.Text.Encoding.ASCII.GetBytes(name)));
            return field;
        }
        var top = Named("Adresse");
        var group = new PdfDictionary();
        group.Set(PdfName.Parent, top);
        var field = Named("Ort");
        field.Set(PdfName.Parent, group);
        Assert.Equal("Adresse.Ort", PdfKnead.Core.Pdf.Editing.FormField.FullName(field));
        Assert.Equal("Adresse", PdfKnead.Core.Pdf.Editing.FormField.FullName(group));
        Assert.Equal("", PdfKnead.Core.Pdf.Editing.FormField.FullName(new PdfDictionary()));

        var self = Named("0");
        self.Set(PdfName.Parent, self);
        var kid = Named("2");
        kid.Set(PdfName.Parent, self);
        Assert.Equal("0.0", PdfKnead.Core.Pdf.Editing.FormField.FullName(self));
        Assert.Equal("0.0.2", PdfKnead.Core.Pdf.Editing.FormField.FullName(kid));

        top.Set(PdfName.Parent, field);   // Adresse → Ort → (group) → Adresse
        Assert.Equal("Ort.Adresse.Ort", PdfKnead.Core.Pdf.Editing.FormField.FullName(field));
    }

    /// <summary>The flags as the annotation gives them: no /F is no flag, and <see cref="AnnotationFlagSet.Given"/> tells the two apart.</summary>
    [Fact]
    public void AnnotationFlags_ReadAndWritten()
    {
        var annot = new PdfDictionary();
        Assert.Null(AnnotationFlagSet.Given(annot));
        Assert.Equal(AnnotationFlags.None, AnnotationFlagSet.Of(annot));

        annot.Set(PdfName.F, PdfInteger.Of(4 + 64 + 512));
        Assert.Equal(AnnotationFlags.Print | AnnotationFlags.ReadOnly | AnnotationFlags.LockedContents, AnnotationFlagSet.Given(annot));
        Assert.Equal(580, (AnnotationFlags.Print | AnnotationFlags.ReadOnly | AnnotationFlags.LockedContents).ToPdf().Value);

        // a bit the type does not name stays through reading and writing
        annot.Set(PdfName.F, PdfInteger.Of(4 + 4096));
        Assert.Equal(4100, AnnotationFlagSet.Of(annot).ToPdf().Value);
    }

    /// <summary>The bits have the values of the format: bit position n of the table of annotation flags is 2 to the power of n − 1.</summary>
    [Fact]
    public void AnnotationFlags_BitsOfTheFormat()
    {
        AnnotationFlags[] inOrder =
        [
            AnnotationFlags.Invisible, AnnotationFlags.Hidden, AnnotationFlags.Print, AnnotationFlags.NoZoom, AnnotationFlags.NoRotate,
            AnnotationFlags.NoView, AnnotationFlags.ReadOnly, AnnotationFlags.Locked, AnnotationFlags.ToggleNoView, AnnotationFlags.LockedContents,
        ];
        for (var position = 1; position <= inOrder.Length; position++) Assert.Equal(1L << (position - 1), (long)inOrder[position - 1]);
    }

    /// <summary>Shown on screen unless Hidden or NoView; printed with Print unless Hidden — NoView with Print is printed and not shown.</summary>
    [Theory]
    [InlineData(AnnotationFlags.None, false, false)]
    [InlineData(AnnotationFlags.Print, false, true)]
    [InlineData(AnnotationFlags.Hidden, true, false)]
    [InlineData(AnnotationFlags.Hidden | AnnotationFlags.Print, true, false)]
    [InlineData(AnnotationFlags.NoView, true, false)]
    [InlineData(AnnotationFlags.NoView | AnnotationFlags.Print, true, true)]
    [InlineData(AnnotationFlags.Invisible | AnnotationFlags.ReadOnly | AnnotationFlags.Locked, false, false)]
    public void AnnotationFlags_ScreenAndPrint(AnnotationFlags flags, bool hiddenOnScreen, bool printed)
    {
        Assert.Equal(hiddenOnScreen, flags.HiddenOnScreen());
        Assert.Equal(printed, flags.Printed());
        Assert.Equal(flags != AnnotationFlags.None, flags.Any(flags));
        Assert.False(flags.Any(AnnotationFlags.NoZoom));
    }

    /// <summary>As PDF/A asks for the flags: Print set, Invisible, Hidden, NoView and ToggleNoView cleared, every other flag as it was.</summary>
    [Fact]
    public void AnnotationFlags_AsPdfAAsksForThem()
    {
        var given = AnnotationFlags.Invisible | AnnotationFlags.Hidden | AnnotationFlags.NoView | AnnotationFlags.ToggleNoView
            | AnnotationFlags.NoRotate | AnnotationFlags.Locked;
        Assert.Equal(AnnotationFlags.Print | AnnotationFlags.NoRotate | AnnotationFlags.Locked, PdfAParts.Printable(given));
        Assert.Equal(AnnotationFlags.Print, PdfAParts.Printable(AnnotationFlags.None));
        Assert.True(PdfAParts.Printable(given).Printed());
        Assert.False(PdfAParts.Printable(given).HiddenOnScreen());
    }
}
