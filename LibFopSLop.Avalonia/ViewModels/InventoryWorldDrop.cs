using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What an inventory drag is over in the world view (LLToolDragAndDrop::EDropTarget).</summary>
    public enum WorldDropTargetKind
    {
        None,
        Self,
        Avatar,
        Object,
        Land,
    }

    /// <summary>The operation one dragged row performs on the drop target.</summary>
    public enum WorldDropAction
    {
        None,
        RezOnLand,
        RezOnObject,
        Attach,
        Wear,
        WearFolder,
        ActivateGesture,
        Give,
        GiveFolder,
        AddToContents,
        AddFolderToContents,
        AddScript,
        ApplyTexture,
        ApplyMaterial,
    }

    /// <summary>EAcceptance (llui.h:86-96), in the same order so the weakest row decides a multi-row drag.</summary>
    public enum WorldDropAcceptance
    {
        No = 1,
        NoLocked = 3,
        YesCopySingle = 4,
        YesSingle = 5,
        YesCopyMulti = 6,
        YesMulti = 7,
    }

    /// <summary>The root object under the drag, with the permission facts willObjectAcceptInventory reads.</summary>
    public readonly record struct WorldDropObject(
        Guid HitId,
        Guid RootId,
        int Face,
        bool IsVolume,
        bool CanModify,
        bool AllowInventoryDrop,
        bool YouOwn,
        bool IsAttachment);

    public readonly record struct WorldDropModifiers(bool Control, bool Shift, bool Alt);

    public sealed record WorldDropPlan(WorldDropAcceptance Acceptance, IReadOnlyList<WorldDropStep> Steps)
    {
        /// <summary>The drop would be fine but for an RLV restriction.</summary>
        public bool HeldByRlv { get; init; }

        public static readonly WorldDropPlan Refused = new(WorldDropAcceptance.No, Array.Empty<WorldDropStep>());

        /// <summary>LLToolDragAndDrop::dragOrDrop3D (lltooldraganddrop.cpp:893-912): every row accepts, and the target
        /// takes several rows only when the weakest acceptance is a multi one.</summary>
        public bool CanDrop => Steps.Count > 0
            && Acceptance >= WorldDropAcceptance.YesCopySingle
            && (Acceptance >= WorldDropAcceptance.YesCopyMulti || Steps.Count == 1);
    }

    public readonly record struct WorldDropStep(InventoryTreeNodeViewModel Row, WorldDropAction Action, WorldDropAcceptance Acceptance);

    /// <summary>
    /// Inventory rows dragged onto the world view (IN5), following LLToolDragAndDrop's dispatch table
    /// (lltooldraganddrop.cpp:258-279) and its dad3d* handlers. Links (DAD_LINK) and the root folder are never accepted.
    /// </summary>
    public static class InventoryWorldDrop
    {
        private const uint PermTransfer = 0x2000;
        private const uint PermModify = 0x4000;
        private const uint PermCopy = 0x8000;
        private const uint PermItemUnrestricted = PermModify | PermCopy | PermTransfer;

        public static WorldDropPlan Plan(
            IReadOnlyList<InventoryTreeNodeViewModel> rows,
            WorldDropTargetKind target,
            WorldDropObject? targetObject,
            WorldDropModifiers modifiers,
            Func<WorldDropStep, bool>? allowedByRlv = null)
        {
            if (rows.Count == 0 || target == WorldDropTargetKind.None)
            {
                return WorldDropPlan.Refused;
            }

            var steps = new List<WorldDropStep>(rows.Count);
            var acceptance = WorldDropAcceptance.YesMulti;
            var held = false;
            foreach (var row in rows)
            {
                var (action, accept) = Resolve(row, target, targetObject, modifiers);
                if (accept >= WorldDropAcceptance.YesCopySingle && allowedByRlv?.Invoke(new WorldDropStep(row, action, accept)) == false)
                {
                    accept = WorldDropAcceptance.NoLocked;
                    held = true;
                }

                acceptance = (WorldDropAcceptance)Math.Min((int)acceptance, (int)accept);
                steps.Add(new WorldDropStep(row, action, accept));
            }

            return new WorldDropPlan(acceptance, steps) { HeldByRlv = held };
        }

        private static (WorldDropAction Action, WorldDropAcceptance Acceptance) Resolve(
            InventoryTreeNodeViewModel row,
            WorldDropTargetKind target,
            WorldDropObject? targetObject,
            WorldDropModifiers modifiers)
        {
            const WorldDropAcceptance no = WorldDropAcceptance.No;
            if (row.IsPlaceholder || row.IsLoadMore || row.IsLink || row.IsFolderLink || row.IsRoot)
            {
                return (WorldDropAction.None, no);
            }

            var library = row.Source == InventorySource.Library;
            if (row.IsFolder)
            {
                return target switch
                {
                    // dad3dWearCategory (2871-2937): Shift adds, otherwise replaces; Library folders copy and replace.
                    WorldDropTargetKind.Self when row.IsInTrash == false && row.PreferredType is not (14 or 46) => (WorldDropAction.WearFolder, WorldDropAcceptance.YesMulti),
                    // dad3dGiveInventoryCategory (3181-3197); the gift has to come from your own inventory.
                    WorldDropTargetKind.Avatar when library == false && row.IsInTrash == false && row.PreferredType is not (14 or 46) => (WorldDropAction.GiveFolder, WorldDropAcceptance.YesSingle),
                    // dad3dRezCategoryOnObject (3099-3110): only with Ctrl, into the object's contents.
                    WorldDropTargetKind.Object when modifiers.Control && library == false && targetObject is { } folderTarget
                        => (WorldDropAction.AddFolderToContents, ObjectAcceptsFolder(folderTarget)),
                    _ => (WorldDropAction.None, no),
                };
            }

            if (row.Item is not { } item)
            {
                return (WorldDropAction.None, no);
            }

            var assetType = item.AssetType ?? -1;
            var worn = row.IsWorn && assetType is 5 or 6 or 13;
            switch (target)
            {
                case WorldDropTargetKind.Self:
                    if (row.IsInTrash)
                    {
                        return (WorldDropAction.None, no);
                    }

                    return assetType switch
                    {
                        // dad3dRezAttachmentFromInv (2334-2390): not already worn; rez_attachment(item, 0, false) adds.
                        6 => worn ? (WorldDropAction.None, no) : (WorldDropAction.Attach, WorldDropAcceptance.YesSingle),
                        // dad3dWearItem (2789-2820): wearItemOnAvatar(replace = !Ctrl).
                        5 or 13 => (WorldDropAction.Wear, WorldDropAcceptance.YesMulti),
                        // dad3dActivateGesture (2822-2869).
                        21 => (WorldDropAction.ActivateGesture, WorldDropAcceptance.YesMulti),
                        _ => (WorldDropAction.None, no),
                    };
                case WorldDropTargetKind.Avatar:
                    // dad3dGiveInventory / dad3dGiveInventoryObject (3120-3179): own inventory, transferable, not worn.
                    // One that cannot be copied leaves the inventory; that is asked before it goes.
                    if (library || row.IsInTrash || worn || Allows(item.OwnerMask, PermTransfer) == false)
                    {
                        return (WorldDropAction.None, no);
                    }

                    return (WorldDropAction.Give, WorldDropAcceptance.YesSingle);
                case WorldDropTargetKind.Land:
                    // dad3dRezObjectOnLand (2393-2452): objects only; a no-copy or trashed item rezzes as a move.
                    if (assetType != 6 || worn)
                    {
                        return (WorldDropAction.None, no);
                    }

                    return (WorldDropAction.RezOnLand, RezAcceptance(row, item));
                case WorldDropTargetKind.Object when targetObject is { } dropObject:
                    return ResolveObject(row, item, assetType, worn, dropObject, modifiers);
                default:
                    return (WorldDropAction.None, no);
            }
        }

        private static (WorldDropAction, WorldDropAcceptance) ResolveObject(
            InventoryTreeNodeViewModel row,
            InventoryItem item,
            int assetType,
            bool worn,
            WorldDropObject target,
            WorldDropModifiers modifiers)
        {
            var library = row.Source == InventorySource.Library;
            switch (assetType)
            {
                case 6:
                    // dad3dRezObjectOnObject (2454-2530): Ctrl puts it in the contents, otherwise it rezzes on the surface.
                    if (worn)
                    {
                        return (WorldDropAction.None, WorldDropAcceptance.No);
                    }

                    return modifiers.Control
                        ? (WorldDropAction.AddToContents, ObjectAccepts(target, row, item, worn))
                        : (WorldDropAction.RezOnObject, RezAcceptance(row, item));
                case 10:
                    // dad3dRezScript (2532-2568): running unless Ctrl, into the root.
                    return (WorldDropAction.AddScript, library ? WorldDropAcceptance.No : ObjectAccepts(target, row, item, worn));
                case 0 or 57:
                    // dad3dApplyToObject (2616-2751): Ctrl adds to contents; otherwise the object must be modifiable.
                    if (modifiers.Control)
                    {
                        return (WorldDropAction.AddToContents, library ? WorldDropAcceptance.No : ObjectAccepts(target, row, item, worn));
                    }

                    if (target.CanModify == false)
                    {
                        return (WorldDropAction.None, WorldDropAcceptance.NoLocked);
                    }

                    // No-copy textures and materials move into the object; the official viewer confirms that first
                    // (ApplyInventoryToObject), so they are refused here and go in through Ctrl instead.
                    if (library == false && Allows(item.OwnerMask, PermCopy) == false)
                    {
                        return (WorldDropAction.None, WorldDropAcceptance.No);
                    }

                    // A no-transfer copy goes into the contents first (handleDropMaterialProtections, 1032-1058).
                    if (library == false && Allows(item.OwnerMask, PermTransfer) == false
                        && ObjectAccepts(target, row, item, worn) < WorldDropAcceptance.YesCopySingle)
                    {
                        return (WorldDropAction.None, WorldDropAcceptance.No);
                    }

                    return (assetType == 0 ? WorldDropAction.ApplyTexture : WorldDropAction.ApplyMaterial, WorldDropAcceptance.YesMulti);
                case 2:
                    // Calling cards in objects are disabled (willObjectAcceptInventory, 2125-2128).
                    return (WorldDropAction.None, WorldDropAcceptance.No);
                default:
                    // dad3dUpdateInventory (2940-2975): sounds, landmarks, notecards, clothing, body parts, animations,
                    // gestures and settings go into the root's contents.
                    return (WorldDropAction.AddToContents, library ? WorldDropAcceptance.No : ObjectAccepts(target, row, item, worn));
            }
        }

        private static WorldDropAcceptance RezAcceptance(InventoryTreeNodeViewModel row, InventoryItem item)
        {
            return row.IsInTrash || (row.Source != InventorySource.Library && Allows(item.OwnerMask, PermCopy) == false)
                ? WorldDropAcceptance.YesSingle
                : WorldDropAcceptance.YesCopySingle;
        }

        /// <summary>willObjectAcceptInventory (lltooldraganddrop.cpp:2076-2160).</summary>
        public static WorldDropAcceptance ObjectAccepts(WorldDropObject target, InventoryTreeNodeViewModel row, InventoryItem item, bool worn)
        {
            return row.IsLink ? WorldDropAcceptance.No : ObjectAccepts(target, item, worn);
        }

        /// <summary>willObjectAcceptInventory for one inventory item (links are never offered here).</summary>
        public static WorldDropAcceptance ObjectAccepts(WorldDropObject target, InventoryItem item, bool worn)
        {
            if (item.ParentId == target.RootId || item.AssetType == 2)
            {
                return WorldDropAcceptance.No;
            }

            var modify = target.CanModify || target.AllowInventoryDrop;
            var transfer = target.YouOwn || Allows(item.OwnerMask, PermTransfer);
            var unrestricted = item.BaseMask is not { } baseMask || (baseMask & PermItemUnrestricted) == PermItemUnrestricted;
            if (target.IsAttachment && unrestricted == false)
            {
                return WorldDropAcceptance.NoLocked;
            }

            if (modify && transfer && target.IsVolume && worn == false)
            {
                return WorldDropAcceptance.YesMulti;
            }

            return modify ? WorldDropAcceptance.No : WorldDropAcceptance.NoLocked;
        }

        /// <summary>dad3dUpdateInventoryCategory (2983-3097): not an attachment, a modifiable volume; every descendant is checked on drop.</summary>
        private static WorldDropAcceptance ObjectAcceptsFolder(WorldDropObject target)
        {
            if (target.IsVolume == false)
            {
                return WorldDropAcceptance.No;
            }

            if (target.IsAttachment)
            {
                return WorldDropAcceptance.NoLocked;
            }

            return target.CanModify || target.AllowInventoryDrop ? WorldDropAcceptance.YesMulti : WorldDropAcceptance.NoLocked;
        }

        /// <summary>Unknown masks (a row whose permissions were not fetched) are left for the simulator to refuse.</summary>
        private static bool Allows(uint? mask, uint bit) => mask is not { } value || (value & bit) != 0;
    }
}
