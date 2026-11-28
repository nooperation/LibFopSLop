using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public sealed class InventoryClient
    {
        private readonly SecondLifeClient _client;

        internal InventoryClient(SecondLifeClient client)
        {
            _client = client;
        }

        private ClientSession GetConnectedSession()
        {
            return _client.GetConnectedSession();
        }

        /// <summary>Polls the direct items in these personal folders. The first snapshot reports existing items as Added.</summary>
        public IAsyncEnumerable<InventoryItemChangedEvent> WatchItemsAsync(
            IEnumerable<Guid> folderIds,
            TimeSpan? interval = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(folderIds);
            var folders = folderIds.Distinct().ToArray();
            if (folders.Length == 0 || folders.Contains(Guid.Empty))
            {
                throw new ArgumentException("Supply at least one nonempty personal folder ID.", nameof(folderIds));
            }

            var delay = interval ?? TimeSpan.FromSeconds(10);
            ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.FromSeconds(1), nameof(interval));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(delay, TimeSpan.FromMilliseconds(uint.MaxValue - 1), nameof(interval));
            return InventoryObservation.WatchAsync(GetConnectedSession(), folders, delay, cancellationToken);
        }

        /// <summary>Returns login folder metadata, not fetched contents, or null if the grid did not supply it.</summary>
        public InventorySkeleton? GetSkeleton(InventorySource source = InventorySource.Personal)
        {
            return GetConnectedSession().GetInventorySkeleton(source);
        }

        public Task<InventoryContents> FetchFolderAsync(Guid folderId, InventorySource source = InventorySource.Personal, CancellationToken cancellationToken = default)
        {
            if (folderId == Guid.Empty)
            {
                throw new ArgumentException("A folder ID is required.", nameof(folderId));
            }

            return GetConnectedSession().FetchInventoryFolderAsync(folderId, source, cancellationToken);
        }

        /// <summary>Creates an ordinary personal folder. After an ambiguous failure, fetch the parent before retrying.</summary>
        public Task<InventoryFolder> CreateFolderAsync(Guid parentId, string name, CancellationToken cancellationToken = default)
        {
            if (parentId == Guid.Empty)
            {
                throw new ArgumentException("A parent folder ID is required.", nameof(parentId));
            }

            ValidateInventoryName(name);
            return GetConnectedSession().CreateInventoryFolderAsync(parentId, name, cancellationToken);
        }

        /// <summary>Renames an ordinary personal folder and returns its refreshed metadata. System and outfit folders are protected.</summary>
        public Task<InventoryFolder> RenameFolderAsync(Guid folderId, string name, CancellationToken cancellationToken = default)
        {
            if (folderId == Guid.Empty)
            {
                throw new ArgumentException("A folder ID is required.", nameof(folderId));
            }

            ValidateInventoryName(name);
            return GetConnectedSession().RenameInventoryFolderAsync(folderId, name, cancellationToken);
        }

        internal static void ValidateInventoryName(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (name.Contains('|') || name.Any(char.IsControl) || System.Text.Encoding.UTF8.GetByteCount(name) > 63)
            {
                throw new ArgumentException("Use an inventory name of up to 63 UTF-8 bytes, without pipes or control characters.", nameof(name));
            }
        }

        /// <summary>Creates a personal notecard once. Inspect the destination before retrying an ambiguous failure.</summary>
        public Task<InventoryItem> CreateNotecardAsync(Guid folderId, string name, string description = "", CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            ValidateInventoryCreationMetadata(name, description);
            return GetConnectedSession().CreatePersonalNotecardAsync(folderId, name, description, cancellationToken);
        }

        /// <summary>Creates a personal LSL script once with full next-owner permissions, then confirms its metadata. It does not execute the script.</summary>
        public Task<InventoryItem> CreateScriptAsync(Guid folderId, string name, string description = "", CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            ValidateInventoryCreationMetadata(name, description);
            return GetConnectedSession().CreatePersonalScriptAsync(folderId, name, description, cancellationToken);
        }

        private static void ValidateInventoryCreationMetadata(string name, string description)
        {
            ValidateInventoryName(name);
            ArgumentNullException.ThrowIfNull(description);
            var utf8 = new System.Text.UTF8Encoding(false, true);
            try
            {
                _ = utf8.GetByteCount(name);
                if (description.Contains('\0') == true || description.Contains('|') == true || description.Any(char.IsControl) == true || utf8.GetByteCount(description) > 127)
                {
                    throw new ArgumentException("Use a description of up to 127 UTF-8 bytes without pipes or control characters.", nameof(description));
                }
            }
            catch (System.Text.EncoderFallbackException)
            {
                throw new ArgumentException("Inventory names and descriptions must contain valid Unicode.");
            }
        }

        /// <summary>Saves plain text without embedded inventory using the free personal notecard capability and asset-ID readback.</summary>
        public Task<Guid> SaveNotecardAsync(Guid itemId, string text, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            var asset = LibFopSLop.Protocol.NotecardCodec.Encode(text);
            return GetConnectedSession().SavePersonalNotecardAsync(itemId, asset, cancellationToken);
        }

        /// <summary>Updates owned copyable modifiable personal LSL source. Compilation and actual source storage are reported separately.</summary>
        public Task<PersonalScriptCompilationResult> UploadScriptAsync(Guid itemId, string source, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            var bytes = ScriptSourceEncoding.Encode(source);
            return _client.GetConnectedSession().UploadPersonalScriptSourceAsync(itemId, bytes, cancellationToken);
        }

        public Task<PersonalScriptSource> GetScriptSourceAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return _client.GetConnectedSession().GetPersonalScriptSourceAsync(itemId, cancellationToken);
        }

        /// <summary>Downloads a copyable owned personal version-2 notecard. Embedded inventory and unassigned assets are explicitly unsupported.</summary>
        public Task<PersonalNotecard> GetNotecardAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return GetConnectedSession().GetPersonalNotecardAsync(itemId, cancellationToken);
        }

        /// <summary>Permanently deletes only the specified owned base item already in Trash, then confirms folder absence.</summary>
        /// <summary>
        /// Marks one inventory item with new flags using the viewer's unconditional UDP message (the landmark-visited flag is
        /// the viewer's own use). AIS stays authoritative, so confirm with <see cref="FetchItemDetailsAsync"/>.
        /// </summary>
        public Task ChangeItemFlagsAsync(Guid itemId, uint flags, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return GetConnectedSession().ChangeInventoryItemFlagsAsync([(itemId, flags)], cancellationToken);
        }

        /// <summary>
        /// Reparents a folder with the viewer's unconditional UDP message, matching
        /// <c>LLViewerInventoryCategory::updateParentOnServer</c>; <paramref name="stamp"/> asks for re-timestamped children.
        /// </summary>
        public Task MoveFolderAsync(Guid folderId, Guid parentId, bool stamp = true, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(parentId, Guid.Empty);
            return GetConnectedSession().MoveInventoryFoldersAsync([(folderId, parentId)], stamp, cancellationToken);
        }
        public Task DeleteTrashedItemAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return GetConnectedSession().DeleteTrashedInventoryItemAsync(itemId, cancellationToken);
        }

        /// <summary>Fetches available properties of a personal or Library base item. The grid may withhold some fields.</summary>
        public Task<InventoryItemDetails> FetchItemDetailsAsync(Guid itemId, InventorySource source = InventorySource.Personal, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return GetConnectedSession().FetchInventoryItemDetailsAsync(itemId, source, cancellationToken);
        }

        /// <summary>Copies a base item into ordinary personal inventory and returns the new item after simulator and AIS confirmation.</summary>
        public Task<InventoryItem> CopyItemAsync(Guid itemId, Guid destinationFolderId, InventorySource source = InventorySource.Personal, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(destinationFolderId, Guid.Empty);
            return GetConnectedSession().CopyInventoryItemAsync(itemId, destinationFolderId, source, cancellationToken);
        }

        /// <summary>Moves a personal base item and verifies its updated parent. Can restore a trashed item into ordinary personal inventory.</summary>
        public Task<InventoryItem> MoveItemAsync(Guid itemId, Guid destinationFolderId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(destinationFolderId, Guid.Empty);
            return GetConnectedSession().MoveInventoryItemAsync(itemId, destinationFolderId, cancellationToken);
        }

        /// <summary>Moves a personal base item into Trash without deleting the item or links to it.</summary>
        public Task<InventoryItem> TrashItemAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return GetConnectedSession().MoveInventoryItemAsync(itemId, null, cancellationToken);
        }

        /// <summary>Permanently deletes all contents of personal Trash, including pre-existing items and subfolders.</summary>
        public Task PurgeTrashAsync(CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().PurgeInventoryTrashAsync(cancellationToken);
        }

        /// <summary>Updates a personal item's name and/or description and returns the item read back from AIS. Null leaves a field unchanged; an empty description clears it.</summary>
        /// <remarks>Links and items in special-purpose folders such as outfits and Trash are not editable here.</remarks>
        public Task<InventoryItem> UpdateItemMetadataAsync(Guid itemId, string? name = null, string? description = null, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            if (name is null && description is null)
            {
                throw new ArgumentException("Supply a name, a description, or both.");
            }

            if (name is not null)
            {
                ValidateInventoryName(name);
            }

            if (description is not null && (description.Length > 127 || description.Any(character => character is < ' ' or > '~' or '|')))
            {
                throw new ArgumentException("Use a description of up to 127 printable ASCII characters, without pipes.", nameof(description));
            }

            return GetConnectedSession().UpdateInventoryItemMetadataAsync(itemId, name, description, cancellationToken);
        }

        /// <summary>Creates a link to a linkable personal item, not a folder or another link, and returns the link read back from AIS.</summary>
        /// <remarks>Both folders must be in ordinary personal inventory. After an ambiguous failure, fetch the destination before retrying; duplicate links can be created.</remarks>
        public Task<InventoryLink> CreateItemLinkAsync(Guid destinationFolderId, Guid targetItemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(destinationFolderId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(targetItemId, Guid.Empty);

            return GetConnectedSession().CreateInventoryItemLinkAsync(destinationFolderId, targetItemId, cancellationToken);
        }

        /// <summary>Removes an item link, never its target, from an ordinary personal folder and verifies that the link is no longer listed there.</summary>
        /// <remarks>Pass the link's own ID and its current folder ID. Avoid concurrent moves or edits of the link while removing it.</remarks>
        public Task RemoveItemLinkAsync(Guid folderId, Guid linkId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(linkId, Guid.Empty);

            return GetConnectedSession().RemoveInventoryItemLinkAsync(folderId, linkId, cancellationToken);
        }

        /// <summary>Queues an offer of a copyable, transferable personal item. Returns the submitted transaction ID.</summary>
        public Task<Guid> OfferItemAsync(Guid recipient, Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(recipient, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return GetConnectedSession().OfferInventoryItemAsync(recipient, itemId, cancellationToken);
        }

        /// <summary>Handles a pending offer. Supply an ordinary personal inventory destination to accept, or null to decline.</summary>
        /// <remarks>Resident offers already identify delivered copies: acceptance verifies their destination and decline moves only that copy to Trash.
        /// Object/group responses are reliable submissions, not proof of delivery. Resident handling does not send legacy accept/decline IMs.</remarks>
        public Task RespondToOfferAsync(Guid transactionId, Guid? destinationFolderId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(transactionId, Guid.Empty);
            return GetConnectedSession().RespondToInventoryOfferAsync(transactionId, destinationFolderId, cancellationToken);
        }

        /// <summary>
        /// Downloads raw asset bytes through the viewer's ViewerAsset capability instead of an authorized UDP transfer.
        /// The caller supplies the asset type; nothing is decoded.
        /// </summary>
        public Task<byte[]> GetAssetAsync(Guid assetId, Protocol.Http.ViewerAssetType type, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(assetId, Guid.Empty);
            return GetConnectedSession().GetViewerAssetAsync(type, assetId, cancellationToken);
        }
        public Task<InventoryItem> FetchItemAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return GetConnectedSession().FetchInventoryItemAsync(itemId, cancellationToken);
        }
    }
}
