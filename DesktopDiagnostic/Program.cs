using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using LiveDeskEngine.Engine;

internal static class Program
{
    private const string WindowClass = "LiveDeskDesktopDiagnostic";
    private static readonly WindowProc Callback = HandleMessage;
    private static readonly uint[] Colors = [0xFFE82834, 0xFF23D053, 0xFF2660E7];

    private static object RegistrationScope(WebView2Registration.Reading reading) =>
        new { status = RegistrationStatus(reading.State), version = reading.Version?.ToString() };

    private static string RegistrationStatus(WebView2Registration.Status state) =>
        state == WebView2Registration.Status.Registered ? "Alive" : state.ToString();

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Contains("--webview2-registration"))
        {
            var (machine, user) = WebView2Registration.Read();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                status = RegistrationStatus(WebView2Registration.Combine(machine, user)),
                machine = RegistrationScope(machine),
                user = RegistrationScope(user)
            }));
            return 0;
        }

        var report = Path.Combine(Path.GetTempPath(), $"LiveDesk-DesktopDiagnostic-{DateTime.Now:yyyyMMdd-HHmmss-fff}.log");
        using var writer = new StreamWriter(report, false, Encoding.UTF8) { AutoFlush = true };
        void Log(string message)
        {
            writer.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {message}");
            Console.WriteLine(message);
        }
        int status = 1;
        try
        {
            Log("LiveDesk Engine 1.4 — DesktopDiagnostic");
            Log(DesktopSystem.WindowsBuild());
            Log(DesktopSystem.AnimationStatus());
            Log(DesktopSystem.ConcurrentWallpapers());
            DesktopShell.Snapshot(Log);
            if (args.Contains("--report-only"))
            {
                Log("Снимок завершён. Тестовые окна не создавались.");
                return 0;
            }
            Console.WriteLine("Закройте приложения живых обоев через их меню. Нажмите Enter и сверните это окно за 8 секунд. Затем дождитесь конца всех проб (до минуты).");
            if (Console.ReadLine() is null) throw new InvalidOperationException("Для теста требуется интерактивная консоль.");
            Thread.Sleep(8000);
            Log(DesktopSystem.ConcurrentWallpapers());
            var hosts = DesktopShell.FindHosts(Log);
            DesktopShell.Snapshot(Log);
            if (hosts.Count == 0) throw new InvalidOperationException("Ни одного слоя за значками не обнаружено.");
            var bounds = new Rectangle(0, 0, GetSystemMetrics(0), GetSystemMetrics(1));
            if (bounds.Width < 1 || bounds.Height < 1) throw new InvalidOperationException("Основной монитор недоступен.");
            Log($"Основной монитор: {bounds}. Экранов: {GetSystemMetrics(80)}.");
            nint instance = GetModuleHandle(null);
            var definition = new WindowDefinition { Size = (uint)Marshal.SizeOf<WindowDefinition>(),
                Callback = Marshal.GetFunctionPointerForDelegate(Callback), Instance = instance, ClassName = WindowClass };
            if (RegisterClassEx(ref definition) == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "RegisterClassEx");
            var passed = new List<string>();
            foreach (var host in hosts)
            {
                Log(host.ToString());
                Log("Parent: " + DesktopShell.Describe(host.Parent));
                try
                {
                    if (Probe(host, instance, bounds, Log)) passed.Add(host.Method);
                }
                catch (Exception error)
                {
                    Log($"Проба завершилась ошибкой: 0x{error.HResult:X8} {error.Message}");
                }
            }
            Log(passed.Count > 0
                ? "Смена кадров обнаружена на экране: " + string.Join(", ", passed)
                : "Смена кадров не подтверждена. Сопоставьте Win32, DirectX и показания пикселей в журнале.");
            status = passed.Count > 0 ? 0 : 1;
            if (passed.Count > 0)
            {
                try
                {
                    DesktopSystem.RecordAttachmentPreference(passed[0]);
                    Log("LiveDesk 1.4 начнёт с подтверждённого способа: " + passed[0]);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Log("Не удалось сохранить приоритет для LiveDesk: " + error.Message);
                }
            }
        }
        catch (Exception error)
        {
            Log($"Ошибка 0x{error.HResult:X8}: {error}");
        }
        finally
        {
            Console.WriteLine("Журнал: " + report);
            if (!args.Contains("--report-only"))
            {
                try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{report}\""); }
                catch (Win32Exception error) { Log("Не удалось открыть журнал в Проводнике: " + error.Message); }
                Console.WriteLine("Нажмите Enter для выхода.");
                Console.ReadLine();
            }
        }
        return status;
    }

    private static bool Probe(DesktopShell.Host host, nint instance, Rectangle bounds, Action<string> log)
    {
        var origin = host.Reparent ? bounds.Location : DesktopShell.ClientOrigin(host.Parent, bounds);
        nint window = CreateWindowEx(DesktopShell.Passive | (host.Layer ? DesktopShell.Layered : 0), WindowClass,
            "LiveDesk DirectX Probe", host.Reparent ? DesktopShell.PopupStyle : DesktopShell.ChildStyle,
            origin.X, origin.Y, bounds.Width, bounds.Height, host.Reparent ? 0 : host.Parent, 0, instance, 0);
        if (window == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateWindowEx");
        try
        {
            DesktopShell.Attach(host, window, bounds, log);
            using var directX = new DirectX(window, bounds.Width, bounds.Height, log);
            var verified = new HashSet<uint>();
            for (int frame = 0; frame < 60; frame++)
            {
                PumpMessages();
                uint expected = Colors[(frame / 10) % Colors.Length];
                directX.Present(expected);
                Thread.Sleep(100);
                if (frame % 10 == 7)
                {
                    bool match = Capture(bounds, expected, log);
                    if (match) verified.Add(expected);
                }
            }
            DesktopShell.Verify(host, window, bounds);
            log($"DirectX Present: 60 кадров. На экране совпало цветов: {verified.Count} из 3.");
            return verified.Count >= 2;
        }
        finally { DestroyWindow(window); }
    }

    private static bool Capture(Rectangle bounds, uint expected, Action<string> log)
    {
        nint dc = GetDC(0);
        if (dc == 0) { log("GetDC: экран недоступен."); return false; }
        try
        {
            int matches = 0;
            var values = new List<string>();
            foreach (var (x, y) in new[] { (55, 42), (72, 57), (84, 70) })
            {
                uint bgr = GetPixel(dc, bounds.Width * x / 100, bounds.Height * y / 100);
                uint rgb = ((bgr & 0xFF) << 16) | (bgr & 0xFF00) | ((bgr >> 16) & 0xFF);
                int distance = Math.Abs((int)(rgb & 255) - (int)(expected & 255)) +
                    Math.Abs((int)((rgb >> 8) & 255) - (int)((expected >> 8) & 255)) +
                    Math.Abs((int)(rgb >> 16) - (int)((expected >> 16) & 255));
                if (bgr != uint.MaxValue && distance <= 75) matches++;
                values.Add(bgr == uint.MaxValue ? "недоступно" : $"{rgb:X6}");
            }
            log($"Цель #{expected & 0xFFFFFF:X6}, экран: {string.Join(", ", values)}, совпадений={matches}/3");
            return matches >= 2;
        }
        finally { ReleaseDC(0, dc); }
    }

    private static void PumpMessages()
    {
        while (PeekMessage(out var message, 0, 0, 0, 1))
        {
            TranslateMessage(ref message);
            DispatchMessage(ref message);
        }
    }

    private static nint HandleMessage(nint window, uint message, nint wParam, nint lParam) => message switch
    {
        0x84 => -1, // HTTRANSPARENT
        0x21 => 3,  // MA_NOACTIVATE
        _ => DefWindowProc(window, message, wParam, lParam)
    };

    private delegate nint WindowProc(nint window, uint message, nint wParam, nint lParam);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowDefinition
    {
        public uint Size, Style;
        public nint Callback;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam, LParam;
        public uint Time;
        public Point Where;
        public uint Private;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WindowDefinition definition);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(int ex, string type, string name, int style, int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DefWindowProc(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PeekMessage(out Message message, nint window, uint min, uint max, int flags);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DispatchMessage(ref Message message);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc, int x, int y);
}
