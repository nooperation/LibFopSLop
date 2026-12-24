using LibFopSLop.Rlv;

namespace LibFopSLop.Client
{
    /// <summary>What the RLV client does by itself with a teleport offer or request that arrived.</summary>
    public enum RlvTeleportHandling
    {
        /// <summary>Nothing: the application asks the user as usual.</summary>
        None,

        /// <summary>The restrictions accept it without asking (<c>@accepttp</c>, <c>@accepttprequest</c>).</summary>
        Accepted,

        /// <summary>The restrictions forbid it (<c>@tplure</c>, <c>@tprequest</c>, or a seat the user may not leave); the sender is told.</summary>
        Refused,
    }

    public sealed partial class RlvClient
    {
        /// <summary>Shown in place of an instant message the user may not read.</summary>
        public const string BlockedIncomingMessageText = "(This message is hidden by an RLV restriction.)";

        /// <summary>Shown in place of an instant message the user may not send.</summary>
        public const string BlockedOutgoingMessageText = "(This message was not sent because of an RLV restriction.)";

        private const string BlockedIncomingMessageReply = "Automatic reply: an RLV restriction keeps this resident from reading instant messages right now. Please try again later.";
        private const string BlockedTeleportReply = "Automatic reply: an RLV restriction keeps this resident from accepting that right now. Please try again later.";

        /// <summary>
        /// What the client does with this teleport offer or request while RLV is on. The client acts on it itself;
        /// an application uses the answer to leave out its own prompt.
        /// </summary>
        public RlvTeleportHandling GetTeleportHandling(TeleportMessageEvent message)
        {
            ArgumentNullException.ThrowIfNull(message);
            if (Enabled == false)
            {
                return RlvTeleportHandling.None;
            }

            switch (message.Kind)
            {
                case TeleportMessageKind.Offer:
                {
                    if (CanAcceptTeleportOffer(message.SenderId) == false)
                    {
                        return RlvTeleportHandling.Refused;
                    }

                    return Permissions.IsAutoAcceptTp(message.SenderId) == true ? RlvTeleportHandling.Accepted : RlvTeleportHandling.None;
                }
                case TeleportMessageKind.Request:
                {
                    if (Permissions.CanTpRequest(message.SenderId) == false)
                    {
                        return RlvTeleportHandling.Refused;
                    }

                    return Permissions.IsAutoAcceptTpRequest(message.SenderId) == true ? RlvTeleportHandling.Accepted : RlvTeleportHandling.None;
                }
                default:
                {
                    return RlvTeleportHandling.None;
                }
            }
        }

        /// <summary>
        /// The text of an instant message as the user may see it: the message itself, or
        /// <see cref="BlockedIncomingMessageText"/> when <c>@recvim</c> hides it. <paramref name="groupName"/> is set
        /// for group chat.
        /// </summary>
        public string FilterIncomingInstantMessage(string text, Guid senderId, string? groupName = null)
        {
            ArgumentNullException.ThrowIfNull(text);
            if (Enabled == false || Permissions.CanReceiveIM(text, senderId, groupName, groupName is null ? GetAvatarDistance(senderId) : null) == true)
            {
                return text;
            }

            return BlockedIncomingMessageText;
        }

        /// <summary>
        /// A line of nearby chat as the user may see it under <c>@recvchat</c> and <c>@recvemote</c>. As in the
        /// reference, other avatars and objects are filtered; the user's own chat, the user's own attachments, and
        /// owner-say or region-say-to text are not.
        /// </summary>
        public string FilterIncomingChat(NearbyChatEvent chat)
        {
            ArgumentNullException.ThrowIfNull(chat);
            if (Enabled == false || IsFilteredChatSource(chat) == false)
            {
                return chat.Text;
            }

            return Service.Chat.FilterIncoming(chat.Text, chat.SourceId);
        }

        private bool IsFilteredChatSource(NearbyChatEvent chat)
        {
            switch (chat.Source)
            {
                case ChatSource.Agent:
                {
                    return chat.SourceId != _client.GetActiveSessionOrNull()?.AgentId;
                }
                case ChatSource.Object:
                {
                    if (chat.Kind is NearbyChatKind.Owner or NearbyChatKind.Direct)
                    {
                        return false;
                    }

                    return IsOwnAttachment(chat.SourceId) == false;
                }
                default:
                {
                    return false;
                }
            }
        }

        /// <summary>Whether an object is part of something the user wears, HUDs included. An unseen object is not.</summary>
        private bool IsOwnAttachment(Guid objectId)
        {
            var session = _client.GetActiveSessionOrNull();
            if (session is null || session.Objects.TryGetObserved(objectId, out var target) == false)
            {
                return false;
            }

            return Classify(session, GetRoot(session, target)) is RlvPermissionsService.TouchLocation.AttachedSelf or RlvPermissionsService.TouchLocation.Hud;
        }

        private async Task PumpTeleportMessagesAsync(CancellationToken token)
        {
            while (token.IsCancellationRequested == false)
            {
                try
                {
                    using var subscription = _client.Subscribe<TeleportMessageEvent>(64).BufferOnOverflow();
                    await foreach (var message in subscription.ReadAllAsync(token).ConfigureAwait(false))
                    {
                        RememberTeleportOffer(message);
                        try
                        {
                            await HandleTeleportMessageAsync(message, token).ConfigureAwait(false);
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            ActionFailed?.Invoke("teleport", exception);
                        }
                    }

                    return;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    ActionFailed?.Invoke("teleport", exception);
                    await DelayQuietlyAsync(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                }
            }
        }

        private async Task HandleTeleportMessageAsync(TeleportMessageEvent message, CancellationToken token)
        {
            if (EnforceRestrictions == false || message.Kind is not (TeleportMessageKind.Offer or TeleportMessageKind.Request))
            {
                return;
            }

            var handling = GetTeleportHandling(message);
            if (handling == RlvTeleportHandling.None || _client.GetActiveSessionOrNull() is not { } session)
            {
                return;
            }

            if (handling == RlvTeleportHandling.Refused)
            {
                if (message.Kind == TeleportMessageKind.Offer)
                {
                    await session.DeclineTeleportOfferAsync(message.TransactionId, token).ConfigureAwait(false);
                }

                await session.SendAutoResponseAsync(message.SenderId, BlockedTeleportReply, token).ConfigureAwait(false);
                return;
            }

            if (message.Kind == TeleportMessageKind.Offer)
            {
                await RunForcedAsync(() => _client.Teleport.ToLureAsync(message.TransactionId, token)).ConfigureAwait(false);
            }
            else
            {
                await _client.Teleport.OfferAsync(message.SenderId, string.Empty, token).ConfigureAwait(false);
            }
        }

        /// <summary>Tells the sender of an instant message the user may not read that it was not delivered.</summary>
        private async Task RefuseInstantMessageAsync(InstantMessageReceivedEvent message, CancellationToken token)
        {
            // A notice the grid adds under the sender's name (the scripted-agent disclosure, for one) is not a message
            // from them, so it gets no reply
            if (EnforceRestrictions == false
                || message.IsOffline == true
                || message.NoticeId is not null
                || Permissions.CanReceiveIM(message.Text, message.SenderId, null, GetAvatarDistance(message.SenderId)) == true
                || _client.GetActiveSessionOrNull() is not { } session)
            {
                return;
            }

            await session.SendAutoResponseAsync(message.SenderId, BlockedIncomingMessageReply, token).ConfigureAwait(false);
        }
    }
}
