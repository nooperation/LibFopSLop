using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>One conversation-log row as the list shows it (llfloaterconversationlog / llconversationloglistitem).</summary>
    public sealed record ConversationLogRow(ConversationLogEntry Entry)
    {
        public string Title => Entry.HasOfflineMessages ? $"{Entry.Name} (unread offline messages)" : Entry.Name;

        public string Detail => $"{TypeText} · {Entry.LocalTime.ToString("g", CultureInfo.CurrentCulture)}";

        public string TypeText => Entry.Type switch
        {
            ConversationLogType.Direct => "Instant message",
            ConversationLogType.Group => "Group chat",
            _ => "Conference",
        };

        public string AccessibleName => $"{Title}, {Detail}";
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
            };
            Closed += (_, _) => _refreshTimer.Stop();
        }

        private ConversationLogEntry? Selected => (EntryList.SelectedItem as ConversationLogRow)?.Entry;

        private void Refresh()
        {
            if (_owner is null)
            {
                return;
            }

            var filter = FilterBox.Text?.Trim() ?? string.Empty;
            var revision = _owner.ConversationLog.Revision;
            if (revision == _shownRevision && string.Equals(filter, _shownFilter, StringComparison.Ordinal))
            {
                return;
            }

            _shownRevision = revision;
            _shownFilter = filter;
            var selectedSession = Selected?.SessionId;
            var rows = _owner.ConversationLog.Snapshot()
                .Where(entry => filter.Length == 0 || entry.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
                .Select(entry => new ConversationLogRow(entry))
                .ToList();
            EntryList.ItemsSource = rows;
            EntryList.SelectedItem = rows.FirstOrDefault(row => row.Entry.SessionId == selectedSession);
            StatusText.Text = _owner.ConversationLogEnabled == false
                ? "Conversation logging is off. Turn on chat logging in Preferences to keep a list of past conversations."
                : rows.Count == 0
                    ? "No past conversations yet."
                    : $"{rows.Count} conversation{(rows.Count == 1 ? string.Empty : "s")}.";
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            var entry = Selected;
            var connected = _owner?.IsConnected == true;
            OpenButton.IsEnabled = entry is not null && connected;
            TranscriptButton.IsEnabled = entry is not null;
            ProfileButton.IsEnabled = entry is not null && connected && entry.Type != ConversationLogType.AdHoc;
            RemoveButton.IsEnabled = entry is not null;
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

        private async void OnTranscriptClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || Selected is not { } entry)
            {
                return;
            }

            TranscriptBox.IsVisible = true;
            TranscriptBox.Text = await _owner.ReadLoggedTranscriptAsync(entry);
            TranscriptBox.CaretIndex = TranscriptBox.Text?.Length ?? 0;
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
                _owner.RemoveLoggedConversation(entry);
                Refresh();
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
