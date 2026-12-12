using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>A world gesture item and the asset it currently points at.</summary>
    public sealed record ObjectGestureAsset(Guid ObjectId, Guid ItemId, Guid AssetId, GestureFile Gesture);

    /// <summary>A world material item and the asset it currently points at.</summary>
    public sealed record ObjectMaterialAsset(Guid ObjectId, Guid ItemId, Guid AssetId, MaterialAsset Material);

    /// <summary>A world settings item and the asset it currently points at.</summary>
    public sealed record ObjectSettingsAsset(Guid ObjectId, Guid ItemId, Guid AssetId, string SettingsType, LlsdXml.Value Settings);

    internal sealed partial class ClientSession
    {
        private const byte TaskGestureInventoryType = 20;
        private const byte NotecardAssetType = 7;
        private const byte TaskNotecardInventoryType = 7;
        private const byte TaskMaterialInventoryType = 26;
        private const byte TaskSettingsInventoryType = 25;

        /// <summary>
        /// Creates a gesture item inside an owned world root through CreateTaskInventoryItem, the generic capability the
        /// viewer uses to add task items (llpanelcontents.cpp:320-355). The item has no asset until it is saved.
        /// </summary>
        public Task<ObjectInventoryItem> CreateObjectGestureAsync(Guid objectId, string name, string description, CancellationToken token)
        {
            return CreateObjectSpecialItemAsync(objectId, GestureAssetType, TaskGestureInventoryType, name, description, "ObjectGestureCreation", token);
        }

        /// <summary>Creates an empty task notecard through CreateTaskInventoryItem; the editor fills the asset later.</summary>
        public Task<ObjectInventoryItem> CreateObjectNotecardAsync(Guid objectId, string name, string description, CancellationToken token)
        {
            return CreateObjectSpecialItemAsync(objectId, NotecardAssetType, TaskNotecardInventoryType, name, description, "ObjectNotecardCreation", token);
        }

        /// <summary>Creates a material item inside an owned world root through CreateTaskInventoryItem.</summary>
        public Task<ObjectInventoryItem> CreateObjectMaterialAsync(Guid objectId, string name, string description, CancellationToken token)
        {
            return CreateObjectSpecialItemAsync(objectId, MaterialAssetType, TaskMaterialInventoryType, name, description, "ObjectMaterialCreation", token);
        }

        /// <summary>Creates a settings item inside an owned world root through CreateTaskInventoryItem.</summary>
        public Task<ObjectInventoryItem> CreateObjectSettingsAsync(Guid objectId, string name, string description, CancellationToken token)
        {
            return CreateObjectSpecialItemAsync(objectId, SettingsAssetType, TaskSettingsInventoryType, name, description, "ObjectSettingsCreation", token);
        }

        public Task<Guid> SaveObjectGestureAsync(Guid objectId, Guid itemId, GestureFile gesture, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(gesture);
            return SaveObjectSpecialAssetAsync(objectId, itemId, GestureAssetType, TaskGestureInventoryType, GestureCodec.Encode(gesture),
                (grants, asset, ct) => _services.CapabilitiesHttp!.UploadGestureTaskAsync(grants, objectId, itemId, asset, ct), token,
                requireBothGestureCapabilities: true, legacyFallbackAssetType: GestureAssetType);
        }

        public Task<Guid> SaveObjectMaterialAsync(Guid objectId, Guid itemId, MaterialAsset material, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(material);
            return SaveObjectSpecialAssetAsync(objectId, itemId, MaterialAssetType, TaskMaterialInventoryType, MaterialCodec.Encode(material),
                (grants, asset, ct) => _services.CapabilitiesHttp!.UploadMaterialTaskAsync(grants, objectId, itemId, asset, ct), token,
                requireBothMaterialCapabilities: true);
        }

        public Task<Guid> SaveObjectSettingsAsync(Guid objectId, Guid itemId, LlsdXml.Value settings, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(settings);
            return SaveObjectSpecialAssetAsync(objectId, itemId, SettingsAssetType, TaskSettingsInventoryType, SettingsCodec.Encode(settings),
                (grants, asset, ct) => _services.CapabilitiesHttp!.UploadTaskSettingsAsync(grants, objectId, itemId, asset, ct), token,
                requireSettingsInventory: true);
        }

        public async Task<ObjectGestureAsset> GetObjectGestureAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            var read = await ReadObjectSpecialAssetAsync(
                objectId,
                itemId,
                GestureAssetType,
                TaskGestureInventoryType,
                GestureCodec.MaximumAssetBytes,
                "AbortTaskGestureDownload",
                token).ConfigureAwait(false);
            return new ObjectGestureAsset(objectId, itemId, read.AssetId, GestureCodec.Decode(read.Asset));
        }

        public async Task<ObjectMaterialAsset> GetObjectMaterialAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            var read = await ReadObjectSpecialAssetAsync(
                objectId,
                itemId,
                MaterialAssetType,
                TaskMaterialInventoryType,
                MaterialCodec.MaximumAssetBytes,
                "AbortTaskMaterialDownload",
                token).ConfigureAwait(false);
            return new ObjectMaterialAsset(objectId, itemId, read.AssetId, MaterialCodec.Decode(read.Asset));
        }

        public async Task<ObjectSettingsAsset> GetObjectSettingsAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            var read = await ReadObjectSpecialAssetAsync(
                objectId,
                itemId,
                SettingsAssetType,
                TaskSettingsInventoryType,
                SettingsCodec.MaximumAssetBytes,
                "AbortTaskSettingsDownload",
                token).ConfigureAwait(false);
            var settings = SettingsCodec.Decode(read.Asset);
            return new ObjectSettingsAsset(objectId, itemId, read.AssetId, SettingsCodec.ReadType(settings)!, settings);
        }

        /// <summary>
        /// Creates a world gesture item by copying a personal gesture into the object, which is the viewer's path for every
        /// task item type except scripts and notecards (llpanelcontents.cpp only exposes buttons for those two).
        /// </summary>
        public Task<ObjectInventoryItem> InsertPersonalGestureAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            return InsertPersonalSpecialItemAsync(objectId, itemId, GestureAssetType, TaskGestureInventoryType, GestureCodec.MaximumAssetBytes, "AbortPersonalGestureInsert", "PersonalGesture", token);
        }

        /// <summary>Creates a world material item by copying a personal material into the object.</summary>
        public Task<ObjectInventoryItem> InsertPersonalMaterialAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            return InsertPersonalSpecialItemAsync(
                objectId,
                itemId,
                MaterialAssetType,
                TaskMaterialInventoryType,
                MaterialCodec.MaximumAssetBytes,
                "AbortPersonalMaterialInsert",
                "PersonalMaterial",
                token);
        }

        /// <summary>Creates a world settings item by copying a personal settings item into the object.</summary>
        public Task<ObjectInventoryItem> InsertPersonalSettingsAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            return InsertPersonalSpecialItemAsync(
                objectId,
                itemId,
                SettingsAssetType,
                TaskSettingsInventoryType,
                SettingsCodec.MaximumAssetBytes,
                "AbortPersonalSettingsInsert",
                "PersonalSettings",
                token);
        }

        private Task<ObjectInventoryItem> InsertPersonalSpecialItemAsync(
            Guid objectId,
            Guid itemId,
            byte assetType,
            byte inventoryType,
            int maximumBytes,
            string abortCode,
            string prefix,
            CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return Objects.RunInventoryMutationAsync(objectId, "Insert" + prefix, async ct =>
            {
                var context = GetRegionContext();
                using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(ct, context.Token);
                var stopToken = regionStop.Token;
                await _inventoryLifecycleGate.WaitAsync(stopToken).ConfigureAwait(false);
                try
                {
                    await Objects.EnsureCanModifyAsync(objectId, stopToken).ConfigureAwait(false);
                    var before = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, stopToken).ConfigureAwait(false);
                    if (before.Item.AssetType != assetType || before.Item.InventoryType != inventoryType
                        || before.OwnerId != AgentId || before.AssetId is not { } personalAssetId || personalAssetId == Guid.Empty)
                    {
                        throw new ObjectException(prefix + "InsertionSourceInvalid", objectId);
                    }

                    if (ObjectsClient.IsCanonicalTaskInventoryText(before.Item.Name, isName: true) == false
                        || ObjectsClient.IsCanonicalTaskInventoryText(before.Item.Description, isName: false) == false)
                    {
                        throw new ObjectException(prefix + "InsertionMetadataUnsupported", objectId);
                    }

                    var inventory = await ReadObjectInventoryAsync(objectId, stopToken).ConfigureAwait(false);
                    var existing = inventory.Items.Select(item => item.Details.Item.Id).ToHashSet();
                    if (existing.Contains(itemId) == true)
                    {
                        throw new ObjectException(prefix + "AlreadyInTaskInventory", objectId);
                    }

                    var login = _login!;
                    var source = await DownloadInventoryAssetAsync(
                        new SimInventoryAssetParameters(login.Agent, login.Session, login.Agent, Guid.Empty, itemId, personalAssetId, assetType),
                        maximumBytes, abortCode, stopToken).ConfigureAwait(false);
                    var wire = ToWireInventoryItem(before, prefix + "Insertion") with
                    {
                        FolderId = objectId,
                        AssetId = source.AssetId,
                        ThumbnailId = Guid.Empty,
                        CreationDate = checked((int)_services.Time.GetUtcNow().ToUnixTimeSeconds()),
                    };
                    var world = await Objects.GetStateAsync(objectId, stopToken).ConfigureAwait(false);
                    if (world.ParentLocalId != 0)
                    {
                        throw new ObjectException(prefix + "InsertionRequiresWorldRoot", objectId);
                    }

                    await QueueObjectPacketToRegionAsync(
                        objectId,
                        MessageId.UpdateTaskInventory,
                        SimMessages.UpdateTaskInventory(login.Agent, login.Session, world.LocalId, wire),
                        stopToken).ConfigureAwait(false);
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                    using var stop = CancellationTokenSource.CreateLinkedTokenSource(stopToken, deadline.Token);
                    try
                    {
                        while (true)
                        {
                            var after = await ReadObjectInventoryAsync(objectId, stop.Token).ConfigureAwait(false);
                            var matches = after.Items.Where(item => existing.Contains(item.Details.Item.Id) == false
                                && item.Details.Item.Name == before.Item.Name
                                && item.Details.Item.Description == before.Item.Description
                                && item.Details.Item.AssetType == assetType
                                && item.Details.Item.InventoryType == inventoryType
                                && item.Details.OwnerId == login.Agent).ToArray();
                            if (matches.Length > 1)
                            {
                                throw new ObjectException(prefix + "InsertionAmbiguousInspectContents", objectId);
                            }

                            if (matches is [var match])
                            {
                                var actual = ToWireInventoryItem(match.Details, prefix + "Insertion");
                                if (match.Details.IsGroupOwned == true || TaskInventoryCopyMetadataMatches(wire, actual) == false)
                                {
                                    throw new ObjectException(prefix + "InsertionMetadataMismatch", objectId);
                                }

                                var taskAssetId = match.Details.AssetId ?? Guid.Empty;
                                var taskAsset = await DownloadInventoryAssetAsync(
                                    new SimInventoryAssetParameters(login.Agent, login.Session, match.Details.OwnerId ?? login.Agent, objectId, match.Details.Item.Id, taskAssetId, assetType),
                                    maximumBytes, abortCode, stop.Token).ConfigureAwait(false);
                                if (taskAsset.AssetId != source.AssetId || taskAsset.Data.Span.SequenceEqual(source.Data.Span) == false)
                                {
                                    throw new ObjectException(prefix + "InsertionTaskAssetMismatch", objectId);
                                }

                                var retained = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, stop.Token).ConfigureAwait(false);
                                if (retained.Item != before.Item || retained.AssetId != source.AssetId)
                                {
                                    throw new ObjectException(prefix + "InsertionSourceRetentionUnconfirmed", objectId);
                                }

                                return match;
                            }

                            await Task.Delay(TimeSpan.FromMilliseconds(200), _services.Time, stop.Token).ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && stopToken.IsCancellationRequested == false)
                    {
                        throw new ObjectException(prefix + "InsertionReadbackTimeout", objectId);
                    }
                }
                finally
                {
                    _inventoryLifecycleGate.Release();
                }
            }, token);
        }
        private async Task<ObjectInventoryItem> CreateObjectSpecialItemAsync(
            Guid objectId,
            byte assetType,
            byte inventoryType,
            string name,
            string description,
            string operation,
            CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(description);
            return await Objects.RunInventoryMutationAsync(objectId, operation, async ct =>
            {
                await Objects.EnsureCanModifyAsync(objectId, ct).ConfigureAwait(false);
                var baseline = await ReadObjectInventoryAsync(objectId, ct).ConfigureAwait(false);
                var existing = baseline.Items.Select(item => item.Details.Item.Id).ToHashSet();
                var request = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["object_id"] = new LlsdXml.Scalar<Guid>(objectId),
                    ["inventory_type"] = new LlsdXml.Scalar<int>(inventoryType),
                    ["asset_type"] = new LlsdXml.Scalar<int>(assetType),
                    ["sub_type"] = new LlsdXml.Scalar<int>(0),
                    ["name"] = new LlsdXml.Scalar<string>(name),
                    ["description"] = new LlsdXml.Scalar<string>(description),
                    ["permissions"] = TaskItemPermissions(),
                    ["params"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>()),
                });
                var body = Encoding.UTF8.GetBytes(LlsdXml.Write(request));
                // CreateTaskInventoryItem is granted by the object's region, not the agent's; the child seed
                // is used when the object was streamed from a neighbour.
                var reply = await SendObjectCapabilityAsync(
                    objectId,
                    "CreateTaskInventoryItem",
                    HttpMethod.Post,
                    ct,
                    body,
                    LlsdXml.MediaType,
                    null,
                    regionUnavailable: () => new ObjectException(operation + "RegionCapabilitiesUnavailable", objectId)).ConfigureAwait(false);
                var response = InventoryAis.Map(reply.ReadLlsdXml());
                if (InventoryAis.Field(response, "success") is not LlsdXml.Scalar<bool> success || success.Data == false)
                {
                    throw new ObjectException(operation + "Rejected", objectId)
                    {
                        Detail = InventoryAis.Field(response, "message") is LlsdXml.Scalar<string> message ? message.Data : null,
                    };
                }

                Guid? expected = InventoryAis.Field(response, "item_id") is null ? null : InventoryAis.Id(response, "item_id");
                if (expected is { } returned && existing.Contains(returned) == true)
                {
                    throw new ObjectException(operation + "ReturnedExistingItem", objectId);
                }

                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
                try
                {
                    while (true)
                    {
                        var inventory = await ReadObjectInventoryAsync(objectId, stop.Token).ConfigureAwait(false);
                        var matches = inventory.Items.Where(item => existing.Contains(item.Details.Item.Id) == false
                            && (expected is null || item.Details.Item.Id == expected)
                            && item.Details.Item.Name == name
                            && item.Details.Item.Description == description
                            && item.Details.Item.AssetType == assetType
                            && item.Details.Item.InventoryType == inventoryType
                            && item.Details.OwnerId == AgentId).ToArray();
                        if (matches.Length > 1)
                        {
                            throw new ObjectException(operation + "Ambiguous", objectId);
                        }

                        if (matches is [var match])
                        {
                            return match;
                        }

                        await Task.Delay(TimeSpan.FromMilliseconds(200), _services.Time, stop.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && ct.IsCancellationRequested == false)
                {
                    throw new ObjectException(operation + "ReadbackTimeout", objectId);
                }
            }, token).ConfigureAwait(false);
        }

        private static LlsdXml.Map TaskItemPermissions()
        {
            const int AllPermissions = 0x7fffffff;
            const int NextOwner = (int)(ObjectPermissionBits.Move | ObjectPermissionBits.Modify | ObjectPermissionBits.Copy | ObjectPermissionBits.Transfer);
            return new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["base"] = new LlsdXml.Scalar<int>(AllPermissions),
                ["owner"] = new LlsdXml.Scalar<int>(AllPermissions),
                ["everyone"] = new LlsdXml.Scalar<int>(0),
                ["group"] = new LlsdXml.Scalar<int>(0),
                ["next_owner"] = new LlsdXml.Scalar<int>(NextOwner),
            });
        }

        private Task<Guid> SaveObjectSpecialAssetAsync(Guid objectId, Guid itemId, byte assetType, byte inventoryType, byte[] asset,
            Func<RegionCapabilities, ReadOnlyMemory<byte>, CancellationToken, Task<Guid>> upload, CancellationToken token,
            bool requireSettingsInventory = false, bool requireBothGestureCapabilities = false, byte? legacyFallbackAssetType = null,
            bool requireBothMaterialCapabilities = false)
        {
            return Objects.RunInventoryMutationAsync(objectId, "SaveObjectAsset", async ct =>
            {
                await Objects.EnsureCanModifyAsync(objectId, ct).ConfigureAwait(false);
                var before = await ReadObjectInventoryAsync(objectId, ct).ConfigureAwait(false);
                var item = before.Items.SingleOrDefault(candidate => candidate.Details.Item.Id == itemId)
                    ?? throw new ObjectException("ObjectInventoryItemNotFound", objectId);
                if (item.Details.Item.AssetType != assetType || item.Details.Item.InventoryType != inventoryType
                    || AllowsTaskItemPermission(item.Details, ObjectPermissionBits.Modify) == false)
                {
                    throw new ObjectException("ObjectAssetNotWritable", objectId);
                }

                var context = GetRegionContext();
                if (requireBothGestureCapabilities == true
                    && (context.Grants.Contains("UpdateGestureAgentInventory") == false
                        || context.Grants.Contains("UpdateGestureTaskInventory") == false))
                {
                    // The viewer's gesture editor requires both grants; without them it stores the asset through the
                    // legacy system and applies the upload transaction to the task item (llpreviewgesture.cpp:1098-1168).
                    var (legacyAssetId, transactionId) = await UploadLegacyInventoryAssetAsync(legacyFallbackAssetType ?? assetType, asset, ct).ConfigureAwait(false);
                    var world = Objects.GetStateSnapshot(objectId);
                    var wire = ToWireInventoryItem(item.Details, "SaveObjectAsset") with { AssetId = legacyAssetId };
                    var login = _login!;
                    await QueueObjectPacketToRegionAsync(
                        objectId,
                        MessageId.UpdateTaskInventory,
                        SimMessages.UpdateTaskInventory(login.Agent, login.Session, world.LocalId, wire, transactionId),
                        ct).ConfigureAwait(false);
                    return legacyAssetId;
                }

                if (requireSettingsInventory == true)
                {
                    RequireSettingsInventory(context.Grants);
                }

                if (requireBothMaterialCapabilities == true)
                {
                    RequireMaterialInventory(context.Grants);
                }

                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, context.Token);
                // The viewer applies the uploader's new asset id to its local item without re-reading task inventory.
                return await upload(context.Grants, asset, stop.Token).ConfigureAwait(false);
            }, token);
        }

        private async Task<(Guid AssetId, byte[] Asset)> ReadObjectSpecialAssetAsync(
            Guid objectId,
            Guid itemId,
            byte assetType,
            byte inventoryType,
            int maximumBytes,
            string abortCode,
            CancellationToken token)
        {
            await Objects.EnsureCanReadInventoryAsync(objectId, token).ConfigureAwait(false);
            var inventory = await ReadObjectInventoryAsync(objectId, token).ConfigureAwait(false);
            var item = inventory.Items.SingleOrDefault(candidate => candidate.Details.Item.Id == itemId)
                ?? throw new ObjectException("ObjectInventoryItemNotFound", objectId);
            if (item.Details.Item.AssetType != assetType || item.Details.Item.InventoryType != inventoryType
                || item.Details.AssetId is not { } assetId || assetId == Guid.Empty)
            {
                throw new ObjectException("ObjectAssetUnavailable", objectId);
            }

            if (AllowsTaskItemPermission(item.Details, ObjectPermissionBits.Copy) == false)
            {
                throw new ObjectException("OwnedCopyableTaskAssetRequired", objectId);
            }

            var login = _login!;
            var parameters = new SimInventoryAssetParameters(login.Agent, login.Session, item.Details.OwnerId ?? login.Agent, objectId, itemId, assetId, assetType);
            var downloaded = await DownloadInventoryAssetAsync(parameters, maximumBytes, abortCode, token).ConfigureAwait(false);
            return (downloaded.AssetId, downloaded.Data.ToArray());
        }
    }
}
