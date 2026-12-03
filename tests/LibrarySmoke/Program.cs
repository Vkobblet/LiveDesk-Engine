using System.IO.Compression;
using LiveDeskEngine.Library;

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

string marker = Path.Combine(AppContext.BaseDirectory, "portable.flag");
if (File.Exists(marker)) throw new InvalidOperationException("Test marker already exists.");
File.WriteAllText(marker, "");
string sandbox = Path.Combine(Path.GetTempPath(), "livedesk-smoke-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(sandbox);

try
{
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
