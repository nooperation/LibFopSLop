using System.Globalization;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private readonly object _telehubGate = new();
        private TaskCompletionSource<RegionTelehub?>? _telehubRequest;

        /// <summary>
        /// Sends the viewer's godlike/estate "telehub" "info ui" request (llfloatertelehub.cpp:164-167,
        /// llselectmgr.cpp:2997-3047) with a null invoice and waits for the next TelehubInfo. A null object id
        /// in the reply clears the cached telehub and resolves null. Only the active region is supported
        /// because TelehubInfo is handled on the main circuit.
        /// </summary>
        internal async Task<RegionTelehub?> RequestTelehubInfoAsync(ulong regionHandle, CancellationToken token)
        {
            var login = _login ?? throw new InvalidOperationException("Requesting telehub info requires a ready session.");
            if (regionHandle != 0 && regionHandle != login.RegionHandle)
            {
                throw new EstateException("EstateRegionNotActive");
            }

            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            var request = new TaskCompletionSource<RegionTelehub?>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_telehubGate)
            {
                if (_telehubRequest is not null)
                {
                    throw new EstateException("EstateRequestInProgress");
                }

                _telehubRequest = request;
            }

            try
            {
                await SendEstateCommandAsync(regionHandle, "telehub", Guid.Empty, ["info ui"], stop.Token)
                    .ConfigureAwait(false);
                return await request.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true
                && regionStop.IsCancellationRequested == false)
            {
                throw new EstateException("EstateTimeout");
            }
            finally
            {
                lock (_telehubGate)
                {
                    _telehubRequest = null;
                }
            }
        }

        /// <summary>
        /// Connects the telehub at the selected object (llfloatertelehub.cpp:169-172): "telehub" with the
        /// connect parameter and, when the viewer had a root selected, its local id as the next parameter.
        /// </summary>
        internal Task ConnectTelehubAsync(ulong regionHandle, int? objectLocalId, CancellationToken token)
        {
            return SendTelehubSelectionCommandAsync(regionHandle, "connect", objectLocalId, token);
        }

        /// <summary>Disconnects the telehub (llfloatertelehub.cpp:174-177): "telehub" "delete".</summary>
        internal Task DisconnectTelehubAsync(ulong regionHandle, CancellationToken token)
        {
            return SendEstateCommandAsync(regionHandle, "telehub", Guid.Empty, ["delete"], token);
        }

        /// <summary>Adds a spawn point at the selected object (llfloatertelehub.cpp:179-183).</summary>
        internal Task AddTelehubSpawnPointAsync(ulong regionHandle, int? objectLocalId, CancellationToken token)
        {
            return SendTelehubSelectionCommandAsync(regionHandle, "spawnpoint add", objectLocalId, token);
        }

        /// <summary>
        /// Removes the indexed spawn point (llfloatertelehub.cpp:185-222): "telehub" with the
        /// "spawnpoint remove" parameter followed by the decimal index.
        /// </summary>
        internal Task RemoveTelehubSpawnPointAsync(ulong regionHandle, int spawnPointIndex, CancellationToken token)
        {
            return SendEstateCommandAsync(regionHandle, "telehub", Guid.Empty,
                ["spawnpoint remove", spawnPointIndex.ToString(CultureInfo.InvariantCulture)], token);
        }

        private Task SendTelehubSelectionCommandAsync(ulong regionHandle, string command, int? objectLocalId,
            CancellationToken token)
        {
            List<string> parameters = [command];
            if (objectLocalId is { } localId)
            {
                parameters.Add(localId.ToString(CultureInfo.InvariantCulture));
            }

            return SendEstateCommandAsync(regionHandle, "telehub", Guid.Empty, parameters, token);
        }
    }
}
