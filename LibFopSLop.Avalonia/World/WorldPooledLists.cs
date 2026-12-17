namespace LibFopSLop.Avalonia.World
{
    /// <summary>Helpers for build-scratch lists kept in static pools.</summary>
    internal static class WorldPooledLists
    {
        /// <summary>
        /// Clears <paramref name="list"/> and, when its capacity is more than twice what this use needed and above
        /// <paramref name="floor"/>, shrinks it to 1.25x the used count. Without this a pooled list keeps the largest
        /// capacity it ever reached: live Ahern held 336 MB of static-build vertex lists sized by an early login build
        /// while the steady builds used a fraction of it.
        /// </summary>
        public static void ClearAndTrim<T>(List<T> list, int floor)
        {
            var used = list.Count;
            list.Clear();
            if (list.Capacity > floor && list.Capacity > used * 2L)
            {
                list.Capacity = Math.Max(floor, used + (used / 4));
            }
        }
    }
}
