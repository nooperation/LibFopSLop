using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using LibFopSLop.Protocol;

namespace LibFopSLop.Client.Models
{
    /// <summary>
    /// glTF 2.0, as text or packed (.glb). Its y axis is up and Second Life's is z, so shapes are turned and placements
    /// follow (LLGLTFLoader, llgltfloader.cpp:74-83, 757-800); texture coordinates count from the other edge (:858).
    /// </summary>
    internal sealed class GltfModelReader
    {
        private const uint PackedMagic = 0x46546C67;
        private const uint TextChunk = 0x4E4F534A;
        private const uint BinaryChunk = 0x004E4942;

        // Row-vector form of the turn about x that takes y to z.
        private static readonly Matrix4x4 s_upright = new(1, 0, 0, 0, 0, 0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1);
        private static readonly Matrix4x4 s_uprightBack = Matrix4x4.Transpose(s_upright);

        private readonly JsonElement _root;
        private readonly byte[]? _packed;
        private readonly ModelFiles _files;
        private readonly Dictionary<int, byte[]> _buffers = [];
        private readonly HashSet<string> _notes = [];

        private GltfModelReader(JsonElement root, byte[]? packed, ModelFiles files)
        {
            _root = root;
            _packed = packed;
            _files = files;
        }

        public static ImportedModel Read(string name, byte[] bytes, ModelFiles files)
        {
            return Open(bytes, files, reader => reader.Read(name));
        }

        /// <summary>The materials alone, with all their pictures; the file needs no shapes.</summary>
        public static ImportedSurfaces ReadSurfaces(byte[] bytes, ModelFiles files)
        {
            return Open(bytes, files, static reader => reader.Surfaces());
        }

        private static T Open<T>(byte[] bytes, ModelFiles files, Func<GltfModelReader, T> read)
        {
            ReadOnlyMemory<byte> text = bytes;
            byte[]? packed = null;
            if (bytes.Length >= 12 && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == PackedMagic)
            {
                text = default;
                var offset = 12;
                while (offset + 8 <= bytes.Length)
                {
                    var length = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset)));
                    var kind = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4));
                    var chunk = bytes.AsMemory(offset + 8, length);
                    if (kind == TextChunk && text.IsEmpty)
                    {
                        text = chunk;
                    }
                    else if (kind == BinaryChunk && packed is null)
                    {
                        packed = chunk.ToArray();
                    }

                    offset += 8 + length;
                }
            }
            else if (text.Span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            {
                text = text[3..];
            }

            using var document = JsonDocument.Parse(text);
            return read(new GltfModelReader(document.RootElement, packed, files));
        }

        private ImportedSurfaces Surfaces()
        {
            var pictures = new Dictionary<int, ImportedPicture?>();
            var surfaces = Items("materials").Select(material =>
            {
                var metal = material.TryGetProperty("pbrMetallicRoughness", out var found) ? found : default;
                var packed = TextureIndex(metal, "metallicRoughnessTexture");
                var occlusion = TextureIndex(material, "occlusionTexture");
                return new ImportedSurface(Text(material, "name"))
                {
                    BaseColor = Numbers(metal, "baseColorFactor", 4) is { } color ? new Vector4(color[0], color[1], color[2], color[3]) : Vector4.One,
                    Metallic = Number(metal, "metallicFactor", 1),
                    Roughness = Number(metal, "roughnessFactor", 1),
                    Emissive = Numbers(material, "emissiveFactor", 3) is { } glow ? new Vector3(glow[0], glow[1], glow[2]) : Vector3.Zero,
                    AlphaMode = Text(material, "alphaMode") switch { "MASK" => PbrAlphaMode.Mask, "BLEND" => PbrAlphaMode.Blend, _ => PbrAlphaMode.Opaque },
                    AlphaCutoff = Number(material, "alphaCutoff", PbrMaterialOverride.DefaultAlphaCutoff),
                    DoubleSided = material.TryGetProperty("doubleSided", out var both) && both.ValueKind == JsonValueKind.True,
                    BaseColorPicture = Picture(TextureIndex(metal, "baseColorTexture")),
                    NormalPicture = Picture(TextureIndex(material, "normalTexture")),
                    MetallicRoughnessPicture = Picture(packed),
                    EmissivePicture = Picture(TextureIndex(material, "emissiveTexture")),
                    OcclusionPicture = occlusion == packed ? null : Picture(occlusion),
                    OcclusionIsPacked = occlusion is not null && occlusion == packed,
                };
            }).ToArray();
            var scene = Items("scenes").Select(static item => Text(item, "name")).FirstOrDefault();
            return new ImportedSurfaces(scene, surfaces) { Notes = [.. _notes] };

            int? TextureIndex(JsonElement parent, string name)
            {
                if (parent.ValueKind != JsonValueKind.Object || parent.TryGetProperty(name, out var reference) == false)
                {
                    return null;
                }

                if (reference.TryGetProperty("extensions", out var extensions) && extensions.TryGetProperty("KHR_texture_transform", out _))
                {
                    _notes.Add("Repeats and offsets of the pictures are left out; set them on the object.");
                }

                return Integer(reference, "index");
            }

            ImportedPicture? Picture(int? texture)
            {
                if (texture is not { } index)
                {
                    return null;
                }

                var stored = Items("textures").ElementAt(index);
                var source = Integer(stored, "source");
                if (source is null && stored.TryGetProperty("extensions", out var extensions) && extensions.TryGetProperty("EXT_texture_webp", out var other))
                {
                    source = Integer(other, "source");
                }

                if (source is not { } place)
                {
                    _notes.Add("A picture is stored in a way that cannot be read and is left out.");
                    return null;
                }

                if (pictures.TryGetValue(place, out var picture) == false)
                {
                    picture = Items("images").ElementAt(place) is var image && Image(image) is { } data ? new ImportedPicture(ImageName(image) ?? string.Empty, data) : null;
                    pictures[place] = picture;
                }

                return picture;
            }

            static float Number(JsonElement parent, string name, float usual)
            {
                return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && float.IsFinite(value.GetSingle()) ? value.GetSingle() : usual;
            }

            static float[]? Numbers(JsonElement parent, string name, int count)
            {
                if (parent.ValueKind != JsonValueKind.Object || parent.TryGetProperty(name, out var value) == false || value.GetArrayLength() != count)
                {
                    return null;
                }

                return [.. value.EnumerateArray().Select(static item => Math.Clamp(item.GetSingle(), 0, 1))];
            }
        }

        private ImportedModel Read(string name)
        {
            foreach (var extension in Items("extensionsRequired"))
            {
                if (extension.GetString() is "KHR_draco_mesh_compression" or "EXT_meshopt_compression")
                {
                    throw new ModelImportException("The model is stored compressed, which cannot be read. Export it without mesh compression.");
                }
            }

            var materials = Items("materials").Select(Material).ToList();
            var meshes = new List<ImportedMesh>();
            foreach (var mesh in Items("meshes"))
            {
                meshes.Add(new ImportedMesh(Text(mesh, "name") ?? $"{name} {meshes.Count + 1}", Geometry(mesh, materials, null)));
            }

            var instances = new List<ImportedInstance>();
            var nodes = Items("nodes").ToArray();
            var skins = Items("skins").ToArray();
            var worlds = Worlds(nodes, out var parents);
            var rigged = new Dictionary<(int Mesh, int Skin), (int Mesh, Matrix4x4 Place)>();
            var scenes = Items("scenes").ToArray();
            var roots = scenes.Length > 0
                ? Integers(scenes[Integer(_root, "scene") ?? 0], "nodes")
                : Enumerable.Range(0, nodes.Length).Except(nodes.SelectMany(node => Integers(node, "children"))).ToArray();
            foreach (var root in roots)
            {
                Visit(root, Matrix4x4.Identity, 0);
            }

            if (Items("animations").Any())
            {
                _notes.Add("Animations are left out.");
            }

            return new ImportedModel(name, materials, meshes, instances) { Notes = [.. _notes] };

            void Visit(int index, Matrix4x4 parent, int depth)
            {
                if (depth > nodes.Length)
                {
                    throw new FormatException("Nodes contain each other.");
                }

                var node = nodes[index];
                var transform = Transform(node) * parent;
                if (Integer(node, "mesh") is { } mesh && meshes[mesh].Geometry.TriangleCount > 0)
                {
                    var place = s_uprightBack * transform * s_upright;
                    if (Integer(node, "skin") is { } skin)
                    {
                        // A rigged shape stands where its bones put it, not where its node is.
                        if (rigged.TryGetValue((mesh, skin), out var made) == false)
                        {
                            var (rig, bound) = Rig(skins[skin], worlds, parents, transform);
                            made = (mesh, bound);
                            if (rig is not null)
                            {
                                made = (meshes.Count, bound * rig.Facing);
                                meshes.Add(new ImportedMesh(meshes[mesh].Name, Geometry(Items("meshes").ElementAt(mesh), materials, rig)) { Skin = rig.Skin });
                            }

                            rigged[(mesh, skin)] = made;
                        }

                        (mesh, place) = made;
                    }

                    instances.Add(new ImportedInstance(mesh, Text(node, "name") ?? meshes[mesh].Name, place));
                }

                foreach (var child in Integers(node, "children"))
                {
                    Visit(child, transform, depth + 1);
                }
            }
        }

        /// <summary>Where every node stands, and which node holds it (-1 for none).</summary>
        private static Matrix4x4[] Worlds(JsonElement[] nodes, out int[] parents)
        {
            var above = Enumerable.Repeat(-1, nodes.Length).ToArray();
            for (var index = 0; index < nodes.Length; index++)
            {
                foreach (var child in Integers(nodes[index], "children"))
                {
                    above[child] = index;
                }
            }

            parents = above;
            return [.. nodes.Select((node, index) =>
            {
                var world = Transform(node);
                var steps = 0;
                for (var up = above[index]; up >= 0; up = above[up])
                {
                    if (++steps > nodes.Length)
                    {
                        throw new FormatException("Nodes contain each other.");
                    }

                    world *= Transform(nodes[up]);
                }

                return world;
            })];
        }

        /// <summary>
        /// The bones of a skin, and the matrix that stands the shape where they hold it at rest. Without bones an avatar
        /// knows, only the matrix.
        /// </summary>
        private (ModelRig? Rig, Matrix4x4 Place) Rig(JsonElement skin, Matrix4x4[] worlds, int[] parents, Matrix4x4 node)
        {
            var nodes = Items("nodes").ToArray();
            var joints = Integers(skin, "joints");
            var stored = Integer(skin, "inverseBindMatrices") is { } accessor ? Accessor(accessor, 16) : null;
            if (joints.Length == 0 || (stored is not null && stored.Length < joints.Length * 16))
            {
                _notes.Add("The bones of the model are damaged. It is imported as it stands, without them.");
                return (null, s_uprightBack * node * s_upright);
            }

            // What each joint does to the shape at rest. Usually all do the same, as nothing is posed.
            var effects = joints.Select((joint, index) => (stored is null ? Matrix4x4.Identity : Inverse(index)) * worlds[joint]).ToArray();
            var size = Math.Max(1e-3f, new Vector3(effects[0].M11, effects[0].M12, effects[0].M13).Length());
            var common = effects.All(effect => ModelRig.IsNear(effect, effects[0], 2e-3f * Math.Max(1, size))) ? effects[0] : node;
            if (Matrix4x4.Invert(common * s_upright, out var back) == false)
            {
                (common, back) = (Matrix4x4.Identity, s_uprightBack);
            }

            var rig = ModelRig.Create([.. joints.Select((joint, index) =>
            {
                var pose = back * effects[index] * s_upright;
                var parent = parents[joint];
                while (parent >= 0 && Array.IndexOf(joints, parent) < 0)
                {
                    parent = parents[parent];
                }

                return new ModelRig.Joint(Text(nodes[joint], "name") ?? string.Empty, parent < 0 ? -1 : Array.IndexOf(joints, parent),
                    (worlds[joint] * s_upright).Translation, ModelRig.IsNear(pose, Matrix4x4.Identity, 1e-3f) ? Matrix4x4.Identity : pose);
            })], _notes);
            return (rig, s_uprightBack * common * s_upright);

            Matrix4x4 Inverse(int index)
            {
                var m = stored.AsSpan(index * 16, 16);
                return new Matrix4x4((float)m[0], (float)m[1], (float)m[2], (float)m[3], (float)m[4], (float)m[5], (float)m[6], (float)m[7],
                    (float)m[8], (float)m[9], (float)m[10], (float)m[11], (float)m[12], (float)m[13], (float)m[14], (float)m[15]);
            }
        }

        private ModelGeometry Geometry(JsonElement mesh, List<ImportedMaterial> materials, ModelRig? rig)
        {
            var faces = new SortedDictionary<int, ModelFaceBuilder>();
            foreach (var primitive in Items(mesh, "primitives"))
            {
                var mode = Integer(primitive, "mode") ?? 4;
                if (mode is not (4 or 5 or 6))
                {
                    _notes.Add("Loose points and lines are left out.");
                    continue;
                }

                if (primitive.TryGetProperty("targets", out _))
                {
                    _notes.Add("Shape keys are left out; the base shape is used.");
                }

                var attributes = primitive.GetProperty("attributes");
                var positions = Accessor(attributes.GetProperty("POSITION").GetInt32(), 3);
                var normals = attributes.TryGetProperty("NORMAL", out var normal) ? Accessor(normal.GetInt32(), 3) : null;
                var coordinates = attributes.TryGetProperty("TEXCOORD_0", out var coordinate) ? Accessor(coordinate.GetInt32(), 2) : null;
                var count = positions.Length / 3;
                var weights = rig is null ? null : Weights(attributes, count, rig);
                var indices = Integer(primitive, "indices") is { } accessor
                    ? [.. Accessor(accessor, 1, wide: true).Select(static value => (int)value)]
                    : Enumerable.Range(0, count).ToArray();
                var material = Integer(primitive, "material") ?? -1;
                if (material < 0)
                {
                    material = materials.IndexOf(ImportedMaterial.Default);
                    if (material < 0)
                    {
                        material = materials.Count;
                        materials.Add(ImportedMaterial.Default);
                    }
                }

                if (faces.TryGetValue(material, out var face) == false)
                {
                    face = new ModelFaceBuilder(material);
                    faces[material] = face;
                }

                if (mode == 4)
                {
                    for (var index = 0; index + 2 < indices.Length; index += 3)
                    {
                        face.AddTriangle(Corner(indices[index]), Corner(indices[index + 1]), Corner(indices[index + 2]));
                    }
                }
                else
                {
                    for (var index = 2; index < indices.Length; index++)
                    {
                        // A strip turns over with every triangle; a fan keeps its first corner.
                        var first = mode == 6 ? 0 : (index & 1) == 0 ? index - 2 : index - 1;
                        var second = mode == 6 || (index & 1) == 0 ? index - 1 : index - 2;
                        face.AddTriangle(Corner(indices[first]), Corner(indices[second]), Corner(indices[index]));
                    }
                }

                ModelCorner Corner(int index)
                {
                    var turned = normals is null ? Vector3.Zero : Turn(normals, index);
                    return new ModelCorner(Turn(positions, index),
                        turned.LengthSquared() > 0 ? Vector3.Normalize(turned) : Vector3.Zero,
                        coordinates is null ? Vector2.Zero : new Vector2((float)coordinates[index * 2], 1f - (float)coordinates[(index * 2) + 1]),
                        weights?[index] ?? default);
                }
            }

            return new ModelGeometry([.. faces.Values.SelectMany(static face => face.Build())]);
        }

        private ModelWeights[] Weights(JsonElement attributes, int count, ModelRig rig)
        {
            var shares = new List<(int Joint, float Share)>[count];
            for (var set = 0; attributes.TryGetProperty($"JOINTS_{set}", out var joints) && attributes.TryGetProperty($"WEIGHTS_{set}", out var weights); set++)
            {
                var numbers = Accessor(joints.GetInt32(), 4, wide: true);
                var amounts = Accessor(weights.GetInt32(), 4);
                for (var index = 0; index < count * 4; index++)
                {
                    if (amounts[index] > 0)
                    {
                        (shares[index / 4] ??= []).Add(((int)numbers[index], (float)amounts[index]));
                    }
                }
            }

            return [.. shares.Select(vertex => rig.Weigh(vertex ?? []))];
        }

        private static Vector3 Turn(double[] values, int index)
        {
            return new Vector3((float)values[index * 3], -(float)values[(index * 3) + 2], (float)values[(index * 3) + 1]);
        }

        private ImportedMaterial Material(JsonElement material)
        {
            var color = Vector4.One;
            JsonElement? texture = null;
            if (material.TryGetProperty("pbrMetallicRoughness", out var surface))
            {
                if (surface.TryGetProperty("baseColorFactor", out var factor))
                {
                    // Stored linear; a face colour is not.
                    color = new Vector4(Gamma(factor[0].GetSingle()), Gamma(factor[1].GetSingle()), Gamma(factor[2].GetSingle()), factor[3].GetSingle());
                }

                texture = surface.TryGetProperty("baseColorTexture", out var found) ? found : null;
            }

            var result = new ImportedMaterial(Text(material, "name") ?? "Material", color)
            {
                FullBright = material.TryGetProperty("extensions", out var extensions) && extensions.TryGetProperty("KHR_materials_unlit", out _),
            };
            if (material.TryGetProperty("normalTexture", out _) || surface.ValueKind == JsonValueKind.Object && surface.TryGetProperty("metallicRoughnessTexture", out _))
            {
                _notes.Add("Only the base colour texture is taken; normal, metal and roughness maps are left out.");
            }

            if (texture is not { } reference || Integer(Items("textures").ElementAt(reference.GetProperty("index").GetInt32()), "source") is not { } source)
            {
                return result;
            }

            var image = Items("images").ElementAt(source);
            return result with { ImageName = ImageName(image) ?? $"{result.Name} texture", Image = Image(image) };
        }

        private byte[]? Image(JsonElement image)
        {
            return Integer(image, "bufferView") is { } view ? View(view).Data.ToArray() : Text(image, "uri") is { } uri ? Resource(uri) : null;
        }

        private static string? ImageName(JsonElement image)
        {
            return Text(image, "name") ?? (Text(image, "uri") is { } uri && uri.StartsWith("data:", StringComparison.Ordinal) == false ? Path.GetFileName(uri) : null);
        }

        private static float Gamma(float linear)
        {
            linear = Math.Clamp(linear, 0, 1);
            return linear <= 0.0031308f ? linear * 12.92f : (1.055f * MathF.Pow(linear, 1 / 2.4f)) - 0.055f;
        }

        private static Matrix4x4 Transform(JsonElement node)
        {
            if (node.TryGetProperty("matrix", out var matrix))
            {
                // Columns one after the other are the rows of the row-vector form.
                var m = matrix.EnumerateArray().Select(static value => value.GetSingle()).ToArray();
                return new Matrix4x4(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
            }

            var scale = node.TryGetProperty("scale", out var s) ? new Vector3(s[0].GetSingle(), s[1].GetSingle(), s[2].GetSingle()) : Vector3.One;
            var rotation = node.TryGetProperty("rotation", out var r)
                ? Quaternion.Normalize(new Quaternion(r[0].GetSingle(), r[1].GetSingle(), r[2].GetSingle(), r[3].GetSingle()))
                : Quaternion.Identity;
            var translation = node.TryGetProperty("translation", out var t) ? new Vector3(t[0].GetSingle(), t[1].GetSingle(), t[2].GetSingle()) : Vector3.Zero;
            return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
        }

        /// <summary>The numbers of an accessor, <paramref name="width"/> to an element; whole numbers become fractions unless wide.</summary>
        private double[] Accessor(int index, int width, bool wide = false)
        {
            var accessor = Items("accessors").ElementAt(index);
            var stored = accessor.GetProperty("type").GetString() switch
            {
                "SCALAR" => 1,
                "VEC2" => 2,
                "VEC3" => 3,
                "VEC4" => 4,
                "MAT4" => 16,
                _ => throw new FormatException("An accessor has an unexpected type."),
            };
            if (stored != width)
            {
                throw new FormatException("An accessor has an unexpected type.");
            }

            var kind = accessor.GetProperty("componentType").GetInt32();
            var size = kind switch
            {
                5120 or 5121 => 1,
                5122 or 5123 => 2,
                5125 or 5126 => 4,
                _ => throw new FormatException("An accessor has an unknown number format."),
            };
            var count = accessor.GetProperty("count").GetInt32();
            var values = new double[checked(count * width)];
            var normalized = wide == false && accessor.TryGetProperty("normalized", out var flag) && flag.GetBoolean();
            if (Integer(accessor, "bufferView") is { } view)
            {
                var (data, stride) = View(view);
                Read(data.Span[(Integer(accessor, "byteOffset") ?? 0)..], stride == 0 ? size * width : stride, count, values, null);
            }

            if (accessor.TryGetProperty("sparse", out var sparse))
            {
                var places = sparse.GetProperty("indices");
                var replacements = sparse.GetProperty("values");
                var placeKind = places.GetProperty("componentType").GetInt32();
                var placeSize = placeKind == 5121 ? 1 : placeKind == 5123 ? 2 : 4;
                var placeData = View(places.GetProperty("bufferView").GetInt32()).Data.Span[(Integer(places, "byteOffset") ?? 0)..];
                var targets = new int[sparse.GetProperty("count").GetInt32()];
                for (var item = 0; item < targets.Length; item++)
                {
                    targets[item] = (int)Component(placeData[(item * placeSize)..], placeKind, false);
                }

                Read(View(replacements.GetProperty("bufferView").GetInt32()).Data.Span[(Integer(replacements, "byteOffset") ?? 0)..], size * width, targets.Length, values, targets);
            }

            return values;

            void Read(ReadOnlySpan<byte> data, int stride, int items, double[] output, int[]? places)
            {
                for (var item = 0; item < items; item++)
                {
                    for (var part = 0; part < width; part++)
                    {
                        output[((places is null ? item : places[item]) * width) + part] = Component(data[((item * stride) + (part * size))..], kind, normalized);
                    }
                }
            }
        }

        private static double Component(ReadOnlySpan<byte> data, int kind, bool normalized)
        {
            return kind switch
            {
                5120 => normalized ? Math.Max((sbyte)data[0] / 127.0, -1) : (sbyte)data[0],
                5121 => normalized ? data[0] / 255.0 : data[0],
                5122 => normalized ? Math.Max(BinaryPrimitives.ReadInt16LittleEndian(data) / 32767.0, -1) : BinaryPrimitives.ReadInt16LittleEndian(data),
                5123 => normalized ? BinaryPrimitives.ReadUInt16LittleEndian(data) / 65535.0 : BinaryPrimitives.ReadUInt16LittleEndian(data),
                5125 => BinaryPrimitives.ReadUInt32LittleEndian(data),
                _ => BinaryPrimitives.ReadSingleLittleEndian(data),
            };
        }

        private (ReadOnlyMemory<byte> Data, int Stride) View(int index)
        {
            var view = Items("bufferViews").ElementAt(index);
            var buffer = Buffer(view.GetProperty("buffer").GetInt32());
            return (buffer.AsMemory(Integer(view, "byteOffset") ?? 0, view.GetProperty("byteLength").GetInt32()), Integer(view, "byteStride") ?? 0);
        }

        private byte[] Buffer(int index)
        {
            if (_buffers.TryGetValue(index, out var bytes) == false)
            {
                bytes = Text(Items("buffers").ElementAt(index), "uri") is { } uri ? Resource(uri) : _packed;
                _buffers[index] = bytes ?? throw new ModelImportException("A data file of the model is missing. Keep the .bin file next to the .gltf file.");
            }

            return bytes;
        }

        private byte[]? Resource(string uri)
        {
            if (uri.StartsWith("data:", StringComparison.Ordinal) == false)
            {
                return _files.Read(uri);
            }

            var comma = uri.IndexOf(',');
            return uri[..comma].EndsWith(";base64", StringComparison.Ordinal)
                ? Convert.FromBase64String(uri[(comma + 1)..])
                : throw new FormatException("Embedded data is in an unknown form.");
        }

        private IEnumerable<JsonElement> Items(string name)
        {
            return Items(_root, name);
        }

        private static IEnumerable<JsonElement> Items(JsonElement parent, string name)
        {
            return parent.TryGetProperty(name, out var items) ? items.EnumerateArray() : [];
        }

        private static int[] Integers(JsonElement parent, string name)
        {
            return [.. Items(parent, name).Select(static item => item.GetInt32())];
        }

        private static int? Integer(JsonElement parent, string name)
        {
            return parent.TryGetProperty(name, out var value) ? value.GetInt32() : null;
        }

        private static string? Text(JsonElement parent, string name)
        {
            return parent.TryGetProperty(name, out var value) && value.GetString() is { Length: > 0 } text ? text : null;
        }
    }
}
