using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private static SimInventoryItem ToWireInventoryItem(InventoryItemDetails details, string errorPrefix)
        {
            // Some AIS item replies, notably copies made from Library content, omit CreatorID.
            // Falling back to the current owner lets the object be attached or rezzed; the
            // simulator uses the creator as display metadata for an owned inventory object.
            var creator = details.CreatorId is { } candidate && candidate != Guid.Empty
                ? candidate
                : details.OwnerId ?? Guid.Empty;
            if (creator == Guid.Empty)
            {
                throw new ObjectException(errorPrefix + "CreatorUnavailable");
            }
            var created = RequireInventoryWireField(details.CreatedAt, errorPrefix, "CreationDate").ToUnixTimeSeconds();
            if (created < int.MinValue || created > int.MaxValue)
            {
                throw new ObjectException(errorPrefix + "CreationDateOutOfRange");
            }
            var saleType = details.SaleType switch
            {
                "not" => (byte)0,
                "orig" => (byte)1,
                "copy" => (byte)2,
                "cntn" => (byte)3,
                _ => throw new ObjectException(errorPrefix + "SaleTypeUnavailable"),
            };
            var assetType = RequireInventoryWireField(details.Item.AssetType, errorPrefix, "AssetType");
            var inventoryType = RequireInventoryWireField(details.Item.InventoryType, errorPrefix, "InventoryType");
            if (assetType is < 0 or > sbyte.MaxValue || inventoryType is < 0 or > sbyte.MaxValue)
            {
                throw new ObjectException(errorPrefix + "TypeUnsupported");
            }
            return new SimInventoryItem(
                details.Item.Id,
                details.Item.ParentId,
                creator,
                RequireInventoryWireField(details.OwnerId, errorPrefix, "Owner"),
                RequireInventoryWireField(details.GroupId, errorPrefix, "Group"),
                details.LastOwnerId ?? Guid.Empty,
                details.AssetId ?? Guid.Empty,
                details.ThumbnailId ?? Guid.Empty,
                RequireInventoryWireField(details.BaseMask, errorPrefix, "BaseMask"),
                RequireInventoryWireField(details.OwnerMask, errorPrefix, "OwnerMask"),
                RequireInventoryWireField(details.GroupMask, errorPrefix, "GroupMask"),
                RequireInventoryWireField(details.EveryoneMask, errorPrefix, "EveryoneMask"),
                RequireInventoryWireField(details.NextOwnerMask, errorPrefix, "NextOwnerMask"),
                unchecked((uint)RequireInventoryWireField(details.Item.Flags, errorPrefix, "Flags")),
                saleType,
                RequireInventoryWireField(details.SalePrice, errorPrefix, "SalePrice"),
                (int)created,
                details.Item.Name,
                details.Item.Description,
                (sbyte)assetType,
                (sbyte)inventoryType);
        }

        private static T RequireInventoryWireField<T>(T? value, string errorPrefix, string field) where T : struct
        {
            return value ?? throw new ObjectException(errorPrefix + "Missing" + field);
        }

        private static bool TaskInventoryCopyMetadataMatches(SimInventoryItem expected, SimInventoryItem actual)
        {
            // New task copies can reset their creation time and record the personal owner as last owner.
            var normalized = actual with { ItemId = expected.ItemId, AssetId = expected.AssetId, LastOwnerId = expected.LastOwnerId, CreationDate = expected.CreationDate };
            return (actual.AssetId == Guid.Empty || actual.AssetId == expected.AssetId)
                && (actual.LastOwnerId == expected.LastOwnerId || actual.LastOwnerId == expected.OwnerId)
                && normalized == expected;
        }
    }
}
