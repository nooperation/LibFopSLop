using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// AgentUpdate render state and flags the viewer owns (AS1): AGENT_STATE_EDITING while there is a visible selection
    /// or the edit window is open (LLAgent::getRenderState, llagent.cpp:2228-2247), and AU_FLAGS_HIDETITLE from the
    /// RenderHideGroupTitle preference (llviewermessage.cpp:3270-3274). Both send one AgentUpdate only on change; the
    /// library adds the client-autopilot flag itself while a walk-to or sit approach steers.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private bool _agentEditingSent;

        /// <summary>True while AGENT_STATE_EDITING is being sent.</summary>
        public bool AgentEditing => _agentEditingSent;

        /// <summary>Called when the world selection or the edit window changes.</summary>
        public void SetAgentEditing(bool editing)
        {
            if (editing == _agentEditingSent || State != SessionState.Connected || _session.Client is not { } client)
            {
                return;
            }

            _agentEditingSent = editing;
            _ = SendAgentEditingAsync(client, editing);
        }

        public bool HideGroupTitle
        {
            get => _settings.HideGroupTitle;
            set
            {
                if (_settings.HideGroupTitle == value)
                {
                    return;
                }

                _settings.HideGroupTitle = value;
                _settings.Save();
                OnPropertyChanged();
                _ = SendHideGroupTitleAsync();
            }
        }

        private static async Task SendAgentEditingAsync(SecondLifeClient client, bool editing)
        {
            try
            {
                await client.Movement.SetEditingAsync(editing).ConfigureAwait(true);
                DiagnosticsHub.Record("agent-state", editing ? "Editing state set." : "Editing state cleared.", new { editing });
            }
            catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or GridException)
            {
                DiagnosticsHub.Record("agent-state", "Could not update the editing state.", new { editing, error.Message });
            }
        }

        private async Task SendHideGroupTitleAsync()
        {
            if (State != SessionState.Connected || _session.Client is not { } client)
            {
                return;
            }

            var hide = _settings.HideGroupTitle;
            try
            {
                await client.Movement.SetHideGroupTitleAsync(hide).ConfigureAwait(true);
                DiagnosticsHub.Record("agent-state", hide ? "Group title hidden." : "Group title shown.", new { hideGroupTitle = hide });
            }
            catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or GridException)
            {
                DiagnosticsHub.Record("agent-state", "Could not update the group title flag.", new { hide, error.Message });
            }
        }
    }
}
