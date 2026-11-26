namespace LibFopSLop.Client
{
    public sealed record InstantMessageReceivedEvent(Guid SenderId, string SenderName, string Text) : ClientEvent;

    public sealed record ConferenceInvitationEvent(Guid ConferenceId, Guid SenderId, string SenderName, string? InitialText) : ClientEvent;

    public sealed record ConferenceMessageReceivedEvent(Guid ConferenceId, Guid SenderId, string SenderName, string Text) : ClientEvent;

    public sealed class ConferenceException(string code) : Exception(code)
    {
        public string Code { get; } = code;
    }

    public sealed partial class SecondLifeClient
    {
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
