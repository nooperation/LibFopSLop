using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>Which object geometry a build should emit. Flexible prims are rebuilt on their own cadence.</summary>
    public enum WorldGeometryFilter
    {
        All,
        Static,
        Flexible,
    }
    public readonly record struct WorldVertex(Vector3 Position, Vector3 Normal, Vector2 TextureCoordinate, Vector4 Color)
    {
        public int MaterialSlot { get; init; }

        public Vector2 TextureCoordinate1 { get; init; }

        public Vector2 TextureCoordinate2 { get; init; }

        public Vector2 TextureCoordinate3 { get; init; }

        // Interned handles (WorldObjectIdTable) instead of two Guids: 112 → 84 bytes per vertex.
        private readonly int _objectHandle;
        private readonly int _modelObjectHandle;

        public Guid ObjectId
        {
            get => WorldObjectIdTable.Get(_objectHandle);
            init => _objectHandle = WorldObjectIdTable.Intern(value);
        }

        /// <summary>
        /// When set, the vertex is in prim-local space and the batch is transformed by the object's current
        /// render transform at draw time (moving prims) instead of being baked into the dynamic mesh.
        /// </summary>
        public Guid ModelObjectId
        {
            get => WorldObjectIdTable.Get(_modelObjectHandle);
            init => _modelObjectHandle = WorldObjectIdTable.Intern(value);
        }

        /// <summary>The interned <see cref="ObjectId"/>: equal handles mean equal ids (cheap per-vertex comparisons).</summary>
        internal int ObjectHandle
        {
            get => _objectHandle;
            init => _objectHandle = value;
        }

        /// <summary>The interned <see cref="ModelObjectId"/>.</summary>
        internal int ModelObjectHandle
        {
            get => _modelObjectHandle;
            init => _modelObjectHandle = value;
        }
    }

    /// <summary>
    /// Bind-pose vertical extent of one avatar's overlay geometry in avatar-local render space (Y up).
    /// Impostor bakes use the centre and height to frame the card instead of a fixed window.
    /// </summary>
    public readonly record struct WorldAvatarLocalBounds(float MinY, float MaxY)
    {
        public float Height => MathF.Max(0f, MaxY - MinY);

        public float CenterY => (MinY + MaxY) * 0.5f;
    }

    /// <summary>
    /// One loose flexible-path prim in a dynamic build: the vertex range it emitted and the inputs needed to
    /// re-tessellate it alone when its simulation steps (WorldVolumeMeshBuilder.RebuildFlexible).
    /// </summary>
    public sealed record WorldFlexiblePatch(
        WorldSceneObject Object,
        Matrix4x4 Transform,
        IReadOnlyList<WorldSurfaceMaterial> Materials,
        float Detail,
        int FirstVertex,
        int VertexCount)
    {
        /// <summary>
        /// For a worn flexie: the wearer, whose presented root replaces the build-time one. The prim's transform is
        /// then <see cref="AttachmentLocal"/> times that root, and its vertices are stored relative to the root
        /// (they draw with the avatar as model object), with baked texture coordinates left untouched.
        /// </summary>
        public Guid OwnerAvatarId { get; init; }

        /// <summary>Scale times the joint-following avatar-local transform (Second Life frame) of a worn flexie.</summary>
        public Matrix4x4 AttachmentLocal { get; init; } = Matrix4x4.Identity;

        /// <summary>The wearer's root (Second Life frame) at build time, used when no presented root is available.</summary>
        public Matrix4x4 BuildRoot { get; init; } = Matrix4x4.Identity;
    }

    public sealed record WorldMesh(
        WorldVertex[] Vertices,
        uint[] Indices,
        IReadOnlyList<WorldDrawBatch> Batches,
        IReadOnlyDictionary<Guid, WorldTextureAsset> Textures,
        long Generation)
    {
        /// <summary>Flexies of a dynamic build that the renderer can re-tessellate in place between builds.</summary>
        public IReadOnlyList<WorldFlexiblePatch> FlexiblePatches { get; init; } = [];

        /// <summary>
        /// True when every animated object of this dynamic build is a loose (unworn) flexie with a patch, so per-flexie
        /// refreshes alone keep its animation current and the timed full rebuild can slow to a safety period. Worn
        /// flexies (anchored at the build-time joint pose) and glTF-animated prims still need it.
        /// </summary>
        public bool AnimationCoveredByFlexiblePatches { get; init; }

        public IReadOnlyList<WorldParticleEmitter> ParticleEmitters { get; init; } = Array.Empty<WorldParticleEmitter>();

        /// <summary>
        /// The scene texture-alpha revision the batches were resolved against, or -1 when unknown. The renderer
        /// skips the post-install alpha re-check when the scene has not changed any texture's alpha since.
        /// </summary>
        public long TextureAlphaRevision { get; init; } = -1;

        /// <summary>
        /// Point-light candidates, nearest to the build camera first (up to 256). The renderer selects the
        /// eight it uploads every frame (WorldLocalLightSelector), so this is not the drawn set.
        /// </summary>
        public IReadOnlyList<WorldPointLight> Lights { get; init; } = Array.Empty<WorldPointLight>();

        /// <summary>True when the mesh contains flexible prims that need periodic rebuilds for animation.</summary>
        public bool HasAnimatedObjects { get; init; }

        /// <summary>
        /// Distance from the build camera to the nearest animated object, used to slow overlay rebuilds for
        /// flexible work that is only visible far away. Positive infinity when nothing is animated.
        /// </summary>
        public float NearestAnimatedDistance { get; init; } = float.PositiveInfinity;

        /// <summary>
        /// Distance to the nearest worn flexible/glTF-animated attachment, measured from its avatar root.
        /// The dynamic prim mesh uses it to run the avatar animation cadence only when such an attachment
        /// is present, without speeding up loose flexible scenery.
        /// </summary>
        public float NearestAvatarAnimatedDistance { get; init; } = float.PositiveInfinity;

        /// <summary>
        /// Distance from the build camera to the nearest loose (not worn) flexible prim. The directional shadow
        /// refreshes its near cascade every frame while one is inside it, so a waving flag does not self-shadow
        /// from a stale captured pose (renderer-todo G6). Positive infinity when there is none.
        /// </summary>
        public float NearestLooseFlexibleDistance { get; init; } = float.PositiveInfinity;

        /// <summary>True when the scene contains flexible-path prims, which render from the dynamic prim mesh.</summary>
        public bool HasDynamicPrims { get; init; }

        public IReadOnlyList<WorldReflectionProbe> ReflectionProbes { get; init; } = Array.Empty<WorldReflectionProbe>();

        /// <summary>Projector candidates (up to 256); the renderer selects two per frame.</summary>
        public IReadOnlyList<WorldSpotLight> SpotLights { get; init; } = Array.Empty<WorldSpotLight>();

        /// <summary>Per-vertex skinning for a GPU-skinned avatar overlay, parallel to <see cref="Vertices"/>.</summary>
        public WorldVertexSkin[]? Skinning { get; init; }

        /// <summary>The palette layout that <see cref="Skinning"/> indexes.</summary>
        public WorldSkinLayout? SkinLayout { get; init; }

        /// <summary>
        /// Per-avatar-root vertical bounds of the bind-pose overlay vertices, keyed by
        /// <see cref="WorldDrawBatch.SkinRoot"/>. Null for meshes that are not avatar overlays.
        /// </summary>
        public IReadOnlyDictionary<int, WorldAvatarLocalBounds>? AvatarBounds { get; init; }

        /// <summary>
        /// Avatar overlays only: the contiguous vertex slice each avatar root (and the region-space attachments
        /// on root 0) contributed, in vertex order. The remote overlay upload keeps unchanged slices resident in
        /// its GPU arena and writes only the changed ones. Null for other meshes.
        /// </summary>
        public IReadOnlyList<WorldAvatarMeshSegment>? AvatarSegments { get; init; }

        /// <summary>
        /// Static geometry partitioned by 32 m region cell (base terrain/water is cell -1). Each cell owns
        /// its vertices, batched local indices and local batch runs, so neither rebuilding nor GPU upload
        /// needs a merged array. Empty for non-static builds.
        /// </summary>
        public IReadOnlyList<WorldStaticCellLayout> StaticCells { get; init; } = Array.Empty<WorldStaticCellLayout>();

        /// <summary>
        /// Global material slot to texture-entry (face) index for flat meshes. BuildBatches fills one
        /// entry per material slot; -1 marks terrain/water/generated slots, which are not prim faces.
        /// Static cells resolve the face from their per-vertex pick tags instead.
        /// </summary>
        public IReadOnlyList<int> MaterialFaceIndices { get; init; } = Array.Empty<int>();

        /// <summary>
        /// Remote avatar overlays only: the vertices and skins kept in their fragments' arrays instead of merged.
        /// When set, <see cref="Vertices"/> and <see cref="Skinning"/> are empty and <see cref="Indices"/> address
        /// <see cref="WorldMeshVertexParts.VertexCount"/> output vertices.
        /// </summary>
        public WorldMeshVertexParts? VertexParts { get; init; }

        /// <summary>
        /// Avatar overlays built with a fragment cache: the cache's build serial, reported back through
        /// <see cref="WorldAvatarOverlayBuilder.AvatarFragmentCache.MarkActive"/> when the overlay is activated.
        /// </summary>
        public long OverlayBuildSerial { get; init; }

        /// <summary>Output vertices of a flat or parted mesh (not static cells).</summary>
        public int VertexCount => VertexParts?.VertexCount ?? Vertices.Length;

        /// <summary>Vertices across <see cref="StaticCells"/>, or <see cref="VertexCount"/> for a flat mesh.</summary>
        public int EffectiveVertexCount => StaticCells.Count == 0
            ? VertexCount
            : StaticCells.Sum(cell => cell.VertexCount);

        /// <summary>Indices across <see cref="StaticCells"/>, or <see cref="Indices"/> for a flat mesh.</summary>
        public int EffectiveIndexCount => StaticCells.Count == 0
            ? Indices.Length
            : StaticCells.Sum(cell => cell.IndexCount);
    }

    /// <summary>
    /// One pickable object inside a static cell: its bounding sphere and the contiguous triangle run it
    /// occupies in <see cref="WorldPickTable.Indices"/>. Static cell indices are first appended per
    /// object, before batching, so the run covers exactly the object's triangles.
    /// </summary>
    public readonly record struct WorldPickObject(
        Guid ObjectId,
        Vector3 Center,
        float Radius,
        int IndexStart,
        int IndexCount);

    /// <summary>
    /// Per-cell pick acceleration data, or null when the cell has no object geometry. Indices are in
    /// pre-batch (object) order; draw batches merge several objects, but this array keeps each object's
    /// triangles contiguous so a pick walks only the candidate objects' triangles.
    /// </summary>
    public sealed class WorldPickTable
    {
        public WorldPickTable(WorldPickObject[] objects, uint[] indices, bool hasUntrackedTriangles)
        {
            Objects = objects;
            Indices = indices;
            HasUntrackedTriangles = hasUntrackedTriangles;
            IndexCount = indices.Length;
        }

        public WorldPickObject[] Objects { get; }

        public uint[] Indices { get; }

        /// <summary>Indices in use in <see cref="Indices"/>, which can be a longer pooled array.</summary>
        public int IndexCount { get; init; }

        /// <summary>
        /// True when the cell also holds indices that belong to no recorded object (for example terrain),
        /// so a picker that includes terrain must fall back to scanning the cell's batches.
        /// </summary>
        public bool HasUntrackedTriangles { get; }
    }

    /// <summary>
    /// One object referenced by a packed cell's per-vertex pick tags, with the cell-local material slot
    /// its first face occupies. A vertex tag's low 24 bits index this table (+1, 0 = no object) and its
    /// high 8 bits hold the face's slot relative to <see cref="FirstMaterialSlot"/>.
    /// </summary>
    public readonly record struct WorldPickVertexObject(Guid Id, int FirstMaterialSlot);

    /// <summary>
    /// One drawable static cell with its own vertex storage, already-batched local indices and batch runs.
    /// Static builder cells keep their vertices GPU-packed (<see cref="PackedVertices"/>, 44 bytes each)
    /// plus a per-vertex <see cref="PickTags"/> entry and the small <see cref="PickVertexObjects"/> table,
    /// so the 112-byte <see cref="WorldVertex"/> array is not retained after the build and the upload
    /// copies the packed bytes directly. Hand-built/legacy cells may still carry <see cref="Vertices"/>.
    /// <see cref="Reused"/> marks a cell whose geometry was replayed from the cell cache, so its GPU
    /// buffers can be kept.
    /// </summary>
    public sealed record WorldStaticCellLayout(
        int CellIndex,
        int CellX,
        int CellY,
        WorldVertex[] Vertices,
        uint[] LocalIndices,
        IReadOnlyList<WorldDrawBatch> LocalBatches,
        Vector3 Center,
        float BoundsRadius,
        bool Reused)
    {
        private readonly int? _vertexCount;
        private readonly int? _indexCount;

        /// <summary>Indices in use in <see cref="LocalIndices"/>, which can be a longer pooled array.</summary>
        public int IndexCount
        {
            get => _indexCount ?? LocalIndices.Length;
            init => _indexCount = value;
        }

        /// <summary>Texture-alpha revision the cell's materials were resolved against; -1 when unknown (reused).</summary>
        public long TextureAlphaRevision { get; init; } = -1;

        /// <summary>Serial of <see cref="PackedVertices"/>' content (see WorldStaticCellGeometry.VertexContentSerial).</summary>
        public long VertexContentSerial { get; init; }

        /// <summary>Content serial the packed vertices were diffed against; 0 when the cell has no base.</summary>
        public long VertexBaseSerial { get; init; }

        /// <summary>
        /// (first vertex, vertex count) pairs that differ from <see cref="VertexBaseSerial"/>'s content; empty when
        /// nothing differs, null when the whole buffer must be written.
        /// </summary>
        public int[]? DirtyVertexRanges { get; init; }

        /// <summary>Per-object bounds and pre-batch index runs for fast picking; null on older meshes.</summary>
        public WorldPickTable? PickTable { get; init; }

        /// <summary>Face materials the cell's vertices index through <see cref="WorldVertex.MaterialSlot"/>.</summary>
        public IReadOnlyList<WorldSurfaceMaterial>? Materials { get; init; }

        /// <summary>GPU-format vertices (WorldVertexPacker.Stride bytes each) for static-builder cells.</summary>
        public byte[]? PackedVertices { get; init; }

        /// <summary>Per-vertex pick tag: 0 = untracked (terrain/water), else (objectIndex+1) &lt;&lt; 8 | faceSlot.</summary>
        public uint[]? PickTags { get; init; }

        /// <summary>The object table <see cref="PickTags"/> indexes.</summary>
        public IReadOnlyList<WorldPickVertexObject>? PickVertexObjects { get; init; }

        public int BatchCount => LocalBatches.Count;

        /// <summary>
        /// Vertices in the cell, whether stored packed or as full vertices. Set for packed cells: a pooled
        /// <see cref="PackedVertices"/> or <see cref="PickTags"/> can be longer than the cell needs.
        /// </summary>
        public int VertexCount
        {
            get => _vertexCount ?? (PackedVertices is { Length: > 0 } packed ? packed.Length / WorldVertexPacker.Stride : Vertices.Length);
            init => _vertexCount = value;
        }

        /// <summary>True when the cell contains geometry for the object (cache-reuse tests use this).</summary>
        public bool ContainsObject(Guid objectId)
        {
            if (PickVertexObjects is { } objects)
            {
                foreach (var entry in objects)
                {
                    if (entry.Id == objectId)
                    {
                        return true;
                    }
                }

                return false;
            }

            foreach (var vertex in Vertices)
            {
                if (vertex.ObjectId == objectId)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Reads the fields picking needs (position, UV0, UV1, object id, cell-local material slot) from
        /// either the packed cell storage or a legacy vertex array.
        /// </summary>
        public bool TryReadPickVertex(
            uint vertexIndex,
            out Vector3 position,
            out Vector2 textureCoordinate,
            out Vector2 textureCoordinate1,
            out Guid objectId,
            out int materialSlot,
            out int faceIndex)
        {
            if (PackedVertices is { Length: > 0 } packed && PickTags is { } tags)
            {
                if (vertexIndex >= (uint)VertexCount)
                {
                    position = Vector3.Zero;
                    textureCoordinate = Vector2.Zero;
                    textureCoordinate1 = Vector2.Zero;
                    objectId = Guid.Empty;
                    materialSlot = -1;
                    faceIndex = -1;
                    return false;
                }

                position = WorldVertexPacker.ReadPosition(packed, (int)vertexIndex);
                textureCoordinate = WorldVertexPacker.ReadTextureCoordinate(packed, (int)vertexIndex);
                textureCoordinate1 = WorldVertexPacker.ReadTextureCoordinate1(packed, (int)vertexIndex);
                var tag = tags[vertexIndex];
                var objectIndex = (int)(tag >> 8) - 1;
                if (tag == 0 || PickVertexObjects is not { } objects || objectIndex < 0 || objectIndex >= objects.Count)
                {
                    objectId = Guid.Empty;
                    materialSlot = -1;
                    faceIndex = -1;
                    return true;
                }

                var entry = objects[objectIndex];
                objectId = entry.Id;
                // The tag's low byte is the texture entry relative to this object's first slot.
                faceIndex = (int)(tag & 0xFF);
                materialSlot = entry.FirstMaterialSlot + faceIndex;
                return true;
            }

            if (vertexIndex >= (uint)Vertices.Length)
            {
                position = Vector3.Zero;
                textureCoordinate = Vector2.Zero;
                textureCoordinate1 = Vector2.Zero;
                objectId = Guid.Empty;
                materialSlot = -1;
                faceIndex = -1;
                return false;
            }

            ref readonly var vertex = ref Vertices[vertexIndex];
            position = vertex.Position;
            textureCoordinate = vertex.TextureCoordinate;
            textureCoordinate1 = vertex.TextureCoordinate1;
            objectId = vertex.ObjectId;
            materialSlot = vertex.MaterialSlot;
            faceIndex = ResolveLegacyFaceIndex(objectId, vertex.MaterialSlot);
            return true;
        }

        private int ResolveLegacyFaceIndex(Guid objectId, int materialSlot)
        {
            if (PickVertexObjects is not { } objects)
            {
                return materialSlot;
            }

            foreach (var entry in objects)
            {
                if (entry.Id == objectId)
                {
                    return materialSlot - entry.FirstMaterialSlot;
                }
            }

            return materialSlot;
        }
    }

    /// <summary>A Second Life region-space position and rotation without scale.</summary>
    public readonly record struct WorldRigidPose(Vector3 Position, Quaternion Rotation);

    public static class SecondLifeCoordinates
    {
        /// <summary>The fixed axis swap as a matrix; production code uses the swizzles below, tests use it as reference.</summary>
        internal static readonly Matrix4x4 ToRenderMatrix = new(
            1, 0, 0, 0,
            0, 0, -1, 0,
            0, 1, 0, 0,
            0, 0, 0, 1);

        // ToRenderMatrix is a rotation, so its inverse is its transpose.
        internal static readonly Matrix4x4 ToSecondLifeMatrix = Matrix4x4.Transpose(ToRenderMatrix);

        // ToRenderMatrix is the fixed axis swap (x, y, z) -> (x, z, -y); these avoid a full 4x4
        // transform per vertex/particle in the hot build loops.
        public static Vector3 ToRenderPosition(Vector3 position)
        {
            return new Vector3(position.X, position.Z, -position.Y);
        }

        /// <summary>The inverse of <see cref="ToRenderPosition"/>: a render-space point back to Second Life region space.</summary>
        public static Vector3 ToSecondLifePosition(Vector3 position)
        {
            return new Vector3(position.X, -position.Z, position.Y);
        }

        /// <summary>
        /// Converts a Second Life space transform into the equivalent render-space transform, for replaying
        /// geometry that was baked in the render frame (render = SL * C, so the render transform is C⁻¹ * T * C).
        /// </summary>
        public static Matrix4x4 ToRenderSpaceTransform(Matrix4x4 secondLifeTransform)
        {
            // C maps render axis 0 <- SL 0, 1 <- SL 2, 2 <- -SL 1 (row 3/column 3 unchanged), so
            // C⁻¹ * T * C is the signed permutation R[i,j] = s_i * s_j * T[σ(i), σ(j)] with σ = (0, 2, 1, 3)
            // and s = (+, +, -, +): element moves instead of two full 4x4 multiplies.
            ref readonly var t = ref secondLifeTransform;
            return new Matrix4x4(
                t.M11, t.M13, -t.M12, t.M14,
                t.M31, t.M33, -t.M32, t.M34,
                -t.M21, -t.M23, t.M22, -t.M24,
                t.M41, t.M43, -t.M42, t.M44);
        }

        /// <summary>
        /// The render-space matrix that carries geometry baked at <paramref name="from"/> rigidly to <paramref name="to"/>:
        /// back to Second Life space, out of the old root, into the new root, and back to render space.
        /// </summary>
        public static Matrix4x4 CreateRenderSpaceRigidDelta(WorldRigidPose from, WorldRigidPose to)
        {
            // inverse(from) * to for rigid poses, composed directly: rotation conj(qFrom) then qTo, and the
            // translation that maps from.Position onto to.Position. No general 4x4 inversion is needed.
            var fromRotation = Quaternion.Normalize(from.Rotation);
            var toRotation = Quaternion.Normalize(to.Rotation);
            var rotation = Quaternion.Concatenate(Quaternion.Conjugate(fromRotation), toRotation);
            var delta = Matrix4x4.CreateFromQuaternion(rotation);
            delta.Translation = to.Position - Vector3.Transform(from.Position, rotation);
            return ToRenderSpaceTransform(delta);
        }

        public static Vector3 ToRenderDirection(Vector3 direction)
        {
            return new Vector3(direction.X, direction.Z, -direction.Y);
        }

        /// <summary>The inverse of <see cref="ToRenderDirection"/>: a render-space direction back to Second Life space.</summary>
        public static Vector3 ToSecondLifeDirection(Vector3 direction)
        {
            return new Vector3(direction.X, -direction.Z, direction.Y);
        }

        [ThreadStatic]
        private static HashSet<uint>? t_resolveVisited;

        public static Matrix4x4 ResolveObjectTransform(WorldSceneObject worldObject, IReadOnlyDictionary<uint, WorldSceneObject> byLocalId)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            ArgumentNullException.ThrowIfNull(byLocalId);
            if (WorldSnapshotIndex.TryResolveObjectTransform(worldObject, byLocalId, out var cached) == true)
            {
                return cached;
            }

            var visited = t_resolveVisited ??= [];
            visited.Clear();
            try
            {
                var rigidTransform = ResolveRigidTransform(worldObject, byLocalId, visited);
                return Matrix4x4.CreateScale(worldObject.Scale) * rigidTransform;
            }
            finally
            {
                visited.Clear();
            }
        }

        /// <summary>
        /// The model transform of a region (unworn) animesh root: LLControlAvatar::matchVolumeTransform puts the control
        /// avatar's root at the volume's position, rotated by the bind shape's unscaled rotation and then the volume's
        /// (<c>bind_rot*obj_rot</c>, llcontrolavatar.cpp:203-246). Rigged vertices never take the prim's scale. The
        /// position and scale constraint fixups (getNewConstraintFixups) are not applied.
        /// </summary>
        public static Matrix4x4 ResolveAnimeshRootTransform(WorldSceneObject worldObject, IReadOnlyDictionary<uint, WorldSceneObject> byLocalId)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            ArgumentNullException.ThrowIfNull(byLocalId);
            // Every rigged prim of the linkset is skinned by the one control avatar, which follows the root volume
            // (mRootVolp in LLControlAvatar::matchVolumeTransform, llcontrolavatar.cpp:199-240).
            var root = FindLinksetRoot(worldObject, byLocalId);
            var visited = t_resolveVisited ??= [];
            visited.Clear();
            Matrix4x4 rigidTransform;
            try
            {
                rigidTransform = ResolveRigidTransform(root, byLocalId, visited);
            }
            finally
            {
                visited.Clear();
            }

            // LLSkinningUtil::getUnscaledQuaternion: the root's bind shape rotation with its scale normalised away.
            return root.Geometry?.Skin is { } skin
                && Matrix4x4.Decompose(skin.BindShapeMatrix, out _, out var bindRotation, out _) == true
                && float.IsFinite(bindRotation.LengthSquared())
                    ? Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(bindRotation)) * rigidTransform
                    : rigidTransform;
        }

        /// <summary>The linkset root: the topmost ancestor that is not an avatar (a worn root stops below its wearer).</summary>
        public static WorldSceneObject FindLinksetRoot(WorldSceneObject worldObject, IReadOnlyDictionary<uint, WorldSceneObject> byLocalId)
        {
            var current = worldObject;
            for (var depth = 0; depth < 64; depth++)
            {
                if (current.ParentLocalId == 0
                    || byLocalId.TryGetValue(current.ParentLocalId, out var parent) == false
                    || parent.Shape == WorldPrimitiveShape.Avatar)
                {
                    break;
                }

                current = parent;
            }

            return current;
        }

        private static Matrix4x4 ResolveRigidTransform(
            WorldSceneObject worldObject,
            IReadOnlyDictionary<uint, WorldSceneObject> byLocalId,
            HashSet<uint> visited)
        {
            var local = Matrix4x4.CreateFromQuaternion(worldObject.Rotation)
                * Matrix4x4.CreateTranslation(worldObject.Position);
            if (visited.Add(worldObject.LocalId) == false)
            {
                return Matrix4x4.Identity;
            }

            try
            {
                if (worldObject.ParentLocalId == 0 || byLocalId.TryGetValue(worldObject.ParentLocalId, out var parent) == false)
                {
                    return local;
                }

                return local * ResolveRigidTransform(parent, byLocalId, visited);
            }
            finally
            {
                visited.Remove(worldObject.LocalId);
            }
        }
    }

    public static class WorldMeshBuilder
    {
        private const float TerrainCellSize = 1f;
        // The viewer's default RenderTerrainScale is 12 metres per detail-texture repeat.
        private const float TerrainDetailScale = 1f / 12f;
        // Mesh assets keep a finer LOD until the projected size is 10% below its boundary, so a
        // camera hovering at a threshold does not re-request and re-decode meshes every frame.
        private const float MeshLodHysteresis = 0.1f;
        // A moving prim that has not changed transform for this long is baked into a merged world-space
        // batch instead of keeping a per-object model draw call. Scripted regions otherwise latch hundreds
        // of prims into the dynamic path after a single terse update.
        private const double MovingPrimsStayDynamicSeconds = 20;
        private static long s_lastMovingPrimCount;
        private static long s_lastDormantMovingPrimCount;
        [ThreadStatic]
        private static long t_movingPrimCount;
        [ThreadStatic]
        private static long t_dormantMovingPrimCount;

        /// <summary>Moving prims in the last dynamic build.</summary>
        public static long LastMovingPrimCount => Interlocked.Read(ref s_lastMovingPrimCount);

        /// <summary>Of those, how many were transform-quiet and baked into world-space batches.</summary>
        public static long LastDormantMovingPrimCount => Interlocked.Read(ref s_lastDormantMovingPrimCount);

        /// <summary>
        /// The viewer's RenderVolumeLODFactor (LLVOVolume::sLODFactor; official default 1.0 in
        /// app_settings/settings.xml, graphics presets use 1.125-2.0). Volume builds receive the
        /// factor with their build context and publish it here, so callers that select a mesh LOD
        /// outside a build (asset requests) use the same value. A plain float read: no allocation.
        /// </summary>
        public static float RenderVolumeLodFactor
        {
            get => Volatile.Read(ref s_renderVolumeLodFactor);
            set => Volatile.Write(ref s_renderVolumeLodFactor, SanitizeVolumeLodFactor(value));
        }

        private static float s_renderVolumeLodFactor = 1f;

        private static float SanitizeVolumeLodFactor(float factor)
        {
            return float.IsFinite(factor) ? Math.Clamp(factor, 0.25f, 4f) : 1f;
        }

        /// <summary>
        /// <c>LLVolume::mLODScaleBias</c> (LLVolume::generate): cylinders (line path, circle profile)
        /// ignore Z, circle paths use 0.6 on every axis, everything else (including meshes) 0.5.
        /// </summary>
        public static Vector3 VolumeLodScaleBias(WorldSceneObject worldObject)
        {
            const byte SculptTypeMask = 0x07;
            const byte SculptTypeMesh = 0x05;
            if (worldObject.GeometryAssetId != Guid.Empty
                && (worldObject.SculptType & SculptTypeMask) == SculptTypeMesh)
            {
                return new Vector3(0.5f);
            }

            // Byte compares match the official ones: the profile byte keeps its hole-type bits.
            // Default parameters stand for the fixture shape, as in the volume builder.
            var pathCurve = worldObject.Parameters.PathCurve;
            var profileCurve = worldObject.Parameters.ProfileCurve;
            if (worldObject.Parameters == s_defaultPrimitiveParameters)
            {
                if (worldObject.Shape == WorldPrimitiveShape.Cylinder)
                {
                    profileCurve = 0x00;
                }
                else if (worldObject.Shape == WorldPrimitiveShape.Sphere)
                {
                    pathCurve = 0x20;
                    profileCurve = 0x05;
                }
            }

            // LL_PCODE_PATH_LINE + LL_PCODE_PROFILE_CIRCLE: cylinders don't care about the Z axis.
            if (pathCurve == 0x10 && profileCurve == 0x00)
            {
                return new Vector3(0.6f, 0.6f, 0f);
            }

            return pathCurve == 0x20 ? new Vector3(0.6f) : new Vector3(0.5f);
        }

        private static readonly WorldPrimitiveParameters s_defaultPrimitiveParameters = new();

        /// <summary>The calcLOD radius: <c>|mLODScaleBias * scale|</c>.</summary>
        public static float VolumeLodRadius(WorldSceneObject worldObject)
        {
            return (VolumeLodScaleBias(worldObject) * worldObject.Scale).Length();
        }

        /// <summary>
        /// The adjusted tangent of <c>LLVOVolume::calcLOD</c> + <c>computeLODDetail</c> (dynamic LOD),
        /// shared by prims, sculpts and meshes: the camera distance is scaled by
        /// <c>sDistanceFactor = 1 - 0.1 * factor</c>, ramped as <c>d * d / (2 * factor)</c> inside
        /// <c>2 * factor</c>, multiplied by PI/3, and <c>tan = round(factor * round(radius, 0.01) /
        /// round(distance, 0.01), 0.01)</c>. Infinite when the camera sits on the object.
        /// </summary>
        public static float VolumeLodTangent(float distance, float radius, float volumeLodFactor)
        {
            if (float.IsFinite(distance) == false || float.IsFinite(radius) == false || radius <= 0f)
            {
                return float.PositiveInfinity;
            }

            var factor = SanitizeVolumeLodFactor(volumeLodFactor);
            distance = MathF.Max(distance, 0f) * (1f - (factor * 0.1f));
            var rampDistance = factor * 2f;
            if (distance < rampDistance)
            {
                // Boost LOD when you're REALLY close.
                distance = distance * distance / rampDistance;
            }

            distance *= MathF.PI / 3f;
            var roundedDistance = RoundToHundredths(distance);
            if (roundedDistance <= 0f)
            {
                return float.PositiveInfinity;
            }

            return RoundToHundredths(factor * RoundToHundredths(radius) / roundedDistance);
        }

        /// <summary><c>LLVolumeLODGroup::getDetailFromTan</c>: thresholds {0.03, 0.06, 0.24}.</summary>
        public static int VolumeLodFromTangent(float tangent)
        {
            return tangent <= 0.03f ? 0 : tangent <= 0.06f ? 1 : tangent <= 0.24f ? 2 : 3;
        }

        /// <summary>The official calcLOD detail (0-3) for a camera distance and a calcLOD radius.</summary>
        public static int ComputeVolumeLod(float distance, float radius, float volumeLodFactor)
        {
            return VolumeLodFromTangent(VolumeLodTangent(distance, radius, volumeLodFactor));
        }

        // ll_round(value, 0.01f): floor(value / 0.01 + 0.5) * 0.01.
        private static float RoundToHundredths(float value)
        {
            return MathF.Floor((value * 100f) + 0.5f) * 0.01f;
        }

        private static float VolumeLodThreshold(int lod)
        {
            return lod switch
            {
                0 => 0.03f,
                1 => 0.06f,
                _ => 0.24f,
            };
        }

        /// <summary>
        /// Mesh asset LOD from the official calcLOD maths. <paramref name="worldObject"/>'s
        /// <see cref="WorldSceneObject.Position"/> must be its world (region) position; callers pass a
        /// copy with the resolved position. Uses <see cref="RenderVolumeLodFactor"/>.
        /// </summary>
        public static int SelectMeshLod(WorldSceneObject worldObject, Vector3 cameraPosition)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            return SelectMeshLod(worldObject, cameraPosition, worldObject.Position, RenderVolumeLodFactor);
        }

        /// <summary>
        /// Mesh asset LOD for an object whose world position is <paramref name="lodPosition"/>. A mesh gets a finer
        /// LOD at the official distance and keeps it until the adjusted tangent is 10% below the boundary, so a camera
        /// hovering at a threshold does not re-request and re-decode meshes every frame (the official
        /// viewer swaps immediately, but its LODs are already resident).
        /// </summary>
        public static int SelectMeshLod(WorldSceneObject worldObject, Vector3 cameraPosition, Vector3 lodPosition, float volumeLodFactor)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            var tangent = VolumeLodTangent(
                Vector3.Distance(cameraPosition, lodPosition),
                VolumeLodRadius(worldObject),
                volumeLodFactor);
            var standard = VolumeLodFromTangent(tangent);
            if (worldObject.GeometryAssetId == Guid.Empty
                || worldObject.GeometryLod is < 0 or > 3
                || worldObject.GeometryLod == standard
                || float.IsFinite(tangent) == false)
            {
                return standard;
            }

            var current = worldObject.GeometryLod;
            if (standard > current)
            {
                // Rising: at the official distance. The band is on the way down only; when it was here too, a mesh at the
                // lowest level that came near in one step (a camera jump) and landed in the band of the highest one
                // stayed at the lowest: fences without their lattice and trees without a trunk, until it was left again.
                return standard;
            }

            // Falling: the tangent must drop 10% below the current LOD's lower threshold.
            return tangent <= VolumeLodThreshold(current - 1) * (1f - MeshLodHysteresis)
                ? standard
                : current;
        }

        /// <summary>
        /// Picks the sculpt map grid density from the official volume LOD. Regions can contain thousands of
        /// small sculpted prims; regenerating a full grid for every one of them dominates the static
        /// scene build, while the distant ones cover only a few pixels.
        /// </summary>
        public static float SelectSculptDetail(WorldSceneObject worldObject, Vector3 cameraPosition)
        {
            return SelectSculptDetail(worldObject, cameraPosition, RenderVolumeLodFactor);
        }

        /// <summary>Sculpt detail for a root object (its <see cref="WorldSceneObject.Position"/> is its world position).</summary>
        public static float SelectSculptDetail(WorldSceneObject worldObject, Vector3 cameraPosition, float volumeLodFactor)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            return SelectSculptDetail(worldObject, cameraPosition, worldObject.Position, volumeLodFactor);
        }

        /// <summary>Sculpt detail measured from <paramref name="lodPosition"/>, the object's world (or wearer's) position.</summary>
        public static float SelectSculptDetail(WorldSceneObject worldObject, Vector3 cameraPosition, Vector3 lodPosition, float volumeLodFactor)
        {
            return SculptDetailForLod(SelectVolumeLod(worldObject, cameraPosition, lodPosition, volumeLodFactor));
        }

        internal static float SculptDetailForLod(int lod)
        {
            return lod switch
            {
                3 => 4f,
                2 => 3f,
                1 => 2f,
                _ => 1f,
            };
        }

        /// <summary>
        /// Volume tessellation detail, using the viewer's scales 1, 1.5, 2.5 and 4
        /// (LLVolumeLODGroup::mDetailScales). Detail 4 keeps the authored ring; distant prims use the
        /// viewer's 6-sided profile. The static cell cache's camera tolerance (4 m or 15%) keeps a prim
        /// from flipping detail back and forth while the camera moves within one build distance.
        /// </summary>
        public static float SelectPrimDetail(WorldSceneObject worldObject, Vector3 cameraPosition)
        {
            return SelectPrimDetail(worldObject, cameraPosition, RenderVolumeLodFactor);
        }

        /// <summary>Prim detail for a root object (its <see cref="WorldSceneObject.Position"/> is its world position).</summary>
        public static float SelectPrimDetail(WorldSceneObject worldObject, Vector3 cameraPosition, float volumeLodFactor)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            return SelectPrimDetail(worldObject, cameraPosition, worldObject.Position, volumeLodFactor);
        }

        /// <summary>Prim detail measured from <paramref name="lodPosition"/>, the object's world (or wearer's) position.</summary>
        public static float SelectPrimDetail(WorldSceneObject worldObject, Vector3 cameraPosition, Vector3 lodPosition, float volumeLodFactor)
        {
            return PrimDetailForLod(SelectVolumeLod(worldObject, cameraPosition, lodPosition, volumeLodFactor));
        }

        internal static float PrimDetailForLod(int lod)
        {
            return lod switch
            {
                3 => 4f,
                2 => 2.5f,
                1 => 1.5f,
                _ => 1f,
            };
        }

        /// <summary>Volume LOD of a root object (its <see cref="WorldSceneObject.Position"/> is its world position).</summary>
        public static int SelectVolumeLod(WorldSceneObject worldObject, Vector3 cameraPosition, float volumeLodFactor)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            return SelectVolumeLod(worldObject, cameraPosition, worldObject.Position, volumeLodFactor);
        }

        /// <summary>
        /// <c>LLVOVolume::calcLOD</c> for a prim or sculpt: the distance is measured from the camera to
        /// <paramref name="lodPosition"/> — the drawable's world position, or the wearer's position for
        /// worn volumes (LLDrawable::updateDistance) — never the parent-relative
        /// <see cref="WorldSceneObject.Position"/> of a linked child.
        /// </summary>
        public static int SelectVolumeLod(WorldSceneObject worldObject, Vector3 cameraPosition, Vector3 lodPosition, float volumeLodFactor)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            return ComputeVolumeLod(
                Vector3.Distance(cameraPosition, lodPosition),
                VolumeLodRadius(worldObject),
                volumeLodFactor);
        }

        /// <summary>
        /// Tree LOD by apparent angle and projected size, matching the official
        /// <c>LLVOTree::idleUpdate</c> (llvotree.cpp:345-405). The tree's angular radius picks the first
        /// of `sLODAngles` {30°, 20°, 15°, ~0°}; the projected billboard size (billboard_scale ×
        /// billboard_ratio × diameter, 64 px, π/3 distance) then clamps it to the volume detail implied
        /// by `getDetailFromTan`. LOD 0 is the 10-slice branch cylinder, 3 the 3-slice one; leaves keep
        /// full detail at every LOD because the official `calcNumVerts` always passes stop_level 0.
        /// </summary>
        /// <summary>
        /// Rough height of a tree in metres: the species' billboard height in model units at the generator's
        /// scale (<c>getScale().magVec() * 0.05</c>, as <c>WorldFoliageMeshBuilder.AddTree</c> applies it).
        /// </summary>
        private static float TreeHeight(WorldSceneObject worldObject)
        {
            var species = WorldFoliageSpecies.GetTree(worldObject.Variant);
            return species.BillboardScale * 0.05f * worldObject.Scale.Length();
        }

        public static int SelectTreeLod(WorldSceneObject worldObject, Vector3 cameraPosition)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            // LLVOTree::updateLOD with RenderTreeLODFactor and RenderVolumeLODFactor.
            var distance = Vector3.Distance(cameraPosition, worldObject.Position);
            var trunkLod = WorldFoliageMeshBuilder.SelectTreeLod(
                worldObject.Scale,
                worldObject.Variant,
                distance,
                WorldFoliageMeshBuilder.RenderTreeLodFactor,
                RenderVolumeLodFactor);
            // Lite mode adds a leaf thinning level above the trunk bits (0 outside it: the official value).
            return WorldFoliageMeshBuilder.PackTreeLod(
                trunkLod,
                WorldFoliageMeshBuilder.LiteLeafThinning < 0
                    ? 0
                    : WorldFoliageMeshBuilder.SelectLeafThinning(
                        TreeHeight(worldObject),
                        distance,
                        WorldFoliageMeshBuilder.CountLeafSets(WorldFoliageSpecies.GetTree(worldObject.Variant))));
        }

        /// <summary>
        /// Grass blade count by projected size, matching <c>LLVOGrass::updateLOD</c>
        /// (llvograss.cpp:339-392): the ideal count is
        /// <c>clamp(trunc(scale.x * scale.y / distance * 5), 1, 32)</c>, and the shipped object keeps a
        /// power-of-two count. Starting from the constructor's 32 blades the official halving loop
        /// settles on the highest power of two at most the ideal up to 16, and stays at 32 above 16
        /// (the grow rule needs double the current count).
        /// </summary>
        public static int SelectGrassBladeCount(WorldSceneObject worldObject, Vector3 cameraPosition, Vector3 worldPosition)
        {
            ArgumentNullException.ThrowIfNull(worldObject);
            var distance = Vector3.Distance(cameraPosition, worldPosition);
            if (float.IsFinite(distance) == false || distance <= 1e-4f)
            {
                return 32;
            }

            var projected = MathF.Abs(worldObject.Scale.X * worldObject.Scale.Y) / distance;
            var ideal = Math.Clamp((int)(projected * 5f), 1, 32);
            if (ideal >= 17)
            {
                return 32;
            }

            var blades = 1;
            while (blades * 2 <= ideal)
            {
                blades *= 2;
            }

            return blades;
        }

        /// <summary>
        /// Identifies static prims whose geometry and world transform are exactly interchangeable.
        /// Regions occasionally contain thousands of coincident copies of one prim (object spam);
        /// drawing each copy multiplies the vertex count and fill cost without adding any detail.
        /// </summary>
        private sealed class DuplicatePrimKey : IEquatable<DuplicatePrimKey>
        {
            public Guid GeometryAssetId { get; init; }
            public WorldObjectMesh? Geometry { get; init; }
            public byte SculptType { get; init; }
            public Vector3 Position { get; init; }
            public Quaternion Rotation { get; init; }
            public Vector3 Scale { get; init; }
            public WorldPrimitiveParameters Parameters { get; init; } = new();
            public WorldPrimitiveShape Shape { get; init; }
            public byte Variant { get; init; }
            public Vector4 Color { get; init; }
            public WorldFlexibleParameters? Flexible { get; init; }
            public IReadOnlyList<WorldSurfaceMaterial> Materials { get; init; } = Array.Empty<WorldSurfaceMaterial>();

            public bool Equals(DuplicatePrimKey? other)
            {
                return other is not null
                    && GeometryAssetId == other.GeometryAssetId
                    && ReferenceEquals(Geometry, other.Geometry)
                    && SculptType == other.SculptType
                    && Position == other.Position
                    && Rotation == other.Rotation
                    && Scale == other.Scale
                    && Parameters == other.Parameters
                    && Shape == other.Shape
                    && Variant == other.Variant
                    && Color == other.Color
                    && Flexible == other.Flexible
                    && Materials.SequenceEqual(other.Materials);
            }

            public override bool Equals(object? obj)
            {
                return Equals(obj as DuplicatePrimKey);
            }

            public override int GetHashCode()
            {
                var hash = new HashCode();
                hash.Add(GeometryAssetId);
                hash.Add(SculptType);
                hash.Add(Position);
                hash.Add(Rotation);
                hash.Add(Scale);
                hash.Add(Parameters);
                hash.Add(Shape);
                hash.Add(Variant);
                hash.Add(Color);
                hash.Add(Flexible);
                hash.Add(Materials.Count);
                foreach (var material in Materials)
                {
                    hash.Add(material);
                }

                return hash.ToHashCode();
            }
        }

        private static bool CanDeduplicate(WorldSceneObject worldObject)
        {
            return worldObject.ParentLocalId == 0
                && worldObject.Shape != WorldPrimitiveShape.Avatar
                && worldObject.AttachmentPoint == 0
                && worldObject.Particles is null
                && worldObject.Light is null
                && worldObject.LightImage is null
                && worldObject.ReflectionProbe is null;
        }

        private static DuplicatePrimKey? CreateDuplicateKey(WorldSceneObject worldObject)
        {
            if (CanDeduplicate(worldObject) == false)
            {
                return null;
            }

            return new DuplicatePrimKey
            {
                GeometryAssetId = worldObject.GeometryAssetId,
                Geometry = worldObject.Geometry,
                SculptType = worldObject.SculptType,
                Position = worldObject.Position,
                Rotation = worldObject.Rotation,
                Scale = worldObject.Scale,
                Parameters = worldObject.Parameters,
                Shape = worldObject.Shape,
                Variant = worldObject.Variant,
                Color = worldObject.Color,
                Flexible = worldObject.Flexible,
                Materials = worldObject.FaceMaterials,
            };
        }

        /// <summary>
        /// Copy counts of the prims that share an exact position with another prim; every other prim is absent.
        /// A full key hashes every face material, and building one per root prim cost about half of each static
        /// build of a busy region (17k prims, one build a second), nearly always to find no duplicate at all.
        /// Coincident copies have the same position by definition, so positions are compared first and full keys
        /// are built only for the prims that share one.
        /// </summary>
        private sealed class DuplicatePrimCounts(HashSet<Vector3>? positions, Dictionary<DuplicatePrimKey, int>? counts)
        {
            public static readonly DuplicatePrimCounts None = new(null, null);

            /// <summary>Distinct full keys among the prims that share a position.</summary>
            public int Count => counts?.Count ?? 0;

            public bool TryGetValue(
                WorldSceneObject worldObject,
                [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out DuplicatePrimKey? key,
                out int count)
            {
                if (counts is null
                    || CanDeduplicate(worldObject) == false
                    || positions!.Contains(worldObject.Position) == false)
                {
                    key = null;
                    count = 0;
                    return false;
                }

                key = CreateDuplicateKey(worldObject)!;
                return counts.TryGetValue(key, out count);
            }
        }

        // One retained position set (a region's worth of entries), taken by whichever build is counting: static
        // builds of one viewport never overlap, and a second concurrent build simply allocates its own.
        private static HashSet<Vector3>? s_duplicatePositionScratch;

        private static DuplicatePrimCounts CountDuplicatePrimitives(WorldSceneSnapshot scene)
        {
            var seen = Interlocked.Exchange(ref s_duplicatePositionScratch, null) ?? [];
            HashSet<Vector3>? shared = null;
            foreach (var worldObject in scene.Objects)
            {
                if (CanDeduplicate(worldObject) == true && seen.Add(worldObject.Position) == false)
                {
                    (shared ??= []).Add(worldObject.Position);
                }
            }

            seen.Clear();
            Volatile.Write(ref s_duplicatePositionScratch, seen);
            if (shared is null)
            {
                return DuplicatePrimCounts.None;
            }

            var counts = new Dictionary<DuplicatePrimKey, int>();
            foreach (var worldObject in scene.Objects)
            {
                if (CanDeduplicate(worldObject) == false || shared.Contains(worldObject.Position) == false)
                {
                    continue;
                }

                var key = CreateDuplicateKey(worldObject)!;
                counts[key] = counts.TryGetValue(key, out var count) ? count + 1 : 1;
            }

            return new DuplicatePrimCounts(shared, counts);
        }

        /// <summary>
        /// Replaces N coincident alpha-blended copies with one copy whose alpha accumulates the same
        /// coverage: repeated source-over blending of alpha a yields 1 - (1 - a)^N.
        /// </summary>
        private static IReadOnlyList<WorldSurfaceMaterial> CompensateDuplicateAlpha(
            IReadOnlyList<WorldSurfaceMaterial> materials,
            int duplicateCount)
        {
            if (duplicateCount <= 1)
            {
                return materials;
            }

            WorldSurfaceMaterial[]? adjusted = null;
            for (var index = 0; index < materials.Count; index++)
            {
                var material = materials[index];
                if (material.AlphaMode != WorldAlphaMode.Blend)
                {
                    continue;
                }

                adjusted ??= materials.ToArray();
                var alpha = Math.Clamp(material.Color.W, 0f, 1f);
                var stacked = 1f - MathF.Pow(1f - alpha, duplicateCount);
                adjusted[index] = material with
                {
                    Color = new Vector4(material.Color.X, material.Color.Y, material.Color.Z, stacked),
                };
            }

            return adjusted ?? materials;
        }

        private const int PooledVertexListLimit = 2;
        private const int PooledVertexCapacityLimit = 2_500_000;
        private const int PooledIndexListLimit = 2;
        private const int PooledIndexCapacityLimit = 10_000_000;
        private static readonly Lock s_buildPoolGate = new();
        private static readonly Stack<List<WorldVertex>> s_vertexListPool = new();
        private static readonly Stack<List<uint>> s_indexListPool = new();

        /// <summary>For a view that is closed.</summary>
        internal static void DropPooledLists()
        {
            lock (s_buildPoolGate)
            {
                s_vertexListPool.Clear();
                s_indexListPool.Clear();
            }
        }

        private static List<WorldVertex> RentVertexList()
        {
            lock (s_buildPoolGate)
            {
                if (s_vertexListPool.Count > 0)
                {
                    var list = s_vertexListPool.Pop();
                    list.Clear();
                    return list;
                }
            }

            return new List<WorldVertex>(4096);
        }

        private static void ReturnVertexList(List<WorldVertex> list)
        {
            WorldPooledLists.ClearAndTrim(list, 65_536);
            if (list.Capacity > PooledVertexCapacityLimit)
            {
                return;
            }

            lock (s_buildPoolGate)
            {
                if (s_vertexListPool.Count < PooledVertexListLimit)
                {
                    s_vertexListPool.Push(list);
                }
            }
        }

        private static List<uint> RentIndexList()
        {
            lock (s_buildPoolGate)
            {
                if (s_indexListPool.Count > 0)
                {
                    var list = s_indexListPool.Pop();
                    list.Clear();
                    return list;
                }
            }

            return new List<uint>(16384);
        }

        private static void ReturnIndexList(List<uint> list)
        {
            WorldPooledLists.ClearAndTrim(list, 262_144);
            if (list.Capacity > PooledIndexCapacityLimit)
            {
                return;
            }

            lock (s_buildPoolGate)
            {
                if (s_indexListPool.Count < PooledIndexListLimit)
                {
                    s_indexListPool.Push(list);
                }
            }
        }

        private static long s_lastTerrainPhaseMilliseconds;
        private static long s_lastObjectPhaseMilliseconds;
        private static long s_lastBatchPhaseMilliseconds;
        // Allocation split of the last static-cell build: the object partition pass, the per-cell
        // tessellation lists, and the batch/store phase. These separate the 3.7 GB first-build
        // reproduction at 32k objects into actionable parts.
        private static long s_lastCellPartitionAllocBytes;
        private static long s_lastCellTessellationAllocBytes;
        private static long s_lastCellBatchAllocBytes;
        // Wall-time split of the static-cell path: partitioning the scene into cells versus the
        // per-cell reuse/tessellate/batch loop. Alloc bytes alone could not tell whether the 2-3 s
        // Ahern builds were spending their time scanning 17k objects or re-tessellating cells.
        private static long s_lastCellPartitionMilliseconds;
        // Build-ring census of the last static build: objects kept and dropped by the distance test, and objects
        // kept only because their size reaches into the ring.
        private static long s_lastPartitionObjects;
        private static long s_lastPartitionBeyond;
        private static long s_lastPartitionReachOnly;
        private static long s_lastCellLoopMilliseconds;
        private static long s_lastCellsReused;
        private static long s_lastCellsRebuilt;
        private static long s_lastCellsContentReused;
        private static long s_lastContentReuseNoPrevious;
        private static long s_lastContentReuseAlphaMismatch;
        private static long s_lastContentReuseCameraMismatch;
        private static long s_lastContentReuseFragmentMismatch;
        // Cell assembly split of the last static build: from scratch, patched from the previous
        // assembly's arrays (same fragment layout), or sharing its vertex-side arrays (identical
        // fragments, texture-alpha change); plus bytes allocated by assembly and bytes served from the
        // cache's retired-buffer pool instead.
        private static long s_lastAssemblyFullCells;
        private static long s_lastAssemblyPatchedCells;
        private static long s_lastAssemblySharedCells;
        private static long s_lastAssemblyAllocBytes;
        private static long s_lastAssemblyPooledBytes;
        private static long s_lastObjectsReused;
        private static long s_lastObjectsTessellated;
        private static long s_lastCellObjectLoopMilliseconds;
        private static long s_lastCellBatchMilliseconds;
        private static long s_lastCellPackMilliseconds;
        private static long s_lastCellPackAllocBytes;
        private static long s_lastCellPackGcPauseMilliseconds;
        // Fragment cell assembly sub-phases (concatenation copies, material canonicalization,
        // run grouping, batch sort/index copy, pick tables) across the last static build.
        private static long s_lastAssembleCopyTicks;
        private static long s_lastAssembleMaterialTicks;
        private static long s_lastAssembleGroupTicks;
        private static long s_lastAssembleSortTicks;
        private static long s_lastAssemblePickTicks;
        private static long s_lastAssembleMaterialAllocBytes;
        private static long s_lastAssembleMaterialGcPauseTicks;
        private static long s_lastAssembleMaterialCount;
        // Trees built per LOD in the last static build (0 = 10-slice, 3 = 3-slice). A diagnostics
        // counter so the apparent-angle/projected-size selection can be verified offline.
        private static readonly long[] s_lastTreeLodCounts = new long[4];
        // Grass objects tessellated in the last static build and the total blades they emitted, so the
        // LLVOGrass::updateLOD blade reduction can be verified from /status.
        private static long s_lastGrassObjectCount;
        private static long s_lastGrassBladeCount;
        private static long s_lastFlexibleEstimateMilliseconds;
        private static long s_lastFlexibleObjectMilliseconds;
        private static long s_lastFlexibleBatchMilliseconds;
        private static int s_lastFlexiblePrimitiveCount;
        private static long s_lastFlexibleEstimateAllocatedBytes;
        private static long s_lastFlexibleObjectAllocatedBytes;
        private static long s_lastFlexibleBatchAllocatedBytes;

        /// <summary>Cumulative bytes allocated by the last flexible build when each phase ended.</summary>
        internal static (long Estimate, long Objects, long Batches) LastFlexiblePhaseAllocatedBytes => (
            Interlocked.Read(ref s_lastFlexibleEstimateAllocatedBytes),
            Interlocked.Read(ref s_lastFlexibleObjectAllocatedBytes),
            Interlocked.Read(ref s_lastFlexibleBatchAllocatedBytes));
        private static int s_lastWornFlexiblePrimitiveCount;
        private static int s_lastOtherDynamicObjectCount;

        internal static long LastFlexibleEstimateMilliseconds => Interlocked.Read(ref s_lastFlexibleEstimateMilliseconds);
        internal static long LastFlexibleObjectMilliseconds => Interlocked.Read(ref s_lastFlexibleObjectMilliseconds);
        internal static long LastFlexibleBatchMilliseconds => Interlocked.Read(ref s_lastFlexibleBatchMilliseconds);
        internal static int LastFlexiblePrimitiveCount => Volatile.Read(ref s_lastFlexiblePrimitiveCount);
        internal static int LastWornFlexiblePrimitiveCount => Volatile.Read(ref s_lastWornFlexiblePrimitiveCount);
        internal static int LastOtherDynamicObjectCount => Volatile.Read(ref s_lastOtherDynamicObjectCount);

        /// <summary>Per-thread object scratch above this many vertices (21 MB) is dropped after each cell.</summary>
        private const int MaximumRetainedObjectScratchVertices = 262_144;

        [ThreadStatic]
        private static List<WorldVertex>? t_cellObjectVertices;
        [ThreadStatic]
        private static List<uint>? t_cellObjectIndices;
        [ThreadStatic]
        private static List<WorldSurfaceMaterial>? t_cellObjectMaterials;

        private sealed class StaticCellBuildOutcome
        {
            public required StaticCellEntry Entry;
            public WorldStaticCellGeometry? CachedGeometry;
            public required StaticCellAssembly Assembly;
            public required Dictionary<Guid, StaticObjectGeometry> ObjectCache;
            public long ObjectCacheBytes;
            public long TessellationAllocBytes;
            public long BatchAllocBytes;
            public long ObjectLoopTicks;
            public long BatchTicks;
            public long PackTicks;
            public long PackAllocBytes;
            public long PackGcPauseTicks;
            public long ObjectsReused;
            public long ObjectsTessellated;
            public int ContentReuseKind;
            /// <summary>0 = nothing assembled (content reused or empty cell), else StaticAssemblyFull/Patched/Shared.</summary>
            public int AssemblyMode;
            /// <summary>Bytes allocated by AssembleStaticCell for this cell (thread allocation counter).</summary>
            public long AssemblyAllocBytes;
            /// <summary>Bytes of assembly arrays served from the cache's buffer pool instead of allocated.</summary>
            public long AssemblyPooledBytes;
        }

        private sealed class StaticCellBuildContext
        {
            public required WorldSceneSnapshot Scene;
            public required Vector3 CameraPosition;
            public required Vector3 RenderCameraPosition;
            public required float TimeSeconds;
            public required float VolumeLodFactor;
            public required WorldLocalIdIndex ObjectsByLocalId;
            public required DuplicatePrimCounts DuplicateCounts;
            public required List<WorldSceneObject>?[] CellObjects;
            public required bool[] CellUncacheable;
            public required long[] CellSerials;
            public required IReadOnlyDictionary<Guid, StaticObjectGeometry>?[] CellObjectCaches;
            public required StaticCellAssembly?[] PreviousAssemblies;
            /// <summary>Released assembly arrays to rent from (owned by the static cell cache).</summary>
            public StaticCellBufferPool? BufferPool;
            public required IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch>? GrassTerrain;
            public required int[] Cells;
            public required StaticCellBuildOutcome?[] Outcomes;
            public required CancellationToken CancellationToken;
            public Exception? Failure;
        }

        private static readonly object s_cellPoolGate = new();
        private static readonly object s_cellBatchGate = new();
        private static Thread[]? s_cellPoolHelpers;
        private static StaticCellBuildContext? s_cellPoolContext;
        private static int[]? s_cellPoolCells;
        private static long s_cellPoolGeneration;
        private static int s_cellPoolCount;
        private static int s_cellPoolNextIndex;
        private static int s_cellPoolClaimed;
        private static int s_cellPoolCompleted;

        private static void EnsureStaticCellHelpers()
        {
            if (s_cellPoolHelpers is not null)
            {
                return;
            }

            lock (s_cellPoolGate)
            {
                if (s_cellPoolHelpers is not null)
                {
                    return;
                }

                var helperCount = Math.Min(3, Math.Max(0, WorldWorkBudget.Capacity - 1));
                var helpers = new Thread[helperCount];
                for (var index = 0; index < helperCount; index++)
                {
                    var helper = new Thread(StaticCellHelperLoop)
                    {
                        Name = "Static cell worker",
                        IsBackground = true,
                    };
                    helpers[index] = helper;
                    helper.Start();
                }

                s_cellPoolHelpers = helpers;
            }
        }

        private static void StaticCellHelperLoop()
        {
            var lastGeneration = 0L;
            while (true)
            {
                lastGeneration = RunNextStaticCellBatch(lastGeneration);
            }
        }

        // Not part of the loop: a waiting thread would keep what it built last, and with it the whole scene of that time
        // (100 MB in Ahern after the 3D world was closed)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static long RunNextStaticCellBatch(long lastGeneration)
        {
            WaitForStaticCellBatch(lastGeneration);
            StaticCellBuildContext? context;
            long generation;
            lock (s_cellPoolGate)
            {
                generation = s_cellPoolGeneration;
                context = s_cellPoolContext;
            }

            // The caller may have built every cell itself and cleared the context before this
            // helper woke up; that generation is already finished.
            if (context is null)
            {
                return generation;
            }

            LibFopSLop.Avalonia.Services.FrameThreadPolicy.ApplyToWorkerThread();
            try
            {
                RunStaticCellItems(context, generation, isCaller: false);
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("renderer", "Static cell worker failed.", new
                {
                    type = exception.GetType().Name,
                    message = exception.Message,
                    stack = exception.StackTrace,
                });
            }

            return generation;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WaitForStaticCellBatch(long lastGeneration)
        {
            lock (s_cellPoolGate)
            {
                while (s_cellPoolGeneration == lastGeneration)
                {
                    Monitor.Wait(s_cellPoolGate);
                }
            }
        }

        private static void RunStaticCellBatch(StaticCellBuildContext context)
        {
            lock (s_cellBatchGate)
            {
                EnsureStaticCellHelpers();
                long generation;
                lock (s_cellPoolGate)
                {
                    s_cellPoolContext = context;
                    s_cellPoolCells = context.Cells;
                    s_cellPoolCount = context.Cells.Length;
                    s_cellPoolNextIndex = 0;
                    s_cellPoolClaimed = 0;
                    s_cellPoolCompleted = 0;
                    generation = ++s_cellPoolGeneration;
                    Monitor.PulseAll(s_cellPoolGate);
                }

                RunStaticCellItems(context, generation, isCaller: true);

                lock (s_cellPoolGate)
                {
                    while (s_cellPoolCompleted < s_cellPoolClaimed)
                    {
                        Monitor.Wait(s_cellPoolGate);
                    }

                    s_cellPoolContext = null;
                    s_cellPoolCells = null;
                }
            }
        }

        private static void RunStaticCellItems(StaticCellBuildContext context, long generation, bool isCaller)
        {
            while (true)
            {
                if (context.CancellationToken.IsCancellationRequested == true)
                {
                    return;
                }

                // Between two cells: no pool lock is held here.
                WorldWorkBudget.Checkpoint();
                lock (s_cellPoolGate)
                {
                    if (s_cellPoolGeneration != generation
                        || s_cellPoolNextIndex >= s_cellPoolCount
                        || context.CancellationToken.IsCancellationRequested == true)
                    {
                        return;
                    }
                }

                WorldWorkLease lease = default;
                if (isCaller == false)
                {
                    try
                    {
                        // Static cells are on the world-visible critical path; run them ahead of
                        // queued texture/geometry decodes while the parent build holds its lease.
                        lease = WorldWorkBudget.Enter(WorldWorkPriority.High, context.CancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }

                int cell;
                lock (s_cellPoolGate)
                {
                    if (s_cellPoolGeneration != generation
                        || s_cellPoolNextIndex >= s_cellPoolCount
                        || context.CancellationToken.IsCancellationRequested == true)
                    {
                        lease.Dispose();
                        return;
                    }

                    cell = s_cellPoolCells![s_cellPoolNextIndex++];
                    s_cellPoolClaimed++;
                }

                try
                {
                    context.Outcomes[cell] = BuildStaticCellOutcome(context, cell);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception exception)
                {
                    Interlocked.CompareExchange(ref context.Failure, exception, null);
                }
                finally
                {
                    lease.Dispose();
                    lock (s_cellPoolGate)
                    {
                        s_cellPoolCompleted++;
                        if (s_cellPoolCompleted >= s_cellPoolClaimed)
                        {
                            Monitor.PulseAll(s_cellPoolGate);
                        }
                    }
                }
            }
        }

        /// <summary>Wall time spent building terrain and water in the most recent static build.</summary>
        public static long LastTerrainPhaseMilliseconds => Interlocked.Read(ref s_lastTerrainPhaseMilliseconds);

        /// <summary>Wall time spent walking objects (transforms, planar UVs, metadata) in the most recent static build.</summary>
        public static long LastObjectPhaseMilliseconds => Interlocked.Read(ref s_lastObjectPhaseMilliseconds);

        /// <summary>Wall time spent grouping vertices into material batches in the most recent static build.</summary>
        public static long LastBatchPhaseMilliseconds => Interlocked.Read(ref s_lastBatchPhaseMilliseconds);

        public static long LastCellPartitionAllocBytes => Interlocked.Read(ref s_lastCellPartitionAllocBytes);

        public static long LastCellTessellationAllocBytes => Interlocked.Read(ref s_lastCellTessellationAllocBytes);

        public static long LastCellBatchAllocBytes => Interlocked.Read(ref s_lastCellBatchAllocBytes);

        private static long[]? s_lastDynamicCensus;

        /// <summary>
        /// What the last dynamic (flexible-filter) build held, as objects and vertices by the reason each object is
        /// dynamic: a flexible path, a moving prim, an animesh member, or a worn script- or glTF-animated attachment.
        /// </summary>
        public static object? LastDynamicCensus => Volatile.Read(ref s_lastDynamicCensus) is { } counts
            ? new
            {
                flexible = new { objects = counts[0], vertices = counts[4] },
                moving = new { objects = counts[1], vertices = counts[5] },
                animesh = new { objects = counts[2], vertices = counts[6] },
                wornAnimated = new { objects = counts[3], vertices = counts[7] },
            }
            : null;

        /// <summary>Build-ring census of the last static build (see the fields).</summary>
        public static object LastBuildRingCensus => new
        {
            objects = Interlocked.Read(ref s_lastPartitionObjects),
            beyond = Interlocked.Read(ref s_lastPartitionBeyond),
            reachOnly = Interlocked.Read(ref s_lastPartitionReachOnly),
        };

        /// <summary>
        /// One object's term in a cell's membership sum (see <c>cellMembership</c> in the static cell build):
        /// order-independent, and spread over 64 bits so that two different sets of objects do not add up alike.
        /// </summary>
        internal static long StaticCellMembershipTerm(Guid objectId)
        {
            return unchecked((long)(((ulong)(uint)objectId.GetHashCode() + 1UL) * 0x9E3779B97F4A7C15UL));
        }

        /// <summary>Wall time spent partitioning scene objects into 32 m cells in the last static build.</summary>
        public static long LastCellPartitionMilliseconds => Interlocked.Read(ref s_lastCellPartitionMilliseconds);

        /// <summary>Wall time spent in the per-cell reuse/tessellate/batch loop of the last static build.</summary>
        public static long LastCellLoopMilliseconds => Interlocked.Read(ref s_lastCellLoopMilliseconds);

        /// <summary>Cells reused from the static-cell cache in the last build.</summary>
        public static long LastCellsReused => Interlocked.Read(ref s_lastCellsReused);

        /// <summary>Non-empty cells tessellated in the last build.</summary>
        public static long LastCellsRebuilt => Interlocked.Read(ref s_lastCellsRebuilt);

        /// <summary>Rebuilt cells whose fragment sequence was identical to the previous assembly, so assembled buffers were reused.</summary>
        public static long LastCellsContentReused => Interlocked.Read(ref s_lastCellsContentReused);

        public static long LastContentReuseNoPrevious => Interlocked.Read(ref s_lastContentReuseNoPrevious);

        public static long LastContentReuseAlphaMismatch => Interlocked.Read(ref s_lastContentReuseAlphaMismatch);

        public static long LastContentReuseCameraMismatch => Interlocked.Read(ref s_lastContentReuseCameraMismatch);

        public static long LastContentReuseFragmentMismatch => Interlocked.Read(ref s_lastContentReuseFragmentMismatch);

        /// <summary>Cells assembled from scratch in the last build (no previous assembly with a matching layout).</summary>
        public static long LastAssemblyFullCells => Interlocked.Read(ref s_lastAssemblyFullCells);

        /// <summary>Cells patched from the previous assembly in the last build (unchanged fragment ranges block-copied).</summary>
        public static long LastAssemblyPatchedCells => Interlocked.Read(ref s_lastAssemblyPatchedCells);

        /// <summary>Cells that shared the previous assembly's vertex/pick arrays in the last build (identical fragments).</summary>
        public static long LastAssemblySharedCells => Interlocked.Read(ref s_lastAssemblySharedCells);

        /// <summary>Bytes allocated by cell assembly (packed/tag/index arrays and temporaries) in the last build.</summary>
        public static long LastAssemblyAllocBytes => Interlocked.Read(ref s_lastAssemblyAllocBytes);

        /// <summary>Bytes of cell assembly arrays rented from retired buffers instead of allocated in the last build.</summary>
        public static long LastAssemblyPooledBytes => Interlocked.Read(ref s_lastAssemblyPooledBytes);

        /// <summary>Objects whose tessellation was replayed from a cell's per-object cache.</summary>
        public static long LastObjectsReused => Interlocked.Read(ref s_lastObjectsReused);

        /// <summary>Objects tessellated in the last static build.</summary>
        public static long LastObjectsTessellated => Interlocked.Read(ref s_lastObjectsTessellated);

        /// <summary>Wall time in the per-cell object loop (cache replay, tessellation, packing).</summary>
        public static long LastCellObjectLoopMilliseconds => Interlocked.Read(ref s_lastCellObjectLoopMilliseconds);

        /// <summary>Wall time resolving materials and grouping vertices into batches in the last build.</summary>
        public static long LastCellBatchMilliseconds => Interlocked.Read(ref s_lastCellBatchMilliseconds);

        /// <summary>Wall time building pick tables, bounds and packed cell vertices in the last build.</summary>
        public static long LastCellPackMilliseconds => Interlocked.Read(ref s_lastCellPackMilliseconds);

        /// <summary>Bytes the pack step allocated in the last static build (summed over workers).</summary>
        public static long LastCellPackAllocBytes => Interlocked.Read(ref s_lastCellPackAllocBytes);

        /// <summary>GC pause time overlapping pack steps in the last static build (summed over workers).</summary>
        public static long LastCellPackGcPauseMilliseconds => Interlocked.Read(ref s_lastCellPackGcPauseMilliseconds);

        public static long LastAssembleCopyMilliseconds => Interlocked.Read(ref s_lastAssembleCopyTicks) * 1000 / Stopwatch.Frequency;

        public static long LastAssembleMaterialMilliseconds => Interlocked.Read(ref s_lastAssembleMaterialTicks) * 1000 / Stopwatch.Frequency;

        public static long LastAssembleGroupMilliseconds => Interlocked.Read(ref s_lastAssembleGroupTicks) * 1000 / Stopwatch.Frequency;

        public static long LastAssembleSortMilliseconds => Interlocked.Read(ref s_lastAssembleSortTicks) * 1000 / Stopwatch.Frequency;

        public static long LastAssemblePickMilliseconds => Interlocked.Read(ref s_lastAssemblePickTicks) * 1000 / Stopwatch.Frequency;

        public static long LastAssembleMaterialAllocBytes => Interlocked.Read(ref s_lastAssembleMaterialAllocBytes);

        public static long LastAssembleMaterialGcPauseMilliseconds => Interlocked.Read(ref s_lastAssembleMaterialGcPauseTicks) / TimeSpan.TicksPerMillisecond;

        public static long LastAssembleMaterialCount => Interlocked.Read(ref s_lastAssembleMaterialCount);

        /// <summary>Trees tessellated at one LOD (0 = 10 slices … 3 = 3 slices) in the last static build.</summary>
        public static long GetLastTreeLodCount(int lod) => Interlocked.Read(ref s_lastTreeLodCounts[Math.Clamp(lod, 0, 3)]);

        /// <summary>Grass objects tessellated in the last static build.</summary>
        public static long LastGrassObjectCount => Interlocked.Read(ref s_lastGrassObjectCount);

        /// <summary>Grass blades emitted by the objects tessellated in the last static build.</summary>
        public static long LastGrassBladeCount => Interlocked.Read(ref s_lastGrassBladeCount);

        private static readonly Lock s_largestStaticObjectGate = new();
        private static (int Vertices, int Indices, Guid Id, uint LocalId, string Kind) s_largestStaticObject;

        /// <summary>
        /// The largest single object static cell tessellation has produced since start (vertices, indices, id,
        /// geometry kind). Diagnostics for per-object scratch growth: one object of ~2 M vertices was seen live.
        /// </summary>
        public static (int Vertices, int Indices, Guid Id, uint LocalId, string Kind) LargestStaticObject
        {
            get
            {
                lock (s_largestStaticObjectGate)
                {
                    return s_largestStaticObject;
                }
            }
        }

        private static readonly Lock s_staticCensusGate = new();
        private static readonly Dictionary<Guid, (string Kind, int Lod, int Triangles, int Form)> s_staticCensus = [];

        /// <summary>
        /// Diagnostics (<c>/cells?census=1</c>): triangles of the static objects tessellated since start, by geometry
        /// kind and level of detail, each object counted once at its latest tessellation. Objects that have left
        /// the scene stay in it, so read it soon after the scene has settled in one place.
        /// </summary>
        public static IReadOnlyList<(string Kind, int Lod, int Objects, long Triangles)> StaticCensus()
        {
            var totals = new Dictionary<(string, int), (int Objects, long Triangles)>();
            lock (s_staticCensusGate)
            {
                foreach (var entry in s_staticCensus.Values)
                {
                    var key = (entry.Kind, entry.Lod);
                    totals.TryGetValue(key, out var total);
                    totals[key] = (total.Objects + 1, total.Triangles + entry.Triangles);
                }
            }

            return totals
                .Select(pair => (pair.Key.Item1, pair.Key.Item2, pair.Value.Objects, pair.Value.Triangles))
                .OrderByDescending(row => row.Triangles)
                .ToArray();
        }

        /// <summary>
        /// Diagnostics (<c>/cells?census=2</c>): the prims of <see cref="StaticCensus"/> by what their shape
        /// parameters make of them (path, profile, hole, and which of twist, hollow, cuts, taper and shear are set),
        /// to see which kind of prim the tessellated triangles belong to.
        /// </summary>
        public static IReadOnlyList<(string Form, int Objects, long Triangles, int Largest)> StaticPrimCensus()
        {
            var totals = new Dictionary<int, (int Objects, long Triangles, int Largest)>();
            lock (s_staticCensusGate)
            {
                foreach (var entry in s_staticCensus.Values)
                {
                    if (entry.Form < 0)
                    {
                        continue;
                    }

                    totals.TryGetValue(entry.Form, out var total);
                    totals[entry.Form] = (total.Objects + 1, total.Triangles + entry.Triangles, Math.Max(total.Largest, entry.Triangles));
                }
            }

            return totals
                .Select(pair => (DescribePrimForm(pair.Key), pair.Value.Objects, pair.Value.Triangles, pair.Value.Largest))
                .OrderByDescending(row => row.Triangles)
                .ToArray();
        }

        private const int PrimFormTwist = 1 << 16;
        private const int PrimFormHollow = 1 << 17;
        private const int PrimFormProfileCut = 1 << 18;
        private const int PrimFormPathCut = 1 << 19;
        private const int PrimFormTaper = 1 << 20;
        private const int PrimFormShear = 1 << 21;

        /// <summary>Path and profile bytes plus one bit per shape feature; -1 for meshes, sculpts and foliage.</summary>
        private static int PrimForm(WorldSceneObject worldObject)
        {
            if (worldObject.Geometry is not null || worldObject.Shape is WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass)
            {
                return -1;
            }

            var parameters = worldObject.Parameters;
            return parameters.PathCurve
                | (parameters.ProfileCurve << 8)
                | (parameters.PathTwist != parameters.PathTwistBegin ? PrimFormTwist : 0)
                | (parameters.ProfileHollow != 0 ? PrimFormHollow : 0)
                | (parameters.ProfileBegin != 0 || parameters.ProfileEnd != 0 ? PrimFormProfileCut : 0)
                | (parameters.PathBegin != 0 || parameters.PathEnd != 0 ? PrimFormPathCut : 0)
                | (parameters.PathScaleX != 100 || parameters.PathScaleY != 100 || parameters.PathTaperX != 0 || parameters.PathTaperY != 0 ? PrimFormTaper : 0)
                | (parameters.PathShearX != 0 || parameters.PathShearY != 0 ? PrimFormShear : 0);
        }

        private static string DescribePrimForm(int form)
        {
            var path = (form & 0xF0) switch
            {
                0x10 => "line",
                0x20 => "circle",
                0x30 => "circle2",
                0x40 => "test",
                0x80 => "flexible",
                var other => $"path{other:x2}",
            };
            var profileByte = (form >> 8) & 0xFF;
            var profile = (profileByte & 0x0F) switch
            {
                0 => "circle",
                1 => "square",
                2 => "isoTri",
                3 => "equalTri",
                4 => "rightTri",
                5 => "halfCircle",
                var other => $"profile{other}",
            };
            var builder = new System.Text.StringBuilder(48);
            builder.Append(path).Append('/').Append(profile);
            if ((form & PrimFormHollow) != 0)
            {
                builder.Append((profileByte & 0xF0) switch
                {
                    0x10 => " hollow(circle)",
                    0x20 => " hollow(square)",
                    0x30 => " hollow(triangle)",
                    _ => " hollow",
                });
            }

            if ((form & PrimFormTwist) != 0) builder.Append(" twist");
            if ((form & PrimFormProfileCut) != 0) builder.Append(" cut");
            if ((form & PrimFormPathCut) != 0) builder.Append(" pathCut");
            if ((form & PrimFormTaper) != 0) builder.Append(" taper");
            if ((form & PrimFormShear) != 0) builder.Append(" shear");
            return builder.ToString();
        }

        private static string StaticObjectKind(WorldSceneObject worldObject)
        {
            return worldObject.Geometry switch
            {
                { SculptMap: not null } => "sculpt",
                not null => "mesh",
                _ => worldObject.Shape.ToString(),
            };
        }

        private static void NoteStaticObjectSize(int vertices, int indices, WorldSceneObject worldObject)
        {
            lock (s_staticCensusGate)
            {
                if (s_staticCensus.Count > 65536)
                {
                    s_staticCensus.Clear();
                }

                s_staticCensus[worldObject.Id] = (StaticObjectKind(worldObject), worldObject.GeometryLod, indices / 3, PrimForm(worldObject));
            }

            if (vertices <= Volatile.Read(ref s_largestStaticObjectVertices))
            {
                return;
            }

            lock (s_largestStaticObjectGate)
            {
                if (vertices <= s_largestStaticObject.Vertices)
                {
                    return;
                }

                var kind = StaticObjectKind(worldObject);
                s_largestStaticObject = (vertices, indices, worldObject.Id, worldObject.LocalId, kind);
                Volatile.Write(ref s_largestStaticObjectVertices, vertices);
            }
        }

        private static int s_largestStaticObjectVertices;

        public static WorldMesh Build(
            WorldSceneSnapshot scene,
            Vector3 cameraPosition,
            float drawDistance,
            bool includeAvatars = true,
            WorldFlexibleSimulator? flexibleSimulator = null,
            float timeSeconds = 0,
            WorldTerrainGeometryCache? terrainCache = null,
            WorldGeometryFilter geometryFilter = WorldGeometryFilter.All,
            float cullingDistance = 0,
            long publishedStaticRevision = -1,
            WorldStaticCellCache? staticCellCache = null,
            bool reuseStaticCells = true,
            float volumeLodFactor = 1f,
            IReadOnlyDictionary<Guid, Vector4>? jellyAvatars = null,
            IReadOnlySet<Guid>? hiddenAvatars = null,
            IReadOnlyDictionary<Guid, Matrix4x4[]>? animeshPalettes = null,
            Guid excludeWornAvatarId = default,
            IReadOnlySet<Guid>? hiddenObjects = null,
            bool hidePlants = false,
            WorldVertex[]? reuseVertices = null,
            uint[]? reuseIndices = null,
            CancellationToken cancellationToken = default,
            IReadOnlySet<Guid>? wornDynamicAvatars = null,
            bool excludeWornHeadOnly = false)
        {
            ArgumentNullException.ThrowIfNull(scene);
            if (geometryFilter != WorldGeometryFilter.Flexible)
            {
                Array.Clear(s_lastTreeLodCounts);
                Interlocked.Exchange(ref s_lastGrassObjectCount, 0);
                Interlocked.Exchange(ref s_lastGrassBladeCount, 0);
            }

            var vertices = RentVertexList();
            var indices = RentIndexList();
            try
            {
                return BuildCore(
                    scene,
                    cameraPosition,
                    drawDistance,
                    includeAvatars,
                    flexibleSimulator,
                    timeSeconds,
                    terrainCache,
                    geometryFilter,
                    cullingDistance,
                    publishedStaticRevision,
                    staticCellCache,
                    reuseStaticCells,
                    volumeLodFactor,
                    vertices,
                    indices,
                    jellyAvatars,
                    hiddenAvatars,
                    animeshPalettes,
                    excludeWornAvatarId,
                    hiddenObjects,
                    hidePlants,
                    reuseVertices,
                    reuseIndices,
                    cancellationToken,
                    wornDynamicAvatars,
                    excludeWornHeadOnly);
            }
            finally
            {
                ReturnVertexList(vertices);
                ReturnIndexList(indices);
            }
        }

        private static WorldMesh BuildCore(
            WorldSceneSnapshot scene,
            Vector3 cameraPosition,
            float drawDistance,
            bool includeAvatars,
            WorldFlexibleSimulator? flexibleSimulator,
            float timeSeconds,
            WorldTerrainGeometryCache? terrainCache,
            WorldGeometryFilter geometryFilter,
            float cullingDistance,
            long publishedStaticRevision,
            WorldStaticCellCache? staticCellCache,
            bool reuseStaticCells,
            float volumeLodFactor,
            List<WorldVertex> vertices,
            List<uint> indices,
            IReadOnlyDictionary<Guid, Vector4>? jellyAvatars = null,
            IReadOnlySet<Guid>? hiddenAvatars = null,
            IReadOnlyDictionary<Guid, Matrix4x4[]>? animeshPalettes = null,
            Guid excludeWornAvatarId = default,
            IReadOnlySet<Guid>? hiddenObjects = null,
            bool hidePlants = false,
            WorldVertex[]? reuseVertices = null,
            uint[]? reuseIndices = null,
            CancellationToken cancellationToken = default,
            IReadOnlySet<Guid>? wornDynamicAvatars = null,
            bool excludeWornHeadOnly = false)
        {
            var buildStarted = Stopwatch.GetTimestamp();
            if (geometryFilter == WorldGeometryFilter.Flexible)
            {
                WorldVolumeMeshBuilder.ResetFlexibleTiming();
            }

            var slots = new List<MaterialSlot>();
            List<WorldFlexiblePatch>? flexiblePatches = null;
            var looseFlexibleCount = 0;
            var looseFlexiblePatchCount = 0;
            var animatedOutsidePatches = false;
            var hasAnimatedObjects = false;
            var hasDynamicPrims = false;
            var nearestAnimatedDistance = float.PositiveInfinity;
            var nearestLooseFlexibleDistance = float.PositiveInfinity;
            var nearestAvatarAnimatedDistance = float.PositiveInfinity;
            var flexibleFrame = flexibleSimulator is null
                ? null
                : new WorldFlexibleFrame(flexibleSimulator, cameraPosition, scene.Wind, timeSeconds);
            var effectiveCullingDistance = cullingDistance > 0 ? cullingDistance : drawDistance;
            var maximumDistanceSquared = effectiveCullingDistance * effectiveCullingDistance;
            var objectsByLocalId = WorldSnapshotIndex.ObjectsByLocalId(scene);
            // Pre-size the build buffers from the static geometry we are about to tessellate.
            // Repeated List growth for hundreds of thousands of vertices was a large share of the
            // ~230 MB allocated by every region rebuild.
            long estimatedVertices = 0;
            var dynamicOnly = geometryFilter == WorldGeometryFilter.Flexible;
            var estimateStarted = Stopwatch.GetTimestamp();
            var buildAllocationStart = GC.GetAllocatedBytesForCurrentThread();
            var flexiblePrimitiveCount = 0;
            var wornFlexiblePrimitiveCount = 0;
            var otherDynamicObjectCount = 0;
            var useStaticCells = geometryFilter == WorldGeometryFilter.Static
                && staticCellCache is not null
                && scene.StaticCellSerials.Count == WorldScene.StaticCellCount;
            // Only the flat static path tessellates objects into the shared lists. The cell path writes objects
            // to per-cell scratch (the shared lists get terrain and water only), and dynamic builds emit a small,
            // stable amount, so the pooled list's retained capacity already fits. Reserving the whole-scene estimate
            // there allocated a fresh array every build that the return trim then discarded: 168 MB of vertices
            // plus 32 MB of indices per static build at the 2M clamp, and ~29 MB per 5 Hz dynamic build (London
            // City, 725 worn flexible prims counted at 384 vertices each against ~35k emitted).
            var presizeForObjects = dynamicOnly == false && useStaticCells == false;
            // The static cell build needs nothing from this pass, and a dynamic build needs it only for the objects
            // it emits: walking every object's parent chain here (IsWorn) was a second whole-scene pass per build.
            var sizingObjects = presizeForObjects == true || dynamicOnly == true
                ? scene.Objects
                : (IReadOnlyList<WorldSceneObject>)Array.Empty<WorldSceneObject>();
            foreach (var worldObject in sizingObjects)
            {
                if (dynamicOnly == true
                    && WorldVolumeMeshBuilder.IsFlexible(worldObject) == false
                    && worldObject.IsApart == false
                    && worldObject.VolatileAttachment != true
                    && worldObject.Geometry?.GltfAnimation is null
                    && (animeshPalettes is null || animeshPalettes.ContainsKey(worldObject.Id) == false))
                {
                    // Not self-animated by any of the cheap tests below (IsDynamicAttachment needs one of them).
                    continue;
                }

                var worn = WorldAttachmentHierarchy.IsWorn(worldObject, objectsByLocalId);
                if (WorldSnapshotIndex.IsOrphan(worldObject, objectsByLocalId) == true)
                {
                    // A child/attachment whose parent has not streamed has only a parent-relative
                    // transform; hide it until the parent arrives (LLViewerObjectList::orphanize).
                    continue;
                }

                if ((hiddenObjects is { Count: > 0 } && hiddenObjects.Contains(worldObject.Id))
                    || (hidePlants && worldObject.Shape is WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass))
                {
                    // Client-side derender: excluded from the geometry estimate, meshes, picks and
                    // light/particle collection.
                    continue;
                }

                if (worn == true
                    && (dynamicOnly == false
                        || (excludeWornAvatarId != Guid.Empty
                            && WorldAttachmentHierarchy.TryFindAvatarAncestor(worldObject, objectsByLocalId, out var sizingOwner) == true
                            && sizingOwner.Id == excludeWornAvatarId
                            && (excludeWornHeadOnly == false || WorldAttachmentHierarchy.IsHeadAttachment(worldObject, objectsByLocalId)))))
                {
                    continue;
                }

                if (dynamicOnly == true)
                {
                    // The dynamic build emits only self-animated geometry. Counting every region
                    // object here made each 20 Hz rebuild reserve list capacity for the whole static
                    // scene (tens of megabytes at a mesh-heavy region) even though a few hundred
                    // vertices were produced.
                    var emitted = WorldVolumeMeshBuilder.IsFlexible(worldObject)
                        || worldObject.IsApart
                        || (animeshPalettes is not null && animeshPalettes.ContainsKey(worldObject.Id))
                        || (worn == true && WorldAttachmentHierarchy.IsDynamicAttachment(worldObject) == true);
                    if (emitted == false)
                    {
                        continue;
                    }

                    if (WorldVolumeMeshBuilder.IsFlexible(worldObject) == true)
                    {
                        flexiblePrimitiveCount++;
                        if (worn == true)
                        {
                            wornFlexiblePrimitiveCount++;
                        }
                    }
                    else
                    {
                        otherDynamicObjectCount++;
                    }
                }

                if (presizeForObjects == true)
                {
                    estimatedVertices += worldObject.Geometry is { Positions.Length: > 0 } geometry
                        ? geometry.Positions.Length
                        : 384;
                }
            }

            if (dynamicOnly == true)
            {
                Interlocked.Exchange(ref s_lastFlexibleEstimateMilliseconds, (long)Stopwatch.GetElapsedTime(estimateStarted).TotalMilliseconds);
                Interlocked.Exchange(ref s_lastFlexibleEstimateAllocatedBytes, GC.GetAllocatedBytesForCurrentThread() - buildAllocationStart);
                Volatile.Write(ref s_lastFlexiblePrimitiveCount, flexiblePrimitiveCount);
                Volatile.Write(ref s_lastWornFlexiblePrimitiveCount, wornFlexiblePrimitiveCount);
                Volatile.Write(ref s_lastOtherDynamicObjectCount, otherDynamicObjectCount);
            }

            if (presizeForObjects == true)
            {
                var vertexCapacity = (int)Math.Clamp(estimatedVertices, 4096, 2_000_000);
                if (vertices.Capacity < vertexCapacity)
                {
                    vertices.Capacity = vertexCapacity;
                }

                var indexCapacity = Math.Min(vertexCapacity * 4, 8_000_000);
                if (indices.Capacity < indexCapacity)
                {
                    indices.Capacity = indexCapacity;
                }
            }
            var emitters = new List<WorldParticleEmitter>();
            var lights = new List<WorldPointLightCandidate>();
            var spotLights = new List<WorldSpotLightCandidate>();
            var reflectionProbes = new List<WorldReflectionProbeCandidate>();
            var terrainSlot = -1;
            IReadOnlyDictionary<Guid, WorldTextureAsset> terrainTextures = scene.Textures;
            var baseCacheKey = useStaticCells == true
                ? WorldStaticBaseKey.Create(
                    scene.Generation,
                    scene.TerrainRevision,
                    scene.TextureRevision,
                    drawDistance,
                    cameraPosition)
                : default;
            StaticCellEntry? cachedBaseEntry = null;
            var basePickObjects = new List<WorldPickObject>();
            if (geometryFilter != WorldGeometryFilter.Flexible)
            {
                // Slot 0 is always the agent region's terrain material: the viewer's face order (and the
                // per-object material slots used by the prim mesh) counts object faces from after the
                // terrain slot, so an empty default slot must still exist for object-only scenes.
                var terrainAtlases = new List<WorldTextureAsset>();
                terrainSlot = slots.Count;
                slots.Add(CreateTerrainMaterialSlot(scene.TerrainMaterial, scene.Textures, terrainAtlases));
                var terrainSlots = new Dictionary<ulong, int>();
                var extraTerrainMaterials = new List<WorldTerrainMaterial>();
                foreach (var patch in scene.Terrain)
                {
                    if (terrainSlots.ContainsKey(patch.RegionHandle) == true)
                    {
                        continue;
                    }

                    // Each simulator has its own detail textures and height bands (LLDrawPoolTerrain is
                    // per region and resolves regionp->getComposition()); a region without an entry keeps
                    // the agent region's material. Regions whose material equals the default share slot 0.
                    var material = scene.TerrainMaterials.TryGetValue(patch.RegionHandle, out var regionMaterial)
                        ? regionMaterial
                        : scene.TerrainMaterial;
                    var matching = TerrainMaterialsEqual(material, scene.TerrainMaterial)
                        ? terrainSlot
                        : -1;
                    if (matching < 0)
                    {
                        for (var index = 0; index < extraTerrainMaterials.Count; index++)
                        {
                            if (TerrainMaterialsEqual(material, extraTerrainMaterials[index]) == true)
                            {
                                matching = terrainSlot + 1 + index;
                                break;
                            }
                        }
                    }

                    if (matching < 0)
                    {
                        matching = slots.Count;
                        extraTerrainMaterials.Add(material);
                        slots.Add(CreateTerrainMaterialSlot(material, scene.Textures, terrainAtlases));
                    }

                    terrainSlots[patch.RegionHandle] = matching;
                }

                if (terrainAtlases.Count > 0)
                {
                    terrainTextures = new WorldTextureOverlay(scene.Textures, terrainAtlases);
                }

                if (useStaticCells == true
                    && reuseStaticCells == true
                    && staticCellCache!.TryGetBase(baseCacheKey, out var cachedBase) == true)
                {
                    // The terrain/water geometry and batching are unchanged for this key; replay the base
                    // entry and keep its GPU buffer. The PBR overlay above is still current.
                    cachedBaseEntry = new StaticCellEntry(
                        cachedBase.Vertices,
                        new BatchSet(cachedBase.LocalIndices, cachedBase.LocalBatches),
                        true,
                        cachedBase.Center,
                        cachedBase.BoundsRadius,
                        cachedBase.PickTable,
                        cachedBase.Materials);
                }
                else
                {
                    var terrainByCoordinate = WorldSnapshotIndex.TerrainByCoordinate(scene);
                    var terrainComposition = new WorldTerrainCompositionResolver(scene);
                    // Per-patch detail like LLPatchVertexArray's render-level table: near ground keeps 1 m vertices
                    // while far patches coarsen, instead of flattening the ground under the camera whenever the draw
                    // distance is large. Strides are resolved first so each patch can stitch to coarser neighbours.
                    var terrainSteps = new Dictionary<(int X, int Y), int>(scene.Terrain.Count);
                    foreach (var patch in scene.Terrain)
                    {
                        var patchCenter = new Vector3(
                            patch.PatchX * patch.Size + patch.Size / 2f,
                            patch.PatchY * patch.Size + patch.Size / 2f,
                            0);
                        var patchDistanceSquared = HorizontalDistanceSquared(cameraPosition, patchCenter);
                        if (patchDistanceSquared <= maximumDistanceSquared)
                        {
                            terrainSteps[(patch.PatchX, patch.PatchY)] = TerrainDetailStepForDistance(MathF.Sqrt(patchDistanceSquared));
                        }
                    }

                    if (terrainCache is null)
                    {
                        foreach (var patch in scene.Terrain)
                        {
                            if (terrainSteps.TryGetValue((patch.PatchX, patch.PatchY), out var patchStep))
                            {
                                var patchFirstVertex = vertices.Count;
                                var patchFirstIndex = indices.Count;
                                AddTerrain(
                                    vertices,
                                    indices,
                                    patch,
                                    terrainByCoordinate,
                                    patchStep,
                                    terrainSlots[patch.RegionHandle],
                                    terrainComposition.For(patch),
                                    ResolveTerrainEdgeSteps(patch, patchStep, terrainSteps));
                                AddTerrainPickObject(vertices, indices, patchFirstVertex, patchFirstIndex, basePickObjects);
                            }
                        }
                    }
                    else
                    {
                        var requests = new List<WorldTerrainPatchRequest>(terrainSteps.Count);
                        foreach (var patch in scene.Terrain)
                        {
                            if (terrainSteps.TryGetValue((patch.PatchX, patch.PatchY), out var patchStep))
                            {
                                requests.Add(new WorldTerrainPatchRequest(
                                    patch,
                                    terrainByCoordinate,
                                    patchStep,
                                    terrainSlots[patch.RegionHandle],
                                    terrainComposition.For(patch),
                                    ResolveTerrainEdgeSteps(patch, patchStep, terrainSteps)));
                            }
                        }

                        if (requests.Count > 0)
                        {
                            var geometries = terrainCache.ResolveBatch(requests);
                            for (var requestIndex = 0; requestIndex < requests.Count; requestIndex++)
                            {
                                var patchFirstVertex = vertices.Count;
                                var patchFirstIndex = indices.Count;
                                AppendTerrainGeometry(vertices, indices, geometries[requestIndex]);
                                AddTerrainPickObject(vertices, indices, patchFirstVertex, patchFirstIndex, basePickObjects);
                            }
                        }
                    }

                    if (scene.WaterHeight is not null || scene.WaterBodies.Count > 0)
                    {
                        var waterSlot = slots.Count;
                        slots.Add(new MaterialSlot(
                            new WorldSurfaceMaterial
                            {
                                Color = new Vector4(0.16f, 0.34f, 0.44f, 0.66f),
                                AlphaMode = WorldAlphaMode.Blend,
                                DoubleSided = true,
                                Roughness = 0.25f,
                                IsWater = true,
                            },
                            false,
                            Array.Empty<Guid>()));
                        var waterFirstVertex = vertices.Count;
                        var waterFirstIndex = indices.Count;
                        AddWaterBodies(vertices, indices, scene.WaterBodies, scene.WaterHeight, cameraPosition, drawDistance, waterSlot);
                        var waterIndexCount = indices.Count - waterFirstIndex;
                        if (waterIndexCount > 0 && vertices.Count > waterFirstVertex)
                        {
                            var (waterCenter, waterRadius) = ComputeBounds(
                                vertices,
                                waterFirstVertex,
                                vertices.Count - waterFirstVertex);
                            basePickObjects.Add(new WorldPickObject(
                                Guid.Empty,
                                waterCenter,
                                waterRadius,
                                waterFirstIndex,
                                waterIndexCount));
                        }
                    }
                }
            }

            if (geometryFilter != WorldGeometryFilter.Flexible)
            {
                Interlocked.Exchange(ref s_lastTerrainPhaseMilliseconds, (long)Stopwatch.GetElapsedTime(buildStarted).TotalMilliseconds);
            }

            var objectPhaseStarted = Stopwatch.GetTimestamp();
            var motionSampleTimestamp = Stopwatch.GetTimestamp();
            // Coincident-alpha compensation is applied only by the static paths; the dynamic build
            // skips dedup, so a region-wide duplicate scan per 20 Hz rebuild is wasted work.
            DuplicatePrimCounts duplicateCounts;
            HashSet<DuplicatePrimKey>? builtDuplicates;
            if (geometryFilter == WorldGeometryFilter.Flexible)
            {
                duplicateCounts = DuplicatePrimCounts.None;
                builtDuplicates = null;
            }
            else
            {
                duplicateCounts = CountDuplicatePrimitives(scene);
                builtDuplicates = duplicateCounts.Count > 0 ? [] : null;
            }
            StaticCellBatchResult? staticCellBatches = null;
            // World-space alpha sort buckets by object origin, for the non-cell build path below.
            Dictionary<Guid, (int X, int Y, int Z)>? objectBlendBuckets = null;
            if (useStaticCells == true)
            {
                staticCellBatches = BuildStaticCellObjects(
                    scene,
                    cameraPosition,
                    timeSeconds,
                    includeAvatars,
                    maximumDistanceSquared,
                    objectsByLocalId,
                    duplicateCounts,
                    slots,
                    vertices,
                    indices,
                    staticCellCache!,
                    reuseStaticCells,
                    volumeLodFactor,
                    cachedBaseEntry,
                    basePickObjects,
                    emitters,
                    lights,
                    spotLights,
                    reflectionProbes,
                    out hasAnimatedObjects,
                    out hasDynamicPrims,
                    hiddenAvatars,
                    animeshPalettes,
                    hiddenObjects,
                    hidePlants,
                    cancellationToken);

                if (cachedBaseEntry is null)
                {
                    // Freeze the just-built base for the next rebuild with the same key.
                    var baseEntry = staticCellBatches.BaseCell;
                    staticCellCache!.StoreBase(
                        baseCacheKey,
                        new WorldStaticCellGeometry(
                            baseEntry.Vertices,
                            baseEntry.Batches.Indices as uint[] ?? baseEntry.Batches.Indices.ToArray(),
                            baseEntry.Materials ?? Array.Empty<WorldSurfaceMaterial>(),
                            baseEntry.Batches.Batches as WorldDrawBatch[] ?? baseEntry.Batches.Batches.ToArray(),
                            baseEntry.Center,
                            baseEntry.BoundsRadius,
                            SecondLifeCoordinates.ToRenderPosition(cameraPosition),
                            baseEntry.PickTable));
                }
            }
            else
            {
            t_movingPrimCount = 0;
            t_dormantMovingPrimCount = 0;
            // Dynamic builds: objects and vertices by why the object is in this mesh (LastDynamicCensus).
            var censusCounts = geometryFilter == WorldGeometryFilter.Flexible ? new long[8] : null;
            var censusKind = -1;
            var censusMark = 0;
            // Grass blades sample the terrain height (LLVOGrass::plantBlades). The lookup table is
            // built lazily so scenes without grass pay nothing.
            IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch>? grassTerrain = null;
            foreach (var worldObject in scene.Objects)
            {
                WorldWorkBudget.Checkpoint();
                if (censusKind >= 0)
                {
                    censusCounts![censusKind]++;
                    censusCounts[censusKind + 4] += vertices.Count - censusMark;
                    censusKind = -1;
                }

                if (includeAvatars == false && worldObject.Shape == WorldPrimitiveShape.Avatar)
                {
                    continue;
                }

                if (WorldSnapshotIndex.IsOrphan(worldObject, objectsByLocalId) == true)
                {
                    // A child/attachment whose parent has not streamed has only a parent-relative
                    // transform; hide it until the parent arrives (LLViewerObjectList::orphanize).
                    continue;
                }

                if ((hiddenObjects is { Count: > 0 } && hiddenObjects.Contains(worldObject.Id))
                    || (hidePlants && worldObject.Shape is WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass))
                {
                    // Client-side derender: absent from particles, lights and the mesh.
                    continue;
                }

                if (hiddenAvatars is { Count: > 0 }
                    && worldObject.Shape == WorldPrimitiveShape.Avatar
                    && hiddenAvatars.Contains(worldObject.Id))
                {
                    // A blocked resident's root is AOA_INVISIBLE; their worn prims follow via the
                    // attachment-owner check below.
                    continue;
                }

                // Dynamic-build filtering must happen before resolving the world position and the
                // attachment hierarchy: those walk parent chains, and a flexible-only rebuild over a
                // few thousand static prims spent most of its time allocating temporary transforms
                // for objects it immediately discarded.
                var isFlexibleObject = WorldVolumeMeshBuilder.IsFlexible(worldObject);
                var isMovingObject = worldObject.IsApart;
                // Objects with a live ObjectAnimation palette (animesh) are skinned per frame and render
                // from the dynamic mesh like flexible prims.
                var animeshPalette = animeshPalettes is not null
                    && animeshPalettes.TryGetValue(worldObject.Id, out var palette)
                        ? palette
                        : null;
                var isAnimeshObject = animeshPalette is not null;
                // A moving prim only leaves the static mesh once a static build at or after its
                // transition has been published; until then the dynamic mesh keeps drawing the
                // static copy to avoid a duplicated, flickering prim.
                var movingInDynamicBuild = isMovingObject
                    && geometryFilter == WorldGeometryFilter.Flexible
                    && (publishedStaticRevision < 0 || worldObject.MovingSinceRevision <= publishedStaticRevision);
                if (isFlexibleObject == true || isMovingObject == true || isAnimeshObject == true)
                {
                    hasDynamicPrims = true;
                }
                // Worn glTF-animated meshes and script-animated prims (VolatileAttachment) are left out of the
                // avatar overlay and drawn here (WorldAttachmentHierarchy.IsDynamicAttachment); the cheap fields
                // are checked first so the static majority never reaches the hierarchy walk.
                var isDynamicWornCandidate = geometryFilter == WorldGeometryFilter.Flexible
                    && isFlexibleObject == false
                    && (worldObject.VolatileAttachment == true || worldObject.Geometry?.GltfAnimation is not null)
                    && WorldAttachmentHierarchy.IsDynamicAttachment(worldObject) == true;
                if (geometryFilter == WorldGeometryFilter.Flexible
                    && isFlexibleObject == false
                    && movingInDynamicBuild == false
                    && isAnimeshObject == false
                    && isDynamicWornCandidate == false)
                {
                    continue;
                }

                if (isDynamicWornCandidate == true
                    && movingInDynamicBuild == false
                    && isAnimeshObject == false
                    && WorldAttachmentHierarchy.IsWorn(worldObject, objectsByLocalId) == false)
                {
                    // A region glTF-animated mesh stays in the static build.
                    continue;
                }

                if (excludeWornAvatarId != Guid.Empty
                    && WorldAttachmentHierarchy.IsWorn(worldObject, objectsByLocalId) == true
                    && WorldAttachmentHierarchy.TryFindAvatarAncestor(worldObject, objectsByLocalId, out var wornOwner) == true
                    && wornOwner.Id == excludeWornAvatarId
                    && (excludeWornHeadOnly == false || WorldAttachmentHierarchy.IsHeadAttachment(worldObject, objectsByLocalId)))
                {
                    // RLV @showselfhead (excludeWornHeadOnly) hides only what is worn on the head.
                    // First-person mouselook hides the self avatar, including its worn
                    // flexible/glTF-animated attachments (LLAgent::needsRenderAvatar). Other
                    // residents' attachments stay visible.
                    continue;
                }

                var worldPosition = ResolveWorldPosition(worldObject, objectsByLocalId);
                if (IsBeyondDrawDistance(cameraPosition, worldPosition, worldObject.Scale, maximumDistanceSquared) == true
                    && (worldObject.IsRestyled && WorldSkyline.Includes(cameraPosition, worldPosition, worldObject.Scale)) == false)
                {
                    // What a script keeps changing would be part of the skyline in the static mesh, and stays so.
                    continue;
                }

                if (WorldAttachmentHierarchy.IsWorn(worldObject, objectsByLocalId) == true
                    && WorldAttachmentHierarchy.TryFindAvatarAncestor(worldObject, objectsByLocalId, out var attachmentOwner) == true
                    && ((jellyAvatars is { Count: > 0 } && jellyAvatars.ContainsKey(attachmentOwner.Id))
                        || (hiddenAvatars is { Count: > 0 } && hiddenAvatars.Contains(attachmentOwner.Id))
                        || (wornDynamicAvatars is not null && wornDynamicAvatars.Contains(attachmentOwner.Id) == false)))
                {
                    // Jelly-dolled and blocked avatars hide their dynamic (flexible/glTF-animated)
                    // attachments too. Lite mode names the avatars drawn with their own geometry
                    // (wornDynamicAvatars): the others are cards or proxy dolls, which show none of it.
                    continue;
                }
                if (isFlexibleObject == true && geometryFilter != WorldGeometryFilter.Static)
                {
                    // A dynamic-prim build contains no other animated geometry; the static build
                    // leaves flexible geometry out and reports it through HasDynamicPrims. Worn
                    // flexible linksets measure from their avatar root in the attachment branch
                    // below; their raw object position can double-apply the parent transform.
                    hasAnimatedObjects = true;
                    if (WorldAttachmentHierarchy.IsWorn(worldObject, objectsByLocalId) == false)
                    {
                        looseFlexibleCount++;
                        var looseDistance = Vector3.Distance(cameraPosition, worldPosition);
                        nearestAnimatedDistance = MathF.Min(nearestAnimatedDistance, looseDistance);
                        nearestLooseFlexibleDistance = MathF.Min(nearestLooseFlexibleDistance, looseDistance);
                    }
                }

                var faceMaterials = worldObject.FaceMaterials.Count == 0
                    ? [new WorldSurfaceMaterial { Color = worldObject.Color }]
                    : worldObject.FaceMaterials;
                if (geometryFilter != WorldGeometryFilter.Flexible
                    && isFlexibleObject == false
                    && isMovingObject == false
                    && builtDuplicates is not null
                    && duplicateCounts.TryGetValue(worldObject, out var duplicateKey, out var duplicateCount))
                {
                    if (builtDuplicates.Add(duplicateKey) == false)
                    {
                        continue;
                    }

                    faceMaterials = CompensateDuplicateAlpha(faceMaterials, duplicateCount);
                }

                // Moving prims draw from object-local geometry with a per-frame model matrix; their geometry
                // then need not be rebuilt when the simulator sends a terse transform update. Once a prim has
                // been transform-quiet for a while, bake its world transform and let it merge into a
                // world-space batch by material instead of holding one draw call per object forever.
                var dormantMoving = movingInDynamicBuild == true
                    && IsMovingChainActive(worldObject, objectsByLocalId, motionSampleTimestamp) == false;
                if (movingInDynamicBuild == true)
                {
                    t_movingPrimCount++;
                    if (dormantMoving == true)
                    {
                        t_dormantMovingPrimCount++;
                    }
                }

                var modelSpace = movingInDynamicBuild == true
                    && dormantMoving == false
                    && isFlexibleObject == false
                    && worldObject.Geometry is null
                    && worldObject.Shape is not (WorldPrimitiveShape.Avatar or WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass)
                    && faceMaterials.All(material => material.PlanarMapping == false);
                var firstMaterialSlot = slots.Count;
                // LLFace::canRenderAsMask never auto-masks rigged faces (animesh, skinned meshes).
                var allowAutoMask = isAnimeshObject == false
                    && worldObject.Geometry?.Skin is null
                    && worldObject.Shape != WorldPrimitiveShape.Avatar;
                // Dynamic builds materialize only the face materials their vertices actually use
                // (prims carry up to 45 face-material entries but emit a handful of faces), after
                // tessellation remaps the vertex MaterialSlot values onto the compacted range.
                if (geometryFilter != WorldGeometryFilter.Flexible)
                {
                    for (var faceIndex = 0; faceIndex < faceMaterials.Count; faceIndex++)
                    {
                        var material = faceMaterials[faceIndex];
                        slots.Add(new MaterialSlot(material.ResolveTextureAlpha(scene.Textures, allowAutoMask), false, Array.Empty<Guid>())
                        {
                            FaceIndex = faceIndex,
                            AllowAutoMask = allowAutoMask,
                        });
                    }
                }

                var firstVertex = vertices.Count;
                if (censusCounts is not null)
                {
                    censusMark = firstVertex;
                    censusKind = isFlexibleObject ? 0 : isAnimeshObject ? 2 : movingInDynamicBuild ? 1 : 3;
                }

                var transform = SecondLifeCoordinates.ResolveObjectTransform(worldObject, objectsByLocalId);
                // A skinned animesh root is placed like LLControlAvatar's skeleton root, without the prim's scale.
                var animeshTransform = isAnimeshObject ? SecondLifeCoordinates.ResolveAnimeshRootTransform(worldObject, objectsByLocalId) : transform;
                // Alpha sort bucket for this object, fixed by its origin so every face of the prim
                // lands in one batch (see BuildBatchSet's GroupKey).
                var bucketOrigin = Vector3.Transform(Vector3.Zero, transform);
                (objectBlendBuckets ??= [])[worldObject.Id] = (
                    BlendSortBucket(bucketOrigin.X),
                    BlendSortBucket(bucketOrigin.Y),
                    BlendSortBucket(bucketOrigin.Z));
                var geometryTransform = modelSpace
                    ? Matrix4x4.CreateScale(worldObject.Scale)
                    : transform;
                if (worldObject.Particles is { Particle.MaxAge: > 0, BurstPartCount: > 0 } particles)
                {
                    var rotation = Matrix4x4.Decompose(transform, out _, out var decomposedRotation, out _) == true
                        ? decomposedRotation
                        : Quaternion.Identity;
                    var targetPosition = particles.TargetId == Guid.Empty
                        ? null
                        : TryResolveObjectPosition(
                            particles.TargetId,
                            WorldSnapshotIndex.ObjectsById(scene),
                            objectsByLocalId);
                    targetPosition ??= worldPosition;
                    emitters.Add(new WorldParticleEmitter(worldObject.Id, worldPosition, rotation, particles, targetPosition.Value)
                    {
                        RegionHandle = worldObject.RegionHandle,
                        OwnerId = worldObject.OwnerId,
                        IsAttachment = worldObject.AttachmentPoint != 0,
                    });
                }
                if (worldObject.Light is { } light && (isMovingObject == false || geometryFilter != WorldGeometryFilter.Static))
                {
                    var lightDistanceSquared = HorizontalDistanceSquared(cameraPosition, worldPosition);
                    if (worldObject.LightImage is { TextureId: var projectorTexture } lightImage && projectorTexture != Guid.Empty)
                    {
                        // LLLightImageParams::isLightSpotlight: only a light with a projector texture is a
                        // spotlight; without one it stays a point light.
                        spotLights.Add(new WorldSpotLightCandidate(
                            CreateSpotLight(worldPosition, transform, light, lightImage) with
                            {
                                ObjectId = worldObject.Id,
                                IsMoving = isMovingObject,
                                IsAttachment = worldObject.AttachmentPoint != 0,
                            },
                            lightDistanceSquared));
                    }
                    else
                    {
                        lights.Add(new WorldPointLightCandidate(
                            new WorldPointLight(
                                SecondLifeCoordinates.ToRenderPosition(worldPosition),
                                light.Color,
                                light.Radius,
                                light.Cutoff,
                                light.Falloff)
                            {
                                ObjectId = worldObject.Id,
                                IsMoving = isMovingObject,
                                IsAttachment = worldObject.AttachmentPoint != 0,
                            },
                            lightDistanceSquared));
                    }
                }
                if (worldObject.ReflectionProbe is { } probe)
                {
                    var decomposed = Matrix4x4.Decompose(transform, out var probeScale, out var probeRotation, out _);
                    var rotation = decomposed == true ? probeRotation : Quaternion.Identity;
                    var axisX = Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(Vector3.UnitX, rotation)));
                    var axisY = Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(Vector3.UnitY, rotation)));
                    var axisZ = Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(Vector3.UnitZ, rotation)));
                    reflectionProbes.Add(new WorldReflectionProbeCandidate(
                        new WorldReflectionProbe(
                            SecondLifeCoordinates.ToRenderPosition(worldPosition),
                            probe.Ambiance,
                            probe.ClipDistance,
                            probe.Flags,
                            axisX,
                            axisY,
                            axisZ,
                            new Vector3(
                                MathF.Max(MathF.Abs(probeScale.X), 0.05f) * 0.5f,
                                MathF.Max(MathF.Abs(probeScale.Y), 0.05f) * 0.5f,
                                MathF.Max(MathF.Abs(probeScale.Z), 0.05f) * 0.5f)),
                        HorizontalDistanceSquared(cameraPosition, worldPosition)));
                }

                if (WorldAttachmentHierarchy.IsWorn(worldObject, objectsByLocalId))
                {
                    // Flexible and glTF-animated worn linksets animate independently of the avatar
                    // skeleton. Draw them from this dynamic mesh, with vertices in avatar-local space
                    // and the avatar root as the per-frame model transform, instead of rebuilding the
                    // whole bind-pose overlay at their animation cadence. Their lights, probes and
                    // particles were already collected above.
                    if (geometryFilter == WorldGeometryFilter.Flexible
                        && (WorldAttachmentHierarchy.IsDynamicAttachment(worldObject) == true || isAnimeshObject == true)
                        && WorldAttachmentHierarchy.IsHudAttachment(worldObject, objectsByLocalId) == false
                        && WorldAttachmentHierarchy.TryFindAvatarAncestor(worldObject, objectsByLocalId, out var ownerAvatar) == true)
                    {
                        var avatarRoot = WorldAvatarRoot.FromObject(ownerAvatar, objectsByLocalId);
                        var rootMatrix = avatarRoot.ToMatrix();
                        if (Matrix4x4.Invert(rootMatrix, out var inverseRoot) == true)
                        {
                            // A worn animesh child is placed by its linkset root, as the control avatar is.
                            var rigidLocal = WorldAttachmentHierarchy.ResolveAvatarLocalTransform(
                                scene,
                                isAnimeshObject ? SecondLifeCoordinates.FindLinksetRoot(worldObject, objectsByLocalId) : worldObject,
                                objectsByLocalId,
                                rootMatrix);
                            // A worn animesh root follows its attachment point without the prim's scale: the control
                            // avatar's root takes joint_pos + joint_rot*obj_pos and obj_rot*joint_rot
                            // (LLControlAvatar::matchVolumeTransform, llcontrolavatar.cpp:176-197).
                            var attachmentTransform = isAnimeshObject
                                ? rigidLocal * rootMatrix
                                : Matrix4x4.CreateScale(worldObject.Scale) * rigidLocal * rootMatrix;
                            // Bakes-on-Mesh faces show the wearer's bakes here too; animesh keeps the
                            // sentinel (LLViewerObject::getBakedTextureForMagicId).
                            var wornFaceMaterials = isAnimeshObject
                                ? faceMaterials
                                : WorldAvatarOverlayBuilder.ResolveBakedFaceMaterials(faceMaterials, ownerAvatar);
                            if (worldObject.Geometry is { SculptMap: { } wornSculptMap })
                            {
                                WorldVolumeMeshBuilder.AddSculpt(
                                    vertices,
                                    indices,
                                    worldObject,
                                    wornSculptMap,
                                    attachmentTransform,
                                    firstMaterialSlot,
                                    faceMaterials.Count,
                                    SelectSculptDetail(worldObject, cameraPosition, avatarRoot.Position, volumeLodFactor));
                            }
                            else if (worldObject.Geometry is not null)
                            {
                                AddObjectMesh(
                                    vertices,
                                    indices,
                                    worldObject,
                                    attachmentTransform,
                                    firstMaterialSlot,
                                    faceMaterials.Count,
                                    skinPalette: animeshPalette,
                                    gltfAnimationTime: timeSeconds);
                            }
                            else
                            {
                                var wornDetail = SelectPrimDetail(worldObject, cameraPosition, avatarRoot.Position, volumeLodFactor);
                                WorldVolumeMeshBuilder.Add(
                                    vertices,
                                    indices,
                                    worldObject,
                                    attachmentTransform,
                                    firstMaterialSlot,
                                    faceMaterials.Count,
                                    flexibleFrame,
                                    wornDetail);
                                if (isFlexibleObject == true
                                    && flexibleFrame is not null
                                    && vertices.Count > firstVertex
                                    && WorldVolumeMeshBuilder.IsFlexiblePathObject(worldObject))
                                {
                                    (flexiblePatches ??= []).Add(new WorldFlexiblePatch(
                                        worldObject,
                                        attachmentTransform,
                                        wornFaceMaterials,
                                        wornDetail,
                                        firstVertex,
                                        vertices.Count - firstVertex)
                                    {
                                        OwnerAvatarId = ownerAvatar.Id,
                                        AttachmentLocal = Matrix4x4.CreateScale(worldObject.Scale) * rigidLocal,
                                        BuildRoot = rootMatrix,
                                    });
                                }
                            }

                            ApplyPlanarMapping(vertices, firstVertex, worldObject, attachmentTransform, wornFaceMaterials, firstMaterialSlot);
                            for (var vertexIndex = firstVertex; vertexIndex < vertices.Count; vertexIndex++)
                            {
                                var vertex = vertices[vertexIndex];
                                var (localPosition, localNormal) = ToAvatarLocal(vertex.Position, vertex.Normal, inverseRoot);
                                vertices[vertexIndex] = vertex with
                                {
                                    Position = localPosition,
                                    Normal = localNormal,
                                    ObjectId = worldObject.Id,
                                    ModelObjectId = ownerAvatar.Id,
                                };
                            }

                            MaterializeUsedSlots(vertices, firstVertex, slots, firstMaterialSlot, wornFaceMaterials, scene.Textures, allowAutoMask);

                            // Worn volume prims follow the same per-avatar draw path: baking the base
                            // texture transform lets faces of one attachment that differ only by
                            // scale/offset share a batch.
                            BakeLegacyTextureTransform(vertices, slots, firstVertex, firstMaterialSlot, slots.Count - firstMaterialSlot);

                            hasAnimatedObjects = true;
                            animatedOutsidePatches = true;
                            var avatarDistance = Vector3.Distance(cameraPosition, avatarRoot.Position);
                            nearestAnimatedDistance = MathF.Min(nearestAnimatedDistance, avatarDistance);
                            nearestAvatarAnimatedDistance = MathF.Min(nearestAvatarAnimatedDistance, avatarDistance);
                        }
                    }

                    // Worn objects and their child prims are rebuilt into the dynamic prim mesh or the
                    // bind-pose avatar overlay, never the static region mesh.
                    continue;
                }

                if (geometryFilter == WorldGeometryFilter.Static && (isFlexibleObject == true || isMovingObject == true || isAnimeshObject == true))
                {
                    // Flexible, moving and animesh prims render from the dynamic mesh, rebuilt on its
                    // own cadence, so a static rebuild no longer has to include them.
                    continue;
                }

                var bakeLegacyTransform = false;
                if (worldObject.Geometry is { SculptMap: { } sculptMap })
                {
                    WorldVolumeMeshBuilder.AddSculpt(
                        vertices,
                        indices,
                        worldObject,
                        sculptMap,
                        transform,
                        firstMaterialSlot,
                        faceMaterials.Count,
                        SelectSculptDetail(worldObject, cameraPosition, worldPosition, volumeLodFactor));
                    bakeLegacyTransform = true;
                }
                else if (worldObject.Geometry is not null)
                {
                    if (worldObject.Geometry.GltfAnimation is not null)
                    {
                        hasAnimatedObjects = true;
                        animatedOutsidePatches = true;
                        nearestAnimatedDistance = MathF.Min(nearestAnimatedDistance, Vector3.Distance(cameraPosition, worldPosition));
                    }

                    AddObjectMesh(vertices, indices, worldObject, animeshTransform, firstMaterialSlot, faceMaterials.Count, skinPalette: animeshPalette, gltfAnimationTime: timeSeconds);
                }
                else if (worldObject.Shape == WorldPrimitiveShape.Avatar)
                {
                    WorldAvatarMeshBuilder.Add(vertices, indices, worldObject, transform, firstMaterialSlot, faceMaterials.Count);
                }
                else if (worldObject.Shape is WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass)
                {
                    var treeLod = worldObject.Shape == WorldPrimitiveShape.Tree
                        ? SelectTreeLod(worldObject, cameraPosition)
                        : 0;
                    var grassBlades = worldObject.Shape == WorldPrimitiveShape.Grass
                        ? SelectGrassBladeCount(worldObject, cameraPosition, worldPosition)
                        : 0;
                    grassTerrain ??= WorldSnapshotIndex.TerrainByCoordinate(scene);
                    WorldFoliageMeshBuilder.Add(vertices, indices, worldObject, transform, treeLod, grassTerrain, grassBlades);
                    if (worldObject.Shape == WorldPrimitiveShape.Tree)
                    {
                        Interlocked.Increment(ref s_lastTreeLodCounts[treeLod & WorldFoliageMeshBuilder.TreeTrunkLodMask]);
                    }
                    else
                    {
                        Interlocked.Increment(ref s_lastGrassObjectCount);
                        Interlocked.Add(ref s_lastGrassBladeCount, grassBlades);
                    }

                    SetMaterialSlot(vertices, firstVertex, firstMaterialSlot);
                }
                else
                {
                    var primDetail = SelectPrimDetail(worldObject, cameraPosition, worldPosition, volumeLodFactor);
                    WorldVolumeMeshBuilder.Add(
                        vertices,
                        indices,
                        worldObject,
                        geometryTransform,
                        firstMaterialSlot,
                        faceMaterials.Count,
                        flexibleFrame,
                        primDetail);
                    bakeLegacyTransform = true;
                    if (geometryFilter == WorldGeometryFilter.Flexible
                        && isFlexibleObject == true
                        && flexibleFrame is not null
                        && modelSpace == false
                        && vertices.Count > firstVertex
                        && WorldVolumeMeshBuilder.IsFlexiblePathObject(worldObject))
                    {
                        // Contiguous through BuildBatches, the dynamic merge (flexible first) and packing.
                        looseFlexiblePatchCount++;
                        (flexiblePatches ??= []).Add(new WorldFlexiblePatch(
                            worldObject,
                            geometryTransform,
                            faceMaterials,
                            primDetail,
                            firstVertex,
                            vertices.Count - firstVertex));
                    }
                }

                if (modelSpace == false)
                {
                    ApplyPlanarMapping(vertices, firstVertex, worldObject, transform, faceMaterials, firstMaterialSlot);
                }
                SetObjectId(vertices, firstVertex, worldObject.Id);
                if (geometryFilter == WorldGeometryFilter.Flexible)
                {
                    MaterializeUsedSlots(vertices, firstVertex, slots, firstMaterialSlot, faceMaterials, scene.Textures, allowAutoMask);
                }

                if (modelSpace == true)
                {
                    SetModelObjectId(vertices, firstVertex, worldObject.Id);

                    BakeLegacyTextureTransform(
                        vertices,
                        slots,
                        firstVertex,
                        firstMaterialSlot,
                        geometryFilter == WorldGeometryFilter.Flexible
                            ? slots.Count - firstMaterialSlot
                            : faceMaterials.Count);
                }
                else if (bakeLegacyTransform == true && geometryFilter != WorldGeometryFilter.Flexible)
                {
                    // World-space prim/sculpt faces bake their legacy base-texture transform the same
                    // way model-space faces do. The transform is the last per-face value that
                    // prevented static cells from merging faces that share a texture; with it baked,
                    // one cell's 1,021 live draws collapsed to the ~160 distinct texture/state
                    // groups, and blended content (583 of 916 sampled batches) collapses the same
                    // way while the 8 m sort bucket keeps the merged batch locally ordered.
                    // Dynamic builds skip it: their UVs do not animate, but those meshes rebuild on
                    // the animation cadence and every extra vertex pass costs frame time there.
                    BakeLegacyTextureTransform(vertices, slots, firstVertex, firstMaterialSlot, faceMaterials.Count);
                }
            }

            if (censusCounts is not null)
            {
                if (censusKind >= 0)
                {
                    censusCounts[censusKind]++;
                    censusCounts[censusKind + 4] += vertices.Count - censusMark;
                }

                Volatile.Write(ref s_lastDynamicCensus, censusCounts);
            }
            }

            if (geometryFilter == WorldGeometryFilter.Flexible)
            {
                Interlocked.Exchange(ref s_lastMovingPrimCount, t_movingPrimCount);
                Interlocked.Exchange(ref s_lastDormantMovingPrimCount, t_dormantMovingPrimCount);
            }
            if (geometryFilter != WorldGeometryFilter.Flexible)
            {
                Interlocked.Exchange(ref s_lastObjectPhaseMilliseconds, (long)Stopwatch.GetElapsedTime(objectPhaseStarted).TotalMilliseconds);
            }
            else
            {
                Interlocked.Exchange(ref s_lastFlexibleObjectMilliseconds, (long)Stopwatch.GetElapsedTime(objectPhaseStarted).TotalMilliseconds);
                Interlocked.Exchange(ref s_lastFlexibleObjectAllocatedBytes, GC.GetAllocatedBytesForCurrentThread() - buildAllocationStart);
            }

            var batchPhaseStarted = Stopwatch.GetTimestamp();
            if (useStaticCells == false
                && vertices.Count == 0
                && geometryFilter != WorldGeometryFilter.Flexible
                && hasDynamicPrims == false)
            {
                AddCheckerboard(vertices, indices, cameraPosition);
                if (slots.Count == 0)
                {
                    slots.Add(new MaterialSlot(new WorldSurfaceMaterial(), false, Array.Empty<Guid>()));
                }
                else if (terrainSlot >= 0)
                {
                    slots[terrainSlot] = new MaterialSlot(new WorldSurfaceMaterial(), false, Array.Empty<Guid>());
                }
            }

            var mesh = useStaticCells == true
                ? BuildStaticCellMesh(scene, staticCellBatches!, terrainTextures)
                : BuildBatches(
                    vertices,
                    indices,
                    slots,
                    terrainTextures,
                    scene.Generation,
                    cameraPosition,
                    objectBlendBuckets,
                    reuseVertices,
                    reuseIndices);
            if (geometryFilter != WorldGeometryFilter.Flexible)
            {
                Interlocked.Exchange(ref s_lastBatchPhaseMilliseconds, (long)Stopwatch.GetElapsedTime(batchPhaseStarted).TotalMilliseconds);
            }
            else
            {
                Interlocked.Exchange(ref s_lastFlexibleBatchMilliseconds, (long)Stopwatch.GetElapsedTime(batchPhaseStarted).TotalMilliseconds);
                Interlocked.Exchange(ref s_lastFlexibleBatchAllocatedBytes, GC.GetAllocatedBytesForCurrentThread() - buildAllocationStart);
            }
            return mesh with
            {
                FlexiblePatches = flexiblePatches ?? (IReadOnlyList<WorldFlexiblePatch>)[],
                AnimationCoveredByFlexiblePatches = hasAnimatedObjects
                    && animatedOutsidePatches == false
                    && looseFlexibleCount > 0
                    && looseFlexiblePatchCount == looseFlexibleCount,
                ParticleEmitters = emitters,
                // Light candidates (RenderLocalLightCount 256, nearest first); the viewport picks the
                // eight point lights and two projectors per frame by the official priority.
                Lights = lights
                    .OrderBy(candidate => candidate.DistanceSquared)
                    .Take(LocalLightCandidateLimit)
                    .Select(candidate => candidate.Light)
                    .ToArray(),
                HasAnimatedObjects = hasAnimatedObjects,
                NearestAnimatedDistance = nearestAnimatedDistance,
                NearestAvatarAnimatedDistance = nearestAvatarAnimatedDistance,
                NearestLooseFlexibleDistance = nearestLooseFlexibleDistance,
                HasDynamicPrims = hasDynamicPrims,
                ReflectionProbes = reflectionProbes
                    .OrderBy(candidate => candidate.DistanceSquared)
                    .Take(4)
                    .Select(candidate => candidate.Probe)
                    .ToArray(),
                SpotLights = spotLights
                    .OrderBy(candidate => candidate.DistanceSquared)
                    .Take(LocalLightCandidateLimit)
                    .Select(candidate => candidate.Light)
                    .ToArray(),
            };
        }

        /// <summary>
        /// Static build path with per-cell geometry reuse. Objects are partitioned into the 32 m region
        /// cells by their resolved world position. Cells whose scene serial is unchanged replay their
        /// previously tessellated vertices and indices; the rest tessellate into a scratch list first so
        /// the cell-local material slot numbering can be cached alongside the geometry.
        /// </summary>
        private static StaticCellBatchResult BuildStaticCellObjects(
            WorldSceneSnapshot scene,
            Vector3 cameraPosition,
            float timeSeconds,
            bool includeAvatars,
            float maximumDistanceSquared,
            WorldLocalIdIndex objectsByLocalId,
            DuplicatePrimCounts duplicateCounts,
            List<MaterialSlot> slots,
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldStaticCellCache cache,
            bool reuseCells,
            float volumeLodFactor,
            StaticCellEntry? cachedBase,
            List<WorldPickObject> basePickObjects,
            List<WorldParticleEmitter> emitters,
            List<WorldPointLightCandidate> lights,
            List<WorldSpotLightCandidate> spotLights,
            List<WorldReflectionProbeCandidate> reflectionProbes,
            out bool hasAnimatedObjects,
            out bool hasDynamicPrims,
            IReadOnlySet<Guid>? hiddenAvatars = null,
            IReadOnlyDictionary<Guid, Matrix4x4[]>? animeshPalettes = null,
            IReadOnlySet<Guid>? hiddenObjects = null,
            bool hidePlants = false,
            CancellationToken cancellationToken = default)
        {
            var cellBuildStarted = Stopwatch.GetTimestamp();
            hasAnimatedObjects = false;
            hasDynamicPrims = false;
            var renderCameraPosition = SecondLifeCoordinates.ToRenderPosition(cameraPosition);
            // Everything appended before the cell loop (terrain and water) is the base cell. Batch it and
            // keep its own vertex array unless the base cache already supplied it.
            WorldPickTable? basePickTable = cachedBase?.PickTable;
            if (basePickTable is null && basePickObjects.Count > 0)
            {
                var basePickIndices = ToArrayUninitialized(indices);
                var trackedIndices = 0;
                foreach (var pickObject in basePickObjects)
                {
                    trackedIndices += pickObject.IndexCount;
                }

                basePickTable = new WorldPickTable(
                    basePickObjects.ToArray(),
                    basePickIndices,
                    trackedIndices != basePickIndices.Length);
            }

            var baseVertices = cachedBase?.Vertices ?? ToArrayUninitialized(vertices);
            var baseBatches = cachedBase?.Batches ?? BuildBatchSet(vertices, indices, slots, cameraPosition);
            var baseMaterials = cachedBase?.Materials
                ?? slots.Select(slot => slot.Material).ToArray();
            indices.Clear();
            var cellEntries = new StaticCellEntry?[WorldScene.StaticCellCount];
            var cellObjects = new List<WorldSceneObject>?[WorldScene.StaticCellCount];
            var cellUncacheable = new bool[WorldScene.StaticCellCount];
            var cellHasGrass = new bool[WorldScene.StaticCellCount];
            // An animated object's cell membership changes what its cell can contain (an animesh object
            // is excluded from static cells), but ObjectAnimation does not touch the scene's cell
            // serials. Fold the palette set of each cell into the cache serial so only the affected
            // cell is rebuilt when an animation starts or stops.
            var cellPaletteSerials = new long[WorldScene.StaticCellCount];
            var partitionAllocStarted = GC.GetAllocatedBytesForCurrentThread();
            long partitionObjects = 0;
            long partitionBeyond = 0;
            long partitionReachOnly = 0;
            // Which objects of each cell are inside the build ring. A cached cell was replayed whenever the scene
            // had not changed it, although the ring had moved: objects that had come into range since stayed out
            // of it until the camera's distance to the cell changed by a quarter, and a cell the camera had left
            // kept its geometry (and its textures loaded) as long. Folding the membership into the cell's cache
            // serial rebuilds exactly those cells, from the per-object cache.
            var cellMembership = new long[WorldScene.StaticCellCount];
            var skylineCentre = WorldSkyline.BuildCentre(cameraPosition);

            // First pass collects scene metadata (which cached cells still need) and partitions the
            // geometry-buildable objects by cell.
            foreach (var worldObject in scene.Objects)
            {
                WorldWorkBudget.Checkpoint();
                if (includeAvatars == false && worldObject.Shape == WorldPrimitiveShape.Avatar)
                {
                    continue;
                }

                if (WorldSnapshotIndex.IsOrphan(worldObject, objectsByLocalId) == true)
                {
                    // A child/attachment whose parent has not streamed has only a parent-relative
                    // transform; hide it until the parent arrives (LLViewerObjectList::orphanize).
                    continue;
                }

                if ((hiddenObjects is { Count: > 0 } && hiddenObjects.Contains(worldObject.Id))
                    || (hidePlants && worldObject.Shape is WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass))
                {
                    // Client-side derender: the cell partition and cached cells must not contain it.
                    continue;
                }

                if (hiddenAvatars is { Count: > 0 }
                    && worldObject.Shape == WorldPrimitiveShape.Avatar
                    && hiddenAvatars.Contains(worldObject.Id))
                {
                    // A blocked resident's root is AOA_INVISIBLE; their worn prims follow via the
                    // attachment-owner check below.
                    continue;
                }

                var worldPosition = ResolveWorldPosition(worldObject, objectsByLocalId);
                if (IsBeyondDrawDistance(cameraPosition, worldPosition, worldObject.Scale, maximumDistanceSquared) == true
                    && WorldSkyline.Includes(skylineCentre, worldPosition, worldObject.Scale) == false)
                {
                    partitionBeyond++;
                    continue;
                }

                var isFlexibleObject = WorldVolumeMeshBuilder.IsFlexible(worldObject);
                var isMovingObject = worldObject.IsApart;
                var isAnimeshObject = animeshPalettes is not null && animeshPalettes.ContainsKey(worldObject.Id);
                if (isFlexibleObject == true || isMovingObject == true || isAnimeshObject == true)
                {
                    hasDynamicPrims = true;
                }

                // Resolving the full parent-chain transform allocates a visited set and matrices.
                // Most static prims have no particle/light/probe metadata, so defer it until one of
                // those blocks actually needs it.
                Matrix4x4? metadataTransform = null;
                if (worldObject.Particles is { Particle.MaxAge: > 0, BurstPartCount: > 0 } particles)
                {
                    var transform = metadataTransform ??= SecondLifeCoordinates.ResolveObjectTransform(
                        worldObject,
                        objectsByLocalId);
                    var rotation = Matrix4x4.Decompose(transform, out _, out var decomposedRotation, out _) == true
                        ? decomposedRotation
                        : Quaternion.Identity;
                    var targetPosition = particles.TargetId == Guid.Empty
                        ? null
                        : TryResolveObjectPosition(
                            particles.TargetId,
                            WorldSnapshotIndex.ObjectsById(scene),
                            objectsByLocalId);
                    targetPosition ??= worldPosition;
                    emitters.Add(new WorldParticleEmitter(worldObject.Id, worldPosition, rotation, particles, targetPosition.Value)
                    {
                        RegionHandle = worldObject.RegionHandle,
                        OwnerId = worldObject.OwnerId,
                        IsAttachment = worldObject.AttachmentPoint != 0,
                    });
                }
                // Those of the objects drawn apart are read from the scene as they are (WorldScene.CaptureApartLights).
                if (worldObject.Light is { } light && isMovingObject == false)
                {
                    var transform = metadataTransform ??= SecondLifeCoordinates.ResolveObjectTransform(
                        worldObject,
                        objectsByLocalId);
                    var lightDistanceSquared = HorizontalDistanceSquared(cameraPosition, worldPosition);
                    if (worldObject.LightImage is { TextureId: var projectorTexture } lightImage && projectorTexture != Guid.Empty)
                    {
                        // LLLightImageParams::isLightSpotlight: only a light with a projector texture is a
                        // spotlight; without one it stays a point light.
                        spotLights.Add(new WorldSpotLightCandidate(
                            CreateSpotLight(worldPosition, transform, light, lightImage) with
                            {
                                ObjectId = worldObject.Id,
                                IsMoving = isMovingObject,
                                IsAttachment = worldObject.AttachmentPoint != 0,
                            },
                            lightDistanceSquared));
                    }
                    else
                    {
                        lights.Add(new WorldPointLightCandidate(
                            new WorldPointLight(
                                SecondLifeCoordinates.ToRenderPosition(worldPosition),
                                light.Color,
                                light.Radius,
                                light.Cutoff,
                                light.Falloff)
                            {
                                ObjectId = worldObject.Id,
                                IsMoving = isMovingObject,
                                IsAttachment = worldObject.AttachmentPoint != 0,
                            },
                            lightDistanceSquared));
                    }
                }
                if (worldObject.ReflectionProbe is { } probe)
                {
                    var transform = metadataTransform ??= SecondLifeCoordinates.ResolveObjectTransform(
                        worldObject,
                        objectsByLocalId);
                    var decomposed = Matrix4x4.Decompose(transform, out var probeScale, out var probeRotation, out _);
                    var rotation = decomposed == true ? probeRotation : Quaternion.Identity;
                    var axisX = Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(Vector3.UnitX, rotation)));
                    var axisY = Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(Vector3.UnitY, rotation)));
                    var axisZ = Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(Vector3.UnitZ, rotation)));
                    reflectionProbes.Add(new WorldReflectionProbeCandidate(
                        new WorldReflectionProbe(
                            SecondLifeCoordinates.ToRenderPosition(worldPosition),
                            probe.Ambiance,
                            probe.ClipDistance,
                            probe.Flags,
                            axisX,
                            axisY,
                            axisZ,
                            new Vector3(
                                MathF.Max(MathF.Abs(probeScale.X), 0.05f) * 0.5f,
                                MathF.Max(MathF.Abs(probeScale.Y), 0.05f) * 0.5f,
                                MathF.Max(MathF.Abs(probeScale.Z), 0.05f) * 0.5f)),
                        HorizontalDistanceSquared(cameraPosition, worldPosition)));
                }

                if (isFlexibleObject == true || isMovingObject == true || isAnimeshObject == true)
                {
                    if (isAnimeshObject == true
                        && WorldAttachmentHierarchy.IsWorn(worldObject, objectsByLocalId) == false)
                    {
                        // Worn palette objects never enter static cells, so only region animesh
                        // objects alter a cell's static contents.
                        var paletteCell = StaticCellOf(worldPosition);
                        cellPaletteSerials[paletteCell] = HashCode.Combine(cellPaletteSerials[paletteCell], worldObject.Id);
                    }

                    // Animated objects render from the dynamic mesh with their per-frame skin palette.
                    continue;
                }
                if (WorldAttachmentHierarchy.IsWorn(worldObject, objectsByLocalId))
                {
                    continue;
                }

                if (worldObject.Geometry?.GltfAnimation is not null)
                {
                    hasAnimatedObjects = true;
                }

                var cell = StaticCellOf(worldPosition);
                (cellObjects[cell] ??= []).Add(worldObject);
                cellMembership[cell] = unchecked(cellMembership[cell] + StaticCellMembershipTerm(worldObject.Id));
                partitionObjects++;
                if (HorizontalDistanceSquared(cameraPosition, worldPosition) > maximumDistanceSquared)
                {
                    partitionReachOnly++;
                }
                if (worldObject.Shape == WorldPrimitiveShape.Grass)
                {
                    cellHasGrass[cell] = true;
                }
                if (duplicateCounts.Count > 0
                    && duplicateCounts.TryGetValue(worldObject, out _, out var duplicateCount)
                    && duplicateCount > 1)
                {
                    // Duplicate merging picks a representative by traversal order; keep those cells
                    // out of the cache so a representative can never be replayed as a skipped copy.
                    cellUncacheable[cell] = true;
                }
                if (worldObject.Geometry?.GltfAnimation is not null)
                {
                    // Animated mesh assets are re-baked into the static mesh on the animation cadence.
                    cellUncacheable[cell] = true;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            cache.BeginBuild(scene.StaticCellEpoch, scene.Generation);
            Interlocked.Exchange(ref s_lastAssembleCopyTicks, 0);
            Interlocked.Exchange(ref s_lastAssembleMaterialTicks, 0);
            Interlocked.Exchange(ref s_lastAssembleGroupTicks, 0);
            Interlocked.Exchange(ref s_lastAssembleSortTicks, 0);
            Interlocked.Exchange(ref s_lastAssemblePickTicks, 0);
            Interlocked.Exchange(ref s_lastAssembleMaterialAllocBytes, 0);
            Interlocked.Exchange(ref s_lastAssembleMaterialGcPauseTicks, 0);
            Interlocked.Exchange(ref s_lastAssembleMaterialCount, 0);
            Interlocked.Exchange(ref s_lastContentReuseNoPrevious, 0);
            Interlocked.Exchange(ref s_lastContentReuseAlphaMismatch, 0);
            Interlocked.Exchange(ref s_lastContentReuseCameraMismatch, 0);
            Interlocked.Exchange(ref s_lastContentReuseFragmentMismatch, 0);
            Interlocked.Exchange(ref s_lastAssemblyFullCells, 0);
            Interlocked.Exchange(ref s_lastAssemblyPatchedCells, 0);
            Interlocked.Exchange(ref s_lastAssemblySharedCells, 0);
            Interlocked.Exchange(ref s_lastAssemblyAllocBytes, 0);
            Interlocked.Exchange(ref s_lastAssemblyPooledBytes, 0);
            Interlocked.Exchange(
                ref s_lastCellPartitionAllocBytes,
                GC.GetAllocatedBytesForCurrentThread() - partitionAllocStarted);
            Interlocked.Exchange(
                ref s_lastCellPartitionMilliseconds,
                (long)Stopwatch.GetElapsedTime(cellBuildStarted).TotalMilliseconds);
            Interlocked.Exchange(ref s_lastPartitionObjects, partitionObjects);
            Interlocked.Exchange(ref s_lastPartitionBeyond, partitionBeyond);
            Interlocked.Exchange(ref s_lastPartitionReachOnly, partitionReachOnly);
            var cellLoopStarted = Stopwatch.GetTimestamp();
            var cellCount = WorldScene.StaticCellCount;
            var cellSerials = new long[cellCount];
            var cellObjectCaches = new IReadOnlyDictionary<Guid, StaticObjectGeometry>?[cellCount];
            var cellPreviousAssemblies = new StaticCellAssembly?[cellCount];
            var cellBuildCells = new List<int>(cellCount);
            long reusedCells = 0;
            long rebuiltCells = 0;
            long contentReusedCells = 0;
            long tessellationAllocBytes = 0;
            long batchAllocBytes = 0;
            long objectsReused = 0;
            long objectsTessellated = 0;
            long cellObjectLoopTicks = 0;
            long cellBatchTicks = 0;
            long cellPackTicks = 0;
            long cellPackAllocBytes = 0;
            long cellPackGcPauseTicks = 0;
            long contentReuseNoPrevious = 0;
            long contentReuseAlphaMismatch = 0;
            long contentReuseCameraMismatch = 0;
            long contentReuseFragmentMismatch = 0;
            long assemblyFullCells = 0;
            long assemblyPatchedCells = 0;
            long assemblySharedCells = 0;
            long assemblyAllocBytes = 0;
            long assemblyPooledBytes = 0;

            // Replay cache hits and snapshot per-cell cache inputs on the build thread. This keeps
            // all cache reads/writes and LRU bookkeeping deterministic and serial; only pure cell
            // tessellation/assembly runs on the bounded helper set below.
            for (var cell = 0; cell < cellCount; cell++)
            {
                var contentSerial = HashCode.Combine(scene.StaticCellSerials[cell], cellPaletteSerials[cell]);
                var cellSerial = HashCode.Combine(scene.StaticCellSerials[cell], cellPaletteSerials[cell], cellMembership[cell]);
                if (cellHasGrass[cell] == true)
                {
                    // Grass blade bases follow terrain heights, so a terrain update invalidates any cell
                    // containing grass even though no object transform changed.
                    cellSerial = HashCode.Combine(cellSerial, scene.TerrainRevision);
                }

                cellSerials[cell] = cellSerial;
                var cacheable = cellUncacheable[cell] == false;
                if (cacheable == true
                    && reuseCells == true
                    && cache.TryGet(cell, cellSerial, renderCameraPosition, out var cached, contentSerial))
                {
                    reusedCells++;
                    // The cached local indices already carry the cell's batch order. Re-resolve
                    // auto-detected alpha from the current textures without regrouping anything.
                    BatchSet batches;
                    if (cached.LocalBatches.All(batch => batch.Material.AutoDetectAlpha == false) == true)
                    {
                        batches = new BatchSet(cached.LocalIndices, cached.LocalBatches, cached.IndexCount);
                    }
                    else
                    {
                        var resolved = new WorldDrawBatch[cached.LocalBatches.Count];
                        for (var index = 0; index < resolved.Length; index++)
                        {
                            var batch = cached.LocalBatches[index];
                            resolved[index] = batch.Material.AutoDetectAlpha == true
                                ? batch with { Material = batch.Material.ResolveTextureAlpha(scene.Textures, allowAutoMask: true) }
                                : batch;
                        }

                        batches = new BatchSet(cached.LocalIndices, resolved, cached.IndexCount);
                    }

                    cellEntries[cell] = new StaticCellEntry(
                        cached.Vertices,
                        batches,
                        true,
                        cached.Center,
                        cached.BoundsRadius,
                        cached.PickTable,
                        cached.Materials,
                        cached.PackedVertices,
                        cached.PickTags,
                        cached.PickVertexObjects)
                    {
                        VertexCount = cached.VertexCount,
                    };
                    continue;
                }

                cellBuildCells.Add(cell);
                cellObjectCaches[cell] = reuseCells == true ? cache.GetObjectCache(cell) : null;
                cellPreviousAssemblies[cell] = cache.GetAssembly(cell);
            }

            if (cellBuildCells.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (cellBuildCells.Count > 1)
                {
                    // Near cells claim first so the visible part of the region finishes early on the
                    // bounded helper set. Cache publication still merges in cell-index order.
                    cellBuildCells.Sort((left, right) =>
                    {
                        var distance = StaticCellDistanceSquared(left, cameraPosition)
                            .CompareTo(StaticCellDistanceSquared(right, cameraPosition));
                        return distance != 0 ? distance : left.CompareTo(right);
                    });
                }

                var hasStaticGrass = false;
                foreach (var buildCell in cellBuildCells)
                {
                    var cellObjectList = cellObjects[buildCell];
                    if (cellObjectList is null)
                    {
                        continue;
                    }

                    foreach (var candidate in cellObjectList)
                    {
                        if (candidate.Shape == WorldPrimitiveShape.Grass)
                        {
                            hasStaticGrass = true;
                            break;
                        }
                    }

                    if (hasStaticGrass == true)
                    {
                        break;
                    }
                }

                var context = new StaticCellBuildContext
                {
                    Scene = scene,
                    CameraPosition = cameraPosition,
                    RenderCameraPosition = renderCameraPosition,
                    TimeSeconds = timeSeconds,
                    VolumeLodFactor = volumeLodFactor,
                    ObjectsByLocalId = objectsByLocalId,
                    DuplicateCounts = duplicateCounts,
                    CellObjects = cellObjects,
                    CellUncacheable = cellUncacheable,
                    CellSerials = cellSerials,
                    CellObjectCaches = cellObjectCaches,
                    PreviousAssemblies = cellPreviousAssemblies,
                    BufferPool = cache.BufferPool,
                    GrassTerrain = hasStaticGrass == true ? WorldSnapshotIndex.TerrainByCoordinate(scene) : null,
                    Cells = cellBuildCells.ToArray(),
                    Outcomes = new StaticCellBuildOutcome?[cellCount],
                    CancellationToken = cancellationToken,
                };
                RunStaticCellBatch(context);
                cancellationToken.ThrowIfCancellationRequested();
                if (context.Failure is { } failure)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                }

                // Deterministic merge in cell order: cache publication, LRU eviction order and
                // diagnostics counters match the old serial loop.
                for (var cell = 0; cell < cellCount; cell++)
                {
                    if (context.Outcomes[cell] is not { } outcome)
                    {
                        continue;
                    }

                    rebuiltCells++;
                    cellEntries[cell] = outcome.Entry;
                    if (outcome.CachedGeometry is { } cachedGeometry && cellUncacheable[cell] == false)
                    {
                        cache.Store(cell, cellSerials[cell], cachedGeometry);
                    }

                    // Store before StoreAssembly: the retire check skips arrays the cell entry still holds.
                    cache.StoreAssembly(cell, outcome.Assembly);
                    cache.StoreObjectCache(cell, outcome.ObjectCache, outcome.ObjectCacheBytes);
                    cache.NoteAssembly(outcome.AssemblyMode);
                    switch (outcome.AssemblyMode)
                    {
                        case StaticAssemblyFull:
                            assemblyFullCells++;
                            break;
                        case StaticAssemblyPatched:
                            assemblyPatchedCells++;
                            break;
                        case StaticAssemblyShared:
                            assemblySharedCells++;
                            break;
                    }

                    assemblyAllocBytes += outcome.AssemblyAllocBytes;
                    assemblyPooledBytes += outcome.AssemblyPooledBytes;
                    cache.NoteObjectReuse(outcome.ObjectsReused);
                    cache.NoteObjectTessellated(outcome.ObjectsTessellated);
                    objectsReused += outcome.ObjectsReused;
                    objectsTessellated += outcome.ObjectsTessellated;
                    tessellationAllocBytes += outcome.TessellationAllocBytes;
                    batchAllocBytes += outcome.BatchAllocBytes;
                    cellObjectLoopTicks += outcome.ObjectLoopTicks;
                    cellBatchTicks += outcome.BatchTicks;
                    cellPackTicks += outcome.PackTicks;
                    cellPackAllocBytes += outcome.PackAllocBytes;
                    cellPackGcPauseTicks += outcome.PackGcPauseTicks;
                    switch (outcome.ContentReuseKind)
                    {
                        case 0:
                            contentReusedCells++;
                            break;
                        case 1:
                            contentReuseNoPrevious++;
                            break;
                        case 2:
                            contentReuseAlphaMismatch++;
                            break;
                        case 3:
                            contentReuseCameraMismatch++;
                            break;
                        case 4:
                            contentReuseFragmentMismatch++;
                            break;
                    }
                }

                Interlocked.Exchange(ref s_lastContentReuseNoPrevious, contentReuseNoPrevious);
                Interlocked.Exchange(ref s_lastContentReuseAlphaMismatch, contentReuseAlphaMismatch);
                Interlocked.Exchange(ref s_lastContentReuseCameraMismatch, contentReuseCameraMismatch);
                Interlocked.Exchange(ref s_lastContentReuseFragmentMismatch, contentReuseFragmentMismatch);
                Interlocked.Exchange(ref s_lastAssemblyFullCells, assemblyFullCells);
                Interlocked.Exchange(ref s_lastAssemblyPatchedCells, assemblyPatchedCells);
                Interlocked.Exchange(ref s_lastAssemblySharedCells, assemblySharedCells);
                Interlocked.Exchange(ref s_lastAssemblyAllocBytes, assemblyAllocBytes);
                Interlocked.Exchange(ref s_lastAssemblyPooledBytes, assemblyPooledBytes);
            }

            if (cachedBase is null && vertices.Count == 0 && hasDynamicPrims == false)
            {
                // Preserve the old empty-scene fallback quad as the base batch.
                AddCheckerboard(vertices, indices, cameraPosition);
                if (slots.Count > 0)
                {
                    slots[0] = new MaterialSlot(new WorldSurfaceMaterial(), false, Array.Empty<Guid>());
                }

                baseVertices = vertices.ToArray();
                baseBatches = BuildBatchSet(vertices, indices, slots, cameraPosition);
                indices.Clear();
            }

            var baseCell = cachedBase;
            if (baseCell is null)
            {
                var (baseCenter, baseRadius) = ComputeBounds(baseVertices, 0, baseVertices.Length);
                baseCell = new StaticCellEntry(
                    baseVertices,
                    baseBatches,
                    false,
                    baseCenter,
                    baseRadius,
                    basePickTable,
                    baseMaterials);
            }

            Interlocked.Exchange(ref s_lastCellTessellationAllocBytes, tessellationAllocBytes);
            Interlocked.Exchange(ref s_lastCellBatchAllocBytes, batchAllocBytes);
            Interlocked.Exchange(
                ref s_lastCellLoopMilliseconds,
                (long)Stopwatch.GetElapsedTime(cellLoopStarted).TotalMilliseconds);
            Interlocked.Exchange(ref s_lastCellsReused, reusedCells);
            Interlocked.Exchange(ref s_lastCellsRebuilt, rebuiltCells);
            Interlocked.Exchange(ref s_lastCellsContentReused, contentReusedCells);
            Interlocked.Exchange(ref s_lastObjectsReused, objectsReused);
            Interlocked.Exchange(ref s_lastObjectsTessellated, objectsTessellated);
            Interlocked.Exchange(
                ref s_lastCellObjectLoopMilliseconds,
                (long)(cellObjectLoopTicks * 1000.0 / Stopwatch.Frequency));
            Interlocked.Exchange(
                ref s_lastCellBatchMilliseconds,
                (long)(cellBatchTicks * 1000.0 / Stopwatch.Frequency));
            Interlocked.Exchange(
                ref s_lastCellPackMilliseconds,
                (long)(cellPackTicks * 1000.0 / Stopwatch.Frequency));
            Interlocked.Add(ref s_objectLoopTicksTotal, cellObjectLoopTicks);
            Interlocked.Add(ref s_batchTicksTotal, cellBatchTicks);
            Interlocked.Exchange(ref s_lastCellPackAllocBytes, cellPackAllocBytes);
            Interlocked.Exchange(ref s_lastCellPackGcPauseMilliseconds, cellPackGcPauseTicks / TimeSpan.TicksPerMillisecond);
            return new StaticCellBatchResult(baseCell, cellEntries);
        }

        private static long s_objectLoopTicksTotal;
        private static long s_batchTicksTotal;

        /// <summary>Diagnostics: milliseconds the static cell workers have spent since the start, on objects and on putting cells together.</summary>
        public static (long Objects, long Assembly) StaticCellMillisecondsTotal => (
            Interlocked.Read(ref s_objectLoopTicksTotal) * 1000 / Stopwatch.Frequency,
            Interlocked.Read(ref s_batchTicksTotal) * 1000 / Stopwatch.Frequency);

        private static StaticCellBuildOutcome BuildStaticCellOutcome(StaticCellBuildContext context, int cell)
        {
            var scene = context.Scene;
            var cameraPosition = context.CameraPosition;
            var renderCameraPosition = context.RenderCameraPosition;
            var timeSeconds = context.TimeSeconds;
            var volumeLodFactor = context.VolumeLodFactor;
            var objectsByLocalId = context.ObjectsByLocalId;
            var duplicateCounts = context.DuplicateCounts;
            var cellObjects = context.CellObjects;
            var cellUncacheable = context.CellUncacheable;
            var grassTerrain = context.GrassTerrain;
            var cacheable = cellUncacheable[cell] == false;
            var objectVertices = t_cellObjectVertices ??= [];
            var objectIndices = t_cellObjectIndices ??= [];
            var objectMaterials = t_cellObjectMaterials ??= [];
            long tessellationAllocBytes = 0;
            long batchAllocBytes = 0;
            long objectsReused = 0;
            long objectsTessellated = 0;
            long cellObjectLoopTicks = 0;
            long cellBatchTicks = 0;
            long cellPackTicks = 0;
            long cellPackAllocBytes = 0;
            long cellPackGcPauseTicks = 0;
                var objectCache = context.CellObjectCaches[cell];
                var rebuiltObjectCache = new Dictionary<Guid, StaticObjectGeometry>();
                long rebuiltObjectCacheBytes = 0;
                var fragments = new List<(Guid ObjectId, StaticObjectGeometry Geometry)>();
                HashSet<DuplicatePrimKey>? builtDuplicates = cellUncacheable[cell] == true && duplicateCounts.Count > 0 ? [] : null;
                var cellObjectsForCell = cellObjects[cell];
                var tessellationAllocStarted = GC.GetAllocatedBytesForCurrentThread();
                var objectLoopStarted = Stopwatch.GetTimestamp();
                if (cellObjectsForCell is not null)
                {
                    foreach (var worldObject in cellObjectsForCell)
                    {
                        WorldWorkBudget.Checkpoint();
                        var faceMaterials = worldObject.FaceMaterials.Count == 0
                            ? [new WorldSurfaceMaterial { Color = worldObject.Color }]
                            : worldObject.FaceMaterials;
                        var duplicateCount = 0;
                        if (builtDuplicates is not null
                            && duplicateCounts.TryGetValue(worldObject, out var duplicateKey, out duplicateCount))
                        {
                            if (builtDuplicates.Add(duplicateKey) == false)
                            {
                                continue;
                            }

                            faceMaterials = CompensateDuplicateAlpha(faceMaterials, duplicateCount);
                        }

                        var transform = SecondLifeCoordinates.ResolveObjectTransform(worldObject, objectsByLocalId);
                        var bucketOrigin = Vector3.Transform(Vector3.Zero, transform);
                        var bucketX = BlendSortBucket(bucketOrigin.X);
                        var bucketY = BlendSortBucket(bucketOrigin.Y);
                        var bucketZ = BlendSortBucket(bucketOrigin.Z);

                        // Camera-dependent detail is chosen before the cache lookup so a LOD change
                        // invalidates only the objects whose choice actually changed.
                        var detail = 0f;
                        var treeLod = 0;
                        var grassBlades = 0;
                        if (worldObject.Geometry is { SculptMap: not null })
                        {
                            detail = SelectSculptDetail(worldObject, cameraPosition, bucketOrigin, volumeLodFactor);
                        }
                        else if (worldObject.Geometry is null)
                        {
                            if (worldObject.Shape == WorldPrimitiveShape.Tree)
                            {
                                treeLod = SelectTreeLod(worldObject, cameraPosition);
                            }
                            else if (worldObject.Shape == WorldPrimitiveShape.Grass)
                            {
                                grassBlades = SelectGrassBladeCount(worldObject, cameraPosition, bucketOrigin);
                            }
                            else if (worldObject.Shape != WorldPrimitiveShape.Avatar)
                            {
                                detail = SelectPrimDetail(worldObject, cameraPosition, bucketOrigin, volumeLodFactor);
                            }
                        }

                        // Grass blades sample the terrain height, which is folded into the cache key via the
                        // terrain revision; glTF-animated meshes depend on the animation clock and are
                        // still rebuilt every time.
                        var canCacheObject = worldObject.Geometry?.GltfAnimation is null;
                        var cacheKey = new StaticObjectCacheKey(
                            transform,
                            worldObject.GeometryAssetId,
                            worldObject.Geometry?.Indices.Length ?? 0,
                            worldObject.Geometry is null ? 0 : RuntimeHelpers.GetHashCode(worldObject.Geometry),
                            RuntimeHelpers.GetHashCode(worldObject.Parameters),
                            faceMaterials.Count == 0 ? 0 : RuntimeHelpers.GetHashCode(worldObject.FaceMaterials),
                            faceMaterials.Count,
                            duplicateCount,
                            worldObject.AvatarGeometry is null ? 0 : RuntimeHelpers.GetHashCode(worldObject.AvatarGeometry),
                            detail,
                            treeLod,
                            grassBlades,
                            worldObject.Shape,
                            worldObject.Variant,
                            worldObject.GeometryType,
                            worldObject.SculptType,
                            worldObject.Color,
                            worldObject.Shape == WorldPrimitiveShape.Grass ? scene.TerrainRevision : 0,
                            // Lite flat faces change a prim's tessellation at the same detail.
                            WorldVolumeMeshBuilder.LiteFlatFaces ? WorldVolumeMeshBuilder.LiteFlatFaceMaximumSize : 0f);
                        StaticObjectGeometry geometry;
                        if (canCacheObject == true
                            && objectCache is not null
                            && objectCache.TryGetValue(worldObject.Id, out var cachedObject)
                            && cachedObject.Key == cacheKey)
                        {
                            geometry = cachedObject;
                            objectsReused++;
                            if (worldObject.Shape == WorldPrimitiveShape.Tree)
                            {
                                Interlocked.Increment(ref s_lastTreeLodCounts[treeLod & WorldFoliageMeshBuilder.TreeTrunkLodMask]);
                            }

                            if (rebuiltObjectCacheBytes + cachedObject.Bytes <= WorldStaticCellCache.MaximumObjectCacheBytes)
                            {
                                rebuiltObjectCache[worldObject.Id] = cachedObject;
                                rebuiltObjectCacheBytes += cachedObject.Bytes;
                            }
                        }
                        else
                        {
                            objectsTessellated++;
                            WorldStaticCellCache.NoteTessellation(
                                objectCache is not null,
                                objectCache is not null && objectCache.TryGetValue(worldObject.Id, out var replaced) ? replaced.Key : null,
                                cacheKey);
                            objectVertices.Clear();
                            objectIndices.Clear();
                            objectMaterials.Clear();
                            foreach (var material in faceMaterials)
                            {
                                objectMaterials.Add(material);
                            }

                            // Tessellate into object-local scratch (material slots start at 0); planar
                            // mapping, object ids and the legacy UV bake are applied before the fragment
                            // is packed and its material runs recorded.
                            var bakeLegacyTransform = false;
                            if (worldObject.Geometry is { SculptMap: { } sculptMap })
                            {
                                WorldVolumeMeshBuilder.AddSculpt(
                                    objectVertices,
                                    objectIndices,
                                    worldObject,
                                    sculptMap,
                                    transform,
                                    0,
                                    faceMaterials.Count,
                                    detail);
                                bakeLegacyTransform = true;
                            }
                            else if (worldObject.Geometry is not null)
                            {
                                AddObjectMesh(objectVertices, objectIndices, worldObject, transform, 0, faceMaterials.Count, gltfAnimationTime: timeSeconds);
                            }
                            else if (worldObject.Shape == WorldPrimitiveShape.Avatar)
                            {
                                WorldAvatarMeshBuilder.Add(objectVertices, objectIndices, worldObject, transform, 0, faceMaterials.Count);
                            }
                            else if (worldObject.Shape is WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass)
                            {
                                grassTerrain ??= WorldSnapshotIndex.TerrainByCoordinate(scene);
                                WorldFoliageMeshBuilder.Add(objectVertices, objectIndices, worldObject, transform, treeLod, grassTerrain, grassBlades);
                                if (worldObject.Shape == WorldPrimitiveShape.Tree)
                                {
                                    Interlocked.Increment(ref s_lastTreeLodCounts[treeLod & WorldFoliageMeshBuilder.TreeTrunkLodMask]);
                                }
                                else
                                {
                                    Interlocked.Increment(ref s_lastGrassObjectCount);
                                    Interlocked.Add(ref s_lastGrassBladeCount, grassBlades);
                                }

                                SetMaterialSlot(objectVertices, 0, 0);
                            }
                            else
                            {
                                WorldVolumeMeshBuilder.Add(
                                    objectVertices,
                                    objectIndices,
                                    worldObject,
                                    transform,
                                    0,
                                    faceMaterials.Count,
                                    flexibleFrame: null,
                                    detail);
                                bakeLegacyTransform = true;
                            }

                            ApplyPlanarMapping(objectVertices, 0, worldObject, transform, faceMaterials, 0);
                            SetObjectId(objectVertices, 0, worldObject.Id);
                            if (bakeLegacyTransform == true)
                            {
                                BakeLegacyTextureTransform(objectVertices, objectMaterials, 0, 0, faceMaterials.Count);
                            }

                            if (StaticTintBakeEnabled == true)
                            {
                                BakeStaticTint(objectVertices, objectMaterials);
                            }

                            var packStarted = Stopwatch.GetTimestamp();
                            var packAllocStart = GC.GetAllocatedBytesForCurrentThread();
                            var packPauseStart = GC.GetTotalPauseDuration();
                            geometry = CreateStaticObjectGeometry(
                                objectVertices,
                                objectIndices,
                                objectMaterials,
                                cacheKey,
                                treeLod,
                                grassBlades,
                                bucketX,
                                bucketY,
                                bucketZ);
                            cellPackTicks += Stopwatch.GetTimestamp() - packStarted;
                            cellPackAllocBytes += GC.GetAllocatedBytesForCurrentThread() - packAllocStart;
                            // Process-wide: a pause that stops several workers mid-pack is counted by each of them.
                            cellPackGcPauseTicks += (GC.GetTotalPauseDuration() - packPauseStart).Ticks;
                            NoteStaticObjectSize(objectVertices.Count, objectIndices.Count, worldObject);
                            if (canCacheObject == true
                                && rebuiltObjectCacheBytes + geometry.Bytes <= WorldStaticCellCache.MaximumObjectCacheBytes)
                            {
                                rebuiltObjectCache[worldObject.Id] = geometry;
                                rebuiltObjectCacheBytes += geometry.Bytes;
                            }
                        }

                        fragments.Add((worldObject.Id, geometry));
                    }
                }

                cellObjectLoopTicks += Stopwatch.GetTimestamp() - objectLoopStarted;
                // The per-thread object scratch grows to the largest single object this worker tessellated
                // and was never shrunk: a London City heap walk found one 2 M-vertex list (168 MB) plus its
                // 32 MB index list pinned on a worker. Drop oversized scratch once the cell is done.
                if (objectVertices.Capacity > MaximumRetainedObjectScratchVertices)
                {
                    t_cellObjectVertices = null;
                }

                if (objectIndices.Capacity > MaximumRetainedObjectScratchVertices * 3)
                {
                    t_cellObjectIndices = null;
                }

                tessellationAllocBytes += GC.GetAllocatedBytesForCurrentThread() - tessellationAllocStarted;
                var batchAllocStarted = GC.GetAllocatedBytesForCurrentThread();
                // A scene revision can invalidate a cell serial without changing any object's fragment
                // (redundant updates, transforms that did not affect this cell, texture churn). If the
                // fragment sequence is reference-identical and texture/camera inputs match, the
                // assembled arrays and GPU cell are unchanged, so reuse them and mark the cell reused.
                var previousAssembly = context.PreviousAssemblies[cell];
                var contentReuseKind = 0;
                if (previousAssembly is null)
                {
                    contentReuseKind = 1;
                }
                else if (previousAssembly.TextureAlphaRevision != scene.TextureAlphaRevision)
                {
                    contentReuseKind = 2;
                }
                // Kind 3 (blend cell assembled for a different camera) is no longer a reason to rebuild:
                // the camera only orders batches inside the cell's index buffer, and transparent batches are
                // re-sorted back-to-front against the live eye every frame (DrawSceneBatches), so the stored
                // order never reaches the screen. Distance LOD is covered by the fragment identity check.
                // The old exact-match test reassembled and re-uploaded every blend cell on any rebuild while
                // the camera moved (zoom/orbit hitches of 40–90 ms on Ahern).
                else if (previousAssembly.Matches(fragments) == false)
                {
                    contentReuseKind = 4;
                }

                var canReuseContent = contentReuseKind == 0;

                if (canReuseContent == true)
                {
                    var assembly = previousAssembly!;
                    var previousGeometry = assembly.Geometry;
                    var previousBatches = previousGeometry.LocalBatches;
                    var resolvedBatches = new WorldDrawBatch[previousBatches.Count];
                    var resolvedChanged = false;
                    for (var batchIndex = 0; batchIndex < previousBatches.Count; batchIndex++)
                    {
                        var batch = previousBatches[batchIndex];
                        var material = batch.Material.AutoDetectAlpha == true
                            ? batch.Material.ResolveTextureAlpha(scene.Textures, allowAutoMask: true)
                            : batch.Material;
                        if (ReferenceEquals(material, batch.Material) == false)
                        {
                            resolvedChanged = true;
                            resolvedBatches[batchIndex] = batch with { Material = material };
                        }
                        else
                        {
                            resolvedBatches[batchIndex] = batch;
                        }
                    }

                    var reusedBatches = resolvedChanged == true ? resolvedBatches : previousBatches;
                    var reusedGeometry = new WorldStaticCellGeometry(
                        Array.Empty<WorldVertex>(),
                        previousGeometry.LocalIndices,
                        previousGeometry.Materials,
                        reusedBatches,
                        previousGeometry.Center,
                        previousGeometry.BoundsRadius,
                        renderCameraPosition,
                        previousGeometry.PickTable)
                    {
                        VertexContentSerial = previousGeometry.VertexContentSerial,
                        VertexCount = previousGeometry.VertexCount,
                        IndexCount = previousGeometry.IndexCount,
                        PackedVertices = previousGeometry.PackedVertices,
                        PickTags = previousGeometry.PickTags,
                        PickVertexObjects = previousGeometry.PickVertexObjects,
                    };
                    var reuseCachedGeometry = cacheable == true ? reusedGeometry : null;
                    var reusedAssembly = new StaticCellAssembly
                    {
                        Fragments = assembly.Fragments,
                        Geometry = reusedGeometry,
                        CameraPosition = renderCameraPosition,
                        TextureAlphaRevision = scene.TextureAlphaRevision,
                        HasBlend = assembly.HasBlend,
                    };
                    var reusedEntry = new StaticCellEntry(
                        Array.Empty<WorldVertex>(),
                        new BatchSet(reusedGeometry.LocalIndices, reusedBatches, reusedGeometry.IndexCount),
                        true,
                        reusedGeometry.Center,
                        reusedGeometry.BoundsRadius,
                        reusedGeometry.PickTable,
                        previousGeometry.Materials,
                        reusedGeometry.PackedVertices,
                        reusedGeometry.PickTags,
                        reusedGeometry.PickVertexObjects)
                    {
                        VertexCount = reusedGeometry.VertexCount,
                    };
                    batchAllocBytes += GC.GetAllocatedBytesForCurrentThread() - batchAllocStarted;
                    return new StaticCellBuildOutcome
                    {
                        Entry = reusedEntry,
                        CachedGeometry = reuseCachedGeometry,
                        Assembly = reusedAssembly,
                        ObjectCache = rebuiltObjectCache,
                        ObjectCacheBytes = rebuiltObjectCacheBytes,
                        TessellationAllocBytes = tessellationAllocBytes,
                        BatchAllocBytes = batchAllocBytes,
                        ObjectLoopTicks = cellObjectLoopTicks,
                        BatchTicks = cellBatchTicks,
                        PackTicks = cellPackTicks,
                        PackAllocBytes = cellPackAllocBytes,
                        PackGcPauseTicks = cellPackGcPauseTicks,
                        ObjectsReused = objectsReused,
                        ObjectsTessellated = objectsTessellated,
                        ContentReuseKind = 0,
                    };
                }

                var cellBatchStarted = Stopwatch.GetTimestamp();
                var assembleAllocStarted = GC.GetAllocatedBytesForCurrentThread();
                var assembled = AssembleStaticCell(
                    fragments,
                    scene.Textures,
                    cameraPosition,
                    previousAssembly,
                    context.BufferPool,
                    cell);
                var assemblyAllocBytes = GC.GetAllocatedBytesForCurrentThread() - assembleAllocStarted;
                cellBatchTicks += Stopwatch.GetTimestamp() - cellBatchStarted;
                var storedIndices = assembled.StoredIndices;
                var storedBatches = assembled.StoredBatches;
                var cellMaterialsArray = assembled.Materials;
                var packedVertices = assembled.PackedVertices;
                var pickTags = assembled.PickTags;
                var pickVertexObjects = assembled.PickVertexObjects;
                var cellPickTable = assembled.PickTable;
                var cellCenter = assembled.Center;
                var cellRadius = assembled.Radius;
                WorldStaticCellGeometry? storedCachedGeometry = null;
                StaticCellAssembly? storedAssemblyForOutcome = null;
                {
                    var storedGeometry = new WorldStaticCellGeometry(
                        Array.Empty<WorldVertex>(),
                        storedIndices,
                        cellMaterialsArray,
                        storedBatches,
                        cellCenter,
                        cellRadius,
                        renderCameraPosition,
                        cellPickTable)
                    {
                        VertexContentSerial = assembled.VertexContentSerial,
                        VertexCount = assembled.VertexCount,
                        IndexCount = assembled.IndexCount,
                        PackedVertices = packedVertices,
                        PickTags = pickTags,
                        PickVertexObjects = pickVertexObjects,
                    };
                    storedCachedGeometry = cacheable == true ? storedGeometry : null;

                    var hasBlend = false;
                    for (var batchIndex = 0; batchIndex < storedBatches.Length; batchIndex++)
                    {
                        if (storedBatches[batchIndex].Material.AlphaMode == WorldAlphaMode.Blend)
                        {
                            hasBlend = true;
                            break;
                        }
                    }

                    storedAssemblyForOutcome = new StaticCellAssembly
                    {
                        Fragments = fragments.ToArray(),
                        Geometry = storedGeometry,
                        CameraPosition = renderCameraPosition,
                        TextureAlphaRevision = scene.TextureAlphaRevision,
                        HasBlend = hasBlend,
                    };
                }

                var storedEntry = new StaticCellEntry(
                    Array.Empty<WorldVertex>(),
                    new BatchSet(storedIndices, storedBatches, assembled.IndexCount),
                    false,
                    cellCenter,
                    cellRadius,
                    cellPickTable,
                    cellMaterialsArray,
                    packedVertices,
                    pickTags,
                    pickVertexObjects)
                {
                    VertexCount = assembled.VertexCount,
                    VertexContentSerial = assembled.VertexContentSerial,
                    VertexBaseSerial = assembled.VertexBaseSerial,
                    DirtyVertexRanges = assembled.DirtyVertexRanges,
                };
                batchAllocBytes += GC.GetAllocatedBytesForCurrentThread() - batchAllocStarted;
                return new StaticCellBuildOutcome
                {
                    Entry = storedEntry,
                    CachedGeometry = storedCachedGeometry,
                    Assembly = storedAssemblyForOutcome!,
                    ObjectCache = rebuiltObjectCache,
                    ObjectCacheBytes = rebuiltObjectCacheBytes,
                    TessellationAllocBytes = tessellationAllocBytes,
                    BatchAllocBytes = batchAllocBytes,
                    ObjectLoopTicks = cellObjectLoopTicks,
                    BatchTicks = cellBatchTicks,
                    PackTicks = cellPackTicks,
                    PackAllocBytes = cellPackAllocBytes,
                    PackGcPauseTicks = cellPackGcPauseTicks,
                    ObjectsReused = objectsReused,
                    ObjectsTessellated = objectsTessellated,
                    ContentReuseKind = contentReuseKind,
                    AssemblyMode = assembled.Mode,
                    AssemblyAllocBytes = assemblyAllocBytes,
                    AssemblyPooledBytes = assembled.PooledBytes,
                };
        }

        private static (Vector3 Center, float Radius) ComputeBounds(
            IReadOnlyList<WorldVertex> vertices,
            int start,
            int count)
        {
            if (count <= 0)
            {
                return (Vector3.Zero, 0);
            }

            var minimum = new Vector3(float.PositiveInfinity);
            var maximum = new Vector3(float.NegativeInfinity);
            for (var index = start; index < start + count; index++)
            {
                var position = vertices[index].Position;
                minimum = Vector3.Min(minimum, position);
                maximum = Vector3.Max(maximum, position);
            }

            return ((minimum + maximum) * 0.5f, (maximum - minimum).Length() * 0.5f);
        }

        /// <summary>
        /// Per-object bounds during cell tessellation. Reading a List through its indexer copies the
        /// whole vertex struct (110+ bytes) in unoptimized builds, so scan through a span instead; at
        /// 32k objects that copy alone cost seconds of build time.
        /// </summary>
        private static (Vector3 Center, float Radius) ComputeBounds(
            List<WorldVertex> vertices,
            int start,
            int count)
        {
            if (count <= 0)
            {
                return (Vector3.Zero, 0);
            }

            var span = CollectionsMarshal.AsSpan(vertices);
            var minimum = new Vector3(float.PositiveInfinity);
            var maximum = new Vector3(float.NegativeInfinity);
            for (var index = start; index < start + count; index++)
            {
                var position = span[index].Position;
                minimum = Vector3.Min(minimum, position);
                maximum = Vector3.Max(maximum, position);
            }

            return ((minimum + maximum) * 0.5f, (maximum - minimum).Length() * 0.5f);
        }

        private static int StaticCellOf(Vector3 regionPosition)
        {
            return WorldScene.StaticCellIndex(regionPosition);
        }

        private static float StaticCellDistanceSquared(int cell, Vector3 regionPosition)
        {
            var center = WorldScene.StaticCellCenter(cell);
            var dx = regionPosition.X - center.X;
            var dy = regionPosition.Y - center.Y;
            return (dx * dx) + (dy * dy);
        }

        private static Vector3? TryResolveObjectPosition(
            Guid objectId,
            IReadOnlyDictionary<Guid, WorldSceneObject> objectsById,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId)
        {
            if (objectId == Guid.Empty || objectsById.TryGetValue(objectId, out var target) == false)
            {
                return null;
            }

            return Vector3.Transform(Vector3.Zero, SecondLifeCoordinates.ResolveObjectTransform(target, objectsByLocalId));
        }

        internal static void AddObjectMesh(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            Matrix4x4 transform,
            int firstMaterialSlot,
            int materialCount,
            IReadOnlyList<Matrix4x4>? skinPalette = null,
            float? gltfAnimationTime = null)
        {
            var mesh = worldObject.Geometry!;
            if (mesh.GltfAnimation is { } animation && gltfAnimationTime is { } animationTime)
            {
                mesh = animation.Pose(mesh, animationTime);
            }

            var textureCoordinates1 = mesh.TextureCoordinates1;
            var textureCoordinates2 = mesh.TextureCoordinates2;
            var textureCoordinates3 = mesh.TextureCoordinates3;
            var vertexColors = mesh.VertexColors;
            if (mesh.Positions.Length == 0
                || mesh.Normals.Length != mesh.Positions.Length
                || mesh.TextureCoordinates.Length != mesh.Positions.Length
                || (textureCoordinates1 is not null && textureCoordinates1.Length != mesh.Positions.Length)
                || (textureCoordinates2 is not null && textureCoordinates2.Length != mesh.Positions.Length)
                || (textureCoordinates3 is not null && textureCoordinates3.Length != mesh.Positions.Length)
                || (vertexColors is not null && vertexColors.Length != mesh.Positions.Length))
            {
                return;
            }

            var firstVertex = checked((uint)vertices.Count);
            Matrix4x4.Invert(transform, out var inverse);
            var normalTransform = Matrix4x4.Transpose(inverse);
            // Classic mesh assets share the sculpt flags: mirror reflects local X and invert flips
            // normals. Both reverse triangle winding, so setting both cancels the winding flip.
            var mirror = (worldObject.SculptType & 0x80) != 0;
            var invert = (worldObject.SculptType & 0x40) != 0;
            var reverseWinding = mirror != invert;
            var skin = mesh.Skin;
            var skinWeights = mesh.SkinWeights;
            var skinned = skinPalette is { Count: > 0 }
                && skin is not null
                && skinWeights is not null
                && skinWeights.JointIndices.Length == mesh.Positions.Length * 4
                && skinWeights.Weights.Length == mesh.Positions.Length;
            // llface.cpp: rigged normal matrices use the inverse-transpose of the bind shape (once per mesh).
            var normalBindMatrix = skinned == true
                ? Matrix4x4.Invert(skin!.BindShapeMatrix, out var inverseBindShape) == true
                    ? Matrix4x4.Transpose(inverseBindShape)
                    : skin.BindShapeMatrix
                : Matrix4x4.Identity;
            for (var index = 0; index < mesh.Positions.Length; index++)
            {
                var localPosition = mesh.Positions[index];
                var localNormal = mesh.Normals[index];
                // LLVolume::unpackVolumeFacesInternal: mirror negates the whole position and normal.
                SecondLifeAssetMeshDecoder.ApplyMeshSculptFlags(worldObject.SculptType, ref localPosition, ref localNormal);

                Vector3 position;
                Vector3 normal;
                if (skinned == true)
                {
                    var bindPosition = Vector3.Transform(localPosition, skin!.BindShapeMatrix);
                    var bindNormal = Vector3.TransformNormal(localNormal, normalBindMatrix);
                    var weightedPosition = Vector3.Zero;
                    var weightedNormal = Vector3.Zero;
                    var weightSum = 0f;
                    var vertexWeights = skinWeights!.Weights[index];
                    var jointOffset = index * 4;
                    for (var influence = 0; influence < 4; influence++)
                    {
                        var amount = vertexWeights[influence];
                        if (amount <= 0f)
                        {
                            continue;
                        }

                        // llskinningutil.cpp clamps indices to the palette's last joint.
                        var joint = Math.Min(skinWeights.JointIndices[jointOffset + influence], skinPalette!.Count - 1);
                        var jointMatrix = skinPalette[joint];
                        weightedPosition += Vector3.Transform(bindPosition, jointMatrix) * amount;
                        weightedNormal += Vector3.TransformNormal(bindNormal, jointMatrix) * amount;
                        weightSum += amount;
                    }

                    if (weightSum > 0.000001f)
                    {
                        position = Vector3.Transform(weightedPosition / weightSum, transform);
                        normal = Vector3.TransformNormal(weightedNormal / weightSum, normalTransform);
                    }
                    else
                    {
                        position = Vector3.Transform(bindPosition, transform);
                        normal = Vector3.TransformNormal(bindNormal, normalTransform);
                    }
                }
                else
                {
                    position = Vector3.Transform(localPosition, transform);
                    normal = Vector3.TransformNormal(localNormal, normalTransform);
                }

                if (normal.LengthSquared() < 0.000001f)
                {
                    normal = Vector3.UnitZ;
                }

                var face = mesh.MaterialSlots is { Length: > 0 } materialSlots && index < materialSlots.Length
                    ? materialSlots[index]
                    : 0;
                vertices.Add(new WorldVertex(
                    SecondLifeCoordinates.ToRenderPosition(position),
                    Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(normal)),
                    mesh.TextureCoordinates[index],
                    vertexColors is not null ? vertexColors[index] : Vector4.One)
                {
                    TextureCoordinate1 = textureCoordinates1 is not null ? textureCoordinates1[index] : Vector2.Zero,
                    TextureCoordinate2 = textureCoordinates2 is not null ? textureCoordinates2[index] : Vector2.Zero,
                    TextureCoordinate3 = textureCoordinates3 is not null ? textureCoordinates3[index] : Vector2.Zero,
                    MaterialSlot = firstMaterialSlot + Math.Clamp(face, 0, Math.Max(0, materialCount - 1)),
                });
            }

            for (var index = 0; index + 2 < mesh.Indices.Length; index += 3)
            {
                var a = mesh.Indices[index];
                var b = mesh.Indices[index + 1];
                var c = mesh.Indices[index + 2];
                if (a >= mesh.Positions.Length || b >= mesh.Positions.Length || c >= mesh.Positions.Length)
                {
                    continue;
                }

                indices.Add(firstVertex + a);
                if (reverseWinding == true)
                {
                    indices.Add(firstVertex + c);
                    indices.Add(firstVertex + b);
                }
                else
                {
                    indices.Add(firstVertex + b);
                    indices.Add(firstVertex + c);
                }
            }
        }

        private static Vector3 ResolveWorldPosition(WorldSceneObject worldObject, IReadOnlyDictionary<uint, WorldSceneObject> byLocalId)
        {
            var transform = SecondLifeCoordinates.ResolveObjectTransform(worldObject, byLocalId);
            return Vector3.Transform(Vector3.Zero, transform);
        }

        /// <summary>
        /// True while any moving object on this prim's ancestor chain changed transform recently. Children
        /// do not receive their own transform updates, so their motion follows the moving linkset root;
        /// baking a child of an active root would leave it lagging behind at the dynamic rebuild cadence.
        /// </summary>
        private static bool IsMovingChainActive(
            WorldSceneObject worldObject,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId,
            long nowTimestamp)
        {
            var current = worldObject;
            for (var depth = 0; depth < 64; depth++)
            {
                if (current.MotionTimestamp != 0
                    && Stopwatch.GetElapsedTime(current.MotionTimestamp, nowTimestamp).TotalSeconds < MovingPrimsStayDynamicSeconds)
                {
                    return true;
                }

                if (current.ParentLocalId == 0
                    || objectsByLocalId.TryGetValue(current.ParentLocalId, out var parent) == false
                    || parent.IsMoving == false)
                {
                    return false;
                }

                current = parent;
            }

            return false;
        }

        private static void AddTerrain(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldTerrainPatch patch,
            IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> terrain,
            int detailStep,
            int materialSlot,
            WorldTerrainComposition composition,
            TerrainEdgeSteps edges = default)
        {
            AppendTerrainGeometry(vertices, indices, BuildTerrainPatch(patch, terrain, detailStep, materialSlot, composition, edges));
        }

        /// <summary>
        /// The render stride of each in-range neighbour that is coarser than <paramref name="patch"/>'s own; 0 where the
        /// neighbour uses the same or a finer stride, is out of range or missing. See <see cref="TerrainEdgeSteps"/>.
        /// </summary>
        internal static TerrainEdgeSteps ResolveTerrainEdgeSteps(
            WorldTerrainPatch patch,
            int detailStep,
            IReadOnlyDictionary<(int X, int Y), int> steps)
        {
            if (TerrainStitchEnabled == false)
            {
                return default;
            }

            return new TerrainEdgeSteps(
                Coarser(patch.PatchX - 1, patch.PatchY),
                Coarser(patch.PatchX + 1, patch.PatchY),
                Coarser(patch.PatchX, patch.PatchY - 1),
                Coarser(patch.PatchX, patch.PatchY + 1));

            int Coarser(int x, int y) => steps.TryGetValue((x, y), out var step) && step > detailStep ? step : 0;
        }

        private static void AddTerrainPickObject(
            List<WorldVertex> vertices,
            List<uint> indices,
            int patchFirstVertex,
            int patchFirstIndex,
            List<WorldPickObject> basePickObjects)
        {
            var patchIndexCount = indices.Count - patchFirstIndex;
            if (patchIndexCount > 0 && vertices.Count > patchFirstVertex)
            {
                // Terrain is pickable only with includeTerrain, and ObjectId.Empty marks that; per-patch
                // bounds let ground picks skip patches past the hit.
                var (patchPickCenter, patchPickRadius) = ComputeBounds(
                    vertices,
                    patchFirstVertex,
                    vertices.Count - patchFirstVertex);
                basePickObjects.Add(new WorldPickObject(
                    Guid.Empty,
                    patchPickCenter,
                    patchPickRadius,
                    patchFirstIndex,
                    patchIndexCount));
            }
        }

        internal static void AppendTerrainGeometry(
            List<WorldVertex> vertices,
            List<uint> indices,
            TerrainPatchGeometry geometry)
        {
            var firstVertex = checked((uint)vertices.Count);
            vertices.AddRange(geometry.Vertices);
            foreach (var index in geometry.Indices)
            {
                indices.Add(firstVertex + index);
            }
        }

        internal static TerrainPatchGeometry BuildTerrainPatch(
            WorldTerrainPatch patch,
            IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> terrain,
            int detailStep,
            int materialSlot,
            WorldTerrainComposition composition,
            TerrainEdgeSteps edges = default)
        {
            var size = patch.Size;
            var hasEast = HasCompatibleTerrainPatch(terrain, patch.PatchX + 1, patch.PatchY, size);
            var hasNorth = HasCompatibleTerrainPatch(terrain, patch.PatchX, patch.PatchY + 1, size);
            var maximumLocalX = hasEast == true ? size : size - 1;
            var maximumLocalY = hasNorth == true ? size : size - 1;
            var localXCoordinates = BuildTerrainCoordinates(maximumLocalX, detailStep);
            var localYCoordinates = BuildTerrainCoordinates(maximumLocalY, detailStep);
            var rowWidth = localXCoordinates.Length;
            var rowCount = localYCoordinates.Length;
            var patchVertices = new WorldVertex[rowWidth * rowCount];
            var triangleCount = checked((rowWidth - 1) * (rowCount - 1) * 2);
            var patchIndices = new uint[triangleCount * 3];
            // Terrain detail comes entirely from the four height-blended textures; the viewer does not
            // tint the surface with a vertex colour.
            var color = Vector4.One;
            var patchOriginX = patch.PatchX * size;
            var patchOriginY = patch.PatchY * size;

            // Sampled coordinates stay within detailStep of the patch and its east/north neighbour;
            // resolve that small patch neighbourhood once instead of a dictionary lookup per sample.
            var minimumOffset = -((detailStep + size - 1) / size);
            var maximumOffset = 1 + (detailStep / size);
            TerrainPatchSampler sampler;
            if (minimumOffset == -1 && maximumOffset == 1)
            {
                var neighbors = default(TerrainPatchGrid3x3);
                for (var offsetY = -1; offsetY <= 1; offsetY++)
                {
                    for (var offsetX = -1; offsetX <= 1; offsetX++)
                    {
                        if (terrain.TryGetValue((patch.PatchX + offsetX, patch.PatchY + offsetY), out var neighbor) == true
                            && neighbor.Size == size)
                        {
                            neighbors[offsetY + 1, offsetX + 1] = neighbor;
                        }
                    }
                }

                sampler = new TerrainPatchSampler(patch, neighbors);
            }
            else
            {
                sampler = new TerrainPatchSampler(patch, terrain);
            }

            var vertexIndex = 0;
            var compositionSampler = composition.Prepare();
            var useSimd = Vector128.IsHardwareAccelerated && rowWidth >= 4 && rowWidth <= 256;
            if (useSimd == true)
            {
                Span<float> rowScratch = stackalloc float[256 * 5];
                var leftSpan = rowScratch[..rowWidth];
                var rightSpan = rowScratch.Slice(rowWidth, rowWidth);
                var downSpan = rowScratch.Slice(rowWidth * 2, rowWidth);
                var upSpan = rowScratch.Slice(rowWidth * 3, rowWidth);
                var centerSpan = rowScratch.Slice(rowWidth * 4, rowWidth);
                ref float leftRef = ref MemoryMarshal.GetReference(leftSpan);
                ref float rightRef = ref MemoryMarshal.GetReference(rightSpan);
                ref float downRef = ref MemoryMarshal.GetReference(downSpan);
                ref float upRef = ref MemoryMarshal.GetReference(upSpan);
                ref float centerRef = ref MemoryMarshal.GetReference(centerSpan);
                ref int localXRef = ref MemoryMarshal.GetArrayDataReference(localXCoordinates);
                var originXVector = Vector128.Create((float)patchOriginX);
                var cellSizeVector = Vector128.Create(TerrainCellSize);
                var detailScaleVector = Vector128.Create(TerrainDetailScale);
                var detailOffsetX = composition.DetailOffset.X;
                var heightStepVector = Vector128.Create(2f * detailStep);
                for (var rowIndex = 0; rowIndex < rowCount; rowIndex++)
                {
                    var globalY = patchOriginY + localYCoordinates[rowIndex];
                    for (var x = 0; x < rowWidth; x++)
                    {
                        var globalX = patchOriginX + localXCoordinates[x];
                        leftSpan[x] = sampler.Sample(globalX - detailStep, globalY);
                        rightSpan[x] = sampler.Sample(globalX + detailStep, globalY);
                        downSpan[x] = sampler.Sample(globalX, globalY - detailStep);
                        upSpan[x] = sampler.Sample(globalX, globalY + detailStep);
                        centerSpan[x] = sampler.Sample(globalX, globalY);
                    }

                    var globalYFloat = globalY * TerrainCellSize;
                    var renderYPosition = Vector128.Create(globalYFloat);
                    var negativeRenderZ = Vector128.Negate(renderYPosition);
                    var uvY = Vector128.Create((globalY * TerrainDetailScale) + composition.DetailOffset.Y);
                    var column = 0;
                    for (; column + 3 < rowWidth; column += 4)
                    {
                        var localXs = Vector128.LoadUnsafe(ref localXRef, (nuint)column);
                        var globalXs = Vector128.Add(Vector128.ConvertToSingle(localXs), originXVector);
                        var globalXsCells = Vector128.Multiply(globalXs, cellSizeVector);
                        var left = Vector128.LoadUnsafe(ref leftRef, (nuint)column);
                        var right = Vector128.LoadUnsafe(ref rightRef, (nuint)column);
                        var down = Vector128.LoadUnsafe(ref downRef, (nuint)column);
                        var up = Vector128.LoadUnsafe(ref upRef, (nuint)column);
                        var center = Vector128.LoadUnsafe(ref centerRef, (nuint)column);
                        var deltaX = Vector128.Subtract(left, right);
                        var deltaY = Vector128.Subtract(down, up);
                        var lengthSquared = Vector128.Add(
                            Vector128.Add(
                                Vector128.Multiply(deltaX, deltaX),
                                Vector128.Multiply(deltaY, deltaY)),
                            Vector128.Multiply(heightStepVector, heightStepVector));
                        var length = Vector128.Sqrt(lengthSquared);
                        var normalX = Vector128.Divide(deltaX, length);
                        var normalY = Vector128.Divide(deltaY, length);
                        var normalZ = Vector128.Divide(heightStepVector, length);
                        var uvX = Vector128.Add(Vector128.Multiply(globalXs, detailScaleVector), Vector128.Create(detailOffsetX));
                        for (var lane = 0; lane < 4; lane++)
                        {
                            var laneX = patchOriginX + localXCoordinates[column + lane];
                            patchVertices[vertexIndex++] = new WorldVertex(
                                new Vector3(
                                    globalXsCells.GetElement(lane),
                                    center.GetElement(lane),
                                    negativeRenderZ.GetElement(lane)),
                                new Vector3(
                                    normalX.GetElement(lane),
                                    normalZ.GetElement(lane),
                                    -normalY.GetElement(lane)),
                                new Vector2(uvX.GetElement(lane), uvY.GetElement(lane)),
                                color)
                            {
                                MaterialSlot = materialSlot,
                                TextureCoordinate1 = TerrainCompositionCoordinate(compositionSampler, laneX, globalY, center.GetElement(lane), ref sampler),
                            };
                        }
                    }

                    for (; column < rowWidth; column++)
                    {
                        var globalX = patchOriginX + localXCoordinates[column];
                        var normal = Vector3.Normalize(new Vector3(
                            leftSpan[column] - rightSpan[column],
                            downSpan[column] - upSpan[column],
                            2f * detailStep));
                        patchVertices[vertexIndex++] = new WorldVertex(
                            SecondLifeCoordinates.ToRenderPosition(new Vector3(
                                globalX * TerrainCellSize,
                                globalYFloat,
                                centerSpan[column])),
                            SecondLifeCoordinates.ToRenderDirection(normal),
                            new Vector2(globalX * TerrainDetailScale, globalY * TerrainDetailScale) + composition.DetailOffset,
                            color)
                        {
                            MaterialSlot = materialSlot,
                            TextureCoordinate1 = TerrainCompositionCoordinate(compositionSampler, globalX, globalY, centerSpan[column], ref sampler),
                        };
                    }
                }
            }
            else
            {
                foreach (var localY in localYCoordinates)
                {
                    var globalY = patchOriginY + localY;
                    foreach (var localX in localXCoordinates)
                    {
                        var globalX = patchOriginX + localX;
                        var left = sampler.Sample(globalX - detailStep, globalY);
                        var right = sampler.Sample(globalX + detailStep, globalY);
                        var down = sampler.Sample(globalX, globalY - detailStep);
                        var up = sampler.Sample(globalX, globalY + detailStep);
                        var normal = Vector3.Normalize(new Vector3(left - right, down - up, 2f * detailStep));
                        var position = new Vector3(
                            globalX * TerrainCellSize,
                            globalY * TerrainCellSize,
                            sampler.Sample(globalX, globalY));
                        patchVertices[vertexIndex++] = new WorldVertex(
                            SecondLifeCoordinates.ToRenderPosition(position),
                            SecondLifeCoordinates.ToRenderDirection(normal),
                            new Vector2(globalX * TerrainDetailScale, globalY * TerrainDetailScale) + composition.DetailOffset,
                            color)
                        {
                            MaterialSlot = materialSlot,
                            TextureCoordinate1 = TerrainCompositionCoordinate(compositionSampler, globalX, globalY, position.Z, ref sampler),
                        };
                    }
                }
            }

            if (edges.Any == true)
            {
                StitchTerrainEdges(patchVertices, localXCoordinates, localYCoordinates, patch, terrain, edges, hasEast, hasNorth, ref sampler);
            }

            var indexIndex = 0;
            for (var y = 0; y < rowCount - 1; y++)
            {
                for (var x = 0; x < rowWidth - 1; x++)
                {
                    var lowerLeft = checked((uint)(y * rowWidth + x));
                    var lowerRight = lowerLeft + 1;
                    var upperLeft = lowerLeft + checked((uint)rowWidth);
                    var upperRight = upperLeft + 1;
                    patchIndices[indexIndex++] = lowerLeft;
                    patchIndices[indexIndex++] = lowerRight;
                    patchIndices[indexIndex++] = upperRight;
                    patchIndices[indexIndex++] = lowerLeft;
                    patchIndices[indexIndex++] = upperRight;
                    patchIndices[indexIndex++] = upperLeft;
                }
            }

            return new TerrainPatchGeometry(patchVertices, patchIndices);
        }

        /// <summary>A/B switch for terrain LOD stitching: LIBFOPSLOP_TERRAIN_STITCH=0 turns it off.</summary>
        internal static readonly bool TerrainStitchEnabled = Environment.GetEnvironmentVariable("LIBFOPSLOP_TERRAIN_STITCH") != "0";

        /// <summary>
        /// Closes the cracks where this patch meets a coarser neighbour. Each patch picks its own stride from its distance
        /// (<see cref="TerrainDetailStepForDistance"/>), so along a shared edge the finer patch has vertices the coarser one
        /// skips; their sampled heights left T-junction gaps that showed the sky until the camera came close enough for
        /// both patches to use the same stride. The official viewer draws a stitch strip that fans the finer row into the
        /// coarser neighbour's vertices (llvosurfacepatch.cpp:387-575, 808-858); placing the in-between edge vertices on
        /// the coarser edge's segments gives the same watertight edge without extra vertices, indices or draws.
        /// </summary>
        private static void StitchTerrainEdges(
            WorldVertex[] vertices,
            int[] localX,
            int[] localY,
            WorldTerrainPatch patch,
            IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> terrain,
            TerrainEdgeSteps edges,
            bool hasEast,
            bool hasNorth,
            ref TerrainPatchSampler sampler)
        {
            var size = patch.Size;
            var rowWidth = localX.Length;
            var rowCount = localY.Length;
            var originX = patch.PatchX * size;
            var originY = patch.PatchY * size;
            // A neighbour's coordinates along the shared edge run to its own last vertex: size when it has a patch
            // beyond it on that axis, size - 1 otherwise (BuildTerrainPatch's maximumLocalX/Y).
            if (edges.West > 0)
            {
                var maximum = HasCompatibleTerrainPatch(terrain, patch.PatchX - 1, patch.PatchY + 1, size) ? size : size - 1;
                for (var row = 0; row < rowCount; row++)
                {
                    StitchVertex(vertices, row * rowWidth, localY[row], edges.West, maximum, originX, originY, alongX: false, ref sampler);
                }
            }

            if (edges.East > 0 && hasEast == true)
            {
                var maximum = HasCompatibleTerrainPatch(terrain, patch.PatchX + 1, patch.PatchY + 1, size) ? size : size - 1;
                for (var row = 0; row < rowCount; row++)
                {
                    StitchVertex(vertices, row * rowWidth + rowWidth - 1, localY[row], edges.East, maximum, originX + size, originY, alongX: false, ref sampler);
                }
            }

            if (edges.South > 0)
            {
                var maximum = HasCompatibleTerrainPatch(terrain, patch.PatchX + 1, patch.PatchY - 1, size) ? size : size - 1;
                for (var column = 0; column < rowWidth; column++)
                {
                    StitchVertex(vertices, column, localX[column], edges.South, maximum, originX, originY, alongX: true, ref sampler);
                }
            }

            if (edges.North > 0 && hasNorth == true)
            {
                var maximum = HasCompatibleTerrainPatch(terrain, patch.PatchX + 1, patch.PatchY + 1, size) ? size : size - 1;
                var rowStart = (rowCount - 1) * rowWidth;
                for (var column = 0; column < rowWidth; column++)
                {
                    StitchVertex(vertices, rowStart + column, localX[column], edges.North, maximum, originX, originY + size, alongX: true, ref sampler);
                }
            }
        }

        /// <summary>
        /// Moves one edge vertex at <paramref name="along"/> (patch-local, along the edge) onto the coarser neighbour's
        /// segment between its vertices at multiples of <paramref name="step"/> (and its last vertex at
        /// <paramref name="maximum"/>). Vertices the neighbour shares keep their sampled height, which both patches agree on.
        /// </summary>
        private static void StitchVertex(
            WorldVertex[] vertices,
            int vertexIndex,
            int along,
            int step,
            int maximum,
            int edgeX,
            int edgeY,
            bool alongX,
            ref TerrainPatchSampler sampler)
        {
            if (along % step == 0 || along >= maximum)
            {
                return;
            }

            var low = along / step * step;
            var high = Math.Min(low + step, maximum);
            var lowHeight = alongX ? sampler.Sample(edgeX + low, edgeY) : sampler.Sample(edgeX, edgeY + low);
            var highHeight = alongX ? sampler.Sample(edgeX + high, edgeY) : sampler.Sample(edgeX, edgeY + high);
            var height = lowHeight + ((highHeight - lowHeight) * (along - low) / (high - low));
            ref var vertex = ref vertices[vertexIndex];
            // Render space puts the Second Life height on Y (SecondLifeCoordinates.ToRenderPosition).
            vertex = vertex with { Position = new Vector3(vertex.Position.X, height, vertex.Position.Z) };
        }

        /// <summary>
        /// Terrain UV1: (composition 0..3, alpha-ramp row 0..1), the official per-vertex texcoord1
        /// (LLSurfacePatch::eval). The fragment only interpolates them.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector2 TerrainCompositionCoordinate(
            in WorldTerrainCompositionSampler composition,
            int sceneX,
            int sceneY,
            float height,
            ref TerrainPatchSampler sampler)
        {
            return new Vector2(
                composition.CompositionAt(sceneX, sceneY, height, ref sampler),
                composition.RampNoiseAt(sceneX, sceneY));
        }

        private ref struct TerrainPatchSampler : ITerrainHeightSampler
        {
            private readonly WorldTerrainPatch _fallback;
            private readonly TerrainPatchGrid3x3 _neighbors;
            private readonly IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch>? _terrain;
            private readonly int _size;
            private readonly int _basePatchX;
            private readonly int _basePatchY;
            private readonly bool _useNeighbors;

            public TerrainPatchSampler(
                WorldTerrainPatch fallback,
                TerrainPatchGrid3x3 neighbors)
            {
                _fallback = fallback;
                _neighbors = neighbors;
                _terrain = null;
                _size = fallback.Size;
                _basePatchX = fallback.PatchX;
                _basePatchY = fallback.PatchY;
                _useNeighbors = true;
            }

            public TerrainPatchSampler(
                WorldTerrainPatch fallback,
                IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> terrain)
            {
                _fallback = fallback;
                _neighbors = default;
                _terrain = terrain;
                _size = fallback.Size;
                _basePatchX = fallback.PatchX;
                _basePatchY = fallback.PatchY;
                _useNeighbors = false;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public float Sample(int globalX, int globalY)
            {
                var patchX = Math.DivRem(globalX, _size, out var localX);
                var patchY = Math.DivRem(globalY, _size, out var localY);
                if (localX < 0)
                {
                    patchX--;
                    localX += _size;
                }

                if (localY < 0)
                {
                    patchY--;
                    localY += _size;
                }

                if (_useNeighbors == true)
                {
                    var column = patchX - _basePatchX + 1;
                    var row = patchY - _basePatchY + 1;
                    if ((uint)column < 3u && (uint)row < 3u)
                    {
                        var neighbor = _neighbors[row, column];
                        if (neighbor is not null)
                        {
                            return neighbor.Heights[localY * _size + localX];
                        }

                        return SampleFallback(globalX, globalY);
                    }
                }
                else if (_terrain is not null
                    && _terrain.TryGetValue((patchX, patchY), out var neighbor) == true
                    && neighbor.Size == _size)
                {
                    return neighbor.Heights[localY * _size + localX];
                }

                return SampleFallback(globalX, globalY);
            }

            private readonly float SampleFallback(int globalX, int globalY)
            {
                var fallbackX = Math.Clamp(globalX - _basePatchX * _size, 0, _size - 1);
                var fallbackY = Math.Clamp(globalY - _basePatchY * _size, 0, _size - 1);
                return _fallback.Heights[fallbackY * _size + fallbackX];
            }
        }

        /// <summary>Batched indices and batch runs for one cell (or the base), local to that geometry.</summary>
        /// <summary>Batched indices and their runs; a static cell's pooled index array can be longer than <paramref name="IndexCount"/>.</summary>
        private sealed record BatchSet(IReadOnlyList<uint> Indices, IReadOnlyList<WorldDrawBatch> Batches, int IndexCount)
        {
            public BatchSet(uint[] indices, IReadOnlyList<WorldDrawBatch> batches)
                : this(indices, batches, indices.Length)
            {
            }
        }

        /// <summary>One cell's segmented CPU geometry and whether replay produced it.</summary>
        private sealed record StaticCellEntry(
            WorldVertex[] Vertices,
            BatchSet Batches,
            bool Reused,
            Vector3 Center,
            float BoundsRadius,
            WorldPickTable? PickTable = null,
            IReadOnlyList<WorldSurfaceMaterial>? Materials = null,
            byte[]? PackedVertices = null,
            uint[]? PickTags = null,
            IReadOnlyList<WorldPickVertexObject>? PickVertexObjects = null)
        {
            private readonly int? _vertexCount;

            public int VertexCount
            {
                get => _vertexCount ?? (PackedVertices is { Length: > 0 } packed ? packed.Length / WorldVertexPacker.Stride : Vertices.Length);
                init => _vertexCount = value;
            }

            public long VertexContentSerial { get; init; }

            public long VertexBaseSerial { get; init; }

            public int[]? DirtyVertexRanges { get; init; }
        }

        private sealed record StaticCellBatchResult(StaticCellEntry BaseCell, StaticCellEntry?[] Cells);

        /// <summary>
        /// Packs one cell's vertices into the GPU layout and builds its per-vertex pick tags. The tag's
        /// low 24 bits index the object table (+1, 0 = terrain/water) and its high 8 bits hold the face's
        /// material slot relative to the object's first slot, so picking can resolve the touch face
        /// without retaining the full vertex structs.
        /// </summary>
        private sealed record AssembledStaticCell(
            uint[] StoredIndices,
            WorldDrawBatch[] StoredBatches,
            byte[] PackedVertices,
            uint[] PickTags,
            WorldPickVertexObject[] PickVertexObjects,
            WorldPickTable? PickTable,
            WorldSurfaceMaterial[] Materials,
            Vector3 Center,
            float Radius,
            int Mode = StaticAssemblyFull,
            long PooledBytes = 0,
            long VertexContentSerial = 0,
            long VertexBaseSerial = 0,
            int[]? DirtyVertexRanges = null)
        {
            /// <summary>Vertices written; the (pooled) arrays can be longer.</summary>
            public int VertexCount { get; init; }

            /// <summary>Indices written; the (pooled) arrays can be longer.</summary>
            public int IndexCount { get; init; }
        }

        /// <summary>
        /// Converts one object's object-local tessellation into a cell-ready fragment: GPU-packed
        /// vertices, per-vertex face slots, raw local indices and contiguous index runs per material
        /// slot with their precomputed bounds/centroid sums.
        /// </summary>
        private static StaticObjectGeometry CreateStaticObjectGeometry(
            List<WorldVertex> vertices,
            List<uint> indices,
            List<WorldSurfaceMaterial> materials,
            StaticObjectCacheKey key,
            int treeLod,
            int grassBlades,
            int bucketX,
            int bucketY,
            int bucketZ)
        {
            var vertexSpan = CollectionsMarshal.AsSpan(vertices);
            var indexSpan = CollectionsMarshal.AsSpan(indices);
            var vertexCount = vertexSpan.Length;
            var indexCount = indexSpan.Length;
            // Write fills every packed byte, so skip zeroing the buffer.
            var packed = WorldVertexPacker.AllocatePacked(vertexCount);
            var faceSlots = new byte[vertexCount];
            var minimum = new Vector3(float.PositiveInfinity);
            var maximum = new Vector3(float.NegativeInfinity);
            for (var vertexIndex = 0; vertexIndex < vertexCount; vertexIndex++)
            {
                ref readonly var vertex = ref vertexSpan[vertexIndex];
                WorldVertexPacker.Write(packed, vertexIndex * WorldVertexPacker.Stride, in vertex);
                faceSlots[vertexIndex] = (byte)Math.Clamp(vertex.MaterialSlot, 0, 255);
                minimum = Vector3.Min(minimum, vertex.Position);
                maximum = Vector3.Max(maximum, vertex.Position);
            }

            if (vertexCount == 0)
            {
                minimum = Vector3.Zero;
                maximum = Vector3.Zero;
            }

            var rawIndices = new uint[indexCount];
            indexSpan.CopyTo(rawIndices);
            var runs = new List<StaticBatchRun>();
            var maxSlot = materials.Count - 1;
            var index = 0;
            while (index + 2 < indexCount)
            {
                var localSlot = maxSlot < 0
                    ? 0
                    : Math.Clamp(vertexSpan[(int)rawIndices[index]].MaterialSlot, 0, maxSlot);
                var runStart = index;
                var runMin = new Vector3(float.PositiveInfinity);
                var runMax = new Vector3(float.NegativeInfinity);
                var runSum = Vector3.Zero;
                var runPositions = 0;
                while (index + 2 < indexCount)
                {
                    ref readonly var firstVertex = ref vertexSpan[(int)rawIndices[index]];
                    var slot = maxSlot < 0 ? 0 : Math.Clamp(firstVertex.MaterialSlot, 0, maxSlot);
                    if (slot != localSlot)
                    {
                        break;
                    }

                    var p0 = firstVertex.Position;
                    var p1 = vertexSpan[(int)rawIndices[index + 1]].Position;
                    var p2 = vertexSpan[(int)rawIndices[index + 2]].Position;
                    runSum += p0;
                    runSum += p1;
                    runSum += p2;
                    runMin = Vector3.Min(runMin, Vector3.Min(p0, Vector3.Min(p1, p2)));
                    runMax = Vector3.Max(runMax, Vector3.Max(p0, Vector3.Max(p1, p2)));
                    runPositions += 3;
                    index += 3;
                }

                runs.Add(new StaticBatchRun(runStart, index - runStart, localSlot, runMin, runMax, runSum, runPositions));
            }

            var hasPick = vertexCount > 0 && indexCount > 0;
            var pickCenter = Vector3.Zero;
            var pickRadius = 0f;
            if (hasPick == true)
            {
                (pickCenter, pickRadius) = ComputeBounds(vertices, 0, vertexCount);
            }

            var materialArray = materials.ToArray();
            var materialHashes = new int[materialArray.Length];
            var materialBlendHashes = new int[materialArray.Length];
            var materialMaskHashes = new int[materialArray.Length];
            for (var materialIndex = 0; materialIndex < materialArray.Length; materialIndex++)
            {
                var (hash, blendHash, maskHash) = materialArray[materialIndex].StaticPackHashes;
                materialHashes[materialIndex] = hash;
                materialBlendHashes[materialIndex] = blendHash;
                materialMaskHashes[materialIndex] = maskHash;
            }

            var bytes = packed.LongLength
                + faceSlots.LongLength
                + (rawIndices.LongLength * sizeof(uint))
                + (runs.Count * 64L)
                + (materialArray.LongLength * sizeof(int) * 3);
            return new StaticObjectGeometry
            {
                Key = key,
                PackedVertices = packed,
                FaceSlots = faceSlots,
                RawIndices = rawIndices,
                Runs = runs.ToArray(),
                Materials = materialArray,
                MaterialHashes = materialHashes,
                MaterialBlendHashes = materialBlendHashes,
                MaterialMaskHashes = materialMaskHashes,
                HasPick = hasPick,
                PickCenter = pickCenter,
                PickRadius = pickRadius,
                PickIndexCount = indexCount,
                TreeLod = treeLod,
                GrassBlades = grassBlades,
                BucketX = bucketX,
                BucketY = bucketY,
                BucketZ = bucketZ,
                VertexMinimum = minimum,
                VertexMaximum = maximum,
                Bytes = bytes,
            };
        }

        /// <summary>Cell assembled from scratch (no usable previous assembly).</summary>
        internal const int StaticAssemblyFull = 1;

        /// <summary>
        /// Cell whose fragment layout (object order and per-fragment vertex/index/material counts) matches
        /// the previous assembly: unchanged fragment ranges are block-copied from the previous arrays and
        /// only changed fragments are rewritten. Output is byte-identical to a full assembly.
        /// </summary>
        internal const int StaticAssemblyPatched = 2;

        /// <summary>
        /// Cell whose fragment sequence is identical to the previous assembly (a texture-alpha change):
        /// the immutable packed vertices, pick tags, pick table and raw materials are shared with the
        /// previous geometry and only canonical materials, batches and batched indices are rebuilt.
        /// </summary>
        internal const int StaticAssemblyShared = 3;

        /// <summary>Thread-static scratch collections above this many entries are dropped after use.</summary>
        private const int AssemblyScratchTrimEntries = 16384;

        [ThreadStatic]
        private static AssemblyScratch? t_assemblyScratch;

        /// <summary>
        /// Per-thread temporaries for <see cref="AssembleStaticCell"/>: pick lists, canonical material
        /// lookup and batch grouping. Taken off the thread slot while in use (so a reentrant call gets its
        /// own) and dropped instead of returned when any collection grew past the trim bound.
        /// </summary>
        private sealed class AssemblyScratch
        {
            public readonly List<WorldPickVertexObject> PickVertexObjects = [];
            public readonly List<WorldPickObject> PickObjects = [];
            public readonly List<WorldSurfaceMaterial> CanonicalMaterials = new(64);
            public readonly Dictionary<HashedMaterial, int> CanonicalLookup = new(64, HashedMaterialComparer.Instance);
            public readonly List<BatchAccumulator> Groups = new(64);
            public readonly Dictionary<(int Canonical, int BucketX, int BucketY, int BucketZ, Guid ModelObjectId), BatchAccumulator> GroupLookup = [];
            public readonly List<BatchAccumulator> Ordered = new(64);
            public readonly Dictionary<WorldSurfaceMaterial, int> MergeKeys = new(64, WorldSurfaceMaterial.CachedHashComparer.Instance);

            public static AssemblyScratch Take()
            {
                var scratch = t_assemblyScratch ?? new AssemblyScratch();
                t_assemblyScratch = null;
                return scratch;
            }

            public void Return()
            {
                var oversized = PickVertexObjects.Capacity > AssemblyScratchTrimEntries
                    || PickObjects.Capacity > AssemblyScratchTrimEntries
                    || CanonicalMaterials.Capacity > AssemblyScratchTrimEntries
                    || CanonicalLookup.EnsureCapacity(0) > AssemblyScratchTrimEntries
                    || Groups.Capacity > AssemblyScratchTrimEntries
                    || GroupLookup.EnsureCapacity(0) > AssemblyScratchTrimEntries
                    || Ordered.Capacity > AssemblyScratchTrimEntries
                    || MergeKeys.EnsureCapacity(0) > AssemblyScratchTrimEntries;
                PickVertexObjects.Clear();
                PickObjects.Clear();
                CanonicalMaterials.Clear();
                CanonicalLookup.Clear();
                Groups.Clear();
                GroupLookup.Clear();
                Ordered.Clear();
                MergeKeys.Clear();
                if (oversized == false)
                {
                    t_assemblyScratch = this;
                }
            }
        }

        /// <summary>
        /// The previous assembly's retained vertex-side arrays, when their sizes match the new totals.
        /// Raw indices live in the pick table (a cell with indices always has a pickable fragment).
        /// </summary>
        private static bool TryGetPreviousVertexArrays(
            WorldStaticCellGeometry geometry,
            int vertexTotal,
            int indexTotal,
            out byte[] packed,
            out uint[] tags,
            out uint[] rawIndices)
        {
            packed = geometry.PackedVertices ?? Array.Empty<byte>();
            tags = geometry.PickTags ?? Array.Empty<uint>();
            rawIndices = geometry.PickTable?.Indices ?? Array.Empty<uint>();
            return geometry.VertexCount == vertexTotal
                && (geometry.PickTable?.IndexCount ?? 0) == indexTotal
                && packed.LongLength >= (long)vertexTotal * WorldVertexPacker.Stride
                && tags.Length >= vertexTotal
                && rawIndices.Length >= indexTotal;
        }

        /// <summary>
        /// True when both fragment sequences name the same objects in the same order with the same vertex,
        /// index and material counts per fragment, and at least one fragment is reference-identical. Every
        /// fragment then lands at the same vertex/index/material base and pick-object index as before, so
        /// an unchanged fragment's packed bytes, pick tags and offset indices equal the previous ones.
        /// </summary>
        private static bool HasSameFragmentLayout(
            (Guid ObjectId, StaticObjectGeometry Geometry)[] previous,
            List<(Guid ObjectId, StaticObjectGeometry Geometry)> fragments)
        {
            if (previous.Length != fragments.Count)
            {
                return false;
            }

            var unchanged = 0;
            for (var index = 0; index < previous.Length; index++)
            {
                var (previousId, previousGeometry) = previous[index];
                var (objectId, geometry) = fragments[index];
                if (previousId != objectId)
                {
                    return false;
                }

                if (ReferenceEquals(previousGeometry, geometry) == true)
                {
                    unchanged++;
                    continue;
                }

                if (previousGeometry.FaceSlots.Length != geometry.FaceSlots.Length
                    || previousGeometry.RawIndices.Length != geometry.RawIndices.Length
                    || previousGeometry.Materials.Length != geometry.Materials.Length
                    || previousGeometry.HasPick != geometry.HasPick)
                {
                    return false;
                }
            }

            return unchanged > 0;
        }

        private static int SelectStaticAssemblyMode(
            StaticCellAssembly? previous,
            List<(Guid ObjectId, StaticObjectGeometry Geometry)> fragments,
            int vertexTotal,
            int indexTotal,
            int materialTotal)
        {
            if (previous is null
                || TryGetPreviousVertexArrays(previous.Geometry, vertexTotal, indexTotal, out _, out _, out _) == false)
            {
                return StaticAssemblyFull;
            }

            if (previous.Matches(fragments) == true
                && previous.Geometry.Materials is WorldSurfaceMaterial[] previousMaterials
                && previousMaterials.Length == materialTotal
                && previous.Geometry.PickVertexObjects is WorldPickVertexObject[])
            {
                return StaticAssemblyShared;
            }

            return HasSameFragmentLayout(previous.Fragments, fragments) == true
                ? StaticAssemblyPatched
                : StaticAssemblyFull;
        }

        /// <summary>Copies an unchanged run of fragments (vertex/index ranges) from the previous assembly.</summary>
        private static void CopyPreviousFragmentSpan(
            byte[] previousPacked,
            uint[] previousTags,
            uint[] previousRaw,
            byte[] packed,
            uint[] tags,
            uint[] rawIndices,
            int vertexStart,
            int vertexEnd,
            int indexStart,
            int indexEnd)
        {
            if (vertexStart < 0)
            {
                return;
            }

            var vertexCount = vertexEnd - vertexStart;
            if (vertexCount > 0)
            {
                Buffer.BlockCopy(
                    previousPacked,
                    vertexStart * WorldVertexPacker.Stride,
                    packed,
                    vertexStart * WorldVertexPacker.Stride,
                    vertexCount * WorldVertexPacker.Stride);
                Array.Copy(previousTags, vertexStart, tags, vertexStart, vertexCount);
            }

            var indexCount = indexEnd - indexStart;
            if (indexCount > 0)
            {
                Array.Copy(previousRaw, indexStart, rawIndices, indexStart, indexCount);
            }
        }

        private static byte[] RentOrAllocatePacked(StaticCellBufferPool? pool, int vertexCount, ref long pooledBytes)
        {
            if (vertexCount > 0 && pool?.RentBytes(checked(vertexCount * WorldVertexPacker.Stride)) is { } rented)
            {
                pooledBytes += rented.LongLength;
                return rented;
            }

            return GC.AllocateUninitializedArray<byte>(
                StaticCellBufferPool.RoundUp(checked(vertexCount * WorldVertexPacker.Stride), sizeof(byte)));
        }

        private static uint[] RentOrAllocateUInts(StaticCellBufferPool? pool, int length, ref long pooledBytes)
        {
            if (length > 0 && pool?.RentUInts(length) is { } rented)
            {
                pooledBytes += rented.LongLength * sizeof(uint);
                return rented;
            }

            return GC.AllocateUninitializedArray<uint>(StaticCellBufferPool.RoundUp(length, sizeof(uint)));
        }

        /// <summary>
        /// Concatenates per-object fragments into one static cell: packed vertices, pick tags, raw
        /// indices, pick objects, materials and batches. Fragment runs are merged into batches by
        /// canonical material and blend bucket (the same grouping BuildBatchSet uses), so a cell
        /// rebuild is array copies and run sorts instead of re-unpacking and re-walking every vertex.
        /// With a <paramref name="previous"/> assembly of the same fragment layout, unchanged fragment
        /// ranges are block-copied from it (<see cref="StaticAssemblyPatched"/>), and an identical
        /// fragment sequence shares its vertex-side arrays outright (<see cref="StaticAssemblyShared"/>).
        /// New large arrays are rented from <paramref name="pool"/> when a released array with enough room
        /// exists; every element up to the cell's counts is overwritten, so output never depends on the pool.
        /// </summary>
        private static AssembledStaticCell AssembleStaticCell(
            List<(Guid ObjectId, StaticObjectGeometry Geometry)> fragments,
            IReadOnlyDictionary<Guid, WorldTextureAsset> textures,
            Vector3 cameraPosition,
            StaticCellAssembly? previous = null,
            StaticCellBufferPool? pool = null,
            int cell = -1)
        {
            if (fragments.Count == 0)
            {
                return new AssembledStaticCell(
                    Array.Empty<uint>(),
                    Array.Empty<WorldDrawBatch>(),
                    Array.Empty<byte>(),
                    Array.Empty<uint>(),
                    Array.Empty<WorldPickVertexObject>(),
                    null,
                    Array.Empty<WorldSurfaceMaterial>(),
                    Vector3.Zero,
                    0f,
                    Mode: 0);
            }

            var assembleCopyStarted = Stopwatch.GetTimestamp();
            var vertexTotal = 0;
            var indexTotal = 0;
            var materialTotal = 0;
            foreach (var (_, geometry) in fragments)
            {
                vertexTotal += geometry.FaceSlots.Length;
                indexTotal += geometry.RawIndices.Length;
                materialTotal += geometry.Materials.Length;
            }

            var mode = SelectStaticAssemblyMode(previous, fragments, vertexTotal, indexTotal, materialTotal);
            var shared = mode == StaticAssemblyShared;
            var patched = mode == StaticAssemblyPatched;
            var previousPacked = Array.Empty<byte>();
            var previousTags = Array.Empty<uint>();
            var previousRaw = Array.Empty<uint>();
            if (mode != StaticAssemblyFull)
            {
                TryGetPreviousVertexArrays(previous!.Geometry, vertexTotal, indexTotal, out previousPacked, out previousTags, out previousRaw);
            }

            long pooledBytes = 0;
            byte[] packed;
            uint[] tags;
            uint[] rawIndices;
            WorldSurfaceMaterial[] materials;
            if (shared == true)
            {
                // Identical fragments produce identical vertex-side arrays; they are immutable once
                // published, so the new geometry references them like a content-reused cell does.
                packed = previousPacked;
                tags = previousTags;
                rawIndices = previousRaw;
                materials = (WorldSurfaceMaterial[])previous!.Geometry.Materials;
            }
            else
            {
                // Every element of these is written by the fragment copies below; skip zeroing them.
                packed = RentOrAllocatePacked(pool, vertexTotal, ref pooledBytes);
                tags = RentOrAllocateUInts(pool, vertexTotal, ref pooledBytes);
                rawIndices = RentOrAllocateUInts(pool, indexTotal, ref pooledBytes);
                materials = new WorldSurfaceMaterial[materialTotal];
            }

            var fragmentCount = fragments.Count;
            // [vertex bases | material bases | index bases], one slot per fragment each.
            var bases = ArrayPool<int>.Shared.Rent(fragmentCount * 3);
            var canonicalSlots = ArrayPool<int>.Shared.Rent(Math.Max(1, materialTotal));
            var scratch = AssemblyScratch.Take();
            try
            {
                var materialBaseOffset = fragmentCount;
                var indexBaseOffset = fragmentCount * 2;
                var previousFragments = previous?.Fragments;
                var pickVertexObjects = scratch.PickVertexObjects;
                var pickObjects = scratch.PickObjects;
                var pickVertexObjectCount = 0;
                var vertexCursor = 0;
                var indexCursor = 0;
                var materialCursor = 0;
                var spanVertexStart = -1;
                var spanIndexStart = 0;
                var cellMinimum = new Vector3(float.PositiveInfinity);
                var cellMaximum = new Vector3(float.NegativeInfinity);
                for (var fragmentIndex = 0; fragmentIndex < fragmentCount; fragmentIndex++)
                {
                    var (objectId, geometry) = fragments[fragmentIndex];
                    bases[fragmentIndex] = vertexCursor;
                    bases[materialBaseOffset + fragmentIndex] = materialCursor;
                    bases[indexBaseOffset + fragmentIndex] = indexCursor;
                    var vertexCount = geometry.FaceSlots.Length;
                    var indexCount = geometry.RawIndices.Length;
                    var writeVertexData = mode == StaticAssemblyFull;
                    if (patched == true)
                    {
                        if (ReferenceEquals(previousFragments![fragmentIndex].Geometry, geometry) == true)
                        {
                            if (spanVertexStart < 0)
                            {
                                spanVertexStart = vertexCursor;
                                spanIndexStart = indexCursor;
                            }
                        }
                        else
                        {
                            CopyPreviousFragmentSpan(
                                previousPacked,
                                previousTags,
                                previousRaw,
                                packed,
                                tags,
                                rawIndices,
                                spanVertexStart,
                                vertexCursor,
                                spanIndexStart,
                                indexCursor);
                            spanVertexStart = -1;
                            writeVertexData = true;
                        }
                    }

                    if (shared == false && geometry.Materials.Length > 0)
                    {
                        Array.Copy(geometry.Materials, 0, materials, materialCursor, geometry.Materials.Length);
                    }

                    if (vertexCount > 0)
                    {
                        if (writeVertexData == true)
                        {
                            Buffer.BlockCopy(
                                geometry.PackedVertices,
                                0,
                                packed,
                                vertexCursor * WorldVertexPacker.Stride,
                                geometry.PackedVertices.Length);
                            var tagBase = (uint)(pickVertexObjectCount + 1) << 8;
                            var faceSlots = geometry.FaceSlots;
                            for (var vertex = 0; vertex < vertexCount; vertex++)
                            {
                                tags[vertexCursor + vertex] = tagBase | faceSlots[vertex];
                            }
                        }

                        if (shared == false)
                        {
                            pickVertexObjects.Add(new WorldPickVertexObject(objectId, materialCursor));
                        }

                        pickVertexObjectCount++;
                        cellMinimum = Vector3.Min(cellMinimum, geometry.VertexMinimum);
                        cellMaximum = Vector3.Max(cellMaximum, geometry.VertexMaximum);
                    }

                    if (indexCount > 0 && writeVertexData == true)
                    {
                        WorldVolumeMeshBuilder.OffsetIndices(geometry.RawIndices, rawIndices.AsSpan(indexCursor, indexCount), (uint)vertexCursor);
                    }

                    if (geometry.HasPick && shared == false)
                    {
                        pickObjects.Add(new WorldPickObject(
                            objectId,
                            geometry.PickCenter,
                            geometry.PickRadius,
                            indexCursor,
                            geometry.PickIndexCount));
                    }

                    vertexCursor += vertexCount;
                    indexCursor += indexCount;
                    materialCursor += geometry.Materials.Length;
                }

                if (patched == true)
                {
                    CopyPreviousFragmentSpan(
                        previousPacked,
                        previousTags,
                        previousRaw,
                        packed,
                        tags,
                        rawIndices,
                        spanVertexStart,
                        vertexCursor,
                        spanIndexStart,
                        indexCursor);
                }

                Interlocked.Add(ref s_lastAssembleCopyTicks, Stopwatch.GetTimestamp() - assembleCopyStarted);
                var assembleMaterialStarted = Stopwatch.GetTimestamp();
                var materialAllocStart = GC.GetAllocatedBytesForCurrentThread();
                var materialGcPauseStart = GC.GetTotalPauseDuration();
                // Canonicalize directly against the per-fragment materials using precomputed record hashes.
                // The old BatchKey path allocated a MaterialSlot and two terrain-key joins per face and
                // rehashed the ~50-field material record on every lookup, which cost ~100 ms on a dense
                // Ahern cell with 20k faces. Resolution to Blend is folded into the lookup key here.
                var canonicalSlotSpan = canonicalSlots.AsSpan(0, materialTotal);
                var canonicalMaterials = scratch.CanonicalMaterials;
                var canonicalLookup = scratch.CanonicalLookup;
                var globalMaterialIndex = 0;
                for (var fragmentIndex = 0; fragmentIndex < fragmentCount; fragmentIndex++)
                {
                    var fragment = fragments[fragmentIndex].Geometry;
                    var fragmentMaterials = fragment.Materials;
                    var materialHashes = fragment.MaterialHashes;
                    var materialBlendHashes = fragment.MaterialBlendHashes;
                    var materialMaskHashes = fragment.MaterialMaskHashes;
                    for (var localIndex = 0; localIndex < fragmentMaterials.Length; localIndex++, globalMaterialIndex++)
                    {
                        var material = fragmentMaterials[localIndex];
                        var hash = materialHashes[localIndex];
                        if (material.AutoDetectAlpha == true
                            && material.AlphaMode == WorldAlphaMode.Opaque
                            && textures.TryGetValue(material.TextureId, out var texture) == true
                            && texture.HasAlpha == true)
                        {
                            // 1-bit alpha renders alpha-tested in the opaque cell batches (canRenderAsMask);
                            // everything else with alpha goes to the sorted blend pass.
                            if (material.CanAutoAlphaMask && WorldAlphaCutout.DrawsAsMask(texture))
                            {
                                material = material.WithAutoAlphaMask();
                                hash = materialMaskHashes[localIndex];
                            }
                            else
                            {
                                material = material.WithAutoAlphaBlend();
                                hash = materialBlendHashes[localIndex];
                            }
                        }

                        var lookup = new HashedMaterial(hash, material);
                        if (canonicalLookup.TryGetValue(lookup, out var canonical) == false)
                        {
                            canonical = canonicalMaterials.Count;
                            canonicalLookup[lookup] = canonical;
                            canonicalMaterials.Add(material);
                        }

                        canonicalSlotSpan[globalMaterialIndex] = canonical;
                    }
                }

                Interlocked.Add(ref s_lastAssembleMaterialTicks, Stopwatch.GetTimestamp() - assembleMaterialStarted);
                Interlocked.Add(ref s_lastAssembleMaterialAllocBytes, GC.GetAllocatedBytesForCurrentThread() - materialAllocStart);
                Interlocked.Add(ref s_lastAssembleMaterialGcPauseTicks, (GC.GetTotalPauseDuration() - materialGcPauseStart).Ticks);
                Interlocked.Add(ref s_lastAssembleMaterialCount, materialTotal);
                var assembleGroupStarted = Stopwatch.GetTimestamp();
                var groups = scratch.Groups;
                var groupLookup = scratch.GroupLookup;
                for (var fragmentIndex = 0; fragmentIndex < fragmentCount; fragmentIndex++)
                {
                    var geometry = fragments[fragmentIndex].Geometry;
                    var materialBase = bases[materialBaseOffset + fragmentIndex];
                    var runs = geometry.Runs;
                    for (var runIndex = 0; runIndex < runs.Length; runIndex++)
                    {
                        var run = runs[runIndex];
                        var cellSlot = materialBase + run.MaterialSlot;
                        if ((uint)cellSlot >= (uint)materialTotal)
                        {
                            cellSlot = materialTotal == 0 ? 0 : Math.Clamp(cellSlot, 0, materialTotal - 1);
                        }

                        var canonical = canonicalSlotSpan[cellSlot];
                        var canonicalMaterial = canonicalMaterials[canonical];
                        var bucketX = 0;
                        var bucketY = 0;
                        var bucketZ = 0;
                        if (canonicalMaterial.AlphaMode == WorldAlphaMode.Blend)
                        {
                            bucketX = geometry.BucketX;
                            bucketY = geometry.BucketY;
                            bucketZ = geometry.BucketZ;
                        }

                        var key = (canonical, bucketX, bucketY, bucketZ, Guid.Empty);
                        if (groupLookup.TryGetValue(key, out var accumulator) == false)
                        {
                            accumulator = new BatchAccumulator(
                                new MaterialSlot(canonicalMaterial, false, Array.Empty<Guid>()),
                                Guid.Empty)
                            {
                                Canonical = canonical,
                            };
                            groupLookup[key] = accumulator;
                            groups.Add(accumulator);
                        }

                        accumulator.IncludeRun(run.PositionSum, run.PositionCount, run.Minimum, run.Maximum);
                        accumulator.IndexCount += run.IndexCount;
                        (accumulator.RunRefs ??= []).Add(new BatchRunRef(fragmentIndex, runIndex));
                    }
                }

                Interlocked.Add(ref s_lastAssembleGroupTicks, Stopwatch.GetTimestamp() - assembleGroupStarted);
                var assembleSortStarted = Stopwatch.GetTimestamp();
                var cameraRenderPosition = SecondLifeCoordinates.ToRenderPosition(cameraPosition);
                var ordered = scratch.Ordered;
                foreach (var group in groups)
                {
                    if (group.PositionCount > 0)
                    {
                        ordered.Add(group);
                    }
                }

                if (StaticLayerMergeEnabled == true)
                {
                    var mergeKeys = scratch.MergeKeys;
                    foreach (var group in ordered)
                    {
                        var material = group.Slot.Material;
                        if (CanLayerMerge(material) == false)
                        {
                            continue;
                        }

                        var mergeKey = material.WithoutBaseTexture();
                        if (mergeKeys.TryGetValue(mergeKey, out var ordinal) == false)
                        {
                            ordinal = mergeKeys.Count;
                            mergeKeys[mergeKey] = ordinal;
                        }

                        group.MergeKey = ordinal;
                        // Array pages hold one shape (size and BC1/BC3 format), so same-shape members sit together.
                        group.MergeShape = textures.TryGetValue(material.TextureId, out var mergeTexture) == true
                            ? (Math.Max(mergeTexture.Width, mergeTexture.Height) * 2) + (mergeTexture.HasAlpha ? 1 : 0)
                            : 0;
                    }
                }

                ordered.Sort((left, right) => CompareBatches(left, right, cameraRenderPosition));
                var storedIndices = RentOrAllocateUInts(pool, indexTotal, ref pooledBytes);

                var storedBatches = new WorldDrawBatch[ordered.Count];
                var writePosition = 0;
                // Layer-merge slots: consecutive groups with one merge key get one id and slots 0..31; the slot goes
                // into every vertex (normal byte 3) so one draw can pick each member's array layer.
                var slotByCanonical = ArrayPool<byte>.Shared.Rent(Math.Max(1, canonicalMaterials.Count));
                var anyMergeSlot = false;
                for (var canonical = 0; canonical < canonicalMaterials.Count; canonical++)
                {
                    // The blend slot is there for opaque faces too: whether a texture blends is known only once it has
                    // arrived, and the vertices should not have to be uploaded again for that.
                    slotByCanonical[canonical] = StaticLayerMergeEnabled ? PackLayerSlots(0, BlendLayerSlot(canonicalMaterials[canonical].TextureId)) : (byte)0;
                    anyMergeSlot |= StaticLayerMergeEnabled;
                }

                var tableCodes = AssignMaterialTableCodes(cell, canonicalMaterials, canonicalLookup, previous?.Geometry.LocalBatches);
                var mergeGroupId = 0;
                var mergeSlot = 0;
                var previousMergeKey = int.MaxValue;
                for (var batchIndex = 0; batchIndex < ordered.Count; batchIndex++)
                {
                    var group = ordered[batchIndex];
                    group.WriteStart = writePosition;
                    var batchMergeGroup = 0;
                    var batchMergeSlot = 0;
                    var batchBlendSlot = -1;
                    if (StaticLayerMergeEnabled && group.Canonical >= 0 && CanLayerMergeBlend(group.Slot.Material))
                    {
                        batchBlendSlot = BlendLayerSlot(group.Slot.Material.TextureId);
                    }

                    if (group.MergeKey != int.MaxValue && group.Canonical >= 0)
                    {
                        if (group.MergeKey != previousMergeKey || mergeSlot >= StaticLayerMergeSlots)
                        {
                            mergeGroupId = Interlocked.Increment(ref s_nextLayerMergeGroup);
                            mergeSlot = 0;
                            previousMergeKey = group.MergeKey;
                        }

                        batchMergeGroup = mergeGroupId;
                        batchMergeSlot = mergeSlot++;
                        slotByCanonical[group.Canonical] = PackLayerSlots(batchMergeSlot, BlendLayerSlot(group.Slot.Material.TextureId));
                    }
                    else
                    {
                        previousMergeKey = int.MaxValue;
                    }

                    storedBatches[batchIndex] = new WorldDrawBatch(
                        writePosition,
                        group.IndexCount,
                        group.Slot.Material,
                        group.Center,
                        false,
                        Array.Empty<Guid>())
                    {
                        BoundingRadius = group.BoundingRadius,
                        ModelObjectId = Guid.Empty,
                        AllowAutoMask = true,
                        MergeGroup = batchMergeGroup,
                        MergeSlot = batchMergeSlot,
                        BlendSlot = batchBlendSlot,
                        TableCode = group.Canonical >= 0 ? tableCodes[group.Canonical] : WorldMaterialTable.NoCode,
                    };
                    if (group.RunRefs is not null)
                    {
                        var cursor = writePosition;
                        foreach (var runRef in group.RunRefs)
                        {
                            var run = fragments[runRef.FragmentIndex].Geometry.Runs[runRef.RunIndex];
                            var source = bases[indexBaseOffset + runRef.FragmentIndex] + run.IndexStart;
                            Array.Copy(rawIndices, source, storedIndices, cursor, run.IndexCount);
                            cursor += run.IndexCount;
                        }
                    }

                    writePosition += group.IndexCount;
                }

                if (writePosition < indexTotal)
                {
                    // Indices outside every batch (a trailing partial triangle) are zero.
                    Array.Clear(storedIndices, writePosition, indexTotal - writePosition);
                }

                packed = WriteLayerMergeSlots(
                    packed,
                    previousPacked,
                    shared,
                    mode == StaticAssemblyFull,
                    anyMergeSlot || cell >= 0,
                    fragments,
                    bases,
                    materialBaseOffset,
                    canonicalSlotSpan,
                    slotByCanonical,
                    tableCodes,
                    materialTotal,
                    pool,
                    vertexTotal,
                    ref pooledBytes);
                ArrayPool<byte>.Shared.Return(slotByCanonical);
                ArrayPool<uint>.Shared.Return(tableCodes);
                Interlocked.Add(ref s_lastAssembleSortTicks, Stopwatch.GetTimestamp() - assembleSortStarted);
                var assemblePickStarted = Stopwatch.GetTimestamp();
                WorldPickTable? pickTable = null;
                WorldPickVertexObject[] pickVertexObjectArray;
                if (shared == true)
                {
                    pickTable = previous!.Geometry.PickTable;
                    pickVertexObjectArray = (WorldPickVertexObject[])previous.Geometry.PickVertexObjects!;
                }
                else
                {
                    if (pickObjects.Count > 0)
                    {
                        var trackedIndices = 0;
                        foreach (var pickObject in pickObjects)
                        {
                            trackedIndices += pickObject.IndexCount;
                        }

                        pickTable = new WorldPickTable(pickObjects.ToArray(), rawIndices, trackedIndices != indexTotal)
                        {
                            IndexCount = indexTotal,
                        };
                    }

                    pickVertexObjectArray = pickVertexObjects.ToArray();
                }

                var center = Vector3.Zero;
                var radius = 0f;
                if (vertexTotal > 0)
                {
                    center = (cellMinimum + cellMaximum) * 0.5f;
                    radius = (cellMaximum - cellMinimum).Length() * 0.5f;
                }

                Interlocked.Add(ref s_lastAssemblePickTicks, Stopwatch.GetTimestamp() - assemblePickStarted);
                // Patched and shared cells differ from the previous assembly in few bytes; the renderer writes only the
                // differing ranges when its GPU cell still holds that content (London City: ~2/3 of settled uploads).
                var previousSerial = previous?.Geometry.VertexContentSerial ?? 0;
                var byteTotal = (long)vertexTotal * WorldVertexPacker.Stride;
                long contentSerial;
                long baseSerial = 0;
                int[]? dirtyRanges = null;
                if (mode != StaticAssemblyFull
                    && previousSerial != 0
                    && previousPacked.LongLength >= byteTotal
                    && packed.LongLength >= byteTotal)
                {
                    baseSerial = previousSerial;
                    dirtyRanges = ReferenceEquals(packed, previousPacked) == true
                        ? Array.Empty<int>()
                        : DiffPackedVertexBlocks(previousPacked, packed, vertexTotal);
                    contentSerial = dirtyRanges is { Length: 0 } ? previousSerial : NextVertexContentSerial();
                }
                else
                {
                    contentSerial = NextVertexContentSerial();
                }

                return new AssembledStaticCell(
                    storedIndices,
                    storedBatches,
                    packed,
                    tags,
                    pickVertexObjectArray,
                    pickTable,
                    materials,
                    center,
                    radius,
                    mode,
                    pooledBytes,
                    contentSerial,
                    baseSerial,
                    dirtyRanges)
                {
                    VertexCount = vertexTotal,
                    IndexCount = indexTotal,
                };
            }
            finally
            {
                ArrayPool<int>.Shared.Return(bases);
                ArrayPool<int>.Shared.Return(canonicalSlots);
                scratch.Return();
            }
        }

        /// <summary>
        /// Edge length of the spatial sort bucket that world-space alpha faces merge into. The official
        /// alpha pool submits much coarser batches than one face, and a busy Ahern cell had 621 blended
        /// faces over 49 textures: one draw call per face cost ~20 ms/frame. Bucketing by material keeps
        /// the texture/state coalescing while still sorting back-to-front at a local (8 m) granularity,
        /// so two different objects' transparent surfaces cannot be ordered arbitrarily across a cell.
        /// </summary>
        private const float BlendSortBucketSize = 8f;

        private static int BlendSortBucket(float value)
        {
            return (int)MathF.Floor(value / BlendSortBucketSize);
        }

        /// <summary>
        /// Groups one geometry set (the base terrain/water or a single cell) into its final batch order.
        /// The output indices are local to <paramref name="vertices"/> and each batch's
        /// <see cref="WorldDrawBatch.StartIndex"/> is local to the returned index list.
        /// </summary>
        private static BatchSet BuildBatchSet(
            List<WorldVertex> vertices,
            List<uint> indices,
            IReadOnlyList<MaterialSlot> slots,
            Vector3 cameraPosition,
            IReadOnlyDictionary<Guid, (int X, int Y, int Z)>? objectBlendBuckets = null,
            uint[]? reuseIndices = null)
        {
            if (indices.Count < 3 || slots.Count == 0)
            {
                return new BatchSet(Array.Empty<uint>(), Array.Empty<WorldDrawBatch>());
            }

            var (canonicalSlots, blendSlots, _) = CanonicalizeMaterialSlots(slots);

            // Batch grouping: opaque world-space faces merge by canonical material; blended faces
            // additionally split into BlendSortBucketSize cubes from the object's origin so each
            // batch is a meaningful back-to-front sort unit; model-space faces merge per object.
            var groups = new List<BatchAccumulator>(slots.Count);
            var groupLookup = new Dictionary<(int Canonical, int BucketX, int BucketY, int BucketZ, Guid ModelObjectId), BatchAccumulator>();
            var opaqueGroups = new BatchAccumulator?[slots.Count];
            var triangleCount = indices.Count / 3;
            var triangleGroups = ArrayPool<int>.Shared.Rent(triangleCount);
            var lastCanonical = -1;
            var lastBucketX = 0;
            var lastBucketY = 0;
            var lastBucketZ = 0;
            var lastModel = Guid.Empty;
            BatchAccumulator? lastAccumulator = null;
            var lastBucketObjectId = Guid.Empty;
            var lastBucketFound = false;
            (int X, int Y, int Z) lastBucket = default;
            try
            {
                // First pass: resolve each triangle's batch once, accumulate bounds/counts and record
                // the group index for the copy pass. The old code did two passes of tuple-key
                // dictionary lookups (and a per-vertex Guid lookup for blended faces), which was the
                // largest part of a dense cell's rebuild time.
                for (var triangle = 0; triangle < triangleCount; triangle++)
                {
                    var index = triangle * 3;
                    var firstVertex = vertices[checked((int)indices[index])];
                    var slotIndex = Math.Clamp(firstVertex.MaterialSlot, 0, slots.Count - 1);
                    var canonical = canonicalSlots[slotIndex];
                    var modelId = firstVertex.ModelObjectId;
                    BatchAccumulator accumulator;
                    if (blendSlots[slotIndex] == false && modelId == Guid.Empty)
                    {
                        if (opaqueGroups[canonical] is { } existing)
                        {
                            accumulator = existing;
                        }
                        else
                        {
                            accumulator = new BatchAccumulator(slots[canonical], Guid.Empty)
                            {
                                GroupIndex = groups.Count,
                            };
                            opaqueGroups[canonical] = accumulator;
                            groups.Add(accumulator);
                        }
                    }
                    else
                    {
                        var bucketX = 0;
                        var bucketY = 0;
                        var bucketZ = 0;
                        if (blendSlots[slotIndex] == true
                            && modelId == Guid.Empty
                            && firstVertex.ObjectId != Guid.Empty
                            && objectBlendBuckets is not null)
                        {
                            if (firstVertex.ObjectId == lastBucketObjectId)
                            {
                                if (lastBucketFound == true)
                                {
                                    bucketX = lastBucket.X;
                                    bucketY = lastBucket.Y;
                                    bucketZ = lastBucket.Z;
                                }
                            }
                            else
                            {
                                lastBucketObjectId = firstVertex.ObjectId;
                                lastBucketFound = objectBlendBuckets.TryGetValue(firstVertex.ObjectId, out lastBucket);
                                if (lastBucketFound == true)
                                {
                                    bucketX = lastBucket.X;
                                    bucketY = lastBucket.Y;
                                    bucketZ = lastBucket.Z;
                                }
                            }
                        }

                        if (lastAccumulator is not null
                            && canonical == lastCanonical
                            && bucketX == lastBucketX
                            && bucketY == lastBucketY
                            && bucketZ == lastBucketZ
                            && modelId == lastModel)
                        {
                            accumulator = lastAccumulator;
                        }
                        else
                        {
                            var key = (canonical, bucketX, bucketY, bucketZ, modelId);
                            if (groupLookup.TryGetValue(key, out var found) == false)
                            {
                                found = new BatchAccumulator(slots[canonical], modelId)
                                {
                                    GroupIndex = groups.Count,
                                };
                                groupLookup[key] = found;
                                groups.Add(found);
                            }

                            accumulator = found;
                            lastCanonical = canonical;
                            lastBucketX = bucketX;
                            lastBucketY = bucketY;
                            lastBucketZ = bucketZ;
                            lastModel = modelId;
                            lastAccumulator = found;
                        }
                    }

                    triangleGroups[triangle] = accumulator.GroupIndex;
                    accumulator.Include(firstVertex.Position);
                    accumulator.Include(vertices[checked((int)indices[index + 1])].Position);
                    accumulator.Include(vertices[checked((int)indices[index + 2])].Position);
                    accumulator.IndexCount += 3;
                }

                var cameraRenderPosition = SecondLifeCoordinates.ToRenderPosition(cameraPosition);
                var ordered = new List<BatchAccumulator>(groups.Count);
                foreach (var group in groups)
                {
                    if (group.PositionCount > 0)
                    {
                        ordered.Add(group);
                    }
                }

                ordered.Sort((left, right) => CompareBatches(left, right, cameraRenderPosition));
                var sortedIndices = reuseIndices is not null
                    && reuseIndices.Length == indices.Count
                    && indices.Count % 3 == 0
                    ? reuseIndices
                    : new uint[indices.Count];
                var batches = new WorldDrawBatch[ordered.Count];
                var writePosition = 0;
                for (var batchIndex = 0; batchIndex < ordered.Count; batchIndex++)
                {
                    var group = ordered[batchIndex];
                    group.WriteStart = writePosition;
                    batches[batchIndex] = new WorldDrawBatch(
                        writePosition,
                        group.IndexCount,
                        group.Slot.Material,
                        group.Center,
                        group.Slot.IsTerrain,
                        group.Slot.TerrainTextureIds)
                    {
                        BoundingRadius = group.BoundingRadius,
                        TerrainPbr = group.Slot.TerrainPbr,
                        ModelObjectId = group.ModelObjectId,
                        AllowAutoMask = group.Slot.AllowAutoMask,
                    };
                    writePosition += group.IndexCount;
                }

                // Second pass: copy each triangle's indices into its group's contiguous range using
                // the group index recorded above.
                for (var triangle = 0; triangle < triangleCount; triangle++)
                {
                    var group = groups[triangleGroups[triangle]];
                    var index = triangle * 3;
                    var destination = group.WriteStart + group.WriteCursor;
                    sortedIndices[destination] = indices[index];
                    sortedIndices[destination + 1] = indices[index + 1];
                    sortedIndices[destination + 2] = indices[index + 2];
                    group.WriteCursor += 3;
                }

                return new BatchSet(sortedIndices, batches);
            }
            finally
            {
                ArrayPool<int>.Shared.Return(triangleGroups);
            }
        }

        /// <summary>
        /// Concatenates the pre-batched base and cell sets into the merged static mesh. Each cell's indices
        /// and batches stay contiguous, which is what the viewport's per-cell GPU buffers rely on.
        /// </summary>
        private static WorldMesh BuildStaticCellMesh(
            WorldSceneSnapshot scene,
            StaticCellBatchResult result,
            IReadOnlyDictionary<Guid, WorldTextureAsset> textures)
        {
            var batches = new List<WorldDrawBatch>();
            var layouts = new List<WorldStaticCellLayout>();
            var indexBase = 0;
            Append(-1, result.BaseCell);
            for (var cell = 0; cell < WorldScene.StaticCellCount; cell++)
            {
                Append(cell, result.Cells[cell]);
            }

            return new WorldMesh(Array.Empty<WorldVertex>(), Array.Empty<uint>(), batches, textures, scene.Generation)
            {
                StaticCells = layouts.ToArray(),
            };

            void Append(int cell, StaticCellEntry? entry)
            {
                if (entry is null || entry.VertexCount == 0 || entry.Batches.IndexCount == 0)
                {
                    return;
                }

                var localIndices = entry.Batches.Indices as uint[] ?? entry.Batches.Indices.ToArray();
                var localBatches = entry.Batches.Batches as WorldDrawBatch[] ?? entry.Batches.Batches.ToArray();
                foreach (var batch in localBatches)
                {
                    batches.Add(batch with { StartIndex = batch.StartIndex + indexBase });
                }

                // Grid coordinates, own region at StaticCellMargin .. StaticCellMargin + 7 (-1: the base cell).
                var cellX = cell < 0 ? -1 : cell % WorldScene.StaticCellGrid;
                var cellY = cell < 0 ? -1 : cell / WorldScene.StaticCellGrid;
                layouts.Add(new WorldStaticCellLayout(
                    cell,
                    cellX,
                    cellY,
                    entry.Vertices,
                    localIndices,
                    localBatches,
                    entry.Center,
                    entry.BoundsRadius,
                    entry.Reused)
                {
                    VertexCount = entry.VertexCount,
                    IndexCount = entry.Batches.IndexCount,
                    PickTable = entry.PickTable,
                    TextureAlphaRevision = entry.Reused ? -1 : scene.TextureAlphaRevision,
                    VertexContentSerial = entry.VertexContentSerial,
                    VertexBaseSerial = entry.VertexBaseSerial,
                    DirtyVertexRanges = entry.DirtyVertexRanges,
                    Materials = entry.Materials,
                    PackedVertices = entry.PackedVertices,
                    PickTags = entry.PickTags,
                    PickVertexObjects = entry.PickVertexObjects,
                });
                indexBase += entry.Batches.IndexCount;
            }
        }

        private static WorldMesh BuildBatches(
            List<WorldVertex> vertices,
            List<uint> indices,
            IReadOnlyList<MaterialSlot> slots,
            IReadOnlyDictionary<Guid, WorldTextureAsset> textures,
            long generation,
            Vector3 cameraPosition,
            IReadOnlyDictionary<Guid, (int X, int Y, int Z)>? objectBlendBuckets = null,
            WorldVertex[]? reuseVertices = null,
            uint[]? reuseIndices = null)
        {
            // Same grouping and sort as the per-cell path; BuildBatchSet returns the final index and
            // batch arrays directly, so the mesh does not copy them again.
            var batchSet = BuildBatchSet(vertices, indices, slots, cameraPosition, objectBlendBuckets, reuseIndices);
            var vertexArray = reuseVertices is not null && reuseVertices.Length == vertices.Count
                ? reuseVertices
                : ToArrayUninitialized(vertices);
            if (ReferenceEquals(vertexArray, reuseVertices) == true && vertices.Count > 0)
            {
                CollectionsMarshal.AsSpan(vertices).CopyTo(vertexArray);
            }

            return new WorldMesh(
                vertexArray,
                batchSet.Indices as uint[] ?? batchSet.Indices.ToArray(),
                batchSet.Batches,
                textures,
                generation)
            {
                MaterialFaceIndices = slots.Select(slot => slot.FaceIndex).ToArray(),
            };
        }

        /// <summary>
        /// Copies a list into a right-sized array without zero-filling it first. WorldVertex is 112 bytes,
        /// and dynamic-mesh builds copy their vertex list every rebuild (8 Hz in an animesh region).
        /// </summary>
        private static T[] ToArrayUninitialized<T>(List<T> list)
        {
            if (list.Count == 0)
            {
                return Array.Empty<T>();
            }

            var array = GC.AllocateUninitializedArray<T>(list.Count);
            CollectionsMarshal.AsSpan(list).CopyTo(array);
            return array;
        }

        private static int CompareBatches(BatchAccumulator left, BatchAccumulator right, Vector3 cameraRenderPosition)
        {
            var result = left.Cell.CompareTo(right.Cell);
            if (result != 0)
            {
                return result;
            }

            var leftBlend = left.Slot.Material.AlphaMode == WorldAlphaMode.Blend;
            var rightBlend = right.Slot.Material.AlphaMode == WorldAlphaMode.Blend;
            if (leftBlend != rightBlend)
            {
                return leftBlend ? 1 : -1;
            }

            if (leftBlend)
            {
                return Vector3.DistanceSquared(right.Center, cameraRenderPosition)
                    .CompareTo(Vector3.DistanceSquared(left.Center, cameraRenderPosition));
            }

            // World-space opaque batches first and contiguous: the depth-only shadow pass submits them as one
            // merged index run per cell, and a masked or model-space batch in between splits that run.
            var leftSplitsRun = IsShadowRunBreaker(left);
            var rightSplitsRun = IsShadowRunBreaker(right);
            if (leftSplitsRun != rightSplitsRun)
            {
                return leftSplitsRun ? 1 : -1;
            }

            return CompareOpaqueBatches(left, right);
        }

        private static bool IsShadowRunBreaker(BatchAccumulator batch)
        {
            return batch.Slot.Material.AlphaMode != WorldAlphaMode.Opaque || batch.ModelObjectId != Guid.Empty;
        }

        private static int CompareOpaqueBatches(BatchAccumulator left, BatchAccumulator right)
        {
            // Layer-merge groups stay contiguous in the index buffer (only consecutive ranges can merge into one draw),
            // same-shape textures (size, then opaque before alpha) together inside them.
            var result = left.MergeKey.CompareTo(right.MergeKey);
            if (result == 0)
            {
                result = left.MergeShape.CompareTo(right.MergeShape);
            }
            if (result == 0)
            {
                result = left.Slot.Material.TextureId.CompareTo(right.Slot.Material.TextureId);
            }
            if (result == 0)
            {
                result = left.Slot.Material.NormalTextureId.CompareTo(right.Slot.Material.NormalTextureId);
            }
            if (result == 0)
            {
                result = left.Slot.Material.SpecularTextureId.CompareTo(right.Slot.Material.SpecularTextureId);
            }
            if (result == 0)
            {
                result = left.Slot.Material.PbrMetallicRoughnessTextureId.CompareTo(right.Slot.Material.PbrMetallicRoughnessTextureId);
            }
            if (result == 0)
            {
                result = left.Slot.Material.PbrEmissiveTextureId.CompareTo(right.Slot.Material.PbrEmissiveTextureId);
            }
            if (result == 0)
            {
                result = left.Slot.Material.OcclusionTextureId.CompareTo(right.Slot.Material.OcclusionTextureId);
            }
            if (result == 0)
            {
                result = left.Slot.Material.DoubleSided.CompareTo(right.Slot.Material.DoubleSided);
            }

            return result;
        }

        /// <summary>
        /// Bakes a legacy base-texture transform into UV0 and keeps the authored surface coordinate
        /// in UV1, so faces that differ only by their texture scale/offset/rotation share one draw
        /// batch. Picking reads UV1 for llDetectedTouchST and UV0 for llDetectedTouchUV when the
        /// material carries <see cref="WorldSurfaceMaterial.TextureTransformBaked"/>. Blended faces
        /// are baked too: the world-space batch still splits on the 8 m sort bucket, so the merged
        /// draw keeps its local back-to-front ordering.
        /// </summary>
        /// <summary>
        /// Rewrites a freshly tessellated object's vertex material slots onto compacted slots containing
        /// only the faces its vertices actually use. Prim face-material lists carry up to 45 entries
        /// even when a primitive emits a handful of faces; materializing all of them created thousands
        /// of MaterialSlot/alpha-resolved material objects and a huge batch canonicalization dictionary
        /// on every dynamic rebuild.
        /// </summary>
        private static void MaterializeUsedSlots(
            List<WorldVertex> vertices,
            int firstVertex,
            List<MaterialSlot> slots,
            int baseSlot,
            IReadOnlyList<WorldSurfaceMaterial> faceMaterials,
            IReadOnlyDictionary<Guid, WorldTextureAsset> textures,
            bool allowAutoMask)
        {
            var faceCount = faceMaterials.Count;
            if (faceCount == 0 || vertices.Count <= firstVertex)
            {
                return;
            }

            Span<int> faceToSlot = faceCount <= 64 ? stackalloc int[faceCount] : new int[faceCount];
            faceToSlot.Fill(-1);
            var span = CollectionsMarshal.AsSpan(vertices);
            for (var index = firstVertex; index < span.Length; index++)
            {
                var face = span[index].MaterialSlot - baseSlot;
                if ((uint)face >= (uint)faceCount)
                {
                    face = 0;
                }

                faceToSlot[face] = -2;
            }

            var added = 0;
            for (var face = 0; face < faceCount; face++)
            {
                if (faceToSlot[face] != -2)
                {
                    continue;
                }

                var material = faceMaterials[face].ResolveTextureAlpha(textures, allowAutoMask);
                slots.Add(new MaterialSlot(material, false, Array.Empty<Guid>())
                {
                    FaceIndex = face,
                    AllowAutoMask = allowAutoMask,
                });
                faceToSlot[face] = baseSlot + added;
                added++;
            }

            for (var index = firstVertex; index < span.Length; index++)
            {
                var vertex = span[index];
                var face = vertex.MaterialSlot - baseSlot;
                if ((uint)face >= (uint)faceCount)
                {
                    face = 0;
                }

                span[index] = vertex with { MaterialSlot = faceToSlot[face] };
            }
        }

        private static void BakeLegacyTextureTransform(
            List<WorldVertex> vertices,
            List<MaterialSlot> slots,
            int firstVertex,
            int firstMaterialSlot,
            int materialCount)
        {
            WorldTextureTransform?[]? transforms = null;
            for (var face = 0; face < materialCount; face++)
            {
                var slotIndex = firstMaterialSlot + face;
                if (slotIndex >= slots.Count)
                {
                    break;
                }

                var slot = slots[slotIndex];
                var material = slot.Material;
                if (CanBakeLegacyTextureTransform(material, slot.IsTerrain) == false)
                {
                    continue;
                }

                transforms ??= new WorldTextureTransform?[materialCount];
                transforms[face] = material.GetShaderTextureTransform();
                slots[slotIndex] = slot with { Material = material.WithBakedLegacyTextureTransform() };
            }

            if (transforms is not null)
            {
                BakeLegacyTextureTransformVertices(vertices, firstVertex, firstMaterialSlot, transforms);
            }
        }

        /// <summary>
        /// The static-cell path keeps its cells in a flat material table, so it bakes against that list
        /// directly instead of the per-build slot list.
        /// </summary>
        private static void BakeLegacyTextureTransform(
            List<WorldVertex> vertices,
            List<WorldSurfaceMaterial> materials,
            int firstVertex,
            int firstMaterialSlot,
            int materialCount)
        {
            WorldTextureTransform?[]? transforms = null;
            for (var face = 0; face < materialCount; face++)
            {
                var materialIndex = firstMaterialSlot + face;
                if (materialIndex >= materials.Count)
                {
                    break;
                }

                var material = materials[materialIndex];
                if (CanBakeLegacyTextureTransform(material, isTerrain: false) == false)
                {
                    continue;
                }

                transforms ??= new WorldTextureTransform?[materialCount];
                transforms[face] = material.GetShaderTextureTransform();
                materials[materialIndex] = material.WithBakedLegacyTextureTransform();
            }

            if (transforms is not null)
            {
                BakeLegacyTextureTransformVertices(vertices, firstVertex, firstMaterialSlot, transforms);
            }
        }

        /// <summary>
        /// A/B switch for layer merging (LIBFOPSLOP_STATIC_LAYER_MERGE=0 turns it off): static cell batches whose
        /// materials differ only in the base texture carry per-vertex slots so the renderer can draw a contiguous run
        /// of them that shares a texture array page as one draw, with each member's layer in a uniform.
        /// </summary>
        internal static bool StaticLayerMergeEnabled { get; set; } = Environment.GetEnvironmentVariable("LIBFOPSLOP_STATIC_LAYER_MERGE") != "0";

        /// <summary>Members per merge group: the world vertex shader holds eight vec4 layer uniforms.</summary>
        internal const int StaticLayerMergeSlots = 32;

        private static int s_nextLayerMergeGroup;
        private static long s_nextVertexContentSerial;

        /// <summary>Vertices per compared block when diffing a cell's packed vertices (1024 × 44 B = 44 KB).</summary>
        internal const int DirtyVertexBlock = 1024;

        private static long NextVertexContentSerial() => Interlocked.Increment(ref s_nextVertexContentSerial);

        /// <summary>
        /// Compares two packed vertex buffers in <see cref="DirtyVertexBlock"/>-vertex blocks and returns coalesced
        /// (first vertex, count) pairs of differing blocks; empty when equal, null when most of the buffer differs.
        /// </summary>
        internal static int[]? DiffPackedVertexBlocks(byte[] previous, byte[] current, int vertexCount)
        {
            var stride = WorldVertexPacker.Stride;
            List<int>? ranges = null;
            var dirtyVertices = 0;
            var runStart = -1;
            for (var start = 0; start < vertexCount; start += DirtyVertexBlock)
            {
                var count = Math.Min(DirtyVertexBlock, vertexCount - start);
                var equal = previous.AsSpan(start * stride, count * stride).SequenceEqual(current.AsSpan(start * stride, count * stride));
                if (equal == false)
                {
                    dirtyVertices += count;
                    if (runStart < 0)
                    {
                        runStart = start;
                    }
                }
                else if (runStart >= 0)
                {
                    (ranges ??= []).Add(runStart);
                    ranges.Add(start - runStart);
                    runStart = -1;
                }
            }

            if (runStart >= 0)
            {
                (ranges ??= []).Add(runStart);
                ranges.Add(vertexCount - runStart);
            }

            if (dirtyVertices * 4L > vertexCount * 3L)
            {
                return null;
            }

            return ranges?.ToArray() ?? Array.Empty<int>();
        }

        /// <summary>Opaque and alpha-tested faces with a base texture; water and blend faces never merge.</summary>
        internal static bool CanLayerMerge(WorldSurfaceMaterial material)
        {
            return material.AlphaMode != WorldAlphaMode.Blend
                && material.TextureId != Guid.Empty
                && material.IsWater == false
                && material.WaterExclusion == false;
        }

        /// <summary>Blended faces with a base texture, whose sorted draws can hold several textures of one array page.</summary>
        internal static bool CanLayerMergeBlend(WorldSurfaceMaterial material)
        {
            return material.AlphaMode == WorldAlphaMode.Blend
                && material.TextureId != Guid.Empty
                && material.IsWater == false
                && material.WaterExclusion == false;
        }

        /// <summary>
        /// The slot of a texture in the draws of blended faces. Those are sorted over all cells, so a slot must mean the
        /// same everywhere: it comes from the id, and two textures that share one never share a draw.
        /// </summary>
        internal static int BlendLayerSlot(Guid textureId)
        {
            // The last byte of an id is random in every kind of id the grid makes
            Span<byte> bytes = stackalloc byte[16];
            textureId.TryWriteBytes(bytes);
            return bytes[15] % BlendLayerSlots;
        }

        /// <summary>Slots of blended faces: what the vertex byte has left beside the 32 of the opaque merge groups.</summary>
        internal const int BlendLayerSlots = 7;

        /// <summary>
        /// Both slots of a vertex in its spare normal byte, which the shader reads as a signed number from -127 to 127:
        /// codes above 127 are stored as 127 minus the code, so that none needs the unreadable -128.
        /// </summary>
        internal static byte PackLayerSlots(int mergeSlot, int blendSlot)
        {
            var code = (blendSlot * StaticLayerMergeSlots) + mergeSlot;
            return unchecked((byte)(sbyte)(code > 127 ? 127 - code : code));
        }

        /// <summary>What the vertex shader makes of <see cref="PackLayerSlots"/>.</summary>
        internal static (int MergeSlot, int BlendSlot) UnpackLayerSlots(byte packed)
        {
            var value = (int)unchecked((sbyte)packed);
            var code = value < 0 ? 127 - value : value;
            return (code % StaticLayerMergeSlots, code / StaticLayerMergeSlots);
        }

        /// <summary>
        /// The number each canonical material of a cell has in the renderer's material table. A material keeps the number it
        /// had in the previous assembly, so that a new one does not renumber (and upload) the vertices of all others. Blended
        /// faces are in no joined draw and leave their vertices as they are. The array is rented.
        /// </summary>
        private static uint[] AssignMaterialTableCodes(
            int cell,
            List<WorldSurfaceMaterial> materials,
            Dictionary<HashedMaterial, int> lookup,
            IReadOnlyList<WorldDrawBatch>? previous)
        {
            var codes = ArrayPool<uint>.Shared.Rent(Math.Max(1, materials.Count));
            codes.AsSpan(0, materials.Count).Fill(WorldMaterialTable.NoCode);
            if (cell < 0)
            {
                return codes;
            }

            var taken = new HashSet<int>();
            if (previous is not null)
            {
                foreach (var batch in previous)
                {
                    if (batch.TableCode != WorldMaterialTable.NoCode
                        && WorldMaterialTable.Cell(batch.TableCode) == cell
                        && lookup.TryGetValue(new HashedMaterial(batch.Material.CachedHashCode, batch.Material), out var canonical)
                        && codes[canonical] == WorldMaterialTable.NoCode
                        && taken.Add(WorldMaterialTable.Slot(batch.TableCode)))
                    {
                        codes[canonical] = batch.TableCode;
                    }
                }
            }

            var next = 0;
            for (var canonical = 0; canonical < materials.Count; canonical++)
            {
                if (codes[canonical] != WorldMaterialTable.NoCode || materials[canonical].AlphaMode == WorldAlphaMode.Blend)
                {
                    continue;
                }

                while (taken.Contains(next))
                {
                    next++;
                }

                codes[canonical] = WorldMaterialTable.Code(cell, next++);
            }

            return codes;
        }

        /// <summary>
        /// Writes each vertex's layer-merge slot into the spare fourth normal byte (read as aNormal.w). Full and
        /// patched assemblies own <paramref name="packed"/> and are rewritten in place (patched copies carry the
        /// previous slots); a shared assembly reuses the previous array, which other threads may be uploading, so a
        /// differing slot (texture alpha changed the canonical set) moves it to a fresh copy instead. The material table
        /// code goes into the four bytes after the colour in the same way.
        /// </summary>
        private static byte[] WriteLayerMergeSlots(
            byte[] packed,
            byte[] previousPacked,
            bool shared,
            bool fresh,
            bool anyMergeSlot,
            List<(Guid ObjectId, StaticObjectGeometry Geometry)> fragments,
            int[] bases,
            int materialBaseOffset,
            ReadOnlySpan<int> canonicalSlots,
            byte[] slotByCanonical,
            uint[] tableCodes,
            int materialTotal,
            StaticCellBufferPool? pool,
            int vertexTotal,
            ref long pooledBytes)
        {
            const int SlotByte = WorldVertexPacker.NormalByteOffset + 3;
            if (fresh == true && anyMergeSlot == false)
            {
                // The packer wrote zero, which is slot 0 for every vertex.
                return packed;
            }

            var copied = false;
            for (var fragmentIndex = 0; fragmentIndex < fragments.Count; fragmentIndex++)
            {
                var geometry = fragments[fragmentIndex].Geometry;
                var faceSlots = geometry.FaceSlots;
                var vertexBase = bases[fragmentIndex];
                var materialBase = bases[materialBaseOffset + fragmentIndex];
                var lastLocal = Math.Max(geometry.Materials.Length - 1, 0);
                for (var vertex = 0; vertex < faceSlots.Length; vertex++)
                {
                    var cellSlot = materialBase + Math.Min((int)faceSlots[vertex], lastLocal);
                    var canonical = (uint)cellSlot < (uint)materialTotal ? canonicalSlots[cellSlot] : -1;
                    var slot = canonical >= 0 ? slotByCanonical[canonical] : (byte)0;
                    var code = canonical >= 0 ? tableCodes[canonical] : WorldMaterialTable.NoCode;
                    var offset = ((vertexBase + vertex) * WorldVertexPacker.Stride) + SlotByte;
                    var codeOffset = offset - SlotByte + WorldVertexPacker.MaterialCodeByteOffset;
                    var writeCode = code != WorldMaterialTable.NoCode
                        && BinaryPrimitives.ReadUInt32LittleEndian(packed.AsSpan(codeOffset)) != code;
                    if (packed[offset] == slot && writeCode == false)
                    {
                        continue;
                    }

                    if (shared == true && copied == false)
                    {
                        var copy = RentOrAllocatePacked(pool, vertexTotal, ref pooledBytes);
                        Buffer.BlockCopy(previousPacked, 0, copy, 0, vertexTotal * WorldVertexPacker.Stride);
                        packed = copy;
                        copied = true;
                    }

                    packed[offset] = slot;
                    if (writeCode)
                    {
                        BinaryPrimitives.WriteUInt32LittleEndian(packed.AsSpan(codeOffset), code);
                    }
                }
            }

            return packed;
        }

        /// <summary>A/B switch for <see cref="BakeStaticTint"/> (LIBFOPSLOP_STATIC_TINT_BAKE=0 turns it off).</summary>
        internal static bool StaticTintBakeEnabled { get; set; } = Environment.GetEnvironmentVariable("LIBFOPSLOP_STATIC_TINT_BAKE") != "0";

        /// <summary>
        /// Static cells only: moves a legacy face's RGB tint into its vertex colours and leaves the material white.
        /// The world shader multiplies uMaterialColor by vColor in every colour path, so the product is unchanged,
        /// and faces that differ only in tint then share one canonical material, one batch and one draw. Alpha
        /// stays on the material: alpha mode, the transparent lists and the auto-mask gates read it. Linear PBR
        /// factors and water keep their uniform (8-bit vertex colour would band linear factors).
        /// </summary>
        internal static void BakeStaticTint(List<WorldVertex> vertices, List<WorldSurfaceMaterial> materials)
        {
            // W = 1 marks a baked slot, so a black tint is not mistaken for an untouched one.
            Vector4[]? tints = null;
            for (var slot = 0; slot < materials.Count; slot++)
            {
                var material = materials[slot];
                if (CanBakeStaticTint(material) == false)
                {
                    continue;
                }

                tints ??= new Vector4[materials.Count];
                tints[slot] = new Vector4(material.Color.X, material.Color.Y, material.Color.Z, 1f);
                materials[slot] = material.WithBakedTint();
            }

            if (tints is null)
            {
                return;
            }

            foreach (ref var vertex in CollectionsMarshal.AsSpan(vertices))
            {
                var slot = vertex.MaterialSlot;
                if ((uint)slot >= (uint)tints.Length || tints[slot].W == 0f)
                {
                    continue;
                }

                var tint = tints[slot];
                vertex = vertex with { Color = new Vector4(vertex.Color.X * tint.X, vertex.Color.Y * tint.Y, vertex.Color.Z * tint.Z, vertex.Color.W) };
            }
        }

        internal static bool CanBakeStaticTint(WorldSurfaceMaterial material)
        {
            var color = material.Color;
            return (color.X != 1f || color.Y != 1f || color.Z != 1f)
                && float.IsFinite(color.X) && float.IsFinite(color.Y) && float.IsFinite(color.Z)
                && color.X >= 0f && color.Y >= 0f && color.Z >= 0f
                && color.X <= 1f && color.Y <= 1f && color.Z <= 1f
                && material.ColorFactorsAreLinear == false
                && material.IsWater == false
                && material.WaterExclusion == false;
        }

        private static bool CanBakeLegacyTextureTransform(WorldSurfaceMaterial material, bool isTerrain)
        {
            return material.TextureTransformBaked == false
                && material.TextureCoordinateSet == 0
                && material.FlipTextureInputV == false
                && material.UsesCenteredTextureTransform
                && material.TextureAnimation is null
                && material.NormalTextureId == Guid.Empty
                && material.SpecularTextureId == Guid.Empty
                && material.PbrMetallicRoughnessTextureId == Guid.Empty
                && material.PbrEmissiveTextureId == Guid.Empty
                && material.OcclusionTextureId == Guid.Empty
                && material.PlanarMapping == false
                && material.IsWater == false
                && material.WaterExclusion == false
                && isTerrain == false;
        }

        private static void BakeLegacyTextureTransformVertices(
            List<WorldVertex> vertices,
            int firstVertex,
            int firstMaterialSlot,
            WorldTextureTransform?[] transforms)
        {
            foreach (ref var vertex in CollectionsMarshal.AsSpan(vertices)[firstVertex..])
            {
                var face = vertex.MaterialSlot - firstMaterialSlot;
                if ((uint)face >= (uint)transforms.Length || transforms[face] is not { } transform)
                {
                    continue;
                }

                vertex = vertex with
                {
                    TextureCoordinate = transform.Apply(vertex.TextureCoordinate),
                    TextureCoordinate1 = vertex.TextureCoordinate,
                };
            }
        }

        /// <summary>
        /// A worn dynamic vertex (render axes, region space) brought into its wearer's root frame, as the dynamic mesh
        /// stores worn flexible/glTF-animated prims; a degenerate normal is kept.
        /// </summary>
        internal static (Vector3 Position, Vector3 Normal) ToAvatarLocal(Vector3 position, Vector3 normal, Matrix4x4 inverseRoot)
        {
            var local = Vector3.Transform(WorldSkinPalette.ToSecondLife(position), inverseRoot);
            var localNormal = Vector3.TransformNormal(WorldSkinPalette.ToSecondLife(normal), inverseRoot);
            return (
                SecondLifeCoordinates.ToRenderPosition(local),
                localNormal.LengthSquared() > 0.000001f
                    ? Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(localNormal))
                    : normal);
        }

        internal static void ApplyPlanarMapping(List<WorldVertex> vertices, int firstVertex, WorldSceneObject worldObject, Matrix4x4 transform, IReadOnlyList<WorldSurfaceMaterial> materials, int firstMaterialSlot)
        {
            var anyPlanar = false;
            for (var index = 0; index < materials.Count && anyPlanar == false; index++)
            {
                anyPlanar = materials[index].PlanarMapping;
            }

            if (anyPlanar == false || Matrix4x4.Invert(transform, out var inverse) == false)
            {
                return;
            }

            var normalToLocal = Matrix4x4.Transpose(transform);
            foreach (ref var vertex in CollectionsMarshal.AsSpan(vertices)[firstVertex..])
            {
                var face = vertex.MaterialSlot - firstMaterialSlot;
                if (face < 0 || face >= materials.Count || materials[face].PlanarMapping == false)
                {
                    continue;
                }

                var position = Vector3.Transform(new Vector3(vertex.Position.X, -vertex.Position.Z, vertex.Position.Y), inverse) * worldObject.Scale;
                var normal = Vector3.Normalize(Vector3.TransformNormal(new Vector3(vertex.Normal.X, -vertex.Normal.Z, vertex.Normal.Y), normalToLocal));
                var binormal = MathF.Abs(normal.X) >= 0.5f
                    ? new Vector3(0, normal.X < 0 ? -1 : 1, 0)
                    : new Vector3(normal.Y > 0 ? -1 : 1, 0, 0);
                var tangent = Vector3.Cross(binormal, normal);
                vertex = vertex with { TextureCoordinate = new Vector2(0.5f + 2 * Vector3.Dot(binormal, position), 0.5f - 2 * Vector3.Dot(tangent, position)) };
            }
        }

        // These per-prim passes write through the list's backing span: the List indexer copies the 108-byte
        // vertex out and back in, and they run over every vertex of every prim in a build.
        private static void SetMaterialSlot(List<WorldVertex> vertices, int firstVertex, int materialSlot)
        {
            foreach (ref var vertex in CollectionsMarshal.AsSpan(vertices)[firstVertex..])
            {
                vertex = vertex with { MaterialSlot = materialSlot };
            }
        }

        private static void SetObjectId(List<WorldVertex> vertices, int firstVertex, Guid objectId)
        {
            foreach (ref var vertex in CollectionsMarshal.AsSpan(vertices)[firstVertex..])
            {
                vertex = vertex with { ObjectId = objectId };
            }
        }

        private static void SetModelObjectId(List<WorldVertex> vertices, int firstVertex, Guid objectId)
        {
            foreach (ref var vertex in CollectionsMarshal.AsSpan(vertices)[firstVertex..])
            {
                vertex = vertex with { ModelObjectId = objectId };
            }
        }

        private static bool HasCompatibleTerrainPatch(
            IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> terrain,
            int patchX,
            int patchY,
            int size)
        {
            return terrain.TryGetValue((patchX, patchY), out var neighbor) == true && neighbor.Size == size;
        }

        private static int[] BuildTerrainCoordinates(int maximum, int detailStep)
        {
            var count = maximum / detailStep + 1;
            if ((count - 1) * detailStep != maximum)
            {
                count++;
            }

            var coordinates = new int[count];
            var index = 0;
            for (var coordinate = 0; coordinate <= maximum; coordinate += detailStep)
            {
                coordinates[index++] = coordinate;
            }

            if (index < count)
            {
                coordinates[index] = maximum;
            }

            return coordinates;
        }

        /// <summary>
        /// Terrain render stride for a patch at <paramref name="distance"/> metres from the camera.
        /// Ports LLPatchVertexArray's render-level table with DEFAULT_DELTA_ANGLE 0.15 over one
        /// metre per grid (llsurfacepatch.cpp:1015-1054): <c>trunc(0.15 * distance)</c> of 0-3
        /// keeps the 1 m grid, 4-7 halves it, and 8+ quarters it. The 4 m cap is deliberate: our
        /// patch builder stitches shared edges only at equal steps, so the viewer's 8/16 m strides
        /// would open T-junction seams until edge stitching is added.
        /// </summary>
        internal static int TerrainDetailStepForDistance(float distance)
        {
            // 4 / 0.15 = 26.67 m, 8 / 0.15 = 53.33 m.
            if (float.IsFinite(distance) == false || distance < 4f / 0.15f)
            {
                return 1;
            }

            if (distance < 8f / 0.15f)
            {
                return 2;
            }

            return 4;
        }

        /// <summary>Value comparison for terrain materials; record equality compares their arrays by reference.</summary>
        private static bool TerrainMaterialsEqual(WorldTerrainMaterial left, WorldTerrainMaterial right)
        {
            // Height bands are baked into each vertex's composition (WorldTerrainComposition), so regions that share
            // detail assets share one slot and one draw whatever their bands.
            return left.LegacyTextureIds.SequenceEqual(right.LegacyTextureIds)
                && left.PbrMaterials.SequenceEqual(right.PbrMaterials);
        }

        /// <summary>
        /// Builds the material slot for one region's terrain. Any ready detail texture selects legacy
        /// texture terrain; otherwise the swatches render as GLTF materials through a per-material atlas
        /// (LLTerrainMaterials::getMaterialType). Each atlas is registered in <paramref name="atlases"/> so
        /// the shared texture overlay can resolve it.
        /// </summary>
        private static MaterialSlot CreateTerrainMaterialSlot(
            WorldTerrainMaterial material,
            IReadOnlyDictionary<Guid, WorldTextureAsset> textures,
            List<WorldTextureAsset> atlases)
        {
            var legacyTextureIds = material.LegacyTextureIds.Take(4).ToArray();
            WorldTerrainPbrLayers? pbr = null;
            if (legacyTextureIds.Any(id => id != Guid.Empty && textures.ContainsKey(id)) == false)
            {
                pbr = WorldTerrainPbrAtlas.Build(material.PbrMaterials, textures, out var builtAtlases);
                if (pbr is not null)
                {
                    atlases.AddRange(builtAtlases);
                }
            }

            return new MaterialSlot(
                new WorldSurfaceMaterial { Color = Vector4.One },
                true,
                pbr is null
                    ? legacyTextureIds
                    : [pbr.BaseColorAtlasId, pbr.NormalAtlasId, pbr.MetallicRoughnessAtlasId, pbr.EmissiveAtlasId])
            {
                TerrainPbr = pbr,
            };
        }

        /// <summary>
        /// Adds every connected region's water at its own height, then fills the 256 m grid cells around
        /// the camera that no connected region owns at the agent region's height. The viewer activates each
        /// connected region's water object and creates hole water at the agent height where no region
        /// exists (LLWorld::updateWaterObjects, llworld.cpp:945-1005); each simulator's height comes from
        /// LLViewerRegion::getWaterHeight.
        /// </summary>
        private static void AddWaterBodies(
            List<WorldVertex> vertices,
            List<uint> indices,
            IReadOnlyList<WorldWaterBody> bodies,
            float? agentWaterHeight,
            Vector3 cameraPosition,
            float drawDistance,
            int materialSlot)
        {
            foreach (var body in bodies)
            {
                if (body.MaximumX <= body.MinimumX || body.MaximumY <= body.MinimumY)
                {
                    continue;
                }

                AddWaterQuad(vertices, indices, body.MinimumX, body.MinimumY, body.MaximumX, body.MaximumY, body.Height, materialSlot);
            }

            if (agentWaterHeight is not { } holeWaterHeight)
            {
                return;
            }

            // The viewer fills a 256 m (512 m for long far clips) box around the agent region; mirror that
            // ring around the camera and skip the cells a connected region already covers.
            var range = drawDistance > 256f ? 512f : 256f;
            var extent = range + 32f;
            var minimumX = MathF.Floor((cameraPosition.X - extent) / 256f) * 256f;
            var minimumY = MathF.Floor((cameraPosition.Y - extent) / 256f) * 256f;
            var maximumX = cameraPosition.X + extent;
            var maximumY = cameraPosition.Y + extent;
            // Grow the hole box over every connected region so the edge water below never lies
            // under a region's own water (coplanar at the usual 20 m and would z-fight).
            foreach (var body in bodies)
            {
                if (body.MaximumX <= body.MinimumX || body.MaximumY <= body.MinimumY)
                {
                    continue;
                }

                minimumX = MathF.Min(minimumX, MathF.Floor(body.MinimumX / 256f) * 256f);
                minimumY = MathF.Min(minimumY, MathF.Floor(body.MinimumY / 256f) * 256f);
                maximumX = MathF.Max(maximumX, body.MaximumX - 1f);
                maximumY = MathF.Max(maximumY, body.MaximumY - 1f);
            }

            var boxMaximumX = minimumX;
            var boxMaximumY = minimumY;
            for (var x = minimumX; x <= maximumX; x += 256f)
            {
                boxMaximumX = x + 256f;
                for (var y = minimumY; y <= maximumY; y += 256f)
                {
                    boxMaximumY = y + 256f;
                    var covered = false;
                    foreach (var body in bodies)
                    {
                        if (x >= body.MinimumX && x < body.MaximumX
                            && y >= body.MinimumY && y < body.MaximumY)
                        {
                            covered = true;
                            break;
                        }
                    }

                    if (covered == false)
                    {
                        AddWaterQuad(vertices, indices, x, y, x + 256f, y + 256f, holeWaterHeight, materialSlot);
                    }
                }
            }

            AddEdgeWater(vertices, indices, minimumX, minimumY, boxMaximumX, boxMaximumY, range, holeWaterHeight, materialSlot);
        }

        /// <summary>
        /// LLWorld::updateWaterObjects' eight edge water objects (llworld.cpp:1007-1037): four sides and
        /// four corners around the hole-water box, each stretched 2048 m toward the horizon past the
        /// official <c>512 - range</c> boundary band, at the agent region's water height. Without them
        /// the sea ends in a square edge seen from altitude.
        /// </summary>
        internal static void AddEdgeWater(
            List<WorldVertex> vertices,
            List<uint> indices,
            float boxMinimumX,
            float boxMinimumY,
            float boxMaximumX,
            float boxMaximumY,
            float range,
            float height,
            int materialSlot)
        {
            if (boxMaximumX <= boxMinimumX || boxMaximumY <= boxMinimumY)
            {
                return;
            }

            var reach = (512f - range) + 2048f;
            ReadOnlySpan<float> xs = [boxMinimumX - reach, boxMinimumX, boxMaximumX, boxMaximumX + reach];
            ReadOnlySpan<float> ys = [boxMinimumY - reach, boxMinimumY, boxMaximumY, boxMaximumY + reach];
            for (var column = 0; column < 3; column++)
            {
                for (var row = 0; row < 3; row++)
                {
                    if (column == 1 && row == 1)
                    {
                        // The box itself holds region and hole water.
                        continue;
                    }

                    AddWaterQuad(vertices, indices, xs[column], ys[row], xs[column + 1], ys[row + 1], height, materialSlot);
                }
            }
        }

        private static void AddWaterQuad(
            List<WorldVertex> vertices,
            List<uint> indices,
            float minimumX,
            float minimumY,
            float maximumX,
            float maximumY,
            float height,
            int materialSlot)
        {
            var first = checked((uint)vertices.Count);
            AddWaterVertex(vertices, new Vector3(minimumX, minimumY, height), materialSlot);
            AddWaterVertex(vertices, new Vector3(maximumX, minimumY, height), materialSlot);
            AddWaterVertex(vertices, new Vector3(maximumX, maximumY, height), materialSlot);
            AddWaterVertex(vertices, new Vector3(minimumX, maximumY, height), materialSlot);
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
            indices.Add(first);
            indices.Add(first + 2);
            indices.Add(first + 3);
        }

        private static void AddWaterVertex(List<WorldVertex> vertices, Vector3 position, int materialSlot)
        {
            vertices.Add(new WorldVertex(
                SecondLifeCoordinates.ToRenderPosition(position),
                SecondLifeCoordinates.ToRenderDirection(Vector3.UnitZ),
                new Vector2(position.X / 8f, position.Y / 8f),
                Vector4.One)
            {
                MaterialSlot = materialSlot,
            });
        }

        private static void AddCheckerboard(List<WorldVertex> vertices, List<uint> indices, Vector3 center)
        {
            const int cells = 8;
            const float cellSize = 2f;
            var start = center - new Vector3(cells * cellSize / 2f, cells * cellSize / 2f, center.Z - 0.05f);
            for (var y = 0; y < cells; y++)
            {
                for (var x = 0; x < cells; x++)
                {
                    var x0 = start.X + x * cellSize;
                    var y0 = start.Y + y * cellSize;
                    var x1 = x0 + cellSize;
                    var y1 = y0 + cellSize;
                    var textureOffset = new Vector2(x & 1, y & 1);
                    AddQuad(
                        vertices,
                        indices,
                        new Vector3(x0, y0, start.Z),
                        new Vector3(x1, y0, start.Z),
                        new Vector3(x1, y1, start.Z),
                        new Vector3(x0, y1, start.Z),
                        Vector3.UnitZ,
                        Vector4.One,
                        textureOffset);
                }
            }
        }

        private static void AddBox(List<WorldVertex> vertices, List<uint> indices, Matrix4x4 transform, Vector4 color)
        {
            var corners = new[]
            {
                new Vector3(-0.5f, -0.5f, -0.5f), new Vector3(0.5f, -0.5f, -0.5f),
                new Vector3(0.5f, 0.5f, -0.5f), new Vector3(-0.5f, 0.5f, -0.5f),
                new Vector3(-0.5f, -0.5f, 0.5f), new Vector3(0.5f, -0.5f, 0.5f),
                new Vector3(0.5f, 0.5f, 0.5f), new Vector3(-0.5f, 0.5f, 0.5f),
            };
            var faces = new[]
            {
                (0, 3, 2, 1, -Vector3.UnitZ), (4, 5, 6, 7, Vector3.UnitZ),
                (0, 1, 5, 4, -Vector3.UnitY), (3, 7, 6, 2, Vector3.UnitY),
                (0, 4, 7, 3, -Vector3.UnitX), (1, 2, 6, 5, Vector3.UnitX),
            };

            foreach (var (a, b, c, d, normal) in faces)
            {
                AddTransformedQuad(vertices, indices, corners[a], corners[b], corners[c], corners[d], normal, transform, color);
            }
        }

        private static void AddCylinder(List<WorldVertex> vertices, List<uint> indices, Matrix4x4 transform, Vector4 color)
        {
            const int segments = 12;
            for (var segment = 0; segment < segments; segment++)
            {
                var angle0 = segment * MathF.Tau / segments;
                var angle1 = (segment + 1) * MathF.Tau / segments;
                var p0 = new Vector3(MathF.Cos(angle0) * 0.5f, MathF.Sin(angle0) * 0.5f, -0.5f);
                var p1 = new Vector3(MathF.Cos(angle1) * 0.5f, MathF.Sin(angle1) * 0.5f, -0.5f);
                var p2 = p1 with { Z = 0.5f };
                var p3 = p0 with { Z = 0.5f };
                var normal = Vector3.Normalize(new Vector3(p0.X + p1.X, p0.Y + p1.Y, 0));
                AddTransformedQuad(vertices, indices, p0, p1, p2, p3, normal, transform, color);
                AddTransformedTriangle(vertices, indices, Vector3.Zero with { Z = -0.5f }, p1, p0, -Vector3.UnitZ, transform, color);
                AddTransformedTriangle(vertices, indices, Vector3.Zero with { Z = 0.5f }, p3, p2, Vector3.UnitZ, transform, color);
            }
        }

        private static void AddSphere(List<WorldVertex> vertices, List<uint> indices, Matrix4x4 transform, Vector4 color)
        {
            const int rings = 8;
            const int segments = 12;
            var firstVertex = checked((uint)vertices.Count);
            for (var ring = 0; ring <= rings; ring++)
            {
                var latitude = -MathF.PI / 2 + ring * MathF.PI / rings;
                var z = MathF.Sin(latitude) * 0.5f;
                var radius = MathF.Cos(latitude) * 0.5f;
                for (var segment = 0; segment <= segments; segment++)
                {
                    var longitude = segment * MathF.Tau / segments;
                    var local = new Vector3(MathF.Cos(longitude) * radius, MathF.Sin(longitude) * radius, z);
                    AddTransformedVertex(vertices, local, Vector3.Normalize(local), new Vector2(-1, -1), transform, color);
                }
            }

            for (var ring = 0; ring < rings; ring++)
            {
                for (var segment = 0; segment < segments; segment++)
                {
                    var a = firstVertex + checked((uint)(ring * (segments + 1) + segment));
                    var b = a + 1;
                    var c = a + checked((uint)(segments + 1));
                    var d = c + 1;
                    indices.Add(a);
                    indices.Add(b);
                    indices.Add(d);
                    indices.Add(a);
                    indices.Add(d);
                    indices.Add(c);
                }
            }
        }

        private static void AddTransformedQuad(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            Vector3 d,
            Vector3 normal,
            Matrix4x4 transform,
            Vector4 color)
        {
            var first = checked((uint)vertices.Count);
            AddTransformedVertex(vertices, a, normal, new Vector2(-1, -1), transform, color);
            AddTransformedVertex(vertices, b, normal, new Vector2(-1, -1), transform, color);
            AddTransformedVertex(vertices, c, normal, new Vector2(-1, -1), transform, color);
            AddTransformedVertex(vertices, d, normal, new Vector2(-1, -1), transform, color);
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
            indices.Add(first);
            indices.Add(first + 2);
            indices.Add(first + 3);
        }

        private static void AddTransformedTriangle(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            Vector3 normal,
            Matrix4x4 transform,
            Vector4 color)
        {
            var first = checked((uint)vertices.Count);
            AddTransformedVertex(vertices, a, normal, new Vector2(-1, -1), transform, color);
            AddTransformedVertex(vertices, b, normal, new Vector2(-1, -1), transform, color);
            AddTransformedVertex(vertices, c, normal, new Vector2(-1, -1), transform, color);
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
        }

        private static void AddTransformedVertex(
            List<WorldVertex> vertices,
            Vector3 position,
            Vector3 normal,
            Vector2 textureCoordinate,
            Matrix4x4 transform,
            Vector4 color)
        {
            var scenePosition = Vector3.Transform(position, transform);
            var sceneNormal = Vector3.Normalize(Vector3.TransformNormal(normal, transform));
            vertices.Add(new WorldVertex(
                SecondLifeCoordinates.ToRenderPosition(scenePosition),
                Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(sceneNormal)),
                textureCoordinate,
                color));
        }

        private static void AddQuad(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            Vector3 d,
            Vector3 normal,
            Vector4 color,
            Vector2 textureOffset)
        {
            var first = checked((uint)vertices.Count);
            vertices.Add(new WorldVertex(SecondLifeCoordinates.ToRenderPosition(a), SecondLifeCoordinates.ToRenderDirection(normal), textureOffset, color));
            vertices.Add(new WorldVertex(SecondLifeCoordinates.ToRenderPosition(b), SecondLifeCoordinates.ToRenderDirection(normal), textureOffset + Vector2.UnitX, color));
            vertices.Add(new WorldVertex(SecondLifeCoordinates.ToRenderPosition(c), SecondLifeCoordinates.ToRenderDirection(normal), textureOffset + Vector2.One, color));
            vertices.Add(new WorldVertex(SecondLifeCoordinates.ToRenderPosition(d), SecondLifeCoordinates.ToRenderDirection(normal), textureOffset + Vector2.UnitY, color));
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
            indices.Add(first);
            indices.Add(first + 2);
            indices.Add(first + 3);
        }

        /// <summary>pipeline.cpp RenderLocalLightCount: local lights kept as per-frame selection candidates.</summary>
        internal const int LocalLightCandidateLimit = 256;

        private readonly record struct WorldPointLightCandidate(WorldPointLight Light, float DistanceSquared);

        private readonly record struct WorldReflectionProbeCandidate(WorldReflectionProbe Probe, float DistanceSquared);

        private readonly record struct WorldSpotLightCandidate(WorldSpotLight Light, float DistanceSquared);

        private sealed record MaterialSlot(
            WorldSurfaceMaterial Material,
            bool IsTerrain,
            IReadOnlyList<Guid> TerrainTextureIds)
        {
            public WorldTerrainPbrLayers? TerrainPbr { get; init; }

            /// <summary>Texture-entry index this slot renders, or -1 for terrain/water/synthetic slots.</summary>
            public int FaceIndex { get; init; } = -1;

            /// <summary>The slot's face may auto alpha-mask (see <see cref="WorldDrawBatch.AllowAutoMask"/>).</summary>
            public bool AllowAutoMask { get; init; }
        }

        /// <summary>
        /// Maps each material slot to a canonical slot index (identical materials collapse to the
        /// first occurrence), marks which slots blend, and returns the canonical MaterialSlot per
        /// canonical index. Shared by BuildBatchSet and the fragment-based cell assembler so both
        /// group faces identically.
        /// </summary>
        private static (int[] Canonical, bool[] Blend, MaterialSlot[] CanonicalSlots) CanonicalizeMaterialSlots(
            IReadOnlyList<MaterialSlot> slots)
        {
            var canonicalSlots = new int[slots.Count];
            var blendSlots = new bool[slots.Count];
            var canonicalSlotTable = new MaterialSlot[slots.Count];
            // Most slots collapse onto the few distinct materials; pre-sizing this dictionary to
            // slots.Count reserved megabytes of BatchKey entries for a handful of canonical keys.
            var canonicalLookup = new Dictionary<BatchKey, int>();
            for (var slotIndex = 0; slotIndex < slots.Count; slotIndex++)
            {
                var slot = slots[slotIndex];
                blendSlots[slotIndex] = slot.Material.AlphaMode == WorldAlphaMode.Blend;
                // Identical materials collapse to one canonical slot. Model-space slots then merge all
                // of one object's same-material faces into a single model batch, which is drawn with one
                // transform. World-space slots also merge by material but are further split into
                // BlendSortBucketSize spatial sort buckets, so alpha sorting stays local instead of
                // costing one draw call per face.
                var key = new BatchKey(
                    slot.Material,
                    slot.IsTerrain,
                    // Height bands live in each terrain vertex's composition, so regions that share detail
                    // textures share a batch.
                    string.Join(";", slot.TerrainTextureIds),
                    -1,
                    Guid.Empty,
                    // Rigged/animesh faces never auto-mask, so they must not share a batch (and its
                    // in-place alpha refresh) with otherwise identical static-shaped faces.
                    slot.AllowAutoMask);
                if (canonicalLookup.TryGetValue(key, out var canonical) == false)
                {
                    canonical = slotIndex;
                    canonicalLookup[key] = canonical;
                    canonicalSlotTable[canonical] = slot;
                }

                canonicalSlots[slotIndex] = canonical;
            }

            return (canonicalSlots, blendSlots, canonicalSlotTable);
        }

        private readonly record struct BatchRunRef(int FragmentIndex, int RunIndex);

        private readonly record struct BatchKey(
            WorldSurfaceMaterial Material,
            bool IsTerrain,
            string TerrainTextureKey,
            int TransparentIdentity,
            Guid ModelObjectId,
            bool AllowAutoMask);

        private readonly struct HashedMaterial(int hash, WorldSurfaceMaterial material)
        {
            public int Hash { get; } = hash;

            public WorldSurfaceMaterial Material { get; } = material;
        }

        private sealed class HashedMaterialComparer : IEqualityComparer<HashedMaterial>
        {
            public static readonly HashedMaterialComparer Instance = new();

            public bool Equals(HashedMaterial x, HashedMaterial y)
            {
                if (x.Hash != y.Hash)
                {
                    return false;
                }

                if (ReferenceEquals(x.Material, y.Material) == true)
                {
                    return true;
                }

                return x.Material.Equals(y.Material);
            }

            public int GetHashCode(HashedMaterial obj) => obj.Hash;
        }

        private sealed class BatchAccumulator(MaterialSlot slot, Guid modelObjectId)
        {
            public MaterialSlot Slot { get; } = slot;

            public Guid ModelObjectId { get; } = modelObjectId;

            /// <summary>Index in the build's creation-order group list, recorded per triangle in the first pass.</summary>
            public int GroupIndex { get; set; }

            /// <summary>Static cell this group belongs to (-1 for terrain/water/non-cell builds).</summary>
            public int Cell { get; init; } = -1;

            /// <summary>Canonical material index (static cell assembly only).</summary>
            public int Canonical { get; set; } = -1;

            /// <summary>
            /// Layer-merge key ordinal (static cell assembly): groups whose canonical materials differ only in the base
            /// texture share it and are ordered next to each other; <see cref="int.MaxValue"/> when not mergeable.
            /// </summary>
            public int MergeKey { get; set; } = int.MaxValue;

            /// <summary>Base texture edge length × 2 + 1 for alpha (BC3) when known, 0 when not; one array page shape each.</summary>
            public int MergeShape { get; set; }

            /// <summary>Number of indices in this batch, counted by the batching first pass.</summary>
            public int IndexCount { get; set; }

            /// <summary>Where this batch's indices start in the final sorted index array.</summary>
            public int WriteStart { get; set; }

            /// <summary>How many indices the second pass has written for this batch.</summary>
            public int WriteCursor { get; set; }

            /// <summary>Fragment runs merged into this batch (fragment cell assembly only).</summary>
            public List<BatchRunRef>? RunRefs { get; set; }

            public Vector3 PositionSum { get; set; }

            public int PositionCount { get; set; }

            public Vector3 Minimum { get; private set; } = new(float.PositiveInfinity);

            public Vector3 Maximum { get; private set; } = new(float.NegativeInfinity);

            public Vector3 Center => PositionCount == 0 ? Vector3.Zero : PositionSum / PositionCount;

            /// <summary>
            /// Accumulates the vertex while indices are grouped, so the batch bounds no longer need a
            /// second pass over every index. The AABB half-diagonal is a conservative sphere radius.
            /// </summary>
            public void Include(Vector3 position)
            {
                PositionSum += position;
                PositionCount++;
                Minimum = Vector3.Min(Minimum, position);
                Maximum = Vector3.Max(Maximum, position);
            }

            /// <summary>Merges a precomputed fragment run's centroid sum and AABB.</summary>
            public void IncludeRun(Vector3 positionSum, int positionCount, Vector3 minimum, Vector3 maximum)
            {
                PositionSum += positionSum;
                PositionCount += positionCount;
                Minimum = Vector3.Min(Minimum, minimum);
                Maximum = Vector3.Max(Maximum, maximum);
            }

            public float BoundingRadius
            {
                get
                {
                    if (PositionCount == 0)
                    {
                        return 0;
                    }

                    var center = Center;
                    var x = MathF.Max(MathF.Abs(Minimum.X - center.X), MathF.Abs(Maximum.X - center.X));
                    var y = MathF.Max(MathF.Abs(Minimum.Y - center.Y), MathF.Abs(Maximum.Y - center.Y));
                    var z = MathF.Max(MathF.Abs(Minimum.Z - center.Z), MathF.Abs(Maximum.Z - center.Z));
                    return MathF.Sqrt(x * x + y * y + z * z);
                }
            }
        }

        /// <summary>
        /// The official projector frustum (LLPipeline::setupSpotLight): the near plane sits half the prim's depth
        /// ahead of its centre, the origin is pulled back so the frustum spans the prim's height at the given
        /// vertical fov, near = that pull-back, far = 1.5*radius + pull-back - depth, aspect = width/height.
        /// <see cref="WorldSpotLight.ProjectorRange"/> is far - near (proj_range).
        /// </summary>
        /// <summary>Adds the light an object gives off: a projector with a texture, a point light without.</summary>
        /// <param name="transform">Of the object in the world, with its scale.</param>
        internal static void AddLight(WorldSceneObject worldObject, Matrix4x4 transform, List<WorldPointLight> points, List<WorldSpotLight> spots)
        {
            if (worldObject.Light is not { } light)
            {
                return;
            }

            if (worldObject.LightImage is { } lightImage && lightImage.TextureId != Guid.Empty)
            {
                spots.Add(CreateSpotLight(transform.Translation, transform, light, lightImage) with
                {
                    ObjectId = worldObject.Id,
                    IsMoving = worldObject.IsMoving,
                    IsAttachment = worldObject.AttachmentPoint != 0,
                });
                return;
            }

            points.Add(new WorldPointLight(
                SecondLifeCoordinates.ToRenderPosition(transform.Translation),
                light.Color,
                light.Radius,
                light.Cutoff,
                light.Falloff)
            {
                ObjectId = worldObject.Id,
                IsMoving = worldObject.IsMoving,
                IsAttachment = worldObject.AttachmentPoint != 0,
            });
        }

        internal static WorldSpotLight CreateSpotLight(Vector3 worldPosition, Matrix4x4 transform, WorldLocalLight light, WorldLightImageParameters lightImage)
        {
            var decomposed = Matrix4x4.Decompose(transform, out var scale, out var decomposedRotation, out _);
            var rotation = decomposed == true ? decomposedRotation : Quaternion.Identity;
            var renderPosition = SecondLifeCoordinates.ToRenderPosition(worldPosition);
            var direction = Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(-Vector3.UnitZ, rotation)));
            var up = Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(Vector3.UnitY, rotation)));
            var fov = Math.Clamp(lightImage.Parameters.X, 0.1f, MathF.PI - 0.1f);
            var width = MathF.Max(MathF.Abs(scale.X), 0.01f);
            var height = MathF.Max(MathF.Abs(scale.Y), 0.01f);
            var depth = MathF.Abs(scale.Z);
            var pullBack = height * 0.5f / MathF.Tan(fov * 0.5f);
            var nearPlane = renderPosition + direction * (depth * 0.5f);
            var origin = nearPlane - direction * pullBack;
            var near = MathF.Max(pullBack, 0.01f);
            var far = MathF.Max(light.Radius * 1.5f + pullBack - depth, near + 0.01f);
            var view = Matrix4x4.CreateLookAt(origin, origin + direction, up);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(fov, width / height, near, far);
            var bias = Matrix4x4.CreateScale(0.5f, -0.5f, 0.5f) * Matrix4x4.CreateTranslation(0.5f, 0.5f, 0.5f);
            var viewProjection = view * projection;
            return new WorldSpotLight(
                renderPosition,
                light.Color,
                direction,
                lightImage.TextureId,
                viewProjection * bias,
                viewProjection,
                light.Radius,
                light.Cutoff,
                light.Falloff,
                Math.Clamp(MathF.Cos(fov * 0.5f), 0.01f, 0.9f),
                lightImage.Parameters.Y,
                lightImage.Parameters.Z,
                far - near);
        }

        private static float HorizontalDistanceSquared(Vector3 left, Vector3 right)
        {
            var x = left.X - right.X;
            var y = left.Y - right.Y;
            return x * x + y * y;
        }

        /// <summary>
        /// Draw-distance cull by the object's bounding sphere rather than its origin: an object is culled
        /// only when its horizontal distance minus half its scale diagonal exceeds the draw distance, so a
        /// large building whose origin lies just past the far clip still draws (the official viewer
        /// culls spatial-group bounds, not origins). The square root runs only for objects already past
        /// the origin test.
        /// </summary>
        internal static bool IsBeyondDrawDistance(Vector3 cameraPosition, Vector3 worldPosition, Vector3 scale, float maximumDistanceSquared)
        {
            var distanceSquared = HorizontalDistanceSquared(cameraPosition, worldPosition);
            if (distanceSquared <= maximumDistanceSquared)
            {
                return false;
            }

            var reach = MathF.Sqrt(maximumDistanceSquared) + (0.5f * scale.Length());
            return distanceSquared > reach * reach;
        }
    }
}
