using System.IO.Compression;
using System.Text;
using LiveDeskEngine.Library;

internal static class WebGlWallpaperSmoke
{
    public static async Task Run(Importer importer, Store store, string directory)
    {
        string archivePath = Path.Combine(directory, "unity-webgl-wallpaper.zip");
        byte[] wasm =
        [
            0x00, 0x61, 0x73, 0x6d, 0x01, 0x00, 0x00, 0x00,
            0x01, 0x05, 0x01, 0x60, 0x00, 0x01, 0x7f,
            0x03, 0x02, 0x01, 0x00,
            0x07, 0x0a, 0x01, 0x06, 0x61, 0x6e, 0x73, 0x77, 0x65, 0x72, 0x00, 0x00,
            0x0a, 0x06, 0x01, 0x04, 0x00, 0x41, 0x2a, 0x0b
        ];
        byte[] data = [0x55, 0x6e, 0x69, 0x74, 0x79, 0x2d, 0x64, 0x61, 0x74, 0x61];
        byte[] preview = Convert.FromBase64String("R0lGODlhAQABAAD/ACwAAAAAAQABAAACADs=");
        string html = """
            <!doctype html>
            <html><head><meta charset="utf-8"><title>Unity WebGL fixture</title></head>
            <body>
              <canvas id="unity-canvas"></canvas>
              <script src="Build/Flash.loader.js"></script>
              <script>
                const config = { dataUrl: "Build/Flash.data", codeUrl: "Build/Flash.wasm" };
                window.__unityStart = createUnityInstance(document.getElementById("unity-canvas"), config)
                  .then(value => window.__unityResult = value);
              </script>
            </body></html>
            """;
        string loader = """
            window.createUnityInstance = async function(canvas, config) {
              const data = await fetch(config.dataUrl).then(response => response.arrayBuffer());
              const code = await fetch(config.codeUrl).then(response => response.arrayBuffer());
              const compiled = await WebAssembly.instantiate(code, {});
              const gl = canvas.getContext("webgl2");
              if (!gl) throw new Error("WebGL 2 unavailable");
              canvas.width = 640;
              canvas.height = 360;
              let frames = 0;
              function draw() {
                frames++;
                canvas.dataset.frames = String(frames);
                gl.viewport(0, 0, canvas.width, canvas.height);
                gl.clearColor(0.12 + (frames % 20) / 100, 0.3, 0.7, 1);
                gl.clear(gl.COLOR_BUFFER_BIT);
                requestAnimationFrame(draw);
              }
              draw();
              return { answer: compiled.instance.exports.answer(), dataBytes: data.byteLength };
            };
            """;

        using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            Write(zip, "project.json", """
                {"title":"Unity WebGL regression fixture","description":"Unity WebGL test","type":"web",
                 "file":"index.html","preview":"preview.gif","version":8,
                 "general":{"supportsaudioprocessing":true,"properties":{"fps":{"value":60}}}}
                """);
            Write(zip, "index.html", html);
            Write(zip, "Build/Flash.loader.js", loader);
            Write(zip, "Build/Flash.framework.js", "window.__unityFrameworkFixture = true;");
            Write(zip, "Build/Flash.data", data);
            Write(zip, "Build/Flash.wasm", wasm);
            Write(zip, "preview.gif", preview);
        }

        Wallpaper imported = await importer.Import(archivePath);
        string root = Path.GetDirectoryName(imported.File)!;
        Check(imported.Name == "Unity WebGL regression fixture" && imported.Kind == "HTML" && imported.CanApply,
            "Unity WebGL project.json selects its declared HTML entry point");
        Check(File.Exists(Path.Combine(root, "Build", "Flash.data")) &&
            File.ReadAllBytes(Path.Combine(root, "Build", "Flash.data")).SequenceEqual(data),
            "Unity WebGL .data payload is extracted and preserved byte-for-byte");
        Check(File.Exists(Path.Combine(root, "Build", "Flash.wasm")) &&
            File.ReadAllBytes(Path.Combine(root, "Build", "Flash.wasm")).SequenceEqual(wasm) &&
            File.Exists(Path.Combine(root, "Build", "Flash.framework.js")) &&
            File.Exists(Path.Combine(root, "Build", "Flash.loader.js")),
            "Unity WebGL WASM, framework and loader resources remain beside index.html");
        string stagedHtml = await File.ReadAllTextAsync(imported.File);
        Check(stagedHtml.Contains("wasm-unsafe-eval", StringComparison.Ordinal) &&
            stagedHtml.Contains("createUnityInstance", StringComparison.Ordinal),
            "HTML security policy permits WebAssembly required by Unity WebGL");
        Check(File.Exists(imported.PreviewFile) && File.Exists(Path.Combine(root, "project.json")),
            "Unity WebGL project metadata and animated preview are retained");
        Check(store.List().Any(item => item.Id == imported.Id && item.Name == imported.Name),
            "Unity WebGL wallpaper is persisted in the library");

        string? fixtures = Environment.GetEnvironmentVariable("LIVEDESK_VISUAL_FIXTURES");
        if (!string.IsNullOrWhiteSpace(fixtures))
        {
            string target = Path.Combine(fixtures, "unity-webgl");
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            Directory.CreateDirectory(target);
            foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(root, file);
                string output = Path.Combine(target, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                File.Copy(file, output, overwrite: true);
            }
        }
    }

    private static void Write(ZipArchive zip, string name, string text) =>
        Write(zip, name, Encoding.UTF8.GetBytes(text));

    private static void Write(ZipArchive zip, string name, byte[] bytes)
    {
        using var stream = zip.CreateEntry(name).Open();
        stream.Write(bytes);
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new Exception("FAIL " + description);
        Console.WriteLine("PASS " + description);
    }
}
