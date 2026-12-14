using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.Character;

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

        /// <summary>Per-thread scratch build; each build returns before the next one on that thread can start.</summary>
        [ThreadStatic]
        private static OverlayBuild? t_overlayBuild;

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
            long animeshRevision = 0)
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
            // Reuse the large vertex/skin/index lists across builds on the same worker thread; growing
            // them from zero allocated several megabytes per crowded overlay build.
            var build = t_overlayBuild ??= new OverlayBuild();
            build.Reset(
                scene,
                objectsByLocalId,
                flexibleSimulator is null ? null : new WorldFlexibleFrame(flexibleSimulator, cameraPosition, scene.Wind, timeSeconds),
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

            // Pre-size the output buffers from the geometry we already know about. Growing large
            // List<WorldVertex>/List<uint> buffers by doubling was the overlay builder's dominant
            // allocation source in crowded regions.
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

                if (HidesClassicBody(avatar.Id) == false
                    && geometries.TryGetValue(avatar.Id, out var estimatedBody) == true)
                {
                    estimatedVertices += estimatedBody.VertexCount;
                }

                if (wornByAvatar.TryGetValue(avatar.Id, out var estimatedWorn) == true)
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

            var vertexCapacity = (int)Math.Clamp(estimatedVertices, 4096, 2_500_000);
            if (build.Vertices.Capacity < vertexCapacity)
            {
                build.Vertices.Capacity = vertexCapacity;
            }
            if (build.Skins.Capacity < vertexCapacity)
            {
                build.Skins.Capacity = vertexCapacity;
            }
            var indexCapacity = Math.Min(vertexCapacity * 4, 16_000_000);
            if (build.Indices.Capacity < indexCapacity)
            {
                build.Indices.Capacity = indexCapacity;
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

                var context = build.BeginAvatar(avatar, root);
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
                if (fragmentCache is not null && fragmentCache.TryGet(avatar.Id, fragmentRevision) is { } cached)
                {
                    // This avatar's bind-pose geometry is unchanged; only its root moved, and the draw
                    // path applies roots per frame. Reuse the fragment and skip re-tessellating the crowd.
                    AppendFragment(build, context, cached);
                    fragmentCache.MarkReused();
                    continue;
                }

                var fragmentVertexStart = build.Vertices.Count;
                var fragmentSkinStart = build.Skins.Count;
                var fragmentSlotStart = build.Slots.Count;
                var fragmentGroupStart = build.Groups.Count;
                var fragmentEmitterStart = build.Emitters.Count;
                var animatedBefore = build.HasAnimatedObjects;
                var nearestAnimatedBefore = build.NearestAnimatedDistance;

                var jellyColor = Vector4.One;
                var jelly = jellyAvatars is not null && jellyAvatars.TryGetValue(avatar.Id, out jellyColor);
                if (avatar.AppearanceLoaded == false)
                {
                    // A not-yet-loaded avatar draws no body or attachments; LLVOAvatar replaces it with
                    // the loading cloud particle source (lldrawpoolavatar.cpp:709-731,
                    // llvoavatar.cpp:3462-3494).
                    AddLoadingCloud(build, context, avatar);
                }
                else
                {
                    if (geometries.TryGetValue(avatar.Id, out var geometry) == true
                        && geometry.VertexCount > 0
                        && geometry.Indices.Length > 0
                        && (jelly || HidesClassicBody(avatar.Id) == false))
                    {
                        // Jelly dolls always show the system body, flat-coloured and unlit; their worn
                        // attachments were skipped when the groups were collected.
                        AddBody(
                            build,
                            context,
                            jelly
                                ? avatar with
                                {
                                    FaceMaterials =
                                    [
                                        new WorldSurfaceMaterial
                                        {
                                            Color = jellyColor,
                                            AlphaMode = WorldAlphaMode.Opaque,
                                            AutoDetectAlpha = false,
                                            Fullbright = true,
                                        },
                                    ],
                                }
                                : avatar,
                            geometry);
                    }

                    if (jelly == false && wornByAvatar.TryGetValue(avatar.Id, out var worn) == true)
                    {
                        foreach (var attachment in worn)
                        {
                            AddAttachment(build, context, attachment);
                        }
                    }
                }

                // Particle sources and flexible/animated content bake frame- or root-dependent state,
                // so those avatars stay uncached and rebuild every pass.
                if (fragmentCache is not null
                    && build.Emitters.Count == fragmentEmitterStart
                    && build.HasAnimatedObjects == animatedBefore
                    && build.NearestAnimatedDistance == nearestAnimatedBefore)
                {
                    fragmentCache.Store(
                        avatar.Id,
                        fragmentRevision,
                        build.CaptureFragment(
                            fragmentVertexStart,
                            fragmentSkinStart,
                            fragmentSlotStart,
                            fragmentGroupStart));
                }
            }

            if (ownerless.Count > 0 && filter != AvatarOverlayFilter.SelfOnly)
            {
                var context = build.BeginRegionSpace();
                foreach (var attachment in ownerless)
                {
                    AddAttachment(build, context, attachment);
                }
            }

            return build.ToMesh(cameraPosition);
        }

        /// <summary>
        /// LLVOAvatar::idleUpdateLoadingEffect's loading cloud: one angle-cone source around the
        /// avatar root whose particles fade over four seconds and are pulled back to the source
        /// (TARGET_POS), producing a soft drifting puff in place of the body.
        /// </summary>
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
            var radius = 0f;
            for (var index = 0; index < geometry.VertexCount; index++)
            {
                var position = geometry.Positions[index];
                var normal = geometry.Normals[index];
                if (normal.LengthSquared() < 0.000001f)
                {
                    normal = Vector3.UnitZ;
                }

                radius = MathF.Max(radius, position.Length());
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

            var faceIndexes = new Dictionary<int, List<uint>>();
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
                    faceList = [];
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
            var boundingRadius = MathF.Max(1.5f, radius * scale + AnimationMargin);
            foreach (var pair in faceIndexes.OrderBy(pair => pair.Key))
            {
                build.AddGroup(context, faceMaterials[pair.Key].ResolveTextureAlpha(build.Scene.Textures), pair.Value, boundingRadius, avatar.Id);
            }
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
            var isRigged = ownerAvatar is not null && WorldAttachmentHierarchy.IsRiggedMesh(attachment);
            var isAnimated = WorldVolumeMeshBuilder.IsFlexible(attachment) || geometry?.GltfAnimation is not null;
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
                for (var index = startVertex; index < build.Vertices.Count; index++)
                {
                    var vertex = build.Vertices[index];
                    var local = Vector3.Transform(WorldSkinPalette.ToSecondLife(vertex.Position), inverseRoot);
                    var localNormal = Vector3.TransformNormal(WorldSkinPalette.ToSecondLife(vertex.Normal), inverseRoot);
                    build.Vertices[index] = vertex with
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

            var radius = 0f;
            for (var index = startVertex; index < build.Vertices.Count; index++)
            {
                var vertex = build.Vertices[index];
                var avatarLocal = isRigged || isAnimated
                    ? WorldSkinPalette.ToSecondLife(vertex.Position)
                    : Vector3.Transform(WorldSkinPalette.ToSecondLife(vertex.Position), rigidLocal);
                radius = MathF.Max(radius, avatarLocal.Length());
                build.Vertices[index] = vertex with { ObjectId = attachment.Id };
            }

            var faceIndexes = new Dictionary<int, List<uint>>();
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
                    faceList = [];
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
            foreach (var pair in faceIndexes.OrderBy(pair => pair.Key))
            {
                build.AddGroup(context, faceMaterials[pair.Key].ResolveTextureAlpha(build.Scene.Textures), pair.Value, boundingRadius, attachment.Id);
            }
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
            var skinWeights = geometry.SkinWeights!;
            var lastJoint = geometry.Skin!.JointNames.Length - 1;
            build.Scene.AvatarAttachmentSkins.TryGetValue(attachment.Id, out var buildPalette);
            var slotsByJoint = new Dictionary<int, int>();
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
                        var fallback = buildPalette is { Length: > 0 } ? buildPalette[Math.Min(joint, buildPalette.Length - 1)] : Matrix4x4.Identity;
                        build.Slots.Add(new WorldSkinSlot(WorldSkinSlotKind.Rigged, context.AvatarId, attachment.Id, joint, fallback));
                        slotsByJoint[joint] = slot;
                    }

                    joints[influence] = slot - context.SlotBase;
                }

                build.Skins.Add(new WorldVertexSkin(joints, weights));
            }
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

        private static List<AvatarBatchGroup> MergeGroups(List<AvatarBatchGroup> groups)
        {
            var byKey = new Dictionary<(WorldSurfaceMaterial Material, Guid TransparentIdentity, int RootIndex), int>();
            var merged = new List<AvatarBatchGroup>(groups.Count);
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
                            + fragment.Slots.LongLength * Unsafe.SizeOf<WorldSkinSlot>();
                        foreach (var group in fragment.Groups)
                        {
                            bytes += group.Indexes.LongLength * sizeof(uint);
                        }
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

            internal void Store(Guid avatarId, long revision, AvatarFragment? fragment)
            {
                _included.Add(avatarId);
                if (fragment is null)
                {
                    return;
                }

                _fragments[avatarId] = fragment with { Revision = revision };
                Interlocked.Increment(ref _fragmentsBuilt);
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

        private static void AppendFragment(OverlayBuild build, AvatarContext context, AvatarFragment fragment)
        {
            var vertexBase = (uint)build.Vertices.Count;
            build.Vertices.AddRange(fragment.Vertices);
            build.Skins.AddRange(fragment.Skins);
            build.Slots.AddRange(fragment.Slots);
            foreach (var group in fragment.Groups)
            {
                var indexes = new List<uint>(group.Indexes.Length);
                foreach (var index in group.Indexes)
                {
                    indexes.Add(vertexBase + index);
                }

                build.AddGroup(context, group.Material, indexes, group.BoundingRadius, group.ObjectId);
            }
        }

        /// <summary>One avatar's cached bind-pose contribution; indices in groups are fragment-relative.</summary>
        public sealed record AvatarFragment(
            long Revision,
            WorldVertex[] Vertices,
            WorldVertexSkin[] Skins,
            WorldSkinSlot[] Slots,
            AvatarFragmentGroup[] Groups);

        public readonly record struct AvatarFragmentGroup(
            WorldSurfaceMaterial Material,
            uint[] Indexes,
            float BoundingRadius,
            Guid ObjectId);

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
                int vertexStart,
                int skinStart,
                int slotStart,
                int groupStart)
            {
                // Body geometry lives in groups, not in the scratch Indices list; the groups carry
                // every final index, so a body-only avatar still produces a complete fragment.
                if (Vertices.Count == vertexStart || Groups.Count == groupStart)
                {
                    return null;
                }

                var groups = new AvatarFragmentGroup[Groups.Count - groupStart];
                for (var groupIndex = 0; groupIndex < groups.Length; groupIndex++)
                {
                    var group = Groups[groupStart + groupIndex];
                    var indexes = new uint[group.Indexes.Count];
                    for (var index = 0; index < indexes.Length; index++)
                    {
                        indexes[index] = group.Indexes[index] - (uint)vertexStart;
                    }

                    groups[groupIndex] = new AvatarFragmentGroup(
                        group.Material,
                        indexes,
                        group.BoundingRadius,
                        group.ObjectId);
                }

                // Copy straight into right-sized arrays; List.GetRange allocates an intermediate
                // list, which doubled the fragment copy for every rebuilt avatar in a crowd.
                var vertices = new WorldVertex[Vertices.Count - vertexStart];
                Vertices.CopyTo(vertexStart, vertices, 0, vertices.Length);
                var skins = new WorldVertexSkin[Skins.Count - skinStart];
                Skins.CopyTo(skinStart, skins, 0, skins.Length);
                var slots = new WorldSkinSlot[Slots.Count - slotStart];
                Slots.CopyTo(slotStart, slots, 0, slots.Length);
                return new AvatarFragment(0, vertices, skins, slots, groups);
            }

            public WorldMesh ToMesh(Vector3 cameraPosition)
            {
                var cameraRenderPosition = SecondLifeCoordinates.ToRenderPosition(cameraPosition);
                var ordered = MergeGroups(Groups)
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

                var meshIndices = new uint[indexCount];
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

                var vertices = Vertices.ToArray();
                return new WorldMesh(vertices, meshIndices, batches, Scene.Textures, Scene.Generation)
                {
                    HasAnimatedObjects = HasAnimatedObjects,
                    NearestAnimatedDistance = NearestAnimatedDistance,
                    // Copy: the build lists/dictionaries are reused by the next build on this thread.
                    ParticleEmitters = Emitters.Count == 0 ? Array.Empty<WorldParticleEmitter>() : Emitters.ToArray(),
                    Skinning = Skins.ToArray(),
                    // Bind-pose local extents so impostor cards frame the whole body (head to feet,
                    // including worn attachments) instead of a fixed 3 m window.
                    AvatarBounds = ComputeAvatarBounds(vertices, meshIndices, batches),
                    SkinLayout = new WorldSkinLayout(Roots.ToArray(), RootFallbacks.ToArray(), Slots.ToArray())
                    {
                        EmitterRoots = EmitterRoots.Count == 0
                            ? new Dictionary<Guid, int>()
                            : new Dictionary<Guid, int>(EmitterRoots),
                    },
                };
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
