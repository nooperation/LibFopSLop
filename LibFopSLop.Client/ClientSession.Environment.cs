using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record EnvironmentSettingsReceivedEvent(EnvironmentSettings Settings) : ClientEvent;

    /// <summary>The answer to an ExtEnvironment write: success, the server message on failure and the applied settings.</summary>
    public sealed record EnvironmentUpdateResult(bool Success, string? Message, EnvironmentSettings? Settings);

    /// <summary>Legacy EnvironmentSettings were received and matched the current region.</summary>
    public sealed record LegacyEnvironmentReceivedEvent(GridHttp.LegacyEnvironmentSettings Settings) : ClientEvent;

    /// <summary>The legacy environment path produced no usable settings, so the viewer would keep the default day.</summary>
    public sealed record LegacyEnvironmentFallbackEvent(string Code) : ClientEvent;

    /// <summary>An experience or script pushed an environment change; the notation payload is kept unparsed.</summary>
    public sealed record EnvironmentPushReceivedEvent(Guid ExperienceId, string ObjectName, string ParcelName, IReadOnlyList<string> Parameters) : ClientEvent;

    public sealed class EnvironmentException : Exception
    {
        public EnvironmentException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }

    internal sealed partial class ClientSession
    {
        public async Task<EnvironmentSettings> GetRegionEnvironmentAsync(CancellationToken token)
        {
            return await GetEnvironmentAsync(null, token).ConfigureAwait(false);
        }

        public async Task<EnvironmentSettings> GetParcelEnvironmentAsync(int parcelId, CancellationToken token)
        {
            if (parcelId < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(parcelId));
            }

            return await GetEnvironmentAsync(parcelId, token).ConfigureAwait(false);
        }

        private async Task<EnvironmentSettings> GetEnvironmentAsync(int? parcelId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            LlsdXml.Value document;
            try
            {
                document = await WithCapabilityRefreshAsync(context, (grants, ct) => http.GetEnvironmentAsync(grants, parcelId, ct), linked.Token).ConfigureAwait(false);
            }
            catch (GridException error) when (error.Code == GridErrorCode.CapabilityNotGranted)
            {
                throw new EnvironmentException("ExtEnvironmentNotGranted");
            }
            catch (GridException)
            {
                throw new EnvironmentException("ExtEnvironmentRefused");
            }

            var settings = EnvironmentSettings.Read(document);
            _events.TryWrite(new EnvironmentSettingsReceivedEvent(settings));
            return settings;
        }

        /// <summary>Writes region, parcel or track environment settings. This changes shared environment state.</summary>
        public async Task<EnvironmentUpdateResult> UpdateEnvironmentAsync(int? parcelId, int? trackNo,
            GridHttp.EnvironmentUpdate update, CancellationToken token)
        {
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            GridHttp.EnvironmentWriteResult result;
            try
            {
                result = await WithCapabilityRefreshAsync(context,
                    (grants, ct) => http.UpdateEnvironmentAsync(grants, parcelId, trackNo, update, ct), linked.Token).ConfigureAwait(false);
            }
            catch (GridException error) when (error.Code == GridErrorCode.CapabilityNotGranted)
            {
                throw new EnvironmentException("ExtEnvironmentNotGranted");
            }
            catch (GridException)
            {
                throw new EnvironmentException("ExtEnvironmentWriteFailed");
            }

            return ApplyEnvironmentWrite(result);
        }

        /// <summary>Resets region, parcel or track environment settings. This changes shared environment state.</summary>
        public async Task<EnvironmentUpdateResult> ResetEnvironmentAsync(int? parcelId, int? trackNo, CancellationToken token)
        {
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            GridHttp.EnvironmentWriteResult result;
            try
            {
                result = await WithCapabilityRefreshAsync(context,
                    (grants, ct) => http.ResetEnvironmentAsync(grants, parcelId, trackNo, ct), linked.Token).ConfigureAwait(false);
            }
            catch (GridException error) when (error.Code == GridErrorCode.CapabilityNotGranted)
            {
                throw new EnvironmentException("ExtEnvironmentNotGranted");
            }
            catch (GridException)
            {
                throw new EnvironmentException("ExtEnvironmentWriteFailed");
            }

            return ApplyEnvironmentWrite(result);
        }

        /// <summary>
        /// Reads the legacy EnvironmentSettings fallback when ExtEnvironment is absent, checks that the document names
        /// the current region and reports a default-day fallback on a missing grant, HTTP failure or stale document
        /// (llwlhandlers.cpp:75-145).
        /// </summary>
        public async Task<GridHttp.LegacyEnvironmentSettings?> GetLegacyEnvironmentAsync(CancellationToken token)
        {
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            if (context.Grants.Contains("EnvironmentSettings") == false)
            {
                _events.TryWrite(new LegacyEnvironmentFallbackEvent("EnvironmentSettingsNotGranted"));
                return null;
            }

            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            GridHttp.LegacyEnvironmentSettings legacy;
            try
            {
                legacy = await http.GetLegacyEnvironmentAsync(context.Grants, _regionId, linked.Token).ConfigureAwait(false);
            }
            catch (GridException)
            {
                _events.TryWrite(new LegacyEnvironmentFallbackEvent("EnvironmentSettingsRequestFailed"));
                return null;
            }

            if (legacy.MatchesRegion == false)
            {
                _events.TryWrite(new LegacyEnvironmentFallbackEvent("EnvironmentSettingsWrongRegion"));
                return null;
            }

            _events.TryWrite(new LegacyEnvironmentReceivedEvent(legacy));
            return legacy;
        }

        private EnvironmentUpdateResult ApplyEnvironmentWrite(GridHttp.EnvironmentWriteResult result)
        {
            if (result.Success == false)
            {
                return new EnvironmentUpdateResult(false, result.Message, null);
            }

            if (result.Environment is null)
            {
                return new EnvironmentUpdateResult(true, result.Message, null);
            }

            var settings = EnvironmentSettings.Read(result.Environment);
            _events.TryWrite(new EnvironmentSettingsReceivedEvent(settings));
            return new EnvironmentUpdateResult(true, result.Message, settings);
        }

        private void ObserveGenericMessage(Packet packet)
        {
            if (SimMessages.TryReadGenericMessage(packet.Body, out var message) == false || message.AgentId != AgentId)
            {
                return;
            }

            if (Environment.GetEnvironmentVariable("LIBFOPSLOP_TRACE_GENERIC") == "1")
            {
                Console.Error.WriteLine($"[generic] {message.Method} {message.Invoice:D} params={message.Parameters.Count} first={message.Parameters.FirstOrDefault()?.Length}");
            }

            if (string.Equals(message.Method, "emptymutelist", StringComparison.Ordinal) == true)
            {
                ApplyEmptyServerMuteList();
                return;
            }

            if (string.Equals(message.Method, "BulkUpdateInventory", StringComparison.Ordinal) == true)
            {
                ApplyBulkInventoryMessage(message);
                return;
            }

            if (TryObserveGenericDispatch(message) == true)
            {
                return;
            }

            // PushExpEnvironment is the only generic method the viewer dispatches into environment state.
            if (string.Equals(message.Method, "PushExpEnvironment", StringComparison.Ordinal) == false)
            {
                return;
            }

            var objectName = message.Parameters.Count > 1 ? message.Parameters[1] : string.Empty;
            var parcelName = message.Parameters.Count > 2 ? message.Parameters[2] : string.Empty;
            _events.TryWrite(new EnvironmentPushReceivedEvent(message.Invoice, objectName, parcelName, message.Parameters));
        }

        /// <summary>
        /// The dataserver's generic BulkUpdateInventory carries the same item and folder rows as the legacy UDP
        /// message, notation-serialized (LLDispatchBulkUpdateInventory, llinventorymodel.cpp:117-318).
        /// </summary>
        private void ApplyBulkInventoryMessage(SimGenericMessage message)
        {
            if (message.Parameters.Count == 0
                || SimMessages.TryReadBulkUpdateInventory(message.Parameters[0], AgentId, out var items, out var folders) == false)
            {
                return;
            }

            foreach (var folder in folders)
            {
                _events.TryWrite(new InventoryFolderNotifiedEvent(folder.FolderId, folder.ParentId, folder.PreferredType,
                    folder.Name, message.Invoice, true));
            }

            foreach (var item in items)
            {
                _events.TryWrite(new InventoryItemNotifiedEvent(item.ItemId, item.ParentId, item.AssetId, item.Callback,
                    message.Invoice, true)
                {
                    CreatorId = item.CreatorId,
                    OwnerId = item.OwnerId,
                    GroupId = item.GroupId,
                    GroupOwned = item.GroupOwned,
                    BaseMask = item.BaseMask,
                    OwnerMask = item.OwnerMask,
                    GroupMask = item.GroupMask,
                    EveryoneMask = item.EveryoneMask,
                    NextOwnerMask = item.NextOwnerMask,
                    AssetType = item.AssetType,
                    InventoryType = item.InventoryType,
                    Flags = item.Flags,
                    SaleType = item.SaleType,
                    SalePrice = item.SalePrice,
                    Name = item.Name,
                    Description = item.Description,
                    CreationDate = item.CreatedAt == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(item.CreatedAt),
                    Checksum = item.Crc,
                });
            }
        }
    }
}
