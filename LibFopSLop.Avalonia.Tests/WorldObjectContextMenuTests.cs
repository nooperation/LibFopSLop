using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldObjectContextMenuTests
{
    [Fact]
    public void GroundMenuOffersSitHereAndZoom()
    {
        var items = WorldObjectContextMenu.Build(Info(hasObject: false, canFocus: false));

        Assert.Equal(
            new[] { WorldContextMenuAction.SitHere, WorldContextMenuAction.ZoomIn },
            items.Select(item => item.Action));
        Assert.True(items[0].IsEnabled);
        Assert.False(items[1].IsEnabled);
    }

    [Fact]
    public void AvatarMenuOffersProfileZoomAndRenderModes()
    {
        var items = WorldObjectContextMenu.Build(Info(isAvatar: true, handlesTouch: true, isSittable: true, seated: true));

        Assert.Equal(
            new[]
            {
                WorldContextMenuAction.Profile,
                WorldContextMenuAction.ZoomIn,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.RenderNormal,
                WorldContextMenuAction.RenderAlways,
                WorldContextMenuAction.RenderNever,
            },
            items.Select(item => item.Action));
        Assert.True(items[3].IsChecked);
        Assert.False(items[4].IsChecked);
        Assert.False(items[5].IsChecked);
    }

    [Fact]
    public void AvatarRenderMenuChecksTheSavedVisualMuteSetting()
    {
        var items = WorldObjectContextMenu.Build(Info(
            isAvatar: true,
            renderMode: WorldAvatarRenderMode.NeverRender));

        Assert.False(items.Single(item => item.Action == WorldContextMenuAction.RenderNormal).IsChecked);
        Assert.False(items.Single(item => item.Action == WorldContextMenuAction.RenderAlways).IsChecked);
        Assert.True(items.Single(item => item.Action == WorldContextMenuAction.RenderNever).IsChecked);
    }

    [Fact]
    public void TouchableSittableObjectsGetTouchSitPropertiesAndZoom()
    {
        var items = WorldObjectContextMenu.Build(Info(
            handlesTouch: true,
            clickAction: ObjectClickAction.Touch,
            isSittable: true,
            seated: true));

        Assert.Equal(
            new[]
            {
                WorldContextMenuAction.Touch,
                WorldContextMenuAction.SitHere,
                WorldContextMenuAction.StandUp,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.Properties,
                WorldContextMenuAction.ZoomIn,
            },
            items.Select(item => item.Action));
        Assert.Equal("Touch", items[0].Label);
        Assert.Equal("Stand up", items[2].Label);
    }

    [Theory]
    [InlineData(ObjectClickAction.Sit, WorldContextMenuAction.Sit, "Sit")]
    [InlineData(ObjectClickAction.Pay, WorldContextMenuAction.Pay, "Pay")]
    [InlineData(ObjectClickAction.Touch, WorldContextMenuAction.Touch, "Touch")]
    public void ClickActionChoosesTheExecutablePrimaryEntry(
        ObjectClickAction clickAction,
        WorldContextMenuAction expectedAction,
        string expectedLabel)
    {
        var items = WorldObjectContextMenu.Build(Info(handlesTouch: false, clickAction: clickAction));

        var interaction = items[0];
        Assert.Equal(expectedAction, interaction.Action);
        Assert.Equal(expectedLabel, interaction.Label);
    }

    [Theory]
    [InlineData(ObjectClickAction.Buy)]
    [InlineData(ObjectClickAction.Open)]
    [InlineData(ObjectClickAction.Play)]
    [InlineData(ObjectClickAction.OpenMedia)]
    public void UnimplementedClickActionsFallBackToTouchOrDisappear(ObjectClickAction clickAction)
    {
        var withoutTouch = WorldObjectContextMenu.Build(Info(handlesTouch: false, clickAction: clickAction));
        Assert.DoesNotContain(withoutTouch, item => item.Action is WorldContextMenuAction.Touch);

        var withTouch = WorldObjectContextMenu.Build(Info(handlesTouch: true, clickAction: clickAction));
        Assert.Equal(WorldContextMenuAction.Touch, withTouch[0].Action);
        Assert.Equal("Touch", withTouch[0].Label);
    }

    [Theory]
    [InlineData(ObjectClickAction.Disabled)]
    [InlineData(ObjectClickAction.Ignore)]
    public void DisabledClickActionsSuppressTheInteractionEntry(ObjectClickAction clickAction)
    {
        var items = WorldObjectContextMenu.Build(Info(handlesTouch: true, clickAction: clickAction));

        Assert.DoesNotContain(items, item => item.Action is WorldContextMenuAction.Touch or WorldContextMenuAction.Sit);
    }

    [Fact]
    public void PlainObjectAlwaysKeepsPropertiesAndZoom()
    {
        var items = WorldObjectContextMenu.Build(Info(handlesTouch: false));

        Assert.Equal(
            new[] { WorldContextMenuAction.Properties, WorldContextMenuAction.ZoomIn },
            items.Select(item => item.Action));
        Assert.True(items[1].IsEnabled);
    }

    private static WorldObjectContextMenuInfo Info(
        bool hasObject = true,
        bool isAvatar = false,
        bool isAttachment = false,
        bool handlesTouch = false,
        ObjectClickAction? clickAction = null,
        bool isSittable = false,
        bool seated = false,
        bool canFocus = true,
        WorldAvatarRenderMode renderMode = WorldAvatarRenderMode.Normal)
    {
        return new WorldObjectContextMenuInfo(
            hasObject,
            isAvatar,
            isAttachment,
            handlesTouch,
            clickAction,
            isSittable,
            seated,
            canFocus,
            renderMode);
    }
}
