using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>Executable entries the world context menu can offer.</summary>
    public enum WorldContextMenuAction
    {
        Touch,
        Sit,
        Pay,
        SitHere,
        StandUp,
        ZoomIn,
        Properties,
        Profile,
        RenderNormal,
        RenderAlways,
        RenderNever,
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
        WorldAvatarRenderMode AvatarRenderMode = WorldAvatarRenderMode.Normal);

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
            if (info.HasObject == false)
            {
                // Ground and sky picks: the viewer can only sit where it is and focus the camera.
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.SitHere, "Sit here"));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.ZoomIn, "Zoom In", info.CanFocus));
                return items;
            }

            if (info.IsAvatar == true)
            {
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Profile, "Profile"));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.ZoomIn, "Zoom In", info.CanFocus));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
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
                return items;
            }

            if (ResolveInteraction(info) is { } interaction)
            {
                items.Add(interaction);
            }

            if (info.IsSittable == true)
            {
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.SitHere, "Sit here"));
            }

            if (info.IsSeatedOnSelection == true)
            {
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.StandUp, "Stand up"));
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
        /// The primary interaction entry. Sit and Pay have real client flows, so they keep their click-action
        /// label and action; Buy, Open, Play and Open media have no implementation here, so an object that
        /// also handles touch falls back to the executable Touch action instead of advertising a dead entry.
        /// </summary>
        private static WorldContextMenuItem? ResolveInteraction(WorldObjectContextMenuInfo info)
        {
            return info.ClickAction switch
            {
                ObjectClickAction.Disabled or ObjectClickAction.Ignore => null,
                ObjectClickAction.Sit => new WorldContextMenuItem(WorldContextMenuAction.Sit, "Sit"),
                ObjectClickAction.Pay => new WorldContextMenuItem(WorldContextMenuAction.Pay, "Pay"),
                ObjectClickAction.Touch => new WorldContextMenuItem(WorldContextMenuAction.Touch, "Touch"),
                _ => info.HandlesTouch == true
                    ? new WorldContextMenuItem(WorldContextMenuAction.Touch, "Touch")
                    : null,
            };
        }
    }
}
