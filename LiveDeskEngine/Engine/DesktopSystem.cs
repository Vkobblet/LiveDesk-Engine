using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LiveDeskEngine.Engine;

internal static class DesktopSystem
{
    private static string AttachmentPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiveDeskEngine", "DesktopAttachment-1.4.txt");

    internal static string? ReadAttachmentPreference()
    {
        try
        {
            if (!File.Exists(AttachmentPath)) return null;
            using var reader = File.OpenText(AttachmentPath);
            return reader.ReadLine() == WindowsBuild() ? reader.ReadLine() : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    internal static void RecordAttachmentPreference(string method)
    {
        string path = AttachmentPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllLines(temporary, [WindowsBuild(), method]);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    internal static string WindowsBuild()
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        return $"Windows {key?.GetValue("DisplayVersion")}, build {key?.GetValue("CurrentBuildNumber")}.{key?.GetValue("UBR")}, {RuntimeInformation.OSArchitecture}";
    }

    internal static string AnimationStatus()
    {
        var settings = new AnimationInfo { Size = Marshal.SizeOf<AnimationInfo>() };
        string windows = SystemParametersInfo(0x0048, (uint)settings.Size, ref settings, 0)
            ? (settings.Minimize != 0 ? "вкл." : "выкл.") : "Win32 " + Marshal.GetLastPInvokeError();
        string client = SystemParametersInfo(0x1042, 0, out int animations, 0)
            ? (animations != 0 ? "вкл." : "выкл.") : "Win32 " + Marshal.GetLastPInvokeError();
        return $"Анимации Windows: сворачивание={windows}; клиентская область={client}.";
    }

    internal static string ConcurrentWallpapers()
    {
        var matches = new List<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "LiveDeskEngine", "Lively", "wallpaper32", "wallpaper64", "wallpaper_engine",
            "WallpaperEngine", "RainWallpaper", "DeskScapes", "DreamScene", "Windhawk", "ExplorerPatcher"
        };
        using var current = Process.GetCurrentProcess();
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id != current.Id && process.SessionId == current.SessionId && names.Contains(process.ProcessName))
                        matches.Add($"{process.ProcessName} (PID {process.Id})");
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
        return "Возможные конфликты по именам процессов: " + (matches.Count == 0 ? "не найдены" : string.Join(", ", matches));
    }

    [StructLayout(LayoutKind.Sequential)] private struct AnimationInfo { public int Size, Minimize; }
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, ref AnimationInfo value, uint flags);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out int value, uint flags);
}
