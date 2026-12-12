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
    public void AvatarMenuOffersSocialRenderModesAndSkeletonReset()
    {
        var items = WorldObjectContextMenu.Build(Info(isAvatar: true, handlesTouch: true, isSittable: true, seated: true));

        Assert.Equal(
            new[]
            {
                WorldContextMenuAction.Profile,
                WorldContextMenuAction.InstantMessage,
                WorldContextMenuAction.AddFriend,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.ZoomIn,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.RenderNormal,
                WorldContextMenuAction.RenderAlways,
                WorldContextMenuAction.RenderNever,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.ResetSkeleton,
                WorldContextMenuAction.ResetSkeletonAndAnimations,
                WorldContextMenuAction.ReloadAvatar,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.Block,
                WorldContextMenuAction.Report,
            },
            items.Select(item => item.Action));
        Assert.Equal("IM", items[1].Label);
        Assert.True(items[2].IsEnabled);
        Assert.True(items[6].IsChecked);
        Assert.False(items[7].IsChecked);
        Assert.False(items[8].IsChecked);
        // The skeleton recovery actions mirror the official avatar menu and always enable for avatars.
        Assert.Equal("Reset Skeleton", items[10].Label);
        Assert.True(items[10].IsEnabled);
        Assert.Equal("Reset Skeleton and Animations", items[11].Label);
        Assert.True(items[11].IsEnabled);
        Assert.Equal("Reload Avatar", items[12].Label);
        Assert.True(items[12].IsEnabled);
        Assert.Equal("Block", items[14].Label);
        Assert.Equal("Report…", items[15].Label);
    }

    [Fact]
    public void SelfAvatarMenuOffersMovementAnimationAndSkeletonActions()
    {
        var items = WorldObjectContextMenu.Build(Info(isAvatar: true, isSelf: true));

        Assert.Equal(
            new[]
            {
                WorldContextMenuAction.SitStand,
                WorldContextMenuAction.FlyLand,
                WorldContextMenuAction.StopAnimations,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.ZoomIn,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.RenderNormal,
                WorldContextMenuAction.RenderAlways,
                WorldContextMenuAction.RenderNever,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.ResetSkeleton,
                WorldContextMenuAction.ResetSkeletonAndAnimations,
            },
            items.Select(item => item.Action));
        Assert.Equal("Sit", items[0].Label);
        Assert.Equal("Fly", items[1].Label);
        Assert.Equal("Stop animations", items[2].Label);
        Assert.DoesNotContain(items, item => item.Action == WorldContextMenuAction.ReloadAvatar);
    }

    [Fact]
    public void SelfMenuLabelsFollowSeatedAndFlyingState()
    {
        var items = WorldObjectContextMenu.Build(Info(
            isAvatar: true,
            isSelf: true,
            isSeated: true,
            isFlying: true));

        Assert.Equal("Stand", items[0].Label);
        Assert.Equal("Land", items[1].Label);
    }

    [Fact]
    public void AddFriendDisablesForAnExistingFriend()
    {
        var items = WorldObjectContextMenu.Build(Info(isAvatar: true, isFriend: true));

        var addFriend = Assert.Single(items, item => item.Action == WorldContextMenuAction.AddFriend);
        Assert.False(addFriend.IsEnabled);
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
                WorldContextMenuAction.TakeCopy,
                WorldContextMenuAction.Delete,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.Properties,
                WorldContextMenuAction.ZoomIn,
            },
            items.Select(item => item.Action));
        Assert.Equal("Touch", items[0].Label);
        Assert.Equal("Stand up", items[2].Label);
        // Take is hidden without permission; Take copy and Delete stay visible but disabled.
        Assert.False(items[3].IsEnabled);
        Assert.False(items[4].IsEnabled);
    }

    [Fact]
    public void OwnedObjectsOfferTakeTakeCopyAndDelete()
    {
        var items = WorldObjectContextMenu.Build(Info(canTake: true, canDelete: true));

        Assert.Equal(
            new[]
            {
                WorldContextMenuAction.Take,
                WorldContextMenuAction.TakeCopy,
                WorldContextMenuAction.Delete,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.Properties,
                WorldContextMenuAction.ZoomIn,
            },
            items.Select(item => item.Action));
        Assert.Equal("Take", items[0].Label);
        Assert.Equal("Take copy", items[1].Label);
        Assert.Equal("Delete", items[2].Label);
        Assert.All(items.Take(3), item => Assert.True(item.IsEnabled));
    }

    [Fact]
    public void AttachmentsNeverOfferTakeOrDelete()
    {
        var items = WorldObjectContextMenu.Build(Info(isAttachment: true, canTake: true, canDelete: true));

        Assert.DoesNotContain(items, item => item.Action == WorldContextMenuAction.Take);
        Assert.DoesNotContain(items, item => item.Action == WorldContextMenuAction.TakeCopy);
        Assert.DoesNotContain(items, item => item.Action == WorldContextMenuAction.Delete);
    }

    [Theory]
    [InlineData(ObjectClickAction.Sit, WorldContextMenuAction.Sit, "Sit")]
    [InlineData(ObjectClickAction.Pay, WorldContextMenuAction.Pay, "Pay")]
    [InlineData(ObjectClickAction.Buy, WorldContextMenuAction.Buy, "Buy…")]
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

    [Fact]
    public void ForSaleObjectsOfferTheBuyEntryWithTheirPrice()
    {
        var forSale = WorldObjectContextMenu.Build(Info(
            handlesTouch: false,
            saleType: ObjectSaleType.Copy,
            salePrice: 500));
        var buy = Assert.Single(forSale, item => item.Action == WorldContextMenuAction.Buy);
        Assert.Equal("Buy… (L$500)", buy.Label);

        var free = WorldObjectContextMenu.Build(Info(
            handlesTouch: false,
            saleType: ObjectSaleType.Original,
            salePrice: 0));
        Assert.Equal("Buy…", Assert.Single(free, item => item.Action == WorldContextMenuAction.Buy).Label);

        var notForSale = WorldObjectContextMenu.Build(Info(handlesTouch: false));
        Assert.DoesNotContain(notForSale, item => item.Action == WorldContextMenuAction.Buy);
    }

    [Theory]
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

    [Fact]
    public void OpenObjectsOfferTheContentsEntryWhenAllowOpenPasses()
    {
        var openable = WorldObjectContextMenu.Build(Info(clickAction: ObjectClickAction.Open, canOpen: true));
        Assert.Equal(WorldContextMenuAction.OpenContents, openable[0].Action);
        Assert.Equal("Open", openable[0].Label);

        var blocked = WorldObjectContextMenu.Build(Info(clickAction: ObjectClickAction.Open, canOpen: false));
        Assert.DoesNotContain(blocked, item => item.Action == WorldContextMenuAction.OpenContents);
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
            new[]
            {
                WorldContextMenuAction.TakeCopy,
                WorldContextMenuAction.Delete,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.Properties,
                WorldContextMenuAction.ZoomIn,
            },
            items.Select(item => item.Action));
        Assert.True(items[4].IsEnabled);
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
        WorldAvatarRenderMode renderMode = WorldAvatarRenderMode.Normal,
        ObjectSaleType saleType = ObjectSaleType.NotForSale,
        int salePrice = 0,
        bool canOpen = false,
        bool canTake = false,
        bool canDelete = false,
        bool isFriend = false,
        bool isSelf = false,
        bool isSeated = false,
        bool isFlying = false)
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
            renderMode,
            saleType,
            salePrice,
            canOpen,
            canTake,
            canDelete,
            isFriend,
            isSelf,
            isSeated,
            isFlying);
    }
}
