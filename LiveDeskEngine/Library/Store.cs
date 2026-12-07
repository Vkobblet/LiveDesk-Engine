using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace LiveDeskEngine.Library;

public sealed record WallpaperDetails(string Description = "", string? Preview = null, string? Source = null,
    DateTimeOffset? DownloadedAt = null, bool PartialScene = false, string[]? Unsupported = null,
    string? OriginalName = null, string? PackageVersion = null, int? ResourceCount = null);

public record Wallpaper(string Id, string Name, string Category, string File, bool BuiltIn, bool Favorite)
{
    public WallpaperDetails Details { get; init; } = new();
    public bool PartialScene => Details.PartialScene;
    public bool CanApply => Details.Unsupported is not { Length: > 0 };
    public string CompatibilityNotice => CanApply ? (PartialScene ? "Сцена импортирована в предыдущей версии с упрощёнными эффектами." : "") :
        "Только предпросмотр. Требуется поддержка: " + string.Join(", ", Details.Unsupported!);
    public string? OriginalFile => Details.OriginalName is { } original
        ? Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(File))!, original) : null;
    public string? PreviewFile => Details.Preview is { } preview
        ? Path.Combine(Path.GetDirectoryName(File)!, preview) : null;

    public string Kind => Path.GetExtension(File).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "HTML",
        ".gif" => "GIF",
        ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" => "Image",
        _ => "Video"
    };
    public override string ToString() => Name;
}

public record Schedule(string Name, string Start, int Minutes, string Target, string[] Items);

public sealed class Settings
{
    public string Language { get; set; } = "ru";
    public string OriginalSceneAssets { get; set; } = "";
    public string UpdateManifest { get; set; } = "";
    public string UpdatePublicKey { get; set; } = "";
    public bool AutoUpdate { get; set; }
    public bool PauseFullscreen { get; set; } = true;
    public bool PauseCovered { get; set; }
    public bool PauseBattery { get; set; } = true;
    public bool AudioReactive { get; set; } = true;
    public int Fps { get; set; } = 60;
    public double Quality { get; set; } = 1;
    public double Brightness { get; set; } = 1;
    public double Contrast { get; set; } = 1;
    public double Saturation { get; set; } = 1;
    public double Speed { get; set; } = 1;
    public double Volume { get; set; }
    public int MemoryLimitMb { get; set; }
    public string PausedApps { get; set; } = "";
    public Dictionary<string, string> Assignments { get; set; } = new();
    public List<Schedule> Schedules { get; set; } = new();
}

public sealed class Store : IDisposable
{
    public const string Span = "@span";
    public static readonly string[] Categories =
        ["Anime", "Space", "Nature", "Cars", "Games", "Cyberpunk", "Minimalism", "Abstract", "Cities", "Neon", "Music", "3D"];
    public string Root { get; }
    public string Media => Path.Combine(Root, "Media");
    public Settings Settings { get; }
    private readonly SqliteConnection database;

    public Store() : this(File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"))
            ? Path.Combine(AppContext.BaseDirectory, "Data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiveDeskEngine")) { }

    internal Store(string root)
    {
        Root = root;
        Directory.CreateDirectory(Media);
        database = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(Root, "library.db") }.ToString());
        database.Open();
        using var schema = Command("""
            CREATE TABLE IF NOT EXISTS wallpapers(id TEXT PRIMARY KEY, name TEXT NOT NULL, category TEXT NOT NULL,
                file TEXT NOT NULL, builtin INTEGER NOT NULL, favorite INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS wallpaper_details(id TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS settings(id INTEGER PRIMARY KEY, value TEXT NOT NULL);
            """);
        schema.ExecuteNonQuery();
        using var saved = Command("SELECT value FROM settings WHERE id=1");
        Settings = saved.ExecuteScalar() is string json ? JsonSerializer.Deserialize<Settings>(json) ?? new() : new();
        AddDemo("orbital", "Orbital Drift", "Space");
        AddDemo("rain", "Neon Rain", "Cyberpunk");
        AddDemo("spectrum", "Signal Bloom", "Music");
        AddDemo("prism", "Glass Prism", "3D");
        AddDiagnostic("diagnostic-png", "Тест рабочего стола · PNG", "png/pattern.png");
        AddDiagnostic("diagnostic-mp4", "Тест рабочего стола · MP4", "mp4/pattern.mp4");
        AddDiagnostic("diagnostic-html", "Тест рабочего стола · HTML", "html/index.html");
        AddDiagnostic("diagnostic-gif", "Тест рабочего стола · GIF", "gif/pattern.gif");
    }

    private void AddDemo(string id, string name, string category) =>
        Insert(new(id, name, category, Path.Combine(AppContext.BaseDirectory, "Wallpapers", id, "index.html"), true, false));

    private void AddDiagnostic(string id, string name, string file) =>
        Insert(new(id, name, "Abstract", Path.Combine(AppContext.BaseDirectory, "Wallpapers", "diagnostic", file), true, false));

    private SqliteCommand Command(string sql)
    {
        var command = database.CreateCommand();
        command.CommandText = sql;
        return command;
    }

    public void Insert(Wallpaper item)
    {
        using var transaction = database.BeginTransaction();
        using var command = Command("INSERT OR IGNORE INTO wallpapers VALUES($id,$name,$category,$file,$builtin,$favorite)");
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$id", item.Id);
        command.Parameters.AddWithValue("$name", item.Name);
        command.Parameters.AddWithValue("$category", item.Category);
        command.Parameters.AddWithValue("$file", item.BuiltIn ? Path.GetRelativePath(AppContext.BaseDirectory, item.File) : Path.GetRelativePath(Media, item.File));
        command.Parameters.AddWithValue("$builtin", item.BuiltIn);
        command.Parameters.AddWithValue("$favorite", item.Favorite);
        int inserted = command.ExecuteNonQuery();
        if (inserted > 0 && item.Details != new WallpaperDetails())
        {
            using var details = Command("INSERT INTO wallpaper_details VALUES($id,$value)");
            details.Transaction = transaction;
            details.Parameters.AddWithValue("$id", item.Id);
            details.Parameters.AddWithValue("$value", JsonSerializer.Serialize(item.Details));
            details.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private const string SelectWallpapers = """
        SELECT w.id,w.name,w.category,w.file,w.builtin,w.favorite,d.value
        FROM wallpapers w LEFT JOIN wallpaper_details d ON d.id=w.id
        """;

    public Wallpaper? Find(string id)
    {
        using var command = Command(SelectWallpapers + " WHERE w.id=$id");
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadWallpaper(reader) : null;
    }

    public List<Wallpaper> List()
    {
        using var command = Command(SelectWallpapers);
        using var reader = command.ExecuteReader();
        var items = new List<Wallpaper>();
        while (reader.Read()) items.Add(ReadWallpaper(reader));
        return items;
    }

    private Wallpaper ReadWallpaper(SqliteDataReader reader)
    {
        bool builtIn = reader.GetBoolean(4);
        return new Wallpaper(reader.GetString(0), reader.GetString(1), reader.GetString(2),
            Path.Combine(builtIn ? AppContext.BaseDirectory : Media, reader.GetString(3)), builtIn, reader.GetBoolean(5))
        {
            Details = reader.IsDBNull(6) ? new() : JsonSerializer.Deserialize<WallpaperDetails>(reader.GetString(6)) ?? new()
        };
    }

    public void SetDetails(Wallpaper item)
    {
        using var command = Command("INSERT INTO wallpaper_details VALUES($id,$value) ON CONFLICT(id) DO UPDATE SET value=excluded.value");
        command.Parameters.AddWithValue("$id", item.Id);
        command.Parameters.AddWithValue("$value", JsonSerializer.Serialize(item.Details));
        command.ExecuteNonQuery();
    }

    public void SetFavorite(Wallpaper item)
    {
        using var command = Command("UPDATE wallpapers SET favorite=$favorite WHERE id=$id");
        command.Parameters.AddWithValue("$favorite", !item.Favorite);
        command.Parameters.AddWithValue("$id", item.Id);
        command.ExecuteNonQuery();
    }

    public void Categorize(string id, string category)
    {
        if (!Categories.Contains(category)) throw new ArgumentException(nameof(category));
        using var command = Command("UPDATE wallpapers SET category=$category WHERE id=$id");
        command.Parameters.AddWithValue("$category", category);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public void Save()
    {
        using var command = Command("INSERT INTO settings VALUES(1,$value) ON CONFLICT(id) DO UPDATE SET value=excluded.value");
        command.Parameters.AddWithValue("$value", JsonSerializer.Serialize(Settings));
        command.ExecuteNonQuery();
    }

    public void Dispose() => database.Dispose();
}
