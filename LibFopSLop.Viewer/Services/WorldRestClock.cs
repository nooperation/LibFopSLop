using System.Diagnostics;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// When loading for the 3D view may stop because nobody sees it. A look at the chat does not stop it, and a new region
    /// gets the same time to load what is near, so that the view is ready for someone who arrives with the chat in front.
    /// </summary>
    internal sealed class WorldRestClock
    {
        public static readonly TimeSpan Grace = TimeSpan.FromSeconds(30);

        private ulong _region;
        private long _unseenSince;

        /// <param name="region">The region's handle, 0 when signed out.</param>
        /// <param name="now">A <see cref="Stopwatch"/> timestamp.</param>
        public bool ShouldRest(bool isShown, ulong region, long now)
        {
            if (isShown == true || region == 0 || region != _region || _unseenSince == 0)
            {
                _region = region;
                _unseenSince = now;
                return false;
            }

            return Stopwatch.GetElapsedTime(_unseenSince, now) >= Grace;
        }
    }
}
