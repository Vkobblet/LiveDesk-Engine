using System.Drawing;
using LiveDeskEngine.Library;

namespace LiveDeskEngine.Engine;

internal sealed record DesktopAssignments(Dictionary<string, (Wallpaper Item, Rectangle Bounds)> Outputs, string? Notice)
{
    internal static bool TrySet(Dictionary<string, string> saved, string target, string wallpaperId,
        IEnumerable<string>? connectedDisplays = null)
    {
        if (target == Store.Span)
            saved.Clear();
        else
        {
            if (connectedDisplays is not null && !connectedDisplays.Contains(target)) return false;
            saved.Remove(Store.Span);
        }

        saved[target] = wallpaperId;
        return true;
    }

    internal static DesktopAssignments Resolve(IEnumerable<KeyValuePair<string, string>> saved,
        IReadOnlyDictionary<string, Rectangle> displays, Rectangle span, Func<string, Wallpaper?> find)
    {
        var outputs = new Dictionary<string, (Wallpaper, Rectangle)>();
        var notices = new List<string>();
        foreach ((string target, string id) in saved)
        {
            Rectangle bounds = span;
            if (target != Store.Span && !displays.TryGetValue(target, out bounds))
            {
                notices.Add($"Монитор «{target}» отключён. Назначение сохранено.");
                continue;
            }

            var item = find(id);
            if (item is null)
                notices.Add($"Обои «{id}» для «{target}» отсутствуют в библиотеке. Повторно импортируйте их или измените назначение.");
            else if (!item.CanApply)
                notices.Add($"{target}: {item.CompatibilityNotice}");
            else
                outputs.Add(target, (item, bounds));
        }
        return new(outputs, notices.Count == 0 ? null : string.Join(Environment.NewLine, notices));
    }
}
