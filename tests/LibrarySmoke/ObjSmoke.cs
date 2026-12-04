using LiveDeskEngine.Library;

internal static class ObjSmoke
{
    public static async Task Run(Importer importer, Store store, string directory)
    {
        string model = Path.Combine(directory, "test-model.obj");
        await File.WriteAllTextAsync(model, """
            # Simple quad, triangulated by the importer
            v -1 -1 0
            v 1 -1 0
            v 1 1 0
            v -1 1 0
            f -4 -3 -2 -1
            """);
        Wallpaper wallpaper = await importer.Import(model);
        string html = await File.ReadAllTextAsync(wallpaper.File);
        Check(html.Contains("WebGL 2", StringComparison.Ordinal) &&
            html.Contains("drawArrays(gl.TRIANGLES", StringComparison.Ordinal) &&
            html.Contains("pointermove", StringComparison.Ordinal),
            "OBJ imports as an interactive WebGL 2 3D wallpaper");
        Check(File.Exists(wallpaper.File) && wallpaper.File.EndsWith("index.html", StringComparison.Ordinal),
            "OBJ conversion produces a local, self-contained scene document");

        string invalid = Path.Combine(directory, "invalid-model.obj");
        await File.WriteAllTextAsync(invalid, "v 0 0 0\nf 1 2 3\n");
        try
        {
            await importer.Import(invalid);
            Check(false, "Rejects OBJ faces that reference missing vertices");
        }
        catch (InvalidDataException)
        {
            Check(true, "Rejects OBJ faces that reference missing vertices");
        }
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new Exception("FAIL " + description);
        Console.WriteLine("PASS " + description);
    }
}
