using System.IO.Compression;
using System.Text.Json;
using SharpCompress.Archives;

namespace LiveDeskEngine.Library;

internal static class ArchiveFiles
{
    private sealed record Entry(string Name, long Length, bool Directory, bool Unsafe, uint? Crc, Func<Stream> Open);
    private static readonly HashSet<string> Media = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".webm", ".mov", ".avi", ".gif", ".png", ".jpg", ".jpeg", ".bmp", ".html", ".htm",
        ".js", ".mjs", ".css", ".json", ".glsl", ".frag", ".vert", ".woff", ".woff2",
        ".wav", ".mp3", ".ogg", ".webp", ".avif", ".svg", ".wasm", ".obj", ".gltf", ".glb"
    };

    private static readonly HashSet<string> SceneAssets = new(StringComparer.OrdinalIgnoreCase)
        { ".tex", ".dxs", ".pdf", ".url", ".txt" };

    public static async Task Extract(string path, string directory, bool allowWallpaperProjects, CancellationToken token)
    {
        if (new FileInfo(path).Length > Importer.Limit)
            throw new InvalidDataException("Архив превышает 512 МиБ.");
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".zip")
        {
            using var zip = ZipFile.OpenRead(path);
            if (zip.Entries.Count > 1000) throw new InvalidDataException("В архиве более 1 000 записей.");
            await Extract(zip.Entries.Select(item => new Entry(item.FullName, item.Length,
                item.FullName.EndsWith('/') || item.FullName.EndsWith('\\'),
                ((item.ExternalAttributes >> 16) & 0xF000) == 0xA000 || (item.ExternalAttributes & 0x400) != 0,
                item.Crc32, item.Open)).ToArray(), directory, allowWallpaperProjects, token);
            return;
        }
        using var archive = ArchiveFactory.OpenArchive(path);
        if (!extension.Equals(".rar", StringComparison.OrdinalIgnoreCase) && extension != ".7z")
            throw new InvalidDataException("Неизвестный формат архива.");
        var entries = archive.Entries.Take(1001).Select(item => new Entry(item.Key ?? "", item.Size, item.IsDirectory,
            item.IsEncrypted || !string.IsNullOrEmpty(item.LinkTarget),
            item.Crc == 0 && item.Size > 0 ? null : unchecked((uint)item.Crc), item.OpenEntryStream)).ToArray();
        if (entries.Length > 1000) throw new InvalidDataException("В архиве более 1 000 записей.");
        await Extract(entries, directory, allowWallpaperProjects, token);
    }

    private static async Task Extract(Entry[] entries, string directory, bool allowWallpaperProjects, CancellationToken token)
    {
        long remaining = Importer.Limit;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string[] names = entries.Where(entry => !entry.Directory).Select(entry =>
            Path.GetFileName(entry.Name.Replace('\\', '/'))).ToArray();
        bool packaged = allowWallpaperProjects && names.Contains("scene.pkg", StringComparer.OrdinalIgnoreCase);
        bool hasProject = allowWallpaperProjects &&
            (packaged || names.Contains("scene.json", StringComparer.OrdinalIgnoreCase) || names.Contains("project.json", StringComparer.OrdinalIgnoreCase));
        bool webProject = allowWallpaperProjects && IsWebProject(entries);
        bool has3DModel = names.Any(name => new[] { ".obj", ".gltf", ".glb" }.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase));
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            string[] segments = entry.Name.Replace('\\', '/').TrimEnd('/').Split('/');
            if (entry.Unsafe || segments.Any(segment => segment is "" or "." or ".." ||
                segment.Any(character => char.IsControl(character) || "<>:\"|?*".Contains(character)) ||
                segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || segment.TrimEnd(' ', '.') != segment ||
                IsDeviceName(segment)))
                throw new InvalidDataException("В архиве есть небезопасный путь, ссылка или зашифрованная запись.");
            if (entry.Directory) continue;
            string file = segments[^1];
            string kind = Path.GetExtension(file);
            string destination = Path.Combine(directory, Path.Combine(segments));
            if (!paths.Add(destination) || entry.Length < 0 || entry.Length > remaining)
                throw new InvalidDataException("Дублирующаяся запись или превышен лимит архива.");
            bool isPackage = file.Equals("scene.pkg", StringComparison.OrdinalIgnoreCase);
            bool ignorable = hasProject && SceneAssets.Contains(kind) && !kind.Equals(".tex", StringComparison.OrdinalIgnoreCase);
            if (!ignorable && !Media.Contains(kind) && !(hasProject && (isPackage || SceneAssets.Contains(kind))) &&
                !(webProject && kind.Equals(".data", StringComparison.OrdinalIgnoreCase)) &&
                !(has3DModel && kind.Equals(".bin", StringComparison.OrdinalIgnoreCase)) &&
                !(has3DModel && kind.Equals(".mtl", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"Файл в архиве не поддерживается: {file}");
            if (ignorable || packaged && !isPackage && !file.Equals("project.json", StringComparison.OrdinalIgnoreCase) &&
                !IsPreview(kind))
            {
                remaining -= entry.Length;
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await using var source = entry.Open();
            long copied = await Importer.CopyBounded(source, destination, entry.Length, token, expectedCrc: entry.Crc);
            if (copied != entry.Length) throw new InvalidDataException("Размер распакованного файла не совпал с записью архива.");
            remaining -= copied;
        }
    }

    private static bool IsWebProject(Entry[] entries)
    {
        Entry[] manifests = entries.Where(entry => !entry.Directory &&
            Path.GetFileName(entry.Name.Replace('\\', '/')).Equals("project.json", StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (manifests.Length != 1 || manifests[0].Length is < 2 or > 1024 * 1024) return false;

        try
        {
            using var stream = manifests[0].Open();
            // Archive metadata is untrusted. Bound decompression even during this
            // preliminary inspection, before the normal extraction checks run.
            byte[]? content = ReadManifest(stream, (int)manifests[0].Length);
            if (content is null) return false;
            using var document = JsonDocument.Parse(content.AsMemory(0, (int)manifests[0].Length), new JsonDocumentOptions { MaxDepth = 48 });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String ||
                !string.Equals(type.GetString(), "web", StringComparison.OrdinalIgnoreCase) ||
                !root.TryGetProperty("file", out var file) || file.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(file.GetString()))
                return false;

            string manifestPath = manifests[0].Name.Replace('\\', '/');
            int separator = manifestPath.LastIndexOf('/');
            string prefix = separator < 0 ? "" : manifestPath[..(separator + 1)];
            string entryPath = prefix + ScenePackage.Normalize(file.GetString()!);
            var files = new HashSet<string>(entries.Where(entry => !entry.Directory)
                .Select(entry => entry.Name.Replace('\\', '/')), StringComparer.OrdinalIgnoreCase);
            bool hasEntry = files.Contains(entryPath);
            bool hasData = files.Any(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith(".data", StringComparison.OrdinalIgnoreCase));
            bool hasWasm = files.Any(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith(".wasm", StringComparison.OrdinalIgnoreCase));
            return hasEntry && hasData && hasWasm;
        }
        catch (Exception error) when (error is JsonException or IOException or InvalidDataException or ArgumentException)
        {
            return false;
        }
    }

    internal static byte[]? ReadManifest(Stream stream, int expectedLength)
    {
        byte[] content = new byte[checked(expectedLength + 1)];
        int length = 0;
        while (length < content.Length)
        {
            int read = stream.Read(content, length, content.Length - length);
            if (read == 0) break;
            length += read;
        }
        return length == expectedLength ? content : null;
    }

    internal static bool IsPreview(string kind) => new[] { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp" }
        .Contains(kind, StringComparer.OrdinalIgnoreCase);

    internal static bool IsDeviceName(string segment)
    {
        string name = segment.Split('.')[0].ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            name.Length == 4 && (name.StartsWith("COM") || name.StartsWith("LPT")) && "123456789¹²³".Contains(name[3]);
    }
}
