using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldViewportTouchTests
{
    [Theory]
    // A HUD is technically worn by the agent, but the HUD pass wins: click selects and touches it.
    [InlineData(true, true, true, WorldViewport.WorldLeftPressAction.SelectAndTouch)]
    [InlineData(true, true, false, WorldViewport.WorldLeftPressAction.SelectAndTouch)]
    // The agent avatar and its non-HUD body attachments keep the mouse-steering orbit gesture.
    [InlineData(true, false, true, WorldViewport.WorldLeftPressAction.OrbitAvatar)]
    // Ordinary world objects and empty space only select (empty space clears the selection).
    [InlineData(true, false, false, WorldViewport.WorldLeftPressAction.Select)]
    [InlineData(false, false, false, WorldViewport.WorldLeftPressAction.Select)]
    [InlineData(false, false, true, WorldViewport.WorldLeftPressAction.Select)]
    public void PlainLeftPressPicksGesture(
        bool picked,
        bool isHudPick,
        bool isSelfAvatarOrAttachment,
        WorldViewport.WorldLeftPressAction expected)
    {
        Assert.Equal(
            expected,
            WorldViewport.ResolveLeftPressAction(picked, isHudPick, isSelfAvatarOrAttachment));
    }
}
