using Avalonia.Controls;

namespace LibFopSLop.Avalonia.Services
{
    internal static class ListChoice
    {
        /// <summary>After a row was removed: chooses the one that took its place, so that the next one can be removed or read at once.</summary>
        /// <param name="index">The row that was chosen before, or -1.</param>
        public static void ChooseNear(this ListBox list, int index)
        {
            if (index >= 0 && list.ItemCount > 0)
            {
                list.SelectedIndex = Math.Min(index, list.ItemCount - 1);
            }
        }
    }
}
