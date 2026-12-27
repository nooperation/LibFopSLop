using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// The fixed sky/water editor's environment side (EV2, <c>LLFloaterFixedEnvironment</c>). Upstream edits in ENV_EDIT
    /// and drops it on close (llfloaterfixedenvironment.cpp:133-146); here the edited frame is the local layer's fixed
    /// sky or water, the layer is snapshotted when editing begins and restored when the editor closes without Apply.
    /// Slider edits re-resolve only the lighting sample (uniforms, as Personal lighting does); a texture change goes
    /// through the full selection so the new texture is queued.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private (EnvironmentSettings? Day, LlsdXml.Map? Sky, LlsdXml.Map? Water, string? Name)? _environmentEditSnapshot;

        /// <summary>Raised after an environment settings item was created or saved, so My Environments re-lists.</summary>
        public event EventHandler? EnvironmentSettingsSaved;

        /// <summary>Asks the main window to open the fixed sky/water editor (on an item, or a copy of the current one).</summary>
        public event EventHandler<(SettingsEditorKind Kind, InventoryItem? Item, InventorySource Source, ObjectItemTarget? InObject)>? EnvironmentEditorRequested;

        public void RequestEnvironmentEditor(SettingsEditorKind kind, InventoryItem? item, InventorySource source, ObjectItemTarget? inObject = null)
        {
            if (RlvPermits(RlvViewerFeature.Environment) == false)
            {
                return;
            }

            EnvironmentEditorRequested?.Invoke(this, (kind, item, source, inObject));
        }

        /// <summary>Asks the main window to open the day cycle editor (EV3) on an item, or a copy of the shared day.</summary>
        public event EventHandler<(InventoryItem? Item, InventorySource Source, ObjectItemTarget? InObject)>? DayCycleEditorRequested;

        public void RequestDayCycleEditor(InventoryItem? item, InventorySource source, ObjectItemTarget? inObject = null)
        {
            if (RlvPermits(RlvViewerFeature.Environment) == false)
            {
                return;
            }

            DayCycleEditorRequested?.Invoke(this, (item, source, inObject));
        }

        /// <summary>
        /// Starts (or continues) an edit: <paramref name="frame"/>, or the sky/water now showing when null, becomes the
        /// local fixed sky or water. Returns the frame being edited, or null when no environment has loaded yet.
        /// </summary>
        public LlsdXml.Map? BeginEnvironmentEdit(SettingsEditorKind kind, LlsdXml.Map? frame, string name)
        {
            var baseSettings = _localDay ?? _parcelEnvironmentSettings ?? _regionEnvironmentSettings ?? _environmentSettings;
            frame ??= kind == SettingsEditorKind.Sky
                ? (_personalSky ?? (baseSettings is null ? null : WorldPersonalSky.Capture(baseSettings, TrueTime.UtcNow, EffectiveForcedEnvironmentPosition, CurrentEnvironmentAltitude)))
                : (_localWater ?? (baseSettings is null ? null : WorldSettingsEditorFields.CaptureWater(baseSettings, TrueTime.UtcNow, EffectiveForcedEnvironmentPosition)));
            if (frame is null)
            {
                return null;
            }

            _environmentEditSnapshot ??= (_localDay, _personalSky, _localWater, _localEnvironmentName);
            InstallEditedFrame(kind, frame);
            _localEnvironmentName = name;
            _localEnvironmentGeneration++;
            ApplyEnvironmentSelection(0);
            RenderScene.MarkProbesStale();
            NotifyLocalEnvironmentChanged();
            DiagnosticsHub.Record("environment-edit", "Environment edit started.", new { kind = kind.ToString(), name });
            return frame;
        }

        public LlsdXml.Map? GetEditedEnvironmentFrame(SettingsEditorKind kind) => kind == SettingsEditorKind.Sky ? _personalSky : _localWater;

        /// <summary>Installs an edited frame; <paramref name="texturesChanged"/> takes the full path that queues textures.</summary>
        public void SetEditedEnvironmentFrame(SettingsEditorKind kind, LlsdXml.Map frame, bool texturesChanged = false)
        {
            InstallEditedFrame(kind, frame);
            if (texturesChanged)
            {
                ApplyEnvironmentSelection(0);
                RenderScene.MarkProbesStale();
                return;
            }

            RefreshLocalEnvironmentLive();
        }

        /// <summary>
        /// Installs a sky and a water at once (the day cycle editor's blend at its time slider) with one lighting refresh.
        /// </summary>
        public void SetEditedEnvironmentFrames(LlsdXml.Map? sky, LlsdXml.Map? water, bool texturesChanged = false)
        {
            if (sky is not null)
            {
                _personalSky = sky;
            }

            if (water is not null)
            {
                _localWater = water;
            }

            if (texturesChanged)
            {
                ApplyEnvironmentSelection(0);
                RenderScene.MarkProbesStale();
                return;
            }

            RefreshLocalEnvironmentLive();
        }

        /// <summary>The shared (parcel, else region) environment, the day cycle editor's starting point for New.</summary>
        public EnvironmentSettings? SharedEnvironmentSettings => _parcelEnvironmentSettings ?? _regionEnvironmentSettings;

        /// <summary>The day length the time labels use: the local day's, else the shared environment's, else 4 h.</summary>
        public double EnvironmentDayLength =>
            (_localDay ?? _parcelEnvironmentSettings ?? _regionEnvironmentSettings)?.DayLength is > 0 and var length ? length : EnvironmentSettings.DefaultDayLength;

        /// <summary>
        /// Ends the edit: <paramref name="keep"/> (Apply only to myself) leaves the edited frame as the local environment;
        /// otherwise the local layer returns to what it was when editing began.
        /// </summary>
        public void EndEnvironmentEdit(bool keep)
        {
            if (_environmentEditSnapshot is not { } snapshot)
            {
                return;
            }

            _environmentEditSnapshot = null;
            if (keep)
            {
                DiagnosticsHub.Record("environment-edit", "Environment edit applied locally.", new { name = _localEnvironmentName });
                return;
            }

            (_localDay, _personalSky, _localWater, _localEnvironmentName) = snapshot;
            _localEnvironmentGeneration++;
            _personalProbeTimer?.Stop();
            ApplyEnvironmentSelection(0);
            RenderScene.MarkProbesStale();
            NotifyLocalEnvironmentChanged();
            DiagnosticsHub.Record("environment-edit", "Environment edit closed; local environment restored.", new { source = ActiveEnvironmentSource });
        }

        /// <summary>Keeps the edited environment's name in step with the editor's name field.</summary>
        public void RenameEditedEnvironment(string name)
        {
            if (_environmentEditSnapshot is not null && _localEnvironmentName != name)
            {
                _localEnvironmentName = name;
                NotifyLocalEnvironmentChanged();
            }
        }

        /// <summary>
        /// Save (an existing modifiable item) or Save As / first save (a new item in the Settings folder, typed by the
        /// inventory subtype): doApplyUpdateInventory, llfloatereditenvironmentbase.cpp:314-327. Returns the item.
        /// </summary>
        public Task<InventoryItem> SaveEnvironmentSettingsAsync(SettingsEditorKind kind, LlsdXml.Map frame, string name, InventoryItem? existing, ObjectItemTarget? inObject = null) =>
            SaveSettingsDocumentAsync((byte)kind, WorldSettingsEditorFields.Document(kind, frame, name.Trim()), name, existing, inObject);

        /// <summary>
        /// Saves a complete settings document (sky, water or day cycle; <paramref name="settingsType"/> 0/1/2): over
        /// <paramref name="existing"/>, in <paramref name="inObject"/> when it is there, or into a new item in the Settings folder
        /// created with that subtype.
        /// </summary>
        public async Task<InventoryItem> SaveSettingsDocumentAsync(byte settingsType, LlsdXml.Map document, string name, InventoryItem? existing, ObjectItemTarget? inObject = null)
        {
            if (_session.Client is not { } client)
            {
                throw new InvalidOperationException("Not connected.");
            }

            name = name.Trim();
            var token = _sessionLifetime.Token;
            if (existing is not null && inObject is not null)
            {
                var inside = await client.Objects.SaveSettingsAsync(inObject.ObjectId, existing.Id, document, token).ConfigureAwait(true);
                DiagnosticsHub.Record("environment-edit", "Environment settings saved in an object.", new { settingsType, name, itemId = existing.Id, assetId = inside, inObject.ObjectId });
                inObject.Saved?.Invoke();
                return existing with { AssetId = inside };
            }

            var item = existing;
            int? createdFlags = null;
            if (item is null)
            {
                var skeleton = client.Inventory.GetSkeleton();
                var folderId = skeleton?.Folders.FirstOrDefault(folder => folder.PreferredType == 56)?.Id ?? skeleton?.RootId ?? Guid.Empty;
                item = await client.Inventory.CreateSettingsAsync(folderId, name, string.Empty, token, settingsType).ConfigureAwait(true);
                InventoryCache.RememberItemInFolder(item.ParentId, item, InventorySource.Personal);
                createdFlags = item.Flags;
            }

            var assetId = await client.Inventory.SaveSettingsAsync(item.Id, document, token).ConfigureAwait(true);
            item = item with { Name = name, AssetId = assetId, Flags = ((item.Flags ?? 0) & ~0xFF) | settingsType };
            InventoryCache.RememberItemInFolder(item.ParentId, item, InventorySource.Personal);
            EnvironmentSettingsSaved?.Invoke(this, EventArgs.Empty);
            DiagnosticsHub.Record("environment-edit", "Environment settings saved.", new { settingsType, name, itemId = item.Id, assetId, created = existing is null, createdFlags });
            return item;
        }

        /// <summary>Reads a settings item's document (sky/water frame) for editing.</summary>
        public async Task<LlsdXml.Map?> LoadEnvironmentSettingsAsync(InventoryItem item, InventorySource source, ObjectItemTarget? inObject = null)
        {
            if (_session.Client is not { } client)
            {
                return null;
            }

            if (inObject is not null)
            {
                return (await client.Objects.GetSettingsAsync(inObject.ObjectId, item.Id, _sessionLifetime.Token).ConfigureAwait(true)).Settings as LlsdXml.Map;
            }

            var assetId = item.AssetId ?? Guid.Empty;
            var bytes = assetId != Guid.Empty
                ? await client.Inventory.GetAssetAsync(assetId, ViewerAssetType.Settings, _sessionLifetime.Token).ConfigureAwait(true)
                : source == InventorySource.Personal
                    ? (await client.Inventory.GetSettingsAssetAsync(item.Id, _sessionLifetime.Token).ConfigureAwait(true)).Asset
                    : null;
            return bytes is null ? null : SettingsCodec.Decode(bytes) as LlsdXml.Map;
        }

        private void InstallEditedFrame(SettingsEditorKind kind, LlsdXml.Map frame)
        {
            if (kind == SettingsEditorKind.Sky)
            {
                _personalSky = frame;
            }
            else
            {
                _localWater = frame;
            }
        }

        /// <summary>
        /// Rebuilds the local environment document and re-resolves the lighting without a transition, texture queue or
        /// immediate probe recapture (probes follow once the edits pause).
        /// </summary>
        private void RefreshLocalEnvironmentLive()
        {
            if (BuildPersonalEnvironmentSettings() is not { } settings)
            {
                return;
            }

            _environmentSettings = settings;
            _environmentTransitionFrom = null;
            _environmentTransitionTimer.Stop();
            _lastEnvironmentPosition = double.NaN;
            _lastEnvironmentTrack = -1;
            RefreshEnvironmentLighting();
            if (_personalProbeTimer is null)
            {
                _personalProbeTimer = new global::Avalonia.Threading.DispatcherTimer { Interval = PersonalProbeRefreshDelay };
                _personalProbeTimer.Tick += (_, _) =>
                {
                    _personalProbeTimer!.Stop();
                    RenderScene.MarkProbesStale();
                };
            }

            _personalProbeTimer.Stop();
            _personalProbeTimer.Start();
        }
    }
}
