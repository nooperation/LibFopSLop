using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int InventoryRootFolderType = 8;
        private const int InventoryItemLinkType = 24;
        private const int InventoryManagementMaxFolderDepth = 32;

        // LLAssetType::lookupCanLink and the matching LLInventoryType entries in the viewer.
        private static readonly (int AssetId, string AssetName, int InventoryId, string InventoryName)[] s_linkableInventoryTypes =
        [
            (0, "texture", 0, "texture"),
            (0, "texture", 15, "snapshot"),
            (1, "sound", 1, "sound"),
            (2, "callcard", 2, "callcard"),
            (3, "landmark", 3, "landmark"),
            (5, "clothing", 18, "wearable"),
            (6, "object", 6, "object"),
            (6, "object", 17, "attach"),
            (7, "notecard", 7, "notecard"),
            (10, "lsltext", 10, "script"),
            (11, "lslbyte", 10, "script"),
            (13, "bodypart", 18, "wearable"),
            (20, "animatn", 19, "animation"),
            (21, "gesture", 20, "gesture"),
            (56, "settings", 25, "settings"),
            (57, "material", 26, "material"),
            (58, "gltf", 27, "gltf"),
            (59, "glbin", 28, "glbin"),
        ];

        public async Task<InventoryItem> UpdateInventoryItemMetadataAsync(Guid itemId, string? name, string? description, CancellationToken token)
        {
            var (item, _) = await ReadInventoryManagementItemAsync(itemId, token).ConfigureAwait(false);
            await ReadInventoryManagementFolderAsync(item.ParentId, token).ConfigureAwait(false);

            var updates = new Dictionary<string, LlsdXml.Value>();
            if (name is not null && item.Name != name)
            {
                updates.Add("name", new LlsdXml.Scalar<string>(name));
            }

            if (description is not null && item.Description != description)
            {
                updates.Add("desc", new LlsdXml.Scalar<string>(description));
            }

            if (updates.Count == 0)
            {
                return item;
            }

            // AISAPI::UpdateItem accepts a partial item map; do not send assets, permissions or a parent change.
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(updates)));
            await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Patch, token, body, LlsdXml.MediaType, $"item/{itemId:D}").ConfigureAwait(false);

            var (refreshed, _) = await ReadInventoryManagementItemAsync(itemId, token).ConfigureAwait(false);
            if (refreshed.ParentId != item.ParentId || (name is not null && refreshed.Name != name) || (description is not null && refreshed.Description != description))
            {
                throw InventoryAis.Invalid();
            }

            return refreshed;
        }

        public async Task<InventoryLink> CreateInventoryItemLinkAsync(Guid destinationFolderId, Guid targetItemId, CancellationToken token)
        {
            var (item, map) = await ReadInventoryManagementItemAsync(targetItemId, token).ConfigureAwait(false);
            var inventoryType = GetLinkInventoryType(map);
            await ReadInventoryManagementFolderAsync(item.ParentId, token).ConfigureAwait(false);
            if (destinationFolderId != item.ParentId)
            {
                await ReadInventoryManagementFolderAsync(destinationFolderId, token).ConfigureAwait(false);
            }

            // The viewer's link_inventory_array uses CreateInventory, not the outfit links replacement route.
            var link = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["linked_id"] = new LlsdXml.Scalar<Guid>(item.Id),
                ["type"] = new LlsdXml.Scalar<int>(InventoryItemLinkType),
                ["inv_type"] = new LlsdXml.Scalar<int>(inventoryType),
                ["name"] = new LlsdXml.Scalar<string>(item.Name),
                ["desc"] = new LlsdXml.Scalar<string>(item.Description),
            });
            var body = InventoryBody("links", new LlsdXml.Array([link]));
            var resource = $"category/{destinationFolderId:D}?tid={Guid.NewGuid():D}";
            var reply = await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Post, token, body, LlsdXml.MediaType, resource).ConfigureAwait(false);
            var id = ReadCreatedInventoryLinkId(InventoryAis.Map(reply.ReadLlsdXml()));
            if (id == item.Id)
            {
                throw InventoryAis.Invalid();
            }

            var refreshed = await FetchInventoryFolderAsync(destinationFolderId, InventorySource.Personal, token).ConfigureAwait(false);
            return refreshed.Links.SingleOrDefault(child => child.Id == id && child.TargetId == item.Id && child.IsFolderLink == false) ?? throw InventoryAis.Invalid();
        }

        public async Task RemoveInventoryItemLinkAsync(Guid folderId, Guid linkId, CancellationToken token)
        {
            var snapshot = await ReadInventoryManagementFolderAsync(folderId, token).ConfigureAwait(false);
            if (snapshot.Links.Any(link => link.Id == linkId && link.IsFolderLink == false && link.TargetId != linkId) == false)
            {
                throw new InvalidOperationException("The specified entry is not an item link in the personal folder.");
            }

            // AISAPI::RemoveItem addresses the link row, never linked_id.
            await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Delete, token, null, null, $"item/{linkId:D}").ConfigureAwait(false);

            var refreshed = await FetchInventoryFolderAsync(folderId, InventorySource.Personal, token).ConfigureAwait(false);
            if (refreshed.Links.Any(link => link.Id == linkId) || refreshed.Items.Any(item => item.Id == linkId))
            {
                throw InventoryAis.Invalid();
            }
        }

        private async Task<(InventoryItem Item, LlsdXml.Map Map)> ReadInventoryManagementItemAsync(Guid itemId, CancellationToken token, InventorySource source = InventorySource.Personal)
        {
            var reply = await SendCapabilityAsync(InventoryCapability(source), HttpMethod.Get, token, null, null, $"item/{itemId:D}").ConfigureAwait(false);
            var map = InventoryAis.Map(reply.ReadLlsdXml());
            if (InventoryAis.Id(map, "item_id") != itemId)
            {
                throw InventoryAis.Invalid();
            }

            var type = InventoryAis.Field(map, "type");
            if (InventoryAis.Field(map, "linked_id") is not null || type is LlsdXml.Scalar<int> { Data: InventoryItemLinkType or 25 } or LlsdXml.Scalar<string> { Data: "link" or "link_f" })
            {
                throw new InvalidOperationException("The specified entry is a link, not a base item.");
            }

            if (type is not (LlsdXml.Scalar<string> { Data.Length: > 0 } or LlsdXml.Scalar<int> { Data: >= 0 and < 255 })
                || InventoryAis.Field(map, "name") is not LlsdXml.Scalar<string>
                || InventoryAis.Field(map, "desc") is not LlsdXml.Scalar<string>)
            {
                throw InventoryAis.Invalid();
            }

            return (InventoryAis.ReadItem(map), map);
        }

        private async Task<InventoryContents> ReadInventoryManagementFolderAsync(Guid folderId, CancellationToken token, Guid? allowedTrash = null)
        {
            var snapshot = await FetchInventoryFolderAsync(folderId, InventorySource.Personal, token).ConfigureAwait(false);
            var folder = snapshot.Folder;
            var loginRoot = _login?.Inventory?.RootId;
            var visited = new HashSet<Guid>();

            // An ordinary folder can be nested inside Trash or another special-purpose folder.
            while (visited.Count < InventoryManagementMaxFolderDepth && visited.Add(folder.Id) == true)
            {
                if (folder.ParentId == Guid.Empty && folder.PreferredType == InventoryRootFolderType && (loginRoot is null || loginRoot == folder.Id))
                {
                    return snapshot;
                }

                var isAllowedTrash = folder.Id == allowedTrash && folder.PreferredType == TrashFolder && folder.ParentId == loginRoot;
                if (folder.ParentId == Guid.Empty || (isAllowedTrash == false && IsInventoryManagementContainer(folder.PreferredType) == false))
                {
                    throw new InvalidOperationException("Inventory management requires a folder in ordinary personal inventory.");
                }

                folder = (await FetchInventoryFolderAsync(folder.ParentId, InventorySource.Personal, token).ConfigureAwait(false)).Folder;
            }

            throw InventoryAis.Invalid();
        }

        private static bool IsInventoryManagementContainer(int preferredType)
        {
            // Ordinary folders and the viewer's standard asset-type storage folders only.
            return preferredType is InventoryAis.OrdinaryFolder or 0 or 1 or 2 or 3 or 5 or 6 or 7 or 10 or 13 or 15 or 20 or 21 or 56 or 57;
        }

        private static int GetLinkInventoryType(LlsdXml.Map item)
        {
            var assetType = InventoryAis.Field(item, "type");
            var inventoryType = InventoryAis.Field(item, "inv_type");
            foreach (var (assetId, assetName, inventoryId, inventoryName) in s_linkableInventoryTypes)
            {
                if (MatchesInventoryType(assetType, assetId, assetName) == true && MatchesInventoryType(inventoryType, inventoryId, inventoryName) == true)
                {
                    return inventoryId;
                }
            }

            throw new InvalidOperationException("The specified item does not have a supported viewer-linkable asset and inventory type.");
        }

        private static bool MatchesInventoryType(LlsdXml.Value? value, int id, string name) => value switch
        {
            LlsdXml.Scalar<int> integer => integer.Data == id,
            LlsdXml.Scalar<string> text => text.Data == name,
            _ => false,
        };

        private static Guid ReadCreatedInventoryLinkId(LlsdXml.Map response)
        {
            if (InventoryAis.Field(response, "_created_items") is not LlsdXml.Array { Items.Count: 1 } created)
            {
                throw InventoryAis.Invalid();
            }

            return created.Items[0] switch
            {
                LlsdXml.Scalar<Guid> uuid when uuid.Data != Guid.Empty => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var id) && id != Guid.Empty => id,
                _ => throw InventoryAis.Invalid(),
            };
        }
    }
}
