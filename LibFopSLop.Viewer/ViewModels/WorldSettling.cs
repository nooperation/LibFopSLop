namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>When the cover over a world that is coming in may go (<see cref="MainViewModel.IsWorldSettling"/>).</summary>
    internal static class WorldSettling
    {
        /// <summary>How often that is looked at while the cover is there.</summary>
        public static readonly TimeSpan Pace = TimeSpan.FromMilliseconds(100);

        /// <summary>A region sends its objects with pauses in between.</summary>
        private static readonly TimeSpan s_quietFromRegion = TimeSpan.FromSeconds(1.5);

        /// <summary>Objects kept from before come without any.</summary>
        private static readonly TimeSpan s_quietFromMemory = TimeSpan.FromSeconds(0.25);

        /// <param name="elapsed">Since the cover came.</param>
        /// <param name="quiet">Since the number of objects last changed.</param>
        /// <param name="longest">Not to hold it forever where a region keeps sending.</param>
        /// <param name="isBuiltFromMemory">The objects known from before are back in the scene and can be drawn.</param>
        public static bool IsOver(TimeSpan elapsed, TimeSpan quiet, TimeSpan longest, bool isBuiltFromMemory)
        {
            var needed = isBuiltFromMemory ? s_quietFromMemory : s_quietFromRegion;
            return elapsed >= longest || (elapsed >= needed && quiet >= needed);
        }
    }
}
