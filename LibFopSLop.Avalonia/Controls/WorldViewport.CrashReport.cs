using System.Globalization;
using System.Text;

namespace LibFopSLop.Avalonia.Controls
{
    // What the renderer contributes to a crash report (Services.CrashReporter).
    public sealed partial class WorldViewport
    {
        // The quality level as the UI thread last saw it: the report is written from another thread, which may not
        // read a styled property.
        private int _reportQualityLevel = -1;

        /// <summary>
        /// The report's "Renderer" section. Runs on the reporter's helper thread while another thread has failed, so
        /// it reads fields only: no styled properties, no scene lock.
        /// </summary>
        internal string DescribeForCrashReport()
        {
            var invariant = CultureInfo.InvariantCulture;
            var text = new StringBuilder();
            var quality = Volatile.Read(ref _reportQualityLevel);
            text.AppendLine(invariant, $"graphics: {(_rendererName.Length == 0 ? "(renderer not initialised)" : _rendererName)}, {_backendName}");
            text.AppendLine(invariant, $"quality: level {(quality < 0 ? "not set yet" : quality.ToString(invariant))}, lite mode {_liteMode}, scene target {_sceneWidth}x{_sceneHeight}");
            if (_initializationError is { } error)
            {
                text.AppendLine(invariant, $"failure: {error}: {_failureDetail}");
            }

            if (Volatile.Read(ref _meshPreparationError) is { Length: > 0 } meshError)
            {
                text.AppendLine(invariant, $"last mesh build failure: {meshError}");
            }

            var timing = _frameTimer.Capture();
            text.AppendLine(invariant, $"frames: {RenderedFrameCount} rendered, {_visibleBatchCount} visible batches in the last one");
            text.AppendLine(invariant, $"frame interval (last {timing.Samples}): average {timing.AverageIntervalMs:0.0} ms, p95 {timing.P95IntervalMs:0.0}, p99 {timing.P99IntervalMs:0.0}, max {timing.MaximumIntervalMs:0.0}, {timing.Hitches} hitches; render callback average {timing.AverageRenderMs:0.0} ms, p95 {timing.P95RenderMs:0.0}");
            return text.ToString();
        }
    }
}
