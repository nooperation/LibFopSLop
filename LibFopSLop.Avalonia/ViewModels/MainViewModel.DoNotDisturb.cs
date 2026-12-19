using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    public partial class MainViewModel
    {
        /// <summary>strings.xml DoNotDisturbModeResponseDefault, the per-account DoNotDisturbModeResponse default.</summary>
        public const string DefaultDoNotDisturbResponse = "This resident has turned on 'Do Not Disturb' and will see your message later.";

        private bool _isDoNotDisturb;

        /// <summary>Me / Communicate > Do Not Disturb (LLAgent::setDoNotDisturb, llagent.cpp:1623-1634).</summary>
        public bool IsDoNotDisturb
        {
            get => _isDoNotDisturb;
            private set
            {
                if (SetProperty(ref _isDoNotDisturb, value))
                {
                    OnPropertyChanged(nameof(DoNotDisturbChecked));
                }
            }
        }

        /// <summary>The menu check: setting it asks the grid; it reads back the confirmed state.</summary>
        public bool DoNotDisturbChecked
        {
            get => _isDoNotDisturb;
            set
            {
                if (value != _isDoNotDisturb)
                {
                    _ = SetDoNotDisturbAsync(value);
                }
                else
                {
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>Raised on the UI thread when Do Not Disturb ends, so the window can show the toasts it held back.</summary>
        public event EventHandler? DoNotDisturbEnded;

        public string DoNotDisturbResponse => string.IsNullOrWhiteSpace(_settings.DoNotDisturbResponse)
            ? DefaultDoNotDisturbResponse
            : _settings.DoNotDisturbResponse;

        /// <summary>
        /// Starts or stops ANIM_AGENT_DO_NOT_DISTURB; the library then answers online IMs once per session and inventory
        /// offers with the response text and declines calling cards. Toasts are held until it ends.
        /// </summary>
        public Task ToggleDoNotDisturbAsync() => SetDoNotDisturbAsync(!_isDoNotDisturb);

        /// <summary>Preferences changed the response: hand the new text to the library while Do Not Disturb is on.</summary>
        private void ApplyDoNotDisturbResponse()
        {
            if (_isDoNotDisturb)
            {
                _ = SetDoNotDisturbAsync(true);
            }
        }

        public async Task SetDoNotDisturbAsync(bool enabled)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Agent.SetDoNotDisturbAsync(enabled, DoNotDisturbResponse, _sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException)
            {
                return;
            }

            var changed = _isDoNotDisturb != enabled;
            IsDoNotDisturb = enabled;
            if (changed)
            {
                RefreshNameTagDirectory(_selfId);
            }

            DiagnosticsHub.Record("do-not-disturb", enabled ? "Do Not Disturb on." : "Do Not Disturb off.", new { enabled, response = DoNotDisturbResponse });
            if (changed)
            {
                StatusDetail = enabled ? "Do Not Disturb is on." : "Do Not Disturb is off.";
                Announcer.Announce(StatusDetail, AnnouncementPriority.Polite);
                if (enabled)
                {
                    // LLWorldSetDoNotDisturb (llviewermenu.cpp:6707-6722) raises DoNotDisturbModeSet (notifications.xml:4790).
                    Notifications.Add(new NotificationHistoryEntry(
                        NotificationHistoryTab.System,
                        "DoNotDisturbModeSet",
                        "Do Not Disturb",
                        "Do Not Disturb is on.  You will not be notified of incoming communications.\n\n- Other residents will receive your Do Not Disturb response (set in Preferences > Chat).\n- Voice calls will be rejected.",
                        string.Empty,
                        DateTimeOffset.UtcNow));
                }
                else
                {
                    DoNotDisturbEnded?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        /// <summary>
        /// process_agent_movement_complete re-sends the Do Not Disturb animation after every arrival "to force the
        /// simulator to recognize" it (llviewermessage.cpp:3127-3136).
        /// </summary>
        private void RefreshDoNotDisturbAfterArrival()
        {
            if (_isDoNotDisturb)
            {
                _ = SetDoNotDisturbAsync(true);
            }
        }

        /// <summary>The session ended: Do Not Disturb is per session, as in the official viewer.</summary>
        private void ResetDoNotDisturb()
        {
            IsDoNotDisturb = false;
        }
    }
}
