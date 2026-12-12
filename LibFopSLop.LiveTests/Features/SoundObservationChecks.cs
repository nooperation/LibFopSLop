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
            // llPlaySound sends AttachedSound and proves the script ran; llLoopSound/llStopSound exercise the
            // AttachedSound null-sound stop; llTriggerSound sends SoundTrigger, which is the message the
            // viewer's parcel canHearSound filter applies to.
            var source = $$"""
                default
                {
                    touch_start(integer count)
                    {
                        llPreloadSound("{{SoundAsset:D}}");
                        llPlaySound("{{SoundAsset:D}}", 1.0);
                        llAdjustSoundVolume(0.25);
                        llTriggerSound("{{SoundAsset:D}}", 1.0);
                        llLoopSound("{{SoundAsset:D}}", 0.5);
                        llStopSound();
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
            using var preloadEvents = owner.Subscribe<SoundPreloadRequestedEvent>();
            using var gainEvents = owner.Subscribe<AttachedSoundGainChangedEvent>();
            using var ownerAttachedEvents = owner.Subscribe<AttachedSoundEvent>();
            using var observerAttachedEvents = observer.Subscribe<AttachedSoundEvent>();
            using var ownerTriggerEvents = owner.Subscribe<SoundTriggeredEvent>();
            using var observerTriggerEvents = observer.Subscribe<SoundTriggeredEvent>();
            var ownerAttached = MatchAsync(ownerAttachedEvents,
                item => item.Sound.ObjectId == objectId && item.Sound.SoundId == SoundAsset, _ => true, stop.Token);
            var observerAttached = MatchAsync(observerAttachedEvents,
                item => item.Sound.ObjectId == objectId && item.Sound.SoundId == SoundAsset, _ => true, stop.Token);
            var ownerStopped = MatchAsync(ownerAttachedEvents,
                item => item.Sound.ObjectId == objectId && item.Sound.SoundId == Guid.Empty, _ => true, stop.Token);
            var observerStopped = MatchAsync(observerAttachedEvents,
                item => item.Sound.ObjectId == objectId && item.Sound.SoundId == Guid.Empty, _ => true, stop.Token);
            var ownerTriggered = MatchAsync(ownerTriggerEvents,
                item => item.Sound.SoundId == SoundAsset, item => new HeardSound(true, item.Sound), stop.Token);
            var observerTriggered = MatchAsync(observerTriggerEvents,
                item => item.Sound.SoundId == SoundAsset, item => new HeardSound(true, item.Sound), stop.Token);
            var preloadObserved = MatchAsync(preloadEvents,
                item => item.Sounds.Any(row => row.SoundId == SoundAsset && row.ObjectId == objectId), _ => true, stop.Token);
            var gainObserved = MatchAsync(gainEvents,
                item => item.Change.ObjectId == objectId && MathF.Abs(item.Change.Gain - 0.25f) <= 0.01f, _ => true, stop.Token);
            await observer.Objects.RequestTouchAsync(objectId, token);

            var preloaded = false;
            var gainChanged = false;
            try
            {
                preloaded = await preloadObserved;
                gainChanged = await gainObserved;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            if (preloaded == false)
            {
                throw new LiveCheckException("SoundPreloadNotObserved");
            }

            if (gainChanged == false)
            {
                throw new LiveCheckException("AttachedSoundGainChangeNotObserved");
            }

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

            var stopped = false;
            try
            {
                stopped = await ownerStopped && await observerStopped;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            if (stopped == false)
            {
                throw new LiveCheckException("AttachedSoundStopNotObserved");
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
                preloadObserved = preloaded,
                gainChangeObserved = gainChanged,
                attachedStopObserved = stopped,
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
