using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Camera-independent highlight geometry for the selected object. Positions and normals are in render
    /// space; line geometry carries a 12-edge bounding box used when the object's triangles cannot be
    /// extracted (avatars, GPU-skinned attachments, or objects outside the active mesh).
    /// </summary>
    public sealed record WorldSelectionMesh(
        float[] Positions,
        float[] Normals,
        uint[] Indices,
        Vector3 Minimum,
        Vector3 Maximum,
        IReadOnlyList<Guid> ModelObjectIds,
        bool IsLineGeometry)
    {
        public static WorldSelectionMesh Empty { get; } = new(
            [],
            [],
            [],
            Vector3.Zero,
            Vector3.Zero,
            [],
            false);

        public bool IsEmpty => Indices.Length == 0 || Positions.Length == 0 || Positions.Length != Normals.Length;

        public int VertexCount => Positions.Length / 3;

        public int IndexCount => Indices.Length;

        public Vector3 Center => (Minimum + Maximum) * 0.5f;
    }

    /// <summary>
    /// Identifies one CPU-side highlight extraction. Geometry only has to be rebuilt when the selected
    /// object, the owning scene meshes, the linkset membership or a dynamic model transform change.
    /// </summary>
    public readonly record struct WorldSelectionCacheKey(
        Guid SelectedObjectId,
        long StaticGeneration,
        long DynamicGeneration,
        long FamilyHash,
        long TransformHash);

    /// <summary>
    /// Extracts the selected object's triangles from the already-built static and dynamic prim meshes.
    /// The static cells and the flat mesh carry per-vertex object ids; dynamic prim batches that are drawn
    /// with a per-frame model matrix carry the owning object in <see cref="WorldVertex.ModelObjectId"/>, so
    /// their object-local vertices are transformed into render space here. Terrain and water vertices have
    /// an empty object id and are never part of a selection.
    /// </summary>
    public static class WorldSelectionGeometry
    {
        /// <summary>
        /// The official viewer selects the clicked object together with its linkset family
        /// (LLToolSelect::handleObjectSelection in indra/newview/lltoolselect.cpp). This returns the
        /// selected object, its linkset root and every descendant of that root.
        /// </summary>
        public static Guid[] CollectFamily(IEnumerable<WorldSceneObject>? objects, Guid selectedId)
        {
            if (selectedId == Guid.Empty)
            {
                return [];
            }

            var family = new SortedSet<Guid> { selectedId };
            if (objects is null)
            {
                return family.ToArray();
            }

            var list = objects as IReadOnlyList<WorldSceneObject> ?? objects.ToArray();
            var byLocalId = new Dictionary<uint, WorldSceneObject>();
            foreach (var worldObject in list)
            {
                if (worldObject.LocalId != 0)
                {
                    byLocalId[worldObject.LocalId] = worldObject;
                }
            }

            var selected = list.FirstOrDefault(candidate => candidate.Id == selectedId);
            if (selected is null)
            {
                return family.ToArray();
            }

            // Avatars are highlighted with a proxy box; their worn attachments are not linkset children
            // in the prim sense, so do not pull the whole attachment family into the selection.
            if (selected.Shape == WorldPrimitiveShape.Avatar)
            {
                return family.ToArray();
            }

            var root = selected;
            var visited = new HashSet<uint> { root.LocalId };
            for (var depth = 0; depth < 64; depth++)
            {
                if (root.ParentLocalId == 0
                    || visited.Add(root.ParentLocalId) == false
                    || byLocalId.TryGetValue(root.ParentLocalId, out var parent) == false)
                {
                    break;
                }

                root = parent;
            }

            family.Add(root.Id);
            var children = new Dictionary<uint, List<WorldSceneObject>>();
            foreach (var worldObject in list)
            {
                if (worldObject.ParentLocalId == 0)
                {
                    continue;
                }

                if (children.TryGetValue(worldObject.ParentLocalId, out var siblings) == false)
                {
                    siblings = [];
                    children[worldObject.ParentLocalId] = siblings;
                }

                siblings.Add(worldObject);
            }

            var pending = new Queue<uint>();
            pending.Enqueue(root.LocalId);
            var seen = new HashSet<uint> { root.LocalId };
            while (pending.Count > 0)
            {
                var parentLocalId = pending.Dequeue();
                if (children.TryGetValue(parentLocalId, out var descendants) == false)
                {
                    continue;
                }

                foreach (var child in descendants)
                {
                    family.Add(child.Id);
                    if (child.LocalId != 0 && seen.Add(child.LocalId) == true)
                    {
                        pending.Enqueue(child.LocalId);
                    }
                }
            }

            return family.ToArray();
        }

        /// <summary>
        /// Filters the active meshes down to the selected family and returns world-space highlight triangles.
        /// <paramref name="modelTransform"/> resolves the per-frame render transform for dynamic prims that
        /// were built in object-local space.
        /// </summary>
        public static WorldSelectionMesh Extract(
            WorldMesh? staticMesh,
            WorldMesh? dynamicMesh,
            IReadOnlySet<Guid> objectIds,
            Func<Guid, Matrix4x4>? modelTransform = null)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            if (objectIds.Count == 0)
            {
                return WorldSelectionMesh.Empty;
            }

            var builder = new Builder(objectIds, modelTransform);
            if (staticMesh is not null)
            {
                builder.AppendMesh(staticMesh, applyModelTransforms: false);
            }

            if (dynamicMesh is not null)
            {
                builder.AppendMesh(dynamicMesh, applyModelTransforms: true);
            }

            return builder.Build();
        }

        /// <summary>
        /// A 12-line box from the selected object's transform, used for avatars, GPU-skinned geometry and
        /// extraction failures. The transform already carries the object's rotation, scale and linkset parents.
        /// </summary>
        public static WorldSelectionMesh CreateBoundingBox(Matrix4x4 renderTransform)
        {
            ReadOnlySpan<Vector3> corners =
            [
                new Vector3(-0.5f, -0.5f, -0.5f),
                new Vector3(0.5f, -0.5f, -0.5f),
                new Vector3(0.5f, 0.5f, -0.5f),
                new Vector3(-0.5f, 0.5f, -0.5f),
                new Vector3(-0.5f, -0.5f, 0.5f),
                new Vector3(0.5f, -0.5f, 0.5f),
                new Vector3(0.5f, 0.5f, 0.5f),
                new Vector3(-0.5f, 0.5f, 0.5f),
            ];
            uint[] indices =
            [
                0, 1, 1, 2, 2, 3, 3, 0,
                4, 5, 5, 6, 6, 7, 7, 4,
                0, 4, 1, 5, 2, 6, 3, 7,
            ];

            var positions = new float[corners.Length * 3];
            var normals = new float[corners.Length * 3];
            var minimum = new Vector3(float.PositiveInfinity);
            var maximum = new Vector3(float.NegativeInfinity);
            for (var index = 0; index < corners.Length; index++)
            {
                var corner = Vector3.Transform(corners[index], renderTransform);
                positions[index * 3] = corner.X;
                positions[index * 3 + 1] = corner.Y;
                positions[index * 3 + 2] = corner.Z;
                minimum = Vector3.Min(minimum, corner);
                maximum = Vector3.Max(maximum, corner);
            }

            return new WorldSelectionMesh(
                positions,
                normals,
                indices,
                minimum,
                maximum,
                [],
                IsLineGeometry: true);
        }

        /// <summary>
        /// Joins the cached static half of a selection with a freshly extracted dynamic half. Indices are
        /// rebased and duplicate model-object ids are collapsed.
        /// </summary>
        public static WorldSelectionMesh Combine(WorldSelectionMesh first, WorldSelectionMesh second)
        {
            ArgumentNullException.ThrowIfNull(first);
            ArgumentNullException.ThrowIfNull(second);
            if (first.IsEmpty == true)
            {
                return second;
            }

            if (second.IsEmpty == true)
            {
                return first;
            }

            var positions = new float[first.Positions.Length + second.Positions.Length];
            first.Positions.CopyTo(positions, 0);
            second.Positions.CopyTo(positions, first.Positions.Length);
            var normals = new float[first.Normals.Length + second.Normals.Length];
            first.Normals.CopyTo(normals, 0);
            second.Normals.CopyTo(normals, first.Normals.Length);
            var indices = new uint[first.Indices.Length + second.Indices.Length];
            first.Indices.CopyTo(indices, 0);
            var vertexOffset = (uint)(first.Positions.Length / 3);
            for (var index = 0; index < second.Indices.Length; index++)
            {
                indices[first.Indices.Length + index] = second.Indices[index] + vertexOffset;
            }

            var modelObjectIds = new HashSet<Guid>(first.ModelObjectIds);
            foreach (var modelObjectId in second.ModelObjectIds)
            {
                modelObjectIds.Add(modelObjectId);
            }

            return new WorldSelectionMesh(
                positions,
                normals,
                indices,
                Vector3.Min(first.Minimum, second.Minimum),
                Vector3.Max(first.Maximum, second.Maximum),
                modelObjectIds.OrderBy(id => id).ToArray(),
                IsLineGeometry: false);
        }

        /// <summary>Stable hash of the linkset membership used by <see cref="WorldSelectionCacheKey"/>.</summary>
        public static long ComputeFamilyHash(IReadOnlyList<Guid> objectIds)
        {
            var hash = 14695981039346656037UL;
            Span<byte> bytes = stackalloc byte[16];
            for (var index = 0; index < objectIds.Count; index++)
            {
                objectIds[index].TryWriteBytes(bytes);
                for (var byteIndex = 0; byteIndex < bytes.Length; byteIndex++)
                {
                    hash ^= bytes[byteIndex];
                    hash *= 1099511628211UL;
                }
            }

            return unchecked((long)hash);
        }

        /// <summary>
        /// Quantized hash of the dynamic model transforms that extraction baked into the geometry. Quantizing
        /// avoids re-extracting for float noise while still following moving prims and animated attachments.
        /// </summary>
        public static long ComputeTransformHash(
            IReadOnlyList<Guid> modelObjectIds,
            Func<Guid, Matrix4x4> modelTransform)
        {
            ArgumentNullException.ThrowIfNull(modelObjectIds);
            ArgumentNullException.ThrowIfNull(modelTransform);
            var hash = 14695981039346656037UL;
            for (var index = 0; index < modelObjectIds.Count; index++)
            {
                var matrix = modelTransform(modelObjectIds[index]);
                hash = Mix(hash, Quantize(matrix.M11));
                hash = Mix(hash, Quantize(matrix.M12));
                hash = Mix(hash, Quantize(matrix.M13));
                hash = Mix(hash, Quantize(matrix.M14));
                hash = Mix(hash, Quantize(matrix.M21));
                hash = Mix(hash, Quantize(matrix.M22));
                hash = Mix(hash, Quantize(matrix.M23));
                hash = Mix(hash, Quantize(matrix.M24));
                hash = Mix(hash, Quantize(matrix.M31));
                hash = Mix(hash, Quantize(matrix.M32));
                hash = Mix(hash, Quantize(matrix.M33));
                hash = Mix(hash, Quantize(matrix.M34));
            }

            return unchecked((long)hash);
        }

        /// <summary>Transform hash for one object, used for the avatar/attachment bounding-box fallback.</summary>
        public static long ComputeTransformHash(Guid objectId, Func<Guid, Matrix4x4> modelTransform)
        {
            ArgumentNullException.ThrowIfNull(modelTransform);
            var matrix = modelTransform(objectId);
            var hash = 14695981039346656037UL;
            hash = Mix(hash, Quantize(matrix.M11));
            hash = Mix(hash, Quantize(matrix.M12));
            hash = Mix(hash, Quantize(matrix.M13));
            hash = Mix(hash, Quantize(matrix.M14));
            hash = Mix(hash, Quantize(matrix.M21));
            hash = Mix(hash, Quantize(matrix.M22));
            hash = Mix(hash, Quantize(matrix.M23));
            hash = Mix(hash, Quantize(matrix.M24));
            hash = Mix(hash, Quantize(matrix.M31));
            hash = Mix(hash, Quantize(matrix.M32));
            hash = Mix(hash, Quantize(matrix.M33));
            hash = Mix(hash, Quantize(matrix.M34));
            return unchecked((long)hash);
        }

        public static WorldSelectionCacheKey CreateCacheKey(
            Guid selectedObjectId,
            long staticGeneration,
            long dynamicGeneration,
            long familyHash,
            long transformHash)
        {
            return new WorldSelectionCacheKey(
                selectedObjectId,
                staticGeneration,
                dynamicGeneration,
                familyHash,
                transformHash);
        }

        private static ulong Mix(ulong hash, long value)
        {
            var bits = unchecked((ulong)value);
            for (var shift = 0; shift < 64; shift += 8)
            {
                hash ^= (byte)(bits >> shift);
                hash *= 1099511628211UL;
            }

            return hash;
        }

        private static long Quantize(float value)
        {
            return float.IsFinite(value) ? (long)MathF.Round(value * 1000f) : 0;
        }

        private sealed class Builder(IReadOnlySet<Guid> objectIds, Func<Guid, Matrix4x4>? modelTransform)
        {
            private readonly List<float> _positions = [];
            private readonly List<float> _normals = [];
            private readonly List<uint> _indices = [];
            private readonly HashSet<Guid> _modelObjectIds = [];
            private readonly Dictionary<int, uint> _vertexMap = [];
            private Vector3 _minimum = new(float.PositiveInfinity);
            private Vector3 _maximum = new(float.NegativeInfinity);

            public void AppendMesh(WorldMesh mesh, bool applyModelTransforms)
            {
                if (mesh.StaticCells.Count > 0)
                {
                    foreach (var cell in mesh.StaticCells)
                    {
                        AppendTriangles(cell.Vertices, cell.LocalIndices, applyModelTransforms);
                    }

                    return;
                }

                AppendTriangles(mesh.Vertices, mesh.Indices, applyModelTransforms);
            }

            public WorldSelectionMesh Build()
            {
                if (_indices.Count == 0 || _positions.Count == 0)
                {
                    return WorldSelectionMesh.Empty;
                }

                return new WorldSelectionMesh(
                    _positions.ToArray(),
                    _normals.ToArray(),
                    _indices.ToArray(),
                    _minimum,
                    _maximum,
                    _modelObjectIds.OrderBy(id => id).ToArray(),
                    IsLineGeometry: false);
            }

            private void AppendTriangles(
                IReadOnlyList<WorldVertex> vertices,
                IReadOnlyList<uint> sourceIndices,
                bool applyModelTransforms)
            {
                _vertexMap.Clear();
                for (var index = 0; index + 2 < sourceIndices.Count; index += 3)
                {
                    var firstIndex = sourceIndices[index];
                    var secondIndex = sourceIndices[index + 1];
                    var thirdIndex = sourceIndices[index + 2];
                    if (firstIndex >= vertices.Count
                        || secondIndex >= vertices.Count
                        || thirdIndex >= vertices.Count)
                    {
                        continue;
                    }

                    var first = vertices[(int)firstIndex];
                    if (objectIds.Contains(first.ObjectId) == false
                        || vertices[(int)secondIndex].ObjectId != first.ObjectId
                        || vertices[(int)thirdIndex].ObjectId != first.ObjectId)
                    {
                        continue;
                    }

                    _indices.Add(AppendVertex(vertices, (int)firstIndex, applyModelTransforms));
                    _indices.Add(AppendVertex(vertices, (int)secondIndex, applyModelTransforms));
                    _indices.Add(AppendVertex(vertices, (int)thirdIndex, applyModelTransforms));
                }
            }

            private uint AppendVertex(
                IReadOnlyList<WorldVertex> vertices,
                int sourceIndex,
                bool applyModelTransforms)
            {
                if (_vertexMap.TryGetValue(sourceIndex, out var existing) == true)
                {
                    return existing;
                }

                var vertex = vertices[sourceIndex];
                var position = vertex.Position;
                var normal = vertex.Normal;
                if (applyModelTransforms == true && vertex.ModelObjectId != Guid.Empty)
                {
                    var matrix = modelTransform?.Invoke(vertex.ModelObjectId) ?? Matrix4x4.Identity;
                    position = Vector3.Transform(position, matrix);
                    normal = TransformNormal(normal, matrix);
                    if (modelTransform is not null)
                    {
                        _modelObjectIds.Add(vertex.ModelObjectId);
                    }
                }

                var emitted = (uint)(_positions.Count / 3);
                _vertexMap[sourceIndex] = emitted;
                _positions.Add(position.X);
                _positions.Add(position.Y);
                _positions.Add(position.Z);
                _normals.Add(normal.X);
                _normals.Add(normal.Y);
                _normals.Add(normal.Z);
                _minimum = Vector3.Min(_minimum, position);
                _maximum = Vector3.Max(_maximum, position);
                return emitted;
            }

            private static Vector3 TransformNormal(Vector3 normal, Matrix4x4 matrix)
            {
                if (Matrix4x4.Invert(matrix, out var inverse) == true)
                {
                    normal = Vector3.TransformNormal(normal, Matrix4x4.Transpose(inverse));
                }

                var lengthSquared = normal.LengthSquared();
                return lengthSquared > 0.000001f ? normal / MathF.Sqrt(lengthSquared) : Vector3.Zero;
            }
        }
    }
}
