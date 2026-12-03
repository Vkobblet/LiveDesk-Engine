namespace LiveDeskEngine.Library;

internal sealed class BrowserInbox
{
    private readonly string folder;
    private readonly TimeSpan poll;
    private readonly HashSet<string> existing;
    private readonly Dictionary<string, Sample> samples = new(StringComparer.OrdinalIgnoreCase);
    private sealed record Sample(long Length, DateTime WriteTime, int Unchanged);

    public BrowserInbox(string folder, TimeSpan? poll = null)
    {
        this.folder = folder;
        this.poll = poll ?? TimeSpan.FromSeconds(1);
        Directory.CreateDirectory(folder);
        existing = Directory.EnumerateFiles(folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public async Task<string> Wait(CancellationToken token)
    {
        using var timer = new PeriodicTimer(poll);
        while (await timer.WaitForNextTickAsync(token))
        {
            var candidates = Directory.EnumerateFiles(folder).Where(path => !existing.Contains(path) &&
                Importer.IsWallpaperDownload(Path.GetExtension(path))).ToArray();
            if (candidates.Length > 1)
                throw new InvalidDataException("Скачано несколько файлов. Выберите нужные обои через «Импорт».");
            if (candidates.Length == 0) continue;
            string candidate = candidates[0];
            try
            {
                var info = new FileInfo(candidate);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Импорт ссылки на внешний файл запрещён.");
                if (info.Length > Importer.Limit)
                    throw new InvalidDataException("Скачанный файл превышает 512 МиБ.");
                if (info.Length == 0) continue;
                samples.TryGetValue(candidate, out var previous);
                int unchanged = previous?.Length == info.Length && previous.WriteTime == info.LastWriteTimeUtc
                    ? previous.Unchanged + 1 : 0;
                samples[candidate] = new(info.Length, info.LastWriteTimeUtc, unchanged);
                if (unchanged < 2) continue;
                using var handle = File.Open(candidate, FileMode.Open, FileAccess.Read, FileShare.None);
                if (handle.Length == info.Length) return candidate;
            }
            catch (FileNotFoundException) { }
            catch (IOException error) when (error.GetType() != typeof(InvalidDataException)) { }
        }
        throw new OperationCanceledException(token);
    }
}
