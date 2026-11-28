using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record SimStatsReceivedEvent(SimStats Stats) : ClientEvent;

    public sealed record WorldTimeReceivedEvent(SimWorldTime Time) : ClientEvent;

    public sealed record RegionInfoReceivedEvent(SimRegionInfo Info) : ClientEvent;

    /// <summary>Read-only region diagnostics: region/estate settings, simulator performance counters and sun time.</summary>
    public sealed class DiagnosticsClient
    {
        private readonly SecondLifeClient _client;

        internal DiagnosticsClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>Requests the region/estate information document; anyone may ask, and the reply is matched to the request.</summary>
        /// <summary>Reads the abuse-report categories the simulator offers (AbuseCategories capability).</summary>
        public Task<IReadOnlyList<AbuseCategory>> GetAbuseCategoriesAsync(string? language = null,
            CancellationToken cancellationToken = default)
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

        private void ObserveRegionDiagnostics(Packet packet)
        {
            switch (packet.Message)
            {
                case MessageId.RegionInfo when SimMessages.TryReadRegionInfo(packet.Body, out var info):
                    _events.TryWrite(new RegionInfoReceivedEvent(info));
                    lock (_diagnosticsGate)
                    {
                        _regionInfo?.TrySetResult(info);
                    }

                    break;
                case MessageId.SimStats when SimMessages.TryReadSimStats(packet.Body, MaximumSimStats, out var stats):
                    Volatile.Write(ref _simStats, stats);
                    _events.TryWrite(new SimStatsReceivedEvent(stats));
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
