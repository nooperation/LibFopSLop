using System.Numerics;

namespace LibFopSLop.Client.Models
{
    /// <summary>
    /// Triangles that share one material. A corner is an index into the vertex arrays, which have equal lengths. A mesh
    /// asset stores indices in 16 bits, so a face holds at most <see cref="MaximumVertices"/> vertices.
    /// </summary>
    public sealed record ModelFace(Vector3[] Positions, Vector3[] Normals, Vector2[] TextureCoordinates, int[] Indices)
    {
        public const int MaximumVertices = 65535;

        /// <summary>Index into the material list of the model this face belongs to.</summary>
        public int Material { get; init; }

        /// <summary>What moves each vertex, when the shape is rigged.</summary>
        public ModelWeights[]? Weights { get; init; }

        public int TriangleCount => Indices.Length / 3;

        public static ModelFace Empty(int material = 0)
        {
            return new ModelFace([], [], [], []) { Material = material };
        }
    }

    /// <summary>One version of a mesh: a face per material, in the same order in every level of detail.</summary>
    public sealed record ModelGeometry(IReadOnlyList<ModelFace> Faces)
    {
        /// <summary>A prim, and so a mesh, has at most this many faces (LL_SCULPT_MESH_MAX_FACES).</summary>
        public const int MaximumFaces = 8;

        public int TriangleCount => Faces.Sum(static face => face.TriangleCount);

        public int VertexCount => Faces.Sum(static face => face.Positions.Length);

        public (Vector3 Minimum, Vector3 Maximum) Bounds()
        {
            var minimum = new Vector3(float.PositiveInfinity);
            var maximum = new Vector3(float.NegativeInfinity);
            foreach (var face in Faces)
            {
                foreach (var position in face.Positions)
                {
                    minimum = Vector3.Min(minimum, position);
                    maximum = Vector3.Max(maximum, position);
                }
            }

            return minimum.X <= maximum.X ? (minimum, maximum) : (Vector3.Zero, Vector3.Zero);
        }

        /// <summary>Moves and stretches every face; normals follow the inverse stretch (LLModel::normalizeVolumeFaces).</summary>
        public ModelGeometry Rescale(Vector3 offset, Vector3 scale)
        {
            return new ModelGeometry(Faces.Select(face => face with
            {
                Positions = [.. face.Positions.Select(position => (position + offset) * scale)],
                Normals = [.. face.Normals.Select(normal => normal == Vector3.Zero ? normal : Vector3.Normalize(normal / scale))],
            }).ToArray());
        }
    }

    /// <summary>
    /// What a mesh collides as. Hulls win over triangles when both are given, as in the asset (LLModel::writeModel). With
    /// neither, the simulator uses <paramref name="BaseHull"/>, one convex shape around everything.
    /// </summary>
    public sealed record ModelPhysics(IReadOnlyList<Vector3> BaseHull, IReadOnlyList<IReadOnlyList<Vector3>> Hulls, ModelGeometry? Triangles)
    {
        /// <summary>True when the object should collide as this shape rather than as its convex hull.</summary>
        public bool IsDetailed => Hulls.Count > 0 || Triangles is not null;
    }

    /// <summary>A mesh ready to be written: finest level first in the constructor, everything within the unit cube around the origin.</summary>
    public sealed record ModelMesh(string Name, ModelGeometry High, ModelGeometry Medium, ModelGeometry Low, ModelGeometry Lowest, ModelPhysics Physics)
    {
        /// <summary>The size that was divided out to fit the unit cube.</summary>
        public Vector3 NormalizedScale { get; init; } = Vector3.One;

        /// <summary>The joints the levels are bound to; null for a mesh that is not rigged.</summary>
        public ModelSkin? Skin { get; init; }
    }
}
