using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        internal static readonly Guid StandAnimation = new("2408fe9e-df1d-1d7d-f4ff-1384fa7b350f");
        private static readonly Guid s_doNotDisturbAnimation = AnimationsClient.DoNotDisturbAnimationId;
        private static readonly Guid s_awayAnimation = AnimationsClient.AwayAnimationId;
        private static readonly Guid s_sitGroundConstrainedAnimation = new("1a2bd58e-87ff-0df8-0b4c-53e047b0bb6e");

        /// <summary>
        /// LLAgent::AGENT_STATE_TYPING, the AgentUpdate State byte bit set by startTyping (llagent.cpp:107).
        /// The simulator reads this bit; 0x02 is not a viewer state and does not mark the agent as typing.
        /// </summary>
        internal const byte AgentStateTyping = 0x04;

        /// <summary>LLAgent::AGENT_STATE_EDITING, set while a selection exists (llagent.cpp:108).</summary>
        internal const byte AgentStateEditing = 0x10;

        private readonly SemaphoreSlim _animationChanges = new(1, 1);

        public AvatarAnimationState? GetObservedAnimations()
        {
            return Volatile.Read(ref _selfAnimationState);
        }

        /// <summary>Object-sit parenting or the ground-sit constrained animation, the viewer's two sitting signals.</summary>
        internal bool IsAvatarSitting()
        {
            return Volatile.Read(ref _avatarParentId) != 0
                || GetObservedAnimations()?.Animations.Any(animation => animation.Id == s_sitGroundConstrainedAnimation) == true;
        }

        /// <summary>
        /// Mirrors the viewer's "Stop Animating Me": stop every signaled animation except the ground-sit
        /// and do-not-disturb poses, clear simulator animation overrides, optionally revoke animation
        /// permissions for the whole region, then re-assert the default stand pose.
        /// </summary>
        internal async Task StopAllAnimationsAsync(bool revokePermissions, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _animationChanges.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                var login = _login!;
                var stops = GetObservedAnimations()?.Animations
                    .Where(animation => animation.Id != Guid.Empty
                        && animation.Id != s_doNotDisturbAnimation
                        && animation.Id != s_sitGroundConstrainedAnimation)
                    .Select(animation => (animation.Id, Playing: false))
                    .ToArray() ?? [];
                if (stops.Length > 0)
                {
                    await QueueObjectPacketAsync(MessageId.AgentAnimation, SimMessages.SetAnimations(login.Agent, login.Session, stops), stop.Token)
                        .ConfigureAwait(false);
                }

                await QueueObjectPacketAsync(MessageId.AgentAnimation, SimMessages.SetAnimations(login.Agent, login.Session, [(Guid.Empty, false)]), stop.Token).ConfigureAwait(false);
                if (revokePermissions == true && _regionId != Guid.Empty)
                {
                    var permissions = (uint)(ScriptPermissions.TriggerAnimation | ScriptPermissions.OverrideAnimations);
                    await QueueObjectPacketAsync(
                        MessageId.RevokePermissions,
                        SimMessages.RevokeScriptPermissions(login.Agent, login.Session, _regionId, permissions),
                        stop.Token).ConfigureAwait(false);

                    // The viewer stands the agent up after revoking the auto-granted sit permission
                    // (LLAgent::stopCurrentAnimations, llagent.cpp:4630-4645).
                    if (IsAvatarSitting() == true)
                    {
                        await _motion.QueueMotionAsync(MotionCommand.Stand, MovementControls.None, null, false, stop.Token).ConfigureAwait(false);
                    }
                }

                await QueueObjectPacketAsync(MessageId.AgentAnimation, SimMessages.SetAnimations(login.Agent, login.Session, [(StandAnimation, true)]), stop.Token).ConfigureAwait(false);
            }
            finally
            {
                _animationChanges.Release();
            }
        }

        /// <summary>
        /// Queues one AgentAnimation start/stop request without waiting for the simulator's echoed state.
        /// Gesture playback sends its animation steps this way, as LLGestureMgr::runStep does.
        /// </summary>
        internal Task SendAnimationRequestAsync(Guid animationId, bool playing, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(animationId, Guid.Empty);
            return SendAnimationRequestsAsync([(animationId, playing)], token);
        }

        internal Task SendAnimationRequestsAsync(IReadOnlyList<(Guid Animation, bool Playing)> requests, CancellationToken token)
        {
            if (_ready == false || _closing == true || _login is not { } login)
            {
                throw new InvalidOperationException("Sending an animation requires a ready session.");
            }

            return QueueObjectPacketAsync(MessageId.AgentAnimation, SimMessages.SetAnimations(login.Agent, login.Session, requests), token);
        }

        public async Task<AvatarAnimationState> SetAnimationPlayingAsync(Guid animationId, bool playing, Func<EventSubscription<AvatarAnimationStateEvent>> subscribe, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _animationChanges.WaitAsync(regionStop.Token).ConfigureAwait(false);
            try
            {
                using var updates = subscribe();
                if (GetObservedAnimations() is { } current && current.Animations.Any(animation => animation.Id == animationId) == playing)
                {
                    return current;
                }

                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
                try
                {
                    await QueueObjectPacketAsync(MessageId.AgentAnimation, SimMessages.SetAnimation(_login!.Agent, _login.Session, animationId, playing), stop.Token).ConfigureAwait(false);
                    await foreach (var update in updates.ReadAllAsync(stop.Token).ConfigureAwait(false))
                    {
                        var state = update.State;
                        if (state.AvatarId == _login.Agent && state.Animations.Any(animation => animation.Id == animationId) == playing)
                        {
                            return state;
                        }
                    }

                    throw new AnimationException("AnimationStateStreamClosed");
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
                {
                    throw new AnimationException("AnimationStateConfirmationTimeout");
                }
            }
            catch (AnimationException error)
            {
                _events.TryWrite(new AnimationUpdateUnconfirmedEvent(animationId, playing, error.Code));
                throw;
            }
            catch (OperationCanceledException) when (regionStop.IsCancellationRequested == true)
            {
                _events.TryWrite(new AnimationUpdateUnconfirmedEvent(animationId, playing, "Canceled"));
                throw;
            }
            finally
            {
                _animationChanges.Release();
            }
        }
    }
}
