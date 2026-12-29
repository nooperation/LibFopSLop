using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Sitting down on the ground while away, and furniture that keeps its permission to animate after the avatar stood up.
    /// Neither is in the official viewer; other open viewer forks are an alternate place to look for Second Life logic.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private Guid _seatRootId;
        private bool _satDownWhileAway;

        private async Task SitWhileAwayAsync(bool away)
        {
            if (away == false)
            {
                if (_satDownWhileAway && IsSeated && SelfParented == false && RlvAllowsStanding)
                {
                    await StandAsync().ConfigureAwait(true);
                }

                _satDownWhileAway = false;
                return;
            }

            if (_settings.SitWhenAway && IsSeated == false && SelfParented == false && IsFlying == false && RlvAllowsSitting)
            {
                await SitGroundAsync().ConfigureAwait(true);
                _satDownWhileAway = IsSeated;
            }
        }

        /// <summary>Follows the own avatar's parent. A seat left by teleport is not told: it is in another region then.</summary>
        private void TrackSeat(SceneEntity self)
        {
            if (_session.Client is not { } client)
            {
                return;
            }

            if (self.ParentLocalId != 0)
            {
                if (client.Objects.TryGetObservedByLocalId(self.RegionHandle, self.ParentLocalId, out var seat) && RootOf(client, seat) is { } root)
                {
                    _seatRootId = root.Id;
                }

                return;
            }

            var left = _seatRootId;
            _seatRootId = Guid.Empty;
            if (left != Guid.Empty && _settings.RevokeAnimationsOnStand && client.Objects.FindObserved(left) is { } furniture
                && furniture.RegionHandle == self.RegionHandle && furniture.Flags.HasFlag(ObjectFlags.OwnedByYou) == false)
            {
                _ = RevokeSeatAnimationsAsync(client, left);
            }
        }

        private async Task RevokeSeatAnimationsAsync(SecondLifeClient client, Guid objectId)
        {
            try
            {
                await client.Scripts.RequestPermissionRevocationAsync(objectId, cancellationToken: _sessionLifetime.Token).ConfigureAwait(false);
                DiagnosticsHub.Record("seat", "Permission to animate taken back.", new { objectId });
            }
            catch (Exception exception) when (exception is InvalidOperationException or OperationCanceledException or IOException or ObjectException)
            {
                DiagnosticsHub.Record("seat", "The permission could not be taken back.", new { objectId, error = exception.Message });
            }
        }

        private void ForgetSeat()
        {
            _seatRootId = Guid.Empty;
            _satDownWhileAway = false;
        }
    }
}
