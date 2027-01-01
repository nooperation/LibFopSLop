using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The recent notices of all the user's groups. The grid keeps them for about two weeks and has no request for all at once.</summary>
    public sealed class AllNoticesViewModel : ObservableObject, IDisposable
    {
        /// <summary>One group after the other, so that forty groups are no burst.</summary>
        private static readonly TimeSpan s_betweenGroups = TimeSpan.FromMilliseconds(300);
        private static readonly TimeSpan s_longestAnswer = TimeSpan.FromSeconds(10);

        private readonly MainViewModel _owner;
        private readonly GroupNoticeBook _book = new();
        private readonly Dictionary<Guid, GroupNoticeEvent> _texts = [];
        private readonly CancellationTokenSource _closed = new();
        private IReadOnlyList<GroupNoticeEntry> _entries = [];
        private GroupNoticeEntry? _selected;
        private GroupNoticeEntry? _asked;
        private GroupNoticeEvent? _shown;
        private string _filter = string.Empty;
        private int _period;
        private int _wanted;
        private bool _isReading;
        private string _status = string.Empty;

        public AllNoticesViewModel(MainViewModel owner)
        {
            ArgumentNullException.ThrowIfNull(owner);
            _owner = owner;
            _period = owner.LastSignedOutAt is null ? 1 : 0;
            owner.GroupNoticesUpdated += OnNoticesUpdated;
            owner.GroupNoticeDetailReceived += OnDetailReceived;
        }

        public IReadOnlyList<string> Periods { get; } = ["Since I last signed out", "The last 24 hours", "The last week", "All there are"];

        public int Period
        {
            get => _period;
            set
            {
                if (value >= 0 && SetProperty(ref _period, value))
                {
                    Refresh();
                }
            }
        }

        public string Filter
        {
            get => _filter;
            set
            {
                if (SetProperty(ref _filter, value ?? string.Empty))
                {
                    Refresh();
                }
            }
        }

        public IReadOnlyList<GroupNoticeEntry> Entries { get => _entries; private set => SetProperty(ref _entries, value); }

        public string Status { get => _status; private set => SetProperty(ref _status, value); }

        public bool IsReading
        {
            get => _isReading;
            private set
            {
                if (SetProperty(ref _isReading, value))
                {
                    OnPropertyChanged(nameof(CanRead));
                }
            }
        }

        public bool CanRead => IsReading == false;

        public GroupNoticeEntry? Selected
        {
            get => _selected;
            set
            {
                if (SetProperty(ref _selected, value) == false)
                {
                    return;
                }

                Show(value is null ? null : _texts.GetValueOrDefault(value.Notice.Id));
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(Title));
                OnPropertyChanged(nameof(WrittenAt));
                if (value is not null && _shown is null)
                {
                    _ = AskForTextAsync(value);
                }
            }
        }

        public bool HasSelection => Selected is not null;

        public string Title => Selected?.AccessibleName ?? "Choose a notice to read it.";

        public DateTimeOffset? WrittenAt => Selected?.Notice.SentAt;

        public string Text => _shown?.Text ?? (Selected is null ? string.Empty : "Loading…");

        public bool HasItem => _shown is { AttachmentTransactionId: var transaction } && transaction != Guid.Empty;

        public string ItemText => HasItem ? $"Receive \"{_shown!.AttachmentName}\"…" : string.Empty;

        public async Task ReadAsync()
        {
            if (IsReading || _owner.Client is not { } client)
            {
                return;
            }

            IsReading = true;
            _book.Clear();
            _texts.Clear();
            var groups = _owner.Groups.ToArray();
            _wanted = groups.Length;
            string? problem = null;
            Refresh();
            try
            {
                foreach (var group in groups)
                {
                    await client.Groups.RequestNoticeHistoryAsync(group.GroupId, _closed.Token).ConfigureAwait(true);
                    await Task.Delay(s_betweenGroups, _closed.Token).ConfigureAwait(true);
                }

                var asked = TrueTime.UtcNow;
                while (_book.Groups < _wanted && TrueTime.UtcNow - asked < s_longestAnswer)
                {
                    await Task.Delay(200, _closed.Token).ConfigureAwait(true);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception exception)
            {
                problem = ErrorText.Describe(exception);
            }

            IsReading = false;
            Refresh();
            if (problem is not null)
            {
                Status = $"{problem} {Status}";
            }

            var silent = groups.Where(group => _book.Has(group.GroupId) == false).Select(static group => group.Name).ToArray();
            DiagnosticsHub.Record("all-notices", "Read the notices of all groups.", new { groups = _wanted, answered = _book.Groups, notices = _book.Count, silent });
            _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
        }

        public void OpenGroup()
        {
            if (Selected is { } entry)
            {
                _owner.RequestGroupInfo(entry.GroupId, entry.GroupName);
            }
        }

        public void ReceiveItem()
        {
            if (HasItem)
            {
                _owner.RequestGroupNoticeAttachmentOffer(_shown!);
            }
        }

        public void Dispose()
        {
            _closed.Cancel();
            _closed.Dispose();
            _owner.GroupNoticesUpdated -= OnNoticesUpdated;
            _owner.GroupNoticeDetailReceived -= OnDetailReceived;
        }

        private void OnNoticesUpdated(object? sender, MainViewModel.GroupNoticesPayload payload)
        {
            // Also when a group window asked
            _book.Set(payload.GroupId, payload.GroupName, payload.Notices);
            Refresh();
        }

        private async Task AskForTextAsync(GroupNoticeEntry entry)
        {
            if (_owner.Client is not { } client)
            {
                return;
            }

            _asked = entry;
            try
            {
                await client.Groups.RequestNoticeAsync(entry.Notice.Id, _closed.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                // The window was closed
            }
            catch (Exception exception)
            {
                Status = ErrorText.Describe(exception);
            }
        }

        private void OnDetailReceived(object? sender, GroupNoticeEvent notice)
        {
            // The answer names no notice, only its subject, and its id need not be the group's (GroupWindowViewModel)
            if (_asked is not { } asked || string.Equals(asked.Notice.Subject, notice.Subject, StringComparison.Ordinal) == false)
            {
                return;
            }

            _texts[asked.Notice.Id] = notice;
            _asked = null;
            if (Selected?.Notice.Id == asked.Notice.Id)
            {
                Show(notice);
                _owner.Announcer.Announce($"Notice {notice.Subject}. {notice.Text}", AnnouncementPriority.Polite);
            }
        }

        private void Show(GroupNoticeEvent? notice)
        {
            _shown = notice;
            OnPropertyChanged(nameof(Text));
            OnPropertyChanged(nameof(HasItem));
            OnPropertyChanged(nameof(ItemText));
        }

        private void Refresh()
        {
            var now = TrueTime.UtcNow;
            DateTimeOffset? since = Period switch
            {
                0 => _owner.LastSignedOutAt ?? _owner.SignedInAt,
                1 => now.AddDays(-1),
                2 => now.AddDays(-7),
                _ => null,
            };
            var entries = _book.Find(Filter, since);
            var kept = Selected?.Notice.Id;
            if (Entries.SequenceEqual(entries) == false)
            {
                Entries = entries;
                Selected = entries.FirstOrDefault(entry => entry.Notice.Id == kept);
            }

            var answered = $"{_book.Groups} of {Counted.Of(_wanted, "group")}";
            Status = _wanted == 0 ? "You are in no group."
                : IsReading ? $"Reading… {answered} answered, {Counted.Of(entries.Count, "notice")}."
                : $"{Counted.Of(entries.Count, "notice")}{(entries.Count == _book.Count ? string.Empty : $" of {_book.Count}")}. {(_book.Groups >= _wanted ? "All groups answered." : $"{answered} answered; some show their notices only to certain members.")}";
        }
    }
}
