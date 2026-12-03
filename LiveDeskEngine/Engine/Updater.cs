using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using LiveDeskEngine.Library;

namespace LiveDeskEngine.Engine;

internal static class Updater
{
    private static readonly HttpClient Http = new(new HttpClientHandler
        { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30) };

    public static async Task<ReleaseUpdate?> Check(Settings settings, CancellationToken token)
    {
        if (!UpdateCatalog.IsHttps(settings.UpdateManifest, out var address) || address is null ||
            string.IsNullOrWhiteSpace(settings.UpdatePublicKey))
            throw new InvalidDataException("Настройте HTTPS-адрес манифеста и открытый ключ обновлений.");
        var version = Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(1, 3, 0, 0);
        return await UpdateCatalog.Check(Http, address, settings.UpdatePublicKey, version, token);
    }

    public static async Task<string> Stage(Store store, ReleaseUpdate release, CancellationToken token)
    {
        bool portable = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"));
        string directory = Path.Combine(store.Root, "Updates");
        if (portable)
        {
            var application = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
            if (!application.Name.Equals("app", StringComparison.OrdinalIgnoreCase) || application.Parent is not { } parent ||
                !parent.Name.Equals("Portable", StringComparison.OrdinalIgnoreCase) || parent.Parent is null)
                throw new InvalidOperationException("Для автоматического обновления портативной версии требуется раскладка Portable\\app.");
            directory = parent.Parent.FullName;
        }

        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "LiveDeskUpdate-" + Guid.NewGuid().ToString("N") + ".exe");
        await UpdateCatalog.Download(Http, release, path, token);
        return path;
    }

    public static void Apply(string path, ReleaseUpdate release)
    {
        var portable = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"));
        const string script = """
            $ErrorActionPreference = 'Stop'
            $oldProcess = Get-Process -Id ([int]$env:LD_UPDATE_PID) -ErrorAction SilentlyContinue
            if ($oldProcess -and !$oldProcess.WaitForExit(45000)) { exit 1 }
            $actual = (Get-FileHash -LiteralPath $env:LD_UPDATE_FILE -Algorithm SHA256).Hash
            if ($actual -ne $env:LD_UPDATE_HASH) { exit 2 }
            $setup = Start-Process -FilePath $env:LD_UPDATE_FILE -ArgumentList $env:LD_UPDATE_ARGS -Wait -PassThru
            if ($setup.ExitCode -ne 0) { exit $setup.ExitCode }
            Remove-Item -LiteralPath $env:LD_UPDATE_FILE -Force
            Start-Process -FilePath $env:LD_UPDATE_APP
            """;
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
            { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", script })
            start.ArgumentList.Add(argument);
        start.Environment["LD_UPDATE_PID"] = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["LD_UPDATE_FILE"] = path;
        start.Environment["LD_UPDATE_ARGS"] = portable ? "/PORTABLE /S" : "/S";
        start.Environment["LD_UPDATE_HASH"] = release.Sha256;
        start.Environment["LD_UPDATE_APP"] = Environment.ProcessPath!;
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить обновление.");
    }
}
