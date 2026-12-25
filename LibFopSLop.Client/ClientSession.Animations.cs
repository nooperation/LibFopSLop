using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int AnimationAvatarCapacity = 4096;
        private static readonly Guid s_standUpAnimation = new("3da1d753-028a-5446-24f3-9c9b856d9422");
        private readonly Dictionary<(ulong Region, Guid Avatar), uint> _avatarAnimationPackets = [];
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, AvatarAnimationState> _avatarAnimationStates = new();
        private AvatarAnimationState? _selfAnimationState;
        private bool _animationLimitReported;
        private long _avatarAnimationRawPackets;
        private long _avatarAnimationPacketsReceived;
        private long _avatarAnimationDroppedUnknown;
        private long _avatarAnimationDroppedCapacity;
        private Guid _lastAvatarAnimationAvatar;
        private uint _lastAvatarAnimationSequence;

        internal AvatarAnimationState? GetObservedAnimationState(Guid avatarId)
        {
            return _avatarAnimationStates.TryGetValue(avatarId, out var state) ? state : null;
        }

        internal IReadOnlyList<AvatarAnimationState> GetObservedAnimationStates()
        {
            return _avatarAnimationStates.Values.ToArray();
        }

        internal AvatarAnimationDiagnostics GetAvatarAnimationDiagnostics()
        {
            return new AvatarAnimationDiagnostics(
                Interlocked.Read(ref _avatarAnimationRawPackets),
                Interlocked.Read(ref _avatarAnimationPacketsReceived),
                Interlocked.Read(ref _avatarAnimationDroppedUnknown),
                Interlocked.Read(ref _avatarAnimationDroppedCapacity),
                _lastAvatarAnimationAvatar == Guid.Empty ? null : _lastAvatarAnimationAvatar,
                Volatile.Read(ref _lastAvatarAnimationSequence));
        }

        private void ObserveAvatarAnimations(Packet packet, LoginData login, ulong regionHandle)
        {
            if (SimMessages.TryReadAvatarAnimations(packet.Body, out var avatarId, out var animations, out var sources) == false)
            {
                return;
            }
            Interlocked.Increment(ref _avatarAnimationPacketsReceived);
            _lastAvatarAnimationAvatar = avatarId;
            Volatile.Write(ref _lastAvatarAnimationSequence, packet.Sequence);
            // Packet sequences are per-circuit. The viewer does not discard out-of-order AvatarAnimation packets
            // (llviewermessage.cpp process_avatar_animation applies every update); the key is retained only for the
            // per-region capacity bookkeeping below.
            var packetKey = (regionHandle, avatarId);

            var reservedSelfSlot = _avatarAnimationPackets.ContainsKey((regionHandle, login.Agent)) == true ? 0 : 1;
            // LLViewerMessage::process_avatar_animation drops updates whose sender has no known avatar object.
            if (avatarId != login.Agent && _scene.IsKnownAvatar(avatarId) == false)
            {
                Interlocked.Increment(ref _avatarAnimationDroppedUnknown);
                return;
            }
            if (avatarId != login.Agent
                && _avatarAnimationPackets.ContainsKey(packetKey) == false
                && _avatarAnimationPackets.Count >= AnimationAvatarCapacity - reservedSelfSlot)
            {
                Interlocked.Increment(ref _avatarAnimationDroppedCapacity);
                if (_animationLimitReported == false)
                {
                    _animationLimitReported = true;
                    _events.TryWrite(new AvatarAnimationTrackingLimitEvent(AnimationAvatarCapacity));
                }
                return;
            }

            _avatarAnimationPackets[packetKey] = packet.Sequence;
            var signals = animations.Select((animation, index) => new AvatarAnimationSignal(animation.Id, animation.Sequence,
                index < sources.Length && sources[index] != Guid.Empty ? sources[index] : null)).ToArray();
            var state = new AvatarAnimationState(avatarId, packet.Sequence, Array.AsReadOnly(signals));
            _avatarAnimationStates[avatarId] = state;
            if (avatarId == login.Agent)
            {
                Volatile.Write(ref _selfAnimationState, state);
            }
            _events.TryWrite(new AvatarAnimationStateEvent(state));
            if (avatarId != login.Agent)
            {
                return;
            }

            ObserveAttachmentAnimationSources(animations, sources);
            if (_movement is { } movement && animations.Any(animation => animation.Id == s_standUpAnimation) == true)
            {
                _motion.ClearFlying(login, movement);
            }

            _motion.ObserveJumpAnimations(animations);
            ObserveOwnAnimationEnds(state.Animations);
        }
    }
}
