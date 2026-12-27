using LibFopSLop.Avalonia.Models;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The messages before the first page of the history the grid keeps.</summary>
    public sealed partial class ConversationViewModel
    {
        /// <summary>Most rows a transcript keeps when older messages were asked for.</summary>
        public const int MaxTranscriptWithOlder = 10_000;

        private int _capacity = MaxTranscriptMessages;
        private bool _hasOlder;
        private bool _isLoadingOlder;

        /// <summary>The id the next older page ends before; null for the newest page.</summary>
        internal string? OlderCursor { get; private set; }

        /// <summary>True while older messages are put in, which keep the lines being read where they are.</summary>
        internal bool IsInsertingOlder { get; private set; }

        /// <summary>Whether the grid may have messages before the first one shown.</summary>
        public bool HasOlder
        {
            get => _hasOlder;
            private set => SetProperty(ref _hasOlder, value);
        }

        public bool IsLoadingOlder
        {
            get => _isLoadingOlder;
            internal set => SetProperty(ref _isLoadingOlder, value);
        }

        internal void NoteOlder(string? cursor, bool hasOlder)
        {
            OlderCursor = cursor;
            HasOlder = hasOlder;
        }

        /// <summary>
        /// Puts a page of older messages, oldest first, above what is there, and tells how many were new. A row the page repeats is
        /// one that came another way, as a message from while the user was away does.
        /// </summary>
        internal int InsertOlder(IReadOnlyList<ChatMessage> older)
        {
            var shown = new Dictionary<(Guid SenderId, string Text), List<DateTimeOffset>>();
            foreach (var message in _messages.Where(static message => message.IsHistory == false))
            {
                RememberHistoryKey(shown, message);
            }

            var rows = older.Where(message => IsHistoryDuplicate(shown, message) == false).ToList();
            if (rows.Count == 0)
            {
                return 0;
            }

            var added = rows.Count;
            rows.AddRange(_messages);
            _capacity = Math.Clamp(rows.Count + MaxTranscriptMessages, _capacity, MaxTranscriptWithOlder);
            if (rows.Count > MaxTranscriptWithOlder)
            {
                // Full: the oldest stay out, and there is no use in asking for more
                rows.RemoveRange(0, rows.Count - MaxTranscriptWithOlder);
                HasOlder = false;
            }

            IsInsertingOlder = true;
            try
            {
                _messages.ReplaceAll(rows);
                RebuildDisplayMessages();
            }
            finally
            {
                IsInsertingOlder = false;
            }

            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(LastMessagePreview));
            return added;
        }
    }
}
