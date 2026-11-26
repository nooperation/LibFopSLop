using System.Numerics;
using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private uint _avatarLocalId;
        private uint _avatarParentId;
        private uint? _avatarSequence;
        private Vector3? _avatarPosition;

        private void ObserveAvatar(Packet packet, LoginData login)
        {
            if (_avatarSequence is uint previous && unchecked((int)(packet.Sequence - previous)) <= 0)
            {
                return;
            }

            if (packet.Message == MessageId.ObjectUpdate && SimMessages.TryReadSelfTransform(packet.Body, login.RegionHandle, login.Agent, out var avatar) == true)
            {
                _avatarLocalId = avatar.LocalId;
                StartOutfitIfAvatarObserved();
                _avatarParentId = avatar.ParentId;
                _avatarSequence = packet.Sequence;
                if (avatar.ParentId == 0)
                {
                    UpdateAvatarPosition(login.RegionHandle, avatar.Position);
                }
            }
            else if (packet.Message == MessageId.ImprovedTerseObjectUpdate
                && _avatarParentId == 0
                && SimMessages.TryReadSelfTersePosition(packet.Body, login.RegionHandle, _avatarLocalId, out var position) == true)
            {
                _avatarSequence = packet.Sequence;
                UpdateAvatarPosition(login.RegionHandle, position);
            }
        }

        private void UpdateAvatarPosition(ulong region, Vector3 position)
        {
            if (_avatarPosition != position)
            {
                _avatarPosition = position;
                if (_ready == true)
                {
                    _events.TryWrite(new AvatarPositionEvent(region, position));
                }
            }
        }

        private async Task InitializeHoverHeightAsync(GridHttp http, RegionContext context)
        {
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["hover_height"] = new LlsdXml.Scalar<double>(0),
            })));

            AvatarHoverInitializationEvent outcome;
            try
            {
                await http.SendCapabilityAsync(context.Grants, "AgentPreferences", HttpMethod.Post, context.Token, body, "application/llsd+xml").ConfigureAwait(false);
                outcome = new AvatarHoverInitializationEvent(true);
            }
            catch (OperationCanceledException) when (context.Token.IsCancellationRequested)
            {
                return;
            }
            catch (GridException error)
            {
                outcome = new AvatarHoverInitializationEvent(false, error.Code.ToString());
            }

            _inbox.Writer.TryWrite(new HoverInitialized(outcome));
        }

        private sealed record HoverInitialized(AvatarHoverInitializationEvent Outcome) : Input;
    }
}
