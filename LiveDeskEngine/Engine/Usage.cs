using System.Diagnostics;

namespace LiveDeskEngine.Engine;

internal sealed class Usage : IDisposable
{
    private readonly Dictionary<uint, TimeSpan> previous = new();
    private readonly Dictionary<string, PerformanceCounter> counters = new();
    private long last = Stopwatch.GetTimestamp();
    private long lastEnumeration;

    public (double Cpu, double? Gpu, long Memory) Sample(IReadOnlyCollection<uint> ids)
    {
        long stamp = Stopwatch.GetTimestamp();
        double elapsed = Stopwatch.GetElapsedTime(last, stamp).TotalSeconds;
        last = stamp;
        double seconds = 0;
        long memory = 0;
        foreach (uint id in ids)
        {
            try
            {
                using var process = Process.GetProcessById((int)id);
                var time = process.TotalProcessorTime;
                if (previous.TryGetValue(id, out var before)) seconds += Math.Max(0, (time - before).TotalSeconds);
                previous[id] = time;
                memory += process.WorkingSet64;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        foreach (uint id in previous.Keys.Where(id => !ids.Contains(id)).ToArray()) previous.Remove(id);
        double cpu = elapsed > 0 ? Math.Clamp(seconds * 100 / elapsed / Environment.ProcessorCount, 0, 100) : 0;
        return (cpu, ReadGpu(ids, stamp), memory);
    }

    private double? ReadGpu(IReadOnlyCollection<uint> ids, long stamp)
    {
        try
        {
            if (lastEnumeration == 0 || Stopwatch.GetElapsedTime(lastEnumeration, stamp).TotalSeconds >= 5)
            {
                lastEnumeration = stamp;
                var category = new PerformanceCounterCategory("GPU Engine");
                var prefixes = ids.Select(id => $"pid_{id}_").ToArray();
                var active = category.GetInstanceNames().Where(name => prefixes.Any(name.StartsWith)).ToHashSet();
                foreach (string name in counters.Keys.Where(name => !active.Contains(name)).ToArray())
                {
                    counters[name].Dispose();
                    counters.Remove(name);
                }
                foreach (string name in active)
                {
                    if (counters.ContainsKey(name)) continue;
                    counters[name] = new PerformanceCounter("GPU Engine", "Utilization Percentage", name, true);
                }
            }
            return counters.Count == 0 ? null : Math.Clamp(counters.GroupBy(pair =>
                pair.Key[(pair.Key.IndexOf('_', 4) + 1)..]).Max(group => group.Sum(pair => pair.Value.NextValue())), 0, 100);
        }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Dispose();
            return null;
        }
    }

    public static long ReadMemory(IEnumerable<uint> ids)
    {
        long memory = 0;
        foreach (uint id in ids)
        {
            try
            {
                using var process = Process.GetProcessById((int)id);
                memory += process.WorkingSet64;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        return memory;
    }

    public void Dispose()
    {
        foreach (var counter in counters.Values) counter.Dispose();
        counters.Clear();
    }
}
