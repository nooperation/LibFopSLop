using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Something the quick switcher can open: its name, what kind of thing it is, and what opening it does.</summary>
    public sealed record QuickSwitchEntry(string Name, string Kind, Action Open, int Boost = 0)
    {
        public string AccessibleName => $"{Name}, {Kind}";

        public override string ToString() => AccessibleName;
    }

    /// <summary>
    /// The quick switcher (Ctrl+K): conversations, people, groups and menu commands by a few letters. With nothing typed
    /// it lists the conversations, unread first.
    /// </summary>
    public sealed class QuickSwitchViewModel : ObservableObject
    {
        private const int MaximumResults = 12;
        private const int LeastLettersForMore = 2;
        private readonly IReadOnlyList<QuickSwitchEntry> _entries;
        private readonly Func<string, IReadOnlyList<QuickSwitchEntry>>? _findMore;
        private string _query = string.Empty;
        private int _selectedIndex;

        /// <param name="findMore">Finds what is too much to list beforehand, for two letters or more.</param>
        public QuickSwitchViewModel(IReadOnlyList<QuickSwitchEntry> entries, Func<string, IReadOnlyList<QuickSwitchEntry>>? findMore = null)
        {
            _entries = entries;
            _findMore = findMore;
            Refresh();
        }

        public ObservableCollection<QuickSwitchEntry> Results { get; } = [];

        public string Query
        {
            get => _query;
            set
            {
                if (SetProperty(ref _query, value ?? string.Empty))
                {
                    Refresh();
                }
            }
        }

        public int SelectedIndex
        {
            get => _selectedIndex;
            set => SetProperty(ref _selectedIndex, value);
        }

        public QuickSwitchEntry? Selected => SelectedIndex >= 0 && SelectedIndex < Results.Count ? Results[SelectedIndex] : null;

        public void MoveSelection(int step)
        {
            if (Results.Count > 0)
            {
                SelectedIndex = (SelectedIndex + step + Results.Count) % Results.Count;
            }
        }

        private void Refresh()
        {
            var typed = _query.Trim();
            IEnumerable<QuickSwitchEntry> found;
            if (typed.Length == 0)
            {
                found = _entries.Where(entry => entry.Boost > 0).OrderByDescending(entry => entry.Boost);
            }
            else
            {
                var all = typed.Length >= LeastLettersForMore && _findMore is not null ? _entries.Concat(_findMore(typed)) : _entries;
                var matches = all.Select(entry => (Entry: entry, Score: QuickMatch.Score(typed, entry.Name))).Where(match => match.Score > 0).ToList();
                // Letters with gaps are a guess, shown only when nothing holds what was typed
                var least = matches.Exists(match => match.Score >= QuickMatch.Initials) ? QuickMatch.Initials : 0;
                found = matches
                    .Where(match => match.Score >= least)
                    .OrderByDescending(match => match.Score + match.Entry.Boost)
                    .Select(match => match.Entry);
            }

            Results.Clear();
            foreach (var entry in found.Take(MaximumResults))
            {
                Results.Add(entry);
            }

            SelectedIndex = Results.Count > 0 ? 0 : -1;
        }
    }
}
