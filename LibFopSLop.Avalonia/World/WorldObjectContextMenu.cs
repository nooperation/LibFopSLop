using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>Executable entries the world context menu can offer.</summary>
    public enum WorldContextMenuAction
    {
        Touch,
        Sit,
        Pay,
        Buy,
        OpenContents,
        SitHere,
        StandUp,
        Take,
        TakeCopy,
        Delete,
        ZoomIn,
        Properties,
        Profile,
        InstantMessage,
        AddFriend,
        Block,
        Report,
        SitStand,
        FlyLand,
        StopAnimations,
        RenderNormal,
        RenderAlways,
        RenderNever,
        ResetSkeleton,
        ResetSkeletonAndAnimations,
        ReloadAvatar,
        Separator,
    }

    /// <summary>One flat menu entry. Disabled entries stay visible; checked entries render as radio items.</summary>
    public sealed record WorldContextMenuItem(
        WorldContextMenuAction Action,
        string Label,
        bool IsEnabled = true,
        bool IsChecked = false);

    /// <summary>
    /// What the shell knows about the right-clicked target. The interaction fields mirror the click-action
    /// data the official viewer reads from the object (LLToolPie::handleLeftClickPick in
    /// indra/newview/lltoolpie.cpp); the menu only offers actions the viewer can actually execute.
    /// <paramref name="AvatarRenderMode"/> is the resident's saved visual-mute setting.
    /// </summary>
    public sealed record WorldObjectContextMenuInfo(
        bool HasObject,
        bool IsAvatar,
        bool IsAttachment,
        bool HandlesTouch,
        ObjectClickAction? ClickAction,
        bool IsSittable,
        bool IsSeatedOnSelection,
        bool CanFocus,
        WorldAvatarRenderMode AvatarRenderMode = WorldAvatarRenderMode.Normal,
        ObjectSaleType SaleType = ObjectSaleType.NotForSale,
        int SalePrice = 0,
        bool CanOpen = false,
        bool CanTake = false,
        bool CanDelete = false,
        bool IsFriend = false,
        bool IsSelf = false,
        bool IsSeated = false,
        bool IsFlying = false);

    /// <summary>
    /// Builds the flat equivalent of the official object/land pie menu. The official menu's core object
    /// entries are Touch (labelled by the object's click action), Sit Here, Stand Up, Properties and Zoom;
    /// avatars get Profile plus the per-resident render setting (LLToolPie::handleRightClickPick, the
    /// "Render" submenu backed by LLRenderMuteList).
    /// </summary>
    public static class WorldObjectContextMenu
    {
        public static IReadOnlyList<WorldContextMenuItem> Build(WorldObjectContextMenuInfo info)
        {
            ArgumentNullException.ThrowIfNull(info);
            var items = new List<WorldContextMenuItem>(12);

            void AddRenderModeItems()
            {
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.RenderNormal,
                    "Render normally",
                    IsChecked: info.AvatarRenderMode == WorldAvatarRenderMode.Normal));
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.RenderAlways,
                    "Always render",
                    IsChecked: info.AvatarRenderMode == WorldAvatarRenderMode.AlwaysRender));
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.RenderNever,
                    "Never render (jelly doll)",
                    IsChecked: info.AvatarRenderMode == WorldAvatarRenderMode.NeverRender));
            }

            if (info.HasObject == false)
            {
                // Ground and sky picks: the viewer can only sit where it is and focus the camera.
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.SitHere, "Sit here"));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.ZoomIn, "Zoom In", info.CanFocus));
                return items;
            }

            if (info.IsAvatar == true)
            {
                if (info.IsSelf == true)
                {
                    // The official self pie (menu_avatar_self.xml): sit/stand, fly/land, stop
                    // animations, skeleton reset and render settings. Wardrobe/outfit entries live in
                    // the inventory and outfit windows instead of the flat menu.
                    items.Add(new WorldContextMenuItem(
                        WorldContextMenuAction.SitStand,
                        info.IsSeated ? "Stand" : "Sit"));
                    items.Add(new WorldContextMenuItem(
                        WorldContextMenuAction.FlyLand,
                        info.IsFlying ? "Land" : "Fly"));
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.StopAnimations, "Stop animations"));
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.ZoomIn, "Zoom In", info.CanFocus));
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                    AddRenderModeItems();
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.ResetSkeleton, "Reset Skeleton"));
                    items.Add(new WorldContextMenuItem(
                        WorldContextMenuAction.ResetSkeletonAndAnimations,
                        "Reset Skeleton and Animations"));
                    return items;
                }

                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Profile, "Profile"));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.InstantMessage, "IM"));
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.AddFriend,
                    "Add Friend",
                    info.IsFriend == false));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.ZoomIn, "Zoom In", info.CanFocus));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                AddRenderModeItems();
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                // The avatar menu's skeleton recovery actions (llviewermenu.cpp LLAvatarResetSkeleton /
                // LLAvatarResetSkeletonAndAnimations, applied by LLHUDEffectResetSkeleton).
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.ResetSkeleton, "Reset Skeleton"));
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.ResetSkeletonAndAnimations,
                    "Reset Skeleton and Animations"));
                // LLAvatarEnableReload: reload is for other residents, not self.
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.ReloadAvatar,
                    "Reload Avatar",
                    info.IsSelf == false));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                // Social actions from menu_avatar_other.xml (Block/Report open the existing flows).
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Block, "Block"));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Report, "Report…"));
                return items;
            }

            if (ResolveInteraction(info) is { } interaction)
            {
                items.Add(interaction);
            }

            if (info.SaleType != ObjectSaleType.NotForSale)
            {
                // The official pie menu's Buy... entry (LLToolPie::handleRightClickPick) opens the buy
                // confirmation for for-sale objects.
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.Buy,
                    info.SalePrice > 0 ? $"Buy… (L${info.SalePrice:N0})" : "Buy…"));
            }

            if (info.IsSittable == true)
            {
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.SitHere, "Sit here"));
            }

            if (info.IsSeatedOnSelection == true)
            {
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.StandUp, "Stand up"));
            }

            if (info.IsAttachment == false)
            {
                // The official pie menu's take/delete group (menu_object.xml): Take is hidden unless
                // enabled (Object.VisibleTake), while Take copy and Delete stay visible with their
                // enable predicates (Tools.EnableTakeCopy, Object.EnableDelete).
                if (info.CanTake == true)
                {
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.Take, "Take"));
                }

                items.Add(new WorldContextMenuItem(WorldContextMenuAction.TakeCopy, "Take copy", info.CanTake));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Delete, "Delete", info.CanDelete));
            }

            if (items.Count > 0)
            {
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
            }

            items.Add(new WorldContextMenuItem(WorldContextMenuAction.Properties, "Properties…"));
            items.Add(new WorldContextMenuItem(WorldContextMenuAction.ZoomIn, "Zoom In", info.CanFocus));
            return items;
        }

        /// <summary>
        /// The primary interaction entry. Sit, Pay, Buy and Open have real client flows, so they keep
        /// their click-action label and action; Play and Open media need a media engine this viewer
        /// does not have, so an object that also handles touch falls back to the executable Touch
        /// action instead of advertising a dead entry.
        /// </summary>
        private static WorldContextMenuItem? ResolveInteraction(WorldObjectContextMenuInfo info)
        {
            return info.ClickAction switch
            {
                ObjectClickAction.Disabled or ObjectClickAction.Ignore => null,
                ObjectClickAction.Sit => new WorldContextMenuItem(WorldContextMenuAction.Sit, "Sit"),
                ObjectClickAction.Pay => new WorldContextMenuItem(WorldContextMenuAction.Pay, "Pay"),
                ObjectClickAction.Buy => new WorldContextMenuItem(WorldContextMenuAction.Buy, "Buy…"),
                ObjectClickAction.Touch => new WorldContextMenuItem(WorldContextMenuAction.Touch, "Touch"),
                ObjectClickAction.Open when info.CanOpen == true =>
                    new WorldContextMenuItem(WorldContextMenuAction.OpenContents, "Open"),
                _ => info.HandlesTouch == true
                    ? new WorldContextMenuItem(WorldContextMenuAction.Touch, "Touch")
                    : null,
            };
        }
    }
}
