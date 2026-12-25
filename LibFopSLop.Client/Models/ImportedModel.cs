using System.Numerics;
using System.Xml;

namespace LibFopSLop.Client.Models
{
    /// <summary>A material of an imported file. <paramref name="Image"/> holds the picture file (PNG, JPEG...) as it was found.</summary>
    public sealed record ImportedMaterial(string Name, Vector4 Color, bool FullBright = false)
    {
        public static ImportedMaterial Default { get; } = new("Default", Vector4.One);

        public string? ImageName { get; init; }

        public byte[]? Image { get; init; }
    }

    /// <summary>One shape of an imported file, with as many faces as it has materials, in its own space.</summary>
    public sealed record ImportedMesh(string Name, ModelGeometry Geometry)
    {
        /// <summary>Set for a rigged shape, whose placements then stand it where an avatar at rest has it.</summary>
        public ImportedSkin? Skin { get; init; }
    }

    /// <summary>A placed shape. Second Life's axes: z is up, one unit is a metre.</summary>
    public sealed record ImportedInstance(int Mesh, string Name, Matrix4x4 Transform);

    public sealed record ImportedModel(string Name, IReadOnlyList<ImportedMaterial> Materials, IReadOnlyList<ImportedMesh> Meshes, IReadOnlyList<ImportedInstance> Instances)
    {
        /// <summary>What the file has that was left out, in words for the user.</summary>
        public IReadOnlyList<string> Notes { get; init; } = [];
    }

    /// <summary>The file cannot be read as a model; the message is for the user.</summary>
    public sealed class ModelImportException : Exception
    {
        public ModelImportException(string message, Exception? cause = null) : base(message, cause)
        {
        }
    }

    /// <summary>Reads model files: glTF 2.0 (.gltf, .glb), COLLADA (.dae) and Wavefront (.obj).</summary>
    public static class ModelImporter
    {
        private const long MaximumFileBytes = 512L * 1024 * 1024;

        public static IReadOnlyList<string> Extensions { get; } = [".glb", ".gltf", ".dae", ".obj"];

        public static ImportedModel Load(string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            var full = Path.GetFullPath(path);
            var files = new ModelFiles(Path.GetDirectoryName(full)!);
            var name = Path.GetFileNameWithoutExtension(full);
            return Guard(full, bytes =>
            {
                var model = Path.GetExtension(full).ToLowerInvariant() switch
                {
                    ".glb" or ".gltf" => GltfModelReader.Read(name, bytes, files),
                    ".dae" => ColladaModelReader.Read(name, bytes, files),
                    ".obj" => ObjModelReader.Read(name, File.ReadAllText(full), files),
                    var other => throw new ModelImportException($"Files of the kind \"{other}\" cannot be imported. Use {string.Join(", ", Extensions)}."),
                };
                if (model.Instances.Count == 0 || model.Meshes.All(static mesh => mesh.Geometry.TriangleCount == 0))
                {
                    throw new ModelImportException("The file holds no shapes made of triangles.");
                }

                return files.Notes.Count == 0 ? model : model with { Notes = [.. model.Notes, .. files.Notes] };
            });
        }

        /// <summary>Reads a file, and turns what a damaged one does to its reader into words for the user.</summary>
        internal static T Guard<T>(string path, Func<byte[], T> read)
        {
            try
            {
                if (new FileInfo(path).Length > MaximumFileBytes)
                {
                    throw new ModelImportException("The file is too large to be a model for Second Life.");
                }

                return read(File.ReadAllBytes(path));
            }
            catch (Exception error) when (error is FormatException or OverflowException or KeyNotFoundException or IndexOutOfRangeException
                or ArgumentException or InvalidOperationException or XmlException or System.Text.Json.JsonException)
            {
                throw new ModelImportException("The file is damaged or not a model of the kind its name says.", error);
            }
        }
    }

    /// <summary>
    /// Opens the files a model names. A model file comes from anywhere and its pictures end up on the grid, so only files
    /// in the model's own folder are opened, whatever path the model gives.
    /// </summary>
    internal sealed class ModelFiles(string folder)
    {
        private const long MaximumBytes = 128L * 1024 * 1024;
        private readonly string _folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;

        public List<string> Notes { get; } = [];

        public byte[]? Read(string reference)
        {
            var relative = Uri.UnescapeDataString(reference).Replace('\\', '/');
            var name = relative[(relative.LastIndexOf('/') + 1)..];
            foreach (var candidate in (ReadOnlySpan<string>)[relative, name])
            {
                if (candidate.Length == 0 || candidate.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || candidate.Contains(':'))
                {
                    continue;
                }

                var path = Path.GetFullPath(Path.Combine(_folder, candidate));
                if (path.StartsWith(_folder, StringComparison.OrdinalIgnoreCase) && new FileInfo(path) is { Exists: true, Length: <= MaximumBytes })
                {
                    return File.ReadAllBytes(path);
                }
            }

            Notes.Add($"\"{name}\" was not found in the model's folder.");
            return null;
        }
    }

    /// <summary>Collects the triangles of one material, sharing corners that are equal in every respect.</summary>
    internal sealed class ModelFaceBuilder(int material)
    {
        private readonly Dictionary<(Vector3, Vector3, Vector2), int> _corners = [];
        private readonly List<Vector3> _positions = [];
        private readonly List<Vector3> _normals = [];
        private readonly List<Vector2> _coordinates = [];
        private readonly List<ModelWeights> _weights = [];
        private readonly List<int> _indices = [];
        private readonly List<ModelFace> _full = [];

        public void AddTriangle(ModelCorner a, ModelCorner b, ModelCorner c)
        {
            if (IsFinite(a) == false || IsFinite(b) == false || IsFinite(c) == false
                || a.Position == b.Position || b.Position == c.Position || a.Position == c.Position)
            {
                return;
            }

            if (_positions.Count + 3 > ModelFace.MaximumVertices)
            {
                Close();
            }

            _indices.Add(Index(a));
            _indices.Add(Index(b));
            _indices.Add(Index(c));
        }

        /// <summary>The faces: one, or more when a single face cannot hold every corner.</summary>
        public IReadOnlyList<ModelFace> Build()
        {
            Close();
            return _full;
        }

        private void Close()
        {
            if (_indices.Count > 0)
            {
                _full.Add(new ModelFace([.. _positions], ModelNormals.FillMissing(_positions, _normals, _indices), [.. _coordinates], [.. _indices])
                {
                    Material = material,
                    Weights = _weights.Any(static weights => weights.IsEmpty == false) ? [.. _weights] : null,
                });
            }

            _corners.Clear();
            _positions.Clear();
            _normals.Clear();
            _coordinates.Clear();
            _weights.Clear();
            _indices.Clear();
        }

        private int Index(ModelCorner corner)
        {
            var key = (corner.Position, corner.Normal, corner.TextureCoordinate);
            if (_corners.TryGetValue(key, out var index) == false)
            {
                index = _positions.Count;
                _corners[key] = index;
                _positions.Add(corner.Position);
                _normals.Add(corner.Normal);
                _coordinates.Add(corner.TextureCoordinate);
                _weights.Add(corner.Weights);
            }

            return index;
        }

        private static bool IsFinite(ModelCorner corner)
        {
            var sum = corner.Position.X + corner.Position.Y + corner.Position.Z + corner.Normal.X + corner.Normal.Y + corner.Normal.Z
                + corner.TextureCoordinate.X + corner.TextureCoordinate.Y;
            return float.IsFinite(sum);
        }
    }

    /// <summary>A corner of a triangle; a zero normal means the file has none.</summary>
    internal readonly record struct ModelCorner(Vector3 Position, Vector3 Normal, Vector2 TextureCoordinate, ModelWeights Weights = default);

    internal static class ModelNormals
    {
        /// <summary>Gives corners without a normal the average of the triangles around their position, by area.</summary>
        public static Vector3[] FillMissing(List<Vector3> positions, List<Vector3> normals, List<int> indices)
        {
            var result = normals.ToArray();
            if (Array.IndexOf(result, Vector3.Zero) < 0)
            {
                return result;
            }

            var sums = new Dictionary<Vector3, Vector3>();
            for (var index = 0; index + 2 < indices.Count; index += 3)
            {
                Vector3 a = positions[indices[index]], b = positions[indices[index + 1]], c = positions[indices[index + 2]];
                var normal = Vector3.Cross(b - a, c - a);
                sums[a] = sums.GetValueOrDefault(a) + normal;
                sums[b] = sums.GetValueOrDefault(b) + normal;
                sums[c] = sums.GetValueOrDefault(c) + normal;
            }

            for (var index = 0; index < result.Length; index++)
            {
                if (result[index] == Vector3.Zero)
                {
                    var sum = sums.GetValueOrDefault(positions[index]);
                    result[index] = sum.LengthSquared() > 0 ? Vector3.Normalize(sum) : Vector3.UnitZ;
                }
            }

            return result;
        }
    }
}
