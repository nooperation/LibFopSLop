using LibFopSLop.Client;
using LibFopSLop.Rlv;

namespace LibFopSLop.Tests;

public sealed class RlvFolderLockTests
{
    private sealed class MapCallbacks(InventoryMap map) : RlvCallbacksDefault
    {
        public override Task<(bool Success, InventoryMap? InventoryMap)> TryGetInventoryMapAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<(bool, InventoryMap?)>((true, map));
        }
    }

    [Fact]
    public async Task ALockCoversTheTreeItNamesAndStartsOnlyThere()
    {
        var root = new RlvSharedFolder(Guid.NewGuid(), "#RLV");
        var outfits = root.AddChild(Guid.NewGuid(), "Outfits");
        var cuffs = outfits.AddChild(Guid.NewGuid(), "Cuffs");
        var steel = cuffs.AddChild(Guid.NewGuid(), "Steel");
        var other = root.AddChild(Guid.NewGuid(), "Other");
        var map = new InventoryMap(root, []);
        var service = new RlvService(new MapCallbacks(map), new RlvActionCallbacksDefault(), true);
        Assert.True(await service.ProcessMessage("@detachallthis:Outfits/Cuffs=n,unsharedwear=n", Guid.NewGuid(), "Collar"));

        var locks = new RlvClient.FolderLocks(map, service.Restrictions);
        Assert.True(locks.Of(cuffs.Id).SetEquals(locks.Of(steel.Id)));
        Assert.Single(locks.Of(steel.Id));
        Assert.Empty(locks.Of(other.Id));
        Assert.Empty(locks.Of(Guid.NewGuid()));

        // Moving the folder above the lock would move the lock's path; the one below only inherits it
        Assert.True(locks.IsNamedInside(outfits.Id));
        Assert.True(locks.IsNamedInside(cuffs.Id));
        Assert.False(locks.IsNamedInside(steel.Id));
        Assert.False(locks.IsNamedInside(other.Id));

        // @unsharedwear locks everything outside #RLV as one
        Assert.Empty(locks.RootLocks(other.Id));
        Assert.Single(locks.RootLocks(Guid.NewGuid()));
    }

    [Fact]
    public async Task ReplacingTheOutfitKeepsWhatIsLockedAndLeavesOutWhatIsForbidden()
    {
        await using var client = new SecondLifeClient();
        client.Rlv.Enabled = true;
        Assert.True(await client.Rlv.ProcessCommandAsync("@remoutfit:shirt=n,addoutfit:pants=n,remoutfit:hair=n", Guid.NewGuid(), "Collar"));

        static OutfitEntry Entry(int type, int layer) => new(Guid.NewGuid(), $"{type}-{layer}", string.Empty, type, layer);
        OutfitEntry[] body = [Entry(13, 0), Entry(13, 1), Entry(13, 2), Entry(13, 3)];
        var shirt = Entry(5, 4);
        var socks = Entry(5, 7);
        var newPants = Entry(5, 5);
        var newJacket = Entry(5, 8);
        var newHair = Entry(13, 2);
        var newSkin = Entry(13, 1);
        OutfitEntry[] current = [.. body, shirt, socks];
        OutfitEntry[] desired = [body[0], newSkin, newHair, body[3], newPants, newJacket];
        var external = current.Select(entry => new RlvInventoryItem(entry.TargetId, entry.Name, false, Guid.NewGuid(), null, null, (RlvWearableType)entry.LayerType!.Value, null)).ToList();
        var map = new InventoryMap(new RlvSharedFolder(Guid.NewGuid(), "#RLV"), external);

        var refused = new List<string>();
        client.Rlv.ActionBlocked += (behaviour, _) => refused.Add(behaviour);
        var result = client.Rlv.FilterOutfit(map, current, desired).Select(entry => entry.TargetId).ToHashSet();

        // The shirt and hair are held on, the pants may not go on; the socks go and the jacket and skin come
        Assert.True(result.SetEquals([body[0].TargetId, newSkin.TargetId, body[2].TargetId, body[3].TargetId, shirt.TargetId, newJacket.TargetId]));
        Assert.Equal(["addoutfit"], refused);

        // Nothing at all could change: refused outright
        Assert.Throws<RlvRestrictedException>(() => client.Rlv.FilterOutfit(map, current, [.. current, newPants]));
        client.Rlv.Enabled = false;
    }

    [Fact]
    public async Task MenusLearnWhatTheLocksForbid()
    {
        await using var client = new SecondLifeClient();
        client.Rlv.Enabled = true;
        var collar = Guid.NewGuid();
        Assert.True(await client.Rlv.ProcessCommandAsync("@remoutfit:shirt=n,addoutfit:pants=n,addattach:chest=n,remattach:skull=n", collar, "Collar"));

        var shirt = Guid.NewGuid();
        var socks = Guid.NewGuid();
        var hat = (Item: Guid.NewGuid(), Object: Guid.NewGuid());
        var ring = (Item: Guid.NewGuid(), Object: Guid.NewGuid());
        var map = new InventoryMap(new RlvSharedFolder(Guid.NewGuid(), "#RLV"),
        [
            new RlvInventoryItem(shirt, "shirt", false, Guid.NewGuid(), null, null, RlvWearableType.Shirt, null),
            new RlvInventoryItem(socks, "socks", false, Guid.NewGuid(), null, null, RlvWearableType.Socks, null),
            new RlvInventoryItem(hat.Item, "hat", false, Guid.NewGuid(), RlvAttachmentPoint.Skull, hat.Object, null, null),
            new RlvInventoryItem(ring.Item, "ring", false, Guid.NewGuid(), RlvAttachmentPoint.LeftHand, ring.Object, null, null),
        ]);
        var locks = new RlvOutfitLocks(client.Rlv.Permissions, map);

        Assert.False(locks.CanRemoveItem(shirt));
        Assert.True(locks.CanRemoveItem(socks));
        Assert.True(locks.CanRemoveItem(Guid.NewGuid()));
        Assert.False(locks.CanRemoveItem(hat.Item));
        Assert.False(locks.CanDetachObject(hat.Object));
        Assert.True(locks.CanDetachObject(ring.Object));
        Assert.False(locks.CanAttachTo(AttachmentPoint.Chest));
        Assert.True(locks.CanAttachTo(AttachmentPoint.LeftHand));

        // An object goes where its name says; without a name it needs one point that is still free
        static InventoryItem Thing(string name) => new(Guid.NewGuid(), Guid.NewGuid(), name, string.Empty, 6, 6, 0);
        Assert.False(locks.CanWear(Thing("Badge (chest)")));
        Assert.True(locks.CanWear(Thing("Badge (left hand)")));
        Assert.False(locks.CanWear(Thing("Badge (left hand)"), AttachmentPoint.Chest));
        Assert.True(locks.CanWear(Thing("Badge")));
        Assert.True(await client.Rlv.ProcessCommandAsync("@addattach=n", collar, "Collar"));
        Assert.False(locks.CanWear(Thing("Badge")));
        Assert.True(locks.CanWear(Thing("Wave") with { AssetType = 21, InventoryType = 20 }));
        Assert.True(await client.Rlv.ProcessCommandAsync("@addattach=y", collar, "Collar"));

        // Wearing in place of something locked is refused; adding next to it is not, except for a body part
        static InventoryItem Layer(int asset, RlvWearableType layer) => new(Guid.NewGuid(), Guid.NewGuid(), "Layer", string.Empty, asset, 18, (int)layer);
        Assert.True(locks.CanWear(Layer(5, RlvWearableType.Shirt)));
        Assert.False(locks.CanReplace(Layer(5, RlvWearableType.Shirt)));
        Assert.True(locks.CanReplace(Layer(5, RlvWearableType.Socks)));
        Assert.True(locks.CanReplace(Layer(5, RlvWearableType.Shirt) with { Id = shirt }));
        Assert.True(locks.CanWear(Thing("Cap"), AttachmentPoint.Skull));
        Assert.False(locks.CanReplace(Thing("Cap"), AttachmentPoint.Skull));
        Assert.True(locks.CanReplace(Thing("Cap"), AttachmentPoint.LeftHand));
        Assert.True(locks.CanReplace(Thing("Cap")));

        // Lifting a restriction shows at once, without reading the inventory again
        Assert.True(await client.Rlv.ProcessCommandAsync("@remoutfit:shirt=y", collar, "Collar"));
        Assert.True(locks.CanRemoveItem(shirt));
        client.Rlv.Enabled = false;
        Assert.Null(await client.Rlv.GetOutfitLocksAsync());
    }

    [Fact]
    public async Task ALockedBodyPartCannotBeReplaced()
    {
        await using var client = new SecondLifeClient();
        client.Rlv.Enabled = true;
        var skin = Guid.NewGuid();
        var map = new InventoryMap(new RlvSharedFolder(Guid.NewGuid(), "#RLV"), [new RlvInventoryItem(skin, "skin", false, Guid.NewGuid(), null, null, RlvWearableType.Skin, null)]);
        var locks = new RlvOutfitLocks(client.Rlv.Permissions, map);
        var other = new InventoryItem(Guid.NewGuid(), Guid.NewGuid(), "Other skin", string.Empty, 13, 18, (int)RlvWearableType.Skin);
        Assert.True(locks.CanWear(other));
        Assert.True(await client.Rlv.ProcessCommandAsync("@remoutfit:skin=n", Guid.NewGuid(), "Collar"));
        Assert.False(locks.CanWear(other));
        client.Rlv.Enabled = false;
    }

    [Fact]
    public void ReplacingWaitsForTheNewAttachmentAndTakesOffItsPointOnly()
    {
        static RlvWornAttachment On(AttachmentPoint point) => new(Guid.NewGuid(), Guid.NewGuid(), point);
        var hat = On(AttachmentPoint.Skull);
        var ring = On(AttachmentPoint.LeftHand);
        var added = On(AttachmentPoint.Skull);
        var halo = On(AttachmentPoint.Skull);
        var pending = new RlvClient.PendingReplace(added.ItemId, new HashSet<Guid> { hat.ItemId, ring.ItemId }, DateTimeOffset.UtcNow);
        Assert.Null(RlvClient.PlanReplace(pending, [hat, ring]));

        // Something added to the point after the request stays
        Assert.Equal([hat], RlvClient.PlanReplace(pending, [hat, ring, added, halo]));
    }

    [Theory]
    [InlineData("#RLV/~cuffs", 2)]
    [InlineData("#RLV/~toys/steel", 3)]
    [InlineData("'#RLV/~cuffs'", 0)]
    [InlineData("Cuffs", 0)]
    public void AResidentsFolderIsNamedWithoutQuotes(string text, int parts)
    {
        var offer = new InventoryOfferEvent(Guid.NewGuid(), "Friend", Guid.NewGuid(), InventoryOfferSource.Resident, 8, Guid.NewGuid(), text);
        Assert.Equal(parts != 0, RlvClient.TryParseGiveToRlvOffer(offer, out _, out var path));
        Assert.Equal(parts, path.Length);
        Assert.False(RlvClient.TryParseGiveToRlvOffer(offer with { AssetType = 7 }, out _, out _));
    }
}
