using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>Which avatars an overlay build should include.</summary>
    public enum AvatarOverlayFilter
    {
        All,
        SelfOnly,
        RemoteOnly,
    }

    /// <summary>
    /// Retired overlay output arrays offered back to the next build. When topology is unchanged the build
    /// copies straight into these exact-length arrays instead of allocating multi-megabyte vertex/skin/index
    /// buffers on every rebuild. Each slot is consumed (cleared) by <see cref="WorldAvatarOverlayBuilder.Build"/>.
    /// </summary>
    public sealed class WorldAvatarOverlayBuffers
    {
        public WorldVertex[]? Vertices;
        public WorldVertexSkin[]? Skinning;
        public uint[]? Indices;
        public WorldSkinSlot[]? Slots;
        public Guid[]? Roots;
        public WorldAvatarRoot[]? RootFallbacks;
    }

    /// <summary>
    /// Builds the avatar layer separately from the static scene mesh, as GPU-skinned geometry. Like LLViewerJointMesh and
    /// rigged LLFace geometry drawn through avatarSkinV.glsl, vertices stay in their bind pose and carry joint influences
    /// into a palette; animation ticks only refresh palette matrices and frames only refresh avatar roots, so the overlay
    /// is rebuilt only when an avatar's appearance, attachments, materials or textures change.
    /// </summary>
    public static class WorldAvatarOverlayBuilder
    {
        /// <summary>RenderAvatarMaxNonImpostors: full bodies/garments for this many nearest peers; the rest get proxies.</summary>
        public const int DefaultMaximumRemoteAvatars = 12;

        /// <summary>ATTACH_AVATAR_CENTER; a rigged mesh here is a mesh body or full-body outfit.</summary>
        private const byte AvatarCenterAttachmentPoint = 40;

        /// <summary>Diagnostics only: skip the classic avatar bodies when building avatars.</summary>
        public static bool DebugHideClassicBody { get; set; }

        /// <summary>Diagnostics only: skip all worn attachments when building avatars.</summary>
        public static bool DebugHideWornAttachments { get; set; }

        /// <summary>Diagnostics only: skip worn attachments rooted at this attachment point; -1 disables.</summary>
        public static int DebugHideAttachmentPoint { get; set; } = -1;

        /// <summary>Diagnostics only: skip a worn object (and its descendants) with this local id; -1 disables.</summary>
        public static long DebugHideLocalId { get; set; } = -1;

        /// <summary>Diagnostics only: build only the worn object with this local id; -1 disables. Complements
        /// the hide filters when a defect sits in one of many overlapping face or fur pieces.</summary>
        public static long DebugSoloLocalId { get; set; } = -1;

        /// <summary>Diagnostics only: drop .anm position curves so a pose can be compared with and without
        /// its joint translations. Bent bento shapes often ship as position tracks; without them the part
        /// falls back to the skeleton's rest positions.</summary>
        public static bool DebugIgnoreAnimationPositions { get; set; }

        /// <summary>
        /// Diagnostics only: skip worn objects whose faces use this texture id; empty disables. Texture ids are
        /// stable across logins while attachment local ids are not, so this is the reusable layer-hiding switch.
        /// </summary>
        public static Guid DebugHideTextureId { get; set; } = Guid.Empty;

        /// <summary>Diagnostics only: invert the legacy texture V flag on worn attachments.</summary>
        public static bool DebugFlipWornTextureV { get; set; }

        /// <summary>Diagnostics only: skip worn prims whose faces paint the opaque white sentinel card.</summary>
        public static bool DebugHideOpaqueWhiteCards { get; set; }

        /// <summary>Diagnostics only: when >= 0, draw only worn attachments at this attachment point.</summary>
        public static int DebugShowOnlyAttachmentPoint { get; set; } = -1;

        /// <summary>Diagnostics only: replace the texture-entry transform on worn attachments with identity.</summary>
        public static bool DebugResetWornTextureTransform { get; set; }

        /// <summary>Diagnostics only: sculpt detail for worn sculpts; 0 keeps the maximum.</summary>
        public static float DebugSculptDetail { get; set; }

        /// <summary>Diagnostics only: draw worn attachment faces double-sided; 0 off, 1 mirror, 2 invert, 3 both, 4 neither, 5 all.</summary>
        public static int DebugDoubleSidedWornMode { get; set; }

        /// <summary>
        /// Bumped whenever a diagnostic avatar filter changes. The per-avatar fragment cache keys on an
        /// avatar's own revision, which debug flags do not touch, so without this an A/B capture could
        /// silently reuse a fragment built with the previous filter and show no change.
        /// </summary>
        public static long DebugFilterRevision { get; private set; }

        /// <summary>Invalidates every cached avatar fragment so debug filters take effect on the next build.</summary>
        public static void BumpDebugFilters()
        {
            DebugFilterRevision++;
        }

        private static readonly Guid WhiteTextureId = new("5748decc-f629-461c-9a36-a35a221fe21f");

        /// <summary>Representative worn-prim radius for the camera-distance band that refreshes cached fragments.</summary>
        private const float FragmentLodRadius = 0.25f;

        /// <summary>
        /// The viewer's sculpt LOD detail for one object (LLVOVolume::calcLOD): a near ramp of
        /// sLODFactor * 2, then a PI/3 factor, then LLVolumeLODGroup::getDetailFromTan compares
        /// radius/distance against 0.03, 0.06, 0.24 and 3.0. The returned values are
        /// LLVolumeLODGroup::mDetailScales {1, 1.5, 2.5, 4}, which sculpt_calc_mesh_resolution turns
        /// into 6/8/16/32 sides. A small facial prim at a normal viewing distance is therefore built at
        /// LOD 1-2, not at the maximum: our always-maximum surface bulged past the skinned head and
        /// exposed shell geometry the official viewer keeps inside it.
        /// </summary>
        public static float ComputeSculptDetail(Vector3 cameraPosition, Vector3 objectPosition, Vector3 scale)
        {
            return SculptDetailFromLod(SculptLodIndex(cameraPosition, objectPosition, scale.Length()));
        }

        private static int SculptLodIndex(Vector3 cameraPosition, Vector3 objectPosition, float radius)
        {
            var distance = Vector3.Distance(cameraPosition, objectPosition);
            if (float.IsFinite(distance) == false || float.IsFinite(radius) == false || distance <= 0.0001f || radius <= 0.0001f)
            {
                return 3;
            }

            const float RampDistance = 2f; // LLVOVolume::sLODFactor (1) * 2.
            if (distance < RampDistance)
            {
                distance = distance * distance / RampDistance;
            }

            distance *= MathF.PI / 3f;
            var tangent = radius / distance;
            return tangent <= 0.03f ? 0 : tangent <= 0.06f ? 1 : tangent <= 0.24f ? 2 : 3;
        }

        private static float SculptDetailFromLod(int lod)
        {
            return lod switch
            {
                0 => 1f,
                1 => 1.5f,
                2 => 2.5f,
                _ => 4f,
            };
        }

        /// <summary>Avatars walk between rebuilds, so the build keeps everyone a little beyond the draw distance.</summary>
        private const float DrawDistanceMargin = 32f;

        /// <summary>Room for limbs and held items to swing beyond their bind-pose extent when culling against the root.</summary>
        private const float AnimationMargin = 0.75f;

        /// <summary>
        /// Shared scratch-build pool. A thread-static scratch used to keep a full overlay-sized vertex/index
        /// list alive on every thread that ever ran a remote build; a startup burst spread over the thread
        /// pool reserved the crowd's buffers several times over. Renting and releasing one build per
        /// concurrent build keeps the large lists to the number of builds actually running at once.
        /// </summary>
        private static readonly ConcurrentBag<OverlayBuild> s_overlayBuildPool = [];

        public static WorldMesh Build(
            WorldSceneSnapshot scene,
            IReadOnlyDictionary<Guid, WorldAvatarGeometry> geometries,
            Vector3 cameraPosition,
            float drawDistance,
            WorldFlexibleSimulator? flexibleSimulator = null,
            float timeSeconds = 0,
            Guid selfAvatarId = default,
            AvatarOverlayFilter filter = AvatarOverlayFilter.All,
            int maximumRemoteAvatars = int.MaxValue,
            WorldAvatarRevisionSet? avatarRevisions = null,
            AvatarFragmentCache? fragmentCache = null,
            IReadOnlyDictionary<Guid, Vector4>? jellyAvatars = null,
            long jellyRevision = 0,
            IReadOnlySet<Guid>? hiddenAvatars = null,
            IReadOnlyDictionary<Guid, Matrix4x4[]>? animeshPalettes = null,
            long animeshRevision = 0,
            WorldAvatarOverlayBuffers? reuseBuffers = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(scene);
            ArgumentNullException.ThrowIfNull(geometries);

            if (fragmentCache is not null)
            {
                // A change in the jelly-doll set changes the fragments themselves (attachments hidden,
                // flat body colour), so the debug/filter revision folds it in. The animesh revision is
                // included because an animated mesh attachment leaves or re-enters the overlay.
                fragmentCache.Prepare(
                    avatarRevisions?.Epoch ?? 0,
                    HashCode.Combine(DebugFilterRevision, jellyRevision, animeshRevision));
            }

            var objectsByLocalId = WorldSnapshotIndex.ObjectsByLocalId(scene);
            bool IsDebugHiddenByLocalId(WorldSceneObject worldObject)
            {
                if (DebugHideLocalId <= 0)
                {
                    return false;
                }

                var current = worldObject;
                for (var depth = 0; depth < 64; depth++)
                {
                    if (current.LocalId == DebugHideLocalId)
                    {
                        return true;
                    }

                    if (current.ParentLocalId == 0
                        || objectsByLocalId.TryGetValue(current.ParentLocalId, out var parent) == false)
                    {
                        return false;
                    }

                    current = parent;
                }

                return false;
            }
            // Reuse the large vertex/skin/index lists across builds; growing them from zero allocated
            // several megabytes per crowded overlay build, and per-thread copies multiplied that by the
            // number of worker threads a startup burst happened to land on.
            var flexibleFrame = flexibleSimulator is null
                ? null
                : new WorldFlexibleFrame(flexibleSimulator, cameraPosition, scene.Wind, timeSeconds);
            var build = s_overlayBuildPool.TryTake(out var pooledBuild) ? pooledBuild : new OverlayBuild();
            try
            {
            build.Reset(
                scene,
                objectsByLocalId,
                flexibleFrame,
                timeSeconds,
                cameraPosition);

            // A rigged mesh attached at Avatar Center is a mesh body or outfit. The official viewer hides the default avatar
            // beneath it with an alpha layer; without that layer the two bodies z-fight and classic skin shows through.
            var meshBodyAvatars = new HashSet<Guid>();
            var pendingMeshBodyGeometry = new HashSet<Guid>();
            var wornByAvatar = new Dictionary<Guid, List<WorldSceneObject>>();
            var ownerless = new List<WorldSceneObject>();
            foreach (var worldObject in scene.Objects)
            {
                if (WorldAttachmentHierarchy.IsWorn(worldObject, objectsByLocalId) == false
                    || WorldAttachmentHierarchy.IsHudAttachment(worldObject, objectsByLocalId) == true)
                {
                    continue;
                }

                if (WorldAttachmentHierarchy.TryFindAvatarAncestor(worldObject, objectsByLocalId, out var owner) == false)
                {
                    ownerless.Add(worldObject);
                    continue;
                }

                if (jellyAvatars is not null && jellyAvatars.ContainsKey(owner.Id))
                {
                    // Jelly-dolled avatars hide every attachment and draw only the system body as a flat
                    // silhouette (LLVOAvatar::updateMeshVisibility / calcMutedAVColor).
                    continue;
                }

                if (hiddenAvatars is not null && hiddenAvatars.Contains(owner.Id))
                {
                    // Blocked residents are fully invisible (AOA_INVISIBLE), attachments included.
                    continue;
                }

                if (WorldAttachmentHierarchy.IsDynamicAttachment(worldObject) == true)
                {
                    // Flexible and glTF-animated worn linksets are drawn by the dynamic prim mesh,
                    // placed by the avatar root at draw time. Baking them here forced a full overlay
                    // rebuild — every body and garment — on each animation cadence tick.
                    continue;
                }

                if (animeshPalettes is not null && animeshPalettes.ContainsKey(worldObject.Id) == true)
                {
                    // An animated mesh (animesh) attachment is skinned by its own ObjectAnimation
                    // palette in the dynamic prim mesh. The overlay's palette is the avatar skeleton,
                    // which would draw it in bind pose (or deform it with the wearer's bones).
                    continue;
                }

                if (DebugHideWornAttachments == true
                    || (DebugHideAttachmentPoint >= 0 && worldObject.AttachmentPoint == DebugHideAttachmentPoint)
                    || (DebugShowOnlyAttachmentPoint >= 0 && worldObject.AttachmentPoint != DebugShowOnlyAttachmentPoint)
                    || IsDebugHiddenByLocalId(worldObject)
                    || (DebugSoloLocalId >= 0 && worldObject.LocalId != DebugSoloLocalId)
                    || UsesTexture(worldObject, DebugHideTextureId)
                    || (DebugHideOpaqueWhiteCards && HasOpaqueWhiteCard(worldObject)))
                {
                    continue;
                }

                if (wornByAvatar.TryGetValue(owner.Id, out var worn) == false)
                {
                    worn = [];
                    wornByAvatar[owner.Id] = worn;
                }

                worn.Add(worldObject);
                if (worldObject.AttachmentPoint == AvatarCenterAttachmentPoint)
                {
                    if (worldObject.Geometry?.Skin is not null)
                    {
                        meshBodyAvatars.Add(owner.Id);
                    }
                    else if (worldObject.Geometry is null
                        && worldObject.GeometryAssetId != Guid.Empty
                        && (worldObject.GeometryType & 0x3F) is 5 or 6)
                    {
                        // The piece is a mesh whose asset is still downloading. Hiding the classic body
                        // as soon as one piece arrives left mesh-body avatars without a head or hands
                        // until the rest of the linkset loaded, which could take a minute in a busy
                        // region, so wait for every known mesh piece. A mesh that has already decoded is
                        // not still loading even when it carries no skin: Avatar Center linksets commonly
                        // mix skinned body pieces with rigid accessories, and counting those as pending
                        // kept the classic body visible forever under the mesh body and prim head, where
                        // it z-fights the attachments (white shard artifacts on the face). Sculpt prims
                        // never carry a skin and cannot be part of a mesh body either.
                        pendingMeshBodyGeometry.Add(owner.Id);
                    }
                }
            }

            // A mesh body replaces the classic body only once its whole known linkset has arrived. While
            // any piece is still downloading the classic body keeps the avatar complete instead of
            // leaving it headless or undressed.
            bool HidesClassicBody(Guid avatarId)
            {
                return DebugHideClassicBody
                    || (meshBodyAvatars.Contains(avatarId) && pendingMeshBodyGeometry.Contains(avatarId) == false);
            }

            var maximumDistanceSquared = (drawDistance + DrawDistanceMargin) * (drawDistance + DrawDistanceMargin);
            // RenderAvatarMaxNonImpostors: beyond the nearest N peers, drawing every body and garment costs far
            // more than it adds. The self avatar is never limited.
            HashSet<Guid>? visibleRemoteAvatars = null;
            if (filter != AvatarOverlayFilter.SelfOnly && maximumRemoteAvatars < int.MaxValue)
            {
                var selection = WorldAvatarLodSelector.Select(
                    scene,
                    cameraPosition,
                    drawDistance,
                    selfAvatarId,
                    maximumRemoteAvatars,
                    objectsByLocalId,
                    hiddenAvatars);
                if (selection.ProxyAvatars.Count > 0)
                {
                    visibleRemoteAvatars = selection.FullAvatars.ToHashSet();
                }
            }

            // Pre-size the output buffers from the geometry we already know about, but only for the
            // avatars this build will actually emit. Estimating from every avatar in the region (including
            // far/proxied/clouded peers) could reserve millions of vertices per fresh build thread, turning
            // a small overlay into a 100+ MB allocation the first time a task landed on that thread.
            long estimatedVertices = 0;
            foreach (var avatar in scene.Objects)
            {
                if (avatar.Shape != WorldPrimitiveShape.Avatar)
                {
                    continue;
                }

                var isSelf = selfAvatarId != Guid.Empty && avatar.Id == selfAvatarId;
                if (filter != AvatarOverlayFilter.All && (filter == AvatarOverlayFilter.SelfOnly) != isSelf)
                {
                    continue;
                }

                if (isSelf == false && hiddenAvatars is not null && hiddenAvatars.Contains(avatar.Id))
                {
                    continue;
                }

                if (isSelf == false
                    && visibleRemoteAvatars is not null
                    && visibleRemoteAvatars.Contains(avatar.Id) == false)
                {
                    continue;
                }

                if (avatar.AppearanceLoaded == false)
                {
                    continue;
                }

                var estimatedRoot = WorldAvatarRoot.FromObject(avatar, objectsByLocalId);
                if (HorizontalDistanceSquared(cameraPosition, estimatedRoot.Position) > maximumDistanceSquared)
                {
                    continue;
                }

                var jelly = jellyAvatars is not null && jellyAvatars.ContainsKey(avatar.Id);
                if (HidesClassicBody(avatar.Id) == false
                    && geometries.TryGetValue(avatar.Id, out var estimatedBody) == true)
                {
                    estimatedVertices += estimatedBody.VertexCount;
                }

                if (jelly == false && wornByAvatar.TryGetValue(avatar.Id, out var estimatedWorn) == true)
                {
                    foreach (var attachment in estimatedWorn)
                    {
                        estimatedVertices += attachment.Geometry is { Positions.Length: > 0 } attachmentGeometry ? attachmentGeometry.Positions.Length : 1024;
                    }
                }
            }

            if (filter != AvatarOverlayFilter.SelfOnly)
            {
                foreach (var attachment in ownerless)
                {
                    estimatedVertices += attachment.Geometry is { Positions.Length: > 0 } attachmentGeometry ? attachmentGeometry.Positions.Length : 1024;
                }
            }

            // The estimate is deliberately capped: a single sculpt/mesh attachment can report far more
            // source positions than it tessellates, and these lists are thread-static (kept per worker
            // thread), so an unbounded reservation of millions of vertices can retain hundreds of MB per
            // thread. Beyond the cap normal list growth handles genuinely huge crowds.
            var vertexCapacity = (int)Math.Clamp(estimatedVertices + (estimatedVertices / 8), 4096, 262_144);
            if (build.Vertices.Capacity < vertexCapacity)
            {
                build.Vertices.Capacity = vertexCapacity;
            }
            if (build.Skins.Capacity < vertexCapacity)
            {
                build.Skins.Capacity = vertexCapacity;
            }
            var indexCapacity = Math.Min(vertexCapacity * 4, 1_048_576);
            if (build.Indices.Capacity < indexCapacity)
            {
                build.Indices.Capacity = indexCapacity;
            }

            var entries = new List<AvatarOverlayEntry>();
            var workUnits = new List<AvatarWorkUnit>();
            var parallelWorkers = Math.Min(3, Math.Max(0, WorldWorkBudget.Capacity - 1)) + 1;
            foreach (var avatar in scene.Objects)
            {
                if (avatar.Shape != WorldPrimitiveShape.Avatar)
                {
                    continue;
                }

                var isSelfAvatar = selfAvatarId != Guid.Empty && avatar.Id == selfAvatarId;
                if (filter != AvatarOverlayFilter.All && (filter == AvatarOverlayFilter.SelfOnly) != isSelfAvatar)
                {
                    continue;
                }

                if (isSelfAvatar == false && hiddenAvatars is not null && hiddenAvatars.Contains(avatar.Id))
                {
                    // Blocked residents render as AOA_INVISIBLE: no body, attachments, name tag or card.
                    continue;
                }

                if (isSelfAvatar == false
                    && visibleRemoteAvatars is not null
                    && visibleRemoteAvatars.Contains(avatar.Id) == false)
                {
                    continue;
                }

                var root = WorldAvatarRoot.FromObject(avatar, objectsByLocalId);
                if (HorizontalDistanceSquared(cameraPosition, root.Position) > maximumDistanceSquared)
                {
                    continue;
                }

                var revision = 0L;
                if (avatarRevisions is not null)
                {
                    avatarRevisions.Revisions.TryGetValue(avatar.Id, out revision);
                }

                // Sculpt LOD is baked into the fragment from the camera distance, so fold the coarse
                // LOD band into the cache key: crossing a band boundary refreshes the fragment instead
                // of freezing geometry at whatever distance the fragment was first built.
                var fragmentRevision = HashCode.Combine(
                    revision,
                    SculptLodIndex(cameraPosition, root.Position, FragmentLodRadius),
                    avatar.AppearanceLoaded);
                var entry = new AvatarOverlayEntry
                {
                    Avatar = avatar,
                    Root = root,
                    FragmentRevision = fragmentRevision,
                };
                entries.Add(entry);
                if (fragmentCache is not null && fragmentCache.TryGet(avatar.Id, fragmentRevision) is { } cachedFragment)
                {
                    // This avatar's bind-pose geometry is unchanged; only its root moved, and the draw
                    // path applies roots per frame. Reuse the fragment and skip re-tessellating the crowd.
                    entry.CachedFragment = cachedFragment;
                    continue;
                }

                if (avatar.AppearanceLoaded == false)
                {
                    // A not-yet-loaded avatar draws no body or attachments; LLVOAvatar replaces it with
                    // the loading cloud particle source (lldrawpoolavatar.cpp:709-731,
                    // llvoavatar.cpp:3462-3494).
                    entry.IsCloud = true;
                    continue;
                }

                entry.ReusableFragment = fragmentCache?.TakeReusable(avatar.Id);
                var jellyColor = Vector4.One;
                var jelly = jellyAvatars is not null && jellyAvatars.TryGetValue(avatar.Id, out jellyColor);
                entry.IsJelly = jelly;
                entry.JellyColor = jellyColor;
                var includeBody = geometries.TryGetValue(avatar.Id, out var bodyGeometry) == true
                    && bodyGeometry.VertexCount > 0
                    && bodyGeometry.Indices.Length > 0
                    && (jelly || HidesClassicBody(avatar.Id) == false);
                entry.IncludeBody = includeBody;
                entry.BodyGeometry = includeBody ? bodyGeometry : null;
                List<WorldSceneObject>? worn = null;
                if (jelly == false && wornByAvatar.TryGetValue(avatar.Id, out var wornList) == true)
                {
                    worn = wornList;
                    entry.Worn = wornList;
                }

                var bodyVertices = includeBody && entry.BodyGeometry is { } includedBody
                    ? includedBody.VertexCount
                    : 0;
                var wornVertices = 0L;
                if (worn is not null)
                {
                    foreach (var wornObject in worn)
                    {
                        wornVertices += EstimateAvatarObjectVertices(wornObject);
                    }
                }

                var estimatedTotal = bodyVertices + wornVertices;
                var splitAttachments = parallelWorkers > 1
                    && worn is not null
                    && worn.Count >= 2
                    && (wornVertices >= 16_384 || worn.Count >= 48);
                if (splitAttachments == true)
                {
                    if (includeBody == true)
                    {
                        var bodyUnit = new AvatarWorkUnit
                        {
                            Entry = entry,
                            IncludeBody = true,
                            EstimatedVertices = bodyVertices,
                        };
                        entry.Units.Add(bodyUnit);
                        workUnits.Add(bodyUnit);
                    }

                    var chunkCount = Math.Min(worn!.Count, Math.Min(8, Math.Max(2, parallelWorkers * 2)));
                    var targetWeight = wornVertices <= 0 ? 0.0 : (double)wornVertices / chunkCount;
                    var start = 0;
                    for (var chunkIndex = 0; chunkIndex < chunkCount && start < worn.Count; chunkIndex++)
                    {
                        var remainingChunks = chunkCount - chunkIndex;
                        int end;
                        long chunkWeight = 0;
                        if (remainingChunks == 1)
                        {
                            end = worn.Count;
                            for (var index = start; index < end; index++)
                            {
                                chunkWeight += EstimateAvatarObjectVertices(worn[index]);
                            }
                        }
                        else
                        {
                            var maximumEnd = worn.Count - (remainingChunks - 1);
                            end = start;
                            while (end < maximumEnd)
                            {
                                var weight = EstimateAvatarObjectVertices(worn[end]);
                                if (end > start && chunkWeight + weight > targetWeight)
                                {
                                    break;
                                }

                                chunkWeight += weight;
                                end++;
                                if (chunkWeight >= targetWeight)
                                {
                                    break;
                                }
                            }

                            if (end == start)
                            {
                                end = start + 1;
                                chunkWeight = EstimateAvatarObjectVertices(worn[start]);
                            }
                        }

                        if (end > worn.Count)
                        {
                            end = worn.Count;
                        }

                        if (end <= start)
                        {
                            break;
                        }

                        var chunkUnit = new AvatarWorkUnit
                        {
                            Entry = entry,
                            IncludeBody = false,
                            WornStart = start,
                            WornCount = end - start,
                            EstimatedVertices = chunkWeight,
                        };
                        entry.Units.Add(chunkUnit);
                        workUnits.Add(chunkUnit);
                        start = end;
                    }

                    if (start < worn.Count)
                    {
                        long remainingWeight = 0;
                        for (var index = start; index < worn.Count; index++)
                        {
                            remainingWeight += EstimateAvatarObjectVertices(worn[index]);
                        }

                        var remainingUnit = new AvatarWorkUnit
                        {
                            Entry = entry,
                            IncludeBody = false,
                            WornStart = start,
                            WornCount = worn.Count - start,
                            EstimatedVertices = remainingWeight,
                        };
                        entry.Units.Add(remainingUnit);
                        workUnits.Add(remainingUnit);
                    }
                }
                else if (includeBody == true || (worn is not null && worn.Count > 0))
                {
                    var unit = new AvatarWorkUnit
                    {
                        Entry = entry,
                        IncludeBody = includeBody,
                        WornStart = 0,
                        WornCount = worn?.Count ?? 0,
                        EstimatedVertices = estimatedTotal,
                    };
                    entry.Units.Add(unit);
                    workUnits.Add(unit);
                }

                if (entry.Units.Count == 1)
                {
                    entry.Units[0].ReuseFragment = entry.ReusableFragment;
                }
            }

            if (workUnits.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (workUnits.Count > 1 && parallelWorkers > 1)
                {
                    RunAvatarWorkUnits(
                        workUnits,
                        scene,
                        objectsByLocalId,
                        flexibleFrame,
                        timeSeconds,
                        cameraPosition,
                        filter == AvatarOverlayFilter.SelfOnly ? WorldWorkPriority.High : WorldWorkPriority.Normal,
                        cancellationToken);
                }
                else
                {
                    foreach (var unit in workUnits)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        ProcessAvatarWorkUnit(unit, scene, objectsByLocalId, flexibleFrame, timeSeconds, cameraPosition, cancellationToken);
                    }
                }

                foreach (var unit in workUnits)
                {
                    if (unit.Error is { } error)
                    {
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
            }

            foreach (var entry in entries)
            {
                var context = build.BeginAvatar(entry.Avatar, entry.Root);
                // Each avatar's vertices are appended contiguously; the slice ends where the next begins.
                entry.SegmentVertexStart = build.Vertices.Count;
                entry.SegmentRootIndex = context.RootIndex;
                if (entry.CachedFragment is { } cached)
                {
                    AppendFragment(build, context, cached);
                    fragmentCache?.MarkReused();
                    entry.SegmentKey = cached;
                    continue;
                }

                if (entry.IsCloud == true)
                {
                    AddLoadingCloud(build, context, entry.Avatar);
                    fragmentCache?.Store(entry.Avatar.Id, entry.FragmentRevision, null);
                    continue;
                }

                if (entry.Units.Count == 0)
                {
                    fragmentCache?.Store(entry.Avatar.Id, entry.FragmentRevision, null);
                    continue;
                }

                var anyAnimated = false;
                var nearestAnimated = float.PositiveInfinity;
                foreach (var unit in entry.Units)
                {
                    if (unit.HasAnimatedObjects == true)
                    {
                        anyAnimated = true;
                    }

                    nearestAnimated = MathF.Min(nearestAnimated, unit.NearestAnimatedDistance);
                }

                if (anyAnimated == true)
                {
                    build.HasAnimatedObjects = true;
                    build.NearestAnimatedDistance = MathF.Min(build.NearestAnimatedDistance, nearestAnimated);
                }

                if (fragmentCache is not null && anyAnimated == false)
                {
                    var fragment = entry.Units.Count == 1
                        ? entry.Units[0].Fragment
                        : MergeAvatarUnitFragments(entry);
                    if (fragment is not null)
                    {
                        AppendFragment(build, context, fragment);
                    }
                    else
                    {
                        foreach (var unit in entry.Units)
                        {
                            if (unit.OrphanEmitters is { } orphanEmitters)
                            {
                                AppendFragmentEmitters(build, context, orphanEmitters);
                            }
                        }
                    }

                    entry.SegmentKey = fragmentCache.Store(entry.Avatar.Id, entry.FragmentRevision, fragment);
                }
                else if (entry.Units.Count == 1)
                {
                    var unit = entry.Units[0];
                    if (unit.Fragment is { } fragment)
                    {
                        AppendFragment(build, context, fragment);
                    }

                    if (unit.OrphanEmitters is { } orphanEmitters)
                    {
                        AppendFragmentEmitters(build, context, orphanEmitters);
                    }
                }
                else
                {
                    var slotOffset = 0;
                    foreach (var unit in entry.Units)
                    {
                        if (unit.Fragment is { } fragment)
                        {
                            if (slotOffset > 0)
                            {
                                OffsetFragmentSkinJoints(fragment, slotOffset);
                            }

                            AppendFragment(build, context, fragment);
                            slotOffset += fragment.SlotCount;
                        }

                        if (unit.OrphanEmitters is { } orphanEmitters)
                        {
                            AppendFragmentEmitters(build, context, orphanEmitters);
                        }
                    }
                }
            }

            var segments = new WorldAvatarMeshSegment[entries.Count + 1];
            var regionSpaceStart = build.Vertices.Count;
            for (var index = 0; index < entries.Count; index++)
            {
                var entry = entries[index];
                var end = index + 1 < entries.Count ? entries[index + 1].SegmentVertexStart : regionSpaceStart;
                segments[index] = new WorldAvatarMeshSegment(
                    entry.Avatar.Id,
                    entry.SegmentRootIndex,
                    entry.SegmentVertexStart,
                    end - entry.SegmentVertexStart,
                    entry.SegmentKey);
            }

            if (ownerless.Count > 0 && filter != AvatarOverlayFilter.SelfOnly)
            {
                var context = build.BeginRegionSpace();
                foreach (var attachment in ownerless)
                {
                    AddAttachment(build, context, attachment);
                }
            }

            // Region-space attachments draw on root 0 and are rebuilt every time (no content key).
            segments[entries.Count] = new WorldAvatarMeshSegment(
                Guid.Empty,
                0,
                regionSpaceStart,
                build.Vertices.Count - regionSpaceStart,
                null);
            return build.ToMesh(cameraPosition, reuseBuffers) with { AvatarSegments = segments };
            }
            finally
            {
                build.Release();
                s_overlayBuildPool.Add(build);
            }
        }

        /// <summary>
        /// LLVOAvatar::idleUpdateLoadingEffect's loading cloud: one angle-cone source around the
        /// avatar root whose particles fade over four seconds and are pulled back to the source
        /// (TARGET_POS), producing a soft drifting puff in place of the body.
        /// </summary>
        private sealed class AvatarOverlayEntry
        {
            public required WorldSceneObject Avatar;
            public required WorldAvatarRoot Root;
            public long FragmentRevision;
            public AvatarFragment? CachedFragment;
            public AvatarFragment? ReusableFragment;
            public bool IsCloud;
            public bool IsJelly;
            public Vector4 JellyColor;
            public bool IncludeBody;
            public WorldAvatarGeometry? BodyGeometry;
            public List<WorldSceneObject>? Worn;
            public List<AvatarWorkUnit> Units { get; } = new(1);

            /// <summary>First output vertex and palette root of this avatar's slice (see <see cref="WorldAvatarMeshSegment"/>).</summary>
            public int SegmentVertexStart;
            public int SegmentRootIndex;

            /// <summary>The cached fragment the slice was copied from; null when it is rebuilt every build.</summary>
            public AvatarFragment? SegmentKey;
        }

        private sealed class AvatarWorkUnit
        {
            public required AvatarOverlayEntry Entry;
            public bool IncludeBody;
            public int WornStart;
            public int WornCount;
            public long EstimatedVertices;
            public AvatarFragment? ReuseFragment;
            public AvatarFragment? Fragment;
            public AvatarFragmentEmitter[]? OrphanEmitters;
            public bool HasAnimatedObjects;
            public float NearestAnimatedDistance = float.PositiveInfinity;
            public Exception? Error;
        }

        private static long EstimateAvatarObjectVertices(WorldSceneObject worldObject)
        {
            return worldObject.Geometry is { Positions.Length: > 0 } geometry ? geometry.Positions.Length : 1024;
        }

        private static int FragmentArrayGrowth(int count, int capacity)
        {
            if (capacity >= count)
            {
                return capacity;
            }

            var grown = capacity == 0 ? count : capacity + Math.Max(capacity / 2, 32);
            return Math.Max(count, grown);
        }

        private static void ProcessAvatarWorkUnit(
            AvatarWorkUnit unit,
            WorldSceneSnapshot scene,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId,
            WorldFlexibleFrame? flexibleFrame,
            float timeSeconds,
            Vector3 cameraPosition,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var scratch = s_overlayBuildPool.TryTake(out var pooled) ? pooled : new OverlayBuild();
                try
                {
                    scratch.Reset(scene, objectsByLocalId, flexibleFrame, timeSeconds, cameraPosition);
                    var capacity = (int)Math.Clamp(unit.EstimatedVertices + (unit.EstimatedVertices / 8), 4096, 262_144);
                    if (scratch.Vertices.Capacity < capacity)
                    {
                        scratch.Vertices.Capacity = capacity;
                    }

                    if (scratch.Skins.Capacity < capacity)
                    {
                        scratch.Skins.Capacity = capacity;
                    }

                    var indexCapacity = Math.Min(capacity * 4, 1_048_576);
                    if (scratch.Indices.Capacity < indexCapacity)
                    {
                        scratch.Indices.Capacity = indexCapacity;
                    }

                    var entry = unit.Entry;
                    var context = scratch.BeginAvatar(entry.Avatar, entry.Root);
                    if (unit.IncludeBody == true && entry.BodyGeometry is { } bodyGeometry)
                    {
                        var bodyAvatar = entry.Avatar;
                        if (entry.IsJelly == true)
                        {
                            bodyAvatar = bodyAvatar with
                            {
                                FaceMaterials =
                                [
                                    new WorldSurfaceMaterial
                                    {
                                        Color = entry.JellyColor,
                                        AlphaMode = WorldAlphaMode.Opaque,
                                        AutoDetectAlpha = false,
                                        Fullbright = true,
                                    },
                                ],
                            };
                        }

                        AddBody(scratch, context, bodyAvatar, bodyGeometry);
                    }

                    if (entry.Worn is { } worn && unit.WornCount > 0)
                    {
                        var end = unit.WornStart + unit.WornCount;
                        for (var index = unit.WornStart; index < end; index++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            AddAttachment(scratch, context, worn[index]);
                        }
                    }

                    unit.Fragment = scratch.CaptureFragment(context, 0, 0, 0, 0, 0, unit.ReuseFragment);
                    if (unit.Fragment is null)
                    {
                        unit.OrphanEmitters = CaptureFragmentEmitters(scratch, context, 0);
                    }

                    unit.HasAnimatedObjects = scratch.HasAnimatedObjects;
                    unit.NearestAnimatedDistance = scratch.NearestAnimatedDistance;
                }
                finally
                {
                    scratch.Release();
                    s_overlayBuildPool.Add(scratch);
                }
            }
            catch (Exception exception)
            {
                unit.Error = exception;
            }
        }

        private static void RunAvatarWorkUnits(
            List<AvatarWorkUnit> units,
            WorldSceneSnapshot scene,
            IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId,
            WorldFlexibleFrame? flexibleFrame,
            float timeSeconds,
            Vector3 cameraPosition,
            WorldWorkPriority priority,
            CancellationToken cancellationToken)
        {
            var workerCount = Math.Min(
                Math.Min(3, Math.Max(0, WorldWorkBudget.Capacity - 1)),
                Math.Max(0, units.Count - 1));
            if (workerCount <= 0)
            {
                foreach (var unit in units)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ProcessAvatarWorkUnit(unit, scene, objectsByLocalId, flexibleFrame, timeSeconds, cameraPosition, cancellationToken);
                }

                return;
            }

            var nextIndex = -1;
            using var stopWait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var threads = new Thread[workerCount];
            for (var workerIndex = 0; workerIndex < workerCount; workerIndex++)
            {
                var thread = new Thread(() =>
                {
                    try
                    {
                        while (true)
                        {
                            using (WorldWorkBudget.Enter(priority, stopWait.Token))
                            {
                                var itemIndex = Interlocked.Increment(ref nextIndex);
                                if (itemIndex >= units.Count)
                                {
                                    break;
                                }

                                ProcessAvatarWorkUnit(
                                    units[itemIndex],
                                    scene,
                                    objectsByLocalId,
                                    flexibleFrame,
                                    timeSeconds,
                                    cameraPosition,
                                    cancellationToken);
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (Exception exception)
                    {
                        DiagnosticsHub.Record("renderer", "Avatar overlay worker failed.", new
                        {
                            type = exception.GetType().Name,
                            message = exception.Message,
                        });
                    }
                })
                {
                    Name = "Avatar overlay worker",
                    IsBackground = true,
                };
                threads[workerIndex] = thread;
                thread.Start();
            }

            while (true)
            {
                var itemIndex = Interlocked.Increment(ref nextIndex);
                if (itemIndex >= units.Count)
                {
                    break;
                }

                ProcessAvatarWorkUnit(
                    units[itemIndex],
                    scene,
                    objectsByLocalId,
                    flexibleFrame,
                    timeSeconds,
                    cameraPosition,
                    cancellationToken);
            }

            stopWait.Cancel();
            foreach (var thread in threads)
            {
                thread.Join();
            }
        }

        private static AvatarFragment? MergeAvatarUnitFragments(AvatarOverlayEntry entry)
        {
            var units = entry.Units;
            var vertexTotal = 0;
            var skinTotal = 0;
            var slotTotal = 0;
            var groupTotal = 0;
            var emitterTotal = 0;
            foreach (var unit in units)
            {
                if (unit.Fragment is { } fragment)
                {
                    vertexTotal += fragment.VertexCount;
                    skinTotal += fragment.SkinCount;
                    slotTotal += fragment.SlotCount;
                    groupTotal += fragment.GroupCount;
                    emitterTotal += fragment.Emitters.Length;
                }

                if (unit.OrphanEmitters is { } orphanEmitters)
                {
                    emitterTotal += orphanEmitters.Length;
                }
            }

            if (vertexTotal == 0 || groupTotal == 0)
            {
                return null;
            }

            var reuse = entry.ReusableFragment;
            var vertices = reuse is not null && reuse.Vertices.Length >= vertexTotal
                ? reuse.Vertices
                : GC.AllocateUninitializedArray<WorldVertex>(FragmentArrayGrowth(vertexTotal, reuse?.Vertices.Length ?? 0));
            var skins = reuse is not null && reuse.Skins.Length >= skinTotal
                ? reuse.Skins
                : GC.AllocateUninitializedArray<WorldVertexSkin>(FragmentArrayGrowth(skinTotal, reuse?.Skins.Length ?? 0));
            var slots = reuse is not null && reuse.Slots.Length >= slotTotal
                ? reuse.Slots
                : GC.AllocateUninitializedArray<WorldSkinSlot>(FragmentArrayGrowth(slotTotal, reuse?.Slots.Length ?? 0));
            var reuseGroups = reuse?.Groups;
            var groups = reuseGroups is not null && reuseGroups.Length >= groupTotal
                ? reuseGroups
                : GC.AllocateUninitializedArray<AvatarFragmentGroup>(FragmentArrayGrowth(groupTotal, reuseGroups?.Length ?? 0));
            if (reuseGroups is not null && groupTotal < groups.Length)
            {
                Array.Clear(groups, groupTotal, groups.Length - groupTotal);
            }

            var emitters = emitterTotal > 0
                ? GC.AllocateUninitializedArray<AvatarFragmentEmitter>(emitterTotal)
                : null;
            var vertexCursor = 0;
            var skinCursor = 0;
            var slotCursor = 0;
            var groupCursor = 0;
            var emitterCursor = 0;
            var slotOffset = 0;
            foreach (var unit in units)
            {
                if (unit.Fragment is { } fragment)
                {
                    if (fragment.VertexCount > 0)
                    {
                        fragment.Vertices.AsSpan(0, fragment.VertexCount).CopyTo(vertices.AsSpan(vertexCursor, fragment.VertexCount));
                    }

                    if (fragment.SlotCount > 0)
                    {
                        fragment.Slots.AsSpan(0, fragment.SlotCount).CopyTo(slots.AsSpan(slotCursor, fragment.SlotCount));
                    }

                    for (var skinIndex = 0; skinIndex < fragment.SkinCount; skinIndex++)
                    {
                        var skin = fragment.Skins[skinIndex];
                        if (slotOffset == 0)
                        {
                            skins[skinCursor + skinIndex] = skin;
                        }
                        else
                        {
                            var joints = skin.Joints;
                            skins[skinCursor + skinIndex] = new WorldVertexSkin(
                                new Vector4(
                                    joints.X + slotOffset,
                                    joints.Y + slotOffset,
                                    joints.Z + slotOffset,
                                    joints.W + slotOffset),
                                skin.Weights);
                        }
                    }

                    for (var groupIndex = 0; groupIndex < fragment.GroupCount; groupIndex++)
                    {
                        var group = fragment.Groups[groupIndex];
                        var indexCount = group.IndexCount;
                        var reusableIndexes = reuseGroups is not null && groupCursor < reuseGroups.Length
                            ? reuseGroups[groupCursor].Indexes
                            : null;
                        var indexes = reusableIndexes is not null && reusableIndexes.Length >= indexCount
                            ? reusableIndexes
                            : GC.AllocateUninitializedArray<uint>(FragmentArrayGrowth(indexCount, reusableIndexes?.Length ?? 0));
                        for (var index = 0; index < indexCount; index++)
                        {
                            indexes[index] = group.Indexes[index] + (uint)vertexCursor;
                        }

                        groups[groupCursor] = new AvatarFragmentGroup(group.Material, indexes, group.BoundingRadius, group.ObjectId)
                        {
                            IndexCount = indexCount,
                        };
                        groupCursor++;
                    }

                    if (fragment.Emitters.Length > 0 && emitters is not null)
                    {
                        fragment.Emitters.AsSpan().CopyTo(emitters.AsSpan(emitterCursor, fragment.Emitters.Length));
                        emitterCursor += fragment.Emitters.Length;
                    }

                    vertexCursor += fragment.VertexCount;
                    skinCursor += fragment.SkinCount;
                    slotCursor += fragment.SlotCount;
                    slotOffset += fragment.SlotCount;
                }

                if (unit.OrphanEmitters is { } orphan && emitters is not null)
                {
                    orphan.AsSpan().CopyTo(emitters.AsSpan(emitterCursor, orphan.Length));
                    emitterCursor += orphan.Length;
                }
            }

            return new AvatarFragment(0, vertices, skins, slots, groups)
            {
                VertexCount = vertexTotal,
                SkinCount = skinTotal,
                SlotCount = slotTotal,
                GroupCount = groupTotal,
                Emitters = emitters ?? Array.Empty<AvatarFragmentEmitter>(),
            };
        }

        private static void OffsetFragmentSkinJoints(AvatarFragment fragment, int slotOffset)
        {
            var offset = (float)slotOffset;
            for (var index = 0; index < fragment.SkinCount; index++)
            {
                var skin = fragment.Skins[index];
                fragment.Skins[index] = new WorldVertexSkin(
                    new Vector4(
                        skin.Joints.X + offset,
                        skin.Joints.Y + offset,
                        skin.Joints.Z + offset,
                        skin.Joints.W + offset),
                    skin.Weights);
            }
        }

        private static void AddLoadingCloud(OverlayBuild build, AvatarContext context, WorldSceneObject avatar)
        {
            var position = context.Root.Position;
            var system = new WorldParticleSystem
            {
                // LL_PART_SRC_PATTERN_ANGLE_CONE (llpartdata.h:208).
                Pattern = 0x08,
                InnerAngle = MathF.PI,
                OuterAngle = 0f,
                BurstRate = 0.02f,
                BurstRadius = 0f,
                BurstSpeedMinimum = 0.1f,
                BurstSpeedMaximum = 1f,
                BurstPartCount = 1,
                TextureId = WorldCloudParticleTexture.Id,
                Particle = new WorldParticleData
                {
                    MaxAge = 4f,
                    StartColor = new Vector4(1f, 1f, 1f, 0.5f),
                    EndColor = new Vector4(1f, 1f, 1f, 0f),
                    StartScale = new Vector2(0.8f, 1f),
                    EndScale = new Vector2(0.02f, 0.02f),
                    // INTERP_COLOR | INTERP_SCALE | TARGET_POS | EMISSIVE.
                    Flags = 0x01 | 0x02 | 0x40 | 0x100,
                },
            };
            build.Emitters.Add(new WorldParticleEmitter(avatar.Id, position, Quaternion.Identity, system, position)
            {
                RegionHandle = avatar.RegionHandle,
                OwnerId = avatar.OwnerId,
            });
            if (context.RootIndex > 0)
            {
                // Worn sources follow the presented root; the cloud follows the avatar the same way.
                build.EmitterRoots[avatar.Id] = context.RootIndex;
            }
        }

        private static void AddBody(OverlayBuild build, AvatarContext context, WorldSceneObject avatar, WorldAvatarGeometry geometry)
        {
            var faceMaterials = avatar.FaceMaterials.Count == 0
                ? new[] { new WorldSurfaceMaterial { Color = avatar.Color } }
                : avatar.FaceMaterials;

            // Bind-pose bodies index their own palette; geometry posed on the CPU (tests, legacy callers) is already
            // avatar-local and needs only the root.
            var bodySlotStart = build.Slots.Count;
            var palette = geometry.IsBindPose ? geometry.Palette! : null;
            if (palette is not null)
            {
                for (var index = 0; index < palette.Count; index++)
                {
                    build.Slots.Add(new WorldSkinSlot(WorldSkinSlotKind.Body, avatar.Id, Guid.Empty, index, Matrix4x4.Identity));
                }
            }
            else
            {
                build.Slots.Add(new WorldSkinSlot(WorldSkinSlotKind.Fixed, avatar.Id, Guid.Empty, 0, Matrix4x4.Identity));
            }

            var jointOffset = bodySlotStart - context.SlotBase;
            var firstVertex = checked((uint)build.Vertices.Count);
            var radiusSquared = 0f;
            for (var index = 0; index < geometry.VertexCount; index++)
            {
                var position = geometry.Positions[index];
                var normal = geometry.Normals[index];
                if (normal.LengthSquared() < 0.000001f)
                {
                    normal = Vector3.UnitZ;
                }

                // Track the squared radius; one sqrt after the loop instead of one per vertex.
                radiusSquared = MathF.Max(radiusSquared, position.LengthSquared());
                var face = Math.Clamp(geometry.MaterialSlots[index], 0, Math.Max(0, faceMaterials.Count - 1));
                build.Vertices.Add(new WorldVertex(
                    SecondLifeCoordinates.ToRenderPosition(position),
                    Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(normal)),
                    geometry.TextureCoordinates[index],
                    Vector4.One)
                {
                    MaterialSlot = face,
                    ObjectId = avatar.Id,
                });
                build.Skins.Add(palette is null
                    ? WorldVertexSkin.Single(jointOffset)
                    : new WorldVertexSkin(geometry.SkinJoints![index] + new Vector4(jointOffset), geometry.SkinWeights![index]));
            }

            var faceIndexes = build.RentFaceMap();
            for (var index = 0; index + 2 < geometry.Indices.Length; index += 3)
            {
                var first = geometry.Indices[index];
                if (first >= geometry.VertexCount)
                {
                    continue;
                }

                var face = Math.Clamp(geometry.MaterialSlots[first], 0, Math.Max(0, faceMaterials.Count - 1));
                if (faceIndexes.TryGetValue(face, out var faceList) == false)
                {
                    faceList = build.RentIndexList();
                    faceIndexes[face] = faceList;
                }

                for (var corner = 0; corner < 3; corner++)
                {
                    var vertex = geometry.Indices[index + corner];
                    if (vertex < geometry.VertexCount)
                    {
                        faceList.Add(firstVertex + vertex);
                    }
                }
            }

            var scale = MathF.Max(MathF.Abs(context.Root.Scale.X), MathF.Max(MathF.Abs(context.Root.Scale.Y), MathF.Abs(context.Root.Scale.Z)));
            var boundingRadius = MathF.Max(1.5f, MathF.Sqrt(radiusSquared) * scale + AnimationMargin);
            var faceKeys = build.RentFaceKeys();
            foreach (var face in faceIndexes.Keys)
            {
                faceKeys.Add(face);
            }

            faceKeys.Sort();
            foreach (var face in faceKeys)
            {
                build.AddGroup(context, faceMaterials[face].ResolveTextureAlpha(build.Scene.Textures), faceIndexes[face], boundingRadius, avatar.Id);
            }

            build.ReturnFaceKeys(faceKeys);
            build.ReturnFaceMap(faceIndexes);
        }

        private static void AddAttachment(OverlayBuild build, AvatarContext context, WorldSceneObject attachment)
        {
            var scene = build.Scene;
            var rootMatrix = context.Root.ToMatrix();
            Matrix4x4.Invert(rootMatrix, out var inverseRoot);
            var ownerAvatar = context.Avatar;

            // The rigid avatar-local placement this build starts from; every tick replaces it with the posed joint.
            var rigidLocal = WorldAttachmentHierarchy.ResolveAvatarLocalTransform(
                scene,
                attachment,
                build.ObjectsByLocalId,
                rootMatrix);
            var rigidWorld = rigidLocal * rootMatrix;
            if (attachment.Particles is { Particle.MaxAge: > 0, BurstPartCount: > 0 } particles)
            {
                // Worn particle sources ride on the presented root; the viewport moves them every frame.
                var emitterPosition = Vector3.Transform(Vector3.Zero, rigidWorld);
                var emitterRotation = Matrix4x4.Decompose(rigidWorld, out _, out var emitterQuaternion, out _) == true ? emitterQuaternion : Quaternion.Identity;
                build.Emitters.Add(new WorldParticleEmitter(attachment.Id, emitterPosition, emitterRotation, particles, emitterPosition)
                {
                    RegionHandle = attachment.RegionHandle,
                    OwnerId = attachment.OwnerId,
                });
                if (context.RootIndex > 0)
                {
                    build.EmitterRoots[attachment.Id] = context.RootIndex;
                }
            }

            var faceMaterials = ResolveFaceMaterials(attachment, ownerAvatar);
            if (DebugResetWornTextureTransform)
            {
                var reset = new WorldSurfaceMaterial[faceMaterials.Count];
                for (var index = 0; index < faceMaterials.Count; index++)
                {
                    reset[index] = faceMaterials[index] with
                    {
                        TextureScale = Vector2.One,
                        TextureOffset = Vector2.Zero,
                        TextureRotation = 0,
                    };
                }

                faceMaterials = reset;
            }
            if (DebugFlipWornTextureV)
            {
                var flipped = new WorldSurfaceMaterial[faceMaterials.Count];
                for (var index = 0; index < faceMaterials.Count; index++)
                {
                    flipped[index] = faceMaterials[index] with { FlipTextureV = !faceMaterials[index].FlipTextureV };
                }

                faceMaterials = flipped;
            }

            var doubleSidedMode = DebugDoubleSidedWornMode;
            if (doubleSidedMode != 0)
            {
                var mirror = (attachment.SculptType & 0x80) != 0;
                var invert = (attachment.SculptType & 0x40) != 0;
                var applies = doubleSidedMode switch
                {
                    1 => mirror,
                    2 => invert,
                    3 => mirror && invert,
                    4 => mirror == false && invert == false,
                    _ => true,
                };
                if (applies)
                {
                    var doubleSided = new WorldSurfaceMaterial[faceMaterials.Count];
                    for (var index = 0; index < faceMaterials.Count; index++)
                    {
                        doubleSided[index] = faceMaterials[index] with { DoubleSided = true };
                    }

                    faceMaterials = doubleSided;
                }
            }
            var geometry = attachment.Geometry;
            var isRiggedMesh = WorldAttachmentHierarchy.IsRiggedMesh(attachment);
            var isRigged = ownerAvatar is not null && isRiggedMesh;
            // Flexible and non-rigged glTF-animated attachments are already routed to the dynamic prim
            // mesh (IsDynamicAttachment above). A rigged glTF-animated mesh is still drawn by the rigged
            // branch below using the avatar skeleton palette; nothing in the overlay payload depends on
            // its glTF animation clock, so marking the overlay animated only forced the whole remote/self
            // overlay to rebuild every animation cadence tick for identical bind-pose output. Check the
            // mesh's rig status rather than only `isRigged`: an ownerless rigged mesh has no ownerAvatar
            // but is still not a flexible/animated overlay fragment.
            var isAnimated = isRiggedMesh == false
                && (WorldVolumeMeshBuilder.IsFlexible(attachment) || geometry?.GltfAnimation is not null);
            if (isAnimated == true)
            {
                build.HasAnimatedObjects = true;
                var anchor = context.Avatar is not null ? context.Root.Position : attachment.Position;
                build.NearestAnimatedDistance = MathF.Min(
                    build.NearestAnimatedDistance,
                    Vector3.Distance(build.CameraPosition, anchor));
            }

            var startVertex = build.Vertices.Count;
            var startIndex = build.Indices.Count;
            var startSkin = build.Skins.Count;
            var startSlot = build.Slots.Count;
            if (isRigged == true)
            {
                // The viewer's rigged meshes ignore the attachment matrix: vertices are skinned in avatar space by the
                // joint palette, then placed by the avatar root. An identity palette leaves the bind-shape positions.
                WorldMeshBuilder.AddObjectMesh(build.Vertices, build.Indices, attachment, Matrix4x4.Identity, 0, faceMaterials.Count, [Matrix4x4.Identity], null);
                AddRiggedSkins(build, context, attachment, build.Vertices.Count - startVertex);
            }
            else if (isAnimated == true)
            {
                // Flexible and animated GLTF prims are simulated in region space when the overlay is built; carry them
                // into avatar space so the presented root keeps them on the avatar until the next rebuild.
                AddPrimitive(build, attachment, Matrix4x4.CreateScale(attachment.Scale) * rigidWorld, faceMaterials, startVertex, context.Root.Position);
                foreach (ref var vertex in CollectionsMarshal.AsSpan(build.Vertices)[startVertex..])
                {
                    var local = Vector3.Transform(WorldSkinPalette.ToSecondLife(vertex.Position), inverseRoot);
                    var localNormal = Vector3.TransformNormal(WorldSkinPalette.ToSecondLife(vertex.Normal), inverseRoot);
                    vertex = vertex with
                    {
                        Position = SecondLifeCoordinates.ToRenderPosition(local),
                        Normal = localNormal.LengthSquared() > 0.000001f ? Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(localNormal)) : vertex.Normal,
                    };
                }

                var slot = build.Slots.Count;
                build.Slots.Add(new WorldSkinSlot(WorldSkinSlotKind.Fixed, context.AvatarId, attachment.Id, 0, Matrix4x4.Identity));
                for (var index = startVertex; index < build.Vertices.Count; index++)
                {
                    build.Skins.Add(WorldVertexSkin.Single(slot - context.SlotBase));
                }
            }
            else
            {
                // Rigid prims keep their own scale in the vertices; the slot carries the rigid joint placement, which SL
                // does not scale by the linkset root.
                AddPrimitive(build, attachment, Matrix4x4.CreateScale(attachment.Scale), faceMaterials, startVertex, context.Root.Position);
                var slot = build.Slots.Count;
                build.Slots.Add(new WorldSkinSlot(WorldSkinSlotKind.Rigid, context.AvatarId, attachment.Id, 0, rigidLocal));
                for (var index = startVertex; index < build.Vertices.Count; index++)
                {
                    build.Skins.Add(WorldVertexSkin.Single(slot - context.SlotBase));
                }
            }

            if (build.Vertices.Count == startVertex || build.Indices.Count - startIndex < 3)
            {
                build.Vertices.RemoveRange(startVertex, build.Vertices.Count - startVertex);
                build.Skins.RemoveRange(startSkin, build.Skins.Count - startSkin);
                build.Indices.RemoveRange(startIndex, build.Indices.Count - startIndex);
                build.Slots.RemoveRange(startSlot, build.Slots.Count - startSlot);
                return;
            }

            // Squared radius with one sqrt after the loop; vertices are updated in place in the list's span.
            var radiusSquared = 0f;
            foreach (ref var vertex in CollectionsMarshal.AsSpan(build.Vertices)[startVertex..])
            {
                var avatarLocal = isRigged || isAnimated
                    ? WorldSkinPalette.ToSecondLife(vertex.Position)
                    : Vector3.Transform(WorldSkinPalette.ToSecondLife(vertex.Position), rigidLocal);
                radiusSquared = MathF.Max(radiusSquared, avatarLocal.LengthSquared());
                vertex = vertex with { ObjectId = attachment.Id };
            }

            var radius = MathF.Sqrt(radiusSquared);

            var faceIndexes = build.RentFaceMap();
            for (var index = startIndex; index + 2 < build.Indices.Count; index += 3)
            {
                var first = build.Indices[index];
                if (first < startVertex || first >= build.Vertices.Count)
                {
                    continue;
                }

                var face = Math.Clamp(build.Vertices[checked((int)first)].MaterialSlot, 0, faceMaterials.Count - 1);
                if (faceIndexes.TryGetValue(face, out var faceList) == false)
                {
                    faceList = build.RentIndexList();
                    faceIndexes[face] = faceList;
                }

                for (var corner = 0; corner < 3; corner++)
                {
                    var vertex = build.Indices[index + corner];
                    if (vertex >= startVertex && vertex < build.Vertices.Count)
                    {
                        faceList.Add(vertex);
                    }
                }
            }

            var boundingRadius = MathF.Max(0.5f, radius + AnimationMargin);
            var faceKeys = build.RentFaceKeys();
            foreach (var face in faceIndexes.Keys)
            {
                faceKeys.Add(face);
            }

            faceKeys.Sort();
            foreach (var face in faceKeys)
            {
                build.AddGroup(context, ResolveWornFaceAlpha(faceMaterials[face], build.Scene.Textures, isRiggedMesh), faceIndexes[face], boundingRadius, attachment.Id);
            }

            build.ReturnFaceKeys(faceKeys);
            build.ReturnFaceMap(faceIndexes);
        }

        /// <summary>
        /// Resolves a worn attachment face's auto-detected alpha. Worn attachments go through the same
        /// LLVolumeGeometryManager face registration as in-world prims, so LLFace::canRenderAsMask applies:
        /// a non-rigged face whose texture alpha is 1-bit renders alpha-tested at the official 0.33 cutoff
        /// in the opaque pass instead of the sorted blend pass. Rigged faces never auto-mask ("never auto
        /// alpha-mask rigged faces"), and HUD attachments never reach the overlay.
        /// </summary>
        internal static WorldSurfaceMaterial ResolveWornFaceAlpha(
            WorldSurfaceMaterial material,
            IReadOnlyDictionary<Guid, WorldTextureAsset> textures,
            bool riggedMesh)
        {
            return material.ResolveTextureAlpha(textures, allowAutoMask: riggedMesh == false);
        }

        /// <summary>
        /// Gives a rigged attachment one palette slot per joint its weights actually use, and remaps each vertex's
        /// influences onto them; LLSkinningUtil clamps out-of-range joints to the last palette entry the same way.
        /// </summary>
        private static void AddRiggedSkins(
            OverlayBuild build,
            AvatarContext context,
            WorldSceneObject attachment,
            int vertexCount)
        {
            var geometry = attachment.Geometry!;
            var skin = geometry.Skin!;
            var skinWeights = geometry.SkinWeights!;
            // LLSkinningUtil::getMeshJointCount: at most 110 joints are skinned; indices past that clamp to
            // the last one (A10).
            var lastJoint = Math.Max(0, Math.Min(skin.JointNames.Length, WorldMeshSkinPalette.MaximumJoints) - 1);
            var skeleton = SecondLifeAvatarGeometryBuilder.Skeleton;
            var pelvisIndex = skeleton.IndexOf("mPelvis");
            build.Scene.AvatarAttachmentSkins.TryGetValue(attachment.Id, out var buildPalette);
            build.Scene.AvatarPoses.TryGetValue(context.AvatarId, out var avatarPose);
            var avatarPoseLock = build.Scene.AvatarPoseLock;
            var slotsByJoint = build.RentIntMap();
            for (var index = 0; index < vertexCount; index++)
            {
                var weights = skinWeights.Weights[index];
                var joints = new Vector4();
                for (var influence = 0; influence < 4; influence++)
                {
                    if (weights[influence] <= 0)
                    {
                        continue;
                    }

                    var joint = Math.Clamp(skinWeights.JointIndices[index * 4 + influence], 0, lastJoint);
                    if (slotsByJoint.TryGetValue(joint, out var slot) == false)
                    {
                        slot = build.Slots.Count;
                        var inverseBind = joint < skin.InverseBindMatrices.Length
                            ? skin.InverseBindMatrices[joint]
                            : Matrix4x4.Identity;
                        var boneIndex = joint < skin.JointNames.Length
                            ? skeleton.IndexOf(skin.JointNames[joint])
                            : -1;
                        if (boneIndex < 0)
                        {
                            // The viewer scrubs unknown joint names to mPelvis before skinning.
                            boneIndex = pelvisIndex;
                        }

                        Matrix4x4 fallback;
                        if (avatarPose is not null)
                        {
                            if (avatarPoseLock is not null)
                            {
                                lock (avatarPoseLock)
                                {
                                    fallback = boneIndex >= 0 && boneIndex < avatarPose.WorldMatrices.Length
                                        ? inverseBind * avatarPose.WorldMatrices[boneIndex]
                                        : inverseBind;
                                }
                            }
                            else
                            {
                                fallback = boneIndex >= 0 && boneIndex < avatarPose.WorldMatrices.Length
                                    ? inverseBind * avatarPose.WorldMatrices[boneIndex]
                                    : inverseBind;
                            }
                        }
                        else
                        {
                            // A2: without any pose the joint is placed by the default skeleton's rest pose.
                            // An identity matrix drew the mesh in bind space (a quadruped became a 15 m wall).
                            var restPose = SecondLifeAvatarGeometryBuilder.RestPose;
                            fallback = buildPalette is { Length: > 0 }
                                ? buildPalette[Math.Min(joint, buildPalette.Length - 1)]
                                : boneIndex >= 0 && boneIndex < restPose.WorldMatrices.Length
                                    ? inverseBind * restPose.WorldMatrices[boneIndex]
                                    : inverseBind;
                        }

                        build.Slots.Add(new WorldSkinSlot(WorldSkinSlotKind.Rigged, context.AvatarId, attachment.Id, joint, fallback)
                        {
                            BindBoneIndex = boneIndex,
                            InverseBind = inverseBind,
                        });
                        slotsByJoint[joint] = slot;
                    }

                    joints[influence] = slot - context.SlotBase;
                }

                build.Skins.Add(new WorldVertexSkin(joints, weights));
            }

            build.ReturnIntMap(slotsByJoint);
        }

        private static void AddPrimitive(
            OverlayBuild build,
            WorldSceneObject worldObject,
            Matrix4x4 transform,
            IReadOnlyList<WorldSurfaceMaterial> faceMaterials,
            int firstVertex,
            Vector3 worldPosition)
        {
            var vertices = build.Vertices;
            var indices = build.Indices;
            if (worldObject.Geometry is { SculptMap: { } sculptMap })
            {
                WorldVolumeMeshBuilder.AddSculpt(
                    vertices,
                    indices,
                    worldObject,
                    sculptMap,
                    transform,
                    0,
                    faceMaterials.Count,
                    DebugSculptDetail > 0
                        ? Math.Clamp(DebugSculptDetail, 1f, 4f)
                        : ComputeSculptDetail(build.CameraPosition, worldPosition, worldObject.Scale));
            }
            else if (worldObject.Geometry is not null)
            {
                WorldMeshBuilder.AddObjectMesh(vertices, indices, worldObject, transform, 0, faceMaterials.Count, null, build.TimeSeconds);
            }
            else if (worldObject.Shape is WorldPrimitiveShape.Tree or WorldPrimitiveShape.Grass)
            {
                WorldFoliageMeshBuilder.Add(vertices, indices, worldObject, transform);
            }
            else
            {
                WorldVolumeMeshBuilder.Add(vertices, indices, worldObject, transform, 0, faceMaterials.Count, build.FlexibleFrame);
            }

            if (vertices.Count > firstVertex)
            {
                WorldMeshBuilder.ApplyPlanarMapping(vertices, firstVertex, worldObject, transform, faceMaterials, 0);
            }
        }

        /// <summary>
        /// Replaces Bakes-on-Mesh sentinel textures with the owning avatar's baked or client-composed
        /// face, matching LLViewerObject::getBakedTextureForMagicId for worn attachments. The official
        /// viewer resolves PBR texture-info slots the same way (LLViewerObject::updateTEMaterialTextures
        /// refreshes base color, normal, metallic-roughness and emissive), so those slots are resolved too.
        /// </summary>
        private static IReadOnlyList<WorldSurfaceMaterial> ResolveFaceMaterials(
            WorldSceneObject worldObject,
            WorldSceneObject? ownerAvatar)
        {
            if (worldObject.FaceMaterials.Count == 0)
            {
                return [new WorldSurfaceMaterial { Color = worldObject.Color }];
            }

            var faceMaterials = worldObject.FaceMaterials;
            if (ownerAvatar is null || ownerAvatar.FaceMaterials.Count == 0)
            {
                return faceMaterials;
            }

            WorldSurfaceMaterial[]? resolved = null;
            for (var index = 0; index < faceMaterials.Count; index++)
            {
                var material = faceMaterials[index];
                var changed = false;
                if (TryResolveBakedTexture(material.TextureId, ownerAvatar, out var baseColor) == true)
                {
                    material = material with { TextureId = baseColor };
                    changed = true;
                }
                if (TryResolveBakedTexture(material.NormalTextureId, ownerAvatar, out var normal) == true)
                {
                    material = material with { NormalTextureId = normal };
                    changed = true;
                }
                if (TryResolveBakedTexture(material.PbrMetallicRoughnessTextureId, ownerAvatar, out var metallicRoughness) == true)
                {
                    material = material with { PbrMetallicRoughnessTextureId = metallicRoughness };
                    changed = true;
                }
                if (TryResolveBakedTexture(material.PbrEmissiveTextureId, ownerAvatar, out var emissive) == true)
                {
                    material = material with { PbrEmissiveTextureId = emissive };
                    changed = true;
                }
                if (changed == true)
                {
                    resolved ??= faceMaterials.ToArray();
                    resolved[index] = material;
                }
            }

            return resolved ?? faceMaterials;
        }

        private static bool TryResolveBakedTexture(
            Guid textureId,
            WorldSceneObject ownerAvatar,
            out Guid resolved)
        {
            if (SecondLifeAvatarTextureIds.TryGetBakedFaceIndex(textureId, out var bakedFace) == true
                && bakedFace < ownerAvatar.FaceMaterials.Count)
            {
                resolved = ownerAvatar.FaceMaterials[bakedFace].TextureId;
                return true;
            }

            resolved = textureId;
            return false;
        }

        private static List<AvatarBatchGroup> MergeGroups(
            List<AvatarBatchGroup> groups,
            Dictionary<(WorldSurfaceMaterial Material, Guid TransparentIdentity, int RootIndex), int> byKey,
            List<AvatarBatchGroup> merged)
        {
            byKey.Clear();
            merged.Clear();
            foreach (var group in groups)
            {
                // Each batch is drawn with one avatar root, so geometry of different avatars never merges.
                // Transparent geometry merges per material within a root; the root is already part of the
                // key, so per-object identity only multiplied batches.
                var key = (
                    group.Material,
                    Guid.Empty,
                    group.RootIndex);
                if (byKey.TryGetValue(key, out var index) == false)
                {
                    byKey[key] = merged.Count;
                    merged.Add(group);
                    continue;
                }

                // Append into the existing destination instead of copying it into a new list for every
                // merge. Crowded regions previously allocated gigabytes per build in these copies.
                var existing = merged[index];
                existing.Indexes.AddRange(group.Indexes);
                merged[index] = existing with
                {
                    BoundingRadius = MathF.Max(existing.BoundingRadius, group.BoundingRadius),
                };
            }

            return merged;
        }

        /// <summary>
        /// Caches one bind-pose fragment per avatar so a single appearance change does not rebuild the
        /// rest of the crowd. Fragments hold avatar-local vertices, palette-relative skin weights and
        /// materials; roots, poses and camera culling are applied at build or draw time, so ordinary
        /// movement and animation never invalidate them. A fragment is rebuilt when its avatar's scene
        /// revision changes, and the epoch clears everything on region clear/replace.
        /// </summary>
        public sealed class AvatarFragmentCache
        {
            private readonly Dictionary<Guid, AvatarFragment> _fragments = [];
            // Avatars this build actually included (not merely cached). The viewport uses the set to
            // skip rebuilds when the changed avatars are all outside the current overlay.
            private readonly HashSet<Guid> _included = [];
            private long _epoch;
            private long _debugRevision;
            private bool _hasEpoch;
            private long _fragmentsBuilt;
            private long _fragmentsReused;

            /// <summary>Fragments tessellated from scratch (a new avatar or a changed one).</summary>
            public long FragmentsBuilt => Interlocked.Read(ref _fragmentsBuilt);

            /// <summary>Fragments reused from the previous build.</summary>
            public long FragmentsReused => Interlocked.Read(ref _fragmentsReused);

            /// <summary>Fragments currently cached for avatars seen at least once.</summary>
            public int CachedFragments => _fragments.Count;

            /// <summary>Diagnostics: managed bytes held by the cached avatar fragments.</summary>
            public long CachedBytes
            {
                get
                {
                    long bytes = 0;
                    foreach (var fragment in _fragments.Values)
                    {
                        bytes += fragment.Vertices.LongLength * Unsafe.SizeOf<WorldVertex>()
                            + fragment.Skins.LongLength * Unsafe.SizeOf<WorldVertexSkin>()
                            + fragment.Slots.LongLength * Unsafe.SizeOf<WorldSkinSlot>()
                            + fragment.PackedBytes;
                        for (var groupIndex = 0; groupIndex < fragment.GroupCount; groupIndex++)
                        {
                            bytes += fragment.Groups[groupIndex].Indexes.LongLength * sizeof(uint);
                        }
                        // Capacity (LongLength) rather than used counts: report the memory the cache
                        // actually retains, growth slack included.
                    }

                    return bytes;
                }
            }

            /// <summary>
            /// Avatar ids the most recent build included. Read after the build task completes (one build
            /// runs at a time), so no lock is needed.
            /// </summary>
            public IReadOnlyCollection<Guid> IncludedAvatarIds => _included.Count == 0 ? Array.Empty<Guid>() : _included.ToArray();

            internal void Prepare(long epoch, long debugRevision)
            {
                _included.Clear();
                if (_hasEpoch == false || _epoch != epoch || _debugRevision != debugRevision)
                {
                    _fragments.Clear();
                    _epoch = epoch;
                    _debugRevision = debugRevision;
                    _hasEpoch = true;
                }
            }

            internal AvatarFragment? TryGet(Guid avatarId, long revision)
            {
                _included.Add(avatarId);
                return _fragments.TryGetValue(avatarId, out var fragment) && fragment.Revision == revision
                    ? fragment
                    : null;
            }

            /// <summary>
            /// Removes and returns a previously cached fragment so a rebuild with the same topology
            /// can overwrite its arrays instead of allocating fresh multi-megabyte buffers.
            /// </summary>
            internal AvatarFragment? TakeReusable(Guid avatarId)
            {
                return _fragments.Remove(avatarId, out var fragment) ? fragment : null;
            }

            /// <summary>Caches the fragment and returns the cached instance (the identity later builds reuse).</summary>
            internal AvatarFragment? Store(Guid avatarId, long revision, AvatarFragment? fragment)
            {
                _included.Add(avatarId);
                if (fragment is null)
                {
                    return null;
                }

                var stored = fragment with { Revision = revision };
                _fragments[avatarId] = stored;
                Interlocked.Increment(ref _fragmentsBuilt);
                return stored;
            }

            internal void MarkReused()
            {
                Interlocked.Increment(ref _fragmentsReused);
            }

            /// <summary>
            /// Drops fragments for avatars the build did not include (they left, went out of range or
            /// were culled). Without this a busy region keeps every visitor's fragment arrays for the
            /// rest of the epoch, which is unbounded over a long session.
            /// </summary>
            internal void PruneNotIncluded()
            {
                if (_fragments.Count == 0)
                {
                    return;
                }

                List<Guid>? stale = null;
                foreach (var avatarId in _fragments.Keys)
                {
                    if (_included.Contains(avatarId) == false)
                    {
                        (stale ??= []).Add(avatarId);
                    }
                }

                if (stale is not null)
                {
                    foreach (var avatarId in stale)
                    {
                        _fragments.Remove(avatarId);
                    }
                }
            }
        }

        private static AvatarFragmentEmitter[]? CaptureFragmentEmitters(OverlayBuild build, AvatarContext context, int emitterStart)
        {
            var emitterCount = build.Emitters.Count - emitterStart;
            if (emitterCount <= 0)
            {
                return null;
            }

            var emitters = GC.AllocateUninitializedArray<AvatarFragmentEmitter>(emitterCount);
            var rootMatrix = context.Root.ToMatrix();
            Matrix4x4.Invert(rootMatrix, out var inverseRoot);
            var rootRotation = Quaternion.Normalize(context.Root.Rotation);
            var inverseRootRotation = Quaternion.Inverse(rootRotation);
            for (var index = 0; index < emitterCount; index++)
            {
                var emitter = build.Emitters[emitterStart + index];
                emitters[index] = new AvatarFragmentEmitter(
                    emitter.ObjectId,
                    Vector3.Transform(emitter.Position, inverseRoot),
                    Quaternion.Normalize(inverseRootRotation * emitter.Rotation),
                    Vector3.Transform(emitter.TargetPosition, inverseRoot),
                    emitter.System,
                    emitter.RegionHandle,
                    emitter.OwnerId);
            }

            return emitters;
        }

        private static void AppendFragment(OverlayBuild build, AvatarContext context, AvatarFragment fragment)
        {
            var vertexBase = (uint)build.Vertices.Count;
            AppendRange(build.Vertices, fragment.Vertices, fragment.VertexCount);
            AppendRange(build.Skins, fragment.Skins, fragment.SkinCount);
            AppendRange(build.Slots, fragment.Slots, fragment.SlotCount);
            for (var groupIndex = 0; groupIndex < fragment.GroupCount; groupIndex++)
            {
                var group = fragment.Groups[groupIndex];
                var indexCount = group.IndexCount;
                var indexes = build.RentIndexList(indexCount);
                // One SIMD rebase pass instead of a List.Add per index: cached fragments are replayed into
                // every rebuild, so this runs over every unchanged avatar's indices each time.
                var indexStart = indexes.Count;
                CollectionsMarshal.SetCount(indexes, indexStart + indexCount);
                OffsetIndices(
                    group.Indexes.AsSpan(0, indexCount),
                    CollectionsMarshal.AsSpan(indexes).Slice(indexStart, indexCount),
                    vertexBase);

                build.AddGroup(context, group.Material, indexes, group.BoundingRadius, group.ObjectId);
            }

            AppendFragmentEmitters(build, context, fragment.Emitters);
        }

        private static void AppendFragmentEmitters(OverlayBuild build, AvatarContext context, AvatarFragmentEmitter[] emitters)
        {
            if (emitters.Length == 0)
            {
                return;
            }

            var rootMatrix = context.Root.ToMatrix();
            var rootRotation = Quaternion.Normalize(context.Root.Rotation);
            foreach (var emitter in emitters)
            {
                var position = Vector3.Transform(emitter.LocalPosition, rootMatrix);
                var targetPosition = Vector3.Transform(emitter.LocalTargetPosition, rootMatrix);
                var rotation = Quaternion.Normalize(rootRotation * emitter.LocalRotation);
                build.Emitters.Add(new WorldParticleEmitter(emitter.ObjectId, position, rotation, emitter.System, targetPosition)
                {
                    RegionHandle = emitter.RegionHandle,
                    OwnerId = emitter.OwnerId,
                });
                if (context.RootIndex > 0)
                {
                    build.EmitterRoots[emitter.ObjectId] = context.RootIndex;
                }
            }
        }

        /// <summary>Writes <c>source[i] + offset</c> into <paramref name="destination"/> (same length or longer).</summary>
        internal static void OffsetIndices(ReadOnlySpan<uint> source, Span<uint> destination, uint offset)
        {
            if (destination.Length < source.Length)
            {
                throw new ArgumentException("The destination is shorter than the source.", nameof(destination));
            }

            var index = 0;
            if (Vector.IsHardwareAccelerated == true && source.Length >= Vector<uint>.Count)
            {
                var add = new Vector<uint>(offset);
                var last = source.Length - Vector<uint>.Count;
                for (; index <= last; index += Vector<uint>.Count)
                {
                    (new Vector<uint>(source.Slice(index)) + add).CopyTo(destination.Slice(index));
                }
            }

            for (; index < source.Length; index++)
            {
                destination[index] = source[index] + offset;
            }
        }

        private static void AppendRange<T>(List<T> destination, T[] source, int count)
        {
            if (count <= 0)
            {
                return;
            }

            var start = destination.Count;
            CollectionsMarshal.SetCount(destination, start + count);
            source.AsSpan(0, count).CopyTo(CollectionsMarshal.AsSpan(destination).Slice(start, count));
        }

        /// <summary>One avatar's cached bind-pose contribution; indices in groups are fragment-relative.</summary>
        public sealed record AvatarFragment(
            long Revision,
            WorldVertex[] Vertices,
            WorldVertexSkin[] Skins,
            WorldSkinSlot[] Slots,
            AvatarFragmentGroup[] Groups)
        {
            // Arrays keep their grown capacity; the counts say how much of each array belongs to the
            // current fragment. Reusing the capacity while attachments stream in avoids reallocating a
            // near-full multi-megabyte fragment for every small appearance change.
            public int VertexCount { get; init; } = Vertices.Length;
            public int SkinCount { get; init; } = Skins.Length;
            public int SlotCount { get; init; } = Slots.Length;
            public int GroupCount { get; init; } = Groups.Length;

            /// <summary>Particle emitters owned by this avatar, in root-relative space.</summary>
            public AvatarFragmentEmitter[] Emitters { get; init; } = Array.Empty<AvatarFragmentEmitter>();

            private PackedSkinnedVertices? _packed;

            /// <summary>Packed bytes plus the arrays and count they were packed from (a `with` copy may swap them).</summary>
            private sealed record PackedSkinnedVertices(WorldVertex[] Vertices, WorldVertexSkin[] Skins, int Count, byte[] Bytes);

            /// <summary>
            /// This fragment's vertices in the skinned GPU layout (<see cref="WorldSkinnedVertexPacking"/>), packed
            /// once on first use and kept while the fragment is cached, so every later overlay that replays the
            /// fragment block-copies them instead of packing each vertex again. Null when the fragment has no
            /// vertices or not one skin per vertex. A cached fragment is never mutated in place (a rebuilt one is a
            /// new instance), and the stored source arrays and count guard against stale bytes on a `with` copy.
            /// Safe to call from several threads: racing packers produce identical bytes.
            /// </summary>
            internal byte[]? GetPackedSkinnedVertices()
            {
                var packed = Volatile.Read(ref _packed);
                if (packed is not null
                    && ReferenceEquals(packed.Vertices, Vertices) == true
                    && ReferenceEquals(packed.Skins, Skins) == true
                    && packed.Count == VertexCount)
                {
                    return packed.Bytes;
                }

                if (VertexCount <= 0
                    || SkinCount != VertexCount
                    || Vertices.Length < VertexCount
                    || Skins.Length < VertexCount)
                {
                    return null;
                }

                var bytes = GC.AllocateUninitializedArray<byte>(checked(VertexCount * WorldSkinnedVertexPacking.Stride));
                WorldSkinnedVertexPacking.Pack(Vertices.AsSpan(0, VertexCount), Skins.AsSpan(0, VertexCount), bytes);
                Volatile.Write(ref _packed, new PackedSkinnedVertices(Vertices, Skins, VertexCount, bytes));
                return bytes;
            }

            /// <summary>Diagnostics: bytes held by the packed copy, if one was made.</summary>
            internal long PackedBytes => Volatile.Read(ref _packed)?.Bytes.LongLength ?? 0;
        }

        public sealed record AvatarFragmentEmitter(
            Guid ObjectId,
            Vector3 LocalPosition,
            Quaternion LocalRotation,
            Vector3 LocalTargetPosition,
            WorldParticleSystem System,
            ulong RegionHandle,
            Guid OwnerId);

        public readonly record struct AvatarFragmentGroup(
            WorldSurfaceMaterial Material,
            uint[] Indexes,
            float BoundingRadius,
            Guid ObjectId)
        {
            /// <summary>Used length of <see cref="Indexes"/>; the array may carry growth capacity beyond it.</summary>
            public int IndexCount { get; init; } = Indexes.Length;
        }

        /// <summary>True when any of the object's resolved faces paints the given texture.</summary>
        public static bool UsesTexture(WorldSceneObject worldObject, Guid textureId)
        {
            if (textureId == Guid.Empty)
            {
                return false;
            }

            foreach (var material in worldObject.FaceMaterials)
            {
                if (material.TextureId == textureId)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasOpaqueWhiteCard(WorldSceneObject worldObject)
        {
            if (worldObject.AttachmentPoint != 17 || worldObject.GeometryAssetId != Guid.Empty)
            {
                return false;
            }

            foreach (var material in worldObject.FaceMaterials)
            {
                if (material.TextureId == WhiteTextureId
                    && material.AlphaMode == WorldAlphaMode.Opaque
                    && material.Color.W == 1f)
                {
                    return true;
                }
            }

            return false;
        }

        private static float HorizontalDistanceSquared(Vector3 left, Vector3 right)
        {
            var x = left.X - right.X;
            var y = left.Y - right.Y;
            return x * x + y * y;
        }

        private sealed record AvatarBatchGroup(
            WorldSurfaceMaterial Material,
            List<uint> Indexes,
            Vector3 Center,
            float BoundingRadius,
            Guid ObjectId,
            int RootIndex,
            int SlotBase);

        /// <summary>The root and palette range one avatar's body and attachments are built against.</summary>
        private sealed record AvatarContext(WorldSceneObject? Avatar, Guid AvatarId, WorldAvatarRoot Root, int RootIndex, int SlotBase);

        private sealed class OverlayBuild
        {
            public WorldSceneSnapshot Scene { get; private set; } = null!;

            public IReadOnlyDictionary<uint, WorldSceneObject> ObjectsByLocalId { get; private set; } = null!;

            public WorldFlexibleFrame? FlexibleFrame { get; private set; }

            public float TimeSeconds { get; private set; }

            public Vector3 CameraPosition { get; private set; }

            public List<WorldVertex> Vertices { get; } = [];

            public List<uint> Indices { get; } = [];

            public List<WorldVertexSkin> Skins { get; } = [];

            public List<WorldSkinSlot> Slots { get; } = [];

            public List<Guid> Roots { get; } = [Guid.Empty];

            public List<WorldAvatarRoot> RootFallbacks { get; } = [WorldAvatarRoot.Identity];

            public List<AvatarBatchGroup> Groups { get; } = [];

            public List<WorldParticleEmitter> Emitters { get; } = [];

            public Dictionary<Guid, int> EmitterRoots { get; } = [];

            public bool HasAnimatedObjects { get; set; }

            public float NearestAnimatedDistance { get; set; } = float.PositiveInfinity;

            private readonly List<List<uint>> _indexListPool = [];
            private readonly List<Dictionary<int, List<uint>>> _faceMapPool = [];
            private readonly List<Dictionary<int, int>> _intMapPool = [];
            private readonly List<List<int>> _faceKeyListPool = [];
            private readonly Dictionary<(WorldSurfaceMaterial Material, Guid TransparentIdentity, int RootIndex), int> _mergeLookup = [];
            private readonly List<AvatarBatchGroup> _mergedGroups = [];

            public List<int> RentFaceKeys()
            {
                var pool = _faceKeyListPool;
                if (pool.Count == 0)
                {
                    return [];
                }

                var list = pool[^1];
                pool.RemoveAt(pool.Count - 1);
                return list;
            }

            public void ReturnFaceKeys(List<int> list)
            {
                list.Clear();
                _faceKeyListPool.Add(list);
            }

            public List<uint> RentIndexList(int capacity = 0)
            {
                var pool = _indexListPool;
                if (pool.Count == 0)
                {
                    return capacity > 0 ? new List<uint>(capacity) : [];
                }

                var list = pool[^1];
                pool.RemoveAt(pool.Count - 1);
                if (capacity > 0 && list.Capacity < capacity)
                {
                    list.Capacity = capacity;
                }

                return list;
            }

            public Dictionary<int, List<uint>> RentFaceMap()
            {
                var pool = _faceMapPool;
                if (pool.Count == 0)
                {
                    return [];
                }

                var map = pool[^1];
                pool.RemoveAt(pool.Count - 1);
                return map;
            }

            public void ReturnFaceMap(Dictionary<int, List<uint>> map)
            {
                map.Clear();
                _faceMapPool.Add(map);
            }

            public Dictionary<int, int> RentIntMap()
            {
                var pool = _intMapPool;
                if (pool.Count == 0)
                {
                    return [];
                }

                var map = pool[^1];
                pool.RemoveAt(pool.Count - 1);
                return map;
            }

            public void ReturnIntMap(Dictionary<int, int> map)
            {
                map.Clear();
                _intMapPool.Add(map);
            }

            public void Reset(
                WorldSceneSnapshot scene,
                IReadOnlyDictionary<uint, WorldSceneObject> objectsByLocalId,
                WorldFlexibleFrame? flexibleFrame,
                float timeSeconds,
                Vector3 cameraPosition)
            {
                Scene = scene;
                ObjectsByLocalId = objectsByLocalId;
                FlexibleFrame = flexibleFrame;
                TimeSeconds = timeSeconds;
                CameraPosition = cameraPosition;
                Vertices.Clear();
                Indices.Clear();
                Skins.Clear();
                Slots.Clear();
                Roots.Clear();
                Roots.Add(Guid.Empty);
                RootFallbacks.Clear();
                RootFallbacks.Add(WorldAvatarRoot.Identity);
                foreach (var group in Groups)
                {
                    group.Indexes.Clear();
                    _indexListPool.Add(group.Indexes);
                }

                Groups.Clear();
                Emitters.Clear();
                EmitterRoots.Clear();
                HasAnimatedObjects = false;
                NearestAnimatedDistance = float.PositiveInfinity;
            }

            public AvatarContext BeginAvatar(WorldSceneObject avatar, WorldAvatarRoot root)
            {
                Roots.Add(avatar.Id);
                RootFallbacks.Add(root);
                return new AvatarContext(avatar, avatar.Id, root, Roots.Count - 1, Slots.Count);
            }

            /// <summary>Worn objects whose avatar is unknown are drawn where the simulator put them, on the identity root.</summary>
            public AvatarContext BeginRegionSpace()
            {
                return new AvatarContext(null, Guid.Empty, WorldAvatarRoot.Identity, 0, Slots.Count);
            }

            public void AddGroup(AvatarContext context, WorldSurfaceMaterial material, List<uint> indexes, float boundingRadius, Guid objectId)
            {
                Groups.Add(new AvatarBatchGroup(
                    material,
                    indexes,
                    SecondLifeCoordinates.ToRenderPosition(context.Root.Position),
                    boundingRadius,
                    objectId,
                    context.RootIndex,
                    context.SlotBase));
            }

            /// <summary>
            /// Captures the slice of this build that belongs to one avatar, with group indices rebased to
            /// the fragment's first vertex so it can be appended at any later position in the output.
            /// </summary>
            public AvatarFragment? CaptureFragment(
                AvatarContext context,
                int vertexStart,
                int skinStart,
                int slotStart,
                int groupStart,
                int emitterStart,
                AvatarFragment? reuse = null)
            {
                // Body geometry lives in groups, not in the scratch Indices list; the groups carry
                // every final index, so a body-only avatar still produces a complete fragment.
                if (Vertices.Count == vertexStart || Groups.Count == groupStart)
                {
                    return null;
                }

                var groupCount = Groups.Count - groupStart;
                var vertexCount = Vertices.Count - vertexStart;
                var skinCount = Skins.Count - skinStart;
                var slotCount = Slots.Count - slotStart;
                var reuseGroups = reuse?.Groups;
                var groups = reuseGroups is not null && reuseGroups.Length >= groupCount
                    ? reuseGroups
                    : GC.AllocateUninitializedArray<AvatarFragmentGroup>(GrowthSize(groupCount, reuseGroups?.Length ?? 0));
                if (reuseGroups is not null && groupCount < groups.Length)
                {
                    Array.Clear(groups, groupCount, groups.Length - groupCount);
                }
                for (var groupIndex = 0; groupIndex < groupCount; groupIndex++)
                {
                    var group = Groups[groupStart + groupIndex];
                    var reusableIndexes = reuseGroups is not null && groupIndex < reuseGroups.Length
                        ? reuseGroups[groupIndex].Indexes
                        : null;
                    var indexCount = group.Indexes.Count;
                    // Every used index is overwritten below; skip zero-initializing large index arrays.
                    var indexes = reusableIndexes is not null && reusableIndexes.Length >= indexCount
                        ? reusableIndexes
                        : GC.AllocateUninitializedArray<uint>(GrowthSize(indexCount, reusableIndexes?.Length ?? 0));
                    for (var index = 0; index < indexCount; index++)
                    {
                        indexes[index] = group.Indexes[index] - (uint)vertexStart;
                    }

                    groups[groupIndex] = new AvatarFragmentGroup(
                        group.Material,
                        indexes,
                        group.BoundingRadius,
                        group.ObjectId)
                    {
                        IndexCount = indexCount,
                    };
                }

                // Copy straight into reusable/grown arrays; List.GetRange allocates an intermediate
                // list, which doubled the fragment copy for every rebuilt avatar in a crowd. The copies
                // overwrite every used element, so uninitialized arrays avoid zero-filling multi-megabyte
                // buffers.
                var vertices = CopyRangeOrReuse(Vertices, vertexStart, vertexCount, reuse?.Vertices);
                var skins = CopyRangeOrReuse(Skins, skinStart, skinCount, reuse?.Skins);
                var slots = CopyRangeOrReuse(Slots, slotStart, slotCount, reuse?.Slots);

                var emitters = CaptureFragmentEmitters(this, context, emitterStart);

                return new AvatarFragment(0, vertices, skins, slots, groups)
                {
                    VertexCount = vertexCount,
                    SkinCount = skinCount,
                    SlotCount = slotCount,
                    GroupCount = groupCount,
                    Emitters = emitters ?? Array.Empty<AvatarFragmentEmitter>(),
                };
            }

            /// <summary>
            /// Releases references to the scene and last build's materials before the scratch build waits
            /// in the shared pool, while keeping the grown list/dictionary capacities for the next rent.
            /// </summary>
            public void Release()
            {
                Scene = null!;
                ObjectsByLocalId = null!;
                FlexibleFrame = null!;
                foreach (var group in Groups)
                {
                    group.Indexes.Clear();
                    _indexListPool.Add(group.Indexes);
                }

                Groups.Clear();
                _mergeLookup.Clear();
                _mergedGroups.Clear();
                Vertices.Clear();
                Indices.Clear();
                Skins.Clear();
                Slots.Clear();
                Roots.Clear();
                RootFallbacks.Clear();
                Emitters.Clear();
                EmitterRoots.Clear();
                HasAnimatedObjects = false;
                NearestAnimatedDistance = float.PositiveInfinity;
            }

            private static int GrowthSize(int count, int capacity)
            {
                if (capacity >= count)
                {
                    return capacity;
                }

                var grown = capacity == 0 ? count : capacity + Math.Max(capacity / 2, 32);
                return Math.Max(count, grown);
            }

            public WorldMesh ToMesh(Vector3 cameraPosition, WorldAvatarOverlayBuffers? reuseBuffers = null)
            {
                WorldVertex[]? reuseVertices = null;
                WorldVertexSkin[]? reuseSkinning = null;
                uint[]? reuseIndices = null;
                WorldSkinSlot[]? reuseSlots = null;
                Guid[]? reuseRoots = null;
                WorldAvatarRoot[]? reuseRootFallbacks = null;
                if (reuseBuffers is not null)
                {
                    reuseVertices = reuseBuffers.Vertices;
                    reuseSkinning = reuseBuffers.Skinning;
                    reuseIndices = reuseBuffers.Indices;
                    reuseSlots = reuseBuffers.Slots;
                    reuseRoots = reuseBuffers.Roots;
                    reuseRootFallbacks = reuseBuffers.RootFallbacks;
                    reuseBuffers.Vertices = null;
                    reuseBuffers.Skinning = null;
                    reuseBuffers.Indices = null;
                    reuseBuffers.Slots = null;
                    reuseBuffers.Roots = null;
                    reuseBuffers.RootFallbacks = null;
                }

                var cameraRenderPosition = SecondLifeCoordinates.ToRenderPosition(cameraPosition);
                var ordered = MergeGroups(Groups, _mergeLookup, _mergedGroups)
                    .OrderBy(group => group.Material.AlphaMode == WorldAlphaMode.Blend ? 1 : 0)
                    .ThenByDescending(group => group.Material.AlphaMode == WorldAlphaMode.Blend ? Vector3.DistanceSquared(group.Center, cameraRenderPosition) : 0)
                    .ToArray();
                // Write the final index buffer directly instead of copying every group into a growing
                // List and then copying that list again. A crowded remote overlay moves several
                // megabytes of indices per rebuild through this path.
                var indexCount = 0;
                foreach (var group in ordered)
                {
                    indexCount += group.Indexes.Count;
                }

                var meshIndices = indexCount == 0
                    ? Array.Empty<uint>()
                    : (reuseIndices is not null && reuseIndices.Length == indexCount
                        ? reuseIndices
                        : GC.AllocateUninitializedArray<uint>(indexCount));
                reuseIndices = null;
                var batches = new List<WorldDrawBatch>(ordered.Length);
                var indexOffset = 0;
                foreach (var group in ordered)
                {
                    var start = indexOffset;
                    CollectionsMarshal.AsSpan(group.Indexes).CopyTo(meshIndices.AsSpan(indexOffset));
                    indexOffset += group.Indexes.Count;
                    batches.Add(new WorldDrawBatch(start, group.Indexes.Count, group.Material, group.Center, false, Array.Empty<Guid>(), Array.Empty<float>(), Array.Empty<float>())
                    {
                        BoundingRadius = group.BoundingRadius,
                        SkinRoot = group.RootIndex,
                        SkinBase = Roots.Count + group.SlotBase,
                    });
                }

                var vertices = ToArrayOrReuse(Vertices, ref reuseVertices);
                return new WorldMesh(vertices, meshIndices, batches, Scene.Textures, Scene.Generation)
                {
                    HasAnimatedObjects = HasAnimatedObjects,
                    NearestAnimatedDistance = NearestAnimatedDistance,
                    // Copy: the build lists/dictionaries are reused by the next build on this thread.
                    ParticleEmitters = Emitters.Count == 0 ? Array.Empty<WorldParticleEmitter>() : Emitters.ToArray(),
                    Skinning = ToArrayOrReuse(Skins, ref reuseSkinning),
                    // Bind-pose local extents so impostor cards frame the whole body (head to feet,
                    // including worn attachments) instead of a fixed 3 m window.
                    AvatarBounds = ComputeAvatarBounds(vertices, meshIndices, batches),
                    SkinLayout = new WorldSkinLayout(
                        ToArrayOrReuse(Roots, ref reuseRoots),
                        ToArrayOrReuse(RootFallbacks, ref reuseRootFallbacks),
                        ToArrayOrReuse(Slots, ref reuseSlots))
                    {
                        EmitterRoots = EmitterRoots.Count == 0
                            ? new Dictionary<Guid, int>()
                            : new Dictionary<Guid, int>(EmitterRoots),
                    },
                };
            }

            private static T[] ToArrayOrReuse<T>(List<T> list, ref T[]? reusable)
            {
                var array = reusable;
                reusable = null;
                if (list.Count == 0)
                {
                    return Array.Empty<T>();
                }

                if (array is null || array.Length != list.Count)
                {
                    array = GC.AllocateUninitializedArray<T>(list.Count);
                }

                CollectionsMarshal.AsSpan(list).CopyTo(array);
                return array;
            }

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

            private static T[] CopyRangeOrReuse<T>(List<T> list, int start, int count, T[]? reusable)
            {
                if (count <= 0)
                {
                    return Array.Empty<T>();
                }

                var array = reusable is not null && reusable.Length >= count
                    ? reusable
                    : GC.AllocateUninitializedArray<T>(GrowthSize(count, reusable?.Length ?? 0));
                CollectionsMarshal.AsSpan(list).Slice(start, count).CopyTo(array);
                return array;
            }

            private static T[] CopyRangeUninitialized<T>(List<T> list, int start, int count)
            {
                if (count <= 0)
                {
                    return Array.Empty<T>();
                }

                var array = GC.AllocateUninitializedArray<T>(count);
                CollectionsMarshal.AsSpan(list).Slice(start, count).CopyTo(array);
                return array;
            }

            /// <summary>
            /// Vertical (render-space Y) extent of every avatar root's bind-pose vertices. One pass over
            /// the merged indices; root 0 (geometry already in region space) is skipped.
            /// </summary>
            private static Dictionary<int, WorldAvatarLocalBounds>? ComputeAvatarBounds(
                WorldVertex[] vertices,
                uint[] indices,
                IReadOnlyList<WorldDrawBatch> batches)
            {
                Dictionary<int, (float Min, float Max)>? ranges = null;
                foreach (var batch in batches)
                {
                    if (batch.SkinRoot <= 0 || batch.IndexCount <= 0)
                    {
                        continue;
                    }

                    ranges ??= [];
                    if (ranges.TryGetValue(batch.SkinRoot, out var range) == false)
                    {
                        range = (float.PositiveInfinity, float.NegativeInfinity);
                    }

                    var end = Math.Min(indices.Length, batch.StartIndex + batch.IndexCount);
                    for (var index = batch.StartIndex; index < end; index++)
                    {
                        var y = vertices[indices[index]].Position.Y;
                        if (y < range.Min)
                        {
                            range.Min = y;
                        }
                        if (y > range.Max)
                        {
                            range.Max = y;
                        }
                    }

                    ranges[batch.SkinRoot] = range;
                }

                if (ranges is null)
                {
                    return null;
                }

                var bounds = new Dictionary<int, WorldAvatarLocalBounds>(ranges.Count);
                foreach (var (root, range) in ranges)
                {
                    if (float.IsFinite(range.Min) == true && float.IsFinite(range.Max) == true)
                    {
                        bounds[root] = new WorldAvatarLocalBounds(range.Min, range.Max);
                    }
                }

                return bounds.Count == 0 ? null : bounds;
            }
        }
    }
}
