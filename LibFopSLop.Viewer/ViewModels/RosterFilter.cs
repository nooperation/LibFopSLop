using System.Collections.ObjectModel;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// The part of a list whose names hold the typed text and that meets <see cref="Also"/>, in the list's own order. Follows the list; several changes in a
    /// row are taken over at once.
    /// </summary>
    public sealed class RosterFilter<T> : ObservableObject
        where T : class
    {
        private readonly ObservableCollection<T> _source;
        private readonly Func<T, string> _names;
        private readonly Action<Action> _later;
        private string _text = string.Empty;
        private bool _isWaiting;
        private Func<T, bool>? _also;

        public RosterFilter(ObservableCollection<T> source, Func<T, string> names, Action<Action> later)
        {
            _source = source;
            _names = names;
            _later = later;
            _source.CollectionChanged += (_, _) => Refresh();
        }

        public ObservableCollection<T> Shown { get; } = [];

        public string Text
        {
            get => _text;
            set
            {
                if (SetProperty(ref _text, value ?? string.Empty))
                {
                    Apply();
                }
            }
        }

        /// <summary>What an entry has to be besides having the text in its name; null for nothing.</summary>
        public Func<T, bool>? Also
        {
            get => _also;
            set
            {
                _also = value;
                Apply();
            }
        }

        public bool FindsNothing => Shown.Count == 0 && _source.Count > 0;

        /// <summary>Also for a changed name, which the list itself does not report.</summary>
        public void Refresh()
        {
            if (_isWaiting)
            {
                return;
            }

            _isWaiting = true;
            _later(() =>
            {
                _isWaiting = false;
                Apply();
            });
        }

        private void Apply()
        {
            var text = _text.Trim();
            RosterOrdering.Sync(
                Shown,
                _source.Where(item => (_also is null || _also(item))
                    && (text.Length == 0 || _names(item).Contains(text, StringComparison.CurrentCultureIgnoreCase))).ToArray());
            OnPropertyChanged(nameof(FindsNothing));
        }
    }
}
