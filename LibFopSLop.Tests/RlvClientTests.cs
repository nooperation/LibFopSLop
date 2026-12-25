using LibFopSLop.Client;
using LibFopSLop.Rlv;

namespace LibFopSLop.Tests;

public sealed class RlvClientTests
{
    private static readonly Guid Root = new("10000000-0000-4000-8000-000000000001");
    private static readonly Guid Outfits = new("10000000-0000-4000-8000-000000000002");
    private static readonly Guid Cuffs = new("10000000-0000-4000-8000-000000000003");
    private static readonly Guid Outside = new("10000000-0000-4000-8000-000000000009");
    private static readonly Guid Shirt = new("20000000-0000-4000-8000-000000000001");
    private static readonly Guid Collar = new("20000000-0000-4000-8000-000000000002");
    private static readonly Guid Pants = new("20000000-0000-4000-8000-000000000003");
    private static readonly Guid Hair = new("20000000-0000-4000-8000-000000000004");
    private static readonly Guid Hud = new("20000000-0000-4000-8000-000000000005");
    private static readonly Guid CollarObject = new("30000000-0000-4000-8000-000000000001");
    private static readonly Guid HudObject = new("30000000-0000-4000-8000-000000000002");

    [Fact]
    public void SharedTreeKeepsItsFoldersAndMarksWhatIsWorn()
    {
        var map = BuildMap();

        Assert.Equal(Root, map.Root.Id);
        Assert.Equal("#RLV", map.Root.Name);
        var outfits = Assert.Single(map.Root.Children);
        Assert.Equal("Outfits", outfits.Name);
        var cuffs = Assert.Single(outfits.Children);
        Assert.Equal("Cuffs", cuffs.Name);

        var shirt = Assert.Single(map.GetItemsById(Shirt));
        Assert.Equal(RlvWearableType.Shirt, shirt.WornOn);
        Assert.Equal(Outfits, shirt.FolderId);

        var pants = Assert.Single(map.GetItemsById(Pants));
        Assert.Null(pants.WornOn);

        var collar = Assert.Single(map.GetItemsByPrimId(CollarObject));
        Assert.Equal(Collar, collar.Id);
        Assert.Equal(RlvAttachmentPoint.Neck, collar.AttachedTo);
        Assert.Equal(Cuffs, collar.FolderId);
    }

    [Fact]
    public void WornItemsOutsideTheSharedFolderAreExternal()
    {
        var map = BuildMap();

        var hair = Assert.Single(map.GetItemsById(Hair));
        Assert.Null(hair.Folder);
        Assert.Equal(RlvWearableType.Hair, hair.WornOn);

        // An attachment the outfit folder does not list yet is still something a lock can hold
        var hud = Assert.Single(map.GetItemsByPrimId(HudObject));
        Assert.Null(hud.Folder);
        Assert.Equal(RlvAttachmentPoint.HUDCenter, hud.AttachedTo);
        Assert.True(map.ExternalItems.ContainsKey(Hair));
        Assert.True(map.ExternalItems.ContainsKey(Hud));
    }

    [Fact]
    public void AnAccountWithoutTheSharedFolderStillSeesWhatIsWorn()
    {
        var outfit = Contents(Folder(Outside, Guid.Empty, "Current Outfit"), [], [], [LinkTo(Wearable(Hair, Outside, "Hair", 13, 2))]);

        var map = RlvInventoryMapBuilder.Build(null, outfit, []);

        Assert.Equal(RlvInventoryMapBuilder.MissingSharedFolderId, map.Root.Id);
        Assert.Empty(map.Root.Children);
        Assert.Equal(RlvWearableType.Hair, Assert.Single(map.GetItemsById(Hair)).WornOn);
    }

    [Theory]
    [InlineData(AttachmentPoint.Chest, RlvAttachmentPoint.Chest)]
    [InlineData(AttachmentPoint.Skull, RlvAttachmentPoint.Skull)]
    [InlineData(AttachmentPoint.HudCenter2, RlvAttachmentPoint.HUDCenter2)]
    [InlineData(AttachmentPoint.HudBottomRight, RlvAttachmentPoint.HUDBottomRight)]
    public void AttachmentPointsKeepTheirNumbers(AttachmentPoint client, RlvAttachmentPoint rlv)
    {
        Assert.Equal(rlv, RlvInventoryMapBuilder.ToRlvPoint(client));
        Assert.Equal(client, RlvInventoryMapBuilder.ToClientPoint(rlv));
        Assert.Equal((int)client, (int)rlv);
    }

    [Theory]
    [InlineData("short", 10, "short")]
    [InlineData("exactly-10", 10, "exactly-10")]
    [InlineData("one more than", 10, "one more t")]
    // Two-byte and four-byte characters are never cut in the middle
    [InlineData("aaaaaaaaaé", 10, "aaaaaaaaa")]
    [InlineData("aaaaaaaéz", 10, "aaaaaaaéz")]
    [InlineData("aaaaaaa😀z", 10, "aaaaaaa")]
    [InlineData("", 10, "")]
    public void RepliesAreCutToWholeCharactersWithinTheByteLimit(string text, int limit, string expected)
    {
        Assert.Equal(expected, ChatClient.TruncateUtf8(text, limit));
    }

    [Theory]
    [InlineData("bad", "Bad Coders")]
    [InlineData("bad coders", "Bad Coders")]
    [InlineData("BAD COD", "Bad Coders")]
    [InlineData("sand", "Sandbox Two")]
    [InlineData("sandbox", "Sandbox")]
    [InlineData("nothing", null)]
    public void SetGroupMatchesNamesByPrefixWithExactMatchesWinning(string prefix, string? expected)
    {
        // An exact match wins; among partial matches the last one does (the reference's order)
        string[] names = ["Bad Coders", "Sandbox One", "Sandbox", "Sandbox Two"];
        Assert.Equal(expected, RlvClient.MatchByPrefix(names, name => name, prefix));
    }

    [Fact]
    public async Task RecvChatFiltersObjectsButNotOwnerSayOrRegionSayTo()
    {
        await using var client = new SecondLifeClient();
        client.Rlv.Enabled = true;
        Assert.True(await client.Rlv.ProcessCommandAsync("@recvchat=n,recvemote=n", Guid.NewGuid(), "Collar"));
        var objectId = Guid.NewGuid();

        NearbyChatEvent Chat(ChatSource source, NearbyChatKind kind, string text) =>
            new("Thing", objectId, Guid.NewGuid(), source, kind, ChatAudibility.Fully, text, default);

        Assert.Equal("...", client.Rlv.FilterIncomingChat(Chat(ChatSource.Object, NearbyChatKind.Normal, "hello there")));
        Assert.Equal("/me ...", client.Rlv.FilterIncomingChat(Chat(ChatSource.Object, NearbyChatKind.Normal, "/me waves")));
        Assert.Equal("hello there", client.Rlv.FilterIncomingChat(Chat(ChatSource.Object, NearbyChatKind.Owner, "hello there")));
        Assert.Equal("hello there", client.Rlv.FilterIncomingChat(Chat(ChatSource.Object, NearbyChatKind.Direct, "hello there")));
        Assert.Equal("...", client.Rlv.FilterIncomingChat(Chat(ChatSource.Agent, NearbyChatKind.Normal, "hello there")));
        client.Rlv.Enabled = false;
    }

    [Fact]
    public async Task InstantMessageQueriesAreRecognisedAsTheReferenceDoes()
    {
        await using var client = new SecondLifeClient();
        var resident = Guid.NewGuid();
        client.Rlv.Enabled = true;

        // Off by default: nothing is a query, not even @stopim while starting IMs is allowed
        Assert.False(client.Rlv.IsInstantMessageQuery("@version", resident));
        Assert.False(client.Rlv.IsInstantMessageQuery("@stopim", resident));

        // @stopim from a resident @startim forbids is always answered
        Assert.True(await client.Rlv.ProcessCommandAsync("@startim=n", Guid.NewGuid(), "Collar"));
        Assert.True(client.Rlv.IsInstantMessageQuery("@stopim", resident));

        client.Rlv.AnswerInstantMessageQueries = true;
        Assert.True(client.Rlv.IsInstantMessageQuery("@list", resident));
        Assert.True(client.Rlv.IsInstantMessageQuery("@except", resident));
        Assert.True(client.Rlv.IsInstantMessageQuery("@version", resident));
        // Exact text only, as in the reference
        Assert.False(client.Rlv.IsInstantMessageQuery("@LIST", resident));
        Assert.False(client.Rlv.IsInstantMessageQuery("@list please", resident));
        Assert.False(client.Rlv.IsInstantMessageQuery("hello", resident));
        client.Rlv.Enabled = false;
        Assert.False(client.Rlv.IsInstantMessageQuery("@list", resident));
    }

    [Fact]
    public async Task RestrictionListIsFormattedPerObjectWithExceptionsApart()
    {
        await using var client = new SecondLifeClient();
        client.Rlv.Enabled = true;
        var friend = Guid.NewGuid();
        Assert.True(await client.Rlv.ProcessCommandAsync($"@sendim=n,sendim:{friend}=add,tploc=n", Guid.NewGuid(), "Collar"));
        Assert.True(await client.Rlv.ProcessCommandAsync("@fly=n", Guid.NewGuid(), "Cuffs"));

        var list = RlvClient.FormatRestrictionList(client.Rlv.Restrictions.FindRestrictions(), exceptionsOnly: false);
        Assert.StartsWith("RestrainedLove viewer v", list, StringComparison.Ordinal);
        Assert.Contains("\nCollar:\n  -> sendim\n  -> tploc\n", list, StringComparison.Ordinal);
        Assert.Contains("\nCuffs:\n  -> fly\n", list, StringComparison.Ordinal);
        Assert.DoesNotContain(friend.ToString(), list, StringComparison.Ordinal);

        var exceptions = RlvClient.FormatRestrictionList(client.Rlv.Restrictions.FindRestrictions(), exceptionsOnly: true);
        Assert.Contains($"\nCollar:\n  -> sendim:{friend}\n", exceptions, StringComparison.Ordinal);
        Assert.DoesNotContain("Cuffs", exceptions, StringComparison.Ordinal);
        client.Rlv.Enabled = false;
    }

    [Fact]
    public async Task AutoResponsesAndTypingFollowRecvImAndRedirChat()
    {
        await using var client = new SecondLifeClient();
        var friend = Guid.NewGuid();
        var stranger = Guid.NewGuid();
        Assert.True(client.Rlv.PermitsAutoResponse(stranger));
        client.Rlv.Enabled = true;
        Assert.True(client.Rlv.PermitsTypingStart());

        var collar = Guid.NewGuid();
        Assert.True(await client.Rlv.ProcessCommandAsync($"@recvim=n,recvim:{friend}=add,redirchat:5=add", collar, "Collar"));
        Assert.False(client.Rlv.PermitsAutoResponse(stranger));
        Assert.True(client.Rlv.PermitsAutoResponse(friend));
        Assert.False(client.Rlv.PermitsTypingStart());
        client.Rlv.Service.Settings.ShowRedirectedChatTyping = true;
        Assert.True(client.Rlv.PermitsTypingStart());
        client.Rlv.Enabled = false;
        Assert.True(client.Rlv.PermitsAutoResponse(stranger));
    }

    [Fact]
    public async Task ClicksPassThroughNamedObjectsOnlyWhenTheUserChoseIt()
    {
        await using var client = new SecondLifeClient();
        client.Rlv.Enabled = true;
        var door = Guid.NewGuid();
        var collar = Guid.NewGuid();
        Assert.True(await client.Rlv.ProcessCommandAsync($"@touchthis:{door}=add", collar, "Collar"));
        Assert.False(client.Rlv.PassesClicksThrough(door));

        client.Rlv.Service.Settings.TouchThisIgnoresClicks = true;
        Assert.True(client.Rlv.PassesClicksThrough(door));
        Assert.False(client.Rlv.PassesClicksThrough(Guid.NewGuid()));

        // The blocked object asks to be touched after all
        Assert.True(await client.Rlv.ProcessCommandAsync("@touchme=n", door, "Door"));
        Assert.False(client.Rlv.PassesClicksThrough(door));
        client.Rlv.Enabled = false;
    }

    [Fact]
    public async Task DialogAnswersOnChannelZeroAreBlockedBySendChat()
    {
        await using var client = new SecondLifeClient();
        client.Rlv.Enabled = true;
        ScriptDialogRequest Dialog(int channel) => new(
            Guid.NewGuid(), Guid.NewGuid(), "Some", "Owner", "Thing", "Pick", channel, Guid.Empty, ["Yes"], [], DateTimeOffset.MaxValue);

        Assert.False(client.Rlv.IsDialogReplyBlocked(Dialog(0)));
        Assert.True(await client.Rlv.ProcessCommandAsync("@sendchat=n", Guid.NewGuid(), "Gag"));
        Assert.True(client.Rlv.IsDialogReplyBlocked(Dialog(0)));
        Assert.False(client.Rlv.IsDialogReplyBlocked(Dialog(-1234)));
        client.Rlv.Enabled = false;
    }

    [Fact]
    public async Task BlockedObjectsMayOnlyRemoveAndClear()
    {
        await using var client = new SecondLifeClient();
        client.Rlv.Enabled = true;
        var experience = Guid.NewGuid();
        Assert.True(await client.Rlv.ProcessCommandAsync("@tploc=n", experience, "Trap"));
        client.Rlv.BlockObject(experience, "Trap");

        Assert.False(await client.Rlv.ProcessCommandAsync("@fly=n", experience, "Trap"));
        Assert.False(await client.Rlv.ProcessCommandAsync("@unsit=force", experience, "Trap"));
        Assert.False(await client.Rlv.ProcessCommandAsync("@version=2222", experience, "Trap"));
        Assert.True(client.Rlv.Permissions.CanFly());
        Assert.True(await client.Rlv.ProcessCommandAsync("@tploc=y", experience, "Trap"));
        Assert.True(client.Rlv.Permissions.CanTpLoc());
        Assert.True(await client.Rlv.ProcessCommandAsync("@clear", experience, "Trap"));
        Assert.True(await client.Rlv.ProcessCommandAsync("@fly=n", Guid.NewGuid(), "Collar"));
        Assert.Equal([experience], client.Rlv.BlockedObjectIds);
        client.Rlv.Enabled = false;
    }

    [Fact]
    public async Task ScriptPermissionRequestsAreFilteredAndAnsweredAsTheReferenceDoes()
    {
        await using var client = new SecondLifeClient();
        ScriptPermissionRequest Request(ScriptPermissions requested) => new(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Thing", "Some Owner", requested, Guid.Empty, DateTimeOffset.MaxValue);
        var teleport = Request(ScriptPermissions.Teleport | ScriptPermissions.TriggerAnimation);
        Assert.Equal(ScriptPermissions.None, client.Rlv.BlockedScriptPermissions(teleport));
        client.Rlv.Enabled = true;
        var collar = Guid.NewGuid();

        Assert.True(await client.Rlv.ProcessCommandAsync("@tploc=n", collar, "Collar"));
        Assert.Equal(ScriptPermissions.Teleport, client.Rlv.BlockedScriptPermissions(teleport));
        Assert.Null(client.Rlv.AutomaticScriptPermissionAnswer(teleport, out _));
        Assert.Equal(ScriptPermissions.None, client.Rlv.AutomaticScriptPermissionAnswer(Request(ScriptPermissions.Teleport), out _));

        Assert.True(await client.Rlv.ProcessCommandAsync("@addattach=n", collar, "Collar"));
        Assert.Equal(ScriptPermissions.Attach, client.Rlv.BlockedScriptPermissions(Request(ScriptPermissions.Attach | ScriptPermissions.TakeControls)));

        Assert.True(await client.Rlv.ProcessCommandAsync("@clear", collar, "Collar"));
        Assert.True(await client.Rlv.ProcessCommandAsync("@denypermission=n", collar, "Collar"));
        Assert.Equal(ScriptPermissions.None, client.Rlv.AutomaticScriptPermissionAnswer(Request(ScriptPermissions.Attach | ScriptPermissions.TakeControls), out _));
        Assert.Null(client.Rlv.AutomaticScriptPermissionAnswer(Request(ScriptPermissions.TakeControls | ScriptPermissions.TriggerAnimation), out _));
        // The dialog for what is left cannot grant what @denypermission refuses
        Assert.Equal(
            ScriptPermissions.Attach | ScriptPermissions.TakeControls,
            client.Rlv.BlockedScriptPermissions(Request(ScriptPermissions.Attach | ScriptPermissions.TakeControls | ScriptPermissions.TriggerAnimation)));

        // With no object to check ownership against, @acceptpermission leaves the dialog to the user
        Assert.True(await client.Rlv.ProcessCommandAsync("@clear", collar, "Collar"));
        Assert.True(await client.Rlv.ProcessCommandAsync("@acceptpermission=add", collar, "Collar"));
        Assert.Null(client.Rlv.AutomaticScriptPermissionAnswer(Request(ScriptPermissions.TakeControls), out _));
        client.Rlv.Enabled = false;
    }

    [Fact]
    public void LockedAttachmentsArePutBackAfterFifteenSecondsThenEveryThirty()
    {
        var detached = DateTimeOffset.UnixEpoch;
        var collar = new RlvClient.PendingReattach(new RlvWornAttachment(Collar, CollarObject, AttachmentPoint.Neck), detached);
        var hud = new RlvClient.PendingReattach(new RlvWornAttachment(Hud, HudObject, AttachmentPoint.HudCenter), detached);
        List<RlvClient.PendingReattach> pending = [collar, hud];

        (List<RlvClient.PendingReattach> Back, List<RlvClient.PendingReattach> Due) Plan(double seconds, params Guid[] worn)
        {
            var back = new List<RlvClient.PendingReattach>();
            var due = new List<RlvClient.PendingReattach>();
            RlvClient.PlanReattach(pending, worn.ToHashSet(), detached.AddSeconds(seconds), back, due);
            return (back, due);
        }

        // The simulator gets time to save the object first
        Assert.Empty(Plan(14).Due);
        Assert.Equal([collar, hud], Plan(15).Due);
        Assert.Empty(Plan(30).Due);
        // The collar came back: it is reported and no longer asked for; the HUD is asked for again after 30 s
        var (back, due) = Plan(45, Collar);
        Assert.Equal([collar], back);
        Assert.Equal([hud], due);
        Assert.Equal([hud], pending);

        // Five attempts in all, then the item is given up once the last one has gone unanswered
        foreach (var seconds in new[] { 75.0, 105, 135 })
        {
            Assert.Equal([hud], Plan(seconds).Due);
        }

        Assert.Empty(Plan(150).Due);
        Assert.Equal(5, hud.Attempts);
        Assert.Empty(Plan(165).Due);
        Assert.Empty(pending);
    }

    [Fact]
    public void RedirectedChatSplitsAtSpacesWithinTheByteLimit()
    {
        Assert.Equal(["one two", "three"], ChatClient.SplitUtf8("one two three", 9, ' '));
        Assert.Equal(["abcdefgh", "ij"], ChatClient.SplitUtf8("abcdefghij", 8, ' '));
        Assert.Equal(["short"], ChatClient.SplitUtf8("short", 1023, ' '));
        var words = string.Join(' ', Enumerable.Repeat("w\u00e9rd", 400));
        var parts = ChatClient.SplitUtf8(words, 1023, ' ');
        Assert.All(parts, part => Assert.True(System.Text.Encoding.UTF8.GetByteCount(part) <= 1023));
        Assert.Equal(words, string.Join(' ', parts));
    }

    [Fact]
    public void LongListsAreSplitAtLineBreaks()
    {
        var lines = Enumerable.Range(0, 100).Select(index => $"  -> restriction number {index:000}").ToList();
        var parts = RlvClient.SplitForInstantMessage(string.Join("\n", lines), 200).ToList();
        Assert.All(parts, part => Assert.True(System.Text.Encoding.UTF8.GetByteCount(part) <= 200));
        Assert.Equal(lines, parts.SelectMany(part => part.Split('\n')).ToList());

        var single = RlvClient.SplitForInstantMessage(new string('x', 450), 200).ToList();
        Assert.Equal(new[] { 200, 200, 50 }, single.Select(part => part.Length));
    }

    [Theory]
    [InlineData("'#RLV/~cuffs'  ( http://slurl.com/secondlife/Ahern/1/2/3 )", "#RLV/~cuffs", 2)]
    [InlineData("'#RLV/~outfits/dress'  ( http://slurl.com/secondlife/Ahern/1/2/3 )", "#RLV/~outfits/dress", 3)]
    [InlineData("'#RLV/~a/b/c'  ( http://slurl.com/secondlife/Ahern/1/2/3 )", "#RLV/~a/b/c", 4)]
    [InlineData("'#RLV/~a/b/c/d'  ( http://slurl.com/secondlife/Ahern/1/2/3 )", null, 0)]
    [InlineData("'#RLV/outfits/~dress'  ( http://slurl.com/secondlife/Ahern/1/2/3 )", null, 0)]
    [InlineData("'#RLV/cuffs'  ( http://slurl.com/secondlife/Ahern/1/2/3 )", null, 0)]
    [InlineData("'Cuffs'  ( http://slurl.com/secondlife/Ahern/1/2/3 )", null, 0)]
    public void GiveToRlvOffersAreRecognisedByName(string text, string? name, int parts)
    {
        var offer = new InventoryOfferEvent(Guid.NewGuid(), "Vendor", Guid.NewGuid(), InventoryOfferSource.Object, 8, null, text);
        var recognised = RlvClient.TryParseGiveToRlvOffer(offer, out var parsedName, out var path);
        Assert.Equal(name is not null, recognised);
        if (name is not null)
        {
            Assert.Equal(name, parsedName);
            Assert.Equal(parts, path.Length);
        }

        // Only folders count, and an object's name is quoted
        Assert.False(RlvClient.TryParseGiveToRlvOffer(offer with { AssetType = 6 }, out _, out _));
        Assert.False(RlvClient.TryParseGiveToRlvOffer(offer with { Source = InventoryOfferSource.Resident }, out _, out _));
    }

    [Fact]
    public async Task SetGroupChangesAreThrottledWithOneExtraForTheHolder()
    {
        await using var client = new SecondLifeClient();
        var holder = Guid.NewGuid();
        var other = Guid.NewGuid();
        client.Rlv.Enabled = true;
        Assert.True(await client.Rlv.ProcessCommandAsync("@setgroup=n", holder, "Collar"));

        Assert.True(client.Rlv.TryTakeGroupChange(other));
        Assert.False(client.Rlv.TryTakeGroupChange(other));
        // The object holding @setgroup gets one more change inside the minute, once
        Assert.True(client.Rlv.TryTakeGroupChange(holder));
        Assert.False(client.Rlv.TryTakeGroupChange(holder));
        client.Rlv.Enabled = false;
    }

    [Fact]
    public void WornSharedItemsAreRenamedAsTheReferenceDoes()
    {
        var root = new RlvSharedFolder(Guid.NewGuid(), "#RLV");
        var cuffs = root.AddChild(Guid.NewGuid(), "Cuffs");
        var plain = cuffs.AddItem(Guid.NewGuid(), "Left cuff", false, RlvAttachmentPoint.LeftHand, null, null, null);
        var named = cuffs.AddItem(Guid.NewGuid(), "Right cuff (right hand)", false, RlvAttachmentPoint.RightHand, null, null, null);
        var link = cuffs.AddItem(Guid.NewGuid(), "Link", true, RlvAttachmentPoint.Chest, null, null, null);
        var pointFolder = root.AddChild(Guid.NewGuid(), ".(skull)");
        var inPointFolder = pointFolder.AddItem(Guid.NewGuid(), "Hat", false, RlvAttachmentPoint.Skull, null, null, null);
        var loose = root.AddItem(Guid.NewGuid(), "Loose", false, RlvAttachmentPoint.Chest, null, null, null);
        var newFolder = cuffs.AddChild(Guid.NewGuid(), "New Folder");
        var alone = newFolder.AddItem(Guid.NewGuid(), "Collar", false, RlvAttachmentPoint.Neck, null, null, null);

        // A modifiable item gets the point appended, cut to fit 63 characters
        Assert.Equal(new RlvClient.RenameOnWearPlan(RlvClient.RenameOnWearKind.RenameItem, plain.Id, "Left cuff (left hand)"),
            RlvClient.PlanRenameOnWear(plain, RlvAttachmentPoint.LeftHand, true, root));
        var longItem = cuffs.AddItem(Guid.NewGuid(), new string('x', 70), false, RlvAttachmentPoint.Chest, null, null, null);
        var longPlan = RlvClient.PlanRenameOnWear(longItem, RlvAttachmentPoint.Chest, true, root)!;
        Assert.Equal(63, longPlan.Name.Length);
        Assert.EndsWith(" (chest)", longPlan.Name);
        // A point already in the item or folder name, a link, or no point: nothing
        Assert.Null(RlvClient.PlanRenameOnWear(named, RlvAttachmentPoint.RightHand, true, root));
        Assert.Null(RlvClient.PlanRenameOnWear(inPointFolder, RlvAttachmentPoint.Skull, true, root));
        Assert.Null(RlvClient.PlanRenameOnWear(link, RlvAttachmentPoint.Chest, true, root));
        Assert.Null(RlvClient.PlanRenameOnWear(plain, RlvAttachmentPoint.Default, true, root));
        // No modify: a lone object in a "New Folder" below the first level renames the folder; otherwise a point folder
        // is made; straight under #RLV nothing happens
        Assert.Equal(new RlvClient.RenameOnWearPlan(RlvClient.RenameOnWearKind.RenameFolder, newFolder.Id, ".(neck)"),
            RlvClient.PlanRenameOnWear(alone, RlvAttachmentPoint.Neck, false, root));
        Assert.Equal(new RlvClient.RenameOnWearPlan(RlvClient.RenameOnWearKind.CreateFolder, cuffs.Id, ".(left hand)"),
            RlvClient.PlanRenameOnWear(plain, RlvAttachmentPoint.LeftHand, false, root));
        Assert.Null(RlvClient.PlanRenameOnWear(loose, RlvAttachmentPoint.Chest, false, root));
    }

    [Fact]
    public async Task DeleteTakeAndReturnNeedAnEditableObject()
    {
        await using var client = new SecondLifeClient();
        var sender = Guid.NewGuid();
        var objectId = Guid.NewGuid();
        client.Rlv.Enabled = true;
        Assert.True(client.Rlv.CanDeleteOrReturn(objectId));
        Assert.True(await client.Rlv.ProcessCommandAsync("@edit=n", sender, "Collar"));

        // rlvCanDeleteOrReturn starts with RlvActions::canEdit; take copy only cares about the seat
        Assert.False(client.Rlv.CanDeleteOrReturn(objectId));
        Assert.True(client.Rlv.CanTakeCopy(objectId));
        Assert.Equal("edit", Assert.Throws<RlvRestrictedException>(() => { _ = client.Objects.DeleteAsync(objectId); }).Behaviour);
        Assert.Equal("edit", Assert.Throws<RlvRestrictedException>(() => { _ = client.Objects.DeRezAsync([objectId], ObjectDeRezDestination.TakeIntoAgentInventory); }).Behaviour);
        Assert.Equal("edit", Assert.Throws<RlvRestrictedException>(() => { _ = client.Objects.DeRezAsync([objectId], ObjectDeRezDestination.ReturnToOwner); }).Behaviour);
        Assert.Throws<InvalidOperationException>(() => { _ = client.Objects.DeRezAsync([objectId], ObjectDeRezDestination.AcquireToAgentInventory); });
        Assert.True(await client.Rlv.ProcessCommandAsync($"@edit:{objectId}=add", sender, "Collar"));
        Assert.True(client.Rlv.CanDeleteOrReturn(objectId));
    }

    [Fact]
    public async Task ShareRefusesGivingInventoryExceptToExceptions()
    {
        await using var client = new SecondLifeClient();
        var sender = Guid.NewGuid();
        var friend = Guid.NewGuid();
        var stranger = Guid.NewGuid();
        client.Rlv.Enabled = true;
        Assert.True(await client.Rlv.ProcessCommandAsync($"@share=n,share:{friend}=add", sender, "Collar"));

        Assert.False(client.Rlv.CanShare(stranger));
        Assert.True(client.Rlv.CanShare(friend));
        Assert.Equal("share", Assert.Throws<RlvRestrictedException>(() => { _ = client.Inventory.OfferItemAsync(stranger, Guid.NewGuid()); }).Behaviour);
        Assert.Equal("share", Assert.Throws<RlvRestrictedException>(() => { _ = client.Inventory.OfferFolderAsync(stranger, Guid.NewGuid()); }).Behaviour);
        // The exception passes the RLV check and reaches the (absent) session instead
        Assert.Throws<InvalidOperationException>(() => { _ = client.Inventory.OfferItemAsync(friend, Guid.NewGuid()); });
    }

    [Fact]
    public async Task MovementRestrictionsFollowTheReference()
    {
        await using var client = new SecondLifeClient();
        var sender = Guid.NewGuid();
        client.Rlv.Enabled = true;
        Assert.Equal(MovementControls.Forward | MovementControls.Up, client.Rlv.FilterMovementControls(MovementControls.Forward | MovementControls.Up));
        Assert.True(await client.Rlv.ProcessCommandAsync("@jump=n,alwaysrun=n,sendgesture=n", sender, "Collar"));

        // @jump: the up control is dropped while not flying (no session here, so not flying); the rest stays
        Assert.Equal(MovementControls.Forward, client.Rlv.FilterMovementControls(MovementControls.Forward | MovementControls.Up));
        Assert.Equal(MovementControls.Down, client.Rlv.FilterMovementControls(MovementControls.Down));
        // @alwaysrun refuses always-run but not the temporary run, and never refuses walking
        Assert.Equal("alwaysrun", Assert.Throws<RlvRestrictedException>(() => { _ = client.Movement.SetRunningAsync(true); }).Behaviour);
        Assert.Throws<InvalidOperationException>(() => { _ = client.Movement.SetRunningAsync(true, temporary: true); });
        Assert.Throws<InvalidOperationException>(() => { _ = client.Movement.SetRunningAsync(false); });
        Assert.True(await client.Rlv.ProcessCommandAsync("@alwaysrun=y,temprun=n", sender, "Collar"));
        Assert.Equal("temprun", Assert.Throws<RlvRestrictedException>(() => { _ = client.Movement.SetRunningAsync(true, temporary: true); }).Behaviour);
        // @sendgesture: no gesture plays
        var gesture = new ActiveGesture(Guid.NewGuid(), Guid.NewGuid(), "Wave", "/wave", string.Empty, 0, 0, []);
        Assert.Equal("sendgesture", (await Assert.ThrowsAsync<RlvRestrictedException>(() => client.Gestures.PlayAsync(gesture))).Behaviour);
        client.Rlv.Enabled = false;
    }

    [Fact]
    public async Task RestrictionsAreNotEnforcedWhileRlvIsOff()
    {
        await using var client = new SecondLifeClient();

        // The guards sit in front of the session lookup, so a refused call would throw RlvRestrictedException
        // here and an allowed one fails for want of a connection
        Assert.False(client.Rlv.Enabled);
        Assert.Throws<InvalidOperationException>(() => { _ = client.Movement.StandAsync(); });
        Assert.Null(client.Rlv.PreviewNearbyChat("Hello", NearbyChatKind.Normal));
        Assert.True(client.Rlv.CanTouch(Guid.NewGuid()));
        Assert.True(client.Rlv.CanSitOn(Guid.NewGuid()));
    }

    [Fact]
    public async Task EnabledRlvRefusesWhatTheRestrictionsForbidBeforeAnythingIsSent()
    {
        await using var client = new SecondLifeClient();
        var sender = Guid.NewGuid();
        var refused = new List<string>();
        client.Rlv.ActionBlocked += (behaviour, _) => refused.Add(behaviour);
        client.Rlv.Enabled = true;
        Assert.True(await client.Rlv.ProcessCommandAsync("@fly=n,tploc=n,tplm=n,rez=n,setgroup=n,sendim=n,sit=n,touchall=n", sender, "Collar"));

        Assert.Equal("fly", Assert.Throws<RlvRestrictedException>(() => { _ = client.Movement.SetFlyingAsync(true); }).Behaviour);
        // Asking is not trying: only a refused action is announced
        Assert.False(client.Rlv.CanSitOn(Guid.NewGuid()));
        Assert.Equal(["fly"], refused);
        Assert.Equal("tploc", Assert.Throws<RlvRestrictedException>(() => { _ = client.Teleport.ToRegionAsync(1099511628032000UL, new(128, 128, 30), System.Numerics.Vector3.UnitX); }).Behaviour);
        Assert.Equal("tplm", Assert.Throws<RlvRestrictedException>(() => { _ = client.Teleport.ToLandmarkAsync(Guid.NewGuid()); }).Behaviour);
        // The teleport home has an empty landmark id and is shut once both kinds of teleport are
        Assert.Equal("tplm", Assert.Throws<RlvRestrictedException>(() => { _ = client.Teleport.ToLandmarkAsync(Guid.Empty); }).Behaviour);
        Assert.Equal("rez", Assert.Throws<RlvRestrictedException>(() => { _ = client.Objects.CreateAsync(new ObjectCreation(new(128, 128, 30))); }).Behaviour);
        Assert.Equal("setgroup", Assert.Throws<RlvRestrictedException>(() => { _ = client.Groups.ActivateAsync(Guid.NewGuid()); }).Behaviour);
        Assert.Equal("sendim", Assert.Throws<RlvRestrictedException>(() => { _ = client.Chat.SendDirectAsync(Guid.NewGuid(), "hello"); }).Behaviour);
        Assert.Equal("sit", Assert.Throws<RlvRestrictedException>(() => { _ = client.Movement.SitOnGroundAsync(); }).Behaviour);
        Assert.Equal("touch", Assert.Throws<RlvRestrictedException>(() => { _ = client.Objects.RequestTouchAsync(Guid.NewGuid()); }).Behaviour);

        // Stopping to fly is never refused, and turning enforcement off hands the decisions to the application
        Assert.IsNotType<RlvRestrictedException>(Record.Exception(() => { _ = client.Movement.SetFlyingAsync(false); }));
        client.Rlv.EnforceRestrictions = false;
        Assert.IsNotType<RlvRestrictedException>(Record.Exception(() => { _ = client.Movement.SetFlyingAsync(true); }));
        Assert.False(client.Rlv.Permissions.CanFly());
    }

    [Fact]
    public async Task NearbyChatPreviewFollowsTheChatRestrictions()
    {
        await using var client = new SecondLifeClient();
        client.Rlv.Enabled = true;
        await client.Rlv.ProcessCommandAsync("@sendchat=n,chatshout=n,redirchat:77=add", Guid.NewGuid(), "Gag");

        var chat = client.Rlv.PreviewNearbyChat("Hello there", NearbyChatKind.Shout);
        Assert.NotNull(chat);
        Assert.False(chat.Send);
        Assert.Equal([77], chat.RedirectChannels);
        Assert.Equal(RlvChatVolume.Normal, chat.Volume);

        // Out-of-character text is neither redirected nor replaced
        var aside = client.Rlv.PreviewNearbyChat("((brb))", NearbyChatKind.Normal);
        Assert.NotNull(aside);
        Assert.True(aside.Send);
        Assert.Equal("((brb))", aside.Text);

        // A script channel is not public chat
        var channel = client.Rlv.PreviewNearbyChat("menu", NearbyChatKind.Normal, 5);
        Assert.NotNull(channel);
        Assert.True(channel.Send);
        Assert.Equal("menu", channel.Text);
    }

    [Fact]
    public async Task TurningRlvOffDropsEveryRestriction()
    {
        await using var client = new SecondLifeClient();
        client.Rlv.Enabled = true;
        await client.Rlv.ProcessCommandAsync("@fly=n", Guid.NewGuid(), "Collar");
        Assert.False(client.Rlv.Permissions.CanFly());

        client.Rlv.Enabled = false;

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (client.Rlv.Permissions.CanFly() == false && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.True(client.Rlv.Permissions.CanFly());
        Assert.IsNotType<RlvRestrictedException>(Record.Exception(() => { _ = client.Movement.SetFlyingAsync(true); }));
    }

    [Fact]
    public async Task TeleportOffersFollowTheLureRestrictions()
    {
        await using var client = new SecondLifeClient();
        var friend = Guid.NewGuid();
        var stranger = Guid.NewGuid();
        client.Rlv.Enabled = true;
        await client.Rlv.ProcessCommandAsync($"@tplure=n,tplure:{friend}=add,accepttp:{friend}=add", Guid.NewGuid(), "Collar");

        Assert.Equal(RlvTeleportHandling.Refused, client.Rlv.GetTeleportHandling(Offer(stranger)));
        Assert.Equal(RlvTeleportHandling.Accepted, client.Rlv.GetTeleportHandling(Offer(friend)));

        client.Rlv.Enabled = false;
        Assert.Equal(RlvTeleportHandling.None, client.Rlv.GetTeleportHandling(Offer(stranger)));
    }

    [Fact]
    public void FolderLinksFoldTheirTargetsItemsForForceWear()
    {
        var bundle = Guid.NewGuid();
        var elsewhere = Guid.NewGuid();
        var gloves = new InventoryItem(Guid.NewGuid(), elsewhere, "Gloves (left hand)", string.Empty, 6, 6, 0);
        var socks = Wearable(Guid.NewGuid(), elsewhere, "Socks", 5, 7);
        var tree = Contents(
            Folder(Root, Guid.Empty, "#RLV"),
            [Folder(bundle, Root, "Bundle")],
            [],
            [new InventoryLink(Guid.NewGuid(), bundle, "Elsewhere", string.Empty, elsewhere, true, null, null)]);
        var linked = new Dictionary<Guid, InventoryContents>
        {
            [elsewhere] = Contents(Folder(elsewhere, Guid.NewGuid(), "Elsewhere"), [], [gloves, socks], []),
        };
        RlvWornAttachment[] attachments = [new(gloves.Id, Guid.NewGuid(), AttachmentPoint.LeftHand)];

        var map = RlvInventoryMapBuilder.Build(tree, null, attachments, linked);

        Assert.True(map.TryGetFolderFromPath("Bundle", false, out var folder));
        // The queries do not see the folded items; force wear and removal do
        Assert.Empty(folder.Items);
        Assert.Equal(["Gloves (left hand)", "Socks"], folder.FoldedItems.Select(item => item.Name).Order().ToArray());
        Assert.Equal(RlvAttachmentPoint.LeftHand, folder.FoldedItems.Single(item => item.Id == gloves.Id).AttachedTo);
        Assert.Equal(RlvWearableType.Socks, folder.FoldedItems.Single(item => item.Id == socks.Id).WearableType);
        Assert.All(folder.FoldedItems, item => Assert.True(item.IsLink));
    }

    [Fact]
    public void LinkTargetsCountNostripInTheirOwnNameAndFolders()
    {
        var plain = Folder(Guid.NewGuid(), Guid.NewGuid(), "Bags");
        var keep = Folder(Guid.NewGuid(), Guid.NewGuid(), "Keep (nostrip)");
        var point = Folder(Guid.NewGuid(), keep.Id, ".(left hand)");
        var folders = new[] { plain, keep, point }.ToDictionary(folder => folder.Id);

        Assert.False(RlvInventoryMapBuilder.IsTargetNoStrip(Wearable(Guid.NewGuid(), plain.Id, "Bag", 6, 0), folders));
        Assert.True(RlvInventoryMapBuilder.IsTargetNoStrip(Wearable(Guid.NewGuid(), plain.Id, "Bag nostrip", 6, 0), folders));
        Assert.True(RlvInventoryMapBuilder.IsTargetNoStrip(Wearable(Guid.NewGuid(), keep.Id, "Bag", 6, 0), folders));
        // A folded .(point) folder is climbed past to its parent
        Assert.True(RlvInventoryMapBuilder.IsTargetNoStrip(Wearable(Guid.NewGuid(), point.Id, "Glove", 6, 0), folders));
        Assert.False(RlvInventoryMapBuilder.IsTargetNoStrip(Wearable(Guid.NewGuid(), Guid.NewGuid(), "Unknown folder", 6, 0), folders));
    }

    private static TeleportMessageEvent Offer(Guid sender)
    {
        return new TeleportMessageEvent(sender, "Someone", Guid.NewGuid(), TeleportMessageKind.Offer, "Join me");
    }

    private static InventoryMap BuildMap()
    {
        var shirt = Wearable(Shirt, Outfits, "Shirt", 5, 4);
        var pants = Wearable(Pants, Outfits, "Pants", 5, 5);
        var collar = new InventoryItem(Collar, Cuffs, "Collar (neck)", string.Empty, 6, 6, 0);
        var hair = Wearable(Hair, Outside, "Hair", 13, 2);
        var tree = Contents(
            Folder(Root, Guid.Empty, "#RLV"),
            // The child arrives before its parent, as a recursive fetch can return them
            [Folder(Cuffs, Outfits, "Cuffs"), Folder(Outfits, Root, "Outfits")],
            [shirt, pants, collar],
            []);
        var outfit = Contents(Folder(Outside, Guid.Empty, "Current Outfit"), [], [], [LinkTo(shirt), LinkTo(collar), LinkTo(hair)]);
        RlvWornAttachment[] attachments =
        [
            new(Collar, CollarObject, AttachmentPoint.Neck),
            new(Hud, HudObject, AttachmentPoint.HudCenter),
        ];
        return RlvInventoryMapBuilder.Build(tree, outfit, attachments);
    }

    private static InventoryFolder Folder(Guid id, Guid parent, string name)
    {
        return new InventoryFolder(id, parent, name, -1, 1);
    }

    private static InventoryItem Wearable(Guid id, Guid parent, string name, int assetType, int wearableType)
    {
        return new InventoryItem(id, parent, name, string.Empty, assetType, 18, wearableType);
    }

    private static InventoryLink LinkTo(InventoryItem item)
    {
        return new InventoryLink(Guid.NewGuid(), Outside, item.Name, string.Empty, item.Id, false, item, null);
    }

    private static InventoryContents Contents(InventoryFolder folder, InventoryFolder[] folders, InventoryItem[] items, InventoryLink[] links)
    {
        return new InventoryContents(folder, folders, items, links);
    }
}
