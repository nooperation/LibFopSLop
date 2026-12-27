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
        // The seat-relative ObjectUpdate position while parented (LLViewerObject's local position under a seat).
        private Vector3? _avatarSeatOffset;
        private AvatarMotionSnapshot? _avatarMotion;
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
                    _avatarSeatOffset = null;
                    UpdateAvatarPosition(login.RegionHandle, avatar.Position);
                    UpdateAvatarMotion(login.RegionHandle, avatar);
                }
                else
                {
                    _avatarSeatOffset = avatar.Position;
                    Volatile.Write(ref _avatarMotion, null);
                }
            }
            else if (packet.Message == MessageId.ImprovedTerseObjectUpdate
                && SimMessages.TryReadSelfTerseTransform(packet.Body, login.RegionHandle, _avatarLocalId, out var terse) == true)
            {
                _avatarSequence = packet.Sequence;
                if (_avatarParentId != 0)
                {
                    // A script moving its sitter (furniture poses) sends the new seat-relative position this way.
                    _avatarSeatOffset = terse.Position;
                    return;
                }

                UpdateAvatarPosition(login.RegionHandle, terse.Position);
                UpdateAvatarMotion(login.RegionHandle, terse);
            }
        }

        private void UpdateAvatarMotion(ulong region, AvatarTransform avatar)
        {
            var previous = Volatile.Read(ref _avatarMotion);
            var scale = avatar.Scale != Vector3.Zero ? avatar.Scale : previous?.Scale ?? Vector3.Zero;
            var motion = new AvatarMotionSnapshot(
                region,
                avatar.Position,
                avatar.Velocity,
                avatar.Acceleration,
                Math.Clamp(avatar.TimeDilation, 0f, 1f),
                scale,
                Now,
                (previous?.Version ?? 0) + 1);
            Volatile.Write(ref _avatarMotion, motion);
        }

        /// <summary>
        /// The last simulator motion sample for this avatar, with the time since it and since the circuit last heard
        /// anything, so a renderer can dead-reckon between sparse updates as LLViewerObject::interpolateLinearMotion does.
        /// </summary>
        internal AvatarMotion? CurrentMotion
        {
            get
            {
                if (Volatile.Read(ref _avatarMotion) is not { } motion || _avatarParentId != 0)
                {
                    return null;
                }

                var now = Now;
                return new AvatarMotion(
                    motion.RegionHandle,
                    motion.Position,
                    motion.Velocity,
                    motion.Acceleration,
                    motion.TimeDilation,
                    motion.Scale,
                    now - motion.ReceivedAt,
                    now - _lastPingReply,
                    motion.Version);
            }
        }

        private sealed record AvatarMotionSnapshot(
            ulong RegionHandle,
            Vector3 Position,
            Vector3 Velocity,
            Vector3 Acceleration,
            float TimeDilation,
            Vector3 Scale,
            TimeSpan ReceivedAt,
            long Version);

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

        /// <summary>Local id of the object the agent's avatar is seated on, or 0 when it is not parented.</summary>
        internal uint SelfAvatarParentLocalId => _avatarParentId;

        /// <summary>
        /// Name-value pairs tracked for an avatar: FirstName, LastName and Title from the full object
        /// update or a NameValuePair message, plus any script-set pairs. Other viewers read Title here
        /// to draw the group-title name-tag line.
        /// </summary>
        internal bool TryGetAvatarNameValues(Guid avatarId, out IReadOnlyDictionary<string, string>? nameValues)
        {
            return _scene.TryGetAvatarNameValues(avatarId, out nameValues);
        }

        /// <summary>The avatars around, the agent's own included. <see cref="ObjectController"/> holds none.</summary>
        internal IReadOnlyList<SceneEntity> ObservedAvatars => _scene.GetAvatars();

        internal SceneEntity? FindAvatar(Guid avatarId)
        {
            return _scene.TryGetAvatar(avatarId, out var avatar) ? avatar : null;
        }

        internal SceneEntity? FindAvatarByLocalId(ulong regionHandle, uint localId)
        {
            return _scene.FindAvatarByLocalId(regionHandle, localId);
        }

        /// <summary>The root of the linkset an avatar sits on; null when it sits on none, or on one not yet known.</summary>
        internal WorldObjectSnapshot? FindSeat(SceneEntity avatar)
        {
            return avatar.ParentLocalId != 0 && Objects.TryGetRootByLocalId(avatar.RegionHandle, avatar.ParentLocalId, out var root) ? root : null;
        }

        /// <summary>Where an avatar is in its region: a sitting one is where its seat puts it.</summary>
        internal Vector3? GetAvatarPosition(SceneEntity avatar)
        {
            if (avatar.Position is not { } position)
            {
                return null;
            }

            if (avatar.ParentLocalId == 0)
            {
                return position;
            }

            return Objects.TryGetObjectByLocalId(avatar.RegionHandle, avatar.ParentLocalId, out var seat)
                && Objects.TryGetWorldTransform(seat.Id, out var seatPosition, out var seatRotation)
                    ? seatPosition + Vector3.Transform(position, seatRotation)
                    : null;
        }

        internal Vector3 CurrentHeading => _motion.PredictHeading(Now);

        internal AvatarLocation? CurrentLocation
        {
            get
            {
                if (_avatarPosition is not { } position || _login is not { } login)
                {
                    return null;
                }

                // Seated, the avatar is where the seat puts it, as LLViewerObject::getPositionAgent composes a
                // child's local position through its parent. The last standing position stayed behind before,
                // which drew a seated self (and its camera) at the spot the sit started from.
                if (_avatarParentId is var parent and not 0
                    && _avatarSeatOffset is { } offset
                    && Objects.TryGetObjectByLocalId(login.RegionHandle, parent, out var seat)
                    && Objects.TryGetWorldTransform(seat.Id, out var seatPosition, out var seatRotation))
                {
                    return new AvatarLocation(login.RegionHandle, seatPosition + Vector3.Transform(offset, seatRotation));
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
                WriteInbox(new HoverInitialized(new AvatarHoverInitializationEvent(false, "AvatarHoverHeightDisabledByRegion")));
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

            WriteInbox(new HoverInitialized(outcome));
        }

        private sealed record HoverInitialized(AvatarHoverInitializationEvent Outcome) : Input;
    }
}
