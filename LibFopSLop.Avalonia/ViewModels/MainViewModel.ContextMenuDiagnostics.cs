using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        /// <summary>
        /// Diagnostics: builds the object context menu for an observed object exactly as the
        /// right-click handler would, without opening the UI. Agents use this to verify entry order,
        /// labels and predicates from `/input` and `/events`; avatars are reported as unsupported here
        /// (the live menu still handles them).
        /// </summary>
        public IReadOnlyList<WorldContextMenuItem> BuildObjectContextMenu(
            Guid objectId,
            IReadOnlyList<Guid>? selectedRootIds = null)
        {
            if (objectId == Guid.Empty || _session.Client is not { } client)
            {
                return [];
            }

            var observed = client.Objects.GetObserved();
            if (observed.FirstOrDefault(candidate => candidate.Id == objectId) is null)
            {
                return [];
            }

            var scene = RenderScene.Capture();
            var worldObject = scene.Objects.FirstOrDefault(candidate => candidate.Id == objectId);
            if (worldObject is null || worldObject.Shape == WorldPrimitiveShape.Avatar)
            {
                return [];
            }

            var interaction = ResolveObjectInteraction(objectId);
            var land = ResolveLandInteraction();
            var isAttachment = worldObject.AttachmentPoint != 0;
            // Multi-selection mirrors the live right-click menu: every selected root drives take/copy/
            // delete, and two or more roots switch to the combined/separate variants.
            var roots = selectedRootIds is { Count: > 0 } selected
                ? selected.Where(id => id != Guid.Empty).Distinct().ToArray()
                : [objectId];
            var multiple = roots.Length > 1;
            var canTake = multiple
                ? roots.All(id => ResolveObjectInteraction(id).CanTake)
                : interaction.CanTake;
            var canCopy = multiple
                ? roots.All(id => ResolveObjectInteraction(id).CanCopy)
                : interaction.CanCopy;
            var canDelete = multiple
                ? roots.All(id => ResolveObjectInteraction(id).CanDelete)
                : interaction.CanDelete;
            var pathfinding = isAttachment == false
                ? ResolvePathfindingSelectionState(roots)
                : (Linksets: false, Characters: false);
            var pathfindingEnabled = isAttachment == false && IsPathfindingEnabled;
            var pbrMenu = isAttachment == false && roots.Length <= 1
                ? ResolvePbrMaterialMenuState(objectId, ResolveObjectFaceCount(objectId))
                : default;
            var info = new WorldObjectContextMenuInfo(
                HasObject: true,
                IsAvatar: false,
                IsAttachment: isAttachment,
                HandlesTouch: interaction.HandlesTouch,
                ClickAction: interaction.ClickAction,
                IsSittable: interaction.IsSittable,
                IsSeatedOnSelection: interaction.IsSeatedOnSelection,
                CanFocus: worldObject is not null,
                SaleType: interaction.SaleType,
                SalePrice: interaction.SalePrice,
                CanOpen: interaction.CanOpen,
                CanTake: canTake && isAttachment == false && RlvAllowsDeleteOrReturn(roots),
                CanCopy: canCopy && isAttachment == false && RlvAllowsTakeCopy(roots),
                CanDelete: canDelete && isAttachment == false && RlvAllowsDeleteOrReturn(roots),
                TakesMoney: interaction.TakesMoney,
                LandLocalId: land.ParcelLocalId,
                LandForSale: land.ForSale,
                LandSalePrice: land.SalePrice,
                LandUsesPassList: land.UsesPassList,
                LandPassPrice: land.PassPrice,
                LandOwnedBySelf: land.OwnedBySelf,
                CanReturn: isAttachment == false && land.OwnedBySelf && interaction.OwnedBySelf == false && RlvAllowsDeleteOrReturn([objectId]),
                OwnedBySelf: interaction.OwnedBySelf,
                CanDerender: isAttachment == false,
                CanNavigate: isAttachment == false && CanNavigateToObject(objectId),
                IsMuted: interaction.IsMuted,
                CanWear: isAttachment == false
                    && interaction.OwnedBySelf
                    && interaction.IsSeatedOnSelection == false,
                CanScript: isAttachment == false && interaction.CanScript,
                CanReportObject: isAttachment == false,
                CanBuild: isAttachment == false && land.CanBuild,
                SelectionRootCount: Math.Max(1, roots.Length),
                CanEdit: isAttachment == false,
                ShowPathfindingLinksets: pathfindingEnabled,
                EnablePathfindingLinksets: pathfinding.Linksets,
                ShowPathfindingCharacters: pathfindingEnabled && pathfinding.Characters,
                EnablePathfindingCharacters: pathfinding.Characters,
                CanSaveBackToContents: isAttachment == false
                    && roots.Length <= 1
                    && ResolveFromTaskId(roots.Length == 1 ? roots[0] : objectId) != Guid.Empty,
                IsAnimesh: isAttachment == false && ResolveAnimeshRoot(objectId) != Guid.Empty,
                ShowPbrMaterial: pbrMenu.Show,
                CanEditPbrMaterial: pbrMenu.Enabled,
                CanBuyObjects: RlvAllowsBuying,
                CanPayResidents: RlvAllowsPayingResidents,
                CopySourceName: CopySourceName,
                PutBackName: PutBackName,
                EditPermitted: RlvAllowsEditing(roots.Length > 0 ? roots : [objectId]));
            return WorldObjectContextMenu.Build(info);
        }

        /// <summary>
        /// Diagnostics: the avatar menus (menu_avatar_self.xml, menu_avatar_other.xml) for an observed avatar, or with
        /// <paramref name="attachmentObjectId"/> the attachment menus (menu_attachment_self.xml / _other.xml), built with
        /// the same predicates as the right-click handler.
        /// </summary>
        public IReadOnlyList<WorldContextMenuItem> BuildAvatarContextMenu(Guid avatarId, Guid attachmentObjectId)
        {
            if (avatarId == Guid.Empty || _session.Client is null)
            {
                return [];
            }

            var isSelf = avatarId == SelfId;
            var isAttachment = attachmentObjectId != Guid.Empty;
            var isSelfAttachment = isSelf && isAttachment;
            var resident = DescribeForMenu(avatarId);
            var attachmentItem = isSelfAttachment ? ResolveAttachmentItem(attachmentObjectId) : default;
            var land = ResolveLandInteraction();
            var pbrMenu = isSelfAttachment
                ? ResolvePbrMaterialMenuState(attachmentObjectId, ResolveObjectFaceCount(attachmentObjectId))
                : default;
            var info = new WorldObjectContextMenuInfo(
                HasObject: true,
                IsAvatar: true,
                IsAttachment: isAttachment,
                HandlesTouch: isSelfAttachment && ResolveObjectInteraction(attachmentObjectId).HandlesTouch,
                ClickAction: null,
                IsSittable: false,
                IsSeatedOnSelection: false,
                CanFocus: true,
                AvatarRenderMode: AvatarRenderModeFor(avatarId),
                IsFriend: IsFriend(avatarId),
                IsSelf: isSelf,
                IsSeated: IsSeated,
                IsFlying: IsFlying,
                IsSelfAttachment: isSelfAttachment,
                CanDetach: isSelfAttachment && RlvAllowsDetaching(attachmentObjectId),
                CanEdit: isSelfAttachment,
                ShowPbrMaterial: pbrMenu.Show,
                CanEditPbrMaterial: pbrMenu.Enabled,
                CanModerate: isSelf == false && CanModerateAvatar(avatarId),
                CanGive: resident.CanGive,
                IsMuted: resident.IsBlocked,
                InviteGroups: isSelf ? null : ResolveInviteGroups(),
                IsOtherAttachment: isSelf == false && isAttachment,
                HasAttachmentItem: attachmentItem.ItemId != Guid.Empty,
                AttachmentIsFavorite: attachmentItem.Favorite,
                CanDropAttachment: isSelfAttachment && attachmentItem.ItemId != Guid.Empty && land.CanBuild,
                TakeOffClothing: isSelf ? ResolveTakeOffClothing() : null,
                HasWornAttachments: isSelf && HasWornAttachments,
                FilledAttachPoints: isSelf ? ResolveFilledAttachPoints() : null,
                CanPayResidents: RlvAllowsPayingResidents,
                CanMessage: isSelf || RlvAllowsConversation(avatarId),
                EditPermitted: RlvAllowsEditing([attachmentObjectId]));
            return WorldObjectContextMenu.Build(info);
        }
    }
}
