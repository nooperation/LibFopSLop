using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ObjectPermissionEditRulesTests
{
    private static readonly Guid Self = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Other = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Group = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public void SelfOwnedObjectsAreEditableAndOthersAreNot()
    {
        Assert.True(ObjectPermissionEditRules.CanChange(Self, false, Guid.Empty, Self, Guid.Empty, 0));
        Assert.False(ObjectPermissionEditRules.CanChange(Other, false, Guid.Empty, Self, Guid.Empty, 0));
    }

    [Fact]
    public void GroupOwnedObjectsRequireTheActiveGroupAndObjectManipulatePower()
    {
        var manipulate = ObjectPermissionEditRules.GroupPowerObjectManipulate;
        Assert.True(ObjectPermissionEditRules.CanChange(
            Group, true, Group, Self, Group, manipulate));
        Assert.False(ObjectPermissionEditRules.CanChange(
            Group, true, Group, Self, Group, manipulate >> 1));
        Assert.False(ObjectPermissionEditRules.CanChange(
            Group, true, Group, Self, Other, manipulate));
        Assert.False(ObjectPermissionEditRules.CanChange(
            Group, true, Guid.Empty, Self, Guid.Empty, manipulate));
    }

    [Fact]
    public void OnlyTheOwnerItselfSetsTheGroup()
    {
        Assert.True(ObjectPermissionEditRules.CanSetGroup(Self, false, Self));
        Assert.False(ObjectPermissionEditRules.CanSetGroup(Other, false, Self));
        Assert.False(ObjectPermissionEditRules.CanSetGroup(Self, true, Self));
        Assert.False(ObjectPermissionEditRules.CanSetGroup(Guid.Empty, false, Guid.Empty));
    }

    [Theory]
    [InlineData(true, true, true, true, true)]
    [InlineData(false, true, true, true, false)]
    [InlineData(true, false, true, true, false)]
    [InlineData(true, true, false, true, false)]
    [InlineData(true, true, true, false, false)]
    public void DeedingNeedsAGroupThePowerTransferAndSharing(bool hasGroup, bool hasPower, bool canTransfer, bool isShared, bool expected)
    {
        var obstacle = ObjectPermissionEditRules.DeedObstacle(
            canTransfer ? (uint)ObjectPermissionBits.Transfer : 0,
            isShared ? (uint)ObjectPermissionBits.Move : 0,
            hasGroup ? Group : Guid.Empty,
            hasPower ? 1UL << 36 : ~(1UL << 36));
        Assert.Equal(expected, obstacle is null);
    }

    [Fact]
    public void EveryoneCopyNeedsOwnerCopyAndTransfer()
    {
        var copy = (uint)ObjectPermissionBits.Copy;
        var transfer = (uint)ObjectPermissionBits.Transfer;
        var move = (uint)ObjectPermissionBits.Move;

        Assert.True(ObjectPermissionEditRules.EveryoneMove(move));
        Assert.False(ObjectPermissionEditRules.EveryoneMove(copy));
        Assert.True(ObjectPermissionEditRules.EveryoneCopy(copy | transfer));
        Assert.False(ObjectPermissionEditRules.EveryoneCopy(copy));
        Assert.False(ObjectPermissionEditRules.EveryoneCopy(transfer));
    }

    [Fact]
    public void NextOwnerGatesFollowTheBaseAndNextOwnerMasks()
    {
        var modify = (uint)ObjectPermissionBits.Modify;
        var copy = (uint)ObjectPermissionBits.Copy;
        var transfer = (uint)ObjectPermissionBits.Transfer;

        Assert.True(ObjectPermissionEditRules.NextOwnerModify(modify));
        Assert.False(ObjectPermissionEditRules.NextOwnerModify(copy));
        Assert.True(ObjectPermissionEditRules.NextOwnerCopy(copy));
        Assert.False(ObjectPermissionEditRules.NextOwnerCopy(modify));
        Assert.True(ObjectPermissionEditRules.NextOwnerTransfer(copy));
        Assert.False(ObjectPermissionEditRules.NextOwnerTransfer(transfer));
    }

    [Fact]
    public void SaleChangesUseOwnershipOrTheSetSaleGroupPower()
    {
        var setSale = ObjectPermissionEditRules.GroupPowerObjectSetSale;
        var manipulate = ObjectPermissionEditRules.GroupPowerObjectManipulate;

        Assert.True(ObjectPermissionEditRules.CanChangeSale(Self, false, Guid.Empty, Self, Guid.Empty, 0));
        Assert.False(ObjectPermissionEditRules.CanChangeSale(Other, false, Guid.Empty, Self, Guid.Empty, 0));
        Assert.True(ObjectPermissionEditRules.CanChangeSale(Group, true, Group, Self, Group, setSale));
        Assert.False(ObjectPermissionEditRules.CanChangeSale(Group, true, Group, Self, Group, manipulate));
        Assert.False(ObjectPermissionEditRules.CanChangeSale(Group, true, Group, Self, Other, setSale));
    }

    [Fact]
    public void GroupShareRequiresMoveModifyAndCopyTogether()
    {
        var shared = (uint)(ObjectPermissionBits.Move | ObjectPermissionBits.Modify | ObjectPermissionBits.Copy);
        Assert.True(ObjectPermissionEditRules.GroupShared(shared));
        Assert.False(ObjectPermissionEditRules.GroupShared(shared & ~(uint)ObjectPermissionBits.Copy));
        Assert.False(ObjectPermissionEditRules.GroupShared(0));
    }
}
