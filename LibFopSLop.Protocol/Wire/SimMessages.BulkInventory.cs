using LibFopSLop.Protocol;

namespace LibFopSLop.Protocol.Wire
{
    /// <summary>One inventory item row from the GenericMessage BulkUpdateInventory payload.</summary>
    internal readonly record struct SimBulkInventoryItem(
        Guid ItemId,
        Guid ParentId,
        Guid AssetId,
        uint Callback,
        int AssetType,
        int InventoryType,
        uint Flags,
        Guid CreatorId,
        Guid OwnerId,
        Guid GroupId,
        bool GroupOwned,
        uint BaseMask,
        uint OwnerMask,
        uint GroupMask,
        uint EveryoneMask,
        uint NextOwnerMask,
        int SaleType,
        int SalePrice,
        string Name,
        string Description,
        long CreatedAt,
        uint Crc);

    /// <summary>One inventory folder row from the GenericMessage BulkUpdateInventory payload.</summary>
    internal readonly record struct SimBulkInventoryFolder(Guid FolderId, Guid ParentId, int PreferredType, string Name);

    public static partial class SimMessages
    {
        private static readonly Guid s_inventoryShadowKey = new("3c115e51-04f4-523c-9fa6-98aff1034730");
        private static readonly LlsdXml.Map s_emptyLlsdMap = new(new Dictionary<string, LlsdXml.Value>());

        /// <summary>
        /// Reads the notation-serialized LLSD a simulator puts in the single GenericMessage parameter for
        /// LLDispatchBulkUpdateInventory (llinventorymodel.cpp:117-318). Any item whose agent_id is not this agent
        /// rejects the whole message, as the viewer returns false before applying rows.
        /// </summary>
        internal static bool TryReadBulkUpdateInventory(string notation, Guid agent, out IReadOnlyList<SimBulkInventoryItem> items,
            out IReadOnlyList<SimBulkInventoryFolder> folders)
        {
            items = Array.Empty<SimBulkInventoryItem>();
            folders = Array.Empty<SimBulkInventoryFolder>();
            if (LlsdNotation.TryRead(notation, out var value) == false || value is not LlsdXml.Map root)
            {
                return false;
            }

            var parsedItems = new List<SimBulkInventoryItem>();
            if (root.Entries.GetValueOrDefault("item_data") is LlsdXml.Array itemRows)
            {
                foreach (var row in itemRows.Items.OfType<LlsdXml.Map>())
                {
                    if (Uuid(row, "agent_id") != agent)
                    {
                        return false;
                    }

                    var itemId = Uuid(row, "item_id");
                    if (itemId == Guid.Empty)
                    {
                        // The viewer only fires the item callback for a null id; there is no item to publish.
                        continue;
                    }

                    var permissions = row.Entries.GetValueOrDefault("permissions") as LlsdXml.Map ?? s_emptyLlsdMap;
                    var saleInfo = row.Entries.GetValueOrDefault("sale_info") as LlsdXml.Map ?? s_emptyLlsdMap;
                    var ownerMask = Mask(permissions, "owner_mask");
                    var nextOwnerMask = Mask(permissions, "next_owner_mask");
                    if (saleInfo.Entries.ContainsKey("perm_mask") == true)
                    {
                        // Legacy next-owner permission fix from LLInventoryItem::fromLLSD: a zero mask means
                        // the owner's mask, and a no-copy sale always keeps transfer.
                        var permMask = Mask(saleInfo, "perm_mask");
                        if (permMask == 0)
                        {
                            permMask = ownerMask;
                        }

                        if ((permMask & 0x2000) == 0)
                        {
                            permMask |= 0x4000;
                        }

                        nextOwnerMask = permMask;
                    }

                    parsedItems.Add(new SimBulkInventoryItem(
                        itemId,
                        Uuid(row, "parent_id"),
                        AssetId(row),
                        IntegerOrBinary(row, "callback_id"),
                        AssetType(row),
                        InventoryType(row),
                        IntegerOrBinary(row, "flags"),
                        Uuid(permissions, "creator_id"),
                        Uuid(permissions, "owner_id"),
                        Uuid(permissions, "group_id"),
                        Bool(permissions, "is_owner_group"),
                        Mask(permissions, "base_mask"),
                        ownerMask,
                        Mask(permissions, "group_mask"),
                        Mask(permissions, "everyone_mask"),
                        nextOwnerMask,
                        SaleType(saleInfo),
                        Int(saleInfo, "sale_price"),
                        Text(row, "name"),
                        Text(row, "desc"),
                        Int(row, "created_at"),
                        IntegerOrBinary(row, "crc")));
                }
            }

            var parsedFolders = new List<SimBulkInventoryFolder>();
            if (root.Entries.GetValueOrDefault("folder_data") is LlsdXml.Array folderRows)
            {
                foreach (var row in folderRows.Items.OfType<LlsdXml.Map>())
                {
                    var folderId = Uuid(row, "category_id");
                    if (folderId == Guid.Empty)
                    {
                        continue;
                    }

                    var type = row.Entries.ContainsKey("type") == true ? Int(row, "type") : Int(row, "type_default");
                    parsedFolders.Add(new SimBulkInventoryFolder(folderId, Uuid(row, "parent_id"), type, Text(row, "name")));
                }
            }

            items = Array.AsReadOnly(parsedItems.ToArray());
            folders = Array.AsReadOnly(parsedFolders.ToArray());
            return true;
        }

        private static Guid AssetId(LlsdXml.Map item)
        {
            // LLInventoryItem::fromLLSD processes keys in sorted order, so shadow_id wins over linked_id, which
            // wins over asset_id, and a shadow id is XOR-encrypted with the fixed MAGIC_ID.
            if (item.Entries.GetValueOrDefault("shadow_id") is LlsdXml.Scalar<Guid> shadow)
            {
                var bytes = shadow.Data.ToByteArray(bigEndian: true);
                var key = s_inventoryShadowKey.ToByteArray(bigEndian: true);
                for (var index = 0; index < bytes.Length; index++)
                {
                    bytes[index] ^= key[index];
                }

                return new Guid(bytes, bigEndian: true);
            }

            if (item.Entries.GetValueOrDefault("linked_id") is LlsdXml.Scalar<Guid> linked)
            {
                return linked.Data;
            }

            return Uuid(item, "asset_id");
        }

        private static int AssetType(LlsdXml.Map item)
        {
            return item.Entries.GetValueOrDefault("type") switch
            {
                LlsdXml.Scalar<int> number => number.Data,
                LlsdXml.Scalar<string> { Data: var name } => name switch
                {
                    "texture" => 0,
                    "sound" => 1,
                    "callcard" => 2,
                    "landmark" => 3,
                    "clothing" => 5,
                    "object" => 6,
                    "notecard" => 7,
                    "lsltext" => 10,
                    "lslbyte" => 11,
                    "bodypart" => 13,
                    "snapshot" => 15,
                    "animatn" => 20,
                    "gesture" => 21,
                    "settings" => 56,
                    "material" => 57,
                    "gltf" => 58,
                    "glbin" => 59,
                    _ => 0,
                },
                _ => 0,
            };
        }

        private static int InventoryType(LlsdXml.Map item)
        {
            return item.Entries.GetValueOrDefault("inv_type") switch
            {
                LlsdXml.Scalar<int> number => number.Data,
                LlsdXml.Scalar<string> { Data: var name } => name switch
                {
                    "texture" => 0,
                    "sound" => 1,
                    "callcard" => 2,
                    "landmark" => 3,
                    "object" => 6,
                    "notecard" => 7,
                    "script" => 10,
                    "snapshot" => 15,
                    "attach" => 17,
                    "wearable" => 18,
                    "animation" => 19,
                    "gesture" => 20,
                    "settings" => 25,
                    "material" => 26,
                    "gltf" => 27,
                    "glbin" => 28,
                    _ => 0,
                },
                _ => 0,
            };
        }

        private static int SaleType(LlsdXml.Map saleInfo)
        {
            return saleInfo.Entries.GetValueOrDefault("sale_type") switch
            {
                LlsdXml.Scalar<int> number => number.Data,
                LlsdXml.Scalar<string> { Data: var name } => name switch
                {
                    "not" => 0,
                    "original" => 1,
                    "copy" => 2,
                    "contents" => 3,
                    _ => 0,
                },
                _ => 0,
            };
        }

        private static uint Mask(LlsdXml.Map map, string key)
        {
            return IntegerOrBinary(map, key);
        }

        /// <summary>Reads an integer field that LLSD may encode as an integer or as a big-endian binary word.</summary>
        private static uint IntegerOrBinary(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<int> number => unchecked((uint)number.Data),
                LlsdXml.Scalar<uint> number => number.Data,
                LlsdXml.Scalar<ReadOnlyMemory<byte>> { Data.Length: >= 4 } binary =>
                    System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(binary.Data.Span),
                _ => 0,
            };
        }
    }
}
