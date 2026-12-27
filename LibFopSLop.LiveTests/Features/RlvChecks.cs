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
        private const int SayChannel = 7391003;
        private const int GiveChannel = 7391004;
        private const int DialogChannel = 7391005;
        private const int PermissionChannel = 7391006;
        private const int DetachChannel = 7391007;

        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            using var chat = owner.Subscribe<NearbyChatEvent>(4096).BufferOnOverflow();
            using var heard = observer.Subscribe<NearbyChatEvent>(4096).BufferOnOverflow();
            var script = await ObjectScriptChecks.RunAsync(owner, objectId, token);
            var source = $$"""
                integer detaching = FALSE;
                default
                {
                    state_entry()
                    {
                        llSitTarget(<0.0, 0.0, 0.6>, ZERO_ROTATION);
                        llListen({{CommandChannel}}, "", llGetOwner(), "");
                        llListen({{ReplyChannel}}, "", llGetOwner(), "");
                        llListen({{SayChannel}}, "", llGetOwner(), "");
                        llListen({{GiveChannel}}, "", llGetOwner(), "");
                        llListen({{DialogChannel}}, "", llGetOwner(), "");
                        llListen({{PermissionChannel}}, "", llGetOwner(), "");
                        llListen({{DetachChannel}}, "", llGetOwner(), "");
                    }
                    run_time_permissions(integer granted)
                    {
                        if (detaching && (granted & PERMISSION_ATTACH))
                        {
                            detaching = FALSE;
                            llDetachFromAvatar();
                            return;
                        }
                        llOwnerSay("RLVPERM[" + (string)granted + "]");
                    }
                    listen(integer channel, string name, key id, string text)
                    {
                        if (channel == {{CommandChannel}})
                        {
                            llOwnerSay(text);
                        }
                        else if (channel == {{SayChannel}})
                        {
                            llSay(0, text);
                        }
                        else if (channel == {{GiveChannel}})
                        {
                            llGiveInventoryList(llGetOwner(), text, [llGetScriptName()]);
                        }
                        else if (channel == {{DialogChannel}})
                        {
                            llDialog(llGetOwner(), "RLV check", [text], 0);
                        }
                        else if (channel == {{PermissionChannel}})
                        {
                            llRequestPermissions(llGetOwner(), (integer)text);
                        }
                        else if (channel == {{DetachChannel}})
                        {
                            detaching = TRUE;
                            llRequestPermissions(llGetOwner(), PERMISSION_ATTACH);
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
            owner.Rlv.ActionFailed += (action, exception) => failures.Add(exception is LibFopSLop.Protocol.Http.GridException grid
                ? $"{action}: GridException {grid.Code} {grid.HttpStatus}: {grid.Message}"
                : $"{action}: {exception.GetType().Name}: {exception.Message}");
            s_diagnose = () => new
            {
                location = owner.Avatar.Location?.Position.ToString(),
                animations = owner.Animations.GetObserved()?.Animations.Select(animation => animation.Id).ToArray(),
                heldInSeat = owner.Rlv.IsHeldInSeat,
                failures = failures.ToArray(),
            };
            owner.Rlv.Enabled = true;
            try
            {
                var version = await QueryAsync(owner, chat, $"@version={ReplyChannel}", token);
                Require(version.StartsWith("RestrainedLove viewer v", StringComparison.Ordinal), "RlvVersionReplyMismatch", version);
                var versionNumber = await QueryAsync(owner, chat, $"@versionnum={ReplyChannel}", token);
                Require(int.TryParse(versionNumber, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 1_000_000, "RlvVersionNumberMismatch", versionNumber);

                // The listener's filter is matched against behaviour and option, so it hears its own add first
                var ownAdd = await QueryAsync(owner, chat, $"@sendchat=n,fly=n,notify:{ReplyChannel};tploc=add", token);
                Require(ownAdd == $"/notify:{ReplyChannel};tploc=add", "RlvNotifyOwnAddMismatch", ownAdd);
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
                Require(outfit.Length == 17 && outfit.All(character => character is '0' or '1') && outfit.Contains('1'), "RlvOutfitReplyMismatch", outfit);
                var attachments = await QueryAsync(owner, chat, $"@getattach={ReplyChannel}", token);
                Require(attachments.Length >= 40 && attachments.All(character => character is '0' or '1'), "RlvAttachReplyMismatch", attachments);
                // The layer names agree with the outfit bits (getoutfit order: gloves,jacket,pants,shirt,shoes,skirt,socks,
                // underpants,undershirt,skin,eyes,hair,shape,alpha,tattoo,physics,universal)
                var outfitNames = await QueryAsync(owner, chat, $"@getoutfitnames={ReplyChannel}", token);
                string[] outfitOrder = ["gloves", "jacket", "pants", "shirt", "shoes", "skirt", "socks", "underpants", "undershirt", "skin", "eyes", "hair", "shape", "alpha", "tattoo", "physics", "universal"];
                var wornByBits = outfitOrder.Where((_, index) => outfit[index] == '1').Order().ToList();
                var wornByNames = outfitNames.Split(',', StringSplitOptions.RemoveEmptyEntries).Order().ToList();
                Require(wornByBits.SequenceEqual(wornByNames), "RlvOutfitNamesMismatch", $"{outfitNames} vs {outfit}");
                var attachNames = await QueryAsync(owner, chat, $"@getattachnames={ReplyChannel}", token);
                Require(attachNames.Split(',', StringSplitOptions.RemoveEmptyEntries).Length == attachments.Count(character => character == '1'), "RlvAttachNamesMismatch", $"{attachNames} vs {attachments}");
                var heightOffset = await QueryAsync(owner, chat, $"@getheightoffset={ReplyChannel}", token);
                Require(double.TryParse(heightOffset, NumberStyles.Float, CultureInfo.InvariantCulture, out _) && heightOffset.Split('.').LastOrDefault()?.Length == 2, "RlvHeightOffsetMismatch", heightOffset);
                // @adjustheight with one number: a hover offset in centimetres, read back by @getheightoffset. The
                // account's own hover height is put back afterwards (it is a saved preference)
                var originalHover = owner.Agent.HoverHeight;
                string adjustedOffset;
                try
                {
                    var target = MathF.Abs(originalHover - 0.12f) < 0.005f ? 0.07f : 0.12f;
                    await CommandAsync(owner, string.Create(CultureInfo.InvariantCulture, $"@adjustheight:{target * 100:0}=force"), token);
                    await WaitAsync(() => MathF.Abs(owner.Agent.HoverHeight - target) < 0.001f, "RlvAdjustHeightNotApplied", token);
                    adjustedOffset = await QueryAsync(owner, chat, $"@getheightoffset={ReplyChannel}", token);
                    Require(adjustedOffset == string.Create(CultureInfo.InvariantCulture, $"{target * 100:F2}"), "RlvAdjustHeightReadbackMismatch", adjustedOffset);
                    // Every number must parse: nothing changes
                    await CommandAsync(owner, "@adjustheight:1.1;x=force", token);
                    await Task.Delay(1500, token);
                    Require(MathF.Abs(owner.Agent.HoverHeight - target) < 0.001f, "RlvAdjustHeightBadNumberApplied", owner.Agent.HoverHeight.ToString(CultureInfo.InvariantCulture));
                }
                finally
                {
                    await owner.Agent.SetHoverHeightAsync(originalHover, CancellationToken.None);
                }

                var implNumber = await QueryAsync(owner, chat, $"@versionnum:impl={ReplyChannel}", token);
                Require(implNumber == "2040213" && versionNumber == "3040300", "RlvVersionNumbersMismatch", $"{versionNumber} {implNumber}");
                // "No setenv": scripts read it through @getdebug and cannot take the @setenv lock
                try
                {
                    owner.Rlv.Service.Settings.NoSetEnv = true;
                    var noSetEnv = await QueryAsync(owner, chat, $"@getdebug_restrainedlovenosetenv={ReplyChannel}", token);
                    await CommandAsync(owner, "@setenv=n", token);
                    await Task.Delay(1500, token);
                    Require(noSetEnv == "1" && owner.Rlv.Permissions.CanSetEnv() == true, "RlvNoSetEnvNotApplied", noSetEnv);
                }
                finally
                {
                    owner.Rlv.Service.Settings.NoSetEnv = false;
                }

                var commandList = await QueryAsync(owner, chat, $"@getcommand:sitg;force={ReplyChannel}", token);
                Require(commandList == "sitground", "RlvGetCommandMismatch", commandList);
                var seat = await QueryAsync(owner, chat, $"@getsitid={ReplyChannel}", token);
                Require(Guid.TryParse(seat, out var seatId) && seatId == Guid.Empty, "RlvSitIdNotNullKey", seat);

                // Enforcement, seen from outside: the peer hears what the restricted avatar's chat became
                var marker = $"rlv{Guid.NewGuid():N}"[..12];
                await owner.Chat.SendNearbyAsync($"{marker} should not be heard", token);
                await owner.Chat.SendNearbyAsync($"(({marker} out of character))", token);
                var peerHeard = await HeardAsync(heard, owner.Avatar.Id, 2, token);
                Require(peerHeard.Count == 2 && peerHeard[0] == "..." && peerHeard[1] == $"(({marker} out of character))", "RlvSendChatNotEnforced", string.Join(" | ", peerHeard));
                // The user's settings: without the ellipsis blocked lines are dropped, and without OOC a ((line)) is
                // blocked too. Only the last line (ellipsis back on, OOC still off) reaches the peer, as "..."
                try
                {
                    owner.Rlv.Service.Settings.ShowEllipsis = false;
                    owner.Rlv.Service.Settings.CanOoc = false;
                    await owner.Chat.SendNearbyAsync($"{marker} dropped", token);
                    await owner.Chat.SendNearbyAsync($"(({marker} dropped too))", token);
                    owner.Rlv.Service.Settings.ShowEllipsis = true;
                    await owner.Chat.SendNearbyAsync($"(({marker} shown as dots))", token);
                    var settingsHeard = await HeardAsync(heard, owner.Avatar.Id, 1, token);
                    Require(settingsHeard.Count == 1 && settingsHeard[0] == "...", "RlvChatSettingsNotApplied", string.Join(" | ", settingsHeard));
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "rlv-chat-settings", dropped = 2, dots = settingsHeard[0] }));
                }
                finally
                {
                    owner.Rlv.Service.Settings.ShowEllipsis = true;
                    owner.Rlv.Service.Settings.CanOoc = true;
                }

                // Redirected chat goes to the script's channel and nowhere else
                await CommandAsync(owner, $"@sendchat=y,redirchat:{ReplyChannel}=add", token);
                await WaitAsync(() => owner.Rlv.Permissions.TryGetRedirChatChannels(out _), "RlvRedirectNotApplied", token);
                var redirected = await SayAndReadReplyAsync(owner, chat, $"{marker} redirected", token);
                Require(redirected == $"{marker} redirected", "RlvRedirectMismatch", redirected);
                // A redirected line too long for one message arrives in parts when splitting is on
                owner.Rlv.SplitRedirectedChat = true;
                var longLine = string.Join(' ', Enumerable.Repeat("filler", 160)) + $" {marker}tail";
                await owner.Chat.SendNearbyAsync(longLine, token);
                var tail = await NextAsync(chat, line => line.Kind == NearbyChatKind.Owner && line.Text.EndsWith($"{marker}tail]", StringComparison.Ordinal), token);
                owner.Rlv.SplitRedirectedChat = false;
                Require(tail is not null && tail.Text.Length < 400, "RlvRedirectNotSplit", tail?.Text ?? "(no tail)");
                await CommandAsync(owner, $"@redirchat:{ReplyChannel}=rem", token);
                await WaitAsync(() => owner.Rlv.Permissions.TryGetRedirChatChannels(out _) == false, "RlvRedirectNotRemoved", token);
                await owner.Chat.SendNearbyAsync($"{marker} free again", token);
                var afterRedirect = await HeardAsync(heard, owner.Avatar.Id, 1, token);
                Require(afterRedirect.Count == 1 && afterRedirect[0] == $"{marker} free again", "RlvRedirectedChatLeaked", string.Join(" | ", afterRedirect));

                // Object chat is hidden under @recvchat; the object's owner-say is not
                await CommandAsync(owner, "@recvchat=n", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanReceiveChat("x", objectId) == false, "RlvRecvChatNotApplied", token);
                await owner.Chat.SendNearbyAsync($"{marker} object line", NearbyChatKind.Normal, SayChannel, token);
                var objectLine = await NextAsync(chat, line => line.SourceId == objectId && line.Source == ChatSource.Object && line.Kind != NearbyChatKind.Owner, token);
                var objectShown = objectLine is null ? "(not heard)" : owner.Rlv.FilterIncomingChat(objectLine);
                Require(objectShown == "...", "RlvObjectChatNotFiltered", objectShown);
                await owner.Chat.SendNearbyAsync($"{marker} owner line", NearbyChatKind.Normal, ReplyChannel, token);
                var ownerLine = await NextAsync(chat, line => line.SourceId == objectId && line.Kind == NearbyChatKind.Owner, token);
                var ownerShown = ownerLine is null ? "(not heard)" : owner.Rlv.FilterIncomingChat(ownerLine);
                Require(ownerShown == $"RLVREPLY[{marker} owner line]", "RlvOwnerSayFiltered", ownerShown);
                await CommandAsync(owner, "@recvchat=y", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanReceiveChat("x", objectId), "RlvRecvChatNotLifted", token);

                // Refused actions throw before anything is sent
                var refused = new List<string>();
                await ExpectRefusedAsync(refused, "fly", () => owner.Movement.SetFlyingAsync(true, token));
                await CommandAsync(owner, "@tploc=n,touchall=n,rez=n,setgroup=n,sendim=n", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanSetGroup() == false, "RlvSecondBatchNotApplied", token);
                var here = owner.Avatar.Location ?? throw new LiveCheckException("RlvLocationUnavailable");
                await ExpectRefusedAsync(refused, "tploc", () => owner.Teleport.ToRegionAsync(here.RegionHandle + 256, here.Position, System.Numerics.Vector3.UnitX, token));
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

                // Clothing changes reach a @notify listener. One clothing layer is taken off and added straight back, so
                // the outfit ends as it started.
                var clothing = worn.FirstOrDefault(item => item.WornOn is { } kind
                    && kind is not (LibFopSLop.Rlv.RlvWearableType.Shape or LibFopSLop.Rlv.RlvWearableType.Skin or LibFopSLop.Rlv.RlvWearableType.Hair or LibFopSLop.Rlv.RlvWearableType.Eyes));
                string? unwornNotice = null;
                string? wornNotice = null;
                if (clothing is not null)
                {
                    var kind = clothing.WornOn!.Value.ToString().ToLowerInvariant();
                    var listening = await QueryAsync(owner, chat, $"@notify:{ReplyChannel};worn=add", token);
                    Require(listening == $"/notify:{ReplyChannel};worn=add", "RlvWornListenerMismatch", listening);
                    try
                    {
                        await owner.Appearance.RemoveItemsAsync([clothing.Id], token);
                        unwornNotice = await ReadReplyAsync(chat, "unworn", token);
                    }
                    finally
                    {
                        await owner.Appearance.AddItemAsync(clothing.Id, false, token);
                    }

                    wornNotice = await ReadReplyAsync(chat, "worn", token);
                    Require(unwornNotice == $"/unworn legally {kind}" && wornNotice == $"/worn legally {kind}", "RlvWornNoticeMismatch", $"{unwornNotice} | {wornNotice}");
                    await CommandAsync(owner, $"@notify:{ReplyChannel};worn=rem", token);
                    await WaitAsync(() => owner.Rlv.Restrictions.GetRestrictionsByType(LibFopSLop.Rlv.RlvRestrictionType.Notify).Count == 0, "RlvWornListenerNotRemoved", token);
                }

                // Give to #RLV: a folder the script names "#RLV/~name" is put under #RLV once the user accepts it, and a
                // listener hears where it went. The folder is purged afterwards.
                using var offers = owner.Subscribe<InventoryOfferEvent>(64).BufferOnOverflow();
                await PurgeLeftoverRelayItemsAsync(owner, token);
                await PurgeGivenFoldersAsync(owner, token);
                var giveName = $"~{marker}";
                var giveListener = await QueryAsync(owner, chat, $"@notify:{ReplyChannel};inv_offer=add", token);
                Require(giveListener == $"/notify:{ReplyChannel};inv_offer=add", "RlvGiveListenerMismatch", giveListener);
                await owner.Chat.SendNearbyAsync($"#RLV/{giveName}", NearbyChatKind.Normal, GiveChannel, token);
                var giveOffer = await NextAsync(offers, offer => offer.Text.Contains(giveName, StringComparison.Ordinal), token);
                Require(giveOffer is not null, "RlvGiveToRlvOfferNotReceived", giveName);
                // The user takes a moment to answer; the RLV client files the offer meanwhile
                await Task.Delay(1000, token);
                var inventoryRoot = owner.Inventory.GetSkeleton()?.RootId ?? throw new LiveCheckException("RlvInventoryRootUnavailable");
                await owner.Inventory.RespondToOfferAsync(giveOffer!.TransactionId, inventoryRoot, token);
                var giveNotice = await ReadReplyAsync(chat, "accepted_in_rlv", token);
                var placedMap = await owner.Rlv.GetInventoryMapAsync(token);
                var placed = placedMap?.Root.Children.FirstOrDefault(folder => folder.Name == giveName);
                await PurgeGivenFoldersAsync(owner, token);

                Require(giveNotice == $"/accepted_in_rlv inv_offer {giveName}" && placed is not null, "RlvGiveToRlvMismatch", $"{giveNotice}; placed={placed is not null}");
                await CommandAsync(owner, $"@notify:{ReplyChannel};inv_offer=rem", token);
                await WaitAsync(() => owner.Rlv.Restrictions.GetRestrictionsByType(LibFopSLop.Rlv.RlvRestrictionType.Notify).Count == 0, "RlvGiveListenerNotRemoved", token);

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

                // Distance options: @recvim:<min> hides messages from residents closer than min; a range that holds the
                // peer lets them through
                await CommandAsync(owner, "@recvim:60=n", token);
                await WaitAsync(() => owner.Rlv.Restrictions.GetRestrictionsByType(LibFopSLop.Rlv.RlvRestrictionType.RecvIm).Count == 1, "RlvDistanceRestrictionNotApplied", token);
                await observer.Chat.SendDirectAsync(owner.Avatar.Id, $"{marker} near", token);
                var nearReply = await NextAsync(autoReplies, reply => reply.SenderId == owner.Avatar.Id, token);
                Require(nearReply is not null, "RlvNearMessageNotHidden", "no automatic reply under @recvim:60");
                await CommandAsync(owner, "@recvim:60=y,recvim:0;60=n", token);
                await WaitAsync(() => owner.Rlv.Restrictions.GetRestrictionsByType(LibFopSLop.Rlv.RlvRestrictionType.RecvIm) is { Count: 1 } now && now[0].Args.Count == 2, "RlvDistanceRangeNotApplied", token);
                await observer.Chat.SendDirectAsync(owner.Avatar.Id, $"{marker} in range", token);
                var rangeReply = await NextAsync(autoReplies, reply => reply.SenderId == owner.Avatar.Id, token, TimeSpan.FromSeconds(6));
                Require(rangeReply is null, "RlvInRangeMessageHidden", rangeReply?.Text ?? string.Empty);
                await CommandAsync(owner, "@recvim:0;60=y", token);
                await WaitAsync(() => owner.Rlv.Restrictions.GetRestrictionsByType(LibFopSLop.Rlv.RlvRestrictionType.RecvIm).Count == 0, "RlvDistanceRangeNotLifted", token);

                // IM queries: @stopim is answered while @startim forbids the sender; @list needs the user's consent
                // (the host answers) and comes back as instant messages
                using var listMessages = observer.Subscribe<InstantMessageReceivedEvent>(64).BufferOnOverflow();
                var listHost = new ListConsentHost();
                owner.Rlv.Host = listHost;
                await CommandAsync(owner, "@startim=n", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanStartIM(observer.Avatar.Id) == false, "RlvStartImNotApplied", token);
                await observer.Chat.SendDirectAsync(owner.Avatar.Id, "@stopim", token);
                var stopReply = await NextAsync(autoReplies, reply => reply.SenderId == owner.Avatar.Id, token);
                Require(stopReply?.Text == "*** Session has been ended for the other party", "RlvStopImNotAnswered", stopReply?.Text ?? "(no reply)");
                Require(listHost.EndedSessions.Contains(observer.Avatar.Id), "RlvStopImSessionNotEnded", string.Empty);
                owner.Rlv.AnswerInstantMessageQueries = true;
                await observer.Chat.SendDirectAsync(owner.Avatar.Id, "@list", token);
                var deniedReply = await NextAsync(autoReplies, reply => reply.SenderId == owner.Avatar.Id, token);
                Require(deniedReply?.Text.StartsWith("*** The other party respectfully", StringComparison.Ordinal) == true, "RlvListNotDenied", deniedReply?.Text ?? "(no reply)");
                listHost.Agree = true;
                await observer.Chat.SendDirectAsync(owner.Avatar.Id, "@list", token);
                var listReply = await NextAsync(listMessages, reply => reply.SenderId == owner.Avatar.Id && reply.Text.Contains("startim", StringComparison.Ordinal), token);
                Require(listReply is not null && listReply.Text.StartsWith("RestrainedLove viewer v", StringComparison.Ordinal), "RlvListNotSent", listReply?.Text ?? "(no list)");
                owner.Rlv.AnswerInstantMessageQueries = false;
                owner.Rlv.Host = null;
                await CommandAsync(owner, "@startim=y", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanStartIM(observer.Avatar.Id), "RlvStartImNotLifted", token);

                // Do Not Disturb answers only senders @recvim lets through: the RLV reply goes out instead
                var dndText = $"{marker} busy";
                await owner.Agent.SetDoNotDisturbAsync(true, dndText, token);
                try
                {
                    await CommandAsync(owner, "@recvim=n", token);
                    await WaitAsync(() => owner.Rlv.Restrictions.GetRestrictionsByType(LibFopSLop.Rlv.RlvRestrictionType.RecvIm).Count == 1, "RlvRecvImNotApplied", token);
                    await observer.Chat.SendDirectAsync(owner.Avatar.Id, $"{marker} while busy and blocked", token);
                    var blockedBusy = await NextAsync(autoReplies, reply => reply.SenderId == owner.Avatar.Id, token);
                    Require(blockedBusy?.Text.Contains("reading instant messages", StringComparison.Ordinal) == true, "RlvBusyBlockedNotAnswered", blockedBusy?.Text ?? "(no reply)");
                    var leakedBusy = await NextAsync(autoReplies, reply => reply.SenderId == owner.Avatar.Id, token, TimeSpan.FromSeconds(6));
                    Require(leakedBusy is null, "RlvBusyReplyLeaked", leakedBusy?.Text ?? string.Empty);
                    await CommandAsync(owner, "@recvim=y", token);
                    await WaitAsync(() => owner.Rlv.Restrictions.GetRestrictionsByType(LibFopSLop.Rlv.RlvRestrictionType.RecvIm).Count == 0, "RlvRecvImNotLifted", token);
                    await observer.Chat.SendDirectAsync(owner.Avatar.Id, $"{marker} while busy", token);
                    var busy = await NextAsync(autoReplies, reply => reply.SenderId == owner.Avatar.Id, token);
                    Require(busy?.Text == dndText, "RlvBusyReplyMissingAfterLift", busy?.Text ?? "(no reply)");
                }
                finally
                {
                    await owner.Agent.SetDoNotDisturbAsync(false, null, CancellationToken.None);
                }

                // @buy refuses paying an object and @pay paying a resident, before anything is sent. Both targets are
                // badcoder's own (the relay object, badcoder itself), so a failure could not move money away.
                await CommandAsync(owner, "@buy=n,pay=n", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanBuy() == false && owner.Rlv.Permissions.CanPay() == false, "RlvBuyPayNotApplied", token);
                await ExpectRefusedAsync(refused, "buy", () => owner.Money.PayObjectAsync(objectId, 1, string.Empty, token));
                await ExpectRefusedAsync(refused, "pay", () => owner.Money.GiveAsync(owner.Avatar.Id, 1, string.Empty, token));
                await CommandAsync(owner, "@buy=y,pay=y", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanBuy() && owner.Rlv.Permissions.CanPay(), "RlvBuyPayNotLifted", token);

                // A dialog answer on channel 0 is the avatar speaking: @sendchat drops it, and the peer hears nothing
                using var dialogs = owner.Subscribe<ScriptDialogRequestEvent>(16).BufferOnOverflow();
                var button = $"{marker}d";
                await CommandAsync(owner, "@sendchat=n", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanSendChat() == false, "RlvSendChatNotApplied", token);
                await owner.Chat.SendNearbyAsync(button, NearbyChatKind.Normal, DialogChannel, token);
                var blockedDialog = await NextAsync(dialogs, dialog => dialog.Request.Buttons.Contains(button), token);
                Require(blockedDialog is not null, "RlvDialogNotReceived", button);
                await ExpectRefusedAsync(refused, "sendchat", () => owner.Scripts.ReplyDialogAsync(blockedDialog!.Request.Id, 0, token));
                var leaked = await NextAsync(heard, line => line.SourceId == owner.Avatar.Id && line.Text == button, token, TimeSpan.FromSeconds(6));
                Require(leaked is null, "RlvDialogAnswerLeaked", leaked?.Text ?? string.Empty);
                await CommandAsync(owner, "@sendchat=y", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanSendChat(), "RlvSendChatNotLifted", token);
                await owner.Chat.SendNearbyAsync(button, NearbyChatKind.Normal, DialogChannel, token);
                var openDialog = await NextAsync(dialogs, dialog => dialog.Request.Buttons.Contains(button), token);
                Require(openDialog is not null, "RlvDialogNotReceivedAgain", button);
                await owner.Scripts.ReplyDialogAsync(openDialog!.Request.Id, 0, token);
                var answered = await NextAsync(heard, line => line.SourceId == owner.Avatar.Id && line.Text == button, token);
                Require(answered is not null, "RlvDialogAnswerNotHeard", button);

                // @acceptpermission grants take-controls and attach to the wearer's own rezzed object with no dialog;
                // under @tploc a teleport request has nothing left to ask and is answered with nothing
                await CommandAsync(owner, "@acceptpermission=add", token);
                await WaitAsync(() => owner.Rlv.Permissions.IsAutoAcceptPermissions(), "RlvAcceptPermissionNotApplied", token);
                await owner.Chat.SendNearbyAsync("36", NearbyChatKind.Normal, PermissionChannel, token);
                var accepted = await NextAsync(chat, line => line.Text.StartsWith("RLVPERM[", StringComparison.Ordinal), token);
                Require(accepted?.Text == "RLVPERM[36]", "RlvPermissionNotAccepted", accepted?.Text ?? "(no answer)");
                await CommandAsync(owner, "@tploc=n", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanTpLoc() == false, "RlvTpLocNotApplied", token);
                await owner.Chat.SendNearbyAsync("4096", NearbyChatKind.Normal, PermissionChannel, token);
                var teleportAnswer = await NextAsync(chat, line => line.Text.StartsWith("RLVPERM[", StringComparison.Ordinal), token);
                Require(teleportAnswer?.Text == "RLVPERM[0]", "RlvTeleportPermissionNotRefused", teleportAnswer?.Text ?? "(no answer)");
                await CommandAsync(owner, "@acceptpermission=rem,tploc=y", token);
                await WaitAsync(() => owner.Rlv.Permissions.IsAutoAcceptPermissions() == false && owner.Rlv.Permissions.CanTpLoc(), "RlvPermissionRulesNotLifted", token);

                // A group chat @recvim blocks is not joined: NopBot's group session reaches badcoder only once lifted
                var commonGroup = owner.Groups.Memberships.Select(group => group.GroupId)
                    .Intersect(observer.Groups.Memberships.Select(group => group.GroupId)).FirstOrDefault();
                Require(commonGroup != Guid.Empty, "RlvNoCommonGroup", string.Empty);
                using var groupInvitations = owner.Subscribe<ConferenceInvitationEvent>(16).BufferOnOverflow();
                await CommandAsync(owner, "@recvim=n", token);
                await WaitAsync(() => owner.Rlv.Restrictions.GetRestrictionsByType(LibFopSLop.Rlv.RlvRestrictionType.RecvIm).Count == 1, "RlvRecvImNotApplied", token);
                await observer.Groups.StartChatAsync(commonGroup, token);
                await observer.Groups.SendChatAsync(commonGroup, $"{marker} group while blocked", token);
                var blockedInvitation = await NextAsync(groupInvitations, invitation => invitation.ConferenceId == commonGroup, token, TimeSpan.FromSeconds(12));
                Require(blockedInvitation is null, "RlvGroupInvitationTaken", blockedInvitation?.InitialText ?? string.Empty);
                await CommandAsync(owner, "@recvim=y", token);
                await WaitAsync(() => owner.Rlv.Restrictions.GetRestrictionsByType(LibFopSLop.Rlv.RlvRestrictionType.RecvIm).Count == 0, "RlvRecvImNotLifted", token);
                await observer.Groups.SendChatAsync(commonGroup, $"{marker} group after lift", token);
                var openInvitation = await NextAsync(groupInvitations, invitation => invitation.ConferenceId == commonGroup, token, TimeSpan.FromSeconds(20));
                var groupInvitationText = openInvitation?.InitialText ?? "(none)";
                Require(openInvitation is not null, "RlvGroupInvitationNotTakenAfterLift", groupInvitationText);
                await observer.Groups.LeaveChatAsync(commonGroup, token);

                // @setgroup:<prefix>=force activates the group whose name starts with it; while @setgroup is held, an
                // active group changed from outside (here the client's own unenforced call) is put back
                var originalGroup = owner.Groups.ActiveGroup?.GroupId ?? Guid.Empty;
                var groupName = owner.Groups.Memberships.First(group => group.GroupId == commonGroup).Name;
                if (originalGroup == commonGroup)
                {
                    await owner.Groups.ActivateAsync(Guid.Empty, token);
                    await WaitAsync(() => (owner.Groups.ActiveGroup?.GroupId ?? Guid.Empty) == Guid.Empty, "RlvGroupNotCleared", token);
                }

                var groupPrefix = groupName[..Math.Max(3, groupName.Length - 3)].ToLowerInvariant();
                await CommandAsync(owner, $"@setgroup:{groupPrefix}=force", token);
                await WaitAsync(() => owner.Groups.ActiveGroup?.GroupId == commonGroup, "RlvSetGroupForceNotObserved", token);
                await CommandAsync(owner, "@setgroup=n", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanSetGroup() == false, "RlvSetGroupNotApplied", token);
                using var groupEvents = owner.Subscribe<ActiveGroupEvent>(32).BufferOnOverflow();
                owner.Rlv.EnforceRestrictions = false;
                try
                {
                    await owner.Groups.ActivateAsync(Guid.Empty, token);
                }
                finally
                {
                    owner.Rlv.EnforceRestrictions = true;
                }

                var clearedGroup = await NextAsync(groupEvents, change => change.GroupId == Guid.Empty, token);
                Require(clearedGroup is not null, "RlvOutsideGroupChangeNotSeen", string.Empty);
                var restoredGroup = await NextAsync(groupEvents, change => change.GroupId == commonGroup, token);
                Require(restoredGroup is not null, "RlvSetGroupNotRestored", owner.Groups.ActiveGroup?.GroupId.ToString() ?? "(none)");
                await CommandAsync(owner, "@setgroup=y", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanSetGroup(), "RlvSetGroupNotLifted", token);
                if (originalGroup != commonGroup)
                {
                    await owner.Groups.ActivateAsync(originalGroup, token);
                    await WaitAsync(() => (owner.Groups.ActiveGroup?.GroupId ?? Guid.Empty) == originalGroup, "RlvGroupNotRestoredAfterCheck", token);
                }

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

                // @tpto to a region by name, a few metres away: a local teleport, so @tploc held by someone else (the
                // peer stands in for a second object; it is in the scene, so the restriction is not collected) does not
                // stop it, while @tplocal does
                // A worn script may move the avatar on after a teleport (a skating HUD glides it 3 m)
                await WaitAtRestAsync(owner, token);
                var beforeRegionTp = owner.Avatar.Location ?? throw new LiveCheckException("RlvLocationUnavailable");
                var regionName = (await owner.Map.GetRegionByHandleAsync(beforeRegionTp.RegionHandle, token))?.Name ?? throw new LiveCheckException("RlvRegionNameUnavailable");
                var nearbyX = Math.Clamp(beforeRegionTp.Position.X + (beforeRegionTp.Position.X < 128f ? 5f : -5f), 4f, 250f);
                await owner.Rlv.ProcessCommandAsync("@tploc=n", observer.Avatar.Id, "peer", token);
                await owner.Rlv.ProcessCommandAsync("@tplocal:2=n", observer.Avatar.Id, "peer", token);
                var regionTeleport = string.Create(CultureInfo.InvariantCulture, $"{regionName}/{nearbyX:0.###}/{beforeRegionTp.Position.Y:0.###}/{beforeRegionTp.Position.Z:0.###}");
                await CommandAsync(owner, $"@tpto:{regionTeleport}=force", token);
                await Task.Delay(4000, token);
                Require(
                    owner.Avatar.Location is { } held && MathF.Abs(held.Position.X - beforeRegionTp.Position.X) < 1.5f,
                    "RlvRegionTpLocalNotApplied",
                    string.Create(CultureInfo.InvariantCulture, $"under @tplocal:2 from {beforeRegionTp.Position} to {owner.Avatar.Location?.Position}, asked for x {nearbyX}, limited {owner.Rlv.Permissions.CanTpLocal(out var limit)} {limit}"));
                await owner.Rlv.ProcessCommandAsync("@tplocal:2=y", observer.Avatar.Id, "peer", token);
                await CommandAsync(owner, $"@tpto:{regionTeleport}=force", token);
                await WaitAsync(() => owner.Avatar.Location is { } now && MathF.Abs(now.Position.X - nearbyX) < 2.5f, "RlvRegionTeleportNotObserved", token);
                await owner.Rlv.ProcessCommandAsync("@tploc=y", observer.Avatar.Id, "peer", token);

                // @jump (held by the relay; the client applies every holder's): the jump key does nothing on the ground;
                // once lifted the same jump leaves the ground. @alwaysrun refuses always-run, @sendgesture a gesture.
                await CommandAsync(owner, "@jump=n,alwaysrun=n,sendgesture=n", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanJump() == false && owner.Rlv.Permissions.CanSendGesture() == false, "RlvJumpNotApplied", token);
                var jumpBlockedRise = await MeasureJumpRiseAsync(owner, token);
                Require(jumpBlockedRise < 0.3f, "RlvJumpNotBlocked", jumpBlockedRise.ToString(CultureInfo.InvariantCulture));
                await ExpectRefusedAsync(refused, "alwaysrun", () => owner.Movement.SetRunningAsync(true, token));
                if (owner.Gestures.Active.FirstOrDefault() is { } activeGesture)
                {
                    await ExpectRefusedAsync(refused, "sendgesture", () => owner.Gestures.PlayAsync(activeGesture, false, token));
                }

                await CommandAsync(owner, "@jump=y,alwaysrun=y,sendgesture=y", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanJump(), "RlvJumpNotLifted", token);
                var jumpRise = await MeasureJumpRiseAsync(owner, token);
                Require(jumpRise >= 0.3f, "RlvJumpNotObservedAfterLift", jumpRise.ToString(CultureInfo.InvariantCulture));

                // @fly=force: the simulator reports the fly (or hover) animation, then stops it again. The relay's own
                // @fly=n from the first batch does not stop its own force command.
                await CommandAsync(owner, "@fly=force", token);
                await WaitAsync(() => IsFlying(owner), "RlvForceFlyNotObserved", token);
                await CommandAsync(owner, "@fly:false=force", token);
                await WaitAsync(() => IsFlying(owner) == false, "RlvForceFlyStopNotObserved", token);

                // @standtp: a forced sit on the relay records where the avatar stood; standing up teleports it back
                // there even under @tploc
                var standSpot = owner.Avatar.Location?.Position ?? throw new LiveCheckException("RlvLocationUnavailable");
                await CommandAsync(owner, "@standtp=n,tploc=n", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanStandTp() == false && owner.Rlv.Permissions.CanTpLoc() == false, "RlvStandTpNotApplied", token);
                await CommandAsync(owner, $"@sit:{objectId}=force", token);
                try
                {
                    await WaitAsync(() => owner.Avatar.Location is { } seated && System.Numerics.Vector3.Distance(seated.Position, standSpot) > 2.5f, "RlvForceSitNotObserved", token);
                }
                catch (LiveCheckException)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "rlv",
                        code = "RlvForceSitNotObserved",
                        standSpot = standSpot.ToString(),
                        now = owner.Avatar.Location?.Position.ToString(),
                        relay = owner.Objects.FindObserved(objectId)?.Position?.ToString() ?? "(unseen)",
                        failures,
                    }));
                    throw;
                }
                var seatReply = await QueryAsync(owner, chat, $"@getsitid={ReplyChannel}", token);
                Require(Guid.TryParse(seatReply, out var seatedOn) && seatedOn == objectId, "RlvForceSitWrongSeat", seatReply);
                await CommandAsync(owner, "@unsit=force", token);
                try
                {
                    await WaitAsync(() => owner.Avatar.Location is { } back && System.Numerics.Vector3.Distance(back.Position, standSpot) < 1.5f, "RlvStandTpNotObserved", token);
                }
                catch (LiveCheckException)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "rlv",
                        code = "RlvStandTpNotObserved",
                        standSpot = standSpot.ToString(),
                        now = owner.Avatar.Location?.Position.ToString(),
                        held = owner.Rlv.IsHeldInSeat,
                        failures,
                    }));
                    throw;
                }
                await CommandAsync(owner, "@standtp=y,tploc=y", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanStandTp() && owner.Rlv.Permissions.CanTpLoc(), "RlvStandTpNotLifted", token);

                await CommandAsync(owner, "@clear", token);
                await WaitAsync(() => owner.Rlv.Permissions.CanSendChat() && owner.Rlv.Permissions.CanFly(), "RlvClearNotApplied", token);
                // Nothing is left, so the answer is empty; the script still gets its listen event
                var cleared = await QueryAsync(owner, chat, $"@getstatus={ReplyChannel}", token);
                Require(cleared.Length == 0, "RlvStatusAfterClearMismatch", cleared);

                // The watchdog: the relay, worn and locked by its own @detach=n, detaches itself; the client puts it back.
                // This is the last step: the relay ends up in inventory and is deleted there.
                var gestureResult = await CheckFolderGestureAsync(owner, token);
                var reattachedItem = await CheckLockedAttachmentWatchdogAsync(owner, objectId, token);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "rlv",
                    code = "ScriptConfirmedRepliesRestrictionsAndForceCommands",
                    version,
                    versionNumber,
                    status,
                    notified,
                    sharedFolders = folders,
                    gestureResult,
                    outfit,
                    attachments,
                    outfitNames,
                    attachNames,
                    heightOffset,
                    adjustedOffset,
                    hoverRestoredTo = owner.Agent.HoverHeight,
                    seat,
                    peerHeard,
                    redirected,
                    objectChatShown = objectShown,
                    refused,
                    wornLayerChecked = layer?.Name,
                    clothingNotices = new[] { unwornNotice, wornNotice },
                    giveToRlvNotice = giveNotice,
                    groupInvitationAfterLift = groupInvitationText,
                    attachmentChecked = attached?.Name,
                    peerAutoReply = imReply?.Text,
                    peerOfferReply = offerReply?.Text,
                    peerSawDeclineDialog = declined is not null,
                    teleportedTo = owner.Avatar.Location?.Position.ToString(),
                    statusAfterClear = cleared,
                    reattachedRelay = reattachedItem,
                    actionFailures = failures,
                }));
            }
            finally
            {
                owner.Rlv.Enabled = false;
            }
        }

        /// <summary>Waits until the avatar has not moved for a second, at most ten.</summary>
        private static async Task WaitAtRestAsync(SecondLifeClient client, CancellationToken token)
        {
            for (var attempt = 0; attempt < 10; attempt++)
            {
                var before = client.Avatar.Location?.Position;
                await Task.Delay(1000, token);
                if (before is { } from && client.Avatar.Location is { } now && (now.Position - from).Length() < 0.05f)
                {
                    return;
                }
            }
        }

        private static bool IsGroundSitting(SecondLifeClient client)
        {
            return client.Animations.GetObserved()?.Animations.Any(animation =>
                animation.Id == new Guid("1c7600d6-661f-b87b-efe2-d7421eb93c86")
                || animation.Id == new Guid("1a2bd58e-87ff-0df8-0b4c-53e047b0bb6e")) == true;
        }

        private static bool IsFlying(SecondLifeClient client)
        {
            // ANIM_AGENT_FLY, ANIM_AGENT_HOVER, ANIM_AGENT_HOVER_UP, ANIM_AGENT_HOVER_DOWN, ANIM_AGENT_FLYSLOW
            Guid[] flying =
            [
                new("aec4610c-757f-bc4e-c092-c6e9caf18daf"),
                new("4ae8016b-31b9-03bb-c401-b1ea941db41d"),
                new("62c5de58-cb33-5743-3d07-9e4cd4352864"),
                new("20f063ea-8306-2562-0b07-5c853b37b31e"),
                new("2b5a38b2-5e00-3a97-a495-4c826bc443e6"),
            ];
            return client.Animations.GetObserved()?.Animations.Any(animation => flying.Contains(animation.Id)) == true;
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

        /// <summary>Jumps and returns how far the avatar rose above where it stood over the next two seconds.</summary>
        private static async Task<float> MeasureJumpRiseAsync(SecondLifeClient owner, CancellationToken token)
        {
            await Task.Delay(1000, token);
            var start = owner.Avatar.Location?.Position.Z ?? throw new LiveCheckException("RlvLocationUnavailable");
            await owner.Movement.JumpAsync(token);
            var highest = start;
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (DateTime.UtcNow < deadline)
            {
                highest = MathF.Max(highest, owner.Avatar.Location?.Position.Z ?? highest);
                await Task.Delay(50, token);
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "rlv-jump", start, highest, rise = highest - start }));
            return highest - start;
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

        /// <summary>
        /// Wears the relay, locks it with its own <c>@detach=n</c> and lets its script detach it: the client's watchdog
        /// must put it back on. Afterwards the relay, now an inventory item, is taken off and deleted.
        /// </summary>
        private static async Task<string> CheckLockedAttachmentWatchdogAsync(SecondLifeClient owner, Guid objectId, CancellationToken token)
        {
            var itemId = Guid.Empty;
            var outsideFolderId = Guid.Empty;
            // Rename on wear runs only while shared wear is off, as in the reference
            owner.Rlv.Service.Settings.SharedWear = false;
            try
            {
                // An object attached from the ground has no inventory item until it is detached, and the detach does
                // not name the new one, so the relay is copied into inventory and worn from there
                // The copy goes into a fresh #RLV/~rlvwear... folder (purged with the given folders), so wearing it also
                // exercises rename on wear: the modifiable copy gains " (tail tip)"
                var skeleton = owner.Inventory.GetSkeleton() ?? throw new LiveCheckException("RlvInventoryUnavailable");
                var rootContents = await owner.Inventory.FetchFolderAsync(skeleton.RootId, InventorySource.Personal, token);
                var sharedRoot = rootContents.Folders.FirstOrDefault(folder => folder.Name == "#RLV")?.Id ?? throw new LiveCheckException("RlvSharedRootUnavailable");
                var wearFolder = await owner.Inventory.CreateFolderAsync(sharedRoot, $"~rlvwear{Guid.NewGuid():N}"[..16], token);
                var copy = await owner.Objects.TakeCopyAsync(objectId, wearFolder.Id, token);
                itemId = copy.Id;
                var originalName = copy.Name;
                await owner.Objects.DeleteAsync(objectId, token);
                await WaitAsync(() => owner.Objects.FindObserved(objectId) is null, "RlvRelayOriginalNotRemoved", token);
                await owner.Appearance.AttachItemAsync(itemId, AttachmentPoint.TailTip, true, token);
                await WaitAsync(() => FindWornByItem(owner, itemId) is not null, "RlvRelayNotWorn", token);
                var wornId = FindWornByItem(owner, itemId)!.Id;
                var renamedTo = originalName;
                var renameDeadline = DateTime.UtcNow.AddSeconds(30);
                while (renamedTo == originalName)
                {
                    if (DateTime.UtcNow > renameDeadline)
                    {
                        var map = await owner.Rlv.GetInventoryMapAsync(token);
                        var direct = await owner.Inventory.FetchFolderAsync(wearFolder.Id, InventorySource.Personal, token);
                        var deep = await owner.Inventory.FetchFolderAsync(sharedRoot, InventorySource.Personal, 50, token);
                        var details = await owner.Inventory.FetchItemDetailsAsync(itemId, InventorySource.Personal, token);
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "rlv-wait",
                            code = "RlvRenameOnWearNotObserved",
                            inShared = map?.Items.ContainsKey(itemId),
                            entries = map?.GetItemsById(itemId).Select(entry => new { entry.Name, folder = entry.Folder?.Name, entry.IsLink, entry.AttachedTo }).ToList(),
                            details.Item.AssetType,
                            details.OwnerMask,
                            wornItem = FindWornByItem(owner, itemId)?.AttachmentItemId,
                            mapRoot = map?.Root.Id,
                            sharedRoot,
                            wearFolder = wearFolder.Id,
                            folders = map?.Folders.Values.Select(folder => folder.Name).ToList(),
                            itemParent = details.Item.ParentId,
                            directItems = direct.Items.Select(entry => entry.Name).ToList(),
                            deepHasItem = deep.Items.Any(entry => entry.Id == itemId),
                            deepItems = deep.Items.Count,
                            deepFolders = deep.Folders.Count,
                        }));
                        throw new LiveCheckException("RlvRenameOnWearNotObserved");
                    }

                    await Task.Delay(1000, token);
                    renamedTo = (await owner.Inventory.FetchItemDetailsAsync(itemId, InventorySource.Personal, token)).Item.Name;
                }

                Require(renamedTo == $"{originalName} (tail tip)", "RlvRenamedWrongly", renamedTo);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "rlv-rename", originalName, renamedTo }));

                // Force commands on the shared folder (a stand-in sender: the relay cannot re-attach itself).
                // @detachall:<folder>=force takes it off; @attach:<folder>=force puts it back on the point its new
                // name carries, without the viewer naming one.
                // The library links an object worn from inventory into the outfit once it arrives, as the viewer does
                await WaitForOutfitLinkAsync(owner, itemId, true, "RlvAttachmentNotLinkedInOutfit", token);
                var folderSender = Guid.NewGuid();
                Require(await owner.Rlv.ProcessCommandAsync($"@detachall:{wearFolder.Name}=force", folderSender, "folder check"), "RlvFolderDetachRejected", wearFolder.Name);
                await WaitAsync(() => FindWornByItem(owner, itemId) is null, "RlvFolderDetachNotObserved", token);
                await WaitForOutfitLinkAsync(owner, itemId, false, "RlvDetachedAttachmentStillLinked", token);
                Require(await owner.Rlv.ProcessCommandAsync($"@attach:{wearFolder.Name}=force", folderSender, "folder check"), "RlvFolderAttachRejected", wearFolder.Name);
                await WaitAsync(() => FindWornByItem(owner, itemId) is not null, "RlvFolderAttachNotObserved", token);
                await WaitForOutfitLinkAsync(owner, itemId, true, "RlvFolderAttachmentNotLinked", token);
                var folderWorn = FindWornByItem(owner, itemId)!;
                var folderPoint = folderWorn.AttachmentState is { } folderState ? AttachmentStateCodec.Decode(folderState) : (AttachmentPoint?)null;
                Require(folderPoint == AttachmentPoint.TailTip, "RlvFolderAttachWrongPoint", folderPoint?.ToString() ?? "none");
                wornId = folderWorn.Id;
                // One line that takes the folder off and puts it back on leaves the worn item alone (the reference
                // collects a line's wear and removal; the later wear cancels the removal)
                Require(await owner.Rlv.ProcessCommandAsync($"@detachall:{wearFolder.Name}=force,attach:{wearFolder.Name}=force", folderSender, "folder check"), "RlvLineRejected", wearFolder.Name);
                await Task.Delay(8000, token);
                Require(FindWornByItem(owner, itemId)?.Id == wornId, "RlvLineReattachedOrDetached", FindWornByItem(owner, itemId)?.Id.ToString() ?? "none");
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "rlv-line-batch", kept = true }));
                // Detaching by object (ObjectDetach) drops the link too; wearing it again links it again
                await owner.Objects.DetachAttachmentsAsync([wornId], token);
                await WaitAsync(() => FindWornByItem(owner, itemId) is null, "RlvObjectDetachNotObserved", token);
                await WaitForOutfitLinkAsync(owner, itemId, false, "RlvObjectDetachStillLinked", token);
                await owner.Appearance.AttachItemAsync(itemId, AttachmentPoint.TailTip, true, token);
                await WaitAsync(() => FindWornByItem(owner, itemId) is not null, "RlvRewearNotObserved", token);
                await WaitForOutfitLinkAsync(owner, itemId, true, "RlvRewearNotLinked", token);
                wornId = FindWornByItem(owner, itemId)!.Id;

                // A folder link in #RLV to a folder outside it: force commands on the link's folder reach the linked
                // folder's items (folded in, as the reference does)
                var objectsFolder = skeleton.Folders.FirstOrDefault(folder => folder.PreferredType == 6)?.Id ?? throw new LiveCheckException("RlvObjectsFolderUnavailable");
                var outside = await owner.Inventory.CreateFolderAsync(objectsFolder, $"LibFopSLop rlv link {Guid.NewGuid():N}"[..29], token);
                outsideFolderId = outside.Id;
                var linkHolder = await owner.Inventory.CreateFolderAsync(sharedRoot, $"~rlvlink{Guid.NewGuid():N}"[..16], token);
                await owner.Inventory.MoveItemAsync(itemId, outside.Id, token);
                await owner.Inventory.CreateFolderLinkAsync(linkHolder.Id, outside.Id, token);
                owner.Rlv.InvalidateInventory();
                Require(await owner.Rlv.ProcessCommandAsync($"@detachall:{linkHolder.Name}=force", folderSender, "folder check"), "RlvLinkedDetachRejected", linkHolder.Name);
                await WaitAsync(() => FindWornByItem(owner, itemId) is null, "RlvLinkedDetachNotObserved", token);
                Require(await owner.Rlv.ProcessCommandAsync($"@attach:{linkHolder.Name}=force", folderSender, "folder check"), "RlvLinkedAttachRejected", linkHolder.Name);
                await WaitAsync(() => FindWornByItem(owner, itemId) is not null, "RlvLinkedAttachNotObserved", token);
                var linkedWorn = FindWornByItem(owner, itemId)!;
                var linkedPoint = linkedWorn.AttachmentState is { } linkedState ? AttachmentStateCodec.Decode(linkedState) : (AttachmentPoint?)null;
                Require(linkedPoint == AttachmentPoint.TailTip, "RlvLinkedAttachWrongPoint", linkedPoint?.ToString() ?? "none");
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "rlv-folder-link", holder = linkHolder.Name, reattachedOn = linkedPoint?.ToString() }));
                // "nostrip" on the linked folder (the target's folder) keeps the item on through the link
                await owner.Inventory.RenameFolderAsync(outside.Id, outside.Name + " nostrip", token);
                owner.Rlv.InvalidateInventory();
                Require(await owner.Rlv.ProcessCommandAsync($"@detachall:{linkHolder.Name}=force", folderSender, "folder check"), "RlvNostripDetachRejected", linkHolder.Name);
                await Task.Delay(8000, token);
                Require(FindWornByItem(owner, itemId) is not null, "RlvNostripTargetDetached", linkHolder.Name);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "rlv-nostrip-target", kept = true }));
                await owner.Inventory.MoveItemAsync(itemId, wearFolder.Id, token);
                owner.Rlv.InvalidateInventory();
                wornId = linkedWorn.Id;
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "rlv-folder-wear", folder = wearFolder.Name, detached = true, reattachedOn = folderPoint?.ToString() }));
                // The worn copy's script keeps its listens; its relay channel is the same
                // A just re-attached relay's script may not be listening yet, so the lock is sent again until it holds
                var lockDeadline = DateTime.UtcNow.AddSeconds(30);
                while (owner.Rlv.Permissions.CanDetach(null, wornId, null, false, null, null) == true)
                {
                    if (DateTime.UtcNow > lockDeadline)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "rlv-wait",
                            code = "RlvRelayLockNotApplied",
                            wornId,
                            nowWorn = FindWornByItem(owner, itemId)?.Id,
                            restrictions = owner.Rlv.Restrictions.FindRestrictions().Select(entry => $"{entry.Behavior}:{entry.Sender}").ToList(),
                        }));
                        throw new LiveCheckException("RlvRelayLockNotApplied");
                    }

                    await CommandAsync(owner, "@detach=n", token);
                    await Task.Delay(3000, token);
                }
                // The watchdog notes which attachments are locked once a second
                await WaitAsync(() => owner.Rlv.LockedAttachmentIds.Contains(wornId), "RlvLockNotNoted", token);
                await owner.Chat.SendNearbyAsync("detach", NearbyChatKind.Normal, DetachChannel, token);
                await WaitAsync(() => owner.Objects.FindObserved(wornId) is null, "RlvRelayDidNotDetach", token);
                await WaitAsync(() => owner.Rlv.PendingReattachItemIds.Contains(itemId), "RlvReattachNotQueued", token);
                var deadline = DateTime.UtcNow.AddSeconds(60);
                while (FindWornByItem(owner, itemId) is null)
                {
                    if (DateTime.UtcNow > deadline)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new { kind = "rlv-wait", code = "RlvLockedAttachmentNotReattached", state = s_diagnose?.Invoke() }));
                        throw new LiveCheckException("RlvLockedAttachmentNotReattached");
                    }

                    await Task.Delay(500, token);
                }

                await WaitAsync(() => owner.Rlv.PendingReattachItemIds.Contains(itemId) == false, "RlvReattachStillPending", token);
                return FindWornByItem(owner, itemId)!.Id.ToString();
            }
            finally
            {
                owner.Rlv.Service.Settings.SharedWear = true;
                // The relay must not be left worn or in the inventory, whatever happened above
                owner.Rlv.Enabled = false;
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                if (itemId != Guid.Empty)
                {
                    if (FindWornByItem(owner, itemId) is not null)
                    {
                        await owner.Objects.DetachAttachmentIntoInventoryAsync(itemId, cleanup.Token);
                        while (FindWornByItem(owner, itemId) is not null)
                        {
                            await Task.Delay(500, cleanup.Token);
                        }
                    }

                    // No outfit link may outlive the item: badcoder's outfit is persistent
                    try
                    {
                        await WaitForOutfitLinkAsync(owner, itemId, false, "RlvCleanupLinkRemains", cleanup.Token);
                    }
                    catch (LiveCheckException)
                    {
                        await owner.Appearance.RemoveItemsAsync([itemId], cleanup.Token);
                    }

                    var skeleton = owner.Inventory.GetSkeleton() ?? throw new LiveCheckException("RlvInventoryUnavailable");
                    var trash = skeleton.Folders.FirstOrDefault(folder => folder.PreferredType == 14)?.Id ?? throw new LiveCheckException("RlvTrashUnavailable");
                    await owner.Inventory.TrashItemAsync(itemId, cleanup.Token);
                    while ((await owner.Inventory.FetchItemDetailsAsync(itemId, InventorySource.Personal, cleanup.Token)).Item.ParentId != trash)
                    {
                        await Task.Delay(1000, cleanup.Token);
                    }

                    await owner.Inventory.DeleteTrashedItemAsync(itemId, cleanup.Token);
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "rlv-cleanup", itemId, result = "RelayItemDeleted" }));
                }

                // The empty ~rlvwear... and ~rlvlink... folders under #RLV, and the folder outside it
                await PurgeGivenFoldersAsync(owner, cleanup.Token);
                if (outsideFolderId != Guid.Empty)
                {
                    var trashFolder = owner.Inventory.GetSkeleton()?.Folders.FirstOrDefault(folder => folder.PreferredType == 14)?.Id ?? throw new LiveCheckException("RlvTrashUnavailable");
                    await owner.Inventory.MoveFolderAsync(outsideFolderId, trashFolder, true, cleanup.Token);
                    while ((await owner.Inventory.FetchFolderAsync(outsideFolderId, InventorySource.Personal, cleanup.Token)).Folder.ParentId != trashFolder)
                    {
                        await Task.Delay(500, cleanup.Token);
                    }

                    await owner.Inventory.DeleteTrashedFolderAsync(outsideFolderId, cleanup.Token);
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "rlv-cleanup", folderId = outsideFolderId, result = "LinkTargetPurged" }));
                }
            }
        }

        /// <summary>
        /// A gesture in a scratch <c>#RLV/~rlvgest...</c> folder: <c>@attach</c> on the folder activates it (outfit link
        /// and the client's active set), <c>@detachall</c> deactivates it. The gesture and folder are deleted after.
        /// </summary>
        private static async Task<string> CheckFolderGestureAsync(SecondLifeClient owner, CancellationToken token)
        {
            var skeleton = owner.Inventory.GetSkeleton() ?? throw new LiveCheckException("RlvInventoryUnavailable");
            var rootContents = await owner.Inventory.FetchFolderAsync(skeleton.RootId, InventorySource.Personal, token);
            var sharedRoot = rootContents.Folders.FirstOrDefault(folder => folder.Name == "#RLV")?.Id ?? throw new LiveCheckException("RlvSharedRootUnavailable");
            var folder = await owner.Inventory.CreateFolderAsync(sharedRoot, $"~rlvgest{Guid.NewGuid():N}"[..16], token);
            var gestureId = Guid.Empty;
            try
            {
                var gesture = await owner.Inventory.CreateGestureAsync(folder.Id, "LibFopSLop rlv gesture", cancellationToken: token);
                gestureId = gesture.Id;
                owner.Rlv.InvalidateInventory();
                var sender = Guid.NewGuid();
                Require(await owner.Rlv.ProcessCommandAsync($"@attach:{folder.Name}=force", sender, "gesture check"), "RlvGestureAttachRejected", folder.Name);
                await WaitForOutfitLinkAsync(owner, gestureId, true, "RlvGestureNotActivated", token);
                await WaitAsync(() => owner.Gestures.Active.Any(active => active.ItemId == gesture.Id), "RlvGestureNotLoaded", token);
                Require(await owner.Rlv.ProcessCommandAsync($"@detachall:{folder.Name}=force", sender, "gesture check"), "RlvGestureDetachRejected", folder.Name);
                await WaitForOutfitLinkAsync(owner, gestureId, false, "RlvGestureNotDeactivated", token);
                await WaitAsync(() => owner.Gestures.Active.Any(active => active.ItemId == gesture.Id) == false, "RlvGestureStillLoaded", token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "rlv-gesture", folder = folder.Name, activated = true, deactivated = true }));
                return "ActivatedAndDeactivated";
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                if (gestureId != Guid.Empty && (await owner.Appearance.FetchCurrentOutfitAsync(cleanup.Token)).Links.Any(link => link.TargetId == gestureId))
                {
                    await owner.Appearance.SetGestureActiveAsync(gestureId, false, cleanup.Token);
                }

                await PurgeGivenFoldersAsync(owner, cleanup.Token);
            }
        }

        private static async Task WaitForOutfitLinkAsync(SecondLifeClient owner, Guid itemId, bool linked, string code, CancellationToken token)
        {
            var deadline = DateTime.UtcNow.AddSeconds(40);
            while ((await owner.Appearance.FetchCurrentOutfitAsync(token)).Links.Any(link => link.TargetId == itemId) != linked)
            {
                if (DateTime.UtcNow > deadline)
                {
                    throw new LiveCheckException(code);
                }

                await Task.Delay(1000, token);
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "rlv-cof", itemId, linked }));
        }

        /// <summary>
        /// Deletes relay items a failed watchdog step left in the Objects folder or the inventory root: object items
        /// named exactly <c>LibFopSLop live</c> and 32 hex digits, which only the live object checks create. Trash is
        /// not scanned: the object checks delete their objects there, and those belong to the account's history.
        /// </summary>
        private static async Task PurgeLeftoverRelayItemsAsync(SecondLifeClient owner, CancellationToken token)
        {
            var skeleton = owner.Inventory.GetSkeleton() ?? throw new LiveCheckException("RlvInventoryUnavailable");
            var trash = skeleton.Folders.FirstOrDefault(folder => folder.PreferredType == 14)?.Id ?? throw new LiveCheckException("RlvTrashUnavailable");
            var objects = skeleton.Folders.FirstOrDefault(folder => folder.PreferredType == 6)?.Id;
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "rlv-cleanup", root = skeleton.RootId, objects, trash }));
            var places = new[] { skeleton.RootId, objects ?? Guid.Empty }.Where(id => id != Guid.Empty && id != trash).Distinct();
            foreach (var place in places)
            {
                var contents = await owner.Inventory.FetchFolderAsync(place, InventorySource.Personal, token);
                foreach (var item in contents.Items.Where(IsRelayItem))
                {
                    string result;
                    try
                    {
                        {
                            await owner.Inventory.TrashItemAsync(item.Id, token);
                            var deadline = DateTime.UtcNow.AddSeconds(30);
                            while ((await owner.Inventory.FetchItemDetailsAsync(item.Id, InventorySource.Personal, token)).Item.ParentId != trash)
                            {
                                if (DateTime.UtcNow > deadline)
                                {
                                    throw new LiveCheckException("RlvRelayItemNotTrashed");
                                }

                                await Task.Delay(1000, token);
                            }
                        }

                        await owner.Inventory.DeleteTrashedItemAsync(item.Id, token);
                        result = "Purged";
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        result = $"{error.GetType().Name}: {error.Message}";
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "rlv-cleanup", itemId = item.Id, item.Name, folder = place, item.AssetType, item.InventoryType, result }));
                }
            }
        }

        private static bool IsRelayItem(InventoryItem item)
        {
            const string Prefix = "LibFopSLop live ";
            return item.Name.StartsWith(Prefix, StringComparison.Ordinal)
                && item.Name.Length == Prefix.Length + 32
                && item.Name[Prefix.Length..].All(Uri.IsHexDigit)
                && item.AssetType is null or 6;
        }

        private static WorldObjectSnapshot? FindWornByItem(SecondLifeClient owner, Guid itemId)
        {
            return owner.Objects.GetObserved().FirstOrDefault(found => found.AttachmentItemId == itemId && found.ParentLocalId != 0);
        }

        /// <summary>
        /// Purges the folders the give-to-#RLV step leaves: <c>~rlv...</c> under <c>#RLV</c> or in Trash, and any still
        /// named <c>#RLV/~rlv...</c> where they were delivered. badcoder's inventory is persistent.
        /// </summary>
        private static async Task PurgeGivenFoldersAsync(SecondLifeClient owner, CancellationToken token)
        {
            // The server's view, not the local tree: a folder move is not reflected there right away
            var skeleton = owner.Inventory.GetSkeleton() ?? throw new LiveCheckException("RlvInventoryUnavailable");
            var trash = skeleton.Folders.FirstOrDefault(folder => folder.PreferredType == 14)?.Id ?? throw new LiveCheckException("RlvTrashUnavailable");
            var root = await owner.Inventory.FetchFolderAsync(skeleton.RootId, InventorySource.Personal, token);
            var shared = root.Folders.FirstOrDefault(folder => folder.Name == "#RLV")?.Id;
            var candidates = root.Folders.Where(folder => folder.Name.StartsWith("#RLV/~rlv", StringComparison.Ordinal)).ToList();
            foreach (var parent in new[] { shared, trash })
            {
                if (parent is { } id)
                {
                    var contents = await owner.Inventory.FetchFolderAsync(id, InventorySource.Personal, token);
                    candidates.AddRange(contents.Folders.Where(folder => folder.Name.StartsWith("~rlv", StringComparison.Ordinal)));
                }
            }

            foreach (var folder in candidates)
            {
                if (folder.ParentId != trash)
                {
                    await owner.Inventory.MoveFolderAsync(folder.Id, trash, true, token);
                    var deadline = DateTime.UtcNow.AddSeconds(30);
                    while ((await owner.Inventory.FetchFolderAsync(folder.Id, InventorySource.Personal, token)).Folder.ParentId != trash)
                    {
                        if (DateTime.UtcNow > deadline)
                        {
                            throw new LiveCheckException("RlvGivenFolderNotTrashed");
                        }

                        await Task.Delay(500, token);
                    }
                }

                await owner.Inventory.DeleteTrashedFolderAsync(folder.Id, token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "rlv-cleanup", folderId = folder.Id, name = folder.Name, result = "Purged" }));
            }
        }

        /// <summary>A host that answers the @list consent prompt as told and records conversations @stopim ended.</summary>
        private sealed class ListConsentHost : IRlvHost
        {
            public bool Agree { get; set; }

            public List<Guid> EndedSessions { get; } = [];

            public bool? IsSitting => null;

            public Task<bool> ConfirmRestrictionListAsync(Guid requester, string requesterName, string command, CancellationToken cancellationToken)
            {
                return Task.FromResult(Agree);
            }

            public void InstantMessageSessionEnded(Guid agentId)
            {
                EndedSessions.Add(agentId);
            }
        }

        /// <summary>What a timed-out wait prints about the restricted avatar.</summary>
        private static Func<object>? s_diagnose;

        private static async Task WaitAsync(Func<bool> condition, string code, CancellationToken token)
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (condition() == false)
            {
                if (DateTime.UtcNow > deadline)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "rlv-wait", code, state = s_diagnose?.Invoke() }));
                    throw new LiveCheckException(code);
                }

                await Task.Delay(250, token);
            }
        }
    }
}
