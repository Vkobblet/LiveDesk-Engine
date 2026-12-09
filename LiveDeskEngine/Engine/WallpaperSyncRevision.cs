namespace LiveDeskEngine.Engine;

// The WPF dispatcher owns requests, but an older request can resume after an await.
internal sealed class WallpaperSyncRevision
{
    internal ulong Current { get; private set; }

    internal void Supersede() => Current++;

    internal bool IsCurrent(ulong revision) => revision == Current;
}
