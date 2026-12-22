using System.Diagnostics;
using Avalonia.Threading;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Scheduling priority of the UI thread, which also renders the world. In a crowded region the texture decoders,
    /// mesh builders and avatar workers keep every core busy, and a render thread at normal priority was preempted in
    /// the middle of frames: single draw calls took 30-180 ms while the GPU sat at 13-17% (London City, renderer-todo).
    /// Above-normal priority lets the frame preempt background work; the background still gets every core the frame
    /// leaves idle. Machines with one or two processors run it below normal instead (<see cref="FrameThreadPolicy"/>).
    /// <c>LIBFOPSLOP_UI_PRIORITY</c> (lowest, belowNormal, normal, aboveNormal, highest) and the
    /// <c>uiThreadPriority</c> diagnostics action override it.
    /// </summary>
    public static class UiThreadPriority
    {
        public const ThreadPriority Default = ThreadPriority.AboveNormal;

        public static ThreadPriority Current { get; private set; } = ThreadPriority.Normal;

        /// <summary>Applies the environment override or the default. Call on the UI thread.</summary>
        public static void ApplyStartup()
        {
            Apply(Parse(Environment.GetEnvironmentVariable("LIBFOPSLOP_UI_PRIORITY"))
                ?? FrameThreadPolicy.UiPriority(FrameThreadPolicy.FewProcessors));
        }

        public static ThreadPriority? Parse(string? value)
        {
            return value?.Trim().ToLowerInvariant() switch
            {
                "lowest" => ThreadPriority.Lowest,
                "belownormal" or "below" => ThreadPriority.BelowNormal,
                "normal" => ThreadPriority.Normal,
                "abovenormal" or "above" => ThreadPriority.AboveNormal,
                "highest" => ThreadPriority.Highest,
                _ => null,
            };
        }

        public static void Apply(ThreadPriority priority)
        {
            if (Dispatcher.UIThread.CheckAccess() == false)
            {
                Dispatcher.UIThread.Post(() => Apply(priority));
                return;
            }

            try
            {
                Thread.CurrentThread.Priority = priority;
                Current = priority;
            }
            catch (Exception exception) when (exception is ThreadStateException or PlatformNotSupportedException)
            {
                Trace.TraceWarning($"UI thread priority unchanged: {exception.Message}");
            }
        }
    }
}
