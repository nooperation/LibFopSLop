using System.Numerics;

namespace LibFopSLop.Client.Models
{
    /// <summary>
    /// A file that holds one level of detail, or the physics shape, of another file's meshes. Meshes belong together by
    /// name, with or without the level's ending (LLModelPreview::rebuildUploadData, llmodelpreview.cpp:339-441), and by
    /// their order when no name fits.
    /// </summary>
    internal sealed class ModelLevelFile
    {
        private const string DefaultPhysicsName = "default_physics_shape"; // DEFAULT_PHYSICS_MESH_NAME, llmodelpreview.cpp:93

        private static readonly string[] s_endings = ["_LOD0", "_LOD1", "_LOD2", "_LOD3", "_PHYS"];

        private readonly ImportedModel _source;
        private readonly ImportedModel _file;
        private readonly string _label;
        private readonly Dictionary<int, ImportedInstance> _matches = [];

        public ModelLevelFile(ImportedModel source, ImportedModel file, string ending, string label)
        {
            _source = source;
            _file = file;
            _label = label;
            var wanted = FirstPlacements(source);
            var offered = FirstPlacements(file);
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var placed in wanted)
            {
                // Several meshes of one name pair up in their order.
                var turn = seen.GetValueOrDefault(placed.Name);
                seen[placed.Name] = turn + 1;
                if (ByName(placed.Name, turn) is { } match || (match = ByName(source.Meshes[placed.Mesh].Name, turn)) is not null)
                {
                    _matches[placed.Mesh] = match;
                }
            }

            if (_matches.Count == 0 && wanted.Count == offered.Count)
            {
                for (var index = 0; index < wanted.Count; index++)
                {
                    _matches[wanted[index].Mesh] = offered[index];
                }
            }

            if (ending == ModelBuilder.PhysicsEnding && ByName(DefaultPhysicsName, 0) is { } standard)
            {
                foreach (var placed in wanted)
                {
                    _matches.TryAdd(placed.Mesh, standard);
                }
            }

            var missing = wanted.Where(placed => _matches.ContainsKey(placed.Mesh) == false).Select(static placed => placed.Name).ToArray();
            if (missing.Length > 0)
            {
                Notes.Add($"The file for the {label} has nothing for {List(missing)}, which {(missing.Length == 1 ? "gets" : "get")} an automatic one.");
            }

            var unused = offered.Except(_matches.Values).Select(static placed => placed.Name).ToArray();
            if (unused.Length > 0)
            {
                Notes.Add($"The file for the {label} also has {List(unused)}, which belongs to no part of the model and is left out.");
            }

            ImportedInstance? ByName(string name, int turn)
            {
                var plain = Plain(name);
                foreach (var target in new[] { plain + ending, plain })
                {
                    var fitting = offered.Where(placed => IsNamed(placed, target)).ToArray();
                    if (fitting.Length > 0)
                    {
                        return fitting[Math.Min(turn, fitting.Length - 1)];
                    }
                }

                return null;
            }

            bool IsNamed(ImportedInstance placed, string name)
            {
                return string.Equals(placed.Name, name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(file.Meshes[placed.Mesh].Name, name, StringComparison.OrdinalIgnoreCase);
            }
        }

        public List<string> Notes { get; } = [];

        /// <summary>The name without the ending that says which level it is.</summary>
        public static string Plain(string name)
        {
            var ending = s_endings.FirstOrDefault(ending => name.Length > ending.Length && name.EndsWith(ending, StringComparison.OrdinalIgnoreCase));
            return ending is null ? name : name[..^ending.Length];
        }

        /// <summary>
        /// This file's version of <paramref name="placed"/>, turned as the two files place it and stretched to the box of
        /// <paramref name="shape"/>: the grid stores every level within the same unit cube (LLModel::normalizeVolumeFaces).
        /// </summary>
        public ModelGeometry? Find(ImportedInstance placed, Matrix4x4 baked, ModelGeometry shape)
        {
            if (_matches.TryGetValue(placed.Mesh, out var match) == false)
            {
                return null;
            }

            // One file may keep "up" in its placements and the other in its corners, so the turn between them counts.
            var into = Matrix4x4.Invert(placed.Transform with { M41 = 0, M42 = 0, M43 = 0 }, out var inverse)
                ? match.Transform with { M41 = 0, M42 = 0, M43 = 0 } * inverse * baked
                : baked;
            var geometry = ModelBuilder.Bake(_file.Meshes[match.Mesh].Geometry, into);
            var (minimum, maximum) = geometry.Bounds();
            var (shapeMinimum, shapeMaximum) = shape.Bounds();
            var from = maximum - minimum;
            var to = shapeMaximum - shapeMinimum;
            var stretch = new Vector3(Stretch(from.X, to.X), Stretch(from.Y, to.Y), Stretch(from.Z, to.Z));
            geometry = geometry.Rescale((minimum + maximum) * -0.5f, stretch).Rescale((shapeMinimum + shapeMaximum) * 0.5f, Vector3.One);
            return _source.Meshes[placed.Mesh].Skin is { } skin ? ModelSkinning.Bind(geometry, _file.Meshes[match.Mesh].Skin, shape, skin) : geometry;
        }

        /// <summary>
        /// Puts a level's faces in the order of the full model's. A level may leave materials out but not bring new ones
        /// (LLModel::matchMaterialOrder, llmodel.cpp:1490).
        /// </summary>
        public ModelGeometry Arrange(ModelGeometry level, ModelGeometry shape, string part)
        {
            var faces = level.Faces.Where(static face => face.TriangleCount > 0).ToList();
            var names = shape.Faces.Select(face => _source.Materials[face.Material].Name).ToArray();
            if (faces.Count == names.Length && faces.All(face => names.Contains(Name(face)) == false))
            {
                Note($"The materials of the file for the {_label} have other names; they are matched by their order.");
                return new ModelGeometry(faces.Select((face, index) => face with { Material = shape.Faces[index].Material }).ToArray());
            }

            var result = new ModelFace[names.Length];
            for (var index = 0; index < names.Length; index++)
            {
                var material = shape.Faces[index].Material;
                var found = faces.FindIndex(face => Name(face) == names[index]);
                result[index] = found < 0 ? ModelFace.Empty(material) : faces[found] with { Material = material };
                if (found >= 0)
                {
                    faces.RemoveAt(found);
                }
            }

            if (faces.Count > 0)
            {
                throw new ModelImportException($"The file for the {_label} uses the material \"{Name(faces[0])}\" on {part}, where the model itself does not. A level can only use the materials of the full model.");
            }

            return new ModelGeometry(result);

            string Name(ModelFace face)
            {
                return _file.Materials[face.Material].Name;
            }
        }

        public void Note(string text)
        {
            if (Notes.Contains(text) == false)
            {
                Notes.Add(text);
            }
        }

        private static float Stretch(float from, float to)
        {
            if (from <= 1e-6f)
            {
                return 1f;
            }

            // A flat model has no thickness to match. The other keeps its own, up to the 1 m such a side is stored as.
            return to > 1e-6f ? to / from : Math.Min(1f, 1f / from);
        }

        private static IReadOnlyList<ImportedInstance> FirstPlacements(ImportedModel model)
        {
            return model.Instances.Where(placed => model.Meshes[placed.Mesh].Geometry.TriangleCount > 0).DistinctBy(static placed => placed.Mesh).ToArray();
        }

        private static string List(IReadOnlyList<string> names)
        {
            var shown = string.Join(", ", names.Take(3).Select(static name => $"\"{name}\""));
            return names.Count > 3 ? $"{shown} and {names.Count - 3:N0} more" : shown;
        }
    }
}
