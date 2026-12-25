using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Tests;

public sealed class GroupRoleEditorTests
{
    private const ulong Unknown = 1UL << 60;
    private const ulong Everything = ulong.MaxValue;

    private static readonly SimGroupRole Officers = new(
        Guid.NewGuid(), "Officers", "Officer", "They help", GroupPowerCatalog.MemberInvite | GroupPowerCatalog.MembersVisible | Unknown, 3);

    [Fact]
    public void EveryAbilityIsListedOnce()
    {
        var masks = GroupPowerCatalog.Categories.SelectMany(category => category.Abilities).Select(ability => ability.Mask).ToArray();

        Assert.Equal(masks.Length, masks.Distinct().Count());
        Assert.All(masks, mask => Assert.Equal(1, System.Numerics.BitOperations.PopCount(mask)));
        Assert.DoesNotContain(GroupPowerCatalog.MembersVisible, masks);
    }

    [Fact]
    public void OnlyWhatChangedIsSent()
    {
        var editor = Editor();
        Assert.False(editor.IsChanged);

        editor.Title = "Helper";
        Assert.Equal(GroupsClient.GroupRoleUpdateKind.Data, editor.UpdateKind);

        Ability(editor, GroupPowerCatalog.MemberInvite).IsOn = false;
        Assert.Equal(GroupsClient.GroupRoleUpdateKind.DataAndPowers, editor.UpdateKind);

        editor.Title = Officers.Title;
        Assert.Equal(GroupsClient.GroupRoleUpdateKind.Powers, editor.UpdateKind);

        Ability(editor, GroupPowerCatalog.MemberInvite).IsOn = true;
        Assert.False(editor.IsChanged);
    }

    [Fact]
    public void PowersThatAreNotListedStay()
    {
        var editor = Editor();

        editor.MembersVisible = false;

        Assert.Equal(GroupPowerCatalog.MemberInvite | Unknown, editor.Powers);
    }

    [Fact]
    public void BanningGivesAndLocksEjectAndRemove()
    {
        var editor = Editor();

        Ability(editor, GroupPowerCatalog.GroupBanAccess).IsOn = true;
        Assert.True(Ability(editor, GroupPowerCatalog.MemberEject) is { IsOn: true, IsEnabled: false });
        Assert.True(Ability(editor, GroupPowerCatalog.RoleRemoveMember) is { IsOn: true, IsEnabled: false });

        Ability(editor, GroupPowerCatalog.GroupBanAccess).IsOn = false;
        Assert.True(Ability(editor, GroupPowerCatalog.MemberEject) is { IsOn: true, IsEnabled: true });
        Assert.Equal(0UL, editor.Powers & GroupPowerCatalog.GroupBanAccess);
    }

    [Fact]
    public void OwnersKeepNameAndAbilities()
    {
        var editor = new GroupRoleEditor(Officers, isNew: false, isOwnerRole: true, Everything);

        Assert.True(editor.CanEditTitle);
        Assert.True(editor.CanEditDescription);
        Assert.False(editor.CanEditName);
        Assert.False(editor.CanEditVisibility);
        Assert.False(editor.CanDelete);
        Assert.All(editor.AbilityGroups.SelectMany(group => group.Abilities), ability => Assert.False(ability.IsEnabled));
    }

    [Fact]
    public void EveryoneKeepsItsNameAndStays()
    {
        var editor = new GroupRoleEditor(Officers with { Id = Guid.Empty, Name = "Everyone" }, isNew: false, isOwnerRole: false, Everything);

        Assert.True(editor.CanEditTitle);
        Assert.True(editor.CanChangeAbilities);
        Assert.False(editor.CanEditName);
        Assert.False(editor.CanEditDescription);
        Assert.False(editor.CanDelete);
    }

    [Fact]
    public void WithoutAbilitiesNothingCanBeChanged()
    {
        var editor = new GroupRoleEditor(Officers, isNew: false, isOwnerRole: false, 0);

        Assert.False(editor.CanEditName || editor.CanEditTitle || editor.CanEditDescription || editor.CanEditVisibility || editor.CanDelete || editor.CanChangeAbilities);
    }

    [Fact]
    public void OnlyNewDangersAreAsked()
    {
        var editor = Editor();
        Assert.Empty(editor.AddedDangers);

        Ability(editor, GroupPowerCatalog.RoleAssignMember).IsOn = true;
        Assert.Single(editor.AddedDangers);

        var had = new GroupRoleEditor(Officers with { Powers = GroupPowerCatalog.RoleAssignMember }, isNew: false, isOwnerRole: false, Everything);
        Assert.Empty(had.AddedDangers);
        var copied = new GroupRoleEditor(had.Role, isNew: true, isOwnerRole: false, Everything);
        Assert.Single(copied.AddedDangers);
    }

    [Theory]
    [InlineData("", "", "", false)]
    [InlineData("éééééééééé", "", "", true)]
    [InlineData("ééééééééééé", "", "", false)]
    [InlineData("Helpers", "ééééééééééé", "", false)]
    [InlineData("guests", "", "", false)]
    [InlineData("Helpers", "Helper", "Fine", true)]
    public void NamesAreChecked(string name, string title, string description, bool isFine)
    {
        var editor = Editor();
        editor.Name = name;
        editor.Title = title;
        editor.Description = description;

        Assert.Equal(isFine, editor.FindProblem(["Guests"]) is null);
    }

    [Theory]
    [InlineData("Officers", "Officers(Copy)")]
    [InlineData("A very long role name", "A very long ro(Copy)")]
    [InlineData("ééééééééé", "ééééééé(Copy)")]
    public void CopiesGetANameThatFits(string name, string copy)
    {
        Assert.Equal(copy, GroupWindowViewModel.CopyName(name));
    }

    [Fact]
    public void PaymentsReadLikeSentences()
    {
        Assert.Equal("Ann Resident paid you", GroupPaymentRow.From(new GroupAccountTransaction("2026-12-24 10:00:00", "Ann Resident", 5001, string.Empty, 10)).Text);
        Assert.Equal("Ann Resident bought Chair", GroupPaymentRow.From(new GroupAccountTransaction("2026-12-24 10:00:00", "Ann Resident", 5000, "Chair", 10)).Text);
    }

    private static GroupRoleEditor Editor() => new(Officers, isNew: false, isOwnerRole: false, Everything);

    private static GroupAbilityOption Ability(GroupRoleEditor editor, ulong mask) =>
        editor.AbilityGroups.SelectMany(group => group.Abilities).Single(ability => ability.Mask == mask);
}
