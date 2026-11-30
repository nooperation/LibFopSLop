using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int MaxOutfitFolders = 64;
        private const int MaxOutfitEntries = 256;
        private const int TrashFolder = 14;
        private readonly SemaphoreSlim _outfitEditGate = new(1);

        public async Task<InventoryItem> FetchInventoryItemAsync(Guid id, CancellationToken token)
        {
            var map = await FetchOutfitItemMapAsync(id, token).ConfigureAwait(false);
            if (InventoryAis.Field(map, "linked_id") is not null)
            {
                throw new InvalidOperationException("Use an inventory item's target ID, not its link ID.");
            }

            return InventoryAis.ReadItem(map);
        }

        private async Task<LlsdXml.Map> FetchOutfitItemMapAsync(Guid id, CancellationToken token)
        {
            var reply = await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Get, token, null, null, $"item/{id:D}").ConfigureAwait(false);
            var map = InventoryAis.Map(reply.ReadLlsdXml());
            return InventoryAis.Id(map, "item_id") == id ? map : throw InventoryAis.Invalid();
        }

        public Task<OutfitChangeResult> ApplyOutfitFolderAsync(Guid id, OutfitFolderMode mode, CancellationToken token)
        {
            return EditOutfitAsync(async (snapshot, current, ct) =>
            {
                var root = await FetchInventoryFolderAsync(id, InventorySource.Personal, ct).ConfigureAwait(false);
                var source = await ReadOutfitTreeAsync(root, snapshot.Folder.Id, ct).ConfigureAwait(false);
                return OutfitComposition.ApplyFolder(current, source, root.Folder, mode);
            }, token);
        }

        public Task<OutfitChangeResult> MoveOutfitClothingLayerAsync(Guid linkId, int index, CancellationToken token)
        {
            return EditOutfitAsync((snapshot, current, _) =>
            {
                var link = snapshot.Links.SingleOrDefault(entry => entry.Id == linkId && entry.IsFolderLink == false)
                    ?? throw new InvalidOperationException("The link is not an item in the Current Outfit Folder.");
                return Task.FromResult(OutfitComposition.MoveLayer(current, link.TargetId, index));
            }, token);
        }

        public Task<OutfitChangeResult> ReplaceOutfitItemAsync(Guid linkId, Guid itemId, CancellationToken token)
        {
            return EditOutfitAsync(async (snapshot, current, ct) =>
            {
                var link = snapshot.Links.SingleOrDefault(entry => entry.Id == linkId && entry.IsFolderLink == false)
                    ?? throw new InvalidOperationException("The link is not an item in the Current Outfit Folder.");
                var original = current.First(entry => entry.TargetId == link.TargetId && entry.IsFolder == false);
                var item = await FetchInventoryItemAsync(itemId, ct).ConfigureAwait(false);
                var replacement = OutfitEntry.FromItem(item, item.Name, item.Description);
                if (original.AssetType != replacement.AssetType || original.LayerType != replacement.LayerType)
                {
                    throw new InvalidOperationException("The replacement must be the same kind of outfit item.");
                }
                if (link.TargetId == itemId)
                {
                    return current;
                }

                if (original.AssetType == InventoryAis.Clothing)
                {
                    replacement = replacement with { Description = original.Description };
                }

                var retained = current.Where(entry => entry.IsFolder || (entry.TargetId != link.TargetId && entry.TargetId != itemId));
                return OutfitComposition.Normalize(retained.Append(replacement));
            }, token);
        }

        public Task<OutfitChangeResult> SetOutfitGestureActiveAsync(Guid itemId, bool active, CancellationToken token)
        {
            return EditOutfitAsync(async (_, current, ct) =>
            {
                var item = await FetchInventoryItemAsync(itemId, ct).ConfigureAwait(false);
                if (item.AssetType != InventoryAis.Gesture)
                {
                    throw new InvalidOperationException("The item is not a gesture.");
                }
                if (current.Any(entry => entry.TargetId == itemId && entry.IsFolder == false) == active)
                {
                    return current;
                }

                var next = active ? current.Append(OutfitEntry.FromItem(item, item.Name, item.Description)) : current.Where(entry => entry.TargetId != itemId || entry.IsFolder);
                return OutfitComposition.Normalize(next);
            }, token);
        }

        /// <summary>
        /// The active gestures the login response listed (llstartup.cpp:2360-2390). The list is a session-start
        /// snapshot; a gesture activated through the outfit API is instead visible as a gesture link in the COF.
        /// </summary>
        public IReadOnlyList<LoginGesture> GetLoginActiveGestures()
        {
            return _login?.Gestures ?? Array.Empty<LoginGesture>();
        }

        /// <summary>
        /// Saving an active gesture's asset makes the viewer reload it and inform the server with ActivateGestures
        /// carrying the new asset (llgesturemgr.cpp:497-513, llpreviewgesture.cpp:1028-1040). The library tracks
        /// active state through the login rows and the COF gesture links.
        /// </summary>
        private async Task ReactivateSavedGestureAsync(Guid itemId, Guid assetId, CancellationToken token)
        {
            if (assetId == Guid.Empty || _login is not { } login)
            {
                return;
            }

            var active = login.Gestures?.Any(gesture => gesture.ItemId == itemId) == true;
            if (active == false)
            {
                try
                {
                    var outfit = await FetchCurrentOutfitAsync(token).ConfigureAwait(false);
                    active = outfit.Links.Any(link => link.IsFolderLink == false && link.TargetId == itemId);
                }
                catch (Exception error) when (error is GridException or InvalidOperationException or ObjectException)
                {
                    return;
                }
            }

            if (active == false)
            {
                return;
            }

            foreach (var body in SimMessages.GestureStateBatches(login.Agent, login.Session, [(itemId, (Guid?)assetId)]))
            {
                await QueueOutfitPacketAsync(new OutfitPacket(MessageId.ActivateGestures, body), token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Attaches one inventory object at a chosen attachment point with RezMultipleAttachmentsFromInv. The viewer
        /// queues these through LLAttachmentsMgr and sets ATTACHMENT_ADD when the point already has an occupant
        /// (llinventorybridge.cpp:7340-7355; llattachmentsmgr.cpp:143-235). A link row wears its base object and an
        /// item already worn is ignored (llinventorybridge.cpp:7290-7298,7315).
        /// </summary>
        public async Task AttachInventoryObjectAsync(Guid itemId, byte attachmentPoint, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            var details = await FetchAttachmentDetailsAsync(itemId, token).ConfigureAwait(false);
            var targetId = details.Item.Id;
            if (FindAttachedLocalId(targetId) is not null)
            {
                return;
            }
            if (details.Item.AssetType != InventoryAis.Object || details.Item.InventoryType != InventoryAis.Object)
            {
                throw new ObjectException("AttachmentRequiresInventoryObject", itemId);
            }
            if (details.OwnerId is not { } owner || owner == Guid.Empty
                || details.GroupMask is null || details.EveryoneMask is null || details.NextOwnerMask is null)
            {
                throw new ObjectException("AttachmentPermissionsUnavailable", itemId);
            }

            var login = _login ?? throw new InvalidOperationException("Attaching requires a ready session.");
            var attachment = new InventoryAttachment(targetId, owner, details.Item.Flags ?? 0,
                unchecked((int)details.GroupMask.Value), unchecked((int)details.EveryoneMask.Value),
                unchecked((int)details.NextOwnerMask.Value), details.Item.Name, details.Item.Description)
            {
                AttachmentPoint = attachmentPoint,
            };
            await QueueObjectPacketAsync(MessageId.RezMultipleAttachmentsFromInv,
                SimMessages.AttachInventoryObject(login.Agent, login.Session, Guid.NewGuid(), attachment), token)
                .ConfigureAwait(false);
        }

        /// <summary>
        /// Reads the item an attach request names, following one inventory link to its base object. The packet uses
        /// the base item's id, permissions, name, and description because the viewer looks the linked UUID up in
        /// gInventory (llinventorybridge.cpp:7290,7315; llattachmentsmgr.cpp:199-215).
        /// </summary>
        private async Task<InventoryItemDetails> FetchAttachmentDetailsAsync(Guid itemId, CancellationToken token)
        {
            var map = await FetchOutfitItemMapAsync(itemId, token).ConfigureAwait(false);
            if (InventoryAis.Field(map, "linked_id") is not null)
            {
                map = await FetchOutfitItemMapAsync(InventoryAis.Id(map, "linked_id"), token).ConfigureAwait(false);
                if (InventoryAis.Field(map, "linked_id") is not null)
                {
                    throw InventoryAis.Invalid();
                }
            }

            return InventoryAis.ReadDetails(InventoryAis.ReadItem(map), map);
        }

        public Task<OutfitChangeResult> AddOutfitItemAsync(Guid id, bool replace, CancellationToken token)
        {
            return EditOutfitAsync(async (_, current, ct) =>
            {
                var item = await FetchInventoryItemAsync(id, ct).ConfigureAwait(false);
                var addition = OutfitEntry.FromItem(item, item.Name, item.Description);
                if (replace && addition.AssetType is InventoryAis.Object or InventoryAis.Gesture)
                {
                    throw new InvalidOperationException("Replace is only supported for clothing and body parts; remove an object or gesture link explicitly.");
                }
                if (replace == false && current.Any(entry => entry.TargetId == id && entry.IsFolder == false))
                {
                    return current;
                }

                var retained = current.Where(entry => entry.TargetId != id
                    && (replace == false || entry.AssetType != addition.AssetType || entry.LayerType != addition.LayerType));
                return OutfitComposition.Normalize(retained.Append(addition));
            }, token);
        }

        public Task<OutfitChangeResult> RemoveOutfitItemAsync(Guid linkId, CancellationToken token)
        {
            return EditOutfitAsync((snapshot, current, _) =>
            {
                var link = snapshot.Links.SingleOrDefault(entry => entry.Id == linkId && entry.IsFolderLink == false)
                    ?? throw new InvalidOperationException("The link is not an item in the Current Outfit Folder.");
                return Task.FromResult(OutfitComposition.Normalize(current.Where(entry => entry.IsFolder || entry.TargetId != link.TargetId)));
            }, token);
        }

        private async Task<OutfitChangeResult> EditOutfitAsync(
            Func<InventoryContents, IReadOnlyList<OutfitEntry>, CancellationToken, Task<IReadOnlyList<OutfitEntry>>> compose,
            CancellationToken token)
        {
            var context = GetRegionContext();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = cancel.Token;
            await _outfitEditGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var snapshot = await FetchCurrentOutfitAsync(ct).ConfigureAwait(false);
                if (snapshot.Items.Count != 0 || snapshot.Folders.Count != 0 || snapshot.Links.Count > MaxOutfitEntries)
                {
                    throw new InvalidOperationException("The Current Outfit Folder is not a supported link-only outfit.");
                }

                var current = new List<OutfitEntry>();
                foreach (var link in snapshot.Links)
                {
                    current.Add(await ResolveOutfitLinkAsync(link, ct).ConfigureAwait(false));
                }

                var desired = await compose(snapshot, current, ct).ConfigureAwait(false);
                if (desired.Count > MaxOutfitEntries)
                {
                    throw new InvalidOperationException("The proposed outfit has too many links.");
                }
                if (MatchesOutfit(snapshot, desired))
                {
                    return new OutfitChangeResult(snapshot, false, null);
                }

                var simulatorChanges = await PrepareOutfitRuntimeChangesAsync(current, desired, ct).ConfigureAwait(false);
                var latest = await FetchCurrentOutfitAsync(ct).ConfigureAwait(false);
                if (latest.Folder.Id != snapshot.Folder.Id || latest.Folder.Version != snapshot.Folder.Version || MatchesOutfit(latest, current) == false)
                {
                    throw new InvalidOperationException("The Current Outfit Folder changed while preparing the edit. Fetch it again before retrying.");
                }

                await WriteOutfitLinksAsync(snapshot.Folder.Id, desired, ct).ConfigureAwait(false);
                var refreshed = await FetchCurrentOutfitAsync(ct).ConfigureAwait(false);
                if (refreshed.Folder.Id != snapshot.Folder.Id || refreshed.Folder.Version <= snapshot.Folder.Version || MatchesOutfit(refreshed, desired) == false)
                {
                    throw InventoryAis.Invalid();
                }

                foreach (var change in simulatorChanges)
                {
                    await QueueOutfitPacketAsync(change, ct).ConfigureAwait(false);
                }

                var result = await BakeEditedOutfitAsync(context, refreshed.Folder.Version!.Value, ct).ConfigureAwait(false);
                return new OutfitChangeResult(refreshed, true, result.Stage, simulatorChanges.Count);
            }
            finally
            {
                _outfitEditGate.Release();
            }
        }

        private async Task WriteOutfitLinksAsync(Guid folderId, IReadOnlyList<OutfitEntry> entries, CancellationToken token)
        {
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Array(entries.Select(entry => entry.ToLink()).ToArray())));
            var resource = $"category/{folderId:D}/links?tid={Guid.NewGuid():D}";
            await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Put, token, body, LlsdXml.MediaType, resource).ConfigureAwait(false);
        }

        private async Task<OutfitInitializationEvent> BakeEditedOutfitAsync(RegionContext context, int version, CancellationToken token)
        {
            OutfitInitializationEvent result;
            try
            {
                var stage = OutfitInitializationStage.Unavailable;
                var message = (string?)null;
                if (_supportsServerBake && context.Grants.Contains("UpdateAvatarAppearance"))
                {
                    var bake = await RequestOutfitBakeAsync(version, token).ConfigureAwait(false);
                    stage = bake.Stage;
                    message = bake.Error;
                    version = bake.Version;
                }

                result = new OutfitInitializationEvent(stage, version, Message: message);
            }
            catch (GridException error)
            {
                result = new OutfitInitializationEvent(OutfitInitializationStage.BakeFailed, version, error.Code);
            }

            _inbox.Writer.TryWrite(new OutfitBaked(context, result));
            return result;
        }

        private async Task<IReadOnlyList<OutfitEntry>> ReadOutfitTreeAsync(InventoryContents root, Guid cof, CancellationToken token)
        {
            var pending = new Queue<Guid>();
            var visited = new HashSet<Guid>();
            var source = new List<OutfitEntry>();
            var snapshot = root;
            while (true)
            {
                if (snapshot.Folder.Id == cof || snapshot.Folder.PreferredType is InventoryAis.CurrentOutfit or TrashFolder)
                {
                    throw new InvalidOperationException("The Current Outfit Folder or Trash cannot be used as an outfit source.");
                }

                foreach (var item in snapshot.Items.Where(item => item.AssetType is InventoryAis.Clothing or InventoryAis.BodyPart or InventoryAis.Object or InventoryAis.Gesture))
                {
                    source.Add(OutfitEntry.FromItem(item, item.Name, item.Description));
                }
                foreach (var link in snapshot.Links.Where(link => link.IsFolderLink == false))
                {
                    var item = link.Item ?? await FetchInventoryItemAsync(link.TargetId, token).ConfigureAwait(false);
                    if (item.AssetType is InventoryAis.Clothing or InventoryAis.BodyPart or InventoryAis.Object or InventoryAis.Gesture)
                    {
                        source.Add(OutfitEntry.FromItem(item, link.Name, link.Description));
                    }
                }

                visited.Add(snapshot.Folder.Id);
                foreach (var child in snapshot.Folders.Where(child => child.PreferredType is not (InventoryAis.CurrentOutfit or TrashFolder)))
                {
                    pending.Enqueue(child.Id);
                }

                if (visited.Count + pending.Count > MaxOutfitFolders || source.Count > MaxOutfitEntries)
                {
                    throw new InvalidOperationException("The outfit source exceeds the folder or item limit.");
                }
                if (pending.TryDequeue(out var next) == false)
                {
                    return source;
                }
                if (visited.Contains(next))
                {
                    throw InventoryAis.Invalid();
                }

                snapshot = await FetchInventoryFolderAsync(next, InventorySource.Personal, token).ConfigureAwait(false);
            }
        }

        private async Task<OutfitEntry> ResolveOutfitLinkAsync(InventoryLink link, CancellationToken token)
        {
            if (link.IsFolderLink)
            {
                return new OutfitEntry(link.TargetId, link.Name, link.Description, OutfitEntry.FolderLink, null);
            }

            var item = link.Item ?? await FetchInventoryItemAsync(link.TargetId, token).ConfigureAwait(false);
            return OutfitEntry.FromItem(item, link.Name, link.Description);
        }

        private static bool MatchesOutfit(InventoryContents snapshot, IReadOnlyList<OutfitEntry> entries)
        {
            if (snapshot.Items.Count != 0 || snapshot.Folders.Count != 0 || snapshot.Links.Count != entries.Count)
            {
                return false;
            }

            var actual = snapshot.Links.ToLookup(link => (link.TargetId, link.IsFolderLink, link.Name, link.Description));
            return entries.GroupBy(entry => (entry.TargetId, entry.IsFolder, entry.Name, entry.Description))
                .All(group => actual[group.Key].Count() == group.Count());
        }
    }
}
