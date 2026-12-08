using System.Globalization;
using System.Numerics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private const float ResidentArrivalDistance = 1.5f;
        private const float ResidentFollowResumeDistance = 2.5f;
        private const float ResidentRetargetDistance = 1.0f;
        private readonly SemaphoreSlim _movementGate = new(1, 1);
        private readonly SemaphoreSlim _heldMovementGate = new(1, 1);
        private ResidentPursuit? _residentPursuit;
        private bool _isFollowingResident;
        private string _followedResidentName = string.Empty;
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

        public bool IsFollowingResident
        {
            get => _isFollowingResident;
            private set
            {
                if (SetProperty(ref _isFollowingResident, value))
                {
                    OnPropertyChanged(nameof(FollowStatusText));
                    OnPropertyChanged(nameof(StopFollowingAccessibleName));
                }
            }
        }

        public string FollowStatusText => _followedResidentName.Length == 0
            ? "Following resident"
            : $"Following {_followedResidentName}";

        public string StopFollowingAccessibleName => _followedResidentName.Length == 0
            ? "Stop following"
            : $"Stop following {_followedResidentName}";

        public RelayCommand StopFollowingCommand { get; private set; } = null!;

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
            StopFollowingCommand = new RelayCommand(StopFollowing);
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
            StopResidentPursuitForManualMovement();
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
        /// and walks in a straight line. The target's live position is re-read while walking, so a target
        /// who moves is followed until the avatar is close; manual movement cancels the walk.
        /// </summary>
        public Task WalkToAgentAsync(Guid agentId, string name)
        {
            return StartResidentPursuitAsync(agentId, name, ResidentPursuitMode.WalkTo);
        }

        /// <summary>Follows a nearby resident until the user stops or performs a movement action.</summary>
        public Task FollowAgentAsync(Guid agentId, string name)
        {
            return StartResidentPursuitAsync(agentId, name, ResidentPursuitMode.Follow);
        }

        public void StopFollowing()
        {
            if (_residentPursuit is { Mode: ResidentPursuitMode.Follow } pursuit)
            {
                StopResidentPursuit(pursuit, $"Stopped following {pursuit.Name}.");
            }
        }

        private async Task StartResidentPursuitAsync(Guid agentId, string name, ResidentPursuitMode mode)
        {
            var client = _session.Client;
            if (IsConnected == false || client is null)
            {
                return;
            }

            if (TryGetResidentGlobalPosition(agentId, out _) == false)
            {
                Announcer.Announce($"The position of {name} is not known yet.", AnnouncementPriority.Polite);
                return;
            }

            if (IsFlying == true)
            {
                Announcer.Announce(
                    mode == ResidentPursuitMode.Follow ? $"Land before following {name}." : $"Land before walking to {name}.",
                    AnnouncementPriority.Polite);
                return;
            }

            if (_residentPursuit is { } previous)
            {
                StopResidentPursuit(previous, null);
            }

            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_sessionLifetime.Token);
            var pursuit = new ResidentPursuit(agentId, name, mode, cancellation);
            _residentPursuit = pursuit;
            SetFollowedResident(mode == ResidentPursuitMode.Follow ? name : string.Empty);
            IsFollowingResident = mode == ResidentPursuitMode.Follow;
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
                        pursuit.FinalMessage = mode == ResidentPursuitMode.Follow
                            ? $"Stand up before following {name}."
                            : $"Stand up before walking to {name}.";
                        return;
                    }
                }

                await client.Movement.SetInputAsync(MovementControls.None, cancellation.Token).ConfigureAwait(true);
                var startMessage = mode == ResidentPursuitMode.Follow ? $"Following {name}." : $"Walking to {name}.";
                MovementStatus = startMessage;
                StatusDetail = startMessage;
                Announcer.Announce(startMessage, AnnouncementPriority.Polite);
                await RunResidentPursuitAsync(client, pursuit).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
            catch (AvatarSeatingException exception) when (exception.Code == "SitApproachInterrupted")
            {
                pursuit.FinalMessage = mode == ResidentPursuitMode.Follow
                    ? $"Stopped following {name}."
                    : $"Stopped walking to {name}.";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                pursuit.FinalMessage = mode == ResidentPursuitMode.Follow
                    ? $"Stopped following {name}."
                    : $"Stopped walking to {name}.";
                AddSystemMessage(ErrorText.Describe(exception), ChatMessageKind.Error);
            }
            finally
            {
                var current = ReferenceEquals(_residentPursuit, pursuit);
                if (current == true)
                {
                    _residentPursuit = null;
                    IsFollowingResident = false;
                    SetFollowedResident(string.Empty);
                    if (pursuit.FinalMessage is { Length: > 0 } message)
                    {
                        MovementStatus = message;
                        StatusDetail = message;
                        Announcer.Announce(message, AnnouncementPriority.Polite);
                    }
                }

                cancellation.Dispose();
            }
        }

        private async Task RunResidentPursuitAsync(SecondLifeClient client, ResidentPursuit pursuit)
        {
            var token = pursuit.Cancellation.Token;
            var lastSeen = DateTimeOffset.UtcNow;
            var idle = false;
            while (token.IsCancellationRequested == false)
            {
                if (TryGetResidentGlobalPosition(pursuit.AgentId, out var target) == false)
                {
                    // A border crossing briefly removes the target from the old child snapshot and
                    // from the new root interest list. Give the new region time to publish them
                    // instead of stopping at the border.
                    if (DateTimeOffset.UtcNow - lastSeen > TimeSpan.FromSeconds(15))
                    {
                        pursuit.FinalMessage = $"Lost track of {pursuit.Name}.";
                        return;
                    }

                    await Task.Delay(250, token).ConfigureAwait(true);
                    continue;
                }

                lastSeen = DateTimeOffset.UtcNow;
                var distance = HorizontalDistanceToSelf(client, target);
                if (pursuit.Mode == ResidentPursuitMode.WalkTo)
                {
                    if (distance <= ResidentArrivalDistance)
                    {
                        pursuit.FinalMessage = $"Reached {pursuit.Name}.";
                        return;
                    }

                    idle = false;
                }
                else if (distance <= ResidentArrivalDistance)
                {
                    if (idle == false)
                    {
                        await client.Movement.SetInputAsync(MovementControls.None, token).ConfigureAwait(true);
                        idle = true;
                        var closeMessage = $"Following {pursuit.Name}.";
                        MovementStatus = closeMessage;
                        StatusDetail = closeMessage;
                    }

                    await Task.Delay(250, token).ConfigureAwait(true);
                    continue;
                }
                else if (idle == true && distance <= ResidentFollowResumeDistance)
                {
                    await Task.Delay(250, token).ConfigureAwait(true);
                    continue;
                }
                else
                {
                    idle = false;
                }

                var outcome = await RunResidentWalkLegAsync(client, pursuit, target, token).ConfigureAwait(true);
                if (outcome == ResidentWalkLegOutcome.Blocked)
                {
                    pursuit.FinalMessage = pursuit.Mode == ResidentPursuitMode.Follow
                        ? $"Could not follow {pursuit.Name}; the path is blocked."
                        : $"Could not reach {pursuit.Name}; the path is blocked.";
                    return;
                }
            }
        }

        private async Task<ResidentWalkLegOutcome> RunResidentWalkLegAsync(SecondLifeClient client, ResidentPursuit pursuit, Vector3 target, CancellationToken token)
        {
            using var legCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            var walk = client.Movement.WalkToAsync(target, legCancellation.Token);
            var started = DateTimeOffset.UtcNow;
            (double X, double Y)? lastSelf = null;
            var lastProgress = started;
            try
            {
                while (walk.IsCompleted == false)
                {
                    await Task.Delay(250, token).ConfigureAwait(true);
                    if (walk.IsCompleted == true)
                    {
                        break;
                    }

                    var tracked = TryGetResidentGlobalPosition(pursuit.AgentId, out var current);
                    if (tracked == true)
                    {
                        if (HorizontalDistance(current, target) > ResidentRetargetDistance)
                        {
                            await CancelWalkLegAsync(legCancellation, walk).ConfigureAwait(true);
                            return ResidentWalkLegOutcome.TargetMoved;
                        }

                        if (HorizontalDistanceToSelf(client, current) <= ResidentArrivalDistance)
                        {
                            await CancelWalkLegAsync(legCancellation, walk).ConfigureAwait(true);
                            return ResidentWalkLegOutcome.Arrived;
                        }
                    }

                    // Keep walking to the last known target while a crossing briefly hides it; the
                    // outer loop owns the lost-target grace period.
                    if (client.Avatar.Location is { } location)
                    {
                        var (selfX, selfY) = RegionDistance.GlobalFromRegion(location.RegionHandle, location.Position);
                        var now = DateTimeOffset.UtcNow;
                        if (lastSelf is null || Math.Abs(selfX - lastSelf.Value.X) + Math.Abs(selfY - lastSelf.Value.Y) > 0.25)
                        {
                            lastSelf = (selfX, selfY);
                            lastProgress = now;
                        }
                        else if (now - started > TimeSpan.FromSeconds(4) && now - lastProgress > TimeSpan.FromSeconds(3))
                        {
                            await CancelWalkLegAsync(legCancellation, walk).ConfigureAwait(true);
                            return ResidentWalkLegOutcome.Blocked;
                        }
                    }
                }

                await walk.ConfigureAwait(true);
                return ResidentWalkLegOutcome.Completed;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                return ResidentWalkLegOutcome.TargetMoved;
            }
        }

        private static async Task CancelWalkLegAsync(CancellationTokenSource legCancellation, Task walk)
        {
            await legCancellation.CancelAsync().ConfigureAwait(false);
            try
            {
                await walk.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        private void StopResidentPursuitForManualMovement()
        {
            RenderCamera.FollowAvatar();
            if (_residentPursuit is not { } pursuit)
            {
                return;
            }

            var message = pursuit.Mode == ResidentPursuitMode.Follow
                ? $"Stopped following {pursuit.Name}."
                : $"Stopped walking to {pursuit.Name}.";
            StopResidentPursuit(pursuit, message);
        }

        private static void StopResidentPursuit(ResidentPursuit pursuit, string? message)
        {
            pursuit.FinalMessage = message;
            pursuit.Cancellation.Cancel();
        }

        private void StopResidentPursuitSilently()
        {
            if (_residentPursuit is { } pursuit)
            {
                StopResidentPursuit(pursuit, null);
            }

            IsFollowingResident = false;
            SetFollowedResident(string.Empty);
        }

        private void SetFollowedResident(string name)
        {
            if (_followedResidentName == name)
            {
                return;
            }

            _followedResidentName = name;
            OnPropertyChanged(nameof(FollowStatusText));
            OnPropertyChanged(nameof(StopFollowingAccessibleName));
        }

        private bool TryGetResidentGlobalPosition(Guid agentId, out Vector3 globalPosition)
        {
            globalPosition = default;
            if (_avatarPositions.TryGetValue(agentId, out var entity) && entity.Position is { } local)
            {
                var handle = entity.RegionHandle == 0
                    ? _session.Client?.Regions.Current?.Handle ?? 0
                    : entity.RegionHandle;
                globalPosition = ToGlobal(handle, local);
                return true;
            }

            foreach (var (regionHandle, avatars) in _coarseRegions)
            {
                if (avatars.TryGetValue(agentId, out var coarse) == true)
                {
                    globalPosition = ToGlobal(regionHandle, new Vector3(coarse.X, coarse.Y, coarse.Z * 4f));
                    return true;
                }
            }

            if (_avatarMap.TryGetValue(agentId, out var avatar) == true
                && avatar.Position is { } radarPosition
                && avatar.RegionHandle != 0)
            {
                globalPosition = ToGlobal(avatar.RegionHandle, radarPosition);
                return true;
            }

            return false;
        }

        private static Vector3 ToGlobal(ulong regionHandle, Vector3 position)
        {
            var (x, y) = RegionDistance.GlobalFromRegion(regionHandle, position);
            return new Vector3((float)x, (float)y, position.Z);
        }

        private double HorizontalDistanceToSelf(SecondLifeClient client, Vector3 target)
        {
            if (client.Avatar.Location is not { } location)
            {
                return double.MaxValue;
            }

            var (selfX, selfY) = RegionDistance.GlobalFromRegion(location.RegionHandle, location.Position);
            return HorizontalDistance(selfX, selfY, target);
        }

        private static double HorizontalDistance(Vector3 left, Vector3 right)
        {
            return HorizontalDistance(left.X, left.Y, right);
        }

        private static double HorizontalDistance(double x, double y, Vector3 target)
        {
            var deltaX = x - target.X;
            var deltaY = y - target.Y;
            return Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
        }

        private enum ResidentPursuitMode
        {
            WalkTo,
            Follow,
        }

        private enum ResidentWalkLegOutcome
        {
            Completed,
            TargetMoved,
            Arrived,
            Blocked,
        }

        private sealed class ResidentPursuit(Guid agentId, string name, ResidentPursuitMode mode, CancellationTokenSource cancellation)
        {
            public Guid AgentId { get; } = agentId;
            public string Name { get; } = name;
            public ResidentPursuitMode Mode { get; } = mode;
            public CancellationTokenSource Cancellation { get; } = cancellation;
            public string? FinalMessage { get; set; }
        }

        private async Task PulseMovementAsync(MovementControls controls, string direction)
        {
            StopResidentPursuitForManualMovement();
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
            StopResidentPursuitForManualMovement();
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
            StopResidentPursuitForManualMovement();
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
            StopResidentPursuitForManualMovement();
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
            StopResidentPursuitForManualMovement();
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
            StopResidentPursuitForManualMovement();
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
            StopResidentPursuitForManualMovement();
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
            StopResidentPursuitForManualMovement();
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
            StopResidentPursuitForManualMovement();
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
            StopResidentPursuitForManualMovement();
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
            StopResidentPursuitForManualMovement();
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
            StopResidentPursuitForManualMovement();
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
