using System.Diagnostics;
using Avalonia.Threading;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Thread priorities for the threads that produce a frame, by processor count.
    /// <para>
    /// With three or more processors the UI thread (which renders the world) runs above normal so a frame preempts
    /// decode and mesh-build work (<see cref="UiThreadPriority"/>), and everything else stays normal.
    /// </para>
    /// <para>
    /// With one or two processors that order inverts. The UI thread and the toolkit's composition (render) thread
    /// hand the frame to each other through the graphics driver and busy-wait for it; neither wait yields. On two
    /// processors the pair occupies both, so the driver thread that would finish either wait only runs when a
    /// scheduler quantum expires: measured with the process restricted to two processors, an 8-draw scene ran at
    /// 11-14 FPS with both threads at 90% of a processor, and 57 FPS at 21% and 15% once both ran below normal
    /// priority (the driver's normal-priority threads then preempt them). So here the frame threads run below
    /// normal, and background work runs at the lowest priority so that a frame still preempts it.
    /// </para>
    /// <c>LIBFOPSLOP_FRAME_PRIORITY</c> (<c>low</c> / <c>default</c>) and the <c>framePriority</c> diagnostics
    /// action override the processor-count choice.
    /// </summary>
    public static class FrameThreadPolicy
    {
        /// <summary>Largest processor count that gets the low-priority frame threads.</summary>
        public const int FewProcessorsMaximum = 2;

        private static volatile bool s_fewProcessors = SelectFewProcessors(
            Environment.ProcessorCount,
            Environment.GetEnvironmentVariable("LIBFOPSLOP_FRAME_PRIORITY"));

        private static int s_renderThreadApplied = -1;

        /// <summary>Raised (on any thread) when <see cref="FewProcessors"/> changes.</summary>
        public static event Action? Changed;

        /// <summary>True while the one-or-two-processor priorities are in force.</summary>
        public static bool FewProcessors => s_fewProcessors;

        /// <summary>The render thread priority last applied by <see cref="ApplyToRenderThread"/>, if any.</summary>
        public static ThreadPriority? AppliedRenderThreadPriority
        {
            get
            {
                var applied = Volatile.Read(ref s_renderThreadApplied);
                return applied < 0 ? null : (ThreadPriority)applied;
            }
        }

        internal static bool SelectFewProcessors(int processorCount, string? overrideValue)
        {
            return overrideValue?.Trim().ToLowerInvariant() switch
            {
                "low" => true,
                "default" => false,
                _ => processorCount <= FewProcessorsMaximum,
            };
        }

        /// <summary>
        /// The window composition mode requested at start-up (<c>Program.ApplyCompositionOverride</c>):
        /// <c>default</c> (the UI framework's own choice), <c>lowlatency</c>, <c>dcomp</c>, <c>winui</c>,
        /// <c>redirection</c> or <c>swapchain</c>. Only Windows has a choice to make.
        /// </summary>
        public static string Composition { get; internal set; } = "default";

        /// <summary>
        /// Picks the window composition mode from <c>LIBFOPSLOP_COMPOSITION</c> and the processor count. With one
        /// or two processors the default is the low-latency swap chain: the system compositor path shares those
        /// processors with the frame, and on two processors the live lite scene ran 52-58 FPS with 13-32 hitches
        /// (frame intervals over 33 ms) per timing sample through it against 58-60 FPS with 0-4 through the swap
        /// chain. With eight processors and a frame inside one refresh the two measure the same, so the framework's
        /// choice stays there.
        /// <para>
        /// Lite mode saved on (a machine with a weak graphics adapter) takes the swap chain as well. Through the
        /// system compositor path the frame waits for the graphics adapter before the next one starts, so a frame
        /// whose GPU time is over one refresh takes two: the lite fixture under a fixed GPU load ran 31.5-50.1 FPS
        /// with the adapter busy 65-69% of the time, against 42.8-58.8 FPS at 97% through the swap chain, which
        /// lets frames queue (three interleaved rounds each; <c>dcomp</c> measures like the default).
        /// </para>
        /// </summary>
        internal static string SelectComposition(string? overrideValue, bool fewProcessors, bool liteMode = false)
        {
            var value = overrideValue?.Trim().ToLowerInvariant();
            return value switch
            {
                "lowlatency" or "dcomp" or "winui" or "redirection" or "swapchain" or "default" => value,
                _ => fewProcessors || liteMode ? "lowlatency" : "default",
            };
        }

        /// <summary>
        /// Whether lite mode is on in the saved settings. The composition mode is fixed when the window is created,
        /// so it follows the saved value: turning lite mode on changes the mode at the next start.
        /// </summary>
        internal static bool SavedLiteMode()
        {
            try
            {
                return ViewerSettings.Load().WorldLiteMode;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return false;
            }
        }

        /// <summary>UI (world render) thread priority.</summary>
        public static ThreadPriority UiPriority(bool fewProcessors)
        {
            return fewProcessors ? ThreadPriority.BelowNormal : UiThreadPriority.Default;
        }

        /// <summary>Composition (toolkit render) thread priority.</summary>
        public static ThreadPriority RenderPriority(bool fewProcessors)
        {
            return fewProcessors ? ThreadPriority.BelowNormal : ThreadPriority.Normal;
        }

        /// <summary>Priority of threads that feed frames without blocking them (the avatar animation tick).</summary>
        public static ThreadPriority FrameFeedPriority(bool fewProcessors)
        {
            return fewProcessors ? ThreadPriority.BelowNormal : ThreadPriority.Normal;
        }

        /// <summary>Priority of decode, mesh-build and other background threads.</summary>
        public static ThreadPriority WorkerPriority(bool fewProcessors)
        {
            return fewProcessors ? ThreadPriority.Lowest : ThreadPriority.Normal;
        }

        /// <summary>Switches the policy at run time (diagnostics A/B) and re-applies the UI thread priority.</summary>
        public static void SetFewProcessors(bool value)
        {
            if (s_fewProcessors == value)
            {
                return;
            }

            s_fewProcessors = value;
            UiThreadPriority.Apply(UiPriority(value));
            Changed?.Invoke();
        }

        /// <summary>
        /// Call from a dedicated background thread each time it wakes: keeps its priority in step with the policy.
        /// </summary>
        public static void ApplyToWorkerThread()
        {
            SetCurrent(WorkerPriority(s_fewProcessors));
        }

        /// <summary>Like <see cref="ApplyToWorkerThread"/>, for the avatar animation tick thread.</summary>
        public static void ApplyToFrameFeedThread()
        {
            SetCurrent(FrameFeedPriority(s_fewProcessors));
        }

        /// <summary>
        /// Call on the toolkit's render thread (<c>RenderThreadPriorityHook</c>). Does nothing on the UI thread,
        /// which some platforms also composite on.
        /// </summary>
        public static void ApplyToRenderThread()
        {
            if (Dispatcher.UIThread.CheckAccess() == true)
            {
                return;
            }

            var desired = RenderPriority(s_fewProcessors);
            if (SetCurrent(desired) == true)
            {
                Volatile.Write(ref s_renderThreadApplied, (int)desired);
            }
        }

        private static bool SetCurrent(ThreadPriority priority)
        {
            var thread = Thread.CurrentThread;
            if (thread.Priority == priority)
            {
                return true;
            }

            try
            {
                thread.Priority = priority;
                return true;
            }
            catch (Exception exception) when (exception is ThreadStateException or PlatformNotSupportedException)
            {
                Trace.TraceWarning($"Thread priority unchanged: {exception.Message}");
                return false;
            }
        }
    }
}
