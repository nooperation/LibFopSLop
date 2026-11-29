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

    public sealed record InventoryFolder(Guid Id, Guid ParentId, string Name, int PreferredType, int? Version);

    public sealed record InventoryItem(Guid Id, Guid ParentId, string Name, string Description, int? AssetType, int? InventoryType, int? Flags);

    public sealed record InventoryLink(Guid Id, Guid ParentId, string Name, string Description, Guid TargetId, bool IsFolderLink, InventoryItem? Item, InventoryFolder? Folder);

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
            return new InventoryContents(folder,
                ReadChildren(embedded, "categories", folder.Id, ids, ReadFolder, child => (child.Id, child.ParentId), linksOnly),
                ReadChildren(embedded, "items", folder.Id, ids, ReadItem, child => (child.Id, child.ParentId), linksOnly),
                ReadChildren(embedded, "links", folder.Id, ids, ReadLink, child => (child.Id, child.ParentId), false));
        }

        private static IReadOnlyList<T> ReadChildren<T>(
            LlsdXml.Map embedded,
            string key,
            Guid parent,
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
                if (Guid.TryParseExact(id, "D", out var keyId) == false || keyId != identity.Id || identity.ParentId != parent || ids.Add(keyId) == false)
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
                Number(map, "type_default") ?? Number(map, "type") ?? throw Invalid(), version >= 0 ? version : null);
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
            return new InventoryItem(Id(map, "item_id"), Id(map, "parent_id"), Text(map, "name"), Text(map, "desc"), assetType, inventoryType, flags);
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

        internal static GridException Invalid()
        {
            return new(GridErrorCode.InvalidCapabilityResponse);
        }
    }
}
