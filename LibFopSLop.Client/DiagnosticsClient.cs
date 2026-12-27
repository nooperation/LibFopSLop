using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record SimStatsReceivedEvent(SimStats Stats) : ClientEvent;

    public sealed record WorldTimeReceivedEvent(SimWorldTime Time) : ClientEvent;

    public sealed record RegionInfoReceivedEvent(SimRegionInfo Info) : ClientEvent;

    /// <summary>
    /// The agent circuit's health: ping round trip (the official SIM_PING sample, LLCircuitData::getPingDelay), its
    /// running average, and inbound packets received and counted lost since the circuit opened (a region change
    /// starts a new circuit).
    /// </summary>
    /// <param name="PacketsIn">Packets received on the agent circuit (the packet-loss base); restarts with each region's circuit.</param>
    /// <param name="TotalPacketsIn">Datagrams received on every circuit (agent and neighbours) since login; never decreases.</param>
    /// <param name="TotalPacketsOut">Datagrams sent on every circuit since login.</param>
    /// <param name="TotalBytesIn">Bytes received on every circuit since login (the Statistics "UDP data received").</param>
    /// <param name="TotalBytesOut">Bytes sent on every circuit since login.</param>
    /// <param name="Silence">Since the last packet of the agent's simulator; up to 5 s, its ping interval, is usual. Zero between regions.</param>
    /// <param name="RefusedSends">Packets the operating system did not take, as without a network.</param>
    public sealed record CircuitHealth(double? PingMilliseconds, double AveragedPingMilliseconds, long PacketsIn, long PacketsLost,
        long TotalPacketsIn = 0, long TotalPacketsOut = 0, long TotalBytesIn = 0, long TotalBytesOut = 0,
        TimeSpan Silence = default, long RefusedSends = 0)
    {
        /// <summary>After this long without a packet the session ends (circuit_timeout, llstartup.cpp:714).</summary>
        public static readonly TimeSpan LongestSilence = TimeSpan.FromSeconds(100);

        /// <summary>Lost as a percentage of received, the lag meter's packet-loss figure (llworld.cpp:807-814).</summary>
        public double PacketLossPercent => PacketsIn == 0 ? 0 : 100.0 * PacketsLost / PacketsIn;
    }

    /// <summary>
    /// Where a session stands: <see cref="Ready"/> is false between a region handoff (CrossedRegion, TeleportFinish)
    /// and the destination's AgentMovementComplete, when sends that need a region are refused.
    /// </summary>
    public sealed record SessionStateDiagnostics(
        bool Active,
        bool Connected,
        bool Ready,
        bool EverReady,
        bool Closing,
        ulong RegionHandle,
        int NeighborRegions,
        bool TeleportPending,
        bool TeleportMoving,
        int RegionChanges,
        double? SecondsSinceRegionChange)
    {
        public static SessionStateDiagnostics None { get; } = new(false, false, false, false, false, 0, 0, false, false, 0, null);
    }

    /// <summary>Read-only region diagnostics: region/estate settings, simulator performance counters and sun time.</summary>
    public sealed class DiagnosticsClient
    {
        private readonly SecondLifeClient _client;

        internal DiagnosticsClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>Requests the region/estate information document; anyone may ask, and the reply is matched to the request.</summary>
        /// <summary>Reads the agent circuit's ping and packet-loss counters; cheap enough to call every frame.</summary>
        public CircuitHealth GetCircuitHealth()
        {
            return _client.GetConnectedSession().GetCircuitHealth();
        }

        /// <summary>
        /// For tests: acts as if the network had changed. With <paramref name="reopen"/> the simulators hear from another port, with
        /// <paramref name="look"/> this computer finds that it has another address.
        /// </summary>
        public void ChangeAddress(bool reopen, bool look) => _client.GetConnectedSession().ChangeAddress(reopen, look);

        /// <summary>
        /// The session's state flags, for crash reports and status displays. Never throws: with no session every flag
        /// is false. Carries no identity (no agent, session or capability values), only the region handle.
        /// </summary>
        public SessionStateDiagnostics GetSessionState()
        {
            return _client.GetActiveSessionOrNull()?.GetStateDiagnostics() ?? SessionStateDiagnostics.None;
        }

        /// <summary>Reads the abuse-report categories the simulator offers (AbuseCategories capability).</summary>
        public Task<IReadOnlyList<AbuseCategory>> GetAbuseCategoriesAsync(string? language = null, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetAbuseCategoriesAsync(language, cancellationToken);
        }

        /// <summary>Reads the product/land sku descriptions (ProductInfoRequest capability).</summary>
        public Task<IReadOnlyList<CapabilityProductInfo>> GetProductInfoAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetProductInfoAsync(cancellationToken);
        }

        /// <summary>Fetches the simulator release-notes page body (ServerReleaseNotes capability).</summary>
        public Task<ServerReleaseNotes> GetServerReleaseNotesAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetServerReleaseNotesAsync(cancellationToken);
        }
        public Task<SimRegionInfo> GetRegionInfoAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetRegionInfoAsync(cancellationToken);
        }

        /// <summary>Latest periodic simulator performance snapshot, or null until one arrives.</summary>
        public SimStats? LastSimStats => _client.GetConnectedSession().LastSimStats;

        /// <summary>Latest world clock and sun direction, or null until one arrives.</summary>
        public SimWorldTime? WorldTime => _client.GetConnectedSession().WorldTime;
    }

    internal sealed partial class ClientSession
    {
        private const int MaximumSimStats = 256;
        // LL_SIM_STAT_FPS (llviewerstats.h:38).
        private const uint SimStatFps = 1;
        private readonly Lock _diagnosticsGate = new();
        private TaskCompletionSource<SimRegionInfo>? _regionInfo;
        private SimStats? _simStats;
        private SimWorldTime? _worldTime;

        internal SimStats? LastSimStats => Volatile.Read(ref _simStats);

        internal SimWorldTime? WorldTime => Volatile.Read(ref _worldTime);

        public async Task<SimRegionInfo> GetRegionInfoAsync(CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            var received = new TaskCompletionSource<SimRegionInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_diagnosticsGate)
            {
                if (_regionInfo is not null)
                {
                    throw new RegionDiagnosticsException("RegionInfoRequestInProgress");
                }

                _regionInfo = received;
            }

            try
            {
                var login = _login!;
                await Objects.SendAsync(MessageId.RequestRegionInfo, SimMessages.RequestRegionInfo(login.Agent, login.Session), stop.Token).ConfigureAwait(false);
                return await received.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw new RegionDiagnosticsException("RegionInfoTimeout");
            }
            finally
            {
                lock (_diagnosticsGate)
                {
                    _regionInfo = null;
                }
            }
        }

        private const ulong BlockFlyFlag = 1UL << 19;

        private async Task DropBlockedFlightAsync()
        {
            try
            {
                await QueueMotionAsync(MotionCommand.Fly, MovementControls.None, null, false, CancellationToken.None).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void ObserveRegionDiagnostics(Packet packet)
        {
            switch (packet.Message)
            {
                case MessageId.RegionInfo when SimMessages.TryReadRegionInfo(packet.Body, out var info):
                    _regionName = info.SimName;
                    _regionFlags = info.RegionFlagsExtended ?? info.RegionFlags;
                    _regionSimAccess = info.SimAccess;
                    _regionWaterHeight = info.WaterHeight;
                    _regionBillableFactor = info.BillableFactor;
                    _events.TryWrite(new RegionInfoReceivedEvent(info));
                    lock (_diagnosticsGate)
                    {
                        _regionInfo?.TrySetResult(info);
                    }

                    break;
                case MessageId.SimStats when SimMessages.TryReadSimStats(packet.Body, MaximumSimStats, out var stats):
                    Volatile.Write(ref _simStats, stats);
                    var regionFlags = stats.RegionFlagsExtended ?? stats.RegionFlags;
                    var wasFlying = _motion.Flying;
                    _regionFlags = regionFlags;
                    _regionObjectCapacity = stats.ObjectCapacity;
                    if (stats.Stats.TryGetValue(SimStatFps, out var simFps))
                    {
                        _gameControl.SetServerFrameRate(simFps);
                    }
                    _events.TryWrite(new SimStatsReceivedEvent(stats));
                    if (wasFlying && (regionFlags & BlockFlyFlag) != 0)
                    {
                        _ = DropBlockedFlightAsync();
                    }

                    break;
                case MessageId.SimulatorViewerTimeMessage when SimMessages.TryReadSimWorldTime(packet.Body, out var time):
                    Volatile.Write(ref _worldTime, time);
                    _events.TryWrite(new WorldTimeReceivedEvent(time));
                    break;
            }
        }
    }

    public sealed class RegionDiagnosticsException : Exception
    {
        public RegionDiagnosticsException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }
}
