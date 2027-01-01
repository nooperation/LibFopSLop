using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>One conversation-log row as the list shows it (llfloaterconversationlog / llconversationloglistitem).</summary>
    public sealed record ConversationLogRow(ConversationLogEntry Entry, bool IsKept = true, bool IsOnGrid = false)
    {
        public string Title => Entry.HasOfflineMessages ? $"{Entry.Name} (unread offline messages)" : Entry.Name;

        public string Detail => $"{TypeText} · {Entry.LocalTime.ToString("g", CultureInfo.CurrentCulture)}{(IsKept ? string.Empty : " · from the grid")}";

        public string TypeText => Entry.Type switch
        {
            ConversationLogType.Direct => "Instant message",
            ConversationLogType.Group => "Group chat",
            _ => "Conference",
        };

        public string AccessibleName => $"{Title}, {Detail}";

        /// <summary>A chat with one of these residents. Groups and conferences go on when somebody in them is blocked.</summary>
        public bool IsWith(IReadOnlySet<Guid> residents) => Entry.Type == ConversationLogType.Direct && residents.Contains(Entry.ParticipantId);

        /// <summary>
        /// The kept rows and the chats the grid remembers, one row for each chat, newest first. The later of both times counts:
        /// the grid also knows what was written elsewhere.
        /// </summary>
        public static List<ConversationLogRow> Merge(IEnumerable<ConversationLogEntry> kept, IEnumerable<GridConversation> grid, Guid selfId)
        {
            // A file of another viewer may name a chat twice
            var rows = kept.GroupBy(static entry => entry.SessionId).ToDictionary(static chat => chat.Key, static chat => new ConversationLogRow(chat.MaxBy(static entry => entry.Time)!));
            foreach (var chat in grid)
            {
                var session = ConversationLog.DirectSessionId(selfId, chat.ResidentId);
                var time = chat.LastMessage.ToUnixTimeSeconds();
                rows[session] = rows.TryGetValue(session, out var row)
                    ? row with { Entry = row.Entry with { Time = Math.Max(row.Entry.Time, time) }, IsOnGrid = true }
                    : new ConversationLogRow(new ConversationLogEntry(time, ConversationLogType.Direct, false, chat.Name, chat.ResidentId, session, chat.Name), IsKept: false, IsOnGrid: true);
            }

            return [.. rows.Values.OrderByDescending(static row => row.Entry.Time)];
        }
    }

    /// <summary>
    /// CL2: the Conversation Log floater (llfloaterconversationlog.cpp). Rows come from
    /// <see cref="MainViewModel.ConversationLog"/>, newest first; the list is rebuilt at most once a second, and
    /// only when the log's revision moved, so a busy group chat does not rebuild it on every line.
    /// </summary>
    public partial class ConversationLogWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(1) };
        private long _shownRevision = -1;
        private string _shownFilter = string.Empty;
        private IReadOnlySet<Guid> _shownBlocked = new HashSet<Guid>();
        private readonly CancellationTokenSource _closed = new();
        private IReadOnlyList<GridConversation> _gridChats = [];
        private string _gridState = string.Empty;
        private bool _isSaving;

        public ConversationLogWindow()
        {
            InitializeComponent();
        }

        public ConversationLogWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            _refreshTimer.Tick += (_, _) => Refresh();
            FilterBox.TextChanged += (_, _) => Refresh();
            EntryList.SelectionChanged += (_, _) => UpdateButtons();
            Opened += (_, _) =>
            {
                Refresh();
                _refreshTimer.Start();
                _ = ReadGridAsync();
            };
            Closed += (_, _) =>
            {
                _refreshTimer.Stop();
                _closed.Cancel();
            };
        }

        private ConversationLogRow? SelectedRow => EntryList.SelectedItem as ConversationLogRow;

        private ConversationLogEntry? Selected => SelectedRow?.Entry;

        /// <summary>Asks the grid for the chats it remembers, once for each time the window opens.</summary>
        private async Task ReadGridAsync()
        {
            if (_owner is not { IsConnected: true } owner)
            {
                return;
            }

            _gridState = " Asking the grid for more…";
            ShowAgain();
            try
            {
                _gridChats = await owner.ReadGridConversationsAsync(_closed.Token);
                _gridState = string.Empty;
            }
            catch (OperationCanceledException) when (_closed.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                _gridState = $" The grid's chats could not be read. {ErrorText.Describe(exception)}";
            }

            ShowAgain();
        }

        private void ShowAgain()
        {
            _shownRevision = -1;
            Refresh();
        }

        private void OnGridChanged(object? sender, RoutedEventArgs e) => ShowAgain();

        private void Refresh()
        {
            if (_owner is null)
            {
                return;
            }

            var filter = FilterBox.Text?.Trim() ?? string.Empty;
            var revision = _owner.ConversationLog.Revision;
            var blocked = _owner.BlockedResidents();
            if (revision == _shownRevision && blocked.SetEquals(_shownBlocked) && string.Equals(filter, _shownFilter, StringComparison.Ordinal))
            {
                return;
            }

            _shownRevision = revision;
            _shownFilter = filter;
            _shownBlocked = blocked;
            var selectedSession = Selected?.SessionId;
            var rows = ConversationLogRow.Merge(_owner.ConversationLog.Snapshot(), GridBox.IsChecked == true ? _gridChats : [], _owner.SelfId)
                .Where(row => filter.Length == 0 || row.Entry.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
                .ToList();
            var hidden = rows.Count(row => row.IsWith(blocked));
            BlockedBox.IsVisible = hidden > 0;
            if (hidden > 0 && BlockedBox.IsChecked != true)
            {
                rows.RemoveAll(row => row.IsWith(blocked));
            }

            EntryList.ItemsSource = rows;
            EntryList.SelectedItem = rows.FirstOrDefault(row => row.Entry.SessionId == selectedSession);
            var count = rows.Count == 0
                ? _owner.ConversationLogEnabled ? "No past conversations yet." : string.Empty
                : $"{rows.Count} conversation{(rows.Count == 1 ? string.Empty : "s")}.";
            var logging = _owner.ConversationLogEnabled
                ? string.Empty
                : " Conversation logging is off. Turn on chat logging in Preferences to keep a list of past conversations.";
            StatusText.Text = (count + logging + _gridState).Trim();
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            var entry = Selected;
            var connected = _owner?.IsConnected == true;
            OpenButton.IsEnabled = entry is not null && connected;
            TranscriptButton.IsEnabled = entry is not null;
            ProfileButton.IsEnabled = entry is not null && connected && entry.Type != ConversationLogType.AdHoc;
            // What only the grid has cannot be removed from here
            RemoveButton.IsEnabled = SelectedRow?.IsKept == true;
            SaveButton.IsEnabled = SelectedRow?.IsOnGrid == true && connected && _isSaving == false;
            ClearButton.IsEnabled = _owner?.ConversationLog.Count > 0;
        }

        private async void OnOpenClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null && Selected is { } entry)
            {
                await _owner.OpenLoggedConversationAsync(entry);
            }
        }

        private void OnEntryDoubleTapped(object? sender, TappedEventArgs e)
        {
            OnOpenClick(sender, e);
        }

        private void OnEntryContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (_owner is not { } owner || ResidentMenu.RowOf<ConversationLogRow>(EntryList, e) is not { } row)
            {
                return;
            }

            // The entries are the buttons below, which follow the chosen row
            EntryList.SelectedItem = row;
            var menu = new ContextMenu();
            foreach (var button in new[] { OpenButton, TranscriptButton, SaveButton, RemoveButton })
            {
                var item = ResidentMenu.CreateMenuItem($"{button.Content}", () => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                item.IsEnabled = button.IsEnabled;
                menu.Items.Add(item);
            }

            if (owner.IsConnected && row.Entry.Type != ConversationLogType.AdHoc)
            {
                var other = new MenuItem { Header = ResidentMenu.WithoutAccessKey(row.Entry.Name) };
                if (row.Entry.Type == ConversationLogType.Group)
                {
                    GroupMenu.AddTo(other.Items, owner, this, row.Entry.ParticipantId, row.Entry.Name);
                }
                else
                {
                    ResidentMenu.AddTo(other.Items, owner, this, row.Entry.ParticipantId, row.Entry.Name);
                }

                menu.Items.Add(new Separator());
                menu.Items.Add(other);
            }

            menu.Open(EntryList);
            e.Handled = true;
        }

        private async void OnTranscriptClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || Selected is not { } entry)
            {
                return;
            }

            TranscriptBox.IsVisible = true;
            TranscriptBox.Text = SelectedRow is { IsKept: false } ? await ReadFromGridAsync(entry) : await _owner.ReadLoggedTranscriptAsync(entry);
            TranscriptBox.CaretIndex = TranscriptBox.Text?.Length ?? 0;
        }

        /// <summary>The last hundred messages of a chat that only the grid has.</summary>
        private async Task<string> ReadFromGridAsync(ConversationLogEntry entry)
        {
            TranscriptBox.Text = "Reading…";
            try
            {
                var lines = await _owner!.ReadGridTranscriptAsync(entry.ParticipantId, 1, null, _closed.Token);
                return lines.Count == 0
                    ? "The grid keeps no messages of this conversation."
                    : string.Join(Environment.NewLine, lines.GroupBy(line => line.Time.Date).SelectMany(day => day.Select(line => $"{line.Time:HH:mm:ss} {line.Text}").Prepend($"— {day.Key:D} —")));
            }
            catch (Exception exception)
            {
                return $"The messages could not be read. {ErrorText.Describe(exception)}";
            }
        }

        private async void OnSaveClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is not { } entry)
            {
                return;
            }

            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save the chat",
                SuggestedFileName = string.Concat(entry.Name.Split(Path.GetInvalidFileNameChars())) + ".txt",
                DefaultExtension = "txt",
                FileTypeChoices = [FilePickerFileTypes.TextPlain],
            });
            if (file?.TryGetLocalPath() is { } path)
            {
                await SaveAsync(entry, path);
            }
        }

        internal async Task SaveAsync(ConversationLogEntry entry, string path)
        {
            if (_owner is null || _isSaving)
            {
                return;
            }

            _isSaving = true;
            UpdateButtons();
            try
            {
                var progress = new Progress<int>(read =>
                {
                    if (_isSaving)
                    {
                        StatusText.Text = $"Reading the chat with {entry.Name}: {read} messages…";
                    }
                });
                var saved = await _owner.SaveGridTranscriptAsync(entry.ParticipantId, path, progress, _closed.Token);
                _isSaving = false;
                StatusText.Text = $"{saved} messages with {entry.Name} saved to {path}.";
            }
            catch (Exception exception)
            {
                _isSaving = false;
                StatusText.Text = $"The chat was not saved. {ErrorText.Describe(exception)}";
            }

            UpdateButtons();
        }

        private void OnProfileClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || Selected is not { } entry)
            {
                return;
            }

            if (entry.Type == ConversationLogType.Group)
            {
                _owner.RequestGroupInfo(entry.ParticipantId, entry.Name);
            }
            else
            {
                _owner.RequestResidentProfile(entry.ParticipantId, entry.Name, isKnown: true);
            }
        }

        private void OnRemoveClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null && Selected is { } entry)
            {
                var index = EntryList.SelectedIndex;
                _owner.RemoveLoggedConversation(entry);
                Refresh();
                EntryList.ChooseNear(index);
            }
        }

        private async void OnClearClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null)
            {
                return;
            }

            // LLConversationLog::onClearLog asks first (PreferenceChatClearLog).
            var confirmed = await new ConfirmWindow(
                "Clear conversation log",
                "Remove every conversation from the log? Transcripts are kept.").ShowDialog<bool>(this);
            if (confirmed)
            {
                _owner.ClearConversationLog();
                Refresh();
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
