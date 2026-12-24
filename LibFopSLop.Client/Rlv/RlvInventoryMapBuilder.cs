using LibFopSLop.Rlv;

namespace LibFopSLop.Client
{
    /// <summary>One attachment the avatar wears, as the scene shows it.</summary>
    public readonly record struct RlvWornAttachment(Guid ItemId, Guid ObjectId, AttachmentPoint Point);

    /// <summary>
    /// Builds the RLV view of the inventory: the shared <c>#RLV</c> tree with the worn state of each of its items,
    /// and the worn items that live outside it.
    /// </summary>
    public static class RlvInventoryMapBuilder
    {
        public const string SharedFolderName = "#RLV";

        /// <summary>The root used when the account has no <c>#RLV</c> folder, so worn items outside it are still visible.</summary>
        public static readonly Guid MissingSharedFolderId = new("52654c56-0000-4000-8000-000000000001");

        internal const int ClothingAsset = 5;
        private const int ObjectAsset = 6;
        internal const int BodyPartAsset = 13;
        private const int GestureAsset = 21;

        /// <param name="sharedTree">The <c>#RLV</c> folder fetched with all its descendants, or null when there is none.</param>
        /// <param name="currentOutfit">The Current Outfit Folder: its links name the worn wearables and active gestures.</param>
        /// <param name="attachments">The avatar's attachments from the scene.</param>
        public static InventoryMap Build(
            InventoryContents? sharedTree,
            InventoryContents? currentOutfit,
            IReadOnlyCollection<RlvWornAttachment> attachments,
            IReadOnlyDictionary<Guid, InventoryContents>? linkedFolders = null,
            IReadOnlyDictionary<Guid, InventoryFolder>? inventoryFolders = null)
        {
            ArgumentNullException.ThrowIfNull(attachments);

            var attachedByItem = new Dictionary<Guid, RlvWornAttachment>();
            foreach (var attachment in attachments)
            {
                if (attachment.ItemId != Guid.Empty)
                {
                    attachedByItem[attachment.ItemId] = attachment;
                }
            }

            // Target items of the outfit links, by item id
            var outfitItems = new Dictionary<Guid, InventoryItem>();
            if (currentOutfit is not null)
            {
                foreach (var link in currentOutfit.Links)
                {
                    if (link.IsFolderLink == false && link.Item is { } target)
                    {
                        outfitItems[target.Id] = target;
                    }
                }
            }

            var root = new RlvSharedFolder(sharedTree?.Folder.Id ?? MissingSharedFolderId, SharedFolderName);
            var sharedItemIds = new HashSet<Guid>();
            if (sharedTree is not null)
            {
                var folders = new Dictionary<Guid, RlvSharedFolder> { [root.Id] = root };
                var pending = new List<InventoryFolder>(sharedTree.Folders);

                // Parents can follow their children in a recursive response, so place folders until none is left to place
                while (pending.Count != 0)
                {
                    var placed = 0;
                    for (var i = pending.Count - 1; i >= 0; i--)
                    {
                        var folder = pending[i];
                        if (folders.TryGetValue(folder.ParentId, out var parent) == false)
                        {
                            continue;
                        }

                        if (string.IsNullOrEmpty(folder.Name) == false && folders.ContainsKey(folder.Id) == false)
                        {
                            folders[folder.Id] = parent.AddChild(folder.Id, folder.Name);
                        }

                        pending.RemoveAt(i);
                        placed++;
                    }

                    if (placed == 0)
                    {
                        break;
                    }
                }

                foreach (var item in sharedTree.Items)
                {
                    if (folders.TryGetValue(item.ParentId, out var folder) == false || IsOutfitItem(item) == false || string.IsNullOrEmpty(item.Name))
                    {
                        continue;
                    }

                    AddSharedItem(folder, item, item.Name, false, outfitItems, attachedByItem);
                    sharedItemIds.Add(item.Id);
                }

                foreach (var link in sharedTree.Links)
                {
                    if (link.IsFolderLink == true || link.Item is not { } target
                        || folders.TryGetValue(link.ParentId, out var folder) == false || IsOutfitItem(target) == false)
                    {
                        continue;
                    }

                    var name = string.IsNullOrEmpty(link.Name) ? target.Name : link.Name;
                    if (string.IsNullOrEmpty(name))
                    {
                        continue;
                    }

                    var added = AddSharedItem(folder, target, name, true, outfitItems, attachedByItem);
                    added.TargetNoStrip = IsTargetNoStrip(target, inventoryFolders);
                    sharedItemIds.Add(target.Id);
                }

                // A folder link folds its target's items into the folder holding the link, for force wear and removal
                foreach (var link in sharedTree.Links)
                {
                    if (link.IsFolderLink == false || folders.TryGetValue(link.ParentId, out var folder) == false)
                    {
                        continue;
                    }

                    var targetItems = linkedFolders is not null && linkedFolders.TryGetValue(link.TargetId, out var contents)
                        ? contents.Items.Concat(contents.Links.Where(entry => entry.IsFolderLink == false).Select(entry => entry.Item).OfType<InventoryItem>())
                        : sharedTree.Items.Where(item => item.ParentId == link.TargetId && link.TargetId != link.ParentId);
                    foreach (var target in targetItems)
                    {
                        if (IsOutfitItem(target) == false || string.IsNullOrEmpty(target.Name))
                        {
                            continue;
                        }

                        var (attachedTo, attachedPrim, wornOn, gesture) = WornState(target, outfitItems, attachedByItem);
                        var folded = folder.AddFoldedItem(target.Id, target.Name, attachedTo, attachedPrim, wornOn, gesture);
                        folded.TargetNoStrip = IsTargetNoStrip(target, inventoryFolders);
                        if (target.AssetType is ClothingAsset or BodyPartAsset)
                        {
                            folded.WearableType = ToRlvWearable(target);
                        }
                    }
                }
            }

            var external = new Dictionary<Guid, RlvInventoryItem>();
            foreach (var item in outfitItems.Values)
            {
                if (sharedItemIds.Contains(item.Id) || IsOutfitItem(item) == false || string.IsNullOrEmpty(item.Name))
                {
                    continue;
                }

                var (attachedTo, attachedPrim, wornOn, gesture) = WornState(item, outfitItems, attachedByItem);
                if (attachedTo is null && wornOn is null && gesture != RlvGestureState.Active)
                {
                    continue;
                }

                external[item.Id] = new RlvInventoryItem(item.Id, item.Name, false, item.ParentId, attachedTo, attachedPrim, wornOn, gesture);
            }

            // An attachment the outfit folder does not list yet (it was only just attached) is still worn
            foreach (var attachment in attachedByItem.Values)
            {
                if (sharedItemIds.Contains(attachment.ItemId) || external.ContainsKey(attachment.ItemId))
                {
                    continue;
                }

                external[attachment.ItemId] = new RlvInventoryItem(
                    attachment.ItemId, "Attachment", false, (Guid?)null, ToRlvPoint(attachment.Point), attachment.ObjectId, null, null);
            }

            return new InventoryMap(root, external.Values);
        }

        /// <summary>The asset type of an item RLV can wear, attach or activate; anything else is not part of the map.</summary>
        public static bool IsOutfitItem(InventoryItem item)
        {
            return item.AssetType is ClothingAsset or BodyPartAsset or ObjectAsset or GestureAsset;
        }

        public static bool IsAttachable(InventoryItem item)
        {
            return item.AssetType == ObjectAsset;
        }

        /// <summary>The wearable type of a clothing or body part item, from the low byte of its inventory flags.</summary>
        public static RlvWearableType ToRlvWearable(InventoryItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            var layer = (item.Flags ?? 0) & 0xff;
            return layer <= (int)RlvWearableType.Universal ? (RlvWearableType)layer : RlvWearableType.Invalid;
        }

        public static RlvAttachmentPoint ToRlvPoint(AttachmentPoint point)
        {
            // Both enumerations follow avatar_lad.xml numbering
            var value = (int)point;
            return value is >= 0 and <= (int)RlvAttachmentPoint.RightHindFoot ? (RlvAttachmentPoint)value : RlvAttachmentPoint.Default;
        }

        public static AttachmentPoint ToClientPoint(RlvAttachmentPoint point)
        {
            var value = (int)point;
            return Enum.IsDefined((AttachmentPoint)value) ? (AttachmentPoint)value : AttachmentPoint.Default;
        }

        /// <summary>
        /// RlvForceWear::isStrippable for a link's target: "nostrip" in the target's name or in a folder holding it,
        /// climbing past folded folders (<c>.(point)</c> and <c>.(nostrip)</c>) to their parent.
        /// </summary>
        internal static bool IsTargetNoStrip(InventoryItem target, IReadOnlyDictionary<Guid, InventoryFolder>? folders)
        {
            if (target.Name.Contains("nostrip", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var parent = target.ParentId;
            for (var depth = 0; depth < 16 && folders is not null && folders.TryGetValue(parent, out var folder); depth++)
            {
                if (folder.Name.Contains("nostrip", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                var folded = folder.Name.StartsWith('.') && LibFopSLop.Rlv.RlvCommon.TryGetAttachmentPointFromItemName(folder.Name, out _);
                if (folded == false)
                {
                    return false;
                }

                parent = folder.ParentId;
            }

            return false;
        }

        private static RlvInventoryItem AddSharedItem(
            RlvSharedFolder folder,
            InventoryItem item,
            string name,
            bool isLink,
            Dictionary<Guid, InventoryItem> outfitItems,
            Dictionary<Guid, RlvWornAttachment> attachedByItem)
        {
            var (attachedTo, attachedPrim, wornOn, gesture) = WornState(item, outfitItems, attachedByItem);
            var added = folder.AddItem(item.Id, name, isLink, attachedTo, attachedPrim, wornOn, gesture);
            if (item.AssetType is ClothingAsset or BodyPartAsset)
            {
                added.WearableType = ToRlvWearable(item);
            }

            return added;
        }

        private static (RlvAttachmentPoint? AttachedTo, Guid? AttachedPrim, RlvWearableType? WornOn, RlvGestureState? Gesture) WornState(
            InventoryItem item,
            Dictionary<Guid, InventoryItem> outfitItems,
            Dictionary<Guid, RlvWornAttachment> attachedByItem)
        {
            switch (item.AssetType)
            {
                case ObjectAsset:
                {
                    if (attachedByItem.TryGetValue(item.Id, out var attachment))
                    {
                        return (ToRlvPoint(attachment.Point), attachment.ObjectId, null, null);
                    }

                    return (null, null, null, null);
                }
                case ClothingAsset:
                case BodyPartAsset:
                {
                    if (outfitItems.ContainsKey(item.Id) == false)
                    {
                        return (null, null, null, null);
                    }

                    return (null, null, ToRlvWearable(item), null);
                }
                case GestureAsset:
                {
                    return (null, null, null, outfitItems.ContainsKey(item.Id) ? RlvGestureState.Active : RlvGestureState.Inactive);
                }
                default:
                {
                    return (null, null, null, null);
                }
            }
        }
    }
}
