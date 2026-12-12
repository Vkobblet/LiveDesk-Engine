using System.Drawing;

namespace LiveDeskEngine.Engine;

internal readonly record struct WallpaperPlayback(bool Paused, bool Suspend)
{
    internal const string MemoryLimitMessage =
        "Достигнут лимит памяти. Нажмите «Продолжить» в трее. / Wallpaper memory limit reached. Select Resume in the tray.";

    internal static string? RequestStatus(bool memoryPaused, string? status) =>
        memoryPaused ? MemoryLimitMessage : status;

    internal static (bool MemoryPaused, bool RetryBlocked, bool Reconcile) PauseRequest(
        bool requestPause, bool memoryPaused, bool retryBlocked) =>
        !requestPause && memoryPaused ? (false, false, true) : (memoryPaused, retryBlocked, false);

    internal static WallpaperPlayback ForOutput(bool testing, bool globalPause, bool covered, bool locked, bool displayOff, bool sleeping)
    {
        if (testing) return default;
        bool suspend = locked || displayOff || sleeping;
        // A covered desktop can be revealed in the next compositor frame. Keep its browser surface visible.
        return new(globalPause || covered || suspend, suspend);
    }

    internal static bool DesktopOwnerChanged(uint previous, uint current) => previous != 0 && current != 0 && previous != current;

    internal static bool Covered(Rectangle foreground, Rectangle output, IEnumerable<(Rectangle Bounds, Rectangle WorkingArea)> monitors,
        bool pauseFullscreen, bool pauseCovered)
    {
        bool intersects = false;
        foreach (var monitor in monitors)
        {
            if (!output.IntersectsWith(monitor.Bounds)) continue;
            intersects = true;
            if (!(pauseFullscreen && Fills(foreground, monitor.Bounds) || pauseCovered && Fills(foreground, monitor.WorkingArea)))
                return false;
        }
        return intersects;
    }

    private static bool Fills(Rectangle foreground, Rectangle target) =>
        foreground.Left <= target.Left + 2 && foreground.Top <= target.Top + 2 &&
        foreground.Right >= target.Right - 2 && foreground.Bottom >= target.Bottom - 2;
}
