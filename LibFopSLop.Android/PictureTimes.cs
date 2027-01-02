using System.Diagnostics;
using System.Runtime.InteropServices;
using Android.Views;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Phone;

/// <summary>
/// Tells Android when each picture of the 3D world is to reach the screen (<c>EGL_ANDROID_presentation_time</c>). It shows a picture as soon as
/// it is there otherwise, and at a limit of 30 more than half of them came a refresh or more too early or too late, though the phone
/// had time to spare (docs/android-todo.md PH87).
/// </summary>
internal sealed class PictureTimes : Java.Lang.Object, Choreographer.IFrameCallback
{
    private const int DrawSurface = 0x3059;
    // NATIVE_WINDOW_TIMESTAMP_AUTO: when it is there
    private const long AsSoonAsPossible = long.MinValue;
    // The screen's clock drifts slowly against ours, and its rate can change
    private const long RefreshAge = 500_000_000;

    private readonly PresentationPacer _pacer = new();
    private readonly Func<Display?> _display;
    private bool _isAsked;
    private bool _isSet;
    private bool _hasFailed;
    // These come from the thread that prepares the frames
    private long _refresh;
    private long _period;
    // How long before a refresh the system must have a picture, to compose it with the rest of the screen
    private long _deadline;
    private long _interval;
    private long _ready;

    public PictureTimes(Func<Display?> display) => _display = display;

    // Off for a comparison
    public static bool IsOn { get; set; } = true;

    public object Diagnostics => new
    {
        isOn = IsOn,
        hasFailed = _hasFailed,
        refreshMs = Interlocked.Read(ref _period) / 1e6,
        deadlineMs = Interlocked.Read(ref _deadline) / 1e6,
        intervalMs = Interlocked.Read(ref _interval) / 1e6,
        late = _pacer.Late,
        slackMs = Math.Round(_pacer.Slack / 1e6, 1),
    };

    /// <summary>On the thread that prepares the frames.</summary>
    /// <param name="ready">When the graphics chip will be done with the frame: the system shows no picture before.</param>
    /// <param name="interval">Nanoseconds between two frames, 0 without a limit.</param>
    public void FramePrepared(long ready, long interval)
    {
        Interlocked.Exchange(ref _ready, ready);
        Interlocked.Exchange(ref _interval, interval);
        if (interval > 0 && _isAsked == false && Stopwatch.GetTimestamp() - Interlocked.Read(ref _refresh) > RefreshAge)
        {
            _isAsked = true;
            Choreographer.Instance?.PostFrameCallback(this);
        }
    }

    public void DoFrame(long frameTimeNanos)
    {
        _isAsked = false;
        if (_display() is { RefreshRate: > 0 } display)
        {
            Interlocked.Exchange(ref _deadline, display.PresentationDeadlineNanos);
            Interlocked.Exchange(ref _period, (long)(1e9 / display.RefreshRate));
            Interlocked.Exchange(ref _refresh, frameTimeNanos);
        }
    }

    /// <summary>On the thread that draws the window, with its surface current, before a new picture is handed over.</summary>
    public void PictureShown()
    {
        var period = Interlocked.Read(ref _period);
        var interval = Interlocked.Read(ref _interval);
        if (_hasFailed)
        {
            return;
        }

        if (IsOn == false || period == 0 || interval == 0)
        {
            if (_isSet)
            {
                _isSet = false;
                _pacer.Reset();
                Set(AsSoonAsPossible);
            }

            return;
        }

        // The chip's time is that of a frame before. One that took very long must not hold this one up
        var now = Stopwatch.GetTimestamp();
        var earliest = Math.Clamp(Interlocked.Read(ref _ready), now, now + interval) + Interlocked.Read(ref _deadline);
        // Half a refresh early: the clocks do not agree to the last microsecond, and a picture never comes before its time
        _isSet = true;
        var shown = _pacer.Next(earliest, interval, Interlocked.Read(ref _refresh), period);
        Set(shown - (period / 2));
    }

    private void Set(long time)
    {
        try
        {
            var surface = eglGetCurrentSurface(DrawSurface);
            if (surface != 0 && eglPresentationTimeANDROID(eglGetCurrentDisplay(), surface, time) == 0)
            {
                _hasFailed = true;
                Trace.TraceWarning("Android takes no times for pictures.");
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            _hasFailed = true;
            Trace.TraceWarning($"Android takes no times for pictures: {exception}");
        }
    }

    [DllImport("EGL")]
    private static extern nint eglGetCurrentDisplay();

    [DllImport("EGL")]
    private static extern nint eglGetCurrentSurface(int which);

    [DllImport("EGL")]
    private static extern uint eglPresentationTimeANDROID(nint display, nint surface, long time);
}
