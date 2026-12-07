using System.Numerics;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LiveDeskEngine.Library;
using System.IO.Compression;
using System.Globalization;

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
        ExportVisualFixture("obj-basic", wallpaper);
        string html = await File.ReadAllTextAsync(wallpaper.File);
        Check(html.Contains("WebGL 2", StringComparison.Ordinal) &&
            html.Contains("drawArrays(gl.TRIANGLES", StringComparison.Ordinal) &&
            html.Contains("pointermove", StringComparison.Ordinal),
            "OBJ imports as an interactive WebGL 2 3D wallpaper");
        Check(File.Exists(wallpaper.File) && wallpaper.File.EndsWith("index.html", StringComparison.Ordinal),
            "OBJ conversion produces a local, self-contained scene document");

        string concaveModel = Path.Combine(directory, "concave-model.obj");
        await File.WriteAllTextAsync(concaveModel, """
            v 0 0 0
            v 2 0 0
            v 2 2 0
            v 1 1 0
            v 0 2 0
            f 1 2 3 4 5
            """);
        Wallpaper concaveWallpaper = await importer.Import(concaveModel);
        string concaveHtml = await File.ReadAllTextAsync(concaveWallpaper.File);
        int meshStart = concaveHtml.IndexOf("const mesh=", StringComparison.Ordinal) + "const mesh=".Length;
        int meshEnd = concaveHtml.IndexOf(",groups=", meshStart, StringComparison.Ordinal);
        using (JsonDocument meshJson = JsonDocument.Parse(concaveHtml[meshStart..meshEnd]))
        {
            float[] values = meshJson.RootElement.EnumerateArray().Select(v => v.GetSingle()).ToArray();
            bool allTrianglesHaveArea = values.Length == 3 * 3 * 11;
            for (int i = 0; i + 32 < values.Length; i += 33)
            {
                Vector3 a = new(values[i], values[i + 1], values[i + 2]);
                Vector3 b = new(values[i + 11], values[i + 12], values[i + 13]);
                Vector3 c = new(values[i + 22], values[i + 23], values[i + 24]);
                if (Vector3.Cross(b - a, c - a).LengthSquared() < 1e-8f) allTrianglesHaveArea = false;
            }
            Check(allTrianglesHaveArea,
                "OBJ concave polygons use ear clipping instead of producing degenerate fan triangles");
        }

        var complexObj = new StringBuilder();
        const int cornerCount = 6000;
        for (int i = 0; i < cornerCount; i++)
        {
            double angle = 2 * Math.PI * i / cornerCount;
            complexObj.Append("v ").Append((1000 * Math.Cos(angle)).ToString("R", CultureInfo.InvariantCulture))
                .Append(' ').Append((1000 * Math.Sin(angle)).ToString("R", CultureInfo.InvariantCulture)).AppendLine(" 0");
        }
        complexObj.Append('f');
        for (int i = 1; i <= cornerCount; i++) complexObj.Append(' ').Append(i);
        string complexPath = Path.Combine(directory, "complex-face.obj");
        await File.WriteAllTextAsync(complexPath, complexObj.ToString());
        try
        {
            await importer.Import(complexPath);
            throw new Exception("Excessive triangulation work was accepted.");
        }
        catch (InvalidDataException error) when (error.Message.Contains("лимит вычислений", StringComparison.Ordinal))
        {
            Check(true, "Rejects OBJ faces exceeding the triangulation work limit");
        }

        string materialModel = Path.Combine(directory, "material-model.obj");
        string materialFile = Path.Combine(directory, "material-model.mtl");
        await File.WriteAllTextAsync(materialFile, "newmtl ruby\nKd 1.0 0.0 0.0\n");
        await File.WriteAllTextAsync(materialModel, "mtllib material-model.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nusemtl ruby\nf 1 2 3\n");
        Wallpaper materialWallpaper = await importer.Import(materialModel);
        string materialHtml = await File.ReadAllTextAsync(materialWallpaper.File);
        Check(materialHtml.Contains("aColor", StringComparison.Ordinal) &&
            materialHtml.Contains("vColor", StringComparison.Ordinal) &&
            materialHtml.Contains("1,0,0", StringComparison.Ordinal),
            "OBJ imports MTL diffuse colors into per-vertex WebGL material colors");


        string texturedModel = Path.Combine(directory, "textured-model.obj");
        string texturedMaterial = Path.Combine(directory, "textured-model.mtl");
        string textureFile = Path.Combine(directory, "albedo.png");
        await File.WriteAllBytesAsync(textureFile, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFElEQVR4nGP8ryHyn4GBgYGJAQoAIsMCPoVXKDMAAAAASUVORK5CYII="));
        await File.WriteAllTextAsync(texturedMaterial, "newmtl painted\nKd 1 1 1\nmap_Kd albedo.png\n");
        await File.WriteAllTextAsync(texturedModel, """
            mtllib textured-model.mtl
            v 0 0 0
            v 1 0 0
            v 0 1 0
            vt 0 0
            vt 1 0
            vt 0 1
            usemtl painted
            f 1/1 2/2 3/3
            """);
        Wallpaper texturedWallpaper = await importer.Import(texturedModel);
        ExportVisualFixture("obj-textured", texturedWallpaper);
        string texturedHtml = await File.ReadAllTextAsync(texturedWallpaper.File);
        Check(texturedHtml.Contains("data:image/png;base64,", StringComparison.Ordinal) &&
            texturedHtml.Contains("aUv", StringComparison.Ordinal) &&
            texturedHtml.Contains("texture(uTexture", StringComparison.Ordinal),
            "OBJ imports UV coordinates and embeds a safe MTL map_Kd texture into its WebGL renderer");

        await File.WriteAllTextAsync(texturedMaterial, "newmtl painted\nKd 1 1 1\nmap_Kd albedo.png\nnewmtl plain\nKd 1 1 1\n");
        await File.WriteAllTextAsync(texturedModel, """
            mtllib textured-model.mtl
            v 0 0 0
            v 1 0 0
            v 0 1 0
            v 1 1 0
            vt 0 0
            vt 1 0
            vt 0 1
            vt 1 1
            usemtl painted
            f 1/1 2/2 3/3
            usemtl plain
            f 2/2 4/4 3/3
            usemtl painted
            f 1/1 2/2 3/3
            """);
        Wallpaper sharedTextureWallpaper = await importer.Import(texturedModel);
        ExportVisualFixture("obj-shared-texture", sharedTextureWallpaper);
        string sharedTextureHtml = await File.ReadAllTextAsync(sharedTextureWallpaper.File);
        int sharedStart = sharedTextureHtml.IndexOf(",groups=", StringComparison.Ordinal) + ",groups=".Length;
        int sharedEnd = sharedTextureHtml.IndexOf(",canvas=", sharedStart, StringComparison.Ordinal);
        using (JsonDocument sharedGroups = JsonDocument.Parse(sharedTextureHtml[sharedStart..sharedEnd]))
        {
            JsonElement[] items = sharedGroups.RootElement.EnumerateArray().ToArray();
            Check(items.Length == 3 && items[0].GetProperty("TextureData").GetString() is { } data &&
                items[1].GetProperty("TextureData").ValueKind == JsonValueKind.Null &&
                items[2].GetProperty("TextureData").GetString() == data,
                "OBJ visual fixture has two groups sharing a texture and one untextured group");
        }

        string multiMaterialModel = Path.Combine(directory, "multi-material.obj");
        string multiMaterialFile = Path.Combine(directory, "multi-material.mtl");
        await File.WriteAllBytesAsync(Path.Combine(directory, "first.png"), Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFElEQVR4nGP8ryHyn4GBgYGJAQoAIsMCPoVXKDMAAAAASUVORK5CYII="));
        await File.WriteAllBytesAsync(Path.Combine(directory, "second.webp"), Convert.FromBase64String(
            "UklGRh4AAABXRUJQVlA4TBEAAAAvAUAAAAdQmZrXqP+BiOh/AAA="));
        await File.WriteAllTextAsync(multiMaterialFile,
            "newmtl painted metal\nKd 1 1 1\nmap_Kd first.png\nnewmtl second\nKd 1 1 1\nmap_Kd second.webp\n");
        await File.WriteAllTextAsync(multiMaterialModel, """
            mtllib multi-material.mtl
            v 0 0 0
            v 1 0 0
            v 0 1 0
            v 1 1 0
            vt 0 0
            vt 1 0
            vt 0 1
            vt 1 1
            usemtl painted metal
            f 1/1 2/2 3/3
            usemtl second
            f 2/2 4/4 3/3
            """);
        Wallpaper multiMaterialWallpaper = await importer.Import(multiMaterialModel);
        string multiMaterialHtml = await File.ReadAllTextAsync(multiMaterialWallpaper.File);
        int groupsStart = multiMaterialHtml.IndexOf(",groups=", StringComparison.Ordinal) + ",groups=".Length;
        int groupsEnd = multiMaterialHtml.IndexOf(",canvas=", groupsStart, StringComparison.Ordinal);
        using (JsonDocument groupsJson = JsonDocument.Parse(multiMaterialHtml[groupsStart..groupsEnd]))
        {
            JsonElement.ArrayEnumerator groups = groupsJson.RootElement.EnumerateArray();
            JsonElement[] groupItems = groups.ToArray();
            Check(groupItems.Length == 2 &&
                groupItems[0].GetProperty("TextureData").GetString()?.StartsWith("data:image/png;base64,", StringComparison.Ordinal) == true &&
                groupItems[1].GetProperty("TextureData").GetString()?.StartsWith("data:image/webp;base64,", StringComparison.Ordinal) == true &&
                multiMaterialHtml.Contains("gl.drawArrays(gl.TRIANGLES,group.start,group.count)", StringComparison.Ordinal),
                "OBJ renders separate material groups with independent MTL diffuse textures");
        }

        string textureBudgetDirectory = Path.Combine(directory, "texture-budget");
        Directory.CreateDirectory(textureBudgetDirectory);
        byte[] largeTexture = new byte[4 * 1024 * 1024];
        File.ReadAllBytes(Path.Combine(directory, "first.png")).CopyTo(largeTexture, 0);
        var manyMaterials = new StringBuilder();
        for (int i = 0; i < 9; i++)
        {
            string textureName = $"texture-{i}.png";
            await File.WriteAllBytesAsync(Path.Combine(textureBudgetDirectory, textureName), largeTexture);
            manyMaterials.AppendLine($"newmtl material-{i}").AppendLine($"map_Kd {textureName}");
        }
        await File.WriteAllTextAsync(Path.Combine(textureBudgetDirectory, "materials.mtl"), manyMaterials.ToString());
        string textureBudgetModel = Path.Combine(textureBudgetDirectory, "model.obj");
        await File.WriteAllTextAsync(textureBudgetModel, "mtllib materials.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
        try
        {
            await importer.Import(textureBudgetModel);
            throw new Exception("Excessive OBJ texture data was accepted.");
        }
        catch (InvalidDataException error) when (error.Message.Contains("текстур OBJ", StringComparison.Ordinal))
        {
            Check(true, "Rejects OBJ materials exceeding the aggregate texture budget");
        }
        var sharedMaterials = new StringBuilder();
        for (int i = 0; i < 9; i++)
            sharedMaterials.AppendLine($"newmtl shared-{i}").AppendLine("map_Kd texture-0.png");
        await File.WriteAllTextAsync(Path.Combine(textureBudgetDirectory, "shared.mtl"), sharedMaterials.ToString());
        string sharedModel = Path.Combine(textureBudgetDirectory, "shared.obj");
        await File.WriteAllTextAsync(sharedModel,
            "mtllib shared.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nusemtl shared-0\nf 1 2 3\n");
        Wallpaper sharedWallpaper = await importer.Import(sharedModel);
        Check(File.Exists(sharedWallpaper.File), "Repeated references to one OBJ texture use the shared texture budget");
        await File.WriteAllTextAsync(Path.Combine(textureBudgetDirectory, "repeated.mtl"), "newmtl shared\nmap_Kd texture-0.png\n");
        string repeatedTextureModel = Path.Combine(textureBudgetDirectory, "repeated.obj");
        await File.WriteAllTextAsync(repeatedTextureModel,
            "mtllib repeated.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nusemtl shared\nf 1 2 3\nusemtl shared\nf 1 2 3\n");
        try
        {
            await importer.Import(repeatedTextureModel);
            throw new Exception("Excessive repeated OBJ texture data was accepted.");
        }
        catch (InvalidDataException error) when (error.Message.Contains("превышает 7 МиБ", StringComparison.Ordinal))
        {
            Check(true, "Rejects oversized OBJ previews before serializing repeated textures");
        }
        string largeMaterial = Path.Combine(textureBudgetDirectory, "large.mtl");
        await File.WriteAllTextAsync(largeMaterial, "#" + new string(' ', 4 * 1024 * 1024 - 1));
        string repeatedMaterialModel = Path.Combine(textureBudgetDirectory, "repeated-material.obj");
        await File.WriteAllTextAsync(repeatedMaterialModel,
            string.Concat(Enumerable.Repeat("mtllib large.mtl\n", 17)) + "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
        try
        {
            await importer.Import(repeatedMaterialModel);
            throw new Exception("Excessive MTL reading was accepted.");
        }
        catch (InvalidDataException error) when (error.Message.Contains("лимит чтения файлов MTL", StringComparison.Ordinal))
        {
            Check(true, "Rejects repeated OBJ material libraries exceeding the read budget");
        }
        string missingLibrariesModel = Path.Combine(textureBudgetDirectory, "missing-libraries.obj");
        await File.WriteAllTextAsync(missingLibrariesModel,
            string.Concat(Enumerable.Repeat("mtllib missing.mtl\n", 1025)) + "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
        try
        {
            await importer.Import(missingLibrariesModel);
            throw new Exception("Excessive MTL references were accepted.");
        }
        catch (InvalidDataException error) when (error.Message.Contains("число библиотек MTL", StringComparison.Ordinal))
        {
            Check(true, "Rejects excessive missing OBJ material library references");
        }
        string oversizedMaterialLine = Path.Combine(textureBudgetDirectory, "oversized-material-line.obj");
        await File.WriteAllTextAsync(oversizedMaterialLine, "mtllib " + new string('a', 1_000_000));
        try
        {
            await importer.Import(oversizedMaterialLine);
            throw new Exception("Oversized OBJ material line was accepted.");
        }
        catch (InvalidDataException error) when (error.Message.Contains("Слишком длинная строка OBJ", StringComparison.Ordinal))
        {
            Check(true, "Rejects oversized OBJ material lines before resolving library paths");
        }
        string boundaryGroupsPath = Path.Combine(directory, "boundary-groups.obj");
        await File.WriteAllTextAsync(boundaryGroupsPath, "v 0 0 0\nv 1 0 0\nv 0 1 0\n" +
            string.Concat(Enumerable.Repeat("usemtl missing\nf 1 2 3\n", 4096)));
        Wallpaper boundaryGroups = await importer.Import(boundaryGroupsPath);
        Check(File.Exists(boundaryGroups.File), "Accepts an OBJ preview at the material group limit");
        foreach (int groupCount in new[] { 4097, 4098 })
        {
            string manyGroupsPath = Path.Combine(directory, "many-groups.obj");
            await File.WriteAllTextAsync(manyGroupsPath, "v 0 0 0\nv 1 0 0\nv 0 1 0\n" +
                string.Concat(Enumerable.Repeat("usemtl missing\nf 1 2 3\n", groupCount)));
            try
            {
                await importer.Import(manyGroupsPath);
                throw new Exception("Excessive OBJ material groups were accepted.");
            }
            catch (InvalidDataException error) when (error.Message.Contains("слишком много групп материалов", StringComparison.Ordinal))
            {
                Check(true, "Rejects OBJ previews with " + groupCount + " material groups");
            }
        }


        byte[] gltfBuffer = new byte[42];
        float[] gltfPositions = [0, 0, 0, 1, 0, 0, 0, 1, 0];
        for (int i = 0; i < gltfPositions.Length; i++)
            BinaryPrimitives.WriteSingleLittleEndian(gltfBuffer.AsSpan(i * 4, 4), gltfPositions[i]);
        BinaryPrimitives.WriteUInt16LittleEndian(gltfBuffer.AsSpan(36, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(gltfBuffer.AsSpan(38, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(gltfBuffer.AsSpan(40, 2), 2);
        string gltfPath = Path.Combine(directory, "triangle.gltf");
        string gltfJson = JsonSerializer.Serialize(new
        {
            asset = new { version = "2.0" },
            buffers = new[] { new { byteLength = 42, uri = "data:application/octet-stream;base64," + Convert.ToBase64String(gltfBuffer) } },
            bufferViews = new[]
            {
                new { buffer = 0, byteOffset = 0, byteLength = 36 },
                new { buffer = 0, byteOffset = 36, byteLength = 6 }
            },
            accessors = new[]
            {
                new { bufferView = 0, componentType = 5126, count = 3, type = "VEC3" },
                new { bufferView = 1, componentType = 5123, count = 3, type = "SCALAR" }
            },
            meshes = new[] { new { primitives = new[] { new { attributes = new { POSITION = 0 }, indices = 1, mode = 4, material = 0 } } } },
            images = new[] { new { uri = "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(Path.Combine(directory, "first.png"))) } },
            textures = new[] { new { source = 0 } },
            materials = new[] { new { pbrMetallicRoughness = new { baseColorFactor = new[] { 0.5f, 0.75f, 1f, 1f }, baseColorTexture = new { index = 0 } } } },
            nodes = new[] { new { mesh = 0, scale = new[] { 2, 1, 1 } } },
            scenes = new[] { new { nodes = new[] { 0 } } },
            scene = 0
        });
        await File.WriteAllTextAsync(gltfPath, gltfJson);
        Wallpaper gltfWallpaper = await importer.Import(gltfPath);
        ExportVisualFixture("gltf-static", gltfWallpaper);
        JsonNode sharedImageGltf = JsonNode.Parse(gltfJson)!;
        JsonArray sharedPrimitives = sharedImageGltf["meshes"]![0]!["primitives"]!.AsArray();
        JsonNode secondPrimitive = sharedPrimitives[0]!.DeepClone();
        secondPrimitive["material"] = 1;
        sharedPrimitives.Add(secondPrimitive);
        JsonArray gltfSharedMaterials = sharedImageGltf["materials"]!.AsArray();
        gltfSharedMaterials.Add(gltfSharedMaterials[0]!.DeepClone());
        string sharedImagePath = Path.Combine(directory, "shared-image.gltf");
        await File.WriteAllTextAsync(sharedImagePath, sharedImageGltf.ToJsonString());
        Wallpaper sharedImageWallpaper = await importer.Import(sharedImagePath);
        ExportVisualFixture("gltf-shared-image", sharedImageWallpaper);
        string sharedImageHtml = await File.ReadAllTextAsync(sharedImageWallpaper.File);
        int sharedGroupsStart = sharedImageHtml.IndexOf(",groups=", StringComparison.Ordinal) + ",groups=".Length;
        int sharedGroupsEnd = sharedImageHtml.IndexOf(",canvas=", sharedGroupsStart, StringComparison.Ordinal);
        using (JsonDocument sharedGroups = JsonDocument.Parse(sharedImageHtml[sharedGroupsStart..sharedGroupsEnd]))
        {
            JsonElement[] values = sharedGroups.RootElement.EnumerateArray().ToArray();
            string? firstTexture = values[0].GetProperty("TextureData").GetString();
            Check(values.Length == 2 && firstTexture?.StartsWith("data:image/png;base64,", StringComparison.Ordinal) == true &&
                values[1].GetProperty("TextureData").GetString() == firstTexture,
                "glTF materials sharing an image preserve both textured groups");
        }
        JsonNode oversizedOffset = JsonNode.Parse(gltfJson)!;
        oversizedOffset["accessors"]![1]!["byteOffset"] = int.MaxValue;
        string oversizedOffsetPath = Path.Combine(directory, "oversized-offset.gltf");
        await File.WriteAllTextAsync(oversizedOffsetPath, oversizedOffset.ToJsonString());
        try
        {
            await importer.Import(oversizedOffsetPath);
            throw new Exception("Out-of-range glTF accessor offset was accepted.");
        }
        catch (InvalidDataException)
        {
            Check(true, "Rejects glTF accessor offsets outside the buffer view");
        }
        JsonNode oversizedVertexOffset = JsonNode.Parse(gltfJson)!;
        oversizedVertexOffset["bufferViews"]![0]!["byteOffset"] = 1;
        oversizedVertexOffset["bufferViews"]![0]!["byteLength"] = 35;
        oversizedVertexOffset["accessors"]![0]!["byteOffset"] = int.MaxValue;
        string oversizedVertexPath = Path.Combine(directory, "oversized-vertex-offset.gltf");
        await File.WriteAllTextAsync(oversizedVertexPath, oversizedVertexOffset.ToJsonString());
        try
        {
            await importer.Import(oversizedVertexPath);
            throw new Exception("Out-of-range glTF vertex offset was accepted.");
        }
        catch (InvalidDataException)
        {
            Check(true, "Rejects glTF vertex offsets outside the buffer view");
        }
        byte[] oversizedIndexBuffer = new byte[48];
        Array.Copy(gltfBuffer, oversizedIndexBuffer, 36);
        BinaryPrimitives.WriteUInt32LittleEndian(oversizedIndexBuffer.AsSpan(36, 4), uint.MaxValue);
        JsonNode oversizedIndex = JsonNode.Parse(gltfJson)!;
        oversizedIndex["buffers"]![0]!["byteLength"] = oversizedIndexBuffer.Length;
        oversizedIndex["buffers"]![0]!["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(oversizedIndexBuffer);
        oversizedIndex["bufferViews"]![1]!["byteLength"] = 12;
        oversizedIndex["accessors"]![1]!["componentType"] = 5125;
        string oversizedIndexPath = Path.Combine(directory, "oversized-index.gltf");
        await File.WriteAllTextAsync(oversizedIndexPath, oversizedIndex.ToJsonString());
        try
        {
            await importer.Import(oversizedIndexPath);
            throw new Exception("Out-of-range glTF index was accepted.");
        }
        catch (InvalidDataException)
        {
            Check(true, "Rejects glTF indices larger than the supported range");
        }
        foreach (bool vertexAccessor in new[] { true, false })
        {
            JsonNode invalidAccessor = JsonNode.Parse(gltfJson)!;
            JsonNode primitive = invalidAccessor["meshes"]![0]!["primitives"]![0]!;
            if (vertexAccessor) primitive["attributes"]!["POSITION"] = int.MaxValue;
            else primitive["indices"] = int.MaxValue;
            string invalidAccessorPath = Path.Combine(directory, "invalid-accessor.gltf");
            await File.WriteAllTextAsync(invalidAccessorPath, invalidAccessor.ToJsonString());
            try
            {
                await importer.Import(invalidAccessorPath);
                throw new Exception("Out-of-range glTF accessor was accepted.");
            }
            catch (InvalidDataException)
            {
                Check(true, "Rejects out-of-range glTF " + (vertexAccessor ? "vertex" : "index") + " accessor");
            }
        }
        JsonNode repeatedNodes = JsonNode.Parse(gltfJson)!;
        repeatedNodes["nodes"]!.AsArray().Add(new JsonObject { ["children"] = new JsonArray(2) });
        repeatedNodes["nodes"]!.AsArray().Add(new JsonObject());
        var manyRoots = new JsonArray();
        for (int i = 0; i <= 50_000; i++) manyRoots.Add(1);
        repeatedNodes["scenes"]![0]!["nodes"] = manyRoots;
        string repeatedPath = Path.Combine(directory, "repeated-nodes.gltf");
        await File.WriteAllTextAsync(repeatedPath, repeatedNodes.ToJsonString());
        try
        {
            await importer.Import(repeatedPath);
            throw new Exception("Excessive glTF node traversal was accepted.");
        }
        catch (InvalidDataException error) when (error.Message.Contains("лимит обхода", StringComparison.Ordinal))
        {
            Check(true, "Rejects excessive glTF node traversal");
        }
        string gltfHtml = await File.ReadAllTextAsync(gltfWallpaper.File);
        int gltfMeshStart = gltfHtml.IndexOf("const mesh=", StringComparison.Ordinal) + "const mesh=".Length;
        int gltfMeshEnd = gltfHtml.IndexOf(",groups=", gltfMeshStart, StringComparison.Ordinal);
        using JsonDocument gltfMeshJson = JsonDocument.Parse(gltfHtml[gltfMeshStart..gltfMeshEnd]);
        float[] gltfMeshValues = gltfMeshJson.RootElement.EnumerateArray().Select(value => value.GetSingle()).ToArray();
        bool gltfNodeScaleApplied = gltfMeshValues.Length >= 33 &&
            Math.Abs(gltfMeshValues[0] + 1) < 0.001f &&
            Math.Abs(gltfMeshValues[11] - 1) < 0.001f &&
            Math.Abs(gltfMeshValues[1] + 0.5f) < 0.001f;
        Check(gltfHtml.Contains("WebGL 2", StringComparison.Ordinal) &&
            gltfHtml.Contains("drawArrays(gl.TRIANGLES", StringComparison.Ordinal) &&
            gltfHtml.Contains("data:image/png;base64,", StringComparison.Ordinal) && gltfNodeScaleApplied,
            "glTF 2.0 static triangle imports with its node scale applied in the WebGL 2 renderer");


        string glbJson = JsonSerializer.Serialize(new
        {
            asset = new { version = "2.0" },
            buffers = new[] { new { byteLength = 42 } },
            bufferViews = new[]
            {
                new { buffer = 0, byteOffset = 0, byteLength = 36 },
                new { buffer = 0, byteOffset = 36, byteLength = 6 }
            },
            accessors = new[]
            {
                new { bufferView = 0, componentType = 5126, count = 3, type = "VEC3" },
                new { bufferView = 1, componentType = 5123, count = 3, type = "SCALAR" }
            },
            meshes = new[] { new { primitives = new[] { new { attributes = new { POSITION = 0 }, indices = 1, mode = 4 } } } },
            nodes = new[] { new { mesh = 0, scale = new[] { 2, 1, 1 } } },
            scenes = new[] { new { nodes = new[] { 0 } } },
            scene = 0
        });
        byte[] glbJsonBytes = Encoding.UTF8.GetBytes(glbJson);
        int jsonChunkLength = (glbJsonBytes.Length + 3) & ~3;
        int binChunkLength = (gltfBuffer.Length + 3) & ~3;
        byte[] glbBytes = new byte[12 + 8 + jsonChunkLength + 8 + binChunkLength];
        BinaryPrimitives.WriteUInt32LittleEndian(glbBytes.AsSpan(0, 4), 0x46546C67);
        BinaryPrimitives.WriteUInt32LittleEndian(glbBytes.AsSpan(4, 4), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(glbBytes.AsSpan(8, 4), (uint)glbBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(glbBytes.AsSpan(12, 4), (uint)jsonChunkLength);
        BinaryPrimitives.WriteUInt32LittleEndian(glbBytes.AsSpan(16, 4), 0x4E4F534A);
        glbJsonBytes.CopyTo(glbBytes, 20);
        Array.Fill(glbBytes, (byte)0x20, 20 + glbJsonBytes.Length, jsonChunkLength - glbJsonBytes.Length);
        int binHeader = 20 + jsonChunkLength;
        BinaryPrimitives.WriteUInt32LittleEndian(glbBytes.AsSpan(binHeader, 4), (uint)binChunkLength);
        BinaryPrimitives.WriteUInt32LittleEndian(glbBytes.AsSpan(binHeader + 4, 4), 0x004E4942);
        gltfBuffer.CopyTo(glbBytes, binHeader + 8);
        string glbPath = Path.Combine(directory, "triangle.glb");
        await File.WriteAllBytesAsync(glbPath, glbBytes);
        Wallpaper glbWallpaper = await importer.Import(glbPath);
        ExportVisualFixture("glb-static", glbWallpaper);
        string glbHtml = await File.ReadAllTextAsync(glbWallpaper.File);
        int glbMeshStart = glbHtml.IndexOf("const mesh=", StringComparison.Ordinal) + "const mesh=".Length;
        int glbMeshEnd = glbHtml.IndexOf(",groups=", glbMeshStart, StringComparison.Ordinal);
        using JsonDocument glbMeshJson = JsonDocument.Parse(glbHtml[glbMeshStart..glbMeshEnd]);
        float[] glbMeshValues = glbMeshJson.RootElement.EnumerateArray().Select(value => value.GetSingle()).ToArray();
        bool glbNodeScaleApplied = glbMeshValues.Length >= 33 &&
            Math.Abs(glbMeshValues[0] + 1) < 0.001f &&
            Math.Abs(glbMeshValues[11] - 1) < 0.001f &&
            Math.Abs(glbMeshValues[1] + 0.5f) < 0.001f;
        Check(glbHtml.Contains("WebGL 2", StringComparison.Ordinal) &&
            glbHtml.Contains("drawArrays(gl.TRIANGLES", StringComparison.Ordinal) && glbNodeScaleApplied,
            "GLB v2 binary chunk imports with its node scale applied in the WebGL 2 renderer");
        foreach (uint invalidLength in new[] { (uint)int.MaxValue, uint.MaxValue })
        {
            byte[] malformedGlb = (byte[])glbBytes.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(malformedGlb.AsSpan(12, 4), invalidLength);
            string malformedPath = Path.Combine(directory, "malformed.glb");
            await File.WriteAllBytesAsync(malformedPath, malformedGlb);
            try
            {
                await importer.Import(malformedPath);
                throw new Exception("Malformed GLB was accepted.");
            }
            catch (InvalidDataException)
            {
                Check(true, "Rejects GLB chunk length " + invalidLength + " outside the file");
            }
        }


        string gltfArchive = Path.Combine(directory, "gltf-external.zip");
        string externalGltf = JsonSerializer.Serialize(new
        {
            asset = new { version = "2.0" },
            buffers = new[] { new { byteLength = 42, uri = "mesh.bin" } },
            bufferViews = new[]
            {
                new { buffer = 0, byteOffset = 0, byteLength = 36 },
                new { buffer = 0, byteOffset = 36, byteLength = 6 }
            },
            accessors = new[]
            {
                new { bufferView = 0, componentType = 5126, count = 3, type = "VEC3" },
                new { bufferView = 1, componentType = 5123, count = 3, type = "SCALAR" }
            },
            meshes = new[] { new { primitives = new[] { new { attributes = new { POSITION = 0 }, indices = 1, mode = 4 } } } }
        });
        using (ZipArchive gltfZipArchive = ZipFile.Open(gltfArchive, ZipArchiveMode.Create))
        {
            await using (Stream entry = gltfZipArchive.CreateEntry("triangle.gltf").Open())
            {
                byte[] json = Encoding.UTF8.GetBytes(externalGltf);
                await entry.WriteAsync(json);
            }
            await using (Stream entry = gltfZipArchive.CreateEntry("mesh.bin").Open())
                await entry.WriteAsync(gltfBuffer);
        }
        Wallpaper archivedGltf = await importer.Import(gltfArchive);
        string archivedGltfHtml = await File.ReadAllTextAsync(archivedGltf.File);
        Check(archivedGltfHtml.Contains("WebGL 2", StringComparison.Ordinal) &&
            archivedGltfHtml.Contains("drawArrays(gl.TRIANGLES", StringComparison.Ordinal),
            "ZIP project resolves safe relative glTF buffer resources");

        string unsafeMaterial = Path.Combine(directory, "unsafe-texture.mtl");
        string unsafeModel = Path.Combine(directory, "unsafe-texture.obj");
        await File.WriteAllTextAsync(unsafeMaterial, "newmtl bad\nmap_Kd ../outside.png\n");
        await File.WriteAllTextAsync(unsafeModel, "mtllib unsafe-texture.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
        try
        {
            await importer.Import(unsafeModel);
            Check(false, "Rejects MTL textures that escape the model directory");
        }
        catch (InvalidDataException)
        {
            Check(true, "Rejects MTL textures that escape the model directory");
        }

        string invalidUv = Path.Combine(directory, "invalid-uv.obj");
        await File.WriteAllTextAsync(invalidUv, "v 0 0 0\nv 1 0 0\nv 0 1 0\nvt 0 0\nf 1/1 2/2 3/1\n");
        try
        {
            await importer.Import(invalidUv);
            Check(false, "Rejects OBJ faces that reference missing UV coordinates");
        }
        catch (InvalidDataException)
        {
            Check(true, "Rejects OBJ faces that reference missing UV coordinates");
        }

        string archive = Path.Combine(directory, "obj-project.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("models/mesh.obj").Open()))
                writer.Write("mtllib mesh.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 0 1\nusemtl painted\nf 1/1 2/2 3/3\n");
            using (var writer = new StreamWriter(zip.CreateEntry("models/mesh.mtl").Open()))
                writer.Write("newmtl painted\nmap_Kd albedo.png\n");
            using (var texture = zip.CreateEntry("models/albedo.png").Open())
                await texture.WriteAsync(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFElEQVR4nGP8ryHyn4GBgYGJAQoAIsMCPoVXKDMAAAAASUVORK5CYII="));
        }
        Wallpaper archived = await importer.Import(archive);
        string archivedHtml = await File.ReadAllTextAsync(archived.File);
        Check(archivedHtml.Contains("drawArrays(gl.TRIANGLES", StringComparison.Ordinal) &&
            archivedHtml.Contains("data:image/png;base64,", StringComparison.Ordinal),
            "ZIP projects resolve adjacent OBJ, MTL and embedded texture assets into a 3D scene");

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
    private static void ExportVisualFixture(string name, Wallpaper wallpaper)
    {
        string? output = Environment.GetEnvironmentVariable("LIVEDESK_VISUAL_FIXTURES");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        File.Copy(wallpaper.File, Path.Combine(output, name + ".html"), overwrite: true);
    }
}
