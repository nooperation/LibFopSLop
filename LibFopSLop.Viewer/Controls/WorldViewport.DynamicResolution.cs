using System.Diagnostics;
using System.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// GPU-aware dynamic render resolution. While dynamic resolution is active and EXT_disjoint_timer_query is
    /// available, one GL_TIME_ELAPSED query brackets each render callback. The queries form a ring of
    /// <see cref="DynamicGpuQueryCount"/>; a slot is read only when it comes round again (three frames later),
    /// after an availability check, so the render thread never waits on the GPU. If the oldest slot is still
    /// in flight, that frame goes untimed instead of stalling. GL_GPU_DISJOINT_EXT invalidates in-flight results.
    /// When the per-stage <c>gpuTiming</c> diagnostics are on they own GL_TIME_ELAPSED (timer queries cannot
    /// nest), so the controller is fed the per-frame sum of the stage results instead.
    /// <para>
    /// Scale application: the scene target is reallocated at the new size whenever the scale changes (the post
    /// chain samples the whole scene texture, so rendering into a sub-rectangle of a max-size target would need UV
    /// rescaling in every post shader). To bound that cost the controller quantizes scales to 0.05 levels, steps at
    /// most one level per 250 ms going down and one per second going up, and holds steady inside its hysteresis
    /// band, so reallocation happens only on level changes and never in steady state.
    /// </para>
    /// </summary>
    public partial class WorldViewport
    {
        private const int DynamicGpuQueryCount = 4;

        private readonly DynamicResolutionController _dynamicResolution = new();

        // With the setting off lite mode still needs to know whether the frame fits: same measurements, one fixed scale
        private readonly DynamicResolutionController _fixedResolution = new() { MinimumScale = 1.0 };
        private readonly uint[] _dynamicGpuQueries = new uint[DynamicGpuQueryCount];
        private readonly bool[] _dynamicGpuQueryPending = new bool[DynamicGpuQueryCount];
        private int _dynamicGpuQuerySlot;
        private bool _dynamicGpuQueryActive;
        private bool _dynamicGpuQueriesCreated;
        private bool _dynamicGpuQueriesFailed;
        // Results to drop after a disjoint event: every query in flight at that point is suspect.
        private int _dynamicGpuDiscardResults;
        private double? _dynamicGpuFrameSample;
        private double _dynamicGpuLastFrameMilliseconds = -1;
        private double _dynamicGpuStageAccumulator;
        private int _dynamicGpuStageAccumulatorCount;
        private long _dynamicGpuQueryResults;
        private long _dynamicGpuQuerySkips;
        private long _dynamicGpuDisjointEvents;

        // A chip that says so on every picture (Mali-G710) says nothing: its times are as good as any then.
        private const int DisjointRunIgnored = 30;
        private int _dynamicGpuDisjointRun;
        private double _dynamicLastRenderMilliseconds;
        private bool _dynamicResolutionResetRequested;
        private bool? _dynamicResolutionOverride;
        private bool _dynamicResolutionForceCpu;
        private double _dynamicResolutionTargetFps;
        private string _dynamicGpuSource = "none";

        // Below this nothing makes the picture coarser, except who asks for less
        private const double LeastDensityScale = 0.5;

        /// <summary>
        /// A phone's pixels are too small to tell apart: the world is drawn with at most two for each point of the layout, names and
        /// buttons with all there are. On a Pixel 7 Pro that is 58% of the pixels.
        /// </summary>
        internal static double MaximumPixelsPerPoint { get; set; } = OperatingSystem.IsAndroid() ? 2 : double.PositiveInfinity;

        internal static double LimitPixelsPerPoint(double scale, double pixelsPerPoint, double maximum)
        {
            return pixelsPerPoint <= maximum ? scale : Math.Max(scale * maximum / pixelsPerPoint, Math.Min(scale, LeastDensityScale));
        }

        /// <summary>Dynamic resolution is on: the diagnostics override if set, otherwise the persisted setting.</summary>
        internal bool IsDynamicResolutionActive => _dynamicResolutionOverride ?? DynamicRenderResolution;

        /// <summary>Lite mode's detail level follows the frame's cost, also at a fixed resolution.</summary>
        private bool MeasuresFrameCost => IsDynamicResolutionActive == true || _liteMode == true;

        internal object DynamicResolutionDiagnostics => new
        {
            active = IsDynamicResolutionActive,
            setting = DynamicRenderResolution,
            overrideEnabled = _dynamicResolutionOverride,
            forceCpu = _dynamicResolutionForceCpu,
            targetFps = _dynamicResolutionTargetFps > 0 ? _dynamicResolutionTargetFps : (double?)null,
            scale = Math.Round(_dynamicResolution.Scale, 3),
            targetScale = Math.Round(_dynamicResolution.TargetScale, 3),
            appliedScale = Math.Round(_dynamicRenderScale, 3),
            mode = _dynamicResolution.Mode.ToString(),
            reason = _dynamicResolution.Reason,
            gpuSource = _dynamicGpuSource,
            budgetMs = Math.Round(_dynamicResolution.BudgetMilliseconds, 2),
            smoothedGpuMs = Math.Round(_dynamicResolution.SmoothedGpuMilliseconds, 2),
            lastGpuFrameMs = _dynamicGpuLastFrameMilliseconds < 0 ? (double?)null : Math.Round(_dynamicGpuLastFrameMilliseconds, 2),
            smoothedCpuRenderMs = Math.Round(_dynamicResolution.SmoothedCpuMilliseconds, 2),
            smoothedStageMs = Math.Round(_dynamicResolution.SmoothedStageMilliseconds, 2),
            smoothedFrameMs = Math.Round(_dynamicFrameMilliseconds, 2),
            gpuSamples = _dynamicResolution.GpuSamples,
            rejectedGpuSamples = _dynamicResolution.RejectedGpuSamples,
            adjustments = _dynamicResolution.Adjustments,
            queryResults = Interlocked.Read(ref _dynamicGpuQueryResults),
            querySkips = Interlocked.Read(ref _dynamicGpuQuerySkips),
            disjointEvents = Interlocked.Read(ref _dynamicGpuDisjointEvents),
            minimumScale = _dynamicResolution.MinimumScale,
            maximumScale = _dynamicResolution.MaximumScale,
            scaleQuantum = _dynamicResolution.ScaleQuantum,
            // What lite mode's detail level is fed from while the setting is off
            fixedScale = IsDynamicResolutionActive == true || _liteMode == false
                ? null
                : new
                {
                    mode = _fixedResolution.Mode.ToString(),
                    reason = _fixedResolution.Reason,
                    budgetMs = Math.Round(_fixedResolution.BudgetMilliseconds, 2),
                    smoothedGpuMs = Math.Round(_fixedResolution.SmoothedGpuMilliseconds, 2),
                    smoothedCpuRenderMs = Math.Round(_fixedResolution.SmoothedCpuMilliseconds, 2),
                    smoothedFrameMs = Math.Round(_fixedResolution.SmoothedFrameMilliseconds, 2),
                    gpuSamples = _fixedResolution.GpuSamples,
                },
        };

        /// <summary>
        /// Session-only dynamic-resolution override for diagnostics (the <c>dynamicResolution</c> input action):
        /// <paramref name="enabled"/> null returns to the persisted setting; <paramref name="forceCpu"/> pins the CPU
        /// heuristic for A/Bs; <paramref name="targetFps"/> &lt;= 0 uses the frame-rate cap (or 60 Hz).
        /// </summary>
        public void SetDynamicResolutionOverride(bool? enabled, bool forceCpu, double targetFps)
        {
            _dynamicResolutionOverride = enabled;
            _dynamicResolutionForceCpu = forceCpu;
            _dynamicResolutionTargetFps = double.IsFinite(targetFps) == true && targetFps > 0 ? Math.Clamp(targetFps, 10, 240) : 0;
            _dynamicResolutionResetRequested = true;
            RequestNextFrameRendering();
        }

        /// <summary>Original CPU-heuristic lowering rule; kept for its tests. See <see cref="DynamicResolutionController.ShouldLowerCpu"/>.</summary>
        internal static bool ShouldLowerDynamicRenderScale(
            double scale,
            double stageMilliseconds,
            double frameMilliseconds,
            double targetMilliseconds)
        {
            return DynamicResolutionController.ShouldLowerCpu(scale, stageMilliseconds, frameMilliseconds, targetMilliseconds);
        }

        /// <summary>Original CPU-heuristic raising rule. See <see cref="DynamicResolutionController.ShouldRaiseCpu"/>.</summary>
        internal static bool ShouldRaiseDynamicRenderScale(double scale, double stageMilliseconds, double targetMilliseconds)
        {
            return DynamicResolutionController.ShouldRaiseCpu(scale, stageMilliseconds, targetMilliseconds);
        }

        /// <summary>
        /// Feeds the controller once per frame (before the scene target is sized) and applies its scale. Skipped
        /// while settling or unfocused, like the original heuristic.
        /// </summary>
        private void AdaptDynamicRenderScale(float frameDelta, long frameTimestamp)
        {
            if (_dynamicResolutionResetRequested == true)
            {
                _dynamicResolutionResetRequested = false;
                _dynamicResolution.Reset();
                _fixedResolution.Reset();
            }

            var isActive = IsDynamicResolutionActive;
            if (isActive == false)
            {
                _dynamicRenderScale = 1.0;
                _dynamicFrameMilliseconds = 0;
                _dynamicStageMilliseconds = 0;
                if (_dynamicResolution.Mode != DynamicResolutionMode.Idle)
                {
                    _dynamicResolution.Reset();
                }
            }

            if (isActive == true || _liteMode == false)
            {
                if (_fixedResolution.Mode != DynamicResolutionMode.Idle)
                {
                    _fixedResolution.Reset();
                }
            }

            if (MeasuresFrameCost == false)
            {
                ResetLiteDetail();
                return;
            }

            if (frameDelta <= 0 || IsSettling == true)
            {
                return;
            }

            if (_framesRest)
            {
                // The rate is held down on purpose. It says nothing about the frames to come when the camera moves
                _slowRestingFrames = CountSlowRestingFrames(_slowRestingFrames, frameDelta, _restingFrameRate);
                _restEndedAt = double.NaN;
            }
            else
            {
                _slowRestingFrames = 0;
                if (_levelsBeforeRest is not null && double.IsNaN(_restEndedAt))
                {
                    _restEndedAt = frameTimestamp / (double)Stopwatch.Frequency;
                }
            }

            var recovers = _framesRest && _slowRestingFrames < SlowRestingFramesJudged;

            var topLevel = global::Avalonia.Controls.TopLevel.GetTopLevel(this);
            if (topLevel is global::Avalonia.Controls.Window window && window.IsActive == false)
            {
                return;
            }

            var targetMilliseconds = _dynamicResolutionTargetFps > 0
                ? 1000.0 / _dynamicResolutionTargetFps
                : MaximumFrameRate > 0 ? 1000.0 / MaximumFrameRate : 1000.0 / 60.0;
            // Previous frame's CPU stages: _stageTimings is reset later in this callback.
            var stageMilliseconds =
                _stageTimings.SkyMilliseconds
                + _stageTimings.MeshUploadMilliseconds
                + _stageTimings.TextureUploadMilliseconds
                + _stageTimings.ProbeCaptureMilliseconds
                + _stageTimings.ShadowMilliseconds
                + _stageTimings.SpotShadowMilliseconds
                + _stageTimings.MirrorMilliseconds
                + _stageTimings.SceneMilliseconds
                + _stageTimings.ParticleMilliseconds
                + _stageTimings.PostMilliseconds
                + _stageTimings.HudMilliseconds;
            var gpuAvailable = _dynamicResolutionForceCpu == false
                && (string.Equals(_dynamicGpuSource, "frame-queries", StringComparison.Ordinal) == true
                    || string.Equals(_dynamicGpuSource, "stage-queries", StringComparison.Ordinal) == true);
            var controller = isActive ? _dynamicResolution : _fixedResolution;
            if (recovers)
            {
                var isReduced = controller.Scale < controller.MaximumScale || _liteDetailController.Detail < 1.0;
                if (MayRecoverAtRest(gpuAvailable, _dynamicGpuFrameSample, _dynamicLastRenderMilliseconds, targetMilliseconds, isReduced) == false)
                {
                    return;
                }

                _levelsBeforeRest ??= (controller.Scale, _liteDetailController.Detail);
            }

            var sample = new DynamicResolutionSample(
                frameTimestamp / (double)Stopwatch.Frequency,
                targetMilliseconds,
                gpuAvailable,
                _dynamicGpuFrameSample,
                _dynamicLastRenderMilliseconds,
                stageMilliseconds,
                recovers ? targetMilliseconds : frameDelta * 1000.0);
            var scaleBefore = controller.Scale;
            var detailBefore = _liteDetailController.Detail;
            var changed = controller.Update(sample);
            AdaptLiteDetail(controller, sample.TimeSeconds, targetMilliseconds);
            if (_framesRest == false && _levelsBeforeRest is { } levels)
            {
                if (sample.TimeSeconds - _restEndedAt > ReturnToLevelsSeconds)
                {
                    _levelsBeforeRest = null;
                }
                else if (controller.Scale < scaleBefore || _liteDetailController.Detail < detailBefore)
                {
                    controller.DropTo(sample.TimeSeconds, levels.Scale);
                    _liteDetailController.DropTo(sample.TimeSeconds, levels.Detail);
                    _levelsBeforeRest = null;
                }
            }

            if (isActive == false)
            {
                return;
            }

            _dynamicRenderScale = _dynamicResolution.Scale;
            _dynamicFrameMilliseconds = _dynamicResolution.SmoothedFrameMilliseconds;
            _dynamicStageMilliseconds = _dynamicResolution.SmoothedStageMilliseconds;
            if (changed == true)
            {
                Interlocked.Increment(ref _dynamicScaleAdjustments);
                RequestNextFrameRendering();
            }
        }

        /// <summary>
        /// Called at the start of each render callback, after the GPU-timing toggle is applied. Collects the oldest
        /// ring slot's result if it is ready and starts this frame's query; never waits for the GPU.
        /// </summary>
        private void BeginDynamicResolutionGpuFrame(OpenGlApi api)
        {
            _dynamicGpuFrameSample = null;
            var stageSum = _dynamicGpuStageAccumulator;
            var stageCount = _dynamicGpuStageAccumulatorCount;
            _dynamicGpuStageAccumulator = 0;
            _dynamicGpuStageAccumulatorCount = 0;
            if ((MeasuresFrameCost == false && FrameWork.Listener is null) || _dynamicResolutionForceCpu == true)
            {
                ReleaseDynamicResolutionGpuQueries(api);
                _dynamicGpuSource = _dynamicResolutionForceCpu == true ? "forced-cpu" : "none";
                return;
            }

            if (_gpuTimingSupported == true)
            {
                // The stage diagnostics own GL_TIME_ELAPSED; queries of one target cannot nest.
                ReleaseDynamicResolutionGpuQueries(api);
                _dynamicGpuSource = "stage-queries";
                if (stageCount > 0)
                {
                    _dynamicGpuFrameSample = stageSum;
                    _dynamicGpuLastFrameMilliseconds = stageSum;
                }

                return;
            }

            if (_gpuSplitFrame == true)
            {
                // A frame sampled by the scene split owns GL_TIME_ELAPSED: it goes untimed here.
                return;
            }

            if (EnsureDynamicResolutionGpuQueries(api) == false)
            {
                _dynamicGpuSource = "unsupported";
                return;
            }

            _dynamicGpuSource = "frame-queries";
            if (api.GetIntegerv is { } getIntegerv)
            {
                getIntegerv(OpenGlApi.GpuDisjoint, out var disjoint);
                if (disjoint == 0)
                {
                    _dynamicGpuDisjointRun = 0;
                }
                else
                {
                    Interlocked.Increment(ref _dynamicGpuDisjointEvents);
                    if (_dynamicGpuDisjointRun < DisjointRunIgnored)
                    {
                        _dynamicGpuDisjointRun++;
                        _dynamicGpuDiscardResults = DynamicGpuQueryCount;
                    }
                }
            }

            var slot = _dynamicGpuQuerySlot;
            var query = _dynamicGpuQueries[slot];
            if (_dynamicGpuQueryPending[slot] == true)
            {
                api.QueryResultRead!(query, OpenGlApi.QueryResultAvailable, out var available);
                if (available == 0)
                {
                    // The GPU is more than a ring behind: leave this frame untimed rather than stall.
                    Interlocked.Increment(ref _dynamicGpuQuerySkips);
                    return;
                }

                api.QueryResultRead!(query, OpenGlApi.QueryResult, out var nanoseconds);
                _dynamicGpuQueryPending[slot] = false;
                if (_dynamicGpuDiscardResults > 0)
                {
                    _dynamicGpuDiscardResults--;
                }
                else
                {
                    var milliseconds = nanoseconds / 1_000_000.0;
                    _dynamicGpuFrameSample = milliseconds;
                    _dynamicGpuLastFrameMilliseconds = milliseconds;
                    Interlocked.Increment(ref _dynamicGpuQueryResults);
                }
            }

            api.QueryBegin!(OpenGlApi.TimeElapsed, query);
            _dynamicGpuQueryPending[slot] = true;
            _dynamicGpuQueryActive = true;
            _dynamicGpuQuerySlot = (slot + 1) % DynamicGpuQueryCount;
        }

        /// <summary>Ends the whole-frame query started by <see cref="BeginDynamicResolutionGpuFrame"/>.</summary>
        private void EndDynamicResolutionGpuFrame()
        {
            if (_dynamicGpuQueryActive == false)
            {
                return;
            }

            _dynamicGpuQueryActive = false;
            _api?.QueryEnd?.Invoke(OpenGlApi.TimeElapsed);
        }

        private bool EnsureDynamicResolutionGpuQueries(OpenGlApi api)
        {
            if (_dynamicGpuQueriesCreated == true)
            {
                return true;
            }

            if (_dynamicGpuQueriesFailed == true
                || api.QueryGen is null
                || api.QueryDelete is null
                || api.QueryBegin is null
                || api.QueryEnd is null
                || api.QueryResultRead is null
                || _gpuTimingExtensions.Contains("EXT_disjoint_timer_query", StringComparison.Ordinal) == false)
            {
                return false;
            }

            try
            {
                for (var index = 0; index < _dynamicGpuQueries.Length; index++)
                {
                    api.QueryGen!(1, out var query);
                    _dynamicGpuQueries[index] = query;
                    _dynamicGpuQueryPending[index] = false;
                }
            }
            catch (Exception exception) when (exception is NotSupportedException or EntryPointNotFoundException)
            {
                ReleaseDynamicResolutionGpuQueries(api);
                _dynamicGpuQueriesFailed = true;
                return false;
            }

            if (Array.IndexOf(_dynamicGpuQueries, 0u) >= 0)
            {
                ReleaseDynamicResolutionGpuQueries(api);
                _dynamicGpuQueriesFailed = true;
                return false;
            }

            _dynamicGpuQueriesCreated = true;
            _dynamicGpuQuerySlot = 0;
            _dynamicGpuDiscardResults = 0;
            if (api.GetIntegerv is { } getIntegerv)
            {
                // Clear any disjoint flag left over from before the ring existed.
                getIntegerv(OpenGlApi.GpuDisjoint, out _);
            }

            return true;
        }

        private void ReleaseDynamicResolutionGpuQueries(OpenGlApi api)
        {
            if (_dynamicGpuQueryActive == true)
            {
                _dynamicGpuQueryActive = false;
                api.QueryEnd?.Invoke(OpenGlApi.TimeElapsed);
            }

            Array.Clear(_dynamicGpuQueryPending);
            _dynamicGpuQueriesCreated = false;
            if (api.QueryDelete is null)
            {
                Array.Clear(_dynamicGpuQueries);
                return;
            }

            for (var index = 0; index < _dynamicGpuQueries.Length; index++)
            {
                if (_dynamicGpuQueries[index] == 0)
                {
                    continue;
                }

                var query = _dynamicGpuQueries[index];
                api.QueryDelete(1, ref query);
                _dynamicGpuQueries[index] = 0;
            }
        }
    }
}
