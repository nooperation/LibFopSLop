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
        /// Reports the vertical field of view in radians (the viewer's <c>AgentFOV</c>). The simulator stores it and replies
        /// nothing, so this is intent only; keep the value yourself if you need to read it back.
        /// </summary>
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
        public Task<bool> SetHomeLocationAsync(System.Numerics.Vector3 position, System.Numerics.Vector3 lookAt,
            CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SetHomeLocationAsync(position, lookAt, cancellationToken);
        }
        /// <summary>Writes the account language setting through the UpdateAgentLanguage capability.</summary>
        public Task SetLanguageAsync(string language, bool languageIsPublic = false, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(language);
            return _client.GetConnectedSession().SetAgentLanguageAsync(language, languageIsPublic, cancellationToken);
        }

        /// <summary>
        /// Writes the maximum maturity preference through UpdateAgentInformation and returns the value the server echoes
        /// back. The echo is the only readback the capability offers.
        /// </summary>
        public Task<Protocol.Http.MaturityPreference> SetMaturityPreferenceAsync(Protocol.Http.MaturityPreference preference,
            CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SetMaturityPreferenceAsync(preference, cancellationToken);
        }
        public Task SetVelocityInterpolationAsync(bool enabled, CancellationToken token)
        {
            return _client.GetConnectedSession().SendVelocityInterpolationAsync(enabled, token);
        }
    }

    internal sealed partial class ClientSession
    {
        private const float MinimumFieldOfView = 0.1f;
        private const float MaximumFieldOfView = 3.1f;

        private uint _pauseSerialNumber;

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
            if (float.IsFinite(verticalRadians) == false
                || verticalRadians < MinimumFieldOfView
                || verticalRadians > MaximumFieldOfView)
            {
                throw new ArgumentOutOfRangeException(nameof(verticalRadians), verticalRadians,
                    $"The vertical field of view must be between {MinimumFieldOfView} and {MaximumFieldOfView} radians.");
            }

            return SendRawAsync(MessageId.AgentFOV,
                SimMessages.AgentFOV(login.Agent, login.Session, login.CircuitCode, verticalRadians), true, false, token);
        }

        internal Task SendAgentHeightWidthAsync(int height, int width, CancellationToken token)
        {
            var login = _login!;
            ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
            ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(height, ushort.MaxValue);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(width, ushort.MaxValue);
            return SendRawAsync(MessageId.AgentHeightWidth,
                SimMessages.AgentHeightWidth(login.Agent, login.Session, login.CircuitCode, (ushort)height, (ushort)width),
                true, false, token);
        }

        internal Task SendVelocityInterpolationAsync(bool enabled, CancellationToken token)
        {
            var login = _login!;
            var kind = enabled == true ? MessageId.VelocityInterpolateOn : MessageId.VelocityInterpolateOff;
            return SendToAllRegionsAsync(kind, SimMessages.VelocityInterpolate(login.Agent, login.Session), token);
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