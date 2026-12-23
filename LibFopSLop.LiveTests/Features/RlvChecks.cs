using System.Globalization;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Drives the RestrainedLove support through a real script: the object relays what the owner says on one channel
    /// as llOwnerSay (so the client receives it as a command) and echoes what the viewer answers on another, so every
    /// reply checked here is one the script received in-world.
    /// </summary>
    internal static class RlvChecks
    {
        private const int CommandChannel = 7391001;
        private const int ReplyChannel = 7391002;

        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            using var chat = owner.Subscribe<NearbyChatEvent>(4096).BufferOnOverflow();
            using var heard = observer.Subscribe<NearbyChatEvent>(4096).BufferOnOverflow();
            var script = await ObjectScriptChecks.RunAsync(owner, objectId, token);
            var source = $$"""
                default
                {
                    state_entry()
                    {
                        llListen({{CommandChannel}}, "", llGetOwner(), "");
                        llListen({{ReplyChannel}}, "", llGetOwner(), "");
                    }
                    listen(integer channel, string name, key id, string text)
                    {
                        if (channel == {{CommandChannel}})
                        {
                            llOwnerSay(text);
                        }
                        else
                        {
                            llOwnerSay("RLVREPLY[" + text + "]");
                        }
                    }
                }
                """;
            var (compilation, state) = await ObjectScriptChecks.UploadAndObserveAsync(owner, objectId, script.Details.Item.Id, source, true, token);
            if (compilation.Compiled != true || state.Running != true)
            {
                throw new LiveCheckException("RlvRelayScriptNotRunning");
            }

            var failures = new List<string>();
            owner.Rlv.ActionFailed += (action, exception) => failures.Add($"{action}: {exception.GetType().Name}: {exception.Message}");
            owner.Rlv.Enabled = true;
            try
            {
                var version = await QueryAsync(owner, chat, $"@version={ReplyChannel}", token);
                Require(version.StartsWith("RestrainedLove viewer v", StringComparison.Ordinal), "RlvVersionReplyMismatch", version);
                var versionNumber = await QueryAsync(owner, chat, $"@versionnum={ReplyChannel}", token);
                Require(int.TryParse(versionNumber, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 1_000_000, "RlvVersionNumberMismatch", versionNumber);

                await CommandAsync(owner, $"@sendchat=n,fly=n,notify:{ReplyChannel};tploc=add", token);
                var status = await QueryAsync(owner, chat, $"@getstatus={ReplyChannel}", token);
                Require(status.Contains("sendchat", StringComparison.Ordinal) && status.Contains("fly", StringComparison.Ordinal), "RlvStatusMissingRestrictions", status);
                Require(owner.Rlv.Permissions.CanSendChat() == false && owner.Rlv.Permissions.CanFly() == false, "RlvRestrictionsNotApplied", status);
                Require(owner.Rlv.Permissions.CanTpLoc() == true, "RlvUnrelatedRestrictionApplied", status);

                // The script asked to hear about tploc changes; the answer comes back on its channel
                var notified = await QueryAsync(owner, chat, "@tploc=n", token);
                Require(notified == "/tploc=n", "RlvNotifyMismatch", notified);
                Require(owner.Rlv.Permissions.CanTpLoc() == false, "RlvTpLocNotApplied", notified);
                var lifted = await QueryAsync(owner, chat, "@tploc=y", token);
                Require(lifted == "/tploc=y", "RlvNotifyLiftMismatch", lifted);
                await CommandAsync(owner, $"@notify:{ReplyChannel};tploc=rem", token);
                await WaitAsync(() => owner.Rlv.Restrictions.GetRestrictionsByType(LibFopSLop.Rlv.RlvRestrictionType.Notify).Count == 0, "RlvNotifyNotRemoved", token);

                var folders = await QueryAsync(owner, chat, $"@getinv={ReplyChannel}", token);
                var outfit = await QueryAsync(owner, chat, $"@getoutfit={ReplyChannel}", token);
                Require(outfit.Length >= 15 && outfit.All(character => character is '0' or '1') && outfit.Contains('1'), "RlvOutfitReplyMismatch", outfit);
                var attachments = await QueryAsync(owner, chat, $"@getattach={ReplyChannel}", token);
                Require(attachments.Length >= 40 && attachments.All(character => character is '0' or '1'), "RlvAttachReplyMismatch", attachments);
                var seat = await QueryAsync(owner, chat, $"@getsitid={ReplyChannel}", token);
                Require(Guid.TryParse(seat, out var seatId) && seatId == Guid.Empty, "RlvSitIdNotNullKey", seat);

                // Enforcement, seen from outside: the peer hears what the restricted avatar's chat became
                var marker = $"rlv{Guid.NewGuid():N}"[..12];
                await owner.Chat.SendNearbyAsync($"{marker} should not be heard", token);
                await owner.Chat.SendNearbyAsync($"(({marker} out of character))", token);
                var peerHeard = await HeardAsync(heard, owner.Avatar.Id, 2, token);
                Require(peerHeard.Count == 2 && peerHeard[0] == "..." && peerHeard[1] == $"(({marker} out of character))", "RlvSendChatNotEnforced", string.Join(" | ", peerHeard));

                // Redirected chat goes to the script's channel and nowhere else
                await CommandAsync(owner, $"@sendchat=y,redirchat:{ReplyChannel}=add", token);
                await WaitAsync(() => owner.Rlv.Permissions.TryGetRedirChatChannels(out _), "RlvRedirectNotApplied", token);
                var redirected = await SayAndReadReplyAsync(owner, chat, $"{marker} redirected", token);
                Require(redirected == $"{marker} redirected", "RlvRedirectMismatch", redirected);
                await CommandAsync(owner, $"@redirchat:{ReplyChannel}=rem", token);
                await WaitAsync(() => owner.Rlv.Permissions.TryGetRedirChatChannels(out _) == false, "RlvRedirectNotRemoved", token);
                await owner.Chat.SendNearbyAsync($"{marker} free again", token);
                var afterRedirect = await HeardAsync(heard, owner.Avatar.Id, 1, token);
                Require(afterRedirect.Count == 1 && afterRedirect[0] == $"{marker} free again", "RlvRedirectedChatLeaked", string.Join(" | ", afterRedirect));

                // Refused actions throw before anything is sent
                var refused = new List<string>();
                await ExpectRefusedAsync(refused, "fly", () => owner.Movement.SetFlyingAsync(true, token));
                await CommandAsync(owner, "@tploc=n,touchall=n,rez=n,setgroup=n,sendim=n", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanSetGroup() == false, "RlvSecondBatchNotApplied", token);
                var here = owner.Avatar.Location ?? throw new LiveCheckException("RlvLocationUnavailable");
                await ExpectRefusedAsync(refused, "tploc", () => owner.Teleport.ToRegionAsync(here.RegionHandle, here.Position, System.Numerics.Vector3.UnitX, token));
                await ExpectRefusedAsync(refused, "touch", () => owner.Objects.RequestTouchAsync(objectId, token));
                await ExpectRefusedAsync(refused, "setgroup", () => owner.Groups.ActivateAsync(Guid.Empty, token));
                await ExpectRefusedAsync(refused, "sendim", () => owner.Chat.SendDirectAsync(observer.Avatar.Id, "blocked", token));
                await ExpectRefusedAsync(refused, "rez", () => owner.Objects.CreateAsync(new ObjectCreation(here.Position + new System.Numerics.Vector3(1f, 1f, 1f)), token));
                await CommandAsync(owner, "@tploc=y,touchall=y,rez=y,setgroup=y,sendim=y", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanSetGroup() && owner.Rlv.Permissions.CanTpLoc(), "RlvSecondBatchNotLifted", token);

                // Outfit locks refuse before anything is sent, so the avatar's outfit is never touched here
                var map = await owner.Rlv.GetInventoryMapAsync(token) ?? throw new LiveCheckException("RlvInventoryMapUnavailable");
                var worn = map.Items.Values.SelectMany(items => items).Concat(map.ExternalItems.Values).ToList();
                var layer = worn.FirstOrDefault(item => item.WornOn is not null);
                var attached = worn.FirstOrDefault(item => item.AttachedPrimId is not null);
                await CommandAsync(owner, "@remoutfit=n,addoutfit=n,remattach=n", token);
                await WaitAsync(() => owner.Rlv.Restrictions.GetRestrictionsByType(LibFopSLop.Rlv.RlvRestrictionType.RemAttach).Count != 0, "RlvOutfitLocksNotApplied", token);
                if (layer is not null)
                {
                    await ExpectRefusedAsync(refused, "remoutfit", () => owner.Appearance.RemoveItemsAsync([layer.Id], token));
                    await ExpectRefusedAsync(refused, "addoutfit", () => owner.Appearance.AddItemAsync(layer.Id, false, token));
                }

                if (attached is not null)
                {
                    await ExpectRefusedAsync(refused, "detach", () => owner.Objects.DetachAttachmentAsync(attached.AttachedPrimId!.Value, token));
                    await ExpectRefusedAsync(refused, "remoutfit", () => owner.Objects.DetachAttachmentIntoInventoryAsync(attached.Id, token));
                }

                await CommandAsync(owner, "@remoutfit=y,addoutfit=y,remattach=y", token);
                await WaitAsync(() => owner.Rlv.Restrictions.GetRestrictionsByType(LibFopSLop.Rlv.RlvRestrictionType.RemAttach).Count == 0, "RlvOutfitLocksNotLifted", token);

                // What the other side sees: a hidden instant message and a refused teleport offer are answered
                using var autoReplies = observer.Subscribe<DoNotDisturbMessageEvent>(64).BufferOnOverflow();
                using var teleportReplies = observer.Subscribe<TeleportMessageEvent>(64).BufferOnOverflow();
                await CommandAsync(owner, "@recvim=n,tplure=n", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanTPLure(observer.Avatar.Id) == false, "RlvPeerRestrictionsNotApplied", token);
                await observer.Chat.SendDirectAsync(owner.Avatar.Id, $"{marker} can you read this", token);
                var imReply = await NextAsync(autoReplies, reply => reply.SenderId == owner.Avatar.Id, token);
                Require(imReply is not null && imReply.Text.Contains("reading instant messages", StringComparison.Ordinal), "RlvBlockedMessageNotAnswered", imReply?.Text ?? "(no reply)");
                // One message, one reply: the grid's own notice that arrives with a first message is not answered
                var secondReply = await NextAsync(autoReplies, reply => reply.SenderId == owner.Avatar.Id, token, TimeSpan.FromSeconds(6));
                Require(secondReply is null, "RlvServerNoticeAnswered", secondReply?.Text ?? string.Empty);
                await observer.Teleport.OfferAsync(owner.Avatar.Id, "join me", token);
                var offerReply = await NextAsync(autoReplies, reply => reply.SenderId == owner.Avatar.Id, token);
                Require(
                    offerReply is not null && offerReply.Text.Contains("accepting", StringComparison.Ordinal),
                    "RlvTeleportOfferNotAnswered",
                    $"{offerReply?.Text ?? "(no reply)"}; failures={string.Join(" | ", failures)}");
                // The decline dialog is sent as the official decline button sends it; whether the grid passes it on
                // to the offerer is recorded, not required
                var declined = await NextAsync(
                    teleportReplies,
                    reply => reply.SenderId == owner.Avatar.Id && reply.Kind == TeleportMessageKind.Declined,
                    token,
                    TimeSpan.FromSeconds(6));
                Require(owner.Regions.Current?.Name == observer.Regions.Current?.Name, "RlvRefusedOfferWasTaken", owner.Regions.Current?.Name ?? string.Empty);
                await CommandAsync(owner, "@recvim=y,tplure=y", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanTPLure(observer.Avatar.Id), "RlvPeerRestrictionsNotLifted", token);

                await CommandAsync(owner, "@unsit=n,sitground=force", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanSit() && IsGroundSitting(owner), "RlvGroundSitNotObserved", token);
                await ExpectRefusedAsync(refused, "unsit", () => owner.Movement.StandAsync(token));
                await Task.Delay(1500, token);
                Require(IsGroundSitting(owner), "RlvStandNotRefused", "the avatar stood up under @unsit=n");
                await CommandAsync(owner, "@unsit=y", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanUnsit(), "RlvUnsitNotLifted", token);
                await CommandAsync(owner, "@unsit=force", token);
                await WaitAsync(() => IsGroundSitting(owner) == false, "RlvStandNotObserved", token);

                var start = owner.Avatar.Location ?? throw new LiveCheckException("RlvLocationUnavailable");
                var destinationX = Math.Clamp(start.Position.X + (start.Position.X < 128f ? 6f : -6f), 4f, 250f);
                var global = string.Create(CultureInfo.InvariantCulture, $"{start.GlobalX - start.Position.X + destinationX:0.###}/{start.GlobalY:0.###}/{start.GlobalZ:0.###}");
                await CommandAsync(owner, $"@tpto:{global}=force", token);
                await WaitAsync(
                    () => owner.Avatar.Location is { } now && MathF.Abs(now.Position.X - destinationX) < 2.5f,
                    "RlvTeleportNotObserved",
                    token);

                await CommandAsync(owner, "@clear", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanSendChat() && owner.Rlv.Permissions.CanFly(), "RlvClearNotApplied", token);
                // Nothing is left, so the answer is empty; the script still gets its listen event
                var cleared = await QueryAsync(owner, chat, $"@getstatus={ReplyChannel}", token);
                Require(cleared.Length == 0, "RlvStatusAfterClearMismatch", cleared);

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "rlv",
                    code = "ScriptConfirmedRepliesRestrictionsAndForceCommands",
                    version,
                    versionNumber,
                    status,
                    notified,
                    sharedFolders = folders,
                    outfit,
                    attachments,
                    seat,
                    peerHeard,
                    redirected,
                    refused,
                    wornLayerChecked = layer?.Name,
                    attachmentChecked = attached?.Name,
                    peerAutoReply = imReply?.Text,
                    peerOfferReply = offerReply?.Text,
                    peerSawDeclineDialog = declined is not null,
                    teleportedTo = owner.Avatar.Location?.Position.ToString(),
                    statusAfterClear = cleared,
                    actionFailures = failures,
                }));
            }
            finally
            {
                owner.Rlv.Enabled = false;
            }
        }

        private static bool IsGroundSitting(SecondLifeClient client)
        {
            return client.Animations.GetObserved()?.Animations.Any(animation =>
                animation.Id == new Guid("1c7600d6-661f-b87b-efe2-d7421eb93c86")
                || animation.Id == new Guid("1a2bd58e-87ff-0df8-0b4c-53e047b0bb6e")) == true;
        }

        private static void Require(bool condition, string code, string detail)
        {
            if (condition == false)
            {
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "rlv", code, detail }));
                throw new LiveCheckException(code);
            }
        }

        private static Task CommandAsync(SecondLifeClient owner, string command, CancellationToken token)
        {
            return owner.Chat.SendNearbyAsync(command, NearbyChatKind.Normal, CommandChannel, token);
        }

        private static async Task<string> QueryAsync(SecondLifeClient owner, EventSubscription<NearbyChatEvent> chat, string command, CancellationToken token)
        {
            await CommandAsync(owner, command, token);
            return await ReadReplyAsync(chat, command, token);
        }

        private static async Task<string> ReadReplyAsync(EventSubscription<NearbyChatEvent> chat, string command, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await foreach (var line in chat.ReadAllAsync(stop.Token))
                {
                    if (line.Kind == NearbyChatKind.Owner && line.Text.StartsWith("RLVREPLY[", StringComparison.Ordinal) && line.Text.EndsWith(']'))
                    {
                        return line.Text["RLVREPLY[".Length..^1];
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && token.IsCancellationRequested == false)
            {
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "rlv", code = "RlvReplyNotObserved", command }));
            throw new LiveCheckException("RlvReplyNotObserved");
        }

        private static async Task<T?> NextAsync<T>(EventSubscription<T> events, Func<T, bool> match, CancellationToken token, TimeSpan? timeout = null)
            where T : ClientEvent
        {
            using var deadline = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(30));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await foreach (var item in events.ReadAllAsync(stop.Token))
                {
                    if (match(item) == true)
                    {
                        return item;
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && token.IsCancellationRequested == false)
            {
            }

            return null;
        }

        private static async Task ExpectRefusedAsync(List<string> refused, string behaviour, Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (RlvRestrictedException exception)
            {
                refused.Add(exception.Behaviour);
                if (exception.Behaviour != behaviour)
                {
                    throw new LiveCheckException($"RlvRefusedByWrongRestriction:{behaviour}:{exception.Behaviour}");
                }

                return;
            }

            throw new LiveCheckException($"RlvActionNotRefused:{behaviour}");
        }

        /// <summary>Reads the next lines the peer hears from one speaker on the public channel.</summary>
        private static async Task<List<string>> HeardAsync(EventSubscription<NearbyChatEvent> heard, Guid speaker, int count, CancellationToken token)
        {
            var lines = new List<string>();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await foreach (var line in heard.ReadAllAsync(stop.Token))
                {
                    if (line.SourceId == speaker && line.Source == ChatSource.Agent)
                    {
                        lines.Add(line.Text);
                        if (lines.Count == count)
                        {
                            break;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && token.IsCancellationRequested == false)
            {
            }

            return lines;
        }

        private static async Task<string> SayAndReadReplyAsync(SecondLifeClient owner, EventSubscription<NearbyChatEvent> chat, string text, CancellationToken token)
        {
            await owner.Chat.SendNearbyAsync(text, token);
            return await ReadReplyAsync(chat, text, token);
        }

        private static async Task WaitAsync(Func<bool> condition, string code, CancellationToken token)
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (condition() == false)
            {
                if (DateTime.UtcNow > deadline)
                {
                    throw new LiveCheckException(code);
                }

                await Task.Delay(250, token);
            }
        }
    }
}
