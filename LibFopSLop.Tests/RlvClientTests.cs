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
        client.Rlv.Enabled = true;
        Assert.True(await client.Rlv.ProcessCommandAsync("@fly=n,tploc=n,tplm=n,rez=n,setgroup=n,sendim=n,sit=n,touchall=n", sender, "Collar"));

        Assert.Equal("fly", Assert.Throws<RlvRestrictedException>(() => { _ = client.Movement.SetFlyingAsync(true); }).Behaviour);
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
