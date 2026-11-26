using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private uint? _animationPacket;

        private void ObserveAvatarAnimations(Packet packet, LoginData login)
        {
            if (_animationPacket is uint previous && unchecked((int)(packet.Sequence - previous)) <= 0)
            {
                return;
            }
            if (SimMessages.TryReadAvatarAnimations(packet.Body, login.Agent, out var animations, out var sources) == false)
            {
                return;
            }

            _animationPacket = packet.Sequence;
            ObserveAttachmentAnimationSources(animations, sources);
            _motion.ObserveJumpAnimations(animations);
        }
    }
}
