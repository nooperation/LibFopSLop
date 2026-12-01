namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Pure page arithmetic for folders that contain more item rows than should be realized at once.</summary>
    public static class InventoryPaging
    {
        public static int NextVisibleCount(int currentlyVisible, int total, int pageSize)
        {
            if (total <= 0 || pageSize <= 0)
            {
                return 0;
            }

            var next = (long)Math.Max(0, currentlyVisible) + pageSize;
            return (int)Math.Min(total, next);
        }

        public static bool HasMore(int total, int visible)
        {
            return Math.Max(0, total) > Math.Max(0, visible);
        }

        public static int Remaining(int total, int visible)
        {
            return Math.Max(0, total - Math.Max(0, visible));
        }
    }
}
