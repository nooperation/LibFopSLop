using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// How long nobody has touched the viewer: LLViewerWindow's away timer, which every key, click and mouse movement in
    /// any of its windows starts anew (LL_MIN_AFK_TIME and the idle check in llappviewer.cpp).
    /// </summary>
    public static class IdleClock
    {
        /// <summary>Input this soon after going away does not end it, or choosing Away with the mouse could not work.</summary>
        public static readonly TimeSpan MinimumAway = TimeSpan.FromSeconds(6);

        private static long s_lastInput = Environment.TickCount64;

        /// <summary>Raised for each touch. Mouse movement makes this frequent: handlers must be cheap.</summary>
        public static event Action? Touched;

        public static TimeSpan Idle => TimeSpan.FromMilliseconds(Environment.TickCount64 - Volatile.Read(ref s_lastInput));

        public static void Touch()
        {
            Volatile.Write(ref s_lastInput, Environment.TickCount64);
            Touched?.Invoke();
        }

        /// <summary>Diagnostics: as if nobody had touched the viewer for a while.</summary>
        internal static void Pretend(TimeSpan idle) =>
            Volatile.Write(ref s_lastInput, Environment.TickCount64 - (long)idle.TotalMilliseconds);

        public static bool ShouldGoAway(TimeSpan idle, TimeSpan timeout) => timeout > TimeSpan.Zero && idle >= timeout;

        /// <summary>Listens in every window, also to input something else has handled.</summary>
        public static void Install()
        {
            InputElement.KeyDownEvent.AddClassHandler<TopLevel>(static (_, _) => Touch(), RoutingStrategies.Tunnel, handledEventsToo: true);
            InputElement.PointerPressedEvent.AddClassHandler<TopLevel>(static (_, _) => Touch(), RoutingStrategies.Tunnel, handledEventsToo: true);
            InputElement.PointerMovedEvent.AddClassHandler<TopLevel>(static (_, _) => Touch(), RoutingStrategies.Tunnel, handledEventsToo: true);
            InputElement.PointerWheelChangedEvent.AddClassHandler<TopLevel>(static (_, _) => Touch(), RoutingStrategies.Tunnel, handledEventsToo: true);
        }
    }
}
