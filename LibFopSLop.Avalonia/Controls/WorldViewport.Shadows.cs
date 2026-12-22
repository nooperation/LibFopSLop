using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Directional shadow cascade layout and hardware-compared shadow sampling.
    /// The official deferred viewer renders four sun shadow splits (RenderShadowSplitExponent, blended
    /// over 0.75x-1.25x of each split) and samples them through sampler2DShadow with five bilinear
    /// comparison taps (shadowUtil.glsl pcfShadow). Here the cascades are light-aligned boxes around the
    /// camera focus in one 2x2 depth atlas: two on Balanced/Low (the old layout) and four on High/Ultra,
    /// where the smallest box keeps contact shadows sharp near the avatar.
    /// </summary>
    public sealed partial class WorldViewport
    {
        private const int MaximumShadowCascades = 4;
        private const float ShadowCascadeNear = 0.1f;
        // Cascade edge (usable-edge units) where the next cascade starts to blend in.
        private const float ShadowCascadeBlendStart = 0.8f;
        // Border kept free of PCF taps at each atlas tile edge, in cascade texels (snap + 1.5-texel taps
        // + the bilinear footprint stay inside the tile).
        private const float ShadowTileMarginTexels = 4f;

        // GLES 3.0 depth-comparison texture state (glTexParameteri).
        private const uint TextureCompareModeParameter = 0x884C;
        private const uint TextureCompareFuncParameter = 0x884D;
        private const int CompareRefToTexture = 0x884E;

        private readonly bool[] _shadowCascadeDirty = [true, true, true, true];
        private readonly float[] _shadowCascadeExtents = new float[MaximumShadowCascades];
        private readonly float[] _shadowCascadeCapturedExtent = new float[MaximumShadowCascades];
        private int _shadowActiveCascadeCount;

        // Static shadow cache. Crowded regions always have moving prims or animating avatars, and every such change
        // redrew each cascade's whole static scene (~1,000 caster draws, 26 ms CPU vs 4 ms GPU in London City).
        // A second depth atlas keeps each cascade's static casters (world-space cell batches); a dynamic-only
        // invalidation blits that back and draws just the dynamic layer (model-transform prims, flexi, avatars).
        [Flags]
        private enum ShadowCasterLayers
        {
            Static = 1,
            Dynamic = 2,
            All = Static | Dynamic,
        }

        private uint _shadowStaticDepthTexture;
        private uint _shadowStaticFramebuffer;
        private readonly bool[] _shadowCascadeStaticValid = new bool[MaximumShadowCascades];
        private readonly float[] _shadowStaticExtent = new float[MaximumShadowCascades];
        private readonly Vector3[] _shadowStaticCenter = new Vector3[MaximumShadowCascades];
        private readonly Vector3[] _shadowStaticLight = new Vector3[MaximumShadowCascades];
        private readonly Matrix4x4[] _shadowStaticMatrix = new Matrix4x4[MaximumShadowCascades];
        private readonly Matrix4x4[] _shadowStaticViewProjection = new Matrix4x4[MaximumShadowCascades];
        private bool _shadowNeedsDynamicCapture = true;
        private long _shadowStaticVersion;

        // Bounded static changes (cell installs/removals, static faces turning alpha-masked) as render-space
        // spheres (xyz centre, w radius). They invalidate only the cascade tiles whose static cull sphere they touch;
        // _shadowStaticVersion still invalidates every tile (resets, whole-mesh swaps, overflow).
        private const int ShadowStaticDirtyBoundsLimit = 256;
        private readonly List<Vector4> _shadowStaticDirtyBounds = [];
        private long _shadowStaticTileInvalidations;
        private long _shadowStaticTilesKept;
        // Bounded change sources: [0] cell installed/replaced, [1] cell removed, [2] static face turned alpha-masked.
        private readonly long[] _shadowStaticMarksBySource = new long[3];
        // E3 refill pacing: bounded changes are applied to the tiles at most once per interval, so a region that is
        // still streaming (cell installs, faces turning alpha-masked several times a second) refills a tile's
        // static depth (~8.6 ms CPU in London City) about once per interval instead of on every capture frame. New
        // static casters therefore start casting up to one interval late. 0 applies every capture frame;
        // LIBFOPSLOP_SHADOW_STATIC_REFILL_MS or the shadowStaticRefill action sets it.
        private long _shadowStaticRefillIntervalTicks = ReadShadowStaticRefillTicks();
        private long _shadowStaticLastApplyTimestamp;
        private long _shadowStaticDeferredApplies;
        // E3 attribution: CPU ticks and draw submissions of the static layer per fill and of the dynamic layer per
        // directional tile capture (fill or restore).
        private long _shadowFillStaticTicks;
        private long _shadowFillStaticDraws;
        private long _shadowFillStaticTriangles;
        private long _shadowTileDynamicTicks;
        private long _shadowTileDynamicDraws;
        private long _shadowTileDynamicCaptures;

        // Arena multi-draw for opaque static casters (E3): per cull mode [0 single-sided, 1 double-sided] scratch
        // index ranges, the batch whose state is set once, and lifetime counters. LIBFOPSLOP_SHADOW_MULTIDRAW=0 or
        // the shadowMultiDraw action restores the per-cell runs.
        private bool _shadowArenaMultiDraw = Environment.GetEnvironmentVariable("LIBFOPSLOP_SHADOW_MULTIDRAW") != "0";
        private readonly int[][] _shadowArenaStarts = [new int[1024], new int[256]];
        private readonly int[][] _shadowArenaCounts = [new int[1024], new int[256]];
        private readonly int[] _shadowArenaRangeCounts = new int[2];
        private readonly WorldDrawBatch?[] _shadowArenaStateBatch = new WorldDrawBatch?[2];
        private IntPtr[] _shadowArenaOffsets = new IntPtr[1024];
        private long _shadowArenaBatches;
        private long _shadowArenaRanges;
        private long _shadowArenaTicks;
        private long _shadowDeferredTicks;
        private long _shadowDeferredDraws;

        /// <summary>Diagnostics A/B: multi-draw opaque arena casters in the shadow passes (default on).</summary>
        public void SetShadowArenaMultiDraw(bool enabled)
        {
            EnsureUiThread();
            _shadowArenaMultiDraw = enabled;
            _shadowNeedsCapture = true;
        }
        private long _shadowCapturedStaticVersion = -1;
        private long _shadowStaticCacheFills;
        private long _shadowStaticCacheRestores;
        private string _shadowStaticCacheStatus = "not created";
        // LIBFOPSLOP_SHADOW_STATIC_CACHE=0 or the shadowStaticCache action redraw every caster on each capture.
        private bool _shadowStaticCacheEnabled = Environment.GetEnvironmentVariable("LIBFOPSLOP_SHADOW_STATIC_CACHE") != "0";
        // 0 = quality tier default (4 on High/Ultra, 2 on Balanced/Low); 2 or 4 override for A/Bs.
        private int _shadowCascadeCountOverride;
        private long _shadowCascadeCaptureCount;

        /// <summary>
        /// Box half-extents (metres around the shadow centre) for each cascade. Two cascades keep the
        /// original split (min(0.35 * draw distance, 48 m), then the draw distance). Four follow the
        /// official split curve, near + range * ((i + 1) / 4)^exponent, with exponent 2 because these
        /// are boxes around the focus rather than view-frustum slices: 1/16, 1/4, 9/16 and all of the
        /// draw distance, the first at least 6 m and each at least 1.5x the previous.
        /// </summary>
        internal static void ComputeShadowCascadeExtents(float drawDistance, int cascadeCount, Span<float> extents)
        {
            var far = MathF.Max(drawDistance, 16f);
            if (cascadeCount <= 2)
            {
                extents[0] = MathF.Min(far * 0.35f, 48f);
                extents[1] = far;
                for (var index = 2; index < extents.Length; index++)
                {
                    extents[index] = far;
                }
                return;
            }

            for (var index = 0; index < MaximumShadowCascades; index++)
            {
                var fraction = (index + 1) / (float)MaximumShadowCascades;
                var extent = far * fraction * fraction;
                if (index == 0)
                {
                    extent = MathF.Max(extent, 6f);
                }
                else
                {
                    extent = MathF.Max(extent, extents[index - 1] * 1.5f);
                }
                extents[index] = index == MaximumShadowCascades - 1 ? MathF.Max(far, extent) : MathF.Min(extent, far);
            }
        }

        /// <summary>
        /// Receiver depth bias for one cascade in its stored (window) depth units. The light ortho
        /// projection maps [near, 4 * extent] to window depth [0.5, 1], so a metre is
        /// 1 / (2 * (far - near)). The bias is one cascade texel plus 2 cm; the shader scales it by the
        /// surface slope to the light. (The official pcfShadow adds RenderShadowBias -0.002 * 2 in its
        /// own fitted light depth range, which has no fixed metric size.)
        /// </summary>
        internal static float ShadowCascadeDepthBias(float extent, int mapSize)
        {
            if (extent <= 0f || mapSize <= 0)
            {
                return 0f;
            }

            var texel = extent * 2f / mapSize;
            var depthRange = 2f * (extent * 4f - ShadowCascadeNear);
            return (texel + 0.02f) / depthRange;
        }

        /// <summary>
        /// Radial start of the end-of-range fade in the last cascade, in usable-edge units. The
        /// official sampleDirectionalShadow adds max((z + clip.z) / (clip.z - clip.w) * 2 - 1, 0) in the
        /// last split: the shadow fades to fully lit over the second half of the last split interval.
        /// </summary>
        internal static float ShadowRangeFadeStart(ReadOnlySpan<float> capturedExtents, int cascadeCount)
        {
            if (cascadeCount < 2)
            {
                return 0.5f;
            }

            var last = capturedExtents[cascadeCount - 1];
            var previous = capturedExtents[cascadeCount - 2];
            if (last <= 0f || previous <= 0f || previous >= last)
            {
                return 0.5f;
            }

            return 0.5f * (previous / last + 1f);
        }

        /// <summary>Scale from centred tile coordinates to usable-edge units (1 at the tap-safe border).</summary>
        internal static float ShadowUsableEdgeScale(int mapSize)
        {
            var margin = 2f * ShadowTileMarginTexels / Math.Max(mapSize, 16);
            return 1f / (1f - margin);
        }

        private int EffectiveShadowCascadeCount()
        {
            if (_shadowCascadeCountOverride > 0)
            {
                return _shadowCascadeCountOverride;
            }

            return QualityLevel >= 2 ? 4 : 2;
        }

        /// <summary>World-shader tap mode: 1 = single compare, otherwise the official five taps.</summary>
        private int EffectiveShadowTapMode()
        {
            return _shadowTapCountOverride == 1 ? 1 : 2;
        }

        private bool AnyShadowCascadeDirty(int cascadeCount)
        {
            for (var index = 0; index < cascadeCount; index++)
            {
                if (_shadowCascadeDirty[index] == true || _shadowCascadeCaptured[index] == false)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Cascades usable by the shader: the captured prefix of the active layout.</summary>
        private int CapturedShadowCascadeCount()
        {
            var count = 0;
            var active = Math.Min(_shadowActiveCascadeCount, MaximumShadowCascades);
            while (count < active && _shadowCascadeCaptured[count] == true)
            {
                count++;
            }

            return count;
        }

        /// <summary>
        /// Depth texture state for sampler2DShadow sampling: LINEAR filtering gives the bilinear 2x2
        /// comparison per tap (ANGLE maps it to a D3D11 comparison sampler), LEQUAL compares the
        /// receiver depth against the stored occluder depth.
        /// </summary>
        private static void ConfigureShadowCompareTexture(OpenGlApi api)
        {
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, TextureCompareModeParameter, CompareRefToTexture);
            api.TexParameteri(OpenGlApi.Texture2D, TextureCompareFuncParameter, (int)OpenGlApi.LessOrEqual);
        }

        /// <summary>
        /// Points the world program's shadow samplers at their own units right after linking. Two
        /// samplers of different types (sampler2DShadow vs sampler2D) on one unit make every draw fail
        /// with INVALID_OPERATION, and the uniforms default to unit 0, the base texture's unit, until
        /// the shadow resources set them.
        /// </summary>
        private void InitializeShadowSamplerUnits(OpenGlApi api)
        {
            api.UseProgram(_program);
            var directional = api.GetUniformLocation(_program, "uShadowMapAtlas");
            if (directional >= 0)
            {
                api.Uniform1i(directional, 10);
            }
            var spot = api.GetUniformLocation(_program, "uSpotShadowMap0");
            if (spot >= 0)
            {
                api.Uniform1i(spot, 11);
            }
        }

        /// <summary>
        /// Diagnostics: overrides the directional cascade count (0 = quality default, 2 or 4) for a
        /// GPU/CPU cost A/B. Session-only.
        /// </summary>
        // Directional cascade capture cadence: a dirty tile set is refreshed on one frame in this many
        // (`shadowCadence` A/B; 1 refreshes every frame).
        private int _shadowCaptureCadence = 3;

        // G6 near-tile refresh: a flexible mesh swap is waiting for the near cascade, the A/B switch
        // (`shadowNearFlexible`), the margin added to the near extent for the prim's own size, and a counter.
        private const float NearFlexibleShadowMargin = 4f;
        private bool _shadowFlexibleSwapPending;
        private bool _shadowNearFlexibleRefresh = true;
        private long _shadowNearFlexibleCaptures;

        /// <summary>Records a static caster change inside a render-space sphere (see _shadowStaticDirtyBounds).</summary>
        private void MarkShadowStaticChanged(Vector3 center, float radius, int source)
        {
            _shadowStaticMarksBySource[source]++;
            if (_shadowStaticDirtyBounds.Count >= ShadowStaticDirtyBoundsLimit || float.IsFinite(radius) == false)
            {
                _shadowStaticVersion++;
                return;
            }

            _shadowStaticDirtyBounds.Add(new Vector4(center, radius));
        }

        /// <summary>
        /// Applies the bounded static changes: a tile whose cached static depth was culled with a sphere the change
        /// touches loses its cache and is marked dirty; other tiles keep theirs. Tiles without a valid cache are
        /// marked dirty whenever anything changed, since their next capture redraws the static layer anyway.
        /// </summary>
        private void ApplyShadowStaticDirtyBounds()
        {
            if (_shadowStaticDirtyBounds.Count == 0)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            if (ShouldDeferShadowStaticApply(
                    now - _shadowStaticLastApplyTimestamp,
                    _shadowStaticRefillIntervalTicks,
                    _shadowStaticDirtyBounds.Count,
                    ShadowStaticDirtyBoundsLimit,
                    _timeFrozen))
            {
                _shadowStaticDeferredApplies++;
                return;
            }

            _shadowStaticLastApplyTimestamp = now;

            for (var cascade = 0; cascade < MaximumShadowCascades; cascade++)
            {
                if (_shadowCascadeStaticValid[cascade] == false)
                {
                    _shadowCascadeDirty[cascade] = true;
                    continue;
                }

                // The static layer was drawn with DrawShadowBatches(centre, extent * 1.5): same cull sphere.
                if (AnyBoundsTouchSphere(CollectionsMarshal.AsSpan(_shadowStaticDirtyBounds), _shadowStaticCenter[cascade], _shadowStaticExtent[cascade] * 1.5f))
                {
                    _shadowCascadeStaticValid[cascade] = false;
                    _shadowCascadeDirty[cascade] = true;
                    _shadowStaticTileInvalidations++;
                }
                else
                {
                    _shadowStaticTilesKept++;
                }
            }

            _shadowStaticDirtyBounds.Clear();
        }

        /// <summary>
        /// True when pending bounded static changes should wait: the last apply was within the refill interval, the
        /// pending list is not half full (overflow would invalidate every tile) and the clock is not frozen (fixture
        /// and regression captures stay deterministic).
        /// </summary>
        internal static bool ShouldDeferShadowStaticApply(long sinceLastApplyTicks, long intervalTicks, int pending, int limit, bool timeFrozen)
        {
            return timeFrozen == false && intervalTicks > 0 && pending < limit / 2 && sinceLastApplyTicks < intervalTicks;
        }

        private static long ReadShadowStaticRefillTicks()
        {
            var milliseconds = int.TryParse(Environment.GetEnvironmentVariable("LIBFOPSLOP_SHADOW_STATIC_REFILL_MS"), out var value) && value >= 0 ? value : 2000;
            return milliseconds * Stopwatch.Frequency / 1000;
        }

        /// <summary>E3 A/B: minimum milliseconds between applying bounded static shadow changes (0 = every capture).</summary>
        public void SetShadowStaticRefillInterval(int milliseconds)
        {
            EnsureUiThread();
            _shadowStaticRefillIntervalTicks = Math.Max(milliseconds, 0) * Stopwatch.Frequency / 1000;
        }

        /// <summary>True when any sphere (xyz centre, w radius) reaches within <paramref name="range"/> of <paramref name="center"/>.</summary>
        internal static bool AnyBoundsTouchSphere(ReadOnlySpan<Vector4> bounds, Vector3 center, float range)
        {
            foreach (var sphere in bounds)
            {
                var reach = range + sphere.W;
                if (Vector3.DistanceSquared(new Vector3(sphere.X, sphere.Y, sphere.Z), center) <= reach * reach)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Diagnostics A/B for the G6 near-tile refresh that follows loose flexible prims.</summary>
        public void SetShadowNearFlexibleRefresh(bool enabled)
        {
            EnsureUiThread();
            _shadowNearFlexibleRefresh = enabled;
        }

        /// <summary>Diagnostics A/B: frames between directional cascade captures (1–8, default 3).</summary>
        public void SetShadowCaptureCadence(int frames)
        {
            EnsureUiThread();
            _shadowCaptureCadence = Math.Clamp(frames, 1, 8);
            _shadowFrameCounter = 0;
        }

        public void SetShadowCascadeCountOverride(int cascadeCount)
        {
            EnsureUiThread();
            var next = cascadeCount <= 0 ? 0 : cascadeCount <= 2 ? 2 : 4;
            if (_shadowCascadeCountOverride == next)
            {
                return;
            }

            _shadowCascadeCountOverride = next;
            _shadowNeedsCapture = true;
            DiagnosticsHub.Record("renderer", "Shadow cascade count override changed.", new
            {
                mode = next,
                effectiveCascades = EffectiveShadowCascadeCount(),
            });
            RequestNextFrameRendering();
        }

        private void CreateShadowStaticCache(OpenGlApi api, int atlasSize)
        {
            if (api.BlitFramebuffer is null || _shadowColorTexture != 0)
            {
                _shadowStaticCacheStatus = api.BlitFramebuffer is null ? "unavailable: no glBlitFramebuffer" : "unavailable: colour shadow atlas";
                return;
            }

            api.GenTextures(1, out _shadowStaticDepthTexture);
            api.BindTexture(OpenGlApi.Texture2D, _shadowStaticDepthTexture);
            api.TexImage2D(
                OpenGlApi.Texture2D,
                0,
                (int)OpenGlApi.DepthComponent16,
                atlasSize,
                atlasSize,
                0,
                OpenGlApi.DepthComponent,
                OpenGlApi.UnsignedShort,
                IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
            api.GenFramebuffers!(1, out _shadowStaticFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _shadowStaticFramebuffer);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.DepthAttachment, OpenGlApi.Texture2D, _shadowStaticDepthTexture, 0);
            var status = api.CheckFramebufferStatus!(OpenGlApi.Framebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
            if (status != OpenGlApi.FramebufferComplete)
            {
                _shadowStaticCacheStatus = $"unavailable: framebuffer status 0x{status:x}";
                DeleteShadowStaticCache(api);
                return;
            }

            _shadowStaticCacheStatus = "ready";
        }

        private void DeleteShadowStaticCache(OpenGlApi api)
        {
            if (_shadowStaticFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _shadowStaticFramebuffer);
            }

            if (_shadowStaticDepthTexture != 0)
            {
                api.DeleteTextures(1, ref _shadowStaticDepthTexture);
            }

            _shadowStaticFramebuffer = 0;
            _shadowStaticDepthTexture = 0;
            Array.Clear(_shadowCascadeStaticValid);
        }

        /// <summary>Copies one cascade tile's depth between the live atlas and the static cache (same size, no
        /// filtering, which ES 3.0 allows for depth), then leaves the live atlas bound for drawing.</summary>
        private void BlitShadowTile(OpenGlApi api, uint source, uint destination, int tileX, int tileY)
        {
            api.BindFramebuffer(OpenGlApi.ReadFramebuffer, source);
            api.BindFramebuffer(OpenGlApi.DrawFramebuffer, destination);
            api.BlitFramebuffer!(
                tileX,
                tileY,
                tileX + _shadowMapSize,
                tileY + _shadowMapSize,
                tileX,
                tileY,
                tileX + _shadowMapSize,
                tileY + _shadowMapSize,
                OpenGlApi.DepthBufferBit,
                (uint)OpenGlApi.Nearest);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _shadowFramebuffer);
        }

        /// <summary>Diagnostics A/B (shadowStaticCache): false redraws every caster on each cascade capture.</summary>
        public void SetShadowStaticCache(bool enabled)
        {
            EnsureUiThread();
            _shadowStaticCacheEnabled = enabled;
            _shadowNeedsCapture = true;
            RequestNextFrameRendering();
        }

        private object DescribeShadowCascades()
        {
            return new
            {
                layout = _shadowActiveCascadeCount,
                cascadeOverride = _shadowCascadeCountOverride,
                captureCadence = _shadowCaptureCadence,
                nearFlexibleRefresh = _shadowNearFlexibleRefresh,
                nearFlexibleCaptures = _shadowNearFlexibleCaptures,
                // AR6: avatar caster draws skipped because a finer captured cascade covers them (lifetime).
                finerCascadeSkip = _shadowFinerCascadeSkip,
                skippedFinerCascade = _shadowSkippedFinerCascadeTotal,
                nearestLooseFlexible = _activeFlexibleMesh is { } flexibleMesh && float.IsFinite(flexibleMesh.NearestLooseFlexibleDistance)
                    ? MathF.Round(flexibleMesh.NearestLooseFlexibleDistance, 1)
                    : (float?)null,
                captured = CapturedShadowCascadeCount(),
                captures = _shadowCascadeCaptureCount,
                extents = _shadowCascadeCapturedExtent.ToArray(),
                dirty = _shadowCascadeDirty.ToArray(),
                atlasSize = _shadowMapSize * 2,
                tapMode = EffectiveShadowTapMode(),
                staticCache = new
                {
                    enabled = _shadowStaticCacheEnabled,
                    status = _shadowStaticCacheStatus,
                    fills = _shadowStaticCacheFills,
                    restores = _shadowStaticCacheRestores,
                    // Bounded static changes: tiles they invalidated / valid tiles they left alone.
                    tileInvalidations = _shadowStaticTileInvalidations,
                    tilesKept = _shadowStaticTilesKept,
                    refillIntervalMs = _shadowStaticRefillIntervalTicks * 1000 / Stopwatch.Frequency,
                    deferredApplies = _shadowStaticDeferredApplies,
                    pendingBounds = _shadowStaticDirtyBounds.Count,
                    marksInstalled = _shadowStaticMarksBySource[0],
                    marksRemoved = _shadowStaticMarksBySource[1],
                    marksAlphaMasked = _shadowStaticMarksBySource[2],
                    fillStaticMsAverage = _shadowStaticCacheFills > 0 ? Math.Round(_shadowFillStaticTicks * 1000.0 / Stopwatch.Frequency / _shadowStaticCacheFills, 2) : 0,
                    fillStaticDrawsAverage = _shadowStaticCacheFills > 0 ? _shadowFillStaticDraws / _shadowStaticCacheFills : 0,
                    fillStaticTrianglesAverage = _shadowStaticCacheFills > 0 ? _shadowFillStaticTriangles / _shadowStaticCacheFills : 0,
                    tileDynamicMsAverage = _shadowTileDynamicCaptures > 0 ? Math.Round(_shadowTileDynamicTicks * 1000.0 / Stopwatch.Frequency / _shadowTileDynamicCaptures, 2) : 0,
                    tileDynamicDrawsAverage = _shadowTileDynamicCaptures > 0 ? _shadowTileDynamicDraws / _shadowTileDynamicCaptures : 0,
                    // Lifetime totals, for windowed A/Bs (diff two snapshots).
                    tileDynamicCaptures = _shadowTileDynamicCaptures,
                    tileDynamicMsTotal = Math.Round(_shadowTileDynamicTicks * 1000.0 / Stopwatch.Frequency, 1),
                    tileDynamicDrawsTotal = _shadowTileDynamicDraws,
                    arenaMultiDraw = _shadowArenaMultiDraw,
                    arenaBatches = _shadowArenaBatches,
                    arenaRanges = _shadowArenaRanges,
                    // Lifetime CPU split of static cell casters over every shadow pass: opaque arena multi-draws
                    // vs masked/blend casters drawn one by one with their textures.
                    arenaMs = Math.Round(_shadowArenaTicks * 1000.0 / Stopwatch.Frequency, 1),
                    deferredMs = Math.Round(_shadowDeferredTicks * 1000.0 / Stopwatch.Frequency, 1),
                    deferredDraws = _shadowDeferredDraws,
                    valid = _shadowCascadeStaticValid.ToArray(),
                },
            };
        }
    }
}
