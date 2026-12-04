using System;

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
}
