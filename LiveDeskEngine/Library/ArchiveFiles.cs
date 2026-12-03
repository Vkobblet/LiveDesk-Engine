using System.IO.Compression;
using SharpCompress.Archives;

namespace LiveDeskEngine.Library;

internal static class ArchiveFiles
{
    private sealed record Entry(string Name, long Length, bool Directory, bool Unsafe, uint? Crc, Func<Stream> Open);
    private static readonly HashSet<string> Media = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".webm", ".mov", ".avi", ".gif", ".png", ".jpg", ".jpeg", ".html", ".htm",
        ".js", ".mjs", ".css", ".json", ".glsl", ".frag", ".vert", ".woff", ".woff2",
        ".wav", ".mp3", ".ogg", ".webp", ".avif", ".svg", ".wasm"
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
        var files = entries.Where(entry => !entry.Directory).Select(entry => entry.Name.Replace('\\', '/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        string[] names = files.Select(Path.GetFileName).OfType<string>().ToArray();
        bool packaged = allowWallpaperProjects && names.Contains("scene.pkg", StringComparer.OrdinalIgnoreCase);
        bool hasProject = allowWallpaperProjects &&
            (packaged || names.Contains("scene.json", StringComparer.OrdinalIgnoreCase) || names.Contains("project.json", StringComparer.OrdinalIgnoreCase));
        bool hasWebEntry = allowWallpaperProjects && !packaged && names.Any(name =>
            Path.GetExtension(name) is string extension &&
            (extension.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".htm", StringComparison.OrdinalIgnoreCase)));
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
            bool data = kind.Equals(".data", StringComparison.OrdinalIgnoreCase);
            bool ignorable = hasProject && SceneAssets.Contains(kind) && !kind.Equals(".tex", StringComparison.OrdinalIgnoreCase)
                || packaged && data; // A packaged scene's extra data is never extracted or executed.
            string stem = data ? string.Join('/', segments)[..^kind.Length] : "";
            bool webData = data && hasWebEntry && files.Contains(stem + ".wasm") &&
                (files.Contains(stem + ".loader.js") || files.Contains(stem + ".js"));
            if (!ignorable && !webData && !Media.Contains(kind) && !(hasProject && (isPackage || SceneAssets.Contains(kind))))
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

    internal static bool IsPreview(string kind) => new[] { ".jpg", ".jpeg", ".png", ".gif", ".webp" }
        .Contains(kind, StringComparer.OrdinalIgnoreCase);

    internal static bool IsDeviceName(string segment)
    {
        string name = segment.Split('.')[0].ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            name.Length == 4 && (name.StartsWith("COM") || name.StartsWith("LPT")) && "123456789¹²³".Contains(name[3]);
    }
}
