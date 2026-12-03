using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LiveDeskEngine.Library;

namespace LiveDeskEngine.Engine;

internal static class NativeScenePreview
{
    private static readonly string HostPath = Path.Combine(AppContext.BaseDirectory, "SceneEngine", "rinka-host.exe");
    private static readonly string? HostHash = typeof(NativeScenePreview).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .SingleOrDefault(attribute => attribute.Key == "NativeSceneHostHash")?.Value;

    internal static bool Available => HostHash is { Length: 64 } && File.Exists(HostPath);

    internal static async Task Run(Wallpaper item, string assetDirectory, Func<string[], bool> acceptPartial, bool russian, CancellationToken token, Func<IDisposable>? suspendExisting = null, Action? trialStarted = null)
    {
        string T(string ru, string en) => russian ? ru : en;
        if (!Available) throw new InvalidOperationException("Сборка не содержит нативный модуль сцен.");
        using (var binary = File.OpenRead(HostPath))
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(binary)), HostHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Контрольная сумма модуля сцен не совпала.");
        string original = item.OriginalFile ?? throw new InvalidDataException("Исходный scene.pkg недоступен.");
        string temporary = Directory.CreateTempSubdirectory("livedesk-native-").FullName;
        try
        {
            string workshop = Directory.CreateDirectory(Path.Combine(temporary, "workshop")).FullName;
            bool hasConfiguredAssets = !string.IsNullOrWhiteSpace(assetDirectory);
            string assets = !hasConfiguredAssets
                ? Directory.CreateDirectory(Path.Combine(temporary, "empty-assets")).FullName
                : OriginalSceneAssetsDirectory.Resolve(assetDirectory);
            if (!Directory.Exists(assets))
                throw new DirectoryNotFoundException(T(
                    "Папка ресурсов сцены недоступна. Выбери её заново в настройках или сбрось выбор.",
                    "The scene assets folder is unavailable. Select it again in Settings or clear the setting."));
            string converted = Path.Combine(temporary, "converted");
            string packagePath = original;
            if (!Path.GetExtension(original).Equals(".pkg", StringComparison.OrdinalIgnoreCase))
            {
                string extracted = Directory.CreateDirectory(Path.Combine(temporary, "incoming")).FullName;
                await ArchiveFiles.Extract(original, extracted, allowWallpaperProjects: true, token);
                string[] packages = Directory.EnumerateFiles(extracted, "*", SearchOption.AllDirectories)
                    .Where(path => Path.GetFileName(path).Equals("scene.pkg", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                if (packages.Length != 1) throw new InvalidDataException("Для нативного рендеринга нужен один scene.pkg.");
                packagePath = packages[0];
            }
            await using (var source = File.OpenRead(packagePath))
            {
                _ = new ScenePackage(source);
                source.Position = 0;
                await Importer.CopyBounded(source, Path.Combine(workshop, "scene.pkg"), Importer.Limit, token);
            }
            await File.WriteAllTextAsync(Path.Combine(workshop, "project.json"),
                JsonSerializer.Serialize(new { title = item.Name, type = "scene", file = "scene.json" }), token);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            string report = await RunHost(temporary, timeout.Token, "import", workshop, "--out", converted, "--assets", assets, "--allow-partial");
            var result = NativeImportResult.Parse(report);
            string manifest = Path.Combine(converted, "project.json");
            string[] importNotes = hasConfiguredAssets ? result.Restrictions :
            [
                T("Папка оригинальных ресурсов не настроена: встроенные эффекты и текстуры могут отсутствовать.",
                  "No original assets folder is configured: built-in effects and textures may be unavailable."),
                .. result.Restrictions
            ];
            if (!result.Written || !File.Exists(manifest))
                throw new InvalidDataException(string.Join(Environment.NewLine, new[]
                {
                    T("Конвертер не создал сцену. Отрисовка не запускалась.",
                      "The importer did not create a scene. Rendering was not attempted.")
                }.Concat(importNotes)));
            if (new FileInfo(manifest).Length > 4 * 1024 * 1024 ||
                Directory.EnumerateFiles(converted, "*", SearchOption.AllDirectories).Sum(path => new FileInfo(path).Length) > Importer.Limit)
                throw new InvalidDataException("Сконвертированный проект превышает допустимый размер.");
            NativeMotionCandidates candidates;
            await using (var stream = File.OpenRead(manifest))
            {
                using var project = await JsonDocument.ParseAsync(stream, cancellationToken: token);
                candidates = NativeImportResult.InspectMotion(project.RootElement);
            }
            string motionSummary = T(
                $"После импорта: слоёв частиц: {candidates.ParticleLayers}, анимированных мешей: {candidates.AnimatedMeshes}, эффектов с g_Time: {candidates.TimeDrivenEffects}. Отрисовка ещё не проверена.",
                $"After import: {candidates.ParticleLayers} particle layers, {candidates.AnimatedMeshes} animated meshes, {candidates.TimeDrivenEffects} effects using g_Time. Rendering has not been verified.");
            string[] details = [motionSummary, .. importNotes];
            if (!candidates.Any)
                throw new InvalidDataException(string.Join(Environment.NewLine, new[]
                {
                    T("Конвертер не перенёс распознаваемую анимацию. Отрисовка не запускалась.",
                      "No recognizable animation survived conversion. Rendering was not attempted.")
                }.Concat(details)));
            if ((result.Restrictions.Length != 0 || suspendExisting is not null) && !acceptPartial(details)) return;
            if (suspendExisting is null)
                await RunHost(temporary, token, "preview", converted);
            else
            {
                string display = System.Windows.Forms.Screen.PrimaryScreen?.DeviceName ??
                    throw new InvalidOperationException(T("Основной монитор недоступен.", "The primary display is unavailable."));
                using var previous = suspendExisting();
                await NativeDesktopTrial.Run(HostPath, temporary, converted, display, trialStarted ?? (() => { }), token);
            }
        }
        finally
        {
            try { Directory.Delete(temporary, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task<string> RunHost(string workingDirectory, CancellationToken token, params string[] arguments)
    {
        var start = new ProcessStartInfo(HostPath)
        {
            WorkingDirectory = workingDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить нативный рендерер.");
        using var terminate = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        var output = ReadBounded(process.StandardOutput, 2 * 1024 * 1024);
        var errors = ReadBounded(process.StandardError, 8192);
        await Task.WhenAll(output, errors, process.WaitForExitAsync());
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new InvalidOperationException($"Нативный рендерер: код {process.ExitCode}.{Environment.NewLine}{await errors}");
        return await output;
    }

    private static async Task<string> ReadBounded(StreamReader reader, int limit)
    {
        var result = new StringBuilder();
        var buffer = new char[4096];
        int length;
        while ((length = await reader.ReadAsync(buffer.AsMemory())) > 0)
            result.Append(buffer, 0, Math.Min(length, limit - result.Length));
        return result.ToString();
    }
}
