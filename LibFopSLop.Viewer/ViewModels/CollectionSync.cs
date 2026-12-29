using System.Collections.ObjectModel;

namespace LibFopSLop.Avalonia.ViewModels
{
    internal static class CollectionSync
    {
        /// <summary>
        /// Makes a shown list equal to <paramref name="wanted"/> with as few changes as possible, so a list box or tree keeps its
        /// selection and scroll position for the rows that stay.
        /// </summary>
        public static void Apply<T>(ObservableCollection<T> shown, IReadOnlyList<T> wanted)
            where T : class
        {
            var keep = new HashSet<T>(wanted, ReferenceEqualityComparer.Instance);
            if (shown.Any(keep.Contains) == false)
            {
                shown.Clear();
            }

            for (var index = shown.Count - 1; index >= 0; index--)
            {
                if (keep.Contains(shown[index]) == false)
                {
                    shown.RemoveAt(index);
                }
            }

            var present = new HashSet<T>(shown, ReferenceEqualityComparer.Instance);
            for (var index = 0; index < wanted.Count; index++)
            {
                var row = wanted[index];
                if (index < shown.Count && ReferenceEquals(shown[index], row))
                {
                    continue;
                }

                if (present.Contains(row))
                {
                    shown.Move(IndexFrom(shown, row, index), index);
                }
                else
                {
                    shown.Insert(index, row);
                }
            }
        }

        private static int IndexFrom<T>(ObservableCollection<T> shown, T row, int start)
            where T : class
        {
            var index = start;
            while (ReferenceEquals(shown[index], row) == false)
            {
                index++;
            }

            return index;
        }
    }
}
