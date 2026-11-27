using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class AnimationChecks
    {
        private static readonly Guid s_helloAnimation = new("9b29cd61-c45b-5689-ded2-91756b8d76a9");

        public static async Task RunAsync(SecondLifeClient player, SecondLifeClient observer, CancellationToken token)
        {
            using var states = observer.Subscribe<AvatarAnimationStateEvent>();
            var playerId = player.Avatar.Id;
            var started = false;
            var peerStarted = false;
            try
            {
                if (player.Animations.GetObserved()?.Animations.Any(animation => animation.Id == s_helloAnimation) == true)
                {
                    throw new LiveCheckException("HelloAnimationAlreadyActiveTestSkipped");
                }

                started = true;
                await player.Animations.StartAsync(s_helloAnimation, token);
                await ExpectStateAsync(states, playerId, true, token);
                peerStarted = true;
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "animation", code = "HelloStartConfirmedBySelfAndPeer" }));
            }
            finally
            {
                if (started == true)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    using var freshStates = peerStarted == false ? observer.Subscribe<AvatarAnimationStateEvent>() : null;
                    await player.Animations.StopAsync(s_helloAnimation, cleanup.Token);
                    await ExpectStateAsync(freshStates ?? states, playerId, false, cleanup.Token);
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "animation", code = "HelloStopConfirmedBySelfAndPeer" }));
                }
            }
        }

        private static async Task ExpectStateAsync(EventSubscription<AvatarAnimationStateEvent> states, Guid playerId, bool playing, CancellationToken token)
        {
            await foreach (var update in states.ReadAllAsync(token))
            {
                var state = update.State;
                if (state.AvatarId == playerId && state.Animations.Any(animation => animation.Id == s_helloAnimation) == playing)
                {
                    return;
                }
            }

            throw new LiveCheckException("PeerAnimationStateStreamClosed");
        }
    }
}
