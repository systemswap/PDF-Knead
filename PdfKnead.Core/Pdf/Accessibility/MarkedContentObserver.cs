using PdfKnead.Core.Pdf.Content;
using PdfKnead.Core.Pdf.Graphics;
using PdfKnead.Core.Pdf.Objects;

namespace PdfKnead.Core.Pdf.Accessibility;

/// <summary>
/// Follows the marked content of a page while its content is processed (ISO 32000-2, 14.6): which MCID of the page's own content is open
/// and whether the content lies inside an artifact. The MCIDs of a form XObject, a soft mask or a pattern cell are their own and do not
/// count for the page; what such a stream leaves open ends with it. The base of the observers that measure or read marked content.
/// </summary>
internal abstract class MarkedContentObserver : IContentObserver
{
    private static readonly PdfName Mcid = PdfName.Get("MCID"), Artifact = PdfName.Get("Artifact");

    private readonly List<(int? Mcid, int Depth, bool Artifact)> _marks = [];
    private readonly Stack<int> _formStarts = new();
    private int _formDepth;

    /// <summary>The MCID of the page's own content open now (the innermost), null if none.</summary>
    protected int? Current
    {
        get
        {
            for (var i = _marks.Count - 1; i >= 0; i--)
                if (_marks[i] is { Depth: 0, Mcid: { } mcid }) return mcid;
            return null;
        }
    }

    /// <summary>Whether the content lies inside /Artifact marked content, also that of a form.</summary>
    protected bool InArtifact => _marks.Any(m => m.Artifact);

    /// <summary>How many marked-content operators were seen so far: it changes wherever a marked content begins or ends.</summary>
    protected int Marks { get; private set; }

    public void MarkedContent(int op, PdfName tag, PdfDictionary? properties)
    {
        Marks++;
        _marks.Add((properties?.Get(Mcid) is PdfInteger { Value: >= 0 and <= int.MaxValue } id ? (int)id.Value : null, _formDepth, tag == Artifact));
    }

    public void EndMarkedContent(int op)
    {
        Marks++;
        // an EMC closes only what its own stream opened
        if (_marks.Count > (_formStarts.Count > 0 ? _formStarts.Peek() : 0)) _marks.RemoveAt(_marks.Count - 1);
    }

    public abstract void Glyph(int op, int element, int start, int length, RectD cell, RectD ink, Matrix cellToPage, double advance, double fontSize,
        double horizontalScale, bool vertical, Matrix textToPage, string? text, bool hidden, bool invisible);

    public abstract void Path(int op, RectD bounds, Matrix ctm, bool hidden);

    public abstract void Image(int op, Matrix imageToPage, PdfStream? stream, InlineImage? inline, PdfDictionary? resources, bool hidden);

    public abstract void Shading(int op, RectD bounds, Matrix ctm, bool hidden);

    public void BeginForm(int op, PdfStream form, Matrix formToPage, bool hidden) => Enter();

    public void BeginSoftMask(int op, PdfStream group, Matrix groupToPage) => Enter();

    public void BeginPatternCell(int op, bool stroke, PdfStream pattern, Matrix cellToPage) => Enter();

    public void EndForm()
    {
        if (_formStarts.Count == 0) return;
        var start = _formStarts.Pop();
        if (_marks.Count > start) _marks.RemoveRange(start, _marks.Count - start);   // what the form left open ends with it
        _formDepth--;
    }

    private void Enter()
    {
        _formStarts.Push(_marks.Count);
        _formDepth++;
    }
}
