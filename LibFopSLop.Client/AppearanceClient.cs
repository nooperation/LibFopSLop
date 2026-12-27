using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public sealed class AppearanceClient
    {
        private readonly SecondLifeClient _client;

        internal AppearanceClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>Latest accepted self appearance; null until the simulator sends one for this agent.</summary>
        public SelfAppearance? Self
        {
            get
            {
                return GetConnectedSession().SelfAppearanceSnapshot;
            }
        }

        /// <summary>
        /// Everything the agent wears now, HUDs included. <see cref="SelfAppearance.Attachments"/> has no HUDs, because the
        /// simulator tells everybody about that list and nobody else sees them; the objects themselves say what is worn.
        /// Empty while not connected.
        /// </summary>
        public IReadOnlyList<WornAttachment> GetWornAttachments()
        {
            return _client.GetActiveSessionOrNull()?.GetOwnAttachments() ?? [];
        }

        private ClientSession GetConnectedSession()
        {
            return _client.GetConnectedSession();
        }

        public Task<InventoryContents> FetchCurrentOutfitAsync(CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().FetchCurrentOutfitAsync(cancellationToken);
        }

        /// <summary>
        /// Reads the agent's per-attachment script memory and URL usage through the AttachmentResources capability
        /// (llfloatermyscripts.cpp:70-240; llpanelwearing.cpp:452-500). Memory amounts are bytes; the summary rows are
        /// matched by type. A missing capability surfaces as GridException CapabilityNotGranted.
        /// </summary>
        public Task<AttachmentResourcesResult> GetAttachmentResourcesAsync(CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().GetAttachmentResourcesAsync(cancellationToken);
        }

        /// <summary>Copies a wearable Library item and adds the new personal item to the current outfit.</summary>
        /// <remarks>If the outfit edit fails or is canceled, the copy may remain in the destination.</remarks>
        public Task<(InventoryItem Item, OutfitChangeResult Outfit)> WearLibraryItemAsync(Guid itemId, Guid destinationFolderId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(destinationFolderId, Guid.Empty);
            var session = GetConnectedSession();
            return session.WearLibraryItemAsync(itemId, destinationFolderId, _client.Rlv.DemandWearLibraryItemAsync, cancellationToken);
        }

        /// <summary>Changes the stored outfit, queues simulator changes for attachments and gestures, and requests a bake.</summary>
        public Task<OutfitChangeResult> ApplyFolderAsync(Guid folderId, OutfitFolderMode mode, CancellationToken cancellationToken = default)
        {
            ValidateOutfitId(folderId);
            if (mode is not (OutfitFolderMode.Add or OutfitFolderMode.Replace))
            {
                throw new ArgumentOutOfRangeException(nameof(mode));
            }

            var session = GetConnectedSession();
            return ApplyFolderWithinLocksAsync(session, folderId, mode, cancellationToken);
        }

        private async Task<OutfitChangeResult> ApplyFolderWithinLocksAsync(ClientSession session, Guid folderId, OutfitFolderMode mode, CancellationToken cancellationToken)
        {
            var filter = await _client.Rlv.GetOutfitFilterAsync(cancellationToken).ConfigureAwait(false);
            return await session.ApplyOutfitFolderAsync(folderId, mode, cancellationToken, filter).ConfigureAwait(false);
        }

        /// <summary>
        /// Attaches an inventory object at a chosen point; set add=false to replace the occupant instead of adding.
        /// Completion means the RezMultipleAttachmentsFromInv packet was queued, not that the attachment is visible.
        /// </summary>
        public Task AttachItemAsync(Guid itemId, AttachmentPoint point, bool add = true, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            if (Enum.IsDefined(point) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(point));
            }

            var attachmentPoint = (byte)((byte)point | (add ? 0x80 : 0));
            var session = GetConnectedSession();
            return RlvClient.Then(
                _client.Rlv.DemandWearAsync([itemId], point, replace: add == false, cancellationToken),
                // The region would take a locked attachment off with the rest, so then the replacing is done from here
                () => session.AttachInventoryObjectAsync(itemId, attachmentPoint, cancellationToken, id => _client.Rlv.ReplacesOnlyUnlocked(session, id)));
        }

        /// <summary>Adds a personal inventory item to the COF; with replace, replaces layers of the same clothing type.</summary>
        public Task<OutfitChangeResult> AddItemAsync(Guid itemId, bool replace = false, CancellationToken cancellationToken = default)
        {
            ValidateOutfitId(itemId);
            var session = GetConnectedSession();
            return RlvClient.Then(
                _client.Rlv.DemandWearAsync([itemId], null, replace, cancellationToken),
                () => session.AddOutfitItemAsync(itemId, replace, cancellationToken));
        }

        /// <summary>Adds several clothing/body-part items in one COF rewrite and one bake request.</summary>
        public Task<OutfitChangeResult> AddItemsAsync(IReadOnlyList<Guid> itemIds, bool replace = false, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(itemIds);
            foreach (var id in itemIds)
            {
                ValidateOutfitId(id);
            }

            var session = GetConnectedSession();
            return RlvClient.Then(
                _client.Rlv.DemandWearAsync(itemIds, null, replace, cancellationToken),
                () => session.AddOutfitItemsAsync(itemIds, replace, cancellationToken));
        }

        /// <summary>
        /// Take off folder items: removes the folder tree's worn clothing, attachments and gestures from the COF in one
        /// rewrite, keeping body parts (LLAppearanceMgr::takeOffOutfit).
        /// </summary>
        public Task<OutfitChangeResult> TakeOffFolderAsync(Guid folderId, CancellationToken cancellationToken = default)
        {
            ValidateOutfitId(folderId);
            var session = GetConnectedSession();
            return RlvClient.Then(
                _client.Rlv.DemandTakeOffFolderAsync(folderId, cancellationToken),
                () => session.TakeOffOutfitFolderAsync(folderId, cancellationToken));
        }

        /// <summary>How many changes of outfit <see cref="UndoOutfitChangeAsync"/> can take back (this session, at most ten).</summary>
        public int RememberedOutfits => _client.GetConnectedSessionOrNull()?.RememberedOutfits ?? 0;

        /// <summary>Wears again what was worn before the last change of outfit, within the RLV locks. Null when there was none.</summary>
        public async Task<OutfitUndoResult?> UndoOutfitChangeAsync(CancellationToken cancellationToken = default)
        {
            var session = GetConnectedSession();
            var filter = await _client.Rlv.GetOutfitFilterAsync(cancellationToken).ConfigureAwait(false);
            return await session.UndoOutfitChangeAsync(cancellationToken, filter).ConfigureAwait(false);
        }

        /// <summary>Removes the COF links of several target items in one rewrite, never deleting the items.</summary>
        public Task<OutfitChangeResult> RemoveItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(itemIds);
            foreach (var id in itemIds)
            {
                ValidateOutfitId(id);
            }

            var session = GetConnectedSession();
            return RlvClient.Then(
                _client.Rlv.DemandRemoveAsync(itemIds, cancellationToken),
                () => session.RemoveOutfitItemsAsync(itemIds, cancellationToken));
        }

        /// <summary>Removes a COF link by its link ID, never deleting the target item.</summary>
        public Task<OutfitChangeResult> RemoveItemAsync(Guid linkId, CancellationToken cancellationToken = default)
        {
            ValidateOutfitId(linkId);
            var session = GetConnectedSession();
            return RlvClient.Then(
                _client.Rlv.DemandRemoveLinkAsync(linkId, cancellationToken),
                () => session.RemoveOutfitItemAsync(linkId, cancellationToken));
        }

        /// <summary>
        /// Rewrites the Current Outfit Folder unchanged to increment its version and requests a server bake, so edits saved
        /// to a worn wearable's asset reach the region's appearance. Returns the new version and the bake stage.
        /// </summary>
        public Task<OutfitChangeResult> RefreshBakeAsync(CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().RefreshOutfitBakeAsync(cancellationToken);
        }

        /// <summary>Replaces the specified COF item link with a compatible personal inventory item.</summary>
        public Task<OutfitChangeResult> ReplaceItemAsync(Guid linkId, Guid itemId, CancellationToken cancellationToken = default)
        {
            ValidateOutfitId(linkId);
            ValidateOutfitId(itemId);
            var session = GetConnectedSession();
            return RlvClient.Then(
                DemandReplaceAsync(),
                () => session.ReplaceOutfitItemAsync(linkId, itemId, cancellationToken));

            async Task DemandReplaceAsync()
            {
                await _client.Rlv.DemandRemoveLinkAsync(linkId, cancellationToken).ConfigureAwait(false);
                await _client.Rlv.DemandWearAsync([itemId], null, replace: false, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Moves a linked clothing layer to a zero-based index within the same wearable type.</summary>
        public Task<OutfitChangeResult> MoveClothingLayerAsync(Guid linkId, int index, CancellationToken cancellationToken = default)
        {
            ValidateOutfitId(linkId);
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            return GetConnectedSession().MoveOutfitClothingLayerAsync(linkId, index, cancellationToken);
        }

        /// <summary>Toggles a gesture in the outfit and queues its simulator activation or deactivation on a change.</summary>
        public Task<OutfitChangeResult> SetGestureActiveAsync(Guid itemId, bool active, CancellationToken cancellationToken = default)
        {
            ValidateOutfitId(itemId);
            return GetConnectedSession().SetOutfitGestureActiveAsync(itemId, active, cancellationToken);
        }

        /// <summary>
        /// The active gestures the login response listed (item and asset ids). A gesture activated later is a
        /// gesture link in the Current Outfit Folder instead.
        /// </summary>
        public IReadOnlyList<LoginGesture> GetLoginActiveGestures()
        {
            return GetConnectedSession().GetLoginActiveGestures();
        }

        /// <summary>Creates an empty outfit folder in My Outfits (the inventory menu's New Outfit).</summary>
        public Task<InventoryFolder> CreateOutfitFolderAsync(string name = "New Outfit", CancellationToken cancellationToken = default)
        {
            name = InventoryNames.Usable(name);
            return GetConnectedSession().CreateOutfitFolderAsync(name, cancellationToken);
        }

        /// <summary>
        /// Makes a new outfit in My Outfits, or in a plain folder below it, out of links to everything a folder holds. The
        /// folder itself is unchanged. The new outfit may remain, empty, if a later step fails.
        /// </summary>
        public Task<InventoryContents> CreateOutfitFromFolderAsync(Guid sourceFolderId, Guid destinationFolderId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(sourceFolderId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(destinationFolderId, Guid.Empty);
            return GetConnectedSession().CreateOutfitFromFolderAsync(sourceFolderId, destinationFolderId, cancellationToken);
        }

        public Task<SavedOutfitResult> SaveCurrentOutfitAsync(CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().SaveOutfitAsync(null, cancellationToken);
        }

        /// <summary>Creates a saved outfit in My Outfits and sets it as the base. The folder may remain if a later step fails.</summary>
        public Task<SavedOutfitResult> SaveCurrentOutfitAsAsync(string name, CancellationToken cancellationToken = default)
        {
            name = InventoryNames.Usable(name);
            return GetConnectedSession().SaveOutfitAsync(name, cancellationToken);
        }

        private static void ValidateOutfitId(Guid id)
        {
            if (id == Guid.Empty)
            {
                throw new ArgumentException("A nonempty inventory ID is required.", nameof(id));
            }
        }
    }
}
