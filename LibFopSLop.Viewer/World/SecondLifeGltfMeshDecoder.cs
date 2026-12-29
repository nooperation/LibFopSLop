using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;

namespace LibFopSLop.Avalonia.World
{
    public static class SecondLifeGltfMeshDecoder
    {
        private const int MaximumAssetBytes = 32 * 1024 * 1024;
        private const int MaximumBufferCount = 8;
        private const int MaximumImageCount = 128;
        private const int MaximumMaterialCount = 128;
        private const int MaximumVertices = 250_000;
        private const int MaximumSkinCount = 128;
        private const int MaximumSkinJoints = 256;
        private const int MaximumAnimationChannels = 1024;

        private static readonly Matrix4x4 s_gltfToSecondLife = Matrix4x4.CreateRotationX(MathF.PI / 2);

        public static WorldSurfaceMaterial DecodeMaterial(ReadOnlySpan<byte> asset)
        {
            if (asset.Length > MaximumAssetBytes)
            {
                throw new FormatException("GltfAssetLimitExceeded");
            }

            using var document = JsonDocument.Parse(asset.ToArray());
            var materials = ReadMaterials(document.RootElement);
            return materials.Count > 0 ? ToMaterialAssetSemantics(materials[0]) : throw new FormatException("GltfMaterialMissing");
        }

        /// <summary>
        /// A Second Life material asset is read like LLGLTFMaterial::setFromModel
        /// (llgltfmaterial.cpp:239-283): four texture slots on UV set 0, the occlusion slot is the
        /// metallic-roughness (ORM) texture's red channel, normal scale, occlusion strength and
        /// KHR_materials_unlit are not read, and alpha cutoff, metallic and roughness are clamped to
        /// 0..1. Imported glTF meshes keep the full glTF reading.
        /// </summary>
        internal static WorldSurfaceMaterial ToMaterialAssetSemantics(WorldSurfaceMaterial material)
        {
            return material with
            {
                TextureCoordinateSet = 0,
                NormalTextureCoordinateSet = 0,
                PbrMetallicRoughnessTextureCoordinateSet = 0,
                PbrEmissiveTextureCoordinateSet = 0,
                OcclusionTextureId = Guid.Empty,
                OcclusionTextureTransform = null,
                OcclusionTextureCoordinateSet = 0,
                OcclusionStrength = 1,
                NormalScale = 1,
                IsUnlit = false,
                AlphaCutoff = Math.Clamp(float.IsFinite(material.AlphaCutoff) ? material.AlphaCutoff : 0.5f, 0, 1),
                Metallic = Math.Clamp(float.IsFinite(material.Metallic) ? material.Metallic : 1, 0, 1),
                Roughness = Math.Clamp(float.IsFinite(material.Roughness) ? material.Roughness : 1, 0, 1),
            };
        }

        public static IReadOnlyList<Guid> ReadBufferAssetIds(ReadOnlySpan<byte> asset)
        {
            if (asset.Length > MaximumAssetBytes)
            {
                throw new FormatException("GltfAssetLimitExceeded");
            }

            using var document = JsonDocument.Parse(asset.ToArray());
            if (document.RootElement.TryGetProperty("buffers", out var bufferArray) == false)
            {
                return Array.Empty<Guid>();
            }

            if (bufferArray.ValueKind != JsonValueKind.Array || bufferArray.GetArrayLength() > MaximumBufferCount)
            {
                throw new FormatException("GltfBufferListInvalid");
            }

            var bufferIds = new List<Guid>(bufferArray.GetArrayLength());
            var totalBufferBytes = 0L;
            foreach (var buffer in bufferArray.EnumerateArray())
            {
                if (buffer.TryGetProperty("uri", out var uriElement) == false
                    || uriElement.ValueKind != JsonValueKind.String
                    || Guid.TryParse(uriElement.GetString(), out var bufferId) == false
                    || bufferId == Guid.Empty)
                {
                    throw new FormatException("GltfBufferUriInvalid");
                }

                var byteLength = GetInt32(buffer, "byteLength");
                totalBufferBytes += byteLength;
                if (byteLength < 0 || totalBufferBytes > MaximumAssetBytes)
                {
                    throw new FormatException("GltfBufferLimitExceeded");
                }

                bufferIds.Add(bufferId);
            }

            return bufferIds;
        }

        public static IReadOnlyList<Guid> ReadImageAssetIds(ReadOnlySpan<byte> asset)
        {
            if (asset.Length > MaximumAssetBytes)
            {
                throw new FormatException("GltfAssetLimitExceeded");
            }

            using var document = JsonDocument.Parse(asset.ToArray());
            var images = GetOptionalArray(document.RootElement, "images");
            if (images.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<Guid>();
            }

            if (images.GetArrayLength() > MaximumImageCount)
            {
                throw new FormatException("GltfImageListInvalid");
            }

            var imageIds = new HashSet<Guid>();
            foreach (var image in images.EnumerateArray())
            {
                if (image.ValueKind == JsonValueKind.Object
                    && image.TryGetProperty("uri", out var uriElement) == true
                    && uriElement.ValueKind == JsonValueKind.String
                    && Guid.TryParse(uriElement.GetString(), out var imageId) == true
                    && imageId != Guid.Empty)
                {
                    imageIds.Add(imageId);
                }
            }

            return imageIds.OrderBy(imageId => imageId).ToArray();
        }

        public static WorldObjectMesh Decode(ReadOnlySpan<byte> asset, IReadOnlyList<byte[]> buffers)
        {
            ArgumentNullException.ThrowIfNull(buffers);
            if (asset.Length > MaximumAssetBytes || buffers.Count > MaximumBufferCount)
            {
                throw new FormatException("GltfAssetLimitExceeded");
            }

            using var document = JsonDocument.Parse(asset.ToArray());
            var root = document.RootElement;
            var bufferList = buffers.ToArray();
            var totalBufferBytes = bufferList.Sum(buffer => (long)buffer.Length);
            if (totalBufferBytes > MaximumAssetBytes)
            {
                throw new FormatException("GltfBufferLimitExceeded");
            }

            ValidateBuffers(root, bufferList);
            var vertices = new List<WorldVertexData>();
            var indices = new List<uint>();
            var materialSlots = new List<int>();
            var materials = ReadMaterials(root).ToList();
            var declaredMaterialCount = materials.Count;
            var meshes = GetArray(root, "meshes");
            var nodes = root.TryGetProperty("nodes", out var nodeArray) == true && nodeArray.ValueKind == JsonValueKind.Array
                ? nodeArray
                : default;
            var roots = GetSceneRoots(root, nodes);
            var hasSceneDefinition = root.TryGetProperty("scenes", out var sceneArray) == true && sceneArray.ValueKind == JsonValueKind.Array;
            var skins = ReadSkins(root, bufferList);
            var globalNodeTransforms = nodes.ValueKind == JsonValueKind.Array
                ? ComputeGlobalNodeTransforms(nodes)
                : Array.Empty<Matrix4x4>();
            var bindings = nodes.ValueKind == JsonValueKind.Array && HasAnimations(root) ? new VertexBindingCollector() : null;

            if (roots.Count == 0 && nodes.ValueKind != JsonValueKind.Array && hasSceneDefinition == false)
            {
                for (var meshIndex = 0; meshIndex < meshes.GetArrayLength(); meshIndex++)
                {
                    AddMesh(meshes[meshIndex], Matrix4x4.Identity, root, bufferList, vertices, indices, materialSlots, materials, declaredMaterialCount);
                }
            }
            else
            {
                var pendingNodes = new Stack<(int Index, Matrix4x4 ParentTransform)>();
                for (var index = roots.Count - 1; index >= 0; index--)
                {
                    pendingNodes.Push((roots[index], Matrix4x4.Identity));
                }

                var visited = new HashSet<int>();
                while (pendingNodes.TryPop(out var pending))
                {
                    if (pending.Index < 0 || pending.Index >= nodes.GetArrayLength() || visited.Add(pending.Index) == false)
                    {
                        throw new FormatException("GltfNodeHierarchyInvalid");
                    }

                    var node = nodes[pending.Index];
                    var transform = ReadNodeTransform(node) * pending.ParentTransform;
                    if (node.TryGetProperty("mesh", out var meshElement) == true)
                    {
                        var meshIndex = meshElement.GetInt32();
                        if (meshIndex < 0 || meshIndex >= meshes.GetArrayLength())
                        {
                            throw new FormatException("GltfNodeMeshInvalid");
                        }

                        var skin = ReadNodeSkin(node, skins);
                        var skinIndex = skin is null ? -1 : node.GetProperty("skin").GetInt32();
                        AddMesh(
                            meshes[meshIndex],
                            transform,
                            root,
                            bufferList,
                            vertices,
                            indices,
                            materialSlots,
                            materials,
                            declaredMaterialCount,
                            skin,
                            globalNodeTransforms,
                            new VertexBinding(bindings, pending.Index, skinIndex));
                    }

                    if (node.TryGetProperty("children", out var children) == true)
                    {
                        if (children.ValueKind != JsonValueKind.Array)
                        {
                            throw new FormatException("GltfNodeChildrenInvalid");
                        }

                        for (var index = children.GetArrayLength() - 1; index >= 0; index--)
                        {
                            pendingNodes.Push((children[index].GetInt32(), transform));
                        }
                    }
                }
            }

            if (vertices.Count == 0 || indices.Count < 3)
            {
                throw new FormatException("GltfContainsNoTriangleGeometry");
            }

            var positions = vertices.Select(vertex => vertex.Position).ToArray();
            var normals = vertices.Select(vertex => vertex.Normal).ToArray();
            var textureCoordinates = vertices.Select(vertex => vertex.TextureCoordinate).ToArray();
            var textureCoordinates1 = vertices.Select(vertex => vertex.TextureCoordinate1).ToArray();
            var textureCoordinates2 = vertices.Select(vertex => vertex.TextureCoordinate2).ToArray();
            var textureCoordinates3 = vertices.Select(vertex => vertex.TextureCoordinate3).ToArray();
            var vertexColors = vertices.Select(vertex => vertex.Color).ToArray();
            SecondLifeAssetMeshDecoder.FillMissingNormals(positions, normals, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(indices));
            var animation = bindings is null ? null : ReadAnimation(root, nodes, bufferList, skins, bindings, indices);
            return new WorldObjectMesh(positions, normals, textureCoordinates, indices.ToArray())
            {
                GltfAnimation = animation,
                TextureCoordinates1 = textureCoordinates1,
                TextureCoordinates2 = textureCoordinates2,
                TextureCoordinates3 = textureCoordinates3,
                VertexColors = vertexColors,
                MaterialSlots = materialSlots.ToArray(),
                Materials = materials.AsReadOnly(),
            };
        }

        private static IReadOnlyList<WorldSurfaceMaterial> ReadMaterials(JsonElement root)
        {
            var materialArray = GetOptionalArray(root, "materials");
            if (materialArray.ValueKind != JsonValueKind.Array || materialArray.GetArrayLength() == 0)
            {
                return Array.Empty<WorldSurfaceMaterial>();
            }

            if (materialArray.GetArrayLength() > MaximumMaterialCount)
            {
                throw new FormatException("GltfMaterialListInvalid");
            }

            var images = GetOptionalArray(root, "images");
            var textures = GetOptionalArray(root, "textures");
            if ((images.ValueKind == JsonValueKind.Array && images.GetArrayLength() > MaximumImageCount)
                || (textures.ValueKind == JsonValueKind.Array && textures.GetArrayLength() > MaximumImageCount))
            {
                throw new FormatException("GltfTextureListInvalid");
            }

            var materials = new WorldSurfaceMaterial[materialArray.GetArrayLength()];
            for (var index = 0; index < materials.Length; index++)
            {
                materials[index] = ReadMaterial(root, materialArray[index]);
            }

            return Array.AsReadOnly(materials);
        }

        private static WorldSurfaceMaterial ReadMaterial(JsonElement root, JsonElement material)
        {
            if (material.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException("GltfMaterialInvalid");
            }

            var pbr = material.TryGetProperty("pbrMetallicRoughness", out var pbrElement) == true
                ? pbrElement
                : default;
            if (pbr.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object))
            {
                throw new FormatException("GltfPbrMaterialInvalid");
            }

            var baseColor = ReadOptionalVector4(pbr, "baseColorFactor", Vector4.One);
            var emissiveColor = ReadOptionalVector3(material, "emissiveFactor", Vector3.Zero);
            var alphaMode = material.TryGetProperty("alphaMode", out var alphaModeElement) == true
                && alphaModeElement.ValueKind == JsonValueKind.String
                ? alphaModeElement.GetString() switch
                {
                    "MASK" => WorldAlphaMode.Mask,
                    "BLEND" => WorldAlphaMode.Blend,
                    _ => WorldAlphaMode.Opaque,
                }
                : WorldAlphaMode.Opaque;
            var baseColorTexture = pbr.ValueKind == JsonValueKind.Object
                && pbr.TryGetProperty("baseColorTexture", out var baseColorInfo) == true
                ? ReadTextureId(root, baseColorInfo)
                : Guid.Empty;
            var baseColorTransform = pbr.ValueKind == JsonValueKind.Object
                && pbr.TryGetProperty("baseColorTexture", out baseColorInfo) == true
                ? ReadTextureTransform(baseColorInfo)
                : WorldTextureTransform.Identity;

            return new WorldSurfaceMaterial
            {
                TextureId = baseColorTexture,
                Color = baseColor,
                AutoDetectAlpha = false,
                ColorFactorsAreLinear = true,
                // Geometry stores SL-style UVs; convert before the glTF transform, then sample top-down rows.
                FlipTextureV = false,
                FlipTextureInputV = true,
                UsesCenteredTextureTransform = false,
                TextureScale = baseColorTransform.Scale,
                TextureOffset = baseColorTransform.Offset,
                TextureRotation = baseColorTransform.Rotation,
                TextureCoordinateSet = pbr.ValueKind == JsonValueKind.Object
                    ? ReadOptionalTextureCoordinateSet(pbr, "baseColorTexture")
                    : 0,
                NormalTextureId = ReadOptionalTextureId(root, material, "normalTexture"),
                NormalTextureTransform = ReadOptionalTextureTransform(material, "normalTexture"),
                NormalTextureCoordinateSet = ReadOptionalTextureCoordinateSet(material, "normalTexture"),
                NormalScale = material.TryGetProperty("normalTexture", out var normalTexture) == true
                    && normalTexture.ValueKind == JsonValueKind.Object
                    ? Math.Max(ReadOptionalFloat(normalTexture, "scale", 1), 0)
                    : 1,
                PbrMetallicRoughnessTextureId = pbr.ValueKind == JsonValueKind.Object
                    ? ReadOptionalTextureId(root, pbr, "metallicRoughnessTexture")
                    : Guid.Empty,
                PbrMetallicRoughnessTextureTransform = pbr.ValueKind == JsonValueKind.Object
                    ? ReadOptionalTextureTransform(pbr, "metallicRoughnessTexture")
                    : null,
                PbrMetallicRoughnessTextureCoordinateSet = pbr.ValueKind == JsonValueKind.Object
                    ? ReadOptionalTextureCoordinateSet(pbr, "metallicRoughnessTexture")
                    : 0,
                PbrEmissiveTextureId = ReadOptionalTextureId(root, material, "emissiveTexture"),
                PbrEmissiveTextureTransform = ReadOptionalTextureTransform(material, "emissiveTexture"),
                PbrEmissiveTextureCoordinateSet = ReadOptionalTextureCoordinateSet(material, "emissiveTexture"),
                OcclusionTextureId = ReadOptionalTextureId(root, material, "occlusionTexture"),
                OcclusionTextureTransform = ReadOptionalTextureTransform(material, "occlusionTexture"),
                OcclusionTextureCoordinateSet = ReadOptionalTextureCoordinateSet(material, "occlusionTexture"),
                OcclusionStrength = material.TryGetProperty("occlusionTexture", out var occlusionTexture) == true
                    && occlusionTexture.ValueKind == JsonValueKind.Object
                    ? Math.Clamp(ReadOptionalFloat(occlusionTexture, "strength", 1), 0, 1)
                    : 1,
                Metallic = pbr.ValueKind == JsonValueKind.Object ? ReadOptionalFloat(pbr, "metallicFactor", 1) : 1,
                Roughness = pbr.ValueKind == JsonValueKind.Object ? ReadOptionalFloat(pbr, "roughnessFactor", 1) : 1,
                EmissiveColor = emissiveColor,
                AlphaMode = alphaMode,
                AlphaCutoff = ReadOptionalFloat(material, "alphaCutoff", 0.5f),
                DoubleSided = material.TryGetProperty("doubleSided", out var doubleSided) == true
                    && doubleSided.ValueKind == JsonValueKind.True,
                IsUnlit = material.TryGetProperty("extensions", out var extensions) == true
                    && extensions.ValueKind == JsonValueKind.Object
                    && extensions.TryGetProperty("KHR_materials_unlit", out _),
            };
        }

        private static Guid ReadOptionalTextureId(JsonElement root, JsonElement material, string propertyName)
        {
            return material.TryGetProperty(propertyName, out var textureInfo) == true
                ? ReadTextureId(root, textureInfo)
                : Guid.Empty;
        }

        private static WorldTextureTransform? ReadOptionalTextureTransform(JsonElement material, string propertyName)
        {
            return material.TryGetProperty(propertyName, out var textureInfo) == true
                ? ReadTextureTransform(textureInfo)
                : WorldTextureTransform.Identity;
        }

        private static int ReadOptionalTextureCoordinateSet(JsonElement material, string propertyName)
        {
            if (material.ValueKind != JsonValueKind.Object
                || material.TryGetProperty(propertyName, out var textureInfo) == false)
            {
                return 0;
            }

            if (textureInfo.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException("GltfTextureInfoInvalid");
            }

            var coordinateSet = textureInfo.TryGetProperty("texCoord", out var coordinateSetElement) == true
                ? ReadTextureCoordinateSetValue(coordinateSetElement)
                : 0;
            if (textureInfo.TryGetProperty("extensions", out var extensions) == true
                && extensions.ValueKind == JsonValueKind.Object
                && extensions.TryGetProperty("KHR_texture_transform", out var transform) == true
                && transform.ValueKind == JsonValueKind.Object
                && transform.TryGetProperty("texCoord", out var transformCoordinateSet) == true)
            {
                coordinateSet = ReadTextureCoordinateSetValue(transformCoordinateSet);
            }

            if (coordinateSet is < 0 or > 3)
            {
                throw new FormatException("GltfTextureCoordinateSetUnsupported");
            }

            return coordinateSet;
        }

        private static int ReadTextureCoordinateSetValue(JsonElement value)
        {
            if (value.TryGetInt32(out var coordinateSet) == false)
            {
                throw new FormatException("GltfTextureCoordinateSetInvalid");
            }

            return coordinateSet;
        }

        private static Guid ReadTextureId(JsonElement root, JsonElement textureInfo)
        {
            if (textureInfo.ValueKind != JsonValueKind.Object
                || textureInfo.TryGetProperty("index", out var indexElement) == false
                || indexElement.TryGetInt32(out var textureIndex) == false)
            {
                return Guid.Empty;
            }

            var textures = GetOptionalArray(root, "textures");
            if (textures.ValueKind != JsonValueKind.Array || textureIndex < 0 || textureIndex >= textures.GetArrayLength())
            {
                return Guid.Empty;
            }

            var texture = textures[textureIndex];
            if (texture.ValueKind != JsonValueKind.Object
                || texture.TryGetProperty("source", out var sourceElement) == false
                || sourceElement.TryGetInt32(out var sourceIndex) == false)
            {
                return Guid.Empty;
            }

            var images = GetOptionalArray(root, "images");
            if (images.ValueKind != JsonValueKind.Array || sourceIndex < 0 || sourceIndex >= images.GetArrayLength())
            {
                return Guid.Empty;
            }

            var image = images[sourceIndex];
            if (image.ValueKind != JsonValueKind.Object
                || image.TryGetProperty("uri", out var uriElement) == false
                || uriElement.ValueKind != JsonValueKind.String
                || Guid.TryParse(uriElement.GetString(), out var assetId) == false
                || assetId == Guid.Empty)
            {
                return Guid.Empty;
            }

            return assetId;
        }

        private static WorldTextureTransform ReadTextureTransform(JsonElement textureInfo)
        {
            if (textureInfo.TryGetProperty("extensions", out var extensions) == false
                || extensions.ValueKind != JsonValueKind.Object
                || extensions.TryGetProperty("KHR_texture_transform", out var transform) == false
                || transform.ValueKind != JsonValueKind.Object)
            {
                return WorldTextureTransform.Identity;
            }

            var scale = transform.TryGetProperty("scale", out var scaleElement) == true
                ? ReadFloatArray(scaleElement, 2)
                : [1f, 1f];
            var offset = transform.TryGetProperty("offset", out var offsetElement) == true
                ? ReadFloatArray(offsetElement, 2)
                : [0f, 0f];
            var rotation = transform.TryGetProperty("rotation", out var rotationElement) == true
                ? ReadFiniteFloat(rotationElement, "GltfTextureRotationInvalid")
                : 0f;
            return new WorldTextureTransform(new Vector2(scale[0], scale[1]), new Vector2(offset[0], offset[1]), rotation);
        }

        private static Vector4 ReadOptionalVector4(JsonElement element, string propertyName, Vector4 defaultValue)
        {
            if (element.ValueKind != JsonValueKind.Object || element.TryGetProperty(propertyName, out var value) == false)
            {
                return defaultValue;
            }

            var components = ReadFloatArray(value, 4);
            return new Vector4(components[0], components[1], components[2], components[3]);
        }

        private static Vector3 ReadOptionalVector3(JsonElement element, string propertyName, Vector3 defaultValue)
        {
            if (element.TryGetProperty(propertyName, out var value) == false)
            {
                return defaultValue;
            }

            var components = ReadFloatArray(value, 3);
            return new Vector3(components[0], components[1], components[2]);
        }

        private static float ReadOptionalFloat(JsonElement element, string propertyName, float defaultValue)
        {
            if (element.TryGetProperty(propertyName, out var value) == false)
            {
                return defaultValue;
            }

            return ReadFiniteFloat(value, "GltfMaterialScalarInvalid");
        }

        private static float ReadFiniteFloat(JsonElement value, string errorCode)
        {
            if (value.ValueKind != JsonValueKind.Number
                || value.TryGetSingle(out var number) == false
                || float.IsFinite(number) == false)
            {
                throw new FormatException(errorCode);
            }

            return number;
        }

        private static JsonElement GetOptionalArray(JsonElement element, string propertyName)
        {
            if (element.ValueKind != JsonValueKind.Object || element.TryGetProperty(propertyName, out var array) == false)
            {
                return default;
            }

            if (array.ValueKind != JsonValueKind.Array)
            {
                throw new FormatException("GltfArrayInvalid");
            }

            return array;
        }

        private static void ValidateBuffers(JsonElement root, IReadOnlyList<byte[]> buffers)
        {
            if (root.TryGetProperty("buffers", out var bufferArray) == false
                || bufferArray.ValueKind != JsonValueKind.Array
                || bufferArray.GetArrayLength() != buffers.Count)
            {
                throw new FormatException("GltfBufferCountMismatch");
            }

            for (var index = 0; index < buffers.Count; index++)
            {
                var expectedLength = GetInt32(bufferArray[index], "byteLength");
                if (expectedLength < 0 || expectedLength > buffers[index].Length)
                {
                    throw new FormatException("GltfBufferLengthInvalid");
                }
            }
        }

        private static List<int> GetSceneRoots(JsonElement root, JsonElement nodes)
        {
            if (root.TryGetProperty("scenes", out var scenes) == true)
            {
                if (scenes.ValueKind != JsonValueKind.Array)
                {
                    throw new FormatException("GltfSceneListInvalid");
                }

                if (scenes.GetArrayLength() == 0)
                {
                    return [];
                }

                var sceneIndex = root.TryGetProperty("scene", out var sceneElement) == true ? sceneElement.GetInt32() : 0;
                if (sceneIndex < 0 || sceneIndex >= scenes.GetArrayLength())
                {
                    throw new FormatException("GltfSceneIndexInvalid");
                }

                return ReadIntegerArray(scenes[sceneIndex], "nodes");
            }

            if (nodes.ValueKind != JsonValueKind.Array || nodes.GetArrayLength() == 0)
            {
                return [];
            }

            var childIndices = new HashSet<int>();
            foreach (var node in nodes.EnumerateArray())
            {
                if (node.TryGetProperty("children", out var children) == false)
                {
                    continue;
                }

                foreach (var child in children.EnumerateArray())
                {
                    childIndices.Add(child.GetInt32());
                }
            }

            return Enumerable.Range(0, nodes.GetArrayLength()).Where(index => childIndices.Contains(index) == false).ToList();
        }

        private static GltfSkin?[] ReadSkins(JsonElement root, IReadOnlyList<byte[]> buffers)
        {
            var skins = GetOptionalArray(root, "skins");
            if (skins.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<GltfSkin?>();
            }

            if (skins.GetArrayLength() > MaximumSkinCount)
            {
                throw new FormatException("GltfSkinListInvalid");
            }

            var result = new GltfSkin?[skins.GetArrayLength()];
            for (var index = 0; index < result.Length; index++)
            {
                var skin = skins[index];
                if (skin.ValueKind != JsonValueKind.Object)
                {
                    throw new FormatException("GltfSkinInvalid");
                }

                var joints = ReadIntegerArray(skin, "joints");
                if (joints.Count is 0 or > MaximumSkinJoints)
                {
                    throw new FormatException("GltfSkinJointLimitExceeded");
                }

                Matrix4x4[] inverseBindMatrices;
                if (skin.TryGetProperty("inverseBindMatrices", out var inverseBindElement) == true)
                {
                    inverseBindMatrices = ReadMatrixAccessor(root, buffers, inverseBindElement.GetInt32());
                    if (inverseBindMatrices.Length < joints.Count)
                    {
                        throw new FormatException("GltfSkinInverseBindMatrixCountMismatch");
                    }
                }
                else
                {
                    inverseBindMatrices = Enumerable.Repeat(Matrix4x4.Identity, joints.Count).ToArray();
                }

                result[index] = new GltfSkin(joints.ToArray(), inverseBindMatrices);
            }

            return result;
        }

        private static GltfSkin? ReadNodeSkin(JsonElement node, IReadOnlyList<GltfSkin?> skins)
        {
            if (node.TryGetProperty("skin", out var skinElement) == false)
            {
                return null;
            }

            var skinIndex = skinElement.GetInt32();
            if (skinIndex < 0 || skinIndex >= skins.Count || skins[skinIndex] is not { } skin)
            {
                throw new FormatException("GltfNodeSkinInvalid");
            }

            return skin;
        }

        private static Matrix4x4[] ComputeGlobalNodeTransforms(JsonElement nodes)
        {
            var count = nodes.GetArrayLength();
            var transforms = new Matrix4x4[count];
            var computed = new bool[count];
            var visiting = new bool[count];
            var parents = Enumerable.Repeat(-1, count).ToArray();
            for (var index = 0; index < count; index++)
            {
                if (nodes[index].TryGetProperty("children", out var children) == false)
                {
                    continue;
                }

                if (children.ValueKind != JsonValueKind.Array)
                {
                    throw new FormatException("GltfNodeChildrenInvalid");
                }

                foreach (var child in children.EnumerateArray())
                {
                    var childIndex = child.GetInt32();
                    if (childIndex < 0 || childIndex >= count)
                    {
                        throw new FormatException("GltfNodeHierarchyInvalid");
                    }

                    parents[childIndex] = index;
                }
            }

            for (var index = 0; index < count; index++)
            {
                Compute(index);
            }

            return transforms;

            Matrix4x4 Compute(int index)
            {
                if (computed[index] == true)
                {
                    return transforms[index];
                }
                if (visiting[index] == true)
                {
                    throw new FormatException("GltfNodeHierarchyInvalid");
                }

                visiting[index] = true;
                var local = ReadNodeTransform(nodes[index]);
                transforms[index] = parents[index] < 0 ? local : local * Compute(parents[index]);
                visiting[index] = false;
                computed[index] = true;
                return transforms[index];
            }
        }

        private static void AddMesh(
            JsonElement mesh,
            Matrix4x4 nodeTransform,
            JsonElement root,
            IReadOnlyList<byte[]> buffers,
            List<WorldVertexData> vertices,
            List<uint> indices,
            List<int> materialSlots,
            List<WorldSurfaceMaterial> materials,
            int declaredMaterialCount,
            GltfSkin? skin = null,
            IReadOnlyList<Matrix4x4>? globalNodeTransforms = null,
            VertexBinding binding = default)
        {
            if (mesh.TryGetProperty("primitives", out var primitives) == false || primitives.ValueKind != JsonValueKind.Array)
            {
                throw new FormatException("GltfMeshPrimitivesMissing");
            }

            var transform = nodeTransform * s_gltfToSecondLife;
            Matrix4x4.Invert(transform, out var inverseTransform);
            var normalTransform = Matrix4x4.Transpose(inverseTransform);
            var nodeTransforms = globalNodeTransforms ?? Array.Empty<Matrix4x4>();
            foreach (var primitive in primitives.EnumerateArray())
            {
                var mode = primitive.TryGetProperty("mode", out var modeElement) == true ? modeElement.GetInt32() : 4;
                if (mode is not (4 or 5 or 6))
                {
                    continue;
                }

                if (primitive.TryGetProperty("attributes", out var attributes) == false
                    || attributes.TryGetProperty("POSITION", out var positionAccessorElement) == false)
                {
                    throw new FormatException("GltfPositionAccessorMissing");
                }

                var sourcePositions = ReadVector3Accessor(root, buffers, positionAccessorElement.GetInt32(), "VEC3");
                if (vertices.Count + sourcePositions.Length > MaximumVertices)
                {
                    throw new FormatException("GltfVertexLimitExceeded");
                }

                var sourceNormals = attributes.TryGetProperty("NORMAL", out var normalAccessorElement) == true
                    ? ReadVector3Accessor(root, buffers, normalAccessorElement.GetInt32(), "VEC3", allowNormalizedInteger: true)
                    : Array.Empty<Vector3>();
                var sourceTextureCoordinates = attributes.TryGetProperty("TEXCOORD_0", out var textureAccessorElement) == true
                    ? ReadVector2Accessor(root, buffers, textureAccessorElement.GetInt32())
                    : Array.Empty<Vector2>();
                var sourceTextureCoordinates1 = attributes.TryGetProperty("TEXCOORD_1", out var textureAccessor1Element) == true
                    ? ReadVector2Accessor(root, buffers, textureAccessor1Element.GetInt32())
                    : Array.Empty<Vector2>();
                var sourceTextureCoordinates2 = attributes.TryGetProperty("TEXCOORD_2", out var textureAccessor2Element) == true
                    ? ReadVector2Accessor(root, buffers, textureAccessor2Element.GetInt32())
                    : Array.Empty<Vector2>();
                var sourceTextureCoordinates3 = attributes.TryGetProperty("TEXCOORD_3", out var textureAccessor3Element) == true
                    ? ReadVector2Accessor(root, buffers, textureAccessor3Element.GetInt32())
                    : Array.Empty<Vector2>();
                var sourceColors = attributes.TryGetProperty("COLOR_0", out var colorAccessorElement) == true
                    ? ReadColorAccessor(root, buffers, colorAccessorElement.GetInt32())
                    : Array.Empty<Vector4>();
                var sourceJoints = skin is not null && attributes.TryGetProperty("JOINTS_0", out var jointsAccessorElement) == true
                    ? ReadVector4Accessor(root, buffers, jointsAccessorElement.GetInt32(), joints: true)
                    : Array.Empty<Vector4>();
                var sourceWeights = skin is not null && attributes.TryGetProperty("WEIGHTS_0", out var weightsAccessorElement) == true
                    ? ReadVector4Accessor(root, buffers, weightsAccessorElement.GetInt32(), joints: false)
                    : Array.Empty<Vector4>();
                if ((sourceJoints.Length > 0 && sourceJoints.Length != sourcePositions.Length)
                    || (sourceWeights.Length > 0 && sourceWeights.Length != sourcePositions.Length)
                    || (sourceJoints.Length != sourceWeights.Length)
                    || (sourceNormals.Length > 0 && sourceNormals.Length != sourcePositions.Length)
                    || (sourceTextureCoordinates.Length > 0 && sourceTextureCoordinates.Length != sourcePositions.Length)
                    || (sourceTextureCoordinates1.Length > 0 && sourceTextureCoordinates1.Length != sourcePositions.Length)
                    || (sourceTextureCoordinates2.Length > 0 && sourceTextureCoordinates2.Length != sourcePositions.Length)
                    || (sourceTextureCoordinates3.Length > 0 && sourceTextureCoordinates3.Length != sourcePositions.Length)
                    || (sourceColors.Length > 0 && sourceColors.Length != sourcePositions.Length))
                {
                    throw new FormatException("GltfAttributeCountMismatch");
                }

                var primitiveIndices = primitive.TryGetProperty("indices", out var indexAccessorElement) == true
                    ? ReadIndexAccessor(root, buffers, indexAccessorElement.GetInt32())
                    : Enumerable.Range(0, sourcePositions.Length).Select(index => checked((uint)index)).ToArray();
                if (primitiveIndices.Length < 3 || (mode == 4 && primitiveIndices.Length % 3 != 0))
                {
                    throw new FormatException("GltfTriangleIndexCountInvalid");
                }

                foreach (var index in primitiveIndices)
                {
                    if (index >= sourcePositions.Length)
                    {
                        throw new FormatException("GltfIndexOutOfRange");
                    }
                }

                primitiveIndices = ExpandTriangleIndices(primitiveIndices, mode);
                var firstVertex = checked((uint)vertices.Count);
                int materialSlot;
                if (primitive.TryGetProperty("material", out var materialElement) == true)
                {
                    if (materialElement.TryGetInt32(out materialSlot) == false || materialSlot < 0 || materialSlot >= declaredMaterialCount)
                    {
                        throw new FormatException("GltfMaterialIndexInvalid");
                    }
                }
                else
                {
                    materialSlot = declaredMaterialCount;
                    if (materials.Count == declaredMaterialCount)
                    {
                        materials.Add(new WorldSurfaceMaterial
                        {
                            AutoDetectAlpha = false,
                            ColorFactorsAreLinear = true,
                            UsesCenteredTextureTransform = false,
                            FlipTextureV = false,
                            FlipTextureInputV = true,
                            Metallic = 1,
                        });
                    }
                }

                // Vertices without authored normals must not be shared across faces.
                var vertexCount = sourceNormals.Length == 0 ? primitiveIndices.Length : sourcePositions.Length;
                if ((long)vertices.Count + vertexCount > MaximumVertices)
                {
                    throw new FormatException("GltfVertexLimitExceeded");
                }

                var faceNormal = Vector3.Zero;
                for (var outputIndex = 0; outputIndex < vertexCount; outputIndex++)
                {
                    var index = sourceNormals.Length == 0 ? checked((int)primitiveIndices[outputIndex]) : outputIndex;
                    if (sourceNormals.Length == 0 && outputIndex % 3 == 0)
                    {
                        var a = sourcePositions[checked((int)primitiveIndices[outputIndex])];
                        var b = sourcePositions[checked((int)primitiveIndices[outputIndex + 1])];
                        var c = sourcePositions[checked((int)primitiveIndices[outputIndex + 2])];
                        faceNormal = Vector3.Cross(b - a, c - a);
                        if (faceNormal.LengthSquared() > 0)
                        {
                            faceNormal = Vector3.Normalize(faceNormal);
                        }
                    }

                    var vertexTransform = transform;
                    var vertexNormalTransform = normalTransform;
                    if (sourceJoints.Length > 0)
                    {
                        var skinMatrix = ComputeSkinMatrix(sourceJoints[index], sourceWeights[index], skin!, nodeTransforms);
                        vertexTransform = skinMatrix * s_gltfToSecondLife;
                        vertexNormalTransform = Matrix4x4.Invert(vertexTransform, out var inverseVertexTransform) == true
                            ? Matrix4x4.Transpose(inverseVertexTransform)
                            : normalTransform;
                    }

                    var position = Vector3.Transform(sourcePositions[index], vertexTransform);
                    var sourceNormal = sourceNormals.Length == 0 ? faceNormal : sourceNormals[index];
                    var normal = Vector3.TransformNormal(sourceNormal, vertexNormalTransform);
                    var textureCoordinate = sourceTextureCoordinates.Length == 0
                        ? Vector2.Zero
                        : new Vector2(sourceTextureCoordinates[index].X, 1 - sourceTextureCoordinates[index].Y);
                    var textureCoordinate1 = sourceTextureCoordinates1.Length == 0
                        ? Vector2.Zero
                        : new Vector2(sourceTextureCoordinates1[index].X, 1 - sourceTextureCoordinates1[index].Y);
                    var textureCoordinate2 = sourceTextureCoordinates2.Length == 0
                        ? Vector2.Zero
                        : new Vector2(sourceTextureCoordinates2[index].X, 1 - sourceTextureCoordinates2[index].Y);
                    var textureCoordinate3 = sourceTextureCoordinates3.Length == 0
                        ? Vector2.Zero
                        : new Vector2(sourceTextureCoordinates3[index].X, 1 - sourceTextureCoordinates3[index].Y);
                    vertices.Add(new WorldVertexData(
                        position,
                        normal,
                        textureCoordinate,
                        textureCoordinate1,
                        textureCoordinate2,
                        textureCoordinate3,
                        sourceColors.Length > 0 ? sourceColors[index] : Vector4.One));
                    binding.Collector?.Add(
                        sourcePositions[index],
                        sourceNormal,
                        binding.Node,
                        sourceJoints.Length > 0 ? binding.Skin : -1,
                        sourceJoints.Length > 0 ? sourceJoints[index] : Vector4.Zero,
                        sourceWeights.Length > 0 ? sourceWeights[index] : Vector4.Zero);
                    materialSlots.Add(materialSlot);
                }

                for (var index = 0; index < primitiveIndices.Length; index++)
                {
                    indices.Add(firstVertex + (sourceNormals.Length == 0 ? (uint)index : primitiveIndices[index]));
                }
            }
        }

        private static uint[] ExpandTriangleIndices(uint[] indices, int mode)
        {
            if (mode == 4)
            {
                return indices;
            }

            var triangles = new uint[checked((indices.Length - 2) * 3)];
            for (var triangle = 0; triangle < indices.Length - 2; triangle++)
            {
                var offset = triangle * 3;
                triangles[offset] = mode == 6 ? indices[0] : indices[triangle];
                triangles[offset + 1] = indices[triangle + 1];
                triangles[offset + 2] = indices[triangle + 2];
                if (mode == 5 && triangle % 2 != 0)
                {
                    (triangles[offset + 1], triangles[offset + 2]) = (triangles[offset + 2], triangles[offset + 1]);
                }
            }

            return triangles;
        }

        private static bool HasAnimations(JsonElement root)
        {
            return root.TryGetProperty("animations", out var animations) == true
                && animations.ValueKind == JsonValueKind.Array
                && animations.GetArrayLength() > 0;
        }

        /// <summary>
        /// Reads the first animation, which is the one the viewer plays (GLTFAnimationIndex defaults to 0).
        /// An invalid animation leaves the asset static rather than discarding its geometry.
        /// </summary>
        private static WorldGltfAnimation? ReadAnimation(
            JsonElement root,
            JsonElement nodes,
            IReadOnlyList<byte[]> buffers,
            IReadOnlyList<GltfSkin?> skins,
            VertexBindingCollector bindings,
            IReadOnlyList<uint> indices)
        {
            try
            {
                var animation = root.GetProperty("animations")[0];
                var samplerElements = GetArray(animation, "samplers");
                var channelElements = GetArray(animation, "channels");
                if (channelElements.GetArrayLength() > MaximumAnimationChannels || samplerElements.GetArrayLength() > MaximumAnimationChannels)
                {
                    return null;
                }

                var nodeCount = nodes.GetArrayLength();
                var samplers = new List<WorldGltfSampler>();
                foreach (var samplerElement in samplerElements.EnumerateArray())
                {
                    samplers.Add(ReadSampler(root, buffers, samplerElement));
                }

                var channels = new List<WorldGltfChannel>();
                foreach (var channelElement in channelElements.EnumerateArray())
                {
                    var samplerIndex = GetInt32(channelElement, "sampler");
                    if (samplerIndex < 0 || samplerIndex >= samplers.Count
                        || channelElement.TryGetProperty("target", out var target) == false
                        || target.TryGetProperty("node", out var nodeElement) == false)
                    {
                        continue;
                    }

                    var path = GetString(target, "path") switch
                    {
                        "translation" => WorldGltfAnimationPath.Translation,
                        "rotation" => WorldGltfAnimationPath.Rotation,
                        "scale" => WorldGltfAnimationPath.Scale,
                        _ => (WorldGltfAnimationPath?)null,
                    };
                    var node = nodeElement.GetInt32();
                    var expectedComponents = path == WorldGltfAnimationPath.Rotation ? 4 : 3;
                    if (path is null || node < 0 || node >= nodeCount || samplers[samplerIndex].Components != expectedComponents)
                    {
                        continue;
                    }

                    channels.Add(new WorldGltfChannel(node, path.Value, samplerIndex));
                }

                if (channels.Count == 0)
                {
                    return null;
                }

                var skinBindings = new List<WorldGltfSkinBinding>();
                foreach (var skin in skins)
                {
                    if (skin is null || skin.Joints.Any(joint => joint < 0 || joint >= nodeCount))
                    {
                        return null;
                    }

                    skinBindings.Add(new WorldGltfSkinBinding(skin.Joints, skin.InverseBindMatrices));
                }

                return new WorldGltfAnimation(
                    ReadAnimationNodes(nodes),
                    samplers,
                    channels,
                    skinBindings,
                    bindings.ToBindings(),
                    indices,
                    s_gltfToSecondLife);
            }
            catch (Exception exception) when (exception is FormatException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException)
            {
                return null;
            }
        }

        private static WorldGltfSampler ReadSampler(JsonElement root, IReadOnlyList<byte[]> buffers, JsonElement sampler)
        {
            var times = ReadFloatAccessor(root, buffers, GetInt32(sampler, "input"), out var timeComponents);
            var values = ReadFloatAccessor(root, buffers, GetInt32(sampler, "output"), out var components);
            var interpolation = sampler.TryGetProperty("interpolation", out var interpolationElement) == false
                ? WorldGltfInterpolation.Linear
                : interpolationElement.GetString() switch
                {
                    "STEP" => WorldGltfInterpolation.Step,
                    "CUBICSPLINE" => WorldGltfInterpolation.CubicSpline,
                    _ => WorldGltfInterpolation.Linear,
                };
            var keysPerTime = interpolation == WorldGltfInterpolation.CubicSpline ? 3 : 1;
            if (timeComponents != 1 || times.Length == 0 || values.Length != times.Length * components * keysPerTime)
            {
                throw new FormatException("GltfAnimationSamplerInvalid");
            }

            for (var index = 1; index < times.Length; index++)
            {
                if (times[index] < times[index - 1])
                {
                    throw new FormatException("GltfAnimationTimesInvalid");
                }
            }

            return new WorldGltfSampler(times, values, components, interpolation);
        }

        private static float[] ReadFloatAccessor(JsonElement root, IReadOnlyList<byte[]> buffers, int accessorIndex, out int components)
        {
            var accessor = GetAccessor(root, buffers, accessorIndex);
            components = accessor.Type switch
            {
                "SCALAR" => 1,
                "VEC3" => 3,
                "VEC4" => 4,
                _ => throw new FormatException("GltfAnimationAccessorInvalid"),
            };
            if (accessor.ComponentType != 5126 && accessor.Normalized == false)
            {
                throw new FormatException("GltfAnimationAccessorInvalid");
            }

            var componentSize = ComponentSize(accessor.ComponentType);
            var values = new float[accessor.Count * components];
            for (var index = 0; index < accessor.Count; index++)
            {
                var offset = accessor.Offset + index * accessor.Stride;
                for (var component = 0; component < components; component++)
                {
                    values[index * components + component] = ReadComponent(accessor, offset + component * componentSize);
                }
            }

            return values;
        }

        private static WorldGltfNode[] ReadAnimationNodes(JsonElement nodes)
        {
            var count = nodes.GetArrayLength();
            var parents = Enumerable.Repeat(-1, count).ToArray();
            for (var index = 0; index < count; index++)
            {
                if (nodes[index].TryGetProperty("children", out var children) == true)
                {
                    foreach (var child in children.EnumerateArray())
                    {
                        parents[child.GetInt32()] = index;
                    }
                }
            }

            var result = new WorldGltfNode[count];
            for (var index = 0; index < count; index++)
            {
                var node = nodes[index];
                var rest = ReadNodeTransform(node);
                if (Matrix4x4.Decompose(rest, out var scale, out var rotation, out var translation) == false)
                {
                    scale = Vector3.One;
                    rotation = Quaternion.Identity;
                    translation = rest.Translation;
                }

                result[index] = new WorldGltfNode(parents[index], rest, translation, rotation, scale);
            }

            return result;
        }

        private static Matrix4x4 ReadNodeTransform(JsonElement node)
        {
            if (node.TryGetProperty("matrix", out var matrixElement) == true)
            {
                var matrix = ReadFloatArray(matrixElement, 16);
                return new Matrix4x4(
                    matrix[0], matrix[1], matrix[2], matrix[3],
                    matrix[4], matrix[5], matrix[6], matrix[7],
                    matrix[8], matrix[9], matrix[10], matrix[11],
                    matrix[12], matrix[13], matrix[14], matrix[15]);
            }

            var translation = node.TryGetProperty("translation", out var translationElement) == true
                ? ReadFloatArray(translationElement, 3)
                : [0f, 0f, 0f];
            var scale = node.TryGetProperty("scale", out var scaleElement) == true
                ? ReadFloatArray(scaleElement, 3)
                : [1f, 1f, 1f];
            var rotation = node.TryGetProperty("rotation", out var rotationElement) == true
                ? ReadFloatArray(rotationElement, 4)
                : [0f, 0f, 0f, 1f];
            var quaternion = new Quaternion(rotation[0], rotation[1], rotation[2], rotation[3]);
            if (quaternion.LengthSquared() < 0.000001f)
            {
                throw new FormatException("GltfNodeRotationInvalid");
            }

            return Matrix4x4.CreateScale(scale[0], scale[1], scale[2])
                * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(quaternion))
                * Matrix4x4.CreateTranslation(translation[0], translation[1], translation[2]);
        }

        private static Vector3[] ReadVector3Accessor(
            JsonElement root,
            IReadOnlyList<byte[]> buffers,
            int accessorIndex,
            string expectedType,
            bool allowNormalizedInteger = false)
        {
            var accessor = GetAccessor(root, buffers, accessorIndex);
            var isNormalizedInteger = accessor.Normalized == true && (accessor.ComponentType is 5120 or 5122);
            if (accessor.Type != expectedType
                || (accessor.ComponentType != 5126 && (allowNormalizedInteger == false || isNormalizedInteger == false)))
            {
                throw new FormatException("GltfVector3AccessorInvalid");
            }

            var values = new Vector3[accessor.Count];
            var componentSize = ComponentSize(accessor.ComponentType);
            for (var index = 0; index < values.Length; index++)
            {
                var offset = accessor.Offset + index * accessor.Stride;
                values[index] = new Vector3(
                    ReadComponent(accessor, offset),
                    ReadComponent(accessor, offset + componentSize),
                    ReadComponent(accessor, offset + componentSize * 2));
            }

            return values;
        }

        private static Vector2[] ReadVector2Accessor(JsonElement root, IReadOnlyList<byte[]> buffers, int accessorIndex)
        {
            var accessor = GetAccessor(root, buffers, accessorIndex);
            if (accessor.Type != "VEC2"
                || accessor.ComponentType is not (5126 or 5121 or 5123)
                || (accessor.ComponentType != 5126 && accessor.Normalized == false))
            {
                throw new FormatException("GltfVector2AccessorInvalid");
            }

            var values = new Vector2[accessor.Count];
            for (var index = 0; index < values.Length; index++)
            {
                var offset = accessor.Offset + index * accessor.Stride;
                values[index] = new Vector2(ReadComponent(accessor, offset), ReadComponent(accessor, offset + ComponentSize(accessor.ComponentType)));
            }

            return values;
        }

        private static Vector4[] ReadColorAccessor(JsonElement root, IReadOnlyList<byte[]> buffers, int accessorIndex)
        {
            var accessor = GetAccessor(root, buffers, accessorIndex);
            var validComponentType = accessor.ComponentType == 5126
                || (accessor.ComponentType is 5121 or 5123 && accessor.Normalized);
            if (accessor.Type is not ("VEC3" or "VEC4") || validComponentType == false)
            {
                throw new FormatException("GltfColorAccessorInvalid");
            }

            var values = new Vector4[accessor.Count];
            var componentSize = ComponentSize(accessor.ComponentType);
            for (var index = 0; index < values.Length; index++)
            {
                var offset = accessor.Offset + index * accessor.Stride;
                values[index] = new Vector4(
                    ReadComponent(accessor, offset),
                    ReadComponent(accessor, offset + componentSize),
                    ReadComponent(accessor, offset + componentSize * 2),
                    accessor.Type == "VEC4" ? ReadComponent(accessor, offset + componentSize * 3) : 1f);
            }

            return values;
        }

        private static Vector4[] ReadVector4Accessor(
            JsonElement root,
            IReadOnlyList<byte[]> buffers,
            int accessorIndex,
            bool joints)
        {
            var accessor = GetAccessor(root, buffers, accessorIndex);
            var validComponentType = joints
                ? accessor.ComponentType is 5121 or 5123
                : accessor.ComponentType == 5126
                    || ((accessor.ComponentType == 5121 || accessor.ComponentType == 5123) && accessor.Normalized == true);
            if (accessor.Type != "VEC4" || validComponentType == false)
            {
                throw new FormatException(joints ? "GltfJointAccessorInvalid" : "GltfWeightAccessorInvalid");
            }

            var values = new Vector4[accessor.Count];
            for (var index = 0; index < values.Length; index++)
            {
                var offset = accessor.Offset + index * accessor.Stride;
                values[index] = new Vector4(
                    ReadComponent(accessor, offset),
                    ReadComponent(accessor, offset + ComponentSize(accessor.ComponentType)),
                    ReadComponent(accessor, offset + ComponentSize(accessor.ComponentType) * 2),
                    ReadComponent(accessor, offset + ComponentSize(accessor.ComponentType) * 3));
            }

            return values;
        }

        private static Matrix4x4[] ReadMatrixAccessor(JsonElement root, IReadOnlyList<byte[]> buffers, int accessorIndex)
        {
            var accessor = GetAccessor(root, buffers, accessorIndex);
            if (accessor.Type != "MAT4" || accessor.ComponentType != 5126)
            {
                throw new FormatException("GltfMatrixAccessorInvalid");
            }

            var values = new Matrix4x4[accessor.Count];
            for (var index = 0; index < values.Length; index++)
            {
                var offset = accessor.Offset + index * accessor.Stride;
                values[index] = new Matrix4x4(
                    ReadFloat(accessor.Buffer, offset),
                    ReadFloat(accessor.Buffer, offset + 4),
                    ReadFloat(accessor.Buffer, offset + 8),
                    ReadFloat(accessor.Buffer, offset + 12),
                    ReadFloat(accessor.Buffer, offset + 16),
                    ReadFloat(accessor.Buffer, offset + 20),
                    ReadFloat(accessor.Buffer, offset + 24),
                    ReadFloat(accessor.Buffer, offset + 28),
                    ReadFloat(accessor.Buffer, offset + 32),
                    ReadFloat(accessor.Buffer, offset + 36),
                    ReadFloat(accessor.Buffer, offset + 40),
                    ReadFloat(accessor.Buffer, offset + 44),
                    ReadFloat(accessor.Buffer, offset + 48),
                    ReadFloat(accessor.Buffer, offset + 52),
                    ReadFloat(accessor.Buffer, offset + 56),
                    ReadFloat(accessor.Buffer, offset + 60));
            }

            return values;
        }

        private static Matrix4x4 ComputeSkinMatrix(
            Vector4 joints,
            Vector4 weights,
            GltfSkin skin,
            IReadOnlyList<Matrix4x4> globalNodeTransforms)
        {
            var skinMatrix = new Matrix4x4();
            var totalWeight = 0f;
            for (var index = 0; index < 4; index++)
            {
                var weight = Component(weights, index);
                if (weight <= 0)
                {
                    continue;
                }

                var joint = (int)MathF.Round(Component(joints, index));
                if (joint < 0 || joint >= skin.Joints.Length)
                {
                    throw new FormatException("GltfSkinJointIndexInvalid");
                }

                var nodeIndex = skin.Joints[joint];
                if (nodeIndex < 0 || nodeIndex >= globalNodeTransforms.Count)
                {
                    throw new FormatException("GltfSkinJointNodeInvalid");
                }

                skinMatrix += skin.InverseBindMatrices[joint] * globalNodeTransforms[nodeIndex] * weight;
                totalWeight += weight;
            }

            if (totalWeight <= 0)
            {
                return Matrix4x4.Identity;
            }

            return MathF.Abs(totalWeight - 1) > 0.0001f
                ? Matrix4x4.Multiply(skinMatrix, 1 / totalWeight)
                : skinMatrix;
        }

        private static float Component(Vector4 value, int index)
        {
            return index switch
            {
                0 => value.X,
                1 => value.Y,
                2 => value.Z,
                _ => value.W,
            };
        }

        private static uint[] ReadIndexAccessor(JsonElement root, IReadOnlyList<byte[]> buffers, int accessorIndex)
        {
            var accessor = GetAccessor(root, buffers, accessorIndex);
            if (accessor.Type != "SCALAR"
                || accessor.ComponentType is not (5121 or 5123 or 5125)
                || accessor.Normalized == true)
            {
                throw new FormatException("GltfIndexAccessorInvalid");
            }

            var indices = new uint[accessor.Count];
            for (var index = 0; index < indices.Length; index++)
            {
                var offset = accessor.Offset + index * accessor.Stride;
                indices[index] = accessor.ComponentType switch
                {
                    5121 => accessor.Buffer[offset],
                    5123 => BinaryPrimitives.ReadUInt16LittleEndian(accessor.Buffer.AsSpan(offset, 2)),
                    5125 => BinaryPrimitives.ReadUInt32LittleEndian(accessor.Buffer.AsSpan(offset, 4)),
                    _ => throw new FormatException("GltfIndexAccessorInvalid"),
                };
            }

            return indices;
        }

        private static AccessorData GetAccessor(JsonElement root, IReadOnlyList<byte[]> buffers, int accessorIndex)
        {
            var accessors = GetArray(root, "accessors");
            if (accessorIndex < 0 || accessorIndex >= accessors.GetArrayLength())
            {
                throw new FormatException("GltfAccessorIndexInvalid");
            }

            var accessor = accessors[accessorIndex];
            if (accessor.TryGetProperty("sparse", out _) == true)
            {
                throw new FormatException("GltfSparseAccessorUnsupported");
            }

            var viewIndex = GetInt32(accessor, "bufferView");
            var views = GetArray(root, "bufferViews");
            if (viewIndex < 0 || viewIndex >= views.GetArrayLength())
            {
                throw new FormatException("GltfBufferViewIndexInvalid");
            }

            var view = views[viewIndex];
            var bufferIndex = GetInt32(view, "buffer");
            if (bufferIndex < 0 || bufferIndex >= buffers.Count)
            {
                throw new FormatException("GltfBufferIndexInvalid");
            }

            var buffer = buffers[bufferIndex];
            var viewOffset = GetOptionalInt32(view, "byteOffset", 0);
            var viewLength = GetInt32(view, "byteLength");
            var accessorOffset = GetOptionalInt32(accessor, "byteOffset", 0);
            var count = GetInt32(accessor, "count");
            var componentType = GetInt32(accessor, "componentType");
            var type = GetString(accessor, "type");
            if (count > MaximumVertices)
            {
                throw new FormatException("GltfAccessorCountLimitExceeded");
            }

            var componentSize = ComponentSize(componentType);
            var componentCount = type switch
            {
                "SCALAR" => 1,
                "VEC2" => 2,
                "VEC3" => 3,
                "VEC4" => 4,
                "MAT4" => 16,
                _ => throw new FormatException("GltfAccessorTypeUnsupported"),
            };
            var elementSize = componentSize * componentCount;
            var stride = GetOptionalInt32(view, "byteStride", elementSize);
            var lastByte = (long)viewOffset + accessorOffset + (long)Math.Max(0, count - 1) * stride + elementSize;
            if (count <= 0 || stride < elementSize || viewOffset < 0 || accessorOffset < 0 || viewLength < 0
                || (long)viewOffset + viewLength > buffer.Length || lastByte > (long)viewOffset + viewLength)
            {
                throw new FormatException("GltfAccessorRangeInvalid");
            }

            return new AccessorData(
                buffer,
                checked(viewOffset + accessorOffset),
                stride,
                count,
                componentType,
                type,
                accessor.TryGetProperty("normalized", out var normalized) && normalized.ValueKind == JsonValueKind.True);
        }

        private static float ReadComponent(AccessorData accessor, int offset)
        {
            return accessor.ComponentType switch
            {
                5126 => ReadFloat(accessor.Buffer, offset),
                5120 when accessor.Normalized => Math.Max((sbyte)accessor.Buffer[offset] / 127f, -1f),
                5120 => (sbyte)accessor.Buffer[offset],
                5121 when accessor.Normalized => accessor.Buffer[offset] / 255f,
                5121 => accessor.Buffer[offset],
                5122 when accessor.Normalized => Math.Max(BinaryPrimitives.ReadInt16LittleEndian(accessor.Buffer.AsSpan(offset, 2)) / 32767f, -1f),
                5122 => BinaryPrimitives.ReadInt16LittleEndian(accessor.Buffer.AsSpan(offset, 2)),
                5123 when accessor.Normalized => BinaryPrimitives.ReadUInt16LittleEndian(accessor.Buffer.AsSpan(offset, 2)) / 65535f,
                5123 => BinaryPrimitives.ReadUInt16LittleEndian(accessor.Buffer.AsSpan(offset, 2)),
                _ => throw new FormatException("GltfTextureCoordinateComponentUnsupported"),
            };
        }

        private static int ComponentSize(int componentType)
        {
            return componentType switch
            {
                5120 or 5121 => 1,
                5122 or 5123 => 2,
                5125 or 5126 => 4,
                _ => throw new FormatException("GltfComponentTypeUnsupported"),
            };
        }

        private static float ReadFloat(byte[] buffer, int offset)
        {
            var value = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(offset, 4)));
            return float.IsFinite(value) == true ? value : throw new FormatException("GltfFloatValueInvalid");
        }

        private static List<int> ReadIntegerArray(JsonElement element, string propertyName)
        {
            if (element.TryGetProperty(propertyName, out var array) == false || array.ValueKind != JsonValueKind.Array)
            {
                throw new FormatException("GltfIntegerArrayMissing");
            }

            return array.EnumerateArray().Select(value => value.GetInt32()).ToList();
        }

        private static float[] ReadFloatArray(JsonElement element, int count)
        {
            if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() != count)
            {
                throw new FormatException("GltfTransformArrayInvalid");
            }

            var values = new float[count];
            for (var index = 0; index < count; index++)
            {
                values[index] = ReadFiniteFloat(element[index], "GltfTransformValueInvalid");
            }

            return values;
        }

        private static JsonElement GetArray(JsonElement element, string propertyName)
        {
            if (element.TryGetProperty(propertyName, out var array) == false || array.ValueKind != JsonValueKind.Array)
            {
                throw new FormatException("GltfArrayMissing");
            }

            return array;
        }

        private static int GetInt32(JsonElement element, string propertyName)
        {
            if (element.TryGetProperty(propertyName, out var value) == false || value.TryGetInt32(out var number) == false)
            {
                throw new FormatException("GltfIntegerMissing");
            }

            return number;
        }

        private static int GetOptionalInt32(JsonElement element, string propertyName, int defaultValue)
        {
            return element.TryGetProperty(propertyName, out var value) == false ? defaultValue : value.GetInt32();
        }

        private static string GetString(JsonElement element, string propertyName)
        {
            return element.TryGetProperty(propertyName, out var value) == false || value.ValueKind != JsonValueKind.String
                ? throw new FormatException("GltfStringMissing")
                : value.GetString()!;
        }

        private sealed record GltfSkin(int[] Joints, Matrix4x4[] InverseBindMatrices);

        private readonly record struct VertexBinding(VertexBindingCollector? Collector, int Node, int Skin);

        /// <summary>Source-space vertex inputs gathered in output vertex order for re-posing animated assets.</summary>
        private sealed class VertexBindingCollector
        {
            private readonly List<Vector3> _positions = [];
            private readonly List<Vector3> _normals = [];
            private readonly List<int> _nodes = [];
            private readonly List<int> _skins = [];
            private readonly List<Vector4> _joints = [];
            private readonly List<Vector4> _weights = [];

            public void Add(Vector3 position, Vector3 normal, int node, int skin, Vector4 joints, Vector4 weights)
            {
                _positions.Add(position);
                _normals.Add(normal);
                _nodes.Add(node);
                _skins.Add(skin);
                _joints.Add(joints);
                _weights.Add(weights);
            }

            public WorldGltfVertexBindings ToBindings()
            {
                return new WorldGltfVertexBindings(
                    _positions.ToArray(),
                    _normals.ToArray(),
                    _nodes.ToArray(),
                    _skins.ToArray(),
                    _joints.ToArray(),
                    _weights.ToArray());
            }
        }

        private readonly record struct AccessorData(
            byte[] Buffer,
            int Offset,
            int Stride,
            int Count,
            int ComponentType,
            string Type,
            bool Normalized);

        private readonly record struct WorldVertexData(
            Vector3 Position,
            Vector3 Normal,
            Vector2 TextureCoordinate,
            Vector2 TextureCoordinate1,
            Vector2 TextureCoordinate2,
            Vector2 TextureCoordinate3,
            Vector4 Color);
    }
}
