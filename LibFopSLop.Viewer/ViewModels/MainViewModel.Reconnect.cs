using System.Globalization;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Signing in again after a lost connection: at the press of a button, or by itself when the user asked for that. The
    /// credential stays in memory only, as long as the session was not ended by the user.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private const int MaximumReconnects = 10;
        private (string AccountName, LoginCredential Credential)? _lastSignIn;
        private Exception? _connectFailure;
        private CancellationTokenSource? _reconnectStop;
        private string _reconnectText = string.Empty;

        /// <summary>Whether the viewer can sign in again without asking for the password.</summary>
        public bool CanReconnect => _lastSignIn is not null;

        /// <summary>An automatic sign-in is waiting for its turn or under way.</summary>
        public bool IsReconnecting => _reconnectStop is not null;

        public string ReconnectText => _reconnectText.Length > 0
            ? _reconnectText
            : "You are disconnected. The transcript remains open so you can read the last messages.";

        /// <summary>Sign in again by itself when the connection is lost.</summary>
        public bool ReconnectAutomatically
        {
            get => _settings.ReconnectAutomatically;
            set
            {
                if (_settings.ReconnectAutomatically != value)
                {
                    _settings.ReconnectAutomatically = value;
                    _settings.Save();
                    OnPropertyChanged(nameof(ReconnectAutomatically));
                }
            }
        }

        internal void SetShowsTaskbarState(bool shows)
        {
            _settings.ShowTaskbarState = shows;
            OnPropertyChanged(nameof(ShowsTaskbarState));
        }

        /// <summary>Whether minimising leaves only an icon in the notification area.</summary>
        public bool MinimizesToNotificationArea
        {
            get => _settings.MinimizeToNotificationArea;
            internal set
            {
                _settings.MinimizeToNotificationArea = value;
                _settings.Save();
            }
        }

        /// <summary>Signs in again now, at the place the grid remembers.</summary>
        public async Task ReconnectAsync()
        {
            StopReconnecting();
            await TryReconnectAsync(mayAsk: true).ConfigureAwait(true);
        }

        public void StopReconnecting()
        {
            if (_reconnectStop is not { } stop)
            {
                return;
            }

            _reconnectStop = null;
            stop.Cancel();
            if (State == SessionState.Connecting)
            {
                CancelConnect();
            }

            ShowReconnectText(string.Empty);
        }

        /// <summary>How long to wait before an attempt, from 1; null when it is time to give up.</summary>
        internal static TimeSpan? ReconnectDelay(int attempt)
        {
            return attempt switch
            {
                1 => TimeSpan.FromSeconds(5),
                2 => TimeSpan.FromSeconds(15),
                3 => TimeSpan.FromSeconds(30),
                4 => TimeSpan.FromMinutes(1),
                5 => TimeSpan.FromMinutes(2),
                > 5 and <= MaximumReconnects => TimeSpan.FromMinutes(5),
                _ => null,
            };
        }

        /// <summary>
        /// Whether another attempt can succeed. The grid refuses with "presence" while it still thinks the avatar is there;
        /// a wrong password ("key"), and anything the user has to answer, stay as they are.
        /// </summary>
        internal static bool MayReconnectAfter(Exception? failure)
        {
            return (failure is LibFopSLop.Client.ConnectionException { InnerException: GridException refusal } ? refusal : failure) switch
            {
                OperationCanceledException => false,
                GridException { Code: GridErrorCode.LoginRejected, LoginReason: "key" } => false,
                GridException { Code: GridErrorCode.InvalidCredentials or GridErrorCode.MfaRequired or GridErrorCode.TermsRequired
                    or GridErrorCode.CriticalMessageRequired or GridErrorCode.UpdateRequired or GridErrorCode.LoginContinuationNotSupported } => false,
                _ => true,
            };
        }

        private async Task KeepReconnectingAsync(string reason = "The connection was lost.")
        {
            StopReconnecting();
            using var stop = new CancellationTokenSource();
            _reconnectStop = stop;
            try
            {
                for (var attempt = 1; ReconnectDelay(attempt) is { } delay; attempt++)
                {
                    var at = TrueTime.Now.LocalDateTime + delay;
                    // The first one comes before anybody has read when
                    ShowReconnectText(attempt == 1
                        ? $"{reason} Signing in again…"
                        : string.Create(CultureInfo.CurrentCulture, $"{reason} Signing in again at {at:T} (attempt {attempt} of {MaximumReconnects})."));
                    DiagnosticsHub.Record("reconnect", "Waiting to sign in again.", new { attempt, seconds = delay.TotalSeconds });
                    await Task.Delay(delay, stop.Token).ConfigureAwait(true);
                    if (await TryReconnectAsync(mayAsk: false).ConfigureAwait(true))
                    {
                        return;
                    }

                    if (stop.IsCancellationRequested)
                    {
                        return;
                    }

                    if (MayReconnectAfter(_connectFailure) == false)
                    {
                        break;
                    }
                }

                ShowReconnectText(_connectFailure is null
                    ? reason
                    : $"{reason} Signing in again failed: {ErrorText.Describe(_connectFailure)}");
                Announcer.Announce(ReconnectText, AnnouncementPriority.Assertive);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
            }
            finally
            {
                if (ReferenceEquals(_reconnectStop, stop))
                {
                    _reconnectStop = null;
                    OnPropertyChanged(nameof(IsReconnecting));
                }
            }
        }

        private async Task<bool> TryReconnectAsync(bool mayAsk)
        {
            if (_lastSignIn is not { } signIn || State != SessionState.Disconnected)
            {
                return false;
            }

            _connectFailure = null;
            ShowReconnectText($"Signing in again as {signIn.AccountName}…");
            var isConnected = await ConnectCoreAsync(signIn.AccountName, signIn.Credential, "last", interactive: false, mayAsk).ConfigureAwait(true);
            DiagnosticsHub.Record("reconnect", "Signed in again.", new { isConnected, error = _connectFailure is null ? null : ErrorText.Describe(_connectFailure) });
            if (isConnected)
            {
                KeepChatOpenAfterDisconnect = false;
            }

            ShowReconnectText(isConnected || _connectFailure is null ? string.Empty : $"Signing in again failed: {ErrorText.Describe(_connectFailure)}");
            return isConnected;
        }

        private void RememberSignIn(string accountName, LoginCredential credential)
        {
            _lastSignIn = (accountName, credential);
            OnPropertyChanged(nameof(CanReconnect));
        }

        /// <summary>The user signed out: nothing signs in again without the form.</summary>
        private void ForgetSignIn()
        {
            StopReconnecting();
            _lastSignIn = null;
            OnPropertyChanged(nameof(CanReconnect));
        }

        private void ShowReconnectText(string text)
        {
            _reconnectText = text;
            OnPropertyChanged(nameof(ReconnectText));
            OnPropertyChanged(nameof(IsReconnecting));
        }
    }
}
