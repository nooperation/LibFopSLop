using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// GPU time of the main scene pass by what is being drawn (diagnostics, off by default). The stage queries
    /// (<c>gpuStagesAverage</c>) time the scene pass as one number, which says nothing about whether static prims,
    /// tree leaves, avatars or blended faces own it; finding that out meant hiding one class at a time and
    /// comparing runs against thermal drift. Here every draw of a sampled frame is classed into a
    /// <see cref="GpuScenePart"/> and each run of one class gets its own <c>GL_TIME_ELAPSED</c> query, so one
    /// frame yields the whole breakdown. The render thread's own time between the same switch points is kept
    /// beside it: a part whose GPU time is no larger than its CPU time may only be mirroring submission (the GPU
    /// waiting for the next draw), a part with far more GPU than CPU time is real GPU work.
    /// See docs/viewer.md ("Scene pass GPU split").
    /// </summary>
    public sealed partial class WorldViewport
    {
        /// <summary>What a stretch of the main scene pass draws.</summary>
        internal enum GpuScenePart
        {
            /// <summary>
            /// Everything not classed below: pass setup, the batch scans (culling and list building), sorting, glow,
            /// land owners, occlusion queries. Mostly CPU time.
            /// </summary>
            Other,

            /// <summary>Depth pre-pass of opaque static batches.</summary>
            StaticDepth,

            /// <summary>Depth pre-pass of alpha-masked static batches.</summary>
            MaskedDepth,

            /// <summary>Colour pass of opaque static (world-space) batches.</summary>
            StaticOpaque,

            /// <summary>Colour pass of alpha-masked static batches: tree leaves, fences, plant cards.</summary>
            StaticMasked,

            Terrain,

            /// <summary>Opaque and masked batches with a model transform: moving prims and flexible objects.</summary>
            DynamicOpaque,

            /// <summary>The own avatar's opaque and masked batches.</summary>
            OwnAvatar,

            /// <summary>Remote avatars' opaque and masked batches, attachments included.</summary>
            RemoteAvatars,

            /// <summary>Avatar impostor cards.</summary>
            Cards,

            /// <summary>Blended batches that are not on an avatar.</summary>
            Blend,

            /// <summary>Blended batches on avatars (hair, alpha attachments), every pass of them.</summary>
            AvatarBlend,

            /// <summary>The water plane, its refraction copy and the exclusion mask.</summary>
            Water,

            Particles,

            /// <summary>The sky and stars when the scene pass draws them after the opaque geometry (late sky).</summary>
            Sky,
        }

        private const int GpuScenePartCount = (int)GpuScenePart.Sky + 1;
        private bool _lateSkyEnabled = Environment.GetEnvironmentVariable("LIBFOPSLOP_LATE_SKY") != "0";
        private bool _lateSkyPending;
        private Vector3 _lateSkyUp = Vector3.UnitY;
        private float _lateSkyAspect = 1f;
        private int _skyDepthLocation = -1;
        private long _lateSkyDraws;

        /// <summary>
        /// Diagnostics (<c>lateSky</c> action, <c>LIBFOPSLOP_LATE_SKY=0</c>): false draws the sky first over the
        /// whole target as before, true (default) after the main view's opaque geometry with the depth test on.
        /// </summary>
        internal void SetLateSky(bool enabled)
        {
            _lateSkyEnabled = enabled;
            RequestNextFrameRendering();
        }

        // Without the depth uniform the sky triangle would sit at mid depth and cover the far half of the scene.
        private bool LateSkyWanted => _lateSkyEnabled && _wireframeFrame == false && _skyDepthLocation >= 0;

        internal object LateSkyDiagnostics => new { enabled = _lateSkyEnabled, draws = Interlocked.Read(ref _lateSkyDraws) };

        /// <summary>
        /// The frame's sky, inside the main scene pass: every opaque batch has written depth, so the sky shader
        /// (atmosphere, clouds, sun and moon) runs only where nothing covers it instead of on every pixel of the
        /// target. The result is the same image: opaque draws do not blend with what is under them, and everything
        /// that does (impostor cards, water, blended faces, glow) is drawn after this.
        /// </summary>
        private void DrawLateSky(OpenGlApi api, Vector3 eye, Vector3 forward)
        {
            _lateSkyPending = false;
            SetGpuScenePart(api, GpuScenePart.Sky);
            DrawSky(api, eye, eye + forward, _lateSkyUp, _lateSkyAspect, _currentFieldOfView, depthTested: true);
            Interlocked.Increment(ref _lateSkyDraws);
            // Back to what the scene pass expects; the sky bound its own textures on the material units.
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
            api.DepthMask(true);
            api.Enable(OpenGlApi.DepthTest);
            SetCullFace(api, true);
            api.Disable(OpenGlApi.Blend);
            InvalidateMaterialTextureBindings();
            InvalidateBlendStateCache();
            SetGpuScenePart(api, GpuScenePart.Other);
        }

        /// <summary>
        /// The frame ends without a scene pass (no geometry is built yet, or the settling cover is up), so nothing
        /// will draw the late sky. Draws it the way the frame did when the sky came first: over the cleared target,
        /// without a depth test. Uploads ran since the target was bound, so it is bound again.
        /// </summary>
        private void DrawSkyWithoutScene(OpenGlApi api, int renderFramebuffer, int pixelWidth, int pixelHeight, Vector3 eye, Vector3 focus)
        {
            if (_lateSkyPending == false)
            {
                return;
            }

            _lateSkyPending = false;
            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)renderFramebuffer));
            api.Viewport(0, 0, pixelWidth, pixelHeight);
            for (var skyRepeat = 0; skyRepeat < _gpuStressRepeat; skyRepeat++)
            {
                DrawSky(api, eye, focus, _lateSkyUp, _lateSkyAspect, _currentFieldOfView);
            }

            Interlocked.Increment(ref _lateSkyDraws);
        }

        private const int GpuSplitQueryCount = 1024;
        private const int GpuSplitFrameSlots = 8;
        private const int DefaultGpuSplitEvery = 4;

        private static readonly string[] s_gpuScenePartNames = Enum.GetNames<GpuScenePart>();

        private readonly uint[] _gpuSplitQueries = new uint[GpuSplitQueryCount];
        private readonly bool[] _gpuSplitQueryPending = new bool[GpuSplitQueryCount];
        private readonly byte[] _gpuSplitQueryPart = new byte[GpuSplitQueryCount];
        private readonly byte[] _gpuSplitQuerySlot = new byte[GpuSplitQueryCount];
        private readonly double[] _gpuSplitSlotMilliseconds = new double[GpuSplitFrameSlots * GpuScenePartCount];
        private readonly int[] _gpuSplitSlotSegments = new int[GpuSplitFrameSlots * GpuScenePartCount];
        private readonly long[] _gpuSplitSlotCpuTicks = new long[GpuSplitFrameSlots * GpuScenePartCount];
        private readonly int[] _gpuSplitSlotOutstanding = new int[GpuSplitFrameSlots];
        private readonly bool[] _gpuSplitSlotOpen = new bool[GpuSplitFrameSlots];
        private readonly bool[] _gpuSplitSlotDiscard = new bool[GpuSplitFrameSlots];
        private readonly double[] _gpuSplitTotals = new double[GpuScenePartCount];
        private readonly long[] _gpuSplitSegments = new long[GpuScenePartCount];
        private readonly long[] _gpuSplitCpuTicks = new long[GpuScenePartCount];
        private readonly long[] _gpuSplitSlotQueryTicks = new long[GpuSplitFrameSlots];
        private long _gpuSplitQueryTicks;
        private long _gpuSplitPartStart;
        private bool _gpuSplitRequested = Environment.GetEnvironmentVariable("LIBFOPSLOP_GPU_SCENE_SPLIT") == "1";
        private int _gpuSplitEvery = DefaultGpuSplitEvery;
        private bool _gpuSplitCreated;
        private string _gpuSplitState = "off";
        private int _gpuSplitPendingCount;
        private int _gpuSplitNextQuery;
        private int _gpuSplitFrameCounter;
        private int _gpuSplitSlot;

        // True for the whole render callback of a sampled frame: stage and whole-frame timer queries stay off,
        // because queries of one target cannot nest.
        private bool _gpuSplitFrame;

        // True between BeginGpuSceneSplit and EndGpuSceneSplit, where draws are classed.
        private bool _gpuSplitScope;
        private int _gpuSplitActivePart = -1;
        private long _gpuSplitFrames;
        private long _gpuSplitDroppedFrames;

        /// <summary>
        /// Turns the scene split on or off. <paramref name="every"/> samples one frame in that many (1 = every
        /// frame); the frames in between keep the stage queries and the GPU-driven dynamic resolution alive.
        /// </summary>
        public void SetGpuSceneSplit(bool enabled, int every = 0)
        {
            EnsureUiThread();
            _gpuSplitRequested = enabled;
            if (every > 0)
            {
                _gpuSplitEvery = Math.Clamp(every, 1, 240);
            }

            ResetGpuSceneSplit();
            RequestNextFrameRendering();
        }

        /// <summary>Starts a new averaging window (also done by <c>resetPerformance</c>).</summary>
        internal void ResetGpuSceneSplit()
        {
            Array.Clear(_gpuSplitTotals);
            Array.Clear(_gpuSplitSegments);
            Array.Clear(_gpuSplitCpuTicks);
            _gpuSplitQueryTicks = 0;
            _gpuSplitFrames = 0;
            _gpuSplitDroppedFrames = 0;
            // Frames still waiting for results belong to the old window.
            for (var slot = 0; slot < GpuSplitFrameSlots; slot++)
            {
                _gpuSplitSlotDiscard[slot] = _gpuSplitSlotOutstanding[slot] > 0 || _gpuSplitSlotOpen[slot];
            }
        }

        /// <summary>
        /// Mean GPU milliseconds per sampled frame for each part of the main scene pass since the last reset, with
        /// its share of the pass and the number of query segments (runs of one class) it took.
        /// </summary>
        internal object GpuSceneSplitDiagnostics
        {
            get
            {
                var frames = _gpuSplitFrames;
                var total = 0.0;
                var cpuTotal = 0L;
                for (var part = 0; part < GpuScenePartCount; part++)
                {
                    total += _gpuSplitTotals[part];
                    cpuTotal += _gpuSplitCpuTicks[part];
                }

                var ticksToMilliseconds = 1000.0 / Stopwatch.Frequency;

                var parts = new List<object>(GpuScenePartCount);
                for (var part = 0; part < GpuScenePartCount; part++)
                {
                    if (_gpuSplitSegments[part] == 0)
                    {
                        continue;
                    }

                    parts.Add(new
                    {
                        part = s_gpuScenePartNames[part],
                        milliseconds = frames == 0 ? 0 : Math.Round(_gpuSplitTotals[part] / frames, 3),
                        share = total <= 0 ? 0 : Math.Round(_gpuSplitTotals[part] / total, 3),
                        cpuMilliseconds = frames == 0 ? 0 : Math.Round(_gpuSplitCpuTicks[part] * ticksToMilliseconds / frames, 3),
                        segments = frames == 0 ? 0 : Math.Round(_gpuSplitSegments[part] / (double)frames, 1),
                    });
                }

                return new
                {
                    enabled = _gpuSplitRequested,
                    state = _gpuSplitState,
                    every = _gpuSplitEvery,
                    frames,
                    droppedFrames = _gpuSplitDroppedFrames,
                    sceneMilliseconds = frames == 0 ? 0 : Math.Round(total / frames, 3),
                    sceneCpuMilliseconds = frames == 0 ? 0 : Math.Round(cpuTotal * ticksToMilliseconds / frames, 3),
                    // Render-thread time inside the timer query calls of a sampled frame: the split's own cost.
                    queryCpuMilliseconds = frames == 0 ? 0 : Math.Round(_gpuSplitQueryTicks * ticksToMilliseconds / frames, 3),
                    stressRepeat = _gpuStressRepeat,
                    ballastDraws = _gpuBallastDraws,
                    parts,
                };
            }
        }

        /// <summary>
        /// Start of a render callback: creates or deletes the query pool as requested, collects finished queries
        /// and decides whether this frame is sampled. Never waits for the GPU.
        /// </summary>
        private void PrepareGpuSceneSplitFrame(OpenGlApi api)
        {
            _gpuSplitFrame = false;
            if (_gpuSplitRequested == false)
            {
                if (_gpuSplitCreated == true)
                {
                    DeleteGpuSceneSplitQueries(api);
                    _gpuSplitState = "off";
                }

                return;
            }

            if (_gpuSplitCreated == false && CreateGpuSceneSplitQueries(api) == false)
            {
                return;
            }

            CollectGpuSceneSplitResults(api);
            if (_snapshotFrame == true || ++_gpuSplitFrameCounter < _gpuSplitEvery)
            {
                return;
            }

            _gpuSplitFrameCounter = 0;
            var slot = (_gpuSplitSlot + 1) % GpuSplitFrameSlots;
            if (_gpuSplitSlotOutstanding[slot] > 0)
            {
                // The GPU is a whole ring of sampled frames behind: skip rather than wait.
                _gpuSplitDroppedFrames++;
                return;
            }

            if (api.GetIntegerv is { } getIntegerv)
            {
                // Reading the flag clears it; a disjoint event (clock change, power state) voids what is in flight.
                getIntegerv(OpenGlApi.GpuDisjoint, out var disjoint);
                if (disjoint != 0)
                {
                    for (var index = 0; index < GpuSplitFrameSlots; index++)
                    {
                        _gpuSplitSlotDiscard[index] |= _gpuSplitSlotOutstanding[index] > 0;
                    }
                }
            }

            _gpuSplitSlot = slot;
            Array.Clear(_gpuSplitSlotMilliseconds, slot * GpuScenePartCount, GpuScenePartCount);
            Array.Clear(_gpuSplitSlotSegments, slot * GpuScenePartCount, GpuScenePartCount);
            Array.Clear(_gpuSplitSlotCpuTicks, slot * GpuScenePartCount, GpuScenePartCount);
            _gpuSplitSlotQueryTicks[slot] = 0;
            _gpuSplitSlotDiscard[slot] = false;
            _gpuSplitSlotOpen[slot] = true;
            _gpuSplitFrame = true;
        }

        private bool CreateGpuSceneSplitQueries(OpenGlApi api)
        {
            if (api.QueryGen is null
                || api.QueryDelete is null
                || api.QueryBegin is null
                || api.QueryEnd is null
                || api.QueryResultRead is null
                || _gpuTimingExtensions.Contains("EXT_disjoint_timer_query", StringComparison.Ordinal) == false)
            {
                _gpuSplitState = "unsupported (no timer queries)";
                return false;
            }

            try
            {
                for (var index = 0; index < GpuSplitQueryCount; index++)
                {
                    api.QueryGen(1, out _gpuSplitQueries[index]);
                }
            }
            catch (Exception exception) when (exception is NotSupportedException or EntryPointNotFoundException)
            {
                DeleteGpuSceneSplitQueries(api);
                _gpuSplitState = "unsupported (" + exception.GetType().Name + ")";
                return false;
            }

            _gpuSplitCreated = true;
            _gpuSplitState = "on";
            _gpuSplitFrameCounter = 0;
            return true;
        }

        private void DeleteGpuSceneSplitQueries(OpenGlApi api)
        {
            if (_gpuSplitActivePart >= 0)
            {
                api.QueryEnd?.Invoke(OpenGlApi.TimeElapsed);
                _gpuSplitActivePart = -1;
            }

            _gpuSplitScope = false;
            _gpuSplitFrame = false;
            _gpuSplitCreated = false;
            _gpuSplitPendingCount = 0;
            _gpuSplitNextQuery = 0;
            Array.Clear(_gpuSplitQueryPending);
            Array.Clear(_gpuSplitSlotOutstanding);
            Array.Clear(_gpuSplitSlotOpen);
            if (api.QueryDelete is null)
            {
                return;
            }

            for (var index = 0; index < GpuSplitQueryCount; index++)
            {
                if (_gpuSplitQueries[index] != 0)
                {
                    api.QueryDelete(1, ref _gpuSplitQueries[index]);
                    _gpuSplitQueries[index] = 0;
                }
            }
        }

        /// <summary>The GL context is gone and its query objects with it: forget them without GL calls.</summary>
        private void ForgetGpuSceneSplitQueries()
        {
            _gpuSplitActivePart = -1;
            _gpuSplitScope = false;
            _gpuSplitFrame = false;
            _gpuSplitCreated = false;
            _gpuSplitPendingCount = 0;
            _gpuSplitNextQuery = 0;
            Array.Clear(_gpuSplitQueries);
            Array.Clear(_gpuSplitQueryPending);
            Array.Clear(_gpuSplitSlotOutstanding);
            Array.Clear(_gpuSplitSlotOpen);
        }

        private void CollectGpuSceneSplitResults(OpenGlApi api)
        {
            if (_gpuSplitPendingCount == 0)
            {
                return;
            }

            var read = api.QueryResultRead!;
            for (var index = 0; index < GpuSplitQueryCount; index++)
            {
                if (_gpuSplitQueryPending[index] == false)
                {
                    continue;
                }

                read(_gpuSplitQueries[index], OpenGlApi.QueryResultAvailable, out var available);
                if (available == 0)
                {
                    continue;
                }

                read(_gpuSplitQueries[index], OpenGlApi.QueryResult, out var nanoseconds);
                _gpuSplitQueryPending[index] = false;
                _gpuSplitPendingCount--;
                var slot = _gpuSplitQuerySlot[index];
                var cell = (slot * GpuScenePartCount) + _gpuSplitQueryPart[index];
                _gpuSplitSlotMilliseconds[cell] += nanoseconds / 1_000_000.0;
                _gpuSplitSlotSegments[cell]++;
                if (--_gpuSplitSlotOutstanding[slot] == 0 && _gpuSplitSlotOpen[slot] == false)
                {
                    CompleteGpuSceneSplitSlot(slot);
                }
            }
        }

        /// <summary>A sampled frame whose queries have all reported joins the window, whole or not at all.</summary>
        private void CompleteGpuSceneSplitSlot(int slot)
        {
            if (_gpuSplitSlotDiscard[slot] == true)
            {
                _gpuSplitSlotDiscard[slot] = false;
                return;
            }

            var first = slot * GpuScenePartCount;
            for (var part = 0; part < GpuScenePartCount; part++)
            {
                _gpuSplitTotals[part] += _gpuSplitSlotMilliseconds[first + part];
                _gpuSplitSegments[part] += _gpuSplitSlotSegments[first + part];
                _gpuSplitCpuTicks[part] += _gpuSplitSlotCpuTicks[first + part];
            }

            _gpuSplitQueryTicks += _gpuSplitSlotQueryTicks[slot];
            _gpuSplitFrames++;
        }

        /// <summary>Opens the classed stretch of a sampled frame (the main scene pass).</summary>
        private void BeginGpuSceneSplit(OpenGlApi api)
        {
            if (_gpuSplitFrame == false)
            {
                return;
            }

            _gpuSplitScope = true;
            SwitchGpuScenePart(api, (int)GpuScenePart.Other);
        }

        private void EndGpuSceneSplit(OpenGlApi api)
        {
            if (_gpuSplitScope == false)
            {
                return;
            }

            SwitchGpuScenePart(api, -1);
            _gpuSplitScope = false;
            var slot = _gpuSplitSlot;
            _gpuSplitSlotOpen[slot] = false;
            if (_gpuSplitSlotOutstanding[slot] == 0)
            {
                CompleteGpuSceneSplitSlot(slot);
            }
        }

        /// <summary>Names what the following draws are. Free outside a sampled frame's scene pass.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void SetGpuScenePart(OpenGlApi api, GpuScenePart part)
        {
            if (_gpuSplitScope == true && (int)part != _gpuSplitActivePart)
            {
                SwitchGpuScenePart(api, (int)part);
            }
        }

        /// <summary>Classes a world-program draw by its batch, for <see cref="SetGpuScenePart"/>.</summary>
        private GpuScenePart ClassifyGpuScenePart(WorldDrawBatch batch, SkinPaletteBinding? skin)
        {
            var material = batch.Material;
            if (material.IsWater == true)
            {
                return GpuScenePart.Water;
            }

            var blend = material.AlphaMode == WorldAlphaMode.Blend;
            if (skin is not null)
            {
                return blend ? GpuScenePart.AvatarBlend
                    : ReferenceEquals(skin, _remoteSkin) ? GpuScenePart.RemoteAvatars
                    : GpuScenePart.OwnAvatar;
            }

            if (blend == true)
            {
                return GpuScenePart.Blend;
            }

            if (batch.IsTerrain == true)
            {
                return GpuScenePart.Terrain;
            }

            if (batch.ModelObjectId != Guid.Empty || batch.RenderShift != System.Numerics.Vector3.Zero)
            {
                return GpuScenePart.DynamicOpaque;
            }

            return material.AlphaMode == WorldAlphaMode.Mask ? GpuScenePart.StaticMasked : GpuScenePart.StaticOpaque;
        }

        private void SwitchGpuScenePart(OpenGlApi api, int part)
        {
            // The query calls themselves are not free under ANGLE (about 0.2-0.3 ms a switch on D3D11), so the
            // render thread's time is taken up to this point and resumes after them; what they cost is reported
            // on its own as queryCpuMilliseconds.
            var now = Stopwatch.GetTimestamp();
            if (_gpuSplitActivePart >= 0)
            {
                _gpuSplitSlotCpuTicks[(_gpuSplitSlot * GpuScenePartCount) + _gpuSplitActivePart] += now - _gpuSplitPartStart;
                api.QueryEnd!(OpenGlApi.TimeElapsed);
                _gpuSplitActivePart = -1;
            }

            if (part >= 0)
            {
                BeginGpuScenePartQuery(api, part);
            }

            _gpuSplitPartStart = Stopwatch.GetTimestamp();
            _gpuSplitSlotQueryTicks[_gpuSplitSlot] += _gpuSplitPartStart - now;
        }

        private void BeginGpuScenePartQuery(OpenGlApi api, int part)
        {
            var slot = _gpuSplitSlot;
            var index = _gpuSplitNextQuery;
            if (_gpuSplitQueryPending[index] == true)
            {
                // Out of query objects (more class changes in flight than the pool holds): the rest of this frame
                // goes untimed and the frame is left out of the averages.
                if (_gpuSplitSlotDiscard[slot] == false)
                {
                    _gpuSplitSlotDiscard[slot] = true;
                    _gpuSplitDroppedFrames++;
                }

                return;
            }

            _gpuSplitNextQuery = (index + 1) % GpuSplitQueryCount;
            _gpuSplitQueryPending[index] = true;
            _gpuSplitQueryPart[index] = (byte)part;
            _gpuSplitQuerySlot[index] = (byte)slot;
            _gpuSplitPendingCount++;
            _gpuSplitSlotOutstanding[slot]++;
            api.QueryBegin!(OpenGlApi.TimeElapsed, _gpuSplitQueries[index]);
            _gpuSplitActivePart = part;
        }
    }
}
