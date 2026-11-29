using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int AnimationAvatarCapacity = 4096;
        private static readonly Guid s_standUpAnimation = new("3da1d753-028a-5446-24f3-9c9b856d9422");
        private readonly Dictionary<Guid, uint> _avatarAnimationPackets = [];
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, AvatarAnimationState> _avatarAnimationStates = new();
        private AvatarAnimationState? _selfAnimationState;
        private bool _animationLimitReported;

        internal AvatarAnimationState? GetObservedAnimationState(Guid avatarId)
        {
            return _avatarAnimationStates.TryGetValue(avatarId, out var state) ? state : null;
        }

        internal IReadOnlyList<AvatarAnimationState> GetObservedAnimationStates()
        {
            return _avatarAnimationStates.Values.ToArray();
        }

        private void ObserveAvatarAnimations(Packet packet, LoginData login)
        {
            if (SimMessages.TryReadAvatarAnimations(packet.Body, out var avatarId, out var animations, out var sources) == false)
            {
                return;
            }
            if (_avatarAnimationPackets.TryGetValue(avatarId, out var previous) == true && unchecked((int)(packet.Sequence - previous)) <= 0)
            {
                return;
            }

            var reservedSelfSlot = _avatarAnimationPackets.ContainsKey(login.Agent) == true ? 0 : 1;
            // LLViewerMessage::process_avatar_animation drops updates whose sender has no known avatar object.
            if (avatarId != login.Agent && _scene.IsKnownAvatar(avatarId) == false)
            {
                return;
            }
            if (avatarId != login.Agent
                && _avatarAnimationPackets.ContainsKey(avatarId) == false
                && _avatarAnimationPackets.Count >= AnimationAvatarCapacity - reservedSelfSlot)
            {
                if (_animationLimitReported == false)
                {
                    _animationLimitReported = true;
                    _events.TryWrite(new AvatarAnimationTrackingLimitEvent(AnimationAvatarCapacity));
                }
                return;
            }

            _avatarAnimationPackets[avatarId] = packet.Sequence;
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
        }
    }
}
