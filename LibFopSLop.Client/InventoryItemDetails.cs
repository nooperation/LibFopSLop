using System.Buffers.Binary;
using LibFopSLop.Protocol;

namespace LibFopSLop.Client
{
    public sealed record InventoryItemDetails(
        InventoryItem Item,
        Guid? AssetId,
        Guid? CreatorId,
        Guid? OwnerId,
        Guid? LastOwnerId,
        Guid? GroupId,
        uint? BaseMask,
        uint? OwnerMask,
        uint? GroupMask,
        uint? EveryoneMask,
        uint? NextOwnerMask,
        bool? IsGroupOwned,
        string? SaleType,
        int? SalePrice,
        DateTimeOffset? CreatedAt,
        Guid? ThumbnailId,
        string? AssetTypeName,
        string? InventoryTypeName);

    internal static partial class InventoryAis
    {
        internal static InventoryItemDetails ReadDetails(InventoryItem item, LlsdXml.Map map)
        {
            var permissions = Field(map, "permissions") as LlsdXml.Map;
            var sale = Field(map, "sale_info") as LlsdXml.Map;
            var thumbnail = Field(map, "thumbnail") as LlsdXml.Map;
            var creation = Field(map, "created_at") ?? Field(map, "creation_date");
            var createdAt = creation switch
            {
                LlsdXml.Scalar<int> seconds => DateTimeOffset.FromUnixTimeSeconds(seconds.Data),
                LlsdXml.Scalar<uint> seconds => DateTimeOffset.FromUnixTimeSeconds(seconds.Data),
                LlsdXml.Scalar<DateTimeOffset> date => date.Data,
                _ => (DateTimeOffset?)null,
            };
            var saleType = Field(sale, "sale_type") switch
            {
                LlsdXml.Scalar<string> name => name.Data,
                LlsdXml.Scalar<int> { Data: 0 } => "not",
                LlsdXml.Scalar<int> { Data: 1 } => "orig",
                LlsdXml.Scalar<int> { Data: 2 } => "copy",
                LlsdXml.Scalar<int> { Data: 3 } => "cntn",
                _ => null,
            };

            return new InventoryItemDetails(
                item,
                ReadAssetId(map),
                OptionalId(permissions, "creator_id"),
                OptionalId(permissions, "owner_id"),
                OptionalId(permissions, "last_owner_id"),
                OptionalId(permissions, "group_id"),
                Bits(permissions, "base_mask"),
                Bits(permissions, "owner_mask"),
                Bits(permissions, "group_mask"),
                Bits(permissions, "everyone_mask"),
                Bits(permissions, "next_owner_mask"),
                (Field(permissions, "is_owner_group") as LlsdXml.Scalar<bool>)?.Data,
                saleType,
                sale is null ? null : Number(sale, "sale_price"),
                createdAt,
                OptionalId(thumbnail, "asset_id") ?? OptionalId(map, "thumbnail_id"),
                (Field(map, "type") as LlsdXml.Scalar<string>)?.Data,
                (Field(map, "inv_type") as LlsdXml.Scalar<string>)?.Data);
        }

        internal static Guid? ReadAssetId(LlsdXml.Map map)
        {
            var asset = OptionalId(map, "asset_id");
            var shadow = OptionalId(map, "shadow_id");
            if ((Field(map, "asset_id") is not null && asset is null) || (Field(map, "shadow_id") is not null && shadow is null))
            {
                throw Invalid();
            }
            if (shadow is not { } encoded)
            {
                return asset;
            }

            // LLInventoryItem's shadow_id is UUID-byte XOR obfuscation, not an authorization grant.
            const int UuidByteCount = 16;
            var shadowMask = new Guid("3c115e51-04f4-523c-9fa6-98aff1034730");
            Span<byte> bytes = stackalloc byte[UuidByteCount];
            Span<byte> mask = stackalloc byte[UuidByteCount];
            encoded.TryWriteBytes(bytes, bigEndian: true, out _);
            shadowMask.TryWriteBytes(mask, bigEndian: true, out _);
            for (var index = 0; index < bytes.Length; index++)
            {
                bytes[index] ^= mask[index];
            }
            var decoded = new Guid(bytes, bigEndian: true);
            if (asset is { } explicitAsset && explicitAsset != decoded)
            {
                throw Invalid();
            }
            return decoded;
        }

        private static Guid? OptionalId(LlsdXml.Map? map, string key) => Field(map, key) switch
        {
            LlsdXml.Scalar<Guid> uuid => uuid.Data,
            LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var id) => id,
            _ => null,
        };

        internal static uint? Bits(LlsdXml.Map? map, string key) => Field(map, key) switch
        {
            LlsdXml.Scalar<int> signed => unchecked((uint)signed.Data),
            LlsdXml.Scalar<uint> unsigned => unsigned.Data,
            LlsdXml.Scalar<ReadOnlyMemory<byte>> { Data.Length: 4 } binary => BinaryPrimitives.ReadUInt32BigEndian(binary.Data.Span),
            _ => null,
        };
    }
}
