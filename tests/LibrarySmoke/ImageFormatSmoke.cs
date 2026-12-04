using System.Buffers.Binary;
using System.IO.Compression;
using LiveDeskEngine.Library;

internal static class ImageFormatSmoke
{
    private static void Check(bool condition, string description)
    {
        if (!condition) throw new Exception("FAIL " + description);
        Console.WriteLine("PASS " + description);
    }

    private static byte[] CreateBmp()
    {
        byte[] bmp = new byte[58];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bmp.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bmp.AsSpan(28), 24);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(34), 4);
        bmp[54] = 0x20;
        bmp[55] = 0x80;
        bmp[56] = 0xE0;
        return bmp;
    }

    public static async Task Run(Importer importer, string sandbox)
    {
        string bmpPath = Path.Combine(sandbox, "pixel.bmp");
        string svgPath = Path.Combine(sandbox, "pixel.svg");
        string webpPath = Path.Combine(sandbox, "routing.webp");
        string avifPath = Path.Combine(sandbox, "routing.avif");
        await File.WriteAllBytesAsync(bmpPath, CreateBmp());
        await File.WriteAllTextAsync(svgPath,
            "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"1\" height=\"1\"><rect width=\"1\" height=\"1\" fill=\"#2878e0\"/></svg>");
        await File.WriteAllBytesAsync(webpPath,
            [0x52, 0x49, 0x46, 0x46, 0x00, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50]);
        await File.WriteAllBytesAsync(avifPath,
            [0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70, 0x61, 0x76, 0x69, 0x66]);

        var bmp = await importer.Import(bmpPath);
        var svg = await importer.Import(svgPath);
        var webp = await importer.Import(webpPath);
        var avif = await importer.Import(avifPath);
        Check(bmp.Kind == "Image" && svg.Kind == "Image" &&
            webp.Kind == "Image" && avif.Kind == "Image",
            "BMP, SVG, WebP and AVIF imports are consistently classified as images");
        Check(new[] { bmpPath, svgPath, webpPath, avifPath }.All(Importer.IsVisualAsset),
            "All supported static image extensions are recognized as visual assets");

        string archivePath = Path.Combine(sandbox, "bmp-archive.zip");
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        await using (var stream = archive.CreateEntry("pixel.bmp").Open())
            await stream.WriteAsync(CreateBmp());
        var archivedBmp = await importer.Import(archivePath);
        Check(archivedBmp.Kind == "Image", "BMP assets are accepted and classified correctly inside ZIP archives");

        if (Environment.GetEnvironmentVariable("LIVEDESK_VISUAL_FIXTURES") is { Length: > 0 } fixtureRoot)
        {
            string imageFixture = Path.Combine(fixtureRoot, "image-formats");
            Directory.CreateDirectory(imageFixture);
            File.Copy(bmp.File, Path.Combine(imageFixture, "pixel.bmp"), true);
            File.Copy(svg.File, Path.Combine(imageFixture, "pixel.svg"), true);
            await File.WriteAllTextAsync(Path.Combine(imageFixture, "index.html"),
                "<!doctype html><meta charset=\"utf-8\"><img id=\"bmp\" src=\"pixel.bmp\"><img id=\"svg\" src=\"pixel.svg\">");
        }
    }
}
