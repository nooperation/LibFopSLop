using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const string AgentInventoryCapability = "InventoryAPIv3";

        /// <summary>So that a move fits in one packet.</summary>
        private const int LostItemsPerMessage = 20;

        public InventorySkeleton? GetInventorySkeleton(InventorySource source)
        {
            return LiveFolders(source)?.Snapshot();
        }

        private LiveInventoryFolders? LiveFolders(InventorySource source) => source switch
        {
            InventorySource.Personal => _personalFolders,
            InventorySource.Library => _libraryFolders,
            _ => throw new ArgumentOutOfRangeException(nameof(source)),
        };

        /// <summary>The viewer caps recursive AIS folder requests at depth 50 (llaisapi.cpp:58,447-498).</summary>
        public const int MaximumInventoryDepth = 50;

        public Task<InventoryContents> FetchInventoryFolderAsync(Guid folderId, InventorySource source, CancellationToken token)
        {
            return FetchInventoryFolderAsync(folderId, source, 0, token);
        }

        public Task<InventoryContents> FetchInventoryFolderAsync(Guid folderId, InventorySource source, int depth, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(depth);
            depth = Math.Min(depth, MaximumInventoryDepth);
            if (GetRegionContext().Grants.Contains(InventoryCapability(source)) == false)
            {
                return FetchLegacyInventoryFolderAsync(folderId, source, depth, token);
            }

            return FetchInventoryContentsAsync(InventoryCapability(source), $"category/{folderId:D}/children?depth={depth}", folderId, false, token);
        }

        /// <summary>Fetches named children only, using the viewer's depth and children query.</summary>
        public Task<InventoryContents> FetchInventorySubsetAsync(Guid folderId, IReadOnlyList<Guid> children, InventorySource source, int depth, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(children);
            if (children.Count == 0 || children.Contains(Guid.Empty))
            {
                throw new ArgumentException("At least one non-empty child id is required.", nameof(children));
            }

            ArgumentOutOfRangeException.ThrowIfNegative(depth);
            depth = Math.Min(depth, MaximumInventoryDepth);
            var query = string.Join(",", children.Select(id => id.ToString("D")));
            return FetchInventoryContentsAsync(InventoryCapability(source), $"category/{folderId:D}/children?depth={depth}&children={query}", folderId, false, token);
        }

        /// <summary>
        /// Reads the items that are in no folder (the viewer's /orphans fetch). They name the null id as their folder, or none.
        /// One that cannot be read is left out rather than hiding the others.
        /// </summary>
        public async Task<IReadOnlyList<InventoryItem>> FetchInventoryOrphansAsync(CancellationToken token)
        {
            var reply = await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Get, token, null, null, "orphans").ConfigureAwait(false);
            var map = InventoryAis.Map(reply.ReadLlsdXml());
            if (InventoryAis.Field(map, "_embedded") is not LlsdXml.Map embedded
                || InventoryAis.Field(embedded, "items") is not LlsdXml.Map items)
            {
                return Array.Empty<InventoryItem>();
            }

            var rows = new List<InventoryItem>(items.Entries.Count);
            foreach (var entry in items.Entries)
            {
                if (entry.Value is LlsdXml.Map item && InventoryAis.TryId(InventoryAis.Field(item, "item_id"), out _))
                {
                    rows.Add(InventoryAis.ReadItem(item, isLost: true));
                }
            }

            return rows.AsReadOnly();
        }

        /// <summary>
        /// Puts the items that are in no folder into Lost And Found, as the official viewer does at every sign-in
        /// (LLInventoryModelBackgroundFetch::findLostItems, llstartup.cpp:2474; AISUpdate::doUpdate, llaisapi.cpp:1710-1726).
        /// No folder view can show them before. Returns them with their new folder.
        /// </summary>
        public async Task<IReadOnlyList<InventoryItem>> RecoverLostInventoryItemsAsync(CancellationToken token)
        {
            if (GetRegionContext().Grants.Contains(AgentInventoryCapability) == false)
            {
                return [];
            }

            var lost = await FetchInventoryOrphansAsync(token).ConfigureAwait(false);
            if (lost.Count == 0)
            {
                return [];
            }

            var folder = GetSystemFolderId(LostAndFoundFolder);
            foreach (var part in lost.Chunk(LostItemsPerMessage))
            {
                await MoveInventoryItemsAsync([.. part.Select(item => new InventoryMovedItem(item.Id, folder, string.Empty))], stamp: false, token).ConfigureAwait(false);
            }

            return [.. lost.Select(item => item with { ParentId = folder })];
        }

        /// <summary>Reads a folder's links without its ordinary children.</summary>
        public Task<InventoryContents> FetchInventoryLinksAsync(Guid folderId, InventorySource source, CancellationToken token)
        {
            if (GetRegionContext().Grants.Contains(InventoryCapability(source)) == false)
            {
                // The v1 folder reply carries categories/items/links together; there is no links-only request.
                return FetchLegacyInventoryFolderAsync(folderId, source, 0, token);
            }

            return FetchInventoryContentsAsync(InventoryCapability(source), $"category/{folderId:D}/links", folderId, false, token);
        }

        /// <summary>
        /// Copies a Library folder into personal inventory through LibraryAPIv3 AIS COPY, which the viewer's appearance
        /// code uses instead of an item-by-item UDP copy (llaisapi.cpp:255-299; llappearancemgr.cpp:2826-2837).
        /// </summary>
        public async Task<Guid> CopyLibraryFolderAsync(Guid sourceId, Guid destinationId, bool copySubfolders, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var categoryId = await _services.CapabilitiesHttp!.CopyLibraryCategoryAsync(context.Grants, sourceId, destinationId, copySubfolders, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return categoryId;
        }

        private static string InventoryCapability(InventorySource source) => source switch
        {
            InventorySource.Personal => AgentInventoryCapability,
            InventorySource.Library => "LibraryAPIv3",
            _ => throw new ArgumentOutOfRangeException(nameof(source)),
        };

        public Task<InventoryContents> FetchCurrentOutfitAsync(CancellationToken token)
        {
            var candidates = _login?.Inventory?.Folders.Where(folder => folder.PreferredType == InventoryAis.CurrentOutfit).Take(2).ToArray();
            var expectedId = candidates is { Length: 1 } ? candidates[0].Id : Guid.Empty;
            if (GetRegionContext().Grants.Contains(AgentInventoryCapability) == false && expectedId != Guid.Empty)
            {
                // Without AIS the COF is an ordinary folder id from the login skeleton; fetch its contents directly.
                return FetchLegacyInventoryFolderAsync(expectedId, InventorySource.Personal, 0, token);
            }

            return FetchInventoryContentsAsync(AgentInventoryCapability, "category/current/links", expectedId, true, token);
        }

        private async Task<InventoryContents> FetchInventoryContentsAsync(string capability, string resource, Guid expected, bool currentOutfit, CancellationToken token)
        {
            var reply = await SendCapabilityAsync(capability, HttpMethod.Get, token, null, null, resource).ConfigureAwait(false);
            var contents = InventoryAis.ReadContents(reply.ReadLlsdXml(), expected, currentOutfit);
            (capability == AgentInventoryCapability ? _personalFolders : _libraryFolders)?.Observe(contents);
            return contents;
        }

        public async Task<InventoryFolder> CreateInventoryFolderAsync(Guid parentId, string name, CancellationToken token)
        {
            if (_capabilities?.Contains(AgentInventoryCapability) == true)
            {
                var snapshot = await FetchInventoryFolderAsync(parentId, InventorySource.Personal, token).ConfigureAwait(false);
                if (snapshot.Folder.PreferredType is InventoryAis.CurrentOutfit or InventoryAis.SavedOutfit)
                {
                    throw new InvalidOperationException("Outfit folders are not ordinary inventory containers.");
                }

                return await CreateInventoryCategoryAsync(parentId, name, InventoryAis.OrdinaryFolder, token).ConfigureAwait(false);
            }

            if (_capabilities?.Contains("CreateInventoryCategory") == true)
            {
                return await CreateInventoryCategoryLegacyAsync(parentId, name, InventoryAis.OrdinaryFolder, token)
                    .ConfigureAwait(false);
            }

            // Neither path is granted: preserve the viewer's failure outcome through the AIS call's CapabilityNotGranted.
            return await CreateInventoryCategoryAsync(parentId, name, InventoryAis.OrdinaryFolder, token).ConfigureAwait(false);
        }

        /// <summary>
        /// The pre-AIS folder creation capability (llinventorymodel.cpp:1052-1168): posts
        /// {folder_id, parent_id, type, name} to CreateInventoryCategory and uses the returned folder record.
        /// </summary>
        private async Task<InventoryFolder> CreateInventoryCategoryLegacyAsync(Guid parentId, string name, int type, CancellationToken token)
        {
            var body = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["folder_id"] = new LlsdXml.Scalar<Guid>(Guid.NewGuid()),
                ["parent_id"] = new LlsdXml.Scalar<Guid>(parentId),
                ["type"] = new LlsdXml.Scalar<int>(type),
                ["name"] = new LlsdXml.Scalar<string>(name),
            });
            var bytes = Encoding.UTF8.GetBytes(LlsdXml.Write(body));
            var reply = await SendCapabilityAsync("CreateInventoryCategory", HttpMethod.Post, token, bytes, LlsdXml.MediaType, null).ConfigureAwait(false);
            var response = InventoryAis.Map(reply.ReadLlsdXml());
            var folderName = InventoryAis.Field(response, "name") is LlsdXml.Scalar<string> text
                ? text.Data
                : throw InventoryAis.Invalid();
            var folder = new InventoryFolder(
                InventoryAis.Id(response, "folder_id"),
                InventoryAis.Id(response, "parent_id"),
                folderName,
                InventoryAis.Number(response, "type") ?? throw InventoryAis.Invalid(),
                null);
            _personalFolders?.Put(folder);
            _personalFolders?.ForgetVersion(folder.ParentId);
            return folder;
        }

        private async Task<InventoryFolder> CreateInventoryCategoryAsync(Guid parentId, string name, int type, CancellationToken token)
        {
            var folder = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["category_id"] = new LlsdXml.Scalar<Guid>(Guid.Empty),
                ["parent_id"] = new LlsdXml.Scalar<Guid>(parentId),
                ["type_default"] = new LlsdXml.Scalar<int>(type),
                ["name"] = new LlsdXml.Scalar<string>(name),
            });
            var body = InventoryBody("categories", new LlsdXml.Array([folder]));
            var resource = $"category/{parentId:D}?tid={Guid.NewGuid():D}";
            var reply = await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Post, token, body, LlsdXml.MediaType, resource).ConfigureAwait(false);
            var response = InventoryAis.Map(reply.ReadLlsdXml());
            if (InventoryAis.Field(response, "_created_categories") is not LlsdXml.Array { Items.Count: 1 } created)
            {
                throw InventoryAis.Invalid();
            }

            var id = created.Items[0] switch
            {
                LlsdXml.Scalar<Guid> uuid => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var parsed) => parsed,
                _ => throw InventoryAis.Invalid(),
            };
            var refreshed = await FetchInventoryFolderAsync(parentId, InventorySource.Personal, token).ConfigureAwait(false);
            return refreshed.Folders.SingleOrDefault(child => child.Id == id && child.PreferredType == type) ?? throw InventoryAis.Invalid();
        }

        /// <summary>
        /// copy_inventory_from_notecard (llviewerinventory.cpp:1716-1765): POSTs {notecard-id, object-id, item-id,
        /// folder-id, callback-id} to CopyInventoryFromNotecard. A null object id falls back to the agent region and a
        /// null folder id lets the simulator choose the destination. The new item arrives through the normal
        /// inventory notification path carrying the callback id.
        /// </summary>
        internal async Task CopyInventoryFromNotecardAsync(Guid notecardItemId, Guid embeddedItemId, Guid objectId, Guid destinationFolderId, int callbackId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(notecardItemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(embeddedItemId, Guid.Empty);
            var body = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["notecard-id"] = new LlsdXml.Scalar<Guid>(notecardItemId),
                ["object-id"] = new LlsdXml.Scalar<Guid>(objectId),
                ["item-id"] = new LlsdXml.Scalar<Guid>(embeddedItemId),
                ["folder-id"] = new LlsdXml.Scalar<Guid>(destinationFolderId),
                ["callback-id"] = new LlsdXml.Scalar<int>(callbackId),
            });
            var reply = await SendCapabilityAsync("CopyInventoryFromNotecard", HttpMethod.Post, token, Encoding.UTF8.GetBytes(LlsdXml.Write(body)), LlsdXml.MediaType, null).ConfigureAwait(false);
            if (reply.Status is < 200 or >= 300)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, reply.Status);
            }
        }

        private static byte[] InventoryBody(string key, LlsdXml.Value value)
        {
            return Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value> { [key] = value })));
        }

        public async Task<InventoryFolder> RenameInventoryFolderAsync(Guid folderId, string name, CancellationToken token)
        {
            var snapshot = await FetchInventoryFolderAsync(folderId, InventorySource.Personal, token).ConfigureAwait(false);
            if (snapshot.Folder.PreferredType is not (InventoryAis.OrdinaryFolder or InventoryAis.SavedOutfit) || snapshot.Folder.ParentId == Guid.Empty || folderId == _login?.Inventory?.RootId)
            {
                throw new InvalidOperationException("Only ordinary personal folders and saved outfits can be renamed.");
            }
            if (snapshot.Folder.Name == name)
            {
                return snapshot.Folder;
            }

            var body = InventoryBody("name", new LlsdXml.Scalar<string>(name));
            await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Patch, token, body, LlsdXml.MediaType, $"category/{folderId:D}").ConfigureAwait(false);
            var refreshed = await FetchInventoryFolderAsync(folderId, InventorySource.Personal, token).ConfigureAwait(false);
            return refreshed.Folder.Name == name ? refreshed.Folder : throw InventoryAis.Invalid();
        }

        /// <summary>
        /// Sets or clears a personal folder thumbnail with the viewer's partial PATCH body
        /// (llfloaterchangeitemthumbnail.cpp:1088-1106). Protected folders accept thumbnail/favorite edits only,
        /// and these two routes send nothing else.
        /// </summary>
        public Task<InventoryFolder> UpdateInventoryFolderThumbnailAsync(Guid folderId, Guid? thumbnailAssetId, CancellationToken token)
        {
            // Clearing sends undef, as the viewer does (llfloaterchangeitemthumbnail.cpp:1082-1092); an empty map is refused.
            LlsdXml.Value value = thumbnailAssetId is { } id
                ? new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
                {
                    ["asset_id"] = new LlsdXml.Scalar<string>(id.ToString("D")),
                })
                : new LlsdXml.Undefined();
            return UpdateInventoryFolderMetadataAsync(folderId, "thumbnail", value, folder => folder.ThumbnailId == thumbnailAssetId, token);
        }

        /// <summary>Sets or clears a personal folder favorite; clearing sends undef (favorite_send, llinventoryfunctions.cpp:2506-2516).</summary>
        public Task<InventoryFolder> UpdateInventoryFolderFavoriteAsync(Guid folderId, bool favorite, CancellationToken token)
        {
            LlsdXml.Value value = favorite
                ? new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
                {
                    ["toggled"] = new LlsdXml.Scalar<bool>(true),
                })
                : new LlsdXml.Undefined();
            return UpdateInventoryFolderMetadataAsync(folderId, "favorite", value, folder => folder.Favorite == favorite, token);
        }

        private async Task<InventoryFolder> UpdateInventoryFolderMetadataAsync(Guid folderId, string key, LlsdXml.Value value, Func<InventoryFolder, bool> matches, CancellationToken token)
        {
            var before = (await FetchInventoryFolderAsync(folderId, InventorySource.Personal, token).ConfigureAwait(false)).Folder;
            if (matches(before))
            {
                return before;
            }

            var body = InventoryBody(key, value);
            await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Patch, token, body, LlsdXml.MediaType, $"category/{folderId:D}").ConfigureAwait(false);
            var after = (await FetchInventoryFolderAsync(folderId, InventorySource.Personal, token).ConfigureAwait(false)).Folder;
            if (after.Id != before.Id || after.ParentId != before.ParentId || after.PreferredType != before.PreferredType
                || matches(after) == false)
            {
                throw InventoryAis.Invalid();
            }

            return after;
        }
    }
}
