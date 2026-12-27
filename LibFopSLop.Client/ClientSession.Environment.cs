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

    /// <summary>
    /// The action an experience requested through the PushExpEnvironment generic message
    /// (llenvironment.cpp:85-93,2455-2490).
    /// </summary>
    public enum EnvironmentPushAction
    {
        /// <summary>The payload could not be parsed; the event still carries the raw parameters.</summary>
        Unknown = 0,
        /// <summary>Clear the environment this experience pushed (action_data/transition_time applies).</summary>
        ClearEnvironment,
        /// <summary>Load a full settings asset (action_data/asset_id) and inject it.</summary>
        PushFullEnvironment,
        /// <summary>Inject the sky/water settings maps carried in action_data/settings.</summary>
        PushPartialEnvironment,
    }

    /// <summary>
    /// An experience pushed or cleared the environment. The viewer parses the first string parameter as
    /// LLSD notation and dispatches by <c>action</c>; a full push names a settings asset, a partial push
    /// carries the sky/water overrides inline (llenvironment.cpp:2455-2490,2515-2605). The raw parameters
    /// are retained for diagnostics.
    /// </summary>
    public sealed record EnvironmentPushReceivedEvent(
        Guid ExperienceId,
        string ObjectName,
        string ParcelName,
        IReadOnlyList<string> Parameters,
        EnvironmentPushAction Action = EnvironmentPushAction.Unknown,
        double TransitionSeconds = 0,
        Guid? AssetId = null,
        LlsdXml.Value? Settings = null) : ClientEvent;

    public sealed class EnvironmentException : Exception
    {
        public EnvironmentException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }

        /// <summary>The network or the server was in trouble: the same request may work later.</summary>
        public bool IsPassing { get; init; }
    }

    internal sealed partial class ClientSession
    {
        private volatile EnvironmentSettings? _activeEnvironment;

        /// <summary>The last region-day environment fetched for the agent's region, or null before one loaded.</summary>
        internal EnvironmentSettings? ActiveEnvironment => _activeEnvironment;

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
            catch (GridException error)
            {
                throw new EnvironmentException("ExtEnvironmentRefused") { IsPassing = error.IsPassing };
            }

            // A document without a day cycle (including the default environment) carries no authoritative
            // day length/offset; the viewer starts from the LLSettingsDay defaults.
            var settings = EnvironmentSettings.Read(document, EnvironmentSettings.DefaultDayLength, EnvironmentSettings.DefaultDayOffset);
            if (parcelId is null)
            {
                // The renderer consumes the region environment; parcel documents may legitimately
                // inherit the region cycle, so the external-asset resolution applies to the region only.
                settings = await ResolveExternalEnvironmentAsync(settings, token).ConfigureAwait(false);
                _activeEnvironment = settings;
            }

            _events.TryWrite(new EnvironmentSettingsReceivedEvent(settings));
            return settings;
        }

        /// <summary>LLSettingsDay::DEFAULT_ASSET_ID (llsettingsdaycycle.cpp:122), the viewer's built-in day cycle.</summary>
        private static readonly Guid s_defaultDayCycleAssetId = new("5646d39e-d3d7-6aff-ed71-30fc87d64a91");

        /// <summary>
        /// Resolves the environment's external settings assets through the ViewerAsset capability. Frames can be
        /// references (<c>{type, asset_id}</c>) to sky/water settings assets instead of inline settings; when the
        /// whole day cycle is absent, the official viewer loads a day-cycle asset (llenvironment.cpp:1757-1777).
        /// Best effort: a refused asset keeps the parsed document, so the renderer falls back to fixed daylight.
        /// </summary>
        private async Task<EnvironmentSettings> ResolveExternalEnvironmentAsync(EnvironmentSettings settings, CancellationToken token)
        {
            // A neighbour's document can arrive while a crossing has left the agent without a region.
            await WaitForRegionCapabilitiesAsync(token).ConfigureAwait(false);
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            var fetched = new Dictionary<Guid, LlsdXml.Value?>();
            var frames = new Dictionary<string, LlsdXml.Value>(settings.Frames, StringComparer.Ordinal);
            var changed = false;

            async Task<LlsdXml.Value?> FetchAsync(Guid assetId)
            {
                if (fetched.TryGetValue(assetId, out var cached))
                {
                    return cached;
                }

                LlsdXml.Value? value = null;
                try
                {
                    var bytes = await GetViewerAssetAsync(ViewerAssetType.Settings, assetId, linked.Token).ConfigureAwait(false);
                    value = SettingsCodec.Decode(bytes);
                }
                catch (Exception exception) when (exception is GridException or FormatException or InvalidOperationException)
                {
                    // ViewerAsset may be ungranted or the settings asset unavailable.
                }

                fetched[assetId] = value;
                return value;
            }

            foreach (var keyframe in settings.Tracks.SelectMany(track => track.Keyframes))
            {
                if (keyframe.AssetId is not { } assetId
                    || assetId == Guid.Empty
                    || (frames.TryGetValue(keyframe.KeyName, out var inline) && NeedsAssetResolution(inline, keyframe.Type) == false))
                {
                    continue;
                }

                if (await FetchAsync(assetId).ConfigureAwait(false) is { } value)
                {
                    frames[keyframe.KeyName] = value;
                    changed = true;
                }
            }

            if (changed)
            {
                settings = settings with { Frames = frames };
            }

            if (settings.Frames.Count > 0 && settings.Tracks.Any(track => track.Keyframes.Count > 0))
            {
                return settings;
            }

            var dayAssetIds = new List<Guid>(2);
            if (settings.DayAssetId is { } dayAsset && dayAsset != Guid.Empty)
            {
                dayAssetIds.Add(dayAsset);
            }

            if (dayAssetIds.Contains(s_defaultDayCycleAssetId) == false)
            {
                dayAssetIds.Add(s_defaultDayCycleAssetId);
            }

            foreach (var assetId in dayAssetIds)
            {
                if (await FetchAsync(assetId).ConfigureAwait(false) is { } value
                    && EnvironmentSettings.ReadDayCycle(value, settings.DayLength, settings.DayOffset) is { } dayCycle)
                {
                    return dayCycle;
                }
            }

            return settings;
        }

        /// <summary>
        /// True when a frame map is an asset reference rather than inline settings: it carries a type and an
        /// asset id but none of the parameters the renderer needs from that settings type.
        /// </summary>
        private static bool NeedsAssetResolution(LlsdXml.Value frame, string type)
        {
            if (frame is not LlsdXml.Map map)
            {
                return true;
            }

            if (string.Equals(type, "sky", StringComparison.OrdinalIgnoreCase))
            {
                return map.Entries.ContainsKey("sun_rotation") == false;
            }

            if (string.Equals(type, "water", StringComparison.OrdinalIgnoreCase))
            {
                return map.Entries.ContainsKey("water_fog_color") == false;
            }

            return false;
        }

        /// <summary>Writes region, parcel or track environment settings. This changes shared environment state.</summary>
        public async Task<EnvironmentUpdateResult> UpdateEnvironmentAsync(int? parcelId, int? trackNo, GridHttp.EnvironmentUpdate update, CancellationToken token)
        {
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            GridHttp.EnvironmentWriteResult result;
            try
            {
                result = await WithCapabilityRefreshAsync(context, (grants, ct) => http.UpdateEnvironmentAsync(grants, parcelId, trackNo, update, ct), linked.Token).ConfigureAwait(false);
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
                result = await WithCapabilityRefreshAsync(context, (grants, ct) => http.ResetEnvironmentAsync(grants, parcelId, trackNo, ct), linked.Token).ConfigureAwait(false);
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

            if (ClientTraceSwitches.Generic)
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
            var (action, transitionSeconds, assetId, settings) = ParseEnvironmentPush(message.Parameters.FirstOrDefault());
            _events.TryWrite(new EnvironmentPushReceivedEvent(message.Invoice, objectName, parcelName, message.Parameters, action, transitionSeconds, assetId, settings));
        }

        /// <summary>
        /// Parses the PushExpEnvironment payload: parameter 0 is an LLSD notation map with
        /// <c>action</c>, <c>action_data.transition_time</c>, <c>action_data.asset_id</c> for a full
        /// push and <c>action_data.settings</c> for a partial push (llenvironment.cpp:2455-2490).
        /// </summary>
        internal static (EnvironmentPushAction Action, double TransitionSeconds, Guid? AssetId, LlsdXml.Value? Settings) ParseEnvironmentPush(string? payload)
        {
            if (string.IsNullOrWhiteSpace(payload))
            {
                return (EnvironmentPushAction.Unknown, 0, null, null);
            }

            LlsdXml.Value value;
            try
            {
                if (LlsdNotation.TryRead(payload, out value) == false)
                {
                    return (EnvironmentPushAction.Unknown, 0, null, null);
                }
            }
            catch (FormatException)
            {
                return (EnvironmentPushAction.Unknown, 0, null, null);
            }

            if (value is not LlsdXml.Map message)
            {
                return (EnvironmentPushAction.Unknown, 0, null, null);
            }

            var actionText = message.Entries.GetValueOrDefault("action") is LlsdXml.Scalar<string> actionScalar
                ? actionScalar.Data
                : string.Empty;
            var action = actionText switch
            {
                "ClearEnvironment" => EnvironmentPushAction.ClearEnvironment,
                "PushFullEnvironment" => EnvironmentPushAction.PushFullEnvironment,
                "PushPartialEnvironment" => EnvironmentPushAction.PushPartialEnvironment,
                _ => EnvironmentPushAction.Unknown,
            };

            var actionData = message.Entries.GetValueOrDefault("action_data") as LlsdXml.Map;
            var transitionSeconds = 0.0;
            if (actionData?.Entries.GetValueOrDefault("transition_time") is LlsdXml.Scalar<double> transition)
            {
                transitionSeconds = transition.Data;
            }
            else if (actionData?.Entries.GetValueOrDefault("transition_time") is LlsdXml.Scalar<int> transitionInteger)
            {
                transitionSeconds = transitionInteger.Data;
            }

            Guid? assetId = actionData?.Entries.GetValueOrDefault("asset_id") switch
            {
                LlsdXml.Scalar<Guid> id => id.Data,
                LlsdXml.Scalar<string> text when Guid.TryParse(text.Data, out var parsed) => parsed,
                _ => null,
            };

            var settings = actionData?.Entries.GetValueOrDefault("settings");
            return (action, transitionSeconds, assetId, settings);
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
                _events.TryWrite(new InventoryFolderNotifiedEvent(folder.FolderId, folder.ParentId, folder.PreferredType, folder.Name, message.Invoice, true));
            }

            foreach (var item in items)
            {
                _events.TryWrite(new InventoryItemNotifiedEvent(item.ItemId, item.ParentId, item.AssetId, item.Callback, message.Invoice, true)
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
