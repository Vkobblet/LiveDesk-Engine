using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using K4os.Compression.LZ4;
using LiveDeskEngine.Library;

internal static class SceneSmoke
{
    public static async Task Run(Importer importer, Store store, string directory)
    {
        string package = Path.Combine(directory, "scene.pkg");
        byte[] baseTexture = MakeTexture([16, 96, 224, 255, 40, 0, 0, 255], format: 0, width: 2, height: 1);
        byte[] bc1 = MakeTexture([0, 248, 0, 0, 0, 0, 0, 0], format: 7, width: 4, height: 4, compress: true, modernContainer: true);
        (string Name, byte[] Data)[] files =
        [
            ("scene.json", Bytes("""
                {"general":{"orthogonalprojection":{"width":16,"height":12}},
                 "objects":[{"image":"models/base.json","origin":"8 6 0","size":"16 12"},
                 {"image":"models/front.json","origin":"4 3 0","size":"2 2","alpha":0.5,"effects":[{"file":"effects/test.json"},{"file":"effects/missing.json"}]},
                 {"particle":"particles/presets/snowflat.json","instanceoverride":{"count":2}},
                 {"sound":["sounds/test.wav"]},{"text":{"script":"fixture"}}]}
                """)),
            ("models/base.json", Bytes("""{"material":"materials/base.json"}""")),
            ("models/front.json", Bytes("""{"material":"materials/front.json"}""")),
            ("materials/base.json", Bytes("""{"passes":[{"textures":["base"]}]}""")),
            ("materials/front.json", Bytes("""{"passes":[{"textures":["front"]}]}""")),
            ("particles/presets/snowflat.json", Bytes("""{"emitter":[{"rate":15}]}""")),
            ("effects/test.json", Bytes("""{"passes":[{"material":"materials/effect.json"}]}""")),
            ("materials/effect.json", Bytes("""{"passes":[{"shader":"effects/test"},{"shader":"effects/second-pass"}]}""")),
            ("materials/base.tex", baseTexture),
            ("materials/front.tex", bc1)
        ];
        WritePackage(package, files);
        Wallpaper imported = await importer.Import(package);
        string html = File.ReadAllText(imported.File);
        Check(imported.PartialScene && !imported.CanApply && html.Contains("Content-Security-Policy") &&
            html.Contains("viewBox='0 0 16 12'") && html.Contains("translate(4 9)") && html.Contains("opacity='0.5'") &&
            !html.Contains("class='scene-snow'") &&
            html.IndexOf("layer-0.png", StringComparison.Ordinal) < html.IndexOf("layer-1.png", StringComparison.Ordinal),
            "PKG preserves layer order and blocks installation instead of simulating native effects");
        Check(imported.Details.PackageVersion == "PKGV0001" && imported.Details.ResourceCount == files.Length &&
            File.ReadAllBytes(imported.OriginalFile!).SequenceEqual(File.ReadAllBytes(package)),
            "Original package bytes and resource catalog metadata are preserved");
        Check(imported.Details.Unsupported is { } reasons && reasons.Contains("Оригинальный шейдер: effects/second-pass") &&
            reasons.Contains("Недоступен ресурс эффекта: effects/missing.json") &&
            reasons.Contains("Звук оригинальной сцены") && reasons.Contains("Сценический скрипт текста"),
            "Scene reports secondary shaders, missing effect packages, audio arrays and text scripts");
        string folder = Path.GetDirectoryName(imported.File)!;
        Check(ReadFirstPixel(Path.Combine(folder, "layer-0.png")).SequenceEqual(new byte[] { 0, 16, 96, 224, 255 }),
            "RGBA scene texture is exported as PNG");
        Check(ReadFirstPixel(Path.Combine(folder, "layer-1.png")).SequenceEqual(new byte[] { 0, 255, 0, 0, 255 }),
            "TEXB0004 with an LZ4-compressed BC1 image is exported as PNG");

        string zipPath = Path.Combine(directory, "nested-scene.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            zip.CreateEntryFromFile(package, "Workshop/item/scene.pkg");
            zip.CreateEntryFromFile(Path.Combine(folder, "layer-0.png"), "Workshop/item/thumb.png");
            using (var project = new StreamWriter(zip.CreateEntry("Workshop/item/project.json").Open()))
                project.Write("""{"title":"Test Snow","description":"An animated test fixture","type":"scene","file":"scene.json","preview":"thumb.png"}""");
            foreach (string item in new[] {"shaders/blobsSM40/entry.dxs", "RU.pdf", "source.url"})
            {
                using var content = new StreamWriter(zip.CreateEntry(item).Open());
                content.Write("ignored");
            }
        }
        Wallpaper nested = await importer.Import(zipPath, "https://vsthemes.org/ru/wallpapers/example.html");
        Check(nested.PartialScene && File.Exists(nested.File) && !Directory.Exists(Path.Combine(Path.GetDirectoryName(nested.File)!, "archive")),
            "ZIP with a nested scene.pkg imports and cleans intermediate data");
        Wallpaper persisted = store.List().Single(entry => entry.Id == nested.Id);
        Check(persisted.Name == "Test Snow" && persisted.Details.Description == "An animated test fixture" &&
            File.Exists(persisted.PreviewFile) && persisted.PartialScene && !persisted.CanApply &&
            File.ReadAllBytes(persisted.OriginalFile!).SequenceEqual(File.ReadAllBytes(zipPath)) &&
            persisted.Details.DownloadedAt is not null &&
            persisted.Details.Source == "https://vsthemes.org/ru/wallpapers/example.html",
            "Project metadata, preview, source history and compatibility warning persist in SQLite");
        string loose = Path.Combine(directory, "loose");
        Directory.CreateDirectory(loose);
        foreach (var file in files)
        {
            string target = Path.Combine(loose, file.Name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, file.Data);
        }
        Wallpaper looseResult = await importer.Import(Path.Combine(loose, "scene.json"));
        Check(!looseResult.CanApply && File.ReadAllText(looseResult.File).Contains("layer-0.png"),
            "Standalone scene.json loads its local model and texture resources without substituting particles");

        int count = store.List().Count;
        WritePackage(package, [("scene.json", files[0].Data), ("../escape", [1])]);
        await Reject(() => importer.Import(package), "Rejects unsafe paths in a scene.pkg");
        WritePackage(package, [("scene.json", files[0].Data), ("SCENE.JSON", files[0].Data)]);
        await Reject(() => importer.Import(package), "Rejects duplicate paths in a scene.pkg");
        WritePackage(package, files, truncate: true);
        await Reject(() => importer.Import(package), "Rejects entries outside the scene.pkg payload");
        WritePackage(package, [("scene.json", Bytes("""{"objects":[{"particle":"particles/a.json"}]}"""))]);
        Check(store.List().Count == count, "Failed scene imports do not add library records");
        var unsupported = await importer.Import(package);
        Check(!unsupported.CanApply && File.Exists(unsupported.OriginalFile), "Unsupported-only scenes retain their original package without being installable");
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new Exception("FAIL " + description);
        Console.WriteLine("PASS " + description);
    }

    private static async Task Reject(Func<Task> action, string description)
    {
        try { await action(); }
        catch (InvalidDataException) { Check(true, description); return; }
        Check(false, description);
    }

    private static byte[] Bytes(string value) => Encoding.UTF8.GetBytes(value);

    private static void WritePackage(string output, (string Name, byte[] Data)[] entries, bool truncate = false)
    {
        using var writer = new BinaryWriter(File.Create(output));
        WriteField("PKGV0001");
        writer.Write(entries.Length);
        int offset = 0;
        foreach (var entry in entries)
        {
            WriteField(entry.Name);
            writer.Write(offset);
            writer.Write(entry.Data.Length);
            offset += entry.Data.Length;
        }
        foreach (var entry in entries) writer.Write(entry.Data);
        if (truncate) writer.BaseStream.SetLength(writer.BaseStream.Length - 1);

        void WriteField(string value)
        {
            byte[] field = Bytes(value);
            writer.Write(field.Length);
            writer.Write(field);
        }
    }

    private static byte[] MakeTexture(byte[] data, int format, int width, int height, bool compress = false, bool modernContainer = false)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(Bytes("TEXV0005\0TEXI0001\0"));
        writer.Write(format);
        writer.Write(0);
        writer.Write(width);
        writer.Write(height);
        writer.Write(width);
        writer.Write(height);
        writer.Write(0);
        writer.Write(Bytes(modernContainer ? "TEXB0004\0" : compress ? "TEXB0002\0" : "TEXB0001\0"));
        writer.Write(1);
        if (modernContainer)
        {
            writer.Write(-1); // raw block data, not an embedded image
            writer.Write(0);  // not a video texture
        }
        writer.Write(1);
        writer.Write(width);
        writer.Write(height);
        if (compress)
        {
            writer.Write(1);
            writer.Write(data.Length);
            var packed = new byte[LZ4Codec.MaximumOutputSize(data.Length)];
            int encodedLength = LZ4Codec.Encode(data.AsSpan(), packed.AsSpan());
            data = packed[..encodedLength];
        }
        writer.Write(data.Length);
        writer.Write(data);
        return stream.ToArray();
    }

    private static byte[] ReadFirstPixel(string path)
    {
        byte[] png = File.ReadAllBytes(path);
        int position = 8;
        while (position + 12 <= png.Length)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(position));
            if (png.AsSpan(position + 4, 4).SequenceEqual("IDAT"u8))
            {
                using var data = new MemoryStream(png, position + 8, length);
                using var deflater = new ZLibStream(data, CompressionMode.Decompress);
                byte[] pixel = new byte[5];
                deflater.ReadExactly(pixel);
                return pixel;
            }
            position += 12 + length;
        }
        throw new InvalidDataException("Missing PNG image data.");
    }
}
