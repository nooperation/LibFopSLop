using System.Numerics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Goes home a minute before the region restarts, which would sign the avatar out, and comes back once the region is up
    /// again. Both are off by default and not in the official viewer.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private RegionRestartTime? _restartEscape;
        private RestartReturn? _restartReturn;
        private ulong _staysThroughRestartIn;
        private bool _restartTeleporting;

        /// <summary>Whether the avatar is taken home before the announced restart.</summary>
        public bool WillLeaveBeforeRestart => _restartEscape is not null;

        public bool CanGoHomeNow => IsConnected && RlvAllowsTeleportHome;

        /// <summary>The region the avatar goes back to after its restart, or null.</summary>
        public string? ReturnsToRegion => _restartReturn?.RegionName;

        private void PlanRestartEscape(RegionRestartWarning warning)
        {
            // A new warning also comes with every announcement of the same restart
            if (_settings.LeaveBeforeRestart && warning.RegionHandle != _staysThroughRestartIn)
            {
                SetRestartEscape(new RegionRestartTime(warning.DeadlineUtc, _restartEscape?.NextTry ?? default));
            }
        }

        /// <summary>The user stays, whatever the preference says, until they leave the region or the restart is cancelled.</summary>
        public void StayThroughRestart()
        {
            _staysThroughRestartIn = _renderRegionHandle;
            SetRestartEscape(null);
            DiagnosticsHub.Record("region-restart", "Staying through the restart.", null);
        }

        /// <summary>Leaves at once instead of at the last minute.</summary>
        public Task LeaveRestartingRegionAsync()
        {
            return RegionRestart is { } warning ? LeaveForRestartAsync(warning.DeadlineUtc) : Task.CompletedTask;
        }

        public void StopReturningAfterRestart()
        {
            if (_restartReturn is null)
            {
                return;
            }

            _restartReturn = null;
            OnPropertyChanged(nameof(ReturnsToRegion));
        }

        private void SetRestartEscape(RegionRestartTime? escape)
        {
            _restartEscape = escape;
            OnPropertyChanged(nameof(WillLeaveBeforeRestart));
        }

        private void EndRestartEscape()
        {
            SetRestartEscape(null);
            _staysThroughRestartIn = 0;
        }

        private void TickRestartEscape()
        {
            if (_restartTeleporting || State != SessionState.Connected)
            {
                return;
            }

            var now = DateTimeOffset.UtcNow;
            if (_restartEscape is { } escape && RestartEscape.IsTimeToLeave(escape, now))
            {
                _ = LeaveForRestartAsync(escape.Deadline);
            }
            else if (_restartReturn is { } plan && now >= plan.NextLook)
            {
                _ = ReturnAfterRestartAsync(plan);
            }
        }

        private async Task LeaveForRestartAsync(DateTimeOffset deadline)
        {
            if (_restartTeleporting || _session.Client is not { } client || client.Avatar.Location is not { } stood)
            {
                return;
            }

            if (CanGoHomeNow == false)
            {
                StayThroughRestart();
                ShowLocalNotice("A restriction (RLV) keeps you here through the restart.");
                return;
            }

            _restartTeleporting = true;
            var name = RegionName;
            try
            {
                StopResidentPursuitForManualMovement();
                ShowLocalNotice("Going home before the region restarts…");
                await client.Teleport.ToLandmarkAsync(Guid.Empty, _sessionLifetime.Token).ConfigureAwait(true);
                if (client.Avatar.Location is not { } arrived || arrived.RegionHandle == stood.RegionHandle)
                {
                    StayAtHomeThroughRestart();
                    return;
                }

                SetRestartEscape(null);
                if (_settings.ReturnAfterRestart)
                {
                    _restartReturn = RestartEscape.PlanReturn(name, stood.RegionHandle, stood.Position, arrived.RegionHandle, deadline);
                    OnPropertyChanged(nameof(ReturnsToRegion));
                    ShowLocalNotice($"You go back to {RlvLocationText(name)} when it is up again, unless you leave here first.");
                }

                DiagnosticsHub.Record("region-restart", "Left before the restart.", new { name, stood.Position.X, stood.Position.Y, stood.Position.Z, returns = _settings.ReturnAfterRestart });
            }
            catch (OperationCanceledException)
            {
                // Signed out
            }
            catch (RemoteTeleportException exception) when (exception.Code == RemoteTeleportException.Cancelled)
            {
                // The user called it off, and the viewer has said so
                StayThroughRestart();
            }
            catch (RemoteTeleportException exception) when (RestartEscape.IsThereAlready(exception.Detail))
            {
                StayAtHomeThroughRestart();
            }
            catch (Exception exception)
            {
                if (_restartEscape is { } escape)
                {
                    SetRestartEscape(escape with { NextTry = DateTimeOffset.UtcNow + RestartEscape.RetryLeaving });
                }

                ShowLocalNotice($"Going home did not work: {ErrorText.Describe(exception)}");
                DiagnosticsHub.Record("region-restart", "Leaving failed.", new { error = exception.Message });
            }
            finally
            {
                _restartTeleporting = false;
            }
        }

        private void StayAtHomeThroughRestart()
        {
            StayThroughRestart();
            ShowLocalNotice("Your home is in this region too. You will be signed out when it restarts.");
        }

        private async Task ReturnAfterRestartAsync(RestartReturn plan)
        {
            if (_session.Client is not { } client)
            {
                return;
            }

            var text = RlvLocationText(plan.RegionName);
            if (_renderRegionHandle != plan.WaitingIn)
            {
                // The user went on by themselves
                StopReturningAfterRestart();
                DiagnosticsHub.Record("region-restart", "Not going back: left the place of waiting.", null);
                return;
            }

            if (DateTimeOffset.UtcNow > plan.GiveUpAt)
            {
                StopReturningAfterRestart();
                ShowLocalNotice($"{text} did not come back. You stay here.");
                return;
            }

            _restartTeleporting = true;
            try
            {
                var region = await client.Map.GetRegionAsync(plan.RegionName, _sessionLifetime.Token).ConfigureAwait(true);
                if (ReferenceEquals(_restartReturn, plan) == false)
                {
                    // Called off while the map was asked
                    return;
                }

                if (RegionWatch.StateOf(region) == RegionState.Online)
                {
                    ShowLocalNotice($"{text} is up again. Going back…");
                    await client.Teleport.ToRegionAsync(plan.RegionHandle, plan.Position, Vector3.UnitX, _sessionLifetime.Token).ConfigureAwait(true);
                    StopReturningAfterRestart();
                    DiagnosticsHub.Record("region-restart", "Went back after the restart.", new { plan.RegionName });
                    return;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (RemoteTeleportException exception) when (exception.Code == RemoteTeleportException.Cancelled)
            {
                // The user called it off, and wants to stay
                StopReturningAfterRestart();
                DiagnosticsHub.Record("region-restart", "Not going back: called off.", null);
                return;
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("region-restart", "Going back failed.", new { error = exception.Message });
            }
            finally
            {
                _restartTeleporting = false;
            }

            if (ReferenceEquals(_restartReturn, plan))
            {
                _restartReturn = plan with { NextLook = DateTimeOffset.UtcNow + RestartEscape.LookAgain };
            }
        }

        private void ForgetRestartEscape()
        {
            EndRestartEscape();
            StopReturningAfterRestart();
        }
    }
}
