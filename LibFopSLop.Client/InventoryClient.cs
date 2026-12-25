using System.Net;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public sealed class InventoryClient
    {
        private const string TextureCdnBaseUrl = "http://asset-cdn.glb.agni.lindenlab.com/";
        private static readonly HttpClient s_textureCdn = CreateTextureCdnClient();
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
        public IAsyncEnumerable<InventoryItemChangedEvent> WatchItemsAsync(IEnumerable<Guid> folderIds, TimeSpan? interval = null, CancellationToken cancellationToken = default)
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

        /// <summary>
        /// Returns the folders as they are known now (the login list, kept current since), not their contents, or null if the grid did
        /// not supply it. A null version means the folder changed since it was last read.
        /// </summary>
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

        /// <summary>Fetches a folder and up to <paramref name="depth"/> levels of children (capped at 50, as the viewer does).</summary>
        public Task<InventoryContents> FetchFolderAsync(Guid folderId, InventorySource source, int depth, CancellationToken cancellationToken = default)
        {
            if (folderId == Guid.Empty)
            {
                throw new ArgumentException("A folder ID is required.", nameof(folderId));
            }

            return GetConnectedSession().FetchInventoryFolderAsync(folderId, source, depth, cancellationToken);
        }

        /// <summary>Fetches only the named children of a folder through the AIS children query.</summary>
        public Task<InventoryContents> FetchSubsetAsync(Guid folderId, IReadOnlyList<Guid> children,
            InventorySource source = InventorySource.Personal, int depth = 0, CancellationToken cancellationToken = default)
        {
            if (folderId == Guid.Empty)
            {
                throw new ArgumentException("A folder ID is required.", nameof(folderId));
            }

            return GetConnectedSession().FetchInventorySubsetAsync(folderId, children, source, depth, cancellationToken);
        }

        /// <summary>Reads items the inventory service reports as orphans (parent unknown to the service).</summary>
        public Task<IReadOnlyList<InventoryItem>> FetchOrphansAsync(CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().FetchInventoryOrphansAsync(cancellationToken);
        }

        /// <summary>
        /// Copies a Library folder into personal inventory through the LibraryAPIv3 AIS COPY route. Pass
        /// <paramref name="copySubfolders"/> false for the viewer's depth=0 outfit copy. Returns the new category id.
        /// </summary>
        public Task<Guid> CopyLibraryFolderAsync(Guid sourceId, Guid destinationId, bool copySubfolders = true, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(sourceId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(destinationId, Guid.Empty);
            return GetConnectedSession().CopyLibraryFolderAsync(sourceId, destinationId, copySubfolders, cancellationToken);
        }

        /// <summary>Reads a folder's links without requesting its ordinary children.</summary>
        public Task<InventoryContents> FetchLinksAsync(Guid folderId, InventorySource source = InventorySource.Personal, CancellationToken cancellationToken = default)
        {
            if (folderId == Guid.Empty)
            {
                throw new ArgumentException("A folder ID is required.", nameof(folderId));
            }

            return GetConnectedSession().FetchInventoryLinksAsync(folderId, source, cancellationToken);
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

        /// <summary>
        /// Copies one item embedded in a notecard into inventory through the CopyInventoryFromNotecard capability
        /// (llviewerinventory.cpp:1716-1765). A null object id falls back to the agent's region and a null destination
        /// folder lets the simulator choose it; callbackId is echoed by the resulting inventory notification.
        /// </summary>
        public Task CopyFromNotecardAsync(
            Guid notecardItemId,
            Guid embeddedItemId,
            Guid objectId = default,
            Guid destinationFolderId = default,
            int callbackId = 0,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(notecardItemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(embeddedItemId, Guid.Empty);
            return GetConnectedSession().CopyInventoryFromNotecardAsync(notecardItemId, embeddedItemId, objectId, destinationFolderId, callbackId, cancellationToken);
        }

        /// <summary>
        /// Uploads a JPEG2000 thumbnail through InventoryThumbnailUpload and returns the new asset id
        /// (llfloatersimplesnapshot.cpp:49-230). Pass taskId for a task-inventory item or isCategory for a folder;
        /// otherwise ordinary item_id semantics apply.
        /// </summary>
        public Task<Guid> UploadThumbnailAsync(Guid inventoryId, ReadOnlyMemory<byte> jpeg2000, Guid? taskId = null, bool isCategory = false, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(inventoryId, Guid.Empty);
            return GetConnectedSession().UploadThumbnailAsync(inventoryId, jpeg2000, taskId, isCategory, cancellationToken);
        }

        /// <summary>Renames an ordinary personal folder and returns its refreshed metadata. System and outfit folders are protected.</summary>
        public Task<InventoryFolder> RenameFolderAsync(Guid folderId, string name, CancellationToken cancellationToken = default)
        {
            if (folderId == Guid.Empty)
            {
                throw new ArgumentException("A folder ID is required.", nameof(folderId));
            }

            ValidateInventoryName(name);
            return RlvClient.Then(_client.Rlv.DemandRenameFolderAsync(folderId, cancellationToken), () => GetConnectedSession().RenameInventoryFolderAsync(folderId, name, cancellationToken));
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
        public Task<InventoryItem> CreateNotecardAsync(Guid folderId, string name, string description = "", CancellationToken cancellationToken = default, uint nextOwnerMask = 0x7FFFFFFF)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            ValidateInventoryCreationMetadata(name, description);
            return GetConnectedSession().CreatePersonalNotecardAsync(folderId, name, description, cancellationToken, nextOwnerMask);
        }

        /// <summary>Creates a personal LSL script once with full next-owner permissions, then confirms its metadata. It does not execute the script.</summary>
        public Task<InventoryItem> CreateScriptAsync(Guid folderId, string name, string description = "", CancellationToken cancellationToken = default, uint nextOwnerMask = 0x7FFFFFFF)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            ValidateInventoryCreationMetadata(name, description);
            return GetConnectedSession().CreatePersonalScriptAsync(folderId, name, description, cancellationToken, nextOwnerMask);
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

        /// <summary>
        /// Saves wearable asset text (the LLWearable text format) over an owned, modifiable clothing or body-part item and
        /// returns the new asset id after readback. A non-empty <paramref name="newName"/> also renames the item.
        /// </summary>
        public Task<Guid> SaveWearableAsync(Guid itemId, ReadOnlyMemory<byte> asset, string? newName = null, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            if (asset.IsEmpty)
            {
                throw new ArgumentException("The wearable asset is empty.", nameof(asset));
            }

            return GetConnectedSession().SavePersonalWearableAsync(itemId, asset, newName, cancellationToken);
        }

        /// <summary>
        /// Stores wearable asset text as a new item in <paramref name="folderId"/>, copying the source item's asset type and
        /// next-owner mask. The source item must be copyable.
        /// </summary>
        public Task<InventoryItem> SaveWearableAsAsync(
            Guid sourceItemId,
            Guid folderId,
            string name,
            string description,
            int wearableType,
            ReadOnlyMemory<byte> asset,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(sourceItemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            ArgumentException.ThrowIfNullOrEmpty(name);
            ArgumentNullException.ThrowIfNull(description);
            if (asset.IsEmpty)
            {
                throw new ArgumentException("The wearable asset is empty.", nameof(asset));
            }

            return GetConnectedSession().SavePersonalWearableAsAsync(sourceItemId, folderId, name, description, wearableType, asset, cancellationToken);
        }

        /// <summary>
        /// Creates a new wearable item from asset text (LLAgentWearables::createWearable). An empty <paramref name="folderId"/>
        /// uses the Body Parts or Clothing system folder; <paramref name="nextOwnerMask"/> defaults to the official
        /// "Wearables" default permissions (move, copy, modify, transfer).
        /// </summary>
        public Task<InventoryItem> CreateWearableAsync(
            Guid folderId,
            string name,
            string description,
            int wearableType,
            ReadOnlyMemory<byte> asset,
            uint nextOwnerMask = ClientSession.DefaultWearableNextOwnerMask,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            ArgumentNullException.ThrowIfNull(description);
            if (asset.IsEmpty)
            {
                throw new ArgumentException("The wearable asset is empty.", nameof(asset));
            }

            return GetConnectedSession().CreatePersonalWearableAsync(folderId, name, description, wearableType, asset, nextOwnerMask, cancellationToken);
        }

        /// <summary>Saves plain text without embedded inventory using the free personal notecard capability and asset-ID readback.</summary>
        public Task<Guid> SaveNotecardAsync(Guid itemId, string text, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            var asset = LibFopSLop.Protocol.NotecardCodec.Encode(text);
            return GetConnectedSession().SavePersonalNotecardAsync(itemId, asset, cancellationToken);
        }

        /// <summary>
        /// Uploads raw notecard asset bytes (Linden text with an optional LLEmbeddedItems block) to an owned personal
        /// notecard item, confirming the new asset id. Use this to store notecards that embed inventory items; the
        /// embedded blocks are preserved exactly.
        /// </summary>
        public Task<Guid> SaveNotecardAssetAsync(Guid itemId, byte[] asset, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(asset);
            return GetConnectedSession().SavePersonalNotecardAsync(itemId, asset, cancellationToken);
        }

        /// <summary>Reads an owned personal notecard's raw asset bytes, including its embedded-item block.</summary>
        public Task<byte[]> GetNotecardAssetAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return GetConnectedSession().GetPersonalNotecardAssetAsync(itemId, cancellationToken);
        }

        /// <summary>Creates an empty personal gesture item in a folder; save its entries with <see cref="SaveGestureAsync"/>.</summary>
        public Task<InventoryItem> CreateGestureAsync(Guid folderId, string name, string description = "", CancellationToken cancellationToken = default, uint nextOwnerMask = 0x7FFFFFFF)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            return GetConnectedSession().CreatePersonalGestureAsync(folderId, name, description, cancellationToken, nextOwnerMask);
        }
        /// <summary>Uploads raw gesture asset bytes to an owned personal gesture item (exact restore or external encoder).</summary>
        public async Task<Guid> SaveGestureAssetAsync(Guid itemId, byte[] asset, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(asset);
            try
            {
                return await GetConnectedSession().SavePersonalGestureAssetAsync(itemId, asset, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // After the save, so a refresh racing it cannot re-cache the old steps.
                _client.Gestures.Forget(itemId);
            }
        }
        /// <summary>Reads an owned personal gesture item's raw asset bytes, for format inspection or exact comparison.</summary>
        public async Task<(Guid AssetId, byte[] Asset)> GetGestureAssetAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return await GetConnectedSession().GetPersonalGestureAssetAsync(itemId, cancellationToken);
        }
        /// <summary>Reads an owned personal gesture item's entries and asset id.</summary>
        public async Task<(Guid AssetId, Protocol.GestureFile Gesture)> GetGestureAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return await GetConnectedSession().GetPersonalGestureAsync(itemId, cancellationToken);
        }

        /// <summary>Reads an owned personal gesture's item metadata, entries and asset id in one download.</summary>
        public async Task<(InventoryItem Item, Guid AssetId, Protocol.GestureFile Gesture)> GetGestureItemAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return await GetConnectedSession().GetPersonalGestureItemAsync(itemId, cancellationToken);
        }

        /// <summary>
        /// Creates a personal environment settings item (asset type 56, inventory type 25). The simulator assigns the
        /// default sky/water asset, so read it back before replacing it. <paramref name="settingsType"/> is the
        /// LLSettingsType (0 sky, 1 water, 2 day cycle) sent as the inventory subtype, as create_inventory_settings does
        /// (llviewerinventory.cpp:1283-1294); it becomes the item flags' low byte.
        /// </summary>
        public Task<InventoryItem> CreateSettingsAsync(Guid folderId, string name, string description = "", CancellationToken cancellationToken = default, byte settingsType = 0)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(settingsType, (byte)2);
            return GetConnectedSession().CreatePersonalSettingsAsync(folderId, name, description, cancellationToken, settingsType);
        }

        /// <summary>Uploads an environment settings map into an owned personal settings item through UpdateSettingsAgentInventory.</summary>
        public Task<Guid> SaveSettingsAsync(Guid itemId, Protocol.LlsdXml.Value settings, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(settings);
            return GetConnectedSession().SavePersonalSettingsAsync(itemId, settings, cancellationToken);
        }

        /// <summary>Uploads raw settings asset bytes (LLSD XML) for exact restores.</summary>
        public Task<Guid> SaveSettingsAssetAsync(Guid itemId, byte[] asset, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(asset);
            return GetConnectedSession().SavePersonalSettingsAssetAsync(itemId, asset, cancellationToken);
        }

        /// <summary>Reads an owned personal settings item and decodes its LLSD XML asset.</summary>
        public Task<PersonalSettings> GetSettingsAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return GetConnectedSession().GetPersonalSettingsAsync(itemId, cancellationToken);
        }

        /// <summary>Reads an owned personal settings item's raw asset bytes for exact comparison.</summary>
        public async Task<(Guid AssetId, byte[] Asset)> GetSettingsAssetAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            var read = await GetConnectedSession().GetPersonalSettingsAssetAsync(itemId, cancellationToken);
            return (read.AssetId, read.Asset);
        }
        /// <summary>
        /// Creates an empty personal material item (asset type 57, inventory type 26) in a folder. The viewer creates the
        /// item first and uploads the material into it afterwards.
        /// </summary>
        public Task<InventoryItem> CreateMaterialAsync(Guid folderId, string name, string description = "", CancellationToken cancellationToken = default, uint nextOwnerMask = 0x7FFFFFFF)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            return GetConnectedSession().CreatePersonalMaterialAsync(folderId, name, description, cancellationToken, nextOwnerMask);
        }

        /// <summary>Whether the region stores materials. False while not in a region.</summary>
        public bool CanSaveMaterials => _client.GetConnectedSessionOrNull()?.CanSaveMaterials() ?? false;

        /// <summary>Uploads a material asset into an owned personal material item through UpdateMaterialAgentInventory.</summary>
        public Task<Guid> SaveMaterialAsync(Guid itemId, MaterialAsset material, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(material);
            return GetConnectedSession().SavePersonalMaterialAsync(itemId, material, cancellationToken);
        }

        /// <summary>Uploads raw material asset bytes (the binary LLSD wrapper) for exact restores.</summary>
        public Task<Guid> SaveMaterialAssetAsync(Guid itemId, byte[] asset, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(asset);
            return GetConnectedSession().SavePersonalMaterialAssetAsync(itemId, asset, cancellationToken);
        }

        /// <summary>Reads an owned personal material item and decodes its asset through the ViewerAsset capability.</summary>
        public Task<PersonalMaterial> GetMaterialAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return GetConnectedSession().GetPersonalMaterialAsync(itemId, cancellationToken);
        }

        /// <summary>Reads an owned personal material item's raw asset bytes for format inspection or exact comparison.</summary>
        public async Task<(Guid AssetId, byte[] Asset)> GetMaterialAssetAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            var read = await GetConnectedSession().GetPersonalMaterialAssetAsync(itemId, cancellationToken);
            return (read.AssetId, read.Asset);
        }
        /// <summary>
        /// Replaces an owned personal gesture item's entries through UpdateGestureAgentInventory and confirms the new asset
        /// id by reading the item back. Save the previous entries first if the change should be reversible.
        /// </summary>
        public async Task<Guid> SaveGestureAsync(Guid itemId, Protocol.GestureFile gesture, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(gesture);
            try
            {
                return await GetConnectedSession().SavePersonalGestureAsync(itemId, gesture, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _client.Gestures.Forget(itemId);
            }
        }
        /// <summary>Updates owned copyable modifiable personal LSL source. Reports the uploader's compile answer; read the source back to confirm storage.</summary>
        public Task<PersonalScriptCompilationResult> UploadScriptAsync(Guid itemId, string source, CancellationToken cancellationToken = default)
        {
            return UploadScriptAsync(itemId, source, "mono", cancellationToken);
        }

        /// <summary>Updates personal LSL source with the editor's compile target (lsl2, mono, luau or lsl-luau).</summary>
        public Task<PersonalScriptCompilationResult> UploadScriptAsync(Guid itemId, string source, string target, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentException.ThrowIfNullOrWhiteSpace(target);
            var bytes = ScriptSourceEncoding.Encode(source);
            return _client.GetConnectedSession().UploadPersonalScriptSourceAsync(itemId, bytes, target, cancellationToken);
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
            return RlvClient.Then(_client.Rlv.DemandMoveFolderAsync(folderId, parentId, cancellationToken), () => GetConnectedSession().MoveInventoryFoldersAsync([(folderId, parentId)], stamp, cancellationToken));
        }

        /// <summary>Purges a folder inside Trash, with its contents, and confirms the parent no longer lists it.</summary>
        public Task DeleteTrashedFolderAsync(Guid folderId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            return GetConnectedSession().DeleteTrashedInventoryFolderAsync(folderId, cancellationToken);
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

        /// <summary>Creates an arbitrary asset/inventory type pair, optionally with a transaction id, next-owner mask and inventory subtype.</summary>
        public Task<InventoryItem> CreateItemAsync(
            Guid folderId,
            string name,
            string description,
            byte assetType,
            byte inventoryType,
            Guid? transactionId = null,
            uint nextOwnerMask = 0x7FFFFFFF,
            byte inventorySubtype = 0,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(name);
            ArgumentNullException.ThrowIfNull(description);
            return GetConnectedSession().CreateGenericInventoryItemAsync(folderId, name, description, assetType, inventoryType, transactionId, nextOwnerMask, inventorySubtype, cancellationToken);
        }

        /// <summary>Copies a base item into ordinary personal inventory and returns the new item after simulator and AIS confirmation.</summary>
        public Task<InventoryItem> CopyItemAsync(Guid itemId, Guid destinationFolderId, InventorySource source = InventorySource.Personal, CancellationToken cancellationToken = default)
        {
            return RlvClient.Then(_client.Rlv.DemandMoveItemsAsync([(itemId, destinationFolderId)], cancellationToken), () => GetConnectedSession().CopyInventoryItemAsync(itemId, destinationFolderId, source, cancellationToken));
        }

        /// <summary>Copies a base item with a caller-supplied NewName, matching the viewer's rename-on-copy.</summary>
        public Task<InventoryItem> CopyItemAsync(Guid itemId, Guid destinationFolderId, InventorySource source, string newName, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(destinationFolderId, Guid.Empty);
            ArgumentException.ThrowIfNullOrWhiteSpace(newName);
            return RlvClient.Then(_client.Rlv.DemandMoveItemsAsync([(itemId, destinationFolderId)], cancellationToken), () => GetConnectedSession().CopyInventoryItemAsync(itemId, destinationFolderId, source, newName, cancellationToken));
        }

        /// <summary>Moves a personal base item and verifies its updated parent. Can restore a trashed item into ordinary personal inventory.</summary>
        public Task<InventoryItem> MoveItemAsync(Guid itemId, Guid destinationFolderId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(destinationFolderId, Guid.Empty);
            return RlvClient.Then(_client.Rlv.DemandMoveItemsAsync([(itemId, destinationFolderId)], cancellationToken), () => GetConnectedSession().MoveInventoryItemAsync(itemId, destinationFolderId, cancellationToken));
        }

        /// <summary>
        /// Sends one batched MoveInventoryItem with optional per-row renames. The simulator echoes accepted rows as
        /// InventoryItemsMovedEvent; use MoveItemAsync when an AIS parent read-back is required.
        /// </summary>
        public Task MoveItemsAsync(IReadOnlyList<InventoryMovedItem> moves, bool stamp = false, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(moves);
            return RlvClient.Then(_client.Rlv.DemandMoveItemsAsync(moves.Select(move => (move.ItemId, move.FolderId)).ToList(), cancellationToken), () => GetConnectedSession().MoveInventoryItemsAsync(moves, stamp, cancellationToken));
        }

        /// <summary>Moves a personal base item into Trash without deleting the item or links to it.</summary>
        public Task<InventoryItem> TrashItemAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return RlvClient.Then(_client.Rlv.DemandMoveItemsAsync([(itemId, Guid.Empty)], cancellationToken), () => GetConnectedSession().MoveInventoryItemAsync(itemId, null, cancellationToken));
        }

        /// <summary>Permanently deletes all contents of personal Trash, including pre-existing items and subfolders.</summary>
        public Task PurgeTrashAsync(CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().PurgeInventoryTrashAsync(cancellationToken);
        }

        /// <summary>Permanently deletes all contents of personal Lost And Found, including subfolders.</summary>
        public Task PurgeLostAndFoundAsync(CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().PurgeInventoryLostAndFoundAsync(cancellationToken);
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

            if (name is not null)
            {
                // A renamed gesture's parsed copy carries the old name.
                _client.Gestures.Forget(itemId);
            }

            return GetConnectedSession().UpdateInventoryItemMetadataAsync(itemId, name, description, cancellationToken);
        }

        /// <summary>
        /// Updates a personal item's name, description, and/or owner, next-owner, group and everyone masks in one AIS
        /// PATCH and returns the properties read back from the service. Null leaves a field unchanged.
        /// </summary>
        public Task<InventoryItemDetails> UpdateItemPropertiesAsync(
            Guid itemId,
            string? name = null,
            string? description = null,
            uint? ownerMask = null,
            uint? nextOwnerMask = null,
            CancellationToken cancellationToken = default,
            uint? groupMask = null,
            uint? everyoneMask = null)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            if (name is null && description is null && ownerMask is null && nextOwnerMask is null && groupMask is null && everyoneMask is null)
            {
                throw new ArgumentException("Supply a name, description or permission mask.");
            }

            if (name is not null)
            {
                ValidateInventoryName(name);
            }

            if (description is not null && (description.Length > 127 || description.Any(character => character is < ' ' or > '~' or '|')))
            {
                throw new ArgumentException("Use a description of up to 127 printable ASCII characters, without pipes.", nameof(description));
            }

            if (name is not null)
            {
                _client.Gestures.Forget(itemId);
            }

            return GetConnectedSession().UpdateInventoryItemPropertiesAsync(itemId, name, description, ownerMask, nextOwnerMask, cancellationToken, groupMask, everyoneMask);
        }

        /// <summary>
        /// Sets an item or link thumbnail through the AIS item PATCH and returns the read-back metadata. Pass null to
        /// clear it, matching the viewer's empty thumbnail map (llfloaterchangeitemthumbnail.cpp:1088-1106).
        /// </summary>
        public Task<InventoryObjectMetadata> UpdateObjectThumbnailAsync(Guid objectId, Guid? thumbnailAssetId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            if (thumbnailAssetId == Guid.Empty)
            {
                throw new ArgumentException("Pass null to clear the thumbnail.", nameof(thumbnailAssetId));
            }

            return GetConnectedSession().UpdateInventoryObjectThumbnailAsync(objectId, thumbnailAssetId, cancellationToken);
        }

        /// <summary>
        /// Toggles an item or link favorite through the AIS item PATCH and returns the read-back metadata
        /// (llinventoryfunctions.cpp:2505-2526).
        /// </summary>
        public Task<InventoryObjectMetadata> UpdateObjectFavoriteAsync(Guid objectId, bool favorite, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return GetConnectedSession().UpdateInventoryObjectFavoriteAsync(objectId, favorite, cancellationToken);
        }

        /// <summary>Sets a personal folder thumbnail through the AIS category PATCH; null clears it.</summary>
        public Task<InventoryFolder> UpdateFolderThumbnailAsync(Guid folderId, Guid? thumbnailAssetId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            if (thumbnailAssetId == Guid.Empty)
            {
                throw new ArgumentException("Pass null to clear the thumbnail.", nameof(thumbnailAssetId));
            }

            return GetConnectedSession().UpdateInventoryFolderThumbnailAsync(folderId, thumbnailAssetId, cancellationToken);
        }

        /// <summary>Toggles a personal folder favorite through the AIS category PATCH (llinventoryfunctions.cpp:2505-2526).</summary>
        public Task<InventoryFolder> UpdateFolderFavoriteAsync(Guid folderId, bool favorite, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            return GetConnectedSession().UpdateInventoryFolderFavoriteAsync(folderId, favorite, cancellationToken);
        }

        /// <summary>Creates a link to a linkable personal item, not a folder or another link, and returns the link read back from AIS.</summary>
        /// <remarks>Both folders must be in ordinary personal inventory. After an ambiguous failure, fetch the destination before retrying; duplicate links can be created.</remarks>
        public Task<InventoryLink> CreateItemLinkAsync(Guid destinationFolderId, Guid targetItemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(destinationFolderId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(targetItemId, Guid.Empty);

            return RlvClient.Then(_client.Rlv.DemandMoveItemsAsync([(targetItemId, destinationFolderId)], cancellationToken), () => GetConnectedSession().CreateInventoryItemLinkAsync(destinationFolderId, targetItemId, cancellationToken));
        }

        /// <summary>Creates a link row that points at another personal inventory folder and returns the link read back from AIS.</summary>
        /// <remarks>The target folder and the destination must both live in ordinary personal inventory. A folder cannot link to itself.</remarks>
        public Task<InventoryLink> CreateFolderLinkAsync(Guid destinationFolderId, Guid targetFolderId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(destinationFolderId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(targetFolderId, Guid.Empty);

            return GetConnectedSession().CreateInventoryFolderLinkAsync(destinationFolderId, targetFolderId, cancellationToken);
        }

        /// <summary>Removes an item link, never its target, from an ordinary personal folder and verifies that the link is no longer listed there.</summary>
        /// <remarks>Pass the link's own ID and its current folder ID. Avoid concurrent moves or edits of the link while removing it.</remarks>
        public Task RemoveItemLinkAsync(Guid folderId, Guid linkId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(linkId, Guid.Empty);

            return RlvClient.Then(_client.Rlv.DemandRemoveFromFolderAsync(folderId, cancellationToken), () => GetConnectedSession().RemoveInventoryItemLinkAsync(folderId, linkId, cancellationToken));
        }

        /// <summary>Removes a folder link, never the linked folder, from an ordinary personal folder and verifies removal.</summary>
        public Task RemoveFolderLinkAsync(Guid folderId, Guid linkId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(linkId, Guid.Empty);

            return RlvClient.Then(_client.Rlv.DemandRemoveFromFolderAsync(folderId, cancellationToken), () => GetConnectedSession().RemoveInventoryFolderLinkAsync(folderId, linkId, cancellationToken));
        }

        /// <summary>
        /// Queues an offer of a personal folder with its giveable descendants (at most 42 entries); worn items in
        /// <paramref name="wornItemIds"/> are left out. Returns the submitted transaction ID.
        /// </summary>
        public Task<Guid> OfferFolderAsync(Guid recipient, Guid folderId, IReadOnlyCollection<Guid>? wornItemIds = null, CancellationToken cancellationToken = default) =>
            OfferFolderAsync(recipient, folderId, wornItemIds, giveAway: false, cancellationToken);

        /// <inheritdoc cref="OfferFolderAsync(Guid, Guid, IReadOnlyCollection{Guid}?, CancellationToken)"/>
        /// <param name="giveAway">Whether items that cannot be copied may go too; they leave this inventory (see <see cref="InventoryGifts"/>).</param>
        public Task<Guid> OfferFolderAsync(Guid recipient, Guid folderId, IReadOnlyCollection<Guid>? wornItemIds, bool giveAway, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(recipient, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            _client.Rlv.DemandShare(recipient);
            return GetConnectedSession().OfferInventoryFolderAsync(recipient, folderId, wornItemIds, giveAway, cancellationToken);
        }

        /// <summary>Queues an offer of a copyable, transferable personal item. Returns the submitted transaction ID.</summary>
        public Task<Guid> OfferItemAsync(Guid recipient, Guid itemId, CancellationToken cancellationToken = default) =>
            OfferItemAsync(recipient, itemId, giveAway: false, cancellationToken);

        /// <inheritdoc cref="OfferItemAsync(Guid, Guid, CancellationToken)"/>
        /// <param name="giveAway">Whether an item that cannot be copied may go; it leaves this inventory.</param>
        public Task<Guid> OfferItemAsync(Guid recipient, Guid itemId, bool giveAway, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(recipient, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            _client.Rlv.DemandShare(recipient);
            return GetConnectedSession().OfferInventoryItemAsync(recipient, itemId, giveAway, cancellationToken);
        }

        /// <summary>
        /// The system folder things of this asset type go to (LLInventoryModel::findCategoryUUIDForType with
        /// assetTypeToFolderType, llimprocessing.cpp:776,941), or the inventory's top folder for folders and types without one.
        /// Null before the inventory is known.
        /// </summary>
        public InventoryFolder? FindFolderForType(int assetType)
        {
            if (GetSkeleton() is not { } inventory)
            {
                return null;
            }

            var typed = inventory.Folders
                .Where(folder => folder.ParentId == inventory.RootId && folder.PreferredType == assetType && assetType >= 0)
                .MinBy(static folder => folder.Id.ToString("N"), StringComparer.Ordinal);
            return typed ?? inventory.Folders.FirstOrDefault(folder => folder.Id == inventory.RootId);
        }

        /// <summary>Handles a pending offer. Supply an ordinary personal inventory destination to accept, or null to decline.</summary>
        /// <remarks>Resident offers already identify delivered copies: acceptance verifies their destination and decline moves only that copy to Trash.
        /// Object/group responses are reliable submissions, not proof of delivery. Resident handling does not send legacy accept/decline IMs.</remarks>
        /// <remarks>With RLV on, an accepted object offer of a folder named <c>#RLV/~name</c> goes under <c>#RLV</c> instead (see <see cref="RlvClient"/>).</remarks>
        public async Task RespondToOfferAsync(Guid transactionId, Guid? destinationFolderId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(transactionId, Guid.Empty);
            var session = GetConnectedSession();
            var giveToRlv = await _client.Rlv.PrepareOfferResponseAsync(session, transactionId, destinationFolderId, cancellationToken).ConfigureAwait(false);
            await session.RespondToInventoryOfferAsync(transactionId, giveToRlv?.Destination ?? destinationFolderId, cancellationToken).ConfigureAwait(false);
            if (giveToRlv is not null)
            {
                _client.Rlv.CompleteOfferResponse(session, giveToRlv);
            }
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

        /// <summary>
        /// Fetches one byte range through ViewerAsset. A server that ignores Range answers with the whole
        /// asset (<see cref="Protocol.Http.ViewerAssetRange.Partial"/> is false).
        /// </summary>
        public Task<Protocol.Http.ViewerAssetRange> GetAssetRangeAsync(
            Guid assetId,
            Protocol.Http.ViewerAssetType type,
            long offset,
            int length,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(assetId, Guid.Empty);
            return GetConnectedSession().GetViewerAssetRangeAsync(type, assetId, offset, length, cancellationToken);
        }

        /// <summary>Reads the full-asset disk cache without downloading; null when the asset is not cached.</summary>
        public Task<byte[]?> TryGetCachedAssetAsync(
            Protocol.Http.ViewerAssetType type,
            Guid assetId,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(assetId, Guid.Empty);
            return GetConnectedSession().TryGetCachedViewerAssetAsync(type, assetId, cancellationToken);
        }

        /// <summary>Stores a full asset returned by a Range request that the server answered with 200.</summary>
        public Task StoreCachedAssetAsync(
            Protocol.Http.ViewerAssetType type,
            Guid assetId,
            byte[] bytes,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(assetId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(bytes);
            return GetConnectedSession().StoreViewerAssetAsync(type, assetId, bytes, cancellationToken);
        }

        /// <summary>
        /// Downloads a server-baked avatar texture from the login's agent-appearance service. Part names are the
        /// viewer's baked texture slots: head, upper, lower, eyes, skirt, hair.
        /// </summary>
        public Task<byte[]> GetAvatarBakedTextureAsync(
            Guid avatarId,
            string textureName,
            Guid textureId,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(avatarId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(textureId, Guid.Empty);
            ArgumentException.ThrowIfNullOrWhiteSpace(textureName);
            return GetConnectedSession().GetAvatarBakedTextureAsync(avatarId, textureName, textureId, cancellationToken);
        }

        /// <summary>
        /// Reads an item's asset bytes, preferring ViewerAsset and falling back to the authorized
        /// transfer path for an owned personal item. Library items use ViewerAsset only.
        /// </summary>
        public Task<byte[]> GetInventoryAssetAsync(
            Guid itemId,
            InventorySource source,
            ViewerAssetType type,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return GetConnectedSession().GetInventoryAssetAsync(itemId, source, type, cancellationToken);
        }

        /// <summary>
        /// Reads a texture through ViewerAsset and falls back to the public Second Life asset CDN by
        /// UUID when the region does not grant ViewerAsset. The CDN path is read-only public asset data.
        /// </summary>
        public Task<byte[]> GetTextureAsync(Guid textureId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(textureId, Guid.Empty);
            return GetAssetWithCdnFallbackAsync(textureId, ViewerAssetType.Texture, "texture_id", cancellationToken);
        }

        /// <summary>
        /// Reads a sound through ViewerAsset and falls back to the public Second Life asset CDN by
        /// UUID when the region does not grant ViewerAsset. The CDN path is read-only public asset data.
        /// </summary>
        public Task<byte[]> GetSoundAsync(Guid soundId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(soundId, Guid.Empty);
            return GetAssetWithCdnFallbackAsync(soundId, ViewerAssetType.Sound, "sound_id", cancellationToken);
        }

        /// <summary>
        /// Reads an animation through ViewerAsset and falls back to the public Second Life asset CDN by UUID.
        /// The default stand/walk animations are served from this CDN when the region asset capability does not
        /// return them; requested media is read-only public asset data.
        /// </summary>
        public Task<byte[]> GetAnimationAsync(Guid animationId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(animationId, Guid.Empty);
            return GetAssetWithCdnFallbackAsync(animationId, ViewerAssetType.Animation, "animatn_id", cancellationToken);
        }

        private Task<byte[]> GetAssetWithCdnFallbackAsync(Guid assetId, ViewerAssetType type, string queryName, CancellationToken cancellationToken)
        {
            return _client.GetCachedAssetAsync(type, assetId, async token =>
            {
                try
                {
                    return await GetConnectedSession().DownloadViewerAssetAsync(type, assetId, token).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is GridException or HttpRequestException or InvalidOperationException)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(45));
                    var url = $"{TextureCdnBaseUrl}?{queryName}={assetId:D}";
                    return await s_textureCdn.GetByteArrayAsync(url, timeout.Token).ConfigureAwait(false);
                }
            }, cancellationToken);
        }

        private static HttpClient CreateTextureCdnClient()
        {
            var handler = new SocketsHttpHandler
            {
                Proxy = NetworkProxy.Web,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                MaxConnectionsPerServer = 16,
                EnableMultipleHttp2Connections = true,
                PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            };
            var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(45),
                DefaultRequestVersion = HttpVersion.Version20,
                DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("LibFopSLop/1.0");
            return client;
        }
        public Task<InventoryItem> FetchItemAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return GetConnectedSession().FetchInventoryItemAsync(itemId, cancellationToken);
        }
    }
}
