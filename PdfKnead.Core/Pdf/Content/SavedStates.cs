namespace PdfKnead.Core.Pdf.Content;

/// <summary>
/// What the q operators of one content stream saved, for a reader that follows a part of the graphics state through q and Q the way
/// the display does: up to <see cref="PdfLimits.MaxGraphicsStateDepth"/> states. A q beyond the limit saves nothing and takes its
/// own Q with it, so every Q below still restores the state of its own q. Passing the q over and letting its Q take a state all the
/// same restores one level too far from there on, and a reader that counts differently from the display tells fonts, colours and
/// positions the display does not use (docs/FEHLERGEDAECHTNIS.md, No. 1357 and No. 1359).
/// </summary>
/// <typeparam name="T">The followed part of the state.</typeparam>
internal sealed class SavedStates<T>
{
    private readonly Stack<T> _saved = new();
    private int _unsaved;   // q operators passed over at the limit and not closed yet

    /// <summary>The states saved and not restored yet.</summary>
    public int Count => _saved.Count;

    /// <summary>The operator q: saves the state, or counts the q as passed over at the limit.</summary>
    /// <param name="state">The state to save.</param>
    /// <returns>Whether the state was saved.</returns>
    public bool Save(T state)
    {
        if (_saved.Count < PdfLimits.MaxGraphicsStateDepth)
        {
            _saved.Push(state);
            return true;
        }
        _unsaved++;
        return false;
    }

    /// <summary>The operator Q: gives back what its q saved.</summary>
    /// <param name="state">The saved state; the default value when nothing is restored.</param>
    /// <returns>False when its q saved nothing (passed over at the limit) or no q is open: the state stays as it is.</returns>
    public bool TryRestore(out T state)
    {
        if (_unsaved > 0)
        {
            _unsaved--;
            state = default!;
            return false;
        }
        return _saved.TryPop(out state!);
    }
}
