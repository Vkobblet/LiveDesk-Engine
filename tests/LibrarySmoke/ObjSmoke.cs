using LiveDeskEngine.Library;
using System.IO.Compression;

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

        string materialModel = Path.Combine(directory, "material-model.obj");
        string materialFile = Path.Combine(directory, "material-model.mtl");
        await File.WriteAllTextAsync(materialFile, "newmtl ruby\\nKd 1.0 0.0 0.0\\n");
        await File.WriteAllTextAsync(materialModel, "mtllib material-model.mtl\\nv 0 0 0\\nv 1 0 0\\nv 0 1 0\\nusemtl ruby\\nf 1 2 3\\n");
        Wallpaper materialWallpaper = await importer.Import(materialModel);
        string materialHtml = await File.ReadAllTextAsync(materialWallpaper.File);
        Check(materialHtml.Contains("aColor", StringComparison.Ordinal) &&
            materialHtml.Contains("vColor", StringComparison.Ordinal) &&
            materialHtml.Contains("1,0,0", StringComparison.Ordinal),
            "OBJ imports MTL diffuse colors into per-vertex WebGL material colors");

        string archive = Path.Combine(directory, "obj-project.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("models/mesh.obj").Open()))
                writer.Write("v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
            zip.CreateEntry("models/albedo.png");
        }
        Wallpaper archived = await importer.Import(archive);
        string archivedHtml = await File.ReadAllTextAsync(archived.File);
        Check(archivedHtml.Contains("drawArrays(gl.TRIANGLES", StringComparison.Ordinal),
            "ZIP projects with one OBJ mesh and accompanying texture assets import as 3D scenes");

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
