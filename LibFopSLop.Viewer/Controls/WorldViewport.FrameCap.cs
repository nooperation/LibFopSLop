using System.Diagnostics;
using Avalonia;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Holds the frame rate to its cap. Between two capped frames a timer waits; finished meshes, changed settings and the
    /// 250 ms watch of the frame loop all ask for a frame meanwhile, and each of those would be one more than the cap allows.
    /// </summary>
    public partial class WorldViewport
    {
        public static readonly StyledProperty<bool> IsInBackgroundProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(IsInBackground));

        // The timer that waits for the next capped frame is taken for lost when it is this late
        private static readonly TimeSpan s_cappedFrameGrace = TimeSpan.FromSeconds(1);

        // When the next capped frame begins, 0 without one. Read from other threads
        private long _cappedFrameDue;
        private long _framesLeftOut;
        // The frame was asked for after a wait. Then it takes longer to come than one asked for right after another, as the window has
        // stopped drawing meanwhile; with the mean of both every other frame was late (22 and 45 ms at a cap of 30)
        private bool _isRequestedAfterWait;
        private readonly FramePacer _framePacer = new();

        // Read from other threads
        private volatile bool _isHeld;

        /// <summary>
        /// Hidden with its OpenGL context: no frames. A finished mesh asks for one, and the toolkit draws a hidden control
        /// that asks, which starts the next mesh.
        /// </summary>
        internal bool IsHeld
        {
            get => _isHeld;
            set
            {
                if (_isHeld == value)
                {
                    return;
                }

                _isHeld = value;
                if (value)
                {
                    FrameWork.Listener?.FramesEnded();
                }

                RestartCappedFrames();
            }
        }

        /// <summary>Another program is in front; the auto-tuner does not judge the frame rate then.</summary>
        public bool IsInBackground
        {
            get => GetValue(IsInBackgroundProperty);
            set => SetValue(IsInBackgroundProperty, value);
        }

        private bool IsCappedFrameWaiting
        {
            get
            {
                var due = Interlocked.Read(ref _cappedFrameDue);
                return due != 0 && Stopwatch.GetTimestamp() < due + (long)(s_cappedFrameGrace.TotalSeconds * Stopwatch.Frequency);
            }
        }

        /// <summary>Asks for a frame; one that is due under the cap is enough.</summary>
        public new void RequestNextFrameRendering()
        {
            if (_isHeld || IsCappedFrameWaiting)
            {
                Interlocked.Increment(ref _framesLeftOut);
                return;
            }

            base.RequestNextFrameRendering();
        }

        private bool WaitForCappedFrame(double seconds)
        {
            if (seconds <= 0.001)
            {
                return false;
            }

            var due = Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency);
            Interlocked.Exchange(ref _cappedFrameDue, due);
            DispatcherTimer.RunOnce(
                () =>
                {
                    // Not after the cap was lifted, nor for a later frame
                    if (Interlocked.CompareExchange(ref _cappedFrameDue, 0, due) == due)
                    {
                        _isRequestedAfterWait = true;
                        ScheduleAnimationFrame();
                    }
                },
                TimeSpan.FromSeconds(seconds),
                DispatcherPriority.Normal);
            return true;
        }

        /// <summary>A changed cap counts from now on, not after a frame of the old one.</summary>
        private void RestartCappedFrames()
        {
            Interlocked.Exchange(ref _cappedFrameDue, 0);
            _framePacer.Reset();
            UpdateFrameScheduling();
        }
    }
}
