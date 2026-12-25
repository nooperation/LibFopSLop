using System.Numerics;

namespace LibFopSLop.Client.Models
{
    /// <summary>What an uploaded model collides as.</summary>
    public enum ModelPhysicsKind
    {
        /// <summary>One convex shape around each mesh; the cheapest that fits.</summary>
        ConvexHull,

        /// <summary>The box around each mesh.</summary>
        Box,

        /// <summary>A convex shape around every separate piece.</summary>
        HullPerPart,

        /// <summary>The triangles of the lowest level of detail, for things to walk through or into.</summary>
        LowestTriangles,

        /// <summary>The triangles of the low level of detail.</summary>
        LowTriangles,

        /// <summary>The triangles of the medium level of detail.</summary>
        MediumTriangles,

        /// <summary>The triangles of the model itself.</summary>
        HighTriangles,

        /// <summary>The triangles of <see cref="ModelBuildOptions.PhysicsFile"/>.</summary>
        FileTriangles,

        /// <summary>A convex shape around every separate piece of <see cref="ModelBuildOptions.PhysicsFile"/>.</summary>
        FileHulls,
    }

    public sealed record ModelBuildOptions
    {
        /// <summary>Multiplies the size of everything.</summary>
        public float Scale { get; init; } = 1f;

        /// <summary>Share of the full triangle count kept in the medium, low and lowest level. The official viewer divides by 3 each time.</summary>
        public float MediumShare { get; init; } = 1f / 3f;
        public float LowShare { get; init; } = 1f / 9f;
        public float LowestShare { get; init; } = 1f / 27f;

        public ModelPhysicsKind Physics { get; init; } = ModelPhysicsKind.ConvexHull;

        /// <summary>Whether a rigged model keeps its bones, and so follows the avatar that wears it.</summary>
        public bool Skin { get; init; } = true;

        /// <summary>Whether wearing a rigged model moves the avatar's joints to where the file has them (upload_joints).</summary>
        public bool JointPositions { get; init; }

        /// <summary>With <see cref="JointPositions"/>: the joints moved keep their standard size (lock_scale_if_joint_position).</summary>
        public bool LockScale { get; init; }

        /// <summary>Models that are the medium, low and lowest level, in place of ones made from the full model.</summary>
        public ImportedModel? MediumFile { get; init; }
        public ImportedModel? LowFile { get; init; }
        public ImportedModel? LowestFile { get; init; }

        /// <summary>The model whose shape to collide as, for the two physics kinds that use one.</summary>
        public ImportedModel? PhysicsFile { get; init; }
    }

    /// <summary>A model ready for upload, apart from its textures: <see cref="Materials"/> says which look goes where.</summary>
    public sealed record BuiltModel(IReadOnlyList<ModelMesh> Meshes, IReadOnlyList<ModelInstance> Instances, IReadOnlyList<IReadOnlyList<int>> Materials, Vector3 Size)
    {
        /// <summary>Triangles of all instances in the high, medium, low and lowest level.</summary>
        public IReadOnlyList<int> Triangles => [Count(static mesh => mesh.High), Count(static mesh => mesh.Medium), Count(static mesh => mesh.Low), Count(static mesh => mesh.Lowest)];

        /// <summary>Largest side of a single prim; a mesh is at most 64 m.</summary>
        public float LargestSide => Instances.Max(static instance => Math.Max(instance.Scale.X, Math.Max(instance.Scale.Y, instance.Scale.Z)));

        /// <summary>What the user should know about how files were put together.</summary>
        public IReadOnlyList<string> Notes { get; init; } = [];

        private int Count(Func<ModelMesh, ModelGeometry> level)
        {
            return Instances.Sum(instance => level(Meshes[instance.Mesh]).TriangleCount);
        }
    }

    /// <summary>Turns an imported file into meshes the grid takes: split, fitted to the unit cube, with levels of detail and a physics shape.</summary>
    public static class ModelBuilder
    {
        public const float MaximumPrimSize = 64f; // DEFAULT_MAX_PRIM_SCALE, xform.h:35
        public const float MinimumPrimSize = 0.01f; // MIN_PRIM_SCALE, xform.h:37

        /// <summary>What the names of a level's files and meshes end in (getLodSuffix, llmodelpreview.cpp:122).</summary>
        public const string MediumEnding = "_LOD2";
        public const string LowEnding = "_LOD1";
        public const string LowestEnding = "_LOD0";
        public const string PhysicsEnding = "_PHYS";

        public static BuiltModel Build(ImportedModel source, ModelBuildOptions options, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(source);
            ArgumentNullException.ThrowIfNull(options);
            var meshes = new List<ModelMesh>();
            var centers = new List<Vector3>();
            var materials = new List<IReadOnlyList<int>>();
            var built = new Dictionary<(int Mesh, Matrix4x4 Baked), (int First, int Count)>();
            var instances = new List<ModelInstance>();
            var minimum = new Vector3(float.PositiveInfinity);
            var maximum = new Vector3(float.NegativeInfinity);
            var skinNotes = new HashSet<string>();
            var usesPhysicsFile = options.Physics is ModelPhysicsKind.FileTriangles or ModelPhysicsKind.FileHulls;
            var levelFiles = new[]
            {
                Open(options.MediumFile, MediumEnding, "medium level"),
                Open(options.LowFile, LowEnding, "low level"),
                Open(options.LowestFile, LowestEnding, "lowest level"),
            };
            var physicsFile = usesPhysicsFile ? Open(options.PhysicsFile, PhysicsEnding, "physics shape") : null;
            foreach (var placed in source.Instances)
            {
                token.ThrowIfCancellationRequested();
                // A rigged shape is stored as it stands on an avatar; where the prim is does not matter then.
                var rigged = options.Skin ? source.Meshes[placed.Mesh].Skin : null;
                var (baked, scale, rotation, position) = rigged is null
                    ? Split(placed.Transform)
                    : (placed.Transform, Vector3.One, Quaternion.Identity, Vector3.Zero);
                if (built.TryGetValue((placed.Mesh, baked), out var range) == false)
                {
                    range = (meshes.Count, 0);
                    var name = source.Meshes[placed.Mesh].Name;
                    var shape = Bake(source.Meshes[placed.Mesh].Geometry, baked);
                    shape = new ModelGeometry([.. shape.Faces.Where(static face => face.TriangleCount > 0)]);
                    var own = levelFiles.Select(file => file?.Find(placed, baked, shape) is { } level ? file.Arrange(level, shape, $"\"{placed.Name}\"") : null).ToArray();
                    var physics = physicsFile?.Find(placed, baked, shape);
                    if (physics is not null && shape.Faces.Count > ModelGeometry.MaximumFaces)
                    {
                        physicsFile!.Note($"\"{placed.Name}\" has more than {ModelGeometry.MaximumFaces} materials and is uploaded in pieces, which cannot share a physics shape of your own. They get convex shapes.");
                        physics = null;
                    }

                    ImportedSkin? skin = null;
                    if (rigged is not null)
                    {
                        (skin, var numbers, var lost) = ModelSkinning.Limit(rigged, own.Append(shape));
                        if (lost)
                        {
                            skinNotes.Add($"\"{placed.Name}\" is moved by more than {ModelSkin.MaximumJoints} bones; those that move the least are left out.");
                        }

                        if (numbers is not null)
                        {
                            shape = ModelSkinning.Renumber(shape, numbers);
                            own = [.. own.Select(level => level is null ? null : ModelSkinning.Renumber(level, numbers))];
                        }
                    }

                    for (var first = 0; first < shape.Faces.Count; first += ModelGeometry.MaximumFaces)
                    {
                        var part = Part(shape, first);
                        var (mesh, center) = BuildMesh(name, part, [.. own.Select(level => level is null ? null : Part(level, first))], physics, skin, options, token);
                        meshes.Add(mesh);
                        centers.Add(center);
                        materials.Add([.. part.Faces.Select(static face => face.Material)]);
                        range.Count++;
                    }

                    built[(placed.Mesh, baked)] = range;
                }

                for (var index = range.First; index < range.First + range.Count; index++)
                {
                    var size = meshes[index].NormalizedScale * scale * options.Scale;
                    var place = (Vector3.Transform(centers[index] * scale, rotation) + position) * options.Scale;
                    var faces = materials[index].Select(material => Look(source.Materials[material])).ToArray();
                    instances.Add(new ModelInstance(index, placed.Name, place, rotation, Vector3.Max(size, new Vector3(MinimumPrimSize)), faces));
                    foreach (var corner in ModelHulls.Box(size * -0.5f, size * 0.5f))
                    {
                        var point = Vector3.Transform(corner, rotation) + place;
                        minimum = Vector3.Min(minimum, point);
                        maximum = Vector3.Max(maximum, point);
                    }
                }
            }

            // The largest mesh carries the rest, and the object stands around its own middle.
            var middle = (minimum + maximum) * 0.5f;
            var ordered = instances
                .Select(instance => instance with { Position = instance.Position - middle })
                .OrderByDescending(static instance => instance.Scale.X * instance.Scale.Y * instance.Scale.Z)
                .ToArray();
            var notes = levelFiles.Append(physicsFile).SelectMany(static file => file?.Notes ?? []).Concat(skinNotes).ToList();
            if (options.Scale != 1 && meshes.Any(static mesh => mesh.Skin is not null))
            {
                notes.Add("The scale changes a rigged model only as it lies in the world; worn, it has the size of its bones.");
            }

            var corners = new Func<ModelMesh, ModelGeometry>[] { static mesh => mesh.High, static mesh => mesh.Medium, static mesh => mesh.Low, static mesh => mesh.Lowest }
                .Select(level => ordered.Sum(instance => (long)level(meshes[instance.Mesh]).VertexCount)).ToArray();
            string[] levels = ["full model", "medium level", "low level", "lowest level"];
            for (var level = 1; level < corners.Length; level++)
            {
                // mesh_status_too_many_vertices, llmodelpreview.cpp:2422; a warning there too.
                if (levelFiles[level - 1] is not null && corners[level] > corners[level - 1])
                {
                    notes.Add($"The {levels[level]} has more vertices than the {levels[level - 1]}: {corners[level]:N0} against {corners[level - 1]:N0}.");
                }
            }

            return new BuiltModel(meshes, ordered, materials, maximum - minimum) { Notes = notes };

            ModelLevelFile? Open(ImportedModel? file, string ending, string label)
            {
                return file is null ? null : new ModelLevelFile(source, file, ending, label);
            }
        }

        private static ModelFaceLook Look(ImportedMaterial material)
        {
            return new ModelFaceLook(material.Color, material.FullBright);
        }

        private static (ModelMesh Mesh, Vector3 Center) BuildMesh(string name, ModelGeometry geometry, ModelGeometry?[] own, ModelGeometry? physicsShape,
            ImportedSkin? skin, ModelBuildOptions options, CancellationToken token)
        {
            var (minimum, maximum) = geometry.Bounds();
            var size = maximum - minimum;
            size = new Vector3(size.X > 1e-6f ? size.X : 1f, size.Y > 1e-6f ? size.Y : 1f, size.Z > 1e-6f ? size.Z : 1f);
            var center = (minimum + maximum) * 0.5f;

            // Simplified at its real proportions; the unit cube would weigh a thin side like a long one.
            var medium = own[0] ?? Level(geometry, geometry, options.MediumShare);
            var low = own[1] ?? Level(geometry, medium, Math.Min(options.LowShare, options.MediumShare));
            var lowest = own[2] ?? Level(geometry, low, Math.Min(options.LowestShare, options.LowShare));
            var fitted = new[] { geometry, medium, low, lowest }.Select(level => level.Rescale(-center, Vector3.One / size)).ToArray();
            var points = fitted[0].Faces.SelectMany(static face => face.Positions).ToArray();
            var box = ModelHulls.Box(points.Aggregate(Vector3.Min), points.Aggregate(Vector3.Max));
            var ownPhysics = physicsShape is null ? null : Joined(physicsShape.Rescale(-center, Vector3.One / size));
            var physics = options.Physics switch
            {
                ModelPhysicsKind.FileTriangles when ownPhysics is not null => new ModelPhysics(ModelHulls.Around(points), [], ownPhysics),
                ModelPhysicsKind.FileHulls when ownPhysics is not null => new ModelPhysics(ModelHulls.Around(points), ModelHulls.AroundParts(ownPhysics), null),
                ModelPhysicsKind.Box => new ModelPhysics(box, [box], null),
                ModelPhysicsKind.HullPerPart => new ModelPhysics(ModelHulls.Around(points), ModelHulls.AroundParts(fitted[0]), null),
                ModelPhysicsKind.LowestTriangles => new ModelPhysics(ModelHulls.Around(points), [], fitted[3]),
                ModelPhysicsKind.LowTriangles => new ModelPhysics(ModelHulls.Around(points), [], fitted[2]),
                ModelPhysicsKind.MediumTriangles => new ModelPhysics(ModelHulls.Around(points), [], fitted[1]),
                ModelPhysicsKind.HighTriangles => new ModelPhysics(ModelHulls.Around(points), [], fitted[0]),
                _ => new ModelPhysics(ModelHulls.Around(points), [], null),
            };
            return (new ModelMesh(name, fitted[0], fitted[1], fitted[2], fitted[3], physics) 
            {
                NormalizedScale = size,
                Skin = skin is null ? null : new ModelSkin(skin.Joints, Matrix4x4.CreateScale(size) * Matrix4x4.CreateTranslation(center))
                {
                    JointPositions = options.JointPositions,
                    LockScale = options.LockScale,
                },
            }, center);

            ModelGeometry Level(ModelGeometry full, ModelGeometry finer, float share)
            {
                return ModelSimplifier.Simplify(finer, (int)MathF.Ceiling(full.TriangleCount * Math.Clamp(share, 0, 1)), token);
            }
        }

        /// <summary>The faces from <paramref name="first"/> on, as many as one mesh may have.</summary>
        private static ModelGeometry Part(ModelGeometry geometry, int first)
        {
            return new ModelGeometry([.. geometry.Faces.Skip(first).Take(ModelGeometry.MaximumFaces)]);
        }

        /// <summary>Puts all triangles in as few faces as hold them; what a physics shape is made of does not matter.</summary>
        private static ModelGeometry Joined(ModelGeometry geometry)
        {
            var groups = new List<List<ModelFace>>();
            var corners = 0;
            foreach (var face in geometry.Faces.Where(static face => face.TriangleCount > 0))
            {
                if (groups.Count == 0 || corners + face.Positions.Length > ModelFace.MaximumVertices)
                {
                    groups.Add([]);
                    corners = 0;
                }

                groups[^1].Add(face);
                corners += face.Positions.Length;
            }

            if (groups.Count > ModelGeometry.MaximumFaces)
            {
                throw new ModelImportException("The physics shape has far too many triangles.");
            }

            return new ModelGeometry(groups.Select(static faces =>
            {
                var indices = new List<int>();
                var start = 0;
                foreach (var face in faces)
                {
                    indices.AddRange(face.Indices.Select(index => index + start));
                    start += face.Positions.Length;
                }

                return new ModelFace([.. faces.SelectMany(static face => face.Positions)], [.. faces.SelectMany(static face => face.Normals)],
                    [.. faces.SelectMany(static face => face.TextureCoordinates)], [.. indices]);
            }).ToArray());
        }

        /// <summary>
        /// Takes a placement apart into size, turn and place. A prim can be neither mirrored nor slanted, so a placement
        /// that is gives a matrix to bake into the shape instead.
        /// </summary>
        private static (Matrix4x4 Baked, Vector3 Scale, Quaternion Rotation, Vector3 Position) Split(Matrix4x4 transform)
        {
            if (Matrix4x4.Decompose(transform, out var scale, out var rotation, out var position)
                && scale.X > 0 && scale.Y > 0 && scale.Z > 0)
            {
                var again = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position);
                var difference = again - transform;
                var largest = Math.Max(scale.X, Math.Max(scale.Y, scale.Z));
                if (Math.Abs(difference.M11) + Math.Abs(difference.M12) + Math.Abs(difference.M13)
                    + Math.Abs(difference.M21) + Math.Abs(difference.M22) + Math.Abs(difference.M23)
                    + Math.Abs(difference.M31) + Math.Abs(difference.M32) + Math.Abs(difference.M33) < 1e-3f * largest)
                {
                    return (Matrix4x4.Identity, scale, rotation, position);
                }
            }

            return (transform with { M41 = 0, M42 = 0, M43 = 0 }, Vector3.One, Quaternion.Identity, transform.Translation);
        }

        /// <summary>All shapes where they stand as one unrigged shape, with a face for each material; those too many share the last.</summary>
        public static (ImportedModel Model, bool SharesFaces) Join(ImportedModel source, string name)
        {
            var placed = source.Instances
                .SelectMany(instance => Bake(source.Meshes[instance.Mesh].Geometry, instance.Transform).Faces)
                .Where(static face => face.TriangleCount > 0)
                .GroupBy(static face => face.Material)
                .ToArray();
            var faces = placed.Take(ModelGeometry.MaximumFaces - 1).Select(static faces => JoinFaces([.. faces])).ToList();
            var rest = placed.Skip(ModelGeometry.MaximumFaces - 1).SelectMany(static faces => faces).ToArray();
            if (rest.Length > 0)
            {
                faces.Add(JoinFaces(rest));
            }

            if (faces.Exists(static face => face.Positions.Length > ModelFace.MaximumVertices))
            {
                throw new ModelImportException($"One material has more than {ModelFace.MaximumVertices:N0} corners. Split the model or make it simpler.");
            }

            var mesh = new ImportedMesh(name, new ModelGeometry(faces));
            return (source with { Meshes = [mesh], Instances = [new ImportedInstance(0, name, Matrix4x4.Identity)] }, placed.Length > ModelGeometry.MaximumFaces);
        }

        private static ModelFace JoinFaces(IReadOnlyList<ModelFace> faces)
        {
            var indices = new List<int>();
            var start = 0;
            foreach (var face in faces)
            {
                indices.AddRange(face.Indices.Select(index => index + start));
                start += face.Positions.Length;
            }

            return new ModelFace([.. faces.SelectMany(static face => face.Positions)], [.. faces.SelectMany(static face => face.Normals)],
                [.. faces.SelectMany(static face => face.TextureCoordinates)], [.. indices]) { Material = faces[0].Material };
        }

        internal static ModelGeometry Bake(ModelGeometry geometry, Matrix4x4 transform)
        {
            if (transform.IsIdentity || Matrix4x4.Invert(transform, out var inverse) == false)
            {
                return geometry;
            }

            var normals = Matrix4x4.Transpose(inverse);
            var mirrored = transform.GetDeterminant() < 0;
            return new ModelGeometry(geometry.Faces.Select(face => face with
            {
                Positions = [.. face.Positions.Select(position => Vector3.Transform(position, transform))],
                Normals = [.. face.Normals.Select(normal => Vector3.Normalize(Vector3.TransformNormal(normal, normals)))],
                Indices = mirrored ? [.. face.Indices.Chunk(3).SelectMany(static corners => new[] { corners[0], corners[2], corners[1] })] : face.Indices,
            }).ToArray());
        }
    }
}
