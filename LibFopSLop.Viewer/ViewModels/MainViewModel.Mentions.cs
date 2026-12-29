using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Who a typed "@" can mean in each chat (LLFloaterChatMentionPicker::getParticipantIds).</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>The others in the chat, for Nearby the closest first. Names <c>@shownames</c> hides are left out.</summary>
        public IReadOnlyList<MentionPerson> MentionPeople(ConversationViewModel? conversation)
        {
            IEnumerable<(Guid AgentId, string Name)> people = (conversation ?? _nearbyConversation) switch
            {
                { Kind: ConversationKind.Nearby } => NearbyAvatars.OrderBy(static avatar => avatar.Distance ?? double.MaxValue).Select(static avatar => (avatar.AgentId, avatar.LegacyName)),
                { Kind: ConversationKind.Direct } direct => [(direct.TargetId, NameWithoutLabel(direct.TargetId, direct.Title))],
                { } group => group.Participants.Select(participant => (participant.AgentId, NameWithoutLabel(participant.AgentId, participant.Name))),
            };
            return people
                .Where(person => person.AgentId != _selfId && person.Name.Length > 0 && RlvHidesName(person.AgentId) == false)
                .Select(person => MentionFor(person.AgentId, person.Name))
                .ToArray();
        }

        /// <summary>Notes who a written "@Name" stands for. Of two people with one name the second goes by the account name.</summary>
        public string PickMention(ConversationViewModel? conversation, MentionPerson person)
        {
            var picked = (conversation ?? _nearbyConversation).PickedMentions;
            var name = picked.TryGetValue(person.Name, out var known) && known != person.AgentId && person.Username.Length > 0 ? person.Username : person.Name;
            picked[name] = person.AgentId;
            DiagnosticsHub.Record("mention", "Mention picked.", new { person.AgentId, name });
            return name;
        }

        private MentionPerson MentionFor(Guid agentId, string name)
        {
            if (_avatarMap.TryGetValue(agentId, out var avatar))
            {
                var shown = avatar.RawDisplayName.Length > 0 && avatar.RawDisplayName != "??" ? avatar.RawDisplayName : WithoutResident(avatar.LegacyName);
                return new MentionPerson(agentId, shown.Length > 0 ? shown : name, avatar.Username);
            }

            // "Display name (account.name)", as the name setting may write it
            var bracket = name.EndsWith(')') ? name.LastIndexOf(" (", StringComparison.Ordinal) : -1;
            return bracket > 0
                ? new MentionPerson(agentId, name[..bracket], name[(bracket + 2)..^1])
                : new MentionPerson(agentId, WithoutResident(name), string.Empty);
        }

        private static string WithoutResident(string name) =>
            name.EndsWith(" Resident", StringComparison.Ordinal) ? name[..^" Resident".Length] : name;
    }
}
