using System.Net.Http;
using System.Text.Json;

namespace LiveDeskEngine.Library;

public record DownloadProgress(long Received, long? Total)
{
    public double? Percent => Total is > 0 ? Math.Clamp(Received * 100.0 / Total.Value, 0, 100) : null;
}

public sealed class Importer(Store store, Func<string, string, CancellationToken, Task>? convertAvi = null)
{
    internal const long Limit = 512L * 1024 * 1024;
    private static readonly HashSet<string> MediaTypes = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".webm", ".mov", ".avi", ".gif", ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".html", ".htm" };
    private static readonly HashSet<string> ArchiveTypes = new(StringComparer.OrdinalIgnoreCase) { ".zip", ".rar", ".7z" };
    private static readonly HashSet<string> ModelTypes = new(StringComparer.OrdinalIgnoreCase) { ".obj", ".gltf", ".glb" };
    private static readonly HttpClient Http = new(new HttpClientHandler
        { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(45) };

    private sealed record ImportResult(string File, string? Title = null, WallpaperDetails? Details = null);

    public static bool IsVisualAsset(string path) => MediaTypes.Contains(Path.GetExtension(path)) &&
        Path.GetExtension(path).ToLowerInvariant() is not (".html" or ".htm" or ".avi");

    public async Task<Wallpaper> Import(string path, string? sourceUrl = null, CancellationToken token = default)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        return await ImportFile(path, Path.GetFileNameWithoutExtension(path), extension, move: false, sourceUrl, token);
    }

    private Task<Wallpaper> ImportFile(string source, string name, string extension, bool move, string? sourceUrl, CancellationToken token) =>
        Stage(name, async directory =>
        {
            ImportResult result;
            if (ArchiveTypes.Contains(extension))
            {
                string staged = Path.Combine(directory, "archive");
                Directory.CreateDirectory(staged);
                await Task.Run(() => ArchiveFiles.Extract(source, staged, allowWallpaperProjects: true, token), token);
                result = await ImportDirectory(staged, directory, token);
            }
            else if (extension == ".pkg" || extension == ".json" && Path.GetFileName(source).Equals("scene.json", StringComparison.OrdinalIgnoreCase))
            {
                result = await ConvertScene(source, directory, extension == ".json", token);
            }
            else if (extension == ".json" && Path.GetFileName(source).Equals("project.json", StringComparison.OrdinalIgnoreCase))
            {
                result = await ImportDirectory(Path.GetDirectoryName(Path.GetFullPath(source))!, directory, token, external: true);
            }
            else if (ModelTypes.Contains(extension)) result = await ConvertObj(source, directory, token);
            else result = new(await CopyMedia(source, directory, extension, move, token));

            if (Path.GetDirectoryName(result.File) == Path.Combine(directory, "scene") &&
                (ArchiveTypes.Contains(extension) || extension == ".pkg"))
            {
                string originalName = "original" + extension;
                string retained = Path.Combine(directory, originalName);
                if (move) File.Move(source, retained);
                else
                {
                    await using var input = File.OpenRead(source);
                    await CopyBounded(input, retained, Limit, token);
                }
                result = result with { Details = (result.Details ?? new()) with { OriginalName = originalName } };
            }

            return sourceUrl is null ? result : result with
            {
                Details = (result.Details ?? new()) with { Source = sourceUrl, DownloadedAt = DateTimeOffset.UtcNow }
            };
        }, token);

    private async Task<ImportResult> ImportDirectory(string staged, string destination, CancellationToken token, bool external = false)
    {
        string[] projects = external ? [Path.Combine(staged, "project.json")] : Candidates(staged, "project.json");
        if (projects.Length > 1) throw new InvalidDataException("В архиве найдено несколько файлов project.json.");
        string root = projects.Length == 1 ? Path.GetDirectoryName(projects[0])! : staged;
        using var manifest = projects.Length == 1 ? OpenManifest(projects[0]) : null;
        var data = manifest?.RootElement;
        string? title = Property(data, "title", 200);
        string? description = Property(data, "description", 4000);
        string? type = Property(data, "type", 20)?.ToLowerInvariant();
        string? declared = Property(data, "file", 512);
        string? preview = Property(data, "preview", 512) ?? "preview.jpg";
        string? previewSource = ResolveFile(root, preview);
        string[] packages = external ? (File.Exists(Path.Combine(root, "scene.pkg")) ? [Path.Combine(root, "scene.pkg")] : []) :
            Candidates(root, "scene.pkg");
        string[] scenes = external ? (File.Exists(Path.Combine(root, "scene.json")) ? [Path.Combine(root, "scene.json")] : []) :
            Candidates(root, "scene.json");
        string? entry = declared is null ? null : ResolveFile(root, declared);
        string result;
        WallpaperDetails details = new();
        if (type == "scene" || type is null && (packages.Length > 0 || scenes.Length > 0))
        {
            if (packages.Length > 1 || packages.Length == 0 && scenes.Length > 1)
                throw new InvalidDataException("В архиве найдено несколько сцен.");
            string? package = packages.SingleOrDefault() ?? scenes.SingleOrDefault();
            if (package is null) throw new InvalidDataException("Файл scene.pkg или scene.json не найден.");
            RejectLinks(root, package);
            ImportResult converted = await ConvertScene(package, destination,
                Path.GetExtension(package).Equals(".json", StringComparison.OrdinalIgnoreCase), token);
            result = converted.File;
            details = converted.Details!;
        }
        else
        {
            entry ??= ResolveFile(root, "index.html");
            if (entry is null && !external && type is null)
            {
                string[] models = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .Where(file => ModelTypes.Contains(Path.GetExtension(file))).Take(2).ToArray();
                if (models.Length == 1) entry = models[0];
                else
                {
                    string[] files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                        .Where(file => MediaTypes.Contains(Path.GetExtension(file)) &&
                            !Path.GetFileName(file).StartsWith("preview.", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                    if (files.Length == 1) entry = files[0];
                }
            }
            if (entry is null) throw new InvalidDataException("В архиве не найден файл обоев.");
            string extension = Path.GetExtension(entry).ToLowerInvariant();
            if (extension is ".html" or ".htm")
            {
                if (external) throw new InvalidDataException("Упакуйте внешний веб-проект вместе с его ресурсами в ZIP.");
                result = entry;
            }
            else if (ModelTypes.Contains(extension)) result = (await ConvertObj(entry, destination, token)).File;
            else result = await CopyMedia(entry, destination, extension, move: false, token);
        }

        string? previewName = null;
        if (previewSource is not null && ArchiveFiles.IsPreview(Path.GetExtension(previewSource)) &&
            new FileInfo(previewSource).Length <= 16 * 1024 * 1024)
        {
            previewName = "preview-" + Guid.NewGuid().ToString("N") + Path.GetExtension(previewSource);
            string output = Path.Combine(Path.GetDirectoryName(result)!, previewName);
            await using var previewStream = File.OpenRead(previewSource);
            await CopyBounded(previewStream, output, 16 * 1024 * 1024, token);
        }
        if (!external && !result.StartsWith(staged + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            Directory.Delete(staged, true);
        return new(result, title, details with { Description = description ?? "", Preview = previewName });
    }

    private static async Task<ImportResult> ConvertObj(string model, string destination, CancellationToken token)
    {
        string renderDirectory = Path.Combine(destination, "scene");
        Directory.CreateDirectory(renderDirectory);
        string html = await Task.Run(() => Path.GetExtension(model).ToLowerInvariant() switch
        {
            ".obj" => ObjImporter.Convert(model, renderDirectory),
            ".gltf" or ".glb" => GltfImporter.Convert(model, renderDirectory),
            _ => throw new InvalidDataException("Формат 3D-модели не поддерживается.")
        }, token);
        return new(html, Details: new(Description: "3D model rendered with WebGL 2"));
    }

    private static async Task<ImportResult> ConvertScene(string package, string destination, bool loose, CancellationToken token)
    {
        string renderDirectory = Path.Combine(destination, "scene");
        Directory.CreateDirectory(renderDirectory);
        var scene = await Task.Run(() => SceneImporter.Convert(package, renderDirectory, loose), token);
        return new(scene.File, Details: new(PartialScene: scene.Unsupported.Length > 0,
            Unsupported: scene.Unsupported, PackageVersion: scene.PackageVersion, ResourceCount: scene.ResourceCount));
    }

    private static string[] Candidates(string root, string name) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(file => Path.GetFileName(file).Equals(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();

    private static JsonDocument OpenManifest(string path)
    {
        RejectLinks(Path.GetDirectoryName(path)!, path);
        if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("Файл project.json слишком велик.");
        using var file = File.OpenRead(path);
        try { return JsonDocument.Parse(file, new JsonDocumentOptions { MaxDepth = 48 }); }
        catch (JsonException error) { throw new InvalidDataException("Файл project.json повреждён.", error); }
    }

    private static string? Property(JsonElement? project, string key, int limit) =>
        project is { ValueKind: JsonValueKind.Object } data && data.TryGetProperty(key, out var value) &&
            value.ValueKind == JsonValueKind.String && value.GetString() is { } text
            ? text[..Math.Min(text.Length, limit)].Trim() : null;

    private static string? ResolveFile(string root, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string relative = ScenePackage.Normalize(name);
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        RejectLinks(root, path);
        return File.Exists(path) ? path : null;
    }

    private static void RejectLinks(string root, string path)
    {
        string current = root;
        foreach (string part in Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Ссылки на внешние ресурсы проекта запрещены.");
        }
    }

    private async Task<string> CopyMedia(string source, string folder, string extension, bool move, CancellationToken token)
    {
        if (!MediaTypes.Contains(extension)) throw new InvalidDataException("Этот формат обоев не поддерживается.");
        bool isImage = extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp";
        const int maxEncodedImage = 64 * 1024 * 1024;
        long length = new FileInfo(source).Length;
        if (isImage && (length is <= 0 or > maxEncodedImage))
            throw new InvalidDataException("Изображение должно занимать от 1 байта до 64 МиБ.");
        if (length > Limit) throw new InvalidDataException("Файл превышает 512 МиБ.");
        string output = Path.Combine(folder, "wallpaper" + (extension == ".avi" ? ".mp4" : extension));
        if (extension == ".avi")
        {
            if (convertAvi is null) throw new InvalidDataException("Преобразование AVI доступно в Windows.");
            await convertAvi(source, output, token);
        }
        else if (move) File.Move(source, output);
        else
        {
            await using var input = File.OpenRead(source);
            await CopyBounded(input, output, isImage ? maxEncodedImage : Limit, token);
        }
        if (isImage)
        {
            await using var image = File.OpenRead(output);
            if (image.Length is <= 0 or > maxEncodedImage)
                throw new InvalidDataException("Изображение должно занимать от 1 байта до 64 МиБ.");
            var bytes = new byte[(int)image.Length];
            await image.ReadExactlyAsync(bytes, token);
            await Task.Run(() => SceneTexture.ValidateStandalone(bytes, extension), token);
        }
        return output;
    }

    internal static bool IsWallpaperDownload(string extension) => MediaTypes.Contains(extension) || ModelTypes.Contains(extension) || ArchiveTypes.Contains(extension) ||
        extension.Equals(".pkg", StringComparison.OrdinalIgnoreCase);

    public async Task<Wallpaper> Download(string link, IProgress<DownloadProgress>? progress = null, CancellationToken token = default)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !string.IsNullOrEmpty(uri.UserInfo)) throw new InvalidDataException("Введите ссылку HTTPS.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        if (VsThemes.IsSite(uri))
        {
            var resolved = await VsThemes.Open(Http, uri, timeout.Token);
            using var file = resolved.Response;
            return await SaveDownload(file, resolved.Name, link, progress, timeout.Token);
        }
        string name = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
        if (!IsWallpaperDownload(Path.GetExtension(name))) throw new InvalidDataException("Формат файла в ссылке не поддерживается.");
        using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        return await SaveDownload(response, name, null, progress, timeout.Token);
    }

    internal Task<VsThemes.Preview> InspectVsThemes(Uri page, CancellationToken token) => VsThemes.Inspect(Http, page, token);

    private async Task<Wallpaper> SaveDownload(HttpResponseMessage response, string name, string? sourceUrl,
        IProgress<DownloadProgress>? progress, CancellationToken token)
    {
        string extension = Path.GetExtension(name).ToLowerInvariant();
        if (!IsWallpaperDownload(extension)) throw new InvalidDataException("Формат скачанного файла не поддерживается.");
        string temporary = Path.Combine(store.Root, Guid.NewGuid().ToString("N") + extension);
        bool created = false;
        try
        {
            long? total = response.Content.Headers.ContentLength;
            if (total > Limit) throw new InvalidDataException("Файл превышает 512 МиБ.");
            await using (var source = await response.Content.ReadAsStreamAsync(token))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                created = true;
                long copied = await CopyBounded(source, output, Limit, token,
                    progress is null ? null : received => progress.Report(new(received, total)));
                if (total is long size && copied != size) throw new InvalidDataException("Файл скачан не полностью.");
            }
            return await ImportFile(temporary, Path.GetFileNameWithoutExtension(name), extension, move: true, sourceUrl, token);
        }
        finally { if (created) File.Delete(temporary); }
    }

    public Task<Wallpaper> Stage(string name, Func<string, Task<string>> write, CancellationToken token = default) =>
        Stage(name, async directory => new ImportResult(await write(directory)), token);

    private async Task<Wallpaper> Stage(string name, Func<string, Task<ImportResult>> write, CancellationToken token)
    {
        string id = Guid.NewGuid().ToString("N");
        string directory = Path.Combine(store.Media, id);
        Directory.CreateDirectory(directory);
        try
        {
            ImportResult result = await write(directory);
            foreach (string html in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                .Where(file => Path.GetExtension(file).ToLowerInvariant() is ".html" or ".htm"))
            {
                if (new FileInfo(html).Length > 8 * 1024 * 1024)
                    throw new InvalidDataException("HTML-файл превышает 8 МиБ.");
                string document = await File.ReadAllTextAsync(html, token);
                int doctypeEnd = document.TrimStart().StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase)
                    ? document.IndexOf('>') : -1;
                if (doctypeEnd >= 0) document = document[(doctypeEnd + 1)..];
                await File.WriteAllTextAsync(html, "<!doctype html><meta charset=\"utf-8\">" + WallpaperPolicy.ContentSecurityPolicy + document, token);
            }
            if (!File.Exists(result.File)) throw new InvalidDataException("Не найден файл обоев.");
            if (Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length) > Limit)
                throw new InvalidDataException("Проект превышает 512 МиБ.");
            token.ThrowIfCancellationRequested();
            string title = !string.IsNullOrWhiteSpace(result.Title) ? result.Title : string.IsNullOrWhiteSpace(name) ? "Обои" : name;
            var item = new Wallpaper(id, title, "Abstract", result.File, false, false) { Details = result.Details ?? new() };
            store.Insert(item);
            return item;
        }
        catch
        {
            Directory.Delete(directory, true);
            throw;
        }
    }

    internal static Task Extract(string path, string directory, CancellationToken token) =>
        Task.Run(() => ArchiveFiles.Extract(path, directory, allowWallpaperProjects: false, token), token);

    public static async Task<long> CopyBounded(Stream source, string destination, long limit, CancellationToken token,
        Action<long>? progress = null, uint? expectedCrc = null)
    {
        bool created = false;
        try
        {
            await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
            created = true;
            return await CopyBounded(source, output, limit, token, progress, expectedCrc);
        }
        catch
        {
            if (created) File.Delete(destination);
            throw;
        }
    }

    internal static async Task<long> CopyBounded(Stream source, Stream output, long limit, CancellationToken token,
        Action<long>? progress = null, uint? expectedCrc = null)
    {
        var buffer = new byte[65536];
        long total = 0;
        long lastReport = 0;
        uint crc = uint.MaxValue;
        while (true)
        {
            int count = await source.ReadAsync(buffer.AsMemory(), token);
            if (count == 0)
            {
                if (expectedCrc is uint expected && ~crc != expected)
                    throw new InvalidDataException("Проверка CRC архива не пройдена.");
                progress?.Invoke(total);
                return total;
            }
            total += count;
            if (expectedCrc.HasValue) crc = Crc32.Append(crc, buffer.AsSpan(0, count));
            if (total > limit) throw new InvalidDataException("Превышен допустимый размер файла.");
            await output.WriteAsync(buffer.AsMemory(0, count), token);
            if (progress is not null && Environment.TickCount64 - lastReport >= 150)
            {
                progress(total);
                lastReport = Environment.TickCount64;
            }
        }
    }
}
