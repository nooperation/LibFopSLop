using System.Text;
using System.Collections.Concurrent;

namespace LibFopSLop.Client
{
    public sealed class ChatClient
    {
        private const int MaxChatBytes = 1023;

        private readonly SecondLifeClient _client;
        private readonly ConcurrentDictionary<Guid, byte> _muted = new();

        internal ChatClient(SecondLifeClient client)
        {
            _client = client;
        }

        private ClientSession GetConnectedSession()
        {
            return _client.GetConnectedSession();
        }

        /// <summary>Locally suppresses text from a resident or object, including nearby chat from objects owned by that resident. Does not change the grid mute list.</summary>
        public void Mute(Guid id)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
            _client.ThrowIfDisposed();
            _muted.TryAdd(id, 0);
        }

        public void Unmute(Guid id)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
            _client.ThrowIfDisposed();
            _muted.TryRemove(id, out _);
        }

        public bool IsMuted(Guid id)
        {
            _client.ThrowIfDisposed();
            return ContainsMuted(id);
        }

        internal bool ContainsMuted(Guid id)
        {
            return _muted.ContainsKey(id);
        }

        public Task SetTypingAsync(Guid recipient, bool typing, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(recipient, Guid.Empty);
            return GetConnectedSession().SetInstantMessageTypingAsync(recipient, typing, cancellationToken);
        }

        /// <summary>Requests stored messages through the viewer's legacy UDP path. Results arrive as events; there is no end-of-batch packet.</summary>
        public Task RequestOfflineMessagesAsync(CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().RequestOfflineMessagesAsync(cancellationToken);
        }

        /// <summary>Queues departure and stops sending to the conference locally.</summary>
        public Task LeaveConferenceAsync(Guid conferenceId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(conferenceId, Guid.Empty);
            return GetConnectedSession().LeaveConferenceAsync(conferenceId, cancellationToken);
        }

        internal static void ValidateResidentMessage(Guid resident, string text, int maxBytes)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(resident, Guid.Empty);
            ArgumentNullException.ThrowIfNull(text);
            if (text.Contains('\0') || System.Text.Encoding.UTF8.GetByteCount(text) > maxBytes)
            {
                throw new ArgumentException("The message contains NUL or exceeds the UTF-8 limit.", nameof(text));
            }
        }

        public Task SendDirectAsync(Guid recipient, string text, CancellationToken cancellationToken = default)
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

        /// <summary>Queues reliable channel-zero speech locally; it does not confirm reception or display.</summary>
        public Task SendNearbyAsync(string text, CancellationToken cancellationToken = default)
        {
            return SendNearbyAsync(text, NearbyChatKind.Normal, cancellationToken);
        }

        public Task SendNearbyAsync(string text, NearbyChatKind kind, CancellationToken cancellationToken = default)
        {
            if (kind is not (NearbyChatKind.Normal or NearbyChatKind.Whisper or NearbyChatKind.Shout))
            {
                throw new ArgumentOutOfRangeException(nameof(kind));
            }

            return QueueChat(text, kind, Guid.Empty, false, cancellationToken);
        }

        internal Task QueueChat(string text, NearbyChatKind kind, Guid target, bool conference, CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(text);
            if (text.Contains('\0') || Encoding.UTF8.GetByteCount(text) > MaxChatBytes)
            {
                throw new ArgumentException("Chat must contain no NUL and fit in 1023 UTF-8 bytes.", nameof(text));
            }

            cancellationToken.ThrowIfCancellationRequested();
            return _client.GetActiveSession().SendChatAsync(text, kind, target, conference, cancellationToken);
        }
    }
}
