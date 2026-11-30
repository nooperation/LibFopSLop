using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class SoundObservationChecks
    {
        // The viewer's built-in UI click sound (app_settings/settings.xml UISndClick). Playing a grid asset avoids
        // the L$10 sound upload that this check previously required.
        private static readonly Guid SoundAsset = new("4c8c3c77-de8d-bde2-b9b8-32635e0fd4a6");

        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var script = await ObjectScriptChecks.RunAsync(owner, objectId, token);
            var source = $$"""
                default
                {
                    touch_start(integer count)
                    {
                        llPlaySound("{{SoundAsset:D}}", 1.0);
                    }
                }
                """;
            var (compilation, compiledState) = await ObjectScriptChecks.UploadAndObserveAsync(owner, objectId, script.Details.Item.Id, source, true, token);
            if (compilation.Compiled != true || compiledState.Running != true)
            {
                throw new LiveCheckException("SoundScriptCompilationUnconfirmed");
            }

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            var ownerHeard = WaitForSoundAsync(owner, SoundAsset, stop.Token);
            var observerHeard = WaitForSoundAsync(observer, SoundAsset, stop.Token);
            await observer.Objects.RequestTouchAsync(objectId, token);
            var heard = false;
            try
            {
                heard = await ownerHeard && await observerHeard;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            if (heard == false)
            {
                throw new LiveCheckException("SoundEventNotObserved");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "sound-observation",
                code = "ScriptedSoundObservedByBothBots",
                objectId,
                soundAsset = SoundAsset,
                uploadPrice = 0,
            }));
        }
        private static async Task<bool> WaitForSoundAsync(SecondLifeClient client, Guid soundId, CancellationToken token)
        {
            using var triggered = client.Subscribe<SoundTriggeredEvent>();
            using var attached = client.Subscribe<AttachedSoundEvent>();
            var triggeredTask = MatchesAsync(triggered, item => item.Sound.SoundId == soundId, token);
            var attachedTask = MatchesAsync(attached, item => item.Sound.SoundId == soundId, token);
            return await await Task.WhenAny(triggeredTask, attachedTask);
        }

        private static async Task<bool> MatchesAsync<T>(EventSubscription<T> subscription, Func<T, bool> match, CancellationToken token)
            where T : ClientEvent
        {
            await foreach (var item in subscription.ReadAllAsync(token))
            {
                if (match(item) == true)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
