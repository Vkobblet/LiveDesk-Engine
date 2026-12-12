using Microsoft.Win32;

namespace LiveDeskEngine.Engine;

internal static class WebView2Registration
{
    internal enum Status { Absent, Registered, Unknown }
    internal readonly record struct Reading(Status State, Version? Version = null);

    private const string Path = @"Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

    internal static Reading Classify(object? raw)
    {
        if (raw is null or "") return new(Status.Absent);
        if (raw is not string value || !value.All(c => c is (>= '0' and <= '9') or '.') ||
            !Version.TryParse(value, out var version) || version.Revision < 0)
            return new(Status.Unknown);
        return version.Equals(new Version(0, 0, 0, 0)) ? new(Status.Absent) : new(Status.Registered, version);
    }

    internal static Status Combine(Reading machine, Reading user) =>
        machine.State == Status.Registered || user.State == Status.Registered ? Status.Registered :
        machine.State == Status.Absent && user.State == Status.Absent ? Status.Absent : Status.Unknown;

    internal static (Reading Machine, Reading User) Read()
    {
        if (!OperatingSystem.IsWindows()) return (new(Status.Unknown), new(Status.Unknown));
        return (ReadScope(RegistryHive.LocalMachine), ReadScope(RegistryHive.CurrentUser));
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static Reading ReadScope(RegistryHive hive)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry32);
            using var key = root.OpenSubKey(Path, writable: false);
            if (key is null) return new(Status.Absent);
            // Do not assume a string returned for a REG_EXPAND_SZ is a valid registration.
            object? value = key.GetValue("pv", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value is null)
                return key.GetValueNames().Contains("pv", StringComparer.OrdinalIgnoreCase)
                    ? new(Status.Unknown) : new(Status.Absent);
            return key.GetValueKind("pv") == RegistryValueKind.String ? Classify(value) : new(Status.Unknown);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new(Status.Unknown);
        }
    }

    internal static string Describe(Reading value) => value.State switch
    {
        Status.Registered => value.Version is null ? "зарегистрирован" : $"зарегистрирован ({value.Version})",
        Status.Absent => "не зарегистрирован",
        _ => "не удалось определить"
    };
}
