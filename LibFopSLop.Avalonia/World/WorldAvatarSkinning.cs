using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Up to four skin influences for one avatar overlay vertex. <see cref="Joints"/> index the palette range that starts at the
    /// owning batch's <see cref="WorldDrawBatch.SkinBase"/>; <see cref="Weights"/> are normalized by their sum, as LLSkinningUtil does.
    /// </summary>
    public readonly record struct WorldVertexSkin(Vector4 Joints, Vector4 Weights)
    {
        public static WorldVertexSkin Single(int joint)
        {
            return new WorldVertexSkin(new Vector4(joint, 0, 0, 0), new Vector4(1, 0, 0, 0));
        }
    }

    /// <summary>Reusable buffers for <see cref="WorldSkinPalette.ResolveAlongRay"/>; one per overlay, single-threaded.</summary>
    internal sealed class WorldSkinResolveScratch
    {
        /// <summary>Compact resolved vertices: one per distinct vertex the kept batches reference.</summary>
        public WorldVertex[]? Vertices;

        /// <summary>Per source vertex: the resolve generation that last numbered it, and its compact index.</summary>
        public int[]? Stamps;

        public int[]? Remap;

        public int Generation;

        public readonly List<WorldDrawBatch> Batches = [];

        /// <summary>Per compact vertex: its source vertex and the kept batch that skins it (-1 copies it unskinned).</summary>
        public int[] WorkVertices = [];

        public int[] WorkBatches = [];

        public Matrix4x4[] BatchRoots = [];
    }

    public enum WorldSkinSlotKind
    {
        /// <summary>A constant matrix, used for geometry that is already placed relative to its avatar.</summary>
        Fixed,

        /// <summary>One entry of an avatar body palette (LLViewerJointMesh skin joints).</summary>
        Body,

        /// <summary>A rigid attachment prim placed by its attachment joint.</summary>
        Rigid,

        /// <summary>One joint of a rigged mesh attachment palette.</summary>
        Rigged,
    }

    /// <summary>
    /// One avatar-local palette matrix. The overlay assigns slots when it is built; each animation tick only refreshes the
    /// matrices, so animation never rebuilds or re-uploads geometry. <see cref="Fallback"/> is used until a pose arrives.
    /// Rigged attachment slots carry the inverse bind matrix and skeleton bone index so the render frame can
    /// compose the palette directly from the avatar's published skeleton pose instead of the animation tick
    /// precomputing one Matrix4x4 array per rigged attachment.
    /// </summary>
    public readonly record struct WorldSkinSlot(WorldSkinSlotKind Kind, Guid AvatarId, Guid ObjectId, int Index, Matrix4x4 Fallback)
    {
        /// <summary>Skeleton bone index this rigged slot samples, or -1 when the slot has no pose binding.</summary>
        public int BindBoneIndex { get; init; } = -1;

        /// <summary>Mesh inverse-bind matrix multiplied by the posed joint matrix for a rigged slot.</summary>
        public Matrix4x4 InverseBind { get; init; }
    }

    /// <summary>
    /// Where one avatar stands in region space, with the simulator motion that dead-reckons it between updates. Seated
    /// avatars carry their composed seat transform and no motion.
    /// </summary>
    public readonly record struct WorldAvatarRoot(
        Vector3 Position,
        Quaternion Rotation,
        Vector3 Scale,
        Vector3 Velocity,
        Vector3 Acceleration,
        long MotionTimestamp,
        bool Parented)
    {
        public static WorldAvatarRoot Identity { get; } = new(Vector3.Zero, Quaternion.Identity, Vector3.One, Vector3.Zero, Vector3.Zero, 0, false);

        public Matrix4x4 ToMatrix()
        {
            return CreateMatrix(Position, Rotation, Scale);
        }

        public static Matrix4x4 CreateMatrix(Vector3 position, Quaternion rotation, Vector3 scale)
        {
            // Same product as CreateScale(scale) * rotation * CreateTranslation(position), without the two
            // general 4x4 multiplies (the dropped terms are exact zeros).
            return SecondLifeSkeleton.ComposeScaleRotationTranslation(
                scale,
                Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation)),
                position);
        }

        public static WorldAvatarRoot FromObject(WorldSceneObject avatar, IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId)
        {
            ArgumentNullException.ThrowIfNull(avatar);
            ArgumentNullException.ThrowIfNull(objectsByLocalId);

            if (avatar.ParentLocalId == 0 || objectsByLocalId.ContainsKey(avatar.ParentLocalId) == false)
            {
                return new WorldAvatarRoot(
                    ApplyHover(avatar.Position, avatar.AvatarHoverHeight),
                    avatar.Rotation,
                    avatar.Scale,
                    avatar.Velocity,
                    avatar.Acceleration,
                    avatar.MotionTimestamp,
                    false);
            }

            var transform = SecondLifeCoordinates.ResolveObjectTransform(avatar, objectsByLocalId);
            if (Matrix4x4.Decompose(transform, out var scale, out var rotation, out var translation) == false)
            {
                return new WorldAvatarRoot(
                    ApplyHover(transform.Translation, avatar.AvatarHoverHeight),
                    avatar.Rotation,
                    avatar.Scale,
                    Vector3.Zero,
                    Vector3.Zero,
                    0,
                    true);
            }

            // Seated, LLVOAvatar adds the hover offset in the avatar's own frame: pos += getHoverOffset() * drawable
            // rotation (llvoavatar.cpp:4893-4899), so a tilted seat tilts the hover too.
            return new WorldAvatarRoot(
                avatar.AvatarHoverHeight == 0f
                    ? translation
                    : translation + Vector3.Transform(new Vector3(0f, 0f, avatar.AvatarHoverHeight), rotation),
                rotation,
                scale,
                Vector3.Zero,
                Vector3.Zero,
                0,
                true);
        }

        /// <summary>
        /// LLVOAvatar adds the hover offset to the rendered root without changing the position the
        /// simulator or picking uses (llvoavatar.cpp:4803, 4829, 4897). Region Z is up.
        /// </summary>
        private static Vector3 ApplyHover(Vector3 position, float hoverHeight)
        {
            return hoverHeight == 0f ? position : position + new Vector3(0f, 0f, hoverHeight);
        }
    }

    /// <summary>
    /// The palette layout of a skinned overlay mesh. Matrices 0..Roots.Count-1 are avatar root transforms (matrix 0 is an
    /// identity root for geometry already in region space) and are refreshed every frame; the slots follow them and are
    /// refreshed every animation tick.
    /// </summary>
    public sealed record WorldSkinLayout(IReadOnlyList<Guid> Roots, IReadOnlyList<WorldAvatarRoot> RootFallbacks, IReadOnlyList<WorldSkinSlot> Slots)
    {
        /// <summary>Worn particle sources and the root they ride on, so emitters follow the presented avatar every frame.</summary>
        public IReadOnlyDictionary<Guid, int> EmitterRoots { get; init; } = new Dictionary<Guid, int>();

        public int FirstSlot => Roots.Count;

        public int MatrixCount => Roots.Count + Slots.Count;
    }

    /// <summary>
    /// One animation tick of avatar placement: avatar roots, and avatar-local body palettes, attachment transforms and
    /// rigged-mesh palettes. The viewport refreshes the palette texture whenever <see cref="Version"/> changes.
    /// </summary>
    public sealed record WorldAvatarSkinFrame(
        IReadOnlyDictionary<Guid, WorldAvatarRoot> Roots,
        IReadOnlyDictionary<Guid, Matrix4x4[]> BodyPalettes,
        IReadOnlyDictionary<Guid, Matrix4x4> AttachmentTransforms,
        IReadOnlyDictionary<Guid, Matrix4x4[]> AttachmentSkins,
        long Version)
    {
        private static readonly IReadOnlyDictionary<Guid, SecondLifeSkeletonPose> EmptyPoses =
            new Dictionary<Guid, SecondLifeSkeletonPose>();

        /// <summary>
        /// Avatar-local skeleton poses published by the animation tick. Rigged mesh slots compose their
        /// inverse-bind * posed-joint matrix directly from these immutable poses, avoiding a fresh
        /// Matrix4x4[] palette array per rigged attachment per 30 Hz tick.
        /// </summary>
        public IReadOnlyDictionary<Guid, SecondLifeSkeletonPose> Poses { get; init; } = EmptyPoses;

        public static WorldAvatarSkinFrame Empty { get; } = new(
            new Dictionary<Guid, WorldAvatarRoot>(),
            new Dictionary<Guid, Matrix4x4[]>(),
            new Dictionary<Guid, Matrix4x4>(),
            new Dictionary<Guid, Matrix4x4[]>(),
            0);
    }

    /// <summary>
    /// Packs palette matrices into the RGBA32F texture the vertex shader reads. Each matrix takes three texels holding the
    /// columns of a row-vector affine matrix, and a texture row holds a whole number of matrices so none straddles two rows.
    /// </summary>
    public static class WorldSkinPalette
    {
        public const int MatricesPerRow = 340;
        public const int TexelsPerRow = MatricesPerRow * 3;
        public const int FloatsPerMatrix = 12;

        public static int RowsFor(int matrixCount)
        {
            return Math.Max(1, (matrixCount + MatricesPerRow - 1) / MatricesPerRow);
        }

        public static int FloatCountFor(int matrixCount)
        {
            return RowsFor(matrixCount) * TexelsPerRow * 4;
        }

        /// <summary>
        /// Packs one vertex as the viewer's rigged weight attribute does: the integer part is the joint and the fraction its
        /// weight, kept inside (0, 1) so it survives floor/fract. A zero entry is an unused influence.
        /// </summary>
        public static Vector4 Pack(in WorldVertexSkin skin)
        {
            return new Vector4(
                PackInfluence(skin.Joints.X, skin.Weights.X),
                PackInfluence(skin.Joints.Y, skin.Weights.Y),
                PackInfluence(skin.Joints.Z, skin.Weights.Z),
                PackInfluence(skin.Joints.W, skin.Weights.W));
        }

        private static float PackInfluence(float joint, float weight)
        {
            if (weight <= 0 || float.IsFinite(weight) == false || joint < 0)
            {
                return 0;
            }

            return MathF.Floor(joint) + Math.Clamp(weight, 0.001f, 0.999f);
        }

        public static void Write(Span<float> data, int matrixIndex, in Matrix4x4 matrix)
        {
            var offset = matrixIndex * FloatsPerMatrix;
            data[offset] = matrix.M11;
            data[offset + 1] = matrix.M21;
            data[offset + 2] = matrix.M31;
            data[offset + 3] = matrix.M41;
            data[offset + 4] = matrix.M12;
            data[offset + 5] = matrix.M22;
            data[offset + 6] = matrix.M32;
            data[offset + 7] = matrix.M42;
            data[offset + 8] = matrix.M13;
            data[offset + 9] = matrix.M23;
            data[offset + 10] = matrix.M33;
            data[offset + 11] = matrix.M43;
        }

        public static Matrix4x4 Read(ReadOnlySpan<float> data, int matrixIndex)
        {
            var offset = matrixIndex * FloatsPerMatrix;
            if (matrixIndex < 0 || offset + FloatsPerMatrix > data.Length)
            {
                return Matrix4x4.Identity;
            }

            return new Matrix4x4(
                data[offset], data[offset + 4], data[offset + 8], 0,
                data[offset + 1], data[offset + 5], data[offset + 9], 0,
                data[offset + 2], data[offset + 6], data[offset + 10], 0,
                data[offset + 3], data[offset + 7], data[offset + 11], 1);
        }

        /// <summary>Fills the slot matrices (everything after the roots) from one animation tick.</summary>
        public static void WriteSlots(Span<float> data, WorldSkinLayout layout, WorldAvatarSkinFrame frame)
        {
            ArgumentNullException.ThrowIfNull(layout);
            ArgumentNullException.ThrowIfNull(frame);

            var first = layout.FirstSlot;
            // Slots are laid out avatar by avatar, so remember the last avatar's pose/body palette instead of
            // two dictionary lookups per rigged slot (hundreds of slots per avatar at 30 Hz).
            var poseAvatar = Guid.Empty;
            SecondLifeSkeletonPose? cachedPose = null;
            var hasCachedPose = false;
            var bodyAvatar = Guid.Empty;
            Matrix4x4[]? cachedBody = null;
            var hasCachedBody = false;
            for (var index = 0; index < layout.Slots.Count; index++)
            {
                var slot = layout.Slots[index];
                Matrix4x4 matrix;
                switch (slot.Kind)
                {
                    case WorldSkinSlotKind.Body:
                        if (hasCachedBody == false || bodyAvatar != slot.AvatarId)
                        {
                            bodyAvatar = slot.AvatarId;
                            hasCachedBody = true;
                            cachedBody = frame.BodyPalettes.TryGetValue(slot.AvatarId, out var body) ? body : null;
                        }

                        matrix = cachedBody is not null && slot.Index < cachedBody.Length ? cachedBody[slot.Index] : slot.Fallback;
                        break;
                    case WorldSkinSlotKind.Rigid:
                        matrix = frame.AttachmentTransforms.TryGetValue(slot.ObjectId, out var rigid) ? rigid : slot.Fallback;
                        break;
                    case WorldSkinSlotKind.Rigged when slot.BindBoneIndex >= 0:
                        if (hasCachedPose == false || poseAvatar != slot.AvatarId)
                        {
                            poseAvatar = slot.AvatarId;
                            hasCachedPose = true;
                            cachedPose = frame.Poses.TryGetValue(slot.AvatarId, out var pose) ? pose : null;
                        }

                        if (cachedPose is not null)
                        {
                            matrix = slot.BindBoneIndex < cachedPose.WorldMatrices.Length
                                ? slot.InverseBind * cachedPose.WorldMatrices[slot.BindBoneIndex]
                                : slot.InverseBind;
                        }
                        else
                        {
                            matrix = RiggedAttachmentOrFallback(frame, slot);
                        }

                        break;
                    case WorldSkinSlotKind.Rigged:
                        matrix = RiggedAttachmentOrFallback(frame, slot);
                        break;
                    default:
                        matrix = slot.Fallback;
                        break;
                }

                Write(data, first + index, matrix);
            }

            static Matrix4x4 RiggedAttachmentOrFallback(WorldAvatarSkinFrame frame, WorldSkinSlot slot)
            {
                return frame.AttachmentSkins.TryGetValue(slot.ObjectId, out var rigged) && rigged.Length > 0
                    ? rigged[Math.Min(slot.Index, rigged.Length - 1)]
                    : slot.Fallback;
            }
        }

        /// <summary>The palette as the overlay was built: fallback roots and slots, before any frame or presentation.</summary>
        public static float[] CreateFallbackPalette(WorldSkinLayout layout)
        {
            ArgumentNullException.ThrowIfNull(layout);

            var data = new float[FloatCountFor(layout.MatrixCount)];
            WriteFallbackPalette(data, layout);
            return data;
        }

        /// <summary>
        /// Fills an existing palette buffer with the layout's fallback roots and slots. Used when an
        /// overlay is swapped so the new palette reuses the previous upload buffer instead of
        /// allocating a fresh (up to ~160 KB) array on every remote-avatar rebuild.
        /// </summary>
        public static void WriteFallbackPalette(Span<float> data, WorldSkinLayout layout)
        {
            ArgumentNullException.ThrowIfNull(layout);
            var floatCount = FloatCountFor(layout.MatrixCount);
            if (data.Length < floatCount)
            {
                throw new ArgumentException("Palette buffer is smaller than the layout requires.", nameof(data));
            }

            data[..floatCount].Clear();
            for (var index = 0; index < layout.Roots.Count; index++)
            {
                Write(data, index, layout.RootFallbacks[index].ToMatrix());
            }

            for (var index = 0; index < layout.Slots.Count; index++)
            {
                Write(data, layout.FirstSlot + index, layout.Slots[index].Fallback);
            }
        }

        /// <summary>
        /// Skins a GPU-skinned overlay on the CPU with the same math as the vertex shader, returning a mesh with region-space
        /// render vertices. Picking uses it with the palette currently on screen.
        /// </summary>
        public static WorldMesh Resolve(WorldMesh mesh, ReadOnlySpan<float> palette)
        {
            return Resolve(mesh, palette, null, null);
        }

        private static long s_pickResolveHits;
        private static long s_pickResolveMisses;
        private static double s_lastPickResolveMilliseconds;

        /// <summary>Pick-path resolves served from the per-palette-version cache (diagnostics).</summary>
        internal static long PickResolveHits => Interlocked.Read(ref s_pickResolveHits);

        /// <summary>Pick-path resolves that skinned the overlay on the CPU (diagnostics).</summary>
        internal static long PickResolveMisses => Interlocked.Read(ref s_pickResolveMisses);

        internal static double LastPickResolveMilliseconds => Volatile.Read(ref s_lastPickResolveMilliseconds);

        internal static void RecordPickResolve(bool cacheHit, double milliseconds)
        {
            if (cacheHit)
            {
                Interlocked.Increment(ref s_pickResolveHits);
                return;
            }

            Interlocked.Increment(ref s_pickResolveMisses);
            Volatile.Write(ref s_lastPickResolveMilliseconds, milliseconds);
        }

        /// <summary>
        /// <see cref="Resolve(WorldMesh, ReadOnlySpan{float})"/> into caller-owned scratch: <paramref name="vertexBuffer"/>
        /// (exactly the mesh's vertex count) receives the skinned vertices and <paramref name="resolvedBuffer"/> the
        /// per-vertex dedupe flags, so repeated picks do not allocate a fresh (often multi-megabyte) clone.
        /// </summary>
        internal static WorldMesh Resolve(WorldMesh mesh, ReadOnlySpan<float> palette, WorldVertex[]? vertexBuffer, bool[]? resolvedBuffer)
        {
            ArgumentNullException.ThrowIfNull(mesh);
            if (mesh.Skinning is not { } skins || skins.Length != mesh.Vertices.Length)
            {
                return mesh;
            }

            var source = mesh.Vertices;
            var vertices = vertexBuffer is not null && vertexBuffer.Length == source.Length
                ? vertexBuffer
                : new WorldVertex[source.Length];
            Array.Copy(source, vertices, source.Length);
            bool[] resolved;
            if (resolvedBuffer is not null && resolvedBuffer.Length >= source.Length)
            {
                resolved = resolvedBuffer;
                Array.Clear(resolved, 0, source.Length);
            }
            else
            {
                resolved = new bool[source.Length];
            }

            var indices = mesh.Indices;
            foreach (var batch in mesh.Batches)
            {
                if (batch.SkinRoot < 0)
                {
                    continue;
                }

                var root = Read(palette, batch.SkinRoot);
                var end = Math.Min(indices.Length, batch.StartIndex + batch.IndexCount);
                for (var position = batch.StartIndex; position < end; position++)
                {
                    var vertexIndex = (int)indices[position];
                    if ((uint)vertexIndex >= (uint)vertices.Length || resolved[vertexIndex] == true)
                    {
                        continue;
                    }

                    resolved[vertexIndex] = true;
                    ref var vertex = ref vertices[vertexIndex];
                    var (skinnedPosition, skinnedNormal) = SkinVertexFast(palette, batch.SkinBase, root, vertex.Position, vertex.Normal, skins[vertexIndex]);
                    vertex = vertex with { Position = skinnedPosition, Normal = skinnedNormal };
                }
            }

            return mesh with { Vertices = vertices, Skinning = null };
        }

        /// <summary>
        /// The pick-path resolve: skins only the batches whose culling sphere the ray can reach and returns a mesh
        /// whose indices/batches contain just those batches (rebased), so a crowd overlay pick skins the one or two
        /// avatars under the cursor instead of every vertex. Skinned batches use the same sphere the renderer culls
        /// with (<paramref name="rootPosition"/> of the batch's presented root when <c>SkinRoot &gt; 0</c>, otherwise
        /// <see cref="WorldDrawBatch.SortCenter"/>, radius <see cref="WorldDrawBatch.BoundingRadius"/>), so anything
        /// skipped is also not drawn. The result is compact: its vertices are numbered in first-reference order.
        /// <paramref name="maxDistance"/> also drops batches whose sphere starts beyond an already confirmed
        /// nearer hit (the static scene is picked first), so clicking a prim in front of a crowd skins nothing.
        /// The returned vertex array may be longer than needed (grow-only scratch); only indexed entries
        /// are meaningful.
        /// </summary>
        internal static WorldMesh ResolveAlongRay(
            WorldMesh mesh,
            ReadOnlySpan<float> palette,
            WorldRay ray,
            Func<int, Vector3> rootPosition,
            WorldSkinResolveScratch scratch,
            float maxDistance = float.PositiveInfinity,
            float[]? paletteArray = null,
            bool skipVolumePicked = false)
        {
            ArgumentNullException.ThrowIfNull(mesh);
            ArgumentNullException.ThrowIfNull(rootPosition);
            ArgumentNullException.ThrowIfNull(scratch);
            // A parted overlay (cached fragments referenced in place) and a merged one resolve through the same
            // part lookup; a merged mesh is one part.
            var parts = mesh.VertexParts
                ?? (mesh.Skinning is { } skins && skins.Length == mesh.Vertices.Length
                    ? WorldMeshVertexParts.FromArrays(mesh.Vertices, skins)
                    : null);
            if (parts is null)
            {
                return mesh;
            }

            var sourceCount = parts.VertexCount;
            var indices = mesh.Indices;
            // The resolved vertices are compact (numbered in first-reference order), so the scratch is proportional to
            // the avatars under the ray, not to the whole crowd overlay: a full-size copy was ~200 MB in London City.
            // The per-source bookkeeping is two ints per vertex.
            if (scratch.Stamps is null || scratch.Stamps.Length < sourceCount || scratch.Stamps.Length > Math.Max(sourceCount * 2, 4096))
            {
                scratch.Stamps = new int[sourceCount];
                scratch.Remap = new int[sourceCount];
                scratch.Generation = 0;
            }

            if (++scratch.Generation == int.MaxValue)
            {
                Array.Clear(scratch.Stamps);
                scratch.Generation = 1;
            }

            var stamps = scratch.Stamps;
            var remap = scratch.Remap!;
            var generation = scratch.Generation;
            var kept = scratch.Batches;
            kept.Clear();
            var keptIndexCount = 0;
            foreach (var batch in mesh.Batches)
            {
                var start = Math.Max(0, batch.StartIndex);
                var end = Math.Min(indices.Length, batch.StartIndex + batch.IndexCount);
                if (end <= start || (skipVolumePicked && batch.AvatarVolumePicked))
                {
                    continue;
                }

                var center = batch.SkinRoot > 0 ? rootPosition(batch.SkinRoot) : batch.SortCenter;
                if (WorldMeshPicker.RayIntersectsSphere(ray, center, batch.BoundingRadius) == false)
                {
                    continue;
                }

                // along - radius is a lower bound on where the ray can enter the sphere.
                if (float.IsPositiveInfinity(maxDistance) == false
                    && Vector3.Dot(center - ray.Origin, ray.Direction) - batch.BoundingRadius > maxDistance)
                {
                    continue;
                }

                kept.Add(batch);
                keptIndexCount += end - start;
            }

            var compactIndices = keptIndexCount == 0 ? [] : new uint[keptIndexCount];
            var compactBatches = new WorldDrawBatch[kept.Count];
            if (scratch.BatchRoots.Length < kept.Count)
            {
                scratch.BatchRoots = new Matrix4x4[Math.Max(kept.Count, scratch.BatchRoots.Length * 2)];
            }

            // Phase 1 (serial, cheap): rebase indices and number each referenced vertex once. A vertex shared by an
            // unskinned and a skinned batch is skinned whatever the batch order, as in Resolve(): the first skinned
            // batch that references it claims it.
            var roots = scratch.BatchRoots;
            var compactCount = 0;
            var writeIndex = 0;
            for (var batchIndex = 0; batchIndex < kept.Count; batchIndex++)
            {
                var batch = kept[batchIndex];
                var start = Math.Max(0, batch.StartIndex);
                var end = Math.Min(indices.Length, batch.StartIndex + batch.IndexCount);
                var skinned = batch.SkinRoot >= 0;
                roots[batchIndex] = skinned ? Read(palette, batch.SkinRoot) : Matrix4x4.Identity;
                for (var position = start; position < end; position++)
                {
                    var vertexIndex = indices[position];
                    if (vertexIndex >= (uint)sourceCount)
                    {
                        // Out-of-range indices stay out of range, so the picker skips their triangles as before.
                        compactIndices[writeIndex + position - start] = uint.MaxValue;
                        continue;
                    }

                    int compact;
                    if (stamps[vertexIndex] != generation)
                    {
                        stamps[vertexIndex] = generation;
                        compact = compactCount++;
                        remap[vertexIndex] = compact;
                        if (compact == scratch.WorkVertices.Length)
                        {
                            var grown = Math.Max(1024, compact * 2);
                            Array.Resize(ref scratch.WorkVertices, grown);
                            Array.Resize(ref scratch.WorkBatches, grown);
                        }

                        scratch.WorkVertices[compact] = (int)vertexIndex;
                        scratch.WorkBatches[compact] = skinned ? batchIndex : -1;
                    }
                    else
                    {
                        compact = remap[vertexIndex];
                        if (skinned && scratch.WorkBatches[compact] < 0)
                        {
                            scratch.WorkBatches[compact] = batchIndex;
                        }
                    }

                    compactIndices[writeIndex + position - start] = (uint)compact;
                }

                compactBatches[batchIndex] = batch with { StartIndex = writeIndex, IndexCount = end - start };
                writeIndex += end - start;
            }

            // Grow-only within 2x, so repeated picks of similar crowds reuse one array.
            var vertices = scratch.Vertices is { } existing
                && existing.Length >= Math.Max(compactCount, 1)
                && existing.Length <= Math.Max(compactCount * 2, 4096)
                ? existing
                : scratch.Vertices = new WorldVertex[Math.Max(compactCount, 1)];

            // Phase 2: resolve the compact vertices. Each entry writes a distinct vertex, so chunks are independent;
            // large picks (a high-poly self avatar the camera ray grazes) borrow free work-budget slots, otherwise
            // this runs inline on the caller.
            if (compactCount >= ParallelSkinThreshold && paletteArray is not null && paletteArray.Length == palette.Length)
            {
                var chunkCount = Math.Min(8, (compactCount + ParallelSkinChunk - 1) / ParallelSkinChunk);
                var workVertices = scratch.WorkVertices;
                var workBatches = scratch.WorkBatches;
                var keptBatches = kept;
                var total = compactCount;
                float[] paletteData = paletteArray;
                WorldWorkBudget.RunIndexed(chunkCount, chunk =>
                {
                    var chunkStart = (int)((long)total * chunk / chunkCount);
                    var chunkEnd = (int)((long)total * (chunk + 1) / chunkCount);
                    ResolveCompact(paletteData, keptBatches, roots, parts, vertices, workVertices, workBatches, chunkStart, chunkEnd);
                }, maximumHelpers: chunkCount - 1);
            }
            else
            {
                ResolveCompact(palette, kept, roots, parts, vertices, scratch.WorkVertices, scratch.WorkBatches, 0, compactCount);
            }

            kept.Clear();
            return mesh with { Vertices = vertices, Indices = compactIndices, Batches = compactBatches, Skinning = null, VertexParts = null };
        }

        private const int ParallelSkinThreshold = 16384;

        private const int ParallelSkinChunk = 8192;

        private static void ResolveCompact(
            ReadOnlySpan<float> palette,
            List<WorldDrawBatch> kept,
            Matrix4x4[] roots,
            WorldMeshVertexParts parts,
            WorldVertex[] vertices,
            int[] workVertices,
            int[] workBatches,
            int start,
            int end)
        {
            var partHint = -1;
            for (var compact = start; compact < end; compact++)
            {
                var vertexIndex = workVertices[compact];
                var batchIndex = workBatches[compact];
                ref readonly var part = ref parts.Locate(vertexIndex, ref partHint, out var sourceIndex);
                var vertex = part.ReadVertex(sourceIndex);
                if (batchIndex < 0)
                {
                    vertices[compact] = vertex;
                    continue;
                }

                var skin = part.ReadSkin(sourceIndex);
                var (skinnedPosition, skinnedNormal) = SkinVertexFast(palette, kept[batchIndex].SkinBase, roots[batchIndex], vertex.Position, vertex.Normal, in skin);
                vertices[compact] = vertex with { Position = skinnedPosition, Normal = skinnedNormal };
            }
        }

        /// <summary>
        /// The pick-path skinning kernel. Blends the influences' palette columns directly as three
        /// <see cref="Vector4"/>s (12 floats per influence instead of four 16-float matrices), applies the blended
        /// affine transform with dot products, then the root. Matches <see cref="SkinVertex"/> within float rounding.
        /// </summary>
        internal static (Vector3 Position, Vector3 Normal) SkinVertexFast(
            ReadOnlySpan<float> palette,
            int skinBase,
            in Matrix4x4 root,
            Vector3 renderPosition,
            Vector3 renderNormal,
            in WorldVertexSkin skin)
        {
            var column0 = Vector4.Zero;
            var column1 = Vector4.Zero;
            var column2 = Vector4.Zero;
            var total = 0f;
            AccumulateColumns(palette, skinBase, skin.Joints.X, skin.Weights.X, ref column0, ref column1, ref column2, ref total);
            AccumulateColumns(palette, skinBase, skin.Joints.Y, skin.Weights.Y, ref column0, ref column1, ref column2, ref total);
            AccumulateColumns(palette, skinBase, skin.Joints.Z, skin.Weights.Z, ref column0, ref column1, ref column2, ref total);
            AccumulateColumns(palette, skinBase, skin.Joints.W, skin.Weights.W, ref column0, ref column1, ref column2, ref total);

            var position = ToSecondLife(renderPosition);
            var normal = ToSecondLife(renderNormal);
            if (total > 0.000001f)
            {
                var scale = 1f / total;
                column0 *= scale;
                column1 *= scale;
                column2 *= scale;
                var point = new Vector4(position, 1f);
                var direction = new Vector4(normal, 0f);
                position = new Vector3(Vector4.Dot(column0, point), Vector4.Dot(column1, point), Vector4.Dot(column2, point));
                normal = new Vector3(Vector4.Dot(column0, direction), Vector4.Dot(column1, direction), Vector4.Dot(column2, direction));
            }

            position = Vector3.Transform(position, root);
            normal = Vector3.TransformNormal(normal, root);
            if (normal.LengthSquared() > 0.000001f)
            {
                normal = Vector3.Normalize(normal);
            }

            return (SecondLifeCoordinates.ToRenderPosition(position), SecondLifeCoordinates.ToRenderDirection(normal));
        }

        private static void AccumulateColumns(
            ReadOnlySpan<float> palette,
            int skinBase,
            float joint,
            float weight,
            ref Vector4 column0,
            ref Vector4 column1,
            ref Vector4 column2,
            ref float total)
        {
            if (weight <= 0)
            {
                return;
            }

            var matrixIndex = skinBase + (int)joint;
            var offset = matrixIndex * FloatsPerMatrix;
            if (matrixIndex < 0 || offset + FloatsPerMatrix > palette.Length)
            {
                // Read() falls back to identity for an out-of-range joint.
                column0 += new Vector4(weight, 0, 0, 0);
                column1 += new Vector4(0, weight, 0, 0);
                column2 += new Vector4(0, 0, weight, 0);
            }
            else
            {
                var slice = palette.Slice(offset, FloatsPerMatrix);
                column0 += new Vector4(slice[..4]) * weight;
                column1 += new Vector4(slice.Slice(4, 4)) * weight;
                column2 += new Vector4(slice.Slice(8, 4)) * weight;
            }

            total += weight;
        }

        /// <summary>Skins one overlay vertex on the CPU with the same math as the vertex shader.</summary>
        public static (Vector3 Position, Vector3 Normal) SkinVertex(
            ReadOnlySpan<float> palette,
            int skinBase,
            in Matrix4x4 root,
            Vector3 renderPosition,
            Vector3 renderNormal,
            in WorldVertexSkin skin)
        {
            var blended = new Matrix4x4();
            var total = 0f;
            Accumulate(palette, skinBase, skin.Joints.X, skin.Weights.X, ref blended, ref total);
            Accumulate(palette, skinBase, skin.Joints.Y, skin.Weights.Y, ref blended, ref total);
            Accumulate(palette, skinBase, skin.Joints.Z, skin.Weights.Z, ref blended, ref total);
            Accumulate(palette, skinBase, skin.Joints.W, skin.Weights.W, ref blended, ref total);
            var position = ToSecondLife(renderPosition);
            var normal = ToSecondLife(renderNormal);
            if (total > 0.000001f)
            {
                blended *= 1f / total;
                position = Vector3.Transform(position, blended);
                normal = Vector3.TransformNormal(normal, blended);
            }

            position = Vector3.Transform(position, root);
            normal = Vector3.TransformNormal(normal, root);
            if (normal.LengthSquared() > 0.000001f)
            {
                normal = Vector3.Normalize(normal);
            }

            return (SecondLifeCoordinates.ToRenderPosition(position), SecondLifeCoordinates.ToRenderDirection(normal));
        }

        private static void Accumulate(ReadOnlySpan<float> palette, int skinBase, float joint, float weight, ref Matrix4x4 blended, ref float total)
        {
            if (weight <= 0)
            {
                return;
            }

            blended += Read(palette, skinBase + (int)joint) * weight;
            total += weight;
        }

        /// <summary>The inverse of <see cref="SecondLifeCoordinates.ToRenderPosition"/>: render (x, y, z) is Second Life (x, -z, y).</summary>
        public static Vector3 ToSecondLife(Vector3 render)
        {
            return new Vector3(render.X, -render.Z, render.Y);
        }
    }
}
