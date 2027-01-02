using System.Globalization;
using System.Runtime.Versioning;
using Android.Content;
using Android.OS;
using LibFopSLop.Avalonia.Services;
using Process = Android.OS.Process;

namespace LibFopSLop.Phone;

/// <summary>
/// Tells Android what each frame of the 3D world took and how long it may take (performance hint sessions, Android 12). Without it
/// the clock rates follow the load alone. The preparing thread and the graphics chip take turns waiting for each other, so neither looks
/// busy: the thread ran on the slow cores and the chip below its full rate while frames were late (docs/android-todo.md PH83).
/// </summary>
internal sealed class FrameHints : IFrameWorkListener
{
    private const double NanosecondsPerMillisecond = 1_000_000;

    private readonly PerformanceHintManager _manager;
    private PerformanceHintManager.Session? _session;
    private WorkDuration? _work;
    private int _preparing;
    // Written by the thread that draws the window
    private volatile int _showing;
    private int _showingManaged;
    private int _sessionShowing;
    private double _target;
    private bool _hasFailed;
    private readonly PictureTimes _times = new(static () => MainActivity.Current?.Window?.DecorView.Display);

    [SupportedOSPlatform("android31.0")]
    private FrameHints(PerformanceHintManager manager) => _manager = manager;

    private static FrameHints? s_current;
    // Off for a comparison
    private static bool s_isOn = true;
    // Of the time a frame may take. Told all of it, Android lowers the clock rates until a frame only just fits, and whatever else
    // comes into view makes the next ones late (docs/android-todo.md PH86).
    private static double s_targetShare = 2.0 / 3.0;

    public long Reports { get; private set; }

    public static void Start(Context context)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(31) && context.GetSystemService(Context.PerformanceHintService) is PerformanceHintManager manager)
        {
            s_current = new FrameHints(manager);
            FrameWork.Listener = s_current;
        }
    }

    /// <summary>The diagnostics action <c>app</c> with the name "frameHints" and the value "on", "off", a number for the share
    /// of a frame's time that Android is told (0.2-2), or anything else to look only.</summary>
    internal static object? Try(string name, string value)
    {
        if (name == "pictureTimes")
        {
            PictureTimes.IsOn = value switch { "on" => true, "off" => false, _ => PictureTimes.IsOn };
            return s_current?._times.Diagnostics;
        }

        if (name != "frameHints")
        {
            return null;
        }

        s_isOn = value switch { "on" => true, "off" => false, _ => s_isOn };
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var share) && share is >= 0.2 and <= 2)
        {
            s_targetShare = share;
        }

        return new { isOn = s_isOn, targetShare = s_targetShare, reports = s_current?.Reports, target = s_current?._target, hasSession = s_current?._session is not null };
    }

    public void PictureShown(bool isNew)
    {
        if (isNew)
        {
            _times.PictureShown();
        }

        if (_showingManaged != System.Environment.CurrentManagedThreadId)
        {
            _showingManaged = System.Environment.CurrentManagedThreadId;
            _showing = Process.MyTid();
        }
    }

    public void FramePrepared(long started, double processorMilliseconds, double graphicsMilliseconds, double targetMilliseconds, double intervalMilliseconds)
    {
        _times.FramePrepared(
            started + (long)((processorMilliseconds + graphicsMilliseconds) * NanosecondsPerMillisecond),
            (long)(intervalMilliseconds * NanosecondsPerMillisecond));
        if (_hasFailed)
        {
            return;
        }

        if (s_isOn == false)
        {
            Close();
            return;
        }

        if (OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            Tell(started, processorMilliseconds, graphicsMilliseconds, targetMilliseconds * s_targetShare);
        }
    }

    [SupportedOSPlatform("android31.0")]
    private void Tell(long started, double processorMilliseconds, double graphicsMilliseconds, double targetMilliseconds)
    {
        try
        {
            if (_session is null || _showing != _sessionShowing)
            {
                Close();
                _preparing = Process.MyTid();
                _sessionShowing = _showing;
                _target = targetMilliseconds;
                _session = _manager.CreateHintSession(_sessionShowing == 0 ? [_preparing] : [_preparing, _sessionShowing], (long)(targetMilliseconds * NanosecondsPerMillisecond));
                if (_session is null)
                {
                    // Not on this phone
                    _hasFailed = true;
                    return;
                }
            }

            if (_target != targetMilliseconds)
            {
                _target = targetMilliseconds;
                _session.UpdateTargetWorkDuration((long)(targetMilliseconds * NanosecondsPerMillisecond));
            }

            Report(_session, started, processorMilliseconds, graphicsMilliseconds);
            Reports++;
        }
        catch (Java.Lang.Exception exception)
        {
            System.Diagnostics.Trace.TraceWarning($"Android takes no hints about frames: {exception}");
            _hasFailed = true;
            Close();
        }
    }

    public void FramesEnded()
    {
        Close();
        _hasFailed = false;
    }

    private void Close()
    {
        if (_session is { } session && OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            _session = null;
            session.Close();
            session.Dispose();
        }
    }

    [SupportedOSPlatform("android31.0")]
    private void Report(PerformanceHintManager.Session session, long started, double processorMilliseconds, double graphicsMilliseconds)
    {
        var processor = Math.Max(1, (long)(processorMilliseconds * NanosecondsPerMillisecond));
        var graphics = Math.Max(0, (long)(graphicsMilliseconds * NanosecondsPerMillisecond));
        // The two work side by side, on different frames
        var total = Math.Max(processor, graphics);
        if (OperatingSystem.IsAndroidVersionAtLeast(35))
        {
            _work ??= new WorkDuration();
            _work.WorkPeriodStartTimestampNanos = started;
            _work.ActualTotalDurationNanos = total;
            _work.ActualCpuDurationNanos = processor;
            _work.ActualGpuDurationNanos = graphics;
            session.ReportActualWorkDuration(_work);
        }
        else
        {
            session.ReportActualWorkDuration(total);
        }
    }
}
