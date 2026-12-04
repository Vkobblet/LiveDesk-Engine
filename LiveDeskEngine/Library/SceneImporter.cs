using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LiveDeskEngine.Library;

internal static class SceneImporter
{
    private const int AssetLimit = 64 * 1024 * 1024;
    private readonly record struct Asset(string Name, int Width, int Height);
    private readonly record struct Layer(Asset Asset, double X, double Y, double Width, double Height,
        double ScaleX, double ScaleY, double Angle, double Alpha, bool Fullscreen, bool FoliageSway, bool DepthParallax, string? OpacityMask);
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
        string? birdTexture = null;
        var unsupported = new SortedSet<string>(StringComparer.Ordinal);
        if (Bool(Get(settings, "hdr"))) unsupported.Add("HDR-рендеринг");
        if (Bool(Get(settings, "bloom"))) unsupported.Add("Постобработка Bloom");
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
                    if (TryReadParticle(package, particleName, item, out var particle))
                    {
                        particles.Add(particle);
                        if (particle.Kind == "bird" && birdTexture is null)
                        {
                            try
                            {
                                string? particleTexture = GetParticleTexture(package, particleName);
                                if (particleTexture is not null)
                                {
                                    string sprite = FindTexture(package, particleTexture);
                                    birdTexture = ExportBirdTexture(package, sprite, destination, ref remaining);
                                }
                            }
                            catch (Exception error) when (error is InvalidDataException or IOException or ArgumentException)
                            {
                                string reason = error.Message.Length > 100 ? error.Message[..100] : error.Message;
                                unsupported.Add("Текстура анимации птиц: " + reason);
                            }
                        }
                    }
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
                string? opacityMask = null;
                JsonElement effectList = Get(item, "effects");
                if (effectList.ValueKind == JsonValueKind.Array)
                {
                    foreach (var effect in effectList.EnumerateArray())
                    {
                        string effectFile = GetString(effect, "file") ?? "";
                        string effectName = Path.GetFileName(Path.GetDirectoryName(effectFile) ?? "");
                        switch (effectName.ToLowerInvariant())
                        {
                            case "foliagesway":
                                foliageSway = true;
                                unsupported.Add("Оригинальный шейдер Foliage Sway (сейчас доступна только упрощённая анимация)");
                                break;
                            case "depthparallax":
                                depthParallax = true;
                                unsupported.Add("Оригинальный эффект Depth Parallax и карта глубины");
                                break;
                            case "opacity":
                                JsonElement effectPasses = Get(effect, "passes");
                                if (effectPasses.ValueKind == JsonValueKind.Array && effectPasses.GetArrayLength() > 0)
                                {
                                    JsonElement maskTextures = Get(effectPasses[0], "textures");
                                    string? maskName = maskTextures.ValueKind == JsonValueKind.Array && maskTextures.GetArrayLength() > 1
                                        ? StringValue(maskTextures[1]) : null;
                                    if (maskName is not null)
                                    {
                                        try
                                        {
                                            string maskResource = FindTexture(package, maskName);
                                            opacityMask = ExportNamedTexture(package, maskResource, destination,
                                                "scene-mask-" + index.ToString(CultureInfo.InvariantCulture), ref remaining).Name;
                                        }
                                        catch (Exception error) when (error is InvalidDataException or IOException or ArgumentException)
                                        {
                                            unsupported.Add("Маска прозрачности недоступна");
                                        }
                                    }
                                }
                                break;
                            case "blur": unsupported.Add("Оригинальный эффект Blur"); break;
                            case "clouds": unsupported.Add("Оригинальный эффект Clouds"); break;
                            case "": unsupported.Add("Неизвестный эффект сцены"); break;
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
                    Bool(Get(modelData, "fullscreen")), foliageSway, depthParallax, opacityMask));
            }
            catch (Exception error) when (error is InvalidDataException or EndOfStreamException or JsonException or DecoderFallbackException)
            {
                string reason = error.Message.Length > 120 ? error.Message[..120] : error.Message;
                unsupported.Add("Текстура или модель недоступна для отрисовки: " + reason);
            }
        }

        if (layers.Count == 0) unsupported.Add("Нет базовых 2D-слоёв для предпросмотра");
        double viewWidth = Dimension(Number(Get(projection, "width"), 0), layers.Count == 0 ? 1920 : layers.Values.Max(layer => layer.Width));
        double viewHeight = Dimension(Number(Get(projection, "height"), 0), layers.Count == 0 ? 1080 : layers.Values.Max(layer => layer.Height));
        var color = Vector(Get(settings, "clearcolor"));
        string? fontFile = clock is null ? null : ExportFont(package, clockFont, destination);
        var html = new StringBuilder("""
            <!doctype html><html data-livedesk-scene="true"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src 'self' data:; style-src 'unsafe-inline'; script-src 'unsafe-inline'; media-src 'self'; font-src 'self';">
            <title>LiveDesk · Scene</title>
            <style>
            html,body{margin:0;width:100%;height:100%;overflow:hidden;background:#101820}
            svg{position:absolute;inset:0;width:100%;height:100%;display:block}
            #scene-fx{position:absolute;inset:0;width:100%;height:100%;pointer-events:none;z-index:1}
            #scene-clock{position:absolute;z-index:2;display:flex;align-items:center;justify-content:center;text-align:center;
              transform:translate(-50%,-50%);white-space:nowrap;color:#e6edf5;font-weight:300;letter-spacing:.015em;
              text-shadow:0 2px 18px #17212c88;background:#dce7f322;border:1px solid #e8f2ff35;border-radius:22px;
              box-shadow:0 12px 50px #06111b30;backdrop-filter:blur(18px) saturate(125%);-webkit-backdrop-filter:blur(18px) saturate(125%)}
            .foliage-sway{transform-box:fill-box;transform-origin:center;animation:foliage-sway 9s ease-in-out infinite alternate}
            @keyframes foliage-sway{from{transform:translateX(-.15%) skewY(-.05deg)}to{transform:translateX(.15%) skewY(.05deg)}}
            .depth-parallax{transition:transform .35s ease-out}
            audio{display:none}
            aside{position:fixed;z-index:5;top:.75rem;left:.75rem;right:.75rem;padding:.65rem;background:#111e;color:#fff;font:14px system-ui}
            </style>
            """);
        if (fontFile is not null)
            html.Append("<style>@font-face{font-family:SceneClock;src:url('").Append(fontFile).Append("')}#scene-clock{font-family:SceneClock,'Segoe UI',sans-serif}</style>");
        else html.Append("<style>#scene-clock{font-family:'Segoe UI',sans-serif}</style>");
        html.Append("</head><body>");
        if (unsupported.Count > 0)
        {
            html.Append("<aside>Частичная совместимость — не реализовано: ");
            html.Append(string.Join(" · ", unsupported.Select(System.Net.WebUtility.HtmlEncode)));
            html.Append("</aside>");
        }
        html.Append(CultureInfo.InvariantCulture,
            $"<svg id='scene-root' xmlns='http://www.w3.org/2000/svg' viewBox='0 0 {viewWidth} {viewHeight}' preserveAspectRatio='xMidYMid slice' style='background:rgb({Channel(color.X)},{Channel(color.Y)},{Channel(color.Z)})'>");
        foreach (var pair in layers.Where(pair => pair.Value.OpacityMask is not null))
        {
            var masked = pair.Value;
            string maskId = "opacity-mask-" + pair.Key.ToString(CultureInfo.InvariantCulture);
            double maskX = masked.Fullscreen ? 0 : -masked.Width / 2;
            double maskY = masked.Fullscreen ? 0 : -masked.Height / 2;
            double maskWidth = masked.Fullscreen ? viewWidth : masked.Width;
            double maskHeight = masked.Fullscreen ? viewHeight : masked.Height;
            html.Append(CultureInfo.InvariantCulture,
                $"<defs><mask id='{maskId}' maskUnits='userSpaceOnUse' mask-type='luminance' x='{maskX}' y='{maskY}' width='{maskWidth}' height='{maskHeight}'><image href='{masked.OpacityMask}' x='{maskX}' y='{maskY}' width='{maskWidth}' height='{maskHeight}' preserveAspectRatio='none'/></mask></defs>");
        }
        for (int index = 0; index < order; index++)
        {
            if (!layers.TryGetValue(index, out var layer)) continue;
            double x = double.IsNaN(layer.X) ? viewWidth / 2 : layer.X;
            double y = double.IsNaN(layer.Y) ? viewHeight / 2 : viewHeight - layer.Y;
            string cssClass = (layer.FoliageSway ? "foliage-sway " : "") + (layer.DepthParallax ? "depth-parallax" : "");
            if (layer.Fullscreen)
            {
                html.Append(CultureInfo.InvariantCulture,
                    $"<image class='{cssClass}' href='{layer.Asset.Name}' width='{viewWidth}' height='{viewHeight}' opacity='{layer.Alpha}' {(layer.OpacityMask is null ? "" : $"mask='url(#opacity-mask-{index})'")} preserveAspectRatio='none'/>");
                continue;
            }
            html.Append(CultureInfo.InvariantCulture,
                $"<g transform='translate({x} {y}) rotate({-layer.Angle}) scale({layer.ScaleX} {layer.ScaleY})' opacity='{layer.Alpha}'>");
            html.Append(CultureInfo.InvariantCulture,
                $"<image class='{cssClass}' href='{layer.Asset.Name}' x='{-layer.Width / 2}' y='{-layer.Height / 2}' width='{layer.Width}' height='{layer.Height}' {(layer.OpacityMask is null ? "" : $"mask='url(#opacity-mask-{index})'")} preserveAspectRatio='none'/></g>");
        }
        html.Append("</svg><canvas id='scene-fx'></canvas>");
        if (clock is { } time)
        {
            double clockX = double.IsFinite(time.X) ? time.X : viewWidth / 2;
            double clockY = viewHeight - (double.IsFinite(time.Y) ? time.Y : viewHeight / 2);
            html.Append(CultureInfo.InvariantCulture,
                $"<div id='scene-clock' data-format24='{time.Use24Hour.ToString().ToLowerInvariant()}' data-seconds='{time.ShowSeconds.ToString().ToLowerInvariant()}' data-delimiter='{System.Net.WebUtility.HtmlEncode(time.Delimiter)}' style='left:{clockX / viewWidth * 100:F4}%;top:{clockY / viewHeight * 100:F4}%;width:{Math.Clamp(time.Width * time.ScaleX / viewWidth * 100, 16, 30):F4}%;height:auto;min-height:1.5em;max-width:640px;padding:.3em .6em;opacity:{time.Alpha:F3};font-size:{time.FontSize / viewWidth * 100:F4}vw;color:{SafeColor(time.Color, "#e6edf5")}'></div>");
        }
        foreach (string audio in audioFiles)
            html.Append("<audio class='scene-audio' src='").Append(audio).Append("' autoplay loop></audio>");
        html.Append("<script>const sceneConfig=").Append(JsonSerializer.Serialize(new { width = viewWidth, height = viewHeight, particles, birdTexture, cameraParallax = Bool(Get(settings, "cameraparallax")) }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })).Append(";</script>");

        html.Append("""
            <script>
            (() => {
              const nodes = [...document.querySelectorAll('#scene-root image')];
              const checks = nodes.map(node => new Promise(resolve => {
                const probe = new Image();
                probe.onload = () => resolve(true);
                probe.onerror = () => resolve(false);
                probe.src = node.getAttribute('href') || '';
                if (probe.complete) resolve(probe.naturalWidth > 0);
              }));
              Promise.all(checks).then(results => {
                const failed = nodes.filter((node, index) => !results[index])
                  .map(node => node.getAttribute('href') || '(пустой путь)');
                document.documentElement.dataset.livedeskSceneImageCount = String(nodes.length);
                document.documentElement.dataset.livedeskSceneMissing = JSON.stringify(failed);
                document.documentElement.dataset.livedeskSceneReady =
                  nodes.length > 0 && failed.length === 0 ? 'true' : 'false';
              });
            })();
            </script>
            """);
        html.Append(RuntimeScript);
        html.Append("</body></html>");
        string outputPath = Path.Combine(destination, "index.html");
        File.WriteAllText(outputPath, html.ToString(), new UTF8Encoding(false));
        var packed = package as ScenePackage;
        return new(outputPath, unsupported.ToArray(), packed?.Version, packed?.ResourceCount);
    }

    private const string RuntimeScript = """
        <script>
        (() => {
          const canvas=document.getElementById('scene-fx'),ctx=canvas.getContext('2d',{alpha:true});
          const width=sceneConfig.width,height=sceneConfig.height;
          let scaleX=1,scaleY=1,last=0,lightningAt=performance.now()+9000,flash=0,birdAt=performance.now()+12000,bird=null;
          const systems=sceneConfig.particles.map(config=>({config,items:[],timer:0}));
          const birdSheet=new Image();if(sceneConfig.birdTexture)birdSheet.src=sceneConfig.birdTexture;
          const rand=(a,b)=>a+Math.random()*(b-a),clamp=(v,a,b)=>Math.max(a,Math.min(b,v));
          function resize(){const dpr=Math.min(devicePixelRatio||1,1.25,2560/Math.max(1,canvas.clientWidth),1440/Math.max(1,canvas.clientHeight));canvas.width=Math.round(canvas.clientWidth*dpr);canvas.height=Math.round(canvas.clientHeight*dpr);scaleX=canvas.width/width;scaleY=canvas.height/height;}
          new ResizeObserver(resize).observe(canvas);resize();
          function spawn(system){
            const c=system.config,kind=c.kind;
            if(kind==='rain')return {x:rand(0,width),y:rand(-height,height),vx:rand(30,120),vy:rand(900,1500),len:rand(28,85),life:2};
            if(kind==='leaves')return {x:clamp(c.x+rand(-450,450),-80,width+80),y:clamp(height-c.y+rand(-420,420),-height,height),vx:rand(-45,45),vy:rand(20,65),r:rand(10,26),rot:rand(0,6.28),spin:rand(-1.5,1.5),life:rand(8,15)};
            if(kind==='fog')return {x:rand(-width,width),y:rand(height*.55,height*.92),vx:rand(8,22),vy:0,r:rand(180,420),life:100};
            if(kind==='splash')return {x:clamp(c.x+rand(-130,130),0,width),y:height-rand(15,80),vx:0,vy:0,r:rand(4,18),life:rand(.35,.8),age:0};
            return null;
          }
          for(const s of systems){const k=s.config.kind;const amount=k==='rain'?Math.round(100*s.config.count):k==='leaves'?Math.round(14*s.config.count):k==='fog'?7:k==='splash'?12:0;for(let i=0;i<clamp(amount,0,240);i++){const p=spawn(s);if(p){if(k==='rain')p.y=rand(0,height);s.items.push(p);}}}
          function drawLeaf(p,a,color){ctx.save();ctx.translate(p.x,p.y);ctx.rotate(p.rot);ctx.globalAlpha=a;ctx.fillStyle=color;ctx.beginPath();ctx.ellipse(0,0,p.r*.65,p.r*.27,0,0,Math.PI*2);ctx.fill();ctx.strokeStyle='#e2d4a0';ctx.lineWidth=1.3;ctx.beginPath();ctx.moveTo(-p.r*.5,0);ctx.lineTo(p.r*.5,0);ctx.stroke();ctx.restore();}
          function drawBird(x,y,now,alpha){ctx.save();ctx.globalAlpha=alpha;if(birdSheet.complete&&birdSheet.naturalWidth>0){const frame=Math.floor(now/85)%32,sw=birdSheet.naturalWidth/8,sh=birdSheet.naturalHeight/4;ctx.drawImage(birdSheet,(frame%8)*sw,Math.floor(frame/8)*sh,sw,sh,x-34,y-23,68,46);}else{ctx.translate(x,y);ctx.strokeStyle='#1b2830';ctx.lineWidth=4;ctx.lineCap='round';ctx.beginPath();ctx.moveTo(-18,0);ctx.quadraticCurveTo(-9,-12,0,-1);ctx.quadraticCurveTo(9,-12,18,0);ctx.stroke();}ctx.restore();}
          function drawLightning(){ctx.save();ctx.globalAlpha=flash*.5;ctx.fillStyle='#dceaff';ctx.fillRect(0,0,width,height);ctx.globalAlpha=flash;ctx.strokeStyle='#d9edff';ctx.lineWidth=7;ctx.shadowColor='#b8d9ff';ctx.shadowBlur=35;ctx.beginPath();let x=rand(width*.25,width*.8),y=0;ctx.moveTo(x,y);for(let i=0;i<8;i++){x+=rand(-90,90);y+=height/13;ctx.lineTo(x,y);}ctx.stroke();ctx.restore();}
          function frame(now){const dt=Math.min(.05,(now-last)/1000||0);last=now;ctx.setTransform(scaleX,0,0,scaleY,0,0);ctx.clearRect(0,0,width,height);
            for(const s of systems){const c=s.config,k=c.kind;s.timer+=dt;
              if(k==='rain'||k==='leaves'||k==='fog'||k==='splash'){
                const interval=k==='rain'?.025:k==='leaves'?.55:k==='fog'?0:0.15;
                if(interval>0&&s.timer>interval){s.timer=0;const p=spawn(s);if(p)s.items.push(p);}
                for(let i=s.items.length-1;i>=0;i--){const p=s.items[i];p.x+=p.vx*dt*c.speed;p.y+=p.vy*dt*c.speed;if(p.rot!==undefined)p.rot+=p.spin*dt;p.age=(p.age||0)+dt;p.life-=dt;
                  if(k==='rain'){ctx.globalAlpha=c.alpha*.55;ctx.strokeStyle='#dceaf2';ctx.lineWidth=1.5;ctx.beginPath();ctx.moveTo(p.x,p.y);ctx.lineTo(p.x-p.len*.08,p.y+p.len);ctx.stroke();if(p.y>height+100){p.y=-100;p.x=rand(0,width);}}
                  else if(k==='leaves'){drawLeaf(p,c.alpha,c.color);if(p.y>height+40){p.y=-30;p.x=rand(0,width);}}
                  else if(k==='fog'){const g=ctx.createRadialGradient(p.x,p.y,2,p.x,p.y,p.r);g.addColorStop(0,'rgba(210,220,225,'+(c.alpha*.13)+')');g.addColorStop(1,'rgba(210,220,225,0)');ctx.fillStyle=g;ctx.fillRect(p.x-p.r,p.y-p.r*.35,p.r*2,p.r*.7);if(p.x>width+p.r)p.x=-p.r;}
                  else if(k==='splash'){ctx.globalAlpha=c.alpha*(1-p.age/p.life);ctx.strokeStyle='#d8e7ef';ctx.lineWidth=2;ctx.beginPath();ctx.ellipse(p.x,p.y,p.r*(.4+p.age),p.r*.25*(.4+p.age),0,Math.PI,Math.PI*2);ctx.stroke();if(p.age>p.life){s.items.splice(i,1);}}
                }
              } else if(k==='shafts'){ctx.save();ctx.globalAlpha=c.alpha*.09;const g=ctx.createLinearGradient(width*.35,0,width*.65,height);g.addColorStop(0,'rgba(220,230,220,0)');g.addColorStop(.5,'rgba(220,230,220,.8)');g.addColorStop(1,'rgba(220,230,220,0)');ctx.fillStyle=g;ctx.fillRect(0,0,width,height);ctx.restore();}
              else if(k==='lightning'){if(now>lightningAt){flash=1;lightningAt=now+rand(12000,28000);}if(flash>0){drawLightning();flash=Math.max(0,flash-dt*3.2);}}
              else if(k==='bird'){if(!bird&&now>birdAt){bird={x:c.x,y:height-c.y+rand(-80,80),speed:rand(75,125)*c.speed};birdAt=now+rand(18000,36000);}if(bird){bird.x+=bird.speed*dt;drawBird(bird.x,bird.y,now,c.alpha);if(bird.x>width+60)bird=null;}}
            }
            ctx.globalAlpha=1;requestAnimationFrame(frame);
          }
          requestAnimationFrame(frame);
          const clock=document.getElementById('scene-clock');
          if(clock){function tick(){const d=new Date();let h=d.getHours();const use24=clock.dataset.format24==='true';const suffix='';if(!use24){h%=12;if(h===0)h=12;}let value=String(h).padStart(2,'0')+clock.dataset.delimiter+String(d.getMinutes()).padStart(2,'0');if(clock.dataset.seconds==='true')value+=clock.dataset.delimiter+String(d.getSeconds()).padStart(2,'0');clock.textContent=value+suffix;};tick();setInterval(tick,500);}
          document.querySelectorAll('.scene-audio').forEach(audio=>{audio.volume=.18;audio.play().catch(()=>{});});
          const root=document.getElementById('scene-root');if(root&&sceneConfig.cameraParallax){addEventListener('pointermove',e=>{const x=(e.clientX/innerWidth-.5)*8,y=(e.clientY/innerHeight-.5)*8;root.style.transform='translate('+x+'px,'+y+'px) scale(1.004)';},{passive:true});}
        })();
        </script>
        """;

    private static string? GetParticleTexture(ISceneResources package, string path)
    {
        using var definition = package.ReadJson(path);
        string? materialName = GetString(definition.RootElement, "material");
        if (materialName is null) return null;
        using var material = package.ReadJson(materialName);
        JsonElement passes = Get(material.RootElement, "passes");
        if (passes.ValueKind != JsonValueKind.Array || passes.GetArrayLength() == 0) return null;
        JsonElement textures = Get(passes[0], "textures");
        return textures.ValueKind == JsonValueKind.Array && textures.GetArrayLength() > 0
            ? StringValue(textures[0]) : null;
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
            bool hasSpriteRenderer = renderer.ValueKind == JsonValueKind.Array &&
                renderer.EnumerateArray().Any(entry => GetString(entry, "name") is "sprite" or "spritetrail");
            if (emitter.ValueKind != JsonValueKind.Array || emitter.GetArrayLength() == 0 ||
                !hasSpriteRenderer && kind != "shafts")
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
            double[] channels = color.Split(' ').Select(value => Parse(value, 0)).ToArray();
            color = "#" + string.Concat(channels.Select(value =>
                ((int)Math.Clamp(value <= 1 ? value * 255 : value, 0, 255)).ToString("x2", CultureInfo.InvariantCulture)));
        }
        color = SafeColor(color, "#d9e7f2");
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

    private static string SafeColor(string? value, string fallback) =>
        value is { Length: 7 } && value[0] == '#' && value.AsSpan(1).ToString().All(Uri.IsHexDigit) ? value : fallback;

    private static bool HasDynamicSettings(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Any(property =>
            property.Name.Equals("script", StringComparison.OrdinalIgnoreCase) ||
            property.Value.ValueKind == JsonValueKind.Object &&
            (property.Value.TryGetProperty("script", out _) ||
             property.Value.TryGetProperty("user", out _) &&
             !(property.Name.Equals("visible", StringComparison.OrdinalIgnoreCase) && property.Value.TryGetProperty("value", out _))));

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

    private static Asset ExportNamedTexture(ISceneResources package, string resource, string destination,
        string name, ref long remaining)
    {
        byte[] bytes = package.Read(resource, AssetLimit);
        string output = Path.Combine(destination, name);
        if (Path.GetExtension(resource).Equals(".tex", StringComparison.OrdinalIgnoreCase))
        {
            var texture = SceneTexture.Convert(bytes, output, ref remaining);
            return new(name + texture.Extension, texture.Width, texture.Height);
        }
        string extension = SceneTexture.ImageExtension(bytes) ?? throw new InvalidDataException("Unknown scene image.");
        if (bytes.Length > remaining) throw new InvalidDataException("Scene images exceed the size limit.");
        remaining -= bytes.Length;
        File.WriteAllBytes(output + extension, bytes);
        return new(name + extension, 1920, 1080);
    }

    private static string ExportBirdTexture(ISceneResources package, string resource, string destination, ref long remaining)
    {
        byte[] bytes = package.Read(resource, AssetLimit);
        string output = Path.Combine(destination, "scene-birds");
        if (Path.GetExtension(resource).Equals(".tex", StringComparison.OrdinalIgnoreCase))
        {
            var texture = SceneTexture.Convert(bytes, output, ref remaining);
            return "scene-birds" + texture.Extension;
        }
        string extension = SceneTexture.ImageExtension(bytes) ?? throw new InvalidDataException("Unknown bird sprite sheet image.");
        if (bytes.Length > remaining) throw new InvalidDataException("Bird sprite sheet exceeds the size limit.");
        remaining -= bytes.Length;
        File.WriteAllBytes(output + extension, bytes);
        return "scene-birds" + extension;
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
    private static double Dimension(double value, double fallback) => double.IsFinite(value) && value > 0 ? Math.Min(value, 16384) : double.IsFinite(fallback) && fallback > 0 ? Math.Clamp(fallback, 1, 16384) : 1920;
    private static int Channel(double value) => (int)Math.Round(Math.Clamp(value, 0, 1) * 255);
}
