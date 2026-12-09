using System.Drawing;

namespace LiveDeskEngine.Engine;

internal static class DesktopProbe
{
    internal static readonly TimeSpan EnvironmentTimeout = TimeSpan.FromSeconds(20);
    internal static readonly TimeSpan SurfaceTimeout = TimeSpan.FromSeconds(32);
    internal static long ReadyTimeoutMilliseconds =>
        (long)(EnvironmentTimeout + SurfaceTimeout + TimeSpan.FromSeconds(3)).TotalMilliseconds;

    internal readonly record struct Target(string DeviceName, Rectangle Bounds)
    {
        internal bool Matches(Target? current) => current is { } display &&
            StringComparer.OrdinalIgnoreCase.Equals(DeviceName, display.DeviceName) && Bounds == display.Bounds;
    }

    internal static void SaveReport(string path, string content)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, content);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
