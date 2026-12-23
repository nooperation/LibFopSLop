using System;
using System.Diagnostics;
using Avalonia.Threading;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Splits the time between two render callbacks, which the frame timeline otherwise only knows as "interval
    /// minus render". Two dispatcher jobs are posted when a render callback returns: one at the highest priority,
    /// which runs as soon as the toolkit has finished the frame around the callback (context restore, hand-over of
    /// the frame to the compositor), and one at idle priority, which runs when the UI thread has nothing queued.
    /// At the next callback the gap is then three parts: <c>gapPresentMs</c> (callback end to the first job),
    /// <c>gapBusyMs</c> (other UI-thread work until the queue was empty) and <c>gapIdleMs</c> (the UI thread
    /// waiting for the next frame request, i.e. for the compositor and the display). A gap in which the queue
    /// never emptied counts as busy to its end.
    /// </summary>
    public sealed partial class WorldViewport
    {
        private long _frameGapFirstJobTimestamp;
        private long _frameGapIdleTimestamp;
        private bool _frameGapFirstJobPending;
        private bool _frameGapIdlePending;
        private Action? _frameGapFirstJob;
        private Action? _frameGapIdleJob;
        private float _frameGapPresentMilliseconds;
        private float _frameGapBusyMilliseconds;
        private float _frameGapIdleMilliseconds;

        /// <summary>The three parts of a gap from its four timestamps; a marker that did not run is 0.</summary>
        internal static (float Present, float Busy, float Idle) SplitFrameGap(long renderEnd, long firstJob, long idle, long nextRenderStart)
        {
            if (renderEnd == 0 || nextRenderStart <= renderEnd)
            {
                return (0f, 0f, 0f);
            }

            // No job ran in between: the callback ended and the next one began inside one stretch of toolkit work.
            var first = firstJob >= renderEnd && firstJob <= nextRenderStart ? firstJob : nextRenderStart;
            var idleStart = idle >= first && idle <= nextRenderStart ? idle : nextRenderStart;
            var scale = 1000.0 / Stopwatch.Frequency;
            return (
                (float)((first - renderEnd) * scale),
                (float)((idleStart - first) * scale),
                (float)((nextRenderStart - idleStart) * scale));
        }

        /// <summary>At the start of a render callback: closes the gap since the previous one.</summary>
        private void ResolveFrameGap(long frameTimestamp)
        {
            (_frameGapPresentMilliseconds, _frameGapBusyMilliseconds, _frameGapIdleMilliseconds) = SplitFrameGap(
                _lastRenderEndTimestamp,
                _frameGapFirstJobTimestamp,
                _frameGapIdleTimestamp,
                frameTimestamp);
        }

        /// <summary>At the end of a render callback (after <c>_lastRenderEndTimestamp</c> is set): posts the markers.</summary>
        private void ArmFrameGapMarkers()
        {
            _frameGapFirstJobTimestamp = 0;
            _frameGapIdleTimestamp = 0;
            if (_frameGapFirstJobPending == false)
            {
                _frameGapFirstJobPending = true;
                Dispatcher.UIThread.Post(
                    _frameGapFirstJob ??= () =>
                    {
                        _frameGapFirstJobPending = false;
                        if (_frameGapFirstJobTimestamp == 0)
                        {
                            _frameGapFirstJobTimestamp = Stopwatch.GetTimestamp();
                        }
                    },
                    DispatcherPriority.Send);
            }

            if (_frameGapIdlePending == false)
            {
                _frameGapIdlePending = true;
                Dispatcher.UIThread.Post(
                    _frameGapIdleJob ??= () =>
                    {
                        _frameGapIdlePending = false;
                        if (_frameGapIdleTimestamp == 0)
                        {
                            _frameGapIdleTimestamp = Stopwatch.GetTimestamp();
                        }

                        // The frame is handed over and nothing else is queued: background jobs may use the
                        // rest of the frame's time (frame-paced work on one or two processors).
                        LibFopSLop.Avalonia.World.WorldWorkBudget.NoteFrameIdle();
                    },
                    DispatcherPriority.ContextIdle);
            }
        }
    }
}
