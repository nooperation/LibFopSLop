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
            return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation)) * Matrix4x4.CreateTranslation(position);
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

            return new WorldAvatarRoot(
                ApplyHover(translation, avatar.AvatarHoverHeight),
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
            for (var index = 0; index < layout.Slots.Count; index++)
            {
                var slot = layout.Slots[index];
                var matrix = slot.Kind switch
                {
                    WorldSkinSlotKind.Body when frame.BodyPalettes.TryGetValue(slot.AvatarId, out var body) && slot.Index < body.Length => body[slot.Index],
                    WorldSkinSlotKind.Rigid when frame.AttachmentTransforms.TryGetValue(slot.ObjectId, out var rigid) => rigid,
                    WorldSkinSlotKind.Rigged when slot.BindBoneIndex >= 0
                        && frame.Poses.TryGetValue(slot.AvatarId, out var pose) == true
                        && slot.BindBoneIndex < pose.WorldMatrices.Length
                        => slot.InverseBind * pose.WorldMatrices[slot.BindBoneIndex],
                    WorldSkinSlotKind.Rigged when slot.BindBoneIndex >= 0
                        && frame.Poses.ContainsKey(slot.AvatarId) == true
                        => slot.InverseBind,
                    WorldSkinSlotKind.Rigged when frame.AttachmentSkins.TryGetValue(slot.ObjectId, out var rigged) && rigged.Length > 0
                        => rigged[Math.Min(slot.Index, rigged.Length - 1)],
                    _ => slot.Fallback,
                };
                Write(data, first + index, matrix);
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
