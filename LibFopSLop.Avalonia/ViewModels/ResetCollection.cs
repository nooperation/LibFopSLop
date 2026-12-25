using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>A shown list that takes all its rows in one change, for lists too long to announce row by row.</summary>
    public sealed class ResetCollection<T> : ObservableCollection<T>
    {
        public void ReplaceAll(IEnumerable<T> rows)
        {
            Items.Clear();
            foreach (var row in rows)
            {
                Items.Add(row);
            }

            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }
}
