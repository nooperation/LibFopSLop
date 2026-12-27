using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.Views;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ObjectContentsRulesTests
{
    private const uint Transfer = 0x2000;
    private const uint Modify = 0x4000;
    private const uint Copy = 0x8000;
    private const uint Move = 0x80000;
    private const uint All = Transfer | Modify | Copy | Move;
    private static readonly Guid s_self = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid s_other = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static InventoryItemDetails Item(Guid? ownerId, uint? ownerMask, uint? everyone = 0, uint? next = Move | Copy, uint? group = 0) =>
        new(new InventoryItem(Guid.NewGuid(), Guid.Empty, "Note", "about", 7, 7, 0), null, s_self, ownerId, null, null, All, ownerMask, group, everyone, next, false, null, null, null, null, null, null);

    [Fact]
    public void YouHaveTheOwnersRightsOnYourOwnItemsAndEveryonesOnTheRest()
    {
        Assert.Equal(All, ObjectContentsRules.RightsOf(Item(s_self, All), s_self));
        Assert.Equal(Copy, ObjectContentsRules.RightsOf(Item(s_other, All, everyone: Copy), s_self));
        Assert.Equal(uint.MaxValue, ObjectContentsRules.RightsOf(Item(s_self, null), s_self));
    }

    [Theory]
    [InlineData(All, "")]
    [InlineData(Modify | Transfer, " (no copy)")]
    [InlineData(Copy, " (no modify) (no transfer)")]
    public void TheNameTellsWhatIsMissing(uint rights, string marks) => Assert.Equal(marks, ObjectContentsRules.Marks(rights));

    [Theory]
    [InlineData(All, true, false, ContentsTake.Copy)]
    [InlineData(All, false, false, ContentsTake.Copy)]
    [InlineData(Copy, true, true, ContentsTake.Copy)]
    [InlineData(Copy, false, false, ContentsTake.Refused)]
    [InlineData(Transfer, true, false, ContentsTake.Move)]
    [InlineData(Transfer, true, true, ContentsTake.Refused)]
    [InlineData(Transfer, false, false, ContentsTake.Refused)]
    public void ANoCopyItemOnlyLeavesAnObjectOfYoursThatIsNotWorn(uint rights, bool owns, bool worn, ContentsTake expected) =>
        Assert.Equal(expected, ObjectContentsRules.TakeOf(rights, owns, worn));

    [Fact]
    public void QuestionsNameWhatIsLost()
    {
        Assert.Null(ObjectContentsRules.MoveQuestion([]));
        Assert.Contains("\"Key\"", ObjectContentsRules.MoveQuestion(["Key"]), StringComparison.Ordinal);
        var many = Enumerable.Range(1, 10).Select(static number => $"n{number}").ToArray();
        Assert.EndsWith("n8 and 2 more.", ObjectContentsRules.DeleteQuestion(many), StringComparison.Ordinal);
        Assert.Contains("does not go to the Trash", ObjectContentsRules.DeleteQuestion(["Key"]), StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyKindsWithAWindowOpenFromAnObject()
    {
        var asset = Guid.NewGuid();
        Assert.True(ObjectContentsRules.CanOpen(10, null));
        Assert.True(ObjectContentsRules.CanOpen(7, null));
        Assert.True(ObjectContentsRules.CanOpen(0, asset));
        Assert.False(ObjectContentsRules.CanOpen(0, null));
        Assert.False(ObjectContentsRules.CanOpen(6, asset));
        foreach (var made in new[] { 21, 56, 57 })
        {
            // A new one has no asset until it is saved
            Assert.True(ObjectContentsRules.CanOpen(made, null));
        }

        Assert.True(ObjectContentsRules.CanOpen(20, asset));
        Assert.True(ObjectContentsRules.CanOpen(1, asset));
        Assert.False(ObjectContentsRules.CanOpen(1, Guid.Empty));
        Assert.False(ObjectContentsRules.CanOpen(3, asset));
        Assert.True(ObjectContentsRules.CanPlay(1, asset));
        Assert.False(ObjectContentsRules.CanPlay(1, Guid.Empty));
    }

    [Theory]
    [InlineData(Move | Copy | Modify, true, true)]
    [InlineData(Move | Copy | Modify, false, false)]
    [InlineData(Move | Copy, true, false)]
    public void SavingInAnObjectNeedsTheRightToChangeBoth(uint rights, bool canChangeObject, bool canSave)
    {
        var details = Item(s_self, All);
        var target = new ObjectItemTarget(Guid.NewGuid(), "Box", details) { Rights = rights, CanChangeObject = canChangeObject };
        Assert.Equal(canSave, target.CanSave);
        Assert.Equal(canSave, (target.Item.OwnerMask & Modify) != 0);
        Assert.Equal(rights & Copy, target.Item.OwnerMask & Copy);
        Assert.Equal(details.AssetId, target.Item.AssetId);
    }

    [Fact]
    public void AnEditCarriesOnlyWhatChanged()
    {
        var item = Item(s_self, All, everyone: 0, next: Move | Copy, group: 0);
        var same = new BulkPermissionOptions(0, false, false, false, true, false);
        Assert.Null(ObjectItemPropertiesWindow.EditFor(item, "Note", "about", same));
        Assert.Null(ObjectItemPropertiesWindow.EditFor(item, string.Empty, "about", same));

        var edit = ObjectItemPropertiesWindow.EditFor(item, "Other", "about", same with { NextOwnerModify = true, EveryoneCopy = true });
        Assert.NotNull(edit);
        Assert.Equal("Other", edit.Name);
        Assert.Null(edit.Description);
        Assert.Equal(Move | Copy | Modify, edit.NextOwnerMask);
        Assert.Equal(Copy, edit.EveryoneMask);
        Assert.Null(edit.GroupMask);
    }

    [Theory]
    [InlineData("", "Object")]
    [InlineData("  Box ", "Box")]
    public void TheNewFolderIsCalledAfterTheObject(string name, string expected) => Assert.Equal(expected, ObjectContentsViewModel.FolderNameFor(name));

    [Fact]
    public void ALongObjectNameFitsAFolder() => Assert.Equal(63, ObjectContentsViewModel.FolderNameFor(new string('x', 90)).Length);
}
