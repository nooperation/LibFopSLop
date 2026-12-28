using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Ordering of the transparent (alpha) pass, ported from LLDrawPoolAlpha / LLSpatialPartition:
    /// <list type="bullet">
    /// <item>the avatar pool's hair/skirt joint passes run before every alpha pool;</item>
    /// <item>rigged alpha is a pre-pass of each alpha pool with depth writes, in a stable avatar /
    /// build order instead of a depth sort that ties every layer of one avatar (O2);</item>
    /// <item>everything else is one far-to-near list in which particle runs (O7/P7) and per-face
    /// sorted static blend runs (O8) are ordinary entries;</item>
    /// <item>the water surface opens the post-water list (POOL_WATER precedes POOL_ALPHA_POST_WATER);</item>
    /// <item>groups that straddle the water plane draw in both water pools with a plane clip (O9).</item>
    /// </list>
    /// </summary>
    public sealed partial class WorldViewport
    {
        private const byte TransparentPhaseAvatarJoint = 0;
        // POOL_WATER sits between the pre- and post-water alpha pools: the surface draws before every
        // post-water entry, whatever its depth key.
        private const byte TransparentPhaseWater = 1;
        private const byte TransparentPhaseRigged = 2;
        private const byte TransparentPhaseSorted = 3;
        // A/B only: particles after all world transparency (the old order).
        private const byte TransparentPhaseParticlesLast = 4;
        private const int TransparentKindParticle = 4;

        /// <summary>LLDrawPoolAlpha MINIMUM_ALPHA (lldrawpoolalpha.cpp:64).</summary>
        internal const float BlendMinimumAlpha = 0.004f;
        // MINIMUM_IMPOSTOR_ALPHA (lldrawpoolalpha.cpp:66): the blend discard while baking impostor cards.
        internal const float ImpostorMinimumAlpha = 0.1f;

        /// <summary>Depth-of-field depth pass cutoff: "more than 90% transparent" faces stay out (lldrawpoolalpha.cpp:209-226 uses 0.33).</summary>
        internal const float DepthOfFieldAlphaCutoff = 0.33f;

        private static readonly Comparison<TransparentEntry> s_compareTransparentEntries = CompareTransparentEntries;

        // Set once the main view's pre/post water lists are final; the glow suppression and the
        // depth-of-field depth pass redraw them after the overlays.
        private bool _mainTransparentListsValid;
        private Vector3 _mainSortEye;
        private Vector3 _mainSortForward = -Vector3.UnitZ;
        // This frame's captured particle batches (depth-sorted runs), uploaded before the scene pass.
        private IReadOnlyList<WorldParticleBatch> _frameParticleBatches = Array.Empty<WorldParticleBatch>();
        private int[] _particleBatchFirstVertex = [];
        private int[] _particleBatchInstanceOffset = [];
        private Vector3 _frameParticleNormal = Vector3.UnitY;
        private bool _particleLegacyBound;
        private bool? _particleInstancingState;
        // DrawBatch writes depth for blended faces while this is set (rigged pre-pass, pre-water pool).
        private bool _blendDepthWrite;
        // The blend discard threshold DrawBatch uploads (MINIMUM_ALPHA, or the DoF depth cutoff).
        private float _blendMinimumAlpha = BlendMinimumAlpha;
        private int _drawTransparentStraddlingEntries;

        private bool _transparentFaceSortEnabled = true;
        private bool _particleInterleaveEnabled = true;
        private bool _glowSuppressionEnabled = true;
        private float _transparentResortDistance = 0.1f;
        private float _transparentResortCosine = MathF.Cos(1f * MathF.PI / 180f);

        // Glowing rigged blend entries of the avatar being drawn, waiting for its last rigged face (AR10).
        private readonly List<TransparentEntry> _riggedGlowEntries = new(16);

        /// <summary>LIBFOPSLOP_RIGGED_GLOW=immediate redraws each rigged face's glow right after the face (A/B).</summary>
        private static readonly bool s_deferRiggedGlow = Environment.GetEnvironmentVariable("LIBFOPSLOP_RIGGED_GLOW") != "immediate";

        private readonly List<StaticBlendCandidate> _staticBlendCandidates = new(256);
        private readonly List<StaticBlendCandidate> _staticBlendSortedCandidates = new(256);
        private readonly List<StaticBlendRun> _staticBlendRuns = new(64);
        private readonly List<WorldSurfaceMaterial> _staticBlendKeyMaterials = new(64);
        private readonly WorldTransparentRunBuilder _staticBlendRunBuilder = new() { MaximumDepthSpan = 16f };
        private StaticBlendFace[] _staticBlendFaces = [];
        private float[] _staticBlendFaceKeys = [];
        private int[] _staticBlendFaceOrder = [];
        private int[] _staticBlendFaceRun = [];
        private int[] _staticBlendRunCursor = [];
        private uint[] _staticBlendIndices = [];
        private Vector3 _staticBlendSortEye;
        private Vector3 _staticBlendSortForward;
        private bool _staticBlendSortValid;
        private uint _sortedBlendVertexArray;
        private uint _sortedBlendIndexBuffer;
        private long _sortedBlendIndexCapacityBytes;
        private bool _sortedBlendVertexArrayStale = true;
        private long _staticBlendResorts;
        private int _staticBlendFaceCount;
        private int _staticBlendIndexCount;
        private double _staticBlendSortMilliseconds;
        private double _staticBlendUploadMilliseconds;
        private double _staticBlendResortTotalMilliseconds;
        private int _staticBlendPulledForward;
        private int _staticBlendCappedJoins;
        private int _staticBlendMaterialKeys;

        private int _particleRunEntries;
        private int _glowSuppressionDraws;
        private int _glowSuppressionScreenSkips;

        // In-pass glow (renderer-todo E7, lldrawpoolalpha.cpp:249-254): opaque glow is written into the scene alpha
        // before the transparent lists, blended faces suppress it with separate alpha blend factors and glowing ones
        // add their own glow right after their draw, so the glow mask only adds particle glow. Frames that draw the
        // water-exclusion alpha mask write the opaque glow after the refraction copy instead (AR6,
        // transparentOrder sceneGlowAfterWaterMask:false restores the separate pass). LIBFOPSLOP_SCENE_GLOW=0 or
        // transparentOrder sceneGlow:false.
        private bool _sceneGlowEnabled = Environment.GetEnvironmentVariable("LIBFOPSLOP_SCENE_GLOW") != "0";
        private bool _sceneGlowAfterWaterMask = true;
        private bool _sceneGlowPlanned;
        private bool _sceneGlowThisFrame;
        // Main-view frames that planned in-pass glow, and those of them that fell back to the separate glow pass
        // because the water-exclusion mask borrowed the scene alpha (E8).
        private long _sceneGlowPlannedFrames;
        private long _sceneGlowWaterFallbackFrames;
        private bool _sceneGlowBlendActive;
        private bool _sceneAlphaHoldsGlow;
        private int _sceneGlowOpaqueDraws;
        private int _sceneGlowBlendDraws;
        // Diagnostics A/B (transparentOrder glowScreenCull:false): suppress against every glowing pixel again.
        private bool _glowSuppressionScreenCull = true;

        // Screen coverage of this frame's glowing batches on a 32 x 32 grid (one row of bits per uint). A blended
        // face only changes glow where glow exists, so suppression redraws skip faces whose projected box misses
        // every covered cell (exact: the glow outside those cells is zero). Null coverage means "everything".
        private const int GlowCoverageGrid = 32;
        private readonly uint[] _glowCoverageRows = new uint[GlowCoverageGrid];
        private bool _glowCoverageValid;
        private Matrix4x4 _glowCoverageViewProjection;

        private int _glowCoverageFullMarks;
        private int _glowCoverageMarks;

        private void BeginGlowCoverage()
        {
            Array.Clear(_glowCoverageRows);
            _glowCoverageFullMarks = 0;
            _glowCoverageMarks = 0;
            _glowCoverageValid = _glowSuppressionScreenCull && _renderedViewProjection is not null;
            _glowCoverageViewProjection = _renderedViewProjection ?? Matrix4x4.Identity;
        }

        private void MarkGlowCoverage(Vector3 center, float radius)
        {
            if (_glowCoverageValid == false)
            {
                return;
            }

            var extent = new Vector3(radius);
            if (ProjectBoxToGrid(_glowCoverageViewProjection, center - extent, center + extent, GlowCoverageGrid, out var x0, out var y0, out var x1, out var y1) == false)
            {
                return;
            }

            _glowCoverageMarks++;
            if (x0 == 0 && y0 == 0 && x1 == GlowCoverageGrid - 1 && y1 == GlowCoverageGrid - 1)
            {
                _glowCoverageFullMarks++;
            }

            var mask = GridRowMask(x0, x1);
            for (var row = y0; row <= y1; row++)
            {
                _glowCoverageRows[row] |= mask;
            }
        }

        private bool BoxOverlapsGlowCoverage(Vector3 min, Vector3 max)
        {
            if (_glowCoverageValid == false)
            {
                return true;
            }

            if (ProjectBoxToGrid(_glowCoverageViewProjection, min, max, GlowCoverageGrid, out var x0, out var y0, out var x1, out var y1) == false)
            {
                return false;
            }

            var mask = GridRowMask(x0, x1);
            for (var row = y0; row <= y1; row++)
            {
                if ((_glowCoverageRows[row] & mask) != 0)
                {
                    return true;
                }
            }

            return false;
        }

        internal static uint GridRowMask(int x0, int x1)
        {
            var upper = x1 >= 31 ? uint.MaxValue : (1u << (x1 + 1)) - 1u;
            var lower = x0 <= 0 ? 0u : (1u << x0) - 1u;
            return upper & ~lower;
        }

        /// <summary>
        /// Conservative screen cells covered by a world-space box: the corners in front of the near plane plus the
        /// near-plane crossings of the box's edges, projected through the view projection (row-vector convention).
        /// A box entirely behind the near plane or off screen returns false.
        /// </summary>
        internal static bool ProjectBoxToGrid(Matrix4x4 viewProjection, Vector3 min, Vector3 max, int grid, out int x0, out int y0, out int x1, out int y1)
        {
            const float Near = 0.05f;
            Span<Vector4> clip = stackalloc Vector4[8];
            var front = 0;
            for (var corner = 0; corner < 8; corner++)
            {
                clip[corner] = Vector4.Transform(
                    new Vector4(
                        (corner & 1) != 0 ? max.X : min.X,
                        (corner & 2) != 0 ? max.Y : min.Y,
                        (corner & 4) != 0 ? max.Z : min.Z,
                        1f),
                    viewProjection);
                if (float.IsFinite(clip[corner].W) == false)
                {
                    x0 = y0 = 0;
                    x1 = y1 = grid - 1;
                    return true;
                }

                if (clip[corner].W > Near)
                {
                    front++;
                }
            }

            x0 = y0 = x1 = y1 = 0;
            if (front == 0)
            {
                return false;
            }

            var minX = float.PositiveInfinity;
            var minY = float.PositiveInfinity;
            var maxX = float.NegativeInfinity;
            var maxY = float.NegativeInfinity;
            for (var corner = 0; corner < 8; corner++)
            {
                var a = clip[corner];
                if (a.W > Near)
                {
                    Include(a.X / a.W, a.Y / a.W);
                }

                // The three edges leaving this corner towards higher bit indices (each edge visited once).
                for (var bit = 1; bit < 8; bit <<= 1)
                {
                    if ((corner & bit) != 0)
                    {
                        continue;
                    }

                    var b = clip[corner | bit];
                    if ((a.W > Near) == (b.W > Near))
                    {
                        continue;
                    }

                    var t = (Near - a.W) / (b.W - a.W);
                    var crossing = Vector4.Lerp(a, b, t);
                    Include(crossing.X / Near, crossing.Y / Near);
                }
            }

            if (maxX < -1f || minX > 1f || maxY < -1f || minY > 1f)
            {
                return false;
            }

            x0 = Math.Clamp((int)((minX * 0.5f + 0.5f) * grid), 0, grid - 1);
            x1 = Math.Clamp((int)((maxX * 0.5f + 0.5f) * grid), 0, grid - 1);
            y0 = Math.Clamp((int)((minY * 0.5f + 0.5f) * grid), 0, grid - 1);
            y1 = Math.Clamp((int)((maxY * 0.5f + 0.5f) * grid), 0, grid - 1);
            return true;

            void Include(float x, float y)
            {
                minX = MathF.Min(minX, x);
                maxX = MathF.Max(maxX, x);
                minY = MathF.Min(minY, y);
                maxY = MathF.Max(maxY, y);
            }
        }
        private int _depthOfFieldAlphaDraws;

        /// <summary>One transparent submission: a batch (or a run of one), or a particle batch.</summary>
        private struct TransparentEntry
        {
            public WorldDrawBatch? Batch;
            public uint VertexArray;
            public SkinPaletteBinding? Skin;
            /// <summary>View depth along the unit camera axis (larger is farther).</summary>
            public float Depth;
            public int Kind;
            public byte Phase;
            /// <summary>Stable tie-break inside a phase: batch list index, run index or particle batch index.</summary>
            public int Order;
            /// <summary>Index range override (-1: the batch's own range).</summary>
            public int IndexStart;
            public int IndexCount;
            /// <summary>Static runs: which array layers the draw reads (<see cref="WorldBlendLayerKeys"/>), or -1.</summary>
            public int LayerKey;
            /// <summary>Index into the frame's particle batches, or -1.</summary>
            public int ParticleBatch;
            public Vector3 Center;
            /// <summary>View depth of the entry's nearest point (glow suppression gate).</summary>
            public float NearDepth;
            public float MinY;
            public float MaxY;
            /// <summary>Set on entries that straddle the water plane and therefore draw in both pools.</summary>
            public bool WaterClip;
            /// <summary>World-space box around the entry's geometry (glow-suppression screen test), when known.</summary>
            public bool HasBounds;
            public Vector3 BoundsMin;
            public Vector3 BoundsMax;

            public static TransparentEntry ForBatch(
                WorldDrawBatch batch,
                uint vertexArray,
                SkinPaletteBinding? skin,
                int kind,
                int batchIndex,
                Vector3 center,
                float radius,
                float depth)
            {
                var material = batch.Material;
                var rigged = skin is not null && batch.SkinRoot >= 0 && batch.AvatarVolumePicked;
                return new TransparentEntry
                {
                    Batch = batch,
                    VertexArray = vertexArray,
                    Skin = skin,
                    Depth = depth,
                    Kind = kind,
                    Phase = material.AvatarTransparent
                        ? TransparentPhaseAvatarJoint
                        : material.IsWater ? TransparentPhaseWater
                        : rigged ? TransparentPhaseRigged : TransparentPhaseSorted,
                    Order = batchIndex,
                    IndexStart = -1,
                    IndexCount = -1,
                    LayerKey = -1,
                    ParticleBatch = -1,
                    Center = center,
                    NearDepth = depth - radius,
                    MinY = center.Y - radius,
                    MaxY = center.Y + radius,
                    HasBounds = true,
                    BoundsMin = center - new Vector3(radius),
                    BoundsMax = center + new Vector3(radius),
                };
            }
        }

        /// <summary>
        /// Avatar joint passes, then rigged alpha (by avatar depth, then build order: the official
        /// CompareRenderOrder keeps one avatar's rigged groups together and never depth-sorts them),
        /// then the far-to-near list. Ties keep a stable kind/order key so equal depths never flicker.
        /// </summary>
        /// <summary>
        /// The avatar object's pixel area (LLViewerObject::setPixelAreaAndAngle) for the default agent
        /// scale (0.45 x 0.6 x 1.9 m): (ppm * max) * (ppm * mid) with ppm = pixel/meter ratio / range and
        /// range = distance - min / 2, capped at the screen when the camera is inside it.
        /// </summary>
        internal static float AvatarPixelArea(float distance, float pixelMeterRatio)
        {
            const float MaxScale = 1.9f;
            const float MidScale = 0.6f;
            const float MinScale = 0.45f;
            var range = distance - (MinScale * 0.5f);
            if (range < 0.001f)
            {
                return float.MaxValue;
            }

            var pixelsPerMeter = pixelMeterRatio / range;
            return pixelsPerMeter * MaxScale * (pixelsPerMeter * MidScale);
        }

        private static int CompareTransparentEntries(TransparentEntry left, TransparentEntry right)
        {
            var order = left.Phase.CompareTo(right.Phase);
            if (order != 0)
            {
                return order;
            }

            order = right.Depth.CompareTo(left.Depth);
            if (order != 0)
            {
                return order;
            }

            order = left.Kind.CompareTo(right.Kind);
            return order != 0 ? order : left.Order.CompareTo(right.Order);
        }

        /// <summary>
        /// Splits the frame's transparent entries into the pre- and post-water pools by their vertical
        /// bounds. Without a plane (or outside the main view) everything is post-water. Returns the
        /// number of straddling entries (drawn in both pools).
        /// </summary>
        private static int SplitTransparentByWater(
            List<TransparentEntry> entries,
            List<TransparentEntry> pre,
            List<TransparentEntry> post,
            float? waterPlane,
            float eyeHeight)
        {
            if (waterPlane is not { } plane)
            {
                post.AddRange(entries);
                return 0;
            }

            var straddling = 0;
            foreach (var entry in entries)
            {
                if (entry.Phase == TransparentPhaseAvatarJoint)
                {
                    // LLDrawPoolAvatar renders before both alpha pools.
                    pre.Add(entry);
                    continue;
                }

                if (entry.Batch?.Material.IsWater == true)
                {
                    post.Add(entry);
                    continue;
                }

                switch (WorldTransparentSort.ClassifyWaterPool(entry.MinY, entry.MaxY, plane, eyeHeight))
                {
                    case WorldWaterPool.Both:
                        var clipped = entry;
                        clipped.WaterClip = true;
                        pre.Add(clipped);
                        post.Add(clipped);
                        straddling++;
                        break;
                    case WorldWaterPool.PreWater:
                        // The far side of the plane is drawn before the water so the refraction
                        // copy contains it.
                        pre.Add(entry);
                        break;
                    default:
                        post.Add(entry);
                        break;
                }
            }

            return straddling;
        }

        /// <summary>A visible static blend batch whose faces go through the per-face sorter.</summary>
        private readonly record struct StaticBlendCandidate(GpuStaticCell Cell, int BatchIndex, WorldDrawBatch Batch);

        private struct StaticBlendFace
        {
            public int Candidate;
            public int Face;
            public int Key;
            public float Depth;
            public WorldScreenBounds Bounds;
        }

        private struct StaticBlendRun
        {
            public WorldDrawBatch Batch;
            public int IndexStart;
            public int IndexCount;
            public int LayerKey;
            public float Depth;
            public float NearDepth;
            public float MinY;
            public float MaxY;
            public Vector3 Center;
            public Vector3 BoundsMin;
            public Vector3 BoundsMax;
        }

        /// <summary>
        /// Per-cell table of the blended faces inside each merged blend batch: the contiguous triangle
        /// ranges of one prim face (one pick tag), with their bounds and local indices. Built on the
        /// static build worker from the packed cell, so the render thread only sorts.
        /// </summary>
        private sealed class StaticBlendFaceTable
        {
            public required int[] BatchFirstFace { get; init; }
            public required int[] BatchFaceEnd { get; init; }
            public required int[] FaceIndexStart { get; init; }
            public required int[] FaceIndexCount { get; init; }
            public required Vector3[] FaceCenter { get; init; }
            public required Vector3[] FaceHalfExtent { get; init; }
            /// <summary>
            /// The cell's own batched indices, which the face ranges point into. Pooled with the cell: read only while
            /// the cell is drawn, like <see cref="WorldStaticCellLayout.LocalIndices"/> itself.
            /// </summary>
            public required uint[] Indices { get; init; }

            public int FaceCount => FaceIndexStart.Length;

            public bool HasFaces(int batchIndex)
            {
                return (uint)batchIndex < (uint)BatchFirstFace.Length && BatchFirstFace[batchIndex] >= 0;
            }
        }

        /// <summary>True for blended static batches whose faces can be re-sorted inside the arena VAO.</summary>
        internal static bool IsFaceSortableBlendBatch(WorldDrawBatch batch)
        {
            var material = batch.Material;
            return material.AlphaMode == WorldAlphaMode.Blend
                && material.IsWater == false
                && material.WaterExclusion == false
                && material.AvatarTransparent == false
                && batch.IsTerrain == false
                && batch.ModelObjectId == Guid.Empty
                && batch.SkinRoot < 0
                && batch.IndexCount >= 3;
        }

        private static StaticBlendFaceTable? BuildStaticBlendFaceTable(
            WorldStaticCellLayout layout,
            WorldDrawBatch[] batches,
            byte[] vertexData,
            int vertexDataLength,
            uint[] indices)
        {
            var any = false;
            foreach (var batch in batches)
            {
                if (IsFaceSortableBlendBatch(batch))
                {
                    any = true;
                    break;
                }
            }

            if (any == false || vertexDataLength < VertexStride)
            {
                return null;
            }

            var vertexCount = vertexDataLength / VertexStride;
            var tags = layout.PickTags is { } pickTags && pickTags.Length >= vertexCount ? pickTags : null;
            var vertices = vertexData.AsSpan(0, vertexDataLength);
            var first = new int[batches.Length];
            var end = new int[batches.Length];
            Array.Fill(first, -1);
            var faceStarts = new List<int>();
            var faceCounts = new List<int>();
            var centers = new List<Vector3>();
            var halves = new List<Vector3>();
            for (var batchIndex = 0; batchIndex < batches.Length; batchIndex++)
            {
                var batch = batches[batchIndex];
                if (IsFaceSortableBlendBatch(batch) == false
                    || batch.StartIndex < 0
                    || batch.StartIndex + batch.IndexCount > indices.Length)
                {
                    continue;
                }

                first[batchIndex] = faceStarts.Count;
                var start = batch.StartIndex;
                var stop = start + batch.IndexCount - (batch.IndexCount % 3);
                var currentTag = uint.MaxValue;
                var open = false;
                var minimum = Vector3.Zero;
                var maximum = Vector3.Zero;
                for (var index = start; index < stop; index += 3)
                {
                    var a = indices[index];
                    var b = indices[index + 1];
                    var c = indices[index + 2];
                    if (a >= vertexCount || b >= vertexCount || c >= vertexCount)
                    {
                        // A face is one range of indices, so a triangle that is left out ends it
                        if (open)
                        {
                            CloseFace(index, minimum, maximum);
                            open = false;
                        }

                        continue;
                    }

                    var tag = tags is null ? 0u : tags[a];
                    if (open == false || tag != currentTag)
                    {
                        if (open)
                        {
                            CloseFace(index, minimum, maximum);
                        }

                        open = true;
                        currentTag = tag;
                        faceStarts.Add(index);
                        minimum = new Vector3(float.PositiveInfinity);
                        maximum = new Vector3(float.NegativeInfinity);
                    }

                    var pa = ReadPackedPosition(vertices, a);
                    var pb = ReadPackedPosition(vertices, b);
                    var pc = ReadPackedPosition(vertices, c);
                    minimum = Vector3.Min(minimum, Vector3.Min(pa, Vector3.Min(pb, pc)));
                    maximum = Vector3.Max(maximum, Vector3.Max(pa, Vector3.Max(pb, pc)));
                }

                if (open)
                {
                    CloseFace(stop, minimum, maximum);
                }

                end[batchIndex] = faceStarts.Count;
                if (end[batchIndex] == first[batchIndex])
                {
                    first[batchIndex] = -1;
                }
            }

            if (faceStarts.Count == 0)
            {
                return null;
            }

            return new StaticBlendFaceTable
            {
                BatchFirstFace = first,
                BatchFaceEnd = end,
                FaceIndexStart = faceStarts.ToArray(),
                FaceIndexCount = faceCounts.ToArray(),
                FaceCenter = centers.ToArray(),
                FaceHalfExtent = halves.ToArray(),
                Indices = indices,
            };

            void CloseFace(int faceEnd, Vector3 min, Vector3 max)
            {
                faceCounts.Add(faceEnd - faceStarts[^1]);
                centers.Add((min + max) * 0.5f);
                halves.Add((max - min) * 0.5f);
            }
        }

        private static Vector3 ReadPackedPosition(ReadOnlySpan<byte> vertices, uint vertex)
        {
            return MemoryMarshal.Read<Vector3>(vertices.Slice(checked((int)vertex * VertexStride), 12));
        }

        /// <summary>
        /// Sorts the visible static blend faces far to near (official face distance), merges them into
        /// draw runs that only split where a different material in between overlaps on screen, writes
        /// the run indices into the sorted index buffer and appends one transparent entry per run.
        /// Re-sorts only when the visible set changed or the camera moved past the thresholds
        /// (the official re-sorts a group when its view angle changed, ALPHA_DIRTY).
        /// </summary>
        private void AppendStaticBlendRuns(OpenGlApi api, List<TransparentEntry> transparent, Vector3 eye, Vector3 forward)
        {
            if (_staticBlendCandidates.Count == 0)
            {
                _staticBlendRuns.Clear();
                _staticBlendSortedCandidates.Clear();
                _staticBlendFaceCount = 0;
                _staticBlendIndexCount = 0;
                return;
            }

            if (EnsureSortedBlendVertexArray(api) == false)
            {
                // No arena VAO: draw the candidates as whole batches.
                foreach (var candidate in _staticBlendCandidates)
                {
                    var batch = candidate.Batch;
                    transparent.Add(TransparentEntry.ForBatch(
                        batch,
                        candidate.Cell.VertexArray,
                        null,
                        0,
                        candidate.BatchIndex,
                        batch.SortCenter,
                        batch.BoundingRadius,
                        Vector3.Dot(batch.SortCenter - eye, forward)));
                }

                return;
            }

            if (StaticBlendSortIsCurrent(eye, forward) == false)
            {
                var sortStart = Stopwatch.GetTimestamp();
                RebuildStaticBlendRuns(eye, forward);
                var uploadStart = Stopwatch.GetTimestamp();
                UploadStaticBlendIndices(api);
                _staticBlendSortMilliseconds = Stopwatch.GetElapsedTime(sortStart, uploadStart).TotalMilliseconds;
                _staticBlendUploadMilliseconds = Stopwatch.GetElapsedTime(uploadStart).TotalMilliseconds;
                _staticBlendSortedCandidates.Clear();
                _staticBlendSortedCandidates.AddRange(_staticBlendCandidates);
                _staticBlendSortEye = eye;
                _staticBlendSortForward = forward;
                _staticBlendSortValid = true;
                _staticBlendResorts++;
                _staticBlendResortTotalMilliseconds += _staticBlendSortMilliseconds + _staticBlendUploadMilliseconds;
            }

            for (var index = 0; index < _staticBlendRuns.Count; index++)
            {
                var run = _staticBlendRuns[index];
                transparent.Add(new TransparentEntry
                {
                    Batch = run.Batch,
                    VertexArray = _sortedBlendVertexArray,
                    Depth = run.Depth,
                    Kind = 0,
                    Phase = TransparentPhaseSorted,
                    Order = index,
                    IndexStart = run.IndexStart,
                    IndexCount = run.IndexCount,
                    LayerKey = run.LayerKey,
                    ParticleBatch = -1,
                    Center = run.Center,
                    NearDepth = run.NearDepth,
                    MinY = run.MinY,
                    MaxY = run.MaxY,
                    HasBounds = run.IndexCount > 0,
                    BoundsMin = run.BoundsMin,
                    BoundsMax = run.BoundsMax,
                });
            }
        }

        private bool StaticBlendSortIsCurrent(Vector3 eye, Vector3 forward)
        {
            if (_staticBlendSortValid == false
                || _sortedBlendVertexArrayStale == true
                || _staticBlendSortTolerance != StaticBlendTolerance
                || StaticBlendLayersAreCurrent() == false
                || _staticBlendSortedCandidates.Count != _staticBlendCandidates.Count
                || Vector3.DistanceSquared(eye, _staticBlendSortEye) > _transparentResortDistance * _transparentResortDistance
                || Vector3.Dot(forward, _staticBlendSortForward) < _transparentResortCosine)
            {
                return false;
            }

            var current = CollectionsMarshal.AsSpan(_staticBlendCandidates);
            var sorted = CollectionsMarshal.AsSpan(_staticBlendSortedCandidates);
            for (var index = 0; index < current.Length; index++)
            {
                if (ReferenceEquals(current[index].Cell, sorted[index].Cell) == false
                    || current[index].BatchIndex != sorted[index].BatchIndex
                    || ReferenceEquals(current[index].Batch, sorted[index].Batch) == false)
                {
                    return false;
                }
            }

            return true;
        }

        private void RebuildStaticBlendRuns(Vector3 eye, Vector3 forward)
        {
            WorldTransparentSort.CreateBasis(forward, out var right, out var up);
            var candidates = CollectionsMarshal.AsSpan(_staticBlendCandidates);
            var faceTotal = 0;
            foreach (ref readonly var candidate in candidates)
            {
                var table = candidate.Cell.BlendFaces!;
                faceTotal += table.BatchFaceEnd[candidate.BatchIndex] - table.BatchFirstFace[candidate.BatchIndex];
            }

            EnsureCapacity(ref _staticBlendFaces, faceTotal);
            EnsureCapacity(ref _staticBlendFaceKeys, faceTotal);
            EnsureCapacity(ref _staticBlendFaceOrder, faceTotal);
            EnsureCapacity(ref _staticBlendFaceRun, faceTotal);
            _staticBlendKeyMaterials.Clear();
            _staticBlendKeySlots.Clear();
            Array.Clear(_staticBlendKeyFaces);
            Array.Clear(_staticBlendKeyIndices);
            var faces = _staticBlendFaces;
            var count = 0;
            var indexTotal = 0;
            for (var candidateIndex = 0; candidateIndex < candidates.Length; candidateIndex++)
            {
                ref readonly var candidate = ref candidates[candidateIndex];
                var table = candidate.Cell.BlendFaces!;
                var key = FindStaticBlendKey(candidate.Batch.Material, candidate.Batch.BlendSlot);
                for (var face = table.BatchFirstFace[candidate.BatchIndex]; face < table.BatchFaceEnd[candidate.BatchIndex]; face++)
                {
                    var center = table.FaceCenter[face];
                    var half = table.FaceHalfExtent[face];
                    var depth = WorldTransparentSort.FaceSortDepth(center, half, eye, forward);
                    faces[count] = new StaticBlendFace
                    {
                        Candidate = candidateIndex,
                        Face = face,
                        Key = key,
                        Depth = depth,
                        Bounds = WorldTransparentSort.ProjectSphere(center, half.Length(), eye, right, up, forward),
                    };
                    _staticBlendFaceKeys[count] = -depth;
                    _staticBlendFaceOrder[count] = count;
                    indexTotal += table.FaceIndexCount[face];
                    count++;
                    EnsureCapacity(ref _staticBlendKeyFaces, key + 1);
                    EnsureCapacity(ref _staticBlendKeyIndices, key + 1);
                    _staticBlendKeyFaces[key]++;
                    _staticBlendKeyIndices[key] += table.FaceIndexCount[face];
                }
            }

            _staticBlendMaterialKeys = _staticBlendKeyMaterials.Count;
            _staticBlendFaceCount = count;
            _staticBlendIndexCount = indexTotal;
            Array.Sort(_staticBlendFaceKeys, _staticBlendFaceOrder, 0, count);

            AssignStaticBlendLayers();
            var builder = _staticBlendRunBuilder;
            builder.Reset();
            _staticBlendSortTolerance = StaticBlendTolerance;
            for (var sorted = 0; sorted < count; sorted++)
            {
                ref readonly var face = ref faces[_staticBlendFaceOrder[sorted]];
                builder.OverlapTolerance = _staticBlendSortTolerance * MathF.Max(0f, face.Depth);
                _staticBlendFaceRun[sorted] = builder.Add(_staticBlendRunKeys[face.Key], face.Bounds, face.Depth);
            }

            _staticBlendPulledForward = builder.PulledForward;
            _staticBlendCappedJoins = builder.CappedJoins;
            var runCount = builder.RunCount;
            EnsureCapacity(ref _staticBlendRunCursor, runCount);
            EnsureCapacity(ref _staticBlendIndices, indexTotal);
            _staticBlendRuns.Clear();
            for (var run = 0; run < runCount; run++)
            {
                _staticBlendRuns.Add(new StaticBlendRun
                {
                    Depth = builder.GetRun(run).FirstDepth,
                    NearDepth = float.PositiveInfinity,
                    MinY = float.PositiveInfinity,
                    MaxY = float.NegativeInfinity,
                    BoundsMin = new Vector3(float.PositiveInfinity),
                    BoundsMax = new Vector3(float.NegativeInfinity),
                });
                _staticBlendRunCursor[run] = 0;
            }

            // Index counts per run, then prefix offsets.
            for (var sorted = 0; sorted < count; sorted++)
            {
                ref readonly var face = ref faces[_staticBlendFaceOrder[sorted]];
                var table = candidates[face.Candidate].Cell.BlendFaces!;
                _staticBlendRunCursor[_staticBlendFaceRun[sorted]] += table.FaceIndexCount[face.Face];
            }

            var offset = 0;
            for (var run = 0; run < runCount; run++)
            {
                var length = _staticBlendRunCursor[run];
                var entry = _staticBlendRuns[run];
                entry.IndexStart = offset;
                entry.IndexCount = length;
                _staticBlendRuns[run] = entry;
                _staticBlendRunCursor[run] = offset;
                offset += length;
            }

            var runsSpan = CollectionsMarshal.AsSpan(_staticBlendRuns);
            for (var sorted = 0; sorted < count; sorted++)
            {
                ref readonly var face = ref faces[_staticBlendFaceOrder[sorted]];
                ref readonly var candidate = ref candidates[face.Candidate];
                var table = candidate.Cell.BlendFaces!;
                var runIndex = _staticBlendFaceRun[sorted];
                ref var run = ref runsSpan[runIndex];
                var center = table.FaceCenter[face.Face];
                var half = table.FaceHalfExtent[face.Face];
                if (run.Batch is null)
                {
                    run.Batch = candidate.Batch;
                    run.Center = center;
                    // Run keys below the number of layer keys are layer keys (AssignStaticBlendLayers)
                    var runKey = _staticBlendRunKeys[face.Key];
                    run.LayerKey = runKey < _staticBlendLayers.Count ? runKey : -1;
                }

                run.MinY = MathF.Min(run.MinY, center.Y - half.Y);
                run.MaxY = MathF.Max(run.MaxY, center.Y + half.Y);
                run.BoundsMin = Vector3.Min(run.BoundsMin, center - half);
                run.BoundsMax = Vector3.Max(run.BoundsMax, center + half);
                run.NearDepth = MathF.Min(run.NearDepth, Vector3.Dot(center - eye, forward) - half.Length());
                var vertexBase = (uint)candidate.Cell.ArenaVertexStart;
                var source = table.Indices.AsSpan(table.FaceIndexStart[face.Face], table.FaceIndexCount[face.Face]);
                var destination = _staticBlendIndices.AsSpan(_staticBlendRunCursor[runIndex], source.Length);
                for (var index = 0; index < source.Length; index++)
                {
                    destination[index] = source[index] + vertexBase;
                }

                _staticBlendRunCursor[runIndex] += source.Length;
            }
        }

        private int[] _staticBlendKeyFaces = [];
        private int[] _staticBlendKeyIndices = [];

        /// <summary>
        /// Diagnostics: the materials of the sorted static blend faces in view, with why each is blended and not
        /// alpha-tested (face alpha below 1, glow, a material that asks for blending, or a texture whose alpha
        /// is not a 1-bit mask), largest first. Read on the UI thread, which also sorts.
        /// </summary>
        private object[] StaticBlendKeyCensus()
        {
            var keys = _staticBlendKeyMaterials;
            var rows = new List<(int Indices, object Row)>(keys.Count);
            for (var index = 0; index < keys.Count && index < _staticBlendKeyFaces.Length; index++)
            {
                var material = keys[index];
                WorldTextureAsset? texture = null;
                if (Scene is { } scene && scene.TryGetTexture(material.TextureId, out var resident) == true)
                {
                    texture = resident;
                }

                var reason = material.Color.W < 1f ? "faceAlpha"
                    : material.Glow > 0f ? "glow"
                    : material.AutoDetectAlpha == false ? "materialBlend"
                    : material.PbrMaterialId != Guid.Empty || material.LegacyMaterialId != Guid.Empty ? "materialGate"
                    : texture is null ? "textureMissing"
                    : texture.IsAlphaMask ? "maskButBlended"
                    : "textureSoftAlpha";
                rows.Add((_staticBlendKeyIndices[index], new
                {
                    faces = _staticBlendKeyFaces[index],
                    triangles = _staticBlendKeyIndices[index] / 3,
                    reason,
                    faceAlpha = MathF.Round(material.Color.W, 3),
                    glow = material.Glow,
                    autoDetect = material.AutoDetectAlpha,
                    textureAlpha = texture is null ? "missing" : texture.HasAlpha == false ? "opaque" : texture.IsAlphaMask ? "mask" : "soft",
                    nearlyMask = texture?.IsNearlyAlphaMask,
                    textureSize = texture is null ? null : $"{texture.Width}x{texture.Height}",
                    // Share of the texels that are neither clear nor solid: what a 0.5 cutoff would get wrong.
                    softShare = texture is { HasAlpha: true, Rgba.Length: > 0 }
                        ? MathF.Round(WorldPixelAlpha.SoftAlphaShare(texture.Rgba, out var meanAlpha), 3)
                        : (float?)null,
                    meanAlpha = texture is { HasAlpha: true, Rgba.Length: > 0 }
                        ? MathF.Round(WorldPixelAlpha.SoftAlphaShare(texture.Rgba, out meanAlpha) >= 0f ? meanAlpha : 0f, 3)
                        : (float?)null,
                    texture = material.TextureId,
                }));
            }

            rows.Sort(static (left, right) => right.Indices.CompareTo(left.Indices));
            return rows.Select(static row => row.Row).ToArray();
        }

        private int FindStaticBlendKey(WorldSurfaceMaterial material, int slot)
        {
            var keys = _staticBlendKeyMaterials;
            for (var index = 0; index < keys.Count; index++)
            {
                var existing = keys[index];
                if (_staticBlendKeySlots[index] == slot
                    && (ReferenceEquals(existing, material)
                        || (existing.TextureId == material.TextureId && existing.Equals(material))))
                {
                    return index;
                }
            }

            keys.Add(material);
            _staticBlendKeySlots.Add(slot);
            return keys.Count - 1;
        }

        // Blended faces whose materials differ only in the base texture go into one draw when their textures lie in one
        // array page, as the opaque batches do (StaticArena, "Layer merging").
        private readonly List<int> _staticBlendKeySlots = new(64);
        private readonly WorldBlendLayerKeys _staticBlendLayers = new();
        private readonly List<StaticBlendKeyTexture> _staticBlendKeyTextures = new(64);
        private int[] _staticBlendRunKeys = [];
        private bool _staticBlendLayerMerge = true;
        private bool _staticBlendLayersAllowed;
        private float? _staticBlendToleranceOverride;
        private float _staticBlendSortTolerance;

        /// <summary>
        /// Lite mode: surfaces whose distance differs by less than this share of it may be drawn in either order. The
        /// wrong one is a slightly different tint where two see-through surfaces lie close behind each other; the
        /// right one everywhere cost a draw for nearly every face.
        /// </summary>
        private const float LiteBlendTolerance = 0.1f;

        private float StaticBlendTolerance => _staticBlendToleranceOverride ?? (_liteMode ? LiteBlendTolerance : 0f);

        private readonly record struct StaticBlendKeyTexture(Guid TextureId, uint Page, int Layer);

        private bool CanMergeBlendLayers()
        {
            return _staticBlendLayerMerge && _staticLayerMergeEnabled && DebugUvChecker == false && _worldOverrideHandle == 0;
        }

        private StaticBlendKeyTexture LocateBlendTexture(Guid textureId)
        {
            if (TryGetBaseTexture(textureId, out var texture) == false || texture.ArrayPage is not { } page)
            {
                return new StaticBlendKeyTexture(textureId, 0, 0);
            }

            texture.LastAccess = ++_textureAccessSequence;
            return new StaticBlendKeyTexture(textureId, page.Handle, texture.ArrayLayer);
        }

        /// <summary>Whether every texture is still where the runs were built to read it (a new size or a page drain moves it).</summary>
        private bool StaticBlendLayersAreCurrent()
        {
            if (CanMergeBlendLayers() != _staticBlendLayersAllowed)
            {
                return false;
            }

            if (_staticBlendLayersAllowed)
            {
                foreach (var known in _staticBlendKeyTextures)
                {
                    if (LocateBlendTexture(known.TextureId) != known)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// Gives every material key its run key: that of the layer key it can share draws under, numbered from 0, or one
        /// of its own after those.
        /// </summary>
        private void AssignStaticBlendLayers()
        {
            var keys = _staticBlendKeyMaterials;
            EnsureCapacity(ref _staticBlendRunKeys, keys.Count);
            _staticBlendLayers.Reset();
            _staticBlendKeyTextures.Clear();
            _staticBlendLayersAllowed = CanMergeBlendLayers();
            for (var index = 0; index < keys.Count; index++)
            {
                _staticBlendRunKeys[index] = -1;
                if (_staticBlendLayersAllowed == false)
                {
                    continue;
                }

                var texture = LocateBlendTexture(keys[index].TextureId);
                _staticBlendKeyTextures.Add(texture);
                if (texture.Page != 0 && _staticBlendKeySlots[index] >= 0)
                {
                    _staticBlendRunKeys[index] = _staticBlendLayers.Find(keys[index].WithoutBaseTexture(), texture.Page, _staticBlendKeySlots[index], texture.Layer);
                }
            }

            for (var index = 0; index < keys.Count; index++)
            {
                if (_staticBlendRunKeys[index] < 0)
                {
                    _staticBlendRunKeys[index] = _staticBlendLayers.Count + index;
                }
            }
        }

        private bool _blendLayerDraw;

        private void FinishBlendLayers()
        {
            _layerMergedDraw = false;
            _blendLayerDraw = false;
        }

        /// <summary>Loads the layers a run reads, before its draws; <see cref="FinishBlendLayers"/> comes after them.</summary>
        private void PrepareBlendLayers(OpenGlApi api, int layerKey)
        {
            if (layerKey < 0)
            {
                return;
            }

            _layerMergedDraw = true;
            _blendLayerDraw = true;
            var rows = _staticBlendLayers.UsedRows(layerKey);
            var layers = _staticBlendLayers.Layers(layerKey);
            for (var row = 0; row < WorldBlendLayerKeys.Slots / 4; row++)
            {
                if ((rows & (1u << row)) != 0)
                {
                    var offset = row * 4;
                    SetMaterialUniform4f(
                        api,
                        MaterialUniformSlot.MergeLayers0 + row,
                        _mergeLayersLocations[row],
                        layers[offset],
                        layers[offset + 1],
                        layers[offset + 2],
                        layers[offset + 3]);
                }
            }
        }

        private static void EnsureCapacity<T>(ref T[] array, int required)
        {
            if (array.Length < required)
            {
                array = new T[Math.Max(required, Math.Max(16, array.Length * 2))];
            }
        }

        /// <summary>
        /// The sorted-alpha VAO: the static arena's vertex attributes with its own dynamic element
        /// buffer, so re-sorted face indices never touch the large arena index buffer (ANGLE stalls on
        /// writes into buffers that are in flight).
        /// </summary>
        private bool EnsureSortedBlendVertexArray(OpenGlApi api)
        {
            if (_staticArenaVertexArray == 0 || _staticArenaVertexBuffer == 0)
            {
                return false;
            }

            if (_sortedBlendVertexArray != 0 && _sortedBlendVertexArrayStale == false)
            {
                return true;
            }

            if (_sortedBlendVertexArray == 0)
            {
                api.GenVertexArrays(1, out _sortedBlendVertexArray);
                api.GenBuffers(1, out _sortedBlendIndexBuffer);
                _sortedBlendIndexCapacityBytes = 0;
            }

            api.BindVertexArray(_sortedBlendVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _staticArenaVertexBuffer);
            ConfigureStaticVertexAttributes(api);
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, _sortedBlendIndexBuffer);
            _sortedBlendVertexArrayStale = false;
            // Force a re-sort/upload: the runs were written for the previous buffers.
            _staticBlendSortValid = false;
            return true;
        }

        private void UploadStaticBlendIndices(OpenGlApi api)
        {
            var bytes = (long)_staticBlendIndexCount * sizeof(uint);
            if (bytes == 0)
            {
                return;
            }

            api.BindVertexArray(_sortedBlendVertexArray);
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, _sortedBlendIndexBuffer);
            if (_sortedBlendIndexCapacityBytes < bytes)
            {
                var capacity = Math.Max(bytes, Math.Max(64 * 1024, _sortedBlendIndexCapacityBytes * 2));
                api.BufferData(OpenGlApi.ElementArrayBuffer, new IntPtr(capacity), IntPtr.Zero, MeshBufferUsage);
                _sortedBlendIndexCapacityBytes = capacity;
            }

            var handle = GCHandle.Alloc(_staticBlendIndices, GCHandleType.Pinned);
            try
            {
                api.BufferSubData(OpenGlApi.ElementArrayBuffer, IntPtr.Zero, new IntPtr(bytes), handle.AddrOfPinnedObject());
            }
            finally
            {
                handle.Free();
            }
        }

        private void DeleteSortedBlendResources(OpenGlApi api)
        {
            if (_sortedBlendVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _sortedBlendVertexArray);
            }

            if (_sortedBlendIndexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _sortedBlendIndexBuffer);
            }

            ResetSortedBlendHandles();
        }

        private void ResetSortedBlendHandles()
        {
            _sortedBlendVertexArray = 0;
            _sortedBlendIndexBuffer = 0;
            _sortedBlendIndexCapacityBytes = 0;
            _sortedBlendVertexArrayStale = true;
            _staticBlendSortValid = false;
            _staticBlendRuns.Clear();
            _staticBlendSortedCandidates.Clear();
        }

        /// <summary>Particle batches are entries of the alpha list (official particle groups are alpha groups).</summary>
        private void AppendParticleRuns(List<TransparentEntry> transparent)
        {
            _particleRunEntries = 0;
            if (_particlesEnabled == false)
            {
                return;
            }

            var batches = _frameParticleBatches;
            for (var index = 0; index < batches.Count; index++)
            {
                var batch = batches[index];
                transparent.Add(new TransparentEntry
                {
                    Depth = batch.SortDepth,
                    Kind = TransparentKindParticle,
                    Phase = _particleInterleaveEnabled ? TransparentPhaseSorted : TransparentPhaseParticlesLast,
                    Order = index,
                    IndexStart = -1,
                    IndexCount = -1,
                    ParticleBatch = index,
                    MinY = batch.MinHeight,
                    MaxY = batch.MaxHeight,
                });
                _particleRunEntries++;
            }
        }

        /// <summary>Switches the world program to particle state before a run of particle entries.</summary>
        private void BeginParticleDraws(OpenGlApi api)
        {
            // Particle geometry is already in render space: clear scene skinning/model state so it
            // is never transformed by the last drawn batch.
            if (_skinLocations.EnabledValue != 0f)
            {
                api.Uniform1f(_skinLocations.Enabled, 0);
                _skinLocations.EnabledValue = 0f;
            }

            api.UniformMatrix4fv(_modelLocation, 1, false, MatrixToOpenGlColumnMajor(Matrix4x4.Identity));
            _lastModelUniform = Matrix4x4.Identity;
            _modelUniformDirty = false;
            if (_particleNormalLocation >= 0)
            {
                api.Uniform3f(_particleNormalLocation, _frameParticleNormal.X, _frameParticleNormal.Y, _frameParticleNormal.Z);
            }

            if (_lastWaterExclusionMaskUniform != 0f)
            {
                api.Uniform1f(_waterExclusionMaskPassLocation, 0f);
                _lastWaterExclusionMaskUniform = 0f;
            }

            SetParticleMaterialUniformsCached(api);
            SetCullFace(api, false);
            SetBlendEnabled(api, true);
            _particleLegacyBound = false;
            _particleInstancingState = null;
        }

        /// <summary>
        /// The particle material state of the former SetParticleMaterialUniforms, written through the material
        /// uniform cache: particle runs now sit between world alpha draws, and the uncached reset (about
        /// 40 glUniform calls, plus a full cache flush that made the next world face resend all of its
        /// own) cost that much at every switch. Sampler units are fixed per frame and not repeated.
        /// </summary>
        private void SetParticleMaterialUniformsCached(OpenGlApi api)
        {
            SetMaterialUniform4f(api, MaterialUniformSlot.TextureTransform, _textureTransformLocation, 1, 1, 0, 0);
            SetMaterialUniform1f(api, MaterialUniformSlot.TextureRotation, _textureRotationLocation, 0);
            SetMaterialUniform1i(api, MaterialUniformSlot.LegacyTextureTransforms, _legacyTextureTransformsLocation, 1);
            SetMaterialUniform1i(api, MaterialUniformSlot.LinearColorFactors, _linearColorFactorsLocation, 0);
            SetMaterialUniform1i(api, MaterialUniformSlot.AlphaMode, _alphaModeLocation, (int)WorldAlphaMode.Blend);
            SetMaterialUniform1f(api, MaterialUniformSlot.FlipTextureV, _flipTextureVLocation, 1);
            SetMaterialUniform1i(api, MaterialUniformSlot.FlipTextureInputV, _flipTextureInputVLocation, 0);
            SetMaterialUniform1i(api, MaterialUniformSlot.TextureCoordinateSet, _textureCoordinateSetLocation, 0);
            SetMaterialUniform1i(api, MaterialUniformSlot.NormalTextureCoordinateSet, _normalTextureCoordinateSetLocation, 0);
            SetMaterialUniform1i(api, MaterialUniformSlot.PbrTextureCoordinateSet, _pbrTextureCoordinateSetLocation, 0);
            SetMaterialUniform1i(api, MaterialUniformSlot.EmissiveTextureCoordinateSet, _emissiveTextureCoordinateSetLocation, 0);
            SetMaterialUniform1i(api, MaterialUniformSlot.OcclusionTextureCoordinateSet, _occlusionTextureCoordinateSetLocation, 0);
            SetMaterialUniform4f(api, MaterialUniformSlot.NormalTextureTransform, _normalTextureTransformLocation, 1, 1, 0, 0);
            SetMaterialUniform1f(api, MaterialUniformSlot.NormalTextureRotation, _normalTextureRotationLocation, 0);
            SetMaterialUniform1f(api, MaterialUniformSlot.NormalScale, _normalScaleLocation, 1);
            SetMaterialUniform4f(api, MaterialUniformSlot.PbrTextureTransform, _pbrTextureTransformLocation, 1, 1, 0, 0);
            SetMaterialUniform1f(api, MaterialUniformSlot.PbrTextureRotation, _pbrTextureRotationLocation, 0);
            SetMaterialUniform4f(api, MaterialUniformSlot.EmissiveTextureTransform, _emissiveTextureTransformLocation, 1, 1, 0, 0);
            SetMaterialUniform1f(api, MaterialUniformSlot.EmissiveTextureRotation, _emissiveTextureRotationLocation, 0);
            SetMaterialUniform4f(api, MaterialUniformSlot.OcclusionTextureTransform, _occlusionTextureTransformLocation, 1, 1, 0, 0);
            SetMaterialUniform1f(api, MaterialUniformSlot.OcclusionTextureRotation, _occlusionTextureRotationLocation, 0);
            SetMaterialUniform1f(api, MaterialUniformSlot.OcclusionTextureEnabled, _occlusionTextureEnabledLocation, 0);
            SetMaterialUniform1f(api, MaterialUniformSlot.OcclusionStrength, _occlusionStrengthLocation, 1);
            SetMaterialUniform3f(api, MaterialUniformSlot.PbrFactors, _pbrFactorsLocation, 0, 1, 0);
            SetMaterialUniform1f(api, MaterialUniformSlot.EmissiveTextureEnabled, _emissiveTextureEnabledLocation, 0);
            SetMaterialUniform4f(api, MaterialUniformSlot.MaterialColor, _materialColorLocation, 1, 1, 1, 1);
            SetMaterialUniform1i(api, MaterialUniformSlot.Unlit, _unlitLocation, 0);
            api.Uniform1i(_mirrorEnabledLocation, 0);
            SetMaterialUniform1f(api, MaterialUniformSlot.Glow, _glowLocation, 0);
            SetMaterialUniform4f(api, MaterialUniformSlot.Specular, _specularLocation, 0, 0, 0, 0);
            SetMaterialUniform3f(api, MaterialUniformSlot.Emissive, _emissiveLocation, 0, 0, 0);
            SetMaterialUniform1i(api, MaterialUniformSlot.RenderMode, _renderModeLocation, 0);
            SetMaterialUniform1i(api, MaterialUniformSlot.TerrainDebug, _terrainDebugLocation, 0);
            api.Uniform1i(_terrainPbrLocation, 0);
            // Not part of the original particle reset, but a world face's values would shade the
            // particle (emboss bump, legacy specular/environment, debug PBR tint).
            SetMaterialUniform1f(api, MaterialUniformSlot.LegacyBump, _legacyBumpLocation, 0);
            SetMaterialUniform3f(api, MaterialUniformSlot.LegacySpecular, _legacySpecularLocation, 0, 0, 0);
            SetMaterialUniform1f(api, MaterialUniformSlot.DebugTintPbr, _debugTintPbrLocation, 0);
        }

        /// <summary>Draws one captured particle batch (a depth-sorted run of one texture/blend key).</summary>
        private void DrawParticleBatch(OpenGlApi api, int index, bool depthWrite)
        {
            var submitStart = Stopwatch.GetTimestamp();
            const int instanceStride = 13 * sizeof(float);
            var batch = _frameParticleBatches[index];
            var usesInstancing = batch.UsesInstancing;
            if (_particleInstancingState != usesInstancing)
            {
                _particleInstancingState = usesInstancing;
                var value = usesInstancing == true ? 1f : 0f;
                if (_particleInstancingLocation >= 0)
                {
                    api.Uniform1f(_particleInstancingLocation, value);
                }

                _particleInstancingValue = value;
            }

            if (usesInstancing == true)
            {
                var instancedByteOffset = _particleBatchInstanceOffset[index];
                api.BindVertexArray(_particleInstanceVertexArray);
                api.BindBuffer(OpenGlApi.ArrayBuffer, _particleInstanceBuffer);
                api.VertexAttribPointer(1, 3, OpenGlApi.Float, false, instanceStride, new IntPtr(instancedByteOffset + (3 * sizeof(float))));
                api.VertexAttribPointer(3, 4, OpenGlApi.Float, false, instanceStride, new IntPtr(instancedByteOffset + (9 * sizeof(float))));
                api.VertexAttribPointer(4, 2, OpenGlApi.Float, false, instanceStride, new IntPtr(instancedByteOffset));
                api.VertexAttribPointer(5, 1, OpenGlApi.Float, false, instanceStride, new IntPtr(instancedByteOffset + (2 * sizeof(float))));
                api.VertexAttribPointer(6, 2, OpenGlApi.Float, false, instanceStride, new IntPtr(instancedByteOffset + (6 * sizeof(float))));
                api.VertexAttribPointer(7, 1, OpenGlApi.Float, false, instanceStride, new IntPtr(instancedByteOffset + (8 * sizeof(float))));
                _particleLegacyBound = false;
            }
            else if (_particleLegacyBound == false)
            {
                api.BindVertexArray(_particleVertexArray);
                _particleLegacyBound = true;
            }

            BindParticleTexture(api, batch.TextureId);
            SetMaterialUniform4f(api, MaterialUniformSlot.MaterialFlags, _materialFlagsLocation, 1, 0, 0, batch.Fullbright ? 1 : 0);
            var source = ToOpenGlBlend(batch.BlendSource, destination: false);
            var destination = ToOpenGlBlend(batch.BlendDest, destination: true);
            SetSceneBlendFuncSuppressingGlow(api, source, destination);
            // A custom blend that uses no source alpha may need "invisible" fragments, so the
            // minimum-alpha discard is off for it (lldrawpoolalpha.cpp:742-750).
            var minimumAlpha = source == OpenGlApi.SourceAlpha || destination == OpenGlApi.SourceAlpha ? BlendMinimumAlpha : 0f;
            SetMaterialUniform1f(api, MaterialUniformSlot.AlphaCutoff, _alphaCutoffLocation, minimumAlpha);

            SetDepthMask(api, depthWrite);
            if (usesInstancing == true)
            {
                api.DrawArraysInstanced!(OpenGlApi.Triangles, 0, 6, batch.InstanceCount);
            }
            else
            {
                api.DrawArrays(OpenGlApi.Triangles, _particleBatchFirstVertex[index], batch.VertexCount);
            }

            _particleSubmitMilliseconds += Stopwatch.GetElapsedTime(submitStart).TotalMilliseconds;
        }

        /// <summary>Returns the world program to the scene's cached material state after particle entries.</summary>
        private void EndParticleDraws(OpenGlApi api)
        {
            if (_particleInstancingLocation >= 0 && _particleInstancingValue != 0f)
            {
                api.Uniform1f(_particleInstancingLocation, 0f);
                _particleInstancingValue = 0f;
            }

            // The particle reset clears the mirror flag; restore the frame's value (SetMirrorUniforms).
            var mirrorEnabled = QualityLevel >= 2 && _mirrorReady == true && _mirrorCaptured == true && _mirrorProbe is not null;
            api.Uniform1i(_mirrorEnabledLocation, mirrorEnabled ? 1 : 0);
            // Textures, material uniforms, blend and depth-mask state all went through the caches.
        }

        /// <summary>
        /// Glow suppression (lldrawpoolalpha.cpp:249-252 and the per-group emissive pass :757-833):
        /// after the opaque glow, every visible blended face, far to near, removes its alpha share of
        /// the glow behind it and then adds its own glow. Faces farther than every glowing face cannot
        /// cover glow and are skipped.
        /// </summary>
        private void DrawTransparentGlow(OpenGlApi api, float farthestGlowDepth, bool preWaterOnly = false)
        {
            _glowSuppressionDraws = 0;
            _glowSuppressionScreenSkips = 0;
            if (_mainTransparentListsValid == false && preWaterOnly == false)
            {
                return;
            }

            DrawGlowList(_transparentPreWaterBatches);
            if (preWaterOnly == false)
            {
                DrawGlowList(_transparentPostWaterBatches);
            }

            _blendMinimumAlpha = BlendMinimumAlpha;

            void DrawGlowList(List<TransparentEntry> entries)
            {
                foreach (var entry in entries)
                {
                    if (entry.Batch is not { } batch
                        || entry.Phase == TransparentPhaseAvatarJoint
                        || batch.Material.IsWater)
                    {
                        continue;
                    }

                    if (entry.WaterClip)
                    {
                        // Straddling entries are in both lists; suppress once, unclipped.
                        if (ReferenceEquals(entries, _transparentPreWaterBatches))
                        {
                            continue;
                        }
                    }

                    var suppress = _glowSuppressionEnabled
                        && entry.NearDepth <= farthestGlowDepth
                        && (entry.HasBounds == false || BoxOverlapsGlowCoverage(entry.BoundsMin, entry.BoundsMax));
                    if (suppress == false && batch.Material.Glow <= 0f)
                    {
                        if (_glowSuppressionEnabled && entry.NearDepth <= farthestGlowDepth)
                        {
                            _glowSuppressionScreenSkips++;
                        }

                        continue;
                    }

                    api.BindVertexArray(entry.VertexArray);
                    PrepareBlendLayers(api, entry.LayerKey);
                    if (suppress)
                    {
                        DrawBatch(api, batch, entry.Skin, indexStartOverride: entry.IndexStart, indexCountOverride: entry.IndexCount, glowAttenuate: true);
                        _glowSuppressionDraws++;
                    }

                    if (batch.Material.Glow > 0f)
                    {
                        DrawBatch(api, batch, entry.Skin, glowMask: true, indexStartOverride: entry.IndexStart, indexCountOverride: entry.IndexCount);
                    }

                    FinishBlendLayers();
                }
            }
        }

        /// <summary>
        /// In-pass glow on frames with a water-exclusion mask (AR6). The mask borrows the scene alpha for the refraction
        /// copy, so the opaque glow is written after the copy instead of before the pre-water list. The pre-water faces
        /// (beyond the water plane) were already drawn and get the classic suppression redraw; the post-water faces, which
        /// hold everything on the camera's side of the water (avatars on land, most hair and clothing), keep the in-pass
        /// glow factors. Faces straddling the plane suppress only through their post-water half.
        /// </summary>
        private void DrawSceneGlowAfterWaterMask(OpenGlApi api, Vector3 eye, Vector3 sortForward)
        {
            DrawOpaqueSceneGlow(api);
            var farthestGlowDepth = float.NegativeInfinity;
            BeginGlowCoverage();
            foreach (var entry in _glowBatches)
            {
                var center = BatchDrawCenter(entry.Batch, entry.Skin);
                farthestGlowDepth = MathF.Max(farthestGlowDepth, Vector3.Dot(center - eye, sortForward) + entry.Batch.BoundingRadius);
                MarkGlowCoverage(center, entry.Skin is null ? entry.Batch.BoundingRadius : entry.Batch.BoundingRadius * 1.5f + 0.5f);
            }

            if (_transparentPreWaterBatches.Count > 0)
            {
                api.ColorMask(false, false, false, true);
                DrawTransparentGlow(api, farthestGlowDepth, preWaterOnly: true);
                _sceneGlowWaterPreSuppressions += _glowSuppressionDraws;
                api.Uniform1f(_waterExclusionMaskPassLocation, 0f);
                _lastWaterExclusionMaskUniform = 0f;
                SetBlendEnabled(api, false);
                SetDepthMask(api, true);
                RestoreSceneColorMask(api);
            }

            InvalidateBlendStateCache();
            _sceneGlowWaterFrames++;
        }

        private long _sceneGlowWaterFrames;
        private long _sceneGlowWaterPreSuppressions;

        /// <summary>
        /// The official final alpha pass for depth of field: post-water, non-rigged alpha faces are
        /// redrawn depth-only with a 0.33 cutoff so mostly opaque glass and foliage focus at their own
        /// distance (lldrawpoolalpha.cpp:209-226). Rigged alpha and hair already wrote depth.
        /// </summary>
        private void DrawDepthOfFieldAlphaDepth(OpenGlApi api, int renderFramebuffer, int width, int height)
        {
            _depthOfFieldAlphaDraws = 0;
            if (_depthOfFieldEnabled == false
                || _dofUnavailable
                || _mainTransparentListsValid == false
                || _transparentPostWaterBatches.Count == 0
                || _program == 0)
            {
                return;
            }

            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)renderFramebuffer));
            api.Viewport(0, 0, width, height);
            api.UseProgram(_program);
            InvalidateMaterialUniformCache();
            InvalidateMaterialTextureBindings();
            InvalidateBlendStateCache();
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.ColorMask(false, false, false, false);
            _blendDepthWrite = true;
            _blendMinimumAlpha = DepthOfFieldAlphaCutoff;
            foreach (var entry in _transparentPostWaterBatches)
            {
                if (entry.Batch is not { } batch
                    || entry.Phase != TransparentPhaseSorted
                    || batch.Material.IsWater)
                {
                    continue;
                }

                api.BindVertexArray(entry.VertexArray);
                PrepareBlendLayers(api, entry.LayerKey);
                DrawBatch(api, batch, entry.Skin, indexStartOverride: entry.IndexStart, indexCountOverride: entry.IndexCount);
                FinishBlendLayers();
                _depthOfFieldAlphaDraws++;
            }

            _blendDepthWrite = false;
            _blendMinimumAlpha = BlendMinimumAlpha;
            RestoreSceneColorMask(api);
            api.Uniform1f(_skinLocations.Enabled, 0);
            _skinLocations.EnabledValue = 0f;
            SetBlendEnabled(api, false);
            SetDepthMask(api, true);
            InvalidateBlendStateCache();
        }

        /// <summary>Diagnostics A/B for the transparent ordering (<c>transparentOrder</c> action).</summary>
        public void SetTransparentOrderOptions(
            bool? faceSort,
            bool? particleInterleave,
            bool? glowSuppression,
            float? resortDistance,
            float? resortAngleDegrees,
            bool? glowScreenCull = null,
            bool? sceneGlow = null,
            bool? sceneGlowAfterWaterMask = null,
            bool? layerMerge = null,
            float? tolerance = null)
        {
            EnsureUiThread();
            _staticBlendLayerMerge = layerMerge ?? _staticBlendLayerMerge;
            if (tolerance is { } share)
            {
                _staticBlendToleranceOverride = share < 0f ? null : share;
            }

            if (sceneGlow is { } inPassGlow)
            {
                _sceneGlowEnabled = inPassGlow;
            }

            if (sceneGlowAfterWaterMask is { } afterWaterMask)
            {
                _sceneGlowAfterWaterMask = afterWaterMask;
            }


            if (glowScreenCull is { } screenCull)
            {
                _glowSuppressionScreenCull = screenCull;
            }

            if (faceSort is { } sort)
            {
                _transparentFaceSortEnabled = sort;
                _staticBlendSortValid = false;
            }

            if (particleInterleave is { } interleave)
            {
                _particleInterleaveEnabled = interleave;
            }

            if (glowSuppression is { } suppression)
            {
                _glowSuppressionEnabled = suppression;
            }

            if (resortDistance is { } distance)
            {
                _transparentResortDistance = Math.Max(0f, distance);
            }

            if (resortAngleDegrees is { } angle)
            {
                _transparentResortCosine = MathF.Cos(Math.Clamp(angle, 0f, 180f) * MathF.PI / 180f);
            }

            RequestNextFrameRendering();
        }

        private object DescribeTransparentOrder()
        {
            return new
            {
                faceSort = _transparentFaceSortEnabled,
                particleInterleave = _particleInterleaveEnabled,
                glowSuppression = _glowSuppressionEnabled,
                glowScreenCull = _glowSuppressionScreenCull,
                sceneGlow = _sceneGlowEnabled,
                sceneGlowLastFrame = _sceneGlowThisFrame,
                sceneGlowPlannedFrames = _sceneGlowPlannedFrames,
                sceneGlowWaterFallbackFrames = _sceneGlowWaterFallbackFrames,
                // AR6: water-mask frames that kept in-pass glow, and the pre-water suppression redraws they made.
                sceneGlowAfterWaterMask = _sceneGlowAfterWaterMask,
                sceneGlowWaterFrames = _sceneGlowWaterFrames,
                sceneGlowWaterPreSuppressions = _sceneGlowWaterPreSuppressions,
                sceneGlowOpaqueDraws = _sceneGlowOpaqueDraws,
                sceneGlowBlendDraws = _sceneGlowBlendDraws,
                resortDistance = _transparentResortDistance,
                particleRunOverlapTolerance = _particles.LastRunOverlapTolerance,
                resortAngleDegrees = MathF.Acos(Math.Clamp(_transparentResortCosine, -1f, 1f)) * 180f / MathF.PI,
                staticCandidates = _staticBlendCandidates.Count,
                staticFaces = _staticBlendFaceCount,
                staticIndices = _staticBlendIndexCount,
                staticRuns = _staticBlendRuns.Count,
                staticMaterialKeys = _staticBlendMaterialKeys,
                // Draws whose faces may have any of several textures of one array page, and the share of the distance
                // within which the order of two overlapping surfaces is left open.
                staticLayerKeys = _staticBlendLayers.Count,
                staticLayerRuns = _staticBlendRuns.Count(static run => run.LayerKey >= 0),
                staticTolerance = _staticBlendSortTolerance,
                staticKeys = StaticBlendKeyCensus(),
                staticPulledForward = _staticBlendPulledForward,
                staticCappedJoins = _staticBlendCappedJoins,
                staticResorts = _staticBlendResorts,
                staticSortMilliseconds = Math.Round(_staticBlendSortMilliseconds, 3),
                staticUploadMilliseconds = Math.Round(_staticBlendUploadMilliseconds, 3),
                // Sort and upload times above are the last re-sort's; this is the running total.
                staticResortTotalMilliseconds = Math.Round(_staticBlendResortTotalMilliseconds, 3),
                particleEntries = _particleRunEntries,
                straddlingEntries = _drawTransparentStraddlingEntries,
                glowSuppressionDraws = _glowSuppressionDraws,
                // Suppression redraws skipped because the face's projected box misses every glowing batch.
                glowSuppressionScreenSkips = _glowSuppressionScreenSkips,
                glowCoverageCells = _glowCoverageRows.Sum(row => System.Numerics.BitOperations.PopCount(row)),
                glowCoverageMarks = _glowCoverageMarks,
                glowCoverageFullScreenMarks = _glowCoverageFullMarks,
                depthOfFieldAlphaDraws = _depthOfFieldAlphaDraws,
            };
        }
    }
}
