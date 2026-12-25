using System.Globalization;
using System.Numerics;
using System.Xml;
using System.Xml.Linq;

namespace LibFopSLop.Client.Models
{
    /// <summary>
    /// COLLADA 1.4 and 1.5. Shapes keep their own axes; the file's unit and up axis go into the placements
    /// (LLDAELoader::doLoadModel, lldaeloader.cpp:1062-1099).
    /// </summary>
    internal sealed class ColladaModelReader
    {
        private const float FullBrightEmission = 0.25f;
        private const int MaximumDepth = 256;

        private readonly XElement _root;
        private readonly ModelFiles _files;
        private readonly Dictionary<string, XElement> _ids = new(StringComparer.Ordinal);
        private readonly HashSet<string> _notes = [];
        private readonly List<ImportedMaterial> _materials = [];
        private readonly Dictionary<string, int> _materialIndices = new(StringComparer.Ordinal);
        private readonly List<ImportedMesh> _meshes = [];
        private readonly Dictionary<string, int> _meshIndices = new(StringComparer.Ordinal);
        private readonly List<ImportedInstance> _instances = [];

        private ColladaModelReader(XElement root, ModelFiles files)
        {
            _root = root;
            _files = files;
            foreach (var element in root.DescendantsAndSelf())
            {
                if (element.Attribute("id") is { } id)
                {
                    _ids.TryAdd(id.Value, element);
                }
            }
        }

        public static ImportedModel Read(string name, byte[] bytes, ModelFiles files)
        {
            // The file comes from anywhere: nothing outside it is fetched and no entities are expanded.
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(new MemoryStream(bytes, writable: false), settings);
            var root = XDocument.Load(reader).Root!;
            return root.Name.LocalName == "COLLADA"
                ? new ColladaModelReader(root, files).Read(name)
                : throw new ModelImportException("The file is not a COLLADA model.");
        }

        private ImportedModel Read(string name)
        {
            var asset = Child(_root, "asset");
            var unit = asset is not null && Child(asset, "unit")?.Attribute("meter") is { } meter ? Number(meter.Value) : 1f;
            var up = (asset is null ? null : Child(asset, "up_axis")?.Value.Trim()) switch
            {
                "X_UP" => Matrix4x4.CreateRotationY(MathF.PI / 2),
                "Z_UP" => Matrix4x4.Identity,
                _ => Matrix4x4.CreateRotationX(MathF.PI / 2),
            };
            var world = up * Matrix4x4.CreateScale(unit > 0 ? unit : 1f);
            var scene = Child(_root, "scene") is { } chosen && Child(chosen, "instance_visual_scene") is { } instance
                ? Target(instance, "url")
                : _root.Descendants().FirstOrDefault(static element => element.Name.LocalName == "visual_scene");
            foreach (var node in Children(scene, "node"))
            {
                Visit(node, world, world, 0);
            }

            return new ImportedModel(name, _materials, _meshes, _instances) { Notes = [.. _notes] };
        }

        private void Visit(XElement node, Matrix4x4 parent, Matrix4x4 world, int depth)
        {
            if (depth > MaximumDepth)
            {
                throw new FormatException("Nodes contain each other.");
            }

            var transform = Transform(node) * parent;
            var name = node.Attribute("name")?.Value ?? node.Attribute("id")?.Value;
            foreach (var child in node.Elements())
            {
                switch (child.Name.LocalName)
                {
                    case "node":
                        Visit(child, transform, world, depth + 1);
                        break;
                    case "instance_node" when Target(child, "url") is { } target:
                        Visit(target, transform, world, depth + 1);
                        break;
                    case "instance_geometry" when Target(child, "url") is { } geometry:
                        Place(geometry, child, transform, name);
                        break;
                    case "instance_controller" when Target(child, "url") is { } controller:
                        PlaceControlled(controller, child, transform, world, name);
                        break;
                }
            }
        }

        private void PlaceControlled(XElement controller, XElement instance, Matrix4x4 transform, Matrix4x4 world, string? name)
        {
            var skin = Child(controller, "skin");
            var source = skin ?? Child(controller, "morph");
            if (source is null || Target(source, "source") is not { } geometry)
            {
                return;
            }

            if (skin is null)
            {
                _notes.Add("Shape keys are left out; the base shape is used.");
            }

            if (geometry.Name.LocalName == "controller")
            {
                PlaceControlled(geometry, instance, transform, world, name);
                return;
            }

            // A rigged shape stands where its bones put it, not where its node is.
            var bind = skin is not null && Child(skin, "bind_shape_matrix") is { } matrix ? Matrix(matrix) : Matrix4x4.Identity;
            if (skin is null)
            {
                Place(geometry, instance, transform, name);
                return;
            }

            var rig = Rig(skin, instance, world);
            Place(geometry, instance, rig is null ? bind * world : bind * world * rig.Facing, name, rig, rig is null ? null : Weights(skin, rig));
        }

        /// <summary>The bones of a skin (LLDAELoader::processDomModel, lldaeloader.cpp:1247); null when an avatar has none of them.</summary>
        private ModelRig? Rig(XElement skin, XElement instance, Matrix4x4 world)
        {
            string[] names = [];
            float[] inverses = [];
            foreach (var input in Children(Child(skin, "joints"), "input"))
            {
                if (Target(input, "source") is not { } source)
                {
                    continue;
                }

                switch (input.Attribute("semantic")?.Value)
                {
                    case "JOINT":
                        names = ((Child(source, "Name_array") ?? Child(source, "IDREF_array"))?.Value ?? string.Empty)
                            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                        break;
                    case "INV_BIND_MATRIX":
                        inverses = Floats(Child(source, "float_array")?.Value ?? string.Empty);
                        break;
                }
            }

            if (names.Length == 0 || inverses.Length < names.Length * 16)
            {
                _notes.Add("The bones of the model are damaged. It is imported as it stands, without them.");
                return null;
            }

            // Names are the nodes' sids below the skeleton the placement names, or their ids.
            var nodes = names.Select(name => Children(instance, "skeleton")
                    .Select(skeleton => _ids.GetValueOrDefault(skeleton.Value.Trim().TrimStart('#')))
                    .OfType<XElement>()
                    .Append(_root)
                    .SelectMany(static root => root.DescendantsAndSelf())
                    .FirstOrDefault(node => node.Name.LocalName == "node" && node.Attribute("sid")?.Value == name)
                ?? (_ids.TryGetValue(name, out var byId) && byId.Name.LocalName == "node" ? byId : null)).ToList();
            var isOwn = ModelRig.IsNear(world, Matrix4x4.Identity, 1e-4f);
            return ModelRig.Create([.. names.Select((name, index) =>
            {
                var inverse = Matrix(inverses.AsSpan(index * 16, 16));
                if (Matrix4x4.Invert(inverse, out var bound) == false)
                {
                    (inverse, bound) = (Matrix4x4.Identity, Matrix4x4.Identity);
                }

                var parent = nodes[index]?.Ancestors().Select(node => nodes.IndexOf(node)).FirstOrDefault(static found => found >= 0, -1) ?? -1;
                return new ModelRig.Joint(name, parent, (bound * world).Translation, Matrix4x4.Identity,
                    isOwn ? inverse : null, nodes[index] is { } node ? Transform(node).Translation : null);
            })], _notes);
        }

        /// <summary>What moves each position of the shape a skin is made for.</summary>
        private ModelWeights[] Weights(XElement skin, ModelRig rig)
        {
            var element = Child(skin, "vertex_weights") ?? throw new FormatException("A skin has no weights.");
            int jointOffset = -1, shareOffset = -1, stride = 0;
            float[] amounts = [];
            foreach (var input in Children(element, "input"))
            {
                var offset = int.Parse(input.Attribute("offset")!.Value, CultureInfo.InvariantCulture);
                stride = Math.Max(stride, offset + 1);
                switch (input.Attribute("semantic")?.Value)
                {
                    case "JOINT":
                        jointOffset = offset;
                        break;
                    case "WEIGHT" when Target(input, "source") is { } source:
                        shareOffset = offset;
                        amounts = Floats(Child(source, "float_array")?.Value ?? string.Empty);
                        break;
                }
            }

            if (jointOffset < 0 || shareOffset < 0)
            {
                throw new FormatException("A skin has no weights.");
            }

            var counts = Integers(Child(element, "vcount")?.Value ?? string.Empty);
            var values = Integers(Child(element, "v")?.Value ?? string.Empty);
            var result = new ModelWeights[counts.Length];
            var start = 0;
            for (var vertex = 0; vertex < counts.Length; vertex++)
            {
                var shares = new List<(int, float)>(counts[vertex]);
                for (var index = 0; index < counts[vertex]; index++, start += stride)
                {
                    shares.Add((values[start + jointOffset], amounts[values[start + shareOffset]]));
                }

                result[vertex] = rig.Weigh(shares);
            }

            return result;
        }

        private void Place(XElement geometry, XElement instance, Matrix4x4 transform, string? name, ModelRig? rig = null, ModelWeights[]? weights = null)
        {
            // Material names inside a shape get their meaning where it is placed, so the same shape can differ between places.
            var bindings = instance.Descendants()
                .Where(static element => element.Name.LocalName == "instance_material")
                .Select(static element => (Symbol: element.Attribute("symbol")?.Value, Target: element.Attribute("target")?.Value))
                .Where(static binding => binding.Symbol is not null && binding.Target is not null)
                .DistinctBy(static binding => binding.Symbol)
                .ToDictionary(static binding => binding.Symbol!, static binding => binding.Target!);
            var key = string.Join('\n', bindings.OrderBy(static pair => pair.Key, StringComparer.Ordinal).Select(static pair => $"{pair.Key}={pair.Value}")
                .Prepend(geometry.Attribute("id")?.Value ?? geometry.GetHashCode().ToString(CultureInfo.InvariantCulture)));
            if (rig is not null)
            {
                // Bones belong to one placement.
                key = $"{key}\nrig {_meshes.Count}";
            }

            if (_meshIndices.TryGetValue(key, out var index) == false)
            {
                index = _meshes.Count;
                _meshIndices[key] = index;
                _meshes.Add(new ImportedMesh(geometry.Attribute("name")?.Value ?? geometry.Attribute("id")?.Value ?? "Mesh", Geometry(geometry, bindings, weights)) { Skin = rig?.Skin });
            }

            if (_meshes[index].Geometry.TriangleCount > 0)
            {
                _instances.Add(new ImportedInstance(index, name ?? _meshes[index].Name, transform));
            }
        }

        private ModelGeometry Geometry(XElement geometry, Dictionary<string, string> bindings, ModelWeights[]? weights)
        {
            var faces = new Dictionary<int, ModelFaceBuilder>();
            var corners = new List<ModelCorner>();
            foreach (var group in Children(Child(geometry, "mesh"), null))
            {
                var kind = group.Name.LocalName;
                if (kind is "lines" or "linestrips")
                {
                    _notes.Add("Loose points and lines are left out.");
                }

                if (kind is not ("triangles" or "polylist" or "polygons" or "trifans" or "tristrips"))
                {
                    continue;
                }

                var inputs = Inputs(group);
                var stride = inputs.Max(static input => input.Offset) + 1;
                var symbol = group.Attribute("material")?.Value;
                var material = MaterialIndex(symbol is null ? null : bindings.GetValueOrDefault(symbol) ?? symbol);
                if (faces.TryGetValue(material, out var face) == false)
                {
                    face = new ModelFaceBuilder(material);
                    faces[material] = face;
                }

                var counts = kind == "polylist" && Child(group, "vcount") is { } vcount ? Integers(vcount.Value) : null;
                if (kind == "polygons" && Children(group, "ph").Any())
                {
                    _notes.Add("Polygons with holes are left out.");
                }

                foreach (var list in Children(group, "p"))
                {
                    var indices = Integers(list.Value);
                    corners.Clear();
                    for (var index = 0; index + stride <= indices.Length; index += stride)
                    {
                        corners.Add(Corner(inputs, indices.AsSpan(index, stride), weights));
                    }

                    if (kind == "tristrips")
                    {
                        for (var index = 2; index < corners.Count; index++)
                        {
                            var even = (index & 1) == 0;
                            face.AddTriangle(corners[even ? index - 2 : index - 1], corners[even ? index - 1 : index - 2], corners[index]);
                        }

                        continue;
                    }

                    var start = 0;
                    var polygons = counts ?? (kind == "triangles" ? Enumerable.Repeat(3, corners.Count / 3).ToArray() : [corners.Count]);
                    foreach (var count in polygons)
                    {
                        for (var index = 2; index < count; index++)
                        {
                            face.AddTriangle(corners[start], corners[start + index - 1], corners[start + index]);
                        }

                        start += count;
                    }
                }
            }

            return new ModelGeometry([.. faces.OrderBy(static pair => pair.Key).SelectMany(static pair => pair.Value.Build())]);
        }

        private static ModelCorner Corner(List<Input> inputs, ReadOnlySpan<int> indices, ModelWeights[]? weights)
        {
            var position = Vector3.Zero;
            var normal = Vector3.Zero;
            var coordinate = Vector2.Zero;
            var moved = default(ModelWeights);
            foreach (var input in inputs)
            {
                var values = input.Values.AsSpan(input.Start + (indices[input.Offset] * input.Stride));
                switch (input.Semantic)
                {
                    case "POSITION":
                        position = new Vector3(values[0], values[1], values[2]);
                        moved = weights is not null && indices[input.Offset] < weights.Length ? weights[indices[input.Offset]] : default;
                        break;
                    case "NORMAL":
                        normal = new Vector3(values[0], values[1], values[2]);
                        normal = normal.LengthSquared() > 0 ? Vector3.Normalize(normal) : Vector3.Zero;
                        break;
                    case "TEXCOORD":
                        coordinate = new Vector2(values[0], values[1]);
                        break;
                }
            }

            return new ModelCorner(position, normal, coordinate, moved);
        }

        private List<Input> Inputs(XElement group)
        {
            var result = new List<Input>();
            var set = int.MaxValue;
            foreach (var element in Children(group, "input"))
            {
                var semantic = element.Attribute("semantic")!.Value;
                var offset = int.Parse(element.Attribute("offset")!.Value, CultureInfo.InvariantCulture);
                var target = Target(element, "source") ?? throw new FormatException("A shape names data that is missing.");
                if (semantic == "VERTEX")
                {
                    foreach (var part in Children(target, "input"))
                    {
                        Add(part.Attribute("semantic")!.Value, offset, Target(part, "source"), 0);
                    }

                    continue;
                }

                Add(semantic, offset, target, element.Attribute("set") is { } number ? int.Parse(number.Value, CultureInfo.InvariantCulture) : 0);
            }

            return result;

            void Add(string semantic, int offset, XElement? source, int number)
            {
                if (semantic is not ("POSITION" or "NORMAL" or "TEXCOORD") || source is null)
                {
                    return;
                }

                if (semantic == "TEXCOORD")
                {
                    // Of several texture coordinate sets the first counts.
                    if (number >= set)
                    {
                        return;
                    }

                    set = number;
                    result.RemoveAll(static input => input.Semantic == "TEXCOORD");
                }

                var accessor = Child(source, "technique_common") is { } technique ? Child(technique, "accessor") : null;
                var array = accessor is null ? null : Target(accessor, "source");
                var values = Floats((array ?? Child(source, "float_array"))?.Value ?? string.Empty);
                var stride = accessor?.Attribute("stride") is { } width ? int.Parse(width.Value, CultureInfo.InvariantCulture) : semantic == "TEXCOORD" ? 2 : 3;
                var start = accessor?.Attribute("offset") is { } first ? int.Parse(first.Value, CultureInfo.InvariantCulture) : 0;
                result.Add(new Input(semantic, offset, values, start, stride));
            }
        }

        private int MaterialIndex(string? reference)
        {
            var id = reference?.TrimStart('#') ?? string.Empty;
            if (_materialIndices.TryGetValue(id, out var index) == false)
            {
                index = _materials.Count;
                _materialIndices[id] = index;
                _materials.Add(_ids.TryGetValue(id, out var element) && element.Name.LocalName == "material"
                    ? Material(element, id)
                    : ImportedMaterial.Default with { Name = id.Length > 0 ? id : ImportedMaterial.Default.Name });
            }

            return index;
        }

        private ImportedMaterial Material(XElement element, string id)
        {
            var result = new ImportedMaterial(element.Attribute("name")?.Value ?? id, Vector4.One);
            var profile = Child(element, "instance_effect") is { } instance && Target(instance, "url") is { } effect ? Child(effect, "profile_COMMON") : null;
            if (profile is null)
            {
                return result;
            }

            if (Color(profile, "emission") is { } emission && (emission.X + emission.Y + emission.Z) / 3 > FullBrightEmission)
            {
                result = result with { FullBright = true };
            }

            if (Color(profile, "diffuse") is { } color)
            {
                result = result with { Color = Vector4.Clamp(color, Vector4.Zero, Vector4.One) };
            }

            var texture = Named(profile, "diffuse").SelectMany(static diffuse => Named(diffuse, "texture")).FirstOrDefault()?.Attribute("texture")?.Value;
            for (var step = 0; texture is not null && step < 4; step++)
            {
                // texture -> sampler parameter -> surface parameter -> image; some exporters name the image at once.
                if (_ids.TryGetValue(texture, out var image) && image.Name.LocalName == "image")
                {
                    var file = Child(image, "init_from") is { } from ? (Child(from, "ref") ?? from).Value.Trim() : string.Empty;
                    return file.Length == 0 ? result : result with { ImageName = Path.GetFileName(file.Replace('\\', '/')), Image = _files.Read(FilePart(file)) };
                }

                var parameter = Named(profile, "newparam").FirstOrDefault(item => item.Attribute("sid")?.Value == texture);
                texture = parameter is null ? null
                    : Named(parameter, "source").Concat(Named(parameter, "init_from")).FirstOrDefault()?.Value.Trim()
                    ?? Named(parameter, "instance_image").FirstOrDefault()?.Attribute("url")?.Value.TrimStart('#');
            }

            return result;
        }

        private static string FilePart(string reference)
        {
            return Uri.TryCreate(reference, UriKind.Absolute, out var uri) && uri.IsFile ? Path.GetFileName(uri.LocalPath) : reference;
        }

        private static Vector4? Color(XElement profile, string part)
        {
            var values = Named(profile, part).SelectMany(static element => Named(element, "color")).FirstOrDefault() is { } color ? Floats(color.Value) : [];
            return values.Length >= 3 ? new Vector4(values[0], values[1], values[2], values.Length > 3 ? values[3] : 1) : null;
        }

        private static Matrix4x4 Transform(XElement node)
        {
            // Written outermost first, so each later one applies before those above it.
            var result = Matrix4x4.Identity;
            foreach (var element in node.Elements())
            {
                var values = element.Name.LocalName is "matrix" or "translate" or "rotate" or "scale" ? Floats(element.Value) : [];
                result = element.Name.LocalName switch
                {
                    "matrix" => Matrix(element) * result,
                    "translate" => Matrix4x4.CreateTranslation(values[0], values[1], values[2]) * result,
                    "rotate" when new Vector3(values[0], values[1], values[2]) is var axis && axis != Vector3.Zero =>
                        Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(axis), values[3] * MathF.PI / 180) * result,
                    "scale" => Matrix4x4.CreateScale(values[0], values[1], values[2]) * result,
                    _ => result,
                };
            }

            return result;
        }

        private static Matrix4x4 Matrix(XElement element)
        {
            return Matrix(Floats(element.Value));
        }

        private static Matrix4x4 Matrix(ReadOnlySpan<float> m)
        {
            // Rows of a column-vector matrix.
            return new Matrix4x4(m[0], m[4], m[8], m[12], m[1], m[5], m[9], m[13], m[2], m[6], m[10], m[14], m[3], m[7], m[11], m[15]);
        }

        private XElement? Target(XElement element, string attribute)
        {
            return element.Attribute(attribute)?.Value is { } reference && reference.StartsWith('#') ? _ids.GetValueOrDefault(reference[1..]) : null;
        }

        private static XElement? Child(XElement parent, string name)
        {
            return parent.Elements().FirstOrDefault(element => element.Name.LocalName == name);
        }

        private static IEnumerable<XElement> Children(XElement? parent, string? name)
        {
            return parent is null ? [] : parent.Elements().Where(element => name is null || element.Name.LocalName == name);
        }

        private static IEnumerable<XElement> Named(XElement parent, string name)
        {
            return parent.Descendants().Where(element => element.Name.LocalName == name);
        }

        private static float[] Floats(string text)
        {
            return [.. text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Number)];
        }

        private static int[] Integers(string text)
        {
            return [.. text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(static part => int.Parse(part, CultureInfo.InvariantCulture))];
        }

        private static float Number(string text)
        {
            return float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private sealed record Input(string Semantic, int Offset, float[] Values, int Start, int Stride);
    }
}
