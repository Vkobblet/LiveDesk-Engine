using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LiveDeskEngine.Library;

internal static class SceneImporter
{
    private const int AssetLimit = 64 * 1024 * 1024;
    private readonly record struct Asset(string Name, int Width, int Height);
    private readonly record struct Layer(Asset Asset, double X, double Y, double Width, double Height,
        double ScaleX, double ScaleY, double Angle, double Alpha, bool Fullscreen, bool FoliageSway, bool DepthParallax);
    private sealed record ParticleLayer(string Kind, double X, double Y, double ScaleX, double ScaleY,
        double Alpha, double Count, double Rate, double Speed, string Color);
    private sealed record ClockLayer(double X, double Y, double Width, double Height, double ScaleX,
        double ScaleY, double Alpha, double FontSize, string Color, bool Use24Hour, bool ShowSeconds, string Delimiter);

    public sealed record Result(string File, string[] Unsupported, string? PackageVersion, int? ResourceCount);

    public static Result Convert(string input, string destination, bool loose = false)
    {
        try
        {
            if (loose) return Render(new LooseScene(Path.GetDirectoryName(Path.GetFullPath(input))!), destination);
            using var stream = File.OpenRead(input);
            return Render(new ScenePackage(stream), destination);
        }
        catch (Exception error) when (error is EndOfStreamException or JsonException or DecoderFallbackException)
        {
            throw new InvalidDataException("Не удалось прочитать данные сцены.", error);
        }
    }

    private static Result Render(ISceneResources package, string destination)
    {
        using var scene = package.ReadJson("scene.json");
        JsonElement root = scene.RootElement;
        JsonElement objects = Get(root, "objects");
        if (objects.ValueKind != JsonValueKind.Array || objects.GetArrayLength() is < 1 or > 512)
            throw new InvalidDataException("Scene must contain 1–512 objects.");

        JsonElement settings = Get(root, "general");
        JsonElement projection = Get(settings, "orthogonalprojection");
        var files = new Dictionary<string, Asset>(StringComparer.OrdinalIgnoreCase);
        var layers = new Dictionary<int, Layer>();
        var particles = new List<ParticleLayer>();
        var audioFiles = new List<string>();
        ClockLayer? clock = null;
        string? clockFont = null;
        var unsupported = new SortedSet<string>(StringComparer.Ordinal);
        if (Bool(Get(settings, "hdr"))) unsupported.Add("HDR-рендеринг");
        if (Bool(Get(settings, "camerashake"))) unsupported.Add("Тряска камеры");
        int order = 0;
        long remaining = 256L * 1024 * 1024;
        foreach (var item in objects.EnumerateArray())
        {
            int index = order++;
            if (Value(Get(item, "visible")).ValueKind == JsonValueKind.False) continue;

            string? modelName = GetString(item, "image");
            if (modelName is null)
            {
                string? particleName = GetString(item, "particle");
                if (particleName is not null)
                {
                    if (TryReadParticle(package, particleName, item, out var particle)) particles.Add(particle);
                    else unsupported.Add("Система частиц: " + Path.GetFileNameWithoutExtension(particleName));
                    continue;
                }
                if (Get(item, "text").ValueKind == JsonValueKind.Object)
                {
                    clock = ReadClock(item, out clockFont);
                    continue;
                }
                JsonElement sound = Get(item, "sound");
                if (sound.ValueKind == JsonValueKind.Array)
                {
                    foreach (var source in sound.EnumerateArray())
                    {
                        if (source.ValueKind != JsonValueKind.String || source.GetString() is not { } soundName) continue;
                        if (TryExportAudio(package, soundName, destination, audioFiles.Count, out string audio))
                            audioFiles.Add(audio);
                        else unsupported.Add("Аудиофайл сцены");
                    }
                    continue;
                }
                unsupported.Add("Объект сцены, включая 3D или скриптовый объект");
                continue;
            }
            try
            {
                if (modelName.Equals("models/util/solidlayer.json", StringComparison.OrdinalIgnoreCase))
                    continue;
                using var model = package.ReadJson(modelName);
                JsonElement modelData = model.RootElement;
                string materialName = GetString(modelData, "material") ?? throw new InvalidDataException("Missing model material.");
                using var material = package.ReadJson(materialName);
                JsonElement passes = Get(material.RootElement, "passes");
                if (passes.ValueKind != JsonValueKind.Array || passes.GetArrayLength() == 0)
                    throw new InvalidDataException("Missing material passes.");
                JsonElement pass = passes[0];
                JsonElement textures = Get(pass, "textures");
                string? texture = textures.ValueKind == JsonValueKind.Array && textures.GetArrayLength() > 0
                    ? StringValue(textures[0]) : GetString(textures, "0");
                if (texture is null) throw new InvalidDataException("Missing base texture.");

                bool foliageSway = false, depthParallax = false;
                JsonElement effectList = Get(item, "effects");
                if (effectList.ValueKind == JsonValueKind.Array)
                {
                    foreach (var effect in effectList.EnumerateArray())
                    {
                        string effectFile = GetString(effect, "file") ?? "";
                        string effectName = Path.GetFileName(Path.GetDirectoryName(effectFile) ?? "");
                        switch (effectName.ToLowerInvariant())
                        {
                            case "foliagesway": foliageSway = true; break;
                            case "depthparallax": depthParallax = true; break;
                            case "opacity": case "blur": case "clouds": break;
                            case "": break;
                            default: unsupported.Add("Шейдерный эффект: " + effectName); break;
                        }
                    }
                }
                if (passes.GetArrayLength() > 1 || Bool(Get(modelData, "passthrough")))
                    unsupported.Add("Многопроходный материал");
                if (HasItems(Get(item, "animationlayers")) || GetString(modelData, "puppet") is not null)
                    unsupported.Add("Таймлайн или скелетная анимация");
                if (HasItems(Get(item, "instance")) || HasDynamicSettings(item))
                    unsupported.Add("Динамические параметры и сценические скрипты");
                if (GetString(pass, "shader") is string shader && shader is not ("genericimage" or "genericimage4" or "image"))
                    unsupported.Add("Оригинальный шейдер: " + shader[..Math.Min(120, shader.Length)]);
                if (GetString(pass, "blending") is string blend && blend is not ("translucent" or "normal") ||
                    textures.ValueKind == JsonValueKind.Array && textures.GetArrayLength() > 1)
                    unsupported.Add("Специальное смешивание и дополнительные текстуры");

                string resource = FindTexture(package, texture);
                if (!files.TryGetValue(resource, out Asset asset))
                {
                    asset = ExportTexture(package, resource, destination, files.Count, ref remaining);
                    files.Add(resource, asset);
                }
                var layerSize = Vector(Get(item, "size"));
                var location = Vector(Get(item, "origin"), fallback: double.NaN);
                var scale = Vector(Get(item, "scale"), fallback: 1);
                var angles = Vector(Get(item, "angles"));
                double width = Dimension(layerSize.X, Number(Get(modelData, "width"), asset.Width));
                double height = Dimension(layerSize.Y, Number(Get(modelData, "height"), asset.Height));
                double alpha = Math.Clamp(Number(Get(item, "alpha"), 1), 0, 1);
                var parallax = Vector(Get(item, "parallaxDepth"));
                if (parallax.X != 0 || parallax.Y != 0 || angles.X != 0 || angles.Y != 0 ||
                    Number(Get(item, "brightness"), 1) != 1 || Number(Get(item, "colorBlendMode"), 0) != 0 ||
                    GetString(item, "alignment") is string alignment && alignment != "center" ||
                    Get(item, "parent").ValueKind == JsonValueKind.Number)
                    unsupported.Add("Трёхмерная трансформация, параллакс или дополнительные параметры слоя");
                layers.Add(index, new(asset, location.X, location.Y, width, height, scale.X, scale.Y, angles.Z * 180 / Math.PI, alpha,
                    Bool(Get(modelData, "fullscreen")), foliageSway, depthParallax));
            }
            catch (Exception error) when (error is InvalidDataException or EndOfStreamException or JsonException or DecoderFallbackException)
            {
                unsupported.Add("Текстура или модель недоступна для отрисовки");
            }
        }

        if (layers.Count == 0) unsupported.Add("Нет базовых 2D-слоёв для предпросмотра");
        double viewWidth = Dimension(Number(Get(projection, "width"), 0), layers.Count == 0 ? 1920 : layers.Values.Max(layer => layer.Width));
        double viewHeight = Dimension(Number(Get(projection, "height"), 0), layers.Count == 0 ? 1080 : layers.Values.Max(layer => layer.Height));
        var color = Vector(Get(settings, "clearcolor"));
        var html = new StringBuilder("""
            <!doctype html><html><head><meta charset="utf-8"><title>LiveDesk · Scene</title>
            <style>html,body,svg{margin:0;width:100%;height:100%;display:block;overflow:hidden}
            aside{position:fixed;top:.75rem;left:.75rem;right:.75rem;padding:.65rem;background:#111e;color:#fff;font:14px system-ui}
            </style></head><body>
            """);
        if (unsupported.Count > 0) html.Append("<aside>Предпросмотр базовых слоёв. Установка недоступна: оригинальные эффекты этой сцены пока не поддерживаются.</aside>");
        html.Append(CultureInfo.InvariantCulture,
            $"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 {viewWidth} {viewHeight}' preserveAspectRatio='xMidYMid slice' style='background:rgb({Channel(color.X)},{Channel(color.Y)},{Channel(color.Z)})'>");
        for (int index = 0; index < order; index++)
        {
            if (!layers.TryGetValue(index, out var layer)) continue;
            double x = double.IsNaN(layer.X) ? viewWidth / 2 : layer.X;
            double y = double.IsNaN(layer.Y) ? viewHeight / 2 : viewHeight - layer.Y;
            if (layer.Fullscreen)
            {
                html.Append(CultureInfo.InvariantCulture,
                    $"<image href='{layer.Asset.Name}' width='{viewWidth}' height='{viewHeight}' opacity='{layer.Alpha}' preserveAspectRatio='none'/>");
                continue;
            }
            html.Append(CultureInfo.InvariantCulture,
                $"<g transform='translate({x} {y}) rotate({-layer.Angle}) scale({layer.ScaleX} {layer.ScaleY})' opacity='{layer.Alpha}'>");
            html.Append(CultureInfo.InvariantCulture,
                $"<image href='{layer.Asset.Name}' x='{-layer.Width / 2}' y='{-layer.Height / 2}' width='{layer.Width}' height='{layer.Height}' preserveAspectRatio='none'/></g>");
        }
        html.Append("</svg></body></html>");
        string path = Path.Combine(destination, "index.html");
        File.WriteAllText(path, html.ToString());
        var packed = package as ScenePackage;
        return new(path, unsupported.ToArray(), packed?.Version, packed?.ResourceCount);
    }

    private static bool TryReadParticle(ISceneResources package, string path, JsonElement item, out ParticleLayer particle)
    {
        particle = default!;
        string safe;
        try { safe = ScenePackage.Normalize(path); }
        catch (InvalidDataException) { return false; }
        string name = Path.GetFileNameWithoutExtension(safe).ToLowerInvariant();
        string? kind = name switch
        {
            "rainperspective" => "rain",
            "fog1" => "fog",
            "leaves2" or "leaves2b" => "leaves",
            "lightning2" => "lightning",
            "light_shafts_1" => "shafts",
            "rain_splashes" or "rain_splashes_droplets" => "splash",
            "bird" => "bird",
            _ => null
        };
        if (kind is null || !package.Contains(safe)) return false;
        try
        {
            using var definition = package.ReadJson(safe);
            JsonElement renderer = Get(definition.RootElement, "renderer");
            JsonElement emitter = Get(definition.RootElement, "emitter");
            if (renderer.ValueKind != JsonValueKind.Array || renderer.GetArrayLength() == 0 ||
                emitter.ValueKind != JsonValueKind.Array || emitter.GetArrayLength() == 0 ||
                !renderer.EnumerateArray().Any(entry => GetString(entry, "name") is "sprite" or "spritetrail"))
                return false;
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or EndOfStreamException)
        {
            return false;
        }

        JsonElement settings = Get(item, "instanceoverride");
        var origin = Vector(Get(item, "origin"), fallback: double.NaN);
        var scale = Vector(Get(item, "scale"), fallback: 1);
        string color = StringValue(Get(settings, "colorn")) ?? "#d9e7f2";
        if (!color.StartsWith('#') && color.Split(' ').Length == 3)
        {
            double[] channels = color.Split(' ').Select(value => Parse(value, 210)).ToArray();
            color = "#" + string.Concat(channels.Select(value => ((int)Math.Clamp(value, 0, 255)).ToString("x2", CultureInfo.InvariantCulture)));
        }
        particle = new(kind, double.IsFinite(origin.X) ? origin.X : 1920,
            double.IsFinite(origin.Y) ? origin.Y : 1080, scale.X, scale.Y,
            Math.Clamp(Number(Get(settings, "alpha"), 0.55), 0, 1),
            Math.Clamp(Number(Get(settings, "count"), 1), 0.05, 4),
            Math.Clamp(Number(Get(settings, "rate"), 1), 0.05, 10),
            Math.Clamp(Number(Get(settings, "speed"), 1), 0.05, 5), color);
        return true;
    }

    private static ClockLayer ReadClock(JsonElement item, out string? font)
    {
        JsonElement text = Get(item, "text");
        JsonElement properties = Get(text, "scriptproperties");
        JsonElement format = Get(properties, "use24hFormat");
        bool use24 = format.ValueKind == JsonValueKind.Object ? Bool(Get(format, "value")) : Bool(format);
        bool seconds = Bool(Get(properties, "showSeconds"));
        string delimiter = StringValue(Get(properties, "delimiter")) ?? ":";
        if (delimiter.Length > 4) delimiter = ":";
        var origin = Vector(Get(item, "origin"), fallback: 1920);
        var size = Vector(Get(item, "size"), fallback: 900);
        var scale = Vector(Get(item, "scale"), fallback: 1);
        font = GetString(item, "font");
        return new(origin.X, origin.Y, Dimension(size.X, 900), Dimension(size.Y, 500),
            scale.X, scale.Y, Math.Clamp(Number(Get(item, "alpha"), 0.7), 0, 1),
            Math.Clamp(Number(Get(item, "pointsize"), 120), 12, 512),
            StringValue(Get(item, "color")) ?? "#e6edf5", use24, seconds, delimiter);
    }

    private static bool TryExportAudio(ISceneResources package, string path, string destination, int index, out string outputName)
    {
        outputName = "";
        try
        {
            string safe = ScenePackage.Normalize(path);
            if (!package.Contains(safe)) return false;
            string extension = Path.GetExtension(safe).ToLowerInvariant();
            if (extension is not (".wav" or ".mp3" or ".ogg")) return false;
            byte[] data = package.Read(safe, 32 * 1024 * 1024);
            bool valid = extension == ".wav" ? data.AsSpan().StartsWith("RIFF"u8) && data.AsSpan(8).StartsWith("WAVE"u8)
                : extension == ".mp3" ? data.AsSpan().StartsWith("ID3"u8) || data.Length > 2 && data[0] == 0xff && (data[1] & 0xe0) == 0xe0
                : data.AsSpan().StartsWith("OggS"u8);
            if (!valid) return false;
            outputName = "ambient-" + index.ToString(CultureInfo.InvariantCulture) + extension;
            File.WriteAllBytes(Path.Combine(destination, outputName), data);
            return true;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or ArgumentException)
        {
            return false;
        }
    }

    private static string? ExportFont(ISceneResources package, string? font, string destination)
    {
        if (font is null) return null;
        try
        {
            string safe = ScenePackage.Normalize(font);
            if (!safe.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || !package.Contains(safe)) return null;
            byte[] data = package.Read(safe, 8 * 1024 * 1024);
            string output = "scene-font.ttf";
            File.WriteAllBytes(Path.Combine(destination, output), data);
            return output;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or ArgumentException)
        {
            return null;
        }
    }

    private static bool HasDynamicSettings(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Any(property =>
            property.Name.Equals("script", StringComparison.OrdinalIgnoreCase) ||
            property.Value.ValueKind == JsonValueKind.Object &&
            (property.Value.TryGetProperty("script", out _) || property.Value.TryGetProperty("user", out _)));

    private static string FindTexture(ISceneResources package, string texture)
    {
        string safe = ScenePackage.Normalize(texture);
        string prefixed = safe.StartsWith("materials/", StringComparison.OrdinalIgnoreCase) ? safe : "materials/" + safe;
        var candidates = new[] { prefixed, safe };
        foreach (string candidate in candidates)
        {
            if (package.Contains(candidate)) return candidate;
            if (package.Contains(candidate + ".tex")) return candidate + ".tex";
        }
        throw new InvalidDataException("Missing packaged scene texture.");
    }

    private static Asset ExportTexture(ISceneResources package, string resource, string destination, int index, ref long remaining)
    {
        byte[] bytes = package.Read(resource, AssetLimit);
        string name = "layer-" + index.ToString(CultureInfo.InvariantCulture);
        string basePath = Path.Combine(destination, name);
        if (Path.GetExtension(resource).Equals(".tex", StringComparison.OrdinalIgnoreCase))
        {
            var texture = SceneTexture.Convert(bytes, basePath, ref remaining);
            return new(name + texture.Extension, texture.Width, texture.Height);
        }
        string extension = SceneTexture.ImageExtension(bytes) ?? throw new InvalidDataException("Unknown scene image.");
        if (bytes.Length > remaining) throw new InvalidDataException("Scene images exceed the size limit.");
        remaining -= bytes.Length;
        File.WriteAllBytes(basePath + extension, bytes);
        return new(name + extension, 1920, 1080);
    }

    private static JsonElement Get(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;
    private static JsonElement Value(JsonElement entry) => entry.ValueKind == JsonValueKind.Object ? Get(entry, "value") : entry;
    private static string? GetString(JsonElement element, string name) => StringValue(Get(element, name));
    private static string? StringValue(JsonElement element) => element.ValueKind == JsonValueKind.String ? element.GetString() : null;
    private static bool Bool(JsonElement value) => Value(value).ValueKind == JsonValueKind.True;
    private static bool HasItems(JsonElement element) => element.ValueKind == JsonValueKind.Array && element.GetArrayLength() > 0 ||
        element.ValueKind == JsonValueKind.Object && element.EnumerateObject().Any();

    private static double Number(JsonElement value, double fallback)
    {
        value = Value(value);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number)) return Bounded(number, fallback);
        return Parse(StringValue(value), fallback);
    }

    private static (double X, double Y, double Z) Vector(JsonElement value, double fallback = 0)
    {
        value = Value(value);
        if (value.ValueKind == JsonValueKind.Array)
        {
            int length = value.GetArrayLength();
            return (length > 0 ? Number(value[0], fallback) : fallback,
                length > 1 ? Number(value[1], fallback) : fallback, length > 2 ? Number(value[2], fallback) : fallback);
        }
        string[] items = StringValue(value)?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        return (Parse(items.ElementAtOrDefault(0), fallback), Parse(items.ElementAtOrDefault(1), fallback),
            Parse(items.ElementAtOrDefault(2), fallback));
    }

    private static double Parse(string? text, double fallback) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? Bounded(value, fallback) : fallback;
    private static double Bounded(double value, double fallback) => double.IsFinite(value) && Math.Abs(value) <= 100000 ? value : fallback;
    private static double Dimension(double value, double fallback) => value > 0 ? Math.Min(value, 16384) : Math.Clamp(fallback, 1, 16384);
    private static int Channel(double value) => (int)Math.Round(Math.Clamp(value, 0, 1) * 255);
}
