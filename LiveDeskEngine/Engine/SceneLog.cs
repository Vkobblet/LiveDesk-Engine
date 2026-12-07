using System.Text;

namespace LiveDeskEngine.Engine;

internal sealed class SceneLog
{
    private readonly object gate = new();
    public string Path { get; }

    public SceneLog(string root) => Path = System.IO.Path.Combine(root, "Logs", "scene-engine.log");

    public void AppendSnapshot(StringBuilder report)
    {
        lock (gate)
        {
            AppendFile(report, Path + ".old");
            AppendFile(report, Path);
        }
    }

    internal static void AppendFile(StringBuilder report, string path)
    {
        string name = System.IO.Path.GetFileName(path);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            string contents = reader.ReadToEnd();
            report.AppendLine().AppendLine(name).AppendLine(contents);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            report.AppendLine().AppendLine(name).AppendLine($"Не удалось прочитать журнал: {error.Message}");
        }
    }

    public void Write(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                if (new FileInfo(Path) is { Exists: true, Length: > 1048576 }) File.Move(Path, Path + ".old", overwrite: true);
                string safe = message.Replace('\r', ' ').Replace('\n', ' ');
                File.AppendAllText(Path, DateTimeOffset.UtcNow.ToString("O") + " " + safe[..Math.Min(safe.Length, 8000)] + Environment.NewLine);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
