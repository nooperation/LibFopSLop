using System.Globalization;
using Avalonia.Controls;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>One avatar's row in the Performance window (already formatted; bars are widths in pixels).</summary>
    public sealed record PerformanceAvatarRow(
        string Name,
        string Total,
        double MainBar,
        double ShadowBar,
        string Main,
        string Shadow,
        string Gpu,
        string Draws,
        string Triangles,
        string Distance,
        string Lod,
        string State,
        string Detail);

    /// <summary>
    /// World > Performance (llfloaterperformance.cpp): frame rate, a stacked graph of where each frame's CPU time goes, FPS
    /// auto-tune controls, the avatar render-time cap and nearby avatars by measured render time with their draw, shadow,
    /// triangle and LOD breakdown (AR1). While open it asks the viewport to profile avatars; the graph redraws four times a
    /// second and the table once a second, only while the window is open.
    /// </summary>
    public partial class PerformanceWindow : Window
    {
        private const double BarWidth = 96;
        private readonly MainViewModel? _owner;
        private readonly Func<WorldViewport?>? _viewport;
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
        private int _tick;

        public PerformanceWindow()
        {
            InitializeComponent();
        }

        public PerformanceWindow(MainViewModel owner, Func<WorldViewport?> viewport)
            : this()
        {
            _owner = owner;
            _viewport = viewport;
            DataContext = owner;
            owner.WorldPerformanceProfiling = true;
            _timer.Tick += (_, _) => Refresh();
            Closed += (_, _) =>
            {
                _timer.Stop();
                owner.WorldPerformanceProfiling = false;
            };
            Refresh();
            _timer.Start();
        }

        private void Refresh()
        {
            var viewport = _viewport?.Invoke();
            if (_owner is null || viewport is null)
            {
                FrameText.Text = "The 3D view is not open.";
                return;
            }

            StageGraph.Update(viewport);
            if (_tick++ % 4 != 0)
            {
                return;
            }

            var frameMs = viewport.AverageFrameIntervalMilliseconds(60);
            FrameText.Text = frameMs is { } ms && ms > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{1000.0 / ms:0} FPS ({ms:0.0} ms)")
                : "- FPS";
            StageText.Text = DescribeLargestStage(frameMs ?? 0);
            var cap = viewport.AvatarRenderTimeCapMilliseconds;
            var times = viewport.AvatarRenderTimes;
            var tooSlow = 0;
            var slowest = 0.0;
            foreach (var row in times)
            {
                tooSlow += row.TooSlow ? 1 : 0;
                slowest = Math.Max(slowest, row.Breakdown.MainMilliseconds + row.Breakdown.ShadowMilliseconds);
            }

            TunerText.Text = string.Create(
                CultureInfo.InvariantCulture,
                $"{(_owner.WorldAutoTuneFps ? "Tuning" : "Not tuning")}; avatar time cap {(cap > 0 ? cap.ToString("0.00", CultureInfo.InvariantCulture) + " ms" : "none")}; {tooSlow} avatars shown as impostors for speed; draw distance {(_owner.WorldDrawDistance > 0 ? _owner.WorldDrawDistance + " m" : "preset")}.");
            var rows = new PerformanceAvatarRow[times.Count];
            var scale = slowest > 0 ? BarWidth / slowest : 0;
            for (var index = 0; index < times.Count; index++)
            {
                var row = times[index];
                var breakdown = row.Breakdown;
                var state = row.TooSlow ? "impostor (slow)" : row.FullDetail ? "full" : "impostor";
                var lod = _owner.PeerMeshLod(row.AvatarId);
                rows[index] = new PerformanceAvatarRow(
                    _owner.DisplayNameFor(row.AvatarId, row.AvatarId.ToString()[..8]),
                    Format(row.Milliseconds),
                    breakdown.MainMilliseconds * scale,
                    breakdown.ShadowMilliseconds * scale,
                    Format(breakdown.MainMilliseconds),
                    Format(breakdown.ShadowMilliseconds),
                    Format(row.GpuMilliseconds),
                    string.Create(CultureInfo.InvariantCulture, $"{breakdown.OpaqueDraws:0}/{breakdown.BlendDraws:0}/{breakdown.ShadowDraws:0}"),
                    FormatCount(breakdown.Triangles),
                    float.IsFinite(breakdown.Distance) ? string.Create(CultureInfo.InvariantCulture, $"{breakdown.Distance:0} m") : "-",
                    lod is { } value ? value.ToString(CultureInfo.InvariantCulture) : "-",
                    state,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Mesh: {breakdown.MeshBatches} batches ({breakdown.MeshBlendBatches} alpha-blended), {FormatCount(breakdown.MeshTriangles)} triangles. Per frame: {breakdown.OtherDraws:0} extra-pass draws, {breakdown.TextureChanges:0} texture changes, {FormatCount(breakdown.ShadowTriangles)} shadow triangles, {breakdown.GpuWaitMilliseconds:0.00} ms waiting for the GPU (not counted)."));
            }

            AvatarList.ItemsSource = rows;
        }

        /// <summary>Names the stage that takes most of the frame, so the graph reads as a sentence too.</summary>
        private string DescribeLargestStage(double frameMs)
        {
            var largest = 0;
            for (var stage = 1; stage < FrameStageGraph.Stages.Length; stage++)
            {
                if (StageGraph.Average(stage) > StageGraph.Average(largest))
                {
                    largest = stage;
                }
            }

            var largestMs = StageGraph.Average(largest);
            if (frameMs <= 0 || largestMs <= 0)
            {
                return string.Empty;
            }

            var avatars = StageGraph.Average(0);
            return string.Create(
                CultureInfo.InvariantCulture,
                $"Largest: {FrameStageGraph.Stages[largest].Name} {largestMs:0.0} ms of {frameMs:0.0} ms per frame. Avatars {avatars:0.0} ms ({100 * avatars / frameMs:0}%).");
        }

        private static string Format(double milliseconds) =>
            milliseconds.ToString("0.00", CultureInfo.InvariantCulture);

        private static string FormatCount(double count) => count switch
        {
            >= 1_000_000 => string.Create(CultureInfo.InvariantCulture, $"{count / 1_000_000:0.0}M"),
            >= 1_000 => string.Create(CultureInfo.InvariantCulture, $"{count / 1_000:0}k"),
            _ => count.ToString("0", CultureInfo.InvariantCulture),
        };
    }
}
