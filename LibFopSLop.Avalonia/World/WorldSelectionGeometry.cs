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
    /// One texture-entry (face) selected by the LLToolFace build tool. The face index is the prim's
    /// texture-entry slot, which is also the per-vertex material slot in both static and dynamic meshes.
    /// </summary>
    public readonly record struct WorldFaceSelection(Guid ObjectId, int FaceIndex);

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
            return CollectFamilies(objects, [selectedId]);
        }

        /// <summary>
        /// The union of the selected objects' linkset families. Multi-object selection extends the
        /// selection one family at a time (LLToolSelect::handleObjectSelection with MASK_SHIFT), so every
        /// clicked root contributes its whole linkset to the highlight.
        /// </summary>
        public static Guid[] CollectFamilies(IEnumerable<WorldSceneObject>? objects, IEnumerable<Guid> selectedIds)
        {
            var ids = selectedIds.Where(id => id != Guid.Empty).Distinct().ToArray();
            if (ids.Length == 0)
            {
                return [];
            }

            var family = new SortedSet<Guid>(ids);
            if (objects is null)
            {
                return family.ToArray();
            }

            var list = objects as IReadOnlyList<WorldSceneObject> ?? objects.ToArray();
            // Local ids are per region. Keying only by local id let a neighbouring region's prim
            // with the same id join the family, which produced huge selection boxes and dragged
            // unrelated children into manipulator previews.
            var byLocalId = new Dictionary<(ulong RegionHandle, uint LocalId), WorldSceneObject>();
            foreach (var worldObject in list)
            {
                if (worldObject.LocalId != 0)
                {
                    byLocalId[(worldObject.RegionHandle, worldObject.LocalId)] = worldObject;
                }
            }

            var byId = new Dictionary<Guid, WorldSceneObject>();
            foreach (var worldObject in list)
            {
                byId[worldObject.Id] = worldObject;
            }

            Dictionary<(ulong RegionHandle, uint ParentLocalId), List<WorldSceneObject>>? children = null;
            foreach (var selectedId in ids)
            {
                if (byId.TryGetValue(selectedId, out var selected) == false)
                {
                    continue;
                }

                // Avatars are highlighted with a proxy box; their worn attachments are not linkset
                // children in the prim sense, so do not pull the whole attachment family into the
                // selection.
                if (selected.Shape == WorldPrimitiveShape.Avatar)
                {
                    continue;
                }

                var regionHandle = selected.RegionHandle;
                var root = selected;
                var visited = new HashSet<uint> { root.LocalId };
                for (var depth = 0; depth < 64; depth++)
                {
                    if (root.ParentLocalId == 0
                        || visited.Add(root.ParentLocalId) == false
                        || byLocalId.TryGetValue((regionHandle, root.ParentLocalId), out var parent) == false
                        // An attachment linkset roots at the prim attached to the avatar
                        // (LLViewerObject::getRootEdit), so the family never grows to the wearer and
                        // every other attachment.
                        || parent.Shape == WorldPrimitiveShape.Avatar)
                    {
                        break;
                    }

                    root = parent;
                }

                family.Add(root.Id);
                if (children is null)
                {
                    children = new Dictionary<(ulong RegionHandle, uint ParentLocalId), List<WorldSceneObject>>();
                    foreach (var worldObject in list)
                    {
                        if (worldObject.ParentLocalId == 0)
                        {
                            continue;
                        }

                        var childKey = (worldObject.RegionHandle, worldObject.ParentLocalId);
                        if (children.TryGetValue(childKey, out var siblings) == false)
                        {
                            siblings = [];
                            children[childKey] = siblings;
                        }

                        siblings.Add(worldObject);
                    }
                }

                var pending = new Queue<(ulong RegionHandle, uint LocalId)>();
                pending.Enqueue((regionHandle, root.LocalId));
                var seen = new HashSet<(ulong RegionHandle, uint LocalId)> { (regionHandle, root.LocalId) };
                while (pending.Count > 0)
                {
                    var parentKey = pending.Dequeue();
                    if (children.TryGetValue(parentKey, out var descendants) == false)
                    {
                        continue;
                    }

                    foreach (var child in descendants)
                    {
                        family.Add(child.Id);
                        var childKey = (child.RegionHandle, child.LocalId);
                        if (child.LocalId != 0 && seen.Add(childKey) == true)
                        {
                            pending.Enqueue(childKey);
                        }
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
        /// Extracts only the selected texture entries (LLToolFace's TE-level selection). A triangle is
        /// included when all three vertices share one object and one material slot and that pair is in
        /// <paramref name="faces"/>.
        /// </summary>
        public static WorldSelectionMesh ExtractFaces(
            WorldMesh? staticMesh,
            WorldMesh? dynamicMesh,
            IReadOnlySet<WorldFaceSelection> faces,
            Func<Guid, Matrix4x4>? modelTransform = null)
        {
            ArgumentNullException.ThrowIfNull(faces);
            if (faces.Count == 0)
            {
                return WorldSelectionMesh.Empty;
            }

            var objectIds = new HashSet<Guid>();
            foreach (var face in faces)
            {
                objectIds.Add(face.ObjectId);
            }

            var builder = new Builder(objectIds, modelTransform, faces);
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

        private sealed class Builder(
            IReadOnlySet<Guid> objectIds,
            Func<Guid, Matrix4x4>? modelTransform,
            IReadOnlySet<WorldFaceSelection>? faceSelections = null)
        {
            private readonly List<float> _positions = [];
            private readonly List<float> _normals = [];
            private readonly List<uint> _indices = [];
            private readonly HashSet<Guid> _modelObjectIds = [];
            private readonly Dictionary<int, uint> _vertexMap = [];
            private readonly HashSet<int> _matchingPickObjectIndices = [];
            private Vector3 _minimum = new(float.PositiveInfinity);
            private Vector3 _maximum = new(float.NegativeInfinity);

            public void AppendMesh(WorldMesh mesh, bool applyModelTransforms)
            {
                if (mesh.StaticCells.Count > 0)
                {
                    foreach (var cell in mesh.StaticCells)
                    {
                        // Cell builds are incremental, so re-extracting after a streaming upload is
                        // cheap when most cells cannot contain any of the selected objects. Terrain
                        // and other untracked triangles never carry a selected object id.
                        if (CellMayContainObject(cell) == false)
                        {
                            continue;
                        }

                        if (cell.Vertices.Length > 0)
                        {
                            IReadOnlyDictionary<Guid, int>? firstSlots = null;
                            if (faceSelections is not null && cell.PickVertexObjects is { Count: > 0 } objects)
                            {
                                var slots = new Dictionary<Guid, int>(objects.Count);
                                foreach (var entry in objects)
                                {
                                    slots[entry.Id] = entry.FirstMaterialSlot;
                                }

                                firstSlots = slots;
                            }

                            AppendTriangles(
                                cell.Vertices,
                                cell.LocalIndices,
                                applyModelTransforms,
                                firstSlots,
                                materialFaceIndices: null);
                        }
                        else
                        {
                            // Static-builder cells retain only the packed GPU vertices and the pick
                            // tables; the full WorldVertex array is released after the build.
                            AppendPackedTriangles(cell);
                        }
                    }

                    return;
                }

                AppendTriangles(
                    mesh.Vertices,
                    mesh.Indices,
                    applyModelTransforms,
                    firstMaterialSlots: null,
                    materialFaceIndices: mesh.MaterialFaceIndices);
            }

            private bool CellMayContainObject(WorldStaticCellLayout cell)
            {
                if (cell.Vertices.Length > 0)
                {
                    // Legacy cells have no packed pick metadata to pre-filter on.
                    return true;
                }

                var hasMetadata = false;
                if (cell.PickTable is { } pickTable)
                {
                    hasMetadata = true;
                    foreach (var pickObject in pickTable.Objects)
                    {
                        if (objectIds.Contains(pickObject.ObjectId))
                        {
                            return true;
                        }
                    }
                }

                if (cell.PickVertexObjects is { } vertexObjects)
                {
                    hasMetadata = true;
                    foreach (var pickObject in vertexObjects)
                    {
                        if (objectIds.Contains(pickObject.Id))
                        {
                            return true;
                        }
                    }
                }

                // No metadata at all: the packed triangle scan is the only way to know.
                return hasMetadata == false;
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
                bool applyModelTransforms,
                IReadOnlyDictionary<Guid, int>? firstMaterialSlots = null,
                IReadOnlyList<int>? materialFaceIndices = null)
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
                        || vertices[(int)secondIndex].ObjectHandle != first.ObjectHandle
                        || vertices[(int)thirdIndex].ObjectHandle != first.ObjectHandle)
                    {
                        continue;
                    }

                    if (faceSelections is not null
                        && (vertices[(int)secondIndex].MaterialSlot != first.MaterialSlot
                            || vertices[(int)thirdIndex].MaterialSlot != first.MaterialSlot
                            || faceSelections.Contains(new WorldFaceSelection(
                                first.ObjectId,
                                ResolveFaceIndex(first.ObjectId, first.MaterialSlot, firstMaterialSlots, materialFaceIndices))) == false))
                    {
                        continue;
                    }

                    _modelObjectIds.Add(first.ObjectId);
                    _indices.Add(AppendVertex(vertices, (int)firstIndex, applyModelTransforms));
                    _indices.Add(AppendVertex(vertices, (int)secondIndex, applyModelTransforms));
                    _indices.Add(AppendVertex(vertices, (int)thirdIndex, applyModelTransforms));
                }
            }

            private static int ResolveFaceIndex(
                Guid objectId,
                int materialSlot,
                IReadOnlyDictionary<Guid, int>? firstMaterialSlots,
                IReadOnlyList<int>? materialFaceIndices)
            {
                if (firstMaterialSlots is not null
                    && firstMaterialSlots.TryGetValue(objectId, out var firstMaterialSlot))
                {
                    return materialSlot - firstMaterialSlot;
                }

                if (materialFaceIndices is not null
                    && materialSlot >= 0
                    && materialSlot < materialFaceIndices.Count
                    && materialFaceIndices[materialSlot] >= 0)
                {
                    return materialFaceIndices[materialSlot];
                }

                return materialSlot;
            }

            /// <summary>
            /// Extracts the selected triangles from a static-builder cell that only kept packed vertices.
            /// <c>PickTags</c> names the owning object table entry per vertex, so the selection filter
            /// runs without unpacking the whole cell; positions and normals come straight from the
            /// packed storage.
            /// </summary>
            private void AppendPackedTriangles(WorldStaticCellLayout cell)
            {
                if (cell.PackedVertices is not { Length: > 0 } packed
                    || cell.PickTags is not { Length: > 0 } tags
                    || cell.PickVertexObjects is not { Count: > 0 } objects)
                {
                    return;
                }

                _vertexMap.Clear();
                _matchingPickObjectIndices.Clear();
                for (var index = 0; index < objects.Count; index++)
                {
                    if (objectIds.Contains(objects[index].Id))
                    {
                        _matchingPickObjectIndices.Add(index);
                    }
                }

                if (_matchingPickObjectIndices.Count == 0)
                {
                    return;
                }

                // The pick table keeps every object's triangles in one contiguous run, so only the selected
                // objects' runs are visited instead of every triangle of a dense cell (8–24 ms per
                // re-extraction in busy regions). The per-vertex tags stay authoritative: when the table
                // lacks a tagged object, the whole cell is scanned.
                if (cell.PickTable is { } pickTable && PickTableCoversMatches(pickTable, objects))
                {
                    var pickIndices = pickTable.Indices;
                    foreach (var pickObject in pickTable.Objects)
                    {
                        if (objectIds.Contains(pickObject.ObjectId) == false)
                        {
                            continue;
                        }

                        var start = Math.Max(0, pickObject.IndexStart);
                        var end = Math.Min(pickIndices.Length, pickObject.IndexStart + pickObject.IndexCount);
                        for (var index = start; index + 2 < end; index += 3)
                        {
                            AppendPackedTriangle(cell, packed, tags, objects, pickIndices[index], pickIndices[index + 1], pickIndices[index + 2]);
                        }
                    }

                    return;
                }

                for (var index = 0; index + 2 < cell.LocalIndices.Length; index += 3)
                {
                    AppendPackedTriangle(cell, packed, tags, objects, cell.LocalIndices[index], cell.LocalIndices[index + 1], cell.LocalIndices[index + 2]);
                }
            }

            private bool PickTableCoversMatches(WorldPickTable pickTable, IReadOnlyList<WorldPickVertexObject> objects)
            {
                foreach (var objectIndex in _matchingPickObjectIndices)
                {
                    var id = objects[objectIndex].Id;
                    var found = false;
                    foreach (var pickObject in pickTable.Objects)
                    {
                        if (pickObject.ObjectId == id)
                        {
                            found = true;
                            break;
                        }
                    }

                    if (found == false)
                    {
                        return false;
                    }
                }

                return true;
            }

            private void AppendPackedTriangle(
                WorldStaticCellLayout cell,
                ReadOnlySpan<byte> packed,
                uint[] tags,
                IReadOnlyList<WorldPickVertexObject> objects,
                uint firstIndex,
                uint secondIndex,
                uint thirdIndex)
            {
                if (firstIndex >= tags.Length || secondIndex >= tags.Length || thirdIndex >= tags.Length)
                {
                    return;
                }

                var firstTag = tags[firstIndex];
                if (firstTag == 0
                    || (tags[secondIndex] >> 8) != (firstTag >> 8)
                    || (tags[thirdIndex] >> 8) != (firstTag >> 8))
                {
                    return;
                }

                var objectIndex = (int)(firstTag >> 8) - 1;
                if (_matchingPickObjectIndices.Contains(objectIndex) == false)
                {
                    return;
                }

                var objectId = objects[objectIndex].Id;
                if (faceSelections is not null)
                {
                    var faceSlot = (int)(firstTag & 0xFF);
                    if ((int)(tags[secondIndex] & 0xFF) != faceSlot
                        || (int)(tags[thirdIndex] & 0xFF) != faceSlot
                        || faceSelections.Contains(new WorldFaceSelection(objectId, faceSlot)) == false)
                    {
                        return;
                    }
                }

                _modelObjectIds.Add(objectId);
                _indices.Add(AppendPackedVertex(cell, packed, (int)firstIndex));
                _indices.Add(AppendPackedVertex(cell, packed, (int)secondIndex));
                _indices.Add(AppendPackedVertex(cell, packed, (int)thirdIndex));
            }

            private uint AppendPackedVertex(WorldStaticCellLayout cell, ReadOnlySpan<byte> packed, int sourceIndex)
            {
                if (_vertexMap.TryGetValue(sourceIndex, out var existing) == true)
                {
                    return existing;
                }

                var position = WorldVertexPacker.ReadPosition(packed, sourceIndex);
                var normal = WorldVertexPacker.ReadNormal(packed, sourceIndex);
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
                    // An object's vertices are contiguous, so a one-entry cache resolves the model matrix
                    // and its inverse-transpose once per object instead of once per vertex.
                    if (_cachedModelValid == false || _cachedModelId != vertex.ModelObjectId)
                    {
                        _cachedModelId = vertex.ModelObjectId;
                        _cachedModel = modelTransform?.Invoke(vertex.ModelObjectId) ?? Matrix4x4.Identity;
                        _cachedHasNormalMatrix = Matrix4x4.Invert(_cachedModel, out var inverse);
                        _cachedNormalMatrix = _cachedHasNormalMatrix ? Matrix4x4.Transpose(inverse) : Matrix4x4.Identity;
                        _cachedModelValid = true;
                    }

                    position = Vector3.Transform(position, _cachedModel);
                    normal = TransformNormal(normal, in _cachedNormalMatrix, _cachedHasNormalMatrix);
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

            private Guid _cachedModelId;
            private Matrix4x4 _cachedModel;
            private Matrix4x4 _cachedNormalMatrix;
            private bool _cachedHasNormalMatrix;
            private bool _cachedModelValid;

            private static Vector3 TransformNormal(Vector3 normal, in Matrix4x4 normalMatrix, bool hasNormalMatrix)
            {
                if (hasNormalMatrix)
                {
                    normal = Vector3.TransformNormal(normal, normalMatrix);
                }

                var lengthSquared = normal.LengthSquared();
                return lengthSquared > 0.000001f ? normal / MathF.Sqrt(lengthSquared) : Vector3.Zero;
            }
        }
    }
}
