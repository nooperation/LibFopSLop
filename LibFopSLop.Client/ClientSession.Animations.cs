using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int AnimationAvatarCapacity = 4096;
        private readonly Dictionary<Guid, uint> _avatarAnimationPackets = [];
        private AvatarAnimationState? _selfAnimationState;
        private bool _animationLimitReported;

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
            _motion.ObserveJumpAnimations(animations);
        }
    }
}
