using System.IO.Compression;
using LiveDeskEngine.Library;
using LiveDeskEngine.Engine;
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

var recovery = new RendererRecoveryBudget();
var firstRenderer = new object();
Check(!recovery.RecordFailure(firstRenderer) && !recovery.RecordFailure(firstRenderer) && recovery.Failures == 1,
    "Repeated observation of one failed renderer consumes one recovery attempt");
Check(!recovery.RecordFailure(new object()) && recovery.RecordFailure(new object()) && recovery.Failures == 3,
    "Three distinct renderer failures exhaust automatic recovery even after successful starts");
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

string marker = Path.Combine(AppContext.BaseDirectory, "portable.flag");
if (File.Exists(marker)) throw new InvalidOperationException("Test marker already exists.");
File.WriteAllText(marker, "");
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
        if (!string.IsNullOrWhiteSpace(visualFixtures))
            File.Copy(bmp.File, Path.Combine(visualFixtures, "standalone.bmp"), overwrite: true);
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

internal sealed class CancelOnSecondReadStream(byte[] data, CancellationTokenSource cancellation) : MemoryStream(data)
{
    private int reads;

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        if (++reads == 2) cancellation.Cancel();
        return base.ReadAsync(buffer, token);
    }
}
