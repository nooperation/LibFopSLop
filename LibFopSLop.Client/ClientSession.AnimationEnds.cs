using LibFopSLop.Client.Animations;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int KnownAnimationLengthCapacity = 1024;

        // Both are only used where the self animation state arrives, except for the lengths, which the waiting tasks fill
        private readonly Dictionary<Guid, (int Sequence, CancellationTokenSource Stop)> _ownAnimationEnds = [];
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, TimeSpan?> _animationLengths = new();

        /// <summary>
        /// The simulator does not know how long an animation plays, so the avatar's own viewer tells it when one that does not
        /// loop has run out (LLAgent::requestStopMotion, llagent.cpp:2675; llmotioncontroller.cpp:515-523), whoever started
        /// it. Otherwise it stays signalled for good, and a gesture that waits for it waits for its time limit.
        /// </summary>
        private void ObserveOwnAnimationEnds(IReadOnlyList<AvatarAnimationSignal> signals)
        {
            foreach (var (id, watch) in _ownAnimationEnds.ToArray())
            {
                if (signals.Any(signal => signal.Id == id && signal.Sequence == watch.Sequence) == false)
                {
                    _ownAnimationEnds.Remove(id);
                    watch.Stop.Cancel();
                    watch.Stop.Dispose();
                }
            }

            foreach (var signal in signals)
            {
                // The jump code ends its own animations, together with the controls that belong to them
                if (signal.Id == Guid.Empty || _ownAnimationEnds.ContainsKey(signal.Id) || MovementController.EndsAnimation(signal.Id))
                {
                    continue;
                }

                var stop = CancellationTokenSource.CreateLinkedTokenSource(_stopToken);
                _ownAnimationEnds[signal.Id] = (signal.Sequence, stop);
                _ = EndOwnAnimationAsync(signal.Id, stop.Token);
            }
        }

        private async Task EndOwnAnimationAsync(Guid animationId, CancellationToken token)
        {
            try
            {
                if (await AnimationLengthAsync(animationId, token).ConfigureAwait(false) is not { } length)
                {
                    return;
                }

                await Task.Delay(length, _services.Time, token).ConfigureAwait(false);
                await SendAnimationRequestAsync(animationId, false, token).ConfigureAwait(false);
                _events.TryWrite(new OwnAnimationEndedEvent(animationId, length));
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException or GridException or HttpRequestException or IOException)
            {
                // Without its asset nobody knows how long it plays; it then stays until something stops it
            }
        }

        private async Task<TimeSpan?> AnimationLengthAsync(Guid animationId, CancellationToken token)
        {
            if (AnimationLength.OfEmote(animationId) is { } emote)
            {
                return emote;
            }

            if (_animationLengths.TryGetValue(animationId, out var known))
            {
                return known;
            }

            var length = AnimationLength.Read(await GetViewerAssetAsync(ViewerAssetType.Animation, animationId, token).ConfigureAwait(false));
            if (_animationLengths.Count >= KnownAnimationLengthCapacity)
            {
                _animationLengths.Clear();
            }

            _animationLengths[animationId] = length;
            return length;
        }
    }
}
