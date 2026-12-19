using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>An owned personal settings item and the environment settings asset it points at.</summary>
    public sealed record PersonalSettings(InventoryItem Item, Guid AssetId, string SettingsType, Protocol.LlsdXml.Value Settings);

    internal sealed partial class ClientSession
    {
        private const byte SettingsAssetType = 56;

        // llsettingsvo.cpp creates the item with AT_SETTINGS/IT_SETTINGS and lets the simulator assign the default asset.
        private const byte SettingsInventoryType = 25;

        public Task<InventoryItem> CreatePersonalSettingsAsync(Guid folderId, string name, string description, CancellationToken token, byte settingsType = 0)
        {
            return CreatePersonalInventoryItemAsync(folderId, name, description, SettingsAssetType, SettingsInventoryType, token, inventorySubtype: settingsType);
        }

        /// <summary>Replaces an owned personal settings item's asset through UpdateSettingsAgentInventory.</summary>
        public async Task<Guid> SavePersonalSettingsAsync(Guid itemId, Protocol.LlsdXml.Value settings, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(settings);
            return await SavePersonalSettingsAssetAsync(itemId, SettingsCodec.Encode(settings), token).ConfigureAwait(false);
        }

        /// <summary>Uploads raw settings asset bytes (LLSD notation) to an owned personal settings item.</summary>
        public async Task<Guid> SavePersonalSettingsAssetAsync(Guid itemId, ReadOnlyMemory<byte> asset, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _notecardGate.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                RequireSettingsInventory(context.Grants);
                var settings = SettingsCodec.Decode(asset);
                var before = await ReadOwnedSettingsAsync(itemId, stop.Token).ConfigureAwait(false);
                var metadata = await PrepareSettingsItemAsync(itemId, before, settings, stop.Token).ConfigureAwait(false);
                var upload = asset;
                if (metadata.Renamed == true && metadata.Name is { } correctedName
                    && correctedName != SettingsCodec.ReadName(settings))
                {
                    // The viewer renames the settings object locally and serializes that corrected name.
                    upload = SettingsCodec.Encode(SettingsCodec.WithString((LlsdXml.Map)settings, "name", correctedName));
                }

                var assetId = await _services.CapabilitiesHttp!
                    .UploadSettingsAgentAsync(context.Grants, itemId, upload, stop.Token).ConfigureAwait(false);
                var after = await ReadOwnedSettingsAsync(itemId, stop.Token).ConfigureAwait(false);
                if (after.AssetId != assetId)
                {
                    throw new InvalidOperationException("SettingsUploadAssetMismatch");
                }

                if (metadata.Renamed == true && after.Item.Name != metadata.Name)
                {
                    throw new InvalidOperationException("SettingsUploadNameMismatch");
                }

                if (metadata.ClearedTransfer == true
                    && ((after.OwnerMask ?? 0) & (uint)ObjectPermissionBits.Transfer) != 0)
                {
                    throw new InvalidOperationException("SettingsUploadTransferMismatch");
                }

                return assetId;
            }
            finally
            {
                _notecardGate.Release();
            }
        }

        /// <summary>LLEnvironment::isInventoryEnabled requires both settings capabilities (llenvironment.cpp:1005-1009).</summary>
        private static void RequireSettingsInventory(RegionCapabilities grants)
        {
            if (grants.Contains("UpdateSettingsAgentInventory") == false
                || grants.Contains("UpdateSettingsTaskInventory") == false)
            {
                throw new InvalidOperationException("SettingsInventoryUnsupported");
            }
        }

        /// <summary>
        /// Applies the environment editor's pre-upload item changes before the asset upload
        /// (llsettingsvo.cpp:220-245): clear base/owner transfer for a FLAG_NOTRANS asset the agent may currently
        /// transfer, and rename the item to the settings name.
        /// </summary>
        private async Task<(bool Renamed, string? Name, bool ClearedTransfer)> PrepareSettingsItemAsync(Guid itemId, InventoryItemDetails before, LlsdXml.Value settings, CancellationToken token)
        {
            var name = SettingsCodec.ReadName(settings) is { } rawName ? CorrectInventoryName(rawName) : null;
            var rename = name is { Length: > 0 } && name != before.Item.Name;
            var ownerMask = before.OwnerMask
                ?? throw new InvalidOperationException("SettingsItemNotWritable");
            var clearTransfer = (SettingsCodec.ReadFlags(settings) & SettingsCodec.NoTransferFlag) != 0
                && (ownerMask & (uint)ObjectPermissionBits.Transfer) != 0;
            if (rename == false && clearTransfer == false)
            {
                return (false, null, false);
            }

            var baseMask = before.BaseMask ?? throw new InvalidOperationException("SettingsItemNotWritable");
            if (clearTransfer)
            {
                baseMask &= ~(uint)ObjectPermissionBits.Transfer;
                ownerMask &= ~(uint)ObjectPermissionBits.Transfer;
            }

            var permissions = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["creator_id"] = new LlsdXml.Scalar<Guid>(before.CreatorId ?? Guid.Empty),
                ["owner_id"] = new LlsdXml.Scalar<Guid>(before.OwnerId ?? Guid.Empty),
                ["last_owner_id"] = new LlsdXml.Scalar<Guid>(before.LastOwnerId ?? Guid.Empty),
                ["group_id"] = new LlsdXml.Scalar<Guid>(before.GroupId ?? Guid.Empty),
                ["is_owner_group"] = new LlsdXml.Scalar<bool>(before.IsGroupOwned == true),
                ["base_mask"] = new LlsdXml.Scalar<int>(unchecked((int)baseMask)),
                ["owner_mask"] = new LlsdXml.Scalar<int>(unchecked((int)ownerMask)),
                ["group_mask"] = new LlsdXml.Scalar<int>(unchecked((int)(before.GroupMask ?? 0))),
                ["everyone_mask"] = new LlsdXml.Scalar<int>(unchecked((int)(before.EveryoneMask ?? 0))),
                ["next_owner_mask"] = new LlsdXml.Scalar<int>(unchecked((int)(before.NextOwnerMask ?? 0))),
            });
            var update = new Dictionary<string, LlsdXml.Value> { ["permissions"] = permissions };
            if (rename)
            {
                update["name"] = new LlsdXml.Scalar<string>(name!);
            }

            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(update)));
            await SendCapabilityAsync(AgentInventoryCapability, HttpMethod.Patch, token, body, LlsdXml.MediaType, $"item/{itemId:D}").ConfigureAwait(false);
            return (rename, name, clearTransfer);
        }

        /// <summary>Reads an owned personal settings item and decodes its LLSD XML asset.</summary>
        public async Task<PersonalSettings> GetPersonalSettingsAsync(Guid itemId, CancellationToken token)
        {
            var read = await GetPersonalSettingsAssetAsync(itemId, token).ConfigureAwait(false);
            var settings = SettingsCodec.Decode(read.Asset);
            return new PersonalSettings(read.Item.Item, read.AssetId, SettingsCodec.ReadType(settings)!, settings);
        }

        /// <summary>Reads an owned personal settings item's raw asset bytes for exact restores.</summary>
        public async Task<(InventoryItemDetails Item, Guid AssetId, byte[] Asset)> GetPersonalSettingsAssetAsync(Guid itemId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var details = await ReadOwnedSettingsAsync(itemId, stop.Token).ConfigureAwait(false);
            var assetId = details.AssetId!.Value;
            var parameters = new SimInventoryAssetParameters(_login!.Agent, _login.Session, _login.Agent, Guid.Empty, details.Item.Id, assetId, SettingsAssetType);
            var asset = await DownloadInventoryAssetAsync(parameters, SettingsCodec.MaximumAssetBytes, "AbortSettingsDownload", stop.Token).ConfigureAwait(false);
            return (details, asset.AssetId, asset.Data.ToArray());
        }

        private async Task<InventoryItemDetails> ReadOwnedSettingsAsync(Guid itemId, CancellationToken token)
        {
            var details = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, token).ConfigureAwait(false);
            if (details.Item.AssetType != SettingsAssetType || details.OwnerId != AgentId || details.AssetId is not { } assetId
                || assetId == Guid.Empty)
            {
                throw new InvalidOperationException("SettingsItemNotWritable");
            }

            return details;
        }

        /// <summary>
        /// LLInventoryObject::correctInventoryName (llinventory.cpp:363-369; llstring.h:1650-1665): replace every
        /// non-ASCII or control byte except LF with a space, replace '|' with a space, trim, and truncate to 63 bytes.
        /// </summary>
        private static string CorrectInventoryName(string name)
        {
            var bytes = Encoding.UTF8.GetBytes(name);
            for (var index = 0; index < bytes.Length; index++)
            {
                var value = bytes[index];
                if (value >= 0x80 || (value < 0x20 && value != (byte)'\n') || value == (byte)'|')
                {
                    bytes[index] = (byte)' ';
                }
            }

            var corrected = Encoding.ASCII.GetString(bytes).Trim();
            return corrected.Length > 63 ? corrected[..63] : corrected;
        }
    }
}
