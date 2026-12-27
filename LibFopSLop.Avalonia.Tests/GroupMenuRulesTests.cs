using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class GroupMenuRulesTests
{
    [Fact]
    public void AGroupOfOthersCanOnlyBeLookedAt()
    {
        GroupAction[] expected = [GroupAction.Info, GroupAction.Separator, GroupAction.CopyName, GroupAction.CopyUrl, GroupAction.CopyId];

        Assert.Equal(expected, GroupMenuRules.Plan(new GroupMenuState(IsMember: false, CanCall: true, CanTagByPlace: true)));
    }

    [Theory]
    [InlineData(false, GroupAction.Activate, GroupAction.ClearActive)]
    [InlineData(true, GroupAction.ClearActive, GroupAction.Activate)]
    public void TheTagIsPutOnOrTakenOff(bool isActive, GroupAction shown, GroupAction hidden)
    {
        var entries = GroupMenuRules.Plan(new GroupMenuState(IsActive: isActive));

        Assert.Contains(shown, entries);
        Assert.DoesNotContain(hidden, entries);
    }

    [Fact]
    public void WhatCannotBeDoneNowIsLeftOut()
    {
        GroupAction[] optional = [GroupAction.VoiceCall, GroupAction.TagByPlace, GroupAction.ShowInProfile];

        Assert.Empty(GroupMenuRules.Plan(new GroupMenuState()).Intersect(optional));
        Assert.Equal(optional, GroupMenuRules.Plan(new GroupMenuState(CanCall: true, CanTagByPlace: true, IsInProfile: false)).Intersect(optional));
    }

    [Fact]
    public void EveryEntryHasItsOwnLabel()
    {
        var labels = Enum.GetValues<GroupAction>().Where(static action => action != GroupAction.Separator).Select(GroupMenuRules.Label).ToArray();

        Assert.DoesNotContain(string.Empty, labels);
        Assert.Equal(labels.Length, labels.Distinct(StringComparer.Ordinal).Count());
    }
}
