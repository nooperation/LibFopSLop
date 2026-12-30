using System.Net;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>
    /// A region knows the agent by the address its packets come from. When that changes (another Wi-Fi, a VPN, a new address from the
    /// provider, a router that forgot the connection) it hears nobody it knows and stays silent. Announcing the circuit again with
    /// UseCircuitCode brings an answer, but only pings: the avatar stays with the old address, and neither CompleteAgentMovement nor
    /// waiting changes that (live, 2026-12-27; protocol-notes.md). So the answer without the rest is the proof that the session is
    /// lost, and it ends then instead of after 100 s of silence.
    ///
    /// Two networks at once, as when a phone comes back to its Wi-Fi: the region still reaches the old address, but hears nothing from
    /// the new one, and lets go of the agent after 100 s; whatever is said until then is lost. So pings that stay unanswered at another
    /// address end the session too, however much the region has to say (live, 2026-12-29).
    ///
    /// A region that has let go of the agent altogether answers not even that. Its seed capability is gone then (404), which is asked
    /// for during a silence (live, 2026-12-29).
    /// </summary>
    internal sealed partial class ClientSession
    {
        internal const string AddressChangedCode = "NetworkAddressChanged";
        internal const string AgentForgottenCode = "AgentForgottenByRegion";

        private static readonly TimeSpan s_silenceBeforeAnnouncing = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan s_silenceBeforeLooking = TimeSpan.FromSeconds(3);
        // A region sends SimStats every two seconds and the positions of all avatars more often
        private static readonly TimeSpan s_onlyPings = TimeSpan.FromSeconds(10);

        private static readonly TimeSpan s_betweenSeedChecks = TimeSpan.FromSeconds(10);

        // Two pings in a row, and some time for the second
        private static readonly TimeSpan s_unansweredPings = TimeSpan.FromSeconds(12);

        private TimeSpan _lastPingAnswer;
        private TimeSpan _nextSeedCheck;
        private bool _isSeedChecked;
        private uint? _announcement;
        private TimeSpan? _announcementAnswered;
        private bool _pingedSinceAnnouncement;
        private TimeSpan _lastPresence;
        private IPAddress? _localAddress;
        private TimeSpan _nextLook;

        /// <summary>For how long the region has said nothing that shows it knows the agent.</summary>
        private TimeSpan RegionSilence(TimeSpan now) => now - (_announcement is null && _announcementAnswered is null ? _lastPingReply : _lastPresence);

        internal void ChangeAddress(bool reopen, bool look) => WriteInbox(new AddressChanged(reopen, look));

        /// <summary>For tests: what this computer's end of a change of address looks like.</summary>
        private void PretendAddressChange(AddressChanged change)
        {
            if (change.Reopen)
            {
                _services.Hub?.Reopen();
            }

            if (change.Look)
            {
                _localAddress = IPAddress.None;
            }
        }

        private void NoteCircuitConfirmed()
        {
            ForgetAnnouncement();
            _lastPingAnswer = Now;
            _localAddress = FindLocalAddress();
        }

        private void ForgetAnnouncement()
        {
            _announcement = null;
            _announcementAnswered = null;
            _pingedSinceAnnouncement = false;
        }

        private void ObserveAnnouncement()
        {
            if (_announcement is { } sequence && _circuit.IsPending(sequence) == false)
            {
                _announcement = null;
                _announcementAnswered = Now;
            }
        }

        private void ObservePresence(MessageId message)
        {
            if (message == MessageId.CompletePingCheck)
            {
                _lastPingAnswer = Now;
            }

            switch (message)
            {
                case MessageId.SimStats or MessageId.CoarseLocationUpdate or MessageId.SimulatorViewerTimeMessage:
                    _lastPresence = Now;
                    ForgetAnnouncement();
                    break;
                case MessageId.CompletePingCheck when _announcementAnswered is not null:
                    _pingedSinceAnnouncement = true;
                    break;
            }
        }

        /// <summary>True when the session has ended here.</summary>
        private bool WatchAddress(TimeSpan now)
        {
            if (_ready == false || Volatile.Read(ref _teleportPending) != 0)
            {
                ForgetAnnouncement();
                _lastPingAnswer = now;
                return false;
            }

            // Unheard altogether is another matter, below
            if (now - _lastPingAnswer >= s_unansweredPings && now - _lastPingReply < s_silenceBeforeLooking && HasOtherLocalAddress(now))
            {
                Fail(AddressChangedCode, canLogout: false);
                _services.CapabilitiesHttp?.RenewConnections();
                return true;
            }

            CheckSeed(now);
            if (_announcementAnswered is { } answered)
            {
                if (now - answered < s_onlyPings || _pingedSinceAnnouncement == false)
                {
                    return false;
                }

                // The region would not hear a logout from here either
                Fail(AddressChangedCode, canLogout: false);
                // They were made with the old address too
                _services.CapabilitiesHttp?.RenewConnections();
                return true;
            }

            var silence = now - _lastPingReply;
            if (_announcement is not null || silence < s_silenceBeforeLooking || (silence < s_silenceBeforeAnnouncing && HasOtherLocalAddress(now) == false))
            {
                return false;
            }

            // The region ignores it when it still knows the address
            if (_login is { } login)
            {
                _lastPresence = _lastPingReply;
                _announcement = _circuit.Send(MessageId.UseCircuitCode, SimMessages.UseCircuit(login.CircuitCode, login.Agent, login.Session), true, false, now);
            }

            return false;
        }

        /// <summary>Asks whether the region still has the agent, by another way than the one that is silent.</summary>
        private void CheckSeed(TimeSpan now)
        {
            if (now - _lastPingReply < s_silenceBeforeAnnouncing || now < _nextSeedCheck || _isSeedChecked
                || _login is not { } login || _regionContext is not { } context || _services.CapabilitiesHttp is not { } http)
            {
                return;
            }

            _isSeedChecked = true;
            _nextSeedCheck = now + s_betweenSeedChecks;
            _ = CheckAsync();

            async Task CheckAsync()
            {
                var isGone = false;
                try
                {
                    await http.DiscoverCapabilitiesAsync(login, _services.AdditionalCapabilities, context.Token).ConfigureAwait(false);
                }
                catch (GridException error)
                {
                    // Without a network there is no status
                    isGone = error.HttpStatus is 404 or 410;
                }
                catch (OperationCanceledException)
                {
                }
                finally
                {
                    WriteInbox(new SeedChecked(context, isGone));
                }
            }
        }

        private void ObserveSeedCheck(SeedChecked check)
        {
            _isSeedChecked = false;
            // It may have been heard again, or left, in the meantime
            if (check.IsGone && _closing == false && ReferenceEquals(check.Context, _regionContext) && Volatile.Read(ref _teleportPending) == 0
                && Now - _lastPingReply >= s_silenceBeforeAnnouncing)
            {
                // Nobody is there to confirm a logout
                Fail(AgentForgottenCode, canLogout: false);
                _services.CapabilitiesHttp?.RenewConnections();
            }
        }

        private bool HasOtherLocalAddress(TimeSpan now)
        {
            if (_localAddress is null || now < _nextLook)
            {
                return false;
            }

            _nextLook = now + TimeSpan.FromSeconds(1);
            return IPAddress.None.Equals(_localAddress) || (FindLocalAddress() is { } address && address.Equals(_localAddress) == false);
        }

        private IPAddress? FindLocalAddress() => _login is { } login ? _services.Hub?.FindLocalAddress(login.Simulator) : null;
    }
}
