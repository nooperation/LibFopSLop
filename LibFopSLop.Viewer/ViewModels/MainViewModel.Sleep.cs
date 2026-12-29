using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// A computer that goes to sleep cannot answer the region, which keeps the avatar standing there for a while and then drops
    /// it. The viewer signs out before that, and in again afterwards when it does so for a lost connection too.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private Task _leavingForSleep = Task.CompletedTask;
        private bool _leftForSleep;

        /// <summary>Starts to sign out. The task ends when the region knows, which is all the computer has to wait for.</summary>
        internal Task LeaveForSleep()
        {
            if (State != SessionState.Connected)
            {
                return Task.CompletedTask;
            }

            _leftForSleep = true;
            DiagnosticsHub.Record("sleep", "Signing out because the computer goes to sleep.");
            var session = _session;
            var token = _sessionLifetime.Token;
            // Not on this thread, which waits for it
            var leaving = Task.Run(() => session.DisconnectAsync(token));
            _leavingForSleep = DisconnectAsync("The computer went to sleep, so the viewer signed out.", leaving, mayReturn: true);
            return leaving;
        }

        internal async Task WakeAsync()
        {
            if (_leftForSleep == false)
            {
                return;
            }

            _leftForSleep = false;
            await _leavingForSleep.ConfigureAwait(true);
            DiagnosticsHub.Record("sleep", "The computer is awake again.", new { ReconnectAutomatically, CanReconnect });
            if (State == SessionState.Disconnected && ReconnectAutomatically && CanReconnect)
            {
                await KeepReconnectingAsync("The computer was asleep.").ConfigureAwait(true);
            }
        }
    }
}
