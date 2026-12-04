using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace LiveDeskEngine.Library;

internal static class ObjImporter
{
    private const int FileLimit = 64 * 1024 * 1024;
    private const int TriangleLimit = 500_000;
    private readonly record struct Corner(int Position, int Normal);

    public static string Convert(string input, string destination)
    {
        var info = new FileInfo(input);
        if (!info.Exists || info.Length is < 1 or > FileLimit)
            throw new InvalidDataException("OBJ-файл пуст или превышает 64 МиБ.");

        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var materials = LoadMaterials(input);
        var vertices = new List<float>();
        Vector3 currentColor = new(.30f, .58f, .91f);
        int triangles = 0;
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
                    else if (fields[0] == "vn" && fields.Length >= 4)
                    {
                        Vector3 n = new(Parse(fields[1]), Parse(fields[2]), Parse(fields[3]));
                        normals.Add(n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitZ);
                        if (normals.Count > 1_000_000) throw new InvalidDataException("В OBJ слишком много нормалей.");
                    }
                    else if (fields[0] == "usemtl" && fields.Length >= 2)
                    {
                        if (materials.TryGetValue(fields[1], out Vector3 materialColor)) currentColor = materialColor;
                    }
                    else if (fields[0] == "f" && fields.Length >= 4)
                    {
                        var face = new Corner[fields.Length - 1];
                        for (int i = 1; i < fields.Length; i++)
                            face[i - 1] = ParseCorner(fields[i], positions.Count, normals.Count);
                        for (int i = 1; i + 1 < face.Length; i++)
                        {
                            if (++triangles > TriangleLimit) throw new InvalidDataException("В OBJ слишком много полигонов.");
                            AddTriangle(face[0], face[i], face[i + 1], positions, normals, currentColor, vertices);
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
        Normalize(vertices);
        string html = Html.Replace("__MESH_DATA__", JsonSerializer.Serialize(vertices), StringComparison.Ordinal);
        Directory.CreateDirectory(destination);
        string output = Path.Combine(destination, "index.html");
        File.WriteAllText(output, html, new UTF8Encoding(false));
        return output;
    }

    private static Dictionary<string, Vector3> LoadMaterials(string input)
    {
        var materials = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        string? directory = Path.GetDirectoryName(Path.GetFullPath(input));
        if (directory is null) return materials;
        foreach (string line in File.ReadLines(input))
        {
            string trimmed = line.Trim();
            if (!trimmed.StartsWith("mtllib ", StringComparison.Ordinal)) continue;
            string name = trimmed[7..].Trim();
            if (name.Length == 0 || name != Path.GetFileName(name)) continue;
            string path = Path.Combine(directory, name);
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                new FileInfo(path).Length > 4 * 1024 * 1024) continue;
            string? current = null;
            foreach (string materialLine in File.ReadLines(path))
            {
                if (materialLine.Length > 16_384) continue;
                string[] fields = materialLine.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length >= 2 && fields[0] == "newmtl") current = fields[1];
                else if (fields.Length >= 4 && fields[0] == "Kd" && current is not null)
                {
                    try
                    {
                        materials[current] = new(Math.Clamp(Parse(fields[1]), 0, 1),
                            Math.Clamp(Parse(fields[2]), 0, 1), Math.Clamp(Parse(fields[3]), 0, 1));
                    }
                    catch (FormatException) { }
                }
            }
        }
        return materials;
    }

    private static float Parse(string value)
    {
        if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float result) ||
            !float.IsFinite(result) || Math.Abs(result) > 1_000_000) throw new FormatException();
        return result;
    }

    private static Corner ParseCorner(string value, int positionCount, int normalCount)
    {
        string[] parts = value.Split('/');
        if (parts.Length > 3 || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int position) || position == 0)
            throw new InvalidDataException("Некорректная ссылка на вершину OBJ.");
        int p = Resolve(position, positionCount);
        int n = -1;
        if (parts.Length == 3 && parts[2].Length > 0)
        {
            if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int normal) || normal == 0)
                throw new InvalidDataException("Некорректная ссылка на нормаль OBJ.");
            n = Resolve(normal, normalCount);
        }
        return new(p, n);
    }

    private static int Resolve(int index, int count)
    {
        int result = index > 0 ? index - 1 : count + index;
        if (result < 0 || result >= count) throw new InvalidDataException("OBJ ссылается на отсутствующую вершину или нормаль.");
        return result;
    }

    private static void AddTriangle(Corner a, Corner b, Corner c, List<Vector3> positions,
        List<Vector3> normals, Vector3 color, List<float> output)
    {
        Vector3 p0 = positions[a.Position], p1 = positions[b.Position], p2 = positions[c.Position];
        Vector3 faceNormal = Vector3.Cross(p1 - p0, p2 - p0);
        faceNormal = faceNormal.LengthSquared() > 1e-12f ? Vector3.Normalize(faceNormal) : Vector3.UnitZ;
        Add(a, p0); Add(b, p1); Add(c, p2);
        void Add(Corner corner, Vector3 position)
        {
            Vector3 n = corner.Normal >= 0 ? normals[corner.Normal] : faceNormal;
            output.Add(position.X); output.Add(position.Y); output.Add(position.Z);
            output.Add(n.X); output.Add(n.Y); output.Add(n.Z);
            output.Add(color.X); output.Add(color.Y); output.Add(color.Z);
        }
    }

    private static void Normalize(List<float> vertices)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i = 0; i < vertices.Count; i += 9)
        {
            var p = new Vector3(vertices[i], vertices[i + 1], vertices[i + 2]);
            min = Vector3.Min(min, p); max = Vector3.Max(max, p);
        }
        Vector3 center = (min + max) * .5f;
        float extent = Math.Max(Math.Max(max.X - min.X, max.Y - min.Y), max.Z - min.Z);
        float scale = extent > 1e-6f ? 2f / extent : 1f;
        for (int i = 0; i < vertices.Count; i += 9)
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
          const mesh=__MESH_DATA__,canvas=document.getElementById('view'),gl=canvas.getContext('webgl2',{alpha:false,antialias:true});
          if(!gl){document.body.insertAdjacentHTML('beforeend','<div id="error">WebGL 2 недоступен на этом устройстве.</div>');return;}
          const vertex='#version 300 es\nin vec3 aPosition;in vec3 aNormal;in vec3 aColor;uniform mat4 uProjection;uniform float uYaw;uniform float uPitch;uniform float uDistance;out vec3 vNormal;out vec3 vColor;\nvoid main(){float cy=cos(uYaw),sy=sin(uYaw),cx=cos(uPitch),sx=sin(uPitch);vec3 p=vec3(cy*aPosition.x+sy*aPosition.z,aPosition.y,-sy*aPosition.x+cy*aPosition.z);p=vec3(p.x,cx*p.y-sx*p.z,sx*p.y+cx*p.z);vec3 n=vec3(cy*aNormal.x+sy*aNormal.z,aNormal.y,-sy*aNormal.x+cy*aNormal.z);vNormal=vec3(n.x,cx*n.y-sx*n.z,sx*n.y+cx*n.z);vColor=aColor;gl_Position=uProjection*vec4(p.x,p.y,p.z-uDistance,1.0);}';
          const fragment='#version 300 es\nprecision highp float;in vec3 vNormal;in vec3 vColor;out vec4 outColor;void main(){float l=.24+.76*max(dot(normalize(vNormal),normalize(vec3(-.45,.8,.55))),0.0);outColor=vec4(vColor*l,1.0);}';
          function makeShader(type,source){const s=gl.createShader(type);gl.shaderSource(s,source);gl.compileShader(s);if(!gl.getShaderParameter(s,gl.COMPILE_STATUS))throw Error(gl.getShaderInfoLog(s));return s;}
          try{
            const program=gl.createProgram();gl.attachShader(program,makeShader(gl.VERTEX_SHADER,vertex));gl.attachShader(program,makeShader(gl.FRAGMENT_SHADER,fragment));gl.linkProgram(program);
            if(!gl.getProgramParameter(program,gl.LINK_STATUS))throw Error(gl.getProgramInfoLog(program));gl.useProgram(program);
            const buffer=gl.createBuffer();gl.bindBuffer(gl.ARRAY_BUFFER,buffer);gl.bufferData(gl.ARRAY_BUFFER,new Float32Array(mesh),gl.STATIC_DRAW);
            const stride=36,p=gl.getAttribLocation(program,'aPosition'),n=gl.getAttribLocation(program,'aNormal'),c=gl.getAttribLocation(program,'aColor');
            gl.enableVertexAttribArray(p);gl.vertexAttribPointer(p,3,gl.FLOAT,false,stride,0);gl.enableVertexAttribArray(n);gl.vertexAttribPointer(n,3,gl.FLOAT,false,stride,12);gl.enableVertexAttribArray(c);gl.vertexAttribPointer(c,3,gl.FLOAT,false,stride,24);
            const projection=gl.getUniformLocation(program,'uProjection'),yawLoc=gl.getUniformLocation(program,'uYaw'),pitchLoc=gl.getUniformLocation(program,'uPitch'),distanceLoc=gl.getUniformLocation(program,'uDistance');
            let yaw=.55,pitch=.28,distance=3.2,drag=false,lastX=0,lastY=0,last=performance.now();
            canvas.addEventListener('pointerdown',e=>{drag=true;lastX=e.clientX;lastY=e.clientY;canvas.setPointerCapture(e.pointerId);});
            canvas.addEventListener('pointerup',()=>drag=false);canvas.addEventListener('pointercancel',()=>drag=false);
            canvas.addEventListener('pointermove',e=>{if(!drag)return;yaw+=(e.clientX-lastX)*.008;pitch=Math.max(-1.45,Math.min(1.45,pitch+(e.clientY-lastY)*.008));lastX=e.clientX;lastY=e.clientY;});
            canvas.addEventListener('wheel',e=>{distance=Math.max(1.4,Math.min(9,distance+e.deltaY*.003));e.preventDefault();},{passive:false});
            function draw(now){const dt=Math.min(.05,(now-last)/1000);last=now;if(!drag)yaw+=dt*.18;
              const w=Math.max(1,Math.floor(canvas.clientWidth*Math.min(devicePixelRatio||1,2))),h=Math.max(1,Math.floor(canvas.clientHeight*Math.min(devicePixelRatio||1,2)));
              if(canvas.width!==w||canvas.height!==h){canvas.width=w;canvas.height=h;gl.viewport(0,0,w,h);}
              const f=1/Math.tan(Math.PI/8),aspect=w/h,near=.1,far=100;
              gl.uniformMatrix4fv(projection,false,new Float32Array([f/aspect,0,0,0,0,f,0,0,0,0,(far+near)/(near-far),-1,0,0,(2*far*near)/(near-far),0]));
              gl.uniform1f(yawLoc,yaw);gl.uniform1f(pitchLoc,pitch);gl.uniform1f(distanceLoc,distance);
              gl.clearColor(.035,.055,.095,1);gl.clear(gl.COLOR_BUFFER_BIT|gl.DEPTH_BUFFER_BIT);gl.enable(gl.DEPTH_TEST);gl.enable(gl.CULL_FACE);gl.drawArrays(gl.TRIANGLES,0,mesh.length/9);requestAnimationFrame(draw);
            }requestAnimationFrame(draw);
          }catch(error){document.body.insertAdjacentHTML('beforeend','<div id="error"></div>');document.getElementById('error').textContent='Ошибка 3D-предпросмотра: '+error.message;}
        })();
        </script></body></html>
        """;
}
