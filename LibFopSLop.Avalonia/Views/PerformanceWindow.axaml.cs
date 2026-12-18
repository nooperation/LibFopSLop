using System.Globalization;
using Avalonia.Controls;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// World > Performance (llfloaterperformance.cpp): frame rate, FPS auto-tune controls, the avatar render-time cap and
    /// nearby avatars by measured render time. While open it asks the viewport to profile avatars; a 1 s timer runs
    /// only while the window is open.
    /// </summary>
    public partial class PerformanceWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly Func<WorldViewport?>? _viewport;
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
        private readonly List<string> _rows = [];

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

            var frameMs = viewport.AverageFrameIntervalMilliseconds(60);
            FrameText.Text = frameMs is { } ms && ms > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{1000.0 / ms:0} FPS ({ms:0.0} ms)")
                : "- FPS";
            var cap = viewport.AvatarRenderTimeCapMilliseconds;
            var times = viewport.AvatarRenderTimes;
            var tooSlow = 0;
            foreach (var row in times)
            {
                tooSlow += row.TooSlow ? 1 : 0;
            }

            TunerText.Text = string.Create(
                CultureInfo.InvariantCulture,
                $"{(_owner.WorldAutoTuneFps ? "Tuning" : "Not tuning")}; avatar time cap {(cap > 0 ? cap.ToString("0.00", CultureInfo.InvariantCulture) + " ms" : "none")}; {tooSlow} avatars shown as impostors for speed; draw distance {(_owner.WorldDrawDistance > 0 ? _owner.WorldDrawDistance + " m" : "preset")}.");
            _rows.Clear();
            foreach (var row in times)
            {
                var state = row.TooSlow ? "impostor (slow)" : row.FullDetail ? "full" : "impostor";
                _rows.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{row.Milliseconds,6:0.00} ms  {_owner.DisplayNameFor(row.AvatarId, row.AvatarId.ToString()[..8])}  ({state})"));
            }

            AvatarList.ItemsSource = _rows.ToArray();
        }
    }
}
