using System.Globalization;

namespace LiveDeskEngine.Library;

internal static class Rotation
{
    internal record Selection(Schedule Entry, DateTime Started, int Index)
    {
        public string Id => Entry.Items[Index];
    }

    public static IReadOnlyList<Selection> Select(IEnumerable<Schedule> schedules, DateTime now)
    {
        var candidates = new List<Selection>();
        foreach (var entry in schedules)
        {
            if (entry.Items.Length == 0 || entry.Minutes <= 0 ||
                !TimeOnly.TryParseExact(entry.Start, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                continue;
            var started = now.Date.Add(time.ToTimeSpan());
            if (started > now && started.Date > DateTime.MinValue.Date) started = started.AddDays(-1);
            int index = (int)Math.Max(0, (now - started).TotalMinutes / entry.Minutes) % entry.Items.Length;
            candidates.Add(new(entry, started, index));
        }
        var active = candidates.GroupBy(item => item.Entry.Target).Select(group => group.MaxBy(item => item.Started)!).ToArray();
        var span = active.FirstOrDefault(item => item.Entry.Target == Store.Span);
        var individual = active.Where(item => item.Entry.Target != Store.Span).ToArray();
        return span is not null && individual.All(item => item.Started <= span.Started) ? [span] : individual;
    }
}
