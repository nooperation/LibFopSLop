using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Automatic answers to residents who are not friends (Preferences, Privacy): offers and invitations are declined
    /// without a prompt, and the first instant message of a conversation gets a text back. Each is its own choice and off
    /// by default.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private readonly HashSet<Guid> _autoAnswered = [];

        /// <summary>
        /// Whether this resident is known not to be a friend. Before the friends list has arrived nobody is, so an offer
        /// that comes with the login is asked about as usual.
        /// </summary>
        private bool IsStranger(Guid agentId)
        {
            return _rosterLoaded == true && agentId != Guid.Empty && agentId != _selfId && IsFriend(agentId) == false;
        }

        /// <summary>A group invitation names its sender but carries no id for them.</summary>
        private bool IsStranger(string name)
        {
            return _rosterLoaded == true
                && _friendMap.Values.Any(friend => string.Equals(BareName(friend.Name), BareName(name), StringComparison.OrdinalIgnoreCase)) == false;
        }

        private static string BareName(string name)
        {
            const string DefaultLastName = " Resident";
            var bare = name.Trim().Replace('.', ' ');
            return bare.EndsWith(DefaultLastName, StringComparison.OrdinalIgnoreCase) ? bare[..^DefaultLastName.Length] : bare;
        }

        private bool AutoDeclines(TeleportMessageEvent offer)
        {
            // A Linden's godlike lure is not an offer to decline
            if (_settings.AutoDeclineTeleportOffers == false || offer.Godlike == true || IsStranger(offer.SenderId) == false)
            {
                return false;
            }

            RecordAutoDecline("teleport offer", offer.SenderId, offer.SenderName);
            _ = DeclineTeleportOfferAsync(offer);
            return true;
        }

        private bool AutoDeclines(FriendshipOfferEvent offer)
        {
            if (_settings.AutoDeclineFriendshipOffers == false || IsStranger(offer.SenderId) == false)
            {
                return false;
            }

            RecordAutoDecline("friendship offer", offer.SenderId, offer.SenderName);
            _ = RespondToFriendshipOfferAsync(offer, accept: false);
            return true;
        }

        private bool AutoDeclines(GroupInvitationEvent invitation)
        {
            if (_settings.AutoDeclineGroupInvitations == false || IsStranger(invitation.SenderName) == false)
            {
                return false;
            }

            RecordAutoDecline("group invitation", invitation.GroupId, invitation.SenderName);
            _ = RespondToGroupInvitationAsync(invitation, accept: false);
            return true;
        }

        private bool AutoDeclines(InventoryOfferEvent offer)
        {
            // Objects and group notices give what the user asked them for
            if (_settings.AutoDeclineInventoryOffers == false || offer.Source != InventoryOfferSource.Resident || IsStranger(offer.SenderId) == false)
            {
                return false;
            }

            RecordAutoDecline("inventory offer", offer.SenderId, offer.SenderName);
            _ = RespondToInventoryOfferAsync(offer, accept: false);
            return true;
        }

        /// <summary>Sends the auto-response once per resident and login. Do Not Disturb has its own answer.</summary>
        private async Task AutoRespondAsync(Guid senderId, ConversationViewModel? conversation)
        {
            var text = _settings.AutoResponseText.Trim();
            if (_settings.AutoResponseEnabled == false || text.Length == 0 || IsDoNotDisturb == true || IsStranger(senderId) == false
                || _session.Client is not { } client || _autoAnswered.Add(senderId) == false)
            {
                return;
            }

            try
            {
                await client.Chat.SendAutoResponseAsync(senderId, text, _sessionLifetime.Token).ConfigureAwait(true);
                if (conversation is not null)
                {
                    AddMessageTo(conversation, "System", Guid.Empty, $"Automatic answer sent: {text}", ChatMessageKind.System, markUnread: false, isOwn: false);
                }

                DiagnosticsHub.Record("auto-answer", "Auto-response sent.", new { senderId });
            }
            catch (Exception exception) when (exception is OperationCanceledException or RlvRestrictedException)
            {
                // The session ended, or @sendim keeps every message in
            }
            catch (Exception exception)
            {
                _autoAnswered.Remove(senderId);
                ReportError(exception);
            }
        }

        private void ResetAutoAnswers() => _autoAnswered.Clear();

        private static void RecordAutoDecline(string kind, Guid id, string name)
        {
            DiagnosticsHub.Record("auto-answer", "Declined automatically.", new { kind, id, name });
        }
    }
}
