using System.ComponentModel;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;

namespace LiveDeskEngine.Engine;

internal static class Desktop
{
    internal static readonly uint ActivateMessage = RegisterWindowMessage("LiveDeskEngine.Activate");
    internal static readonly uint TestMessage = RegisterWindowMessage("LiveDeskEngine.DesktopTest");
    private static readonly ConditionalWeakTable<HwndSource, LayerWindow> LayerWindows = new();

    // Shell validation and positioning operate on the outer HWND, while WebView2
    // remains attached to the ordinary WPF HWND returned by CreateChild.
    internal static nint AttachmentHandle(HwndSource source) =>
        source.IsDisposed || !IsWindow(source.Handle) ? 0 :
        LayerWindows.TryGetValue(source, out var layer) ? layer.Handle : source.Handle;

    internal static void DisposeChild(HwndSource source)
    {
        try { source.Dispose(); }
        finally
        {
            if (LayerWindows.TryGetValue(source, out var layer)) layer.Dispose();
        }
    }

    public static HwndSource CreateChild(DesktopShell.Host host, Rectangle bounds, Action<string> log)
    {
        var origin = host.Reparent ? bounds.Location : DesktopShell.ClientOrigin(host.Parent, bounds);
        if (!host.Layer)
        {
            var source = CreateSurfaceSource(host.Reparent ? 0 : host.Parent, host.Reparent ?
                DesktopShell.PopupStyle : DesktopShell.ChildStyle, origin, bounds.Size);
            try
            {
                DesktopShell.Attach(host, source.Handle, bounds, log);
                return source;
            }
            catch
            {
                source.Dispose();
                throw;
            }
        }

        // Opaque HwndTarget instances remove WS_EX_LAYERED during initialization
        // and reject attempts to set it again in WM_STYLECHANGING. The raised
        // desktop needs a system-layered HWND; keep that style on an independent
        // Win32 container rather than mixing it with WPF's per-pixel rendering.
        const int noParentNotify = 0x00000004;
        nint layerWindow = CreateWindowEx(DesktopShell.Passive | DesktopShell.Layered | noParentNotify,
            "Static", "LiveDesk wallpaper layer", host.Reparent ? DesktopShell.PopupStyle : DesktopShell.ChildStyle,
            origin.X, origin.Y, bounds.Width, bounds.Height, host.Reparent ? 0 : host.Parent, 0,
            GetModuleHandle(null), 0);
        if (layerWindow == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Creating the layered wallpaper container failed.");
        var layer = new LayerWindow(layerWindow);
        HwndSource? child = null;
        try
        {
            DesktopShell.Attach(host, layerWindow, bounds, log);
            const int visible = 0x10000000;
            child = CreateSurfaceSource(layerWindow, DesktopShell.ChildStyle | visible, Point.Empty, bounds.Size);
            DesktopShell.Verify(host, layerWindow, bounds);
            LayerWindows.Add(child, layer);
            // HwndSource raises Disposed before destroying its HWND. Queue the
            // fallback so we never destroy its parent reentrantly in that event.
            // Explicit disposal closes the outer window synchronously afterwards.
            var dispatcher = child.Dispatcher;
            child.Disposed += (_, _) =>
            {
                if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(new Action(layer.Dispose));
            };
            return child;
        }
        catch
        {
            try { child?.Dispose(); }
            finally { layer.Dispose(); }
            throw;
        }
    }

    private static HwndSource CreateSurfaceSource(nint parent, int style, Point origin, Size size)
    {
        var source = new HwndSource(new HwndSourceParameters("LiveDesk wallpaper", size.Width, size.Height)
        {
            ParentWindow = parent,
            PositionX = origin.X,
            PositionY = origin.Y,
            WindowStyle = style,
            ExtendedWindowStyle = DesktopShell.Passive
        });
        source.AddHook(NonInteractiveWindow);
        return source;
    }

    private sealed class LayerWindow(nint handle) : IDisposable
    {
        private nint window = handle;
        internal nint Handle => window;

        public void Dispose()
        {
            nint hwnd = Interlocked.Exchange(ref window, 0);
            if (hwnd != 0 && IsWindow(hwnd)) DestroyWindow(hwnd);
        }
    }

    private static nint NonInteractiveWindow(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0084) { handled = true; return -1; } // HTTRANSPARENT
        if (message == 0x0021) { handled = true; return 3; } // MA_NOACTIVATE
        return 0;
    }

    public static string Handle(nint window) => $"0x{window:X}";

    public static void ActivateExisting(bool test = false)
    {
        nint window = FindWindow(null, "LiveDesk Engine");
        uint message = test ? TestMessage : ActivateMessage;
        if (window != 0 && message != 0) PostMessage(window, message, 0, 0);
    }

    public static Point Pointer => GetCursorPos(out var point) ? new Point(point.X, point.Y) : Point.Empty;

    public static uint ExplorerProcess()
    {
        nint shell = FindWindow("Shell_TrayWnd", null);
        if (shell == 0) shell = GetShellWindow();
        GetWindowThreadProcessId(shell, out uint process);
        return process;
    }

    public static Rectangle? Foreground(out uint process)
    {
        process = 0;
        nint window = GetForegroundWindow();
        if (window == 0 || IsIconic(window) || !IsWindowVisible(window)) return null;
        if (DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return null;
        GetWindowThreadProcessId(window, out process);
        var className = new System.Text.StringBuilder(128);
        GetClassName(window, className, className.Capacity);
        if (className.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return null;
        if (DwmGetWindowAttribute(window, 9, out Rect bounds, Marshal.SizeOf<Rect>()) != 0 &&
            !GetWindowRect(window, out bounds)) return null;
        return Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
    }

    public static bool ApplyBackdrop(nint window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return false;
        int dark = 1;
        DwmSetWindowAttribute(window, 20, ref dark, sizeof(int));
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621)) return false;
        int mica = 2;
        if (DwmSetWindowAttribute(window, 38, ref mica, sizeof(int)) != 0) return false;
        var margins = new Rect { Left = -1, Top = -1, Right = -1, Bottom = -1 };
        if (DwmExtendFrameIntoClientArea(window, ref margins) != 0) return false;
        if (HwndSource.FromHwnd(window)?.CompositionTarget is { } composition)
            composition.BackgroundColor = Colors.Transparent;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PointNative { public int X, Y; }
    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(int exStyle, string className, string title, int style, int x, int y,
        int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string? name, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, System.Text.StringBuilder name, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] internal static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint id);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out PointNative point);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(nint window, ref Rect margins);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out Rect value, int size);
}
