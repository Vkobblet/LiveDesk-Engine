using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using K4os.Compression.LZ4;
using LiveDeskEngine.Library;

internal static class SceneSmoke
{
    public static async Task Run(Importer importer, Store store, string directory)
    {
        byte[] pngHeader = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/rZsAAAAASUVORK5CYII=");
        byte[] expandedPng = (byte[])pngHeader.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(expandedPng.AsSpan(16), 4096);
        BinaryPrimitives.WriteUInt32BigEndian(expandedPng.AsSpan(20), 4096);
        long imageBudget = 128L * 1024 * 1024;
        SceneTexture.AccountImage(expandedPng, ref imageBudget);
        Check(imageBudget == 0, "PNG scene budget accounts for decoded canvas dimensions");
        try
        {
            SceneTexture.AccountImage(pngHeader, ref imageBudget);
            throw new Exception("Scene PNG exceeded its image budget.");
        }
        catch (InvalidDataException) { Check(true, "PNG scenes reject aggregate image budget exhaustion"); }
        BinaryPrimitives.WriteUInt32BigEndian(expandedPng.AsSpan(16), uint.MaxValue);
        long oversizedBudget = long.MaxValue;
        try
        {
            SceneTexture.AccountImage(expandedPng, ref oversizedBudget);
            throw new Exception("Oversized PNG scene image was accepted.");
        }
        catch (InvalidDataException) { Check(true, "PNG scene rejects oversized dimensions without overflow"); }
        try
        {
            SceneTexture.AccountImage(pngHeader.AsSpan(0, 16), ref oversizedBudget);
            throw new Exception("Truncated PNG header was accepted.");
        }
        catch (InvalidDataException) { Check(true, "PNG scene rejects truncated IHDR"); }
        byte[] embedded = MakeEmbeddedImageTexture();
        pngHeader.CopyTo(embedded, embedded.Length - pngHeader.Length);
        BinaryPrimitives.WriteUInt32BigEndian(embedded.AsSpan(embedded.Length - pngHeader.Length + 16), 9000);
        string embeddedOutput = Path.Combine(directory, "oversized-embedded");
        try
        {
            SceneTexture.Convert(embedded, embeddedOutput, ref oversizedBudget);
            throw new Exception("Oversized PNG inside TEX was accepted.");
        }
        catch (InvalidDataException) { Check(!File.Exists(embeddedOutput + ".png"), "TEX embedded PNG dimensions are checked before writing"); }

        byte[] apng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAACGFjVEwAAAACAAAAAPONk3AAAAAaZmNUTAAAAAAAAAAQAAAAEAAAAAAAAAAAAAEACgAAY0bPJQAAAB1JREFUeJxj/M/A8J+BAsBEieZRA0YNGDVgMBkAAFhtAh71zM+iAAAAGmZjVEwAAAABAAAAEAAAABAAAAAAAAAAAAABAAoAAPg1JfEAAAAhZmRBVAAAAAJ4nGNkYPj/n4ECwESJ5lEDRg0YNWAwGQAAVm8CHmvSlJMAAAAASUVORK5CYII=");
        long apngBudget = 4096;
        SceneTexture.AccountImage(apng, ref apngBudget);
        Check(apngBudget == 0, "Scene APNG charges both decoded frames to the budget");
        byte[] excessFrames = (byte[])apng.Clone();
        int animationControl = excessFrames.AsSpan().IndexOf("acTL"u8) + 4;
        BinaryPrimitives.WriteUInt32BigEndian(excessFrames.AsSpan(animationControl), 1025);
        RejectScenePng(excessFrames, "Scene APNG rejects excessive declared frame count");
        byte[] invalidRectangle = (byte[])apng.Clone();
        int frameControl = invalidRectangle.AsSpan().IndexOf("fcTL"u8) + 4;
        BinaryPrimitives.WriteUInt32BigEndian(invalidRectangle.AsSpan(frameControl + 12), uint.MaxValue);
        RejectScenePng(invalidRectangle, "Scene APNG rejects a frame beyond the canvas");
        RejectScenePng(apng[..^1], "Scene APNG rejects a truncated end marker");

        static void RejectScenePng(byte[] image, string message)
        {
            long budget = long.MaxValue;
            try { SceneTexture.AccountImage(image, ref budget); }
            catch (InvalidDataException) { Check(true, message); return; }
            Check(false, message);
        }

        // A minimal frame header exercises bounded marker parsing without decoding the payload.
        byte[] jpeg = [0xff, 0xd8, 0xff, 0xe0, 0, 4, 0xff, 0xd9,
            0xff, 0xc0, 0, 11, 8, 0, 100, 0, 100, 1, 1, 0x11, 0];
        long jpegBudget = 80_000;
        SceneTexture.AccountImage(jpeg, ref jpegBudget);
        Check(jpegBudget == 0, "JPEG scene budget accounts for decoded frame dimensions");
        byte[] progressiveJpeg = (byte[])jpeg.Clone();
        progressiveJpeg[9] = 0xc2;
        long progressiveBudget = 80_000;
        SceneTexture.AccountImage(progressiveJpeg, ref progressiveBudget);
        Check(progressiveBudget == 0, "Progressive JPEG frame dimensions count against the scene budget");
        long insufficientJpegBudget = 79_999;
        try
        {
            SceneTexture.AccountImage(jpeg, ref insufficientJpegBudget);
            throw new Exception("JPEG exceeded the scene budget.");
        }
        catch (InvalidDataException) { Check(true, "JPEG scene rejects aggregate budget exhaustion"); }
        byte[] largeJpeg = (byte[])jpeg.Clone();
        BinaryPrimitives.WriteUInt16BigEndian(largeJpeg.AsSpan(15), 8193);
        try
        {
            SceneTexture.AccountImage(largeJpeg, ref oversizedBudget);
            throw new Exception("Oversized JPEG was accepted.");
        }
        catch (InvalidDataException) { Check(true, "JPEG scene rejects oversized frame dimensions"); }
        try
        {
            SceneTexture.AccountImage(jpeg.AsSpan(0, 12), ref oversizedBudget);
            throw new Exception("Truncated JPEG frame was accepted.");
        }
        catch (InvalidDataException) { Check(true, "JPEG scene rejects truncated frame headers"); }
        byte[] realJpeg = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Wallpapers", "orbital", "poster.jpg"));
        long realJpegBudget = 128L * 1024 * 1024;
        SceneTexture.AccountImage(realJpeg, ref realJpegBudget);
        Check(realJpegBudget < 128L * 1024 * 1024, "A real bundled JPEG passes scene header accounting");

        byte[] gif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");
        byte[] expandedGif = (byte[])gif.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(expandedGif.AsSpan(6), 4096);
        BinaryPrimitives.WriteUInt16LittleEndian(expandedGif.AsSpan(8), 4096);
        long gifBudget = 64L * 1024 * 1024;
        SceneTexture.AccountImage(expandedGif, ref gifBudget);
        Check(gifBudget == 0, "GIF scene budget accounts for logical canvas dimensions");
        try
        {
            SceneTexture.AccountImage(gif, ref gifBudget);
            throw new Exception("Scene GIF exceeded its image budget.");
        }
        catch (InvalidDataException) { Check(true, "GIF scene rejects aggregate image budget exhaustion"); }
        BinaryPrimitives.WriteUInt16LittleEndian(expandedGif.AsSpan(6), 8193);
        try
        {
            SceneTexture.AccountImage(expandedGif, ref oversizedBudget);
            throw new Exception("Oversized GIF scene image was accepted.");
        }
        catch (InvalidDataException) { Check(true, "GIF scene rejects oversized logical canvas"); }
        try
        {
            SceneTexture.AccountImage(gif.AsSpan(0, 10), ref oversizedBudget);
            throw new Exception("Truncated GIF header was accepted.");
        }
        catch (InvalidDataException) { Check(true, "GIF scene rejects truncated logical screen descriptor"); }
        BinaryPrimitives.WriteUInt16LittleEndian(expandedGif.AsSpan(6), 0);
        try
        {
            SceneTexture.AccountImage(expandedGif, ref oversizedBudget);
            throw new Exception("Zero-width GIF scene image was accepted.");
        }
        catch (InvalidDataException) { Check(true, "GIF scene rejects zero dimensions"); }
        BinaryPrimitives.WriteUInt16LittleEndian(expandedGif.AsSpan(6), 8193);
        string embeddedGifOutput = Path.Combine(directory, "oversized-embedded-gif");
        try
        {
            SceneTexture.Convert(MakeEmbeddedImageTexture(expandedGif), embeddedGifOutput, ref oversizedBudget);
            throw new Exception("Oversized GIF inside TEX was accepted.");
        }
        catch (InvalidDataException) { Check(!File.Exists(embeddedGifOutput + ".gif"), "TEX embedded GIF canvas is checked before writing"); }
        string validGifOutput = Path.Combine(directory, "valid-embedded-gif");
        long validGifBudget = gif.Length;
        var convertedGif = SceneTexture.Convert(MakeEmbeddedImageTexture(gif), validGifOutput, ref validGifBudget);
        Check(convertedGif.Extension == ".gif" && validGifBudget == 0 && File.ReadAllBytes(validGifOutput + ".gif").SequenceEqual(gif),
            "TEX embedded valid GIF is preserved and charged to the scene budget");
        int frameStart = Array.IndexOf(gif, (byte)0x2c);
        byte[] frame = gif[frameStart..^1];
        byte[] twoFrames = [.. gif[..^1], .. frame, 0x3b];
        long animationBudget = twoFrames.Length;
        SceneTexture.AccountImage(twoFrames, ref animationBudget);
        Check(animationBudget == 0, "Two-frame GIF is accepted and charged to scene budget");
        byte[] largerAnimation = (byte[])twoFrames.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(largerAnimation.AsSpan(6), 100);
        BinaryPrimitives.WriteUInt16LittleEndian(largerAnimation.AsSpan(8), 100);
        long animationCanvasBudget = 80_000;
        SceneTexture.AccountImage(largerAnimation, ref animationCanvasBudget);
        Check(animationCanvasBudget == 0, "GIF budget accounts for a full logical canvas per frame");
        byte[] outsideCanvas = (byte[])gif.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(outsideCanvas.AsSpan(frameStart + 5), 2);
        try
        {
            SceneTexture.AccountImage(outsideCanvas, ref oversizedBudget);
            throw new Exception("GIF frame outside canvas was accepted.");
        }
        catch (InvalidDataException) { Check(true, "GIF rejects frame rectangles exceeding logical canvas"); }
        byte[] manyFrames = [.. gif[..^1], .. Enumerable.Range(0, 1024).SelectMany(_ => frame), 0x3b];
        try
        {
            SceneTexture.AccountImage(manyFrames, ref oversizedBudget);
            throw new Exception("GIF exceeded frame count budget.");
        }
        catch (InvalidDataException) { Check(true, "GIF rejects more than 1024 frames"); }
        byte[] fiveLargeFrames = [.. gif[..^1], .. Enumerable.Range(0, 4).SelectMany(_ => frame), 0x3b];
        BinaryPrimitives.WriteUInt16LittleEndian(fiveLargeFrames.AsSpan(6), 4096);
        BinaryPrimitives.WriteUInt16LittleEndian(fiveLargeFrames.AsSpan(8), 4096);
        try
        {
            SceneTexture.AccountImage(fiveLargeFrames, ref oversizedBudget);
            throw new Exception("GIF exceeded decoded frame budget.");
        }
        catch (InvalidDataException) { Check(true, "GIF rejects animations above 256 MiB estimated canvas storage"); }
        try
        {
            SceneTexture.AccountImage(gif.AsSpan(0, gif.Length - 2), ref oversizedBudget);
            throw new Exception("Truncated GIF data was accepted.");
        }
        catch (InvalidDataException) { Check(true, "GIF rejects truncated sub-blocks or missing trailer"); }

        string audioRoot = Path.Combine(directory, "audio-budget");
        Directory.CreateDirectory(audioRoot);
        File.WriteAllBytes(Path.Combine(audioRoot, "source.ogg"), "OggSfixture"u8.ToArray());
        var audioResources = new LooseScene(audioRoot);
        long audioBudget = 11;
        Check(SceneImporter.TryExportAudio(audioResources, "source.ogg", audioRoot, 0, ref audioBudget, out _) && audioBudget == 0,
            "Scene audio export accounts for bytes against the resource budget");
        try
        {
            SceneImporter.TryExportAudio(audioResources, "source.ogg", audioRoot, 1, ref audioBudget, out _);
            throw new Exception("Scene audio exceeded its resource budget.");
        }
        catch (InvalidDataException)
        {
            Check(!File.Exists(Path.Combine(audioRoot, "ambient-1.ogg")), "Repeated scene audio cannot exceed the resource budget");
        }
        File.WriteAllBytes(Path.Combine(audioRoot, "invalid.ogg"), new byte[11]);
        long invalidAudioBudget = 11;
        Check(!SceneImporter.TryExportAudio(audioResources, "invalid.ogg", audioRoot, 0, ref invalidAudioBudget, out _) &&
            invalidAudioBudget == 0, "Invalid audio still consumes the resource read budget");
        long lastTrackBudget = 11;
        Check(SceneImporter.TryExportAudio(audioResources, "source.ogg", audioRoot, 63, ref lastTrackBudget, out _) &&
            File.Exists(Path.Combine(audioRoot, "ambient-63.ogg")), "Scene audio accepts the last permitted track");
        long trackBudget = 11;
        try
        {
            SceneImporter.TryExportAudio(audioResources, "source.ogg", audioRoot, 64, ref trackBudget, out _);
            throw new Exception("Excessive scene audio tracks were accepted.");
        }
        catch (InvalidDataException)
        {
            Check(!File.Exists(Path.Combine(audioRoot, "ambient-64.ogg")), "Scene audio track limit prevents excess file creation");
        }
        string manyAudioReferences = Path.Combine(audioRoot, "scene.json");
        await File.WriteAllTextAsync(manyAudioReferences,
            "{\"objects\":[{\"sound\":[" + string.Join(',', Enumerable.Repeat("\"missing.ogg\"", 1025)) + "]}]} ");
        try
        {
            await importer.Import(manyAudioReferences);
            throw new Exception("Excessive scene audio references were accepted.");
        }
        catch (InvalidDataException error) when (error.Message.Contains("слишком много ссылок на аудиоресурсы", StringComparison.Ordinal))
        {
            Check(true, "Rejects excessive missing scene audio references");
        }
        string package = Path.Combine(directory, "scene.pkg");
        byte[] baseTexture = MakeTexture([16, 96, 224, 255, 40, 0, 0, 255], format: 0, width: 2, height: 1);
        byte[] bc1 = MakeTextureV4([0, 248, 0, 0, 0, 0, 0, 0], format: 7, width: 4, height: 4);
        (string Name, byte[] Data)[] files =
        [
            ("scene.json", Bytes("""
                {"general":{"orthogonalprojection":{"width":16,"height":12}},
                 "objects":[{"image":"models/base.json","origin":"8 6 0","size":"16 12"},
                 {"image":"models/front.json","origin":"4 3 0","size":"2 2","alpha":0.5,"effects":[{}]},
                 {"particle":"particles/presets/snowflat.json","instanceoverride":{"count":2}}]}
                """)),
            ("models/base.json", Bytes("""{"material":"materials/base.json"}""")),
            ("models/front.json", Bytes("""{"material":"materials/front.json"}""")),
            ("materials/base.json", Bytes("""{"passes":[{"textures":["base"]}]}""")),
            ("materials/front.json", Bytes("""{"passes":[{"textures":["front"]}]}""")),
            ("particles/presets/snowflat.json", Bytes("""{"emitter":[{"rate":15}]}""")),
            ("materials/base.tex", baseTexture),
            ("materials/front.tex", bc1)
        ];
        WritePackage(package, files);
        Wallpaper imported = await importer.Import(package);
        ExportVisualFixture("scene-pkg", imported);
        string html = File.ReadAllText(imported.File);
        Check(imported.PartialScene && !imported.CanApply, "Unknown particle scenes are blocked from installation");
        Check(html.Contains("Content-Security-Policy"), "Generated scene preview receives a restrictive CSP");
        Check(html.Contains("viewBox='0 0 16 12'"), "PKG preserves the scene projection");
        Check(html.Contains("translate(4 9)"), "PKG preserves layer position");
        Check(html.Contains("opacity='0.5'"), "PKG preserves layer opacity");
        Check(!html.Contains("class='scene-snow'"), "Unknown particle systems are not falsely simulated");
        Check(html.IndexOf("layer-0.png", StringComparison.Ordinal) < html.IndexOf("layer-1.png", StringComparison.Ordinal),
            "PKG preserves image layer order");
        Check(imported.Details.PackageVersion == "PKGV0001" && imported.Details.ResourceCount == files.Length &&
            File.ReadAllBytes(imported.OriginalFile!).SequenceEqual(File.ReadAllBytes(package)),
            "Original package bytes and resource catalog metadata are preserved");
        string folder = Path.GetDirectoryName(imported.File)!;
        Check(ReadFirstPixel(Path.Combine(folder, "layer-0.png")).SequenceEqual(new byte[] { 0, 16, 96, 224, 255 }),
            "RGBA scene texture is exported as PNG");
        Check(ReadFirstPixel(Path.Combine(folder, "layer-1.png")).SequenceEqual(new byte[] { 0, 255, 0, 0, 255 }),
            "LZ4 and BC1 scene texture is decoded and exported as PNG");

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
        ExportVisualFixture("scene-zip", nested);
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
        ExportVisualFixture("scene-json", looseResult);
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

        string animatedPackage = Path.Combine(directory, "animated-workshop-scene.pkg");
        byte[] wav = new byte[12];
        "RIFF"u8.CopyTo(wav);
        "WAVE"u8.CopyTo(wav.AsSpan(8));
        var animatedFiles = new List<(string Name, byte[] Data)>
        {
            ("scene.json", Bytes("""
                {"general":{"orthogonalprojection":{"width":3840,"height":2160},"bloom":true,"cameraparallax":true},
                 "objects":[
                   {"image":"models/base.json","origin":"1920 1080 0","size":"3840 2160","effects":[
                     {"file":"effects/foliagesway/effect.json"},{"file":"effects/opacity/effect.json","passes":[{"textures":[null,"masks/mask"]}]},{"file":"effects/depthparallax/effect.json"}]},
                   {"name":"Clock","origin":"1900 1700 0","size":"1258 1376","scale":"1 1.3 1","alpha":0.7,
                    "text":{"scriptproperties":{"delimiter":":","showSeconds":true,"use24hFormat":{"value":false}},"value":"12:34"}},
                   {"particle":"particles/presets/rainperspective.json","origin":"1920 1080 0","instanceoverride":{"alpha":0.6,"count":2,"rate":2,"speed":0.45}},
                   {"particle":"particles/presets/fog1.json","origin":"1992 368 0","instanceoverride":{"alpha":0.46,"rate":0.75}},
                   {"particle":"particles/presets/leaves2.json","origin":"3334 749 0","instanceoverride":{"alpha":0.7,"count":0.2,"rate":0.5,"speed":2.55}},
                   {"particle":"particles/presets/lightning2.json","origin":"1916 1642 0"},
                   {"particle":"particles/presets/light_shafts_1.json","origin":"2240 859 0"},
                   {"particle":"particles/presets/rain_splashes.json","origin":"335 46 0"},
                   {"particle":"particles/workshop/2478413376/Bird.json","origin":"2796 1581 0"},
                   {"sound":["sounds/rain sound.wav"]}
                 ]}
                """)),
            ("models/base.json", Bytes("""{"material":"materials/base.json","fullscreen":true}""")),
            ("materials/base.json", Bytes("""{"passes":[{"shader":"genericimage4","blending":"translucent","textures":["background"]}]}""")),
            ("materials/background.tex", baseTexture),
            ("materials/masks/mask.tex", MakeTexture([0, 255, 255, 0], format: 9, width: 2, height: 2)),
            ("sounds/rain sound.wav", wav)
        };
        foreach (string particle in new[] {"rainperspective","fog1","leaves2","lightning2","light_shafts_1","rain_splashes"})
        {
            string definition = particle == "light_shafts_1"
                ? """{"emitter":[{"name":"sphererandom","rate":1}]}"""
                : """{"renderer":[{"name":"sprite"}],"emitter":[{"name":"sphererandom","rate":1}]}""";
            animatedFiles.Add(($"particles/presets/{particle}.json", Bytes(definition)));
        }
        animatedFiles.Add(("particles/workshop/2478413376/Bird.json", Bytes("""{"material":"materials/workshop/2478413376/particle/halo_1.json","renderer":[{"name":"sprite"}],"emitter":[{"name":"sphererandom","rate":1}]}""")));
        animatedFiles.Add(("materials/workshop/2478413376/particle/halo_1.json", Bytes("""{"passes":[{"textures":["workshop/2478413376/particle/bird sprite sheet"]}]}""")));
        animatedFiles.Add(("materials/workshop/2478413376/particle/bird sprite sheet.tex", MakeEmbeddedImageTexture()));
        WritePackage(animatedPackage, animatedFiles.ToArray(), version: "PKGV0024");
        Wallpaper animated = await importer.Import(animatedPackage);
        ExportVisualFixture("scene-workshop", animated);
        string animatedHtml = File.ReadAllText(animated.File);
        Check(animated.CanApply && !animated.PartialScene, "Recognized workshop scene features are installable");
        Check(animatedHtml.Contains("class='scene-audio'") && !animatedHtml.Contains(" autoplay loop", StringComparison.Ordinal),
            "Scene audio markup does not bypass runtime pause with autoplay");
        Check(animatedHtml.Contains("id='scene-fx'") && animatedHtml.Contains("\"kind\":\"rain\"") &&
            animatedHtml.Contains("\"kind\":\"fog\"") && animatedHtml.Contains("\"kind\":\"leaves\"") &&
            animatedHtml.Contains("\"kind\":\"lightning\"") && animatedHtml.Contains("\"kind\":\"bird\"") &&
            animatedHtml.Contains("\"kind\":\"shafts\"") && animatedHtml.Contains("\"kind\":\"splash\""),
            "Rain, fog, leaves, lightning, birds, light shafts and splashes are rendered by the particle runtime");
        Check(animatedHtml.Contains("\"birdTexture\":\"scene-birds.png\"") &&
            File.Exists(Path.Combine(Path.GetDirectoryName(animated.File)!, "scene-birds.png")),
            "Bird particle sprite sheet is extracted and referenced by the runtime");
        Check(animatedHtml.Contains("id='scene-clock'") && animatedHtml.Contains("data-format24='false'") &&
            animatedHtml.Contains("data-seconds='true'"), "Scene clock preserves its format and seconds settings");
        Check(animatedHtml.Contains("foliage-sway") && animatedHtml.Contains("cameraParallax") &&
            File.Exists(Path.Combine(Path.GetDirectoryName(animated.File)!, "ambient-0.wav")),
            "Foliage motion, camera parallax and ambient audio are exported");
        Check(animatedHtml.Contains("mask='url(#opacity-mask-0)'") &&
            File.Exists(Path.Combine(Path.GetDirectoryName(animated.File)!, "scene-mask-0.png")),
            "Opacity effect exports and applies its grayscale mask texture");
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

    private static void WritePackage(string output, (string Name, byte[] Data)[] entries, bool truncate = false, string version = "PKGV0001")
    {
        using var writer = new BinaryWriter(File.Create(output));
        WriteField(version);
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

    private static byte[] MakeEmbeddedImageTexture(byte[]? image = null)
    {
        byte[] png = image ?? Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/rZsAAAAASUVORK5CYII=");
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(Bytes("TEXV0005\0TEXI0001\0"));
        writer.Write(0);
        writer.Write(6);
        writer.Write(1);
        writer.Write(1);
        writer.Write(1);
        writer.Write(1);
        writer.Write(0);
        writer.Write(Bytes("TEXB0003\0"));
        writer.Write(1);
        writer.Write(1);
        writer.Write(1);
        writer.Write(1);
        writer.Write(1);
        writer.Write(0);
        writer.Write(0);
        writer.Write(png.Length);
        writer.Write(png);
        return stream.ToArray();
    }

    private static byte[] MakeTextureV4(byte[] data, int format, int width, int height)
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
        writer.Write(Bytes("TEXB0004\0"));
        writer.Write(1);
        writer.Write(-1);
        writer.Write(0);
        writer.Write(1);
        writer.Write(width);
        writer.Write(height);
        writer.Write(1);
        writer.Write(data.Length);
        var packed = new byte[LZ4Codec.MaximumOutputSize(data.Length)];
        int encodedLength = LZ4Codec.Encode(data.AsSpan(), packed.AsSpan());
        writer.Write(encodedLength);
        writer.Write(packed.AsSpan(0, encodedLength));
        return stream.ToArray();
    }

    private static byte[] MakeTexture(byte[] data, int format, int width, int height, bool compress = false)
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
        writer.Write(Bytes(compress ? "TEXB0002\0" : "TEXB0001\0"));
        writer.Write(1);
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
    private static void ExportVisualFixture(string name, Wallpaper wallpaper)
    {
        string? output = Environment.GetEnvironmentVariable("LIVEDESK_VISUAL_FIXTURES");
        if (string.IsNullOrWhiteSpace(output)) return;
        string source = Path.GetDirectoryName(Path.GetFullPath(wallpaper.File))!;
        string target = Path.Combine(output, name);
        if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        Directory.CreateDirectory(target);
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            string destination = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

}
