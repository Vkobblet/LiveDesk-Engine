using System.Diagnostics;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace LiveDeskEngine.Engine;

internal static class Prerequisites
{
    public static bool EnsureWebView(bool background)
    {
        if (Installed()) return true;
        string package = Path.Combine(AppContext.BaseDirectory, "Dependencies", "MicrosoftEdgeWebview2Setup.exe");
        if (!File.Exists(package))
        {
            if (!background)
                MessageBox.Show("Microsoft Edge WebView2 Runtime is required. / Для запуска требуется Microsoft Edge WebView2 Runtime.", "LiveDesk Engine");
            return false;
        }
        if (background || MessageBox.Show(
            "Установить Microsoft WebView2 Runtime через установщик Microsoft?\nInstall WebView2 using the Microsoft installer?",
            "LiveDesk Engine", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return false;
        using var installer = Process.Start(new ProcessStartInfo(package, "/silent /install") { UseShellExecute = false });
        installer?.WaitForExit();
        if (installer?.ExitCode == 0 && Installed()) return true;
        MessageBox.Show("WebView2 installation failed. / Ошибка установки WebView2.", "LiveDesk Engine");
        return false;
    }

    private static bool Installed()
    {
        try { return !string.IsNullOrWhiteSpace(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch (WebView2RuntimeNotFoundException) { return false; }
    }
}
