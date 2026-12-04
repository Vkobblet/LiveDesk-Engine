using System.Buffers.Binary;
using System.IO;
using System.Text;
using LiveDeskEngine.Library;

internal static class ImageFormatSmoke
{
    public static async Task Run(Importer importer, string directory)
    {
        string bmpPath = Path.Combine(directory, "sample.bmp");
        byte[] bmp = new byte[58];
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bmp.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bmp.AsSpan(28), 24);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(34), 4);
        bmp[54] = 0x30; bmp[55] = 0x80; bmp[56] = 0xE0;
        await File.WriteAllBytesAsync(bmpPath, bmp);
        Wallpaper bmpItem = await importer.Import(bmpPath);
        Check(bmpItem.Kind == "Image" && Path.GetExtension(bmpItem.File).Equals(".bmp", StringComparison.OrdinalIgnoreCase),
            "Standalone BMP imports as an image wallpaper");

        string svgPath = Path.Combine(directory, "sample.svg");
        await File.WriteAllTextAsync(svgPath,
            "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"16\" height=\"16\"><rect width=\"16\" height=\"16\" fill=\"#e08030\"/></svg>",
            Encoding.UTF8);
        Wallpaper svgItem = await importer.Import(svgPath);
        Check(svgItem.Kind == "Image" && Path.GetExtension(svgItem.File).Equals(".svg", StringComparison.OrdinalIgnoreCase),
            "Standalone SVG imports as an image wallpaper");
        foreach (string extension in new[] { ".bmp", ".webp", ".avif", ".svg" })
            Check(Importer.IsVisualAsset("sample" + extension), "Visual asset classification accepts " + extension);

        string? fixtures = Environment.GetEnvironmentVariable("LIVEDESK_VISUAL_FIXTURES");
        if (!string.IsNullOrWhiteSpace(fixtures))
        {
            string target = Path.Combine(fixtures, "image-formats");
            Directory.CreateDirectory(target);
            File.Copy(bmpItem.File, Path.Combine(target, "sample.bmp"), overwrite: true);
            File.Copy(svgItem.File, Path.Combine(target, "sample.svg"), overwrite: true);
            await File.WriteAllTextAsync(Path.Combine(target, "index.html"),
                "<!doctype html><meta charset=\\\"utf-8\\\"><img id=\\\"bmp\\\" src=\\\"sample.bmp\\\"><img id=\\\"svg\\\" src=\\\"sample.svg\\\">", Encoding.UTF8);
        }
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new Exception("FAIL " + description);
        Console.WriteLine("PASS " + description);
    }
}
