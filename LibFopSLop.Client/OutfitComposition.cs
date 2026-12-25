using System.Globalization;
using LibFopSLop.Protocol;

namespace LibFopSLop.Client
{
    public enum OutfitFolderMode
    {
        Replace,
        Add,
    }

    public sealed record OutfitChangeResult(InventoryContents CurrentOutfit, bool LinksChanged, OutfitInitializationStage? BakeStage, int SimulatorRequestsQueued = 0);

    /// <summary><see cref="Missing"/> names what could not be put on again because it is gone or in the Trash.</summary>
    public sealed record OutfitUndoResult(OutfitChangeResult Outfit, IReadOnlyList<string> Missing);

    internal sealed record OutfitEntry(Guid TargetId, string Name, string Description, int AssetType, int? LayerType)
    {
        internal const int FolderLink = 25;

        internal static OutfitEntry FromItem(InventoryItem item, string name, string description)
        {
            var type = item.AssetType ?? throw new InvalidOperationException("An outfit target has no recognized asset type.");
            var layer = item.Flags & 0xff;
            var valid = type switch
            {
                InventoryAis.BodyPart => layer is >= 0 and <= 3,
                InventoryAis.Clothing => layer is >= 4 and <= 16,
                InventoryAis.Object or InventoryAis.Gesture => true,
                _ => false,
            };
            if (valid == false)
            {
                throw new InvalidOperationException("An outfit target is not a supported wearable, attachment, or gesture.");
            }

            return new OutfitEntry(item.Id, name, description, type, type is InventoryAis.BodyPart or InventoryAis.Clothing ? layer : null);
        }

        internal LlsdXml.Value ToLink()
        {
            return new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["linked_id"] = new LlsdXml.Scalar<Guid>(TargetId),
                ["name"] = new LlsdXml.Scalar<string>(Name),
                ["desc"] = new LlsdXml.Scalar<string>(Description),
                ["type"] = new LlsdXml.Scalar<int>(IsFolder ? FolderLink : 24),
            });
        }

        internal bool IsFolder => AssetType == FolderLink;
    }

    internal static class OutfitComposition
    {
        internal static IReadOnlyList<OutfitEntry> ApplyFolder(IReadOnlyList<OutfitEntry> current, IReadOnlyList<OutfitEntry> source, InventoryFolder folder, OutfitFolderMode mode)
        {
            if (source.Count == 0)
            {
                throw new InvalidOperationException("The source folder contains no outfit items.");
            }

            if (mode == OutfitFolderMode.Add)
            {
                var missingBodyParts = source.Where(entry => entry.AssetType == InventoryAis.BodyPart
                    && current.Any(existing => existing.AssetType == InventoryAis.BodyPart && existing.LayerType == entry.LayerType) == false);
                return Normalize(current.Concat(source.Where(entry => entry.AssetType != InventoryAis.BodyPart)).Concat(missingBodyParts));
            }

            var replacement = current.Where(entry => entry.AssetType == InventoryAis.BodyPart).Concat(source);
            if (folder.PreferredType == InventoryAis.SavedOutfit)
            {
                replacement = replacement.Append(new OutfitEntry(folder.Id, folder.Name, string.Empty, OutfitEntry.FolderLink, null));
            }

            return Normalize(replacement);
        }

        internal static IReadOnlyList<OutfitEntry> Normalize(IEnumerable<OutfitEntry> entries)
        {
            var distinct = entries.Reverse().DistinctBy(entry => (entry.TargetId, entry.IsFolder)).Reverse().ToArray();
            var body = distinct.Where(entry => entry.AssetType == InventoryAis.BodyPart).GroupBy(entry => entry.LayerType).Select(group => group.Last()).ToArray();
            if (body.Length != 4)
            {
                throw new InvalidOperationException("An outfit must retain its shape, skin, hair, and eyes.");
            }

            var clothing = distinct.Where(entry => entry.AssetType == InventoryAis.Clothing).ToArray();
            if (clothing.Length > 60)
            {
                throw new InvalidOperationException("The outfit would exceed the viewer's 60 clothing-layer limit.");
            }

            var other = distinct.Where(entry => entry.AssetType is not (InventoryAis.BodyPart or InventoryAis.Clothing));
            var ordered = clothing.GroupBy(entry => entry.LayerType!.Value)
                .SelectMany(group => group.OrderBy(entry => LayerOrder(entry.Description, group.Key))
                    .ThenBy(entry => entry.Name, StringComparer.Ordinal)
                    .ThenBy(entry => entry.TargetId)
                    .Select((entry, index) => entry with { Description = "@" + (group.Key * 100 + index).ToString(CultureInfo.InvariantCulture) }));

            return body.Concat(ordered).Concat(other).ToArray();
        }

        /// <summary>
        /// Several clothing/body-part additions in one composition. With replace, each added (type, layer) drops the worn
        /// entries of that kind, and every addition of that kind in the set is kept (body parts resolve last-wins in Normalize).
        /// </summary>
        internal static IReadOnlyList<OutfitEntry> AddItems(IReadOnlyList<OutfitEntry> current, IReadOnlyList<OutfitEntry> additions, bool replace)
        {
            var addedIds = additions.Select(addition => addition.TargetId).ToHashSet();
            var replacedKinds = replace
                ? additions.Select(addition => (addition.AssetType, addition.LayerType)).ToHashSet()
                : [];
            var retained = current.Where(entry => addedIds.Contains(entry.TargetId) == false
                && (entry.IsFolder || replacedKinds.Contains((entry.AssetType, entry.LayerType)) == false));
            return Normalize(retained.Concat(additions));
        }

        /// <summary>An earlier outfit instead of the current one; a body part that is no longer there leaves the present one on.</summary>
        internal static IReadOnlyList<OutfitEntry> Restore(IReadOnlyList<OutfitEntry> current, IReadOnlyList<OutfitEntry> before)
            => Normalize(current.Where(entry => entry.AssetType == InventoryAis.BodyPart).Concat(before));

        /// <summary>Drops the item entries whose target is in the set; the base-outfit folder link stays.</summary>
        internal static IReadOnlyList<OutfitEntry> RemoveItems(IReadOnlyList<OutfitEntry> current, IReadOnlyCollection<Guid> itemIds)
        {
            var removed = itemIds as IReadOnlySet<Guid> ?? itemIds.ToHashSet();
            return Normalize(current.Where(entry => entry.IsFolder || removed.Contains(entry.TargetId) == false));
        }

        /// <summary>
        /// Take off folder items (LLAppearanceMgr::takeOffOutfit, llappearancemgr.cpp): the folder's worn clothing,
        /// attachments and gestures leave the outfit; body parts stay, as removeItemsFromAvatar skips them.
        /// </summary>
        internal static IReadOnlyList<OutfitEntry> TakeOffFolder(IReadOnlyList<OutfitEntry> current, IReadOnlyList<OutfitEntry> source)
        {
            var removed = source.Where(entry => entry.IsFolder == false && entry.AssetType != InventoryAis.BodyPart)
                .Select(entry => entry.TargetId)
                .ToHashSet();
            return RemoveItems(current, removed);
        }

        internal static IReadOnlyList<OutfitEntry> MoveLayer(IReadOnlyList<OutfitEntry> current, Guid targetId, int index)
        {
            var normalized = Normalize(current);
            var entry = normalized.Single(candidate => candidate.TargetId == targetId && candidate.IsFolder == false);
            if (entry.AssetType != InventoryAis.Clothing || entry.LayerType is not { } type)
            {
                throw new InvalidOperationException("Only clothing layers can be reordered.");
            }

            var layers = normalized.Where(candidate => candidate.AssetType == InventoryAis.Clothing && candidate.LayerType == type).ToList();
            if (index < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            // The viewer has nothing to reorder below two items and clamps a larger index to the last slot.
            if (layers.Count < 2)
            {
                return normalized;
            }
            if (index >= layers.Count)
            {
                index = layers.Count - 1;
            }

            layers.Remove(entry);
            layers.Insert(index, entry);
            var reordered = layers.Select((layer, position) => layer with { Description = "@" + (type * 100 + position).ToString(CultureInfo.InvariantCulture) });
            return normalized.Where(candidate => candidate.AssetType != InventoryAis.Clothing || candidate.LayerType != type).Concat(reordered).ToArray();
        }

        internal static int LayerOrder(string description, int type)
        {
            if (description.StartsWith('@')
                && int.TryParse(description.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var order)
                && order / 100 == type)
            {
                return order;
            }

            return int.MaxValue;
        }
    }
}
