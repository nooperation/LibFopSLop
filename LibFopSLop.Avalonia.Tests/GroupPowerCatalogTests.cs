using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class GroupPowerCatalogTests
{
    [Fact]
    public void NoPowersHasNoAbilities()
    {
        Assert.Empty(GroupPowerCatalog.Describe(0));
    }

    [Fact]
    public void KnownPowersUseReadableNames()
    {
        var abilities = GroupPowerCatalog.Describe(
            GroupPowerCatalog.MemberInvite
            | GroupPowerCatalog.MemberEject
            | GroupPowerCatalog.GroupBanAccess);

        Assert.Equal(
            [
                "Invite people to the group",
                "Eject members from the group",
                "Manage the group ban list",
            ],
            abilities);
    }

    [Fact]
    public void AbilitiesDoNotExposeRawMasks()
    {
        var abilities = GroupPowerCatalog.Describe(ulong.MaxValue);

        Assert.NotEmpty(abilities);
        Assert.All(abilities, ability =>
        {
            Assert.DoesNotContain("0x", ability, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<<", ability, StringComparison.Ordinal);
            Assert.Matches("[A-Za-z]", ability);
        });
    }
}
