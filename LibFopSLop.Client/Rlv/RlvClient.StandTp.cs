using System.Numerics;

namespace LibFopSLop.Client
{
    public sealed partial class RlvClient
    {
        private (ulong RegionHandle, Vector3 Position)? _sitSource;
        private bool _wasSitting;

        /// <summary>Set when the simulator confirms a sit after a place was recorded, so a sit shorter than a check is not missed.</summary>
        private bool _seatedSinceSource;

        /// <summary>
        /// Under <c>@standtp</c> a sit records where the avatar stood (a sit while already seated is refused by the seat
        /// checks), so standing up can take it back there (llviewermenu.cpp handle_object_sit, rlvhandler.cpp @sit force).
        /// </summary>
        private void RecordSitSource()
        {
            if (Enabled == false)
            {
                return;
            }

            if (Permissions.CanStandTp() == true || _client.GetActiveSessionOrNull() is not { } session
                || IsSitting(session) == true || session.CurrentLocation is not { } location)
            {
                return;
            }

            lock (_gate)
            {
                _sitSource = (location.RegionHandle, location.Position);
                _seatedSinceSource = false;
            }
        }

        private async Task PumpSeatingAsync(CancellationToken token)
        {
            while (token.IsCancellationRequested == false)
            {
                try
                {
                    using var subscription = _client.Subscribe<AvatarSeatedEvent>(16).BufferOnOverflow();
                    await foreach (var _ in subscription.ReadAllAsync(token).ConfigureAwait(false))
                    {
                        lock (_gate)
                        {
                            _seatedSinceSource = _sitSource is not null;
                        }
                    }

                    return;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    ActionFailed?.Invoke("standtp", exception);
                    await DelayQuietlyAsync(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Once a second: when the avatar has just stood up under <c>@standtp</c>, it is teleported back to where it
        /// sat down from, past <c>@tploc</c> and <c>@tplocal</c> (RlvHandler::onSitOrStand, RlvUtil::forceTp). The
        /// recorded place is forgotten on every stand, so it never outlives the sit it belongs to.
        /// </summary>
        private async Task CheckStandTpAsync(CancellationToken token)
        {
            if (Enabled == false || _client.GetActiveSessionOrNull() is not { } session)
            {
                return;
            }

            var sitting = IsSitting(session);
            bool seated;
            lock (_gate)
            {
                seated = _seatedSinceSource;
            }

            var stood = (_wasSitting == true || seated == true) && sitting == false;
            _wasSitting = sitting;
            if (stood == false)
            {
                return;
            }

            (ulong RegionHandle, Vector3 Position)? source;
            lock (_gate)
            {
                source = _sitSource;
                _sitSource = null;
                _seatedSinceSource = false;
            }

            if (source is not { } place || Permissions.CanStandTp() == true)
            {
                return;
            }

            try
            {
                await RunForcedAsync(() => TeleportToAsync(place.RegionHandle, place.Position, token)).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ActionFailed?.Invoke("standtp", exception);
            }
        }

        private async Task TeleportToAsync(ulong regionHandle, Vector3 position, CancellationToken token)
        {
            if (Host is { } host && await host.TeleportAsync(regionHandle, position, null, token).ConfigureAwait(false) == true)
            {
                return;
            }

            if (_client.Avatar.Location?.RegionHandle == regionHandle)
            {
                await _client.Movement.TeleportWithinRegionAsync(position, Vector3.UnitY, token).ConfigureAwait(false);
                return;
            }

            await _client.Teleport.ToRegionAsync(regionHandle, position, Vector3.UnitY, token).ConfigureAwait(false);
        }
    }
}
