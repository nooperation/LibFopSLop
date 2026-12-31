using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using LibFopSLop.Protocol;
using LibFopSLop.WebRtc;

namespace LibFopSLop.Client.Voice
{
    /// <summary>Connection progress of a <see cref="VoiceSession"/> (a condensed form of llvoicewebrtc.h:684-698).</summary>
    public enum VoiceConnectionState
    {
        Stopped,
        /// <summary>Nobody wants to hear those nearby (<see cref="VoiceSession.IsNearbyWanted"/>) and there is no call.</summary>
        Idle,
        /// <summary>The region or parcel disallows voice, or capabilities are not there yet.</summary>
        Unavailable,
        Provisioning,
        Connecting,
        /// <summary>Joined: data channel open, join sent, audio flowing to <see cref="VoiceSession.Playback"/>.</summary>
        Up,
        /// <summary>Waiting out the randomised back-off before the next attempt.</summary>
        Retrying,
    }

    /// <summary>Progress of a group, ad-hoc or p2p call (the LLVoiceChannel states that matter to a caller).</summary>
    public enum VoiceCallState
    {
        None,
        /// <summary>Provisioning or connecting the call's channel.</summary>
        Connecting,
        /// <summary>Connected to an outgoing p2p call; waiting for the other resident to join (notify_on_first_join).</summary>
        Ringing,
        Connected,
        /// <summary>The call ended: the other p2p party left (hangup_on_last_leave) or the channel could not be joined.</summary>
        Ended,
    }

    /// <summary>A global-coordinate pose (metres) with a rotation, as the voice server expects them.</summary>
    public readonly record struct VoicePose(double X, double Y, double Z, Quaternion Rotation);

    /// <summary>One voice participant as the data channel reports it (llvoicewebrtc.cpp:3391-3600).</summary>
    public readonly record struct VoiceParticipantState(Guid AgentId, bool IsSpeaking, float Level, bool IsModeratorMuted, bool IsSelf);

    /// <summary>One spatial connection: the region's voice server, whether it is the agent's (primary) region, and traffic.</summary>
    public readonly record struct VoiceConnectionInfo(ulong RegionHandle, int? ParcelLocalId, bool Primary, bool Up, long RtpReceived, long DataMessages, string? LastError)
    {
        /// <summary>Gaps over 60 ms between received SRTP packets (V14).</summary>
        public long RtpGapsOver60Ms { get; init; }

        /// <summary>Largest receive gap since the previous snapshot (milliseconds).</summary>
        public double MaxRtpGapMs { get; init; }

        /// <summary>Packets are read on the dedicated receive thread rather than the thread pool.</summary>
        public bool DedicatedReceiveThread { get; init; }
    }

    /// <summary>
    /// Spatial (parcel or estate) WebRTC voice for the agent's region, ported from LLVoiceWebRTCConnection and the
    /// spatial parts of LLWebRTCVoiceClient. A 100 ms loop (UPDATE_THROTTLE_SECONDS) provisions and connects, sends the
    /// join and the avatar/listener position whenever it moved, and retries a failed connection after 0.5-1.5 s, growing
    /// by 0.5-1.5 s up to 10 s. A parcel channel is one connection to the agent's region; the estate channel also connects
    /// to every neighbour within 100 m (estateSessionState::processConnectionStates), so voice carries across borders and
    /// a crossing only flips which connection is primary (re-sent join, the microphone moves with it) instead of
    /// reconnecting. Each connection's audio is a stream in <see cref="Playback"/>; hook that to an
    /// <see cref="IVoiceAudioDevice"/>. A connection whose ICE consent stops answering for 15 s, fails or closes is
    /// provisioned again (the official renegotiation after kDisconnected + 10 s or kFailed, llwebrtc.cpp:1925-1945).
    /// </summary>
    public sealed class VoiceSession : IAsyncDisposable
    {
        private const double UpdateThrottleMs = 100;
        private const double MaxAudioDistance = 50;
        private const double MaxRetryWaitSeconds = 10;
        private const float PeerGainConversionFactor = 200; // PEER_GAIN_CONVERSION_FACTOR
        private static readonly float MinusculeAngleCos = MathF.Cos(0.5f * 4 * MathF.PI / 180);

        /// <summary>No ICE consent answer for this long renegotiates (libwebrtc's ~5 s disconnect plus the official 10 s wait).</summary>
        private const long ConsentLostRenegotiateMs = 15000;

        /// <summary>
        /// How long a live connection may be out of the wanted set before it is closed. On a crossing the region just left
        /// is briefly neither the agent's region nor a known neighbour (its child seed is re-established), while the
        /// official viewer still has it in LLWorld; without the grace it would be closed and provisioned again.
        /// </summary>
        private const long UnwantedGraceMs = 5000;

        /// <summary>The server names who is in a call within a second of joining it.</summary>
        private const long CallerExpectedMs = 8000;
        // The other side counts a call as missed after 30 s, which nothing tells
        private const long AnswerExpectedMs = 45000;

        private readonly SecondLifeClient _client;
        private readonly object _gate = new();
        private readonly Dictionary<Guid, Participant> _participants = [];
        private readonly Dictionary<Guid, bool> _userMutes = [];
        private readonly Dictionary<Guid, float> _userGains = [];
        private readonly Dictionary<Guid, bool> _sentMutes = [];
        private readonly List<Connection> _connections = [];
        private readonly List<ulong> _wantedRegions = [];
        private Connection[] _live = [];
        private int _muteSyncTick;
        private CancellationTokenSource? _loopCancel;
        private Task? _loop;
        private string? _sessionKey;
        private volatile CallRequest? _call;
        private bool _callPeerSeen;
        private long _callAloneSince;
        private volatile bool _isNearbyWanted = true;
        private VoicePose? _listenerRequested;
        private VoicePose _avatarPose;
        private VoicePose _listenerPose;
        private bool _spatialDirty = true;
        private long _version;
        private long _microphonePacketsSent;
        private WebRtcVoiceTransport? _lastMicrophoneTransport;

        public VoiceSession(SecondLifeClient client, VoiceMix? playback = null, VoiceMicrophone? microphone = null)
        {
            _client = client;
            Playback = playback ?? new VoiceMix();
            Microphone = microphone ?? new VoiceMicrophone();
            Microphone.PacketReady = SendMicrophonePacket;
            Playback.EchoReference = Microphone.Processor.EchoCanceller;
        }

        /// <summary>The mixed output of every connection's jitter buffer and decoder; an audio device pulls it.</summary>
        public VoiceMix Playback { get; }

        /// <summary>The open spatial connections (snapshot): the primary region first is not guaranteed.</summary>
        public IReadOnlyList<VoiceConnectionInfo> Connections
        {
            get
            {
                lock (_gate)
                {
                    var result = new VoiceConnectionInfo[_connections.Count];
                    for (var index = 0; index < result.Length; index++)
                    {
                        var connection = _connections[index];
                        var transport = connection.Transport;
                        result[index] = new VoiceConnectionInfo(connection.RegionHandle, connection.ParcelLocalId, connection.Primary,
                            transport is not null, transport is null ? 0 : Interlocked.Read(ref transport.RtpReceived),
                            transport is null ? 0 : Interlocked.Read(ref transport.DataMessagesReceived), connection.LastError)
                        {
                            RtpGapsOver60Ms = transport?.RtpGapsOver60Ms ?? 0,
                            MaxRtpGapMs = transport?.TakeMaxRtpGapMs() ?? 0,
                            DedicatedReceiveThread = transport?.DedicatedReceiveThread ?? false,
                        };
                    }

                    return result;
                }
            }
        }

        /// <summary>Courtesy breaks sent (ProvisionVoiceAccountRequest logout) and the HTTP status of the last one (0 = none or failed).</summary>
        public int BreaksSent { get; private set; }

        public int LastBreakStatus { get; private set; }

        /// <summary>Whether people nearby are to be heard. Off, the session still takes calls, and holds no connection without one.</summary>
        public bool IsNearbyWanted
        {
            get => _isNearbyWanted;
            set => _isNearbyWanted = value;
        }

        /// <summary>The call in progress (or just ended), or null in spatial voice.</summary>
        public VoiceCallChannel? Call => _call?.Channel;

        public VoiceCallState CallState { get; private set; }

        /// <summary>Why the last call ended ("PeerLeft", a provision failure), or null.</summary>
        public string? CallEndReason { get; private set; }

        /// <summary>
        /// Joins a group, ad-hoc or p2p call (setNonSpatialChannel -> startAdHocSession, llvoicewebrtc.cpp:1580-1592). Only
        /// one session runs at a time, so spatial voice is left until <see cref="LeaveCall"/>. <paramref name="waitForPeer"/>
        /// (outgoing p2p) reports <see cref="VoiceCallState.Ringing"/> until someone else joins; <paramref name="hangUpWhenAlone"/>
        /// (p2p) ends the call when the last other participant leaves.
        /// </summary>
        public void JoinCall(VoiceCallChannel channel, bool waitForPeer, bool hangUpWhenAlone)
        {
            ArgumentNullException.ThrowIfNull(channel);
            _call = new CallRequest(channel, waitForPeer, hangUpWhenAlone);
            CallEndReason = null;
            SetCallState(VoiceCallState.Connecting);
        }

        /// <summary>Hangs up (leaveNonSpatialChannel) and returns to spatial voice.</summary>
        public void LeaveCall()
        {
            _call = null;
            SetCallState(VoiceCallState.None);
        }

        /// <summary>Region crossings handled by flipping the primary connection instead of reconnecting.</summary>
        public int PrimaryFlips { get; private set; }

        private readonly Queue<string> _connectionLog = new();

        /// <summary>The last connection open/close decisions with their reason (diagnostics; at most 16).</summary>
        public string[] ConnectionLog
        {
            get
            {
                lock (_connectionLog)
                {
                    return [.. _connectionLog];
                }
            }
        }

        private void LogConnection(string entry)
        {
            lock (_connectionLog)
            {
                if (_connectionLog.Count == 16)
                {
                    _connectionLog.Dequeue();
                }

                _connectionLog.Enqueue(DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + entry);
            }
        }

        private static string RegionText(ulong handle) =>
            (handle >> 32).ToString(CultureInfo.InvariantCulture) + "/" + (handle & 0xFFFFFFFF).ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// The talk path: feed it captured samples (an audio device's capture callback); its packets go to the primary
        /// connection while it is up. Muted until the owner opens it (PTT / mic state).
        /// </summary>
        public VoiceMicrophone Microphone { get; }

        /// <summary>Microphone packets sent to the server (excludes frames encoded while no connection was up).</summary>
        public long MicrophonePacketsSent => Interlocked.Read(ref _microphonePacketsSent);

        public VoiceConnectionState State { get; private set; }

        /// <summary>"parcel", "estate" or why voice is unavailable, for the channel last attempted.</summary>
        public string ChannelKind { get; private set; } = string.Empty;

        /// <summary>The voice server version string sent back after our join ("V").</summary>
        public string? ServerVersion { get; private set; }

        /// <summary>The last failure: provision status, transport reason or exception message.</summary>
        public string? LastError { get; private set; }

        public int Connects { get; private set; }

        public int Failures { get; private set; }

        public long PositionUpdatesSent { get; private set; }

        /// <summary>Increments on every participant, state or speaking change; pollers compare it to skip work.</summary>
        public long Version => Interlocked.Read(ref _version);

        /// <summary>Raised from the voice loop or the transport thread when <see cref="Version"/> changes.</summary>
        public event Action? Changed;

        public bool IsRunning => _loop is { IsCompleted: false };

        /// <summary>Ear position: null hears from the avatar's head (earLocAvatar), else typically the camera, tethered to 50 m.</summary>
        public VoicePose? Listener
        {
            get { lock (_gate) { return _listenerRequested; } }
            set { lock (_gate) { _listenerRequested = value; } }
        }

        /// <summary>
        /// SPEAKING_AUDIO_LEVEL: our own speaking flag is the local meter above 0.30 (predUpdateOwnVolume,
        /// llvoicewebrtc.cpp:2063-2075; the server's flag for us is not used).
        /// </summary>
        public const float SpeakingAudioLevel = 0.30f;

        public IReadOnlyList<VoiceParticipantState> Participants
        {
            get
            {
                lock (_gate)
                {
                    var self = SelfId();
                    var result = new VoiceParticipantState[_participants.Count];
                    var index = 0;
                    foreach (var participant in _participants.Values)
                    {
                        // updateOwnVolume: our own level comes from the local mic meter, not the server (llvoicewebrtc.cpp:1362-1371).
                        var isSelf = participant.AgentId == self;
                        var level = isSelf ? Microphone.Level : participant.Level;
                        var speaking = isSelf ? level > SpeakingAudioLevel : participant.IsSpeaking;
                        result[index++] = new VoiceParticipantState(participant.AgentId, speaking, level, participant.IsModeratorMuted, isSelf);
                    }

                    return result;
                }
            }
        }

        /// <summary>Copies the participants into <paramref name="target"/> (cleared first) without allocating, for per-tick polls.</summary>
        public void CopyParticipants(List<VoiceParticipantState> target)
        {
            target.Clear();
            lock (_gate)
            {
                var self = SelfId();
                foreach (var participant in _participants.Values)
                {
                    var isSelf = participant.AgentId == self;
                    var level = isSelf ? Microphone.Level : participant.Level;
                    var speaking = isSelf ? level > SpeakingAudioLevel : participant.IsSpeaking;
                    target.Add(new VoiceParticipantState(participant.AgentId, speaking, level, participant.IsModeratorMuted, isSelf));
                }
            }
        }

        public void Start()
        {
            if (IsRunning)
            {
                return;
            }

            _loopCancel = new CancellationTokenSource();
            var token = _loopCancel.Token;
            _loop = Task.Run(() => RunAsync(token), token);
        }

        /// <summary>Leaves the channel (logout courtesy to the server) and stops the loop.</summary>
        public async Task StopAsync()
        {
            var cancel = _loopCancel;
            var loop = _loop;
            if (cancel is null || loop is null)
            {
                return;
            }

            await cancel.CancelAsync().ConfigureAwait(false);
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }

            await CloseAllAsync(sendBreak: true).ConfigureAwait(false);
            cancel.Dispose();
            _loopCancel = null;
            _loop = null;
            SetState(VoiceConnectionState.Stopped);
        }

        public ValueTask DisposeAsync() => new(StopAsync());

        /// <summary>
        /// Treats every live connection as failed (the path an ICE failure or lost consent takes): each sends the break,
        /// closes and is provisioned again after its back-off. Diagnostics use it to exercise recovery.
        /// </summary>
        public void Renegotiate(string reason)
        {
            foreach (var connection in Volatile.Read(ref _live))
            {
                connection.Failure ??= reason;
            }
        }

        /// <summary>The per-speaker volume (0..1, 0.5 = normal) last set for <paramref name="agentId"/>.</summary>
        public float GetUserVolume(Guid agentId)
        {
            lock (_gate)
            {
                return _userGains.TryGetValue(agentId, out var volume) ? volume : 0.5f;
            }
        }

        /// <summary>Server-side mute of one speaker for us ({"m":{id:bool}}, llvoicewebrtc.cpp:2917-2925); re-sent when they join.</summary>
        public void SetUserMute(Guid agentId, bool muted)
        {
            bool effective;
            lock (_gate)
            {
                _userMutes[agentId] = muted;
                effective = EffectiveMute(agentId);
                _sentMutes[agentId] = effective;
            }

            Send($"{{\"m\":{{\"{agentId}\":{(effective ? "true" : "false")}}}}}");
        }

        /// <summary>Muted for us: an explicit <see cref="SetUserMute"/>, or the mute list's voice flag (LLMuteList::isMuted(id, flagVoiceChat)).</summary>
        public bool IsUserMuted(Guid agentId)
        {
            lock (_gate)
            {
                return EffectiveMute(agentId);
            }
        }

        private bool EffectiveMute(Guid agentId)
        {
            if (_userMutes.TryGetValue(agentId, out var muted))
            {
                return muted;
            }

            try
            {
                return _client.Chat.IsVoiceMuted(agentId);
            }
            catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException)
            {
                return false;
            }
        }

        /// <summary>
        /// onChangeDetailed (llvoicewebrtc.cpp:2022-2029): re-sends the mute map for participants whose mute-list voice state
        /// changed since we last told the server. Polled every 500 ms instead of observing the list.
        /// </summary>
        private void SyncMutes()
        {
            StringBuilder? changes = null;
            lock (_gate)
            {
                var self = SelfId();
                foreach (var agentId in _participants.Keys)
                {
                    if (agentId == self)
                    {
                        continue;
                    }

                    var effective = EffectiveMute(agentId);
                    if (_sentMutes.GetValueOrDefault(agentId) != effective)
                    {
                        _sentMutes[agentId] = effective;
                        AppendMapEntry(ref changes, agentId, effective ? "true" : "false");
                    }
                }
            }

            if (changes is not null)
            {
                Send("{\"m\":{" + changes + "}}");
                Bump();
            }
        }

        /// <summary>
        /// Per-speaker volume, official scale 0..1 with 0.5 = normal (LLVoiceClient::VOLUME_DEFAULT), sent as volume x200
        /// ({"ug":{id:n}}, 100 = unity; llvoicewebrtc.cpp:1982-2012); re-sent when they join.
        /// </summary>
        public void SetUserVolume(Guid agentId, float volume)
        {
            volume = Math.Clamp(volume, 0, 1);
            lock (_gate)
            {
                _userGains[agentId] = volume;
            }

            Send($"{{\"ug\":{{\"{agentId}\":{(uint)(volume * PeerGainConversionFactor)}}}}}");
        }

        private async Task RunAsync(CancellationToken token)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(UpdateThrottleMs));
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                try
                {
                    await TickAsync(token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    LastError = error.GetType().Name + ": " + error.Message;
                    Failures++;
                    await CloseAllAsync(sendBreak: true).ConfigureAwait(false);
                    SetState(VoiceConnectionState.Retrying);
                }
            }
        }

        private async Task TickAsync(CancellationToken token)
        {
            if (_client.GetConnectedSessionOrNull() is null)
            {
                // Logged out or between sessions: drop the transports without the courtesy break.
                await CloseAllAsync(sendBreak: false).ConfigureAwait(false);
                SetState(VoiceConnectionState.Unavailable);
                return;
            }

            if (_client.Avatar.Location is not { } location)
            {
                return;
            }

            var now = Environment.TickCount64;
            foreach (var connection in _connections.ToArray())
            {
                // A connecting attempt that finished: success installed the transport; failure waits out the back-off.
                if (connection.Connecting is { IsCompleted: true } attempt)
                {
                    connection.Connecting = null;
                    if (!attempt.IsCompletedSuccessfully || !attempt.Result)
                    {
                        LogConnection("connect failed " + RegionText(connection.RegionHandle) + " " + (connection.LastError ?? "?"));
                        connection.RetryAt = now + (long)(connection.RetryWaitSeconds * 1000);
                        connection.GrowRetry();
                    }
                    else
                    {
                        connection.ResetRetry();
                    }
                }

                if (connection.Transport is { } live)
                {
                    var failure = connection.Failure;
                    if (failure is null && live.ConsentAgeMs > ConsentLostRenegotiateMs)
                    {
                        failure = "ice:ConsentLost";
                    }

                    if (failure is not null)
                    {
                        connection.Failure = null;
                        connection.LastError = "transport:" + failure;
                        LogConnection("drop " + RegionText(connection.RegionHandle) + " " + connection.LastError);
                        LastError = connection.LastError;
                        Failures++;
                        await DisconnectAsync(connection, sendBreak: true).ConfigureAwait(false);
                        connection.RetryAt = now + (long)(connection.RetryWaitSeconds * 1000);
                        connection.GrowRetry();
                    }
                }
            }

            var call = _call;
            var channel = _client.Voice.SpatialChannel;
            ChannelKind = call is not null ? (call.HangUpWhenAlone ? "p2p" : "ad-hoc") : channel.Kind;
            var active = location.RegionHandle;
            var isNearbyWanted = IsNearbyWanted;
            var key = call is not null
                ? "call:" + call.Channel.ChannelUri
                : isNearbyWanted == false || channel.Enabled == false
                    ? null
                    : channel.ParcelLocalId is { } parcel
                        ? "parcel:" + active.ToString(CultureInfo.InvariantCulture) + ":" + parcel.ToString(CultureInfo.InvariantCulture)
                        : "estate";
            if (key != _sessionKey)
            {
                // A different session (parcel <-> estate, another parcel): leave everything and start over.
                LogConnection("session " + (_sessionKey ?? "none") + " -> " + (key ?? "none") + " (" + channel.Kind + ")");
                await CloseAllAsync(sendBreak: true).ConfigureAwait(false);
                _sessionKey = key;
                _callPeerSeen = false;
                _callAloneSince = 0;
            }

            if (key is null)
            {
                SetState(isNearbyWanted ? VoiceConnectionState.Unavailable : VoiceConnectionState.Idle);
                return;
            }

            if (call is not null)
            {
                // An ad-hoc connection stays on the region it was provisioned through (adhocSessionState takes the agent's
                // region at creation), so a crossing does not move it.
                _wantedRegions.Clear();
                _wantedRegions.Add(_connections.Count > 0 ? _connections[0].RegionHandle : active);
            }
            else if (channel.ParcelLocalId is null)
            {
                _client.Voice.CollectRegions(location.GlobalX, location.GlobalY, _wantedRegions);
                if (_wantedRegions.Count == 0 || _wantedRegions[0] != active)
                {
                    _wantedRegions.Remove(active);
                    _wantedRegions.Insert(0, active);
                }
            }
            else
            {
                _wantedRegions.Clear();
                _wantedRegions.Add(active);
            }

            // Shut down connections to regions that are no longer near enough; open the new ones.
            foreach (var connection in _connections.ToArray())
            {
                if (_wantedRegions.Contains(connection.RegionHandle))
                {
                    connection.UnwantedSince = 0;
                    continue;
                }

                if (connection.Transport is not null && call is null)
                {
                    if (connection.UnwantedSince == 0)
                    {
                        connection.UnwantedSince = now;
                    }

                    if (now - connection.UnwantedSince < UnwantedGraceMs)
                    {
                        continue;
                    }
                }

                if (connection.Connecting is null)
                {
                    LogConnection("remove " + RegionText(connection.RegionHandle) + " (active " + RegionText(active) + ", wanted "
                        + string.Join(",", _wantedRegions.Select(RegionText)) + ")");
                    await RemoveAsync(connection).ConfigureAwait(false);
                }
            }

            foreach (var region in _wantedRegions)
            {
                if (Find(region) is null)
                {
                    var connection = new Connection(region, call is null && region == active ? channel.ParcelLocalId : null, call?.Channel);
                    LogConnection("add " + RegionText(region) + (region == active ? " (active)" : string.Empty));
                    Playback.Add(connection.Playback);
                    lock (_gate)
                    {
                        _connections.Add(connection);
                    }
                }
            }

            foreach (var connection in _connections)
            {
                if (connection.Transport is null && connection.Connecting is null && now >= connection.RetryAt
                    && _wantedRegions.Contains(connection.RegionHandle))
                {
                    connection.Connecting = ConnectAsync(connection, active, token);
                }

                if (connection.Transport is { } transport && connection.Channel is null)
                {
                    // VOICE_STATE_SESSION_UP (llvoicewebrtc.cpp:3259-3274): the agent's region is primary; on a change the join
                    // is re-sent with or without "p", and the microphone follows the primary connection.
                    var primary = connection.RegionHandle == active;
                    if (primary != connection.Primary)
                    {
                        connection.Primary = primary;
                        transport.SendData(primary ? "{\"j\":{\"p\":true}}" : "{\"j\":{}}");
                        PrimaryFlips++;
                        Bump();
                    }
                }
            }

            RefreshLive();
            var primaryConnection = call is not null ? (_connections.Count > 0 ? _connections[0] : null) : Find(active);
            if (call is not null)
            {
                UpdateCallState(call, primaryConnection);
            }

            SetState(primaryConnection switch
            {
                { Transport: not null } => VoiceConnectionState.Up,
                { Connecting: not null } => VoiceConnectionState.Connecting,
                _ => VoiceConnectionState.Retrying,
            });

            UpdatePosition(location);
            SendPositionUpdate(force: false);
            if (++_muteSyncTick % 5 == 0)
            {
                SyncMutes();
            }
        }

        private Connection? Find(ulong regionHandle)
        {
            foreach (var connection in _connections)
            {
                if (connection.RegionHandle == regionHandle)
                {
                    return connection;
                }
            }

            return null;
        }

        /// <summary>Publishes the connections with a transport for the data/mic senders on other threads.</summary>
        private void RefreshLive()
        {
            var count = 0;
            foreach (var connection in _connections)
            {
                if (connection.Transport is not null)
                {
                    count++;
                }
            }

            var live = _live;
            var same = live.Length == count;
            if (same)
            {
                var index = 0;
                foreach (var connection in _connections)
                {
                    if (connection.Transport is not null && !ReferenceEquals(live[index++], connection))
                    {
                        same = false;
                        break;
                    }
                }
            }

            if (!same)
            {
                var next = new Connection[count];
                var index = 0;
                foreach (var connection in _connections)
                {
                    if (connection.Transport is not null)
                    {
                        next[index++] = connection;
                    }
                }

                Volatile.Write(ref _live, next);
            }
        }

        private async Task<bool> ConnectAsync(Connection connection, ulong activeRegion, CancellationToken token)
        {
            if (connection.RegionHandle == activeRegion)
            {
                SetState(VoiceConnectionState.Provisioning);
            }

            var transport = new WebRtcVoiceTransport();
            try
            {
                var result = connection.Channel is { } callChannel
                    ? await _client.Voice.ProvisionMultiAgentAsync(transport.Offer, callChannel.ChannelUri, callChannel.Credentials, token, connection.RegionHandle).ConfigureAwait(false)
                    : await _client.Voice.ProvisionRegionAsync(transport.Offer, connection.RegionHandle, connection.ParcelLocalId, token).ConfigureAwait(false);
                if (!result.Succeeded)
                {
                    // 409 = channel full, 401 = channel locked (llvoicewebrtc.cpp:3085-3100).
                    connection.LastError = $"provision {result.Status} {result.Error}".TrimEnd();
                    LastError = connection.LastError;
                    Failures++;
                    connection.ProvisionFailures++;
                    transport.Dispose();
                    return false;
                }

                var region = connection.RegionHandle;
                await _client.Voice.SendCandidatesAsync(result.ViewerSession!, transport.LocalCandidates.Select(candidate => new VoiceIceCandidate("0", 0, candidate.ToString())).ToArray(), token, region).ConfigureAwait(false);
                await _client.Voice.SendCandidatesAsync(result.ViewerSession!, [], token, region).ConfigureAwait(false);
                var playback = connection.Playback;
                transport.AudioReceived += playback.Push;
                transport.DataReceived += json => OnData(connection, json);
                transport.RemoteReportReceived += report => OnRemoteReport(connection, report);
                transport.Failed += reason => connection.Failure ??= reason;
                await transport.ConnectAsync(result.AnswerSdp!, token).ConfigureAwait(false);
                if (!transport.DataChannelOpen)
                {
                    throw new InvalidOperationException("data channel did not open");
                }

                playback.Reset();
                // VOICE_STATE_WAIT_FOR_DATA_CHANNEL: the join ("p" only for the agent's region; ad-hoc connections are always
                // primary), then a forced position update.
                var primary = connection.Channel is not null || connection.RegionHandle == _client.Voice.ActiveRegionHandle;
                transport.SendData(primary ? "{\"j\":{\"p\":true}}" : "{\"j\":{}}");
                transport.SendData(PositionJson(_avatarPose, _listenerPose));
                lock (_gate)
                {
                    connection.Transport = transport;
                    connection.ViewerSession = result.ViewerSession;
                    connection.Primary = primary;
                    connection.LastError = null;
                    if (primary)
                    {
                        _sentMutes.Clear();
                        var self = SelfId();
                        _participants.TryAdd(self, new Participant(self) { Region = connection.RegionHandle });
                    }
                }

                Connects++;
                LastError = null;
                Bump();
                return true;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                transport.Dispose();
                connection.LastError = error.GetType().Name + ": " + error.Message;
                LastError = connection.LastError;
                Failures++;
                return false;
            }
        }

        /// <summary>Closes and forgets a connection; its stream leaves the mix and its region's participants go.</summary>
        private async Task RemoveAsync(Connection connection)
        {
            await DisconnectAsync(connection, sendBreak: true).ConfigureAwait(false);
            Playback.Remove(connection.Playback);
            lock (_gate)
            {
                _connections.Remove(connection);
            }

            RefreshLive();
        }

        private async Task CloseAllAsync(bool sendBreak)
        {
            foreach (var connection in _connections.ToArray())
            {
                if (connection.Connecting is { } attempt)
                {
                    try
                    {
                        await attempt.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }

                    connection.Connecting = null;
                }

                await RemoveAsync(connection).ConfigureAwait(false);
            }

            lock (_gate)
            {
                _participants.Clear();
            }

            _sessionKey = null;
            Bump();
        }

        private async Task DisconnectAsync(Connection connection, bool sendBreak)
        {
            WebRtcVoiceTransport? transport;
            LlsdXml.Value? session;
            lock (_gate)
            {
                transport = connection.Transport;
                session = connection.ViewerSession;
                connection.Transport = null;
                connection.ViewerSession = null;
                connection.Primary = false;
                var self = SelfId();
                List<Guid>? gone = null;
                foreach (var participant in _participants.Values)
                {
                    if (participant.Region == connection.RegionHandle && participant.AgentId != self)
                    {
                        (gone ??= []).Add(participant.AgentId);
                    }
                }

                if (gone is not null)
                {
                    foreach (var agentId in gone)
                    {
                        _participants.Remove(agentId);
                    }
                }
            }

            RefreshLive();
            if (transport is null)
            {
                return;
            }

            transport.AudioReceived -= connection.Playback.Push;
            if (sendBreak && session is not null)
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    LastBreakStatus = await _client.Voice.BreakAsync(session, timeout.Token, connection.RegionHandle).ConfigureAwait(false);
                    BreaksSent++;
                }
                catch (Exception error) when (error is OperationCanceledException or HttpRequestException or InvalidOperationException or LibFopSLop.Protocol.Http.GridException)
                {
                    LastBreakStatus = 0;
                    // Courtesy only; dropping the transport ends the session on the server too.
                }
            }

            transport.Dispose();
            connection.Playback.Reset();
            Bump();
        }

        private void UpdatePosition(AvatarLocation location)
        {
            // llvoicewebrtc.cpp:1187-1316: head = avatar + 1 m; listener tethered to 50 m of the avatar.
            var heading = _client.Avatar.Heading;
            var yaw = MathF.Atan2(heading.Y, heading.X);
            var avatar = new VoicePose(location.GlobalX, location.GlobalY, location.GlobalZ + 1, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, yaw));
            VoicePose listener;
            lock (_gate)
            {
                listener = _listenerRequested ?? avatar;
            }

            if (DistanceSquared(_avatarPose, avatar) > 0.01)
            {
                _avatarPose = avatar with { Rotation = _avatarPose.Rotation };
                _spatialDirty = true;
            }

            if (_avatarPose.Rotation != avatar.Rotation && MathF.Abs(Quaternion.Dot(_avatarPose.Rotation, avatar.Rotation)) < MinusculeAngleCos)
            {
                _avatarPose = _avatarPose with { Rotation = avatar.Rotation };
                _spatialDirty = true;
            }

            var dx = listener.X - _avatarPose.X;
            var dy = listener.Y - _avatarPose.Y;
            var dz = listener.Z - _avatarPose.Z;
            var distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (distance > MaxAudioDistance)
            {
                var scale = MaxAudioDistance / distance;
                listener = listener with { X = _avatarPose.X + dx * scale, Y = _avatarPose.Y + dy * scale, Z = _avatarPose.Z + dz * scale };
            }

            if (DistanceSquared(_listenerPose, listener) > 0.01)
            {
                _listenerPose = listener with { Rotation = _listenerPose.Rotation };
                _spatialDirty = true;
            }

            if (_listenerPose.Rotation != listener.Rotation)
            {
                _listenerPose = _listenerPose with { Rotation = listener.Rotation };
                _spatialDirty = true;
            }
        }

        private void SendPositionUpdate(bool force)
        {
            if (!_spatialDirty && !force)
            {
                return;
            }

            if (Send(PositionJson(_avatarPose, _listenerPose)))
            {
                _spatialDirty = false;
                PositionUpdatesSent++;
            }
        }

        /// <summary>The position JSON for a pose pair (exposed for tests): centimetres and quaternion x100, truncated like (int) casts.</summary>
        internal static string PositionJson(VoicePose avatar, VoicePose listener)
        {
            var builder = new StringBuilder(160);
            builder.Append("{\"sp\":");
            AppendVector(builder, avatar);
            builder.Append(",\"sh\":");
            AppendQuaternion(builder, avatar.Rotation);
            builder.Append(",\"lp\":");
            AppendVector(builder, listener);
            builder.Append(",\"lh\":");
            AppendQuaternion(builder, listener.Rotation);
            builder.Append('}');
            return builder.ToString();
        }

        private static void AppendVector(StringBuilder builder, VoicePose pose)
        {
            builder.Append(CultureInfo.InvariantCulture, $"{{\"x\":{(int)(pose.X * 100)},\"y\":{(int)(pose.Y * 100)},\"z\":{(int)(pose.Z * 100)}}}");
        }

        private static void AppendQuaternion(StringBuilder builder, Quaternion rotation)
        {
            builder.Append(CultureInfo.InvariantCulture, $"{{\"x\":{(int)(rotation.X * 100)},\"y\":{(int)(rotation.Y * 100)},\"z\":{(int)(rotation.Z * 100)},\"w\":{(int)(rotation.W * 100)}}}");
        }

        private static double DistanceSquared(VoicePose a, VoicePose b)
        {
            var dx = a.X - b.X;
            var dy = a.Y - b.Y;
            var dz = a.Z - b.Z;
            return dx * dx + dy * dy + dz * dz;
        }

        /// <summary>
        /// Capture thread: forwards an encoded frame to the primary connection only (neighbouring connections stay muted so
        /// peers do not hear us twice, LLVoiceWebRTCSpatialConnection::setMuteMic); a new connection starts with the marker bit.
        /// </summary>
        private void SendMicrophonePacket(ReadOnlySpan<byte> opus, int samples, bool marker)
        {
            WebRtcVoiceTransport? transport = null;
            foreach (var connection in Volatile.Read(ref _live))
            {
                if (connection.Primary)
                {
                    transport = connection.Transport;
                    break;
                }
            }

            if (transport is null)
            {
                return;
            }

            if (!ReferenceEquals(transport, _lastMicrophoneTransport))
            {
                _lastMicrophoneTransport = transport;
                marker = true;
            }

            transport.SendAudio(opus, samples, marker);
            Interlocked.Increment(ref _microphonePacketsSent);
        }

        /// <summary>sessionState::sendData: every connection that is up gets the message.</summary>
        private bool Send(string json)
        {
            var sent = false;
            foreach (var connection in Volatile.Read(ref _live))
            {
                if (connection.Transport is { } transport)
                {
                    transport.SendData(json);
                    sent = true;
                }
            }

            return sent;
        }

        /// <summary>The server's RTCP report on our stream (primary connection): its loss drives the encoder's FEC (V4b).</summary>
        private void OnRemoteReport(Connection connection, RtcpRemoteReport report)
        {
            if (!connection.Primary)
            {
                return;
            }

            UplinkReport = report;
            Microphone.ApplyUplinkLoss(report.FractionLost);
        }

        /// <summary>The server's latest RTCP reception report on our microphone stream (loss, jitter, round trip), or null.</summary>
        public RtcpRemoteReport? UplinkReport { get; private set; }

        /// <summary>Our latest RTCP report on the server's mixed stream, or null.</summary>
        public RtcpReportBlock? DownlinkReport
        {
            get
            {
                foreach (var connection in Volatile.Read(ref _live))
                {
                    if (connection.Primary)
                    {
                        return connection.Transport?.LastLocalReport;
                    }
                }

                return null;
            }
        }

        /// <summary>A data-channel message; the mute/gain reply for joiners goes back on the same connection.</summary>
        private void OnData(Connection connection, string json)
        {
            var reply = ApplyData(json, connection.RegionHandle);
            if (reply is not null)
            {
                connection.Transport?.SendData(reply);
            }
        }

        /// <summary>
        /// Applies one data-channel message (llvoicewebrtc.cpp:3391-3600): an object keyed by agent id holding "V" version
        /// (self), "j" join ("p" primary), "l" leave, "p" power (level x128), "v" speaking, "m" moderator mute. Joins of
        /// non-primary participants are ignored (they belong to a neighbouring server); a leave only removes a participant
        /// whose primary server is the one reporting it (removeParticipantByID, :1435-1449). Returns the mute/gain JSON to
        /// send for joiners we have muted or re-gained, or null.
        /// </summary>
        internal string? ApplyData(string json, ulong region = 0)
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(json);
            }
            catch (JsonException)
            {
                return null;
            }

            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                var self = SelfId();
                var changed = false;
                StringBuilder? mutes = null;
                StringBuilder? gains = null;
                lock (_gate)
                {
                    foreach (var element in document.RootElement.EnumerateObject())
                    {
                        if (!Guid.TryParse(element.Name, out var agentId) || agentId == Guid.Empty || element.Value.ValueKind != JsonValueKind.Object)
                        {
                            continue; // a test client
                        }

                        var data = element.Value;
                        if (agentId == self && data.TryGetProperty("V", out var version) && version.ValueKind == JsonValueKind.String)
                        {
                            ServerVersion = version.GetString();
                        }

                        _participants.TryGetValue(agentId, out var participant);
                        if (data.TryGetProperty("j", out var join) && join.ValueKind == JsonValueKind.Object)
                        {
                            var primary = join.TryGetProperty("p", out var p) && p.ValueKind is JsonValueKind.True;
                            if (agentId != self && EffectiveMute(agentId))
                            {
                                AppendMapEntry(ref mutes, agentId, "true");
                                _sentMutes[agentId] = true;
                            }

                            if (_userGains.TryGetValue(agentId, out var gain))
                            {
                                AppendMapEntry(ref gains, agentId, ((uint)(gain * PeerGainConversionFactor)).ToString(CultureInfo.InvariantCulture));
                            }

                            if (primary)
                            {
                                if (participant is null)
                                {
                                    participant = new Participant(agentId);
                                    _participants[agentId] = participant;
                                }

                                // A crossing moves the participant's primary server to the new region.
                                participant.Region = region;
                                changed = true;
                                if (agentId != self && _call is not null)
                                {
                                    _callPeerSeen = true;
                                }
                            }
                        }

                        if (participant is null)
                        {
                            continue;
                        }

                        if (data.TryGetProperty("l", out var leave) && leave.ValueKind == JsonValueKind.True)
                        {
                            if (agentId != self && participant.Region == region)
                            {
                                _participants.Remove(agentId);
                                changed = true;
                            }

                            continue;
                        }

                        if (data.TryGetProperty("p", out var power) && power.ValueKind == JsonValueKind.Number && power.TryGetInt64(out var level))
                        {
                            participant.Level = level / 128f;
                            changed = true;
                        }

                        if (data.TryGetProperty("v", out var speaking) && speaking.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            participant.IsSpeaking = speaking.GetBoolean();
                            changed = true;
                        }

                        // A neighbouring server's word does not count (llvoicewebrtc.cpp:3522-3541)
                        if ((_call is not null || participant.Region == region)
                            && data.TryGetProperty("m", out var moderatorMute) && moderatorMute.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            participant.IsModeratorMuted = moderatorMute.GetBoolean();
                            changed = true;
                        }
                    }
                }

                if (changed)
                {
                    Bump();
                }

                if (mutes is null && gains is null)
                {
                    return null;
                }

                var reply = new StringBuilder("{");
                if (mutes is not null)
                {
                    reply.Append("\"m\":{").Append(mutes).Append('}');
                }

                if (gains is not null)
                {
                    reply.Append(mutes is null ? "" : ",").Append("\"ug\":{").Append(gains).Append('}');
                }

                return reply.Append('}').ToString();
            }
        }

        private static void AppendMapEntry(ref StringBuilder? map, Guid agentId, string value)
        {
            map ??= new StringBuilder();
            if (map.Length > 0)
            {
                map.Append(',');
            }

            map.Append('"').Append(agentId.ToString()).Append("\":").Append(value);
        }

        private Guid SelfId()
        {
            try
            {
                return _client.Avatar.Id;
            }
            catch (InvalidOperationException)
            {
                return Guid.Empty;
            }
        }

        private void SetState(VoiceConnectionState state)
        {
            if (State != state)
            {
                State = state;
                Bump();
            }
        }

        private void Bump()
        {
            Interlocked.Increment(ref _version);
            Changed?.Invoke();
        }

        /// <summary>One spatial connection (LLVoiceWebRTCSpatialConnection): loop-thread state plus the live transport.</summary>
        private sealed record CallRequest(VoiceCallChannel Channel, bool WaitForPeer, bool HangUpWhenAlone);

        /// <summary>
        /// Call progress after each tick: ringing until another participant joins (outgoing p2p), connected, or ended when a
        /// p2p peer leaves (sessionState::removeParticipant with mHangupOnLastLeave) or the channel keeps refusing us.
        /// </summary>
        private void UpdateCallState(CallRequest call, Connection? connection)
        {
            var others = 0;
            lock (_gate)
            {
                var self = SelfId();
                foreach (var agentId in _participants.Keys)
                {
                    if (agentId != self)
                    {
                        others++;
                    }
                }
            }

            if (connection?.Transport is null)
            {
                if (connection is { ProvisionFailures: >= 3 })
                {
                    EndCall(connection.LastError ?? "ChannelJoinFailed");
                }

                return;
            }

            if (call.HangUpWhenAlone && _callPeerSeen && others == 0)
            {
                EndCall("PeerLeft");
                return;
            }

            if (call.HangUpWhenAlone && _callPeerSeen == false)
            {
                var now = Environment.TickCount64;
                if (_callAloneSince == 0)
                {
                    _callAloneSince = now;
                }

                if (EndOfLonelyCall(call.WaitForPeer, now - _callAloneSince) is { } reason)
                {
                    EndCall(reason);
                    return;
                }
            }

            SetCallState(call.WaitForPeer && !_callPeerSeen ? VoiceCallState.Ringing : VoiceCallState.Connected);
        }

        /// <summary>Called and not answered, or answered after the caller hung up, which nothing tells: nobody will come.</summary>
        internal static string? EndOfLonelyCall(bool isOwnCall, long aloneMs) => aloneMs > (isOwnCall ? AnswerExpectedMs : CallerExpectedMs)
            ? isOwnCall ? "NoAnswer" : "PeerLeft"
            : null;

        private void EndCall(string reason)
        {
            CallEndReason = reason;
            _call = null;
            SetCallState(VoiceCallState.Ended);
        }

        private void SetCallState(VoiceCallState state)
        {
            if (CallState != state)
            {
                CallState = state;
                Bump();
            }
        }

        private sealed class Connection(ulong regionHandle, int? parcelLocalId, VoiceCallChannel? channel = null)
        {
            public ulong RegionHandle { get; } = regionHandle;
            public int? ParcelLocalId { get; } = parcelLocalId;
            /// <summary>The group/ad-hoc/p2p channel this connection joins (multiagent), or null for spatial.</summary>
            public VoiceCallChannel? Channel { get; } = channel;
            public int ProvisionFailures;
            public VoicePlayback Playback { get; } = new();
            public volatile WebRtcVoiceTransport? Transport;
            public LlsdXml.Value? ViewerSession;
            public volatile bool Primary;
            public Task<bool>? Connecting;
            public long RetryAt;
            public long UnwantedSince;
            public double RetryWaitSeconds = 0.5 + Random.Shared.NextDouble();
            public volatile string? Failure;
            public string? LastError;

            public void GrowRetry()
            {
                if (RetryWaitSeconds < MaxRetryWaitSeconds)
                {
                    RetryWaitSeconds += 0.5 + Random.Shared.NextDouble();
                }
            }

            public void ResetRetry() => RetryWaitSeconds = 0.5 + Random.Shared.NextDouble();
        }

        private sealed class Participant(Guid agentId)
        {
            public Guid AgentId { get; } = agentId;
            public ulong Region { get; set; }
            public bool IsSpeaking { get; set; }
            public float Level { get; set; }
            public bool IsModeratorMuted { get; set; }
        }
    }
}
