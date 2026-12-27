using System.Net;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>
    /// A region knows the agent by the address its packets come from. When that changes (another Wi-Fi, a VPN, a new address from the
    /// provider, a router that forgot the connection) it hears nobody it knows and stays silent. Announcing the circuit again with
    /// UseCircuitCode brings an answer, but only pings: the avatar stays with the old address, and neither CompleteAgentMovement nor
    /// waiting changes that (live, 2026-12-27; protocol-notes.md). So the answer without the rest is the proof that the session is
    /// lost, and it ends then instead of after 100 s of silence.
    /// </summary>
    internal sealed partial class ClientSession
    {
        internal const string AddressChangedCode = "NetworkAddressChanged";

        private static readonly TimeSpan s_silenceBeforeAnnouncing = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan s_silenceBeforeLooking = TimeSpan.FromSeconds(3);
        // A region sends SimStats every two seconds and the positions of all avatars more often
        private static readonly TimeSpan s_onlyPings = TimeSpan.FromSeconds(10);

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
                return false;
            }

            if (_announcementAnswered is { } answered)
            {
                if (now - answered < s_onlyPings || _pingedSinceAnnouncement == false)
                {
                    return false;
                }

                Fail(AddressChangedCode);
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

        private bool HasOtherLocalAddress(TimeSpan now)
        {
            if (_localAddress is null || now < _nextLook)
            {
                return false;
            }

            _nextLook = now + TimeSpan.FromSeconds(1);
            return FindLocalAddress() is { } address && address.Equals(_localAddress) == false;
        }

        private IPAddress? FindLocalAddress() => _login is { } login ? _services.Hub?.FindLocalAddress(login.Simulator) : null;
    }
}
