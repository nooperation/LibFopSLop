using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Round-19 world context menu entries (menu_avatar_other.xml, menu_attachment_self.xml,
    /// menu_attachment_other.xml, menu_avatar_self.xml, menu_object.xml): predicates the menu builder reads
    /// and the actions behind the new entries. Everything here runs once per right-click, never per frame.
    /// </summary>
    public partial class MainViewModel
    {
        /// <summary>GP_MEMBER_INVITE (llroles.h).</summary>
        private const ulong GroupPowerMemberInvite = 1UL << 1;

        /// <summary>Asset type of the COF and My Outfits folders (LLFolderType FT_CURRENT_OUTFIT / FT_MY_OUTFITS).</summary>
        public const int CurrentOutfitFolderType = 46;
        public const int MyOutfitsFolderType = 48;

        /// <summary>Yes / alternative / cancel prompt: returns 0, 1, or -1 for cancel.</summary>
        public Func<string, string, string, string, Task<int>>? ChooseAsync { get; set; }

        /// <summary>LLFloaterGroupPicker with the invite filter: groups where the agent holds GP_MEMBER_INVITE, by name.</summary>
        public IReadOnlyList<WorldContextMenuGroup> ResolveInviteGroups()
        {
            if (_session.Client is not { } client || State != SessionState.Connected)
            {
                return [];
            }

            var groups = new List<WorldContextMenuGroup>();
            foreach (var membership in client.Groups.Memberships)
            {
                if ((membership.GroupPowers & GroupPowerMemberInvite) != 0)
                {
                    groups.Add(new WorldContextMenuGroup(membership.GroupId, membership.Name));
                }
            }

            groups.Sort(static (left, right) => string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase));
            return groups;
        }

        /// <summary>enable_freeze_eject from cached data (overlay cell or the agent's own parcel).</summary>
        public bool CanModerateAvatar(Guid avatarId)
        {
            return _session.Client is { } client && State == SessionState.Connected && client.Parcels.CanModerateAvatar(avatarId);
        }

        /// <summary>Take off > Clothes leaves in the official order, each enabled when that type is worn.</summary>
        public IReadOnlyList<WorldContextMenuClothing> ResolveTakeOffClothing()
        {
            var entries = new WorldContextMenuClothing[TakeOffClothingTypes.Count + 1];
            for (var index = 0; index < TakeOffClothingTypes.Count; index++)
            {
                var type = TakeOffClothingTypes[index];
                var name = SecondLifeWearableTypes.Name(type);
                entries[index] = new WorldContextMenuClothing(name, char.ToUpperInvariant(name[0]) + name[1..], CountWornWearables(type) > 0);
            }

            entries[^1] = new WorldContextMenuClothing("all", "All Clothes", HasWornClothing());
            return entries;
        }

        /// <summary>
        /// The worn attachment's inventory item (AttachItemID) and its cached favourite flag, for Show in inventory and
        /// Add to/Remove from favorites.
        /// </summary>
        public (Guid ItemId, bool Favorite) ResolveAttachmentItem(Guid attachmentObjectId)
        {
            if (attachmentObjectId == Guid.Empty
                || _session.Client is not { } client
                || client.Objects.TryGetObservedById(attachmentObjectId, out var snapshot) == false
                || snapshot.AttachmentItemId == Guid.Empty)
            {
                return (Guid.Empty, false);
            }

            var favorite = InventoryCache.TryGetItem(InventorySource.Personal, snapshot.AttachmentItemId, out var item) && item.Favorite;
            return (snapshot.AttachmentItemId, favorite);
        }

        /// <summary>
        /// menu_object.xml "Edit PBR material": shown when any face carries a render material; enabled like
        /// enable_object_edit_gltf_material (llviewermenu.cpp:3223-3233) when the agent may modify the object and
        /// no face is legacy (every face has a material id).
        /// </summary>
        public (bool Show, bool Enabled) ResolvePbrMaterialMenuState(Guid objectId, int faceCount)
        {
            if (objectId == Guid.Empty || _session.Client is not { } client || State != SessionState.Connected)
            {
                return (false, false);
            }

            var faces = client.Objects.GetPbrMaterialFaces(objectId);
            var pbrFaces = 0;
            foreach (var face in faces)
            {
                if (face.MaterialId != Guid.Empty)
                {
                    pbrFaces++;
                }
            }

            if (pbrFaces == 0)
            {
                return (false, false);
            }

            var canModify = client.Objects.TryGetObservedById(objectId, out var snapshot)
                && (snapshot.Flags.HasFlag(ObjectFlags.CanModify) || snapshot.Flags.HasFlag(ObjectFlags.OwnedByYou));
            return (true, canModify && (faceCount <= 0 || pbrFaces >= faceCount));
        }

        /// <summary>
        /// The animated-object root whose control avatar a menu on <paramref name="objectId"/> acts on
        /// (find_avatar_from_object's animesh branch, llviewermenu.cpp:9029-9036), or empty when the linkset is not animesh.
        /// </summary>
        public Guid ResolveAnimeshRoot(Guid objectId)
        {
            if (objectId == Guid.Empty || _animatedMeshRoots.IsEmpty
                || RenderScene.TryGetObject(objectId, out var current) == false || current is null)
            {
                return Guid.Empty;
            }

            for (var depth = 0; depth < 64 && current.ParentLocalId != 0 && current.AttachmentPoint == 0; depth++)
            {
                if (RenderScene.TryGetObjectByLocalId(current.ParentLocalId, out var parent) == false || parent is null)
                {
                    break;
                }

                current = parent;
            }

            return _animatedMeshRoots.ContainsKey(current.Id) ? current.Id : Guid.Empty;
        }

        /// <summary>
        /// menu_object.xml "Reset Skeleton" on an animated object (LLAvatarResetSkeleton → LLVOAvatar::resetSkeleton(false)
        /// on its control avatar, llviewermenu.cpp:6912-6932): local only; the joint overrides from the linkset's rigged
        /// meshes are rebuilt on the next palette update and the playing motions continue.
        /// </summary>
        public bool ResetAnimeshSkeleton(Guid objectId)
        {
            var rootId = ResolveAnimeshRoot(objectId);
            var reset = false;
            lock (_avatarStateLock)
            {
                if (rootId != Guid.Empty && _animeshPlaybacks.TryGetValue(rootId, out var playback))
                {
                    playback.ResetJointOverrides();
                    reset = true;
                }
            }

            DiagnosticsHub.Record("avatar-reset", "Animesh skeleton reset.", new { objectId, rootId, reset });
            return reset;
        }

        /// <summary>
        /// LLAvatarActions::inviteToGroup → LLFloaterGroupInvite (llavataractions.cpp): one resident, the group's
        /// Everyone role, after a confirmation that stands in for the invite floater's Send button.
        /// </summary>
        public async Task InviteResidentToGroupAsync(Guid groupId, string groupName, Guid avatarId, string avatarName)
        {
            if (_session.Client is not { } client || groupId == Guid.Empty || avatarId == Guid.Empty)
            {
                return;
            }

            if (ConfirmAsync is not null
                && await ConfirmAsync("Invite to group", $"Invite {avatarName} to {groupName}? They join with the Everyone role.").ConfigureAwait(true) == false)
            {
                return;
            }

            try
            {
                await client.Groups.InviteAsync(groupId, avatarId, cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                var text = $"Invited {avatarName} to {groupName}.";
                AddSystemMessage(text, ChatMessageKind.Notice);
                Announcer.Announce(text, AnnouncementPriority.Polite);
                DiagnosticsHub.Record("world-menu", text, new { action = "inviteToGroup", groupId, avatarId });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ReportError(exception);
            }
        }

        /// <summary>Avatar.Freeze: the FreezeAvatarFullname prompt offers Freeze, Unfreeze and Cancel (notifications.xml).</summary>
        public async Task FreezeAvatarAsync(Guid avatarId, string avatarName)
        {
            if (_session.Client is not { } client || avatarId == Guid.Empty)
            {
                return;
            }

            var choice = ChooseAsync is null
                ? 0
                : await ChooseAsync(
                    "Freeze",
                    $"Freeze {avatarName}? They will temporarily be unable to move, chat, or interact with the world.",
                    "Freeze",
                    "Unfreeze").ConfigureAwait(true);
            if (choice < 0)
            {
                return;
            }

            try
            {
                await client.Parcels.FreezeAvatarAsync(avatarId, unfreeze: choice == 1, _sessionLifetime.Token).ConfigureAwait(true);
                var text = choice == 1 ? $"Unfroze {avatarName}." : $"Froze {avatarName}.";
                AddSystemMessage(text, ChatMessageKind.Notice);
                DiagnosticsHub.Record("world-menu", text, new { action = "freeze", avatarId, unfreeze = choice == 1 });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ReportError(exception);
            }
        }

        /// <summary>Avatar.Eject: the EjectAvatarFullname prompt offers Eject, Eject and Ban, and Cancel.</summary>
        public async Task EjectAvatarAsync(Guid avatarId, string avatarName)
        {
            if (_session.Client is not { } client || avatarId == Guid.Empty)
            {
                return;
            }

            var choice = ChooseAsync is null
                ? 0
                : await ChooseAsync("Eject", $"Eject {avatarName} from your land?", "Eject", "Eject and Ban").ConfigureAwait(true);
            if (choice < 0)
            {
                return;
            }

            try
            {
                await client.Parcels.EjectAvatarAsync(avatarId, ban: choice == 1, _sessionLifetime.Token).ConfigureAwait(true);
                var text = choice == 1 ? $"Ejected and banned {avatarName}." : $"Ejected {avatarName}.";
                AddSystemMessage(text, ChatMessageKind.Notice);
                DiagnosticsHub.Record("world-menu", text, new { action = "eject", avatarId, ban = choice == 1 });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ReportError(exception);
            }
        }

        /// <summary>
        /// Add to/Remove from favorites for a worn attachment's item (set_favorite, llinventoryfunctions.cpp:2555-2575);
        /// returns the confirmed flag, or null when it could not be set.
        /// </summary>
        public async Task<bool?> SetItemFavoriteAsync(Guid itemId, bool favorite)
        {
            if (_session.Client is not { } client || itemId == Guid.Empty)
            {
                return null;
            }

            try
            {
                var confirmed = (await client.Inventory.UpdateObjectFavoriteAsync(itemId, favorite, _sessionLifetime.Token).ConfigureAwait(true)).Favorite;
                if (InventoryCache.TryGetItem(InventorySource.Personal, itemId, out var cached))
                {
                    InventoryCache.RememberItem(cached with { Favorite = confirmed });
                }

                DiagnosticsHub.Record("inventory-favorite", confirmed ? "Added to Favorites." : "Removed from Favorites.", new { id = itemId, favorite = confirmed, folder = false, source = "attachment-menu" });
                return confirmed;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ReportError(exception);
                return null;
            }
        }

        /// <summary>Attachment.Drop (llviewermenu.cpp:7708-7728): ObjectDrop puts the worn linkset down in front of the avatar.</summary>
        public async Task DropAttachmentAsync(Guid attachmentObjectId, string name)
        {
            if (_session.Client is not { } client || attachmentObjectId == Guid.Empty || ConfirmAsync is not { } confirm)
            {
                return;
            }

            // The click may know no more than whose avatar it hit
            name = NameOrThis(InventoryCache.TryGetItem(InventorySource.Personal, ResolveAttachmentItem(attachmentObjectId).ItemId, out var item)
                ? item.Name
                : ResolveObjectDisplayName(attachmentObjectId));
            // AttachmentDrop (notifications.xml:923); worse with something that exists only once
            var question = ObjectRemovalWarning.Above(
                ObjectRemovalWarning.ForDeleting(RootFlagsOf(client, [attachmentObjectId])),
                "You will no longer wear it. It will lie on the ground in front of you until you take it back or the land returns it.");
            if (await confirm($"Drop {name}?", question).ConfigureAwait(true) == false)
            {
                return;
            }

            try
            {
                await client.Objects.DropAttachmentAsync(attachmentObjectId, _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("world-menu", "Dropped attachment.", new { action = "drop", objectId = attachmentObjectId, name });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ReportError(exception);
            }
        }
    }
}
