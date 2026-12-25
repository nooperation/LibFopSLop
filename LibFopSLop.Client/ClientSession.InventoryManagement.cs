using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int InventoryRootFolderType = 8;
        private const int InventoryItemLinkType = 24;
        private const int InventoryFolderLinkType = 25;
        private const int InventoryCategoryType = 8;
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

        private const int FavoritesFolder = 23;
        private const int MeshFolder = 49;
        private const int InboxFolder = 50;
        private const int LandmarkAssetType = 3;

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
            await PatchInventoryItemAsync(itemId, updates, token).ConfigureAwait(false);

            var (refreshed, _) = await ReadInventoryManagementItemAsync(itemId, token).ConfigureAwait(false);
            if (refreshed.ParentId != item.ParentId || (name is not null && refreshed.Name != name) || (description is not null && refreshed.Description != description))
            {
                throw InventoryAis.Invalid();
            }

            return refreshed;
        }

        /// <summary>
        /// Updates editable item properties in one partial AIS PATCH: name, description, and/or the
        /// owner and next-owner permission masks. Other permission fields are carried from the
        /// current AIS item so the server does not have to infer them.
        /// </summary>
        public async Task<InventoryItemDetails> UpdateInventoryItemPropertiesAsync(
            Guid itemId,
            string? name,
            string? description,
            uint? ownerMask,
            uint? nextOwnerMask,
            CancellationToken token,
            uint? groupMask = null,
            uint? everyoneMask = null)
        {
            var (item, map) = await ReadInventoryManagementItemAsync(itemId, token).ConfigureAwait(false);
            await ReadInventoryManagementFolderAsync(item.ParentId, token).ConfigureAwait(false);

            var nameChanged = name is not null && item.Name != name;
            var descriptionChanged = description is not null && item.Description != description;
            var permissionsChanged = ownerMask is not null || nextOwnerMask is not null || groupMask is not null || everyoneMask is not null;
            if (nameChanged == false && descriptionChanged == false && permissionsChanged == false)
            {
                return InventoryAis.ReadDetails(item, map);
            }

            // The viewer sends the whole item map from updateServer(), removing only the asset
            // fields and writing permission masks as signed LLSD integers. A partial permissions
            // map is not enough for the AIS item route.
            var updates = new Dictionary<string, LlsdXml.Value>(map.Entries, StringComparer.Ordinal);
            updates.Remove("asset_id");
            updates.Remove("shadow_id");
            if (nameChanged == true)
            {
                updates["name"] = new LlsdXml.Scalar<string>(name!);
            }

            if (descriptionChanged == true)
            {
                updates["desc"] = new LlsdXml.Scalar<string>(description!);
            }

            if (permissionsChanged == true)
            {
                var permissions = InventoryAis.Field(map, "permissions") as LlsdXml.Map;
                var values = permissions is null
                    ? new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
                    : new Dictionary<string, LlsdXml.Value>(permissions.Entries, StringComparer.Ordinal);
                values["owner_mask"] = new LlsdXml.Scalar<int>(
                    unchecked((int)(ownerMask ?? InventoryAis.Bits(permissions, "owner_mask") ?? 0)));
                values["next_owner_mask"] = new LlsdXml.Scalar<int>(
                    unchecked((int)(nextOwnerMask ?? InventoryAis.Bits(permissions, "next_owner_mask") ?? 0)));
                values["group_mask"] = new LlsdXml.Scalar<int>(
                    unchecked((int)(groupMask ?? InventoryAis.Bits(permissions, "group_mask") ?? 0)));
                values["everyone_mask"] = new LlsdXml.Scalar<int>(
                    unchecked((int)(everyoneMask ?? InventoryAis.Bits(permissions, "everyone_mask") ?? 0)));
                updates["permissions"] = new LlsdXml.Map(values);
            }

            await PatchInventoryItemAsync(itemId, updates, token).ConfigureAwait(false);

            // Permission and metadata updates can become visible a moment after the PATCH returns.
            // Poll the AIS item instead of rejecting a save that the grid has already accepted.
            for (var attempt = 0; ; attempt++)
            {
                var (refreshed, refreshedMap) = await ReadInventoryManagementItemAsync(itemId, token).ConfigureAwait(false);
                var identityMatches = refreshed.ParentId == item.ParentId
                    && (name is null || refreshed.Name == name)
                    && (description is null || refreshed.Description == description);
                if (identityMatches == true)
                {
                    var result = InventoryAis.ReadDetails(refreshed, refreshedMap);
                    if (IsMaskTaken(ownerMask, result.OwnerMask)
                        && IsMaskTaken(nextOwnerMask, result.NextOwnerMask)
                        && IsMaskTaken(groupMask, result.GroupMask)
                        && IsMaskTaken(everyoneMask, result.EveryoneMask))
                    {
                        return result;
                    }
                }

                if (attempt >= 11)
                {
                    throw InventoryAis.Invalid();
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250), token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Whether the grid took a mask. It sets the bits outside the ones a person can choose as it likes, so a mask that comes
        /// back different there was still saved.
        /// </summary>
        private static bool IsMaskTaken(uint? sent, uint? read)
        {
            const uint chosen = (uint)(ObjectPermissionBits.Transfer | ObjectPermissionBits.Modify | ObjectPermissionBits.Copy | ObjectPermissionBits.Move);
            return sent is not { } wanted || (read is { } mask && ((mask ^ wanted) & chosen) == 0);
        }

        /// <summary>
        /// Sets or clears an item or link thumbnail with the viewer's partial PATCH body:
        /// <c>{"thumbnail":{"asset_id":"&lt;uuid&gt;"}}</c>, or <c>{"thumbnail":undef}</c> to clear
        /// (llfloaterchangeitemthumbnail.cpp:1082-1092, "No thumbnail instead of 'null id thumbnail'"). The grid rejects an
        /// empty map (live 2026-12-18).
        /// The AIS item route serves link rows too, and the viewer applies the same update to both object kinds.
        /// </summary>
        public async Task<InventoryObjectMetadata> UpdateInventoryObjectThumbnailAsync(Guid objectId, Guid? thumbnailAssetId, CancellationToken token)
        {
            LlsdXml.Value value = thumbnailAssetId is { } id
                ? new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
                {
                    ["asset_id"] = new LlsdXml.Scalar<string>(id.ToString("D")),
                })
                : new LlsdXml.Undefined();
            return await UpdateInventoryObjectMetadataAsync(objectId, "thumbnail", value, metadata => metadata.ThumbnailId == thumbnailAssetId, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Toggles an item or link favorite with the viewer's partial PATCH body: <c>{"favorite":{"toggled":true}}</c>
        /// or <c>{"favorite":undef}</c> to clear it (favorite_send, llinventoryfunctions.cpp:2506-2516). The grid
        /// refuses an empty map (live 2026-12-18).
        /// </summary>
        public async Task<InventoryObjectMetadata> UpdateInventoryObjectFavoriteAsync(Guid objectId, bool favorite, CancellationToken token)
        {
            LlsdXml.Value value = favorite
                ? new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
                {
                    ["toggled"] = new LlsdXml.Scalar<bool>(true),
                })
                : new LlsdXml.Undefined();
            return await UpdateInventoryObjectMetadataAsync(objectId, "favorite", value, metadata => metadata.Favorite == favorite, token).ConfigureAwait(false);
        }

        private async Task<InventoryObjectMetadata> UpdateInventoryObjectMetadataAsync(Guid objectId, string key,
            LlsdXml.Value value, Func<InventoryObjectMetadata, bool> matches, CancellationToken token)
        {
            var before = await ReadInventoryObjectMetadataAsync(objectId, token).ConfigureAwait(false);
            if (matches(before))
            {
                return before;
            }

            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                [key] = value,
            })));
            await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Patch, token, body, LlsdXml.MediaType, $"item/{objectId:D}").ConfigureAwait(false);

            var after = await ReadInventoryObjectMetadataAsync(objectId, token).ConfigureAwait(false);
            if (after.Id != before.Id || after.ParentId != before.ParentId || after.IsLink != before.IsLink || matches(after) == false)
            {
                throw InventoryAis.Invalid();
            }

            return after;
        }

        /// <summary>Reads the metadata shared by base items and link rows without rejecting links.</summary>
        private async Task<InventoryObjectMetadata> ReadInventoryObjectMetadataAsync(Guid objectId, CancellationToken token)
        {
            var reply = await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Get, token, null, null, $"item/{objectId:D}").ConfigureAwait(false);
            var map = InventoryAis.Map(reply.ReadLlsdXml());
            if (InventoryAis.Id(map, "item_id") != objectId)
            {
                throw InventoryAis.Invalid();
            }

            var isLink = InventoryAis.Field(map, "linked_id") is not null
                || InventoryAis.Field(map, "type") is LlsdXml.Scalar<int> { Data: InventoryItemLinkType or 25 }
                    or LlsdXml.Scalar<string> { Data: "link" or "link_f" };
            return new InventoryObjectMetadata(objectId, InventoryAis.Id(map, "parent_id"), isLink, InventoryAis.ReadThumbnail(map), InventoryAis.ReadFavorite(map));
        }

        private Task PatchInventoryItemAsync(Guid itemId, IReadOnlyDictionary<string, LlsdXml.Value> updates, CancellationToken token)
        {
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(updates)));
            return SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Patch, token, body, LlsdXml.MediaType, $"item/{itemId:D}");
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
            var reply = await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Post, token, body, LlsdXml.MediaType, resource, throwOnHttpFailure: false).ConfigureAwait(false);
            if (reply.Status is < 200 or > 299)
            {
                throw new GridException(GridErrorCode.HttpFailure, reply.Status) { ServerMessage = reply.ReadText() };
            }

            var id = ReadCreatedInventoryLinkId(InventoryAis.Map(reply.ReadLlsdXml()));
            if (id == item.Id)
            {
                throw InventoryAis.Invalid();
            }

            var refreshed = await FetchInventoryFolderAsync(destinationFolderId, InventorySource.Personal, token).ConfigureAwait(false);
            return refreshed.Links.SingleOrDefault(child => child.Id == id && child.TargetId == item.Id && child.IsFolderLink == false) ?? throw InventoryAis.Invalid();
        }

        /// <summary>
        /// Creates a link row that points at an inventory folder. The viewer writes the row through
        /// CreateInventory with linked_id set to the category and the asset type AT_LINK_FOLDER
        /// (25) paired with inventory type IT_CATEGORY (8); the server derives the folder's name.
        /// </summary>
        public async Task<InventoryLink> CreateInventoryFolderLinkAsync(Guid destinationFolderId, Guid targetFolderId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(destinationFolderId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(targetFolderId, Guid.Empty);
            if (destinationFolderId == targetFolderId)
            {
                throw new InvalidOperationException("A folder cannot be linked inside itself.");
            }

            var target = await ReadInventoryManagementFolderAsync(targetFolderId, token).ConfigureAwait(false);
            if (destinationFolderId != target.Folder.ParentId)
            {
                await ReadInventoryManagementFolderAsync(destinationFolderId, token).ConfigureAwait(false);
            }

            var link = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["linked_id"] = new LlsdXml.Scalar<Guid>(target.Folder.Id),
                ["type"] = new LlsdXml.Scalar<int>(InventoryFolderLinkType),
                ["inv_type"] = new LlsdXml.Scalar<int>(InventoryCategoryType),
                ["name"] = new LlsdXml.Scalar<string>(target.Folder.Name),
                ["desc"] = new LlsdXml.Scalar<string>(string.Empty),
            });
            var body = InventoryBody("links", new LlsdXml.Array([link]));
            var resource = $"category/{destinationFolderId:D}?tid={Guid.NewGuid():D}";
            var reply = await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Post, token, body, LlsdXml.MediaType, resource, throwOnHttpFailure: false).ConfigureAwait(false);
            if (reply.Status is < 200 or > 299)
            {
                throw new GridException(GridErrorCode.HttpFailure, reply.Status) { ServerMessage = reply.ReadText() };
            }

            var id = ReadCreatedInventoryLinkId(InventoryAis.Map(reply.ReadLlsdXml()));
            if (id == target.Folder.Id)
            {
                throw InventoryAis.Invalid();
            }

            var refreshed = await FetchInventoryFolderAsync(destinationFolderId, InventorySource.Personal, token).ConfigureAwait(false);
            return refreshed.Links.SingleOrDefault(child => child.Id == id && child.TargetId == target.Folder.Id && child.IsFolderLink == true)
                ?? throw InventoryAis.Invalid();
        }

        public async Task RemoveInventoryItemLinkAsync(Guid folderId, Guid linkId, CancellationToken token)
        {
            await RemoveInventoryLinkAsync(folderId, linkId, isFolderLink: false, token).ConfigureAwait(false);
        }

        public async Task RemoveInventoryFolderLinkAsync(Guid folderId, Guid linkId, CancellationToken token)
        {
            await RemoveInventoryLinkAsync(folderId, linkId, isFolderLink: true, token).ConfigureAwait(false);
        }

        private async Task RemoveInventoryLinkAsync(Guid folderId, Guid linkId, bool isFolderLink, CancellationToken token)
        {
            var snapshot = await ReadInventoryManagementFolderAsync(folderId, token).ConfigureAwait(false);
            if (snapshot.Links.Any(link => link.Id == linkId
                && link.IsFolderLink == isFolderLink
                && link.TargetId != linkId) == false)
            {
                throw new InvalidOperationException(isFolderLink
                    ? "The specified entry is not a folder link in the personal folder."
                    : "The specified entry is not an item link in the personal folder.");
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
            if (GetRegionContext().Grants.Contains(InventoryCapability(source)) == false)
            {
                return await FetchLegacyInventoryItemAsync(itemId, source, token).ConfigureAwait(false);
            }

            var reply = await SendCapabilityAsync(InventoryCapability(source), HttpMethod.Get, token, null, null, $"item/{itemId:D}").ConfigureAwait(false);
            return ReadInventoryItemMap(itemId, InventoryAis.Map(reply.ReadLlsdXml()));
        }

        private static (InventoryItem Item, LlsdXml.Map Map) ReadInventoryItemMap(Guid itemId, LlsdXml.Map map)
        {
            if (InventoryAis.Id(map, "item_id") != itemId)
            {
                throw InventoryAis.Invalid();
            }

            var type = InventoryAis.Field(map, "type");
            if (InventoryAis.Field(map, "linked_id") is not null || type is LlsdXml.Scalar<int> { Data: InventoryItemLinkType or 25 } or LlsdXml.Scalar<string> { Data: "link" or "link_f" })
            {
                throw new InventoryLinkException(InventoryAis.Field(map, "linked_id") is null ? Guid.Empty : InventoryAis.Id(map, "linked_id"));
            }

            if (type is not (LlsdXml.Scalar<string> { Data.Length: > 0 } or LlsdXml.Scalar<int> { Data: >= 0 and < 255 })
                || InventoryAis.Field(map, "name") is not LlsdXml.Scalar<string>
                || InventoryAis.Field(map, "desc") is not LlsdXml.Scalar<string>)
            {
                throw InventoryAis.Invalid();
            }

            return (InventoryAis.ReadItem(map), map);
        }

        /// <summary>
        /// Reads one item through the pre-AIS FetchInventory2/FetchLib2 capabilities when InventoryAPIv3 or
        /// LibraryAPIv3 is unavailable. The viewer posts {agent_id, items:[{owner_id, item_id}]} and reads the
        /// matching row from the reply's items array (llviewerinventory.cpp:469-508; llinventorymodel.cpp:5565-5605).
        /// </summary>
        private async Task<(InventoryItem Item, LlsdXml.Map Map)> FetchLegacyInventoryItemAsync(Guid itemId, InventorySource source, CancellationToken token)
        {
            var login = _login ?? throw new GridException(GridErrorCode.InvalidCapabilityResponse);
            Guid ownerId;
            string capability;
            if (source == InventorySource.Personal)
            {
                ownerId = login.Agent;
                capability = "FetchInventory2";
            }
            else
            {
                capability = "FetchLib2";
                ownerId = login.LibraryOwnerId;
                if (ownerId == Guid.Empty)
                {
                    throw new InvalidOperationException("LibraryOwnerUnavailable");
                }
            }

            var request = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["agent_id"] = new LlsdXml.Scalar<Guid>(login.Agent),
                ["items"] = new LlsdXml.Array([
                    new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
                    {
                        ["owner_id"] = new LlsdXml.Scalar<Guid>(ownerId),
                        ["item_id"] = new LlsdXml.Scalar<Guid>(itemId),
                    }),
                ]),
            });
            var reply = await SendCapabilityAsync(capability, HttpMethod.Post, token, Encoding.UTF8.GetBytes(LlsdXml.Write(request)), LlsdXml.MediaType, null).ConfigureAwait(false);
            var response = InventoryAis.Map(reply.ReadLlsdXml());
            if (InventoryAis.Field(response, "error") is not null
                || InventoryAis.Field(response, "items") is not LlsdXml.Array rows)
            {
                throw InventoryAis.Invalid();
            }

            foreach (var row in rows.Items)
            {
                if (row is LlsdXml.Map item && InventoryAis.TryId(InventoryAis.Field(item, "item_id"), out var id)
                    && id == itemId)
                {
                    return ReadInventoryItemMap(itemId, item);
                }
            }

            throw InventoryAis.Invalid();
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

        /// <summary>
        /// Folders whose items can be managed: ordinary folders, the asset-type folders, and the places things arrive or are
        /// collected in. Not Trash, the current outfit and the marketplace folders, which have rules of their own.
        /// </summary>
        private static bool IsInventoryManagementContainer(int preferredType)
        {
            return preferredType is InventoryAis.OrdinaryFolder or 0 or 1 or 2 or 3 or 5 or 6 or 7 or 10 or 13 or 15 or LostAndFoundFolder or 20 or 21
                or FavoritesFolder or InventoryAis.SavedOutfit or MyOutfitsFolder or MeshFolder or InboxFolder or 56 or 57;
        }

        /// <summary>
        /// Reads a folder an item is about to be put into, with LLFolderBridge::dragItemIntoFolder's rules
        /// (llinventorybridge.cpp:5848-5857,5897-5912): Favorites holds landmarks only and outfits hold links. The grid alone
        /// fills Received Items and Lost And Found.
        /// </summary>
        private async Task<InventoryContents> ReadInventoryDestinationAsync(Guid folderId, int? assetType, CancellationToken token, Guid? allowedTrash = null)
        {
            var destination = await ReadInventoryManagementFolderAsync(folderId, token, allowedTrash).ConfigureAwait(false);
            var refusal = destination.Folder.PreferredType switch
            {
                FavoritesFolder when assetType != LandmarkAssetType => "The Favorites folder holds landmarks only.",
                InventoryAis.SavedOutfit or MyOutfitsFolder => "An outfit holds links to items, not the items themselves.",
                InboxFolder or LostAndFoundFolder => "Only the grid puts items into this folder.",
                _ => null,
            };
            return refusal is null ? destination : throw new InvalidOperationException(refusal);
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
