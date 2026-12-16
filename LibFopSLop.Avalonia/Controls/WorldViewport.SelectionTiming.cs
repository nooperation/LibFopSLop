using System.Diagnostics;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Selection stall attribution and overlay program warm-up.
    /// <para>
    /// The first in-world selection of a session showed one long frame interval while that frame's render
    /// callback stayed short, so the time went to UI-thread work around the render (input handling, layout,
    /// first-use costs) or to a lazy shader compile. <see cref="SelectionTimingDiagnostics"/> splits every
    /// selection change into input, gap and render stages; it costs a few Stopwatch reads per click.
    /// </para>
    /// <para>
    /// ANGLE's D3D11 backend finishes a program's HLSL executables lazily, at the first draw that uses it
    /// with a given vertex input layout and render-target format. The selection, manipulator, beam,
    /// viewer-effect and rectangle overlay programs are otherwise first drawn on the first selection, so
    /// one degenerate (zero-area) draw per program on the first full frame moves that compile up front.
    /// </para>
    /// </summary>
    public sealed partial class WorldViewport
    {
        private const int SelectionTimingCapacity = 16;

        private readonly WorldSelectionTimingRing _selectionTimingRing = new(SelectionTimingCapacity);
        // Input-handler window (0 = no pointer handler is running).
        private long _selectionTimingInputStart;
        private long _selectionTimingFocusTicks;
        private long _selectionTimingPickTicks;
        private int _selectionTimingPickCount;
        private long _selectionTimingCommitTicks;
        private long _selectionTimingEventTicks;
        private bool _selectionTimingChanged;
        private TimeSpan _selectionTimingJitStart;
        private long _selectionTimingJitMethodsStart;
        private long _selectionTimingAllocatedStart;
        private int _selectionTimingGcStart;
        private int _selectionTimingGen2Start;
        private TimeSpan _selectionTimingGcPauseStart;
        // A selection change waiting for its first two frames.
        private WorldSelectionTimingSample? _selectionTimingPending;
        private int _selectionTimingFramesSeen;
        private bool _selectionTimingFrameActive;
        private TimeSpan _selectionTimingFrameJitStart;
        private bool _selectionTimingLayoutSubscribed;
        // Per-frame overlay measurements (always on; two timestamps per frame).
        private long _selectionTimingHighlightBuildTicks;
        private double _overlayBlockMilliseconds;
        private double _lastHighlightBuildMilliseconds = -1;
        // Overlay program warm-up, once per GL context.
        private bool _overlayProgramsWarmed;
        private bool _hudOverlayProgramsWarmed;
        private double _overlayWarmupMilliseconds = -1;
        private double _hudOverlayWarmupMilliseconds = -1;
        private int _overlayWarmupDraws;

        /// <summary>LIBFOPSLOP_OVERLAY_WARMUP=0 disables the warm-up for live A/B runs.</summary>
        private static readonly bool OverlayWarmupEnabled = string.Equals(
            Environment.GetEnvironmentVariable("LIBFOPSLOP_OVERLAY_WARMUP"),
            "0",
            StringComparison.Ordinal) == false;

        /// <summary>
        /// Diagnostics (/status.renderer.selectionTiming): the warm-up result, the first selection of the
        /// session, the worst retained one and the last <see cref="SelectionTimingCapacity"/> samples, each
        /// with its dominant stage.
        /// </summary>
        internal object SelectionTimingDiagnostics
        {
            get
            {
                var samples = _selectionTimingRing.Snapshot();
                var rows = new object[samples.Length];
                for (var index = 0; index < samples.Length; index++)
                {
                    rows[index] = DescribeSelectionTimingSample(samples[index]);
                }

                var first = _selectionTimingRing.First;
                var worst = _selectionTimingRing.Worst();
                return new
                {
                    warmup = new
                    {
                        enabled = OverlayWarmupEnabled,
                        warmed = _overlayProgramsWarmed,
                        milliseconds = Math.Round(_overlayWarmupMilliseconds, 2),
                        hudWarmed = _hudOverlayProgramsWarmed,
                        hudMilliseconds = Math.Round(_hudOverlayWarmupMilliseconds, 2),
                        draws = _overlayWarmupDraws,
                    },
                    lastOverlayMs = Math.Round(_overlayBlockMilliseconds, 2),
                    lastHighlightBuildMs = Math.Round(_lastHighlightBuildMilliseconds, 2),
                    total = _selectionTimingRing.TotalRecorded,
                    pending = _selectionTimingPending is not null,
                    first = first is null ? null : DescribeSelectionTimingSample(first),
                    worst = worst is null ? null : DescribeSelectionTimingSample(worst),
                    samples = rows,
                };
            }
        }

        private static object DescribeSelectionTimingSample(WorldSelectionTimingSample sample)
        {
            var dominant = sample.DominantStage();
            return new
            {
                sequence = sample.Sequence,
                firstOfSession = sample.FirstOfSession,
                kind = sample.Kind,
                selectedRoots = sample.SelectedRoots,
                dominantStage = dominant.Stage,
                dominantMs = Math.Round(dominant.Milliseconds, 2),
                inputMs = Math.Round(sample.InputMs, 2),
                focusMs = Math.Round(sample.FocusMs, 2),
                pickMs = Math.Round(sample.PickMs, 2),
                picks = sample.PickCount,
                commitMs = Math.Round(sample.CommitMs, 2),
                eventsMs = Math.Round(sample.EventsMs, 2),
                inputJitMs = Math.Round(sample.InputJitMs, 2),
                inputJitMethods = sample.InputJitMethods,
                inputAllocatedBytes = sample.InputAllocatedBytes,
                layoutAfterInputMs = Math.Round(sample.LayoutAfterInputMs, 2),
                gapToRenderMs = Math.Round(sample.GapToRenderMs, 2),
                intervalMs = Math.Round(sample.IntervalMs, 2),
                renderMs = Math.Round(sample.RenderMs, 2),
                overlayMs = Math.Round(sample.OverlayMs, 2),
                highlightBuildMs = Math.Round(sample.HighlightBuildMs, 2),
                renderJitMs = Math.Round(sample.RenderJitMs, 2),
                nextIntervalMs = Math.Round(sample.NextIntervalMs, 2),
                nextRenderMs = Math.Round(sample.NextRenderMs, 2),
                gcCollections = sample.GcCollections,
                gen2Collections = sample.Gen2Collections,
                gcPauseMs = Math.Round(sample.GcPauseMs, 2),
            };
        }

        /// <summary>Opens the input-handler window. Returns false when one is already open.</summary>
        private bool BeginSelectionTimingInput()
        {
            if (_selectionTimingInputStart != 0)
            {
                return false;
            }

            _selectionTimingFocusTicks = 0;
            _selectionTimingPickTicks = 0;
            _selectionTimingPickCount = 0;
            _selectionTimingCommitTicks = 0;
            _selectionTimingEventTicks = 0;
            _selectionTimingChanged = false;
            _selectionTimingJitStart = System.Runtime.JitInfo.GetCompilationTime(currentThread: true);
            _selectionTimingJitMethodsStart = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
            _selectionTimingAllocatedStart = GC.GetAllocatedBytesForCurrentThread();
            _selectionTimingGcStart = GC.CollectionCount(0);
            _selectionTimingGen2Start = GC.CollectionCount(2);
            _selectionTimingGcPauseStart = GC.GetTotalPauseDuration();
            _selectionTimingInputStart = Stopwatch.GetTimestamp();
            return true;
        }

        /// <summary>
        /// Closes the input-handler window. When the selection changed inside it, the sample waits for
        /// the next two frames before it enters the ring.
        /// </summary>
        private void EndSelectionTimingInput(string kind)
        {
            var started = _selectionTimingInputStart;
            if (started == 0)
            {
                return;
            }

            _selectionTimingInputStart = 0;
            if (_selectionTimingChanged == false)
            {
                return;
            }

            var end = Stopwatch.GetTimestamp();
            if (_selectionTimingPending is { } previous)
            {
                // A second change before the first one rendered: keep what the first one measured.
                FinishSelectionTimingSample(previous);
            }

            var sample = new WorldSelectionTimingSample
            {
                Kind = kind,
                SelectedRoots = _selectionRoots.Count,
                InputMs = Stopwatch.GetElapsedTime(started, end).TotalMilliseconds,
                FocusMs = TicksToMilliseconds(_selectionTimingFocusTicks),
                PickMs = TicksToMilliseconds(_selectionTimingPickTicks),
                PickCount = _selectionTimingPickCount,
                CommitMs = TicksToMilliseconds(_selectionTimingCommitTicks),
                EventsMs = TicksToMilliseconds(_selectionTimingEventTicks),
                InputJitMs = (System.Runtime.JitInfo.GetCompilationTime(currentThread: true) - _selectionTimingJitStart).TotalMilliseconds,
                InputJitMethods = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true) - _selectionTimingJitMethodsStart,
                InputAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - _selectionTimingAllocatedStart,
                InputEndTimestamp = end,
                GcCountAtStart = _selectionTimingGcStart,
                Gen2CountAtStart = _selectionTimingGen2Start,
                GcPauseAtStart = _selectionTimingGcPauseStart,
            };
            _selectionTimingPending = sample;
            _selectionTimingFramesSeen = 0;
            _selectionTimingFrameActive = false;
            if (_selectionTimingLayoutSubscribed == false)
            {
                _selectionTimingLayoutSubscribed = true;
                LayoutUpdated += OnSelectionTimingLayoutUpdated;
            }
        }

        private void OnSelectionTimingLayoutUpdated(object? sender, EventArgs e)
        {
            if (_selectionTimingPending is { } pending
                && pending.LayoutAfterInputMs < 0
                && _selectionTimingFramesSeen == 0
                && _selectionTimingFrameActive == false)
            {
                pending.LayoutAfterInputMs = Stopwatch.GetElapsedTime(pending.InputEndTimestamp).TotalMilliseconds;
            }

            UnsubscribeSelectionTimingLayout();
        }

        private void UnsubscribeSelectionTimingLayout()
        {
            if (_selectionTimingLayoutSubscribed)
            {
                _selectionTimingLayoutSubscribed = false;
                LayoutUpdated -= OnSelectionTimingLayoutUpdated;
            }
        }

        /// <summary>Records that the selection set or focus changed inside the current input window.</summary>
        private void MarkSelectionTimingChanged()
        {
            _selectionTimingChanged = true;
        }

        private void RecordSelectionTimingCommit(long commitTicks, long eventTicks)
        {
            if (_selectionTimingInputStart == 0)
            {
                return;
            }

            _selectionTimingCommitTicks += commitTicks;
            _selectionTimingEventTicks += eventTicks;
            _selectionTimingChanged = true;
        }

        /// <summary>Called at the start of every render callback.</summary>
        private void BeginSelectionTimingFrame(long frameTimestamp)
        {
            _selectionTimingHighlightBuildTicks = 0;
            if (_selectionTimingPending is not { } pending)
            {
                return;
            }

            if (_selectionTimingFramesSeen == 0)
            {
                pending.GapToRenderMs = Stopwatch.GetElapsedTime(pending.InputEndTimestamp, frameTimestamp).TotalMilliseconds;
                UnsubscribeSelectionTimingLayout();
            }

            // A settling frame that skips the overlay block must not report the previous frame's value.
            _overlayBlockMilliseconds = 0;
            _selectionTimingFrameJitStart = System.Runtime.JitInfo.GetCompilationTime(currentThread: true);
            _selectionTimingFrameActive = true;
        }

        /// <summary>Called from <see cref="RecordFrameTiming"/>, which every render exit path reaches.</summary>
        private void CompleteSelectionTimingFrame(double frameMilliseconds, double renderMilliseconds)
        {
            if (_selectionTimingHighlightBuildTicks != 0)
            {
                _lastHighlightBuildMilliseconds = TicksToMilliseconds(_selectionTimingHighlightBuildTicks);
            }

            if (_selectionTimingPending is not { } pending || _selectionTimingFrameActive == false)
            {
                return;
            }

            _selectionTimingFrameActive = false;
            if (_selectionTimingFramesSeen == 0)
            {
                pending.RenderMs = renderMilliseconds;
                pending.IntervalMs = frameMilliseconds;
                pending.OverlayMs = _overlayBlockMilliseconds;
                pending.HighlightBuildMs = TicksToMilliseconds(_selectionTimingHighlightBuildTicks);
                pending.RenderJitMs = (System.Runtime.JitInfo.GetCompilationTime(currentThread: true) - _selectionTimingFrameJitStart).TotalMilliseconds;
                _selectionTimingFramesSeen = 1;
                return;
            }

            pending.NextRenderMs = renderMilliseconds;
            pending.NextIntervalMs = frameMilliseconds;
            FinishSelectionTimingSample(pending);
        }

        private void FinishSelectionTimingSample(WorldSelectionTimingSample sample)
        {
            sample.GcCollections = GC.CollectionCount(0) - sample.GcCountAtStart;
            sample.Gen2Collections = GC.CollectionCount(2) - sample.Gen2CountAtStart;
            sample.GcPauseMs = (GC.GetTotalPauseDuration() - sample.GcPauseAtStart).TotalMilliseconds;
            _selectionTimingRing.Add(sample);
            if (ReferenceEquals(_selectionTimingPending, sample))
            {
                _selectionTimingPending = null;
                _selectionTimingFramesSeen = 0;
                _selectionTimingFrameActive = false;
            }

            UnsubscribeSelectionTimingLayout();
        }

        private static double TicksToMilliseconds(long stopwatchTicks)
        {
            return stopwatchTicks * 1000.0 / Stopwatch.Frequency;
        }

        /// <summary>Resets the warm-up flags for a new GL context.</summary>
        private void ResetOverlayProgramWarmup()
        {
            _overlayProgramsWarmed = false;
            _hudOverlayProgramsWarmed = false;
            _overlayWarmupMilliseconds = -1;
            _hudOverlayWarmupMilliseconds = -1;
            _overlayWarmupDraws = 0;
        }

        /// <summary>
        /// Issues one zero-area draw per scene-overlay program on the scene target, with each program's real
        /// vertex layout and the same depth/blend state its overlay uses, so ANGLE builds the executables
        /// now instead of on the first selection. Every vertex is zero, so nothing is rasterised.
        /// </summary>
        private void WarmOverlayPrograms(OpenGlApi api)
        {
            if (_overlayProgramsWarmed || OverlayWarmupEnabled == false)
            {
                return;
            }

            _overlayProgramsWarmed = true;
            var started = Stopwatch.GetTimestamp();
            api.GenBuffers(1, out var buffer);
            api.BindBuffer(OpenGlApi.ArrayBuffer, buffer);
            // Three vertices of the widest layout below (9 floats), all zero.
            UploadArray(api, OpenGlApi.ArrayBuffer, new float[3 * 9]);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            SetCullFace(api, false);
            // Selection silhouettes (also light radius, property lines, beacons, probe volumes,
            // category/face highlights): position + normal.
            WarmProgramDraw(api, buffer, _selectionProgram, 6, [(0u, 3, 0), (1u, 3, 3)]);
            // Build move/rotate/scale manipulator: position + colour.
            WarmProgramDraw(api, buffer, _manipulatorProgram, 7, [(0u, 3, 0), (3u, 4, 3)]);
            // Grab beam and received viewer effects: position + colour + corner.
            WarmProgramDraw(api, buffer, _beamProgram, 9, [(0u, 3, 0), (3u, 4, 3), (2u, 2, 7)]);
            WarmProgramDraw(api, buffer, _viewerEffectProgram, 9, [(0u, 3, 0), (3u, 4, 3), (2u, 2, 7)]);
            SetCullFace(api, true);
            api.DepthMask(true);
            api.Disable(OpenGlApi.Blend);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, 0);
            api.DeleteBuffers(1, ref buffer);
            _overlayWarmupMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            DiagnosticsHub.Record("renderer", "Overlay programs warmed.", new
            {
                milliseconds = Math.Round(_overlayWarmupMilliseconds, 2),
                draws = _overlayWarmupDraws,
            });
        }

        /// <summary>
        /// The rectangle-selection overlay draws on the output framebuffer (a different render-target
        /// format from the scene target), so it is warmed in the HUD stage the same way.
        /// </summary>
        private void WarmHudOverlayPrograms(OpenGlApi api, int framebuffer, int pixelWidth, int pixelHeight)
        {
            if (_hudOverlayProgramsWarmed || OverlayWarmupEnabled == false || pixelWidth <= 0 || pixelHeight <= 0)
            {
                return;
            }

            _hudOverlayProgramsWarmed = true;
            if (_rectSelectOverlayProgram == 0)
            {
                return;
            }

            var started = Stopwatch.GetTimestamp();
            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, pixelWidth, pixelHeight);
            api.GenBuffers(1, out var buffer);
            api.BindBuffer(OpenGlApi.ArrayBuffer, buffer);
            UploadArray(api, OpenGlApi.ArrayBuffer, new float[3 * 2]);
            api.Disable(OpenGlApi.DepthTest);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            SetCullFace(api, false);
            WarmProgramDraw(api, buffer, _rectSelectOverlayProgram, 2, [(0u, 2, 0)]);
            SetCullFace(api, true);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthMask(true);
            api.Disable(OpenGlApi.Blend);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, 0);
            api.DeleteBuffers(1, ref buffer);
            _hudOverlayWarmupMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }

        private void WarmProgramDraw(
            OpenGlApi api,
            uint buffer,
            uint program,
            int strideFloats,
            (uint Location, int Size, int OffsetFloats)[] attributes)
        {
            if (program == 0)
            {
                return;
            }

            api.GenVertexArrays(1, out var vertexArray);
            api.BindVertexArray(vertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, buffer);
            foreach (var attribute in attributes)
            {
                api.EnableVertexAttribArray(attribute.Location);
                api.VertexAttribPointer(
                    attribute.Location,
                    attribute.Size,
                    OpenGlApi.Float,
                    false,
                    strideFloats * sizeof(float),
                    new IntPtr(attribute.OffsetFloats * sizeof(float)));
            }

            api.UseProgram(program);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
            api.BindVertexArray(_vertexArray);
            api.DeleteVertexArrays(1, ref vertexArray);
            _overlayWarmupDraws++;
        }
    }
}
