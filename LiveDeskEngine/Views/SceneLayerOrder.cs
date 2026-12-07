using System;
using System.Collections.ObjectModel;

namespace LiveDeskEngine.Views;

internal static class SceneLayerOrder
{
    internal static int DestinationIndex(int sourceIndex, int targetIndex, bool afterTarget, int count)
    {
        if (count < 1) throw new ArgumentOutOfRangeException(nameof(count));
        if (sourceIndex < 0 || sourceIndex >= count) throw new ArgumentOutOfRangeException(nameof(sourceIndex));
        if (targetIndex < -1 || targetIndex >= count) throw new ArgumentOutOfRangeException(nameof(targetIndex));

        int insertionIndex = targetIndex < 0 ? count : targetIndex + (afterTarget ? 1 : 0);
        if (insertionIndex > sourceIndex) insertionIndex--;
        return Math.Clamp(insertionIndex, 0, count - 1);
    }

    internal static bool Move<T>(ObservableCollection<T> items, int from, int to, Action record)
    {
        if (from < 0 || from >= items.Count || to < 0 || to >= items.Count || from == to) return false;
        record();
        items.Move(from, to);
        return true;
    }
}
