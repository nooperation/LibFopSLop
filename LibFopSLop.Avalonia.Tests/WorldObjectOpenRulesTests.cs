using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldObjectOpenRulesTests
{
    [Theory]
    [InlineData(ObjectFlags.None, false)]
    [InlineData(ObjectFlags.OwnedByYou, true)]
    [InlineData(ObjectFlags.CanModify, true)]
    [InlineData(ObjectFlags.OwnedByYou | ObjectFlags.CanModify, true)]
    [InlineData(ObjectFlags.HandlesTouch | ObjectFlags.OwnedByYou, true)]
    [InlineData(ObjectFlags.InventoryEmpty | ObjectFlags.OwnedByYou, false)]
    [InlineData(ObjectFlags.InventoryEmpty | ObjectFlags.CanModify, false)]
    [InlineData(ObjectFlags.InventoryEmpty, false)]
    public void OpenNeedsContentsAndOwnerOrModifyRights(ObjectFlags flags, bool expected)
    {
        // LLViewerObject::allowOpen: !flagInventoryEmpty() && (permYouOwner() || permModify()).
        Assert.Equal(expected, WorldObjectOpenRules.CanOpen(flags));
    }
}
