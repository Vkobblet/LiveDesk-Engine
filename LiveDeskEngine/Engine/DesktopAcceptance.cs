using System.Drawing;
using System.Text;
using LiveDeskEngine.Library;
using Forms = System.Windows.Forms;

namespace LiveDeskEngine.Engine;

internal static class DesktopAcceptance
{
    private static readonly (string Id, string Kind, int Required)[] Cases =
        [("diagnostic-png", "PNG", 1), ("diagnostic-mp4", "MP4", 2),
         ("diagnostic-html", "HTML", 2), ("diagnostic-gif", "GIF", 2)];
    private static readonly Color[] Colors =
        [Color.FromArgb(228, 40, 52), Color.FromArgb(35, 208, 83), Color.FromArgb(38, 96, 231)];

    public static async Task<string> Run(Store store, WallpaperEngine engine, CancellationToken token)
    {
        string log = Path.Combine(store.Root, "Logs", "desktop-test.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        var report = new StringBuilder().AppendLine(DateTimeOffset.Now.ToString("O")).AppendLine(engine.Diagnostics());
        var screen = Forms.Screen.PrimaryScreen;
        if (screen is null) throw new InvalidOperationException("Основной монитор не найден.");
        var catalog = store.List().ToDictionary(item => item.Id);
        engine.BeginAcceptanceTest(true);
        try
        {
            using var pixel = new Bitmap(1, 1);
            using var graphics = Graphics.FromImage(pixel);
            foreach (var test in Cases)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    engine.AssignAcceptanceTest(screen.DeviceName, catalog[test.Id]);
                    await engine.WaitUntilReady(screen.DeviceName, catalog[test.Id], token);
                    var colors = new HashSet<int>();
                    for (int attempt = 0; attempt < 36; attempt++)
                    {
                        token.ThrowIfCancellationRequested();
                        if (Sample(graphics, pixel, screen.Bounds) is int matched) colors.Add(matched);
                        if (colors.Count >= test.Required) break;
                        await Task.Delay(110, token);
                    }
                    report.AppendLine($"{test.Kind}: {(colors.Count >= test.Required ? "ПРОЙДЕНО" : "НЕ ПОДТВЕРЖДЕНО")} · цветов {colors.Count}/{test.Required}.");
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    report.AppendLine($"{test.Kind}: ОШИБКА · {error.Message}");
                }
                report.AppendLine(engine.Diagnostics());
            }
        }
        finally
        {
            engine.BeginAcceptanceTest(false);
            File.WriteAllText(log, report.ToString());
            engine.LogDiagnostic("Автоматический тест рабочего стола: " + log);
        }
        return log;
    }

    private static int? Sample(Graphics graphics, Bitmap pixel, Rectangle bounds)
    {
        var votes = new int[Colors.Length];
        foreach ((double x, double y) in new[] { (.55, .42), (.72, .57), (.84, .70) })
        {
            graphics.CopyFromScreen(bounds.Left + (int)(bounds.Width * x), bounds.Top + (int)(bounds.Height * y),
                0, 0, new Size(1, 1), CopyPixelOperation.SourceCopy);
            var real = pixel.GetPixel(0, 0);
            for (int index = 0; index < Colors.Length; index++)
            {
                Color expected = Colors[index];
                int distance = Math.Abs(real.R - expected.R) + Math.Abs(real.G - expected.G) + Math.Abs(real.B - expected.B);
                if (distance <= 70 && ++votes[index] >= 2) return index;
            }
        }
        return null;
    }
}
