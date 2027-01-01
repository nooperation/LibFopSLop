using System.Collections.ObjectModel;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>A resident the picker can offer: the name shown and why they are in the list.</summary>
    public sealed record ResidentPickerEntry(Guid AgentId, string Name, string Detail)
    {
        public const string OnlineFriend = "Friend, online";
        public const string OfflineFriend = "Friend, offline";
        public const string IsNearby = "Nearby";
        public const string IsRecent = "Recent";
    }

    /// <summary>One choice that applies to everyone picked, such as the role of a group invitation.</summary>
    public sealed record ResidentPickerOption(Guid Id, string Name);

    /// <summary>What was picked.</summary>
    public sealed record ResidentPickerResult(IReadOnlyList<ResidentPickerEntry> Residents, ResidentPickerOption? Option);

    /// <summary>What the picker is for.</summary>
    public sealed record ResidentPickerRequest(string Title, string Hint, string AcceptLabel)
    {
        /// <summary>Residents who are not offered: they are already in the conversation, for example.</summary>
        public IReadOnlySet<Guid> Excluded { get; init; } = new HashSet<Guid>();

        /// <summary>The most that can be picked at once.</summary>
        public int Maximum { get; init; } = 100;

        public string OptionLabel { get; init; } = string.Empty;
        public IReadOnlyList<ResidentPickerOption> Options { get; init; } = [];
    }

    /// <summary>One row of the picker with its check mark.</summary>
    public sealed class ResidentPickerRow : ObservableObject
    {
        private readonly Func<ResidentPickerRow, bool, bool> _choose;
        private bool _isChosen;

        public ResidentPickerRow(ResidentPickerEntry entry, bool isChosen, Func<ResidentPickerRow, bool, bool> choose)
        {
            Entry = entry;
            _isChosen = isChosen;
            _choose = choose;
        }

        public ResidentPickerEntry Entry { get; }
        public string Name => Entry.Name;
        public string Detail => Entry.Detail;
        public string AccessibleName => Detail.Length > 0 ? $"{Name}, {Detail}" : Name;

        public bool IsChosen
        {
            get => _isChosen;
            set
            {
                if (value != _isChosen && _choose(this, value) == true)
                {
                    _isChosen = value;
                }

                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// The resident picker (LLFloaterAvatarPicker, llfloateravatarpicker.cpp): friends and nearby residents at once,
    /// filtered while typing, and everyone else through the grid's name search. Several can be picked, and picks stay
    /// when the list changes.
    /// </summary>
    public sealed class ResidentPickerViewModel : ObservableObject
    {
        private readonly IReadOnlyList<ResidentPickerEntry> _known;
        private readonly Func<string, CancellationToken, Task<IReadOnlyList<(Guid Id, string Name)>>> _search;
        private readonly List<ResidentPickerEntry> _chosen = [];
        private string _query = string.Empty;
        private string _status = string.Empty;
        private bool _isSearching;
        private ResidentPickerOption? _option;

        public ResidentPickerViewModel(
            ResidentPickerRequest request,
            IReadOnlyList<ResidentPickerEntry> known,
            Func<string, CancellationToken, Task<IReadOnlyList<(Guid Id, string Name)>>> search)
        {
            Request = request;
            _known = known.Where(entry => request.Excluded.Contains(entry.AgentId) == false).ToArray();
            _search = search;
            _option = request.Options.Count > 0 ? request.Options[0] : null;
            ShowKnown();
        }

        public ResidentPickerRequest Request { get; }
        public ObservableCollection<ResidentPickerRow> Rows { get; } = [];
        public bool HasOptions => Request.Options.Count > 0;
        public bool CanAccept => _chosen.Count > 0;
        public bool IsSearching => _isSearching;
        public bool CanSearch => _isSearching == false && Query.Trim().Length > 0;

        public string ChosenText => _chosen.Count == 0
            ? "No one chosen yet."
            : $"{_chosen.Count} chosen: {string.Join(", ", _chosen.Select(entry => entry.Name))}";

        /// <summary>The name typed. Typing filters the people already known and drops earlier search results.</summary>
        public string Query
        {
            get => _query;
            set
            {
                if (SetProperty(ref _query, value ?? string.Empty) == true)
                {
                    OnPropertyChanged(nameof(CanSearch));
                    ShowKnown();
                }
            }
        }

        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        public ResidentPickerOption? Option
        {
            get => _option;
            set => SetProperty(ref _option, value);
        }

        public ResidentPickerResult Result => new([.. _chosen], Option);

        /// <summary>Looks the typed name up on the grid; an UUID is taken as it is.</summary>
        public async Task SearchAsync(CancellationToken token)
        {
            var query = Query.Trim();
            if (CanSearch == false)
            {
                return;
            }

            if (Guid.TryParse(query, out var agentId) == true && agentId != Guid.Empty)
            {
                Show([new ResidentPickerEntry(agentId, agentId.ToString("D"), "UUID")]);
                return;
            }

            SetSearching(true);
            Status = "Searching…";
            try
            {
                var matches = await _search(query, token).ConfigureAwait(true);
                if (string.Equals(query, Query.Trim(), StringComparison.Ordinal) == false)
                {
                    return;
                }

                Show(matches.Select(match => _known.FirstOrDefault(entry => entry.AgentId == match.Id)
                    ?? new ResidentPickerEntry(match.Id, match.Name, string.Empty)));
                Status = Rows.Count == 0 ? $"No one named {query} was found." : $"{Rows.Count} found.";
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception error)
            {
                Status = ErrorText.Describe(error);
            }
            finally
            {
                SetSearching(false);
            }
        }

        private void SetSearching(bool searching)
        {
            _isSearching = searching;
            OnPropertyChanged(nameof(CanSearch));
        }

        private void ShowKnown()
        {
            var words = Query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            // Somebody found by a search and chosen stays in the list, to be taken out again
            Show(_known.Concat(_chosen).Where(entry => words.All(word => entry.Name.Contains(word, StringComparison.CurrentCultureIgnoreCase))));
            Status = Rows.Count > 0 ? string.Empty
                : words.Length == 0 ? "No friends or nearby residents to show. Type a name and search."
                : "No friend or nearby resident matches. Search to look everywhere.";
        }

        private void Show(IEnumerable<ResidentPickerEntry> entries)
        {
            Rows.Clear();
            foreach (var entry in entries.Where(entry => Request.Excluded.Contains(entry.AgentId) == false).DistinctBy(entry => entry.AgentId))
            {
                Rows.Add(new ResidentPickerRow(entry, _chosen.Any(chosen => chosen.AgentId == entry.AgentId), Choose));
            }
        }

        private bool Choose(ResidentPickerRow row, bool chosen)
        {
            if (chosen == true)
            {
                if (_chosen.Count >= Request.Maximum)
                {
                    Status = $"No more than {Request.Maximum} can be chosen at once.";
                    return false;
                }

                _chosen.Add(row.Entry);
            }
            else
            {
                _chosen.RemoveAll(entry => entry.AgentId == row.Entry.AgentId);
            }

            OnPropertyChanged(nameof(ChosenText));
            OnPropertyChanged(nameof(CanAccept));
            return true;
        }
    }
}
