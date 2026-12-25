using System.Numerics;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Where the avatar stood in a region that restarts, and when to look for that region again.</summary>
    public sealed record RestartReturn(string RegionName, ulong RegionHandle, Vector3 Position, ulong WaitingIn, DateTimeOffset NextLook, DateTimeOffset GiveUpAt);

    /// <summary>When to leave a region that restarts, and when to go back.</summary>
    public static class RestartEscape
    {
        /// <summary>Late enough to stay a while and to stop it, early enough for a second try.</summary>
        public const int LeaveSeconds = 60;

        public static readonly TimeSpan RetryLeaving = TimeSpan.FromSeconds(15);
        public static readonly TimeSpan LookAgain = TimeSpan.FromMinutes(1);

        // The map still calls the region online for a while after it went down
        private static readonly TimeSpan s_firstLook = TimeSpan.FromSeconds(90);
        private static readonly TimeSpan s_longest = TimeSpan.FromMinutes(45);

        public static bool IsTimeToLeave(RegionRestartTime restart, DateTimeOffset now)
        {
            var remaining = restart.Deadline - now;
            return remaining <= TimeSpan.FromSeconds(LeaveSeconds) && remaining > TimeSpan.Zero && now >= restart.NextTry;
        }

        /// <summary>What the grid answers when the destination is where the avatar stands (live, 2026-12-24).</summary>
        public static bool IsThereAlready(string refusal) => refusal.Contains("closer to destination", StringComparison.OrdinalIgnoreCase);

        public static RestartReturn PlanReturn(string regionName, ulong regionHandle, Vector3 position, ulong waitingIn, DateTimeOffset deadline)
        {
            return new RestartReturn(regionName, regionHandle, position, waitingIn, deadline + s_firstLook, deadline + s_longest);
        }
    }

    /// <summary>The restart to leave before; <paramref name="NextTry"/> keeps a failed teleport from repeating at once.</summary>
    public sealed record RegionRestartTime(DateTimeOffset Deadline, DateTimeOffset NextTry);
}
