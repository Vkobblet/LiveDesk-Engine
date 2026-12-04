using System;
using System.Collections.Generic;

namespace LiveDeskEngine.Views;

internal sealed class SceneHistory<T> where T : class
{
    private readonly Func<T, T> clone;
    private readonly int capacity;
    private readonly List<T> undo = [];
    private readonly List<T> redo = [];

    internal SceneHistory(Func<T, T> clone, int capacity = 100)
    {
        this.clone = clone ?? throw new ArgumentNullException(nameof(clone));
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        this.capacity = capacity;
    }

    internal bool CanUndo => undo.Count > 0;
    internal bool CanRedo => redo.Count > 0;

    internal void Record(T state)
    {
        undo.Add(clone(state));
        Trim(undo);
        redo.Clear();
    }

    internal T Undo(T current)
    {
        if (!CanUndo) throw new InvalidOperationException("There is no scene change to undo.");
        redo.Add(clone(current));
        T state = undo[^1];
        undo.RemoveAt(undo.Count - 1);
        return clone(state);
    }

    internal T Redo(T current)
    {
        if (!CanRedo) throw new InvalidOperationException("There is no scene change to redo.");
        undo.Add(clone(current));
        Trim(undo);
        T state = redo[^1];
        redo.RemoveAt(redo.Count - 1);
        return clone(state);
    }

    internal void Clear()
    {
        undo.Clear();
        redo.Clear();
    }

    private void Trim(List<T> states)
    {
        if (states.Count > capacity) states.RemoveAt(0);
    }
}
