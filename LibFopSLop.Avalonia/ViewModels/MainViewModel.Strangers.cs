using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// "Only friends and groups can call or IM me" (VoiceCallsFriendsOnly, llimprocessing.cpp:597, llimview.cpp:3307, 3733).
    /// Unlike there the messages are kept: they are shown when the user opens a chat with the sender, and whoever has
    /// an open chat gets through.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private readonly HeldMessages<ChatMessage> _heldMessages = new();
        private readonly HashSet<Guid> _strangersTold = [];

        private void ResetHeldMessages()
        {
            _heldMessages.Clear();
            _strangersTold.Clear();
        }

        /// <summary>The friends of the login answer are used, so this is right before the friends list is filled.</summary>
        private bool IsKeptOut(Guid agentId, string name)
        {
            if (_settings.HideStrangerMessages == false || agentId == Guid.Empty || agentId == _selfId || _session.Client is not { } client
                || LindenNames.IsLinden(name) || IsFriend(agentId) || HasConversation(ConversationKind.Direct, agentId))
            {
                return false;
            }

            try
            {
                return client.Friends.Buddies.All(friend => friend.AgentId != agentId);
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        private bool HoldsBack(InstantMessageReceivedEvent message, string senderName)
        {
            if (IsKeptOut(message.SenderId, message.SenderName) == false)
            {
                return false;
            }

            // As it would have been shown now. The log gets it at once: a message is delivered only one time
            var title = NameWithoutLabel(message.SenderId, senderName);
            var line = ChatMessage.Create(
                message.SentAt ?? TrueTime.Now,
                message.SenderId,
                message.IsOffline ? $"{title} (offline)" : title,
                message.IsOffline ? message.Text : RlvFilterIncomingInstantMessage(message.Text, message.SenderId),
                ChatMessageKind.Direct,
                isOwn: false,
                _settings,
                title);
            if (IsChatSaved(message.SenderId))
            {
                ChatLogService.Append(_settings, LogNameOf(message.SenderId, message.SenderName, title), line);
            }

            if (_heldMessages.TryAdd(message.SenderId, line, out var isFirstLost) == false && isFirstLost)
            {
                var rest = _settings.LogChat && IsChatSaved(message.SenderId) ? "Further ones are only in your chat log." : "Further ones are not kept.";
                AddMessageTo(_nearbyConversation, "System", Guid.Empty, $"Too many messages wait from people who are not your friends, the last from secondlife:///app/agent/{message.SenderId}/about. {rest}", ChatMessageKind.System, markUnread: false, isOwn: false);
            }

            TellAboutStranger(message.SenderId, senderName, "sent you a message");
            if (message.IsOffline == false && message.NoticeId is null)
            {
                _ = AutoRespondAsync(message.SenderId, conversation: null);
            }

            return true;
        }

        private bool HoldsBack(TeleportMessageEvent request)
        {
            if (request.Kind != TeleportMessageKind.Request || request.Godlike || IsKeptOut(request.SenderId, request.SenderName) == false)
            {
                return false;
            }

            TellAboutStranger(request.SenderId, RlvContactName(request.SenderId, request.SenderName), "asked to teleport to you");
            return true;
        }

        private bool HoldsBack(ConferenceInvitationEvent invitation)
        {
            if (IsKeptOut(invitation.SenderId, invitation.SenderName) == false)
            {
                return false;
            }

            TellAboutStranger(invitation.SenderId, invitation.SenderName, "invited you to a conference");
            _ = DeclineSessionAsync(invitation.ConferenceId, isP2P: false);
            return true;
        }

        private bool HoldsBack(VoiceCallInvitationEvent call)
        {
            if (_groupMap.ContainsKey(call.SessionId) || IsKeptOut(call.CallerId, call.CallerName) == false)
            {
                return false;
            }

            TellAboutStranger(call.CallerId, call.CallerName, "called you");
            _ = DeclineSessionAsync(call.SessionId, call.P2P);
            return true;
        }

        private async Task DeclineSessionAsync(Guid sessionId, bool isP2P)
        {
            try
            {
                if (_session.Client is { } client)
                {
                    await client.Chat.DeclineConferenceAsync(sessionId, isP2P, _sessionLifetime.Token).ConfigureAwait(true);
                }
            }
            catch (Exception exception) when (exception is GridException or InvalidOperationException or ConferenceException or OperationCanceledException)
            {
                DiagnosticsHub.Record("strangers", "Not declined.", new { sessionId, error = exception.Message });
            }
        }

        /// <summary>One line for each person and sign-in, with their name to click.</summary>
        private void TellAboutStranger(Guid agentId, string name, string what)
        {
            DiagnosticsHub.Record("strangers", "Held back.", new { agentId, name, what, held = _heldMessages.Count(agentId) });
            if (_strangersTold.Add(agentId) == false)
            {
                return;
            }

            const string Reason = "Only your friends reach you, as set in Preferences, Privacy. Start a chat with them to read what they wrote.";
            AddMessageTo(_nearbyConversation, "System", Guid.Empty, $"secondlife:///app/agent/{agentId}/about {what}. {Reason}", ChatMessageKind.System, markUnread: false, isOwn: false);
            if (_settings.AnnounceSystemMessages && (_settings.AnnounceOnlyWhenUnfocused == false || IsWindowActive == false))
            {
                Announcer.Announce($"{name} {what}. {Reason}", AnnouncementPriority.Polite);
            }
        }

        /// <summary>Shows what was held back, in a chat that has just been opened.</summary>
        private void ReleaseHeldMessages(ConversationViewModel conversation)
        {
            var held = _heldMessages.Take(conversation.TargetId);
            if (held.Count == 0)
            {
                return;
            }

            foreach (var line in held)
            {
                // Already in the log
                conversation.AddMessage(line, markUnread: false, isActive: true);
            }

            DiagnosticsHub.Record("strangers", "Shown.", new { conversation.TargetId, held.Count });
        }
    }
}
