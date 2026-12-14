using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    public sealed partial class WorldViewport
    {
        // Phase-1 avatar impostors: the farthest remote avatars get a per-avatar 256x256 bake of their
        // own overlay batches, rendered from the main camera eye once every couple of seconds, and are
        // then drawn as camera-facing cards instead of their full skinned batches. Candidates without
        // a bake still draw their full geometry, so enabling the tier never leaves a hole.
        private const float ImpostorRebakeSeconds = 2f;
        // Official impostor pictures are refreshed on a distance-scaled period and immediately when
        // the view turns or the avatar moves (LLVOAvatar::needsImpostorUpdate): near avatars more
        // often, far avatars at most about once a second.
        private const float ImpostorMaxAngleCos = 0.99756f; // 4 degrees
        private const float ImpostorMaxMoveMeters = 0.3f;
        private const float ImpostorMinimumBakeSeconds = 0.2f;
        private const int MaximumImpostorCards = 8;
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
            public uint Texture { get; init; }

            public long LastBakeTimestamp { get; set; }

            public int BakeCount { get; set; }

            /// <summary>Vertical centre of the baked window above the avatar root, in render units.</summary>
            public float CenterOffset { get; set; } = ImpostorCenterHeight;

            /// <summary>Half the baked window's world height; the card uses the same extent.</summary>
            public float HalfExtent { get; set; } = ImpostorHalfHeight;

            /// <summary>Avatar root position when the picture was taken; a 0.3 m move makes it stale.</summary>
            public Vector3 TakenCenter { get; set; }

            /// <summary>Normalized eye-to-avatar direction at bake time; a 4 degree turn makes it stale.</summary>
            public Vector3 TakenDirection { get; set; }
        }

        private readonly Dictionary<Guid, ImpostorCard> _impostorCards = [];
        private readonly List<(Guid Id, float Distance)> _impostorCandidates = [];
        private readonly List<Guid> _impostorStaleIds = [];
        private readonly HashSet<Guid> _impostorActive = [];
        private readonly HashSet<Guid> _impostorNextActive = [];
        private Vector3 _mainRenderCameraPosition;
        private bool _impostorsEnabled = true;
        private int _impostorLimit = DefaultImpostorLimit;
        private float _impostorMinimumDistance = DefaultImpostorMinimumDistance;
        private long _impostorBakesCompleted;
        private long _lastImpostorBakeTimestamp;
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
            _impostorLimit = Math.Clamp(limit, 1, MaximumImpostorCards);
            _impostorMinimumDistance = MathF.Max(1f, minimumDistance);
            if (enabled == false)
            {
                _impostorActive.Clear();
                _impostorNextActive.Clear();
            }

            RequestNextFrameRendering();
        }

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
            var halfExtent = Math.Clamp(local.Height * 0.5f * verticalScale * 1.08f, 0.4f, 3f);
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
            for (var index = 0; index < layout.Roots.Count; index++)
            {
                var id = layout.Roots[index];
                if (id == Guid.Empty
                    || (hiddenAvatars is not null && hiddenAvatars.Contains(id))
                    || IsCloudedAvatar(id) == true)
                {
                    // A loading-cloud avatar draws its particle cloud, never an impostor card
                    // (lldrawpoolavatar.cpp:709-731).
                    continue;
                }

                var distance = Vector3.Distance(_remoteSkin.State.GetRootRenderPosition(index), eye);
                if (distance >= _impostorMinimumDistance)
                {
                    candidates.Add((id, distance));
                }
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

            PruneImpostorCards(api, layout);

            // A static rebuild is already competing for the render/UI threads; keep the existing
            // pictures until it finishes instead of adding avatar renders and bakes to the hitch.
            if (_meshBuild is { IsCompleted: false }
                || Volatile.Read(ref _pendingStaticBuild) is not null
                || _staticUpload is not null)
            {
                return;
            }

            // The bake loop runs at most one avatar per frame; this global floor bounds the added
            // render cost when the view turns continuously and every card becomes stale at once.
            if (_lastImpostorBakeTimestamp != 0
                && Stopwatch.GetElapsedTime(_lastImpostorBakeTimestamp, now).TotalSeconds < ImpostorMinimumBakeSeconds)
            {
                return;
            }

            Guid bakeId = Guid.Empty;
            var rootIndex = -1;
            var oldestBake = long.MaxValue;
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

                if (candidateRoot < 0)
                {
                    continue;
                }

                _impostorCards.TryGetValue(id, out var existing);
                var rootPosition = _remoteSkin.State.GetRootRenderPosition(candidateRoot);
                var centerOffset = existing?.CenterOffset ?? ImpostorCenterHeight;
                var target = rootPosition + new Vector3(0f, centerOffset, 0f);
                var direction = target - eye;
                if (direction.LengthSquared() < 1e-8f)
                {
                    direction = focus - eye;
                }

                direction = direction.LengthSquared() > 1e-8f ? Vector3.Normalize(direction) : Vector3.UnitZ;
                // Distance-scaled period (LLVOAvatar refreshes near impostors more often), plus the
                // official immediate refresh when the view turned 4 degrees or the avatar moved 0.3 m.
                var period = MathF.Min(ImpostorRebakeSeconds, 0.15f + (distance / 60f));
                var stale = existing is null
                    || Stopwatch.GetElapsedTime(existing.LastBakeTimestamp, now).TotalSeconds > period
                    || Vector3.DistanceSquared(rootPosition, existing.TakenCenter) > ImpostorMaxMoveMeters * ImpostorMaxMoveMeters
                    || Vector3.Dot(direction, existing.TakenDirection) < ImpostorMaxAngleCos;
                if (stale == false)
                {
                    continue;
                }

                // Bake the card that has waited longest, so a continuously turning view does not
                // starve every card but the first in the distance order.
                var timestamp = existing?.LastBakeTimestamp ?? 0;
                if (timestamp < oldestBake)
                {
                    oldestBake = timestamp;
                    bakeId = id;
                    rootIndex = candidateRoot;
                }
            }

            if (rootIndex < 0)
            {
                return;
            }

            // Never create a card for an avatar whose overlay batches have not uploaded yet: its bake
            // would be blank, and IsImpostorBatch would hide the full geometry behind it.
            var hasDrawableBatch = false;
            foreach (var batch in remoteMesh.Batches)
            {
                if (batch.SkinRoot == rootIndex)
                {
                    hasDrawableBatch = true;
                    break;
                }
            }

            if (hasDrawableBatch == false)
            {
                return;
            }

            try
            {
                EnsureImpostorBakeResources(api);
                var card = EnsureImpostorCard(api, bakeId);
                AttachImpostorColorTexture(api, card.Texture);
                var started = Stopwatch.GetTimestamp();
                var (centerOffset, halfExtent) = ResolveImpostorBounds(remoteMesh, _remoteSkin, rootIndex);
                var target = _remoteSkin.State.GetRootRenderPosition(rootIndex) + new Vector3(0f, centerOffset, 0f);
                if (Vector3.DistanceSquared(eye, target) < 1e-6f)
                {
                    target = focus;
                }

                RenderAvatarBake(api, remoteMesh, _remoteAvatarVertexArray, _remoteSkin, bakeId, eye, target, halfExtent);
                var takenRoot = _remoteSkin.State.GetRootRenderPosition(rootIndex);
                var takenDirection = target - eye;
                card.TakenCenter = takenRoot;
                card.TakenDirection = takenDirection.LengthSquared() > 1e-8f
                    ? Vector3.Normalize(takenDirection)
                    : Vector3.UnitZ;
                card.CenterOffset = centerOffset;
                card.HalfExtent = halfExtent;
                var completed = Stopwatch.GetTimestamp();
                card.LastBakeTimestamp = completed;
                _lastImpostorBakeTimestamp = completed;
                card.BakeCount++;
                Interlocked.Increment(ref _impostorBakesCompleted);
                _lastImpostorBakeMilliseconds = (float)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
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
                Guid? oldest = null;
                var oldestTimestamp = long.MaxValue;
                foreach (var (id, existing) in _impostorCards)
                {
                    if (existing.LastBakeTimestamp < oldestTimestamp)
                    {
                        oldest = id;
                        oldestTimestamp = existing.LastBakeTimestamp;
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
            if (_impostorCards.Remove(avatarId, out var card) && card.Texture != 0)
            {
                var texture = card.Texture;
                api.DeleteTextures(1, ref texture);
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
            if (Vector3.Distance(skin.State.GetRootRenderPosition(batch.SkinRoot), eye) < _impostorMinimumDistance)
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
                    >= _impostorMinimumDistance;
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
        /// Draws one camera-facing card per baked impersonated avatar after the scene pass. The card
        /// spans the same 3 m vertical/horizontal window the bake framed, is alpha-blended without depth
        /// writes, and tests against the scene depth buffer, so nearer geometry still occludes it.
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
            api.DepthMask(false);
            SetCullFace(api, false);
            var hiddenAvatars = HiddenAvatars;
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
                if (Vector3.Distance(rootPosition, eye) < _impostorMinimumDistance)
                {
                    continue;
                }

                var center = rootPosition + new Vector3(0f, card.CenterOffset, 0f);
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
                WriteImpostorCardVertices(center, right, card.HalfExtent);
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

            // Restore the world pass's expectations. The texture binding cache does not know about the
            // direct bind above, so drop it; the next pass binds what it needs.
            api.BindVertexArray(_vertexArray);
            api.DepthMask(true);
            api.Enable(OpenGlApi.DepthTest);
            SetCullFace(api, true);
            api.Disable(OpenGlApi.Blend);
            _activeMaterialTextureUnit = -1;
            InvalidateMaterialTextureBindings();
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
            var pending = Interlocked.Exchange(ref _pendingImpostorBake, null);
            pending?.Completion.TrySetResult(null);
            foreach (var card in _impostorCards.Values)
            {
                var texture = card.Texture;
                if (texture != 0)
                {
                    api.DeleteTextures(1, ref texture);
                }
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
                    if (color.a < 0.02)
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
                    if (color.a < 0.02)
                    {
                        discard;
                    }
                    gl_FragColor = color;
                }
                """;

            return
            [
                ("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + ModernVertex, "#version 300 es\nprecision mediump float;\n" + ModernFragment),
                ("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + CompatibilityVertex, "#version 100\nprecision mediump float;\n" + CompatibilityFragment),
                ("GLSL 1.50", "#version 150\n" + ModernVertex, "#version 150\n" + ModernFragment),
                ("GLSL 1.20", "#version 120\n" + CompatibilityVertex, "#version 120\n" + CompatibilityFragment),
            ];
        }
    }
}
