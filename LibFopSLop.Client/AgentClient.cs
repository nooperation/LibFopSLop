using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>Agent self-report messages: pause/resume, field of view, viewport size and velocity interpolation.</summary>
    public sealed class AgentClient
    {
        private readonly SecondLifeClient _client;

        internal AgentClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>
        /// Tells every connected simulator that the client's loop is blocked, exactly like the viewer does before a modal
        /// dialog. The simulator stops sending updates and ignores non-increasing serial numbers, so pair each pause with
        /// <see cref="ResumeAsync"/>. Nothing replies, so the only evidence is that object updates stop arriving.
        /// </summary>
        public Task PauseAsync(CancellationToken token)
        {
            return _client.GetConnectedSession().SendAgentPauseAsync(token);
        }

        /// <summary>Clears <see cref="PauseAsync"/>. Shares the viewer's serial counter; an ignored value never takes effect.</summary>
        public Task ResumeAsync(CancellationToken token)
        {
            return _client.GetConnectedSession().SendAgentResumeAsync(token);
        }

        /// <summary>
        /// Files an abuse report through SendUserReport when the region grants it, otherwise legacy UDP UserReport.
        /// Nothing replies on either path, so completion means the request was queued.
        /// </summary>
        public Task ReportAbuseAsync(AbuseReport report, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(report);
            return _client.GetConnectedSession().ReportAbuseAsync(report, cancellationToken);
        }

        /// <summary>
        /// Files an abuse report with a caller-encoded JPEG2000 screenshot through SendUserReportWithScreenshot: the
        /// report map goes to the capability, the image bytes to the returned uploader, and state=complete is
        /// required (llfloaterreporter.cpp:873-889; llviewerassetupload.cpp:854-980). The region must grant that
        /// capability, otherwise GridException.CapabilityNotGranted is reported.
        /// </summary>
        public Task ReportAbuseAsync(AbuseReport report, ReadOnlyMemory<byte> screenshotJpeg2000, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(report);
            return _client.GetConnectedSession().ReportAbuseAsync(report, screenshotJpeg2000, cancellationToken);
        }

        /// <summary>
        /// Reports the vertical field of view in radians (the viewer's <c>AgentFOV</c>). Values are clamped to the
        /// headless camera's 0.1-3.1 range and a repeat of the last value is not sent. The simulator stores it and
        /// replies nothing; <see cref="FieldOfView"/> is the local readback.
        /// </summary>
        public float? FieldOfView => _client.GetConnectedSession().FieldOfView;

        /// <summary>The login response's event category table, requested with the viewer's "event_categories" option.</summary>
        public IReadOnlyList<Protocol.Http.LoginEventCategory> EventCategories => _client.GetConnectedSession().GetLoginEventCategories();

        /// <summary>The login response's event notification rows that seed the viewer's event notifier.</summary>
        public IReadOnlyList<Protocol.Http.LoginEventNotification> EventNotifications => _client.GetConnectedSession().GetLoginEventNotifications();

        /// <summary>The event ids currently subscribed to after login and any add/remove requests.</summary>
        public IReadOnlyList<uint> EventNotificationIds => _client.GetConnectedSession().GetEventNotificationIds();

        /// <summary>The login response's classified category table.</summary>
        public IReadOnlyList<Protocol.Http.LoginClassifiedCategory> ClassifiedCategories => _client.GetConnectedSession().GetLoginClassifiedCategories();

        public Task SetFieldOfViewAsync(float verticalRadians, CancellationToken token)
        {
            return _client.GetConnectedSession().SendAgentFovAsync(verticalRadians, token);
        }

        /// <summary>Reports the world view size (the viewer's <c>AgentHeightWidth</c>); the height is sent before the width.</summary>
        public Task SetViewportSizeAsync(int height, int width, CancellationToken token)
        {
            return _client.GetConnectedSession().SendAgentHeightWidthAsync(height, width, token);
        }

        /// <summary>
        /// Toggles the simulator's velocity interpolation for this agent (<c>VelocityInterpolateOn</c>/<c>Off</c>).
        /// The template marks both NotTrusted and administrative, so a simulator may ignore them.
        /// </summary>
        /// <summary>
        /// Sets home to the given region position through the HomeLocation capability. The viewer sends the current
        /// position and look-at axis; a <c>true</c> result is the server's acceptance, which it also echoes as a chat alert.
        /// </summary>
        /// <summary>Posts the default object permission masks through AgentPreferences with the viewer retry budget.</summary>
        public Task SetDefaultObjectPermissionsAsync(ObjectPermissionBits group, ObjectPermissionBits everyone, ObjectPermissionBits nextOwner, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SetDefaultObjectPermissionsAsync(group, everyone, nextOwner, cancellationToken);
        }

        /// <summary>The hover offset most recently posted through AgentPreferences.</summary>
        public float HoverHeight => _client.GetConnectedSession().HoverHeight;

        /// <summary>Posts an avatar hover offset through AgentPreferences, matching LLVOAvatarSelf::sendHoverHeight.</summary>
        public Task SetHoverHeightAsync(float height, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SetHoverHeightAsync(height, cancellationToken);
        }

        /// <summary>The last accepted, simulator-echoed home position, or null before one is set.</summary>
        public HomeLocationState? HomeLocation => _client.GetConnectedSession().CurrentHomeLocation;

        public Task<bool> SetHomeLocationAsync(System.Numerics.Vector3 position, System.Numerics.Vector3 lookAt, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SetHomeLocationAsync(position, lookAt, cancellationToken);
        }
        /// <summary>Writes the account language setting through the UpdateAgentLanguage capability.</summary>
        public Task SetLanguageAsync(string language, bool languageIsPublic = false, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(language);
            return _client.GetConnectedSession().SetAgentLanguageAsync(language, languageIsPublic, cancellationToken);
        }

        /// <summary>How far the clock of the grid was ahead of this computer's at the sign-in; null when the grid did not say.</summary>
        public TimeSpan? ClockOffset => _client.GetConnectedSession().ClockOffset;

        /// <summary>The highest content rating the account may see, from the login response.</summary>
        public Protocol.Http.MaturityPreference MaximumContentAccess => _client.GetConnectedSession().MaximumContentAccess;

        /// <summary>The highest content rating the resident chose to see (LLAgentAccess::canAccessMature and canAccessAdult).</summary>
        public Protocol.Http.MaturityPreference PreferredContentAccess => _client.GetConnectedSession().PreferredContentAccess;

        /// <summary>
        /// Writes the maximum maturity preference through UpdateAgentInformation and returns the value the server echoes
        /// back. The echo is the only readback the capability offers.
        /// </summary>
        public Task<Protocol.Http.MaturityPreference> SetMaturityPreferenceAsync(Protocol.Http.MaturityPreference preference, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SetMaturityPreferenceAsync(preference, cancellationToken);
        }
        public Task SetVelocityInterpolationAsync(bool enabled, CancellationToken token)
        {
            return _client.GetConnectedSession().SendVelocityInterpolationAsync(enabled, token);
        }

        /// <summary>True while the viewer-equivalent Do Not Disturb busy animation is asserted.</summary>
        public bool IsDoNotDisturb => _client.GetConnectedSession().IsDoNotDisturb;

        /// <summary>
        /// Turns Do Not Disturb on or off: signals the busy animation and, while on, answers each online direct IM
        /// conversation once with a DoNotDisturb auto-response, matching LLAgent::setDoNotDisturb.
        /// </summary>
        public Task SetDoNotDisturbAsync(bool enabled, string? response = null, CancellationToken cancellationToken = default)
        {
            if (response is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(response);
            }

            return _client.GetConnectedSession().SetDoNotDisturbAsync(enabled, response, cancellationToken);
        }
    }

    internal sealed partial class ClientSession
    {
        private const float MinimumFieldOfView = 0.1f;
        private const float MaximumFieldOfView = 3.1f;

        private uint _pauseSerialNumber;
        private float? _fieldOfView;
        private volatile ViewportSize? _viewportSize;

        private sealed record ViewportSize(ushort Height, ushort Width);

        internal float? FieldOfView => _fieldOfView;

        internal async Task SendAgentPauseAsync(CancellationToken token)
        {
            var login = _login!;
            var serial = unchecked(++_pauseSerialNumber);
            await SendToAllRegionsAsync(MessageId.AgentPause, SimMessages.AgentPause(login.Agent, login.Session, serial), token).ConfigureAwait(false);
        }

        internal async Task SendAgentResumeAsync(CancellationToken token)
        {
            var login = _login!;
            var serial = unchecked(++_pauseSerialNumber);
            await SendToAllRegionsAsync(MessageId.AgentResume, SimMessages.AgentResume(login.Agent, login.Session, serial), token).ConfigureAwait(false);
        }

        internal Task SendAgentFovAsync(float verticalRadians, CancellationToken token)
        {
            var login = _login!;
            if (float.IsFinite(verticalRadians) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(verticalRadians), verticalRadians, "The field of view must be finite.");
            }

            var clamped = Math.Clamp(verticalRadians, MinimumFieldOfView, MaximumFieldOfView);
            if (_fieldOfView == clamped)
            {
                return Task.CompletedTask;
            }

            _fieldOfView = clamped;
            return SendRawAsync(MessageId.AgentFOV, SimMessages.AgentFOV(login.Agent, login.Session, login.CircuitCode, clamped), true, false, token);
        }

        internal Task SendAgentHeightWidthAsync(int height, int width, CancellationToken token)
        {
            var login = _login!;
            ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
            ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(height, ushort.MaxValue);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(width, ushort.MaxValue);
            _viewportSize = new ViewportSize((ushort)height, (ushort)width);
            return SendRawAsync(MessageId.AgentHeightWidth, SimMessages.AgentHeightWidth(login.Agent, login.Session, login.CircuitCode, (ushort)height, (ushort)width), true, false, token);
        }

        internal Task SendVelocityInterpolationAsync(bool enabled, CancellationToken token)
        {
            var login = _login!;
            var kind = enabled == true ? MessageId.VelocityInterpolateOn : MessageId.VelocityInterpolateOff;
            // LLViewerControl::handleVelocityInterpolate sends only to the agent region host, not to neighbours.
            return SendRawAsync(kind, SimMessages.VelocityInterpolate(login.Agent, login.Session), reliable: true, zeroCode: false, token);
        }

        /// <summary>
        /// Sends one agent self-report to the active circuit and every open neighbour, which is what the viewer does for
        /// pause, resume and the interpolation toggles.
        /// </summary>
        private async Task SendToAllRegionsAsync(MessageId kind, byte[] body, CancellationToken token)
        {
            await SendRawAsync(kind, body, true, false, token).ConfigureAwait(false);
            foreach (var link in _neighbors.Values)
            {
                link.Send(kind, body, true);
            }
        }
    }
}
