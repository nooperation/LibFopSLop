using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>
        /// Fetches a folder through the pre-AIS FetchInventoryDescendents2/FetchLibDescendents2 capabilities when
        /// InventoryAPIv3/LibraryAPIv3 is unavailable. Each request follows the viewer's
        /// <c>{folders:[{folder_id, owner_id, sort_order, fetch_folders, fetch_items}]}</c> body; the reply's
        /// folder entry carries version/descendents plus flat categories/items arrays (llinventorymodelbackgroundfetch.cpp:1656-1700,1913-2035).
        /// Recursion is performed locally because the v1 request has no depth parameter; a flat descendant list is
        /// returned exactly as the viewer applies each page to its inventory model. The service also sends the items the
        /// folder's links point to, each with its own parent; the viewer files them there, and here they complete the link.
        /// </summary>
        private async Task<InventoryContents> FetchLegacyInventoryFolderAsync(Guid folderId, InventorySource source, int depth, CancellationToken token)
        {
            var login = _login ?? throw new GridException(GridErrorCode.InvalidCapabilityResponse);
            Guid ownerId;
            string capability;
            if (source == InventorySource.Personal)
            {
                ownerId = login.Agent;
                capability = "FetchInventoryDescendents2";
            }
            else
            {
                capability = "FetchLibDescendents2";
                ownerId = login.LibraryOwnerId;
                if (ownerId == Guid.Empty)
                {
                    throw new InvalidOperationException("LibraryOwnerUnavailable");
                }
            }

            var folderRecords = new Dictionary<Guid, InventoryFolder>();
            var folderOrder = new List<Guid>();
            var items = new List<InventoryItem>();
            var links = new List<InventoryLink>();
            var targets = new Dictionary<Guid, InventoryItem>();
            var seenIds = new HashSet<Guid>();
            var requested = new HashSet<Guid>();
            var pending = new Queue<(Guid Id, int Level, Guid ParentId, bool HasParent)>();
            pending.Enqueue((folderId, 0, Guid.Empty, false));
            InventoryFolder? requestedFolder = null;

            while (pending.Count > 0)
            {
                var (id, level, parentId, hasParent) = pending.Dequeue();
                if (requested.Add(id) == false)
                {
                    continue;
                }

                var entry = await FetchLegacyInventoryFolderEntryAsync(capability, id, ownerId, token).ConfigureAwait(false);
                var version = InventoryAis.Number(entry, "version") is { } pageVersion && pageVersion >= 0 ? pageVersion : (int?)null;
                var skeleton = FindLoginInventoryFolder(login, source, id);

                if (folderRecords.TryGetValue(id, out var known) == false)
                {
                    var isRoot = IsLoginInventoryRoot(login, source, id);
                    var record = new InventoryFolder(
                        id,
                        skeleton?.ParentId ?? (isRoot ? Guid.Empty : hasParent ? parentId : Guid.Empty),
                        skeleton?.Name ?? string.Empty,
                        skeleton?.PreferredType ?? (isRoot ? InventoryRootFolderType : InventoryAis.OrdinaryFolder),
                        version);
                    folderRecords.Add(id, record);
                    folderOrder.Add(id);
                }
                else if (version is not null)
                {
                    folderRecords[id] = known with { Version = version };
                }

                if (level == 0)
                {
                    requestedFolder = folderRecords[id];
                }

                foreach (var category in ReadLegacyCategories(entry, id))
                {
                    if (seenIds.Add(category.Id) == false)
                    {
                        throw InventoryAis.Invalid();
                    }

                    if (folderRecords.TryAdd(category.Id, category))
                    {
                        folderOrder.Add(category.Id);
                    }

                    if (level < depth)
                    {
                        pending.Enqueue((category.Id, level + 1, id, true));
                    }
                }

                foreach (var row in ReadLegacyItemRows(entry))
                {
                    var childId = InventoryAis.Id(row, "item_id");
                    if (InventoryAis.Id(row, "parent_id") != id)
                    {
                        if (IsLegacyLinkRow(row) == false)
                        {
                            targets[childId] = InventoryAis.ReadItem(row);
                        }

                        continue;
                    }

                    if (seenIds.Add(childId) == false)
                    {
                        throw InventoryAis.Invalid();
                    }

                    if (IsLegacyLinkRow(row))
                    {
                        links.Add(ReadLegacyLink(row));
                    }
                    else
                    {
                        items.Add(InventoryAis.ReadItem(row));
                    }
                }
            }

            if (requestedFolder is null)
            {
                throw InventoryAis.Invalid();
            }

            for (var index = 0; index < links.Count; index++)
            {
                if (links[index].IsFolderLink == false && targets.TryGetValue(links[index].TargetId, out var target))
                {
                    links[index] = links[index] with { Item = target };
                }
            }

            // The requested folder itself is reported separately, matching AIS v3 contents.
            folderOrder.Remove(folderId);
            var contents = new InventoryContents(requestedFolder, folderOrder.Select(child => folderRecords[child]).ToList().AsReadOnly(), items.AsReadOnly(), links.AsReadOnly());
            LiveFolders(source)?.Observe(contents);
            return contents;
        }

        private async Task<LlsdXml.Map> FetchLegacyInventoryFolderEntryAsync(string capability, Guid folderId, Guid ownerId, CancellationToken token)
        {
            var request = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["folders"] = new LlsdXml.Array([
                    new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
                    {
                        ["folder_id"] = new LlsdXml.Scalar<Guid>(folderId),
                        ["owner_id"] = new LlsdXml.Scalar<Guid>(ownerId),
                        // The viewer sends InventorySortOrder & 0x1; the shipped default (7) yields 1.
                        ["sort_order"] = new LlsdXml.Scalar<int>(1),
                        ["fetch_folders"] = new LlsdXml.Scalar<bool>(true),
                        ["fetch_items"] = new LlsdXml.Scalar<bool>(true),
                    }),
                ]),
            });
            var reply = await SendCapabilityAsync(capability, HttpMethod.Post, token, Encoding.UTF8.GetBytes(LlsdXml.Write(request)), LlsdXml.MediaType, null).ConfigureAwait(false);
            var response = InventoryAis.Map(reply.ReadLlsdXml());
            if (InventoryAis.Field(response, "error") is not null)
            {
                throw InventoryAis.Invalid();
            }

            if (InventoryAis.Field(response, "bad_folders") is LlsdXml.Array bad
                && bad.Items.Any(row => row is LlsdXml.Map map
                    && InventoryAis.TryId(InventoryAis.Field(map, "folder_id"), out var badId) && badId == folderId))
            {
                throw InventoryAis.Invalid();
            }

            if (InventoryAis.Field(response, "folders") is not LlsdXml.Array folders)
            {
                throw InventoryAis.Invalid();
            }

            foreach (var row in folders.Items)
            {
                if (row is LlsdXml.Map entry
                    && InventoryAis.TryId(InventoryAis.Field(entry, "folder_id"), out var id) && id == folderId)
                {
                    return entry;
                }
            }

            throw InventoryAis.Invalid();
        }

        private static IReadOnlyList<InventoryFolder> ReadLegacyCategories(LlsdXml.Map entry, Guid parentId)
        {
            if (InventoryAis.Field(entry, "categories") is not LlsdXml.Array rows)
            {
                return Array.Empty<InventoryFolder>();
            }

            var categories = new List<InventoryFolder>();
            foreach (var row in rows.Items)
            {
                var category = InventoryAis.ReadFolder(InventoryAis.Map(row));
                if (category.ParentId != parentId)
                {
                    throw InventoryAis.Invalid();
                }

                categories.Add(category);
            }

            return categories.AsReadOnly();
        }

        private static IEnumerable<LlsdXml.Map> ReadLegacyItemRows(LlsdXml.Map entry)
        {
            if (InventoryAis.Field(entry, "items") is not LlsdXml.Array rows)
            {
                yield break;
            }

            foreach (var row in rows.Items)
            {
                yield return InventoryAis.Map(row);
            }
        }

        private static bool IsLegacyLinkRow(LlsdXml.Map map)
        {
            return InventoryAis.Field(map, "linked_id") is not null
                || InventoryAis.Field(map, "type") is LlsdXml.Scalar<string> { Data: "link" or "link_f" }
                    or LlsdXml.Scalar<int> { Data: 24 or 25 };
        }

        /// <summary>
        /// Reads a v1 link row. The legacy item stream carries the linked target as the item's asset UUID rather
        /// than a linked_id key; LLInventoryItem::getLinkedUUID returns mAssetUUID for link types (llinventory.cpp:459-469).
        /// </summary>
        private static InventoryLink ReadLegacyLink(LlsdXml.Map map)
        {
            var isFolderLink = InventoryAis.Field(map, "type") switch
            {
                LlsdXml.Scalar<string> { Data: "link_f" } => true,
                LlsdXml.Scalar<int> { Data: 25 } => true,
                _ => false,
            };
            var target = InventoryAis.Field(map, "linked_id") is { } linked
                ? (InventoryAis.TryId(linked, out var linkedId) ? linkedId : throw InventoryAis.Invalid())
                : InventoryAis.ReadAssetId(map) ?? throw InventoryAis.Invalid();
            return new InventoryLink(InventoryAis.Id(map, "item_id"), InventoryAis.Id(map, "parent_id"), LegacyText(map, "name"), LegacyText(map, "desc"), target, isFolderLink, null, null);
        }

        private static string LegacyText(LlsdXml.Map map, string key)
        {
            return InventoryAis.Field(map, key) is LlsdXml.Scalar<string> text ? text.Data : string.Empty;
        }

        private static LoginInventoryFolder? FindLoginInventoryFolder(LoginData login, InventorySource source, Guid folderId)
        {
            var inventory = source == InventorySource.Personal ? login.Inventory : login.Library;
            return inventory?.Folders.FirstOrDefault(folder => folder.Id == folderId);
        }

        private static bool IsLoginInventoryRoot(LoginData login, InventorySource source, Guid folderId)
        {
            var inventory = source == InventorySource.Personal ? login.Inventory : login.Library;
            return inventory?.RootId == folderId;
        }
    }
}
