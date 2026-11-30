using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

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
            // llPlaySound sends AttachedSound and proves the script ran; llTriggerSound sends SoundTrigger, which is
            // the message the viewer's parcel canHearSound filter applies to.
            var source = $$"""
                default
                {
                    touch_start(integer count)
                    {
                        llPlaySound("{{SoundAsset:D}}", 1.0);
                        llTriggerSound("{{SoundAsset:D}}", 1.0);
                    }
                }
                """;
            var (compilation, compiledState) = await ObjectScriptChecks.UploadAndObserveAsync(owner, objectId, script.Details.Item.Id, source, true, token);
            if (compilation.Compiled != true || compiledState.Running != true)
            {
                throw new LiveCheckException("SoundScriptCompilationUnconfirmed");
            }

            var observed = owner.Objects.GetObserved().FirstOrDefault(item => item.Id == objectId);
            var sourcePosition = observed?.Position;
            var sourceHandle = observed?.RegionHandle ?? 0;
            bool? expectedAudible = sourcePosition is { } position ? CanHearSound(owner, sourceHandle, position) : null;

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            var ownerAttached = WaitForAttachedSoundAsync(owner, SoundAsset, stop.Token);
            var observerAttached = WaitForAttachedSoundAsync(observer, SoundAsset, stop.Token);
            var ownerTriggered = WaitForTriggeredSoundAsync(owner, SoundAsset, stop.Token);
            var observerTriggered = WaitForTriggeredSoundAsync(observer, SoundAsset, stop.Token);
            await observer.Objects.RequestTouchAsync(objectId, token);

            var attachedHeard = false;
            try
            {
                attachedHeard = await ownerAttached && await observerAttached;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            if (attachedHeard == false)
            {
                throw new LiveCheckException("SoundEventNotObserved");
            }

            HeardSound? heardSound = null;
            try
            {
                var ownerResult = await ownerTriggered;
                var observerResult = await observerTriggered;
                heardSound = ownerResult.Trigger is not null ? ownerResult : observerResult;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            // If the source sits outside the agent parcel and either the parcel or its target cell is SoundLocal,
            // the viewer intentionally never publishes the trigger; otherwise the trigger must arrive.
            if (heardSound?.Trigger is null)
            {
                if (expectedAudible == true)
                {
                    throw new LiveCheckException("SoundTriggerNotObserved");
                }
            }
            else if (expectedAudible == false)
            {
                throw new LiveCheckException("SoundTriggerPassedTheParcelFilterThatShouldSilenceIt");
            }

            var agentParcel = owner.Parcels.Current;
            var trigger = heardSound?.Trigger;
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "sound-observation",
                code = "ScriptedSoundObservedByBothBots",
                objectId,
                soundAsset = SoundAsset,
                uploadPrice = 0,
                sourcePosition = sourcePosition is { } sourceVector
                    ? new { x = sourceVector.X, y = sourceVector.Y, z = sourceVector.Z }
                    : null,
                sourceRegionHandle = sourceHandle,
                agentParcelLocalId = agentParcel?.LocalId,
                agentParcelSoundLocal = agentParcel?.SoundLocal,
                sourceInAgentParcel = sourcePosition is { } parcelPosition
                    && agentParcel is not null
                    && agentParcel.ContainsPosition(parcelPosition),
                targetCellSoundLocal = trigger is null ? null : owner.Parcels.CurrentOverlay?.IsSoundLocal(trigger.Position),
                expectedAudible,
                triggerObserved = trigger is not null,
                triggerRegionHandle = trigger?.RegionHandle,
                triggerPosition = trigger is { } heard
                    ? new { x = heard.Position.X, y = heard.Position.Y, z = heard.Position.Z }
                    : null,
            }));
        }

        private sealed record HeardSound(bool Heard, SimSoundTrigger? Trigger);

        /// <summary>Mirror of LLViewerParcelMgr::canHearSound over the live agent parcel and overlay.</summary>
        private static bool CanHearSound(SecondLifeClient client, ulong regionHandle, System.Numerics.Vector3 position)
        {
            var agentParcel = client.Parcels.Current;
            var overlay = client.Parcels.CurrentOverlay;
            if (agentParcel is not null
                && regionHandle == (client.Regions.Current?.Handle ?? 0)
                && agentParcel.ContainsPosition(position))
            {
                return true;
            }

            if (agentParcel?.SoundLocal == true)
            {
                return false;
            }

            if (position.X is < 0 or >= 256f || position.Y is < 0 or >= 256f)
            {
                return false;
            }

            return overlay?.IsSoundLocal(position) != true;
        }

        private static async Task<bool> WaitForAttachedSoundAsync(SecondLifeClient client, Guid soundId, CancellationToken token)
        {
            using var attached = client.Subscribe<AttachedSoundEvent>();
            return await MatchAsync(attached, item => item.Sound.SoundId == soundId, _ => true, token);
        }

        private static async Task<HeardSound> WaitForTriggeredSoundAsync(SecondLifeClient client, Guid soundId, CancellationToken token)
        {
            using var triggered = client.Subscribe<SoundTriggeredEvent>();
            return await MatchAsync(triggered, item => item.Sound.SoundId == soundId,
                item => new HeardSound(true, item.Sound), token);
        }

        private static async Task<TResult> MatchAsync<T, TResult>(EventSubscription<T> subscription,
            Func<T, bool> match, Func<T, TResult> project, CancellationToken token)
            where T : ClientEvent
        {
            await foreach (var item in subscription.ReadAllAsync(token))
            {
                if (match(item) == true)
                {
                    return project(item);
                }
            }

            return default!;
        }
    }
}
