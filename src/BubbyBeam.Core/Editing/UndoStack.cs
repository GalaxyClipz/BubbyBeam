namespace BubbyBeam.Core.Editing;

/// <summary>
/// Snapshot-based undo/redo. States must be immutable (records / read-only lists),
/// so storing references is safe and cheap.
/// </summary>
public sealed class UndoStack<T> where T : class
{
    private readonly LinkedList<T> _undo = new();
    private readonly Stack<T> _redo = new();

    public UndoStack(int capacity = 200)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        Capacity = capacity;
    }

    public int Capacity { get; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;

    public event EventHandler? Changed;

    /// <summary>Record <paramref name="before"/> as the state to return to. Clears redo.</summary>
    public void Push(T before)
    {
        ArgumentNullException.ThrowIfNull(before);
        _undo.AddLast(before);
        while (_undo.Count > Capacity) _undo.RemoveFirst();
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Returns the previous state, remembering <paramref name="current"/> for redo.</summary>
    public T? Undo(T current)
    {
        if (_undo.Count == 0) return null;
        var prev = _undo.Last!.Value;
        _undo.RemoveLast();
        _redo.Push(current);
        Changed?.Invoke(this, EventArgs.Empty);
        return prev;
    }

    public T? Redo(T current)
    {
        if (_redo.Count == 0) return null;
        var next = _redo.Pop();
        _undo.AddLast(current);
        while (_undo.Count > Capacity) _undo.RemoveFirst();
        Changed?.Invoke(this, EventArgs.Empty);
        return next;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
