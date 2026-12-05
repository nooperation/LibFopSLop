using System.Globalization;
using System.Numerics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private readonly SemaphoreSlim _movementGate = new(1, 1);
        private readonly SemaphoreSlim _heldMovementGate = new(1, 1);
        private CancellationTokenSource? _walkToCancellation;
        private MovementControls _heldMovementControls;
        private bool _isFlying;
        private bool _isRunning;
        private bool _isSeated;
        private string _movementStatus = "Movement controls are ready.";
        private string _localX = "128";
        private string _localY = "128";
        private string _localZ = "25";
        private string _teleportDestination = string.Empty;

        public AsyncRelayCommand MoveForwardCommand { get; private set; } = null!;
        public AsyncRelayCommand MoveBackwardCommand { get; private set; } = null!;
        public AsyncRelayCommand MoveLeftCommand { get; private set; } = null!;
        public AsyncRelayCommand MoveRightCommand { get; private set; } = null!;
        public AsyncRelayCommand TurnLeftCommand { get; private set; } = null!;
        public AsyncRelayCommand TurnRightCommand { get; private set; } = null!;
        public AsyncRelayCommand JumpCommand { get; private set; } = null!;
        public AsyncRelayCommand FlyCommand { get; private set; } = null!;
        public AsyncRelayCommand RunCommand { get; private set; } = null!;
        public AsyncRelayCommand StandCommand { get; private set; } = null!;
        public AsyncRelayCommand SitGroundCommand { get; private set; } = null!;
        public AsyncRelayCommand SitStandCommand { get; private set; } = null!;
        public AsyncRelayCommand LocalTeleportCommand { get; private set; } = null!;
        public AsyncRelayCommand RegionTeleportCommand { get; private set; } = null!;
        public AsyncRelayCommand HomeCommand { get; private set; } = null!;

        public string MovementStatus
        {
            get => _movementStatus;
            private set => SetProperty(ref _movementStatus, value);
        }

        public string MovementModeText => $"{(IsFlying ? "Flying" : "Walking")}, {(IsRunning ? "running" : "not running")}{(IsSeated ? ", seated" : string.Empty)}.";

        public string SitStandText => IsSeated == true ? "Stand" : "Sit";
        public string SitStandAccessibleName => IsSeated == true ? "Stand up" : "Sit on the ground";

        public bool IsFlying
        {
            get => _isFlying;
            private set
            {
                if (SetProperty(ref _isFlying, value))
                {
                    OnPropertyChanged(nameof(MovementModeText));
                }
            }
        }

        public bool IsRunning
        {
            get => _isRunning;
            private set
            {
                if (SetProperty(ref _isRunning, value))
                {
                    OnPropertyChanged(nameof(MovementModeText));
                }
            }
        }

        public bool IsSeated
        {
            get => _isSeated;
            private set
            {
                if (SetProperty(ref _isSeated, value))
                {
                    OnPropertyChanged(nameof(MovementModeText));
                    OnPropertyChanged(nameof(SitStandText));
                    OnPropertyChanged(nameof(SitStandAccessibleName));
                }
            }
        }

        public string LocalX
        {
            get => _localX;
            set => SetProperty(ref _localX, value);
        }

        public string LocalY
        {
            get => _localY;
            set => SetProperty(ref _localY, value);
        }

        public string LocalZ
        {
            get => _localZ;
            set => SetProperty(ref _localZ, value);
        }

        public string TeleportDestination
        {
            get => _teleportDestination;
            set => SetProperty(ref _teleportDestination, value);
        }

        private void InitializeMovementCommands()
        {
            MoveForwardCommand = CreateMovementCommand(MovementControls.Forward, "forward");
            MoveBackwardCommand = CreateMovementCommand(MovementControls.Backward, "backward");
            MoveLeftCommand = CreateMovementCommand(MovementControls.StrafeLeft, "left");
            MoveRightCommand = CreateMovementCommand(MovementControls.StrafeRight, "right");
            TurnLeftCommand = CreateMovementCommand(MovementControls.TurnLeft, "left");
            TurnRightCommand = CreateMovementCommand(MovementControls.TurnRight, "right");
            JumpCommand = new AsyncRelayCommand(JumpAsync, () => IsConnected, ReportError);
            FlyCommand = new AsyncRelayCommand(ToggleFlyAsync, () => IsConnected, ReportError);
            RunCommand = new AsyncRelayCommand(ToggleRunAsync, () => IsConnected, ReportError);
            StandCommand = new AsyncRelayCommand(StandAsync, () => IsConnected, ReportError);
            SitGroundCommand = new AsyncRelayCommand(SitGroundAsync, () => IsConnected, ReportError);
            SitStandCommand = new AsyncRelayCommand(ToggleSitStandAsync, () => IsConnected, ReportError);
            LocalTeleportCommand = new AsyncRelayCommand(LocalTeleportAsync, () => IsConnected, ReportError);
            RegionTeleportCommand = new AsyncRelayCommand(RegionTeleportAsync, () => IsConnected, ReportError);
            HomeCommand = new AsyncRelayCommand(GoHomeAsync, () => IsConnected, ReportError);
        }

        private void RefreshMovementCommandStates()
        {
            MoveForwardCommand.RaiseCanExecuteChanged();
            MoveBackwardCommand.RaiseCanExecuteChanged();
            MoveLeftCommand.RaiseCanExecuteChanged();
            MoveRightCommand.RaiseCanExecuteChanged();
            TurnLeftCommand.RaiseCanExecuteChanged();
            TurnRightCommand.RaiseCanExecuteChanged();
            JumpCommand.RaiseCanExecuteChanged();
            FlyCommand.RaiseCanExecuteChanged();
            RunCommand.RaiseCanExecuteChanged();
            StandCommand.RaiseCanExecuteChanged();
            SitGroundCommand.RaiseCanExecuteChanged();
            SitStandCommand.RaiseCanExecuteChanged();
            LocalTeleportCommand.RaiseCanExecuteChanged();
            RegionTeleportCommand.RaiseCanExecuteChanged();
            HomeCommand.RaiseCanExecuteChanged();
        }

        private AsyncRelayCommand CreateMovementCommand(MovementControls controls, string direction)
        {
            return new AsyncRelayCommand(
                () => PulseMovementAsync(controls, direction),
                () => IsConnected,
                ReportError);
        }

        /// <summary>Adds a held movement control; movement continues until the matching release.</summary>
        public void BeginMovementHold(MovementControls controls)
        {
            _ = SetMovementHoldAsync(controls, pressed: true);
        }

        /// <summary>Removes one held movement control and stops when no controls remain.</summary>
        public void EndMovementHold(MovementControls controls)
        {
            _ = SetMovementHoldAsync(controls, pressed: false);
        }

        /// <summary>Releases every held movement control, used when the window loses focus or closes.</summary>
        public void ReleaseMovementHolds()
        {
            _ = SetMovementHoldAsync(MovementControls.None, pressed: false, releaseAll: true);
        }

        private async Task SetMovementHoldAsync(MovementControls controls, bool pressed, bool releaseAll = false)
        {
            await _heldMovementGate.WaitAsync().ConfigureAwait(true);
            try
            {
                if (releaseAll)
                {
                    _heldMovementControls = MovementControls.None;
                }
                else if (pressed)
                {
                    _heldMovementControls |= controls;
                }
                else
                {
                    _heldMovementControls &= ~controls;
                }

                var client = _session.Client;
                if (client is null)
                {
                    return;
                }

                if (_heldMovementControls == MovementControls.None)
                {
                    await client.Movement.StopAsync(_sessionLifetime.Token).ConfigureAwait(true);
                    MovementStatus = "Movement stopped.";
                }
                else
                {
                    await client.Movement.SetInputAsync(_heldMovementControls, _sessionLifetime.Token).ConfigureAwait(true);
                    MovementStatus = $"Holding {DescribeMovementControls(_heldMovementControls)}.";
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
            finally
            {
                _heldMovementGate.Release();
            }
        }

        private static string DescribeMovementControls(MovementControls controls)
        {
            var parts = new List<string>(4);
            if ((controls & MovementControls.Forward) != 0)
            {
                parts.Add("forward");
            }

            if ((controls & MovementControls.Backward) != 0)
            {
                parts.Add("backward");
            }

            if ((controls & MovementControls.StrafeLeft) != 0)
            {
                parts.Add("left");
            }

            if ((controls & MovementControls.StrafeRight) != 0)
            {
                parts.Add("right");
            }

            if ((controls & MovementControls.TurnLeft) != 0)
            {
                parts.Add("turning left");
            }

            if ((controls & MovementControls.TurnRight) != 0)
            {
                parts.Add("turning right");
            }

            if ((controls & MovementControls.Up) != 0)
            {
                parts.Add("up");
            }

            if ((controls & MovementControls.Down) != 0)
            {
                parts.Add("down");
            }

            return parts.Count == 0 ? "movement" : string.Join(" and ", parts);
        }

        /// <summary>
        /// Best-effort direct walk toward a nearby resident. There is no navmesh, so the library turns
        /// and walks in a straight line; the progress monitor stops when the avatar stops advancing.
        /// </summary>
        public async Task WalkToAgentAsync(Guid agentId, string name)
        {
            if (IsConnected == false || _session.Client is not { } client)
            {
                return;
            }

            if (_avatarMap.TryGetValue(agentId, out var avatar) == false
                || avatar.Position is not { } position
                || avatar.RegionHandle == 0)
            {
                Announcer.Announce($"The position of {name} is not known yet.", AnnouncementPriority.Polite);
                return;
            }

            if (IsFlying == true)
            {
                Announcer.Announce($"Land before walking to {name}.", AnnouncementPriority.Polite);
                return;
            }

            var (globalX, globalY) = RegionDistance.GlobalFromRegion(avatar.RegionHandle, position);
            var target = new Vector3((float)globalX, (float)globalY, position.Z);
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_sessionLifetime.Token);
            var previous = Interlocked.Exchange(ref _walkToCancellation, cancellation);
            previous?.Cancel();
            var blocked = false;
            try
            {
                if (IsSeated == true)
                {
                    await client.Movement.StandAsync(cancellation.Token).ConfigureAwait(true);
                    var standDeadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
                    while (IsSeated == true && DateTimeOffset.UtcNow < standDeadline)
                    {
                        await Task.Delay(200, cancellation.Token).ConfigureAwait(true);
                    }

                    if (IsSeated == true)
                    {
                        Announcer.Announce($"Stand up before walking to {name}.", AnnouncementPriority.Polite);
                        return;
                    }
                }

                await client.Movement.SetInputAsync(MovementControls.None, cancellation.Token).ConfigureAwait(true);
                StatusDetail = $"Walking to {name}.";
                Announcer.Announce($"Walking to {name}.", AnnouncementPriority.Polite);
                var walk = client.Movement.WalkToAsync(target, cancellation.Token);
                var bestDistance = double.MaxValue;
                var started = DateTimeOffset.UtcNow;
                var lastProgress = started;
                while (walk.IsCompleted == false)
                {
                    await Task.Delay(500, cancellation.Token).ConfigureAwait(true);
                    if (walk.IsCompleted)
                    {
                        break;
                    }

                    if (client.Avatar.Location is not { } location)
                    {
                        continue;
                    }

                    var (selfX, selfY) = RegionDistance.GlobalFromRegion(location.RegionHandle, location.Position);
                    var deltaX = selfX - target.X;
                    var deltaY = selfY - target.Y;
                    var distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
                    var now = DateTimeOffset.UtcNow;
                    if (distance <= 1.5)
                    {
                        continue;
                    }

                    if (distance < bestDistance - 0.25)
                    {
                        bestDistance = distance;
                        lastProgress = now;
                    }
                    else if (now - started > TimeSpan.FromSeconds(4) && now - lastProgress > TimeSpan.FromSeconds(3))
                    {
                        blocked = true;
                        await cancellation.CancelAsync().ConfigureAwait(true);
                        break;
                    }
                }

                await walk.ConfigureAwait(true);
                if (blocked == false)
                {
                    MovementStatus = $"Reached {name}.";
                    StatusDetail = $"Reached {name}.";
                    Announcer.Announce($"Reached {name}.", AnnouncementPriority.Polite);
                }
            }
            catch (OperationCanceledException)
            {
                if (blocked == true)
                {
                    MovementStatus = $"Could not reach {name}; the path is blocked.";
                    StatusDetail = MovementStatus;
                    Announcer.Announce(
                        $"Could not walk to {name}; the path is blocked. Move closer or walk around the obstacle.",
                        AnnouncementPriority.Polite);
                }
            }
            catch (AvatarSeatingException exception) when (exception.Code == "SitApproachInterrupted")
            {
                MovementStatus = $"Stopped walking to {name}.";
                StatusDetail = MovementStatus;
                Announcer.Announce(MovementStatus, AnnouncementPriority.Polite);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                AddSystemMessage(ErrorText.Describe(exception), ChatMessageKind.Error);
            }
            finally
            {
                if (ReferenceEquals(_walkToCancellation, cancellation) == true)
                {
                    _walkToCancellation = null;
                }

                cancellation.Dispose();
            }
        }

        private async Task PulseMovementAsync(MovementControls controls, string direction)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            if (!await _movementGate.WaitAsync(0).ConfigureAwait(true))
            {
                MovementStatus = "A movement command is already in progress.";
                return;
            }

            try
            {
                await client.Movement.PulseAsync(controls, TimeSpan.FromMilliseconds(700), _sessionLifetime.Token).ConfigureAwait(true);
                MovementStatus = $"Stepped {direction}.";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ReportError(exception);
            }
            finally
            {
                _movementGate.Release();
            }
        }

        private async Task JumpAsync()
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Movement.JumpAsync(_sessionLifetime.Token).ConfigureAwait(true);
                MovementStatus = "Jumped.";
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task ToggleFlyAsync()
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var fly = !IsFlying;
                await client.Movement.SetFlyingAsync(fly, _sessionLifetime.Token).ConfigureAwait(true);
                IsFlying = fly;
                MovementStatus = fly ? "Flying." : "Flying stopped.";
                Announcer.Announce(MovementStatus, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task ToggleRunAsync()
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var run = !IsRunning;
                await client.Movement.SetRunningAsync(run, _sessionLifetime.Token).ConfigureAwait(true);
                IsRunning = run;
                MovementStatus = run ? "Running." : "Walking.";
                Announcer.Announce(MovementStatus, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task StandAsync()
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Movement.StandAsync(_sessionLifetime.Token).ConfigureAwait(true);
                IsSeated = false;
                MovementStatus = "Stood up.";
                Announcer.Announce("Stood up.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task SitGroundAsync()
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Movement.SitOnGroundAsync(_sessionLifetime.Token).ConfigureAwait(true);
                IsSeated = true;
                MovementStatus = "Sitting on the ground.";
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private Task ToggleSitStandAsync()
        {
            return IsSeated == true ? StandAsync() : SitGroundAsync();
        }

        public async Task TeleportToRegionPointAsync(string regionName, double x, double y, double z)
        {
            var client = _session.Client;
            if (client is null || string.IsNullOrWhiteSpace(regionName))
            {
                return;
            }

            try
            {
                MovementStatus = $"Resolving {regionName}…";
                var region = await client.Map.GetRegionAsync(regionName, _sessionLifetime.Token).ConfigureAwait(true);
                var handle = RegionsClient.HandleFromGlobal(region.X * 256.0, region.Y * 256.0);
                var position = new Vector3(
                    (float)Math.Clamp(x, 0, 255.999),
                    (float)Math.Clamp(y, 0, 255.999),
                    (float)Math.Max(0, z));
                MovementStatus = $"Teleporting to {region.Name}…";
                var entered = await client.Teleport.ToRegionAsync(handle, position, Vector3.UnitX, _sessionLifetime.Token).ConfigureAwait(true);
                MovementStatus = $"Arrived in {entered.Name}.";
                Announcer.Announce($"Arrived in {entered.Name}.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task TeleportToAgentAsync(Guid agentId, string name)
        {
            var client = _session.Client;
            if (client is null || agentId == Guid.Empty || agentId == _selfId)
            {
                return;
            }

            if (!_avatarPositions.TryGetValue(agentId, out var entity) || entity.Position is not { } position)
            {
                MovementStatus = $"{name} is not in this region. Offer a teleport or request one instead.";
                Announcer.Announce(MovementStatus, AnnouncementPriority.Polite);
                return;
            }

            try
            {
                var current = client.Regions.Current;
                if (current is not null && current.Handle == entity.RegionHandle)
                {
                    var nearby = new Vector3(
                        Math.Clamp(position.X + 2, 1, 255),
                        Math.Clamp(position.Y + 2, 1, 255),
                        position.Z);
                    MovementStatus = $"Teleporting to {name}…";
                    var local = await client.Movement.TeleportWithinRegionAsync(nearby, cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                    MovementStatus = $"Arrived near {name} at {local.Position.X:0}, {local.Position.Y:0}.";
                    Announcer.Announce(MovementStatus, AnnouncementPriority.Polite);
                    return;
                }

                MovementStatus = $"Teleporting to {name}…";
                var entered = await client.Teleport.ToRegionAsync(
                    entity.RegionHandle,
                    position,
                    Vector3.UnitX,
                    _sessionLifetime.Token).ConfigureAwait(true);
                MovementStatus = $"Arrived near {name} in {entered.Name}.";
                Announcer.Announce(MovementStatus, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task TeleportToLocalMapPointAsync(double regionX, double regionY)
        {
            var client = _session.Client;
            var location = client?.Avatar.Location;
            var region = client?.Regions.Current;
            if (client is null || location is null || region is null)
            {
                return;
            }

            var regionGridX = (region.Handle >> 32) / 256.0;
            var regionGridY = (region.Handle & 0xFFFF_FFFF) / 256.0;
            if (Math.Floor(regionX) != Math.Floor(regionGridX)
                || Math.Floor(regionY) != Math.Floor(regionGridY))
            {
                MovementStatus = "Choose a point inside your current region.";
                Announcer.Announce(MovementStatus, AnnouncementPriority.Polite);
                return;
            }

            var localX = (float)Math.Clamp((regionX - Math.Floor(regionX)) * 256.0, 1, 255);
            var localY = (float)Math.Clamp((regionY - Math.Floor(regionY)) * 256.0, 1, 255);
            var target = new Vector3(localX, localY, location.Position.Z);
            try
            {
                MovementStatus = $"Teleporting to {localX:0}, {localY:0}…";
                var result = await client.Movement.TeleportWithinRegionAsync(target, cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                MovementStatus = $"Teleported to {result.Position.X:0}, {result.Position.Y:0}, {result.Position.Z:0}.";
                Announcer.Announce(MovementStatus, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task LocalTeleportAsync()
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            if (!TryParseVector(LocalX, LocalY, LocalZ, out var position))
            {
                MovementStatus = "Enter numeric X, Y, and Z coordinates between 0 and 256.";
                Announcer.Announce(MovementStatus, AnnouncementPriority.Assertive);
                return;
            }

            try
            {
                var result = await client.Movement.TeleportWithinRegionAsync(position, cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                MovementStatus = $"Teleported to {result.Position.X:0}, {result.Position.Y:0}, {result.Position.Z:0}.";
                Announcer.Announce(MovementStatus, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private Task RegionTeleportAsync()
        {
            return TeleportToDestinationAsync(TeleportDestination);
        }

        private async Task TeleportToDestinationAsync(string destination)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            if (!TryParseDestination(destination, out var regionName, out var position))
            {
                MovementStatus = "Enter a destination as Region, or Region/X/Y/Z. Coordinates are 0 to 256.";
                Announcer.Announce(MovementStatus, AnnouncementPriority.Assertive);
                return;
            }

            try
            {
                MovementStatus = $"Resolving {regionName}…";
                var region = await client.Map.GetRegionAsync(regionName, _sessionLifetime.Token).ConfigureAwait(true);
                var handle = RegionsClient.HandleFromGlobal(region.X * 256.0, region.Y * 256.0);
                MovementStatus = $"Teleporting to {region.Name}…";
                var entered = await client.Teleport.ToRegionAsync(handle, position, Vector3.UnitX, _sessionLifetime.Token).ConfigureAwait(true);
                MovementStatus = $"Arrived in {entered.Name}.";
                Announcer.Announce($"Arrived in {entered.Name}.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task GoHomeAsync()
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                MovementStatus = "Teleporting home…";
                await client.Teleport.ToLandmarkAsync(Guid.Empty, _sessionLifetime.Token).ConfigureAwait(true);
                MovementStatus = "Arrived home.";
                Announcer.Announce("Arrived home.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private static bool TryParseVector(string x, string y, string z, out Vector3 position)
        {
            return SlLocationParser.TryParseVector(x, y, z, out position);
        }

        internal static bool TryParseDestination(string text, out string regionName, out Vector3 position)
        {
            var parsed = SlLocationParser.TryParse(text, out var destination);
            regionName = destination.RegionName;
            position = destination.Position;
            return parsed;
        }
    }
}
