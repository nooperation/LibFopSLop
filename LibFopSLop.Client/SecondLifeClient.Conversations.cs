namespace LibFopSLop.Client
{
    public sealed record InstantMessageReceivedEvent(Guid SenderId, string SenderName, string Text) : ClientEvent
    {
        public bool IsOffline { get; init; }
        public DateTimeOffset? SentAt { get; init; }
    }

    public sealed record ConferenceInvitationEvent(Guid ConferenceId, Guid SenderId, string SenderName, string? InitialText) : ClientEvent;

    public sealed record ConferenceMessageReceivedEvent(Guid ConferenceId, Guid SenderId, string SenderName, string Text) : ClientEvent;

    public sealed record InstantMessageTypingEvent(Guid SenderId, string SenderName, bool IsTyping) : ClientEvent;

    public sealed record ObjectInstantMessageEvent(Guid? ObjectId, Guid OwnerId, bool IsGroupOwned, string ObjectName, string Text, bool IsAlert) : ClientEvent;

    public sealed record DoNotDisturbMessageEvent(Guid SenderId, string SenderName, string Text) : ClientEvent;

    public enum TeleportMessageKind { Offer, Request, Declined }

    public sealed record TeleportMessageEvent(Guid SenderId, string SenderName, Guid TransactionId, TeleportMessageKind Kind, string Text) : ClientEvent;

    public sealed class ConferenceException(string code) : Exception(code)
    {
        public string Code { get; } = code;
    }

    public sealed partial class SecondLifeClient
    {
        public Task SetInstantMessageTypingAsync(Guid recipient, bool typing, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(recipient, Guid.Empty);
            return GetConnectedSession().SetInstantMessageTypingAsync(recipient, typing, cancellationToken);
        }

        public Task RequestTeleportFromAsync(Guid resident, string text, CancellationToken cancellationToken = default)
        {
            ValidateResidentMessage(resident, text, 1023);
            return GetConnectedSession().SendTeleportMessageAsync(resident, text, cancellationToken);
        }

        /// <summary>Queues a normal teleport offer to the current location. Text is sent as supplied.</summary>
        public Task OfferTeleportAsync(Guid resident, string text, CancellationToken cancellationToken = default)
        {
            ValidateResidentMessage(resident, text, 254);
            return GetConnectedSession().OfferTeleportAsync(resident, text, cancellationToken);
        }

        /// <summary>Declines an observed offer. Accepting it requires teleport support.</summary>
        public Task DeclineTeleportOfferAsync(Guid transactionId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(transactionId, Guid.Empty);
            return GetConnectedSession().DeclineTeleportOfferAsync(transactionId, cancellationToken);
        }

        /// <summary>Requests stored messages through the viewer's legacy UDP path. Results arrive as events; there is no end-of-batch packet.</summary>
        public Task RequestOfflineMessagesAsync(CancellationToken cancellationToken = default) => GetConnectedSession().RequestOfflineMessagesAsync(cancellationToken);

        /// <summary>Queues departure and stops sending to the conference locally.</summary>
        public Task LeaveConferenceAsync(Guid conferenceId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(conferenceId, Guid.Empty);
            return GetConnectedSession().LeaveConferenceAsync(conferenceId, cancellationToken);
        }

        private static void ValidateResidentMessage(Guid resident, string text, int maxBytes)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(resident, Guid.Empty);
            ArgumentNullException.ThrowIfNull(text);
            if (text.Contains('\0') || System.Text.Encoding.UTF8.GetByteCount(text) > maxBytes)
            {
                throw new ArgumentException("The message contains NUL or exceeds the UTF-8 limit.", nameof(text));
            }
        }

        public Guid GetAgentId() => GetConnectedSession().AgentId;

        public Task SendInstantMessageAsync(Guid recipient, string text, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(recipient, Guid.Empty);
            return QueueChat(text, NearbyChatKind.Normal, recipient, false, cancellationToken);
        }

        /// <summary>Starts an ad-hoc text conference and waits for its simulator-assigned ID.</summary>
        public Task<Guid> StartConferenceAsync(IEnumerable<Guid> invitees, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(invitees);
            var session = GetConnectedSession();
            var agents = invitees.Distinct().ToArray();
            if (agents.Length == 0 || agents.Contains(Guid.Empty) || agents.Contains(session.AgentId))
            {
                throw new ArgumentException("Supply at least one other avatar ID.", nameof(invitees));
            }

            return session.StartConferenceAsync(agents, cancellationToken);
        }

        public Task AcceptConferenceAsync(Guid conferenceId, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().AcceptConferenceAsync(conferenceId, cancellationToken);
        }

        public Task SendConferenceMessageAsync(Guid conferenceId, string text, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(conferenceId, Guid.Empty);
            return QueueChat(text, NearbyChatKind.Normal, conferenceId, true, cancellationToken);
        }
    }
}
