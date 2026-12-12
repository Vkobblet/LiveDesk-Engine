using System.IO.Compression;
using System.Collections.ObjectModel;
using LiveDeskEngine.Library;
using LiveDeskEngine.Engine;
using LiveDeskEngine.Views;
using System.Drawing;
using System.Buffers.Binary;
using System.Text;

static void Check(bool condition, string description)
{
    if (!condition) throw new Exception("FAIL " + description);
    Console.WriteLine("PASS " + description);
}

static async Task Reject(Func<Task> action, string description)
{
    try { await action(); }
    catch (InvalidDataException) { Check(true, description); return; }
    Check(false, description);
}

if (args is ["--benchmark-library"])
{
    LibraryLookupBenchmark.Run();
    return;
}

var layerHistory = new SceneHistory<(List<string> Layers, int Selection)>(
    state => (state.Layers.ToList(), state.Selection), capacity: 2);
var layerList = new List<string> { "wallpaper", "clock" };
layerHistory.Record((layerList, 0));
layerList.Reverse();
var previousLayers = layerHistory.Undo((layerList, 1));
Check(previousLayers.Layers.SequenceEqual(new[] { "wallpaper", "clock" }) && previousLayers.Selection == 0,
    "Layer list undo restores the captured order and selection");
layerList.Clear();
var reordered = layerHistory.Redo(previousLayers);
Check(reordered.Layers.SequenceEqual(new[] { "clock", "wallpaper" }) && reordered.Selection == 1,
    "Layer list redo restores a snapshot independent of later changes");
layerHistory.Record(previousLayers);
layerHistory.Record(reordered);
layerHistory.Record((new List<string> { "clock" }, 0));
layerHistory.Undo((new List<string>(), -1));
var lastRetained = layerHistory.Undo((new List<string> { "clock" }, 0));
Check(!layerHistory.CanUndo && layerHistory.CanRedo && lastRetained.Layers.SequenceEqual(reordered.Layers),
    "Layer list history discards the oldest snapshot when it exceeds capacity");
layerHistory.Record(reordered);
Check(!layerHistory.CanRedo, "A new layer list edit invalidates redo");
layerHistory.Clear();
Check(!layerHistory.CanUndo && !layerHistory.CanRedo, "Opening a project can clear both layer history stacks");

var dragLayers = new ObservableCollection<string> { "A", "B", "C", "D" };
var dragHistory = new SceneHistory<(string[] Layers, int Selection)>(state => (state.Layers.ToArray(), state.Selection));
int capturedMoves = 0;
bool DropLayer(int source, int target, bool after)
{
    int destination = SceneLayerOrder.DestinationIndex(source, target, after, dragLayers.Count);
    return SceneLayerOrder.Move(dragLayers, source, destination, () =>
    {
        capturedMoves++;
        dragHistory.Record((dragLayers.ToArray(), source));
    });
}
Check(DropLayer(3, 0, false) && dragLayers.SequenceEqual(new[] { "D", "A", "B", "C" }),
    "Layer drop above an earlier row moves upward");
Check(DropLayer(0, 1, true) && dragLayers.SequenceEqual(new[] { "A", "D", "B", "C" }),
    "Layer drop below a later row moves downward");
Check(DropLayer(1, -1, false) && dragLayers.SequenceEqual(new[] { "A", "B", "C", "D" }),
    "Layer drop inside the list after the rows moves to the end");
var beforeDrop = dragHistory.Undo((dragLayers.ToArray(), 3));
Check(beforeDrop.Layers.SequenceEqual(new[] { "A", "D", "B", "C" }) && beforeDrop.Selection == 1,
    "Layer drop Undo restores the prior order and selection in one step");
Check(!DropLayer(3, 3, false) && !DropLayer(3, 2, true) &&
    !SceneLayerOrder.Move(dragLayers, 1, dragLayers.Count, () => capturedMoves++) &&
    capturedMoves == 3 && dragHistory.CanRedo,
    "Self drop, adjacent no-op and invalid destination do not record history or clear Redo");
var afterDrop = dragHistory.Redo(beforeDrop);
Check(afterDrop.Layers.SequenceEqual(new[] { "A", "B", "C", "D" }) && afterDrop.Selection == 3,
    "Layer drop Redo restores the final order and selection");

var syncRevision = new WallpaperSyncRevision();
var firstAttempt = syncRevision.Current;
var previousOutput = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
async Task<bool> IsStillCurrentAfterLoad(ulong revision)
{
    await previousOutput.Task;
    return syncRevision.IsCurrent(revision);
}
var staleResult = IsStillCurrentAfterLoad(firstAttempt);
syncRevision.Supersede();
var newerAttempt = syncRevision.Current;
var currentResult = IsStillCurrentAfterLoad(newerAttempt);
previousOutput.SetResult(true);
Check(!await staleResult && await currentResult,
    "A later wallpaper request rejects the superseded asynchronous result, but accepts its own");
syncRevision.Supersede();
Check(!syncRevision.IsCurrent(firstAttempt) && !syncRevision.IsCurrent(newerAttempt) &&
      syncRevision.IsCurrent(syncRevision.Current),
    "Clearing or restarting invalidates all previously captured output requests");

var startupScope = new WallpaperSyncRevision();
var stalledSurface = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
WallpaperSyncRevision.ObserveFault(stalledSurface.Task);
var pendingStartup = startupScope.Capture().WaitAsync(stalledSurface.Task, TimeSpan.FromMinutes(1));
Check(!pendingStartup.IsCompleted, "The original wallpaper startup is waiting for its own surface");
startupScope.Supersede();
static async Task<bool> WaitWasCancelled(Task wait)
{
    try { await wait.WaitAsync(TimeSpan.FromSeconds(5)); }
    catch (OperationCanceledException) { return true; }
    return false;
}
Check(await WaitWasCancelled(pendingStartup) && !stalledSurface.Task.IsCompleted,
    "Apply or Clear releases the obsolete startup wait before its surface completes");
var replacementSurface = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var replacementStartup = startupScope.Capture().WaitAsync(replacementSurface.Task, TimeSpan.FromMinutes(1));
replacementSurface.SetResult();
await replacementStartup.WaitAsync(TimeSpan.FromSeconds(5));
Check(!stalledSurface.Task.IsCompleted && replacementStartup.IsCompletedSuccessfully,
    "A replacement wallpaper can finish without waiting for the old surface");
stalledSurface.SetException(new IOException("old wallpaper fails after supersession"));
Check(replacementStartup.IsCompletedSuccessfully && startupScope.IsCurrent(startupScope.Current),
    "Late failure of an obsolete surface cannot change the completed replacement wait");

var sharedEnvironment = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
var oldEnvironmentWait = startupScope.Capture().WaitAsync(sharedEnvironment.Task, TimeSpan.FromMinutes(1));
startupScope.Supersede();
Check(await WaitWasCancelled(oldEnvironmentWait) && !sharedEnvironment.Task.IsCompleted,
    "Superseding an environment wait does not cancel shared initialization");
var newEnvironmentWait = startupScope.Capture().WaitAsync(sharedEnvironment.Task, TimeSpan.FromMinutes(1));
sharedEnvironment.SetResult("same runtime");
await newEnvironmentWait.WaitAsync(TimeSpan.FromSeconds(5));
Check(await sharedEnvironment.Task == "same runtime",
    "The replacement wait can reuse the pending shared WebView2 initialization");

var absentRuntime = WebView2Registration.Classify(null);
var validRuntime = WebView2Registration.Classify("140.0.7339.3");
var unknownRuntime = new WebView2Registration.Reading(WebView2Registration.Status.Unknown);
Check(new object?[] { null, "", "0.0.0.0" }.All(raw =>
        WebView2Registration.Classify(raw).State == WebView2Registration.Status.Absent),
    "Missing, empty and zero WebView2 versions are not registrations");
Check(new object[] { 137, "137", "137.0.0", "abc", " 137.0.0.1", "137.0.0.1\n", "137.0.+0.1" }.All(raw =>
        WebView2Registration.Classify(raw).State == WebView2Registration.Status.Unknown),
    "Malformed or non-string WebView2 versions remain unknown");
Check(validRuntime.State == WebView2Registration.Status.Registered && validRuntime.Version == new Version(140, 0, 7339, 3),
    "WebView2 detection retains a valid nonzero four-part version");
var registrationCases = new (WebView2Registration.Reading Machine, WebView2Registration.Reading User,
    WebView2Registration.Status Expected)[]
{
    (validRuntime, absentRuntime, WebView2Registration.Status.Registered),
    (absentRuntime, validRuntime, WebView2Registration.Status.Registered),
    (validRuntime, validRuntime, WebView2Registration.Status.Registered),
    (validRuntime, unknownRuntime, WebView2Registration.Status.Registered),
    (unknownRuntime, validRuntime, WebView2Registration.Status.Registered),
    (absentRuntime, unknownRuntime, WebView2Registration.Status.Unknown),
    (unknownRuntime, absentRuntime, WebView2Registration.Status.Unknown),
    (unknownRuntime, unknownRuntime, WebView2Registration.Status.Unknown),
    (absentRuntime, absentRuntime, WebView2Registration.Status.Absent)
};
Check(registrationCases.All(row => WebView2Registration.Combine(row.Machine, row.User) == row.Expected),
    "WebView2 combines all nine machine and user registration states");
if (OperatingSystem.IsWindows())
{
    var scopes = WebView2Registration.Read();
    Check(!string.IsNullOrEmpty(WebView2Registration.Describe(scopes.Machine)) &&
          !string.IsNullOrEmpty(WebView2Registration.Describe(scopes.User)),
        "Windows runner can obtain a read-only WebView2 report without assuming installed state");
}

var probeDisplay = new DesktopProbe.Target("display-primary", new Rectangle(-1920, 0, 1920, 1080));
Check(probeDisplay.Matches(new("DISPLAY-PRIMARY", probeDisplay.Bounds)) &&
      !probeDisplay.Matches(new("display-other", probeDisplay.Bounds)),
    "Desktop pixel checks distinguish the named primary display from another at identical coordinates");
Check(!probeDisplay.Matches(new("display-primary", new Rectangle(0, 0, 1920, 1080))) &&
      !probeDisplay.Matches(new("display-primary", new Rectangle(-1920, 0, 1920, 1200))) &&
      !probeDisplay.Matches(null),
    "Desktop pixel checks reject a moved, resized or missing display");
Check(DesktopProbe.ReadyTimeoutMilliseconds > (DesktopProbe.EnvironmentTimeout + DesktopProbe.SurfaceTimeout).TotalMilliseconds &&
      DesktopProbe.ReadyTimeoutMilliseconds < 60_000,
    "The desktop test covers both native startup stages within a bounded wait");

var diagnosticDirectory = Directory.CreateTempSubdirectory("livedesk-log-");
try
{
    string probeReport = Path.Combine(diagnosticDirectory.FullName, "desktop-test.txt");
    DesktopProbe.SaveReport(probeReport, "previous complete run");
    DesktopProbe.SaveReport(probeReport, "new interrupted run");
    Check(File.ReadAllText(probeReport) == "new interrupted run" &&
          !Directory.EnumerateFiles(diagnosticDirectory.FullName, "*.tmp").Any(),
        "A fresh partial desktop report replaces the previous report without leaving a temporary file");
    string reportCollision = Path.Combine(diagnosticDirectory.FullName, "report-collision");
    Directory.CreateDirectory(reportCollision);
    bool writeFailed = false;
    try { DesktopProbe.SaveReport(reportCollision, "do not replace directory"); }
    catch (IOException) { writeFailed = true; }
    catch (UnauthorizedAccessException) { writeFailed = true; }
    Check(writeFailed && Directory.Exists(reportCollision) &&
          !Directory.EnumerateFiles(diagnosticDirectory.FullName, "*.tmp").Any(),
        "A desktop report replacement failure preserves the destination and clears the temporary file");
    var log = new SceneLog(diagnosticDirectory.FullName);
    var report = new StringBuilder("initial diagnostics");
    log.AppendSnapshot(report);
    Check(report.ToString() == "initial diagnostics", "Export skips logs that have not yet been created");
    log.Write("previous event");
    using (var old = new FileStream(log.Path, FileMode.Open, FileAccess.Write))
        old.SetLength(1048577);
    log.Write("current event");
    using (var writer = new FileStream(log.Path, FileMode.Open, FileAccess.Write, FileShare.Read))
        log.AppendSnapshot(report);
    string snapshot = report.ToString();
    int previous = snapshot.IndexOf("previous event", StringComparison.Ordinal);
    Check(previous >= 0 && snapshot.IndexOf("current event", StringComparison.Ordinal) > previous,
        "Export reads rotated and active logs in order while an external writer is open");
    SceneLog.AppendFile(report, diagnosticDirectory.FullName);
    Check(report.ToString().Contains("Не удалось прочитать журнал") && report.ToString().Contains("current event"),
        "Export reports a read error without discarding the rest of the diagnostic report");
}
finally
{
    diagnosticDirectory.Delete(recursive: true);
}

int cleanupCount = 0;
using (var editor = new LiveDeskEngine.Views.ExclusiveOperation(() => cleanupCount++))
{
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var sawCancel = false;
    var active = editor.Run(async token =>
    {
        using var registration = token.Register(() => sawCancel = true);
        await gate.Task;
        token.ThrowIfCancellationRequested();
    });
    await editor.Run(_ => throw new Exception("Overlapping editor command ran"));
    editor.Dispose();
    var drained = editor.WhenIdle;
    Check(!drained.IsCompleted, "Shutdown keeps the dispatcher and database available to pending cleanup");
    Check(sawCancel && cleanupCount == 0, "Editor close cancels the command and preserves its workspace until the last writer exits");
    gate.SetResult();
    await Task.WhenAll(active, drained);
    await editor.Run(_ => throw new Exception("Closed editor accepted a command"));
}
Check(cleanupCount == 1, "Editor cleans its workspace once after cancellation");

int faultCleanupCount = 0;
using (var operation = new LiveDeskEngine.Views.ExclusiveOperation(() => faultCleanupCount++))
{
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var running = operation.Run(async _ =>
    {
        await gate.Task;
        throw new InvalidOperationException("synthetic background failure");
    });
    operation.Dispose();
    Task drained = operation.WhenIdle;
    Check(!drained.IsCompleted, "Faulting operation remains tracked until it exits");
    gate.SetResult();
    try
    {
        await running;
        throw new Exception("Background failure was suppressed.");
    }
    catch (InvalidOperationException error) when (error.Message == "synthetic background failure") { }
    await drained;
    Check(faultCleanupCount == 1, "Faulting operation releases the shutdown wait and cleans up once");
}

var recovery = new RendererRecoveryBudget();
var firstRenderer = new object();
Check(!recovery.RecordFailure(firstRenderer) && !recovery.RecordFailure(firstRenderer) && recovery.Failures == 1,
    "Repeated observation of one failed renderer consumes one recovery attempt");
Check(!recovery.RecordFailure(new object()) && recovery.RecordFailure(new object()) && recovery.Failures == 3,
    "Three distinct renderer failures exhaust automatic recovery even after successful starts");
recovery.Reset();
var releasedRenderer = RecordTemporaryFailure(recovery);
GC.Collect();
GC.WaitForPendingFinalizers();
GC.Collect();
Check(!releasedRenderer.IsAlive && recovery.Failures == 1, "Closed renderers can be collected without resetting the crash budget");
recovery.Reset();
Check(recovery.Failures == 0 && !recovery.RecordFailure(new object()), "Manual recovery resets the renderer failure budget");

for (int cycle = 0; cycle < 100; cycle++)
{
    if (WallpaperPlayback.ForOutput(false, false, true, false, false, false) != new WallpaperPlayback(true, false) ||
        WallpaperPlayback.ForOutput(false, false, false, false, false, false) != default)
        throw new Exception($"Coverage transition {cycle} incorrectly suspended or stopped playback.");
}
Check(true, "100 logical cover/reveal cycles pause without suspending the display surface");
Check(WallpaperPlayback.ForOutput(false, true, false, false, false, false) == new WallpaperPlayback(true, false),
    "Battery, manual and per-app pause retain the last frame");
Check(WallpaperPlayback.ForOutput(false, false, false, true, false, false).Suspend &&
    WallpaperPlayback.ForOutput(false, false, false, false, true, false).Suspend &&
    WallpaperPlayback.ForOutput(false, false, false, false, false, true).Suspend &&
    !WallpaperPlayback.ForOutput(true, true, true, true, true, true).Suspend, "Lock, display-off and sleep retain deep suspension");
Check(new string?[] { null, "Apply queued", "Restart queued", "Renderer ready", "Previous failure" }.All(status =>
    WallpaperPlayback.RequestStatus(true, status) == WallpaperPlayback.MemoryLimitMessage &&
    WallpaperPlayback.RequestStatus(false, status) == status),
    "Memory pause takes precedence over wallpaper request feedback until resumed");
Check(WallpaperPlayback.PauseRequest(false, true, true) == (false, false, true) &&
    WallpaperPlayback.PauseRequest(false, true, false) == (false, false, true) &&
    WallpaperPlayback.PauseRequest(true, true, true) == (true, true, false) &&
    WallpaperPlayback.PauseRequest(false, false, true) == (false, true, false),
    "Explicit memory-pause Resume releases exhausted retries without granting a general bypass");
Check(!WallpaperPlayback.DesktopOwnerChanged(73, 73) && !WallpaperPlayback.DesktopOwnerChanged(73, 0) &&
    WallpaperPlayback.DesktopOwnerChanged(73, 74), "Only a verified Explorer PID change resets the desktop on TaskbarCreated");

var primary = new Rectangle(0, 0, 1920, 1080);
var secondary = new Rectangle(-1280, 0, 1280, 1024);
var spanningBounds = Rectangle.Union(primary, secondary);
var demo = new Wallpaper("scene", "Scene", "Space", "index.html", true, false);
var assignments = new Dictionary<string, string> { ["dock"] = demo.Id, ["primary"] = demo.Id, ["missing"] = "deleted" };
var connected = new Dictionary<string, Rectangle> { ["primary"] = primary, ["missing"] = secondary };
var partial = DesktopAssignments.Resolve(assignments, connected, spanningBounds, id => id == demo.Id ? demo : null);
Check(partial.Outputs.Count == 1 && partial.Outputs["primary"].Bounds == primary &&
    partial.Notice!.Contains("dock") && partial.Notice.Contains("deleted"), "Disconnected and missing assignments leave the valid monitor active with diagnostics");
connected["dock"] = secondary;
var restoredDisplay = DesktopAssignments.Resolve(assignments, connected, spanningBounds, id => id == demo.Id ? demo : null);
Check(restoredDisplay.Outputs["dock"].Bounds == secondary && assignments.Count == 3, "Reconnecting a display restores its saved wallpaper and negative bounds");
var spanOnly = DesktopAssignments.Resolve(new Dictionary<string, string> { [Store.Span] = demo.Id }, connected, spanningBounds, _ => demo);
Check(spanOnly.Outputs[Store.Span].Bounds == spanningBounds && spanOnly.Notice is null, "Spanning assignment preserves virtual screen bounds");
var manualAssignments = new Dictionary<string, string> { [Store.Span] = demo.Id };
Check(!DesktopAssignments.TrySet(manualAssignments, "unplugged", "next", connected.Keys) &&
    manualAssignments.Count == 1 && manualAssignments[Store.Span] == demo.Id,
    "Applying to an unplugged display preserves the active spanning assignment");
Check(DesktopAssignments.TrySet(manualAssignments, "primary", "next", connected.Keys) &&
    manualAssignments.Count == 1 && manualAssignments["primary"] == "next" &&
    DesktopAssignments.TrySet(manualAssignments, Store.Span, demo.Id, connected.Keys) &&
    manualAssignments.Count == 1 && manualAssignments[Store.Span] == demo.Id,
    "Manual assignments still switch between a connected display and spanning");
Check(DesktopAssignments.TrySet(manualAssignments, "unplugged", "next") &&
    manualAssignments.Count == 1 && manualAssignments["unplugged"] == "next",
    "Scheduled assignments can still be saved for a disconnected display");
var monitors = new[] { (primary, primary with { Height = 1040 }), (secondary, secondary with { Height = 984 }) };
Check(WallpaperPlayback.Covered(primary, primary, monitors, true, false) &&
    !WallpaperPlayback.Covered(primary, secondary, monitors, true, false) &&
    !WallpaperPlayback.Covered(primary, spanningBounds, monitors, true, true) &&
    WallpaperPlayback.Covered(spanningBounds, spanningBounds, monitors, true, false), "Coverage respects separate monitors and partially visible spanning wallpaper");
Check(WallpaperPlayback.Covered(monitors[0].Item2, primary, monitors, false, true) &&
    !WallpaperPlayback.Covered(monitors[0].Item2, primary, monitors, true, false), "Coverage distinguishes a maximized window from fullscreen");
Check(~Crc32.Append(uint.MaxValue, "123456789"u8) == 0xcbf43926u, "Archive CRC-32 matches the standard check vector");

using (var oversizedManifest = new MemoryStream(new byte[4096]))
{
    Check(ArchiveFiles.ReadManifest(oversizedManifest, 12) is null && oversizedManifest.Position == 13,
        "Manifest inspection rejects excess data after reading only one byte beyond the declared size");
}
using (var shortManifest = new MemoryStream(new byte[11]))
    Check(ArchiveFiles.ReadManifest(shortManifest, 12) is null, "Manifest inspection rejects truncated data");
using (var exactManifest = new MemoryStream(new byte[12]))
    Check(ArchiveFiles.ReadManifest(exactManifest, 12) is not null, "Manifest inspection accepts the declared size");

string sandbox = Path.Combine(Path.GetTempPath(), "livedesk-smoke-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(sandbox);

try
{
    string copyPath = Path.Combine(sandbox, "partial-copy.bin");
    await Reject(() => Importer.CopyBounded(new MemoryStream(new byte[11]), copyPath, 10, CancellationToken.None),
        "Bounded copy rejects data beyond its limit");
    Check(!File.Exists(copyPath), "Failed bounded copy removes its partial output");
    using (var cancellation = new CancellationTokenSource())
    using (var source = new CancelOnSecondReadStream(new byte[128 * 1024], cancellation))
    {
        try
        {
            await Importer.CopyBounded(source, copyPath, 128 * 1024, cancellation.Token);
            throw new Exception("Cancelled bounded copy completed.");
        }
        catch (OperationCanceledException)
        {
            Check(!File.Exists(copyPath), "Cancelled bounded copy removes its partially written output");
        }
    }
    byte[] existingCopy = [1, 2, 3];
    File.WriteAllBytes(copyPath, existingCopy);
    try
    {
        await Importer.CopyBounded(new MemoryStream(new byte[1]), copyPath, 10, CancellationToken.None);
        throw new Exception("Bounded copy overwrote an existing file.");
    }
    catch (IOException)
    {
        Check(File.ReadAllBytes(copyPath).SequenceEqual(existingCopy), "Bounded copy preserves an existing destination");
    }
    string id;
    using (var store = new Store(Path.Combine(sandbox, "Data")))
    {
        Check(store.List().Count == 8, "SQLite creates the bundled catalog");
        var importer = new Importer(store);
        string good = Path.Combine(sandbox, "wall.zip");
        using (var zip = ZipFile.Open(good, ZipArchiveMode.Create))
        {
            using var content = new StreamWriter(zip.CreateEntry("index.html").Open());
            content.Write("<html><title>Scene</title></html>");
        }
        var added = await importer.Import(good);
        id = added.Id;
        await WebGlWallpaperSmoke.Run(importer, store, sandbox);
        Check(File.ReadAllText(added.File).Contains("Content-Security-Policy"), "HTML imports receive a CSP");
        store.SetFavorite(added);
        store.Categorize(id, "Nature");
        store.Settings.Assignments["display"] = id;
        store.Save();

        foreach (string entry in new[] { "../escape.js", @"..\escape.js", "/absolute.js", "app.exe", "NuL.js", "empty/./file.js", "script.js." })
        {
            string bad = Path.Combine(sandbox, "bad.zip");
            using (var zip = ZipFile.Open(bad, ZipArchiveMode.Create)) zip.CreateEntry(entry);
            await Reject(() => importer.Import(bad), "Rejects unsafe entry " + entry);
            File.Delete(bad);
        }
        string symlink = Path.Combine(sandbox, "symlink.zip");
        using (var zip = ZipFile.Open(symlink, ZipArchiveMode.Create))
            zip.CreateEntry("link.js").ExternalAttributes = unchecked((int)0xA1FF0000);
        await Reject(() => importer.Import(symlink), "Rejects Unix symlinks");
        string duplicate = Path.Combine(sandbox, "duplicate.zip");
        using (var zip = ZipFile.Open(duplicate, ZipArchiveMode.Create))
        {
            zip.CreateEntry("index.html");
            zip.CreateEntry("INDEX.HTML");
        }
        await Reject(() => importer.Import(duplicate), "Rejects duplicate case-insensitive paths");
        string malformed = Path.Combine(sandbox, "malformed-manifest.zip");
        using (var zip = ZipFile.Open(malformed, ZipArchiveMode.Create))
        {
            using var manifest = new StreamWriter(zip.CreateEntry("project.json").Open());
            manifest.Write("{\"type\":\"web\",\"file\":\"index.html\",\"padding\":\"extra data\"}");
        }
        byte[] archiveBytes = File.ReadAllBytes(malformed);
        bool patchedManifest = false;
        for (int offset = 0; offset <= archiveBytes.Length - 46; offset++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(archiveBytes.AsSpan(offset, 4)) != 0x02014b50) continue;
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(archiveBytes.AsSpan(offset + 28, 2));
            if (offset + 46 + nameLength > archiveBytes.Length ||
                Encoding.UTF8.GetString(archiveBytes, offset + 46, nameLength) != "project.json") continue;
            BinaryPrimitives.WriteUInt32LittleEndian(archiveBytes.AsSpan(offset + 24, 4), 12);
            patchedManifest = true;
            break;
        }
        Check(patchedManifest, "Malformed ZIP fixture has a patched manifest size");
        File.WriteAllBytes(malformed, archiveBytes);
        await Reject(() => importer.Import(malformed), "Rejects an archive whose manifest exceeds its declared size");
        string corruptCrc = Path.Combine(sandbox, "corrupt-crc.zip");
        byte[] crcArchive = File.ReadAllBytes(good);
        bool patchedCrc = false;
        for (int offset = 0; offset <= crcArchive.Length - 46; offset++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(crcArchive.AsSpan(offset, 4)) != 0x02014b50) continue;
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(crcArchive.AsSpan(offset + 28, 2));
            if (offset + 46 + nameLength > crcArchive.Length ||
                Encoding.UTF8.GetString(crcArchive, offset + 46, nameLength) != "index.html") continue;
            crcArchive[offset + 16] ^= 0xff;
            patchedCrc = true;
            break;
        }
        Check(patchedCrc, "Corrupt ZIP fixture has a patched CRC");
        File.WriteAllBytes(corruptCrc, crcArchive);
        await Reject(() => importer.Import(corruptCrc), "Rejects an archive entry with an incorrect CRC");
        Check(store.List().Count == 10 && Directory.GetDirectories(store.Media).Length == 2, "Failed imports remove staged files");
        await SceneSmoke.Run(importer, store, sandbox);
        await ObjSmoke.Run(importer, store, sandbox);
        await VsThemesSmoke.Run();
        await UpdateSmoke.Run(sandbox);
        byte[] webpBytes = Convert.FromBase64String("UklGRh4AAABXRUJQVlA4TBEAAAAvAUAAAAdQmZrXqP+BiOh/AAA=");
        string webpPath = Path.Combine(sandbox, "standalone.webp");
        await File.WriteAllBytesAsync(webpPath, webpBytes);
        Wallpaper webp = await importer.Import(webpPath);
        Check(webp.Kind == "Image" && webp.CanApply && File.ReadAllBytes(webp.File).SequenceEqual(webpBytes) &&
            Importer.IsVisualAsset(webp.File) && Importer.IsWallpaperDownload(".WEBP"),
            "Standalone WebP imports as an applicable image without changing its bytes");
        string webpArchive = Path.Combine(sandbox, "webp.zip");
        using (var zip = ZipFile.Open(webpArchive, ZipArchiveMode.Create))
        using (var output = zip.CreateEntry("image.webp").Open()) output.Write(webpBytes);
        Wallpaper archivedWebp = await importer.Import(webpArchive);
        Check(archivedWebp.Kind == "Image" && File.ReadAllBytes(archivedWebp.File).SequenceEqual(webpBytes),
            "ZIP with a single WebP imports as an image");
        string? visualFixtures = Environment.GetEnvironmentVariable("LIVEDESK_VISUAL_FIXTURES");
        if (!string.IsNullOrWhiteSpace(visualFixtures))
        {
            Directory.CreateDirectory(visualFixtures);
            File.Copy(webp.File, Path.Combine(visualFixtures, "standalone.webp"), overwrite: true);
        }
        byte[] lossyWebpBytes = Convert.FromBase64String("UklGRjoAAABXRUJQVlA4IC4AAADQAQCdASoCAAIAAUAmJaACdLoB+AADsAD+2O7/6gz5BnyDP1Uv/mwIGaHzoAAA");
        string lossyWebpPath = Path.Combine(sandbox, "standalone-lossy.webp");
        await File.WriteAllBytesAsync(lossyWebpPath, lossyWebpBytes);
        Wallpaper lossyWebp = await importer.Import(lossyWebpPath);
        Check(lossyWebp.Kind == "Image" && lossyWebp.CanApply && File.ReadAllBytes(lossyWebp.File).SequenceEqual(lossyWebpBytes),
            "Lossy WebP imports as an applicable image without changing its bytes");
        if (!string.IsNullOrWhiteSpace(visualFixtures))
            File.Copy(lossyWebp.File, Path.Combine(visualFixtures, "standalone-lossy.webp"), overwrite: true);
        byte[] animatedWebpBytes = Convert.FromBase64String("UklGRogAAABXRUJQVlA4WAoAAAACAAAAAQAAAQAAQU5JTQYAAAAAAAAAAABBTk1GKgAAAAAAAAAAAAEAAAEAAHgAAAJWUDhMEQAAAC8BQAAAB1CKwtej/4GI6H8AAEFOTUYqAAAAAAAAAAAAAQAAAQAAeAAAAFZQOEwRAAAALwFAAAAHUJRSFL7/gYjofwAA");
        long sceneWebpBudget = 4096;
        foreach (byte[] image in new[] { webpBytes, lossyWebpBytes, animatedWebpBytes })
            SceneTexture.AccountImage(image, ref sceneWebpBudget);
        Check(sceneWebpBudget == 4096 - webpBytes.Length - lossyWebpBytes.Length - animatedWebpBytes.Length,
            "Scene budget accepts real lossy, lossless and animated WebP");
        byte[] wideWebp = (byte[])animatedWebpBytes.Clone();
        wideWebp[25] = 0x20;
        await Reject(() => AccountSceneImage(wideWebp), "Rejects an oversized WebP canvas");
        byte[] invalidFrame = (byte[])animatedWebpBytes.Clone();
        invalidFrame[52] = 1;
        await Reject(() => AccountSceneImage(invalidFrame), "Rejects a WebP animation frame extending beyond the canvas");
        await Reject(() => AccountSceneImage(animatedWebpBytes[..^1]), "Rejects a truncated WebP container");
        byte[] largerWebp = (byte[])animatedWebpBytes.Clone();
        largerWebp[24] = largerWebp[27] = 99;
        long largerWebpBudget = 80_000;
        SceneTexture.AccountImage(largerWebp, ref largerWebpBudget);
        Check(largerWebpBudget == 0, "WebP scene budget accounts for a full canvas per animation frame");

        static Task AccountSceneImage(byte[] image)
        {
            long budget = long.MaxValue;
            SceneTexture.AccountImage(image, ref budget);
            return Task.CompletedTask;
        }
        string animatedWebpPath = Path.Combine(sandbox, "animated.webp");
        await File.WriteAllBytesAsync(animatedWebpPath, animatedWebpBytes);
        Wallpaper animatedWebp = await importer.Import(animatedWebpPath);
        Check(animatedWebp.Kind == "Image" && animatedWebp.CanApply &&
            File.ReadAllBytes(animatedWebp.File).SequenceEqual(animatedWebpBytes),
            "Animated WebP imports without changing its bytes");
        if (!string.IsNullOrWhiteSpace(visualFixtures))
            File.Copy(animatedWebp.File, Path.Combine(visualFixtures, "animated.webp"), overwrite: true);
        byte[] bmpBytes = Convert.FromBase64String("Qk1GAAAAAAAAADYAAAAoAAAAAgAAAAIAAAABABgAAAAAABAAAADEDgAAxA4AAAAAAAAAAAAAWr4jWr4jAABaviNaviMAAA==");
        string bmpPath = Path.Combine(sandbox, "standalone.bmp");
        await File.WriteAllBytesAsync(bmpPath, bmpBytes);
        Wallpaper bmp = await importer.Import(bmpPath);
        Check(bmp.Kind == "Image" && bmp.CanApply && File.ReadAllBytes(bmp.File).SequenceEqual(bmpBytes) &&
            Importer.IsVisualAsset(bmp.File) && Importer.IsWallpaperDownload(".BMP"),
            "Standalone BMP imports as an applicable image without changing its bytes");
        string bmpArchive = Path.Combine(sandbox, "bmp.zip");
        using (var zip = ZipFile.Open(bmpArchive, ZipArchiveMode.Create))
        using (var output = zip.CreateEntry("image.bmp").Open()) output.Write(bmpBytes);
        Wallpaper archivedBmp = await importer.Import(bmpArchive);
        Check(archivedBmp.Kind == "Image" && File.ReadAllBytes(archivedBmp.File).SequenceEqual(bmpBytes),
            "ZIP with a single BMP imports as an image");
        int importedImages = store.List().Count;
        int stagedImages = Directory.GetDirectories(store.Media).Length;
        string oversizedBmpPath = Path.Combine(sandbox, "oversized.bmp");
        byte[] oversizedBmp = (byte[])bmpBytes.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(oversizedBmp.AsSpan(22), int.MinValue);
        await File.WriteAllBytesAsync(oversizedBmpPath, oversizedBmp);
        await Reject(() => importer.Import(oversizedBmpPath), "Direct BMP import bounds signed height without overflow");
        string oversizedWebpPath = Path.Combine(sandbox, "oversized.webp");
        await File.WriteAllBytesAsync(oversizedWebpPath, wideWebp);
        await Reject(() => importer.Import(oversizedWebpPath), "Direct WebP import refuses an oversized canvas");
        string mismatchedArchive = Path.Combine(sandbox, "mismatched-image.zip");
        using (var zip = ZipFile.Open(mismatchedArchive, ZipArchiveMode.Create))
        using (var output = zip.CreateEntry("image.png").Open()) output.Write(webpBytes);
        await Reject(() => importer.Import(mismatchedArchive), "Archived image import refuses mismatched format and extension");
        Check(store.List().Count == importedImages && Directory.GetDirectories(store.Media).Length == stagedImages,
            "Rejected images leave no library entries or staging directories");
        if (!string.IsNullOrWhiteSpace(visualFixtures))
            File.Copy(bmp.File, Path.Combine(visualFixtures, "standalone.bmp"), overwrite: true);
    }
    using (var restored = new Store(Path.Combine(sandbox, "Data")))
    {
        var item = restored.List().Single(value => value.Id == id);
        Check(restored.Find(id) == item && restored.Find("missing") is null, "Indexed lookup restores full metadata and handles missing IDs");
        Check(item.Favorite && item.Category == "Nature" && File.Exists(item.File), "SQLite restores library metadata");
        Check(restored.Settings.Assignments["display"] == id, "SQLite restores monitor assignments");
    }

    var now = new DateTime(2026, 12, 3, 10, 10, 0);
    Schedule[] schedules = [
        new("First", "09:00", 30, "1", ["a", "b", "c"]),
        new("Second", "08:00", 120, "2", ["d", "e"]),
        new("Night", "23:00", 60, "1", ["n"]),
        new("Invalid", "abc", 120, "2", ["f"])
    ];
    var selected = Rotation.Select(schedules, now).ToDictionary(item => item.Entry.Target);
    Check(selected["1"].Id == "c" && selected["2"].Id == "e", "Playlists rotate independently by display");
    var span = Rotation.Select(schedules.Append(new("Wall", "10:00", 20, Store.Span, ["w"])), now);
    Check(span.Count == 1 && span[0].Id == "w", "Newer spanning schedule takes precedence");
}

finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    Directory.Delete(sandbox, true);
}

[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static WeakReference RecordTemporaryFailure(RendererRecoveryBudget budget)
{
    var renderer = new object();
    budget.RecordFailure(renderer);
    return new WeakReference(renderer);
}

internal sealed class CancelOnSecondReadStream(byte[] data, CancellationTokenSource cancellation) : MemoryStream(data)
{
    private int reads;

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        if (++reads == 2) cancellation.Cancel();
        return base.ReadAsync(buffer, token);
    }
}
