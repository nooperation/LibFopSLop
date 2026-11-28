using System.Numerics;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record ParcelPropertiesReceivedEvent(SimParcelProperties Parcel) : ClientEvent;

    public sealed record ParcelDwellReceivedEvent(SimParcelDwell Dwell) : ClientEvent;
    public sealed record ParcelInfoReceivedEvent(ParcelInfo Parcel) : ClientEvent;

    /// <summary>Read-only parcel information: rules, prims, media and access, plus the dwell counter.</summary>
    public sealed class ParcelClient
    {
        private readonly SecondLifeClient _client;

        internal ParcelClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>Latest parcel the simulator reported, or null until one arrives.</summary>
        public SimParcelProperties? Current => _client.GetConnectedSession().CurrentParcel;

        /// <summary>Requests a parcel by id with ParcelInfoRequest and waits for the matching ParcelInfoReply.</summary>
        public Task<ParcelInfo> RequestParcelInfoAsync(Guid parcelId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(parcelId, Guid.Empty);
            return _client.GetConnectedSession().RequestParcelInfoAsync(parcelId, cancellationToken);
        }
        /// <summary>Requests the parcel containing a region-local point and waits for the matching reply.</summary>
        public Task<SimParcelProperties> GetParcelAtAsync(Vector3 regionLocalPosition, CancellationToken cancellationToken = default)
        {
            if (float.IsFinite(regionLocalPosition.X) == false || float.IsFinite(regionLocalPosition.Y) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(regionLocalPosition), regionLocalPosition, "The position must be finite.");
            }

            if (regionLocalPosition.X is < 0 or >= 256 || regionLocalPosition.Y is < 0 or >= 256)
            {
                throw new ArgumentOutOfRangeException(nameof(regionLocalPosition), regionLocalPosition, "The position must be inside the region.");
            }

            var west = MathF.Floor(regionLocalPosition.X / 4) * 4;
            var south = MathF.Floor(regionLocalPosition.Y / 4) * 4;
            return _client.GetConnectedSession().RequestParcelAsync(west, south, west + 4, south + 4, cancellationToken);
        }

        /// <summary>Requests the parcel dwell counter by parcel local id and waits for the reply.</summary>
        /// <summary>Requests the region estate covenant (EstateCovenantRequest) and reads EstateCovenantReply.</summary>
        /// <summary>Resolves the parcel id at a region position through the RemoteParcelRequest capability.</summary>
        public Task<Guid> GetParcelIdAsync(System.Numerics.Vector3 regionLocalPosition, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetParcelIdAsync(regionLocalPosition, cancellationToken);
        }

        /// <summary>Reads the LandResources answer (script resource summary/details URLs) for a parcel.</summary>
        public Task<Protocol.Http.LandResourceDocuments> GetLandResourcesAsync(Guid parcelId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(parcelId, Guid.Empty);
            return _client.GetConnectedSession().GetLandResourcesAsync(parcelId, cancellationToken);
        }

        /// <summary>Fetches an absolute HTTPS document URL a capability returned, such as a script resource summary.</summary>
        public Task<Protocol.LlsdXml.Value> GetDocumentAsync(Uri endpoint, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(endpoint);
            return _client.GetConnectedSession().GetAbsoluteDocumentAsync(endpoint, cancellationToken);
        }
        public Task<EstateCovenant> GetCovenantAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetEstateCovenantAsync(cancellationToken);
        }

        public Task<SimParcelDwell> GetDwellAsync(int parcelLocalId, CancellationToken cancellationToken = default)
        {
            if (parcelLocalId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelLocalId), parcelLocalId, "A positive parcel local id is required.");
            }

            return _client.GetConnectedSession().RequestParcelDwellAsync(parcelLocalId, cancellationToken);
        }
    }

    internal sealed partial class ClientSession
    {
        private const int SelectedParcelSequenceId = -10000;
        private TaskCompletionSource<SimParcelProperties>? _parcelRequest;
        private TaskCompletionSource<SimParcelDwell>? _parcelDwell;
        private TaskCompletionSource<ParcelInfo>? _parcelInfo;
        private SimParcelProperties? _currentParcel;

        internal SimParcelProperties? CurrentParcel => Volatile.Read(ref _currentParcel);

        public async Task<SimParcelProperties> RequestParcelAsync(float west, float south, float east, float north, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            var received = new TaskCompletionSource<SimParcelProperties>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_diagnosticsGate)
            {
                if (_parcelRequest is not null)
                {
                    throw new ParcelException("ParcelRequestInProgress");
                }

                _parcelRequest = received;
            }

            try
            {
                var login = _login!;
                await Objects.SendAsync(MessageId.ParcelPropertiesRequest,
                    SimMessages.ParcelPropertiesRequest(login.Agent, login.Session, SelectedParcelSequenceId, west, south, east, north, snapSelection: true),
                    stop.Token).ConfigureAwait(false);
                return await received.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw new ParcelException("ParcelRequestTimeout");
            }
            finally
            {
                lock (_diagnosticsGate)
                {
                    _parcelRequest = null;
                }
            }
        }

        public async Task<SimParcelDwell> RequestParcelDwellAsync(int localId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            var received = new TaskCompletionSource<SimParcelDwell>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_diagnosticsGate)
            {
                if (_parcelDwell is not null)
                {
                    throw new ParcelException("ParcelDwellRequestInProgress");
                }

                _parcelDwell = received;
            }

            try
            {
                var login = _login!;
                await Objects.SendAsync(MessageId.ParcelDwellRequest,
                    SimMessages.ParcelDwellRequest(login.Agent, login.Session, localId), stop.Token).ConfigureAwait(false);
                return await received.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw new ParcelException("ParcelDwellTimeout");
            }
            finally
            {
                lock (_diagnosticsGate)
                {
                    _parcelDwell = null;
                }
            }
        }

        /// <summary>
        /// Reads a parcel with ParcelInfoRequest/ParcelInfoReply, the current parcel lookup the viewer uses for the world
        /// map, place info and script limits (ParcelProperties is UDPDeprecated). Resolves the parcel id with
        /// <see cref="GetParcelIdAsync"/> when only a position is known.
        /// </summary>
        public async Task<ParcelInfo> RequestParcelInfoAsync(Guid parcelId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(parcelId, Guid.Empty);
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            var received = new TaskCompletionSource<ParcelInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_diagnosticsGate)
            {
                if (_parcelInfo is not null)
                {
                    throw new ParcelException("ParcelInfoRequestInProgress");
                }

                _parcelInfo = received;
            }

            try
            {
                var login = _login!;
                await Objects.SendAsync(MessageId.ParcelInfoRequest,
                    SimMessages.ParcelInfoRequest(login.Agent, login.Session, parcelId), stop.Token).ConfigureAwait(false);
                return await received.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw new ParcelException("ParcelInfoTimeout");
            }
            finally
            {
                lock (_diagnosticsGate)
                {
                    _parcelInfo = null;
                }
            }
        }
        private void ObserveParcels(Packet packet)
        {
            switch (packet.Message)
            {
                case MessageId.ParcelProperties when SimMessages.TryReadParcelProperties(packet.Body, out var parcel):
                    Volatile.Write(ref _currentParcel, parcel);
                    _events.TryWrite(new ParcelPropertiesReceivedEvent(parcel));
                    lock (_diagnosticsGate)
                    {
                        if (parcel.SequenceId == SelectedParcelSequenceId)
                        {
                            _parcelRequest?.TrySetResult(parcel);
                        }
                    }

                    break;
                case MessageId.ParcelInfoReply when SimMessages.TryReadParcelInfo(packet.Body, out var info):
                    _events.TryWrite(new ParcelInfoReceivedEvent(info));
                    lock (_diagnosticsGate)
                    {
                        _parcelInfo?.TrySetResult(info);
                    }

                    break;
                case MessageId.ParcelDwellReply when SimMessages.TryReadParcelDwell(packet.Body, out var dwell):
                    _events.TryWrite(new ParcelDwellReceivedEvent(dwell));
                    lock (_diagnosticsGate)
                    {
                        _parcelDwell?.TrySetResult(dwell);
                    }

                    break;
            }
        }
    }

    public sealed class ParcelException : Exception
    {
        public ParcelException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }
}
