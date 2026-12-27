using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldObjectContextMenuTests
{
    [Fact]
    public void EditIsGreyedWhenRlvForbidsIt()
    {
        var info = Info(hasObject: true) with { CanEdit = true };
        Assert.True(WorldObjectContextMenu.Build(info).Single(item => item.Action == WorldContextMenuAction.EditObject).IsEnabled);
        Assert.False(WorldObjectContextMenu.Build(info with { EditPermitted = false }).Single(item => item.Action == WorldContextMenuAction.EditObject).IsEnabled);
    }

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
    public void GroundMenuOffersLandActionsFromTheCurrentParcel()
    {
        var items = WorldObjectContextMenu.Build(Info(
            hasObject: false,
            landLocalId: 42,
            landForSale: true,
            landSalePrice: 1200,
            landUsesPassList: true,
            landPassPrice: 25));

        Assert.Equal(
            new[]
            {
                WorldContextMenuAction.AboutLand,
                WorldContextMenuAction.BuyLand,
                WorldContextMenuAction.BuyPass,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.SitHere,
                WorldContextMenuAction.ZoomIn,
            },
            items.Select(item => item.Action));
        Assert.Equal("About Land…", items[0].Label);
        Assert.Equal("Buy This Land… (L$1,200)", items[1].Label);
        Assert.Equal("Buy Pass… (L$25)", items[2].Label);
    }

    [Fact]
    public void OwnedLandHidesPurchaseEntries()
    {
        var items = WorldObjectContextMenu.Build(Info(
            hasObject: false,
            landLocalId: 42,
            landForSale: true,
            landSalePrice: 1200,
            landUsesPassList: true,
            landPassPrice: 25,
            landOwnedBySelf: true));

        Assert.DoesNotContain(items, item => item.Action == WorldContextMenuAction.BuyLand);
        Assert.DoesNotContain(items, item => item.Action == WorldContextMenuAction.BuyPass);
        Assert.Contains(items, item => item.Action == WorldContextMenuAction.AboutLand);

        var notForSale = WorldObjectContextMenu.Build(Info(hasObject: false, landLocalId: 42));
        Assert.DoesNotContain(notForSale, item => item.Action == WorldContextMenuAction.BuyLand);
        Assert.DoesNotContain(notForSale, item => item.Action == WorldContextMenuAction.BuyPass);
    }

    [Fact]
    public void BuildMenuPutsCopiesOfWhatWasRememberedFirst()
    {
        var ground = Info(hasObject: false, landLocalId: 42, canBuild: true) with { CopySourceName = "Chair" };
        Assert.Equal(
            [WorldContextMenuAction.PlaceCopies, WorldContextMenuAction.Separator, WorldContextMenuAction.CreatePrimitive],
            Assert.Single(WorldObjectContextMenu.Build(ground), item => item.Label == "Build").Children!.Take(3).Select(item => item.Action));

        var info = Info(canBuild: true) with { CopySourceName = "Chair" };
        var build = Assert.Single(WorldObjectContextMenu.Build(info), item => item.Label == "Build").Children!;
        Assert.Equal(
            [WorldContextMenuAction.PlaceCopies, WorldContextMenuAction.PlaceCopiesTurned, WorldContextMenuAction.Separator, WorldContextMenuAction.CreatePrimitive],
            build.Take(4).Select(item => item.Action));
        Assert.Equal("Copy of Chair", build[0].Label);

        Assert.Contains(WorldObjectContextMenu.Build(Info(ownedBySelf: true, canCopy: true)), item => item.Action == WorldContextMenuAction.RememberForCopies);
        Assert.DoesNotContain(WorldObjectContextMenu.Build(Info(ownedBySelf: true)), item => item.Action == WorldContextMenuAction.RememberForCopies);
        Assert.DoesNotContain(WorldObjectContextMenu.Build(Info(canCopy: true)), item => item.Action == WorldContextMenuAction.RememberForCopies);
    }

    [Fact]
    public void CopiesGoToThePointOnTheGroundAndPastTheSurfaceOfAnObject()
    {
        var point = new System.Numerics.Vector3(10, 10, 20);
        var camera = new System.Numerics.Vector3(10, 10, 25);

        var land = LibFopSLop.Avalonia.ViewModels.MainViewModel.CopyRay(point, camera, Guid.Empty, turnLikeTarget: false);
        Assert.True(land.BypassRaycast);
        Assert.Equal(point, land.RayEnd);
        Assert.False(land.CopyRotates);

        var target = Guid.NewGuid();
        var top = LibFopSLop.Avalonia.ViewModels.MainViewModel.CopyRay(point, camera, target, turnLikeTarget: true);
        Assert.False(top.BypassRaycast);
        Assert.Equal(target, top.RayTargetId);
        Assert.Equal(camera, top.RayStart);
        Assert.Equal(new System.Numerics.Vector3(10, 10, 19), top.RayEnd);
        Assert.True(top.CopyRotates);

        // Without a camera, or with one in the point, it comes from above
        Assert.Equal(new System.Numerics.Vector3(10, 10, 22), LibFopSLop.Avalonia.ViewModels.MainViewModel.CopyRay(point, null, target, false).RayStart);
        Assert.Equal(new System.Numerics.Vector3(10, 10, 19), LibFopSLop.Avalonia.ViewModels.MainViewModel.CopyRay(point, point, target, false).RayEnd);
    }

    [Fact]
    public void GroundMenuOffersBuildShapeSubmenuWhenTheParcelAllowsBuilding()
    {
        var items = WorldObjectContextMenu.Build(Info(hasObject: false, landLocalId: 42, canBuild: true));
        var build = Assert.Single(items, item => item.Label == "Build");
        Assert.Equal(WorldContextMenuAction.Submenu, build.Action);
        Assert.NotNull(build.Children);
        // floater_tools.xml order: Cube, Prism, Pyramid, Tetrahedron, Cylinder, Hemicylinder,
        // Cone, Hemicone, Sphere, Hemisphere, Torus, Tube, Ring.
        Assert.Equal(
            new[]
            {
                "Cube", "Prism", "Pyramid", "Tetrahedron", "Cylinder", "Hemicylinder",
                "Cone", "Hemicone", "Sphere", "Hemisphere", "Torus", "Tube", "Ring",
            },
            build.Children!.Select(child => child.Label));
        Assert.All(build.Children!, child => Assert.Equal(WorldContextMenuAction.CreatePrimitive, child.Action));
        var cube = build.Children![0];
        Assert.Equal(PrimitiveKind.Cube, cube.Primitive);
        var hemiCylinder = build.Children![5];
        Assert.Equal(PrimitiveKind.CylinderHemi, hemiCylinder.Primitive);

        // No parcel info or no build permission: Build is absent, matching EnableEdit.
        Assert.DoesNotContain(
            WorldObjectContextMenu.Build(Info(hasObject: false, canBuild: true)),
            item => item.Label == "Build");
        Assert.DoesNotContain(
            WorldObjectContextMenu.Build(Info(hasObject: false, landLocalId: 42)),
            item => item.Label == "Build");
    }

    [Fact]
    public void WorldObjectsOfferBuildButAttachmentsDoNot()
    {
        var items = WorldObjectContextMenu.Build(Info(canBuild: true));
        var build = Assert.Single(items, item => item.Label == "Build");
        Assert.Equal(WorldContextMenuAction.Submenu, build.Action);
        Assert.Equal(13, build.Children!.Count);
        Assert.Equal(PrimitiveKind.Sphere, build.Children!.Single(child => child.Label == "Sphere").Primitive);

        Assert.DoesNotContain(
            WorldObjectContextMenu.Build(Info(canBuild: true, isAttachment: true)),
            item => item.Label == "Build");
        Assert.DoesNotContain(
            WorldObjectContextMenu.Build(Info(canBuild: false)),
            item => item.Label == "Build");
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
                WorldContextMenuAction.Submenu,
                WorldContextMenuAction.Pay,
                WorldContextMenuAction.GiveItem,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.ZoomIn,
                WorldContextMenuAction.TurnToward,
                WorldContextMenuAction.WornList,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.RenderNormal,
                WorldContextMenuAction.RenderAlways,
                WorldContextMenuAction.RenderNever,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.ResetSkeleton,
                WorldContextMenuAction.ResetSkeletonAndAnimations,
                WorldContextMenuAction.ReloadAvatar,
                WorldContextMenuAction.DumpAvatarXml,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.Block,
                WorldContextMenuAction.Report,
                WorldContextMenuAction.FreezeAvatar,
                WorldContextMenuAction.EjectAvatar,
                WorldContextMenuAction.RenderExceptions,
            },
            items.Select(item => item.Action));
        Assert.Equal("IM", items[1].Label);
        Assert.True(items[2].IsEnabled);
        // No group with invite power: Invite to Group stays visible but disabled.
        Assert.Equal("Invite to Group", items[3].Label);
        Assert.False(items[3].IsEnabled);
        Assert.Equal("Pay…", items[4].Label);
        Assert.Equal("Give Item…", items[5].Label);
        Assert.True(items[11].IsChecked);
        Assert.False(items[12].IsChecked);
        Assert.False(items[13].IsChecked);
        // The skeleton recovery actions mirror the official avatar menu and always enable for avatars.
        Assert.Equal("Reset Skeleton", items[15].Label);
        Assert.True(items[15].IsEnabled);
        Assert.Equal("Reset Skeleton and Animations", items[16].Label);
        Assert.True(items[16].IsEnabled);
        Assert.Equal("Reload Avatar", items[17].Label);
        Assert.True(items[17].IsEnabled);
        Assert.Equal("Dump XML", items[18].Label);
        Assert.True(items[18].IsEnabled);
        Assert.Equal("Block", items[20].Label);
        Assert.Equal("Report…", items[21].Label);
        // enable_freeze_eject is false without parcel control.
        Assert.False(items[22].IsEnabled);
        Assert.False(items[23].IsEnabled);
        Assert.DoesNotContain(items, item => item.Action == WorldContextMenuAction.AttachmentProperties);
    }

    [Fact]
    public void AvatarMenuOffersToUnblockABlockedResident()
    {
        var items = WorldObjectContextMenu.Build(Info(isAvatar: true) with { IsMuted = true, CanGive = false });

        Assert.Equal("Unblock", items.Single(item => item.Action == WorldContextMenuAction.Unblock).Label);
        Assert.DoesNotContain(items, item => item.Action == WorldContextMenuAction.Block);
        Assert.False(items.Single(item => item.Action == WorldContextMenuAction.GiveItem).IsEnabled);
    }

    [Fact]
    public void AvatarMenuListsInviteGroupsModerationAndAttachmentProfile()
    {
        var group = new WorldContextMenuGroup(Guid.NewGuid(), "Bad Coders");
        var items = WorldObjectContextMenu.Build(Info(isAvatar: true) with
        {
            InviteGroups = [group],
            CanModerate = true,
            IsAttachment = true,
            IsOtherAttachment = true,
        });

        var invite = items.Single(item => item.Label == "Invite to Group");
        Assert.True(invite.IsEnabled);
        var leaf = Assert.Single(invite.Children!);
        Assert.Equal(WorldContextMenuAction.InviteToGroup, leaf.Action);
        Assert.Equal(group.Id, leaf.TargetId);
        Assert.Equal("Bad Coders", leaf.Label);
        Assert.True(items.Single(item => item.Action == WorldContextMenuAction.FreezeAvatar).IsEnabled);
        Assert.True(items.Single(item => item.Action == WorldContextMenuAction.EjectAvatar).IsEnabled);
        Assert.Equal("Object Profile", items.Single(item => item.Action == WorldContextMenuAction.AttachmentProperties).Label);
    }

    [Fact]
    public void SelfAvatarMenuOffersMovementAnimationAndSkeletonActions()
    {
        var items = WorldObjectContextMenu.Build(Info(isAvatar: true, isSelf: true));

        Assert.Equal(
            new[]
            {
                WorldContextMenuAction.NowWearing,
                WorldContextMenuAction.MyOutfits,
                WorldContextMenuAction.HoverHeight,
                WorldContextMenuAction.EditShape,
                WorldContextMenuAction.EditOutfit,
                WorldContextMenuAction.Submenu,
                WorldContextMenuAction.Separator,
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
                WorldContextMenuAction.DumpAvatarXml,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.Profile,
            },
            items.Select(item => item.Action));
        Assert.Equal("Now wearing…", items[0].Label);
        Assert.Equal("Shape…", items[3].Label);
        Assert.Equal("Edit outfit parts…", items[4].Label);
        Assert.Equal("Take off", items[5].Label);
        Assert.Equal("Sit", items[7].Label);
        Assert.Equal("Fly", items[8].Label);
        Assert.Equal("Stop animations", items[9].Label);
        Assert.Equal("View Profile", items[^1].Label);
        Assert.DoesNotContain(items, item => item.Action == WorldContextMenuAction.ReloadAvatar);
    }

    [Fact]
    public void SelfTakeOffSubmenuEnablesWornClothingAndDetachAll()
    {
        var items = WorldObjectContextMenu.Build(Info(isAvatar: true, isSelf: true) with
        {
            TakeOffClothing =
            [
                new WorldContextMenuClothing("shirt", "Shirt", IsWorn: true),
                new WorldContextMenuClothing("pants", "Pants", IsWorn: false),
                new WorldContextMenuClothing("all", "All Clothes", IsWorn: true),
            ],
            HasWornAttachments = false,
        });

        var takeOff = items.Single(item => item.Label == "Take off").Children!;
        var clothes = takeOff[0];
        Assert.Equal("Clothes", clothes.Label);
        Assert.True(clothes.IsEnabled);
        Assert.Equal(["shirt", "pants", "all"], clothes.Children!.Select(child => child.Tag));
        Assert.Equal([true, false, true], clothes.Children!.Select(child => child.IsEnabled));
        Assert.Equal(WorldContextMenuAction.DetachAll, takeOff[3].Action);
        Assert.False(takeOff[3].IsEnabled);
    }

    [Fact]
    public void SelfTakeOffListsHudAndBodyPointsEnabledWhenFilled()
    {
        var items = WorldObjectContextMenu.Build(Info(isAvatar: true, isSelf: true) with
        {
            FilledAttachPoints = new HashSet<AttachmentPoint> { AttachmentPoint.Chest, AttachmentPoint.HudTop },
            HasWornAttachments = true,
        });

        var takeOff = items.Single(item => item.Label == "Take off").Children!;
        var hud = takeOff.Single(item => item.Label == "HUD");
        Assert.True(hud.IsEnabled);
        Assert.Equal(8, hud.Children!.Count);
        Assert.All(hud.Children!, leaf => Assert.Equal(WorldContextMenuAction.DetachFromPoint, leaf.Action));
        Assert.Equal([AttachmentPoint.HudTop], hud.Children!.Where(leaf => leaf.IsEnabled).Select(leaf => leaf.AttachPoint!.Value));

        var detach = takeOff.Single(item => item.Label == "Detach");
        Assert.True(detach.IsEnabled);
        var torso = detach.Children!.Single(group => group.Label == "Torso");
        Assert.True(torso.IsEnabled);
        Assert.True(torso.Children!.Single(leaf => leaf.AttachPoint == AttachmentPoint.Chest).IsEnabled);
        Assert.False(torso.Children!.Single(leaf => leaf.AttachPoint == AttachmentPoint.Spine).IsEnabled);
        Assert.False(detach.Children!.Single(group => group.Label == "Head").IsEnabled);
        Assert.True(takeOff[^1].IsEnabled);
    }

    [Fact]
    public void SelfMenuLabelsFollowSeatedAndFlyingState()
    {
        var items = WorldObjectContextMenu.Build(Info(
            isAvatar: true,
            isSelf: true,
            isSeated: true,
            isFlying: true));

        Assert.Equal("Stand", items.Single(item => item.Action == WorldContextMenuAction.SitStand).Label);
        Assert.Equal("Land", items.Single(item => item.Action == WorldContextMenuAction.FlyLand).Label);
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
                WorldContextMenuAction.Take,
                WorldContextMenuAction.TakeCopy,
                WorldContextMenuAction.Delete,
                WorldContextMenuAction.MuteObject,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.Properties,
                WorldContextMenuAction.InspectObject,
                WorldContextMenuAction.ReloadObjectTextures,
                WorldContextMenuAction.ZoomIn,
            },
            items.Select(item => item.Action));
        Assert.Equal("Touch", items[0].Label);
        Assert.Equal("Stand up", items[2].Label);
        // Take stays visible but disabled without permission (Object.VisibleTake is its enable
        // predicate); Take copy and Delete stay visible but disabled too.
        Assert.False(items[3].IsEnabled);
        Assert.False(items[4].IsEnabled);
        Assert.False(items[5].IsEnabled);
    }

    [Fact]
    public void EveryWorldObjectOffersSitHereEvenWithoutASitTarget()
    {
        var plain = WorldObjectContextMenu.Build(Info(isSittable: false));
        Assert.Equal(WorldContextMenuAction.SitHere, plain[0].Action);

        // Attachments are worn, not world volume; their avatar menu handles sitting on the wearer.
        var attachment = WorldObjectContextMenu.Build(Info(isAttachment: true));
        Assert.DoesNotContain(attachment, item => item.Action == WorldContextMenuAction.SitHere);
    }

    [Fact]
    public void ReturnAndMuteObjectFollowTheirPredicates()
    {
        var returnable = WorldObjectContextMenu.Build(Info(canReturn: true));
        var returnItem = Assert.Single(returnable, item => item.Action == WorldContextMenuAction.Return);
        Assert.Equal("Return…", returnItem.Label);

        var notReturnable = WorldObjectContextMenu.Build(Info(canReturn: false));
        Assert.DoesNotContain(notReturnable, item => item.Action == WorldContextMenuAction.Return);

        var plain = WorldObjectContextMenu.Build(Info());
        Assert.Contains(plain, item => item.Action == WorldContextMenuAction.MuteObject);
        var muted = WorldObjectContextMenu.Build(Info(isMuted: true));
        Assert.Contains(muted, item => item.Action == WorldContextMenuAction.UnmuteObject
            && item.Label == "Unblock");
        Assert.DoesNotContain(muted, item => item.Action == WorldContextMenuAction.MuteObject);
        var attachment = WorldObjectContextMenu.Build(Info(isAttachment: true));
        Assert.DoesNotContain(attachment, item => item.Action == WorldContextMenuAction.MuteObject);
    }

    [Fact]
    public void DerenderIsOfferedForWorldObjectsWhenAllowed()
    {
        var derenderable = WorldObjectContextMenu.Build(Info(canDerender: true));
        var derender = Assert.Single(derenderable, item => item.Action == WorldContextMenuAction.Derender);
        Assert.Equal("Derender", derender.Label);
        Assert.True(derender.IsEnabled);

        var disabled = WorldObjectContextMenu.Build(Info(canDerender: false));
        Assert.DoesNotContain(disabled, item => item.Action == WorldContextMenuAction.Derender);
    }

    [Fact]
    public void WorldObjectsOfferObjectDetails()
    {
        var details = Assert.Single(WorldObjectContextMenu.Build(Info()), item => item.Action == WorldContextMenuAction.InspectObject);
        Assert.Equal("Object details…", details.Label);
        Assert.True(details.IsEnabled);
    }

    [Theory]
    [InlineData(0UL, "Unknown")]
    [InlineData(ulong.MaxValue, "Unknown")]
    public void CreationDatesWithoutDataShowUnknown(ulong microseconds, string expected)
    {
        Assert.Equal(expected, LibFopSLop.Avalonia.ViewModels.MainViewModel.FormatCreationDate(microseconds));
    }

    [Fact]
    public void CreationDatesAreMicrosecondsSinceTheEpoch()
    {
        var expected = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000).ToLocalTime()
            .ToString("G", System.Globalization.CultureInfo.CurrentCulture);
        Assert.Equal(expected, LibFopSLop.Avalonia.ViewModels.MainViewModel.FormatCreationDate(1_700_000_000_123_456UL));
    }

    [Fact]
    public void ObservedObjectsOfferRegionObjectsMapAndTeleportNavigation()
    {
        var items = WorldObjectContextMenu.Build(Info(canNavigate: true));
        Assert.Contains(items, item => item.Action == WorldContextMenuAction.ShowInRegionObjects
            && item.Label == "Show in Nearby Objects");
        Assert.Contains(items, item => item.Action == WorldContextMenuAction.ShowOnMap
            && item.Label == "Show on Map");
        Assert.Contains(items, item => item.Action == WorldContextMenuAction.TeleportToObject
            && item.Label == "Teleport to Object Location");

        var notObserved = WorldObjectContextMenu.Build(Info(canNavigate: false));
        Assert.DoesNotContain(notObserved, item => item.Action == WorldContextMenuAction.ShowInRegionObjects);
        var attachment = WorldObjectContextMenu.Build(Info(canNavigate: true, isAttachment: true));
        Assert.DoesNotContain(attachment, item => item.Action == WorldContextMenuAction.ShowInRegionObjects);
    }

    [Fact]
    public void PathfindingEntriesFollowTheRegionAndSelectionGates()
    {
        // Visible whenever the region grants RetrieveNavMeshSrc; enabled for editable linksets.
        var linksets = WorldObjectContextMenu.Build(Info(
            showPathfindingLinksets: true,
            enablePathfindingLinksets: true));
        var linksetItem = Assert.Single(linksets, item =>
            item.Action == WorldContextMenuAction.ShowInPathfindingLinksets);
        Assert.Equal("Show in Region Objects", linksetItem.Label);
        Assert.True(linksetItem.IsEnabled);
        Assert.DoesNotContain(linksets, item =>
            item.Action == WorldContextMenuAction.ShowInPathfindingCharacters);

        var disabled = WorldObjectContextMenu.Build(Info(showPathfindingLinksets: true));
        Assert.False(Assert.Single(disabled, item =>
            item.Action == WorldContextMenuAction.ShowInPathfindingLinksets).IsEnabled);

        // Characters are visible only when the gate passes (the same predicate as enable).
        var characters = WorldObjectContextMenu.Build(Info(
            showPathfindingLinksets: true,
            showPathfindingCharacters: true,
            enablePathfindingCharacters: true));
        var characterItem = Assert.Single(characters, item =>
            item.Action == WorldContextMenuAction.ShowInPathfindingCharacters);
        Assert.Equal("Show in characters", characterItem.Label);
        Assert.True(characterItem.IsEnabled);

        var none = WorldObjectContextMenu.Build(Info());
        Assert.DoesNotContain(none, item =>
            item.Action is WorldContextMenuAction.ShowInPathfindingLinksets
                or WorldContextMenuAction.ShowInPathfindingCharacters);
    }

    [Fact]
    public void SingleWorldObjectsOfferTheEditEntryFirst()
    {
        var items = WorldObjectContextMenu.Build(Info(canEdit: true));

        Assert.Equal(WorldContextMenuAction.EditObject, items[0].Action);
        Assert.Equal("Edit", items[0].Label);
        Assert.True(items[0].IsEnabled);
    }

    [Fact]
    public void MultiSelectionOffersEditButAttachmentsDoNot()
    {
        // menu_object.xml Object.Edit/EnableEdit enables the entry for any valid root selection; the
        // editor applies one delta across the whole selection.
        var multiple = WorldObjectContextMenu.Build(Info(canEdit: true, selectionRootCount: 2));
        var edit = Assert.Single(multiple, item => item.Action == WorldContextMenuAction.EditObject);
        Assert.Equal("Edit", edit.Label);
        Assert.True(edit.IsEnabled);

        var attachment = WorldObjectContextMenu.Build(Info(canEdit: false, isAttachment: true));
        Assert.DoesNotContain(attachment, item => item.Action == WorldContextMenuAction.EditObject);
    }

    [Fact]
    public void OwnedObjectsOfferTakeTakeCopyAndDelete()
    {
        var items = WorldObjectContextMenu.Build(Info(canTake: true, canCopy: true, canDelete: true));

        Assert.Equal(
            new[]
            {
                WorldContextMenuAction.SitHere,
                WorldContextMenuAction.Take,
                WorldContextMenuAction.TakeCopy,
                WorldContextMenuAction.Delete,
                WorldContextMenuAction.MuteObject,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.Properties,
                WorldContextMenuAction.InspectObject,
                WorldContextMenuAction.ReloadObjectTextures,
                WorldContextMenuAction.ZoomIn,
            },
            items.Select(item => item.Action));
        Assert.Equal("Take", items[1].Label);
        Assert.Equal("Take copy", items[2].Label);
        Assert.Equal("Delete", items[3].Label);
        Assert.All(items.Take(4), item => Assert.True(item.IsEnabled));
    }

    [Fact]
    public void NoCopyObjectsOfferTakeButDisableTakeCopy()
    {
        var items = WorldObjectContextMenu.Build(Info(canTake: true, canCopy: false, canDelete: true));

        var take = Assert.Single(items, item => item.Action == WorldContextMenuAction.Take);
        var copy = Assert.Single(items, item => item.Action == WorldContextMenuAction.TakeCopy);
        Assert.True(take.IsEnabled);
        Assert.False(copy.IsEnabled);
    }

    [Fact]
    public void MultipleSelectedRootsReplaceTakeWithCombinedAndSeparateVariants()
    {
        var items = WorldObjectContextMenu.Build(Info(
            canTake: true,
            canCopy: true,
            canDelete: true,
            selectionRootCount: 3));

        Assert.DoesNotContain(items, item => item.Action == WorldContextMenuAction.Take);
        Assert.DoesNotContain(items, item => item.Action == WorldContextMenuAction.TakeCopy);
        var combined = Assert.Single(items, item => item.Action == WorldContextMenuAction.TakeCombined);
        var copyCombined = Assert.Single(items, item => item.Action == WorldContextMenuAction.TakeCopyCombined);
        var separate = Assert.Single(items, item => item.Action == WorldContextMenuAction.TakeSeparate);
        var copySeparate = Assert.Single(items, item => item.Action == WorldContextMenuAction.TakeCopySeparate);
        Assert.Equal("Take as combined item", combined.Label);
        Assert.Equal("Take copy as combined item", copyCombined.Label);
        Assert.Equal("Take as separate items", separate.Label);
        Assert.Equal("Take copies as separate items", copySeparate.Label);
        Assert.True(combined.IsEnabled);
        Assert.True(copyCombined.IsEnabled);
        Assert.True(separate.IsEnabled);
        Assert.True(copySeparate.IsEnabled);
    }

    [Fact]
    public void MultipleSelectionVariantsStayVisibleButDisabledWithoutPermissions()
    {
        var items = WorldObjectContextMenu.Build(Info(
            canTake: false,
            canCopy: false,
            canDelete: false,
            selectionRootCount: 2));

        Assert.All(
            items.Where(item => item.Action is WorldContextMenuAction.TakeCombined
                or WorldContextMenuAction.TakeCopyCombined
                or WorldContextMenuAction.TakeSeparate
                or WorldContextMenuAction.TakeCopySeparate),
            item => Assert.False(item.IsEnabled));
    }

    [Fact]
    public void OwnedWorldObjectsOfferPutOnWithGroupedAttachmentPoints()
    {
        var items = WorldObjectContextMenu.Build(Info(canWear: true));
        var putOn = Assert.Single(items, item => item.Label == "Put on");
        Assert.Equal(WorldContextMenuAction.Submenu, putOn.Action);
        Assert.NotNull(putOn.Children);
        var children = putOn.Children!;
        Assert.Equal(
            new[] { "Wear", "Add", "Attach", "Attach HUD" },
            children.Select(child => child.Label));
        Assert.Equal(WorldContextMenuAction.AttachObject, children[0].Action);
        Assert.Equal(AttachmentPoint.Default, children[0].AttachPoint);
        Assert.False(children[0].AddToExisting);
        Assert.True(children[1].AddToExisting);

        // menu_object.xml groups the body points by body part; each leaf is an ObjectAttach.
        var attach = children[2];
        Assert.Equal(WorldContextMenuAction.Submenu, attach.Action);
        var head = Assert.Single(attach.Children!, group => group.Label == "Head");
        var skull = Assert.Single(head.Children!, point => point.Label == "Skull");
        Assert.Equal(WorldContextMenuAction.AttachObject, skull.Action);
        Assert.Equal(AttachmentPoint.Skull, skull.AttachPoint);

        var hud = children[3];
        Assert.Equal(8, hud.Children!.Count);
        Assert.Contains(hud.Children!, point => point.AttachPoint == AttachmentPoint.HudTop);

        // Attachments are already worn; unowned roots fail object_is_wearable.
        Assert.DoesNotContain(
            WorldObjectContextMenu.Build(Info(canWear: true, isAttachment: true)),
            item => item.Label == "Put on");
        Assert.DoesNotContain(
            WorldObjectContextMenu.Build(Info(canWear: false)),
            item => item.Label == "Put on");
    }

    [Fact]
    public void AttachPointsALockKeepsFreeAreGreyed()
    {
        var items = WorldObjectContextMenu.Build(Info(canWear: true) with { CanAttachTo = point => point != AttachmentPoint.Skull });
        var attach = items.Single(item => item.Label == "Put on").Children!.Single(item => item.Label == "Attach");
        var head = attach.Children!.Single(item => item.Label == "Head");
        Assert.True(head.IsEnabled);
        Assert.False(head.Children!.Single(item => item.Label == "Skull").IsEnabled);
        Assert.True(head.Children!.Single(item => item.Label == "Chin").IsEnabled);

        var all = WorldObjectContextMenu.Build(Info(canWear: true) with { CanAttachTo = static _ => false });
        Assert.False(all.Single(item => item.Label == "Put on").IsEnabled);
    }

    [Fact]
    public void ScriptedModifiableObjectsOfferTheToolsScriptsActions()
    {
        var items = WorldObjectContextMenu.Build(Info(canScript: true));
        var scripts = Assert.Single(items, item => item.Label == "Scripts");
        Assert.Equal(WorldContextMenuAction.Submenu, scripts.Action);
        Assert.Null(scripts.AttachPoint);
        // menu_viewer.xml Tools > Scripts order: four recompile targets, then reset/run/stop.
        Assert.Equal(
            new[]
            {
                "Recompile LSL Scripts (Mono)",
                "Recompile LSL Scripts (Legacy LSL)",
                "Recompile LSL Scripts (LSL on Lua)",
                "Recompile Lua Scripts",
                "Reset Scripts",
                "Set Scripts to Running",
                "Set Scripts to Not Running",
                "Delete Scripts…",
            },
            scripts.Children!.Select(child => child.Label));
        Assert.Equal(
            new[]
            {
                WorldContextMenuAction.CompileScriptsMono,
                WorldContextMenuAction.CompileScriptsLsl,
                WorldContextMenuAction.CompileScriptsLslLuau,
                WorldContextMenuAction.CompileScriptsLua,
                WorldContextMenuAction.ResetScripts,
                WorldContextMenuAction.StartScripts,
                WorldContextMenuAction.StopScripts,
                WorldContextMenuAction.DeleteScripts,
            },
            scripts.Children!.Select(child => child.Action));

        // EditableSelectedLua: the two Lua targets need the region's LuaScriptsEnabled feature.
        Assert.Equal(
            new[] { true, true, false, false, true, true, true, true },
            scripts.Children!.Select(child => child.IsEnabled));
        var luaScripts = Assert.Single(
            WorldObjectContextMenu.Build(Info(canScript: true) with { LuaScripts = true }),
            item => item.Label == "Scripts");
        Assert.All(luaScripts.Children!, child => Assert.True(child.IsEnabled));

        // Tools > Scripts only applies to world objects the agent can modify; attachments and
        // unscripted or foreign objects hide the submenu (QueueObjects' predicate).
        Assert.DoesNotContain(
            WorldObjectContextMenu.Build(Info(canScript: true, isAttachment: true)),
            item => item.Label == "Scripts");
        Assert.DoesNotContain(
            WorldObjectContextMenu.Build(Info(canScript: false)),
            item => item.Label == "Scripts");
    }

    [Fact]
    public void ObjectReportsAreOfferedForWorldObjects()
    {
        var items = WorldObjectContextMenu.Build(Info(canReportObject: true));
        var report = Assert.Single(items, item => item.Action == WorldContextMenuAction.ReportObject);
        Assert.Equal("Report Abuse…", report.Label);
        Assert.True(report.IsEnabled);
        // The object report sits with the Manage-style actions, before the object mute entry.
        var list = items.ToList();
        Assert.True(list.IndexOf(report) < list.FindIndex(item =>
            item.Action == WorldContextMenuAction.MuteObject));

        Assert.DoesNotContain(
            WorldObjectContextMenu.Build(Info(canReportObject: true, isAttachment: true)),
            item => item.Action == WorldContextMenuAction.ReportObject);
        Assert.DoesNotContain(
            WorldObjectContextMenu.Build(Info(canReportObject: false)),
            item => item.Action == WorldContextMenuAction.ReportObject);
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
    public void MoneyTakingObjectsOfferPayWithoutDuplicatingThePayClickAction()
    {
        var taking = WorldObjectContextMenu.Build(Info(
            handlesTouch: true,
            clickAction: ObjectClickAction.Touch,
            takesMoney: true));
        Assert.Equal("Pay…", Assert.Single(taking, item => item.Action == WorldContextMenuAction.Pay).Label);

        // A Pay click action already contributed the primary entry; the money flag must not add a second.
        var payAction = WorldObjectContextMenu.Build(Info(
            handlesTouch: false,
            clickAction: ObjectClickAction.Pay,
            takesMoney: true));
        Assert.Single(payAction, item => item.Action == WorldContextMenuAction.Pay);

        var plain = WorldObjectContextMenu.Build(Info(handlesTouch: true));
        Assert.DoesNotContain(plain, item => item.Action == WorldContextMenuAction.Pay);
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
                WorldContextMenuAction.SitHere,
                WorldContextMenuAction.Take,
                WorldContextMenuAction.TakeCopy,
                WorldContextMenuAction.Delete,
                WorldContextMenuAction.MuteObject,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.Properties,
                WorldContextMenuAction.InspectObject,
                WorldContextMenuAction.ReloadObjectTextures,
                WorldContextMenuAction.ZoomIn,
            },
            items.Select(item => item.Action));
        Assert.True(items[8].IsEnabled);
    }

    [Fact]
    public void ParticleOwnersGetTheBlockParticleOwnerEntry()
    {
        var owner = Guid.NewGuid();
        var objectMenu = WorldObjectContextMenu.Build(Info(isAttachment: true) with { ParticleOwnerId = owner });
        var item = Assert.Single(objectMenu, entry => entry.Action == WorldContextMenuAction.BlockParticleOwner);
        Assert.Equal("Block Particle Owner", item.Label);
        Assert.True(item.IsEnabled);
        Assert.Equal(WorldContextMenuAction.BlockParticleOwner, objectMenu[^1].Action);
        Assert.Equal(WorldContextMenuAction.Separator, objectMenu[^2].Action);

        // The ground/land menu offers it too (menu_land.xml:68-76).
        var ground = WorldObjectContextMenu.Build(
            Info(hasObject: false, canFocus: false) with { ParticleOwnerId = owner });
        Assert.Equal(WorldContextMenuAction.BlockParticleOwner, ground[^1].Action);

        var none = WorldObjectContextMenu.Build(Info());
        Assert.DoesNotContain(none, entry => entry.Action == WorldContextMenuAction.BlockParticleOwner);
    }

    [Fact]
    public void OwnedAttachmentsOpenTheAttachmentSelfMenu()
    {
        var items = WorldObjectContextMenu.Build(Info(
            isAvatar: true,
            isAttachment: true,
            handlesTouch: true,
            isSelf: true,
            isSelfAttachment: true,
            canDetach: true));

        // menu_attachment_self.xml order: detach/touch, inventory and favourites, the self outfit head,
        // the sit/fly/skeleton tail and Drop item last; no avatar profile or render-mode entries.
        Assert.Equal(
            new[]
            {
                WorldContextMenuAction.EditObject,
                WorldContextMenuAction.DetachAttachment,
                WorldContextMenuAction.TouchAttachment,
                WorldContextMenuAction.TryModel,
                WorldContextMenuAction.ShowAttachmentInInventory,
                WorldContextMenuAction.AddAttachmentFavorite,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.NowWearing,
                WorldContextMenuAction.MyOutfits,
                WorldContextMenuAction.HoverHeight,
                WorldContextMenuAction.EditShape,
                WorldContextMenuAction.EditOutfit,
                WorldContextMenuAction.Submenu,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.SitStand,
                WorldContextMenuAction.FlyLand,
                WorldContextMenuAction.StopAnimations,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.ResetSkeleton,
                WorldContextMenuAction.ResetSkeletonAndAnimations,
                WorldContextMenuAction.DumpAvatarXml,
                WorldContextMenuAction.Separator,
                WorldContextMenuAction.DropAttachment,
            },
            items.Select(item => item.Action));
        Assert.True(items[1].IsEnabled);
        Assert.True(items[2].IsEnabled);
        // No inventory item known yet: Show in inventory, favourites and Drop are disabled.
        Assert.False(items[4].IsEnabled);
        Assert.False(items[5].IsEnabled);
        Assert.False(items[^1].IsEnabled);
        var favorite = WorldObjectContextMenu.Build(Info(isAvatar: true, isAttachment: true, isSelf: true, isSelfAttachment: true) with
        {
            HasAttachmentItem = true,
            AttachmentIsFavorite = true,
            CanDropAttachment = true,
        });
        Assert.Equal("Remove from favorites", favorite[5].Label);
        Assert.True(favorite[5].IsEnabled);
        Assert.True(favorite[^1].IsEnabled);
        Assert.DoesNotContain(items, item => item.Action == WorldContextMenuAction.Profile);
        Assert.DoesNotContain(items, item => item.Action == WorldContextMenuAction.RenderNormal);
    }

    [Fact]
    public void AttachmentSelfMenuKeepsUnavailableActionsVisibleButDisabled()
    {
        var items = WorldObjectContextMenu.Build(Info(
            isAvatar: true,
            isAttachment: true,
            isSelf: true,
            isSelfAttachment: true,
            canDetach: false));

        Assert.Equal("Edit item", items[0].Label);
        Assert.False(items[0].IsEnabled);
        Assert.Equal("Detach item", items[1].Label);
        Assert.False(items[1].IsEnabled);
        Assert.Equal("Touch item", items[2].Label);
        Assert.False(items[2].IsEnabled);
        var pbr = WorldObjectContextMenu.Build(Info(isAvatar: true, isAttachment: true, isSelf: true, isSelfAttachment: true, canEdit: true)
            with { ShowPbrMaterial = true, CanEditPbrMaterial = true });
        Assert.True(pbr[0].IsEnabled);
        Assert.Equal("Edit PBR material", pbr[1].Label);
    }

    [Fact]
    public void OpenAndPbrMaterialEntriesFollowTheirPredicates()
    {
        // Object.EnableOpen does not depend on the click action; an Open click action keeps one entry.
        var touch = WorldObjectContextMenu.Build(Info(handlesTouch: true, clickAction: ObjectClickAction.Touch) with { CanOpen = true });
        Assert.Single(touch, item => item.Action == WorldContextMenuAction.OpenContents);
        var open = WorldObjectContextMenu.Build(Info(clickAction: ObjectClickAction.Open) with { CanOpen = true });
        Assert.Single(open, item => item.Action == WorldContextMenuAction.OpenContents);
        Assert.DoesNotContain(WorldObjectContextMenu.Build(Info()), item => item.Action == WorldContextMenuAction.OpenContents);

        Assert.DoesNotContain(WorldObjectContextMenu.Build(Info()), item => item.Action == WorldContextMenuAction.EditPbrMaterial);
        var pbr = WorldObjectContextMenu.Build(Info() with { ShowPbrMaterial = true, CanEditPbrMaterial = false });
        Assert.False(pbr.Single(item => item.Action == WorldContextMenuAction.EditPbrMaterial).IsEnabled);

        // Animated objects get the control avatar's Reset Skeleton, right before Properties.
        Assert.DoesNotContain(WorldObjectContextMenu.Build(Info()), item => item.Action == WorldContextMenuAction.ResetObjectSkeleton);
        var animesh = WorldObjectContextMenu.Build(Info() with { IsAnimesh = true }).ToList();
        var reset = animesh.FindIndex(item => item.Action == WorldContextMenuAction.ResetObjectSkeleton);
        Assert.Equal(WorldContextMenuAction.Properties, animesh[reset + 1].Action);
    }

    [Fact]
    public void SaveBackToContentsFollowsTakeCopyOnlyForObjectsRezzedFromContents()
    {
        static List<string> Labels(IReadOnlyList<WorldContextMenuItem> items) => items.Select(item => item.Label).ToList();

        Assert.DoesNotContain("Save back to object contents", Labels(WorldObjectContextMenu.Build(Info())));

        var labels = Labels(WorldObjectContextMenu.Build(Info() with { CanSaveBackToContents = true }));
        Assert.Equal(labels.IndexOf("Take copy") + 1, labels.IndexOf("Save back to object contents"));

        // A multiple selection shows the combined/separate take entries and no save-back.
        Assert.DoesNotContain(
            "Save back to object contents",
            Labels(WorldObjectContextMenu.Build(Info() with { CanSaveBackToContents = true, SelectionRootCount = 2 })));
    }

    [Fact]
    public void RlvBuyDisablesBuyAndObjectPayAndDropsTheirClickActions()
    {
        var buy = WorldObjectContextMenu.Build(Info(clickAction: ObjectClickAction.Buy, handlesTouch: true, saleType: ObjectSaleType.Copy, salePrice: 10) with { CanBuyObjects = false });
        Assert.DoesNotContain(buy, item => item.Action == WorldContextMenuAction.Buy && item.IsEnabled);
        Assert.Contains(buy, item => item.Action == WorldContextMenuAction.Buy && item.IsEnabled == false);
        // The Buy click action falls back to touch for a touch-handling object (CLICK_ACTION_NONE).
        Assert.Contains(buy, item => item.Action == WorldContextMenuAction.Touch);

        var pay = WorldObjectContextMenu.Build(Info(clickAction: ObjectClickAction.Pay, takesMoney: true) with { CanBuyObjects = false });
        var payItems = pay.Where(item => item.Action == WorldContextMenuAction.Pay).ToList();
        Assert.Single(payItems);
        Assert.False(payItems[0].IsEnabled);
    }

    [Fact]
    public void RlvPayDisablesPayingAResident()
    {
        var items = WorldObjectContextMenu.Build(Info(isAvatar: true) with { CanPayResidents = false, CanMessage = false });
        Assert.False(items.Single(item => item.Action == WorldContextMenuAction.InstantMessage).IsEnabled);

        Assert.Contains(items, item => item.Action == WorldContextMenuAction.Pay && item.IsEnabled == false);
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
        bool isFlying = false,
        bool takesMoney = false,
        int landLocalId = 0,
        bool landForSale = false,
        int landSalePrice = 0,
        bool landUsesPassList = false,
        int landPassPrice = 0,
        bool landOwnedBySelf = false,
        bool canReturn = false,
        bool ownedBySelf = false,
        bool canDerender = false,
        bool canNavigate = false,
        bool isMuted = false,
        bool canWear = false,
        bool canScript = false,
        bool canReportObject = false,
        bool canBuild = false,
        bool canCopy = false,
        int selectionRootCount = 1,
        bool canEdit = false,
        bool isSelfAttachment = false,
        bool canDetach = false,
        bool showPathfindingLinksets = false,
        bool enablePathfindingLinksets = false,
        bool showPathfindingCharacters = false,
        bool enablePathfindingCharacters = false)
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
            isFlying,
            takesMoney,
            ParticleOwnerId: default,
            LandLocalId: landLocalId,
            LandForSale: landForSale,
            LandSalePrice: landSalePrice,
            LandUsesPassList: landUsesPassList,
            LandPassPrice: landPassPrice,
            LandOwnedBySelf: landOwnedBySelf,
            CanReturn: canReturn,
            OwnedBySelf: ownedBySelf,
            CanDerender: canDerender,
            CanNavigate: canNavigate,
            IsMuted: isMuted,
            CanWear: canWear,
            CanScript: canScript,
            CanReportObject: canReportObject,
            CanBuild: canBuild,
            CanCopy: canCopy,
            SelectionRootCount: selectionRootCount,
            CanEdit: canEdit,
            IsSelfAttachment: isSelfAttachment,
            CanDetach: canDetach,
            ShowPathfindingLinksets: showPathfindingLinksets,
            EnablePathfindingLinksets: enablePathfindingLinksets,
            ShowPathfindingCharacters: showPathfindingCharacters,
            EnablePathfindingCharacters: enablePathfindingCharacters);
    }
}
