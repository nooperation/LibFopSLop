using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>The last home position the simulator accepted and echoed, or null before one is set.</summary>
    public sealed record HomeLocationState(ulong RegionHandle, System.Numerics.Vector3 Position);

    public sealed record HomeLocationUpdatedEvent(HomeLocationState Home) : ClientEvent;

    /// <summary>Published after the AgentPreferences default object permission masks are accepted.</summary>
    public sealed record DefaultObjectPermissionsUpdatedEvent(ObjectPermissionBits Group, ObjectPermissionBits Everyone,
        ObjectPermissionBits NextOwner) : ClientEvent;

    internal sealed partial class ClientSession
    {
        /// <summary>Writes the account language setting through UpdateAgentLanguage.</summary>
        public async Task SetAgentLanguageAsync(string language, bool languageIsPublic, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _services.CapabilitiesHttp!.SetAgentLanguageAsync(context.Grants, language, languageIsPublic, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
        }

        private volatile HomeLocationState? _homeLocation;
        private (ObjectPermissionBits Group, ObjectPermissionBits Everyone, ObjectPermissionBits NextOwner)? _defaultObjectPermissions;

        /// <summary>
        /// Posts the viewer default object permission masks to AgentPreferences. LLFloaterPermsDefault retries any HTTP
        /// failure five times, five seconds apart; the same budget is applied here through the session clock.
        /// </summary>
        public async Task SetDefaultObjectPermissionsAsync(ObjectPermissionBits group, ObjectPermissionBits everyone,
            ObjectPermissionBits nextOwner, CancellationToken token)
        {
            const ObjectPermissionBits Allowed = ObjectPermissionBits.Copy | ObjectPermissionBits.Modify | ObjectPermissionBits.Transfer;
            if ((group & ~Allowed) != 0 || (everyone & ~Allowed) != 0 || (nextOwner & ~Allowed) != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(group), "Only copy, modify and transfer masks can be defaults.");
            }

            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var body = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["default_object_perm_masks"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
                {
                    ["Group"] = new LlsdXml.Scalar<int>((int)group),
                    ["Everyone"] = new LlsdXml.Scalar<int>((int)everyone),
                    ["NextOwner"] = new LlsdXml.Scalar<int>((int)nextOwner),
                }),
            });
            var bytes = System.Text.Encoding.UTF8.GetBytes(LlsdXml.Write(body));
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            var status = 0;
            for (var attempt = 1; attempt <= 5; attempt++)
            {
                var succeeded = false;
                try
                {
                    var response = await WithCapabilityRefreshAsync(context,
                        (grants, ct) => http.SendCapabilityAsync(grants, "AgentPreferences", HttpMethod.Post, ct, bytes, LlsdXml.MediaType),
                        stop.Token).ConfigureAwait(false);
                    status = response.Status;
                    succeeded = status is >= 200 and < 300;
                }
                catch (GridException error)
                {
                    status = error.HttpStatus ?? status;
                }

                stop.Token.ThrowIfCancellationRequested();
                if (succeeded == true)
                {
                    // The viewer's saved perms are re-sent to every new region's capabilities; remember this session's values.
                    _defaultObjectPermissions = (group, everyone, nextOwner);
                    _events.TryWrite(new DefaultObjectPermissionsUpdatedEvent(group, everyone, nextOwner));
                    return;
                }

                if (attempt < 5)
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), _services.Time, stop.Token).ConfigureAwait(false);
                }
            }

            throw new GridException(GridErrorCode.InvalidCapabilityResponse, httpStatus: status);
        }
        internal HomeLocationState? CurrentHomeLocation => _homeLocation;

        /// <summary>Sets home to a region position through the HomeLocation capability.</summary>
        public async Task<bool> SetHomeLocationAsync(System.Numerics.Vector3 position, System.Numerics.Vector3 lookAt, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var reply = await _services.CapabilitiesHttp!.SetHomeLocationDetailedAsync(context.Grants, position, lookAt, stop.Token).ConfigureAwait(false);
            if (reply.Success == true && reply.Position is { } echoed)
            {
                var home = new HomeLocationState(context.Movement.RegionHandle, echoed);
                Volatile.Write(ref _homeLocation, home);
                _events.TryWrite(new HomeLocationUpdatedEvent(home));
            }

            var accepted = reply.Success && reply.Position is not null;
            stop.Token.ThrowIfCancellationRequested();
            return accepted;
        }
        /// <summary>Writes the maximum maturity preference through UpdateAgentInformation and returns the server echo.</summary>
        public async Task<MaturityPreference> SetMaturityPreferenceAsync(MaturityPreference preference, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var confirmed = await _services.CapabilitiesHttp!.SetMaturityPreferenceAsync(context.Grants, preference, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return confirmed;
        }
    }
}