using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Live check for gesture input and playback (LLGestureMgr): creates a probe gesture whose only step
    /// chats a unique line, saves and activates it through the Current Outfit Folder (ActivateGestures),
    /// loads the active set through GestureClient, checks the chat-trigger revision, plays the gesture and
    /// observes its chat step at the peer bot. The probe gesture is deactivated and trashed afterwards.
    /// </summary>
    internal static class GestureTriggerChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var nonce = Guid.NewGuid().ToString("N")[..8];
            var trigger = "zzg" + nonce;
            var line = "LibFopSLop gesture " + nonce;
            var skeleton = owner.Inventory.GetSkeleton() ?? throw new LiveCheckException("InventorySkeletonMissing");
            var gestureFolder = skeleton.Folders.FirstOrDefault(folder => folder.PreferredType == 21)
                ?? throw new LiveCheckException("GestureFolderMissing");

            // Nearby chat range; both smoke clients normally start at the same location.
            var ownerPosition = owner.Avatar.Location?.Position ?? Vector3.Zero;
            if (observer.Avatar.Location is not { } observerLocation || (observerLocation.Position - ownerPosition).Length() > 5)
            {
                await observer.Movement
                    .TeleportWithinRegionAsync(Clamp(ownerPosition + new Vector3(2, 0, 0)), cancellationToken: token)
                    .ConfigureAwait(false);
            }

            var item = await owner.Inventory
                .CreateGestureAsync(gestureFolder.Id, $"Zz Gesture Probe {nonce}", cancellationToken: token)
                .ConfigureAwait(false);
            var asset = await owner.Inventory
                .SaveGestureAsync(item.Id, new GestureFile(0, 0, trigger, trigger, [new GestureChatStep(line)]), token)
                .ConfigureAwait(false);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "gesture",
                code = "ProbeGestureSaved",
                item = item.Id,
                asset,
                trigger,
                line,
                elapsedMs = clock.ElapsedMilliseconds,
                ownerPosition = Position(owner.Avatar.Location?.Position),
                observerPosition = Position(observer.Avatar.Location?.Position),
            }));

            try
            {
                var activated = await owner.Appearance.SetGestureActiveAsync(item.Id, true, token).ConfigureAwait(false);
                if (activated.LinksChanged == false)
                {
                    throw new LiveCheckException("GestureActivationNotApplied");
                }

                await WaitForCofVersionAsync(owner, activated.CurrentOutfit.Folder.Version ?? 0, token).ConfigureAwait(false);
                var count = await owner.Gestures.RefreshActiveAsync(token).ConfigureAwait(false);
                var gesture = owner.Gestures.Active.FirstOrDefault(candidate => candidate.ItemId == item.Id)
                    ?? throw new LiveCheckException("ProbeGestureNotLoaded");
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "gesture",
                    code = "ActiveGesturesLoaded",
                    count,
                    elapsedMs = clock.ElapsedMilliseconds,
                    gestures = owner.Gestures.Active.Select(active => new
                    {
                        active.Name,
                        active.Trigger,
                        steps = active.Steps.Count,
                    }).ToArray(),
                }));

                // LLGestureMgr::triggerAndReviseString: the trigger token is replaced by the replace text
                // (here the two are equal, so the line is unchanged apart from token spacing).
                var match = owner.Gestures.MatchTrigger($"{trigger} hello");
                if (match.Found == false || match.Gesture?.ItemId != item.Id || match.Text != $"{trigger} hello")
                {
                    throw new LiveCheckException("GestureTriggerMismatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "gesture",
                    code = "TriggerRevised",
                    revised = match.Text,
                }));

                using var observerChat = observer.Subscribe<NearbyChatEvent>();
                using var chatDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                chatDeadline.CancelAfter(TimeSpan.FromSeconds(120));
                await using var reader = observerChat
                    .ReadAllAsync(chatDeadline.Token)
                    .GetAsyncEnumerator(chatDeadline.Token);

                // Control: ordinary nearby chat from the same owner must reach the peer first, so a failing
                // gesture chat is distinguishable from an observation/range problem.
                var controlLine = "LibFopSLop gesture control " + nonce;
                await owner.Chat.SendNearbyAsync(controlLine, token).ConfigureAwait(false);
                if (await WaitForChatAsync(reader, controlLine, chatDeadline.Token, token).ConfigureAwait(false) == false)
                {
                    throw new LiveCheckException("ControlChatNotObserved");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "gesture",
                    code = "ControlChatObserved",
                    elapsedMs = clock.ElapsedMilliseconds,
                }));

                try
                {
                    await owner.Gestures.PlayAsync(gesture, cancellationToken: token)
                        .WaitAsync(TimeSpan.FromSeconds(30), token)
                        .ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    throw new LiveCheckException("GesturePlaybackDidNotComplete");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "gesture",
                    code = "GesturePlaybackCompleted",
                    elapsedMs = clock.ElapsedMilliseconds,
                }));
                if (await WaitForChatAsync(reader, line, chatDeadline.Token, token).ConfigureAwait(false) == false)
                {
                    throw new LiveCheckException("GestureChatStepNotObserved");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "gesture",
                    code = "GesturePlaybackObserved",
                    item = item.Id,
                    line,
                }));
            }
            finally
            {
                try
                {
                    await owner.Appearance.SetGestureActiveAsync(item.Id, false, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                }

                try
                {
                    await owner.Inventory.TrashItemAsync(item.Id, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                }
            }
        }

        private static async Task<SelfAppearance> WaitForCofVersionAsync(SecondLifeClient client, int version, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    if (client.Appearance.Self is { } self && self.CofVersion >= version)
                    {
                        return self;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("GestureCofNotConfirmed");
            }
        }

        private static async Task<bool> WaitForChatAsync(
            IAsyncEnumerator<NearbyChatEvent> reader,
            string text,
            CancellationToken deadlineToken,
            CancellationToken harnessToken)
        {
            try
            {
                while (await reader.MoveNextAsync().ConfigureAwait(false))
                {
                    if (reader.Current.Text.Contains(text, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
            catch (OperationCanceledException) when (harnessToken.IsCancellationRequested == false)
            {
                // deadlineToken expired: report the specific observation failure, not a harness timeout.
            }

            return false;
        }

        private static Vector3 Clamp(Vector3 position)
        {
            return new Vector3(Math.Clamp(position.X, 1, 254), Math.Clamp(position.Y, 1, 254), Math.Clamp(position.Z, 1, 4000));
        }

        private static float[]? Position(Vector3? position)
        {
            return position is { } value ? new[] { value.X, value.Y, value.Z } : null;
        }
    }
}
