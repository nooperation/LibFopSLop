using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.Models;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Adding people to a conversation, and the resident picker behind it.</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Shows a resident picker; the window supplies it. Null when cancelled.</summary>
        public Func<ResidentPickerViewModel, Task<ResidentPickerResult?>>? PickResidentsAsync { get; set; }

        /// <summary>A picker over the friends (online first), the nearby residents and the grid's name search.</summary>
        public ResidentPickerViewModel CreateResidentPicker(ResidentPickerRequest request)
        {
            var friends = Friends
                .OrderByDescending(friend => friend.Online)
                .ThenBy(friend => friend.FormattedName, StringComparer.CurrentCultureIgnoreCase)
                .Select(friend => new ResidentPickerEntry(friend.AgentId, friend.FormattedName, friend.Online ? ResidentPickerEntry.OnlineFriend : ResidentPickerEntry.OfflineFriend));
            // Someone whose name @shownames hides can't be told apart in a list, so they are left out.
            var nearby = NearbyAvatars
                .Where(avatar => IsFriend(avatar.AgentId) == false && RlvHidesName(avatar.AgentId) == false)
                .OrderBy(avatar => avatar.FormattedName, StringComparer.CurrentCultureIgnoreCase)
                .Select(avatar => new ResidentPickerEntry(avatar.AgentId, avatar.FormattedName, ResidentPickerEntry.IsNearby));
            // Who is written with comes before those who were only met
            var recent = Conversations
                .Where(chat => chat.Kind == ConversationKind.Direct && RlvHidesName(chat.TargetId) == false)
                .OrderByDescending(static chat => chat.Messages.Count > 0 ? chat.Messages[^1].Timestamp : DateTimeOffset.MinValue)
                .Select(static chat => new ResidentPickerEntry(chat.TargetId, chat.Title, ResidentPickerEntry.IsRecent))
                .Concat(ListRecentPeople().Select(static person => new ResidentPickerEntry(person.AgentId, person.Name, ResidentPickerEntry.IsRecent)))
                .Where(person => IsFriend(person.AgentId) == false && NearbyAvatars.Any(avatar => avatar.AgentId == person.AgentId) == false);
            var known = friends.Concat(nearby).Concat(recent).Where(entry => entry.AgentId != SelfId).ToArray();
            return new ResidentPickerViewModel(request with { Excluded = request.Excluded.Append(SelfId).ToHashSet() }, known, SearchResidentsForPickerAsync);
        }

        /// <summary>
        /// "Add someone to this conversation" (LLFloaterIMSession::onAddButtonClicked, llfloaterimsession.cpp:386-528): a
        /// conference invites them, an instant message becomes a new conference with the same resident and the new ones.
        /// </summary>
        public async Task AddPeopleToConversationAsync(ConversationViewModel conversation)
        {
            if (conversation.CanAddPeople == false || PickResidentsAsync is not { } pick)
            {
                return;
            }

            var direct = conversation.Kind == ConversationKind.Direct;
            var present = direct
                ? new HashSet<Guid> { conversation.TargetId }
                : conversation.Participants.Select(participant => participant.AgentId).ToHashSet();
            var picker = CreateResidentPicker(new ResidentPickerRequest(
                "Add people to this conversation",
                direct
                    ? $"This starts a new conversation with {conversation.ShownTitle} and the people you choose. Everyone in it is notified."
                    : "The people you choose are invited to this conversation.",
                direct ? "Start conversation" : "Invite")
            {
                Excluded = present,
            });
            if (await pick(picker).ConfigureAwait(true) is not { Residents.Count: > 0 } picked)
            {
                return;
            }

            var added = picked.Residents.Select(resident => resident.AgentId).ToArray();
            if (direct)
            {
                await StartConferenceAsync([conversation.TargetId, .. added], ConferenceTitle.Of([conversation.Title, .. picked.Residents.Select(static resident => resident.Name)])).ConfigureAwait(true);
                return;
            }

            await InviteToConferenceAsync(conversation, picked.Residents).ConfigureAwait(true);
        }

        private async Task InviteToConferenceAsync(ConversationViewModel conversation, IReadOnlyList<ResidentPickerEntry> residents)
        {
            if (_session.Client is not { } client)
            {
                return;
            }

            var ids = residents.Select(resident => resident.AgentId).ToArray();
            try
            {
                await client.Chat.InviteToConferenceAsync(conversation.TargetId, ids, _sessionLifetime.Token).ConfigureAwait(true);
                // The grid hands the invitation over with the next line someone says (seen live 2026-12-24)
                AddLocalInfo(conversation, $"Invited {string.Join(", ", residents.Select(resident => resident.Name))}. The invitation arrives with the next message.");
                DiagnosticsHub.Record("conference", "Conference invitation sent.", new { conferenceId = conversation.TargetId, members = ids });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("conference", "Conference invitation failed.", new { conferenceId = conversation.TargetId, members = ids, error = exception.Message });
                AddLocalInfo(conversation, ErrorText.Describe(exception), ChatMessageKind.Error);
            }
        }

        /// <summary>Picks people for a new conversation: one gets an instant message, several a conference.</summary>
        public async Task StartConversationWithPickedAsync()
        {
            if (PickResidentsAsync is not { } pick)
            {
                return;
            }

            var picker = CreateResidentPicker(new ResidentPickerRequest(
                "New conversation",
                "Choose one person for an instant message, or several for a conversation with all of them.",
                "Start conversation"));
            if (await pick(picker).ConfigureAwait(true) is { } picked)
            {
                await StartConversationWithAsync(picked.Residents).ConfigureAwait(true);
            }
        }

        public async Task StartConversationWithAsync(IReadOnlyList<ResidentPickerEntry> residents)
        {
            switch (residents.Count)
            {
                case 0:
                    return;
                case 1:
                    OpenDirectMessage(residents[0].AgentId, residents[0].Name, isKnown: true);
                    return;
                default:
                    await StartConferenceAsync(residents.Select(resident => resident.AgentId).ToArray(), ConferenceTitle.Of(residents.Select(static resident => resident.Name))).ConfigureAwait(true);
                    return;
            }
        }
    }
}
