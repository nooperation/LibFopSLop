using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>People there was something to do with since signing in.</summary>
    public sealed partial class MainViewModel
    {
        private readonly RecentPeople _recentPeople = new();

        /// <summary>Newest first, without those whose name <c>@shownames</c> hides.</summary>
        public IReadOnlyList<RecentPerson> ListRecentPeople()
        {
            return _recentPeople.List()
                .Where(person => RlvHidesName(person.AgentId) == false)
                .Select(person => person with { Name = DisplayNameFor(person.AgentId, person.Name) })
                .ToArray();
        }

        private void NoteRecentSpeaker(ConversationViewModel conversation, Guid senderId, string name, ChatMessageKind kind)
        {
            var what = kind switch
            {
                ChatMessageKind.Nearby or ChatMessageKind.Whisper or ChatMessageKind.Shout => "Spoke nearby",
                ChatMessageKind.Direct => "Sent you a message",
                ChatMessageKind.Group => $"Wrote in {conversation.Title}",
                ChatMessageKind.Conference => "Wrote in a conference",
                _ => null,
            };
            if (what is not null && senderId != _selfId)
            {
                // A message that waited has "(offline)" behind the name
                _recentPeople.Add(senderId, kind == ChatMessageKind.Direct ? conversation.Title : name, DateTimeOffset.Now, what);
            }
        }

        private void NoteRecentRecipient(ConversationViewModel conversation)
        {
            if (conversation.Kind == ConversationKind.Direct && conversation.TargetId != _selfId)
            {
                _recentPeople.Add(conversation.TargetId, conversation.Title, DateTimeOffset.Now, "You sent a message");
            }
        }
    }
}
