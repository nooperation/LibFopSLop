using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    public partial class WorldViewport
    {
        // Phase-1 avatar impostors: the farthest remote avatars get a per-avatar 256x256 bake of their
        // own overlay batches, rendered from the main camera eye once every couple of seconds, and are
        // then drawn as camera-facing cards instead of their full skinned batches. Candidates without
        // a bake still draw their full geometry, so enabling the tier never leaves a hole.
        private const float ImpostorRebakeSeconds = 2f;
        // LLVOAvatar::idleUpdate re-bakes an impostor only when the view angle, the eye distance (10%) or the
        // spatial extents (5 cm) change; it never refreshes on time alone, so a still avatar keeps one picture.
        // The 2 s refresh stands in for the extents check (a per-frame bounds scan would cost more than the
        // bake) and keeps animated poses from freezing for long.
        private const float ImpostorMaxAngleCos = 0.99756f; // 4 degrees
        private const float ImpostorMaxMoveMeters = 0.3f;
        private const float ImpostorMaxDistanceChange = 0.1f;
        private const float ImpostorMinimumBakeSeconds = 0.2f;
        // Preferred cards (farthest full avatars, `_impostorLimit`) plus the forced cards of every built
        // avatar past the full-detail rank (V5).
        private const int MaximumPreferredImpostorCards = 8;

        /// <summary>
        /// Card pool size: one for every built remote avatar. An avatar has at most one card and only built
        /// avatars have one (<see cref="PruneImpostorCards"/>), so nothing in use is ever evicted. The pool used to
        /// hold the 8 preferred plus 12 forced cards of the normal modes; lite mode cards every built avatar
        /// outside its budget (up to 23 of 24), and with 20 slots each bake evicted another avatar's card, which
        /// then had none, drew at full detail and won the next bake.
        /// </summary>
        internal const int MaximumImpostorCards = WorldAvatarOverlayBuilder.DefaultMaximumBuiltRemoteAvatars;

        /// <summary>
        /// A forced card (an avatar past the full-detail rank) switches back to full geometry only this close,
        /// standing in for the official `1 + bounding half size` metres (llvoavatar.cpp:4521).
        /// </summary>
        internal const float ForcedImpostorMinimumDistance = 2.5f;

        /// <summary>A forced card returns to full geometry only this many ranks inside the full-detail set.</summary>
        private const int ForcedImpostorRankHysteresis = 2;
        private const int ImpostorCardVertices = 6;
        private const int ImpostorCardFloatsPerVertex = 5;

        /// <summary>How many of the farthest remote avatars past the distance gate use billboard cards.</summary>
        public const int DefaultImpostorLimit = 4;

        /// <summary>A remote avatar closer than this keeps its full skinned geometry.</summary>
        public const float DefaultImpostorMinimumDistance = 18f;

        /// <summary>
        /// Rank slack that keeps an already-active card active while other avatars cross it in distance
        /// order, so the full/impostor boundary does not flap on small camera or avatar motion.
        /// </summary>
        private const int ImpostorRankHysteresis = 2;

        /// <summary>
        /// The card and bake are centred this far above the avatar root, in render units. The overlay
        /// root sits at the pelvis, roughly 1 m above the feet, so this centres a 3 m span on the body.
        /// </summary>
        private const float ImpostorCenterHeight = 0.1f;

        private sealed class ImpostorCard
        {
            /// <summary>The picture the card draws.</summary>
            public uint Texture { get; set; }

            /// <summary>
            /// The texture the next re-bake renders into, swapped with <see cref="Texture"/> afterwards.
            /// Rendering into the texture the previous frame's card draw still samples made ANGLE wait
            /// for the GPU inside the bake's draws (live: 20–40 ms per bake).
            /// </summary>
            public uint BackTexture { get; set; }

            public long LastBakeTimestamp { get; set; }

            public int BakeCount { get; set; }

            /// <summary>Vertical centre of the baked window above the avatar root, in render units.</summary>
            public float CenterOffset { get; set; } = ImpostorCenterHeight;

            /// <summary>Half the baked window's world height; the card uses the same extent.</summary>
            public float HalfExtent { get; set; } = ImpostorHalfHeight;

            /// <summary>
            /// Where the animated pelvis stood when the picture was taken (root plus its horizontal offset); a
            /// 0.3 m move makes it stale.
            /// </summary>
            public Vector3 TakenCenter { get; set; }

            /// <summary>
            /// Horizontal offset from the root to the centre of what the bake drew, in render space. Animations move
            /// the body metres off the root (dances, couple poses) and rigged attachments reach further still; the
            /// card stands where the geometry was drawn, not at the root, so the window holds it and the scene
            /// depth-tests it at its own distance.
            /// </summary>
            public Vector3 BodyOffset { get; set; }

            /// <summary>Lite mode: the depth the picture in <see cref="Texture"/> was baked with (0 = none).</summary>
            public uint DepthTexture { get; set; }

            /// <summary>Lite mode: depth target of the next re-bake, swapped like <see cref="BackTexture"/>.</summary>
            public uint BackDepthTexture { get; set; }

            /// <summary>Near and far planes of the bake behind <see cref="DepthTexture"/>; far 0 when it has no depth.</summary>
            public float DepthNear { get; set; }

            public float DepthFar { get; set; }

            /// <summary>Normalized eye-to-avatar direction at bake time; a 4 degree turn makes it stale.</summary>
            public Vector3 TakenDirection { get; set; }

            /// <summary>Eye-to-avatar distance when the picture was taken (official 10% distance trigger).</summary>
            public float TakenDistance { get; set; }
        }

        private readonly Dictionary<Guid, ImpostorCard> _impostorCards = [];
        private readonly List<(Guid Id, float Distance)> _impostorCandidates = [];
        private readonly List<Guid> _impostorStaleIds = [];
        private readonly HashSet<Guid> _impostorActive = [];
        private readonly HashSet<Guid> _impostorNextActive = [];

        // Built avatars ranked past the full-detail limit: always cards once baked (V5).
        private readonly HashSet<Guid> _impostorForced = [];
        private readonly HashSet<Guid> _impostorNextForced = [];
        private readonly List<(Guid Id, float Distance)> _impostorRanked = [];
        private readonly List<ImpostorRank> _impostorRankScratch = [];
        private readonly Dictionary<Guid, ImpostorRank> _impostorRankById = [];

        // Where each remote avatar's animated skeleton is this frame, relative to its root in render space: the
        // pelvis's horizontal offset (see ImpostorCard.BodyOffset) and the joints' vertical range.
        private readonly Dictionary<Guid, (Vector3 Offset, float Low, float High)> _impostorBodyOffsets = [];
        private static readonly int s_impostorPelvisJoint = Character.SecondLifeAvatarGeometryBuilder.Skeleton.IndexOf("mPelvis");

        // The joints that bound a body: the rest (wings, tails, face, fingers, collision volumes) either sit inside
        // them or carry geometry only when a rigged mesh uses them, and that mesh is in the overlay's own bounds.
        private static readonly int[] s_impostorExtentJoints = new[]
            {
                "mPelvis", "mHead", "mSkull", "mKneeLeft", "mKneeRight", "mFootLeft", "mFootRight", "mToeLeft", "mToeRight",
                "mElbowLeft", "mElbowRight", "mWristLeft", "mWristRight",
            }
            .Select(name => Character.SecondLifeAvatarGeometryBuilder.Skeleton.IndexOf(name))
            .Where(index => index >= 0)
            .ToArray();

        /// <summary>Room around the joints' vertical range for the flesh below the feet and above the head joint.</summary>
        private const float ImpostorJointMarginLow = 0.15f;
        private const float ImpostorJointMarginHigh = 0.3f;

        /// <summary>
        /// Records where each remote avatar's animated skeleton is relative to its root. Runs with the skin frame
        /// lock held, right after the roots advanced.
        /// </summary>
        private void UpdateImpostorBodyOffsets(WorldAvatarSkinFrame frame)
        {
            var offsets = _impostorBodyOffsets;
            offsets.Clear();
            if (_impostorsEnabled == false
                || s_impostorPelvisJoint < 0
                || frame.Poses.Count == 0
                || _remoteSkin.State.Layout is not { } layout)
            {
                return;
            }

            for (var index = 0; index < layout.Roots.Count; index++)
            {
                var id = layout.Roots[index];
                if (id == Guid.Empty
                    || frame.Poses.TryGetValue(id, out var pose) == false
                    || pose.WorldMatrices.Length <= s_impostorPelvisJoint)
                {
                    continue;
                }

                // Second Life z is up; the root matrix's third column gives a joint's height above the root.
                var root = _remoteSkin.State.GetRootMatrix(index);
                var low = float.PositiveInfinity;
                var high = float.NegativeInfinity;
                foreach (var jointIndex in s_impostorExtentJoints)
                {
                    if (jointIndex >= pose.WorldMatrices.Length)
                    {
                        continue;
                    }

                    ref readonly var joint = ref pose.WorldMatrices[jointIndex];
                    var height = (joint.M41 * root.M13) + (joint.M42 * root.M23) + (joint.M43 * root.M33);
                    low = MathF.Min(low, height);
                    high = MathF.Max(high, height);
                }

                var offset = SecondLifeCoordinates.ToRenderDirection(Vector3.TransformNormal(
                    pose.WorldMatrices[s_impostorPelvisJoint].Translation,
                    root));
                offset.Y = 0f;
                if (float.IsFinite(low) == true
                    && float.IsFinite(high) == true
                    && float.IsFinite(offset.LengthSquared()) == true
                    && offset.LengthSquared() < 64f
                    && high - low < 16f)
                {
                    offsets[id] = (offset, low - ImpostorJointMarginLow, high + ImpostorJointMarginHigh);
                }
            }
        }

        /// <summary>Diagnostics: reads one avatar's current card texture back as a PNG.</summary>
        private void ReadImpostorCard(OpenGlApi api, ImpostorBakeRequest request, int restoreFramebuffer, int restoreWidth, int restoreHeight)
        {
            if (_impostorCards.TryGetValue(request.AvatarId, out var card) == false || card.Texture == 0 || card.LastBakeTimestamp == 0)
            {
                request.Completion.TrySetException(new InvalidOperationException("The avatar has no baked impostor card."));
                return;
            }

            try
            {
                EnsureImpostorBakeResources(api);
                AttachImpostorColorTexture(api, card.Texture);
                api.PixelStorei?.Invoke(OpenGlApi.PackAlignment, 1);
                var pixels = new byte[ImpostorBakeSize * ImpostorBakeSize * 4];
                var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try
                {
                    api.ReadPixels!(0, 0, ImpostorBakeSize, ImpostorBakeSize, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, handle.AddrOfPinnedObject());
                }
                finally
                {
                    handle.Free();
                }

                request.Completion.TrySetResult(PngEncoder.EncodeRgbaBottomUp(ImpostorBakeSize, ImpostorBakeSize, pixels));
            }
            catch (Exception exception)
            {
                request.Completion.TrySetException(exception);
            }
            finally
            {
                AttachImpostorColorTexture(api, _impostorColorTexture);
                api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)restoreFramebuffer));
                api.Viewport(0, 0, restoreWidth, restoreHeight);
            }
        }

        /// <summary>About how many vertices <see cref="TrySampleCardBounds"/> skins per avatar.</summary>
        private const int CardBoundsSamples = 1200;

        /// <summary>Sampled geometry further than this from the root is ignored (a stray vertex must not blow up the window).</summary>
        private const float CardBoundsReach = 4f;

        /// <summary>
        /// The window around one avatar's drawn geometry as it is posed now: its centre relative to the root (render
        /// space) and the half-size of the square that holds it from any horizontal direction. Skins every n-th
        /// index of the avatar's batches on the CPU with the palette the next draw uses, about
        /// <see cref="CardBoundsSamples"/> vertices (~0.1 ms). The overlay's own bounds are those of the pose it
        /// was built in and only vertical; a tiny avatar's squashed skeleton, a ground sit, a pet rigged two metres
        /// to the side or a tail all leave that window.
        /// </summary>
        private bool TrySampleCardBounds(WorldMesh mesh, SkinPaletteBinding skin, int rootIndex, out Vector3 center, out float halfExtent)
        {
            center = default;
            halfExtent = 0f;
            var palette = skin.State.Data;
            var indices = mesh.Indices;
            var parts = mesh.VertexParts;
            var vertices = mesh.Vertices;
            var skins = mesh.Skinning;
            if (palette.Length == 0 || (parts is null && skins is null))
            {
                return false;
            }

            var total = 0L;
            foreach (var batch in mesh.Batches)
            {
                if (batch.SkinRoot == rootIndex && batch.Material.IsNeverDrawn == false)
                {
                    total += batch.IndexCount;
                }
            }

            if (total < 3)
            {
                return false;
            }

            // An odd stride that is no multiple of three walks through all three corners of the triangles.
            var stride = (int)Math.Max(1, total / CardBoundsSamples) | 1;
            if (stride > 1 && stride % 3 == 0)
            {
                stride += 2;
            }

            var rootMatrix = skin.State.GetRootMatrix(rootIndex);
            var rootPosition = skin.State.GetRootRenderPosition(rootIndex);
            var minimum = new Vector3(float.PositiveInfinity);
            var maximum = new Vector3(float.NegativeInfinity);
            var hint = -1;
            var carry = 0;
            var paletteMatrices = palette.Length / WorldSkinPalette.FloatsPerMatrix;
            foreach (var batch in mesh.Batches)
            {
                if (batch.SkinRoot != rootIndex || batch.Material.IsNeverDrawn == true)
                {
                    continue;
                }

                var end = Math.Min(indices.Length, batch.StartIndex + batch.IndexCount);
                var index = batch.StartIndex + carry;
                for (; index < end; index += stride)
                {
                    var vertexIndex = (int)indices[index];
                    Vector3 position;
                    WorldVertexSkin vertexSkin;
                    if (parts is not null)
                    {
                        if ((uint)vertexIndex >= (uint)parts.VertexCount)
                        {
                            continue;
                        }

                        ref readonly var part = ref parts.Locate(vertexIndex, ref hint, out var sourceIndex);
                        position = part.ReadPosition(sourceIndex);
                        vertexSkin = part.ReadSkin(sourceIndex);
                    }
                    else if ((uint)vertexIndex < (uint)vertices.Length && vertexIndex < skins!.Length)
                    {
                        position = vertices[vertexIndex].Position;
                        vertexSkin = skins[vertexIndex];
                    }
                    else
                    {
                        continue;
                    }

                    var highestJoint = (int)MathF.Max(MathF.Max(vertexSkin.Joints.X, vertexSkin.Joints.Y), MathF.Max(vertexSkin.Joints.Z, vertexSkin.Joints.W));
                    if (batch.SkinBase < 0 || batch.SkinBase + highestJoint >= paletteMatrices)
                    {
                        continue;
                    }

                    var (world, _) = WorldSkinPalette.SkinVertexFast(palette, batch.SkinBase, in rootMatrix, position, Vector3.UnitY, in vertexSkin);
                    var local = world - rootPosition;
                    if (MathF.Abs(local.X) > CardBoundsReach || MathF.Abs(local.Y) > CardBoundsReach || MathF.Abs(local.Z) > CardBoundsReach)
                    {
                        // Also rejects non-finite results.
                        continue;
                    }

                    if (float.IsFinite(local.LengthSquared()) == false)
                    {
                        continue;
                    }

                    minimum = Vector3.Min(minimum, local);
                    maximum = Vector3.Max(maximum, local);
                }

                carry = index - end;
            }

            if (minimum.X > maximum.X)
            {
                return false;
            }

            center = (minimum + maximum) * 0.5f;
            var half = (maximum - minimum) * 0.5f;
            var horizontal = MathF.Sqrt((half.X * half.X) + (half.Z * half.Z));
            halfExtent = Math.Clamp((MathF.Max(half.Y, horizontal) * CardBoundsSampleMargin) + 0.05f, 0.4f, 4f);
            return true;
        }

        /// <summary>The sampled window's margin: the sample misses some vertices and the pose moves on until the next bake.</summary>
        private const float CardBoundsSampleMargin = 1.12f;

        private Vector3 ImpostorBodyOffset(Guid avatarId)
        {
            return _impostorBodyOffsets.TryGetValue(avatarId, out var body) ? body.Offset : Vector3.Zero;
        }

        /// <summary>
        /// <see cref="ResolveImpostorBounds"/> widened to hold the avatar's skeleton as it is posed now: the overlay's
        /// bounds are those of the pose it was built in, and an animation since (a ground sit, a jump) moves the
        /// body out of that window.
        /// </summary>
        private (float CenterOffset, float HalfExtent) ResolveCardBounds(WorldMesh mesh, SkinPaletteBinding skin, int rootIndex, Guid avatarId)
        {
            var (centerOffset, halfExtent) = ResolveImpostorBounds(mesh, skin, rootIndex);
            if (_impostorBodyOffsets.TryGetValue(avatarId, out var body) == false)
            {
                return (centerOffset, halfExtent);
            }

            var low = MathF.Min(centerOffset - (halfExtent / ImpostorBoundsMargin), body.Low);
            var high = MathF.Max(centerOffset + (halfExtent / ImpostorBoundsMargin), body.High);
            return (
                Math.Clamp((low + high) * 0.5f, -2f, 3f),
                Math.Clamp((high - low) * 0.5f * ImpostorBoundsMargin, 0.4f, 3f));
        }

        // Last frame: built avatars at full detail that are out of view, and in-view avatars forced to cards.
        private int _impostorFullOutOfView;
        private int _impostorForcedInView;

        /// <summary>One built avatar's full-detail rank key: visible first, then larger on screen first.</summary>
        internal readonly record struct ImpostorRank(Guid Id, float Distance, bool Visible, float PixelArea);

        /// <summary>
        /// The official full-detail order (llvoavatar.cpp:10830-10840): avatars in view before those out of
        /// view, then by pixel area, largest first. Ties keep distance order.
        /// </summary>
        internal static int CompareImpostorRank(ImpostorRank left, ImpostorRank right)
        {
            if (left.Visible != right.Visible)
            {
                return left.Visible ? -1 : 1;
            }

            var area = right.PixelArea.CompareTo(left.PixelArea);
            return area != 0 ? area : left.Distance.CompareTo(right.Distance);
        }

        private static readonly Comparison<ImpostorRank> s_compareImpostorRank = CompareImpostorRank;

        /// <summary>
        /// Screen-coverage proxy and view test for one avatar: (radius / distance)², and whether its bounding
        /// sphere overlaps the view cone (half-diagonal field of view plus the sphere's angular radius).
        /// </summary>
        internal static (bool Visible, float PixelArea) RankImpostorView(
            Vector3 eye,
            Vector3 forward,
            float cosHalfDiagonal,
            float halfDiagonal,
            Vector3 center,
            float radius)
        {
            var toAvatar = center - eye;
            var distance = toAvatar.Length();
            if (distance <= radius || distance <= 1e-4f)
            {
                return (true, float.MaxValue);
            }

            var ratio = radius / distance;
            var cosine = Vector3.Dot(toAvatar / distance, forward);
            var visible = cosine >= cosHalfDiagonal
                || MathF.Acos(Math.Clamp(cosine, -1f, 1f)) <= halfDiagonal + MathF.Asin(MathF.Min(1f, ratio));
            return (visible, ratio * ratio);
        }
        private Vector3 _mainRenderCameraPosition;
        private bool _impostorsEnabled = true;
        private int _impostorLimit = DefaultImpostorLimit;
        private float _impostorMinimumDistance = DefaultImpostorMinimumDistance;
        private long _impostorBakesCompleted;
        private long _lastImpostorBakeTimestamp;

        // Frame of the last remote overlay upload. A bake drawn from the arena while the driver is still
        // copying tens of megabytes into it waits for that copy: live crowd bakes took 85–93 ms instead of
        // ~0.5 ms. Bakes wait two frames after an upload.
        private long _remoteAvatarUploadFrame = -10;
        private long _impostorBakesDeferredForUpload;

        // Why the last frame's bake pass did not bake (diagnostics).
        private string _impostorSkipReason = "none";
        private float _maxImpostorBakeMilliseconds;
        private long _slowImpostorBakes;
        private long _bakeClearTicks;
        private long _bakeOpaqueTicks;
        private int _bakeOpaqueDraws;
        private int _bakeBlendDraws;
        /// <summary>Fully transparent batches left out of card and profile bakes since start.</summary>
        private long _bakeInvisibleSkipped;
        private long _bakeMaxDrawTicks;

        private int _bakeMaxDrawIndex;
        private object? _lastSlowImpostorBake;
        private float _lastImpostorBakeMilliseconds;
        private int _impostorBatchesSkipped;
        private int _impostorCardsDrawn;

        private uint _impostorProgram;
        private int _impostorViewProjectionLocation = -1;
        private int _impostorTextureLocation = -1;
        private uint _impostorVertexArray;
        private uint _impostorVertexBuffer;
        private bool _impostorShaderFailed;
        private readonly float[] _impostorVertexData = new float[ImpostorCardVertices * ImpostorCardFloatsPerVertex];

        public bool ImpostorsEnabled => _impostorsEnabled;

        /// <summary>
        /// Turns the billboard-impostor tier on or off and sets how many of the farthest remote avatars
        /// use it and the minimum camera distance for a candidate. Safe to call every frame; existing
        /// bakes are reused when the tier is re-enabled. Must be called on the UI thread.
        /// </summary>
        public void SetImpostors(bool enabled, int limit, float minimumDistance)
        {
            EnsureUiThread();
            _impostorsEnabled = enabled;
            _impostorLimit = Math.Clamp(limit, 1, MaximumPreferredImpostorCards);
            _impostorMinimumDistance = MathF.Max(1f, minimumDistance);
            if (enabled == false)
            {
                _impostorActive.Clear();
                _impostorNextActive.Clear();
                _impostorForced.Clear();
                PublishLiteCardAvatars();
            }

            RequestNextFrameRendering();
        }

        /// <summary>The card window's margin around the avatar's extent.</summary>
        private const float ImpostorBoundsMargin = 1.08f;

        /// <summary>
        /// Vertical centre and half-height of one avatar's card, in render units above its root. Uses the
        /// overlay's bind-pose local bounds scaled by the presented root's vertical scale, with an 8%
        /// margin and the fixed diagnostic window as a fallback for unskinned or absurd geometry.
        /// </summary>
        private static (float CenterOffset, float HalfExtent) ResolveImpostorBounds(
            WorldMesh mesh,
            SkinPaletteBinding skin,
            int rootIndex)
        {
            if (mesh.AvatarBounds is not { } bounds
                || bounds.TryGetValue(rootIndex, out var local) == false
                || local.Height < 0.25f)
            {
                return (ImpostorCenterHeight, ImpostorHalfHeight);
            }

            var verticalScale = 1f;
            if (skin.State.Layout is { } layout && rootIndex >= 0 && rootIndex < layout.RootFallbacks.Count)
            {
                var scale = layout.RootFallbacks[rootIndex].Scale.Z;
                if (float.IsFinite(scale) == true && MathF.Abs(scale) >= 0.05f)
                {
                    verticalScale = MathF.Abs(scale);
                }
            }

            var centerOffset = Math.Clamp(local.CenterY * verticalScale, -2f, 3f);
            var halfExtent = Math.Clamp(local.Height * 0.5f * verticalScale * ImpostorBoundsMargin, 0.4f, 3f);
            return (centerOffset, halfExtent);
        }

        /// <summary>
        /// Bakes at most one candidate per frame into its own texture. Candidates are the farthest
        /// remote-overlay avatars at or beyond the minimum distance; a card is rebaked when older than
        /// <see cref="ImpostorRebakeSeconds"/>. Restores the scene framebuffer, viewport and depth state.
        /// </summary>
        private void UpdateImpostorBakes(
            OpenGlApi api,
            Vector3 eye,
            Vector3 focus,
            int restoreFramebuffer,
            int restoreWidth,
            int restoreHeight)
        {
            if (_impostorsEnabled == false
                || _activeRemoteAvatarMesh is not { Batches.Count: > 0 } remoteMesh
                || _remoteSkin.State.Layout is not { Roots.Count: > 0 } layout
                || _remoteAvatarVertexArray == 0)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            var hiddenAvatars = HiddenAvatars;
            var candidates = _impostorCandidates;
            candidates.Clear();
            var ranked = _impostorRanked;
            ranked.Clear();
            var forward = focus - eye;
            forward = forward.LengthSquared() > 1e-8f ? Vector3.Normalize(forward) : Vector3.UnitZ;
            var aspect = restoreWidth / (float)Math.Max(1, restoreHeight);
            var halfDiagonal = MathF.Atan(MathF.Tan(_currentFieldOfView * 0.5f) * MathF.Sqrt(1f + aspect * aspect));
            var cosHalfDiagonal = MathF.Cos(halfDiagonal);
            var rankScratch = _impostorRankScratch;
            rankScratch.Clear();
            for (var index = 0; index < layout.Roots.Count; index++)
            {
                var id = layout.Roots[index];
                if (id == Guid.Empty || (hiddenAvatars is not null && hiddenAvatars.Contains(id)))
                {
                    continue;
                }

                var root = _remoteSkin.State.GetRootRenderPosition(index) + ImpostorBodyOffset(id);
                var (centerOffset, halfExtent) = ResolveCardBounds(remoteMesh, _remoteSkin, index, id);
                var (visible, pixelArea) = RankImpostorView(
                    eye,
                    forward,
                    cosHalfDiagonal,
                    halfDiagonal,
                    root + new Vector3(0f, centerOffset, 0f),
                    halfExtent);
                rankScratch.Add(new ImpostorRank(id, Vector3.Distance(root, eye), visible, pixelArea));
            }

            // V5: like shouldImpostor (llvoavatar.cpp:11168-11178), every built avatar ranked past the
            // full-detail limit is a card unless it is within a couple of metres of the camera. The rank is the
            // official one (visible first, then pixel area), so avatars behind the camera no longer take
            // full-detail slots from those in view.
            rankScratch.Sort(s_compareImpostorRank);
            var rankById = _impostorRankById;
            rankById.Clear();
            foreach (var entry in rankScratch)
            {
                ranked.Add((entry.Id, entry.Distance));
                rankById[entry.Id] = entry;
            }
            // V10: a jelly doll is always an impostor card (llvoavatar.cpp:4517-4520).
            var nextForced = _impostorNextForced;
            nextForced.Clear();
            var jellyAvatars = JellyAvatars;
            // Lite mode: full detail only for the in-view avatars that fit its triangle and draw budget.
            var liteFull = LiteFullAvatars(remoteMesh, layout, rankScratch);
            for (var index = 0; index < ranked.Count; index++)
            {
                var (id, distance) = ranked[index];
                // PF1: avatars over the render-time cap are impostors (isTooSlow, llvoavatar.cpp:4106), and
                // impostor-by-distance lowers the full-detail count.
                if ((ShouldForceImpostor(index, EffectiveFullRemoteAvatars, _impostorForced.Contains(id), ForcedImpostorRankHysteresis)
                        || (liteFull is not null && liteFull.Contains(id) == false)
                        || (jellyAvatars is not null && jellyAvatars.ContainsKey(id))
                        || IsAvatarTooSlow(id))
                    && distance >= ForcedImpostorMinimumDistance
                    && IsCloudedAvatar(id) == false)
                {
                    nextForced.Add(id);
                }
            }

            _impostorForced.Clear();
            _impostorForced.UnionWith(nextForced);
            _impostorFullOutOfView = 0;
            _impostorForcedInView = 0;
            foreach (var entry in rankScratch)
            {
                if (_impostorForced.Contains(entry.Id) == true)
                {
                    _impostorForcedInView += entry.Visible ? 1 : 0;
                }
                else if (entry.Visible == false)
                {
                    _impostorFullOutOfView++;
                }
            }
            foreach (var (id, distance) in ranked)
            {
                if (_impostorForced.Contains(id) == true
                    || distance < _impostorMinimumDistance
                    || IsCloudedAvatar(id) == true)
                {
                    // A loading-cloud avatar draws its particle cloud, never an impostor card
                    // (lldrawpoolavatar.cpp:709-731).
                    continue;
                }

                candidates.Add((id, distance));
            }

            candidates.Sort(static (left, right) => right.Distance.CompareTo(left.Distance));
            // Rank hysteresis: the nearest `limit` candidates always become cards; an avatar that was
            // already a card stays one until it falls `ImpostorRankHysteresis` ranks out of the set.
            var retained = Math.Min(candidates.Count, _impostorLimit + ImpostorRankHysteresis);
            var nextActive = _impostorNextActive;
            nextActive.Clear();
            for (var index = 0; index < retained; index++)
            {
                var id = candidates[index].Id;
                if (ShouldKeepImpostorActive(index, _impostorLimit, _impostorActive.Contains(id), ImpostorRankHysteresis))
                {
                    nextActive.Add(id);
                }
            }

            _impostorActive.Clear();
            foreach (var id in nextActive)
            {
                _impostorActive.Add(id);
            }

            foreach (var (id, distance) in ranked)
            {
                if (_impostorForced.Contains(id) == true)
                {
                    _impostorActive.Add(id);
                    candidates.Add((id, distance));
                }
            }

            PublishLiteCardAvatars();
            PruneImpostorCards(api, layout);

            // Bakes no longer wait for static builds or their paced uploads: the bake draws only the remote
            // avatar arena, and animesh regions rebuild and upload the static scene almost continuously
            // (interval 0 on palette changes), which starved every bake (live Ahern: 0 bakes in minutes).
            // Only a remote-overlay upload, which the bake does read, still defers it (below).
            if (RenderedFrameCount - _remoteAvatarUploadFrame < 2)
            {
                _impostorBakesDeferredForUpload++;
                return;
            }

            // The bake loop runs at most one avatar per frame; this global floor bounds the added
            // render cost when the view turns continuously and every card becomes stale at once.

            // More cards share the bake rate: the floor shrinks with the active count (bakes cost ~0.5 ms).
            var bakeFloorSeconds = ImpostorMinimumBakeSeconds * MathF.Min(1f, MaximumPreferredImpostorCards / (float)Math.Max(1, _impostorActive.Count));
            // Duty-cycle cap: a bake that stalled (live: 15-50 ms right after a remote-overlay upload on a
            // GPU-bound frame) pushes the next one out to 20x its cost, so bakes stay near 5% of frame time.
            bakeFloorSeconds = MathF.Max(bakeFloorSeconds, _lastImpostorBakeMilliseconds * 0.02f);
            if (_liteMode == true)
            {
                // Lite mode: cards stand in for avatars much nearer than usual, so they refresh as fast as one
                // bake per frame allows (the bake draws one avatar's clustered geometry), capped near an eighth
                // of the frame time.
                bakeFloorSeconds = _lastImpostorBakeMilliseconds * 0.008f;
            }
            if (_lastImpostorBakeTimestamp != 0
                && Stopwatch.GetElapsedTime(_lastImpostorBakeTimestamp, now).TotalSeconds < bakeFloorSeconds)
            {
                _impostorSkipReason = "floor";
                return;
            }

            Guid bakeId = Guid.Empty;
            var rootIndex = -1;
            var oldestBake = long.MaxValue;
            var mostOverdue = 0f;
            for (var index = 0; index < candidates.Count; index++)
            {
                var (id, distance) = candidates[index];
                if (_impostorActive.Contains(id) == false)
                {
                    continue;
                }

                var candidateRoot = -1;
                for (var root = 0; root < layout.Roots.Count; root++)
                {
                    if (layout.Roots[root] == id)
                    {
                        candidateRoot = root;
                        break;
                    }
                }

                if (candidateRoot < 0 || RootHasDrawableBatch(remoteMesh, candidateRoot) == false)
                {
                    // No uploaded batches yet (or none built): its bake would be blank. Skipping it here
                    // instead of after the pick keeps a never-baked avatar from winning the oldest-first
                    // choice every frame and starving every other card (live Ahern: stuck at 5 bakes).
                    continue;
                }

                _impostorCards.TryGetValue(id, out var existing);
                var rebakeSeconds = ImpostorRebakeSeconds;
                if (_liteMode == true && rankById.TryGetValue(id, out var rank) == true)
                {
                    if (rank.Visible == false && existing is not null)
                    {
                        // Lite mode: a card that is out of view keeps its old picture.
                        continue;
                    }

                    rebakeSeconds = LiteCardRebakeSeconds(rank.PixelArea);
                }

                var skinRootPosition = _remoteSkin.State.GetRootRenderPosition(candidateRoot);
                var rootPosition = skinRootPosition + ImpostorBodyOffset(id);
                var centerOffset = existing?.CenterOffset ?? ImpostorCenterHeight;
                // The view angle and distance are compared with what the bake recorded, and the bake aimed at
                // the centre of the drawn geometry (BodyOffset), not at the pelvis. Aiming this check at the
                // pelvis made a card whose geometry sits off the body (a rigged pet, a long held item) differ by
                // more than the angle limit on every frame, so it was always stale. The pelvis (rootPosition)
                // stays the reference for the movement test, as TakenCenter records it.
                var target = (existing is null ? rootPosition : skinRootPosition + existing.BodyOffset) + new Vector3(0f, centerOffset, 0f);
                var direction = target - eye;
                if (direction.LengthSquared() < 1e-8f)
                {
                    direction = focus - eye;
                }

                direction = direction.LengthSquared() > 1e-8f ? Vector3.Normalize(direction) : Vector3.UnitZ;
                var eyeDistance = Vector3.Distance(eye, target);
                var stale = existing is null
                    || Stopwatch.GetElapsedTime(existing.LastBakeTimestamp, now).TotalSeconds > rebakeSeconds
                    || Vector3.DistanceSquared(rootPosition, existing.TakenCenter) > ImpostorMaxMoveMeters * ImpostorMaxMoveMeters
                    || Vector3.Dot(direction, existing.TakenDirection) < ImpostorMaxAngleCos
                    || MathF.Abs(eyeDistance - existing.TakenDistance) > existing.TakenDistance * ImpostorMaxDistanceChange;
                if (stale == false)
                {
                    continue;
                }

                // Bake the card that has waited longest, so a continuously turning view does not
                // starve every card but the first in the distance order.
                var timestamp = existing?.LastBakeTimestamp ?? 0;
                if (_liteMode == true)
                {
                    // Lite mode: the card most overdue against its own period, so large near cards refresh most.
                    var overdue = existing is null
                        ? float.MaxValue
                        : (float)(Stopwatch.GetElapsedTime(existing.LastBakeTimestamp, now).TotalSeconds / rebakeSeconds);
                    if (overdue > mostOverdue)
                    {
                        mostOverdue = overdue;
                        bakeId = id;
                        rootIndex = candidateRoot;
                    }
                }
                else if (timestamp < oldestBake)
                {
                    oldestBake = timestamp;
                    bakeId = id;
                    rootIndex = candidateRoot;
                }
            }

            if (rootIndex < 0)
            {
                _impostorSkipReason = "noStaleCard";
                return;
            }

            _impostorSkipReason = "baked";
            var bakeDuringStaticUpload = Volatile.Read(ref _pendingStaticBuild) is not null || _staticUpload is not null;

            try
            {
                EnsureImpostorBakeResources(api);
                var newCard = _impostorCards.ContainsKey(bakeId) == false;
                var card = EnsureImpostorCard(api, bakeId);
                var rebake = card.BakeCount > 0;
                if (rebake == true && card.BackTexture == 0)
                {
                    card.BackTexture = CreateImpostorColorTexture(api);
                }

                AttachImpostorColorTexture(api, rebake == true ? card.BackTexture : card.Texture);
                var depthBake = AttachLiteCardDepth(api, card, rebake);
                var started = Stopwatch.GetTimestamp();
                var (centerOffset, halfExtent) = ResolveCardBounds(remoteMesh, _remoteSkin, rootIndex, bakeId);
                var pelvisOffset = ImpostorBodyOffset(bakeId);
                var bodyOffset = pelvisOffset;
                if (TrySampleCardBounds(remoteMesh, _remoteSkin, rootIndex, out var sampledCenter, out var sampledHalfExtent) == true)
                {
                    // The window that holds what will be drawn, as it is posed right now.
                    bodyOffset = new Vector3(sampledCenter.X, 0f, sampledCenter.Z);
                    centerOffset = sampledCenter.Y;
                    halfExtent = sampledHalfExtent;
                }

                var target = _remoteSkin.State.GetRootRenderPosition(rootIndex) + bodyOffset + new Vector3(0f, centerOffset, 0f);
                if (Vector3.DistanceSquared(eye, target) < 1e-6f)
                {
                    target = focus;
                }

                var (bakeNear, bakeFar) = depthBake == true ? LiteCardDepthRange(Vector3.Distance(eye, target), halfExtent) : (0f, 0f);
                RenderAvatarBake(api, remoteMesh, _remoteAvatarVertexArray, _remoteSkin, bakeId, eye, target, halfExtent, nearPlane: bakeNear, farPlane: bakeFar, transmittanceAlpha: depthBake);
                if (depthBake == true)
                {
                    // Other bakes (profiles, non-lite cards) keep using the shared depth buffer.
                    api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.DepthAttachment, OpenGlApi.Texture2D, _impostorDepthTexture, 0);
                }

                var takenRoot = _remoteSkin.State.GetRootRenderPosition(rootIndex) + pelvisOffset;
                card.BodyOffset = bodyOffset;
                var takenDirection = target - eye;
                card.TakenCenter = takenRoot;
                card.TakenDistance = Vector3.Distance(eye, target);
                card.TakenDirection = takenDirection.LengthSquared() > 1e-8f
                    ? Vector3.Normalize(takenDirection)
                    : Vector3.UnitZ;
                card.CenterOffset = centerOffset;
                card.HalfExtent = halfExtent;
                var completed = Stopwatch.GetTimestamp();
                card.LastBakeTimestamp = completed;
                _lastImpostorBakeTimestamp = completed;
                if (rebake == true)
                {
                    (card.Texture, card.BackTexture) = (card.BackTexture, card.Texture);
                    if (depthBake == true)
                    {
                        (card.DepthTexture, card.BackDepthTexture) = (card.BackDepthTexture, card.DepthTexture);
                    }
                }

                card.DepthNear = bakeNear;
                card.DepthFar = bakeFar;

                card.BakeCount++;
                Interlocked.Increment(ref _impostorBakesCompleted);
                _lastImpostorBakeMilliseconds = (float)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                _maxImpostorBakeMilliseconds = MathF.Max(_maxImpostorBakeMilliseconds, _lastImpostorBakeMilliseconds);
                if (_lastImpostorBakeMilliseconds > 10f)
                {
                    _slowImpostorBakes++;
                    _lastSlowImpostorBake = new
                    {
                        milliseconds = MathF.Round(_lastImpostorBakeMilliseconds, 2),
                        newCard,
                        staticUploading = bakeDuringStaticUpload,
                        framesSinceStaticUpload = RenderedFrameCount - _staticUploadFrame,
                        framesSinceRemoteUpload = RenderedFrameCount - _remoteAvatarUploadFrame,
                        frameTextureUploadMs = Math.Round(_stageTimings.TextureUploadMilliseconds, 2),
                        frameMeshUploadMs = Math.Round(_stageTimings.MeshUploadMilliseconds, 2),
                        clearMs = Math.Round(_bakeClearTicks * 1000.0 / Stopwatch.Frequency, 2),
                        opaqueMs = Math.Round(_bakeOpaqueTicks * 1000.0 / Stopwatch.Frequency, 2),
                        opaqueDraws = _bakeOpaqueDraws,
                        blendDraws = _bakeBlendDraws,
                        maxDrawMs = Math.Round(_bakeMaxDrawTicks * 1000.0 / Stopwatch.Frequency, 2),
                        maxDrawIndex = _bakeMaxDrawIndex,
                    };
                }
            }
            catch (Exception exception)
            {
                // Without a usable framebuffer/program the tier falls back to full geometry.
                _impostorsEnabled = false;
                Trace.TraceWarning($"Avatar impostors disabled: {exception.Message}");
            }
            finally
            {
                api.DepthMask(true);
                api.Disable(OpenGlApi.Blend);
                api.Enable(OpenGlApi.DepthTest);
                SetCullFace(api, true);
                api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)restoreFramebuffer));
                api.Viewport(0, 0, restoreWidth, restoreHeight);
            }
        }

        /// <summary>
        /// Drops cards for avatars that left the overlay. The pool cap is enforced when a new card is
        /// created, so this only follows avatar churn.
        /// </summary>
        /// <summary>True while the avatar is in the appearance loading-cloud state.</summary>
        private bool IsCloudedAvatar(Guid avatarId)
        {
            return Scene is { } scene
                && scene.TryGetObject(avatarId, out var avatar)
                && avatar is not null
                && avatar.AppearanceLoaded == false;
        }

        // Per skin root: whether the remote overlay mesh has a batch for it; rebuilt when the mesh changes.
        private bool[] _impostorRootHasBatch = [];
        private object? _impostorRootHasBatchMesh;

        /// <summary>
        /// True when the remote overlay mesh has at least one batch for this skin root. Never create a card
        /// for an avatar whose batches have not uploaded: its bake would be blank, and IsImpostorBatch
        /// would hide nothing while the card covered it.
        /// </summary>
        private bool RootHasDrawableBatch(WorldMesh remoteMesh, int rootIndex)
        {
            if (ReferenceEquals(_impostorRootHasBatchMesh, remoteMesh) == false)
            {
                var maximumRoot = -1;
                foreach (var batch in remoteMesh.Batches)
                {
                    maximumRoot = Math.Max(maximumRoot, batch.SkinRoot);
                }

                var flags = _impostorRootHasBatch.Length > maximumRoot ? _impostorRootHasBatch : new bool[maximumRoot + 1];
                Array.Clear(flags);
                foreach (var batch in remoteMesh.Batches)
                {
                    if (batch.SkinRoot >= 0)
                    {
                        flags[batch.SkinRoot] = true;
                    }
                }

                _impostorRootHasBatch = flags;
                _impostorRootHasBatchMesh = remoteMesh;
            }

            return rootIndex >= 0 && rootIndex < _impostorRootHasBatch.Length && _impostorRootHasBatch[rootIndex];
        }

        private void PruneImpostorCards(OpenGlApi api, WorldSkinLayout layout)
        {
            var stale = _impostorStaleIds;
            stale.Clear();
            var hiddenAvatars = HiddenAvatars;
            foreach (var (id, _) in _impostorCards)
            {
                if (layout.Roots.Contains(id) == false
                    || (hiddenAvatars is not null && hiddenAvatars.Contains(id))
                    || IsCloudedAvatar(id) == true)
                {
                    stale.Add(id);
                }
            }

            foreach (var id in stale)
            {
                DeleteImpostorCard(api, id);
            }
        }

        private ImpostorCard EnsureImpostorCard(OpenGlApi api, Guid avatarId)
        {
            if (_impostorCards.TryGetValue(avatarId, out var card))
            {
                return card;
            }

            if (_impostorCards.Count >= MaximumImpostorCards)
            {
                // A card nobody draws goes first; among equals the oldest bake.
                Guid? oldest = null;
                var oldestTimestamp = long.MaxValue;
                var oldestActive = true;
                foreach (var (id, existing) in _impostorCards)
                {
                    var active = _impostorActive.Contains(id);
                    if ((active == false && oldestActive == true)
                        || (active == oldestActive && existing.LastBakeTimestamp < oldestTimestamp))
                    {
                        oldest = id;
                        oldestTimestamp = existing.LastBakeTimestamp;
                        oldestActive = active;
                    }
                }

                if (oldest is { } evict)
                {
                    DeleteImpostorCard(api, evict);
                }
            }

            card = new ImpostorCard { Texture = CreateImpostorColorTexture(api) };
            _impostorCards[avatarId] = card;
            return card;
        }

        private void DeleteImpostorCard(OpenGlApi api, Guid avatarId)
        {
            if (_impostorCards.Remove(avatarId, out var card))
            {
                DeleteImpostorCardTextures(api, card);
            }
        }

        private static void DeleteImpostorCardTextures(OpenGlApi api, ImpostorCard card)
        {
            var texture = card.Texture;
            if (texture != 0)
            {
                api.DeleteTextures(1, ref texture);
            }

            var back = card.BackTexture;
            if (back != 0)
            {
                api.DeleteTextures(1, ref back);
            }

            var depth = card.DepthTexture;
            if (depth != 0)
            {
                api.DeleteTextures(1, ref depth);
            }

            var backDepth = card.BackDepthTexture;
            if (backDepth != 0)
            {
                api.DeleteTextures(1, ref backDepth);
            }
        }

        /// <summary>
        /// True when this remote batch belongs to an avatar that has a bake and must be hidden from the
        /// main scene pass; the billboard drawn afterwards represents it. Batches of candidates without
        /// a bake stay visible.
        /// </summary>
        private bool IsImpostorBatch(WorldDrawBatch batch, SkinPaletteBinding? skin, Vector3 eye)
        {
            if (_impostorsEnabled == false
                || _impostorCards.Count == 0
                || skin?.State.Layout is not { } layout
                || batch.SkinRoot < 0
                || batch.SkinRoot >= layout.Roots.Count)
            {
                return false;
            }

            var avatarId = layout.Roots[batch.SkinRoot];
            if (_impostorActive.Contains(avatarId) == false
                || _impostorCards.ContainsKey(avatarId) == false)
            {
                return false;
            }

            // Close avatars switch back to full geometry immediately even before their card is evicted.
            if (Vector3.Distance(skin.State.GetRootRenderPosition(batch.SkinRoot), eye) < ImpostorDistanceGate(avatarId))
            {
                return false;
            }

            _impostorBatchesSkipped++;
            return true;
        }

        /// <summary>
        /// Shadow-pass variant: an avatar represented by a card does not cast a shadow (official
        /// lldrawpoolavatar.cpp:381-385 parity). The distance gate uses the main camera, not the light,
        /// so a close avatar whose card was dropped immediately regains its shadow.
        /// </summary>
        private bool IsImpostorShadowBatch(WorldDrawBatch batch, SkinPaletteBinding? skin)
        {
            if (_impostorsEnabled == false
                || _impostorCards.Count == 0
                || skin?.State.Layout is not { } layout
                || batch.SkinRoot < 0
                || batch.SkinRoot >= layout.Roots.Count)
            {
                return false;
            }

            var avatarId = layout.Roots[batch.SkinRoot];
            return _impostorActive.Contains(avatarId)
                && _impostorCards.ContainsKey(avatarId)
                && Vector3.Distance(skin.State.GetRootRenderPosition(batch.SkinRoot), _mainRenderCameraPosition)
                    >= ImpostorDistanceGate(avatarId);
        }

        /// <summary>
        /// Rank-based hysteresis for the active card set. The nearest <paramref name="limit"/> candidates
        /// enter immediately; an already-active avatar is retained while it stays within the hysteresis
        /// window, so small rank changes do not toggle its full geometry.
        /// </summary>
        internal static bool ShouldKeepImpostorActive(int rank, int limit, bool wasActive, int hysteresis)
        {
            return rank < limit || (wasActive && rank < limit + hysteresis);
        }

        /// <summary>
        /// True when the avatar at this nearest-first <paramref name="rank"/> must be a card: past the
        /// full-detail limit, or already a card and still within <paramref name="hysteresis"/> ranks of it,
        /// so an avatar crossing the boundary does not toggle between card and geometry.
        /// </summary>
        internal static bool ShouldForceImpostor(int rank, int fullLimit, bool wasForced, int hysteresis)
        {
            return rank >= fullLimit || (wasForced && rank >= fullLimit - hysteresis);
        }

        /// <summary>Camera distance below which the avatar draws full geometry instead of its card.</summary>
        private float ImpostorDistanceGate(Guid avatarId)
        {
            return _impostorForced.Contains(avatarId) ? ForcedImpostorMinimumDistance : _impostorMinimumDistance;
        }
        /// <summary>
        /// True when the batch belongs to a jelly-dolled remote avatar. LLDrawPoolAvatar::renderShadow
        /// returns for every non-normal overall appearance, so jelly dolls cast no shadow at all
        /// (lldrawpoolavatar.cpp:372-385).
        /// </summary>
        private bool IsJellyShadowBatch(WorldDrawBatch batch)
        {
            if (JellyAvatars is not { Count: > 0 } jelly
                || _remoteSkin.State.Layout is not { } layout
                || batch.SkinRoot < 0
                || batch.SkinRoot >= layout.Roots.Count)
            {
                return false;
            }

            return jelly.ContainsKey(layout.Roots[batch.SkinRoot]);
        }

        /// <summary>
        /// Draws one camera-facing card per baked impersonated avatar inside the scene pass, after the opaque
        /// batches and before any transparent one. Like the official impostor (drawn in the avatar pool's
        /// opaque pass with alpha test 0.01 and depth writes, lldrawpoolavatar.cpp:498,557) the card writes
        /// depth where it is not clear, so later glass, water and particles sort against it instead of
        /// being painted over. The card spans the same window the bake framed; its edge texels still blend
        /// over the finished opaque scene.
        /// </summary>
        private void DrawImpostorBillboards(
            OpenGlApi api,
            Matrix4x4 viewProjection,
            Vector3 eye,
            Vector3 focus)
        {
            _impostorCardsDrawn = 0;
            if (_impostorsEnabled == false
                || _impostorCards.Count == 0
                || _activeRemoteAvatarMesh?.Batches.Count is not > 0
                || _remoteSkin.State.Layout is not { Roots.Count: > 0 } layout)
            {
                return;
            }

            var cameraForward = focus - eye;
            if (cameraForward.LengthSquared() < 1e-8f)
            {
                return;
            }

            cameraForward = Vector3.Normalize(cameraForward);
            if (EnsureImpostorBillboardResources(api) == false)
            {
                return;
            }

            api.UseProgram(_impostorProgram);            api.UniformMatrix4fv(_impostorViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.Uniform1i(_impostorTextureLocation, 0);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindVertexArray(_impostorVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _impostorVertexBuffer);
            api.Enable(OpenGlApi.DepthTest);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            api.DepthMask(true);
            SetCullFace(api, false);
            var hiddenAvatars = HiddenAvatars;
            var depthProgramBound = false;
            var depthProgramPrepared = false;
            for (var index = 0; index < layout.Roots.Count; index++)
            {
                var id = layout.Roots[index];
                if (id == Guid.Empty
                    || (hiddenAvatars is not null && hiddenAvatars.Contains(id))
                    || _impostorActive.Contains(id) == false
                    || _impostorCards.TryGetValue(id, out var card) == false
                    || card.LastBakeTimestamp == 0)
                {
                    continue;
                }

                var rootPosition = _remoteSkin.State.GetRootRenderPosition(index);
                if (Vector3.Distance(rootPosition, eye) < ImpostorDistanceGate(id))
                {
                    continue;
                }

                var center = rootPosition + card.BodyOffset + new Vector3(0f, card.CenterOffset, 0f);
                var toEye = eye - center;
                if (toEye.LengthSquared() < 1e-6f)
                {
                    continue;
                }

                var forward = -toEye;
                if (Vector3.Dot(forward, cameraForward) <= 0f)
                {
                    continue;
                }

                toEye = Vector3.Normalize(toEye);
                // A vertical card: world up is the image's up axis, and the right axis is the camera's
                // right axis at the bake (cross(up, toEye) is the look-at right for forward = -toEye).
                var right = Vector3.Cross(Vector3.UnitY, toEye);
                if (right.LengthSquared() < 1e-6f)
                {
                    right = Vector3.Cross(Vector3.UnitZ, toEye);
                }

                if (right.LengthSquared() < 1e-6f)
                {
                    continue;
                }

                right = Vector3.Normalize(right);
                // Lite mode cards carry their bake's depth, so the scene cuts them where it would cut the avatar.
                // The program follows the card's own format, not the current mode: a depth card's colour is
                // premultiplied over a (0,0,0,1) clear with alpha as transmittance, and drawn by the flat program
                // (after lite mode or its depth cards were switched off) it was an opaque black square until its
                // next bake.
                var depthCard = card.DepthFar > 0f
                    && card.DepthTexture != 0
                    && api.BlendFuncSeparate is not null
                    && EnsureLiteCardProgram(api) == true;
                if (depthCard != depthProgramBound)
                {
                    depthProgramBound = depthCard;
                    api.UseProgram(depthCard == true ? _liteCardProgram : _impostorProgram);
                    if (depthCard == true)
                    {
                        // A depth card's colour is premultiplied and its alpha is what shows through. The scene's
                        // own alpha stays as it is: the fragment's alpha is a blend factor, not a coverage to store.
                        api.BlendFuncSeparate!(OpenGlApi.One, OpenGlApi.SourceAlpha, OpenGlApi.Zero, OpenGlApi.One);
                    }
                    else
                    {
                        api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
                    }
                    if (depthCard == true && depthProgramPrepared == false)
                    {
                        depthProgramPrepared = true;
                        api.UniformMatrix4fv(_liteCardViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
                        api.Uniform1i(_liteCardTextureLocation, 0);
                        api.Uniform1i(_liteCardDepthLocation, 1);
                        api.Uniform3f(_liteCardEyeLocation, eye.X, eye.Y, eye.Z);
                    }
                }

                if (depthCard == true)
                {
                    api.Uniform3f(_liteCardForwardLocation, card.TakenDirection.X, card.TakenDirection.Y, card.TakenDirection.Z);
                    api.Uniform2f(_liteCardRangeLocation, card.DepthNear, card.DepthFar);
                    api.ActiveTexture(OpenGlApi.Texture0 + 1);
                    api.BindTexture(OpenGlApi.Texture2D, card.DepthTexture);
                    api.ActiveTexture(OpenGlApi.Texture0);
                }

                var cardExtent = card.HalfExtent;
                WriteImpostorCardVertices(center, right, cardExtent);
                var data = _impostorVertexData;
                var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
                try
                {
                    api.BufferData(
                        OpenGlApi.ArrayBuffer,
                        new IntPtr(data.Length * sizeof(float)),
                        handle.AddrOfPinnedObject(),
                        OpenGlApi.DynamicDraw);
                }
                finally
                {
                    handle.Free();
                }

                api.BindTexture(OpenGlApi.Texture2D, card.Texture);
                api.DrawArrays(OpenGlApi.Triangles, 0, ImpostorCardVertices);
                _impostorCardsDrawn++;
            }

            // Restore the world pass's expectations: the scene pass continues with the world program. The
            // texture binding and blend caches do not know about the direct binds above, so drop them.
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
            api.DepthMask(true);
            api.Enable(OpenGlApi.DepthTest);
            SetCullFace(api, true);
            api.Disable(OpenGlApi.Blend);
            _activeMaterialTextureUnit = -1;
            InvalidateMaterialTextureBindings();
            InvalidateBlendStateCache();
        }

        /// <summary>Fills two triangles of a world-space, vertical, camera-facing card.</summary>
        private void WriteImpostorCardVertices(Vector3 center, Vector3 right, float halfExtent)
        {
            var data = _impostorVertexData;
            var up = Vector3.UnitY;
            var left = center - (right * halfExtent) - (up * halfExtent);
            var rightBottom = center + (right * halfExtent) - (up * halfExtent);
            var rightTop = center + (right * halfExtent) + (up * halfExtent);
            var leftTop = center - (right * halfExtent) + (up * halfExtent);
            WriteVertex(data, 0, left, 0f, 0f);
            WriteVertex(data, 1, rightBottom, 1f, 0f);
            WriteVertex(data, 2, rightTop, 1f, 1f);
            WriteVertex(data, 3, left, 0f, 0f);
            WriteVertex(data, 4, rightTop, 1f, 1f);
            WriteVertex(data, 5, leftTop, 0f, 1f);
        }

        private static void WriteVertex(float[] data, int vertex, Vector3 position, float u, float v)
        {
            var offset = vertex * ImpostorCardFloatsPerVertex;
            data[offset] = position.X;
            data[offset + 1] = position.Y;
            data[offset + 2] = position.Z;
            data[offset + 3] = u;
            data[offset + 4] = v;
        }

        /// <summary>Releases the card textures, billboard program and shared bake target on GL teardown.</summary>
        private void DeleteImpostorResources(OpenGlApi api)
        {
            DeleteAvatarProfileQuery(api);
            var pending = Interlocked.Exchange(ref _pendingImpostorBake, null);
            pending?.Completion.TrySetResult(null);
            foreach (var card in _impostorCards.Values)
            {
                DeleteImpostorCardTextures(api, card);
            }

            _impostorCards.Clear();
            _impostorCardsDrawn = 0;
            _impostorBatchesSkipped = 0;
            _impostorBakesCompleted = 0;
            _lastImpostorBakeTimestamp = 0;
            if (_impostorProgram != 0)
            {
                api.DeleteProgram(_impostorProgram);
                _impostorProgram = 0;
            }

            DeleteLiteCardProgram(api);

            if (_impostorVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _impostorVertexBuffer);
            }

            if (_impostorVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _impostorVertexArray);
            }

            _impostorShaderFailed = false;
            DeleteImpostorBakeResources(api);
            DeleteAppearanceHintResources(api);
        }

        /// <summary>Compiles the card program and creates its VAO on first use after context creation.</summary>
        private bool EnsureImpostorBillboardResources(OpenGlApi api)
        {
            if (_impostorProgram != 0)
            {
                return true;
            }

            if (_impostorShaderFailed)
            {
                return false;
            }

            var errors = new List<string>();
            foreach (var sources in GetImpostorBillboardShaderSources())
            {
                try
                {
                    _impostorProgram = CreateLinkedProgram(api, sources.VertexShader, sources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    errors.Add($"{sources.Name}: {exception.Message}");
                }
            }

            if (_impostorProgram == 0)
            {
                _impostorShaderFailed = true;
                Trace.TraceWarning($"Impostor billboard shaders unavailable: {string.Join(" | ", errors)}");
                return false;
            }

            _impostorViewProjectionLocation = api.GetUniformLocation(_impostorProgram, "uViewProjection");
            _impostorTextureLocation = api.GetUniformLocation(_impostorProgram, "uImpostorTexture");
            api.GenVertexArrays(1, out _impostorVertexArray);
            api.GenBuffers(1, out _impostorVertexBuffer);
            api.BindVertexArray(_impostorVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _impostorVertexBuffer);
            const int stride = ImpostorCardFloatsPerVertex * sizeof(float);
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, stride, IntPtr.Zero);
            api.EnableVertexAttribArray(2);
            api.VertexAttribPointer(2, 2, OpenGlApi.Float, false, stride, new IntPtr(3 * sizeof(float)));
            api.BindVertexArray(_vertexArray);
            return true;
        }

        /// <summary>
        /// GLSL for the world-space impostor card, with the same dialect fallbacks as the name-tag pass.
        /// The bake already contains scene lighting and fog, so the card samples it directly.
        /// </summary>
        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetImpostorBillboardShaderSources()
        {
            const string ModernVertex = """
                in vec3 aPosition;
                in vec2 aTextureCoordinate;
                uniform mat4 uViewProjection;
                out vec2 vTextureCoordinate;
                void main()
                {
                    gl_Position = uViewProjection * vec4(aPosition, 1.0);
                    vTextureCoordinate = aTextureCoordinate;
                }
                """;
            const string ModernFragment = """
                uniform sampler2D uImpostorTexture;
                in vec2 vTextureCoordinate;
                out vec4 outputColor;
                void main()
                {
                    vec4 color = texture(uImpostorTexture, vTextureCoordinate);
                    if (color.a < 0.01)
                    {
                        discard;
                    }
                    outputColor = color;
                }
                """;
            const string CompatibilityVertex = """
                attribute vec3 aPosition;
                attribute vec2 aTextureCoordinate;
                uniform mat4 uViewProjection;
                varying vec2 vTextureCoordinate;
                void main()
                {
                    gl_Position = uViewProjection * vec4(aPosition, 1.0);
                    vTextureCoordinate = aTextureCoordinate;
                }
                """;
            const string CompatibilityFragment = """
                uniform sampler2D uImpostorTexture;
                varying vec2 vTextureCoordinate;
                void main()
                {
                    vec4 color = texture2D(uImpostorTexture, vTextureCoordinate);
                    if (color.a < 0.01)
                    {
                        discard;
                    }
                    gl_FragColor = color;
                }
                """;

            return
            [
                ("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + ModernVertex, "#version 300 es\nprecision highp float;\nprecision highp int;\n" + ModernFragment),
                ("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + CompatibilityVertex, "#version 100\nprecision mediump float;\n" + CompatibilityFragment),
                ("GLSL 1.50", "#version 150\n" + ModernVertex, "#version 150\n" + ModernFragment),
                ("GLSL 1.20", "#version 120\n" + CompatibilityVertex, "#version 120\n" + CompatibilityFragment),
            ];
        }
    }
}
