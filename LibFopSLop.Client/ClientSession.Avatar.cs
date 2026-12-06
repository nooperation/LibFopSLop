using System.Numerics;
using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record HoverHeightUpdatedEvent(float HoverHeight) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private uint _avatarLocalId;
        private uint _avatarParentId;
        private uint? _avatarSequence;
        private Vector3? _avatarPosition;
        private float _hoverHeight;

        internal float HoverHeight => _hoverHeight;

        /// <summary>
        /// Posts the avatar hover offset through AgentPreferences, matching LLVOAvatarSelf::sendHoverHeight. The
        /// simulator has no reply body to confirm, so the locally applied value is published after the POST succeeds.
        /// </summary>
        public async Task SetHoverHeightAsync(float height, CancellationToken token)
        {
            if (float.IsFinite(height) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(height), "Hover height must be finite.");
            }

            // The viewer clamps the applied offset to MIN_HOVER_Z/MAX_HOVER_Z before sending it
            // (llfloaterhoverheight.cpp:104-119; llvoavatarself.cpp:2818-2836).
            height = ClampHoverHeight(height);
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["hover_height"] = new LlsdXml.Scalar<double>(height),
            })));
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            await WithCapabilityRefreshAsync(context,
                (grants, ct) => http.SendCapabilityAsync(grants, "AgentPreferences", HttpMethod.Post, ct, body, LlsdXml.MediaType),
                stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            _hoverHeight = height;
            SaveAgentPreferences();
            _events.TryWrite(new HoverHeightUpdatedEvent(height));
        }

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

        /// <summary>The region-local root id of this avatar, 0 until its first ObjectUpdate arrives.</summary>
        internal uint SelfAvatarLocalId => _avatarLocalId;

        internal Vector3 CurrentHeading => _motion.Heading;

        internal AvatarLocation? CurrentLocation
        {
            get
            {
                if (_avatarPosition is not { } position || _login is not { } login)
                {
                    return null;
                }

                return new AvatarLocation(login.RegionHandle, position);
            }
        }

        private async Task InitializeHoverHeightAsync(GridHttp http, RegionContext context)
        {
            SimulatorFeatures? features = null;
            try
            {
                features = await GetSimulatorFeaturesAsync(context.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (context.Token.IsCancellationRequested)
            {
                return;
            }
            catch (GridException)
            {
                // An unavailable feature document leaves hover-height support unknown; keep the legacy initialization.
            }

            if (features is { AvatarHoverHeightEnabled: false })
            {
                _inbox.Writer.TryWrite(new HoverInitialized(new AvatarHoverInitializationEvent(false, "AvatarHoverHeightDisabledByRegion")));
                return;
            }

            // LLVOAvatarSelf::sendHoverHeight re-sends the saved value on every region start, not zero.
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["hover_height"] = new LlsdXml.Scalar<double>(_hoverHeight),
            })));

            AvatarHoverInitializationEvent outcome;
            try
            {
                await WithCapabilityRefreshAsync(context,
                    (grants, ct) => http.SendCapabilityAsync(grants, "AgentPreferences", HttpMethod.Post, ct, body, "application/llsd+xml"),
                    context.Token).ConfigureAwait(false);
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
