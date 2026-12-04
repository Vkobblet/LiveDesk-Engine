using System.IO.Compression;
using System.Text.Json;
using LiveDeskEngine.Library;
using LiveDeskEngine.Engine;
using LiveDeskEngine.Views;
using System.Drawing;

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

for (int cycle = 0; cycle < 100; cycle++)
{
    if (WallpaperPlayback.ForOutput(false, false, true, false, false, false) != new WallpaperPlayback(true, false) ||
        WallpaperPlayback.ForOutput(false, false, false, false, false, false) != default)
        throw new Exception($"Coverage transition {cycle} incorrectly suspended or stopped playback.");
}
Check(true, "100 logical cover/reveal cycles pause without suspending the display surface");
var sceneHistory = new SceneHistory<string>(value => value);
sceneHistory.Record("before edit");
Check(sceneHistory.Undo("after edit") == "before edit" && sceneHistory.CanRedo,
    "Scene editor undo restores the previous snapshot");
Check(sceneHistory.Redo("before edit") == "after edit" && sceneHistory.CanUndo,
    "Scene editor redo restores the reverted snapshot");
sceneHistory.Undo("after edit");
sceneHistory.Record("new edit");
Check(!sceneHistory.CanRedo, "A new scene edit clears the redo branch");
var boundedHistory = new SceneHistory<int>(value => value, 2);
boundedHistory.Record(1);
boundedHistory.Record(2);
boundedHistory.Record(3);
Check(boundedHistory.Undo(4) == 3 && boundedHistory.Undo(3) == 2 && !boundedHistory.CanUndo,
    "Scene editor history retains only the newest 2 undo snapshots");
Check(SceneLayerOrder.DestinationIndex(1, 3, false, 4) == 2 &&
    SceneLayerOrder.DestinationIndex(1, 3, true, 4) == 3,
    "Dragging a layer above or below another layer calculates the correct position");
Check(SceneLayerOrder.DestinationIndex(1, -1, false, 4) == 3 &&
    SceneLayerOrder.DestinationIndex(3, -1, false, 4) == 3,
    "Dropping a layer in the empty list area moves it to the end");
Check(SceneLayerOrder.DestinationIndex(3, 1, true, 4) == 2 &&
    SceneLayerOrder.DestinationIndex(0, 1, false, 4) == 0,
    "Layer reordering accounts for the source item shifting the target index");

Check(WallpaperPlayback.ForOutput(false, true, false, false, false, false) == new WallpaperPlayback(true, false),
    "Battery, manual and per-app pause retain the last frame");
Check(WallpaperPlayback.ForOutput(false, false, false, true, false, false).Suspend &&
    WallpaperPlayback.ForOutput(false, false, false, false, true, false).Suspend &&
    WallpaperPlayback.ForOutput(false, false, false, false, false, true).Suspend &&
    !WallpaperPlayback.ForOutput(true, true, true, true, true, true).Suspend, "Lock, display-off and sleep retain deep suspension");
Check(!WallpaperPlayback.DesktopOwnerChanged(73, 73) && !WallpaperPlayback.DesktopOwnerChanged(73, 0) &&
    WallpaperPlayback.DesktopOwnerChanged(73, 74), "Only a verified Explorer PID change resets the desktop on TaskbarCreated");

var primary = new Rectangle(0, 0, 1920, 1080);
var secondary = new Rectangle(-1280, 0, 1280, 1024);
var spanningBounds = Rectangle.Union(primary, secondary);
var monitors = new[] { (primary, primary with { Height = 1040 }), (secondary, secondary with { Height = 984 }) };
Check(WallpaperPlayback.Covered(primary, primary, monitors, true, false) &&
    !WallpaperPlayback.Covered(primary, secondary, monitors, true, false) &&
    !WallpaperPlayback.Covered(primary, spanningBounds, monitors, true, true) &&
    WallpaperPlayback.Covered(spanningBounds, spanningBounds, monitors, true, false), "Coverage respects separate monitors and partially visible spanning wallpaper");
Check(WallpaperPlayback.Covered(monitors[0].Item2, primary, monitors, false, true) &&
    !WallpaperPlayback.Covered(monitors[0].Item2, primary, monitors, true, false), "Coverage distinguishes a maximized window from fullscreen");

var partialNative = NativeImportResult.Parse("""
    {"format":"rinka.import-report","version":1,"status":"partial","written":true,
     "items":[{"name":"Clock","status":"unsupported","notes":["No scene script runtime"]}]}
    """);
Check(partialNative.Written && partialNative.Restrictions.Length == 2, "Native partial import keeps limitations visible");
var missingNative = NativeImportResult.Parse("""
    {"format":"rinka.import-report","version":1,"status":"supported","written":false}
    """);
Check(!missingNative.Written && missingNative.Restrictions.Length > 0, "Native renderer requires a written project");

using (var onlyBackground = JsonDocument.Parse("""{"content":{"type":"scene","layers":[{"texture":"background"}]}}"""))
    Check(!NativeImportResult.InspectMotion(onlyBackground.RootElement).Any, "Static fallback cannot open as a native animated scene");
using (var originalParticle = JsonDocument.Parse("""{"content":{"type":"scene","layers":[{"particles":{"max_count":8}}]}}"""))
    Check(NativeImportResult.InspectMotion(originalParticle.RootElement) == new NativeMotionCandidates(1, 0, 0), "Native preview recognizes an imported particle layer");
using (var originalShader = JsonDocument.Parse("""
    {"content":{"type":"scene","layers":[{"effects":[{"passes":[{"shader":"weather"}]}]}],
    "shaders":{"weather":{"uniforms":[{"name":"g_Time"}]}}}}
    """))
    Check(NativeImportResult.InspectMotion(originalShader.RootElement) == new NativeMotionCandidates(0, 0, 1), "Native preview recognizes a referenced time-driven shader");

using (var mixedScene = JsonDocument.Parse("""
    {"content":{"type":"scene","layers":[
      {"visible":false,"particles":{},"mesh":{"animations":[{}]}},
      {"mesh":{"animations":[{}]},"effects":[
        {"visible":false,"passes":[{"shader":"animated"}]},
        {"passes":[{"shader":"missing"},{"shader":"animated"},{"shader":"animated"}]}
      ]},
      {"particles":{},"effects":[{"passes":[{"shader":"static"}]}]}
    ],"shaders":{"animated":{"uniforms":[{"name":"g_Time"}]},"static":{"uniforms":[{"name":"g_Color"}]}}}}
    """))
    Check(NativeImportResult.InspectMotion(mixedScene.RootElement) == new NativeMotionCandidates(1, 1, 1),
        "Native motion diagnostics counts effect groups once and excludes hidden items, missing shaders and static passes");

using (var simulatedPipe = new NativeReplyFixture("""{"id":1,"ok":true,"result":[{"name":"DISPLAY2"},{"name":"DISPLAY1"}]}""" + "\n"))
{
    var protocol = new NativeDesktopProtocol(simulatedPipe);
    var outputs = await protocol.Send("outputs", new { }, CancellationToken.None);
    using var sent = JsonDocument.Parse(simulatedPipe.Request);
    Check(sent.RootElement.GetProperty("cmd").GetString() == "outputs" &&
        sent.RootElement.GetProperty("id").GetInt32() == 1, "Native desktop IPC writes a numbered request");
    Check(NativeDesktopProtocol.FindOutput(outputs, @"\\.\DISPLAY1") == "DISPLAY1",
        "Native desktop trial selects the requested primary monitor, not the first listed monitor");
    await Reject(() => Task.Run(() => NativeDesktopProtocol.FindOutput(outputs, "DISPLAY3")),
        "Native desktop trial does not substitute another display");
}
using (var wrongId = new NativeReplyFixture("""{"id":2,"ok":true,"result":null}""" + "\n"))
    await Reject(() => new NativeDesktopProtocol(wrongId).Send("assign", new { }, CancellationToken.None),
        "Native desktop IPC rejects replies to a different request");
using (var longReply = new NativeReplyFixture(new string(' ', 65537) + "\n"))
    await Reject(() => new NativeDesktopProtocol(longReply).Send("hello", new { }, CancellationToken.None),
        "Native desktop IPC rejects oversized replies");

await WallpaperStartupCheck.Wait(() => true, () => null, TimeSpan.FromSeconds(1), CancellationToken.None);
Check(true, "Wallpaper startup reports a ready output without waiting for its deadline");
try
{
    await WallpaperStartupCheck.Wait(() => false, () => "renderer failure", TimeSpan.FromSeconds(1), CancellationToken.None);
    Check(false, "Wallpaper startup surfaces the renderer error");
}
catch (InvalidOperationException failure) when (failure.Message == "renderer failure")
{
    Check(true, "Wallpaper startup surfaces the renderer error");
}
try
{
    await WallpaperStartupCheck.Wait(() => false, () => null, TimeSpan.FromMilliseconds(15), CancellationToken.None);
    Check(false, "Wallpaper startup reaches a deadline instead of waiting forever");
}
catch (TimeoutException)
{
    Check(true, "Wallpaper startup reaches a deadline instead of waiting forever");
}

Check(DesktopLayerPolicy.NeedsInitialization(raised: true, hasAnyHost: true, hasRaisedHost: false),
    "Raised desktop still requests initialization when only an incomplete layout is known");
Check(!DesktopLayerPolicy.NeedsInitialization(raised: true, hasAnyHost: true, hasRaisedHost: true) &&
    !DesktopLayerPolicy.NeedsInitialization(raised: false, hasAnyHost: true, hasRaisedHost: false),
    "Verified raised and classic desktop structures are not reinitialized");
Check(!DesktopLayerPolicy.CanUseRaisedHost(true, true, false, true) &&
    !DesktopLayerPolicy.CanUseRaisedHost(true, true, true, false) &&
    DesktopLayerPolicy.CanUseRaisedHost(true, true, true, true),
    "A raised host requires the expected visible Explorer background behind icons");

string marker = Path.Combine(AppContext.BaseDirectory, "portable.flag");
if (File.Exists(marker)) throw new InvalidOperationException("Test marker already exists.");
File.WriteAllText(marker, "");
string sandbox = Path.Combine(Path.GetTempPath(), "livedesk-smoke-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(sandbox);

try
{
    string installRoot = Directory.CreateDirectory(Path.Combine(sandbox, "asset-root-tests")).FullName;
    string nestedAssets = Directory.CreateDirectory(Path.Combine(installRoot, "assets")).FullName;
    Check(OriginalSceneAssetsDirectory.Resolve(installRoot) == installRoot,
        "An unrelated assets subfolder does not replace a custom resource root");
    Directory.CreateDirectory(Path.Combine(nestedAssets, "materials"));
    Check(OriginalSceneAssetsDirectory.Resolve(installRoot) == nestedAssets &&
        OriginalSceneAssetsDirectory.Resolve(nestedAssets) == nestedAssets,
        "Both an installation root and its assets folder resolve to the original resources");
    Directory.CreateDirectory(Path.Combine(installRoot, "shaders"));
    Check(OriginalSceneAssetsDirectory.Resolve(installRoot) == installRoot,
        "An explicitly selected resource tree takes priority over its assets subfolder");
    if (!OperatingSystem.IsWindows())
    {
        string linkedRoot = Directory.CreateDirectory(Path.Combine(sandbox, "linked-asset-root")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(linkedRoot, "assets"), nestedAssets);
        Check(OriginalSceneAssetsDirectory.Resolve(linkedRoot) == linkedRoot,
            "An automatic assets subfolder cannot redirect the selected root through a link");
    }

    string id;
    using (var store = new Store())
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
        Check(store.List().Count == 9 && Directory.GetDirectories(store.Media).Length == 1, "Failed imports remove staged files");
        await SceneSmoke.Run(importer, store, sandbox);
        await VsThemesSmoke.Run();
        await UpdateSmoke.Run(sandbox);
        async Task<Wallpaper> ImportWebData(string archiveName, bool includeModule, bool includeExe = false)
        {
            string path = Path.Combine(sandbox, archiveName);
            using (var z = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                async Task Add(string name, string content)
                {
                    await using var writer = new StreamWriter(z.CreateEntry(name).Open());
                    await writer.WriteAsync(content);
                }
                await Add("project.json", """{"type":"web","file":"index.html"}""");
                await Add("index.html", "<html><title>Synthetic data fixture</title></html>");
                await Add("Build/Demo.loader.js", "// Not executed by the import test.");
                if (includeModule) await Add("Build/Demo.wasm", "module fixture");
                await Add("Build/Demo.data", "read-only test asset");
                if (includeExe) await Add("app.exe", "dummy executable entry");
            }
            return await importer.Import(path);
        }
        var webData = await ImportWebData("web-with-data.zip", includeModule: true);
        Check(File.Exists(Path.Combine(Path.GetDirectoryName(webData.File)!, "Build", "Demo.data")),
            "An HTML wallpaper retains its matching local WebAssembly data sidecar");
        await Reject(() => ImportWebData("web-unmatched-data.zip", includeModule: false),
            "An unmatched .data file remains unsupported");
        await Reject(() => ImportWebData("web-data-with-exe.zip", includeModule: true, includeExe: true),
            "A recognized web data sidecar does not permit a Windows executable");
        string packedWithData = Path.Combine(sandbox, "packed-scene-data.zip");
        using (var z = ZipFile.Open(packedWithData, ZipArchiveMode.Create))
        {
            z.CreateEntry("scene.pkg"); // An extraction-policy fixture, not a scene to import.
            z.CreateEntry("opaque.data");
        }
        string extracted = Path.Combine(sandbox, "packaged-extracted");
        await ArchiveFiles.Extract(packedWithData, extracted, allowWallpaperProjects: true, CancellationToken.None);
        Check(File.Exists(Path.Combine(extracted, "scene.pkg")) && !File.Exists(Path.Combine(extracted, "opaque.data")),
            "A packaged scene does not extract an unused .data entry");

        if (args is [string fixture])
        {
            var scene = await importer.Import(fixture);
            Check(scene.Details.PackageVersion is not null, "External scene fixture imports");
            Console.WriteLine($"{scene.Name}: {scene.Details.PackageVersion}, {scene.Details.ResourceCount} resources, CanApply={scene.CanApply}");
            foreach (string reason in scene.Details.Unsupported ?? [])
                Console.WriteLine(reason);
        }
    }
    using (var restored = new Store())
    {
        var item = restored.List().Single(value => value.Id == id);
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
    File.Delete(marker);
    Directory.Delete(sandbox, true);
    Directory.Delete(Path.Combine(AppContext.BaseDirectory, "Data"), true);
}


sealed class NativeReplyFixture(string reply) : MemoryStream(System.Text.Encoding.UTF8.GetBytes(reply))
{
    public ReadOnlyMemory<byte> Request { get; private set; }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Request = buffer.ToArray();
        return ValueTask.CompletedTask;
    }
}
