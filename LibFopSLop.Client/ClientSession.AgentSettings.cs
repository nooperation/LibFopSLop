using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>The last home position the simulator accepted and echoed, or null before one is set.</summary>
    public sealed record HomeLocationState(ulong RegionHandle, System.Numerics.Vector3 Position);

    public sealed record HomeLocationUpdatedEvent(HomeLocationState Home) : ClientEvent;

    /// <summary>Published after the AgentPreferences default object permission masks are accepted.</summary>
    public sealed record DefaultObjectPermissionsUpdatedEvent(ObjectPermissionBits Group, ObjectPermissionBits Everyone, ObjectPermissionBits NextOwner) : ClientEvent;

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
        private AgentPreferences? _agentPreferences;
        private volatile bool _defaultObjectPermissionsSent;

        /// <summary>The viewer's MIN_HOVER_Z/MAX_HOVER_Z applied to the saved and posted hover offset (llvoavatar.cpp:128-129).</summary>
        private const float MinimumHoverHeight = -3f;
        private const float MaximumHoverHeight = 3f;

        private static float ClampHoverHeight(float height)
        {
            return Math.Clamp(height, MinimumHoverHeight, MaximumHoverHeight);
        }

        private AgentPreferences? LoadAgentPreferences(Guid agentId)
        {
            if (_services.AgentPreferencesStore is not { } store)
            {
                return null;
            }

            try
            {
                return store.Load(agentId);
            }
            catch (Exception)
            {
                // Persistence is best-effort; an unreadable store must not fail region entry.
                return null;
            }
        }

        private void ApplySavedAgentPreferences(AgentPreferences saved)
        {
            var hover = ClampHoverHeight(saved.HoverHeight);
            _hoverHeight = hover;
            _defaultObjectPermissions = (saved.DefaultGroup, saved.DefaultEveryone, saved.DefaultNextOwner);
            _agentPreferences = saved with { HoverHeight = hover };
        }

        /// <summary>Persists the current values; storage failures are ignored after the network write succeeded.</summary>
        private void SaveAgentPreferences()
        {
            if (_services.AgentPreferencesStore is not { } store || _login is not { } login)
            {
                return;
            }

            var defaults = _defaultObjectPermissions;
            var preferences = new AgentPreferences(
                _hoverHeight,
                defaults?.Group ?? AgentPreferences.ViewerDefaults.DefaultGroup,
                defaults?.Everyone ?? AgentPreferences.ViewerDefaults.DefaultEveryone,
                defaults?.NextOwner ?? AgentPreferences.ViewerDefaults.DefaultNextOwner);
            _agentPreferences = preferences;
            try
            {
                store.Save(login.Agent, preferences);
            }
            catch (Exception)
            {
                // Best-effort, matching the viewer's settings-file writes.
            }
        }

        /// <summary>
        /// Posts the viewer default object permission masks to AgentPreferences. LLFloaterPermsDefault retries any HTTP
        /// failure five times, five seconds apart; the same budget is applied here through the session clock.
        /// </summary>
        public async Task SetDefaultObjectPermissionsAsync(ObjectPermissionBits group, ObjectPermissionBits everyone, ObjectPermissionBits nextOwner, CancellationToken token)
        {
            // getGroupPerms adds PERM_MOVE when sharing is enabled and getNextOwnerPerms always starts with PERM_MOVE
            // (llfloaterperms.cpp:61-95).
            const ObjectPermissionBits Allowed = ObjectPermissionBits.Copy | ObjectPermissionBits.Modify
                | ObjectPermissionBits.Transfer | ObjectPermissionBits.Move;
            if ((group & ~Allowed) != 0 || (everyone & ~Allowed) != 0 || (nextOwner & ~Allowed) != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(group), "Only copy, modify, transfer and move masks can be defaults.");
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
                    // LLFloaterPermsDefault::setCapSent(true) keeps later region starts from re-posting the saved
                    // values for the rest of the process.
                    _defaultObjectPermissions = (group, everyone, nextOwner);
                    _defaultObjectPermissionsSent = true;
                    SaveAgentPreferences();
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
                _homeLocation = home;
                _events.TryWrite(new HomeLocationUpdatedEvent(home));
            }

            var accepted = reply.Success && reply.Position is not null;
            stop.Token.ThrowIfCancellationRequested();
            return accepted;
        }
        // What the server confirmed since the login response
        private volatile string? _confirmedMaturity;

        private int PreferredMaturityValue => MaturityValue(_confirmedMaturity ?? _login?.AgentRegionAccess);

        /// <summary>How far the clock of the grid was ahead of this computer's at the sign-in; null when the grid did not say.</summary>
        public TimeSpan? ClockOffset => _login?.ClockOffset;

        /// <summary>The highest content rating the account may see.</summary>
        public MaturityPreference MaximumContentAccess => ContentAccess(MaturityValue(_login?.AgentAccessMax));

        /// <summary>The highest content rating the resident wants to see, never above what the account may see.</summary>
        public MaturityPreference PreferredContentAccess
            => ContentAccess(Math.Min(MaturityValue(_login?.AgentAccessMax), PreferredMaturityValue));

        private static MaturityPreference ContentAccess(int value)
        {
            return value switch
            {
                >= 42 => MaturityPreference.Adult,
                >= 21 => MaturityPreference.Mature,
                _ => MaturityPreference.Pg,
            };
        }

        /// <summary>Writes the maximum maturity preference through UpdateAgentInformation and returns the server echo.</summary>
        public async Task<MaturityPreference> SetMaturityPreferenceAsync(MaturityPreference preference, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var confirmed = await _services.CapabilitiesHttp!.SetMaturityPreferenceAsync(context.Grants, preference, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            _confirmedMaturity = confirmed switch
            {
                MaturityPreference.Adult => "A",
                MaturityPreference.Mature => "M",
                _ => "PG",
            };
            return confirmed;
        }
    }
}
