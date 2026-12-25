using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public enum InventorySource
    {
        Personal,
        Library,
    }

    public sealed record InventorySkeleton(Guid RootId, IReadOnlyList<InventoryFolder> Folders);

    public sealed record InventoryFolder(Guid Id, Guid ParentId, string Name, int PreferredType, int? Version, Guid? ThumbnailId = null, bool Favorite = false);

    public sealed record InventoryItem(Guid Id, Guid ParentId, string Name, string Description, int? AssetType, int? InventoryType, int? Flags, Guid? ThumbnailId = null, bool Favorite = false)
    {
        /// <summary>The item's asset id when the folder response carried it.</summary>
        public Guid? AssetId { get; init; }

        /// <summary>When the item was made or came into the inventory, in Unix seconds.</summary>
        public uint? CreatedAt { get; init; }

        public Guid? CreatorId { get; init; }
        public Guid? OwnerId { get; init; }
        public Guid? GroupId { get; init; }
        public uint? BaseMask { get; init; }
        public uint? OwnerMask { get; init; }
        public uint? GroupMask { get; init; }
        public uint? EveryoneMask { get; init; }
        public uint? NextOwnerMask { get; init; }
        public bool? IsGroupOwned { get; init; }
    }

    public sealed record InventoryLink(Guid Id, Guid ParentId, string Name, string Description, Guid TargetId, bool IsFolderLink, InventoryItem? Item, InventoryFolder? Folder);

    /// <summary>The subset of AIS item metadata shared by base items and link rows for thumbnail/favorite edits.</summary>
    public sealed record InventoryObjectMetadata(Guid Id, Guid ParentId, bool IsLink, Guid? ThumbnailId, bool Favorite);

    public sealed record InventoryContents(InventoryFolder Folder, IReadOnlyList<InventoryFolder> Folders, IReadOnlyList<InventoryItem> Items, IReadOnlyList<InventoryLink> Links);

    internal static partial class InventoryAis
    {
        internal const int OrdinaryFolder = -1;
        internal const int CurrentOutfit = 46;
        internal const int SavedOutfit = 47;
        internal const int Clothing = 5;
        internal const int Object = 6;
        internal const int BodyPart = 13;
        internal const int Gesture = 21;

        internal static InventoryContents ReadContents(LlsdXml.Value data, Guid expectedId, bool currentOutfit)
        {
            var map = Map(data);
            var folder = ReadFolder(map);
            if ((expectedId != Guid.Empty && folder.Id != expectedId) || (currentOutfit && folder.PreferredType != CurrentOutfit) || folder.Version is null)
            {
                throw Invalid();
            }

            var embedded = Map(Field(map, "_embedded"));
            var ids = new HashSet<Guid>();
            var linksOnly = currentOutfit || folder.PreferredType is CurrentOutfit or SavedOutfit;
            // A depth fetch nests each category's own descendants in that category's _embedded map
            // (llaisapi.cpp AISUpdate::parseCategory recurses into it), so every level is read. Each child's parent
            // must be the requested folder or another category in the same response.
            var levels = new List<LlsdXml.Map> { embedded };
            var folders = new List<InventoryFolder>();
            for (var level = 0; level < levels.Count; level++)
            {
                folders.AddRange(ReadCategories(levels[level], folder.Id, ids, linksOnly, levels));
            }

            var parents = new HashSet<Guid>(folders.Select(child => child.Id)) { folder.Id };
            if (folders.Any(child => child.ParentId == child.Id || parents.Contains(child.ParentId) == false))
            {
                throw Invalid();
            }

            var items = new List<InventoryItem>();
            var links = new List<InventoryLink>();
            foreach (var level in levels)
            {
                items.AddRange(ReadChildren(level, "items", parents, ids, ReadItem, child => (child.Id, child.ParentId), linksOnly));
                links.AddRange(ReadChildren(level, "links", parents, ids, ReadLink, child => (child.Id, child.ParentId), false));
            }

            return new InventoryContents(folder, folders.AsReadOnly(), items.AsReadOnly(), links.AsReadOnly());
        }

        private static IReadOnlyList<InventoryFolder> ReadCategories(LlsdXml.Map embedded, Guid root, HashSet<Guid> ids, bool optional, List<LlsdXml.Map>? nested = null)
        {
            var value = Field(embedded, "categories");
            if (value is null)
            {
                return Array.Empty<InventoryFolder>();
            }

            var folders = new List<InventoryFolder>();
            foreach (var (id, entry) in Map(value).Entries)
            {
                var category = Map(entry);
                var child = ReadFolder(category);
                if (Guid.TryParseExact(id, "D", out var keyId) == false || keyId != child.Id || ids.Add(keyId) == false)
                {
                    throw Invalid();
                }

                folders.Add(child);
                if (nested is not null && Field(category, "_embedded") is LlsdXml.Map descendants)
                {
                    nested.Add(descendants);
                }
            }

            return folders.AsReadOnly();
        }

        private static IReadOnlyList<T> ReadChildren<T>(
            LlsdXml.Map embedded,
            string key,
            HashSet<Guid> parents,
            HashSet<Guid> ids,
            Func<LlsdXml.Map, T> read,
            Func<T, (Guid Id, Guid ParentId)> identify,
            bool optional)
        {
            var value = Field(embedded, key);
            if (value is null)
            {
                // The links endpoint omits categories/items, and servers may omit any empty child map.
                return Array.Empty<T>();
            }

            var children = new List<T>();
            foreach (var (id, entry) in Map(value).Entries)
            {
                var child = read(Map(entry));
                var identity = identify(child);
                if (Guid.TryParseExact(id, "D", out var keyId) == false || keyId != identity.Id
                    || parents.Contains(identity.ParentId) == false || ids.Add(keyId) == false)
                {
                    throw Invalid();
                }

                children.Add(child);
            }

            return children.AsReadOnly();
        }

        internal static InventoryFolder ReadFolder(LlsdXml.Map map)
        {
            var version = Number(map, "version");
            return new InventoryFolder(Id(map, "category_id"), Id(map, "parent_id", true), Text(map, "name"),
                Number(map, "type_default") ?? Number(map, "type") ?? throw Invalid(), version >= 0 ? version : null,
                ReadThumbnail(map), ReadFavorite(map));
        }

        internal static InventoryItem ReadItem(LlsdXml.Map map)
        {
            var assetType = Field(map, "type") switch
            {
                LlsdXml.Scalar<int> number => number.Data,
                LlsdXml.Scalar<string> { Data: "texture" } => 0,
                LlsdXml.Scalar<string> { Data: "sound" } => 1,
                LlsdXml.Scalar<string> { Data: "callcard" } => 2,
                LlsdXml.Scalar<string> { Data: "landmark" } => 3,
                LlsdXml.Scalar<string> { Data: "clothing" } => Clothing,
                LlsdXml.Scalar<string> { Data: "object" } => Object,
                LlsdXml.Scalar<string> { Data: "notecard" } => 7,
                LlsdXml.Scalar<string> { Data: "lsltext" } => 10,
                LlsdXml.Scalar<string> { Data: "lslbyte" } => 11,
                LlsdXml.Scalar<string> { Data: "bodypart" } => BodyPart,
                LlsdXml.Scalar<string> { Data: "snapshot" } => 15,
                LlsdXml.Scalar<string> { Data: "animatn" } => 20,
                LlsdXml.Scalar<string> { Data: "gesture" } => Gesture,
                LlsdXml.Scalar<string> { Data: "settings" } => 56,
                LlsdXml.Scalar<string> { Data: "material" } => 57,
                LlsdXml.Scalar<string> { Data: "gltf" } => 58,
                LlsdXml.Scalar<string> { Data: "glbin" } => 59,
                _ => (int?)null,
            };
            var flags = unchecked((int?)Bits(map, "flags"));

            // AIS names the inventory type; the numeric fallback only covers servers that send an integer.
            var inventoryType = Field(map, "inv_type") switch
            {
                LlsdXml.Scalar<string> { Data: "texture" } => 0,
                LlsdXml.Scalar<string> { Data: "sound" } => 1,
                LlsdXml.Scalar<string> { Data: "callcard" } => 2,
                LlsdXml.Scalar<string> { Data: "landmark" } => 3,
                LlsdXml.Scalar<string> { Data: "object" } => Object,
                LlsdXml.Scalar<string> { Data: "notecard" } => 7,
                LlsdXml.Scalar<string> { Data: "script" } => 10,
                LlsdXml.Scalar<string> { Data: "snapshot" } => 15,
                LlsdXml.Scalar<string> { Data: "attach" } => 17,
                LlsdXml.Scalar<string> { Data: "wearable" } => 18,
                LlsdXml.Scalar<string> { Data: "animation" } => 19,
                LlsdXml.Scalar<string> { Data: "gesture" } => 20,
                LlsdXml.Scalar<string> { Data: "settings" } => 25,
                LlsdXml.Scalar<string> { Data: "material" } => 26,
                LlsdXml.Scalar<string> { Data: "gltf" } => 27,
                LlsdXml.Scalar<string> { Data: "glbin" } => 28,
                _ => Number(map, "inv_type"),
            };
            var permissions = Field(map, "permissions") as LlsdXml.Map;
            return new InventoryItem(Id(map, "item_id"), Id(map, "parent_id"), Text(map, "name"), Text(map, "desc"), assetType, inventoryType, flags, ReadThumbnail(map), ReadFavorite(map))
            {
                AssetId = ReadAssetId(map),
                CreatedAt = ReadCreationDate(map),
                CreatorId = OptionalId(permissions, "creator_id"),
                OwnerId = OptionalId(permissions, "owner_id"),
                GroupId = OptionalId(permissions, "group_id"),
                BaseMask = Bits(permissions, "base_mask"),
                OwnerMask = Bits(permissions, "owner_mask"),
                GroupMask = Bits(permissions, "group_mask"),
                EveryoneMask = Bits(permissions, "everyone_mask"),
                NextOwnerMask = Bits(permissions, "next_owner_mask"),
                IsGroupOwned = (Field(permissions, "is_owner_group") as LlsdXml.Scalar<bool>)?.Data,
            };
        }

        private static uint? ReadCreationDate(LlsdXml.Map map)
        {
            return (Field(map, "created_at") ?? Field(map, "creation_date")) switch
            {
                LlsdXml.Scalar<int> { Data: > 0 } seconds => (uint)seconds.Data,
                LlsdXml.Scalar<uint> { Data: > 0 } seconds => seconds.Data,
                LlsdXml.Scalar<DateTimeOffset> date when date.Data.ToUnixTimeSeconds() is > 0 and <= uint.MaxValue and var seconds => (uint)seconds,
                _ => null,
            };
        }

        /// <summary>
        /// Reads the AIS thumbnail map. The viewer treats a missing map or a missing asset_id as no thumbnail
        /// (llinventory.cpp:1593-1615 for folders, :788-814 for items).
        /// </summary>
        internal static Guid? ReadThumbnail(LlsdXml.Map map)
        {
            if (Field(map, "thumbnail") is not LlsdXml.Map thumbnail)
            {
                return null;
            }

            return Field(thumbnail, "asset_id") switch
            {
                LlsdXml.Scalar<Guid> uuid when uuid.Data != Guid.Empty => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var id) && id != Guid.Empty => id,
                _ => null,
            };
        }

        /// <summary>Reads the AIS favorite map; a missing map or missing toggled value is false (llinventory.cpp:805-814).</summary>
        internal static bool ReadFavorite(LlsdXml.Map map)
        {
            return Field(map, "favorite") is LlsdXml.Map favorite
                && Field(favorite, "toggled") is LlsdXml.Scalar<bool> { Data: true };
        }

        internal static InventoryLink ReadLink(LlsdXml.Map map)
        {
            var kind = Field(map, "type") switch
            {
                LlsdXml.Scalar<string> { Data: "link" } or LlsdXml.Scalar<int> { Data: 24 } => false,
                LlsdXml.Scalar<string> { Data: "link_f" } or LlsdXml.Scalar<int> { Data: 25 } => true,
                _ => throw Invalid(),
            };

            var target = Id(map, "linked_id");
            InventoryItem? item = null;
            InventoryFolder? folder = null;
            if (Field(map, "_embedded") is LlsdXml.Map embedded)
            {
                if (kind && Field(embedded, "category") is { } category)
                {
                    folder = ReadFolder(Map(category));
                }
                else if (kind == false && Field(embedded, "item") is { } targetItem)
                {
                    item = ReadItem(Map(targetItem));
                }
            }

            if ((item is not null && item.Id != target) || (folder is not null && folder.Id != target))
            {
                throw Invalid();
            }

            return new InventoryLink(Id(map, "item_id"), Id(map, "parent_id"), Text(map, "name"), Text(map, "desc"), target, kind, item, folder);
        }

        internal static LlsdXml.Value? Field(LlsdXml.Map? map, string key)
        {
            return map?.Entries.GetValueOrDefault(key);
        }

        internal static LlsdXml.Map Map(LlsdXml.Value? value)
        {
            return value as LlsdXml.Map ?? throw Invalid();
        }

        internal static int? Number(LlsdXml.Map map, string key)
        {
            return Field(map, key) is LlsdXml.Scalar<int> number ? number.Data : null;
        }

        private static string Text(LlsdXml.Map map, string key)
        {
            return Field(map, key) is LlsdXml.Scalar<string> text ? text.Data : string.Empty;
        }

        internal static Guid Id(LlsdXml.Map map, string key, bool allowEmpty = false)
        {
            var id = Field(map, key) switch
            {
                LlsdXml.Scalar<Guid> uuid => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var parsed) => parsed,
                _ => throw Invalid(),
            };

            return id != Guid.Empty || allowEmpty ? id : throw Invalid();
        }

        /// <summary>Reads an optional UUID value without throwing, for tolerant batch-row scanning.</summary>
        internal static bool TryId(LlsdXml.Value? value, out Guid id)
        {
            id = value switch
            {
                LlsdXml.Scalar<Guid> uuid => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var parsed) => parsed,
                _ => Guid.Empty,
            };
            return id != Guid.Empty;
        }

        internal static GridException Invalid()
        {
            return new(GridErrorCode.InvalidCapabilityResponse);
        }
    }
}
