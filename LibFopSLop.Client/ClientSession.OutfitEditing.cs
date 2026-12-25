using System.Collections.Concurrent;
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
        private const int LostAndFoundFolder = 16;
        private readonly SemaphoreSlim _outfitEditGate = new(1);
        private readonly ConcurrentDictionary<Guid, byte> _deactivatedLoginGestures = new();

        /// <summary>
        /// Parsed gestures the client already holds, by item id (<see cref="GestureClient"/>). The similar-gesture
        /// check compares against these, as <c>LLGestureMgr::deactivateSimilarGestures</c> walks its loaded set,
        /// instead of reading each active gesture's item and asset again (~1 s apiece).
        /// </summary>
        internal Func<Guid, GestureFile?>? KnownGesture { get; set; }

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

        public async Task<OutfitChangeResult> ApplyOutfitFolderAsync(Guid id, OutfitFolderMode mode, CancellationToken token,
            Func<IReadOnlyList<OutfitEntry>, IReadOnlyList<OutfitEntry>, IReadOnlyList<OutfitEntry>>? filter = null)
        {
            var similarIds = new HashSet<Guid>();
            var loginDeactivations = new List<Guid>();
            var result = await EditOutfitAsync(async (snapshot, current, ct) =>
            {
                var root = await FetchInventoryFolderAsync(id, InventorySource.Personal, ct).ConfigureAwait(false);
                var source = await ReadOutfitTreeAsync(root, snapshot.Folder.Id, ct).ConfigureAwait(false);
                var desired = OutfitComposition.ApplyFolder(current, source, root.Folder, mode);
                desired = filter?.Invoke(current, desired) ?? desired;
                return await RemoveSimilarActiveGesturesAsync(current, desired, similarIds, loginDeactivations, ct).ConfigureAwait(false);
            }, token).ConfigureAwait(false);
            await SendGestureDeactivationsAsync(similarIds, loginDeactivations, token).ConfigureAwait(false);
            return result;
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

        public async Task<OutfitChangeResult> SetOutfitGestureActiveAsync(Guid itemId, bool active, CancellationToken token)
        {
            var similarIds = new HashSet<Guid>();
            var loginDeactivations = new List<Guid>();
            var result = await EditOutfitAsync(async (_, current, ct) =>
            {
                var details = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, ct).ConfigureAwait(false);
                if (details.Item.AssetType != InventoryAis.Gesture)
                {
                    throw new InvalidOperationException("The item is not a gesture.");
                }
                var isActive = current.Any(entry => entry.TargetId == itemId && entry.IsFolder == false);
                if (active == false && GetLoginActiveGestures().Any(gesture => gesture.ItemId == itemId))
                {
                    // Active from the login list: drop it from that list too, or the next gesture load restores it.
                    // Without a COF link nothing else tells the simulator, so send DeactivateGestures.
                    similarIds.Add(itemId);
                    if (isActive == false)
                    {
                        loginDeactivations.Add(itemId);
                    }
                }

                if (isActive == active)
                {
                    return current;
                }
                if (active == false)
                {
                    return OutfitComposition.Normalize(current.Where(entry => entry.TargetId != itemId || entry.IsFolder));
                }

                _deactivatedLoginGestures.TryRemove(itemId, out var _reactivated);

                if (details.AssetId is { } assetId && assetId != Guid.Empty)
                {
                    var newGesture = await TryLoadGestureAsync(itemId, assetId, ct).ConfigureAwait(false);
                    if (newGesture is not null)
                    {
                        // Activating a gesture deactivates every active gesture sharing its trigger text or its
                        // key/mask (LLGestureMgr::deactivateSimilarGestures, llgesturemgr.cpp:353-437).
                        await FindSimilarActiveGesturesAsync(newGesture, itemId, current, similarIds, loginDeactivations, ct)
                            .ConfigureAwait(false);
                    }
                }

                var retained = current.Where(entry => entry.IsFolder
                    || (entry.TargetId != itemId && similarIds.Contains(entry.TargetId) == false));
                return OutfitComposition.Normalize(retained.Append(OutfitEntry.FromItem(details.Item, details.Item.Name, details.Item.Description)));
            }, token);

            await SendGestureDeactivationsAsync(similarIds, loginDeactivations, token).ConfigureAwait(false);
            return result;
        }

        private async Task FindSimilarActiveGesturesAsync(GestureFile newGesture, Guid itemId, IReadOnlyList<OutfitEntry> current,
            HashSet<Guid> similarIds, List<Guid> loginDeactivations, CancellationToken token)
        {
            const int MaximumSimilarChecks = 64;
            foreach (var entry in current.Where(entry => entry.IsFolder == false
                && entry.AssetType == InventoryAis.Gesture && entry.TargetId != itemId))
            {
                if (similarIds.Count >= MaximumSimilarChecks)
                {
                    break;
                }
                if (await IsSimilarActiveGestureAsync(entry.TargetId, newGesture, token).ConfigureAwait(false) == true)
                {
                    similarIds.Add(entry.TargetId);
                }
            }

            foreach (var loginGesture in GetLoginActiveGestures())
            {
                if (similarIds.Count >= MaximumSimilarChecks)
                {
                    break;
                }
                if (loginGesture.ItemId == itemId || similarIds.Contains(loginGesture.ItemId) == true
                    || loginGesture.AssetId == Guid.Empty)
                {
                    continue;
                }
                var other = KnownGesture?.Invoke(loginGesture.ItemId)
                    ?? await TryLoadGestureAsync(loginGesture.ItemId, loginGesture.AssetId, token).ConfigureAwait(false);
                if (other is not null && GesturesShareTrigger(other, newGesture) == true)
                {
                    similarIds.Add(loginGesture.ItemId);
                    if (current.Any(entry => entry.IsFolder == false && entry.TargetId == loginGesture.ItemId) == false)
                    {
                        loginDeactivations.Add(loginGesture.ItemId);
                    }
                }
            }
        }

        private async Task<IReadOnlyList<OutfitEntry>> RemoveSimilarActiveGesturesAsync(IReadOnlyList<OutfitEntry> current,
            IReadOnlyList<OutfitEntry> desired, HashSet<Guid> similarIds, List<Guid> loginDeactivations, CancellationToken token)
        {
            const int MaximumAddedGestures = 64;
            var currentGestures = current.Where(entry => entry.IsFolder == false && entry.AssetType == InventoryAis.Gesture).ToArray();
            var added = desired.Where(entry => entry.IsFolder == false && entry.AssetType == InventoryAis.Gesture
                && currentGestures.Any(existing => existing.TargetId == entry.TargetId) == false)
                .Take(MaximumAddedGestures).ToArray();
            if (added.Length == 0)
            {
                return desired;
            }

            var removed = new HashSet<Guid>();
            foreach (var entry in added)
            {
                InventoryItemDetails details;
                try
                {
                    details = await FetchInventoryItemDetailsAsync(entry.TargetId, InventorySource.Personal, token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is GridException or InvalidOperationException or ObjectException)
                {
                    continue;
                }
                if (details.AssetId is not { } assetId || assetId == Guid.Empty)
                {
                    continue;
                }
                var newGesture = await TryLoadGestureAsync(entry.TargetId, assetId, token).ConfigureAwait(false);
                if (newGesture is null)
                {
                    continue;
                }

                await FindSimilarActiveGesturesAsync(newGesture, entry.TargetId, current, similarIds, loginDeactivations, token)
                    .ConfigureAwait(false);
                foreach (var similar in similarIds)
                {
                    if (currentGestures.Any(gesture => gesture.TargetId == similar) == true)
                    {
                        removed.Add(similar);
                    }
                }
            }

            if (removed.Count == 0)
            {
                return desired;
            }

            return desired.Where(entry => entry.IsFolder || removed.Contains(entry.TargetId) == false).ToArray();
        }

        private async Task SendGestureDeactivationsAsync(HashSet<Guid> similarIds, List<Guid> loginDeactivations, CancellationToken token)
        {
            foreach (var id in similarIds)
            {
                _deactivatedLoginGestures[id] = 0;
            }
            if (loginDeactivations.Count == 0)
            {
                return;
            }
            var login = _login ?? throw new InvalidOperationException("Gesture deactivation requires a ready session.");
            foreach (var body in SimMessages.GestureStateBatches(login.Agent, login.Session, loginDeactivations.Distinct().Select(id => (id, (Guid?)null)).ToArray()))
            {
                await QueueOutfitPacketAsync(new OutfitPacket(MessageId.DeactivateGestures, body), token).ConfigureAwait(false);
            }
        }

        private async Task<bool> IsSimilarActiveGestureAsync(Guid itemId, GestureFile newGesture, CancellationToken token)
        {
            if (KnownGesture?.Invoke(itemId) is { } known)
            {
                return GesturesShareTrigger(known, newGesture);
            }

            InventoryItemDetails? details;
            try
            {
                details = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is GridException or InvalidOperationException or ObjectException)
            {
                return false;
            }
            if (details.AssetId is not { } assetId || assetId == Guid.Empty)
            {
                return false;
            }
            var other = await TryLoadGestureAsync(itemId, assetId, token).ConfigureAwait(false);
            return other is not null && GesturesShareTrigger(other, newGesture) == true;
        }

        private async Task<GestureFile?> TryLoadGestureAsync(Guid itemId, Guid assetId, CancellationToken token)
        {
            try
            {
                var login = _login!;
                // Gesture assets are downloaded from the agent inventory service with an empty object id.
                var parameters = new SimInventoryAssetParameters(login.Agent, login.Session, login.Agent, Guid.Empty, itemId, assetId, 21);
                var asset = await DownloadInventoryAssetAsync(parameters, GestureCodec.MaximumAssetBytes, "AbortGestureActivation", token)
                    .ConfigureAwait(false);
                return GestureCodec.Decode(asset.Data.Span);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error) when (error is ObjectException or GridException or FormatException or InvalidOperationException
                or InventoryAssetTransferException)
            {
                // A missing or malformed active gesture does not block activating the new one.
                return null;
            }
        }

        private static bool GesturesShareTrigger(GestureFile first, GestureFile second)
        {
            const byte KeyNone = 0xFF;
            return (first.Trigger.Length > 0 && first.Trigger == second.Trigger)
                || (first.Key != KeyNone && first.Key == second.Key && first.Mask == second.Mask);
        }

        /// <summary>
        /// The active gestures the login response listed (llstartup.cpp:2360-2390). The list is a session-start
        /// snapshot; a gesture activated through the outfit API is instead visible as a gesture link in the COF.
        /// </summary>
        public IReadOnlyList<LoginGesture> GetLoginActiveGestures()
        {
            var gestures = _login?.Gestures;
            if (gestures is null)
            {
                return Array.Empty<LoginGesture>();
            }

            return gestures.Where(gesture => _deactivatedLoginGestures.ContainsKey(gesture.ItemId) == false).ToArray();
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
        public async Task AttachInventoryObjectAsync(Guid itemId, byte attachmentPoint, CancellationToken token, Func<Guid, bool>? addInstead = null)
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

            if ((attachmentPoint & 0x80) == 0 && addInstead?.Invoke(targetId) == true)
            {
                attachmentPoint |= 0x80;
            }

            var login = _login ?? throw new InvalidOperationException("Attaching requires a ready session.");
            var attachment = new InventoryAttachment(
                targetId,
                owner,
                details.Item.Flags ?? 0,
                unchecked((int)details.GroupMask.Value),
                unchecked((int)details.EveryoneMask.Value),
                unchecked((int)details.NextOwnerMask.Value),
                details.Item.Name,
                details.Item.Description)
            {
                AttachmentPoint = attachmentPoint,
            };
            NoteAttachmentRequested(targetId);
            await QueueObjectPacketAsync(MessageId.RezMultipleAttachmentsFromInv, SimMessages.AttachInventoryObject(login.Agent, login.Session, Guid.NewGuid(), attachment), token)
                .ConfigureAwait(false);
            LinkAttachmentWhenWorn(targetId);
            if ((attachmentPoint & 0x80) == 0 && (attachmentPoint & 0x7F) != 0)
            {
                // A replacing attach knocks off what is on that point; its link goes when it leaves
                foreach (var replaced in GetOwnAttachmentItemsAt((byte)(attachmentPoint & 0x7F)))
                {
                    UnlinkAttachmentWhenDetached(replaced);
                }
            }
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

        /// <summary>
        /// Adds several clothing/body-part items in one COF rewrite (LLAppearanceMgr::wearItemsOnAvatar with a selection,
        /// llappearancemgr.cpp). With replace, the first item of each wearable type replaces the worn layers of that type and
        /// later items of the same type in the set are layered on top, so wearing two shirts keeps both.
        /// </summary>
        public Task<OutfitChangeResult> AddOutfitItemsAsync(IReadOnlyList<Guid> ids, bool replace, CancellationToken token)
        {
            return EditOutfitAsync(async (_, current, ct) =>
            {
                var additions = new List<OutfitEntry>(ids.Count);
                foreach (var id in ids.Distinct())
                {
                    var item = await FetchInventoryItemAsync(id, ct).ConfigureAwait(false);
                    var addition = OutfitEntry.FromItem(item, item.Name, item.Description);
                    if (addition.AssetType is InventoryAis.Object or InventoryAis.Gesture)
                    {
                        throw new InvalidOperationException("Batch outfit adds take clothing and body parts only; attach objects and activate gestures separately.");
                    }

                    additions.Add(addition);
                }

                return OutfitComposition.AddItems(current, additions, replace);
            }, token);
        }

        /// <summary>Removes the COF links of several target items in one rewrite (LLAppearanceMgr::removeItemsFromAvatar).</summary>
        public Task<OutfitChangeResult> TakeOffOutfitFolderAsync(Guid id, CancellationToken token)
        {
            return EditOutfitAsync(async (snapshot, current, ct) =>
            {
                var root = await FetchInventoryFolderAsync(id, InventorySource.Personal, ct).ConfigureAwait(false);
                var source = await ReadOutfitTreeAsync(root, snapshot.Folder.Id, ct).ConfigureAwait(false);
                return OutfitComposition.TakeOffFolder(current, source);
            }, token);
        }

        public Task<OutfitChangeResult> RemoveOutfitItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken token)
        {
            return EditOutfitAsync((_, current, _) => Task.FromResult(OutfitComposition.RemoveItems(current, itemIds)), token);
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

        /// <summary>
        /// Rewrites the Current Outfit Folder's links unchanged so its version increments, then requests a server bake. The
        /// appearance editor does this after saving a worn wearable: LLPanelEditWearable::saveChanges re-links the item
        /// "to bump the COF version so texture baking service knows appearance has changed" (llpaneleditwearable.cpp:1125-1144),
        /// and customize end requests the bake (LLVOAvatarSelf::onCustomizeEnd, llvoavatarself.cpp:2745-2765).
        /// </summary>
        public Task<OutfitChangeResult> RefreshOutfitBakeAsync(CancellationToken token)
        {
            return EditOutfitAsync((_, current, _) => Task.FromResult<IReadOnlyList<OutfitEntry>>(current), token, force: true);
        }

        /// <summary>Asset type of a placeholder for a broken Current Outfit Folder link; it is only compared, never written.</summary>
        private const int BrokenLinkAssetType = -1;

        private async Task<OutfitChangeResult> EditOutfitAsync(
            Func<InventoryContents, IReadOnlyList<OutfitEntry>, CancellationToken, Task<IReadOnlyList<OutfitEntry>>> compose,
            CancellationToken token,
            bool force = false,
            OutfitEditOrigin origin = OutfitEditOrigin.Resident)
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

                // A link whose item is gone (an attachment dropped or deleted while linked) is broken: the official
                // viewer skips it when wearing (llappearancemgr.cpp:2731) and removes links by target id without
                // reading the target (removeCOFItemLinks, :3249). Here it is left out of the outfit, so the rewrite
                // drops it, instead of failing every edit
                var current = new List<OutfitEntry>();
                var broken = new List<OutfitEntry>();
                foreach (var link in snapshot.Links)
                {
                    try
                    {
                        current.Add(await ResolveOutfitLinkAsync(link, ct).ConfigureAwait(false));
                    }
                    catch (GridException error) when (error.HttpStatus == 404 && link.IsFolderLink == false)
                    {
                        broken.Add(new OutfitEntry(link.TargetId, link.Name, link.Description, BrokenLinkAssetType, null));
                    }
                }

                var desired = await compose(snapshot, current, ct).ConfigureAwait(false);
                if (desired.Count > MaxOutfitEntries)
                {
                    throw new InvalidOperationException("The proposed outfit has too many links.");
                }
                if (force == false && MatchesOutfit(snapshot, desired))
                {
                    return new OutfitChangeResult(snapshot, false, null);
                }

                var simulatorChanges = await PrepareOutfitRuntimeChangesAsync(current, desired, ct).ConfigureAwait(false);
                var latest = await FetchCurrentOutfitAsync(ct).ConfigureAwait(false);
                if (latest.Folder.Id != snapshot.Folder.Id || latest.Folder.Version != snapshot.Folder.Version || MatchesOutfit(latest, [.. current, .. broken]) == false)
                {
                    throw new InvalidOperationException("The Current Outfit Folder changed while preparing the edit. Fetch it again before retrying.");
                }

                await WriteOutfitLinksAsync(snapshot.Folder.Id, desired, ct).ConfigureAwait(false);
                var refreshed = await FetchCurrentOutfitAsync(ct).ConfigureAwait(false);
                if (refreshed.Folder.Id != snapshot.Folder.Id || refreshed.Folder.Version <= snapshot.Folder.Version || MatchesOutfit(refreshed, desired) == false)
                {
                    throw InventoryAis.Invalid();
                }

                if (force == false && origin != OutfitEditOrigin.Undo)
                {
                    RememberOutfit(current, followsRegion: origin == OutfitEditOrigin.Region);
                }

                foreach (var change in simulatorChanges)
                {
                    await QueueOutfitPacketAsync(change, ct).ConfigureAwait(false);
                }

                // Whoever asked for the change, every view of the outfit has to follow
                _events.TryWrite(new CurrentOutfitChangedEvent(refreshed));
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

            WriteInbox(new OutfitBaked(context, result));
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
