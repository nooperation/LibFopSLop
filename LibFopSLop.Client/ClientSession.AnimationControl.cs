using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private readonly SemaphoreSlim _animationChanges = new(1, 1);

        public AvatarAnimationState? GetObservedAnimations()
        {
            return Volatile.Read(ref _selfAnimationState);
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
