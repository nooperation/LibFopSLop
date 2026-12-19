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
            // New task copies can reset their creation time, record the personal owner as last owner, get a
            // uniquified name ("Object 1") and the simulator's "(No Description)" for an empty description, and
            // take the container's group instead of the item's: seen live both ways, an item taken under an active
            // group landing groupless, and a groupless item landing in a group-set prim with that prim's group.
            var normalized = actual with
            {
                GroupId = expected.GroupId,
                ItemId = expected.ItemId,
                AssetId = expected.AssetId,
                LastOwnerId = expected.LastOwnerId,
                CreationDate = expected.CreationDate,
                Name = TaskCopyNameMatches(expected.Name, actual.Name) ? expected.Name : actual.Name,
                Description = TaskCopyDescriptionMatches(expected.Description, actual.Description) ? expected.Description : actual.Description,
            };
            return (actual.AssetId == Guid.Empty || actual.AssetId == expected.AssetId)
                && (actual.LastOwnerId == expected.LastOwnerId || actual.LastOwnerId == expected.OwnerId)
                && normalized == expected;
        }

        /// <summary>
        /// A task copy keeps the item's name unless the contents already hold that name; then the simulator appends
        /// " N" (a space and a number) to make it unique.
        /// </summary>
        internal static bool TaskCopyNameMatches(string expected, string actual)
        {
            if (string.Equals(expected, actual, StringComparison.Ordinal))
            {
                return true;
            }

            return actual.Length > expected.Length + 1
                && actual.StartsWith(expected, StringComparison.Ordinal)
                && actual[expected.Length] == ' '
                && actual.AsSpan(expected.Length + 1).IndexOfAnyExceptInRange('0', '9') < 0;
        }

        /// <summary>Failure-path detail: the wire fields where a task copy differs from the item it was made from.</summary>
        internal static string DescribeInventoryDifferences(SimInventoryItem expected, SimInventoryItem actual)
        {
            var differing = typeof(SimInventoryItem).GetProperties()
                .Where(property => property.GetIndexParameters().Length == 0
                    && Equals(property.GetValue(expected), property.GetValue(actual)) == false)
                .Select(property => $"{property.Name}: {property.GetValue(expected)} -> {property.GetValue(actual)}");
            return string.Join("; ", differing);
        }

        /// <summary>The simulator stores an empty description as "(No Description)".</summary>
        internal static bool TaskCopyDescriptionMatches(string expected, string actual)
        {
            return string.Equals(expected, actual, StringComparison.Ordinal)
                || (expected.Length == 0 && actual == "(No Description)");
        }
    }
}
