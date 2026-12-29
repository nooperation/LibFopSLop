using System.Collections.ObjectModel;
using LibFopSLop.Avalonia.Models;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The list of who is in a group chat: a search, and the order by name or by who spoke last (LLSortRecentSpeakers, llspeakers.cpp:158).</summary>
    public sealed partial class ConversationViewModel
    {
        private readonly Dictionary<Guid, DateTimeOffset> _lastSpoke = [];
        private string _participantSearch = string.Empty;
        private bool _showsSpeakersFirst;

        /// <summary>What the list shows of <see cref="Participants"/>.</summary>
        public ObservableCollection<ChatParticipantViewModel> ShownParticipants { get; } = [];

        public string ParticipantSearch
        {
            get => _participantSearch;
            set
            {
                if (SetProperty(ref _participantSearch, value ?? string.Empty))
                {
                    ShowParticipantRows();
                }
            }
        }

        /// <summary>The user's choice for every chat, passed on by the owner.</summary>
        public bool ShowsSpeakersFirst
        {
            get => _showsSpeakersFirst;
            set
            {
                if (SetProperty(ref _showsSpeakersFirst, value))
                {
                    ShowParticipantRows();
                }
            }
        }

        /// <summary>When a participant last wrote something here since signing in.</summary>
        public DateTimeOffset? LastSpoke(Guid agentId) => _lastSpoke.TryGetValue(agentId, out var when) ? when : null;

        private void ShowParticipantRows()
        {
            var words = _participantSearch.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var rows = Participants
                .Where(participant => words.All(word => participant.Name.Contains(word, StringComparison.CurrentCultureIgnoreCase)))
                .OrderByDescending(participant => _showsSpeakersFirst ? _lastSpoke.GetValueOrDefault(participant.AgentId) : default)
                .ThenBy(static participant => participant.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            if (ShownParticipants.SequenceEqual(rows))
            {
                return;
            }

            ShownParticipants.Clear();
            foreach (var row in rows)
            {
                ShownParticipants.Add(row);
            }
        }

        private void NoteSpeaker(ChatMessage message)
        {
            if (Kind is not (ConversationKind.Group or ConversationKind.Conference) || message.SenderKind != ChatSenderKind.Agent || message.SenderId == Guid.Empty)
            {
                return;
            }

            if (message.Timestamp <= _lastSpoke.GetValueOrDefault(message.SenderId))
            {
                return;
            }

            _lastSpoke[message.SenderId] = message.Timestamp;
            if (_showsSpeakersFirst == false)
            {
                return;
            }

            // One row moves; the others keep their places under the pointer
            for (var index = 0; index < ShownParticipants.Count; index++)
            {
                if (ShownParticipants[index].AgentId == message.SenderId)
                {
                    var target = 0;
                    while (target < index && _lastSpoke.GetValueOrDefault(ShownParticipants[target].AgentId) > message.Timestamp)
                    {
                        target++;
                    }

                    if (target != index)
                    {
                        ShownParticipants.Move(index, target);
                    }

                    return;
                }
            }
        }
    }
}
