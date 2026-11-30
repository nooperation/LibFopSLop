using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const string AgentInventoryCapability = "InventoryAPIv3";

        public InventorySkeleton? GetInventorySkeleton(InventorySource source)
        {
            var inventory = source switch
            {
                InventorySource.Personal => _login?.Inventory,
                InventorySource.Library => _login?.Library,
                _ => throw new ArgumentOutOfRangeException(nameof(source)),
            };

            if (inventory is null)
            {
                return null;
            }

            var folders = inventory.Folders.Select(folder => new InventoryFolder(folder.Id, folder.ParentId, folder.Name, folder.PreferredType,
                folder.Version >= 0 ? folder.Version : null)).ToArray();
            return new InventorySkeleton(inventory.RootId, Array.AsReadOnly(folders));
        }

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
            return FetchInventoryContentsAsync(InventoryCapability(source), $"category/{folderId:D}/children?depth={depth}", folderId, false, token);
        }

        /// <summary>Fetches named children only, using the viewer's depth and children query.</summary>
        public Task<InventoryContents> FetchInventorySubsetAsync(Guid folderId, IReadOnlyList<Guid> children, InventorySource source,
            int depth, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(children);
            if (children.Count == 0 || children.Contains(Guid.Empty))
            {
                throw new ArgumentException("At least one non-empty child id is required.", nameof(children));
            }

            ArgumentOutOfRangeException.ThrowIfNegative(depth);
            depth = Math.Min(depth, MaximumInventoryDepth);
            var query = string.Join(",", children.Select(id => id.ToString("D")));
            return FetchInventoryContentsAsync(InventoryCapability(source),
                $"category/{folderId:D}/children?depth={depth}&children={query}", folderId, false, token);
        }

        /// <summary>Reads items the AIS reports without a known local folder (the viewer's /orphans fetch).</summary>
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
                if (entry.Value is LlsdXml.Map item)
                {
                    rows.Add(InventoryAis.ReadItem(item));
                }
            }

            return rows.AsReadOnly();
        }

        /// <summary>Reads a folder's links without its ordinary children.</summary>
        public Task<InventoryContents> FetchInventoryLinksAsync(Guid folderId, InventorySource source, CancellationToken token)
        {
            return FetchInventoryContentsAsync(InventoryCapability(source), $"category/{folderId:D}/links", folderId, false, token);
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
            return FetchInventoryContentsAsync(AgentInventoryCapability, "category/current/links", expectedId, true, token);
        }

        private async Task<InventoryContents> FetchInventoryContentsAsync(string capability, string resource, Guid expected, bool currentOutfit, CancellationToken token)
        {
            var reply = await SendCapabilityAsync(capability, HttpMethod.Get, token, null, null, resource).ConfigureAwait(false);
            return InventoryAis.ReadContents(reply.ReadLlsdXml(), expected, currentOutfit);
        }

        public async Task<InventoryFolder> CreateInventoryFolderAsync(Guid parentId, string name, CancellationToken token)
        {
            var snapshot = await FetchInventoryFolderAsync(parentId, InventorySource.Personal, token).ConfigureAwait(false);
            if (snapshot.Folder.PreferredType is InventoryAis.CurrentOutfit or InventoryAis.SavedOutfit)
            {
                throw new InvalidOperationException("Outfit folders are not ordinary inventory containers.");
            }

            return await CreateInventoryCategoryAsync(parentId, name, InventoryAis.OrdinaryFolder, token).ConfigureAwait(false);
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

        private static byte[] InventoryBody(string key, LlsdXml.Value value)
        {
            return Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value> { [key] = value })));
        }

        public async Task<InventoryFolder> RenameInventoryFolderAsync(Guid folderId, string name, CancellationToken token)
        {
            var snapshot = await FetchInventoryFolderAsync(folderId, InventorySource.Personal, token).ConfigureAwait(false);
            if (snapshot.Folder.PreferredType != InventoryAis.OrdinaryFolder || snapshot.Folder.ParentId == Guid.Empty || folderId == _login?.Inventory?.RootId)
            {
                throw new InvalidOperationException("Only ordinary personal folders can be renamed.");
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
    }
}
