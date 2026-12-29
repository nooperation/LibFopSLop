using System.Diagnostics;
using Avalonia;

namespace LibFopSLop.Avalonia.Controls
{
    public partial class WorldViewport
    {
        /// <summary>World > Environment > Pause Clouds (LLEnvironment::pauseCloudScroll): the cloud layer stops moving.</summary>
        public static readonly StyledProperty<bool> CloudsPausedProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(CloudsPaused));

        public bool CloudsPaused
        {
            get => _cloudsPaused;
            set => SetValue(CloudsPausedProperty, value);
        }

        private bool _cloudsPaused;

        /// <summary>Diagnostics: the accumulated cloud scroll offset.</summary>
        internal (double X, double Y) CloudScrollDelta => (_cloudScrollDeltaX, _cloudScrollDeltaY);

        /// <summary>
        /// Once per sky draw: adds rate * dt / 100 to the offset unless paused; a zero rate resets it, as upstream does.
        /// </summary>
        private void AdvanceCloudScroll()
        {
            var now = Stopwatch.GetTimestamp();
            var seconds = _cloudScrollTimestamp == 0 ? 0d : Stopwatch.GetElapsedTime(_cloudScrollTimestamp, now).TotalSeconds;
            _cloudScrollTimestamp = now;
            if (_cloudsPaused || _lessMotion)
            {
                return;
            }

            var rate = _environmentCloudScrollRate;
            if (rate.X == 0f && rate.Y == 0f)
            {
                _cloudScrollDeltaX = 0d;
                _cloudScrollDeltaY = 0d;
                return;
            }

            // A long stall (minimised window) would otherwise jump the clouds; upstream's timer has the same gap but
            // its frames rarely stop, so cap one step at a second.
            seconds = Math.Min(seconds, 1d);
            _cloudScrollDeltaX += seconds * rate.X / 100d;
            _cloudScrollDeltaY += seconds * rate.Y / 100d;
        }
    }
}
