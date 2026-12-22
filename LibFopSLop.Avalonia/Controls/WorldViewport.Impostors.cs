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
        private const int MaximumImpostorCards = MaximumPreferredImpostorCards + WorldAvatarOverlayBuilder.DefaultMaximumCardAvatars;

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

            /// <summary>Avatar root position when the picture was taken; a 0.3 m move makes it stale.</summary>
            public Vector3 TakenCenter { get; set; }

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

                var root = _remoteSkin.State.GetRootRenderPosition(index);
                var (centerOffset, halfExtent) = ResolveImpostorBounds(remoteMesh, _remoteSkin, index);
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
            foreach (var entry in rankScratch)
            {
                ranked.Add((entry.Id, entry.Distance));
            }
            // V10: a jelly doll is always an impostor card (llvoavatar.cpp:4517-4520).
            var nextForced = _impostorNextForced;
            nextForced.Clear();
            var jellyAvatars = JellyAvatars;
            for (var index = 0; index < ranked.Count; index++)
            {
                var (id, distance) = ranked[index];
                // PF1: avatars over the render-time cap are impostors (isTooSlow, llvoavatar.cpp:4106), and
                // impostor-by-distance lowers the full-detail count.
                if ((ShouldForceImpostor(index, EffectiveFullRemoteAvatars, _impostorForced.Contains(id), ForcedImpostorRankHysteresis)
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
            if (_lastImpostorBakeTimestamp != 0
                && Stopwatch.GetElapsedTime(_lastImpostorBakeTimestamp, now).TotalSeconds < bakeFloorSeconds)
            {
                _impostorSkipReason = "floor";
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

                if (candidateRoot < 0 || RootHasDrawableBatch(remoteMesh, candidateRoot) == false)
                {
                    // No uploaded batches yet (or none built): its bake would be blank. Skipping it here
                    // instead of after the pick keeps a never-baked avatar from winning the oldest-first
                    // choice every frame and starving every other card (live Ahern: stuck at 5 bakes).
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
                var eyeDistance = Vector3.Distance(eye, target);
                var stale = existing is null
                    || Stopwatch.GetElapsedTime(existing.LastBakeTimestamp, now).TotalSeconds > ImpostorRebakeSeconds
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
                if (timestamp < oldestBake)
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
                }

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
                ("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + ModernVertex, "#version 300 es\nprecision mediump float;\n" + ModernFragment),
                ("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + CompatibilityVertex, "#version 100\nprecision mediump float;\n" + CompatibilityFragment),
                ("GLSL 1.50", "#version 150\n" + ModernVertex, "#version 150\n" + ModernFragment),
                ("GLSL 1.20", "#version 120\n" + CompatibilityVertex, "#version 120\n" + CompatibilityFragment),
            ];
        }
    }
}
