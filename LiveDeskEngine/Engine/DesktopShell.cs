using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using LiveDeskEngine.Library;

namespace LiveDeskEngine.Engine;

internal static class DesktopShell
{
    internal const int ChildStyle = 0x46000000;
    internal const int PopupStyle = unchecked((int)0x86000000);
    internal const int Layered = 0x00080000;
    internal const int Passive = 0x080000A0; // NOACTIVATE | TOOLWINDOW | TRANSPARENT
    private const int NoRedirectionBitmap = 0x00200000;

    internal readonly record struct Host(string Method, nint Progman, nint Parent, nint IconHost, nint Icons, nint Worker,
        bool Layer, bool Reparent)
    {
        public nint After => Parent == IconHost ? Icons : 0;
        public override string ToString() =>
            $"{Method}: Progman={Progman:X}, parent={Parent:X}, iconHost={IconHost:X}, DefView={Icons:X}, WorkerW={Worker:X}";
    }

    internal static IReadOnlyList<Host> FindHosts(Action<string>? log = null)
    {
        nint progman = FindWindow("Progman", null);
        if (progman == 0) { log?.Invoke("Progman отсутствует."); return []; }
        var hosts = Discover(progman);
        bool raised = (GetWindowLong(progman, -20) & NoRedirectionBitmap) != 0;
        bool HasRaisedHost() => hosts.Exists(host => host.Layer && host.Worker != 0);
        if (DesktopLayerPolicy.NeedsInitialization(raised, hosts.Count != 0, HasRaisedHost()))
        {
            // A DefView HWND by itself does not establish a back layer. Request
            // the split only when needed and revalidate the resulting hierarchy.
            if (log is not null)
            {
                log("Explorer: до инициализации слоя обоев.");
                DescribeTree(progman, 0, log);
            }
            var attempts = raised ? new[] { (13, 1) } : new[] { (13, 1), (13, 0), (0, 0) };
            foreach (var (wParam, lParam) in attempts)
            {
                Marshal.SetLastPInvokeError(0);
                nint delivered = SendMessageTimeout(progman, 0x052C, wParam, lParam, 0x2, 600, out var result);
                int error = Marshal.GetLastPInvokeError();
                log?.Invoke($"Progman 0x052C ({wParam},{lParam}): delivered={delivered != 0}, result={result}, Win32={error}");
                hosts = Discover(progman);
                if (!DesktopLayerPolicy.NeedsInitialization(raised, hosts.Count != 0, HasRaisedHost())) break;
            }
            if (log is not null)
            {
                log("Explorer: после инициализации слоя обоев.");
                DescribeTree(progman, 0, log);
                if (raised && !HasRaisedHost())
                    log("Explorer: видимый WorkerW за значками не подтверждён; Raised Progman не используется.");
            }
        }
        return hosts;
    }

    private static List<Host> Discover(nint progman)
    {
        var hosts = new List<Host>();
        GetWindowThreadProcessId(progman, out uint explorer);
        if (explorer == 0) return hosts;

        bool BelongsToExplorer(nint window)
        {
            GetWindowThreadProcessId(window, out uint owner);
            return owner == explorer;
        }

        nint icons = FindWindowEx(progman, 0, "SHELLDLL_DefView", null);
        bool raised = (GetWindowLong(progman, -20) & NoRedirectionBitmap) != 0;
        nint nested = 0;
        bool ownsIcons = icons != 0 && BelongsToExplorer(icons);
        if (ownsIcons)
            for (nint candidate = FindWindowEx(progman, 0, "WorkerW", null); candidate != 0;
                 candidate = FindWindowEx(progman, candidate, "WorkerW", null))
                if (BelongsToExplorer(candidate) && Usable(candidate) && Above(icons, candidate))
                {
                    nested = candidate;
                    break;
                }

        if (DesktopLayerPolicy.CanUseRaisedHost(raised, ownsIcons, nested != 0, nested != 0))
        {
            hosts.Add(new("Raised Progman / SetParent", progman, progman, progman, icons, nested, true, true));
            hosts.Add(new("Raised Progman / child at creation", progman, progman, progman, icons, nested, true, false));
        }
        if (nested != 0)
            hosts.Add(new("Nested WorkerW", progman, nested, progman, icons, nested, false, false));

        EnumWindows((window, _) =>
        {
            nint defView = FindWindowEx(window, 0, "SHELLDLL_DefView", null);
            if (defView == 0 || !BelongsToExplorer(window) || !BelongsToExplorer(defView)) return true;
            for (nint candidate = FindWindowEx(0, window, "WorkerW", null); candidate != 0;
                 candidate = FindWindowEx(0, candidate, "WorkerW", null))
            {
                if (BelongsToExplorer(candidate) && Usable(candidate) &&
                    FindWindowEx(candidate, 0, "SHELLDLL_DefView", null) == 0)
                    hosts.Add(new("Top-level WorkerW", progman, candidate, window, defView, candidate, false, false));
            }
            return true;
        }, 0);
        return hosts;
    }

    internal static Point ClientOrigin(nint parent, Rectangle bounds)
    {
        var origin = new Point(bounds.Left, bounds.Top);
        Marshal.SetLastPInvokeError(0);
        if (MapWindowPoints(0, parent, ref origin, 1) == 0 && Marshal.GetLastPInvokeError() != 0)
            throw LastError("MapWindowPoints");
        return origin;
    }

    internal static void Attach(Host host, nint window, Rectangle bounds, Action<string>? log = null)
    {
        if (host.Reparent)
        {
            int style = ReadStyle(window, -16);
            Marshal.SetLastPInvokeError(0);
            if (SetWindowLong(window, -16, (style & int.MaxValue) | ChildStyle) == 0 && Marshal.GetLastPInvokeError() != 0)
                throw LastError("SetWindowLong(GWL_STYLE)");
        }
        if (host.Layer && !SetLayeredWindowAttributes(window, 0, 255, 2))
            throw LastError("SetLayeredWindowAttributes");
        if (host.Reparent)
        {
            string before = Describe(window);
            Marshal.SetLastPInvokeError(0);
            nint previous = SetParent(window, host.Parent);
            int error = Marshal.GetLastPInvokeError();
            log?.Invoke($"SetParent: previous={previous:X}, target={host.Parent:X}, Win32={error}; before: {before}");
            if (previous == 0 && error != 0)
                throw new Win32Exception(error, $"SetParent: Win32 {error} (0x{error:X8})");
        }
        RestorePosition(host, window, bounds);
        log?.Invoke(Describe(window));
    }

    internal static void RestorePosition(Host host, nint window, Rectangle bounds)
    {
        if (!IsWindow(window) || !IsWindow(host.Parent) || !IsWindow(host.Icons) ||
            GetParent(window) != host.Parent || GetParent(host.Icons) != host.IconHost ||
            (host.After != 0 && host.Worker != 0 && !Above(host.Icons, host.Worker)))
            throw new InvalidOperationException("Структура рабочего стола изменилась: " + host);
        var origin = ClientOrigin(host.Parent, bounds);
        if (!SetWindowPos(window, host.After, origin.X, origin.Y, bounds.Width, bounds.Height, 0x0070))
            throw LastError("SetWindowPos");
        Verify(host, window, bounds);
    }

    internal static void Verify(Host host, nint window, Rectangle expected)
    {
        if (GetParent(window) != host.Parent || !IsWindowVisible(window))
            throw new InvalidOperationException("Родитель или видимость не подтверждены: " + Describe(window));
        if (host.Layer && (host.Worker == 0 || !IsWindow(host.Worker) || GetParent(host.Worker) != host.IconHost ||
            !Above(host.Icons, host.Worker)))
            throw new InvalidOperationException("Слой WorkerW за значками не подтверждён.");
        int style = ReadStyle(window, -16);
        int ex = ReadStyle(window, -20);
        if ((style & 0x40000000) == 0 || (ex & 8) != 0 || (host.Layer && (ex & Layered) == 0))
            throw new InvalidOperationException("Неверные стили окна: " + Describe(window));
        if (!GetWindowRect(window, out var rect)) throw LastError("GetWindowRect");
        var bounds = rect.Rectangle;
        if (Math.Abs(bounds.Width - expected.Width) > 2 || Math.Abs(bounds.Height - expected.Height) > 2 ||
            Math.Abs(bounds.Left - expected.Left) > 2 || Math.Abs(bounds.Top - expected.Top) > 2)
            throw new InvalidOperationException($"Границы окна {bounds}, ожидается {expected}.");
        bool nested = host.Worker != 0 && GetParent(host.Worker) == host.IconHost;
        bool ordered = host.After != 0
            ? Above(host.Icons, window) && (host.Worker == 0 || Above(window, host.Worker))
            : Above(nested ? host.Icons : host.IconHost, host.Parent);
        if (!ordered)
            throw new InvalidOperationException("Порядок окна между значками и фоном не подтверждён: " + Describe(window));
    }

    private static bool Above(nint upper, nint lower)
    {
        if (upper == 0 || lower == 0) return false;
        for (nint window = GetWindow(lower, 3); window != 0; window = GetWindow(window, 3))
            if (window == upper) return true;
        return false;
    }

    private static bool Usable(nint window) =>
        IsWindowVisible(window) && GetWindowRect(window, out var rect) && rect.Rectangle is { Width: > 0, Height: > 0 };

    internal static void Snapshot(Action<string> log)
    {
        int dwm = DwmIsCompositionEnabled(out bool composition);
        log($"DWM composition={composition}, HRESULT=0x{dwm:X8}");
        EnumWindows((window, _) =>
        {
            if (ClassName(window) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                DescribeTree(window, 0, log);
            return true;
        }, 0);
    }

    private static void DescribeTree(nint window, int depth, Action<string> log)
    {
        log(new string(' ', depth * 2) + Describe(window));
        if (depth == 3) return;
        for (nint child = GetWindow(window, 5); child != 0; child = GetWindow(child, 2))
            DescribeTree(child, depth + 1, log);
    }

    internal static string Describe(nint window)
    {
        GetWindowThreadProcessId(window, out uint pid);
        bool measured = GetWindowRect(window, out var rect);
        int hr = DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int));
        return $"{ClassName(window)} HWND=0x{window:X} PID={pid} parent=0x{GetParent(window):X} prevZ=0x{GetWindow(window, 3):X} " +
            $"style=0x{GetWindowLong(window, -16):X8} ex=0x{GetWindowLong(window, -20):X8} dpi={GetDpiForWindow(window)} " +
            $"awareness={GetAwarenessFromDpiAwarenessContext(GetWindowDpiAwarenessContext(window))} visible={IsWindowVisible(window)} " +
            $"bounds={(measured ? rect.Rectangle.ToString() : "?")} DWM cloaked={cloaked} (0x{hr:X8})";
    }

    private static string ClassName(nint window)
    {
        var name = new StringBuilder(128);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    private static int ReadStyle(nint window, int index)
    {
        Marshal.SetLastPInvokeError(0);
        int style = GetWindowLong(window, index);
        if (style == 0 && Marshal.GetLastPInvokeError() != 0) throw LastError("GetWindowLong");
        return style;
    }

    private static Win32Exception LastError(string operation)
    {
        int error = Marshal.GetLastPInvokeError();
        return new Win32Exception(error, $"{operation}: Win32 {error} (0x{error:X8})");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
        public readonly Rectangle Rectangle => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    private delegate bool EnumCallback(nint window, nint state);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string? name, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint after, string name, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int count);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback callback, nint data);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SendMessageTimeout(nint window, uint message, nint wParam, nint lParam, uint flags, uint timeout, out nint result);
    [DllImport("user32.dll")] internal static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint id);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll", SetLastError = true)] private static extern int MapWindowPoints(nint from, nint to, ref Point point, int count);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)] private static extern int SetWindowLong(nint window, int index, int style);
    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetParent(nint window, nint parent);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindowDpiAwarenessContext(nint window);
    [DllImport("user32.dll")] private static extern int GetAwarenessFromDpiAwarenessContext(nint context);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetLayeredWindowAttributes(nint window, uint colorKey, byte opacity, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
}
