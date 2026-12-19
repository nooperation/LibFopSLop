using System.Text;
using LibFopSLop.Protocol;

namespace LibFopSLop.Client
{
    /// <summary>Raised after a wearable save rebinds an existing item to a new asset.</summary>
    public sealed record PersonalWearableSavedEvent(Guid ItemId, Guid AssetId) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private const byte ClothingAssetType = 5;
        private const byte BodyPartAssetType = 13;
        private const uint PermissionModify = 0x4000;
        private const uint PermissionCopy = 0x8000;
        private const int MaximumWearableNameBytes = 63;
        private readonly SemaphoreSlim _wearableGate = new(1, 1);

        /// <summary>
        /// Saves edited wearable asset text over an owned, modifiable wearable item, as LLAgentWearables::saveWearable does
        /// (llagentwearables.cpp:310-370): the asset is stored through the legacy asset system
        /// (LLViewerWearable::saveNewAsset, llviewerwearable.cpp:510-559) and the item is updated with the upload's
        /// transaction id as hash_id (update_inventory_item, llviewerinventory.cpp:1455-1481), renaming it when a new name
        /// is given. The new asset id is confirmed by reading the item back.
        /// </summary>
        public async Task<Guid> SavePersonalWearableAsync(Guid itemId, ReadOnlyMemory<byte> asset, string? newName, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = stop.Token;
            await _wearableGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var before = await FetchInventoryItemAsync(itemId, ct).ConfigureAwait(false);
                var assetType = WearableAssetType(before);
                if (before.OwnerMask is { } ownerMask && (ownerMask & PermissionModify) == 0)
                {
                    throw new InvalidOperationException("WearableNotModifiable");
                }

                var (assetId, transactionId) = await UploadLegacyInventoryAssetAsync(assetType, asset, ct).ConfigureAwait(false);
                var updates = new Dictionary<string, LlsdXml.Value>
                {
                    ["hash_id"] = new LlsdXml.Scalar<Guid>(transactionId),
                };
                if (string.IsNullOrEmpty(newName) == false && string.Equals(newName, before.Name, StringComparison.Ordinal) == false)
                {
                    updates["name"] = new LlsdXml.Scalar<string>(TruncateInventoryName(newName));
                }

                var patch = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(updates)));
                await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Patch, ct, patch, LlsdXml.MediaType, $"item/{itemId:D}").ConfigureAwait(false);
                var after = await FetchInventoryItemAsync(itemId, ct).ConfigureAwait(false);
                if (after.AssetId is { } readBack && readBack != assetId)
                {
                    throw new InvalidOperationException("WearableSaveReadbackMismatch");
                }

                _events.TryWrite(new PersonalWearableSavedEvent(itemId, assetId));
                return assetId;
            }
            finally
            {
                _wearableGate.Release();
            }
        }

        /// <summary>
        /// Stores edited wearable asset text as a new inventory item, as LLAgentWearables::saveWearableAs does
        /// (llagentwearables.cpp:372-430): the source item must be copyable, the asset is stored through the legacy asset
        /// system and a wearable item (IT_WEARABLE, subtype = wearable type) is created from the upload's transaction id
        /// in the given folder (create_inventory_wearable via addWearableToAgentInventory, llagentwearables.cpp:877-892).
        /// </summary>
        public async Task<InventoryItem> SavePersonalWearableAsAsync(
            Guid sourceItemId,
            Guid folderId,
            string name,
            string description,
            int wearableType,
            ReadOnlyMemory<byte> asset,
            CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(wearableType, 0);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(wearableType, 16);
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = stop.Token;
            await _wearableGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var source = await FetchInventoryItemAsync(sourceItemId, ct).ConfigureAwait(false);
                var assetType = WearableAssetType(source);
                if (source.OwnerMask is { } ownerMask && (ownerMask & PermissionCopy) == 0)
                {
                    throw new InvalidOperationException("WearableNotCopyable");
                }

                var (assetId, transactionId) = await UploadLegacyInventoryAssetAsync(assetType, asset, ct).ConfigureAwait(false);
                var item = await CreatePersonalInventoryItemAsync(
                    folderId,
                    TruncateInventoryName(name),
                    description,
                    assetType,
                    (byte)WearableInventoryType,
                    ct,
                    readContent: false,
                    transactionId,
                    source.NextOwnerMask ?? 0x7FFFFFFF,
                    (byte)wearableType).ConfigureAwait(false);
                var created = await FetchInventoryItemAsync(item.Id, ct).ConfigureAwait(false);
                if (created.AssetId is { } readBack && readBack != assetId)
                {
                    throw new InvalidOperationException("WearableSaveAsReadbackMismatch");
                }

                return created;
            }
            finally
            {
                _wearableGate.Release();
            }
        }

        /// <summary>
        /// LLFloaterPerms::getNextOwnerPerms("Wearables") with the official settings.xml defaults (WearablesNextOwnerCopy 0,
        /// WearablesNextOwnerModify 0, WearablesNextOwnerTransfer 1): PERM_MOVE | PERM_TRANSFER. Viewers pass the user's
        /// own default instead (<see cref="PermissionDefaults"/>).
        /// </summary>
        public const uint DefaultWearableNextOwnerMask = 0x80000 | 0x2000;

        /// <summary>
        /// Creates a new wearable from asset text, as LLAgentWearables::createWearable does (llagentwearables.cpp:1573-1621):
        /// the asset is stored through the legacy asset system and an IT_WEARABLE item (subtype = wearable type) is created
        /// from the upload's transaction id. An empty <paramref name="folderId"/> picks the system folder for the asset type
        /// (Body Parts for types 0-3, Clothing otherwise; LLFolderType::assetTypeToFolderType). Returns the read-back item.
        /// </summary>
        public async Task<InventoryItem> CreatePersonalWearableAsync(
            Guid folderId,
            string name,
            string description,
            int wearableType,
            ReadOnlyMemory<byte> asset,
            uint nextOwnerMask,
            CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(wearableType, 0);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(wearableType, 16);
            var assetType = wearableType <= 3 ? BodyPartAssetType : ClothingAssetType;
            if (folderId == Guid.Empty)
            {
                folderId = _login?.Inventory?.Folders.FirstOrDefault(folder => folder.PreferredType == assetType)?.Id
                    ?? throw new InvalidOperationException("WearableFolderUnavailable");
            }

            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = stop.Token;
            await _wearableGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var (assetId, transactionId) = await UploadLegacyInventoryAssetAsync(assetType, asset, ct).ConfigureAwait(false);
                var item = await CreatePersonalInventoryItemAsync(
                    folderId,
                    TruncateInventoryName(name),
                    description,
                    assetType,
                    (byte)WearableInventoryType,
                    ct,
                    readContent: false,
                    transactionId,
                    nextOwnerMask,
                    (byte)wearableType).ConfigureAwait(false);
                var created = await FetchInventoryItemAsync(item.Id, ct).ConfigureAwait(false);
                if (created.AssetId is { } readBack && readBack != assetId)
                {
                    throw new InvalidOperationException("WearableCreateReadbackMismatch");
                }

                return created;
            }
            finally
            {
                _wearableGate.Release();
            }
        }

        private static byte WearableAssetType(InventoryItem item)
        {
            return item.AssetType switch
            {
                ClothingAssetType => ClothingAssetType,
                BodyPartAssetType => BodyPartAssetType,
                _ => throw new InvalidOperationException("ItemIsNotAWearable"),
            };
        }

        // DB_INV_ITEM_NAME_STR_LEN (63 bytes) bounds item names; truncate on a UTF-8 character boundary.
        private static string TruncateInventoryName(string name)
        {
            if (Encoding.UTF8.GetByteCount(name) <= MaximumWearableNameBytes)
            {
                return name;
            }

            var length = name.Length;
            while (length > 0 && Encoding.UTF8.GetByteCount(name.AsSpan(0, length)) > MaximumWearableNameBytes)
            {
                length--;
                if (length > 0 && char.IsLowSurrogate(name[length]))
                {
                    length--;
                }
            }

            return name[..length];
        }
    }
}
