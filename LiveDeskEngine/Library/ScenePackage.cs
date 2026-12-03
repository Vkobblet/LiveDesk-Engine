using System.Text;
using System.Text.Json;

namespace LiveDeskEngine.Library;

internal interface ISceneResources
{
    bool Contains(string name);
    byte[] Read(string name, int limit);

    JsonDocument ReadJson(string name) =>
        JsonDocument.Parse(Read(name, 4 * 1024 * 1024), new JsonDocumentOptions { MaxDepth = 48 });
}

internal sealed class LooseScene(string root) : ISceneResources
{
    public bool Contains(string name) => File.Exists(Resolve(name));

    public byte[] Read(string name, int limit)
    {
        string path = Resolve(name);
        if (!File.Exists(path)) throw new InvalidDataException($"Ресурс сцены отсутствует: {name}");
        using var stream = File.OpenRead(path);
        if (stream.Length > limit) throw new InvalidDataException("Ресурс сцены превышает допустимый размер.");
        var data = new byte[(int)stream.Length];
        stream.ReadExactly(data);
        return data;
    }

    private string Resolve(string name)
    {
        string path = root;
        foreach (string part in ScenePackage.Normalize(name).Split('/'))
        {
            path = Path.Combine(path, part);
            if ((File.Exists(path) || Directory.Exists(path)) &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Ссылки на внешние ресурсы сцены запрещены.");
        }
        return path;
    }
}

internal sealed class ScenePackage : ISceneResources
{
    private const int PackageLimit = 512 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly Stream stream;
    private readonly long payload;
    private readonly Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly record struct Entry(int Offset, int Length);

    public string Version { get; }
    public int ResourceCount => entries.Count;

    public ScenePackage(Stream stream)
    {
        this.stream = stream;
        if (stream.Length > PackageLimit) throw new InvalidDataException("Ошибка scene.pkg: архив больше 512 МиБ. / Package exceeds 512 MiB.");
        using var reader = new BinaryReader(stream, Utf8, leaveOpen: true);
        string magic = ReadText(reader, 16);
        if (magic.Length != 8 || !magic.StartsWith("PKGV", StringComparison.Ordinal) ||
            !magic.Skip(4).All(char.IsAsciiDigit))
            throw new InvalidDataException("Неизвестный заголовок scene.pkg. / Unknown package header.");
        Version = magic;
        int count = reader.ReadInt32();
        if (count is < 1 or > 8192) throw new InvalidDataException("Invalid scene.pkg entry count.");
        for (int i = 0; i < count; i++)
        {
            string path = Normalize(ReadText(reader, 1024));
            var entry = new Entry(reader.ReadInt32(), reader.ReadInt32());
            if (entry.Offset < 0 || entry.Length < 0 || !entries.TryAdd(path, entry))
                throw new InvalidDataException("Invalid or duplicate scene.pkg entry.");
        }
        payload = stream.Position;
        foreach (var entry in entries.Values)
        {
            if (entry.Offset + (long)entry.Length > stream.Length - payload)
                throw new InvalidDataException("Scene.pkg entry exceeds package bounds.");
        }
    }

    public bool Contains(string name) => entries.ContainsKey(Normalize(name));

    public byte[] Read(string name, int limit)
    {
        if (!entries.TryGetValue(Normalize(name), out var entry))
            throw new InvalidDataException($"Ресурс отсутствует в scene.pkg / Missing scene resource: {name}");
        if (entry.Length > limit) throw new InvalidDataException("Scene resource exceeds the size limit.");
        stream.Position = payload + entry.Offset;
        var data = new byte[entry.Length];
        stream.ReadExactly(data);
        return data;
    }

    private static string ReadText(BinaryReader reader, int limit)
    {
        int length = reader.ReadInt32();
        if (length <= 0 || length > limit) throw new InvalidDataException("Invalid scene.pkg string length.");
        byte[] bytes = reader.ReadBytes(length);
        if (bytes.Length != length) throw new EndOfStreamException();
        return Utf8.GetString(bytes);
    }

    public static string Normalize(string name)
    {
        string path = name.Replace('\\', '/');
        if (path.Length is < 1 or > 1024 || path.Split('/').Any(segment =>
            segment is "" or "." or ".." || segment.TrimEnd(' ', '.') != segment || ArchiveFiles.IsDeviceName(segment) ||
                segment.Any(character => char.IsControl(character) || "<>:\"|?*".Contains(character))))
            throw new InvalidDataException("Invalid scene resource path.");
        return path;
    }
}

