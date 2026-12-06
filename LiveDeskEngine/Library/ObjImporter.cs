using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace LiveDeskEngine.Library;

internal static class ObjImporter
{
    private const int FileLimit = 64 * 1024 * 1024;
    private const int MaterialLimit = 4 * 1024 * 1024;
    private const long TotalMaterialReadLimit = 64L * 1024 * 1024;
    private const int MaterialLibraryLimit = 1024;
    private const int TextureLimit = 4 * 1024 * 1024;
    private const long TotalTextureLimit = 32L * 1024 * 1024;
    private const int TriangleLimit = 500_000;
    private const int GroupLimit = 4096;
    private const long TriangulationWorkLimit = 10_000_000;
    private readonly record struct Corner(int Position, int TexCoord, int Normal);
    private sealed record Material(Vector3 Color, string? TextureData);
    private sealed record MeshGroup(int Start, int Count, string? TextureData);

    public static string Convert(string input, string destination)
    {
        var info = new FileInfo(input);
        if (!info.Exists || info.Length is < 1 or > FileLimit)
            throw new InvalidDataException("OBJ-файл пуст или превышает 64 МиБ.");

        var positions = new List<Vector3>();
        var texCoords = new List<Vector2>();
        var normals = new List<Vector3>();
        var materials = LoadMaterials(input);
        var vertices = new List<float>();
        var groups = new List<MeshGroup>();
        Vector3 currentColor = new(.30f, .58f, .91f);
        string? currentTexture = null;
        int groupStart = 0;
        int triangles = 0;
        long triangulationWork = 0;
        using (var reader = new StreamReader(input, new UTF8Encoding(false, true), true))
        {
            string? line;
            int lineNumber = 0;
            while ((line = reader.ReadLine()) is not null)
            {
                lineNumber++;
                if (line.Length > 1_000_000) throw new InvalidDataException($"Слишком длинная строка OBJ: {lineNumber}.");
                string trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed[0] == '#') continue;
                string[] fields = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                try
                {
                    if (fields[0] == "v" && fields.Length >= 4)
                    {
                        positions.Add(new(Parse(fields[1]), Parse(fields[2]), Parse(fields[3])));
                        if (positions.Count > 1_000_000) throw new InvalidDataException("В OBJ слишком много вершин.");
                    }
                    else if (fields[0] == "vt" && fields.Length >= 3)
                    {
                        texCoords.Add(new(Parse(fields[1]), Parse(fields[2])));
                        if (texCoords.Count > 2_000_000) throw new InvalidDataException("В OBJ слишком много UV-координат.");
                    }
                    else if (fields[0] == "vn" && fields.Length >= 4)
                    {
                        Vector3 n = new(Parse(fields[1]), Parse(fields[2]), Parse(fields[3]));
                        normals.Add(n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitZ);
                        if (normals.Count > 1_000_000) throw new InvalidDataException("В OBJ слишком много нормалей.");
                    }
                    else if (fields[0] == "usemtl" && fields.Length >= 2)
                    {
                        if (vertices.Count > groupStart)
                        {
                            groups.Add(new(groupStart / 11, vertices.Count / 11 - groupStart / 11, currentTexture));
                            if (groups.Count > GroupLimit)
                                throw new InvalidDataException("В OBJ слишком много групп материалов для предпросмотра.");
                        }
                        groupStart = vertices.Count;
                        string materialName = string.Join(" ", fields.Skip(1));
                        if (materials.TryGetValue(materialName, out Material? material))
                        {
                            currentColor = material.Color;
                            currentTexture = material.TextureData;
                        }
                        else
                        {
                            currentColor = new(.30f, .58f, .91f);
                            currentTexture = null;
                        }
                    }
                    else if (fields[0] == "f" && fields.Length >= 4)
                    {
                        var face = new Corner[fields.Length - 1];
                        for (int i = 1; i < fields.Length; i++)
                            face[i - 1] = ParseCorner(fields[i], positions.Count, texCoords.Count, normals.Count);
                        foreach (var triangle in TriangulateFace(face, positions, ref triangulationWork))
                        {
                            if (++triangles > TriangleLimit) throw new InvalidDataException("В OBJ слишком много полигонов.");
                            AddTriangle(face[triangle.A], face[triangle.B], face[triangle.C],
                                positions, texCoords, normals, currentColor, vertices);
                        }
                    }
                }
                catch (FormatException error)
                {
                    throw new InvalidDataException($"Некорректное число в OBJ, строка {lineNumber}.", error);
                }
            }
        }

        if (positions.Count == 0 || triangles == 0)
            throw new InvalidDataException("В OBJ не найдена геометрия с гранями.");
        if (vertices.Count > groupStart)
            groups.Add(new(groupStart / 11, vertices.Count / 11 - groupStart / 11, currentTexture));
        if (groups.Count > GroupLimit)
            throw new InvalidDataException("В OBJ слишком много групп материалов для предпросмотра.");
        // Each numeric vertex value needs at least one character and a separator.
        // Texture data is ASCII, so these lower bounds cannot reject a preview
        // that would fit the final UTF-8 size limit.
        long minimumSize = (long)vertices.Count * 2 - 1 + groups.Sum(group => (long)(group.TextureData?.Length ?? 0));
        if (minimumSize > 7 * 1024 * 1024)
            throw new InvalidDataException("Предпросмотр OBJ превышает 7 МиБ. Уменьшите модель или размер текстуры.");
        Normalize(vertices);
        string html = Html
            .Replace("__MESH_DATA__", JsonSerializer.Serialize(vertices), StringComparison.Ordinal)
            .Replace("__GROUP_DATA__", JsonSerializer.Serialize(groups), StringComparison.Ordinal);
        if (Encoding.UTF8.GetByteCount(html) > 7 * 1024 * 1024)
            throw new InvalidDataException("Предпросмотр OBJ превышает 7 МиБ. Уменьшите модель или размер текстуры.");
        Directory.CreateDirectory(destination);
        string output = Path.Combine(destination, "index.html");
        File.WriteAllText(output, html, new UTF8Encoding(false));
        return output;
    }

    private static Dictionary<string, Material> LoadMaterials(string input)
    {
        var materials = new Dictionary<string, Material>(StringComparer.Ordinal);
        var textures = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        long textureBytes = 0;
        long materialBytes = 0;
        int materialReads = 0;
        string directory = Path.GetDirectoryName(Path.GetFullPath(input))!;
        int lineNumber = 0;
        foreach (string line in File.ReadLines(input))
        {
            lineNumber++;
            if (line.Length > 1_000_000) throw new InvalidDataException($"Слишком длинная строка OBJ: {lineNumber}.");
            string trimmed = line.Trim();
            if (!trimmed.StartsWith("mtllib ", StringComparison.Ordinal)) continue;
            string[] libraries = trimmed[7..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            foreach (string library in libraries)
            {
                string name = library.Trim('"');
                if (name.Length == 0 || name != Path.GetFileName(name))
                    throw new InvalidDataException("MTL должен находиться рядом с OBJ-файлом.");
                string path = Path.Combine(directory, name);
                if (++materialReads > MaterialLibraryLimit)
                    throw new InvalidDataException("Превышено допустимое число библиотек MTL для модели OBJ.");
                if (!File.Exists(path)) continue;
                RejectReparsePoint(path, "MTL");
                long materialSize = new FileInfo(path).Length;
                if (materialSize > MaterialLimit)
                    throw new InvalidDataException("MTL превышает 4 МиБ.");
                materialBytes += materialSize;
                if (materialBytes > TotalMaterialReadLimit)
                    throw new InvalidDataException("Превышен лимит чтения файлов MTL для модели OBJ.");

                string? current = null;
                Vector3 color = new(.30f, .58f, .91f);
                string? currentTexture = null;
                foreach (string materialLine in File.ReadLines(path))
                {
                    if (materialLine.Length > 16_384) continue;
                    string value = materialLine.Trim();
                    if (value.Length == 0 || value[0] == '#') continue;
                    string[] fields = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (fields.Length >= 2 && fields[0] == "newmtl")
                    {
                        if (current is not null) materials[current] = new(color, currentTexture);
                        current = string.Join(" ", fields.Skip(1));
                        color = new(.30f, .58f, .91f);
                        currentTexture = null;
                    }
                    else if (fields.Length >= 4 && fields[0] == "Kd" && current is not null)
                    {
                        try
                        {
                            color = new(Math.Clamp(Parse(fields[1]), 0, 1),
                                Math.Clamp(Parse(fields[2]), 0, 1), Math.Clamp(Parse(fields[3]), 0, 1));
                        }
                        catch (FormatException) { }
                    }
                    else if (value.StartsWith("map_Kd ", StringComparison.Ordinal) && current is not null)
                    {
                        string mapName = ParseMapPath(value[7..].Trim());
                        string mapPath = ResolveSafeTexture(directory, mapName);
                        if (!textures.TryGetValue(mapPath, out currentTexture))
                        {
                            textureBytes += new FileInfo(mapPath).Length;
                            if (textureBytes > TotalTextureLimit)
                                throw new InvalidDataException("Суммарный размер текстур OBJ превышает 32 МиБ.");
                            currentTexture = ReadTextureDataUri(mapPath);
                            textures.Add(mapPath, currentTexture);
                        }
                    }
                }
                if (current is not null) materials[current] = new(color, currentTexture);
            }
        }
        return materials;
    }

    private static string ParseMapPath(string value)
    {
        if (value.Length == 0) throw new InvalidDataException("В MTL не указан файл map_Kd.");
        string[] options = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int i = 0;
        while (i < options.Length && options[i].StartsWith("-", StringComparison.Ordinal))
        {
            string option = options[i++];
            int arguments = option switch
            {
                "-blendu" or "-blendv" or "-boost" or "-bm" or "-cc" or "-clamp" or
                "-texres" or "-imfchan" or "-type" => 1,
                "-mm" => 2,
                "-o" or "-s" or "-t" => 3,
                _ => throw new InvalidDataException("Неизвестный параметр map_Kd: " + option)
            };
            for (int a = 0; a < arguments && i < options.Length; a++)
            {
                if (a < 3 && float.TryParse(options[i], NumberStyles.Float, CultureInfo.InvariantCulture, out _)) i++;
                else if (arguments == 1) i++;
                else break;
            }
        }
        if (i >= options.Length) throw new InvalidDataException("В MTL не указан файл map_Kd.");
        return string.Join(" ", options.Skip(i)).Trim().Trim('"');
    }

    private static string ResolveSafeTexture(string directory, string name)
    {
        if (Path.IsPathRooted(name) || name != Path.GetFileName(name) ||
            name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("Карта map_Kd должна быть обычным файлом рядом с OBJ.");
        string path = Path.Combine(directory, name);
        if (!File.Exists(path)) throw new InvalidDataException("Не найдена текстура MTL: " + name);
        RejectReparsePoint(path, "Текстура");
        if (new FileInfo(path).Length is < 1 or > TextureLimit)
            throw new InvalidDataException("Текстура MTL пуста или превышает 4 МиБ.");
        return path;
    }

    private static void RejectReparsePoint(string path, string kind)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"{kind}: ссылки на внешние ресурсы запрещены.");
    }

    private static string ReadTextureDataUri(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        string mime;
        if (bytes.Length >= 8 && bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            mime = "image/png";
        else if (bytes.Length >= 3 && bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[2] == 0xff)
            mime = "image/jpeg";
        else if (bytes.Length >= 12 && Encoding.ASCII.GetString(bytes, 0, 4) == "RIFF" &&
            Encoding.ASCII.GetString(bytes, 8, 4) == "WEBP")
            mime = "image/webp";
        else throw new InvalidDataException("map_Kd поддерживает только PNG, JPEG и WebP.");
        return "data:" + mime + ";base64," + System.Convert.ToBase64String(bytes);
    }

    private static float Parse(string value)
    {
        if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float result) ||
            !float.IsFinite(result) || Math.Abs(result) > 1_000_000) throw new FormatException();
        return result;
    }

    private static Corner ParseCorner(string value, int positionCount, int texCoordCount, int normalCount)
    {
        string[] parts = value.Split('/');
        if (parts.Length > 3 || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int position) || position == 0)
            throw new InvalidDataException("Некорректная ссылка на вершину OBJ.");
        int p = Resolve(position, positionCount);
        int t = -1, n = -1;
        if (parts.Length >= 2 && parts[1].Length > 0)
        {
            if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int texCoord) || texCoord == 0)
                throw new InvalidDataException("Некорректная ссылка на UV-координату OBJ.");
            t = Resolve(texCoord, texCoordCount);
        }
        if (parts.Length == 3 && parts[2].Length > 0)
        {
            if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int normal) || normal == 0)
                throw new InvalidDataException("Некорректная ссылка на нормаль OBJ.");
            n = Resolve(normal, normalCount);
        }
        return new(p, t, n);
    }

    private static int Resolve(int index, int count)
    {
        int result = index > 0 ? index - 1 : count + index;
        if (result < 0 || result >= count) throw new InvalidDataException("OBJ ссылается на отсутствующую вершину, UV или нормаль.");
        return result;
    }

    private static List<(int A, int B, int C)> TriangulateFace(Corner[] face, List<Vector3> positions, ref long work)
    {
        if (face.Length == 3) return new() { (0, 1, 2) };

        // Project the polygon onto the plane where its Newell normal has the largest component.
        Vector3 normal = Vector3.Zero;
        for (int i = 0; i < face.Length; i++)
        {
            Vector3 a = positions[face[i].Position], b = positions[face[(i + 1) % face.Length].Position];
            normal.X += (a.Y - b.Y) * (a.Z + b.Z);
            normal.Y += (a.Z - b.Z) * (a.X + b.X);
            normal.Z += (a.X - b.X) * (a.Y + b.Y);
        }
        Vector3 absolute = Vector3.Abs(normal);
        int drop = absolute.X >= absolute.Y && absolute.X >= absolute.Z ? 0 :
            absolute.Y >= absolute.Z ? 1 : 2;
        if (absolute.LengthSquared() < 1e-16f)
            throw new InvalidDataException("В OBJ найдена вырожденная грань.");

        Vector2 Project(Vector3 p) => drop switch
        {
            0 => new(p.Y, p.Z),
            1 => new(p.X, p.Z),
            _ => new(p.X, p.Y)
        };

        var points = face.Select(c => Project(positions[c.Position])).ToArray();
        float area = 0;
        for (int i = 0; i < points.Length; i++)
        {
            Vector2 a = points[i], b = points[(i + 1) % points.Length];
            area += a.X * b.Y - b.X * a.Y;
        }
        if (Math.Abs(area) < 1e-8f)
            throw new InvalidDataException("В OBJ найдена вырожденная грань.");
        float orientation = Math.Sign(area);
        float Cross(Vector2 a, Vector2 b, Vector2 c) =>
            (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        bool Inside(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            const float epsilon = 1e-7f;
            return Cross(a, b, p) * orientation >= -epsilon &&
                Cross(b, c, p) * orientation >= -epsilon &&
                Cross(c, a, p) * orientation >= -epsilon;
        }

        var remaining = Enumerable.Range(0, face.Length).ToList();
        var result = new List<(int A, int B, int C)>(face.Length - 2);
        while (remaining.Count > 3)
        {
            bool clipped = false;
            for (int i = 0; i < remaining.Count; i++)
            {
                if (++work > TriangulationWorkLimit)
                    throw new InvalidDataException("Превышен лимит вычислений при триангуляции OBJ.");
                int previous = remaining[(i + remaining.Count - 1) % remaining.Count];
                int current = remaining[i];
                int next = remaining[(i + 1) % remaining.Count];
                if (Cross(points[previous], points[current], points[next]) * orientation <= 1e-8f)
                    continue;

                bool containsVertex = false;
                foreach (int candidate in remaining)
                {
                    if (++work > TriangulationWorkLimit)
                        throw new InvalidDataException("Превышен лимит вычислений при триангуляции OBJ.");
                    if (candidate == previous || candidate == current || candidate == next) continue;
                    if (Inside(points[candidate], points[previous], points[current], points[next]))
                    {
                        containsVertex = true;
                        break;
                    }
                }
                if (containsVertex) continue;
                result.Add((previous, current, next));
                remaining.RemoveAt(i);
                clipped = true;
                break;
            }
            if (!clipped)
                throw new InvalidDataException("Не удалось триангулировать грань OBJ: проверьте самопересечения и дублирующиеся вершины.");
        }
        result.Add((remaining[0], remaining[1], remaining[2]));
        return result;
    }

    private static void AddTriangle(Corner a, Corner b, Corner c, List<Vector3> positions,
        List<Vector2> texCoords, List<Vector3> normals, Vector3 color, List<float> output)
    {
        Vector3 p0 = positions[a.Position], p1 = positions[b.Position], p2 = positions[c.Position];
        Vector3 faceNormal = Vector3.Cross(p1 - p0, p2 - p0);
        faceNormal = faceNormal.LengthSquared() > 1e-12f ? Vector3.Normalize(faceNormal) : Vector3.UnitZ;
        Add(a, p0); Add(b, p1); Add(c, p2);
        void Add(Corner corner, Vector3 position)
        {
            Vector3 n = corner.Normal >= 0 ? normals[corner.Normal] : faceNormal;
            Vector2 uv = corner.TexCoord >= 0 ? texCoords[corner.TexCoord] : Vector2.Zero;
            output.Add(position.X); output.Add(position.Y); output.Add(position.Z);
            output.Add(n.X); output.Add(n.Y); output.Add(n.Z);
            output.Add(color.X); output.Add(color.Y); output.Add(color.Z);
            output.Add(uv.X); output.Add(uv.Y);
        }
    }

    private static void Normalize(List<float> vertices)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i = 0; i < vertices.Count; i += 11)
        {
            var p = new Vector3(vertices[i], vertices[i + 1], vertices[i + 2]);
            min = Vector3.Min(min, p); max = Vector3.Max(max, p);
        }
        Vector3 center = (min + max) * .5f;
        float extent = Math.Max(Math.Max(max.X - min.X, max.Y - min.Y), max.Z - min.Z);
        float scale = extent > 1e-6f ? 2f / extent : 1f;
        for (int i = 0; i < vertices.Count; i += 11)
        {
            vertices[i] = (vertices[i] - center.X) * scale;
            vertices[i + 1] = (vertices[i + 1] - center.Y) * scale;
            vertices[i + 2] = (vertices[i + 2] - center.Z) * scale;
        }
    }

    private const string Html = """
        <!doctype html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <title>LiveDesk · 3D model</title><style>
        html,body{margin:0;width:100%;height:100%;overflow:hidden;background:#090d18}
        canvas{display:block;width:100%;height:100%;touch-action:none}
        #hint{position:fixed;left:14px;bottom:12px;padding:8px 11px;border:1px solid #ffffff20;border-radius:9px;
        background:#101827cc;color:#cbd5e1;font:12px system-ui;pointer-events:none}
        #error{position:fixed;inset:0;display:grid;place-items:center;color:#fecaca;font:14px system-ui}
        </style></head><body><canvas id="view"></canvas><div id="hint">3D · WebGL 2 · перетаскивание — вращение · колесо — масштаб</div>
        <script>
        (() => {
          const mesh=__MESH_DATA__,groups=__GROUP_DATA__,canvas=document.getElementById('view'),gl=canvas.getContext('webgl2',{alpha:false,antialias:true});
          if(!gl){document.body.insertAdjacentHTML('beforeend','<div id="error">WebGL 2 недоступен на этом устройстве.</div>');return;}
          const vertex='#version 300 es\nin vec3 aPosition;in vec3 aNormal;in vec3 aColor;in vec2 aUv;uniform mat4 uProjection;uniform float uYaw;uniform float uPitch;uniform float uDistance;out vec3 vNormal;out vec3 vColor;out vec2 vUv;\nvoid main(){float cy=cos(uYaw),sy=sin(uYaw),cx=cos(uPitch),sx=sin(uPitch);vec3 p=vec3(cy*aPosition.x+sy*aPosition.z,aPosition.y,-sy*aPosition.x+cy*aPosition.z);p=vec3(p.x,cx*p.y-sx*p.z,sx*p.y+cx*p.z);vec3 n=vec3(cy*aNormal.x+sy*aNormal.z,aNormal.y,-sy*aNormal.x+cy*aNormal.z);vNormal=vec3(n.x,cx*n.y-sx*n.z,sx*n.y+cx*n.z);vColor=aColor;vUv=aUv;gl_Position=uProjection*vec4(p.x,p.y,p.z-uDistance,1.0);}';
          const fragment='#version 300 es\nprecision highp float;in vec3 vNormal;in vec3 vColor;in vec2 vUv;uniform sampler2D uTexture;uniform bool uUseTexture;out vec4 outColor;void main(){vec3 normal=normalize(vNormal)*(gl_FrontFacing?1.0:-1.0);float l=.24+.76*max(dot(normal,normalize(vec3(-.45,.8,.55))),0.0);vec4 texel=uUseTexture?texture(uTexture,vec2(vUv.x,1.0-vUv.y)):vec4(1.0);outColor=vec4(texel.rgb*vColor*l,texel.a);}';
          function makeShader(type,source){const s=gl.createShader(type);gl.shaderSource(s,source);gl.compileShader(s);if(!gl.getShaderParameter(s,gl.COMPILE_STATUS))throw Error(gl.getShaderInfoLog(s));return s;}
          try{
            const program=gl.createProgram();gl.attachShader(program,makeShader(gl.VERTEX_SHADER,vertex));gl.attachShader(program,makeShader(gl.FRAGMENT_SHADER,fragment));gl.linkProgram(program);
            if(!gl.getProgramParameter(program,gl.LINK_STATUS))throw Error(gl.getProgramInfoLog(program));gl.useProgram(program);
            const buffer=gl.createBuffer();gl.bindBuffer(gl.ARRAY_BUFFER,buffer);gl.bufferData(gl.ARRAY_BUFFER,new Float32Array(mesh),gl.STATIC_DRAW);
            const stride=44,p=gl.getAttribLocation(program,'aPosition'),n=gl.getAttribLocation(program,'aNormal'),c=gl.getAttribLocation(program,'aColor'),uv=gl.getAttribLocation(program,'aUv');
            gl.enableVertexAttribArray(p);gl.vertexAttribPointer(p,3,gl.FLOAT,false,stride,0);gl.enableVertexAttribArray(n);gl.vertexAttribPointer(n,3,gl.FLOAT,false,stride,12);gl.enableVertexAttribArray(c);gl.vertexAttribPointer(c,3,gl.FLOAT,false,stride,24);gl.enableVertexAttribArray(uv);gl.vertexAttribPointer(uv,2,gl.FLOAT,false,stride,36);
            const textures=new Map();
            function getTexture(data){
              const key=data||null;if(textures.has(key))return textures.get(key);
              const texture=gl.createTexture();gl.bindTexture(gl.TEXTURE_2D,texture);gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_WRAP_S,gl.REPEAT);gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_WRAP_T,gl.REPEAT);gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_MIN_FILTER,gl.LINEAR_MIPMAP_LINEAR);gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_MAG_FILTER,gl.LINEAR);gl.texImage2D(gl.TEXTURE_2D,0,gl.RGBA,1,1,0,gl.RGBA,gl.UNSIGNED_BYTE,new Uint8Array([255,255,255,255]));
              const state={texture,useTexture:false};textures.set(key,state);
              if(data){const image=new Image();image.onload=()=>{gl.bindTexture(gl.TEXTURE_2D,texture);gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL,true);gl.texImage2D(gl.TEXTURE_2D,0,gl.RGBA,gl.RGBA,gl.UNSIGNED_BYTE,image);gl.generateMipmap(gl.TEXTURE_2D);state.useTexture=true;};image.onerror=()=>{document.getElementById('hint').textContent='Не удалось декодировать одну из текстур MTL';};image.src=data;}return state;
            }
            const resources=groups.map(group=>({start:group.Start,count:group.Count,textureState:getTexture(group.TextureData)}));
            const projection=gl.getUniformLocation(program,'uProjection'),yawLoc=gl.getUniformLocation(program,'uYaw'),pitchLoc=gl.getUniformLocation(program,'uPitch'),distanceLoc=gl.getUniformLocation(program,'uDistance');
            gl.uniform1i(gl.getUniformLocation(program,'uTexture'),0);
            let yaw=.55,pitch=.28,distance=3.2,drag=false,lastX=0,lastY=0,last=performance.now(),nextFrame=0,frameLimit=null;
            canvas.addEventListener('pointerdown',e=>{drag=true;lastX=e.clientX;lastY=e.clientY;canvas.setPointerCapture(e.pointerId);});
            canvas.addEventListener('pointerup',()=>drag=false);canvas.addEventListener('pointercancel',()=>drag=false);
            canvas.addEventListener('pointermove',e=>{if(!drag)return;yaw+=(e.clientX-lastX)*.008;pitch=Math.max(-1.45,Math.min(1.45,pitch+(e.clientY-lastY)*.008));lastX=e.clientX;lastY=e.clientY;});
            canvas.addEventListener('wheel',e=>{distance=Math.max(1.4,Math.min(9,distance+e.deltaY*.003));e.preventDefault();},{passive:false});
            function draw(now){const fps=window.liveDesk?.fps??0;if(fps!==frameLimit){frameLimit=fps;nextFrame=now;}
              if(fps>0){const interval=1000/fps;if(now+.01<nextFrame){requestAnimationFrame(draw);return;}if(now-nextFrame>interval)nextFrame=now;nextFrame+=interval;}
              const dt=Math.min(.1,(now-last)/1000);last=now;if(!drag)yaw+=dt*.18;
              const w=Math.max(1,Math.floor(canvas.clientWidth*Math.min(devicePixelRatio||1,2))),h=Math.max(1,Math.floor(canvas.clientHeight*Math.min(devicePixelRatio||1,2)));
              if(canvas.width!==w||canvas.height!==h){canvas.width=w;canvas.height=h;gl.viewport(0,0,w,h);}
              const f=1/Math.tan(Math.PI/8),aspect=w/h,near=.1,far=100;
              gl.uniformMatrix4fv(projection,false,new Float32Array([f/aspect,0,0,0,0,f,0,0,0,0,(far+near)/(near-far),-1,0,0,(2*far*near)/(near-far),0]));
              gl.uniform1f(yawLoc,yaw);gl.uniform1f(pitchLoc,pitch);gl.uniform1f(distanceLoc,distance);
              gl.clearColor(.035,.055,.095,1);gl.clear(gl.COLOR_BUFFER_BIT|gl.DEPTH_BUFFER_BIT);gl.enable(gl.DEPTH_TEST);gl.disable(gl.CULL_FACE);
              for(const group of resources){gl.activeTexture(gl.TEXTURE0);gl.bindTexture(gl.TEXTURE_2D,group.textureState.texture);gl.uniform1i(gl.getUniformLocation(program,'uUseTexture'),group.textureState.useTexture?1:0);gl.drawArrays(gl.TRIANGLES,group.start,group.count);}
              requestAnimationFrame(draw);
            }requestAnimationFrame(draw);
          }catch(error){document.body.insertAdjacentHTML('beforeend','<div id="error"></div>');document.getElementById('error').textContent='Ошибка 3D-предпросмотра: '+error.message;}
        })();
        </script></body></html>
        """;
}
