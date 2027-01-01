using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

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

        /// <summary>Whether the current run is the double-tap (temporary) run rather than the always-run toggle.</summary>
        private bool _runIsTemporary;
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

        /// <summary>
        /// Writes the avatar's current region position and heading as home (World &gt; Set home to
        /// here; menu_viewer.xml's Set home to here). The capability echoes the accepted position.
        /// </summary>
        public AsyncRelayCommand SetHomeCommand { get; private set; } = null!;

        /// <summary>Official Tools.ReleaseKeys (menu_viewer.xml:2481-2490): asks every script to release this avatar's controls.</summary>
        public AsyncRelayCommand ReleaseKeysCommand { get; private set; } = null!;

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

        public string MovementModeText => $"{(IsFlying ? "Flying" : "Walking")}, {(IsRunning ? "running" : "not running")}{(IsSeated ? ", seated" : string.Empty)}{(IsCrouching ? ", crouched" : string.Empty)}.";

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
                    FlyCommand?.RaiseCanExecuteChanged();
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
                    RunCommand?.RaiseCanExecuteChanged();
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
                    UpdateRlvLoginLastLocation();
                    // @unsit only greys Stand and Home while seated
                    StandCommand?.RaiseCanExecuteChanged();
                    SitStandCommand?.RaiseCanExecuteChanged();
                    HomeCommand?.RaiseCanExecuteChanged();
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
            // Under @fly the toggle can still land; under @alwaysrun it can still stop running (llmoveview.cpp MM_RUN)
            FlyCommand = new AsyncRelayCommand(ToggleFlyAsync, () => IsConnected && (IsFlying == true || RlvAllowsFlying), ReportError);
            RunCommand = new AsyncRelayCommand(ToggleRunAsync, () => IsConnected && (IsRunning == true || RlvAllowsAlwaysRun), ReportError);
            StandCommand = new AsyncRelayCommand(StandAsync, () => IsConnected && RlvAllowsStanding, ReportError);
            SitGroundCommand = new AsyncRelayCommand(SitGroundAsync, () => IsConnected && RlvAllowsSitting, ReportError);
            SitStandCommand = new AsyncRelayCommand(ToggleSitStandAsync, () => IsConnected && (IsSeated == false || RlvAllowsStanding), ReportError);
            LocalTeleportCommand = new AsyncRelayCommand(LocalTeleportAsync, () => IsConnected, ReportError);
            RegionTeleportCommand = new AsyncRelayCommand(RegionTeleportAsync, () => IsConnected && RlvAllowsTeleportToLocation, ReportError);
            HomeCommand = new AsyncRelayCommand(GoHomeAsync, () => IsConnected && RlvAllowsTeleportHome, ReportError);
            SetHomeCommand = new AsyncRelayCommand(SetHomeToHereAsync, () => IsConnected, ReportError);
            ReleaseKeysCommand = new AsyncRelayCommand(ReleaseKeysAsync, () => IsConnected && AnyScriptControlGrabbed, ReportError);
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
            ReleaseKeysCommand.RaiseCanExecuteChanged();
            LocalTeleportCommand.RaiseCanExecuteChanged();
            RegionTeleportCommand.RaiseCanExecuteChanged();
            HomeCommand.RaiseCanExecuteChanged();
            SetHomeCommand.RaiseCanExecuteChanged();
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

        /// <summary>
        /// Starts a held jump (LLViewerInput::agent_jump's per-frame moveUp(1)). The Up control stays
        /// held until <see cref="EndJumpHold"/>, and moveUp clears the crouch (llagent.cpp:798).
        /// </summary>
        public void BeginJumpHold()
        {
            BeginMovementHold(MovementControls.Up);
            IsCrouching = false;
        }

        public void EndJumpHold()
        {
            EndMovementHold(MovementControls.Up);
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

        /// <summary>
        /// Re-sends held controls once the movement controller is ready. A key pressed during the last
        /// moments of login used to be dropped while its auto-repeat stayed suppressed, so movement
        /// appeared dead until another key (a jump) forced a new request.
        /// </summary>
        private void ReapplyHeldMovementControls()
        {
            if (_heldMovementControls == MovementControls.None)
            {
                return;
            }

            _ = SetMovementHoldAsync(_heldMovementControls, pressed: true);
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

            name = RlvContactName(agentId, name);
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
                    var standDeadline = TrueTime.UtcNow + TimeSpan.FromSeconds(5);
                    while (IsSeated == true && TrueTime.UtcNow < standDeadline)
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
            var lastSeen = TrueTime.UtcNow;
            var idle = false;
            while (token.IsCancellationRequested == false)
            {
                if (TryGetResidentGlobalPosition(pursuit.AgentId, out var target) == false)
                {
                    // A border crossing briefly removes the target from the old child snapshot and
                    // from the new root interest list. Give the new region time to publish them
                    // instead of stopping at the border.
                    if (TrueTime.UtcNow - lastSeen > TimeSpan.FromSeconds(15))
                    {
                        pursuit.FinalMessage = $"Lost track of {pursuit.Name}.";
                        return;
                    }

                    await Task.Delay(250, token).ConfigureAwait(true);
                    continue;
                }

                lastSeen = TrueTime.UtcNow;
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
            var started = TrueTime.UtcNow;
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
                        var now = TrueTime.UtcNow;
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

        internal void StopResidentPursuitForManualMovement()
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
                // LLAgent::moveUp(positive) clears the crouch (llagent.cpp:798).
                IsCrouching = false;
                MovementStatus = "Jumped.";
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>FlyingAtExit (llappviewer.cpp:6277). A sign-out without this, as in a crash, forgets it.</summary>
        private void NoteFlyingAtSignOut()
        {
            if (IsFlying == true)
            {
                _settings.SignedOutFlying.Add(_selfId);
            }
            else
            {
                _settings.SignedOutFlying.Remove(_selfId);
            }
        }

        /// <summary>
        /// Who was in the air when signing out stays there. At once, as in LLAgent::init (llagent.cpp:494): waiting for the parcel means falling,
        /// and who flies already may go on where taking off is not allowed. Only at the last location; at home it is of no use.
        /// </summary>
        private void FlyAgain(string startLocation)
        {
            if (_settings.SignedOutFlying.Remove(_selfId) == false
                || string.Equals(startLocation, "last", StringComparison.OrdinalIgnoreCase) == false
                || RlvAllowsFlying == false)
            {
                return;
            }

            DiagnosticsHub.Record("input", "Flying again after signing in.", new { region = _session.Client?.Regions.Current?.Name });
            _ = SetFlyingAsync(true, wasFlying: true);
        }

        private Task ToggleFlyAsync()
        {
            return SetFlyingAsync(!IsFlying);
        }

        /// <summary>Starts or stops flying, as the fly button does; <c>@fly=force</c> comes here as well.</summary>
        private async Task SetFlyingAsync(bool fly, bool wasFlying = false)
        {
            StopResidentPursuitForManualMovement();
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                // LLAgent::setFlying: starting to fly needs canFly (region block-fly, parcel allow-fly, owner bypass);
                // already flying is always allowed to continue or stop. Upstream refuses silently.
                if (fly == true && wasFlying == false && client.Parcels.CanFly == false)
                {
                    MovementStatus = "Flying is not allowed here.";
                    var flyParcel = client.Parcels.Current;
                    DiagnosticsHub.Record("input", "Fly refused by canFly.", new
                    {
                        regionFlags = client.Regions.Current?.Flags,
                        parcel = flyParcel?.Name,
                        parcelFlags = flyParcel?.ParcelFlags,
                        allowsFly = flyParcel?.AllowsFly,
                        owner = flyParcel?.OwnerId,
                    });
                    return;
                }

                await client.Movement.SetFlyingAsync(fly, _sessionLifetime.Token).ConfigureAwait(true);
                IsFlying = fly;
                if (fly)
                {
                    // LLAgent::setFlying(true) clears the crouch (llagent.cpp:931).
                    IsCrouching = false;
                }

                MovementStatus = fly ? "Flying." : "Flying stopped.";
                Announcer.Announce(MovementStatus, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private bool _isCrouching;

        /// <summary>
        /// True while the viewer's Shift+C crouch is latched (LLAgent::isCrouching). While crouched the
        /// client holds the up-negative control so the avatar ducks under obstacles.
        /// </summary>
        public bool IsCrouching
        {
            get => _isCrouching;
            private set
            {
                if (SetProperty(ref _isCrouching, value))
                {
                    OnPropertyChanged(nameof(MovementModeText));
                }
            }
        }

        /// <summary>
        /// Toggles the crouch (the official toggle_down action on Shift+C): the client latches the
        /// up-negative control until a jump or flight clears it.
        /// </summary>
        public async Task ToggleCrouchAsync()
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var crouch = !IsCrouching;
                await client.Movement.SetCrouchAsync(crouch, _sessionLifetime.Token).ConfigureAwait(true);
                IsCrouching = crouch;
                MovementStatus = crouch ? "Crouched." : "Stood up.";
                Announcer.Announce(MovementStatus, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private bool _isMouselook;
        private float _mouselookYaw;
        private float _mouselookPitch;

        /// <summary>Diagnostics: the mouselook pitch in radians (positive looks up).</summary>
        internal float MouselookPitch => _mouselookPitch;
        private long _mouselookLookTimestamp;

        // Left-drag body steering (LLToolPie::steerCameraWithMouse): the local heading turns immediately
        // and the yaw deltas reach the simulator through the same 50 ms push pattern as mouselook.
        private bool _cameraSteeringActive;
        private float _steerYaw;
        private float _steerPendingYawDelta;
        private long _steerPushTimestamp;

        // NOMINAL_MOUSE_SENSITIVITY from llviewerinput.cpp, radians per pointer pixel.
        private const float MouselookRadiansPerPixel = 0.0025f;
        private const float MaximumMouselookPitch = 1.5533431f;

        /// <summary>True while the world view is in first-person mouselook (official CAMERA_MODE_MOUSELOOK).</summary>
        public bool IsMouselook
        {
            get => _isMouselook;
            private set => SetProperty(ref _isMouselook, value);
        }

        /// <summary>
        /// Enters or leaves mouselook: the camera moves to the avatar's head and looks along the heading, and
        /// pointer motion turns the avatar (M or Escape toggles, as in the official View.Mouselook action).
        /// </summary>
        public void SetMouselook(bool enabled)
        {
            if (_isMouselook == enabled)
            {
                return;
            }

            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            // RlvActions::canChangeToMouselook: @setcam_mouselook or a camera minimum distance above zero.
            if (enabled && RlvPermits(RlvViewerFeature.Mouselook) == false)
            {
                return;
            }

            IsMouselook = enabled;
            RenderCamera.Mouselook = enabled;
            _ = PushMouselookModeAsync(client, enabled);
            if (enabled)
            {
                RenderCamera.FollowAvatar();
                var heading = client.Avatar.Heading;
                var length = MathF.Max(heading.Length(), 0.0001f);
                _mouselookYaw = MathF.Atan2(heading.Y, heading.X);
                _mouselookPitch = Math.Clamp(MathF.Asin(Math.Clamp(heading.Z / length, -1f, 1f)), -MaximumMouselookPitch, MaximumMouselookPitch);
                _mouselookLookTimestamp = 0;
                UpdateMouselookLookAt(client);
                MovementStatus = "Mouselook. Press Escape or M to return to third person.";
                Announcer.Announce(MovementStatus, AnnouncementPriority.Polite);
            }
            else
            {
                ClearLookAt(client);
                MovementStatus = "Third-person camera.";
                Announcer.Announce(MovementStatus, AnnouncementPriority.Polite);
            }
        }

        /// <summary>The look heading the mouselook camera uses this frame, including pitch.</summary>
        public Vector3 MouselookHeading =>
            new(
                MathF.Cos(_mouselookPitch) * MathF.Cos(_mouselookYaw),
                MathF.Cos(_mouselookPitch) * MathF.Sin(_mouselookYaw),
                MathF.Sin(_mouselookPitch));

        /// <summary>
        /// Turns the view by one pointer-motion sample. The camera follows the local angles immediately; the
        /// avatar facing is pushed to the simulator at most every 50 ms to avoid one AgentUpdate per move.
        /// </summary>
        public void LookMouselook(float deltaX, float deltaY)
        {
            if (_isMouselook == false)
            {
                return;
            }

            var radiansPerPixel = MouselookRadiansPerPixel * (float)_settings.MouselookSensitivity;
            _mouselookYaw = MathF.IEEERemainder(_mouselookYaw - deltaX * radiansPerPixel, MathF.Tau);
            // Official direction (with InvertMouse off, llviewerinput.cpp/LLAgent::pitch): pointer up looks up. The user asked
            // for this again on 2026-12-18; third-person orbit and flycam keep their earlier user-requested inversion.
            var pitch = _settings.MouselookInvert ? -deltaY * radiansPerPixel : deltaY * radiansPerPixel;
            _mouselookPitch = Math.Clamp(_mouselookPitch - pitch, -MaximumMouselookPitch, MaximumMouselookPitch);
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            if (_mouselookLookTimestamp != 0
                && Stopwatch.GetElapsedTime(_mouselookLookTimestamp, now).TotalMilliseconds < 50)
            {
                return;
            }

            _mouselookLookTimestamp = now;
            UpdateMouselookLookAt(client);
            _ = PushMouselookLookAsync(client);
        }

        /// <summary>
        /// Broadcasts the mouselook gaze as LL_HUD_EFFECT_LOOKAT (LLAgentCamera::setLookAt with
        /// LOOKAT_TARGET_MOUSELOOK) and applies it locally so the third-person self avatar looks where
        /// the first-person view does. The client keeps the effect id stable and gates updates to the
        /// official 4 Hz / 5 cm rule. Disabled hints clear the effect.
        /// </summary>
        private void UpdateMouselookLookAt(SecondLifeClient client)
        {
            if (_isMouselook == false || _settings.WorldLookAtHints == false)
            {
                ClearLookAt(client);
                return;
            }

            // Official sends the self avatar plus the camera at-axis as an absolute offset from the head
            // (llagentcamera.cpp:1210-1230, llhudeffectlookat.cpp:651-655); LimitLookAtTarget skips the self avatar.
            var selfId = _selfId;
            if (selfId != Guid.Empty)
            {
                SetAgentLookAt(client, selfId, ViewerEffectLookAtTarget.Mouselook, selfId, MouselookHeading);
            }
        }

        /// <summary>Removes the self look-at pose and clears the broadcast effect.</summary>
        private void ClearLookAt(SecondLifeClient client)
        {
            ClearLocalAgentLookAt();
            _ = SendLookAtClearAsync(client);
        }

        private async Task SendLookAtAsync(
            SecondLifeClient client,
            ViewerEffectLookAtTarget target,
            Guid targetObjectId,
            Vector3 position)
        {
            try
            {
                await client.Effects.LookAtAsync(target, targetObjectId, position, _sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException)
            {
            }
        }

        private async Task SendLookAtClearAsync(SecondLifeClient client)
        {
            try
            {
                await client.Effects.ClearLookAtAsync(_sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException)
            {
            }
        }

        /// <summary>
        /// <c>@setrot</c>: faces the avatar along an RLV heading (radians clockwise from north). The reference resets the
        /// agent's axes and lets the camera follow; in mouselook the view's own yaw moves with it, or the next look update
        /// would turn the avatar back.
        /// </summary>
        internal async Task<bool> ApplyRlvRotationAsync(float angleRadians)
        {
            if (_session.Client is not { } client || float.IsFinite(angleRadians) == false)
            {
                return false;
            }

            var direction = new Vector3(MathF.Sin(angleRadians), MathF.Cos(angleRadians), 0f);
            if (_isMouselook == true)
            {
                _mouselookYaw = MathF.Atan2(direction.Y, direction.X);
                await PushMouselookLookAsync(client).ConfigureAwait(true);
            }
            else
            {
                await client.Movement.TurnTowardAsync(direction, _sessionLifetime.Token).ConfigureAwait(true);
            }

            DiagnosticsHub.Record("rlv-setrot", "Avatar turned by @setrot.", new { angleRadians, mouselook = _isMouselook, yaw = MathF.Atan2(direction.Y, direction.X) });
            return true;
        }

        private async Task PushMouselookLookAsync(SecondLifeClient client)
        {
            try
            {
                await client.Movement.SetLookAsync(_mouselookYaw, _mouselookPitch, _sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException)
            {
            }
        }

        /// <summary>True while a left-drag steering gesture is turning the body.</summary>
        public bool IsCameraSteering => _cameraSteeringActive;

        /// <summary>
        /// Applies one LLToolPie steering sample. The local steering heading turns immediately (the camera
        /// and the self mesh follow it); the accumulated yaw delta is pushed to the simulator through
        /// <see cref="MovementClient.YawAsync"/> at most every 50 ms, like the mouselook look push. The
        /// first sample starts from the current body heading. A script holding either yaw control blocks
        /// the turn entirely, matching LLAgent::yaw (llagent.cpp:1524-1530,3502-3506).
        /// </summary>
        /// <summary>
        /// Grab edge auto-rotation: LLAgent::yaw through the movement controller (script yaw
        /// controls still block it). Quiet when the session is closing.
        /// </summary>
        public void YawBy(float deltaYaw)
        {
            if (float.IsFinite(deltaYaw) == false || _session.Client is not { } client)
            {
                return;
            }

            _ = YawByCoreAsync(client, deltaYaw);
        }

        private async Task YawByCoreAsync(SecondLifeClient client, float deltaYaw)
        {
            try
            {
                await client.Movement.YawAsync(deltaYaw, _sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("grab", "Grab edge turn ignored.", new { error = exception.Message });
            }
        }

        public void SteerCameraBy(float deltaYaw)
        {
            if (float.IsFinite(deltaYaw) == false)
            {
                return;
            }

            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            if (_cameraSteeringActive == false)
            {
                var heading = client.Avatar.Heading;
                if (heading.LengthSquared() < 0.0001f)
                {
                    return;
                }

                _steerYaw = MathF.Atan2(heading.Y, heading.X);
                _steerPendingYawDelta = 0;
                _steerPushTimestamp = 0;
                _cameraSteeringActive = true;
            }

            if (client.Scripts.IsControlGrabbed(8) || client.Scripts.IsControlGrabbed(9))
            {
                return;
            }

            _steerYaw = MathF.IEEERemainder(_steerYaw + deltaYaw, MathF.Tau);
            _steerPendingYawDelta += deltaYaw;
            var now = Stopwatch.GetTimestamp();
            if (_steerPushTimestamp != 0
                && Stopwatch.GetElapsedTime(_steerPushTimestamp, now).TotalMilliseconds < 50)
            {
                return;
            }

            _steerPushTimestamp = now;
            PushSteerYawAsync(client);
        }

        /// <summary>Ends a steering gesture after flushing the last sub-50-ms delta.</summary>
        public void EndCameraSteering()
        {
            if (_cameraSteeringActive == false)
            {
                return;
            }

            _cameraSteeringActive = false;
            if (_session.Client is { } client)
            {
                PushSteerYawAsync(client);
            }

            _steerPendingYawDelta = 0;
        }

        private void PushSteerYawAsync(SecondLifeClient client)
        {
            var delta = _steerPendingYawDelta;
            if (delta == 0f)
            {
                return;
            }

            _steerPendingYawDelta = 0;
            _ = PushSteerYawCoreAsync(client, delta);
        }

        private async Task PushSteerYawCoreAsync(SecondLifeClient client, float deltaYaw)
        {
            try
            {
                await client.Movement.YawAsync(deltaYaw, _sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException)
            {
            }
        }

        /// <summary>The heading the camera and self mesh use while a steering drag is active.</summary>
        private Vector3 CameraSteeringHeading => new(MathF.Cos(_steerYaw), MathF.Sin(_steerYaw), 0f);

        private async Task PushMouselookModeAsync(SecondLifeClient client, bool enabled)
        {
            try
            {
                await client.Movement.SetMouselookAsync(enabled, _sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException)
            {
            }
        }

        /// <summary>
        /// True when a script took the left mouse button for this camera mode (LLAgent::leftButtonGrabbed,
        /// llagent.cpp:3493-3501). While grabbed, a left click becomes the script click control instead of
        /// reaching the world selection, the way script_trigger_lbutton swallows it (llviewerinput.cpp:931-967).
        /// </summary>
        public bool IsLeftButtonGrabbed(bool mouselook)
        {
            try
            {
                return _session.Client is { } client && client.Scripts.LeftButtonGrabbed(mouselook);
            }
            catch (InvalidOperationException)
            {
                // The session is between connects; no script can own the button.
                return false;
            }
        }

        /// <summary>
        /// LLAgent::anyControlGrabbed (Tools.EnableReleaseKeys, llviewermenu.cpp:6186-6192): any control taken,
        /// passed on or not.
        /// </summary>
        public bool AnyScriptControlGrabbed
        {
            get
            {
                try
                {
                    return _session.Client is { } client && client.Scripts.AnyControlGrabbed;
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }
        }

        /// <summary>LLAgent::forceReleaseControls (llagent.cpp:3960-3967): ForceScriptControlRelease to the agent's region.</summary>
        public async Task ReleaseKeysAsync()
        {
            if (_session.Client is not { } client)
            {
                return;
            }

            await client.Scripts.RequestControlReleaseAsync(_sessionLifetime.Token).ConfigureAwait(true);
            DiagnosticsHub.Record("script-controls", "Release keys sent.", new { grabbed = AnyScriptControlGrabbed });
            StatusDetail = "Asked scripts to release your controls.";
        }

        /// <summary>
        /// True when a script took this control without passing it on, matching LLAgent::isControlGrabbed.
        /// The sitting camera uses it to keep vehicle/script-driven movement on the avatar
        /// (llviewerinput.cpp camera_*_sitting checks rotateGrabbed/forwardGrabbed first).
        /// </summary>
        public bool IsScriptControlGrabbed(int controlIndex)
        {
            try
            {
                return _session.Client is { } client && client.Scripts.IsControlGrabbed(controlIndex);
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        /// <summary>
        /// Sends one script-grabbed left click edge: AGENT_CONTROL_ML_LBUTTON_DOWN/UP in mouselook or
        /// AGENT_CONTROL_LBUTTON_DOWN/UP otherwise. The viewer sets the ephemeral bit on the key event and
        /// clears it after that frame's AgentUpdate (llviewerinput.cpp:931-967, lltoolcomp.cpp:748-756).
        /// </summary>
        public async Task SendScriptMouseButtonAsync(bool down)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Movement.SetMouseButtonAsync(down, _sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException)
            {
            }
        }

        private const string AwayStatus = "Away from keyboard.";
        private bool _isAway;

        /// <summary>True while the viewer reports the idle AFK state (AGENT_CONTROL_AWAY).</summary>
        public bool IsAway
        {
            get => _isAway;
            private set => SetProperty(ref _isAway, value);
        }

        /// <summary>
        /// Sets the idle AFK state through AGENT_CONTROL_AWAY, matching LLAgent::setAFK/clearAFK (the
        /// view also sends the stop control when going away).
        /// </summary>
        public async Task SetAwayAsync(bool away)
        {
            var client = _session.Client;
            if (client is null || _isAway == away)
            {
                return;
            }

            try
            {
                await client.Movement.SetAwayAsync(away, _sessionLifetime.Token).ConfigureAwait(true);
                IsAway = away;
                SummarizeAway(away);
                if (away)
                {
                    MovementStatus = AwayStatus;
                    Announcer.Announce(AwayStatus, AnnouncementPriority.Polite);
                }
                else if (MovementStatus == AwayStatus)
                {
                    MovementStatus = "Movement controls are ready.";
                }

                await SitWhileAwayAsync(away).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException)
            {
            }
        }

        private Task ToggleRunAsync()
        {
            return SetRunningAsync(!IsRunning);
        }

        /// <summary>
        /// Sets the server walk/run state (SetAlwaysRun) and mirrors it in the UI. The world view also uses
        /// this for the official tap-tap-and-hold run (AllowTapTapHoldRun), which engages a temporary run
        /// while a direction key is held and clears it on release.
        /// </summary>
        public async Task SetRunningAsync(bool run, bool temporary = false)
        {
            StopResidentPursuitForManualMovement();
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Movement.SetRunningAsync(run, temporary, _sessionLifetime.Token).ConfigureAwait(true);
                _runIsTemporary = run == true && temporary == true;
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

            name = RlvContactName(agentId, name);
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

        /// <summary>
        /// Double-click walk_to (LLToolPie::walkToClickedLocation, lltoolpie.cpp:567-649): start the
        /// client autopilot toward a clicked world point, the same Movement.WalkToAsync the resident
        /// pursuit uses. The official refuses while flying or sitting.
        /// </summary>
        public async Task WalkToWorldPointAsync(Vector3 regionPosition)
        {
            StopResidentPursuitForManualMovement();
            var client = _session.Client;
            var region = client?.Regions.Current;
            if (client is null || region is null)
            {
                return;
            }

            if (IsFlying == true)
            {
                MovementStatus = "Land before walking to the clicked point.";
                Announcer.Announce(MovementStatus, AnnouncementPriority.Polite);
                return;
            }

            if (IsSeated == true)
            {
                MovementStatus = "Stand up before walking to the clicked point.";
                Announcer.Announce(MovementStatus, AnnouncementPriority.Polite);
                return;
            }

            var target = ToGlobal(region.Handle, regionPosition);
            MovementStatus = $"Walking to {regionPosition.X:0}, {regionPosition.Y:0}…";
            Announcer.Announce(MovementStatus, AnnouncementPriority.Polite);
            try
            {
                await client.Movement.WalkToAsync(target, _sessionLifetime.Token).ConfigureAwait(true);
                MovementStatus = "Arrived at the clicked point.";
                Announcer.Announce(MovementStatus, AnnouncementPriority.Polite);
            }
            catch (OperationCanceledException) when (_sessionLifetime.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>
        /// Double-click teleport_to (LLToolPie::teleportToClickedLocation, lltoolpie.cpp:651-689): a
        /// same-region TeleportLocationRequest to the clicked point, completed by TeleportLocal.
        /// </summary>
        public async Task TeleportToWorldPointAsync(Vector3 regionPosition)
        {
            StopResidentPursuitForManualMovement();
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            var target = new Vector3(
                Math.Clamp(regionPosition.X, 1, 255),
                Math.Clamp(regionPosition.Y, 1, 255),
                MathF.Max(regionPosition.Z, 0));
            try
            {
                MovementStatus = $"Teleporting to {target.X:0}, {target.Y:0}…";
                var result = await client.Movement
                    .TeleportWithinRegionAsync(target, cancellationToken: _sessionLifetime.Token)
                    .ConfigureAwait(true);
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

        private async Task SetHomeToHereAsync()
        {
            var client = _session.Client;
            if (client?.Avatar.Location is not { } location)
            {
                return;
            }

            try
            {
                MovementStatus = "Setting home…";
                var accepted = await client.Agent
                    .SetHomeLocationAsync(location.Position, client.Avatar.Heading, _sessionLifetime.Token)
                    .ConfigureAwait(true);
                MovementStatus = accepted ? "Home set." : "Home was not updated.";
                Announcer.Announce(MovementStatus, AnnouncementPriority.Polite);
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
