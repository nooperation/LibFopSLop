using System.Diagnostics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Ultra-lite: half the frames while the camera stands. Avatars are posed 30 times a second anyway, so the frames in between
    /// mostly repeat the one before, and each costs the processor, the graphics card and the window composition the same.
    /// A camera that moves, a mouse button, the wheel or a key bring the full rate back at once.
    /// </summary>
    public sealed partial class WorldViewport
    {
        internal const int DefaultRestingFrameRate = 30;

        /// <summary>The camera has to stand this long.</summary>
        internal const double RestingCameraSeconds = 1.0;

        private int _restingFrameRate = DefaultRestingFrameRate;
        private WorldCameraPose _restingPose;
        private long _cameraWokeAt = Stopwatch.GetTimestamp();
        private bool _framesRest;

        /// <summary>Frames a second at most while the camera stands in ultra-lite; 0 leaves the usual limit.</summary>
        public int RestingFrameRate
        {
            get => _restingFrameRate;
            set
            {
                _restingFrameRate = Math.Clamp(value, 0, 360);
                WakeFrames();
            }
        }

        /// <summary>The frame-rate limit for a user's limit of <paramref name="maximum"/> (0 without one) and a lower one of our own.</summary>
        internal static int SelectFrameRateCap(int maximum, int own)
        {
            return own <= 0 ? maximum : maximum == 0 ? own : Math.Min(maximum, own);
        }

        internal static bool SelectFramesRest(bool ultraLite, int restingFrameRate, bool recording, double secondsStanding)
        {
            return ultraLite && restingFrameRate > 0 && recording == false && secondsStanding >= RestingCameraSeconds;
        }

        /// <summary>
        /// This many slow frames in a row while the camera stands are a computer that cannot keep up. A single one is a hitch: when
        /// each of them was judged, and the good frames between them were not, a loading region took the detail level from 1 to 0
        /// in half a minute, and it stayed there until the camera moved.
        /// </summary>
        internal const int SlowRestingFramesJudged = 10;

        private int _slowRestingFrames;

        internal static int CountSlowRestingFrames(int count, double frameSeconds, int restingFrameRate)
        {
            return frameSeconds < 1.5 / Math.Max(1, restingFrameRate) ? 0 : count + 1;
        }

        // The levels the camera came to rest with. If its next movement is too much for the graphics card, it needs just these again
        private (double Scale, double Detail)? _levelsBeforeRest;
        private double _restEndedAt = double.NaN;

        /// <summary>How long after a rest a level that has to go down goes straight to where it was before.</summary>
        internal const double ReturnToLevelsSeconds = 5.0;

        /// <summary>
        /// Whether a frame of a standing camera may raise the picture's quality again. A view that is cheap to draw at rest should not stay
        /// coarse for as long as the user looks at it because of what the last movement cost. Such a frame never lowers anything.
        /// </summary>
        internal static bool MayRecoverAtRest(bool isGpuMeasured, double? gpuMilliseconds, double cpuMilliseconds, double targetMilliseconds, bool isReduced)
        {
            return isReduced && isGpuMeasured && gpuMilliseconds < targetMilliseconds * 0.5 && cpuMilliseconds < targetMilliseconds * 0.5;
        }

        /// <summary>Once a frame, after the camera was moved.</summary>
        private void WatchRestingCamera()
        {
            if (Camera?.CapturePose() is { } pose && SamePose(_restingPose, pose) == false)
            {
                _restingPose = pose;
                _cameraWokeAt = Stopwatch.GetTimestamp();
            }

            _framesRest = SelectFramesRest(
                _ultraLite && _liteMode, _restingFrameRate, _film is not null, Stopwatch.GetElapsedTime(_cameraWokeAt).TotalSeconds);
        }

        /// <summary>The user did something in the view. Do not let the answer wait for a slow frame.</summary>
        private void WakeFrames()
        {
            _cameraWokeAt = Stopwatch.GetTimestamp();
            if (_framesRest)
            {
                _framesRest = false;
                RestartCappedFrames();
            }
        }
    }
}
