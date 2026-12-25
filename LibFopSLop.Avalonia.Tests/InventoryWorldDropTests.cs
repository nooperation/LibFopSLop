using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class InventoryWorldDropTests
{
    private const int Full = 0x7FFFFFFF;
    private static readonly WorldDropModifiers None = new(false, false, false);
    private static readonly WorldDropModifiers Ctrl = new(true, false, false);
    private static readonly WorldDropModifiers Shift = new(false, true, false);

    private static readonly WorldDropObject OwnBox = new(Guid.NewGuid(), Guid.NewGuid(), 2, IsVolume: true, CanModify: true, AllowInventoryDrop: false, YouOwn: true, IsAttachment: false);
    private static readonly WorldDropObject LockedBox = OwnBox with { CanModify = false, YouOwn = false };

    private static (InventoryTreeNodeViewModel Folder, Dictionary<string, InventoryTreeNodeViewModel> Rows) Tree(InventorySource source = InventorySource.Personal)
    {
        var root = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), Guid.Empty, "My Inventory", source, preferredType: 8);
        var folder = InventoryTreeNodeViewModel.Folder(null!, Guid.NewGuid(), root.Id, "Stuff", source, preferredType: -1, root);
        root.AddSubfolder(folder);
        folder.AddItems(
            [
                Item(folder, "Box", 6, 6, Full),
                Item(folder, "NoCopyBox", 6, 6, Full & ~0x8000),
                Item(folder, "Shirt", 5, 18, Full),
                Item(folder, "Pants", 5, 18, Full),
                Item(folder, "Wave", 21, 20, Full),
                Item(folder, "Wood", 0, 0, Full),
                Item(folder, "NoCopyWood", 0, 0, Full & ~0x8000),
                Item(folder, "Hello", 10, 10, Full),
                Item(folder, "Note", 7, 7, Full),
                Item(folder, "NoTransferNote", 7, 7, Full & ~0x2000),
                Item(folder, "Card", 2, 2, Full),
            ],
            [],
            pageSize: 50,
            reset: true);
        return (folder, folder.ItemNodes.ToDictionary(node => node.Name));
    }

    private static InventoryItem Item(InventoryTreeNodeViewModel folder, string name, int assetType, int inventoryType, int ownerMask)
    {
        return new InventoryItem(Guid.NewGuid(), folder.Id, name, string.Empty, assetType, inventoryType, 0)
        {
            AssetId = Guid.NewGuid(),
            OwnerMask = (uint)ownerMask,
            BaseMask = (uint)ownerMask,
        };
    }

    private static WorldDropPlan Plan(WorldDropTargetKind target, WorldDropObject? obj, WorldDropModifiers modifiers, params InventoryTreeNodeViewModel[] rows)
    {
        return InventoryWorldDrop.Plan(rows, target, obj, modifiers);
    }

    [Fact]
    public void LandTakesOneObjectAndRezzesNoCopyItemsAsAMove()
    {
        var (_, rows) = Tree();

        var box = Plan(WorldDropTargetKind.Land, null, None, rows["Box"]);
        Assert.True(box.CanDrop);
        Assert.Equal(WorldDropAction.RezOnLand, Assert.Single(box.Steps).Action);
        Assert.Equal(WorldDropAcceptance.YesCopySingle, box.Acceptance);
        Assert.Equal(WorldDropAcceptance.YesSingle, Plan(WorldDropTargetKind.Land, null, None, rows["NoCopyBox"]).Acceptance);

        // A rez accepts single items only, and nothing but objects lands on the ground.
        Assert.False(Plan(WorldDropTargetKind.Land, null, None, rows["Box"], rows["NoCopyBox"]).CanDrop);
        Assert.False(Plan(WorldDropTargetKind.Land, null, None, rows["Note"]).CanDrop);
    }

    [Fact]
    public void ARestrictionLocksADropThatWouldOtherwiseBeFine()
    {
        var (_, rows) = Tree();
        WorldDropPlan Held(params InventoryTreeNodeViewModel[] dragged) =>
            InventoryWorldDrop.Plan(dragged, WorldDropTargetKind.Self, null, None, step => step.Row.Name != "Shirt");

        var shirt = Held(rows["Shirt"], rows["Pants"]);
        Assert.False(shirt.CanDrop);
        Assert.True(shirt.HeldByRlv);
        Assert.Equal(WorldDropAcceptance.NoLocked, shirt.Acceptance);
        Assert.True(Held(rows["Pants"]).CanDrop);

        // What could not be dropped anyway is not blamed on RLV.
        Assert.False(Held(rows["Note"]).HeldByRlv);
    }

    [Fact]
    public void SelfWearsClothingAttachesObjectsAndActivatesGestures()
    {
        var (folder, rows) = Tree();

        var wear = Plan(WorldDropTargetKind.Self, null, None, rows["Shirt"], rows["Pants"], rows["Wave"]);
        Assert.True(wear.CanDrop);
        Assert.Equal([WorldDropAction.Wear, WorldDropAction.Wear, WorldDropAction.ActivateGesture], wear.Steps.Select(step => step.Action));
        Assert.Equal(WorldDropAction.Attach, Assert.Single(Plan(WorldDropTargetKind.Self, null, None, rows["Box"]).Steps).Action);
        Assert.Equal(WorldDropAction.WearFolder, Assert.Single(Plan(WorldDropTargetKind.Self, null, Shift, folder).Steps).Action);

        // An attachment is single-drop; textures and notecards do nothing on yourself.
        Assert.False(Plan(WorldDropTargetKind.Self, null, None, rows["Box"], rows["Shirt"]).CanDrop);
        Assert.False(Plan(WorldDropTargetKind.Self, null, None, rows["Wood"]).CanDrop);
        Assert.False(Plan(WorldDropTargetKind.Self, null, None, rows["Note"]).CanDrop);
    }

    [Fact]
    public void AvatarsReceiveOneTransferableItemOrAFolder()
    {
        var (folder, rows) = Tree();

        Assert.Equal(WorldDropAction.Give, Assert.Single(Plan(WorldDropTargetKind.Avatar, null, None, rows["Note"]).Steps).Action);
        Assert.Equal(WorldDropAction.GiveFolder, Assert.Single(Plan(WorldDropTargetKind.Avatar, null, None, folder).Steps).Action);
        Assert.False(Plan(WorldDropTargetKind.Avatar, null, None, rows["NoTransferNote"]).CanDrop);
        // It leaves the inventory, which is asked before it goes
        Assert.True(Plan(WorldDropTargetKind.Avatar, null, None, rows["NoCopyBox"]).CanDrop);
        Assert.False(Plan(WorldDropTargetKind.Avatar, null, None, rows["Note"], rows["Wood"]).CanDrop);

        // Library rows cannot be given (they are not in your inventory).
        var (_, library) = Tree(InventorySource.Library);
        Assert.False(Plan(WorldDropTargetKind.Avatar, null, None, library["Note"]).CanDrop);
    }

    [Fact]
    public void ObjectsRezOnTopUnlessCtrlPutsThemInTheContents()
    {
        var (folder, rows) = Tree();

        Assert.Equal(WorldDropAction.RezOnObject, Assert.Single(Plan(WorldDropTargetKind.Object, OwnBox, None, rows["Box"]).Steps).Action);
        Assert.Equal(WorldDropAction.AddToContents, Assert.Single(Plan(WorldDropTargetKind.Object, OwnBox, Ctrl, rows["Box"]).Steps).Action);
        Assert.Equal(WorldDropAction.AddScript, Assert.Single(Plan(WorldDropTargetKind.Object, OwnBox, None, rows["Hello"]).Steps).Action);
        var contents = Plan(WorldDropTargetKind.Object, OwnBox, None, rows["Note"], rows["Shirt"]);
        Assert.True(contents.CanDrop);
        Assert.All(contents.Steps, step => Assert.Equal(WorldDropAction.AddToContents, step.Action));

        // Folders need Ctrl; calling cards never go into objects; a locked object refuses contents.
        Assert.False(Plan(WorldDropTargetKind.Object, OwnBox, None, folder).CanDrop);
        Assert.Equal(WorldDropAction.AddFolderToContents, Assert.Single(Plan(WorldDropTargetKind.Object, OwnBox, Ctrl, folder).Steps).Action);
        Assert.False(Plan(WorldDropTargetKind.Object, OwnBox, None, rows["Card"]).CanDrop);
        Assert.Equal(WorldDropAcceptance.NoLocked, Plan(WorldDropTargetKind.Object, LockedBox, None, rows["Note"]).Acceptance);
        Assert.True(Plan(WorldDropTargetKind.Object, LockedBox with { AllowInventoryDrop = true }, None, rows["Note"]).CanDrop);
    }

    [Fact]
    public void TexturesPaintModifiableObjectsAndNoCopyTexturesAreRefused()
    {
        var (_, rows) = Tree();

        var paint = Plan(WorldDropTargetKind.Object, OwnBox, Shift, rows["Wood"]);
        Assert.True(paint.CanDrop);
        Assert.Equal(WorldDropAction.ApplyTexture, Assert.Single(paint.Steps).Action);
        Assert.Equal(WorldDropAcceptance.NoLocked, Plan(WorldDropTargetKind.Object, LockedBox, None, rows["Wood"]).Acceptance);
        Assert.False(Plan(WorldDropTargetKind.Object, OwnBox, None, rows["NoCopyWood"]).CanDrop);
        // Ctrl puts even a no-copy texture into the contents instead.
        Assert.Equal(WorldDropAction.AddToContents, Assert.Single(Plan(WorldDropTargetKind.Object, OwnBox, Ctrl, rows["NoCopyWood"]).Steps).Action);
    }

    [Fact]
    public void AttachmentsOnlyTakeUnrestrictedItemsAndNeverFolders()
    {
        var (folder, rows) = Tree();
        var hud = OwnBox with { IsAttachment = true };

        Assert.True(Plan(WorldDropTargetKind.Object, hud, None, rows["Note"]).CanDrop);
        Assert.Equal(WorldDropAcceptance.NoLocked, Plan(WorldDropTargetKind.Object, hud, None, rows["NoTransferNote"]).Acceptance);
        Assert.Equal(WorldDropAcceptance.NoLocked, Plan(WorldDropTargetKind.Object, hud, Ctrl, folder).Acceptance);
    }
}
