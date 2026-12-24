using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private static readonly Guid s_busyPresenceAnimation = AnimationsClient.DoNotDisturbAnimationId;
        internal const string DefaultDoNotDisturbResponse = "This resident has turned on 'Do Not Disturb' and will see your message later.";
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> _doNotDisturbReplies = new();
        private volatile bool _doNotDisturb;
        private volatile string _doNotDisturbResponse = DefaultDoNotDisturbResponse;

        internal bool IsDoNotDisturb => _doNotDisturb;
        internal string DoNotDisturbResponse => _doNotDisturbResponse;

        internal async Task SetDoNotDisturbAsync(bool enabled, string? response, CancellationToken token)
        {
            if (response is not null)
            {
                ArgumentNullException.ThrowIfNull(response);
                _doNotDisturbResponse = response;
            }

            var login = _login ?? throw new InvalidOperationException("Do Not Disturb requires a connected session.");
            _doNotDisturb = enabled;
            // LLIMMgr::updateDNDMessageStatus (llimview.cpp:4057-4071): every set, including the re-send after an
            // arrival, lets each conversation get one more auto-reply.
            _doNotDisturbReplies.Clear();

            var body = SimMessages.SetAnimations(login.Agent, login.Session, [(s_busyPresenceAnimation, enabled)]);
            await QueueObjectPacketAsync(MessageId.AgentAnimation, body, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Sends an automatic reply the way a do-not-disturb response goes out, so the other viewer shows it without
        /// answering it in turn.
        /// </summary>
        internal Task SendAutoResponseAsync(Guid recipient, string text, CancellationToken token)
        {
            if (_login is not { } login)
            {
                throw new InvalidOperationException("An automatic reply requires a ready session.");
            }

            var reply = new SimInstantMessage(login.Agent, recipient, SimMessages.DirectConversation(login.Agent, recipient), InstantDialog.DoNotDisturb, _accountName, text, false);
            return QueueObjectPacketAsync(MessageId.ImprovedInstantMessage, SimMessages.InstantMessage(login.Agent, login.Session, reply), token);
        }

        /// <summary>Whether a do-not-disturb reply may go to this sender; RLV <c>@recvim</c> answers it.</summary>
        internal Func<Guid, bool>? AutoResponsePermitted { get; set; }

        /// <summary>Whether an invitation to a chat session may be taken; RLV <c>@recvim</c> answers it for group chats.</summary>
        internal Func<Guid, bool>? SessionInvitationPermitted { get; set; }

        private void SendDoNotDisturbReply(SimInstantMessage message, Guid ownAgent, Guid sessionId, bool oncePerSession)
        {
            if (_doNotDisturb == false
                || message.Sender == Guid.Empty
                || AutoResponsePermitted?.Invoke(message.Sender) == false
                || message.Recipient != ownAgent
                || (oncePerSession == true && sessionId == Guid.Empty)
                || (oncePerSession == true && _doNotDisturbReplies.TryAdd(sessionId, 0) == false)
                || _login is not { } login)
            {
                return;
            }

            var reply = new SimInstantMessage(ownAgent, message.Sender, sessionId, InstantDialog.DoNotDisturb, _accountName, _doNotDisturbResponse, false);
            var sequence = _circuit.Send(MessageId.ImprovedInstantMessage, SimMessages.InstantMessage(login.Agent, login.Session, reply), reliable: true, zeroCode: true, Now);
            _chatInFlight.Add(sequence);
        }
    }
}
