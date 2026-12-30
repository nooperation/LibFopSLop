using System.Collections.Concurrent;
using System.Diagnostics;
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
        private static volatile bool s_mergeAdjacentRiggedBlend =
            Environment.GetEnvironmentVariable("LIBFOPSLOP_AVATAR_BLEND_MERGE") != "0";

        /// <summary>
        /// AR2: hidden rigged alpha sections order last and adjacent same-material rigged alpha groups draw as one
        /// batch. A/B: <c>LIBFOPSLOP_AVATAR_BLEND_MERGE=0</c> or the avatarBlendMerge diagnostics action; applies
        /// from the next overlay build.
        /// </summary>
        public static bool MergeAdjacentRiggedBlend
        {
            get => s_mergeAdjacentRiggedBlend;
            set => s_mergeAdjacentRiggedBlend = value;
        }

        /// <summary>Overlay build stages whose allocations (on the building thread) are counted.</summary>
        internal enum BuildStage
        {
            /// <summary>Entry setup, fragment cache lookups and work-unit planning.</summary>
            Setup,

            /// <summary>Building changed avatars' fragments (only the building thread's share when units run in parallel).</summary>
            Units,

            /// <summary>Merging unit fragments, caching them and appending every avatar to the build.</summary>
            Append,

            /// <summary>Region-space attachments and the final mesh (index buffer, batches, layout).</summary>
            ToMesh,

            /// <summary>Inside <see cref="Units"/>, on every thread: renting and sizing a unit's scratch.</summary>
            UnitSetup,

            /// <summary>Inside <see cref="Units"/>, on every thread: the classic body.</summary>
            UnitBody,

            /// <summary>Inside <see cref="Units"/>, on every thread: tessellating worn attachments.</summary>
            UnitAttachments,

            /// <summary>Inside <see cref="Units"/>, on every thread: copying the scratch into the fragment.</summary>
            UnitCapture,
        }

        private static readonly long[] s_stageAllocatedBytes = new long[8];

        /// <summary>Diagnostics: bytes allocated per <see cref="BuildStage"/> by all overlay builds so far.</summary>
        internal static long StageAllocatedBytes(BuildStage stage) => Interlocked.Read(ref s_stageAllocatedBytes[(int)stage]);

        private static readonly long[] s_stageTicks = new long[4];

        [ThreadStatic]
        private static long t_stageTimestamp;

        /// <summary>Diagnostics: Stopwatch ticks spent per main <see cref="BuildStage"/> (Setup..ToMesh) by all overlay builds.</summary>
        internal static long StageTicks(BuildStage stage) => (int)stage < 4 ? Interlocked.Read(ref s_stageTicks[(int)stage]) : 0;

        /// <summary>Like <see cref="AddStageAllocation"/>, and also adds the time since the previous main-stage mark.</summary>
        private static long MarkMainStage(BuildStage stage, long since)
        {
            var now = Stopwatch.GetTimestamp();
            Interlocked.Add(ref s_stageTicks[(int)stage], now - t_stageTimestamp);
            t_stageTimestamp = now;
            return AddStageAllocation(stage, since);
        }

        private static long AddStageAllocation(BuildStage stage, long since)
        {
            var now = GC.GetAllocatedBytesForCurrentThread();
            Interlocked.Add(ref s_stageAllocatedBytes[(int)stage], now - since);
            return now;
        }

        /// <summary>RenderAvatarMaxNonImpostors: full bodies/garments for this many nearest peers; the rest get proxies.</summary>
        public const int DefaultMaximumRemoteAvatars = 12;

        /// <summary>
        /// Peers past <see cref="DefaultMaximumRemoteAvatars"/> that still get their full geometry built,
        /// only to be baked into impostor cards of their real appearance (V5; the official impostors
        /// every avatar past RenderAvatarMaxNonImpostors). Farther ones fall back to proxies.
        /// </summary>
        public const int DefaultMaximumCardAvatars = 12;

        /// <summary>Remote avatars whose full geometry is built: drawn full or as cards.</summary>
        public const int DefaultMaximumBuiltRemoteAvatars = DefaultMaximumRemoteAvatars + DefaultMaximumCardAvatars;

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

        private static volatile bool s_excludeNeverDrawnRemoteFaces =
            Environment.GetEnvironmentVariable("LIBFOPSLOP_AVATAR_HIDDEN_FACES") != "keep";

        /// <summary>
        /// AR10: the remote overlay leaves out attachment faces that can never draw
        /// (<see cref="WorldSurfaceMaterial.IsNeverDrawn"/>), as the official viewer builds no vertex buffer for an
        /// alpha-0 face (LLVOVolume::rebuildGeom, llvovolume.cpp ~5990). Mesh bodies carry their hidden sections as
        /// such faces: in a Bonifacio crowd they were 563 of 1,024 batches and 1.50M of 2.46M triangles, all of them
        /// tessellated, packed, uploaded and held in the arena for nothing. The self overlay keeps them: the agent's
        /// own invisible attachment faces stay pickable by the transparent pick (build tools). Diagnostics A/B:
        /// <c>avatarDebug keepHiddenFaces=true</c>, or LIBFOPSLOP_AVATAR_HIDDEN_FACES=keep.
        /// </summary>
        public static bool ExcludeNeverDrawnRemoteFaces
        {
            get => s_excludeNeverDrawnRemoteFaces;
            set
            {
                if (s_excludeNeverDrawnRemoteFaces != value)
                {
                    s_excludeNeverDrawnRemoteFaces = value;
                    BumpDebugFilters();
                }
            }
        }

        private static volatile float s_simplifyPixelAngle;
        private static long s_simplifyCulledAttachments;

        /// <summary>Lite mode: an attachment whose largest extent is under this many clustering cells is left out.</summary>
        private const float SimplifyCullCells = 1f;

        /// <summary>Lite mode: attachments left out for being smaller than a cell, since start.</summary>
        public static long SimplifyCulledAttachments => Interlocked.Read(ref s_simplifyCulledAttachments);

        /// <summary>
        /// Lite mode: the clustering cell size in metres per metre of camera distance (about one and a half pixels'
        /// angle), or 0 to build avatars at full detail. See <see cref="WorldMeshClusterSimplifier"/>.
        /// </summary>
        public static float SimplifyPixelAngle
        {
            get => s_simplifyPixelAngle;
            set => s_simplifyPixelAngle = float.IsFinite(value) && value > 0f ? value : 0f;
        }

        private static long s_neverDrawnFacesRemoved;
        private static long s_neverDrawnVerticesRemoved;

        /// <summary>Diagnostics: attachment faces and vertices left out of remote fragments since start.</summary>
        public static (long Faces, long Vertices) NeverDrawnRemoved =>
            (Interlocked.Read(ref s_neverDrawnFacesRemoved), Interlocked.Read(ref s_neverDrawnVerticesRemoved));

        /// <summary>Clustered attachments by input; each generation holds up to this many output vertices (~30 MB).</summary>
        private static readonly WorldMeshSimplifyCache s_simplifyCache = new(250_000);

        /// <summary>Diagnostics: simplify cache hits, misses and entries.</summary>
        public static (long Hits, long Misses, int Entries) SimplifyCacheTotals =>
            (s_simplifyCache.Hits, s_simplifyCache.Misses, s_simplifyCache.Count);

        /// <summary>Drops the cached clustered attachments (lite mode turned off).</summary>
        public static void ClearSimplifyCache() => s_simplifyCache.Clear();

        /// <summary>
        /// Lite mode: replaces the attachment range just added to <paramref name="build"/> with its clustered form
        /// (<see cref="WorldMeshClusterSimplifier"/>) at the build's cell size.
        /// </summary>
        private static void SimplifyAttachment(OverlayBuild build, int startVertex, int startIndex, int startSkin, int riggedSlotStart)
        {
            var vertexCount = build.Vertices.Count - startVertex;
            if (vertexCount <= 0 || build.Skins.Count - startSkin != vertexCount)
            {
                return;
            }

            // A rigged mesh's vertices are in its bind space, which need not be metres: the joint matrices (inverse
            // bind times the joint's pose) carry the scale that puts it on the skeleton. Measure the cell in those
            // units.
            var unitScale = 1f;
            if (riggedSlotStart >= 0)
            {
                var sum = 0.0;
                var count = 0;
                for (var slot = riggedSlotStart; slot < build.Slots.Count; slot++)
                {
                    var matrix = build.Slots[slot].Fallback;
                    var determinant =
                        (matrix.M11 * ((matrix.M22 * matrix.M33) - (matrix.M23 * matrix.M32)))
                        - (matrix.M12 * ((matrix.M21 * matrix.M33) - (matrix.M23 * matrix.M31)))
                        + (matrix.M13 * ((matrix.M21 * matrix.M32) - (matrix.M22 * matrix.M31)));
                    var scale = MathF.Cbrt(MathF.Abs(determinant));
                    if (float.IsFinite(scale) && scale > 1e-5f)
                    {
                        sum += scale;
                        count++;
                    }
                }

                if (count > 0)
                {
                    unitScale = (float)(sum / count);
                }
            }

            // Contribution cull: an attachment smaller than one cell (a pixel or two on screen) is not drawn at all.
            var cell = build.SimplifyCell / unitScale;
            var minimum = new Vector3(float.MaxValue);
            var maximum = new Vector3(float.MinValue);
            foreach (ref readonly var vertex in CollectionsMarshal.AsSpan(build.Vertices)[startVertex..])
            {
                minimum = Vector3.Min(minimum, vertex.Position);
                maximum = Vector3.Max(maximum, vertex.Position);
            }

            var extent = maximum - minimum;
            if (MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z)) < cell * SimplifyCullCells)
            {
                Interlocked.Increment(ref s_simplifyCulledAttachments);
                build.Indices.RemoveRange(startIndex, build.Indices.Count - startIndex);
                build.Vertices.RemoveRange(startVertex, vertexCount);
                build.Skins.RemoveRange(startSkin, vertexCount);
                return;
            }

            var vertices = CollectionsMarshal.AsSpan(build.Vertices)[startVertex..];
            var skins = CollectionsMarshal.AsSpan(build.Skins)[startSkin..];
            var indices = CollectionsMarshal.AsSpan(build.Indices)[startIndex..];
            int keptVertices;
            int keptIndices;
            // A fragment is rebuilt whole when any of its parts changes; the unchanged parts take their result
            // from the cache instead of being clustered again.
            var key = WorldMeshSimplifyCache.KeyOf(vertices, skins, indices, (uint)startVertex, cell);
            if (s_simplifyCache.TryGet(key, out var cached))
            {
                if (cached.Vertices is null || cached.Skins is null || cached.Indices is null)
                {
                    return;
                }

                keptVertices = cached.Vertices.Length;
                keptIndices = cached.Indices.Length;
                cached.Vertices.CopyTo(vertices);
                cached.Skins.CopyTo(skins);
                for (var index = 0; index < keptIndices; index++)
                {
                    indices[index] = cached.Indices[index] + (uint)startVertex;
                }
            }
            else if (WorldMeshClusterSimplifier.Simplify(vertices, skins, indices, (uint)startVertex, cell, out keptVertices, out keptIndices) == false)
            {
                s_simplifyCache.StoreUnchanged(key);
                return;
            }
            else
            {
                s_simplifyCache.Store(key, vertices[..keptVertices], skins[..keptVertices], indices[..keptIndices], (uint)startVertex);
            }

            build.Indices.RemoveRange(startIndex + keptIndices, build.Indices.Count - startIndex - keptIndices);
            build.Vertices.RemoveRange(startVertex + keptVertices, vertexCount - keptVertices);
            build.Skins.RemoveRange(startSkin + keptVertices, vertexCount - keptVertices);
        }

        /// <summary>
        /// Drops the vertices, skins and triangles of an attachment's never-drawn faces from the range just added to
        /// <paramref name="build"/>. A face's vertices are its own (mesh submeshes and prim faces do not share them),
        /// so the kept ones slide down in order and the indices are remapped.
        /// </summary>
        private static void RemoveNeverDrawnFaces(
            OverlayBuild build,
            IReadOnlyList<WorldSurfaceMaterial> faceMaterials,
            bool riggedMesh,
            int startVertex,
            int startIndex,
            int startSkin)
        {
            var faceCount = faceMaterials.Count;
            var vertexCount = build.Vertices.Count - startVertex;
            if (faceCount == 0 || vertexCount <= 0 || build.Skins.Count - startSkin != vertexCount)
            {
                return;
            }

            Span<bool> hidden = faceCount <= 128 ? stackalloc bool[faceCount] : new bool[faceCount];
            var hiddenFaces = 0;
            for (var face = 0; face < faceCount; face++)
            {
                hidden[face] = ResolveWornFaceAlpha(faceMaterials[face], build.Scene.Textures, riggedMesh).IsNeverDrawn;
                hiddenFaces += hidden[face] ? 1 : 0;
            }

            if (hiddenFaces == 0)
            {
                return;
            }

            var remap = System.Buffers.ArrayPool<int>.Shared.Rent(vertexCount);
            try
            {
                var vertices = CollectionsMarshal.AsSpan(build.Vertices)[startVertex..];
                var skins = CollectionsMarshal.AsSpan(build.Skins)[startSkin..];
                var kept = 0;
                for (var index = 0; index < vertexCount; index++)
                {
                    if (hidden[Math.Clamp(vertices[index].MaterialSlot, 0, faceCount - 1)])
                    {
                        remap[index] = -1;
                        continue;
                    }

                    remap[index] = kept;
                    if (kept != index)
                    {
                        vertices[kept] = vertices[index];
                        skins[kept] = skins[index];
                    }

                    kept++;
                }

                if (kept == vertexCount)
                {
                    return;
                }

                var indices = CollectionsMarshal.AsSpan(build.Indices);
                var write = startIndex;
                for (var index = startIndex; index + 2 < indices.Length; index += 3)
                {
                    var a = (long)indices[index] - startVertex;
                    var b = (long)indices[index + 1] - startVertex;
                    var c = (long)indices[index + 2] - startVertex;
                    if ((ulong)a >= (ulong)vertexCount || (ulong)b >= (ulong)vertexCount || (ulong)c >= (ulong)vertexCount)
                    {
                        continue;
                    }

                    var mappedA = remap[a];
                    var mappedB = remap[b];
                    var mappedC = remap[c];
                    if (mappedA < 0 || mappedB < 0 || mappedC < 0)
                    {
                        continue;
                    }

                    indices[write] = (uint)(startVertex + mappedA);
                    indices[write + 1] = (uint)(startVertex + mappedB);
                    indices[write + 2] = (uint)(startVertex + mappedC);
                    write += 3;
                }

                build.Indices.RemoveRange(write, build.Indices.Count - write);
                build.Vertices.RemoveRange(startVertex + kept, vertexCount - kept);
                build.Skins.RemoveRange(startSkin + kept, vertexCount - kept);
                Interlocked.Add(ref s_neverDrawnFacesRemoved, hiddenFaces);
                Interlocked.Add(ref s_neverDrawnVerticesRemoved, vertexCount - kept);
            }
            finally
            {
                System.Buffers.ArrayPool<int>.Shared.Return(remap);
            }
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
        // One pool per filter: a self or HUD build that took the crowd-sized remote scratch would leave the
        // next remote build to regrow ~100 MB of lists.
        private static readonly ConcurrentBag<OverlayBuild>[] s_overlayBuildPools = [[], [], []];
        private static readonly int[] s_overlayBuildPoolCounts = new int[3];

        // Per-avatar work-unit scratch lives in its own pool. Sharing one pool with the top-level builds
        // let every pooled scratch grow to the whole crowd (~1M vertices, ~150 MB of lists each) and the
        // pool grow to peak concurrency: live Ahern held ~1.8 GB of unaccounted WorldVertex[] this way.
        private static readonly ConcurrentBag<OverlayBuild> s_unitScratchPool = [];
        private static int s_unitScratchPoolCount;
        private static readonly PoolDemand s_unitScratchDemand = new(TimeSpan.FromSeconds(30));
        private static long s_unitScratchDropped;

        /// <summary>Top-level builds kept for reuse per filter.</summary>
        internal const int MaximumPooledOverlayBuilds = 2;

        /// <summary>A work-unit scratch above this many vertices is trimmed before it is pooled.</summary>
        internal const int UnitScratchTrimVertices = 262_144;

        internal static int MaximumPooledUnitScratch => Math.Max(2, Environment.ProcessorCount);

        /// <summary>Diagnostics/tests: pooled top-level builds and work-unit scratch.</summary>
        internal static (int Builds, int UnitScratch) PooledOverlayBuildCounts =>
            (Volatile.Read(ref s_overlayBuildPoolCounts[0]) + Volatile.Read(ref s_overlayBuildPoolCounts[1]) + Volatile.Read(ref s_overlayBuildPoolCounts[2]),
                Volatile.Read(ref s_unitScratchPoolCount));

        /// <summary>Diagnostics: the vertex, skin and index lists of the pooled work-unit scratch, and sets dropped so far.</summary>
        internal static (long Bytes, long Dropped) PooledUnitScratchMemory
        {
            get
            {
                long bytes = 0;
                foreach (var scratch in s_unitScratchPool)
                {
                    bytes += scratch.HeldBytes;
                }

                return (bytes, Interlocked.Read(ref s_unitScratchDropped));
            }
        }

        /// <summary>
        /// Lets go of work-unit scratch that was not needed at the same time for half a minute or more: a set is up to 30 MB,
        /// and an arrival in a crowd leaves one per worker.
        /// </summary>
        internal static void TrimUnitScratch(TimeSpan now) => KeepUnitScratch(s_unitScratchDemand.Peak(now));

        /// <summary>For a view that will not be built for a while.</summary>
        internal static void DropUnitScratch() => KeepUnitScratch(0);

        private static void KeepUnitScratch(int sets)
        {
            while (Volatile.Read(ref s_unitScratchPoolCount) > sets && s_unitScratchPool.TryTake(out _))
            {
                Interlocked.Decrement(ref s_unitScratchPoolCount);
                Interlocked.Increment(ref s_unitScratchDropped);
            }
        }

        /// <summary>For a view that is closed: whole builds and the pieces of split avatars too.</summary>
        internal static void DropAllScratch()
        {
            DropUnitScratch();
            for (var filter = 0; filter < s_overlayBuildPools.Length; filter++)
            {
                while (s_overlayBuildPools[filter].TryTake(out _))
                {
                    Interlocked.Decrement(ref s_overlayBuildPoolCounts[filter]);
                }
            }

            lock (s_chunkFragmentPool)
            {
                s_chunkFragmentPool.Clear();
                s_chunkFragmentPoolBytes = 0;
            }
        }

        private static OverlayBuild RentPooled(ConcurrentBag<OverlayBuild> pool, ref int count)
        {
            if (pool.TryTake(out var pooled))
            {
                Interlocked.Decrement(ref count);
                return pooled;
            }

            return new OverlayBuild();
        }

        private static void ReturnPooled(ConcurrentBag<OverlayBuild> pool, ref int count, OverlayBuild build, int maximum, int trimVertices)
        {
            build.Release();
            if (Interlocked.Increment(ref count) > maximum)
            {
                // Over the cap: drop it and let the GC reclaim its lists.
                Interlocked.Decrement(ref count);
                return;
            }

            if (trimVertices > 0)
            {
                build.TrimTo(trimVertices);
            }

            pool.Add(build);
        }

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
            WorldAvatarOverlayBuffers? reuseBuffers = null,
            CancellationToken cancellationToken = default,
            bool hideSelfHead = false)
        {
            ArgumentNullException.ThrowIfNull(scene);
            ArgumentNullException.ThrowIfNull(geometries);

            if (fragmentCache is not null)
            {
                // A change in the jelly-doll set changes the fragments themselves (attachments hidden,
                // flat body colour), so the debug/filter revision folds it in. Animated mesh attachments
                // are keyed per wearer instead (wornAnimeshByAvatar): any animesh starting or stopping in
                // the region used to clear every cached fragment and rebuild the whole crowd.
                fragmentCache.Prepare(
                    avatarRevisions?.Epoch ?? 0,
                    HashCode.Combine(DebugFilterRevision, jellyRevision, hideSelfHead));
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
            var poolIndex = Math.Clamp((int)filter, 0, s_overlayBuildPools.Length - 1);
            var build = RentPooled(s_overlayBuildPools[poolIndex], ref s_overlayBuildPoolCounts[poolIndex]);
            try
            {
            build.Reset(
                scene,
                objectsByLocalId,
                flexibleFrame,
                timeSeconds,
                cameraPosition);
            var excludeNeverDrawn = filter == AvatarOverlayFilter.RemoteOnly && ExcludeNeverDrawnRemoteFaces;
            build.ExcludeNeverDrawn = excludeNeverDrawn;

            // LLVOAvatar::updateMeshVisibility: Bakes-on-Mesh faces among every attached object (HUDs, flexible,
            // animesh and debug-hidden pieces included) hide the matching classic body parts. The faces are
            // scanned lazily, only for avatars whose body is actually rebuilt (cached fragments skip it).
            var attachedByAvatar = new Dictionary<Guid, List<WorldSceneObject>>();
            var hiddenPartsByAvatar = new Dictionary<Guid, AvatarBakeMask>();
            var wornByAvatar = new Dictionary<Guid, List<WorldSceneObject>>();
            Dictionary<Guid, int>? wornAnimeshByAvatar = null;
            var ownerless = new List<WorldSceneObject>();
            foreach (var worldObject in scene.Objects)
            {
                if (WorldAttachmentHierarchy.IsWorn(worldObject, objectsByLocalId) == false)
                {
                    continue;
                }

                var isHud = WorldAttachmentHierarchy.IsHudAttachment(worldObject, objectsByLocalId);
                if (WorldAttachmentHierarchy.TryFindAvatarAncestor(worldObject, objectsByLocalId, out var owner) == false)
                {
                    if (isHud == false)
                    {
                        ownerless.Add(worldObject);
                    }

                    continue;
                }

                if (attachedByAvatar.TryGetValue(owner.Id, out var attached) == false)
                {
                    attached = [];
                    attachedByAvatar[owner.Id] = attached;
                }

                attached.Add(worldObject);

                if (isHud == true)
                {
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

                if (hideSelfHead && owner.Id == selfAvatarId && WorldAttachmentHierarchy.IsHeadAttachment(worldObject, objectsByLocalId))
                {
                    // RLV @showselfhead: nothing worn on the own head is drawn (LLVOAvatarSelf attachment visibility).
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
                    // which would draw it in bind pose (or deform it with the wearer's bones). The wearer's
                    // fragment key carries the set, so it rebuilds when one enters or leaves.
                    wornAnimeshByAvatar ??= [];
                    wornAnimeshByAvatar.TryGetValue(owner.Id, out var animeshKey);
                    wornAnimeshByAvatar[owner.Id] = animeshKey ^ worldObject.Id.GetHashCode();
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
            }

            // The classic parts each avatar's Bakes-on-Mesh attachments hide. A part whose Bakes-on-Mesh
            // pieces are still downloading their mesh stays visible until they arrive, so a loading mesh
            // body never leaves the avatar headless or without hands.
            AvatarBakeMask HiddenBodyParts(Guid avatarId)
            {
                if (DebugHideClassicBody == true)
                {
                    return WorldAvatarBakeVisibility.ClassicParts;
                }

                if (hiddenPartsByAvatar.TryGetValue(avatarId, out var hidden) == false)
                {
                    hidden = attachedByAvatar.TryGetValue(avatarId, out var attachedObjects) == true
                        ? WorldAvatarBakeVisibility.ComputeHiddenParts(attachedObjects)
                        : AvatarBakeMask.None;
                    if (hideSelfHead && avatarId == selfAvatarId)
                    {
                        // RLV @showselfhead: the head, eyes and hair are not drawn (LLAgent::needsRenderHead); the
                        // eyelashes go with the head.
                        hidden |= AvatarBakeMask.Head | AvatarBakeMask.Eyes | AvatarBakeMask.Hair;
                    }

                    hiddenPartsByAvatar[avatarId] = hidden;
                }

                return hidden;
            }

            bool HidesClassicBody(Guid avatarId)
            {
                return (HiddenBodyParts(avatarId) & WorldAvatarBakeVisibility.ClassicParts) == WorldAvatarBakeVisibility.ClassicParts;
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
                // Bakes-on-Mesh hiding is resolved per rebuilt avatar below; the estimate counts the body.
                if (geometries.TryGetValue(avatar.Id, out var estimatedBody) == true)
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
            // The vertex and skin lists are not reserved: avatars arrive as fragments referenced in place
            // (OverlayBuild.AppendFragmentVertices), so the lists only hold clouds and region-space attachments.
            var vertexCapacity = (int)Math.Clamp(estimatedVertices + (estimatedVertices / 8), 4096, 262_144);
            var indexCapacity = Math.Min(vertexCapacity * 4, 1_048_576);
            if (build.Indices.Capacity < indexCapacity)
            {
                build.Indices.Capacity = indexCapacity;
            }

            var entries = new List<AvatarOverlayEntry>();
            var stageAllocated = GC.GetAllocatedBytesForCurrentThread();
            t_stageTimestamp = Stopwatch.GetTimestamp();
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
                var wornAnimeshKey = 0;
                wornAnimeshByAvatar?.TryGetValue(avatar.Id, out wornAnimeshKey);
                var lodBand = SculptLodIndex(cameraPosition, root.Position, FragmentLodRadius);
                var simplifyAngle = SimplifyPixelAngle;
                if (simplifyAngle > 0f)
                {
                    // Lite mode: the clustering cell follows the avatar's distance in tiers; a tier change
                    // rebuilds the fragment like a sculpt LOD band change does.
                    var simplifyDistance = MathF.Max(0.25f, Vector3.Distance(cameraPosition, root.Position) - 0.5f);
                    var simplifyTier = WorldMeshClusterSimplifier.SelectTier(
                        simplifyAngle * simplifyDistance,
                        fragmentCache?.SimplifyTier(avatar.Id) ?? -1);
                    fragmentCache?.SetSimplifyTier(avatar.Id, simplifyTier);
                    lodBand |= simplifyTier << 8;
                }

                var fragmentRevision = HashCode.Combine(
                    revision,
                    lodBand,
                    avatar.AppearanceLoaded,
                    wornAnimeshKey);
                var entry = new AvatarOverlayEntry
                {
                    Avatar = avatar,
                    Root = root,
                    FragmentRevision = fragmentRevision,
                    LodBand = lodBand,
                    WornAnimeshKey = wornAnimeshKey,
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
                entry.HiddenBodyParts = jelly ? AvatarBakeMask.None : HiddenBodyParts(avatar.Id);
                List<WorldSceneObject>? worn = null;
                if (jelly == false && wornByAvatar.TryGetValue(avatar.Id, out var wornList) == true)
                {
                    worn = wornList;
                    entry.Worn = wornList;
                }

                if (fragmentCache is not null
                    && jelly == false
                    && fragmentCache.Current(avatar.Id) is { Source: { } source } previous
                    && TryRefreshFragmentMaterials(previous, source, entry, scene.Textures, scene.TextureAlphaRevision, fragmentCache) is { } refreshed)
                {
                    // AR9: only materials changed since the cached fragment was built (a script recolouring or
                    // flickering a face's alpha, a bake or texture arriving); keep its geometry.
                    entry.RefreshedFragment = refreshed;
                    continue;
                }

                entry.PreviousPackedBytes = fragmentCache?.CurrentPackedBytes(avatar.Id);
                entry.ReusableFragment = fragmentCache?.TakeReusable(avatar.Id);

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

            stageAllocated = MarkMainStage(BuildStage.Setup, stageAllocated);
            if (workUnits.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var unit in workUnits)
                {
                    unit.ExcludeNeverDrawn = excludeNeverDrawn;
                }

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

            stageAllocated = MarkMainStage(BuildStage.Units, stageAllocated);
            foreach (var entry in entries)
            {
                var context = build.BeginAvatar(entry.Avatar, entry.Root);
                // Each avatar's vertices are appended contiguously; the slice ends where the next begins.
                entry.SegmentVertexStart = build.VirtualVertexCount;
                entry.SegmentRootIndex = context.RootIndex;
                if (entry.CachedFragment is { } cached)
                {
                    AppendFragment(build, context, cached);
                    fragmentCache?.MarkReused();
                    entry.SegmentKey = cached;
                    continue;
                }

                if (entry.RefreshedFragment is { } refreshedFragment)
                {
                    AppendFragment(build, context, refreshedFragment);
                    entry.SegmentKey = fragmentCache!.StoreRefreshed(entry.Avatar.Id, entry.FragmentRevision, refreshedFragment);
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
                    AvatarFragment? fragment;
                    if (entry.Units.Count == 1)
                    {
                        fragment = entry.Units[0].Fragment;
                    }
                    else
                    {
                        // The chunk fragments are copied into the merged one and referenced nowhere else.
                        fragment = MergeAvatarUnitFragments(entry);
                        foreach (var unit in entry.Units)
                        {
                            if (unit.Fragment is { } chunk)
                            {
                                ReturnChunkFragment(chunk);
                                unit.Fragment = null;
                            }
                        }
                    }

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

                    entry.SegmentKey = fragmentCache.Store(entry.Avatar.Id, entry.FragmentRevision, fragment, entry.PreviousPackedBytes, CaptureFragmentSource(entry, scene.TextureAlphaRevision));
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

            stageAllocated = MarkMainStage(BuildStage.Append, stageAllocated);
            var segments = new WorldAvatarMeshSegment[entries.Count + 1];
            var regionSpaceStart = build.VirtualVertexCount;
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
                build.VirtualVertexCount - regionSpaceStart,
                null);
            // With deferred recycling the cached fragments' arrays are safe to reference from the mesh.
            var referenceFragments = fragmentCache?.DeferRecycling == true;
            var finished = build.ToMesh(cameraPosition, reuseBuffers, referenceFragments) with
            {
                AvatarSegments = segments,
                OverlayBuildSerial = fragmentCache?.BuildSerial ?? 0,
            };
            MarkMainStage(BuildStage.ToMesh, stageAllocated);
            return finished;
            }
            finally
            {
                // Top-level builds reference fragments, so their own lists only hold loading clouds and
                // region-space geometry; trim them like unit scratch so one large build is not pinned.
                ReturnPooled(s_overlayBuildPools[poolIndex], ref s_overlayBuildPoolCounts[poolIndex], build, MaximumPooledOverlayBuilds, UnitScratchTrimVertices);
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

            /// <summary>The replaced fragment's packed GPU bytes, if it had any (AR9: adopted when unchanged).</summary>
            public byte[]? PreviousPackedBytes;

            /// <summary>AR9: the cached fragment with re-resolved materials, when only materials changed.</summary>
            public AvatarFragment? RefreshedFragment;
            public int LodBand;
            public int WornAnimeshKey;
            public bool IsCloud;
            public bool IsJelly;
            public Vector4 JellyColor;
            public bool IncludeBody;
            public WorldAvatarGeometry? BodyGeometry;

            /// <summary>Classic body parts hidden by Bakes-on-Mesh attachments (updateMeshVisibility).</summary>
            public AvatarBakeMask HiddenBodyParts;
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
            public bool ExcludeNeverDrawn;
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
                var setupAllocated = GC.GetAllocatedBytesForCurrentThread();
                s_unitScratchDemand.Rent();
                var scratch = RentPooled(s_unitScratchPool, ref s_unitScratchPoolCount);
                try
                {
                    scratch.Reset(scene, objectsByLocalId, flexibleFrame, timeSeconds, cameraPosition);
                    scratch.ExcludeNeverDrawn = unit.ExcludeNeverDrawn;
                    scratch.SimplifyCell = WorldMeshClusterSimplifier.CellSize(unit.Entry.LodBand >> 8);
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
                    var unitAllocated = AddStageAllocation(BuildStage.UnitSetup, setupAllocated);
                    var context = scratch.BeginAvatar(entry.Avatar, entry.Root);
                    if (unit.IncludeBody == true && entry.BodyGeometry is { } bodyGeometry)
                    {
                        var bodyAvatar = entry.Avatar;
                        if (entry.IsJelly == true)
                        {
                            // The official jelly doll is an impostor filled with the muted colour and lit
                            // through the impostor normals (pipeline.cpp:11036-11105), not fullbright.
                            bodyAvatar = bodyAvatar with
                            {
                                FaceMaterials =
                                [
                                    new WorldSurfaceMaterial
                                    {
                                        Color = entry.JellyColor,
                                        AlphaMode = WorldAlphaMode.Opaque,
                                        AutoDetectAlpha = false,
                                    },
                                ],
                            };
                        }

                        AddBody(scratch, context, bodyAvatar, bodyGeometry, entry.HiddenBodyParts);
                    }

                    unitAllocated = AddStageAllocation(BuildStage.UnitBody, unitAllocated);
                    if (entry.Worn is { } worn && unit.WornCount > 0)
                    {
                        var end = unit.WornStart + unit.WornCount;
                        for (var index = unit.WornStart; index < end; index++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            AddAttachment(scratch, context, worn[index]);
                        }
                    }

                    unitAllocated = AddStageAllocation(BuildStage.UnitAttachments, unitAllocated);
                    var reuse = unit.ReuseFragment
                        ?? (entry.Units.Count > 1 ? RentChunkFragment(unit.EstimatedVertices) : null);
                    unit.Fragment = scratch.CaptureFragment(context, 0, 0, 0, 0, 0, reuse);
                    AddStageAllocation(BuildStage.UnitCapture, unitAllocated);
                    if (unit.Fragment is null)
                    {
                        unit.OrphanEmitters = CaptureFragmentEmitters(scratch, context, 0);
                    }

                    unit.HasAnimatedObjects = scratch.HasAnimatedObjects;
                    unit.NearestAnimatedDistance = scratch.NearestAnimatedDistance;
                }
                finally
                {
                    ReturnPooled(s_unitScratchPool, ref s_unitScratchPoolCount, scratch, MaximumPooledUnitScratch, UnitScratchTrimVertices);
                    s_unitScratchDemand.Return();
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
            var helpers = WorldHelperThreads.Start(workerCount, () =>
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
            });

            try
            {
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
            }
            finally
            {
                // Helpers blocked on a budget slot give up; one mid-unit finishes it first.
                stopWait.Cancel();
                helpers.Wait();
            }
        }

        /// <summary>What a cached fragment was tessellated from, compared by the AR9 material-only refresh.</summary>
        internal sealed record FragmentSource(
            WorldSceneObject[] Worn,
            WorldAvatarGeometry? Body,
            AvatarBakeMask HiddenBodyParts,
            Vector3 RootScale,
            int BodyFaceCount,
            int LodBand,
            int WornAnimeshKey,
            IReadOnlyList<WorldSurfaceMaterial> AvatarFaceMaterials,
            long TextureAlphaRevision);

        private static bool WornMaterialDebugActive =>
            DebugResetWornTextureTransform || DebugFlipWornTextureV || DebugDoubleSidedWornMode != 0;

        private static FragmentSource? CaptureFragmentSource(AvatarOverlayEntry entry, long textureAlphaRevision)
        {
            if (entry.IsJelly == true || WornMaterialDebugActive == true)
            {
                return null;
            }

            return new FragmentSource(
                entry.Worn is { Count: > 0 } worn ? worn.ToArray() : Array.Empty<WorldSceneObject>(),
                entry.IncludeBody ? entry.BodyGeometry : null,
                entry.HiddenBodyParts,
                entry.Root.Scale,
                entry.Avatar.FaceMaterials.Count,
                entry.LodBand,
                entry.WornAnimeshKey,
                entry.Avatar.FaceMaterials,
                textureAlphaRevision);
        }

        /// <summary>
        /// AR9: when nothing a cached fragment was tessellated from changed except materials, returns a copy of it
        /// with every group's material resolved again from the current objects (the official viewer rebuilds only the
        /// changed drawable's colours, LLVOVolume::setTEColor marking REBUILD_COLOR, llvovolume.cpp:2350-2373). The
        /// copy shares the vertex, skin, slot, index and packed arrays; groups are per prim face (merging happens in
        /// ToMesh), so a face whose material changed regroups correctly. Null when anything else changed.
        /// </summary>
        private static AvatarFragment? TryRefreshFragmentMaterials(
            AvatarFragment previous,
            FragmentSource source,
            AvatarOverlayEntry entry,
            IReadOnlyDictionary<Guid, WorldTextureAsset> textures,
            long textureAlphaRevision,
            AvatarFragmentCache cache)
        {
            if (WornMaterialDebugActive == true || source.LodBand != entry.LodBand || source.WornAnimeshKey != entry.WornAnimeshKey)
            {
                cache.RefuseRefresh(0);
                return null;
            }

            var avatar = entry.Avatar;
            var body = entry.IncludeBody ? entry.BodyGeometry : null;
            if (ReferenceEquals(source.Body, body) == false
                || source.HiddenBodyParts != entry.HiddenBodyParts
                || source.RootScale != entry.Root.Scale
                || (body is not null && source.BodyFaceCount != avatar.FaceMaterials.Count))
            {
                cache.RefuseRefresh(1);
                return null;
            }

            var worn = entry.Worn;
            var wornCount = worn?.Count ?? 0;
            if (source.Worn.Length != wornCount)
            {
                cache.RefuseRefresh(2);
                return null;
            }

            Dictionary<Guid, int>? wornIndex = wornCount > 0 ? new Dictionary<Guid, int>(wornCount) : null;
            for (var index = 0; index < wornCount; index++)
            {
                var previousObject = source.Worn[index];
                var currentObject = worn![index];
                if (previousObject.Id != currentObject.Id)
                {
                    cache.RefuseRefresh(2);
                    return null;
                }

                if (SameTessellationInputs(previousObject, currentObject) == false)
                {
                    cache.RefuseRefresh(3);
                    return null;
                }

                wornIndex![currentObject.Id] = index;
            }

            // A group keeps its material when nothing it resolves from changed: its own object record, the avatar's
            // bakes (Bakes-on-Mesh faces resolve through them) and texture alpha (auto masks, alpha modes).
            var inputsSame = source.TextureAlphaRevision == textureAlphaRevision
                && ReferenceEquals(source.AvatarFaceMaterials, avatar.FaceMaterials);
            IReadOnlyList<WorldSurfaceMaterial>? bodyMaterials = null;
            var resolved = wornCount > 0 ? new IReadOnlyList<WorldSurfaceMaterial>?[wornCount] : null;
            var groups = new AvatarFragmentGroup[previous.GroupCount];
            for (var index = 0; index < groups.Length; index++)
            {
                var group = previous.Groups[index];
                WorldSurfaceMaterial material;
                if (group.Face < 0)
                {
                    cache.RefuseRefresh(4);
                    return null;
                }

                if (group.ObjectId == avatar.Id)
                {
                    if (inputsSame == true)
                    {
                        groups[index] = group;
                        continue;
                    }

                    bodyMaterials ??= avatar.FaceMaterials.Count == 0
                        ? new[] { new WorldSurfaceMaterial { Color = avatar.Color } }
                        : avatar.FaceMaterials;
                    if (group.Face >= bodyMaterials.Count)
                    {
                        cache.RefuseRefresh(4);
                        return null;
                    }

                    material = bodyMaterials[group.Face].ResolveTextureAlpha(textures);
                }
                else if (wornIndex is not null && wornIndex.TryGetValue(group.ObjectId, out var wornPosition))
                {
                    var wornObject = worn![wornPosition];
                    if (inputsSame == true && ReferenceEquals(source.Worn[wornPosition], wornObject) == true)
                    {
                        groups[index] = group;
                        continue;
                    }

                    var faceMaterials = resolved![wornPosition] ??= ResolveFaceMaterials(wornObject, avatar);
                    if (group.Face >= faceMaterials.Count)
                    {
                        cache.RefuseRefresh(4);
                        return null;
                    }

                    material = ResolveWornFaceAlpha(faceMaterials[group.Face], textures, WorldAttachmentHierarchy.IsRiggedMesh(wornObject));
                }
                else
                {
                    cache.RefuseRefresh(4);
                    return null;
                }

                groups[index] = group with { Material = material };
            }

            return previous with
            {
                Groups = groups,
                GroupCount = groups.Length,
                Source = source with
                {
                    Worn = worn is { Count: > 0 } ? worn.ToArray() : Array.Empty<WorldSceneObject>(),
                    AvatarFaceMaterials = avatar.FaceMaterials,
                    TextureAlphaRevision = textureAlphaRevision,
                },
            };
        }

        /// <summary>
        /// True when a worn prim would tessellate to the same vertices, skins and triangles: everything but its
        /// materials (resolved per build), hover text, flags, click action, light, probe and motion fields is equal,
        /// and it has as many faces with the same planar-mapping flags (planar mapping rewrites texture coordinates).
        /// Position and rotation are not compared: the scene does not invalidate a fragment when only they change
        /// (WorldScene.AvatarOverlayGeometryChange), since a rigid prim's slot placement is only the draw fallback
        /// and each frame uses the current attachment transform.
        /// </summary>
        internal static bool SameTessellationInputs(WorldSceneObject previous, WorldSceneObject current)
        {
            if (ReferenceEquals(previous, current) == true)
            {
                return true;
            }

            var previousFaces = previous.FaceMaterials;
            var currentFaces = current.FaceMaterials;
            if (previousFaces.Count != currentFaces.Count)
            {
                return false;
            }

            for (var index = 0; index < previousFaces.Count; index++)
            {
                if (previousFaces[index].PlanarMapping != currentFaces[index].PlanarMapping)
                {
                    return false;
                }
            }

            return (previous with
            {
                Position = current.Position,
                Rotation = current.Rotation,
                FaceMaterials = currentFaces,
                Color = current.Color,
                HoverText = current.HoverText,
                HoverTextColor = current.HoverTextColor,
                Flags = current.Flags,
                ClickAction = current.ClickAction,
                Light = current.Light,
                LightImage = current.LightImage,
                ReflectionProbe = current.ReflectionProbe,
                Velocity = current.Velocity,
                Acceleration = current.Acceleration,
                AngularVelocity = current.AngularVelocity,
                MotionTimestamp = current.MotionTimestamp,
                IsMoving = current.IsMoving,
                MovingSinceRevision = current.MovingSinceRevision,
            }).Equals(current);
        }

        // AR9: chunk fragments of split avatars (parallel work units) are merged into the avatar's fragment and
        // then dropped, so their arrays are pooled for the next split rebuild (live Ahern: ~1.2 GB/min of
        // large-object-heap garbage before). Only fragments that were merged return here.
        private static readonly List<AvatarFragment> s_chunkFragmentPool = [];
        private static long s_chunkFragmentPoolBytes;
        private const long ChunkFragmentPoolByteBudget = 192L * 1024 * 1024;
        private static long s_chunkFragmentRents;
        private static long s_chunkFragmentRentHits;

        /// <summary>Diagnostics: chunk-fragment rents, those served from the pool, and the bytes pooled.</summary>
        internal static (long Rents, long Hits, long PooledBytes) ChunkFragmentPool
        {
            get
            {
                lock (s_chunkFragmentPool)
                {
                    return (s_chunkFragmentRents, s_chunkFragmentRentHits, s_chunkFragmentPoolBytes);
                }
            }
        }

        private static long ChunkFragmentBytes(AvatarFragment fragment)
        {
            return (fragment.Vertices.LongLength * Unsafe.SizeOf<WorldVertex>())
                + (fragment.Skins.LongLength * Unsafe.SizeOf<WorldVertexSkin>());
        }

        /// <summary>Takes the smallest pooled chunk fragment that holds <paramref name="estimatedVertices"/>, else the largest.</summary>
        private static AvatarFragment? RentChunkFragment(long estimatedVertices)
        {
            lock (s_chunkFragmentPool)
            {
                s_chunkFragmentRents++;
                var best = -1;
                for (var index = 0; index < s_chunkFragmentPool.Count; index++)
                {
                    var length = s_chunkFragmentPool[index].Vertices.Length;
                    if (best < 0)
                    {
                        best = index;
                        continue;
                    }

                    var bestLength = s_chunkFragmentPool[best].Vertices.Length;
                    var fits = length >= estimatedVertices;
                    var bestFits = bestLength >= estimatedVertices;
                    if ((fits && (bestFits == false || length < bestLength)) || (fits == false && bestFits == false && length > bestLength))
                    {
                        best = index;
                    }
                }

                if (best < 0)
                {
                    return null;
                }

                var fragment = s_chunkFragmentPool[best];
                s_chunkFragmentPool[best] = s_chunkFragmentPool[^1];
                s_chunkFragmentPool.RemoveAt(s_chunkFragmentPool.Count - 1);
                s_chunkFragmentPoolBytes -= ChunkFragmentBytes(fragment);
                s_chunkFragmentRentHits++;
                return fragment;
            }
        }

        private static void ReturnChunkFragment(AvatarFragment fragment)
        {
            var bytes = ChunkFragmentBytes(fragment);
            lock (s_chunkFragmentPool)
            {
                if (bytes <= 0 || s_chunkFragmentPoolBytes + bytes > ChunkFragmentPoolByteBudget || s_chunkFragmentPool.Count >= 64)
                {
                    return;
                }

                s_chunkFragmentPool.Add(fragment);
                s_chunkFragmentPoolBytes += bytes;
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
                            SizeCenter = group.SizeCenter,
                            SizeRadius = group.SizeRadius,
                            AllowAutoMask = group.AllowAutoMask,
                            AvatarVolumePicked = group.AvatarVolumePicked,
                            RenderOrder = group.RenderOrder,
                            Face = group.Face,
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
            AddBody(build, context, avatar, geometry, AvatarBakeMask.None);
        }

        private static void AddBody(
            OverlayBuild build,
            AvatarContext context,
            WorldSceneObject avatar,
            WorldAvatarGeometry geometry,
            AvatarBakeMask hiddenParts)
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
            // Parts hidden by Bakes-on-Mesh attachments are left out entirely; the remaining vertices are
            // compacted so a mesh-body avatar that keeps only its eyes does not upload the whole body.
            int[]? remap = null;
            if ((hiddenParts & WorldAvatarBakeVisibility.ClassicParts) != 0)
            {
                remap = System.Buffers.ArrayPool<int>.Shared.Rent(geometry.VertexCount);
            }

            var emitted = 0;
            for (var index = 0; index < geometry.VertexCount; index++)
            {
                if (remap is not null)
                {
                    if (WorldAvatarBakeVisibility.IsBodySlotHidden(geometry.MaterialSlots[index], hiddenParts) == true)
                    {
                        remap[index] = -1;
                        continue;
                    }

                    remap[index] = emitted;
                }

                emitted++;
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

                if (remap is not null && remap[first] < 0)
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
                        if (remap is null)
                        {
                            faceList.Add(firstVertex + vertex);
                        }
                        else if (remap[vertex] >= 0)
                        {
                            faceList.Add(firstVertex + (uint)remap[vertex]);
                        }
                    }
                }
            }

            if (remap is not null)
            {
                System.Buffers.ArrayPool<int>.Shared.Return(remap);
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
                build.AddGroup(context, faceMaterials[face].ResolveTextureAlpha(build.Scene.Textures), faceIndexes[face], boundingRadius, avatar.Id, avatarVolumePicked: true, face: face);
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
                    IsAttachment = attachment.AttachmentPoint != 0,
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

            if (build.ExcludeNeverDrawn == true)
            {
                RemoveNeverDrawnFaces(build, faceMaterials, isRiggedMesh, startVertex, startIndex, startSkin);
            }

            if (build.SimplifyCell > 0f && isAnimated == false)
            {
                // Lite mode: cluster detail that is finer than a pixel at this avatar's distance.
                SimplifyAttachment(build, startVertex, startIndex, startSkin, isRigged ? startSlot : -1);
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
            var sizeMin = new Vector3(float.MaxValue);
            var sizeMax = new Vector3(float.MinValue);
            foreach (ref var vertex in CollectionsMarshal.AsSpan(build.Vertices)[startVertex..])
            {
                var avatarLocal = isRigged || isAnimated
                    ? WorldSkinPalette.ToSecondLife(vertex.Position)
                    : Vector3.Transform(WorldSkinPalette.ToSecondLife(vertex.Position), rigidLocal);
                radiusSquared = MathF.Max(radiusSquared, avatarLocal.LengthSquared());
                sizeMin = Vector3.Min(sizeMin, avatarLocal);
                sizeMax = Vector3.Max(sizeMax, avatarLocal);
                vertex = vertex with { ObjectId = attachment.Id };
            }

            var radius = MathF.Sqrt(radiusSquared);
            // AR5: the attachment's own extent, for the small-feature and shadow sub-texel culls. The culling radius
            // above is measured from the avatar root, so it is never smaller than 1.25 m.
            var sizeCenter = (sizeMin + sizeMax) * 0.5f;
            var sizeRadius = AttachmentSizeRadius(sizeMin, sizeMax);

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
            // Rigged faces carry their attachment's official draw order so worn alpha layers (hair over
            // head, clothing over body) draw in attachment order rather than one merged batch (O2).
            var renderOrder = isRiggedMesh
                && WorldAttachmentHierarchy.TryFindAttachmentRoot(attachment, build.ObjectsByLocalId, out var attachmentRoot) == true
                ? AttachmentRenderOrder(attachmentRoot.AttachmentPoint, attachmentRoot.LocalId)
                : 0L;
            foreach (var face in faceKeys)
            {
                build.AddGroup(context, ResolveWornFaceAlpha(faceMaterials[face], build.Scene.Textures, isRiggedMesh), faceIndexes[face], boundingRadius, attachment.Id, allowAutoMask: isRiggedMesh == false, avatarVolumePicked: isRiggedMesh, renderOrder: renderOrder, sizeCenter: sizeCenter, sizeRadius: sizeRadius, face: face);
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

            return ResolveBakedFaceMaterials(faceMaterials, ownerAvatar);
        }

        /// <summary>
        /// LLViewerObject::getBakedTextureForMagicId for a worn object's faces: each IMG_USE_BAKED_* id
        /// becomes the owner's bake. An undefined bake (IMG_DEFAULT_AVATAR, IMG_DEFAULT or none) shows
        /// IMG_DEFAULT; an IMG_INVISIBLE bake is used as it is, so the face is fully transparent and is
        /// dropped like any other zero-alpha face. Animesh roots and HUD attachments keep the sentinel and
        /// must not be passed here. Returns <paramref name="faceMaterials"/> itself when nothing changed.
        /// </summary>
        public static IReadOnlyList<WorldSurfaceMaterial> ResolveBakedFaceMaterials(
            IReadOnlyList<WorldSurfaceMaterial> faceMaterials,
            WorldSceneObject? ownerAvatar)
        {
            if (ownerAvatar is null || ownerAvatar.FaceMaterials.Count == 0)
            {
                return faceMaterials;
            }

            WorldSurfaceMaterial[]? resolved = null;
            for (var index = 0; index < faceMaterials.Count; index++)
            {
                var material = faceMaterials[index];
                var changed = false;
                if (TryResolveBakedTexture(material.TextureId, ownerAvatar, out var baseColor, out var invisible) == true)
                {
                    material = invisible
                        ? material with
                        {
                            TextureId = Guid.Empty,
                            Color = material.Color with { W = 0f },
                            Glow = 0f,
                            AlphaMode = WorldAlphaMode.Blend,
                        }
                        : material with { TextureId = baseColor };
                    changed = true;
                }
                if (TryResolveBakedTexture(material.NormalTextureId, ownerAvatar, out var normal, out _) == true)
                {
                    material = material with { NormalTextureId = normal };
                    changed = true;
                }
                if (TryResolveBakedTexture(material.PbrMetallicRoughnessTextureId, ownerAvatar, out var metallicRoughness, out _) == true)
                {
                    material = material with { PbrMetallicRoughnessTextureId = metallicRoughness };
                    changed = true;
                }
                if (TryResolveBakedTexture(material.PbrEmissiveTextureId, ownerAvatar, out var emissive, out _) == true)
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
            out Guid resolved,
            out bool invisible)
        {
            invisible = false;
            if (SecondLifeAvatarTextureIds.TryGetBakedFaceIndex(textureId, out var bakedFace) == false)
            {
                resolved = textureId;
                return false;
            }

            if (bakedFace >= ownerAvatar.FaceMaterials.Count)
            {
                resolved = SecondLifeAvatarTextureIds.ImageDefault;
                return true;
            }

            var bake = ownerAvatar.FaceMaterials[bakedFace];
            // ToWorldMaterial reports IMG_INVISIBLE as an empty texture flagged as water exclusion.
            if (bake.TextureId == SecondLifeAvatarTextureIds.Invisible
                || (bake.TextureId == Guid.Empty && bake.WaterExclusion == true))
            {
                resolved = Guid.Empty;
                invisible = true;
                return true;
            }

            resolved = SecondLifeAvatarTextureIds.IsBakeDefined(bake.TextureId) == false || bake.TextureId == Guid.Empty
                ? SecondLifeAvatarTextureIds.ImageDefault
                : bake.TextureId;
            return true;
        }

        /// <summary>Half the box diagonal plus 10% and 2 cm for skin deformation; -1 (unknown) for an empty box.</summary>
        internal static float AttachmentSizeRadius(Vector3 min, Vector3 max)
        {
            if (min.X > max.X || float.IsFinite(min.X) == false || float.IsFinite(max.X) == false)
            {
                return -1f;
            }

            return (Vector3.Distance(min, max) * 0.5f * 1.1f) + 0.02f;
        }

        /// <summary>The smallest sphere holding both; a negative radius is unknown and makes the union unknown.</summary>
        internal static (Vector3 Center, float Radius) UnionSizeSpheres(Vector3 centerA, float radiusA, Vector3 centerB, float radiusB)
        {
            if (radiusA < 0f || radiusB < 0f)
            {
                return (centerA, -1f);
            }

            var offset = centerB - centerA;
            var distance = offset.Length();
            if (distance + radiusB <= radiusA)
            {
                return (centerA, radiusA);
            }

            if (distance + radiusA <= radiusB)
            {
                return (centerB, radiusB);
            }

            var radius = (distance + radiusA + radiusB) * 0.5f;
            return (centerA + (offset * ((radius - radiusA) / distance)), radius);
        }

        private static List<AvatarBatchGroup> MergeGroups(
            List<AvatarBatchGroup> groups,
            Dictionary<(WorldSurfaceMaterial Material, bool AvatarVolumePicked, int RootIndex, long RenderOrder), int> byKey,
            List<AvatarBatchGroup> merged)
        {
            byKey.Clear();
            merged.Clear();
            foreach (var group in groups)
            {
                // Each batch is drawn with one avatar root, so geometry of different avatars never merges.
                // Transparent geometry merges per material within a root; the root is already part of the
                // key, so per-object identity only multiplied batches. Volume-picked geometry (body, rigged)
                // stays apart from mesh-picked attachments so picks can skip whole batches.
                // Rigged blend groups also keep their attachment apart (O2): each attachment's alpha is
                // its own group, drawn in the official attachment order; opaque and mask geometry merge
                // across attachments as before.
                var key = (
                    group.Material,
                    group.AvatarVolumePicked,
                    group.RootIndex,
                    group.AvatarVolumePicked && group.Material.AlphaMode == WorldAlphaMode.Blend ? group.RenderOrder : 0L);
                if (byKey.TryGetValue(key, out var index) == false)
                {
                    byKey[key] = merged.Count;
                    merged.Add(group);
                    continue;
                }

                // Append into the existing destination instead of copying it into a new list for every
                // merge. Crowded regions previously allocated gigabytes per build in these copies.
                var existing = merged[index];
                existing.Indexes.Append(group.Indexes);
                var (sizeCenter, sizeRadius) = UnionSizeSpheres(existing.SizeCenter, existing.SizeRadius, group.SizeCenter, group.SizeRadius);
                merged[index] = existing with
                {
                    BoundingRadius = MathF.Max(existing.BoundingRadius, group.BoundingRadius),
                    AllowAutoMask = existing.AllowAutoMask && group.AllowAutoMask,
                    SizeCenter = sizeCenter,
                    SizeRadius = sizeRadius,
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
            // When each cached avatar was last included (Stopwatch timestamp). Excluded fragments stay
            // for RetentionSeconds within RetentionByteBudget, so an avatar that briefly leaves the
            // overlay (camera sweep, range edge, impostor flip) is replayed instead of re-tessellated.
            private readonly Dictionary<Guid, long> _lastIncluded = [];
            private List<(Guid Id, long LastIncluded, long Bytes)>? _excludedScratch;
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

            /// <summary>How long a fragment of an avatar the overlay no longer includes is kept.</summary>
            public double RetentionSeconds { get; set; } = 30.0;

            /// <summary>Byte cap for fragments of excluded avatars; the longest-excluded go first.</summary>
            public long RetentionByteBudget { get; set; } = 64L * 1024 * 1024;

            /// <summary>Fragments kept for avatars the most recent build did not include.</summary>
            public int RetainedExcludedFragments { get; private set; }

            private static long FragmentBytes(AvatarFragment fragment)
            {
                var bytes = fragment.Vertices.LongLength * Unsafe.SizeOf<WorldVertex>()
                    + fragment.Skins.LongLength * Unsafe.SizeOf<WorldVertexSkin>()
                    + fragment.Slots.LongLength * Unsafe.SizeOf<WorldSkinSlot>()
                    + fragment.PackedBytes
                    + (fragment.CompactTags?.LongLength ?? 0) * Unsafe.SizeOf<WorldVertexTag>();
                for (var groupIndex = 0; groupIndex < fragment.GroupCount; groupIndex++)
                {
                    bytes += fragment.Groups[groupIndex].Indexes.LongLength * sizeof(uint);
                }

                return bytes;
            }

            /// <summary>Diagnostics: managed bytes held by the cached avatar fragments.</summary>
            public long CachedBytes
            {
                get
                {
                    long bytes = 0;
                    foreach (var fragment in _fragments.Values)
                    {
                        // Capacity (LongLength) rather than used counts: report the memory the cache
                        // actually retains, growth slack included.
                        bytes += FragmentBytes(fragment);
                    }

                    return bytes;
                }
            }

            /// <summary>
            /// Diagnostics: bytes the cached fragments actually use, by part (vertices, skins, packed GPU
            /// copy, indices), without growth slack. Compare with <see cref="CachedBytes"/> for the slack.
            /// </summary>
            public (long Vertices, long Skins, long Packed, long Indices, long VertexCount) UsedBytes
            {
                get
                {
                    long vertices = 0, skins = 0, packed = 0, indices = 0, vertexCount = 0;
                    foreach (var fragment in _fragments.Values)
                    {
                        vertexCount += fragment.VertexCount;
                        if (fragment.IsCompact == true)
                        {
                            // Tags stand in for the vertices; the packed bytes carry the skins.
                            vertices += (long)fragment.VertexCount * Unsafe.SizeOf<WorldVertexTag>();
                        }
                        else
                        {
                            vertices += (long)fragment.VertexCount * Unsafe.SizeOf<WorldVertex>();
                            skins += (long)fragment.SkinCount * Unsafe.SizeOf<WorldVertexSkin>();
                        }

                        packed += fragment.PackedBytes;
                        for (var groupIndex = 0; groupIndex < fragment.GroupCount; groupIndex++)
                        {
                            indices += (long)fragment.Groups[groupIndex].IndexCount * sizeof(uint);
                        }
                    }

                    return (vertices, skins, packed, indices, vertexCount);
                }
            }

            /// <summary>
            /// Avatar ids the most recent build included. Read after the build task completes (one build
            /// runs at a time), so no lock is needed.
            /// </summary>
            public IReadOnlyCollection<Guid> IncludedAvatarIds => _included.Count == 0 ? Array.Empty<Guid>() : _included.ToArray();

            /// <summary>
            /// Seconds a cached fragment must stay unchanged before <see cref="Prepare"/> compacts it
            /// (<see cref="AvatarFragment.CompactInPlace"/>). A fragment still streaming attachments is rebuilt
            /// often and reuses its unpacked arrays for each rebuild; a settled one keeps only its packed bytes.
            /// Negative disables compaction.
            /// </summary>
            public double CompactAfterSeconds { get; set; } = 5.0;

            /// <summary>
            /// AR9: an avatar whose fragment is rebuilt again within this many seconds of the previous rebuild (eye
            /// blinks every 2-6 s, a script flickering a face's alpha) is "hot": its fragment stays unpacked for this
            /// long instead of <see cref="CompactAfterSeconds"/>, and its retired fragment stays parked as long, so the
            /// next rebuild overwrites those arrays instead of allocating new large-object-heap ones (live Ahern:
            /// ~6 MB per rebuild, ~1 rebuild/s). Bounded by <see cref="HotRetentionByteBudget"/>.
            /// </summary>
            public double HotRebuildSeconds { get; set; } = 20.0;

            /// <summary>Most bytes of parked (retired, reusable) fragment arrays kept beyond the minimum three builds.</summary>
            public long HotRetentionByteBudget { get; set; } = 160L * 1024 * 1024;

            // When each avatar's fragment was last stored, and the avatars rebuilt within HotRebuildSeconds of that.
            private readonly Dictionary<Guid, long> _lastStoredAt = [];
            private readonly HashSet<Guid> _hot = [];
            private long _arrayReuseHits;
            private long _arrayReuseMisses;

            /// <summary>
            /// Diagnostics: rebuilds of a cached avatar that overwrote a retired fragment's arrays (hits) and those
            /// that had to allocate new ones (misses), and the avatars currently hot.
            /// </summary>
            public (long Hits, long Misses, int Hot) ArrayReuse =>
                (Interlocked.Read(ref _arrayReuseHits), Interlocked.Read(ref _arrayReuseMisses), _hot.Count);

            private long _fragmentsCompacted;
            private long _compactedBytes;

            /// <summary>Diagnostics: fragments compacted and the bytes that released.</summary>
            public (long Fragments, long Bytes) Compacted => (Interlocked.Read(ref _fragmentsCompacted), Interlocked.Read(ref _compactedBytes));

            // When each cached fragment was stored (Stopwatch timestamp); removed once it is compacted.
            private readonly Dictionary<Guid, long> _storedAt = [];
            private List<Guid>? _compactScratch;

            /// <summary>
            /// Compacts fragments stored at least <see cref="CompactAfterSeconds"/> ago. Only with
            /// <see cref="DeferRecycling"/>: the merged-array overlay path would unpack them on every build.
            /// </summary>
            private void CompactSettledFragments()
            {
                if (DeferRecycling == false || CompactAfterSeconds < 0 || _storedAt.Count == 0)
                {
                    return;
                }

                var now = Stopwatch.GetTimestamp();
                var settleTicks = (long)(CompactAfterSeconds * Stopwatch.Frequency);
                var hotSettleTicks = Math.Max(settleTicks, (long)(HotRebuildSeconds * Stopwatch.Frequency));
                var done = _compactScratch ??= [];
                done.Clear();
                foreach (var (avatarId, storedAt) in _storedAt)
                {
                    if (now - storedAt < (_hot.Contains(avatarId) ? hotSettleTicks : settleTicks))
                    {
                        continue;
                    }

                    if (_fragments.TryGetValue(avatarId, out var fragment))
                    {
                        var released = fragment.CompactInPlace();
                        if (released == 0 && fragment.IsCompact == false)
                        {
                            // Not packed yet (no overlay uploaded it); try again next build.
                            continue;
                        }

                        if (released > 0)
                        {
                            Interlocked.Increment(ref _fragmentsCompacted);
                            Interlocked.Add(ref _compactedBytes, released);
                        }
                    }

                    done.Add(avatarId);
                }

                foreach (var avatarId in done)
                {
                    _storedAt.Remove(avatarId);
                }
            }

            internal void Prepare(long epoch, long debugRevision)
            {
                _included.Clear();
                Interlocked.Increment(ref _buildSerial);
                PruneParked();
                CompactSettledFragments();
                if (_hasEpoch == false || _epoch != epoch || _debugRevision != debugRevision)
                {
                    if (_hasEpoch == true)
                    {
                        Interlocked.Increment(ref _epoch != epoch ? ref _clearedForEpoch : ref _clearedForFilters);
                    }

                    // Cleared fragments are dropped, not parked: nothing recycles them, so overlays that still
                    // reference their arrays keep them alive.
                    _parked.Clear();
                    _fragments.Clear();
                    _storedAt.Clear();
                    _lastStoredAt.Clear();
                    _hot.Clear();
                    _lastIncluded.Clear();
                    _epoch = epoch;
                    _debugRevision = debugRevision;
                    _hasEpoch = true;
                }
            }

            // Lite mode: each avatar's last clustering tier, for the tier selection's hysteresis band.
            private readonly Dictionary<Guid, int> _simplifyTiers = [];

            internal int SimplifyTier(Guid avatarId) => _simplifyTiers.TryGetValue(avatarId, out var tier) ? tier : -1;

            internal void SetSimplifyTier(Guid avatarId, int tier) => _simplifyTiers[avatarId] = tier;

            internal AvatarFragment? TryGet(Guid avatarId, long revision)
            {
                _included.Add(avatarId);
                return _fragments.TryGetValue(avatarId, out var fragment) && fragment.Revision == revision
                    ? fragment
                    : null;
            }

            // Stale fragments waiting until no overlay that may reference their arrays is active.
            private readonly Dictionary<Guid, (AvatarFragment Fragment, long RetiredSerial, long RetiredAt)> _parked = [];
            private long _buildSerial;
            private long _activeSerial;

            /// <summary>
            /// When true, builds reference cached fragments' arrays from the output mesh
            /// (<see cref="WorldMesh.VertexParts"/>) instead of copying them, and a stale fragment's arrays are
            /// recycled only after <see cref="MarkActive"/> reports an overlay built after the fragment was
            /// retired. Without the deferral a rebuild could overwrite vertices the active overlay still reads.
            /// </summary>
            public bool DeferRecycling { get; set; }

            /// <summary>Serial of the build in progress (or the last one); stamped on its mesh.</summary>
            public long BuildSerial => Interlocked.Read(ref _buildSerial);

            /// <summary>Diagnostics: stale fragments parked until they can be recycled safely.</summary>
            public int ParkedFragments => _parked.Count;

            /// <summary>
            /// The viewport activated the overlay built at <paramref name="buildSerial"/>: fragments retired by that
            /// build or earlier are no longer referenced by any overlay that can still be read.
            /// </summary>
            public void MarkActive(long buildSerial)
            {
                long current;
                do
                {
                    current = Interlocked.Read(ref _activeSerial);
                    if (buildSerial <= current)
                    {
                        return;
                    }
                }
                while (Interlocked.CompareExchange(ref _activeSerial, buildSerial, current) != current);
            }

            /// <summary>
            /// Removes this avatar's stale cached fragment and returns arrays a rebuild with the same topology can
            /// overwrite instead of allocating fresh multi-megabyte buffers. With <see cref="DeferRecycling"/> the
            /// returned arrays are those of a fragment retired by an earlier build whose overlays are gone, and the
            /// fragment removed now is parked in its place.
            /// </summary>
            internal AvatarFragment? TakeReusable(Guid avatarId)
            {
                var stale = _fragments.Remove(avatarId, out var fragment) ? fragment : null;
                if (DeferRecycling == false)
                {
                    return stale;
                }

                AvatarFragment? reusable = null;
                if (_parked.Remove(avatarId, out var parked) && parked.RetiredSerial <= Interlocked.Read(ref _activeSerial))
                {
                    reusable = parked.Fragment;
                }

                if (stale is not null)
                {
                    Interlocked.Increment(ref reusable is { Vertices.Length: > 0 } ? ref _arrayReuseHits : ref _arrayReuseMisses);
                    _parked[avatarId] = (stale, Interlocked.Read(ref _buildSerial), Stopwatch.GetTimestamp());
                }

                return reusable;
            }

            /// <summary>Drops parked fragments no rebuild took for a few builds (the avatar stopped changing).</summary>
            private void PruneParked()
            {
                if (_parked.Count == 0)
                {
                    return;
                }

                var serial = Interlocked.Read(ref _buildSerial);
                var now = Stopwatch.GetTimestamp();
                var hotTicks = (long)(HotRebuildSeconds * Stopwatch.Frequency);
                var retainedBytes = 0L;
                List<Guid>? expired = null;
                foreach (var (avatarId, parked) in _parked)
                {
                    if (serial - parked.RetiredSerial < 3)
                    {
                        continue;
                    }

                    // Past the minimum, keep a hot avatar's reusable (unpacked) arrays for its next rebuild.
                    var fragment = parked.Fragment;
                    var bytes = (fragment.Vertices.LongLength * Unsafe.SizeOf<WorldVertex>())
                        + (fragment.Skins.LongLength * Unsafe.SizeOf<WorldVertexSkin>());
                    if (bytes > 0
                        && _hot.Contains(avatarId)
                        && now - parked.RetiredAt < hotTicks
                        && retainedBytes + bytes <= HotRetentionByteBudget)
                    {
                        retainedBytes += bytes;
                        continue;
                    }

                    (expired ??= []).Add(avatarId);
                }

                if (expired is not null)
                {
                    foreach (var avatarId in expired)
                    {
                        _parked.Remove(avatarId);
                    }
                }
            }

            /// <summary>Caches the fragment and returns the cached instance (the identity later builds reuse).</summary>
            internal AvatarFragment? Store(Guid avatarId, long revision, AvatarFragment? fragment, byte[]? previousPackedBytes = null, FragmentSource? source = null)
            {
                _included.Add(avatarId);
                if (fragment is null)
                {
                    return null;
                }

                var stored = fragment with { Revision = revision, Source = source };
                var now = Stopwatch.GetTimestamp();
                if (_lastStoredAt.ContainsKey(avatarId) == false)
                {
                    Interlocked.Increment(ref _storedFirst);
                }
                else if (previousPackedBytes is null && _parked.ContainsKey(avatarId) == false)
                {
                    // Built before, but no cached fragment was left to replace (pruned or never cached).
                    Interlocked.Increment(ref _storedAfterPrune);
                }

                MarkStored(avatarId, now);
                if (previousPackedBytes is not null)
                {
                    var adopted = stored.PackAdoptingEqualBytes(previousPackedBytes);
                    Interlocked.Increment(ref adopted ? ref _packedAdopted : ref _packedDiffered);
                    if (adopted)
                    {
                        Interlocked.Add(ref _packedAdoptedBytes, previousPackedBytes.LongLength);
                    }
                }

                _fragments[avatarId] = stored;
                _storedAt[avatarId] = now;
                Interlocked.Increment(ref _fragmentsBuilt);
                return stored;
            }

            private long _packedAdopted;
            private long _packedDiffered;
            private long _packedAdoptedBytes;
            private long _fragmentsRefreshed;
            private long _clearedForEpoch;
            private long _clearedForFilters;

            /// <summary>Diagnostics: whole-cache clears for an avatar-revision epoch change and for a debug filter or jelly-set change.</summary>
            public (long Epoch, long Filters) Clears => (Interlocked.Read(ref _clearedForEpoch), Interlocked.Read(ref _clearedForFilters));
            private long _storedFirst;
            private long _storedAfterPrune;
            private long _prunedExpired;
            private long _prunedBudget;

            /// <summary>
            /// Diagnostics: fragments stored for an avatar never stored before, stored again after its previous fragment
            /// was gone, and fragments pruned for exclusion past <see cref="RetentionSeconds"/> or over the byte budget.
            /// </summary>
            public (long First, long AfterPrune, long PrunedExpired, long PrunedBudget) StoreOrigins =>
                (Interlocked.Read(ref _storedFirst), Interlocked.Read(ref _storedAfterPrune),
                 Interlocked.Read(ref _prunedExpired), Interlocked.Read(ref _prunedBudget));
            private readonly long[] _refreshRefusals = new long[5];

            /// <summary>
            /// Diagnostics: fragments refreshed in place (materials only), and refusals by reason: settings (debug
            /// filters, LOD band, worn animesh), body, worn list, a prim's tessellation inputs, faces.
            /// </summary>
            public (long Refreshed, long Settings, long Body, long WornList, long Prim, long Faces) Refresh =>
                (Interlocked.Read(ref _fragmentsRefreshed),
                 Interlocked.Read(ref _refreshRefusals[0]),
                 Interlocked.Read(ref _refreshRefusals[1]),
                 Interlocked.Read(ref _refreshRefusals[2]),
                 Interlocked.Read(ref _refreshRefusals[3]),
                 Interlocked.Read(ref _refreshRefusals[4]));

            internal void RefuseRefresh(int reason)
            {
                Interlocked.Increment(ref _refreshRefusals[reason]);
            }

            /// <summary>The cached fragment for <paramref name="avatarId"/> regardless of revision, or null.</summary>
            internal AvatarFragment? Current(Guid avatarId)
            {
                return _fragments.TryGetValue(avatarId, out var fragment) ? fragment : null;
            }

            /// <summary>
            /// Caches a material-refreshed fragment. It shares the replaced fragment's vertex, skin, slot and index
            /// arrays, so the replaced one is dropped instead of parked: parking would let a later rebuild recycle
            /// arrays the refreshed fragment still uses.
            /// </summary>
            internal AvatarFragment StoreRefreshed(Guid avatarId, long revision, AvatarFragment fragment)
            {
                _included.Add(avatarId);
                var stored = fragment with { Revision = revision };
                var now = Stopwatch.GetTimestamp();
                MarkStored(avatarId, now);
                _fragments[avatarId] = stored;
                if (stored.IsCompact == false)
                {
                    _storedAt[avatarId] = now;
                }

                Interlocked.Increment(ref _fragmentsRefreshed);
                return stored;
            }

            private void MarkStored(Guid avatarId, long now)
            {
                if (_lastStoredAt.TryGetValue(avatarId, out var lastStoredAt)
                    && now - lastStoredAt < (long)(HotRebuildSeconds * Stopwatch.Frequency))
                {
                    _hot.Add(avatarId);
                }
                else
                {
                    _hot.Remove(avatarId);
                }

                if (_lastStoredAt.Count >= 1024 && _lastStoredAt.ContainsKey(avatarId) == false)
                {
                    _lastStoredAt.Clear();
                }

                _lastStoredAt[avatarId] = now;
            }

            /// <summary>
            /// Diagnostics: rebuilt fragments whose packed bytes equalled the replaced fragment's (adopted, no new
            /// array), those that differed, and the bytes adoption saved.
            /// </summary>
            public (long Adopted, long Differed, long Bytes) PackedAdoption =>
                (Interlocked.Read(ref _packedAdopted), Interlocked.Read(ref _packedDiffered), Interlocked.Read(ref _packedAdoptedBytes));

            /// <summary>The cached fragment's packed bytes without packing it, or null.</summary>
            internal byte[]? CurrentPackedBytes(Guid avatarId)
            {
                return _fragments.TryGetValue(avatarId, out var fragment) ? fragment.CurrentPackedBytes : null;
            }

            internal void MarkReused()
            {
                Interlocked.Increment(ref _fragmentsReused);
            }

            /// <summary>
            /// Drops fragments for avatars the build has not included for <see cref="RetentionSeconds"/>
            /// (they left, went out of range or were culled), then trims the remaining excluded fragments to
            /// <see cref="RetentionByteBudget"/>, longest-excluded first. Without the prune a busy region keeps
            /// every visitor's fragment arrays for the rest of the epoch; without the grace a camera sweep that
            /// drops a crowd for a moment re-tessellates all of it on return (live Ahern: 1.5 s and 250 MB).
            /// </summary>
            internal void PruneNotIncluded(long? nowTimestamp = null)
            {
                var now = nowTimestamp ?? Stopwatch.GetTimestamp();
                foreach (var avatarId in _included)
                {
                    _lastIncluded[avatarId] = now;
                }

                var graceTicks = (long)(Math.Max(0.0, RetentionSeconds) * Stopwatch.Frequency);
                var excluded = _excludedScratch ??= [];
                excluded.Clear();
                long excludedBytes = 0;
                foreach (var (avatarId, fragment) in _fragments)
                {
                    if (_included.Contains(avatarId))
                    {
                        continue;
                    }

                    var lastIncluded = _lastIncluded.TryGetValue(avatarId, out var seen) ? seen : long.MinValue;
                    if (lastIncluded == long.MinValue || now - lastIncluded > graceTicks)
                    {
                        excluded.Add((avatarId, long.MinValue, 0));
                        continue;
                    }

                    var bytes = FragmentBytes(fragment);
                    excludedBytes += bytes;
                    excluded.Add((avatarId, lastIncluded, bytes));
                }

                // Expired first, then the longest-excluded until the retained set fits the budget.
                excluded.Sort(static (left, right) => left.LastIncluded.CompareTo(right.LastIncluded));
                var retained = 0;
                foreach (var (avatarId, lastIncluded, bytes) in excluded)
                {
                    if (lastIncluded == long.MinValue || excludedBytes > RetentionByteBudget)
                    {
                        Interlocked.Increment(ref lastIncluded == long.MinValue ? ref _prunedExpired : ref _prunedBudget);
                        _fragments.Remove(avatarId);
                        excludedBytes -= bytes;
                        continue;
                    }

                    retained++;
                }

                excluded.Clear();
                RetainedExcludedFragments = retained;
                PruneTimestamps();
            }

            private void PruneTimestamps()
            {
                if (_lastIncluded.Count <= _fragments.Count + _included.Count)
                {
                    return;
                }

                List<Guid>? stale = null;
                foreach (var avatarId in _lastIncluded.Keys)
                {
                    if (_fragments.ContainsKey(avatarId) == false && _included.Contains(avatarId) == false)
                    {
                        (stale ??= []).Add(avatarId);
                    }
                }

                if (stale is not null)
                {
                    foreach (var avatarId in stale)
                    {
                        _lastIncluded.Remove(avatarId);
                        _simplifyTiers.Remove(avatarId);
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
                    emitter.OwnerId,
                    emitter.IsAttachment);
            }

            return emitters;
        }

        private static void AppendFragment(OverlayBuild build, AvatarContext context, AvatarFragment fragment)
        {
            // The fragment's vertices are referenced, not copied; ToMesh copies them once into the mesh.
            var vertexBase = build.AppendFragmentVertices(fragment);
            build.NoteFragmentHeight(context.RootIndex, fragment);
            AppendRange(build.Slots, fragment.Slots, fragment.SlotCount);
            for (var groupIndex = 0; groupIndex < fragment.GroupCount; groupIndex++)
            {
                // The group references the fragment's index array; ToMesh rebases it once, straight into the
                // mesh index buffer.
                var group = fragment.Groups[groupIndex];
                build.AddFragmentGroup(context, group, vertexBase);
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
                    IsAttachment = emitter.IsAttachment,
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

            /// <summary>What the fragment was tessellated from (AR9 material-only refresh), or null.</summary>
            internal FragmentSource? Source { get; init; }

            private sealed record HeightRangeBox(float Min, float Max);

            private HeightRangeBox? _heightRange;

            /// <summary>
            /// Vertical extent, above the avatar root, of every vertex the fragment's groups index (the impostor
            /// framing input ToMesh used to recompute over the whole overlay's indices every build), computed once.
            /// Each vertex is placed by its strongest slot's fallback matrix: a rigged mesh's bind space has its
            /// origin wherever its creator put it (commonly at the feet, a metre below the root), and a rigid
            /// attachment's vertices are relative to its attachment point. A `with` copy (material refresh) shares
            /// the geometry and keeps it.
            /// </summary>
            internal (float Min, float Max) HeightRange
            {
                get
                {
                    if (Volatile.Read(ref _heightRange) is { } known)
                    {
                        return (known.Min, known.Max);
                    }

                    var min = float.PositiveInfinity;
                    var max = float.NegativeInfinity;
                    var compact = CompactPacked;
                    var vertices = Vertices;
                    for (var groupIndex = 0; groupIndex < GroupCount; groupIndex++)
                    {
                        var group = Groups[groupIndex];
                        var indexes = group.Indexes;
                        for (var index = 0; index < group.IndexCount; index++)
                        {
                            var vertex = (int)indexes[index];
                            var y = PlacedHeight(compact, vertices, vertex);
                            min = MathF.Min(min, y);
                            max = MathF.Max(max, y);
                        }
                    }

                    Volatile.Write(ref _heightRange, new HeightRangeBox(min, max));
                    return (min, max);
                }
            }

            private float PlacedHeight(byte[]? compact, WorldVertex[] vertices, int vertex)
            {
                Vector3 position;
                WorldVertexSkin skin;
                if (compact is not null)
                {
                    position = WorldSkinnedVertexPacking.ReadPosition(compact, vertex);
                    skin = WorldSkinnedVertexPacking.UnpackSkin(compact, vertex);
                }
                else
                {
                    position = vertices[vertex].Position;
                    if (vertex >= SkinCount)
                    {
                        return position.Y;
                    }

                    skin = Skins[vertex];
                }

                return PlacedHeight(position, skin, Slots.AsSpan(0, SlotCount));
            }

            /// <summary>
            /// Height above the avatar root of a bind-space render position placed by the strongest of its slots'
            /// fallback matrices (avatar-local, Second Life axes); the raw height without a usable slot.
            /// </summary>
            internal static float PlacedHeight(Vector3 position, in WorldVertexSkin skin, ReadOnlySpan<WorldSkinSlot> slots)
            {
                var joint = skin.Joints.X;
                var weight = skin.Weights.X;
                if (skin.Weights.Y > weight)
                {
                    joint = skin.Joints.Y;
                    weight = skin.Weights.Y;
                }

                if (skin.Weights.Z > weight)
                {
                    joint = skin.Joints.Z;
                    weight = skin.Weights.Z;
                }

                if (skin.Weights.W > weight)
                {
                    joint = skin.Joints.W;
                }

                var slot = (int)joint;
                if ((uint)slot >= (uint)slots.Length)
                {
                    return position.Y;
                }

                // Render (x, y, z) is Second Life (x, -z, y); the placed height is the Second Life z of the row-vector
                // product with the fallback.
                var matrix = slots[slot].Fallback;
                var height = (position.X * matrix.M13) - (position.Z * matrix.M23) + (position.Y * matrix.M33) + matrix.M43;
                return float.IsFinite(height) == true ? height : position.Y;
            }

            private PackedSkinnedVertices? _packed;

            /// <summary>Packed bytes plus the arrays and count they were packed from (a `with` copy may swap them).</summary>
            private sealed record PackedSkinnedVertices(WorldVertex[] Vertices, WorldVertexSkin[] Skins, int Count, byte[] Bytes);

            /// <summary>
            /// This fragment's vertices in the skinned GPU layout (<see cref="WorldSkinnedVertexPacking"/>), packed
            /// once on first use and kept while the fragment is cached, so every later overlay that replays the
            /// fragment block-copies them instead of packing each vertex again. Null when the fragment has no
            /// vertices or not one skin per vertex. A cached fragment's geometry is never mutated in place (a rebuilt
            /// one is a new instance; <see cref="CompactInPlace"/> only changes its storage), and the stored source
            /// arrays and count guard against stale bytes on a `with` copy.
            /// Safe to call from several threads: racing packers produce identical bytes.
            /// </summary>
            internal byte[]? GetPackedSkinnedVertices()
            {
                if (CompactPacked is { } compact)
                {
                    return compact;
                }

                var packed = Volatile.Read(ref _packed);
                if (packed is not null
                    && ReferenceEquals(packed.Vertices, Vertices) == true
                    && ReferenceEquals(packed.Skins, Skins) == true
                    && packed.Count == VertexCount)
                {
                    return packed.Bytes;
                }

                var vertices = Vertices;
                var skins = Skins;
                if (VertexCount <= 0
                    || SkinCount != VertexCount
                    || vertices.Length < VertexCount
                    || skins.Length < VertexCount)
                {
                    // Compacted between the first check and reading the arrays.
                    return CompactPacked;
                }

                var bytes = GC.AllocateUninitializedArray<byte>(checked(VertexCount * WorldSkinnedVertexPacking.Stride));
                WorldSkinnedVertexPacking.Pack(vertices.AsSpan(0, VertexCount), skins.AsSpan(0, VertexCount), bytes);
                Volatile.Write(ref _packed, new PackedSkinnedVertices(vertices, skins, VertexCount, bytes));
                return bytes;
            }

            /// <summary>Diagnostics: bytes held by the packed copy, if one was made.</summary>
            internal long PackedBytes => CompactPacked?.LongLength ?? Volatile.Read(ref _packed)?.Bytes.LongLength ?? 0;

            /// <summary>The packed bytes if this fragment was packed (or compacted), without packing it.</summary>
            internal byte[]? CurrentPackedBytes => CompactPacked ?? Volatile.Read(ref _packed)?.Bytes;

            private static byte[]? s_adoptScratch;

            /// <summary>
            /// AR9: packs this freshly built fragment and, when the bytes equal <paramref name="previous"/> (the
            /// fragment it replaces: a scripted colour or alpha change rebuilds a fragment without moving a vertex),
            /// keeps <paramref name="previous"/> as its packed bytes instead of a new array. Packed arrays are never
            /// written after packing, so two fragments may share one. Packing goes through a shared scratch buffer;
            /// only a fragment whose bytes differ allocates its own array. True when the bytes were adopted.
            /// </summary>
            internal bool PackAdoptingEqualBytes(byte[] previous)
            {
                var vertices = Vertices;
                var skins = Skins;
                if (IsCompact == true
                    || VertexCount <= 0
                    || SkinCount != VertexCount
                    || vertices.Length < VertexCount
                    || skins.Length < VertexCount
                    || Volatile.Read(ref _packed) is not null)
                {
                    return false;
                }

                var length = checked(VertexCount * WorldSkinnedVertexPacking.Stride);
                if (previous.Length != length)
                {
                    return false;
                }

                var scratch = Interlocked.Exchange(ref s_adoptScratch, null);
                if (scratch is null || scratch.Length < length)
                {
                    scratch = GC.AllocateUninitializedArray<byte>(length + (length / 8));
                }

                try
                {
                    var packed = scratch.AsSpan(0, length);
                    WorldSkinnedVertexPacking.Pack(vertices.AsSpan(0, VertexCount), skins.AsSpan(0, VertexCount), packed);
                    var equal = packed.SequenceEqual(previous);
                    byte[] bytes;
                    if (equal == true)
                    {
                        bytes = previous;
                    }
                    else
                    {
                        bytes = GC.AllocateUninitializedArray<byte>(length);
                        packed.CopyTo(bytes);
                    }

                    Volatile.Write(ref _packed, new PackedSkinnedVertices(vertices, skins, VertexCount, bytes));
                    return equal;
                }
                finally
                {
                    Volatile.Write(ref s_adoptScratch, scratch);
                }
            }

            // In-place compaction keeps the instance (the remote arena keys resident avatars by it, so a new instance
            // would re-upload the avatar); explicit properties let it drop the unpacked arrays.
            private WorldVertex[] _vertices = Vertices;
            private WorldVertexSkin[] _skins = Skins;
            private byte[]? _compactPacked;
            private WorldVertexTag[]? _compactTags;

            public WorldVertex[] Vertices
            {
                get => Volatile.Read(ref _vertices);
                init => _vertices = value;
            }

            public WorldVertexSkin[] Skins
            {
                get => Volatile.Read(ref _skins);
                init => _skins = value;
            }

            /// <summary>
            /// Set once a fragment is compacted: its only vertex storage, the skinned GPU layout.
            /// <see cref="Vertices"/> and <see cref="Skins"/> are then empty; <see cref="VertexCount"/> and
            /// <see cref="SkinCount"/> still give the used counts.
            /// </summary>
            public byte[]? CompactPacked => Volatile.Read(ref _compactPacked);

            /// <summary>Per-vertex object handles and material slots of a compacted fragment.</summary>
            public WorldVertexTag[]? CompactTags => Volatile.Read(ref _compactTags);

            public bool IsCompact => CompactPacked is not null;

            /// <summary>
            /// Drops the unpacked vertex and skin arrays, keeping only the packed GPU bytes plus a 12-byte tag per
            /// vertex (72 instead of 176 bytes per vertex: 84 B vertex, 32 B skin, 60 B packed). Returns the bytes
            /// released, or 0 when the fragment is not packed yet or already compact. Overlays built afterwards read
            /// it through <see cref="WorldMeshVertexPart.Packed"/>; meshes that referenced the old arrays keep them
            /// alive until they are gone. Runs on the build thread between builds. A concurrent
            /// <see cref="GetPackedSkinnedVertices"/> sees the packed bytes before the arrays disappear.
            /// </summary>
            internal long CompactInPlace()
            {
                if (IsCompact == true)
                {
                    return 0;
                }

                var vertices = Vertices;
                var skins = Skins;
                var packed = Volatile.Read(ref _packed);
                if (packed is null
                    || ReferenceEquals(packed.Vertices, vertices) == false
                    || ReferenceEquals(packed.Skins, skins) == false
                    || packed.Count != VertexCount
                    || SkinCount != VertexCount)
                {
                    return 0;
                }

                var tags = GC.AllocateUninitializedArray<WorldVertexTag>(VertexCount);
                for (var index = 0; index < tags.Length; index++)
                {
                    tags[index] = WorldVertexTag.From(in vertices[index]);
                }

                Volatile.Write(ref _compactTags, tags);
                Volatile.Write(ref _compactPacked, packed.Bytes);
                Volatile.Write(ref _vertices, Array.Empty<WorldVertex>());
                Volatile.Write(ref _skins, Array.Empty<WorldVertexSkin>());
                Volatile.Write(ref _packed, null);
                return (vertices.LongLength * Unsafe.SizeOf<WorldVertex>())
                    + (skins.LongLength * Unsafe.SizeOf<WorldVertexSkin>())
                    - (tags.LongLength * Unsafe.SizeOf<WorldVertexTag>());
            }
        }

        public sealed record AvatarFragmentEmitter(
            Guid ObjectId,
            Vector3 LocalPosition,
            Quaternion LocalRotation,
            Vector3 LocalTargetPosition,
            WorldParticleSystem System,
            ulong RegionHandle,
            Guid OwnerId,
            bool IsAttachment);

        public readonly record struct AvatarFragmentGroup(
            WorldSurfaceMaterial Material,
            uint[] Indexes,
            float BoundingRadius,
            Guid ObjectId)
        {
            /// <summary>Used length of <see cref="Indexes"/>; the array may carry growth capacity beyond it.</summary>
            public int IndexCount { get; init; } = Indexes.Length;

            /// <summary>Avatar-local centre of <see cref="SizeRadius"/>'s sphere.</summary>
            public Vector3 SizeCenter { get; init; }

            /// <summary>See <see cref="WorldDrawBatch.SizeRadius"/>.</summary>
            public float SizeRadius { get; init; } = -1f;

            /// <summary>See <see cref="WorldDrawBatch.AllowAutoMask"/>.</summary>
            public bool AllowAutoMask { get; init; }

            /// <summary>See <see cref="WorldDrawBatch.AvatarVolumePicked"/>.</summary>
            public bool AvatarVolumePicked { get; init; }

            /// <summary>See <see cref="AttachmentRenderOrder"/>; 0 for the body and unordered groups.</summary>
            public long RenderOrder { get; init; }

            /// <summary>
            /// The face (material slot) of <see cref="ObjectId"/> this group draws, or -1 when unknown. Lets a
            /// material-only change re-resolve the group's material without re-tessellating (AR9).
            /// </summary>
            public int Face { get; init; } = -1;
        }

        /// <summary>
        /// The official rigged-alpha group order key of a worn object (LLVOAvatar::updateAttachmentVisibility
        /// assigns draw_order over mAttachmentPoints in point-id order, then each point's attachment list
        /// order; CompareRenderOrder draws the highest first). The attachment's linkset root local id stands
        /// in for its list position (later attaches rez later and get higher ids). Larger keys draw first.
        /// </summary>
        internal static long AttachmentRenderOrder(int attachmentPoint, uint rootLocalId)
        {
            return ((long)(attachmentPoint & 0xFF) << 32) | rootLocalId;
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

        /// <summary>
        /// The indices of one overlay group as ordered segments: a list this build wrote (direct geometry) or a
        /// cached fragment's index array, each with the output position of its vertex 0. Merging concatenates
        /// segments and <see cref="CopyTo"/> writes them once into the mesh index buffer. Replaying cached
        /// avatars used to copy every fragment index into a pooled <c>List&lt;uint&gt;</c> per rebuild; those
        /// lists ratcheted up to the largest group each had held (17k lists, 416 MB in a London City crowd).
        /// </summary>
        private sealed class GroupIndexes
        {
            private readonly record struct Segment(uint[]? Array, List<uint>? List, int Count, uint Base);

            private readonly List<Segment> _segments = [];

            /// <summary>The rented list this group was created with (returned to the build's pool on reset).</summary>
            public List<uint>? Owned { get; private set; }

            public int Count { get; private set; }

            public void InitList(List<uint> list, uint vertexBase)
            {
                Owned = list;
                _segments.Add(new Segment(null, list, list.Count, vertexBase));
                Count = list.Count;
            }

            public void InitFragment(uint[] indexes, int count, uint vertexBase)
            {
                _segments.Add(new Segment(indexes, null, count, vertexBase));
                Count = count;
            }

            public void Append(GroupIndexes other)
            {
                _segments.AddRange(other._segments);
                Count += other.Count;
            }

            /// <summary>Writes every index plus its segment base plus <paramref name="bias"/> (modular).</summary>
            public void CopyTo(Span<uint> destination, uint bias = 0)
            {
                var offset = 0;
                foreach (var segment in _segments)
                {
                    var source = segment.Array is { } array
                        ? array.AsSpan(0, segment.Count)
                        : CollectionsMarshal.AsSpan(segment.List).Slice(0, segment.Count);
                    OffsetIndices(source, destination.Slice(offset, segment.Count), unchecked(segment.Base + bias));
                    offset += segment.Count;
                }
            }

            public void Clear()
            {
                _segments.Clear();
                Owned = null;
                Count = 0;
            }
        }

        private sealed record AvatarBatchGroup(
            WorldSurfaceMaterial Material,
            GroupIndexes Indexes,
            Vector3 Center,
            float BoundingRadius,
            Guid ObjectId,
            int RootIndex,
            int SlotBase)
        {
            /// <summary>See <see cref="WorldDrawBatch.AllowAutoMask"/>.</summary>
            public bool AllowAutoMask { get; init; }

            /// <summary>Avatar-local centre of <see cref="SizeRadius"/>'s sphere.</summary>
            public Vector3 SizeCenter { get; init; }

            /// <summary>See <see cref="WorldDrawBatch.SizeRadius"/>.</summary>
            public float SizeRadius { get; init; } = -1f;

            /// <summary>See <see cref="WorldDrawBatch.AvatarVolumePicked"/>.</summary>
            public bool AvatarVolumePicked { get; init; }

            /// <summary>See <see cref="AttachmentRenderOrder"/>.</summary>
            public long RenderOrder { get; init; }

            /// <summary>See <see cref="AvatarFragmentGroup.Face"/>.</summary>
            public int Face { get; init; } = -1;
        }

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

            /// <summary>See <see cref="ExcludeNeverDrawnRemoteFaces"/>; cleared by <see cref="Reset"/>.</summary>
            public bool ExcludeNeverDrawn { get; set; }

            /// <summary>Lite mode clustering cell in metres for the avatar being built, 0 for none; cleared by <see cref="Reset"/>.</summary>
            public float SimplifyCell { get; set; }

            /// <summary>
            /// The output's vertices in order: cached fragment arrays referenced in place, and ranges of the
            /// <see cref="Vertices"/>/<see cref="Skins"/> lists that hold geometry written directly into this build
            /// (loading clouds, region-space attachments). <see cref="ToMesh"/> copies each part once into the mesh
            /// arrays. Appending fragments into the lists first cost a second full copy of the crowd per rebuild and
            /// kept a crowd-sized pair of lists (198 + 76 MB in London City) alive in the build pool.
            /// </summary>
            private readonly List<OverlayVertexPart> _parts = [];
            private int _partVertices;
            private int _partSkins;
            private int _sealedListVertices;
            private int _sealedListSkins;

            /// <summary>Output vertex position the next written or appended vertex will take.</summary>
            public int VirtualVertexCount => _partVertices + (Vertices.Count - _sealedListVertices);

            /// <summary>
            /// One output run: a cached fragment's arrays, a compacted fragment's packed bytes
            /// (<see cref="CompactFragment"/>), or (all null) a range of this build's lists.
            /// </summary>
            private readonly record struct OverlayVertexPart(
                WorldVertex[]? FragmentVertices,
                WorldVertexSkin[]? FragmentSkins,
                int VertexStart,
                int VertexCount,
                int SkinStart,
                int SkinCount,
                AvatarFragment? CompactFragment = null);

            private readonly List<List<uint>> _indexListPool = [];
            private readonly List<GroupIndexes> _groupIndexPool = [];
            private readonly List<Dictionary<int, List<uint>>> _faceMapPool = [];
            private readonly List<Dictionary<int, int>> _intMapPool = [];
            private readonly List<List<int>> _faceKeyListPool = [];
            private readonly Dictionary<(WorldSurfaceMaterial Material, bool AvatarVolumePicked, int RootIndex, long RenderOrder), int> _mergeLookup = [];
            private readonly List<AvatarBatchGroup> _mergedGroups = [];

            // Per root: the height range of its appended fragments (cached on each fragment), and roots that also
            // have list-built groups, whose batches ToMesh still scans for the avatar bounds.
            private readonly Dictionary<int, (float Min, float Max)> _fragmentHeights = [];
            private readonly HashSet<int> _listGroupRoots = [];

            public void NoteFragmentHeight(int rootIndex, AvatarFragment fragment)
            {
                if (rootIndex <= 0 || fragment.GroupCount == 0)
                {
                    return;
                }

                var range = fragment.HeightRange;
                if (_fragmentHeights.TryGetValue(rootIndex, out var known))
                {
                    range = (MathF.Min(range.Min, known.Min), MathF.Max(range.Max, known.Max));
                }

                _fragmentHeights[rootIndex] = range;
            }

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
                ExcludeNeverDrawn = false;
                SimplifyCell = 0f;
                Vertices.Clear();
                Indices.Clear();
                Skins.Clear();
                Slots.Clear();
                Roots.Clear();
                Roots.Add(Guid.Empty);
                RootFallbacks.Clear();
                RootFallbacks.Add(WorldAvatarRoot.Identity);
                ReturnGroupIndexes();
                Emitters.Clear();
                EmitterRoots.Clear();
                HasAnimatedObjects = false;
                NearestAnimatedDistance = float.PositiveInfinity;
                ClearParts();
            }

            /// <summary>
            /// Returns every group's index storage. Each group owns exactly one <see cref="GroupIndexes"/> (merging
            /// only copies segment references into the surviving group), so nothing is returned twice.
            /// </summary>
            private void ReturnGroupIndexes()
            {
                foreach (var group in Groups)
                {
                    var indexes = group.Indexes;
                    if (indexes.Owned is { } list)
                    {
                        list.Clear();
                        _indexListPool.Add(list);
                    }

                    indexes.Clear();
                    _groupIndexPool.Add(indexes);
                }

                Groups.Clear();
                _mergedGroups.Clear();
            }

            private GroupIndexes RentGroupIndexes()
            {
                var pool = _groupIndexPool;
                if (pool.Count == 0)
                {
                    return new GroupIndexes();
                }

                var indexes = pool[^1];
                pool.RemoveAt(pool.Count - 1);
                return indexes;
            }

            private void ClearParts()
            {
                _fragmentHeights.Clear();
                _listGroupRoots.Clear();
                _parts.Clear();
                _partVertices = 0;
                _partSkins = 0;
                _sealedListVertices = 0;
                _sealedListSkins = 0;
            }

            /// <summary>Closes the list range written since the last fragment as an output part.</summary>
            private void SealListPart()
            {
                var vertexCount = Vertices.Count - _sealedListVertices;
                var skinCount = Skins.Count - _sealedListSkins;
                if (vertexCount == 0 && skinCount == 0)
                {
                    return;
                }

                _parts.Add(new OverlayVertexPart(null, null, _sealedListVertices, vertexCount, _sealedListSkins, skinCount));
                _partVertices += vertexCount;
                _partSkins += skinCount;
                _sealedListVertices = Vertices.Count;
                _sealedListSkins = Skins.Count;
            }

            /// <summary>
            /// Adds a cached fragment's vertices and skins as an output part (referenced, copied by
            /// <see cref="ToMesh"/>) and returns the output position of its first vertex.
            /// </summary>
            public uint AppendFragmentVertices(AvatarFragment fragment)
            {
                SealListPart();
                var vertexBase = checked((uint)_partVertices);
                if (fragment.IsCompact == true)
                {
                    _parts.Add(new OverlayVertexPart(null, null, 0, fragment.VertexCount, 0, fragment.SkinCount, fragment));
                    _partVertices += fragment.VertexCount;
                    _partSkins += fragment.SkinCount;
                }
                else if (fragment.VertexCount > 0 || fragment.SkinCount > 0)
                {
                    _parts.Add(new OverlayVertexPart(fragment.Vertices, fragment.Skins, 0, fragment.VertexCount, 0, fragment.SkinCount));
                    _partVertices += fragment.VertexCount;
                    _partSkins += fragment.SkinCount;
                }

                return vertexBase;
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

            /// <summary>Adds a group whose indices address the <see cref="Vertices"/> list (direct geometry).</summary>
            public void AddGroup(AvatarContext context, WorldSurfaceMaterial material, List<uint> indexes, float boundingRadius, Guid objectId, bool allowAutoMask = false, bool avatarVolumePicked = false, long renderOrder = 0, Vector3 sizeCenter = default, float sizeRadius = -1f, int face = -1)
            {
                // List positions of the open range map to output positions by one offset: the vertices of
                // fragments appended before it. It is applied when ToMesh writes the indices.
                var groupIndexes = RentGroupIndexes();
                groupIndexes.InitList(indexes, checked((uint)(_partVertices - _sealedListVertices)));
                _listGroupRoots.Add(context.RootIndex);
                AddGroupCore(context, material, groupIndexes, boundingRadius, objectId, allowAutoMask, avatarVolumePicked, renderOrder, sizeCenter, sizeRadius, face);
            }

            /// <summary>Adds a cached fragment's group, referencing its index array; <paramref name="vertexBase"/> is the fragment's output position.</summary>
            public void AddFragmentGroup(AvatarContext context, AvatarFragmentGroup group, uint vertexBase)
            {
                var groupIndexes = RentGroupIndexes();
                groupIndexes.InitFragment(group.Indexes, group.IndexCount, vertexBase);
                AddGroupCore(context, group.Material, groupIndexes, group.BoundingRadius, group.ObjectId, group.AllowAutoMask, group.AvatarVolumePicked, group.RenderOrder, group.SizeCenter, group.SizeRadius, group.Face);
            }

            private void AddGroupCore(AvatarContext context, WorldSurfaceMaterial material, GroupIndexes indexes, float boundingRadius, Guid objectId, bool allowAutoMask, bool avatarVolumePicked, long renderOrder, Vector3 sizeCenter, float sizeRadius, int face)
            {
                Groups.Add(new AvatarBatchGroup(
                    material,
                    indexes,
                    SecondLifeCoordinates.ToRenderPosition(context.Root.Position),
                    boundingRadius,
                    objectId,
                    context.RootIndex,
                    context.SlotBase)
                {
                    AllowAutoMask = allowAutoMask,
                    AvatarVolumePicked = avatarVolumePicked,
                    RenderOrder = renderOrder,
                    Face = face,
                    SizeCenter = sizeCenter,
                    SizeRadius = sizeRadius,
                });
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
                // Fragments are captured from work-unit scratch builds, which only hold list geometry.
                Debug.Assert(_parts.Count == 0, "CaptureFragment on a build with appended fragments.");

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
                    group.Indexes.CopyTo(indexes.AsSpan(0, indexCount), unchecked(0u - (uint)vertexStart));

                    groups[groupIndex] = new AvatarFragmentGroup(
                        group.Material,
                        indexes,
                        group.BoundingRadius,
                        group.ObjectId)
                    {
                        IndexCount = indexCount,
                        AllowAutoMask = group.AllowAutoMask,
                        AvatarVolumePicked = group.AvatarVolumePicked,
                        RenderOrder = group.RenderOrder,
                        Face = group.Face,
                        SizeCenter = group.SizeCenter,
                        SizeRadius = group.SizeRadius,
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
                ReturnGroupIndexes();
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
                ClearParts();
            }

            public long HeldBytes =>
                ((long)Vertices.Capacity * Unsafe.SizeOf<WorldVertex>()) + ((long)Skins.Capacity * Unsafe.SizeOf<WorldVertexSkin>()) + ((long)Indices.Capacity * sizeof(uint));

            /// <summary>
            /// Drops list storage above <paramref name="maximumVertices"/> (call after <see cref="Release"/>), so a
            /// scratch that once held a huge avatar does not pin that capacity in the pool forever.
            /// </summary>
            public void TrimTo(int maximumVertices)
            {
                if (Vertices.Capacity > maximumVertices)
                {
                    Vertices.Capacity = 0;
                }

                if (Skins.Capacity > maximumVertices)
                {
                    Skins.Capacity = 0;
                }

                if (Indices.Capacity > maximumVertices * 4)
                {
                    Indices.Capacity = 0;
                }

                long pooledIndices = 0;
                for (var index = _indexListPool.Count - 1; index >= 0; index--)
                {
                    pooledIndices += _indexListPool[index].Capacity;
                    if (pooledIndices > (long)maximumVertices * 4)
                    {
                        _indexListPool.RemoveAt(index);
                    }
                }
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

            /// <summary>Rigged blend groups folded into the previous batch by the last <see cref="ToMesh"/> calls.</summary>
            public int MergedRiggedBlendBatches { get; private set; }

            /// <summary>
            /// AR2: one avatar's rigged alpha groups draw in build order with depth writes (O2), split per attachment
            /// because each attachment has its own render order. When two such groups follow each other in that order
            /// with the same material, skin root, palette base and flags, their indices are already adjacent in the
            /// index buffer, so one draw of both is exactly the two draws back to back (an avatar's mesh-body sections
            /// share one or two materials; one avatar went from 91 visible blend draws to 42). Unrigged blend batches
            /// are depth-sorted one by one and are never merged.
            /// </summary>
            private static bool CanExtendRiggedBlendBatch(WorldDrawBatch previous, AvatarBatchGroup group, int skinBase, int start)
            {
                return group.AvatarVolumePicked == true
                    && previous.AvatarVolumePicked == true
                    && group.Material.AlphaMode == WorldAlphaMode.Blend
                    && previous.StartIndex + previous.IndexCount == start
                    && previous.SkinRoot == group.RootIndex
                    && previous.SkinBase == skinBase
                    && previous.AllowAutoMask == group.AllowAutoMask
                    && previous.Material.Equals(group.Material) == true;
            }

            /// <summary>
            /// The previous batch grown by an adjacent group: a sphere around both for the frustum test, and the larger
            /// feature size for the small-feature culls (the merged draw is culled only when both parts would be).
            /// </summary>
            private static WorldDrawBatch ExtendBatch(WorldDrawBatch previous, AvatarBatchGroup group)
            {
                var center = previous.SortCenter;
                var radius = previous.BoundingRadius;
                var distance = Vector3.Distance(center, group.Center);
                if (distance + group.BoundingRadius > radius)
                {
                    if (distance + radius <= group.BoundingRadius)
                    {
                        center = group.Center;
                        radius = group.BoundingRadius;
                    }
                    else
                    {
                        var merged = (distance + radius + group.BoundingRadius) * 0.5f;
                        center += (group.Center - center) * ((merged - radius) / distance);
                        radius = merged;
                    }
                }

                return previous with
                {
                    IndexCount = previous.IndexCount + group.Indexes.Count,
                    SortCenter = center,
                    BoundingRadius = radius,
                    SizeRadius = previous.SizeRadius < 0f || group.SizeRadius < 0f ? -1f : MathF.Max(previous.SizeRadius, group.SizeRadius),
                };
            }

            public WorldMesh ToMesh(Vector3 cameraPosition, WorldAvatarOverlayBuffers? reuseBuffers = null, bool referenceFragments = false)
            {
                MergedRiggedBlendBatches = 0;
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
                // Fully transparent blend groups (alpha 0, glow 0) are never drawn (only the Highlight Transparent
                // overlay shows them), so they go after every drawn group: mesh bodies interleave hundreds of hidden
                // sections with their visible ones, which kept same-material neighbours apart (AR2).
                var ordered = MergeGroups(Groups, _mergeLookup, _mergedGroups)
                    .OrderBy(group => group.Material.AlphaMode != WorldAlphaMode.Blend
                        ? 0
                        : s_mergeAdjacentRiggedBlend == true && group.Material.IsNeverDrawn == true ? 2 : 1)
                    .ThenByDescending(group => group.Material.AlphaMode == WorldAlphaMode.Blend ? Vector3.DistanceSquared(group.Center, cameraRenderPosition) : 0)
                    // The viewport draws one avatar's rigged blend batches in build order (O2), so emit
                    // them in descending attachment draw order (CompareRenderOrder).
                    .ThenByDescending(group => group.AvatarVolumePicked && group.Material.AlphaMode == WorldAlphaMode.Blend ? group.RenderOrder : 0L)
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
                    group.Indexes.CopyTo(meshIndices.AsSpan(indexOffset, group.Indexes.Count));
                    indexOffset += group.Indexes.Count;
                    if (s_mergeAdjacentRiggedBlend == true
                        && batches.Count > 0
                        && CanExtendRiggedBlendBatch(batches[^1], group, Roots.Count + group.SlotBase, start) == true)
                    {
                        batches[^1] = ExtendBatch(batches[^1], group);
                        MergedRiggedBlendBatches++;
                        continue;
                    }

                    batches.Add(new WorldDrawBatch(start, group.Indexes.Count, group.Material, group.Center, false, Array.Empty<Guid>())
                    {
                        BoundingRadius = group.BoundingRadius,
                        SizeRadius = group.SizeRadius,
                        SkinRoot = group.RootIndex,
                        SkinBase = Roots.Count + group.SlotBase,
                        AllowAutoMask = group.AllowAutoMask,
                        AvatarVolumePicked = group.AvatarVolumePicked,
                    });
                }

                SealListPart();
                WorldVertex[] vertices;
                WorldVertexSkin[]? skins;
                var parts = referenceFragments ? CreateVertexParts() : null;
                if (parts is not null)
                {
                    vertices = Array.Empty<WorldVertex>();
                    skins = null;
                }
                else
                {
                    vertices = AssembleParts(
                        _partVertices,
                        ref reuseVertices,
                        CollectionsMarshal.AsSpan(Vertices),
                        static part => part.FragmentVertices,
                        static part => (part.VertexStart, part.VertexCount),
                        static (fragment, destination) =>
                        {
                            var packed = fragment.CompactPacked!;
                            var tags = fragment.CompactTags!;
                            for (var index = 0; index < destination.Length; index++)
                            {
                                destination[index] = WorldSkinnedVertexPacking.UnpackVertex(packed, index, in tags[index]);
                            }
                        });
                    skins = AssembleParts(
                        _partSkins,
                        ref reuseSkinning,
                        CollectionsMarshal.AsSpan(Skins),
                        static part => part.FragmentSkins,
                        static part => (part.SkinStart, part.SkinCount),
                        static (fragment, destination) =>
                        {
                            var packed = fragment.CompactPacked!;
                            for (var index = 0; index < destination.Length; index++)
                            {
                                destination[index] = WorldSkinnedVertexPacking.UnpackSkin(packed, index);
                            }
                        });
                }

                return new WorldMesh(vertices, meshIndices, batches, Scene.Textures, Scene.Generation)
                {
                    TextureAlphaRevision = Scene.TextureAlphaRevision,
                    HasAnimatedObjects = HasAnimatedObjects,
                    NearestAnimatedDistance = NearestAnimatedDistance,
                    // Copy: the build lists/dictionaries are reused by the next build on this thread.
                    ParticleEmitters = Emitters.Count == 0 ? Array.Empty<WorldParticleEmitter>() : Emitters.ToArray(),
                    Skinning = skins,
                    VertexParts = parts,
                    // Bind-pose local extents so impostor cards frame the whole body (head to feet,
                    // including worn attachments) instead of a fixed 3 m window.
                    AvatarBounds = parts is null
                        ? ComputeAvatarBounds(vertices, skins, meshIndices, batches, _fragmentHeights, _listGroupRoots, Slots, Roots.Count)
                        : ComputeAvatarBounds(parts, meshIndices, batches, _fragmentHeights, _listGroupRoots, Slots, Roots.Count),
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

            /// <summary>
            /// The output parts as a <see cref="WorldMeshVertexParts"/> referencing the fragments' arrays; list
            /// ranges are copied (the lists belong to this pooled build). Null when the overlay is empty or a part's
            /// skins do not pair one to one with its vertices (the merged arrays are built instead).
            /// </summary>
            private WorldMeshVertexParts? CreateVertexParts()
            {
                if (_partVertices == 0 || _partSkins != _partVertices)
                {
                    return null;
                }

                var parts = new WorldMeshVertexPart[_parts.Count];
                var count = 0;
                var start = 0;
                foreach (var part in _parts)
                {
                    if (part.VertexCount == 0 && part.SkinCount == 0)
                    {
                        continue;
                    }

                    if (part.SkinCount != part.VertexCount)
                    {
                        return null;
                    }

                    if (part.CompactFragment is { } compact)
                    {
                        parts[count++] = WorldMeshVertexPart.FromPacked(start, part.VertexCount, compact.CompactPacked!, compact.CompactTags!, 0);
                        start += part.VertexCount;
                        continue;
                    }

                    WorldVertex[] vertices;
                    WorldVertexSkin[] skins;
                    int sourceStart;
                    if (part.FragmentVertices is { } fragmentVertices && part.FragmentSkins is { } fragmentSkins)
                    {
                        vertices = fragmentVertices;
                        skins = fragmentSkins;
                        sourceStart = 0;
                    }
                    else
                    {
                        vertices = CollectionsMarshal.AsSpan(Vertices).Slice(part.VertexStart, part.VertexCount).ToArray();
                        skins = CollectionsMarshal.AsSpan(Skins).Slice(part.SkinStart, part.SkinCount).ToArray();
                        sourceStart = 0;
                    }

                    parts[count++] = new WorldMeshVertexPart(start, part.VertexCount, vertices, skins, sourceStart);
                    start += part.VertexCount;
                }

                if (count != parts.Length)
                {
                    Array.Resize(ref parts, count);
                }

                return new WorldMeshVertexParts(parts);
            }

            /// <summary>Concatenates the output parts (fragment arrays or list ranges) into one array.</summary>
            private T[] AssembleParts<T>(
                int total,
                ref T[]? reusable,
                ReadOnlySpan<T> list,
                Func<OverlayVertexPart, T[]?> fragmentArray,
                Func<OverlayVertexPart, (int Start, int Count)> range,
                CompactUnpack<T> unpackCompact)
            {
                var array = reusable;
                reusable = null;
                if (total == 0)
                {
                    return Array.Empty<T>();
                }

                if (array is null || array.Length != total)
                {
                    array = GC.AllocateUninitializedArray<T>(total);
                }

                var offset = 0;
                foreach (var part in _parts)
                {
                    var (start, count) = range(part);
                    if (count == 0)
                    {
                        continue;
                    }

                    if (part.CompactFragment is { } compact)
                    {
                        unpackCompact(compact, array.AsSpan(offset, count));
                        offset += count;
                        continue;
                    }

                    var source = fragmentArray(part) is { } fragment
                        ? fragment.AsSpan(start, count)
                        : list.Slice(start, count);
                    source.CopyTo(array.AsSpan(offset, count));
                    offset += count;
                }

                Debug.Assert(offset == total, "Overlay parts do not add up to the output size.");
                return array;
            }

            private delegate void CompactUnpack<T>(AvatarFragment fragment, Span<T> destination);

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
            /// Vertical extent above its root of every avatar root's vertices, each placed by its strongest slot's
            /// fallback matrix (<see cref="AvatarFragment.PlacedHeight(Vector3, in WorldVertexSkin, ReadOnlySpan{WorldSkinSlot})"/>).
            /// One pass over the merged indices; root 0 (geometry already in region space) is skipped.
            /// </summary>
            private static Dictionary<int, WorldAvatarLocalBounds>? ComputeAvatarBounds(
                WorldMeshVertexParts parts,
                uint[] indices,
                IReadOnlyList<WorldDrawBatch> batches,
                IReadOnlyDictionary<int, (float Min, float Max)> known,
                HashSet<int> listRoots,
                List<WorldSkinSlot> slots,
                int firstSlot)
            {
                // A batch's indices stay inside one avatar's slice, so the part hint almost always hits.
                var hint = -1;
                return ComputeAvatarBounds(indices, batches, known, listRoots, (index, batch) =>
                {
                    ref readonly var part = ref parts.Locate((int)index, ref hint, out var sourceIndex);
                    return AvatarFragment.PlacedHeight(part.ReadPosition(sourceIndex), part.ReadSkin(sourceIndex), BatchSlots(slots, firstSlot, batch));
                });
            }

            /// <summary>The layout slots a batch's joints index from zero; empty when it has none.</summary>
            private static ReadOnlySpan<WorldSkinSlot> BatchSlots(List<WorldSkinSlot> slots, int firstSlot, WorldDrawBatch batch)
            {
                var start = batch.SkinBase - firstSlot;
                return start >= 0 && start < slots.Count ? CollectionsMarshal.AsSpan(slots)[start..] : default;
            }

            private static Dictionary<int, WorldAvatarLocalBounds>? ComputeAvatarBounds(
                WorldVertex[] vertices,
                WorldVertexSkin[]? skins,
                uint[] indices,
                IReadOnlyList<WorldDrawBatch> batches,
                IReadOnlyDictionary<int, (float Min, float Max)> known,
                HashSet<int> listRoots,
                List<WorldSkinSlot> slots,
                int firstSlot)
            {
                return ComputeAvatarBounds(indices, batches, known, listRoots, (index, batch) =>
                    skins is not null && index < skins.Length
                        ? AvatarFragment.PlacedHeight(vertices[index].Position, skins[index], BatchSlots(slots, firstSlot, batch))
                        : vertices[index].Position.Y);
            }

            private static Dictionary<int, WorldAvatarLocalBounds>? ComputeAvatarBounds(
                uint[] indices,
                IReadOnlyList<WorldDrawBatch> batches,
                IReadOnlyDictionary<int, (float Min, float Max)> known,
                HashSet<int> listRoots,
                Func<uint, WorldDrawBatch, float> height)
            {
                // Roots made only of cached fragments use the fragments' stored ranges (the same indices, built once);
                // every index of the overlay was walked per build before (AR9: ~60-90 ms of a ~100 ms build).
                Dictionary<int, (float Min, float Max)>? ranges = known.Count == 0 ? null : new Dictionary<int, (float Min, float Max)>(known);
                foreach (var batch in batches)
                {
                    if (batch.SkinRoot <= 0 || batch.IndexCount <= 0)
                    {
                        continue;
                    }

                    if (known.ContainsKey(batch.SkinRoot) == true && listRoots.Contains(batch.SkinRoot) == false)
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
                        var y = height(indices[index], batch);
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
