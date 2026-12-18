using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Lag meter (<c>LLFloaterLagMeter</c>): client, network and server lights with the official messages. The
    /// official re-evaluates every draw; here a 1 s timer runs only while the window is open, and text is assigned
    /// only when it changed, so the meter costs nothing measurable per frame.
    /// </summary>
    public partial class LagMeterWindow : Window
    {
        private static readonly IBrush s_good = new SolidColorBrush(Color.FromRgb(0x3C, 0xB3, 0x4A));
        private static readonly IBrush s_warning = new SolidColorBrush(Color.FromRgb(0xE8, 0xB9, 0x2E));
        private static readonly IBrush s_critical = new SolidColorBrush(Color.FromRgb(0xD9, 0x3A, 0x3A));
        private readonly MainViewModel? _owner;
        private readonly Func<WorldViewport?>? _viewport;
        private readonly Func<bool>? _appHasFocus;
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

        public LagMeterWindow()
        {
            InitializeComponent();
        }

        public LagMeterWindow(MainViewModel owner, Func<WorldViewport?> viewport, Func<bool> appHasFocus)
            : this()
        {
            _owner = owner;
            _viewport = viewport;
            _appHasFocus = appHasFocus;
            _timer.Tick += (_, _) => Refresh();
            Closed += (_, _) => _timer.Stop();
            Refresh();
            _timer.Start();
        }

        /// <summary>The last reading shown (diagnostics).</summary>
        public LagMeterReading? LastReading { get; private set; }

        private void Refresh()
        {
            if (_owner is null)
            {
                return;
            }

            // FRAME_STACKTIME's period mean: the last ~second of frames.
            var frameMs = _viewport?.Invoke()?.AverageFrameIntervalMilliseconds(60);
            var reading = _owner.ReadLagMeter(_appHasFocus?.Invoke() ?? true, frameMs);
            LastReading = reading;
            Show(reading.Client, ClientLight, ClientText, ClientCause);
            Show(reading.Network, NetworkLight, NetworkText, NetworkCause);
            Show(reading.Server, ServerLight, ServerText, ServerCause);
            var detail = frameMs is { } ms ? string.Create(CultureInfo.InvariantCulture, $"Frame {ms:0.0} ms") : "Frame -";
            if (DetailText.Text != detail)
            {
                DetailText.Text = detail;
            }
        }

        private static void Show(LagMeterRow row, Ellipse light, TextBlock text, TextBlock cause)
        {
            var brush = row.Level switch
            {
                LagLevel.Critical => s_critical,
                LagLevel.Warning => s_warning,
                _ => s_good,
            };
            if (ReferenceEquals(light.Fill, brush) == false)
            {
                light.Fill = brush;
                global::Avalonia.Automation.AutomationProperties.SetName(light, row.Level.ToString());
            }

            if (text.Text != row.Text)
            {
                text.Text = row.Text;
            }

            if (cause.Text != row.Cause)
            {
                cause.Text = row.Cause;
                cause.IsVisible = row.Cause.Length > 0;
            }
        }
    }
}
