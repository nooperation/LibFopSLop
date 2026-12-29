using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>Executable entries the world context menu can offer.</summary>
    public enum WorldContextMenuAction
    {
        Touch,
        /// <summary>Touch the clicked worn attachment part (menu_attachment_self.xml "Touch item").</summary>
        TouchAttachment,
        /// <summary>Detach the clicked worn attachment linkset (menu_attachment_self.xml "Detach item").</summary>
        DetachAttachment,
        /// <summary>Open the object transform editor (menu_object.xml Object.Edit / EnableEdit).</summary>
        EditObject,
        Sit,
        Pay,
        Buy,
        OpenContents,
        SitHere,
        StandUp,
        Take,
        TakeCopy,
        /// <summary>Take every selected root into inventory as one coalesced item (multiple selection).</summary>
        TakeCombined,
        /// <summary>Take a copy of the selection as one coalesced item (multiple selection).</summary>
        TakeCopyCombined,
        /// <summary>Take each selected root into inventory separately (multiple selection).</summary>
        TakeSeparate,
        /// <summary>Take a copy of each selected root separately (multiple selection).</summary>
        TakeCopySeparate,
        /// <summary>Build > Object > Save Back to Object Contents (LLToolsSaveToObjectInventory).</summary>
        SaveBackToContents,
        /// <summary>Save the selected objects as a file to build them from again; only for what the user made.</summary>
        SaveToFile,
        /// <summary>The particle editor, for one part of an own object.</summary>
        Particles,
        /// <summary>Show a model file in the object's place, on this screen only.</summary>
        TryModel,
        Delete,
        Return,
        MuteObject,
        UnmuteObject,
        Derender,
        /// <summary>Derender that lasts beyond the region and the session.</summary>
        DerenderAlways,
        /// <summary>List every selected prim's name, owner, creator and creation date (LLFloaterInspect).</summary>
        InspectObject,
        ShowInRegionObjects,
        /// <summary>Open the pathfinding linksets list (menu_object.xml Pathfinding.Linksets.Select).</summary>
        ShowInPathfindingLinksets,
        /// <summary>Open the pathfinding characters list (menu_object.xml Pathfinding.Characters.Select).</summary>
        ShowInPathfindingCharacters,
        ShowOnMap,
        TeleportToObject,
        ZoomIn,
        Properties,
        Profile,
        InstantMessage,
        AddFriend,
        Block,
        Unblock,
        GiveItem,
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
        /// <summary>Load every texture of the clicked object from the grid again. Not in the official viewer.</summary>
        ReloadObjectTextures,
        /// <summary>Write the avatar appearance genepool XML (menu_avatar_*.xml "Dump XML").</summary>
        DumpAvatarXml,
        /// <summary>menu_avatar_self.xml "Shape...": the appearance editor on the worn shape.</summary>
        EditShape,
        /// <summary>menu_avatar_self.xml "Edit outfit parts...": the appearance editor on the first worn wearable.</summary>
        EditOutfit,
        BlockParticleOwner,
        AboutLand,
        BuyLand,
        BuyPass,
        /// <summary>A parent entry whose <see cref="WorldContextMenuItem.Children"/> form a nested submenu.</summary>
        Submenu,
        /// <summary>Attach the selected world root to the agent (ObjectAttach, menu_object.xml "Put on").</summary>
        AttachObject,
        /// <summary>Reset every modifiable script in the clicked linkset (Tools.SelectedScriptAction "reset").</summary>
        ResetScripts,
        /// <summary>Set every modifiable script in the clicked linkset running (Tools.SelectedScriptAction "start").</summary>
        StartScripts,
        /// <summary>Set every modifiable script in the clicked linkset not running (Tools.SelectedScriptAction "stop").</summary>
        StopScripts,
        /// <summary>Delete every script in the selected linksets for good, after a question. This client's addition.</summary>
        DeleteScripts,
        /// <summary>Turn the own avatar to face the clicked resident. This client's addition.</summary>
        TurnToward,
        WornList,
        /// <summary>Recompile every modifiable script as Mono, LSL2, LSL-on-Lua or Lua (Tools.SelectedScriptAction "compile ...").</summary>
        CompileScriptsMono,
        CompileScriptsLsl,
        CompileScriptsLslLuau,
        CompileScriptsLua,
        /// <summary>Report the clicked object to governance (menu_object.xml Manage > Report Abuse).</summary>
        ReportObject,
        /// <summary>Rez one primitive kind at the clicked surface (menu_land.xml / menu_object.xml "Build").</summary>
        CreatePrimitive,
        /// <summary>Remember the selected objects, to put copies of them elsewhere from the Build menu.</summary>
        RememberForCopies,
        /// <summary>Put a copy of what was remembered at the clicked surface (LLToolPlacer::addDuplicate); the second one turns it like the clicked object ("Rotate Copy").</summary>
        PlaceCopies,
        PlaceCopiesTurned,

        /// <summary>Puts back what was taken or deleted last, where it stood.</summary>
        PutBack,
        /// <summary>menu_object.xml "Edit PBR material": the Edit window on its PBR tab.</summary>
        EditPbrMaterial,
        /// <summary>menu_avatar_other.xml "Invite to Group": the group is <see cref="WorldContextMenuItem.TargetId"/>.</summary>
        InviteToGroup,
        /// <summary>menu_avatar_other.xml "Freeze" (Avatar.Freeze, Freeze/Unfreeze confirmation).</summary>
        FreezeAvatar,
        /// <summary>menu_avatar_other.xml "Eject" (Avatar.Eject, Eject/Eject and Ban confirmation).</summary>
        EjectAvatar,
        /// <summary>menu_avatar_other.xml Display this avatar > "Exceptions...": the avatar display exceptions list.</summary>
        RenderExceptions,
        /// <summary>menu_attachment_other.xml "Object Profile": properties of the clicked attachment.</summary>
        AttachmentProperties,
        /// <summary>menu_attachment_self.xml "Show in inventory".</summary>
        ShowAttachmentInInventory,
        /// <summary>menu_attachment_self.xml "Add to favorites" / "Remove from favorites".</summary>
        AddAttachmentFavorite,
        RemoveAttachmentFavorite,
        /// <summary>menu_attachment_self.xml "Drop item" (ObjectDrop).</summary>
        DropAttachment,
        /// <summary>menu_avatar_self.xml "Now wearing..." / "My Outfits..." / "Hover height..." / "View Profile".</summary>
        NowWearing,
        MyOutfits,
        HoverHeight,
        /// <summary>menu_avatar_self.xml Take off > Clothes leaf: <see cref="WorldContextMenuItem.Tag"/> is the type name or "all".</summary>
        TakeOffClothing,
        /// <summary>menu_avatar_self.xml Take off > "Detach All".</summary>
        DetachAll,
        /// <summary>menu_object.xml "Reset Skeleton" on an animated object's control avatar.</summary>
        ResetObjectSkeleton,
        /// <summary>Take off > HUD / Detach leaf: every object worn at <see cref="WorldContextMenuItem.AttachPoint"/>.</summary>
        DetachFromPoint,
        Separator,
    }

    /// <summary>
    /// One menu entry. Disabled entries stay visible; checked entries render as radio items. Entries with
    /// <see cref="Children"/> are submenu headers; <see cref="AttachPoint"/> and
    /// <see cref="AddToExisting"/> carry the attachment target for <see cref="WorldContextMenuAction.AttachObject"/>;
    /// <see cref="Primitive"/> selects the shape for <see cref="WorldContextMenuAction.CreatePrimitive"/>.
    /// </summary>
    public sealed record WorldContextMenuItem(
        WorldContextMenuAction Action,
        string Label,
        bool IsEnabled = true,
        bool IsChecked = false,
        IReadOnlyList<WorldContextMenuItem>? Children = null,
        AttachmentPoint? AttachPoint = null,
        bool AddToExisting = false,
        PrimitiveKind? Primitive = null,
        Guid TargetId = default,
        string? Tag = null);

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
        bool IsFlying = false,
        bool TakesMoney = false,
        Guid ParticleOwnerId = default,
        int LandLocalId = 0,
        bool LandForSale = false,
        int LandSalePrice = 0,
        bool LandUsesPassList = false,
        int LandPassPrice = 0,
        bool LandOwnedBySelf = false,
        bool CanReturn = false,
        bool OwnedBySelf = false,
        bool CanDerender = false,
        bool CanNavigate = false,
        bool IsMuted = false,
        bool CanWear = false,
        bool CanScript = false,
        // EditableSelectedLua: the Lua recompile entries need the agent region's LuaScriptsEnabled feature.
        bool LuaScripts = false,
        bool CanReportObject = false,
        bool CanBuild = false,
        bool CanCopy = false,
        int SelectionRootCount = 1,
        bool CanEdit = false,
        // menu_attachment_self.xml: a worn attachment owned by the agent gets its own menu instead of
        // the self avatar pie (LLToolPie::handleRightClickPick's object->isAttachment() branch).
        bool IsSelfAttachment = false,
        bool CanDetach = false,
        // menu_object.xml pathfinding entries: visible when the region granted RetrieveNavMeshSrc;
        // enabled by LLSelectMgr::selectGetEditableLinksets/selectGetViewableCharacters.
        bool ShowPathfindingLinksets = false,
        bool EnablePathfindingLinksets = false,
        bool ShowPathfindingCharacters = false,
        bool EnablePathfindingCharacters = false,
        // enable_save_into_task_inventory (llviewermenu.cpp:8682-8695): one selected root that was rezzed from a
        // prim's contents (ObjectProperties FromTaskID) and is not an attachment.
        bool CanSaveBackToContents = false,
        // Round 19 (world menus). enable_freeze_eject from cached overlay/parcel data.
        bool CanModerate = false,
        // Whether items may be given to this resident (RLV @share).
        bool CanGive = true,
        // Groups where the agent holds GP_MEMBER_INVITE (LLFloaterGroupPicker's invite filter).
        IReadOnlyList<WorldContextMenuGroup>? InviteGroups = null,
        // menu_attachment_other.xml: the pick was another resident's attachment.
        bool IsOtherAttachment = false,
        // menu_attachment_self.xml: the attachment's inventory item is known, its favourite flag, and Drop.
        bool HasAttachmentItem = false,
        bool AttachmentIsFavorite = false,
        bool CanDropAttachment = false,
        // menu_avatar_self.xml Take off > Clothes: one entry per clothing type, enabled when worn.
        IReadOnlyList<WorldContextMenuClothing>? TakeOffClothing = null,
        bool HasWornAttachments = false,
        Func<AttachmentPoint, bool>? CanAttachTo = null,
        // Attachment.PointFilled: the points with at least one worn object.
        IReadOnlySet<AttachmentPoint>? FilledAttachPoints = null,
        // menu_object.xml "Edit PBR material" (enable_object_edit_gltf_material): modify rights and every face PBR.
        // menu_object.xml Reset Skeleton (LLAvatarEnableResetSkeleton: the object has a control avatar).
        bool IsAnimesh = false,
        bool ShowPbrMaterial = false,
        bool CanEditPbrMaterial = false,
        // RLV @buy (buying and paying objects) and @pay (paying residents): the entries are disabled, and a Buy or
        // Pay click action falls back to touch (lltoolpie.cpp fnRlvCheck, llviewermenu.cpp enable_pay_*).
        bool CanBuyObjects = true,
        bool CanPayResidents = true,
        // RLV @startim: no new conversation with this resident.
        bool CanMessage = true,
        // Greys the edit entries: RLV @edit and its variants (enable_object_edit)
        bool EditPermitted = true,
        // What was remembered for copies and is still here; null hides the entries.
        string? CopySourceName = null,
        // What was taken or deleted last in this region; null hides the entry.
        string? PutBackName = null);

    /// <summary>A group offered under Invite to Group.</summary>
    public readonly record struct WorldContextMenuGroup(Guid Id, string Name);

    /// <summary>A Take off > Clothes leaf: <paramref name="Tag"/> is the wearable type name or "all".</summary>
    public readonly record struct WorldContextMenuClothing(string Tag, string Label, bool IsWorn);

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

            void AddParticleOwnerItem()
            {
                // The land/object/avatar menus' "Block Particle Owner" (menu_land.xml:68-76,
                // menu_avatar_other.xml:185-193): shown when the right-click ray hits a particle
                // owned by someone other than self, and clicking it toggles that resident's mute.
                if (info.ParticleOwnerId == Guid.Empty)
                {
                    return;
                }

                if (items.Count > 0)
                {
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                }

                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.BlockParticleOwner,
                    "Block Particle Owner"));
            }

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
                // Land entries come from the agent's current parcel (About Land, Buy This Land,
                // Buy Pass) like LLToolPie's land menu; a parcel id of 0 means land info is not
                // available yet.
                if (info.LandLocalId > 0)
                {
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.AboutLand, "About Land…"));
                    if (info.LandOwnedBySelf == false && info.LandForSale == true)
                    {
                        items.Add(new WorldContextMenuItem(
                            WorldContextMenuAction.BuyLand,
                            info.LandSalePrice > 0
                                ? $"Buy This Land… (L${info.LandSalePrice:N0})"
                                : "Buy This Land…"));
                    }

                    if (info.LandOwnedBySelf == false
                        && info.LandUsesPassList == true
                        && info.LandPassPrice > 0)
                    {
                        items.Add(new WorldContextMenuItem(
                            WorldContextMenuAction.BuyPass,
                            $"Buy Pass… (L${info.LandPassPrice:N0})"));
                    }

                    if (info.CanBuild == true)
                    {
                        // menu_land.xml "Build" (name Create, Land.Build/EnableEdit): the official tool
                        // opens the build floater; our menu rezzes the selected base shape at the click.
                        items.Add(new WorldContextMenuItem(
                            WorldContextMenuAction.Submenu,
                            "Build",
                            Children: BuildItems(info)));
                    }

                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                }

                items.Add(new WorldContextMenuItem(WorldContextMenuAction.SitHere, "Sit here"));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.ZoomIn, "Zoom In", info.CanFocus));
                AddParticleOwnerItem();
                return items;
            }

            void AddSelfOutfitItems()
            {
                // menu_avatar_self.xml / menu_attachment_self.xml shared head: Now wearing, My Outfits, Hover
                // height, Shape, Edit outfit parts and Take off (Clothes by type, Detach All).
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.NowWearing, "Now wearing…"));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.MyOutfits, "My Outfits…"));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.HoverHeight, "Hover height…"));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.EditShape, "Shape…"));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.EditOutfit, "Edit outfit parts…"));
                var clothing = info.TakeOffClothing ?? [];
                var clothes = new List<WorldContextMenuItem>(clothing.Count);
                var anyClothing = false;
                foreach (var entry in clothing)
                {
                    clothes.Add(new WorldContextMenuItem(
                        WorldContextMenuAction.TakeOffClothing,
                        entry.Label,
                        entry.IsWorn,
                        Tag: entry.Tag));
                    anyClothing |= entry.IsWorn;
                }

                var takeOff = new List<WorldContextMenuItem>(4);
                if (clothes.Count > 0)
                {
                    takeOff.Add(new WorldContextMenuItem(WorldContextMenuAction.Submenu, "Clothes", anyClothing, Children: clothes));
                }

                // menu_avatar_self.xml Take off > HUD and > Detach: one entry per point, enabled when filled.
                var hud = ToDetachPointItems(BuildHudPointItems(), info.FilledAttachPoints);
                var detach = ToDetachPointItems(BuildAttachPointGroups(), info.FilledAttachPoints);
                takeOff.Add(new WorldContextMenuItem(WorldContextMenuAction.Submenu, "HUD", hud.Exists(static item => item.IsEnabled), Children: hud));
                takeOff.Add(new WorldContextMenuItem(WorldContextMenuAction.Submenu, "Detach", detach.Exists(static item => item.IsEnabled), Children: detach));

                takeOff.Add(new WorldContextMenuItem(WorldContextMenuAction.DetachAll, "Detach All", info.HasWornAttachments));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Submenu, "Take off", Children: takeOff));
            }

            void AddSelfTailItems()
            {
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.SitStand,
                    info.IsSeated ? "Stand" : "Sit"));
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.FlyLand,
                    info.IsFlying ? "Land" : "Fly"));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.StopAnimations, "Stop animations"));
            }

            void AddSkeletonItems()
            {
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.ResetSkeleton, "Reset Skeleton"));
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.ResetSkeletonAndAnimations,
                    "Reset Skeleton and Animations"));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.DumpAvatarXml, "Dump XML"));
            }

            if (info.IsSelfAttachment == true)
            {
                // menu_attachment_self.xml: the clicked attachment's own entries, then the self avatar menu's
                // outfit head and sit/fly/skeleton tail, and Drop item last.
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.EditObject, "Edit item", info.CanEdit && info.EditPermitted));
                if (info.ShowPbrMaterial)
                {
                    items.Add(new WorldContextMenuItem(
                        WorldContextMenuAction.EditPbrMaterial,
                        "Edit PBR material",
                        info.CanEditPbrMaterial));
                }

                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.DetachAttachment,
                    "Detach item",
                    info.CanDetach));
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.TouchAttachment,
                    "Touch item",
                    info.HandlesTouch));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.TryModel, "Try a model file…"));
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.ShowAttachmentInInventory,
                    "Show in inventory",
                    info.HasAttachmentItem));
                // Attachment.EnableAddFavorite/RemoveFavorite: exactly one of the pair is visible.
                items.Add(info.AttachmentIsFavorite
                    ? new WorldContextMenuItem(WorldContextMenuAction.RemoveAttachmentFavorite, "Remove from favorites", info.HasAttachmentItem)
                    : new WorldContextMenuItem(WorldContextMenuAction.AddAttachmentFavorite, "Add to favorites", info.HasAttachmentItem));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                AddSelfOutfitItems();
                AddSelfTailItems();
                AddSkeletonItems();
                AddParticleOwnerItem();
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.DropAttachment,
                    "Drop item",
                    info.CanDropAttachment));
                return items;
            }

            if (info.IsAvatar == true)
            {
                if (info.IsSelf == true)
                {
                    // menu_avatar_self.xml: outfit head, sit/fly/stop, skeleton recovery, View Profile. Zoom and the
                    // per-resident render mode are this client's additions.
                    AddSelfOutfitItems();
                    AddSelfTailItems();
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.ZoomIn, "Zoom In", info.CanFocus));
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                    AddRenderModeItems();
                    AddSkeletonItems();
                    AddParticleOwnerItem();
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.Profile, "View Profile"));
                    return items;
                }

                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Profile, "Profile"));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.InstantMessage, "IM", info.CanMessage));
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.AddFriend,
                    "Add Friend",
                    info.IsFriend == false));
                // Avatar.InviteToGroup (llviewermenu.cpp:10419): the official picker lists the groups where the
                // agent may invite (GP_MEMBER_INVITE); the submenu is that list, confirmed before sending.
                var inviteGroups = info.InviteGroups ?? [];
                var inviteChildren = new List<WorldContextMenuItem>(inviteGroups.Count);
                foreach (var group in inviteGroups)
                {
                    inviteChildren.Add(new WorldContextMenuItem(
                        WorldContextMenuAction.InviteToGroup,
                        group.Name,
                        TargetId: group.Id));
                }

                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.Submenu,
                    "Invite to Group",
                    inviteChildren.Count > 0,
                    Children: inviteChildren));
                // menu_avatar_other.xml Pay: pays the resident through the same money dialog.
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Pay, "Pay…", info.CanPayResidents));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.GiveItem, "Give Item…", info.CanGive));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.ZoomIn, "Zoom In", info.CanFocus));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.TurnToward, "Turn Towards"));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.WornList, "What they wear…"));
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
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.DumpAvatarXml, "Dump XML"));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                // Social actions from menu_avatar_other.xml (Block/Report open the existing flows).
                items.Add(info.IsMuted
                    ? new WorldContextMenuItem(WorldContextMenuAction.Unblock, "Unblock")
                    : new WorldContextMenuItem(WorldContextMenuAction.Block, "Block"));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Report, "Report…"));
                // Avatar.Freeze / Avatar.Eject, enabled by enable_freeze_eject (llviewermenu.cpp:4078-4109).
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.FreezeAvatar, "Freeze…", info.CanModerate));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.EjectAvatar, "Eject…", info.CanModerate));
                // Display this avatar > Exceptions... (Settings.AvatarRenderSettings).
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.RenderExceptions, "Display exceptions…"));
                if (info.IsOtherAttachment)
                {
                    // menu_attachment_other.xml "Object Profile": the clicked attachment's properties.
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.AttachmentProperties, "Object Profile"));
                }

                AddParticleOwnerItem();
                return items;
            }

            if (ResolveInteraction(info) is { } interaction)
            {
                items.Add(interaction);
            }

            if (info.CanEdit == true)
            {
                // menu_object.xml Object.Edit (Object.Edit / EnableEdit): opens the build floater on
                // the selection. Our scoped editor edits the focused root's position/rotation/scale.
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.EditObject, "Edit", info.EditPermitted));
            }

            if (info.ShowPbrMaterial)
            {
                // menu_object.xml "Edit PBR material" (enable_object_edit_gltf_material,
                // llviewermenu.cpp:3223-3233). Shown only for objects with PBR faces, since the
                // official always-visible entry is disabled for the far more common legacy prims.
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.EditPbrMaterial,
                    "Edit PBR material",
                    info.CanEditPbrMaterial));
            }

            if (info.CanOpen && info.ClickAction != ObjectClickAction.Open)
            {
                // menu_object.xml "Open" (Object.EnableOpen → LLViewerObject::allowOpen, llviewermenu.cpp:3235-3246,
                // llviewerobject.cpp:7131-7134): any root with contents the agent owns or may modify, whatever
                // its click action; an Open click action already added the entry above.
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.OpenContents, "Open"));
            }

            if (info.SaleType != ObjectSaleType.NotForSale)
            {
                // The official pie menu's Buy... entry (LLToolPie::handleRightClickPick) opens the buy
                // confirmation for for-sale objects.
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.Buy,
                    info.SalePrice > 0 ? $"Buy… (L${info.SalePrice:N0})" : "Buy…",
                    info.CanBuyObjects));
            }

            if (info.TakesMoney == true && (info.ClickAction != ObjectClickAction.Pay || info.CanBuyObjects == false))
            {
                // EnablePayObject (llviewermenu.cpp): a part or root with FLAGS_TAKES_MONEY offers Pay
                // whatever its touch action says; a Pay click action already added the entry above.
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Pay, "Pay…", info.CanBuyObjects));
            }

            if (info.IsAttachment == false)
            {
                // Official is_object_sittable accepts any volume prim (llviewermenu.cpp:4618-4628),
                // and the user wants every world object to offer Sit here; the clicked surface offset
                // is sent with AgentRequestSit so a prim without a sit target can still seat you.
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.SitHere, "Sit here"));
            }

            if (info.IsSeatedOnSelection == true)
            {
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.StandUp, "Stand up"));
            }

            if (info.CanWear == true && info.IsAttachment == false)
            {
                // menu_object.xml "Put on": Wear/Add attach the root to its default location and the
                // Attach/Attach HUD submenus pick a point. llvoavatarself.cpp buildMenus groups the
                // body points by body part and lists the screen points under Object Attach HUD.
                items.Add(PermitAttachPoints(info.CanAttachTo, new WorldContextMenuItem(
                    WorldContextMenuAction.Submenu,
                    "Put on",
                    Children:
                    [
                        new WorldContextMenuItem(
                            WorldContextMenuAction.AttachObject,
                            "Wear",
                            AttachPoint: AttachmentPoint.Default),
                        new WorldContextMenuItem(
                            WorldContextMenuAction.AttachObject,
                            "Add",
                            AttachPoint: AttachmentPoint.Default,
                            AddToExisting: true),
                        new WorldContextMenuItem(
                            WorldContextMenuAction.Submenu,
                            "Attach",
                            Children: BuildAttachPointGroups()),
                        new WorldContextMenuItem(
                            WorldContextMenuAction.Submenu,
                            "Attach HUD",
                            Children: BuildHudPointItems()),
                    ])));
            }

            if (info.CanScript == true && info.IsAttachment == false)
            {
                // Tools > Scripts (menu_viewer.xml "SelectedScriptAction"): the official queue applies
                // one action to every modifiable script in the selection. Our selection is the clicked
                // linkset, so the leaves act on every scripted, modifiable part at invoke time.
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.Submenu,
                    "Scripts",
                    Children:
                    [
                        new WorldContextMenuItem(
                            WorldContextMenuAction.CompileScriptsMono,
                            "Recompile LSL Scripts (Mono)"),
                        new WorldContextMenuItem(
                            WorldContextMenuAction.CompileScriptsLsl,
                            "Recompile LSL Scripts (Legacy LSL)"),
                        new WorldContextMenuItem(
                            WorldContextMenuAction.CompileScriptsLslLuau,
                            "Recompile LSL Scripts (LSL on Lua)",
                            IsEnabled: info.LuaScripts),
                        new WorldContextMenuItem(
                            WorldContextMenuAction.CompileScriptsLua,
                            "Recompile Lua Scripts",
                            IsEnabled: info.LuaScripts),
                        new WorldContextMenuItem(
                            WorldContextMenuAction.ResetScripts,
                            "Reset Scripts"),
                        new WorldContextMenuItem(
                            WorldContextMenuAction.StartScripts,
                            "Set Scripts to Running"),
                        new WorldContextMenuItem(
                            WorldContextMenuAction.StopScripts,
                            "Set Scripts to Not Running"),
                        new WorldContextMenuItem(
                            WorldContextMenuAction.DeleteScripts,
                            "Delete Scripts…"),
                    ]));
            }

            if (info.CanBuild == true && info.IsAttachment == false)
            {
                // menu_object.xml Build (Object.Build/EnableEdit): create a base shape where the
                // click landed. The clicked surface point is the ObjectAdd ray end.
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.Submenu,
                    "Build",
                    Children: BuildItems(info)));
            }

            if (info.IsAttachment == false)
            {
                // The official pie menu's take/delete group (menu_object.xml). Take stays visible but
                // disabled when the agent cannot take; the combined/separate variants replace it once
                // more than one root is selected (Object.VisibleTakeSingle/VisibleTakeMultiple).
                if (info.SelectionRootCount > 1)
                {
                    items.Add(new WorldContextMenuItem(
                        WorldContextMenuAction.TakeCombined,
                        "Take as combined item",
                        info.CanTake));
                    items.Add(new WorldContextMenuItem(
                        WorldContextMenuAction.TakeCopyCombined,
                        "Take copy as combined item",
                        info.CanCopy));
                    items.Add(new WorldContextMenuItem(
                        WorldContextMenuAction.TakeSeparate,
                        "Take as separate items",
                        info.CanTake));
                    items.Add(new WorldContextMenuItem(
                        WorldContextMenuAction.TakeCopySeparate,
                        "Take copies as separate items",
                        info.CanCopy));
                }
                else
                {
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.Take, "Take", info.CanTake));
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.TakeCopy, "Take copy", info.CanCopy));
                    if (info.CanSaveBackToContents)
                    {
                        items.Add(new WorldContextMenuItem(WorldContextMenuAction.SaveBackToContents, "Save back to object contents"));
                    }
                }

                if (info.OwnedBySelf && info.CanCopy)
                {
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.RememberForCopies, "Remember for copies"));
                }

                if (info.OwnedBySelf)
                {
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.SaveToFile, "Save to a file…", info.IsAttachment == false));
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.Particles, "Particles…", info.EditPermitted));
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.TryModel, "Try a model file…"));
                }

                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Delete, "Delete", info.CanDelete));
                if (info.CanReturn == true)
                {
                    // Parent/estate owners can return someone else's object to its owner (LLObjectReturn,
                    // llviewermenu.cpp:5289-5331); the client uses DeRez RETURN_TO_OWNER.
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.Return, "Return…"));
                }

                if (info.CanReportObject == true)
                {
                    // menu_object.xml Manage > Report Abuse (LLObjectReportAbuse): any selected object
                    // can be reported to governance, with object_id set instead of abuser_id.
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.ReportObject, "Report Abuse…"));
                }

                // Object mute (LLMute Object, llviewermenu.cpp:3743+); muting an attachment means
                // muting its wearer, which the avatar menu handles instead. The label mirrors the
                // mute list state like Object Mute/Object Unmute in menu_object.xml.
                items.Add(info.IsMuted
                    ? new WorldContextMenuItem(WorldContextMenuAction.UnmuteObject, "Unblock")
                    : new WorldContextMenuItem(WorldContextMenuAction.MuteObject, "Block"));
                if (info.CanDerender == true)
                {
                    // Alternate-viewer Derender: a local-only hide of the selected linkset; the
                    // simulator is never told. View, Hidden objects shows it again.
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.Derender, "Derender"));
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.DerenderAlways, "Derender and keep hidden"));
                }
            }

            if (items.Count > 0)
            {
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
            }

            if (info.IsAnimesh)
            {
                // menu_object.xml:281-286 Reset Skeleton, enabled by LLAvatarEnableResetSkeleton (obj->getAvatar()).
                // Dump XML (menu_object.xml:273-278) is left out: it is enabled only under DebugAnimatedObjects.
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.ResetObjectSkeleton, "Reset Skeleton"));
            }

            items.Add(new WorldContextMenuItem(WorldContextMenuAction.Properties, "Properties…"));
            // LLFloaterInspect, the properties panel's Details button (llsidepaneltaskinfo.cpp
            // onDetailsButtonClicked): every selected prim's owner, creator and creation date.
            items.Add(new WorldContextMenuItem(WorldContextMenuAction.InspectObject, "Object details…"));
            items.Add(new WorldContextMenuItem(WorldContextMenuAction.ReloadObjectTextures, "Reload textures"));
            items.Add(new WorldContextMenuItem(WorldContextMenuAction.ZoomIn, "Zoom In", info.CanFocus));
            if (info.ShowPathfindingLinksets)
            {
                // menu_object.xml "Show in Region Objects" (Pathfinding.Linksets.Select); visible
                // whenever pathfinding is enabled, enabled only for editable linkset selections.
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.ShowInPathfindingLinksets,
                    "Show in Region Objects",
                    info.EnablePathfindingLinksets));
            }

            if (info.ShowPathfindingCharacters)
            {
                // menu_object.xml "Show in characters"; the same predicate controls visibility and
                // enablement (EnableSelectInPathfindingCharacters).
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.ShowInPathfindingCharacters,
                    "Show in characters",
                    info.EnablePathfindingCharacters));
            }

            if (info.CanNavigate == true && info.IsAttachment == false)
            {
                // Object-icon menu navigation entries (menu_object_icon.xml): reveal the object in
                // the region objects list, the world map, or teleport to its location.
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.ShowInRegionObjects,
                    "Show in Nearby Objects"));
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.ShowOnMap, "Show on Map"));
                items.Add(new WorldContextMenuItem(
                    WorldContextMenuAction.TeleportToObject,
                    "Teleport to Object Location"));
            }

            AddParticleOwnerItem();
            return items;
        }

        /// <summary>
        /// The official Object Attach submenu's body-part groups (llvoavatarself.cpp buildMenus,
        /// avatar_lad.xml attachment point groups). Each leaf sends ObjectAttach with its point.
        /// </summary>
        /// <summary>The screen attachment points (avatar_lad.xml group 9) in the official Attach HUD order.</summary>
        private static IReadOnlyList<WorldContextMenuItem> BuildHudPointItems()
        {
            return
            [
                AttachPointItem(AttachmentPoint.HudCenter2, "Center 2"),
                AttachPointItem(AttachmentPoint.HudTopRight, "Top Right"),
                AttachPointItem(AttachmentPoint.HudTop, "Top"),
                AttachPointItem(AttachmentPoint.HudTopLeft, "Top Left"),
                AttachPointItem(AttachmentPoint.HudCenter, "Center"),
                AttachPointItem(AttachmentPoint.HudBottomLeft, "Bottom Left"),
                AttachPointItem(AttachmentPoint.HudBottom, "Bottom"),
                AttachPointItem(AttachmentPoint.HudBottomRight, "Bottom Right"),
            ];
        }

        /// <summary>
        /// Take off > HUD / Detach (llvoavatarself.cpp:498-532, 590-645): the same point tree as Attach, each leaf
        /// becoming Attachment.DetachFromPoint, enabled by Attachment.PointFilled.
        /// </summary>
        private static List<WorldContextMenuItem> ToDetachPointItems(
            IReadOnlyList<WorldContextMenuItem> attachItems,
            IReadOnlySet<AttachmentPoint>? filled)
        {
            var result = new List<WorldContextMenuItem>(attachItems.Count);
            foreach (var item in attachItems)
            {
                if (item.Children is { Count: > 0 } children)
                {
                    var detachChildren = ToDetachPointItems(children, filled);
                    var anyFilled = false;
                    foreach (var child in detachChildren)
                    {
                        anyFilled |= child.IsEnabled;
                    }

                    result.Add(item with { Children = detachChildren, IsEnabled = anyFilled });
                }
                else if (item.AttachPoint is { } point)
                {
                    result.Add(item with
                    {
                        Action = WorldContextMenuAction.DetachFromPoint,
                        IsEnabled = filled?.Contains(point) == true,
                    });
                }
            }

            return result;
        }

        private static IReadOnlyList<WorldContextMenuItem> BuildAttachPointGroups()
        {
            return
            [
                new WorldContextMenuItem(
                    WorldContextMenuAction.Submenu,
                    "Right Arm",
                    Children:
                    [
                        AttachPointItem(AttachmentPoint.RightShoulder, "Right Shoulder"),
                        AttachPointItem(AttachmentPoint.RightUpperArm, "Right Upper Arm"),
                        AttachPointItem(AttachmentPoint.RightForearm, "Right Forearm"),
                        AttachPointItem(AttachmentPoint.RightHand, "Right Hand"),
                        AttachPointItem(AttachmentPoint.RightHandRing1, "Right Hand Ring"),
                    ]),
                new WorldContextMenuItem(
                    WorldContextMenuAction.Submenu,
                    "Head",
                    Children:
                    [
                        AttachPointItem(AttachmentPoint.Skull, "Skull"),
                        AttachPointItem(AttachmentPoint.Mouth, "Mouth"),
                        AttachPointItem(AttachmentPoint.Chin, "Chin"),
                        AttachPointItem(AttachmentPoint.Nose, "Nose"),
                        AttachPointItem(AttachmentPoint.LeftEar, "Left Ear"),
                        AttachPointItem(AttachmentPoint.RightEar, "Right Ear"),
                        AttachPointItem(AttachmentPoint.LeftEyeball, "Left Eyeball"),
                        AttachPointItem(AttachmentPoint.RightEyeball, "Right Eyeball"),
                        AttachPointItem(AttachmentPoint.Neck, "Neck"),
                    ]),
                new WorldContextMenuItem(
                    WorldContextMenuAction.Submenu,
                    "Left Arm",
                    Children:
                    [
                        AttachPointItem(AttachmentPoint.LeftShoulder, "Left Shoulder"),
                        AttachPointItem(AttachmentPoint.LeftUpperArm, "Left Upper Arm"),
                        AttachPointItem(AttachmentPoint.LeftForearm, "Left Forearm"),
                        AttachPointItem(AttachmentPoint.LeftHand, "Left Hand"),
                        AttachPointItem(AttachmentPoint.LeftHandRing1, "Left Hand Ring"),
                    ]),
                new WorldContextMenuItem(
                    WorldContextMenuAction.Submenu,
                    "Torso",
                    Children:
                    [
                        AttachPointItem(AttachmentPoint.Chest, "Chest"),
                        AttachPointItem(AttachmentPoint.Spine, "Spine"),
                        AttachPointItem(AttachmentPoint.Pelvis, "Pelvis"),
                        AttachPointItem(AttachmentPoint.Stomach, "Stomach"),
                        AttachPointItem(AttachmentPoint.LeftPec, "Left Pec"),
                        AttachPointItem(AttachmentPoint.RightPec, "Right Pec"),
                        AttachPointItem(AttachmentPoint.AvatarCenter, "Avatar Center"),
                    ]),
                new WorldContextMenuItem(
                    WorldContextMenuAction.Submenu,
                    "Left Leg",
                    Children:
                    [
                        AttachPointItem(AttachmentPoint.LeftHip, "Left Hip"),
                        AttachPointItem(AttachmentPoint.LeftUpperLeg, "Left Upper Leg"),
                        AttachPointItem(AttachmentPoint.LeftLowerLeg, "Left Lower Leg"),
                        AttachPointItem(AttachmentPoint.LeftFoot, "Left Foot"),
                    ]),
                new WorldContextMenuItem(
                    WorldContextMenuAction.Submenu,
                    "Right Leg",
                    Children:
                    [
                        AttachPointItem(AttachmentPoint.RightHip, "Right Hip"),
                        AttachPointItem(AttachmentPoint.RightUpperLeg, "Right Upper Leg"),
                        AttachPointItem(AttachmentPoint.RightLowerLeg, "Right Lower Leg"),
                        AttachPointItem(AttachmentPoint.RightFoot, "Right Foot"),
                    ]),
                new WorldContextMenuItem(
                    WorldContextMenuAction.Submenu,
                    "Enhanced Skeleton",
                    Children:
                    [
                        AttachPointItem(AttachmentPoint.TailBase, "Tail Base"),
                        AttachPointItem(AttachmentPoint.TailTip, "Tail Tip"),
                        AttachPointItem(AttachmentPoint.LeftWing, "Left Wing"),
                        AttachPointItem(AttachmentPoint.RightWing, "Right Wing"),
                        AttachPointItem(AttachmentPoint.FaceJaw, "Jaw"),
                        AttachPointItem(AttachmentPoint.FaceLeftEar, "Left Ear (face)"),
                        AttachPointItem(AttachmentPoint.FaceRightEar, "Right Ear (face)"),
                        AttachPointItem(AttachmentPoint.FaceLeftEye, "Left Eye"),
                        AttachPointItem(AttachmentPoint.FaceRightEye, "Right Eye"),
                        AttachPointItem(AttachmentPoint.Tongue, "Tongue"),
                        AttachPointItem(AttachmentPoint.Groin, "Groin"),
                        AttachPointItem(AttachmentPoint.LeftHindFoot, "Left Hind Foot"),
                        AttachPointItem(AttachmentPoint.RightHindFoot, "Right Hind Foot"),
                    ]),
            ];
        }

        /// <summary>Greys the points an attachment lock keeps free.</summary>
        private static WorldContextMenuItem PermitAttachPoints(Func<AttachmentPoint, bool>? permit, WorldContextMenuItem item)
        {
            if (permit is null)
            {
                return item;
            }

            if (item.Children is { Count: > 0 } children)
            {
                var permitted = children.Select(child => PermitAttachPoints(permit, child)).ToList();
                return item with { Children = permitted, IsEnabled = permitted.Exists(static child => child.IsEnabled) };
            }

            return item.AttachPoint is { } point ? item with { IsEnabled = item.IsEnabled && permit(point) } : item;
        }

        private static WorldContextMenuItem AttachPointItem(AttachmentPoint point, string label)
        {
            return new WorldContextMenuItem(WorldContextMenuAction.AttachObject, label, AttachPoint: point);
        }

        /// <summary>
        /// The official build tool's volume-shape buttons in floater_tools.xml order (Cube through
        /// Ring). Tree and grass are not volume prims and are omitted.
        /// </summary>
        private static IReadOnlyList<WorldContextMenuItem> BuildItems(WorldObjectContextMenuInfo info)
        {
            var items = new List<WorldContextMenuItem>();
            if (info.PutBackName is { } removed)
            {
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.PutBack, $"Put back {removed}"));
            }

            if (info.CopySourceName is { } name)
            {
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.PlaceCopies, $"Copy of {name}"));
                if (info.HasObject)
                {
                    items.Add(new WorldContextMenuItem(WorldContextMenuAction.PlaceCopiesTurned, $"Copy of {name}, turned like this object"));
                }
            }

            if (items.Count > 0)
            {
                items.Add(new WorldContextMenuItem(WorldContextMenuAction.Separator, string.Empty));
            }

            items.AddRange(BuildPrimitiveItems());
            return items;
        }

        private static IReadOnlyList<WorldContextMenuItem> BuildPrimitiveItems()
        {
            return
            [
                PrimitiveItem(PrimitiveKind.Cube, "Cube"),
                PrimitiveItem(PrimitiveKind.Prism, "Prism"),
                PrimitiveItem(PrimitiveKind.Pyramid, "Pyramid"),
                PrimitiveItem(PrimitiveKind.Tetrahedron, "Tetrahedron"),
                PrimitiveItem(PrimitiveKind.Cylinder, "Cylinder"),
                PrimitiveItem(PrimitiveKind.CylinderHemi, "Hemicylinder"),
                PrimitiveItem(PrimitiveKind.Cone, "Cone"),
                PrimitiveItem(PrimitiveKind.ConeHemi, "Hemicone"),
                PrimitiveItem(PrimitiveKind.Sphere, "Sphere"),
                PrimitiveItem(PrimitiveKind.SphereHemi, "Hemisphere"),
                PrimitiveItem(PrimitiveKind.Torus, "Torus"),
                PrimitiveItem(PrimitiveKind.Tube, "Tube"),
                PrimitiveItem(PrimitiveKind.Ring, "Ring"),
            ];
        }

        private static WorldContextMenuItem PrimitiveItem(PrimitiveKind kind, string label)
        {
            return new WorldContextMenuItem(WorldContextMenuAction.CreatePrimitive, label, Primitive: kind);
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
                ObjectClickAction.Pay when info.CanBuyObjects => new WorldContextMenuItem(WorldContextMenuAction.Pay, "Pay"),
                ObjectClickAction.Buy when info.CanBuyObjects => new WorldContextMenuItem(WorldContextMenuAction.Buy, "Buy…"),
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
