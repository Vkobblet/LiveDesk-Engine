using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace LiveDeskEngine.Library;

internal static class GltfImporter
{
    private const int FileLimit = 64 * 1024 * 1024;
    private const int BufferLimit = 64 * 1024 * 1024;
    private const int PrimitiveLimit = 100_000;
    private const int NodeVisitLimit = 100_000;
    private const long ResourceLimit = 128L * 1024 * 1024;
    private sealed record ImageData(byte[] Bytes, string Extension);
    private readonly record struct MeshInstance(int Mesh, Matrix4x4 Transform);

    public static string Convert(string input, string destination)
    {
        var fileInfo = new FileInfo(input);
        if (!fileInfo.Exists || fileInfo.Length is < 20 or > FileLimit)
            throw new InvalidDataException("GLTF/GLB-файл пуст или превышает 64 МиБ.");
        byte[] source = File.ReadAllBytes(input);

        byte[] jsonBytes;
        byte[]? binaryChunk = null;
        if (Path.GetExtension(input).Equals(".glb", StringComparison.OrdinalIgnoreCase))
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(0, 4)) != 0x46546C67 ||
                BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(4, 4)) != 2 ||
                BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(8, 4)) != source.Length)
                throw new InvalidDataException("Некорректный заголовок GLB.");
            int offset = 12;
            jsonBytes = [];
            while (offset + 8 <= source.Length)
            {
                uint declaredLength = BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(offset, 4));
                uint type = BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(offset + 4, 4));
                offset += 8;
                if (declaredLength > source.Length - offset)
                    throw new InvalidDataException("Повреждённый блок GLB.");
                int length = (int)declaredLength;
                if (type == 0x4E4F534A)
                {
                    if (jsonBytes.Length != 0) throw new InvalidDataException("В GLB несколько JSON-блоков.");
                    jsonBytes = source.AsSpan(offset, length).ToArray();
                }
                else if (type == 0x004E4942 && binaryChunk is null)
                    binaryChunk = source.AsSpan(offset, length).ToArray();
                offset += length;
            }
            if (offset != source.Length) throw new InvalidDataException("GLB содержит неполный блок данных.");
            if (jsonBytes.Length == 0) throw new InvalidDataException("В GLB отсутствует JSON-блок.");
        }
        else jsonBytes = source;

        using JsonDocument document = JsonDocument.Parse(jsonBytes,
            new JsonDocumentOptions { MaxDepth = 64, CommentHandling = JsonCommentHandling.Skip });
        JsonElement root = document.RootElement;
        if (GetString(Get(root, "asset"), "version") != "2.0")
            throw new InvalidDataException("Поддерживается только glTF 2.0.");
        JsonElement requiredExtensions = GetOptionalArray(root, "extensionsRequired");
        if (requiredExtensions.GetArrayLength() > 0)
            throw new InvalidDataException("GLTF содержит обязательные расширения, которые пока не поддерживаются.");
        string directory = Path.GetDirectoryName(Path.GetFullPath(input))!;
        byte[][] buffers = LoadBuffers(root, directory, binaryChunk);
        ImageData[] images = LoadImages(root, directory, buffers);
        JsonElement materials = GetOptionalArray(root, "materials");
        JsonElement textures = GetOptionalArray(root, "textures");
        JsonElement meshes = GetArray(root, "meshes");
        if (meshes.GetArrayLength() is < 1 or > 10_000)
            throw new InvalidDataException("GLTF должен содержать от 1 до 10 000 meshes.");

        string work = Path.Combine(destination, "gltf-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var obj = new StringBuilder();
            var mtl = new StringBuilder();
            int positionBase = 0, uvBase = 0, normalBase = 0, materialCount = 0, primitiveCount = 0;
            long totalTriangles = 0, totalPositions = 0;
            var materialNames = new Dictionary<int, string>();
            var writtenImages = new HashSet<int>();
            foreach (MeshInstance instance in GetMeshInstances(root, meshes.GetArrayLength()))
            {
                JsonElement primitives = GetArray(meshes[instance.Mesh], "primitives");
                Matrix4x4 world = instance.Transform;
                if (!Matrix4x4.Invert(world, out Matrix4x4 inverse))
                    throw new InvalidDataException("GLTF содержит вырожденную трансформацию узла.");
                Matrix4x4 normalTransform = Matrix4x4.Transpose(inverse);
                foreach (JsonElement primitive in primitives.EnumerateArray())
                {
                    if (++primitiveCount > PrimitiveLimit)
                        throw new InvalidDataException("В GLTF слишком много примитивов.");
                    int mode = GetInt(primitive, "mode", 4);
                    if (mode != 4) continue;
                    JsonElement attributes = Get(primitive, "attributes");
                    if (!attributes.TryGetProperty("POSITION", out JsonElement positionAccessor))
                        throw new InvalidDataException("В GLTF-примитиве отсутствует POSITION.");
                    Vector3Data positions = ReadVec3(root, buffers, positionAccessor.GetInt32());
                    Vector2Data? uvs = attributes.TryGetProperty("TEXCOORD_0", out JsonElement uvAccessor)
                        ? ReadVec2(root, buffers, uvAccessor.GetInt32()) : null;
                    Vector3Data? normals = attributes.TryGetProperty("NORMAL", out JsonElement normalAccessor)
                        ? ReadVec3(root, buffers, normalAccessor.GetInt32()) : null;
                    if (uvs is not null && uvs.Values.Length != positions.Values.Length ||
                        normals is not null && normals.Values.Length != positions.Values.Length)
                        throw new InvalidDataException("Количество GLTF-атрибутов не совпадает.");

                    int[] indices = primitive.TryGetProperty("indices", out JsonElement indexAccessor)
                        ? ReadIndices(root, buffers, indexAccessor.GetInt32())
                        : Enumerable.Range(0, positions.Values.Length).ToArray();
                    if (indices.Length < 3 || indices.Length % 3 != 0 ||
                        indices.Any(index => index < 0 || index >= positions.Values.Length))
                        throw new InvalidDataException("GLTF-примитив содержит некорректные индексы.");
                    totalTriangles += indices.Length / 3;
                    totalPositions += positions.Values.Length;
                    if (totalTriangles > 500_000 || totalPositions > 1_500_000)
                        throw new InvalidDataException("GLTF превышает безопасный лимит треугольников или вершин.");

                    int materialIndex = GetInt(primitive, "material", -1);
                    string materialName = "material_" + materialCount++;
                    obj.Append("usemtl ").AppendLine(materialName);
                    if (!materialNames.ContainsKey(materialIndex))
                    {
                        materialNames[materialIndex] = materialName;
                        WriteMaterial(mtl, materialName, materialIndex, materials, textures, images, work, writtenImages);
                    }
                    else
                    {
                        materialName = materialNames[materialIndex];
                        obj.Append("usemtl ").AppendLine(materialName);
                    }

                    foreach (var value in positions.Values)
                    {
                        Vector3 transformed = Vector3.Transform(new Vector3(value.X, value.Y, value.Z), world);
                        obj.Append("v ").Append(F(transformed.X)).Append(' ').Append(F(transformed.Y)).Append(' ').AppendLine(F(transformed.Z));
                    }
                    if (uvs is not null)
                        foreach (var value in uvs.Values)
                            obj.Append("vt ").Append(F(value.X)).Append(' ').AppendLine(F(value.Y));
                    if (normals is not null)
                        foreach (var value in normals.Values)
                        {
                            Vector3 transformed = Vector3.TransformNormal(new Vector3(value.X, value.Y, value.Z), normalTransform);
                            if (transformed.LengthSquared() > 1e-12f) transformed = Vector3.Normalize(transformed);
                            obj.Append("vn ").Append(F(transformed.X)).Append(' ').Append(F(transformed.Y)).Append(' ').AppendLine(F(transformed.Z));
                        }

                    for (int i = 0; i < indices.Length; i += 3)
                    {
                        obj.Append("f");
                        for (int k = 0; k < 3; k++)
                        {
                            int index = indices[i + k] + 1;
                            obj.Append(' ').Append(positionBase + index);
                            if (uvs is not null && normals is not null)
                                obj.Append('/').Append(uvBase + index).Append('/').Append(normalBase + index);
                            else if (uvs is not null)
                                obj.Append('/').Append(uvBase + index);
                            else if (normals is not null)
                                obj.Append("//").Append(normalBase + index);
                        }
                        obj.AppendLine();
                    }
                    positionBase += positions.Values.Length;
                    if (uvs is not null) uvBase += uvs.Values.Length;
                    if (normals is not null) normalBase += normals.Values.Length;
                }
            }
            if (positionBase == 0) throw new InvalidDataException("В GLTF нет поддерживаемых треугольных примитивов.");
            if (obj.Length > FileLimit)
                throw new InvalidDataException("Преобразованная GLTF-модель превышает 64 МиБ.");
            File.WriteAllText(Path.Combine(work, "model.obj"), "mtllib model.mtl\n" + obj, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(work, "model.mtl"), mtl.ToString(), new UTF8Encoding(false));
            return ObjImporter.Convert(Path.Combine(work, "model.obj"), destination);
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }


    private static List<MeshInstance> GetMeshInstances(JsonElement root, int meshCount)
    {
        JsonElement nodes = GetOptionalArray(root, "nodes");
        if (nodes.GetArrayLength() == 0)
            return Enumerable.Range(0, meshCount).Select(index => new MeshInstance(index, Matrix4x4.Identity)).ToList();

        var hasParent = new bool[nodes.GetArrayLength()];
        for (int i = 0; i < nodes.GetArrayLength(); i++)
        {
            if (!nodes[i].TryGetProperty("children", out JsonElement children)) continue;
            if (children.ValueKind != JsonValueKind.Array) throw new InvalidDataException("GLTF node children должен быть массивом.");
            foreach (JsonElement child in children.EnumerateArray())
            {
                int index = child.GetInt32();
                if (index < 0 || index >= nodes.GetArrayLength() || hasParent[index])
                    throw new InvalidDataException("GLTF содержит некорректную иерархию узлов.");
                hasParent[index] = true;
            }
        }

        var roots = new List<int>();
        JsonElement scenes = GetOptionalArray(root, "scenes");
        if (scenes.GetArrayLength() > 0)
        {
            int sceneIndex = GetInt(root, "scene", 0);
            if (sceneIndex < 0 || sceneIndex >= scenes.GetArrayLength())
                throw new InvalidDataException("GLTF default scene не существует.");
            JsonElement sceneNodes = GetOptionalArray(scenes[sceneIndex], "nodes");
            if (sceneNodes.GetArrayLength() > NodeVisitLimit)
                throw new InvalidDataException("Превышен лимит обхода узлов GLTF.");
            foreach (JsonElement node in sceneNodes.EnumerateArray())
            {
                int index = node.GetInt32();
                if (index < 0 || index >= nodes.GetArrayLength())
                    throw new InvalidDataException("GLTF scene содержит некорректный node index.");
                roots.Add(index);
            }
        }
        else
        {
            for (int i = 0; i < hasParent.Length; i++)
                if (!hasParent[i]) roots.Add(i);
        }

        var result = new List<MeshInstance>();
        var visiting = new bool[nodes.GetArrayLength()];
        int visited = 0;
        foreach (int rootNode in roots)
            Visit(rootNode, Matrix4x4.Identity, 0);
        return result;

        void Visit(int index, Matrix4x4 parent, int depth)
        {
            if (++visited > NodeVisitLimit)
                throw new InvalidDataException("Превышен лимит обхода узлов GLTF.");
            if (depth > 64 || visiting[index])
                throw new InvalidDataException("GLTF содержит циклическую или слишком глубокую иерархию узлов.");
            visiting[index] = true;
            JsonElement node = nodes[index];
            Matrix4x4 world = ReadNodeTransform(node) * parent;
            if (node.TryGetProperty("mesh", out JsonElement meshValue))
            {
                int meshIndex = meshValue.GetInt32();
                if (meshIndex < 0 || meshIndex >= meshCount)
                    throw new InvalidDataException("GLTF node ссылается на отсутствующую mesh.");
                if (result.Count >= 10_000) throw new InvalidDataException("В GLTF слишком много mesh instances.");
                result.Add(new(meshIndex, world));
            }
            if (node.TryGetProperty("children", out JsonElement children))
                foreach (JsonElement child in children.EnumerateArray())
                    Visit(child.GetInt32(), world, depth + 1);
            visiting[index] = false;
        }
    }

    private static Matrix4x4 ReadNodeTransform(JsonElement node)
    {
        if (node.TryGetProperty("matrix", out JsonElement matrix))
        {
            if (matrix.ValueKind != JsonValueKind.Array || matrix.GetArrayLength() != 16)
                throw new InvalidDataException("GLTF node matrix должен содержать 16 чисел.");
            float[] m = matrix.EnumerateArray().Select(value => value.GetSingle()).ToArray();
            if (m.Any(value => !float.IsFinite(value) || Math.Abs(value) > 1_000_000))
                throw new InvalidDataException("GLTF node matrix содержит некорректные числа.");
            return new Matrix4x4(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7],
                m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
        }

        Vector3 scale = ReadVector3(node, "scale", Vector3.One);
        Vector3 translation = ReadVector3(node, "translation", Vector3.Zero);
        Quaternion rotation = Quaternion.Identity;
        if (node.TryGetProperty("rotation", out JsonElement value))
        {
            if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 4)
                throw new InvalidDataException("GLTF node rotation должен содержать 4 числа.");
            rotation = new(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle(), value[3].GetSingle());
            if (!float.IsFinite(rotation.X) || !float.IsFinite(rotation.Y) ||
                !float.IsFinite(rotation.Z) || !float.IsFinite(rotation.W) || rotation.LengthSquared() < 1e-12f)
                throw new InvalidDataException("GLTF node rotation некорректен.");
            rotation = Quaternion.Normalize(rotation);
        }
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) *
            Matrix4x4.CreateTranslation(translation);
    }

    private static Vector3 ReadVector3(JsonElement node, string key, Vector3 fallback)
    {
        if (!node.TryGetProperty(key, out JsonElement value)) return fallback;
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 3)
            throw new InvalidDataException("GLTF node " + key + " должен содержать 3 числа.");
        Vector3 result = new(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle());
        if (!float.IsFinite(result.X) || !float.IsFinite(result.Y) || !float.IsFinite(result.Z) ||
            Math.Abs(result.X) > 1_000_000 || Math.Abs(result.Y) > 1_000_000 || Math.Abs(result.Z) > 1_000_000)
            throw new InvalidDataException("GLTF node " + key + " содержит некорректные числа.");
        return result;
    }

    private sealed record Vector3Data((float X, float Y, float Z)[] Values);
    private sealed record Vector2Data((float X, float Y)[] Values);

    private static byte[][] LoadBuffers(JsonElement root, string directory, byte[]? binaryChunk)
    {
        JsonElement list = GetArray(root, "buffers");
        if (list.GetArrayLength() > 256) throw new InvalidDataException("В GLTF слишком много buffers.");
        var result = new byte[list.GetArrayLength()][];
        long total = 0;
        for (int i = 0; i < result.Length; i++)
        {
            JsonElement buffer = list[i];
            int length = GetInt(buffer, "byteLength", -1);
            if (length is < 1 or > BufferLimit) throw new InvalidDataException("Размер GLTF buffer недопустим.");
            byte[] data;
            if (buffer.TryGetProperty("uri", out JsonElement uriElement))
                data = ReadUri(uriElement.GetString() ?? "", directory);
            else if (i == 0 && binaryChunk is not null) data = binaryChunk;
            else throw new InvalidDataException("В GLTF не найден источник buffer.");
            if (data.Length < length || data.Length > BufferLimit)
                throw new InvalidDataException("Длина GLTF buffer не совпадает с объявленной.");
            total += data.Length;
            if (total > ResourceLimit) throw new InvalidDataException("Суммарный размер GLTF buffers превышает 128 МиБ.");
            result[i] = data;
        }
        return result;
    }

    private static ImageData[] LoadImages(JsonElement root, string directory, byte[][] buffers)
    {
        JsonElement list = GetOptionalArray(root, "images");
        if (list.GetArrayLength() > 512) throw new InvalidDataException("В GLTF слишком много images.");
        var result = new ImageData[list.GetArrayLength()];
        long total = 0;
        for (int i = 0; i < result.Length; i++)
        {
            JsonElement image = list[i];
            byte[] bytes;
            string mime = image.TryGetProperty("mimeType", out JsonElement mimeElement) ? mimeElement.GetString() ?? "" : "";
            if (image.TryGetProperty("uri", out JsonElement uri))
            {
                string value = uri.GetString() ?? "";
                bytes = ReadUri(value, directory);
                if (value.StartsWith("data:", StringComparison.Ordinal))
                    mime = value[5..value.IndexOf(';')];
                else if (string.IsNullOrWhiteSpace(mime))
                    mime = Path.GetExtension(Uri.UnescapeDataString(value)).ToLowerInvariant() switch
                    {
                        ".png" => "image/png",
                        ".jpg" or ".jpeg" => "image/jpeg",
                        ".webp" => "image/webp",
                        _ => ""
                    };
            }
            else if (image.TryGetProperty("bufferView", out JsonElement view))
            {
                (byte[] buffer, int offset, int length) = GetBufferView(root, buffers, view.GetInt32());
                bytes = buffer.AsSpan(offset, length).ToArray();
            }
            else throw new InvalidDataException("В GLTF image отсутствует uri или bufferView.");
            string extension = mime.ToLowerInvariant() switch
            {
                "image/png" => ".png",
                "image/jpeg" => ".jpg",
                "image/webp" => ".webp",
                _ => throw new InvalidDataException("GLTF-текстуры должны быть PNG, JPEG или WebP.")
            };
            total += bytes.Length;
            if (total > ResourceLimit) throw new InvalidDataException("Суммарный размер GLTF images превышает 128 МиБ.");
            result[i] = new(bytes, extension);
        }
        return result;
    }

    private static void WriteMaterial(StringBuilder output, string name, int index, JsonElement materials,
        JsonElement textures, ImageData[] images, string directory, HashSet<int> writtenImages)
    {
        output.Append("newmtl ").AppendLine(name);
        float r = 1, g = 1, b = 1;
        if (index >= 0 && index < materials.GetArrayLength())
        {
            JsonElement material = materials[index];
            if (material.TryGetProperty("pbrMetallicRoughness", out JsonElement pbr))
            {
                if (pbr.TryGetProperty("baseColorFactor", out JsonElement factor) &&
                    factor.ValueKind == JsonValueKind.Array && factor.GetArrayLength() >= 3)
                {
                    r = Math.Clamp(factor[0].GetSingle(), 0, 1);
                    g = Math.Clamp(factor[1].GetSingle(), 0, 1);
                    b = Math.Clamp(factor[2].GetSingle(), 0, 1);
                }
                if (pbr.TryGetProperty("baseColorTexture", out JsonElement textureInfo))
                {
                    int textureIndex = GetInt(textureInfo, "index", -1);
                    if (textureIndex >= 0 && textureIndex < textures.GetArrayLength())
                    {
                        int imageIndex = GetInt(textures[textureIndex], "source", -1);
                        if (imageIndex >= 0 && imageIndex < images.Length)
                        {
                            ImageData image = images[imageIndex];
                            string filename = "texture-" + imageIndex + image.Extension;
                            if (writtenImages.Add(imageIndex)) File.WriteAllBytes(Path.Combine(directory, filename), image.Bytes);
                            output.Append("map_Kd ").AppendLine(filename);
                        }
                    }
                }
            }
        }
        output.Append("Kd ").Append(F(r)).Append(' ').Append(F(g)).Append(' ').AppendLine(F(b));
    }

    private static Vector3Data ReadVec3(JsonElement root, byte[][] buffers, int accessor)
    {
        (JsonElement a, byte[] data, int offset, int stride) = Accessor(root, buffers, accessor, 3, 5126);
        var values = new (float, float, float)[a.GetProperty("count").GetInt32()];
        for (int i = 0; i < values.Length; i++)
            values[i] = (ReadFloat(data, offset + i * stride), ReadFloat(data, offset + i * stride + 4), ReadFloat(data, offset + i * stride + 8));
        return new(values);
    }

    private static Vector2Data ReadVec2(JsonElement root, byte[][] buffers, int accessor)
    {
        (JsonElement a, byte[] data, int offset, int stride) = Accessor(root, buffers, accessor, 2, 5126);
        var values = new (float, float)[a.GetProperty("count").GetInt32()];
        for (int i = 0; i < values.Length; i++)
            values[i] = (ReadFloat(data, offset + i * stride), ReadFloat(data, offset + i * stride + 4));
        return new(values);
    }

    private static int[] ReadIndices(JsonElement root, byte[][] buffers, int accessor)
    {
        JsonElement accessors = GetArray(root, "accessors");
        if (accessor < 0 || accessor >= accessors.GetArrayLength()) throw new InvalidDataException("Некорректный GLTF accessor.");
        JsonElement a = accessors[accessor];
        int component = GetInt(a, "componentType", -1);
        if (!a.TryGetProperty("type", out JsonElement type) || type.GetString() != "SCALAR")
            throw new InvalidDataException("GLTF indices должны иметь тип SCALAR.");
        int size = component switch { 5121 => 1, 5123 => 2, 5125 => 4, _ => 0 };
        if (size == 0) throw new InvalidDataException("Тип GLTF indices не поддерживается.");
        (byte[] data, int offset, int length) = GetBufferView(root, buffers, GetInt(a, "bufferView", -1));
        long startValue = offset + (long)GetInt(a, "byteOffset", 0);
        int count = GetInt(a, "count", -1);
        if (count < 1 || count > 3_000_000 || startValue < offset || startValue + (long)count * size > offset + (long)length)
            throw new InvalidDataException("GLTF indices выходят за границы bufferView.");
        int start = (int)startValue;
        var result = new int[count];
        for (int i = 0; i < count; i++)
        {
            uint value = size switch { 1 => data[start + i], 2 => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(start + i * 2, 2)), _ => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(start + i * 4, 4)) };
            if (value > int.MaxValue) throw new InvalidDataException("GLTF index превышает допустимый диапазон.");
            result[i] = (int)value;
        }
        return result;
    }

    private static (JsonElement Accessor, byte[] Data, int Offset, int Stride) Accessor(
        JsonElement root, byte[][] buffers, int index, int components, int componentType)
    {
        JsonElement accessors = GetArray(root, "accessors");
        if (index < 0 || index >= accessors.GetArrayLength()) throw new InvalidDataException("Некорректный GLTF accessor.");
        JsonElement a = accessors[index];
        if (GetInt(a, "componentType", -1) != componentType || GetString(a, "type") != (components == 3 ? "VEC3" : "VEC2") ||
            a.TryGetProperty("sparse", out _))
            throw new InvalidDataException("Формат GLTF vertex accessor пока не поддерживается.");
        (byte[] data, int offset, int length) = GetBufferView(root, buffers, GetInt(a, "bufferView", -1));
        int stride = GetInt(GetArray(root, "bufferViews")[GetInt(a, "bufferView", -1)], "byteStride", components * 4);
        long startValue = offset + (long)GetInt(a, "byteOffset", 0);
        int count = GetInt(a, "count", -1);
        if (count < 1 || count > 1_000_000 || stride < components * 4 ||
            startValue < offset || startValue + (long)(count - 1) * stride + components * 4 > offset + (long)length)
            throw new InvalidDataException("GLTF accessor выходит за границы bufferView.");
        int start = (int)startValue;
        return (a, data, start, stride);
    }

    private static (byte[] Buffer, int Offset, int Length) GetBufferView(JsonElement root, byte[][] buffers, int index)
    {
        JsonElement views = GetArray(root, "bufferViews");
        if (index < 0 || index >= views.GetArrayLength()) throw new InvalidDataException("Некорректный GLTF bufferView.");
        JsonElement view = views[index];
        int bufferIndex = GetInt(view, "buffer", -1);
        if (bufferIndex < 0 || bufferIndex >= buffers.Length) throw new InvalidDataException("Некорректный GLTF buffer index.");
        int offset = GetInt(view, "byteOffset", 0);
        int length = GetInt(view, "byteLength", -1);
        if (offset < 0 || length < 0 || offset + (long)length > buffers[bufferIndex].Length)
            throw new InvalidDataException("GLTF bufferView выходит за границы buffer.");
        return (buffers[bufferIndex], offset, length);
    }

    private static byte[] ReadUri(string uri, string directory)
    {
        if (uri.StartsWith("data:", StringComparison.Ordinal))
        {
            int comma = uri.IndexOf(',');
            if (comma < 0 || !uri[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("GLTF data URI должен использовать base64.");
            try { return System.Convert.FromBase64String(uri[(comma + 1)..]); }
            catch (FormatException error) { throw new InvalidDataException("Некорректный GLTF data URI.", error); }
        }
        string relative = Uri.UnescapeDataString(uri).Replace('/', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar).Any(part => part is "." or ".."))
            throw new InvalidDataException("GLTF не может ссылаться за пределы своей папки.");
        string path = Path.Combine(directory, relative);
        string current = directory;
        foreach (string part in relative.Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("GLTF не может ссылаться через символические ссылки.");
        }
        if (!File.Exists(path))
            throw new InvalidDataException("Не найден безопасный ресурс GLTF: " + uri);
        var info = new FileInfo(path);
        if (info.Length is < 1 or > BufferLimit) throw new InvalidDataException("Ресурс GLTF пуст или слишком велик.");
        return File.ReadAllBytes(path);
    }

    private static float ReadFloat(byte[] data, int offset) =>
        BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4)));

    private static string F(float value)
    {
        if (!float.IsFinite(value) || Math.Abs(value) > 1_000_000) throw new InvalidDataException("GLTF содержит некорректные координаты.");
        return value.ToString("R", CultureInfo.InvariantCulture);
    }

    private static JsonElement Get(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out JsonElement value)
            ? value : throw new InvalidDataException("GLTF: отсутствует " + key + ".");

    private static JsonElement GetArray(JsonElement element, string key)
    {
        JsonElement value = Get(element, key);
        if (value.ValueKind != JsonValueKind.Array) throw new InvalidDataException("GLTF: " + key + " должен быть массивом.");
        return value;
    }


    private static JsonElement GetOptionalArray(JsonElement element, string key)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out JsonElement value))
        {
            if (value.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("GLTF: " + key + " должен быть массивом.");
            return value;
        }
        using JsonDocument empty = JsonDocument.Parse("[]");
        return empty.RootElement.Clone();
    }

    private static int GetInt(JsonElement element, string key, int fallback) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out JsonElement value) &&
        value.TryGetInt32(out int result) ? result : fallback;

    private static string? GetString(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out JsonElement value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
