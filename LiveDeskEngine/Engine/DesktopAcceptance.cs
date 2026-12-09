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
        bool active = false;
        try
        {
            token.ThrowIfCancellationRequested();
            var target = CurrentTarget() ?? throw new InvalidOperationException("Основной монитор не найден.");
            void VerifyTarget()
            {
                if (!target.Matches(CurrentTarget())) throw new DesktopChangedException();
            }

            report.AppendLine($"Проверяем основной монитор: {target.DeviceName}, границы {target.Bounds}.");
            var catalog = store.List().ToDictionary(item => item.Id);
            engine.BeginAcceptanceTest(true);
            active = true;
            using var pixel = new Bitmap(1, 1);
            using var graphics = Graphics.FromImage(pixel);
            foreach (var test in Cases)
            {
                token.ThrowIfCancellationRequested();
                VerifyTarget();
                try
                {
                    engine.AssignAcceptanceTest(target.DeviceName, catalog[test.Id]);
                    await engine.WaitUntilReady(target, catalog[test.Id], VerifyTarget, token);
                    var colors = new HashSet<int>();
                    for (int attempt = 0; attempt < 36; attempt++)
                    {
                        token.ThrowIfCancellationRequested();
                        VerifyTarget();
                        if (Sample(graphics, pixel, target.Bounds) is int matched) colors.Add(matched);
                        if (colors.Count >= test.Required) break;
                        await Task.Delay(110, token);
                    }
                    report.AppendLine($"{test.Kind}: {(colors.Count >= test.Required ? "ПРОЙДЕНО" : "НЕ ПОДТВЕРЖДЕНО")} · цветов {colors.Count}/{test.Required}.");
                }
                catch (Exception error) when (error is not (OperationCanceledException or DesktopChangedException))
                {
                    report.AppendLine($"{test.Kind}: ОШИБКА · {error.Message}");
                }
                report.AppendLine(engine.Diagnostics());
            }
        }
        catch (OperationCanceledException)
        {
            report.AppendLine("Тест отменён. Непроверенные форматы не считаются пройденными.");
            throw;
        }
        catch (Exception error)
        {
            report.AppendLine("Тест прерван: " + error.Message);
            throw;
        }
        finally
        {
            if (active) engine.BeginAcceptanceTest(false);
            DesktopProbe.SaveReport(log, report.ToString());
            engine.LogDiagnostic("Автоматический тест рабочего стола: " + log);
        }
        return log;
    }

    private static DesktopProbe.Target? CurrentTarget() =>
        Forms.Screen.PrimaryScreen is { } display ? new(display.DeviceName, display.Bounds) : null;

    private sealed class DesktopChangedException()
        : InvalidOperationException("Основной монитор или его границы изменились. Запустите тест ещё раз.") { }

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
