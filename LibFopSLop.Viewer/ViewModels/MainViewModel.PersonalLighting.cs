using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Personal lighting (<c>LLFloaterEnvironmentAdjust</c>): opening it freezes the sky now showing into a local
    /// fixed sky (<c>captureCurrentEnvironment</c>, llfloaterenvironmentadjust.cpp:214-246) that wins over experience,
    /// parcel and region environments (ENV_LOCAL is ahead of ENV_PUSH in LLEnvironment's selection order) and stays
    /// across region changes until Reset (<c>clearEnvironment(ENV_LOCAL)</c>, :248-262). Edits rebuild only the sky
    /// document and re-resolve the lighting sample (uniforms); reflection probes are re-captured once the edits pause,
    /// and no geometry is rebuilt.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private static readonly TimeSpan PersonalProbeRefreshDelay = TimeSpan.FromMilliseconds(250);
        private LlsdXml.Map? _personalSky;
        private DispatcherTimer? _personalProbeTimer;

        // The rest of ENV_LOCAL (EV1): a day cycle applied from inventory, a fixed water, and the generation that
        // drops a settings asset still downloading when a newer apply or a reset supersedes it.
        private EnvironmentSettings? _localDay;
        private LlsdXml.Map? _localWater;
        private string? _localEnvironmentName;
        private int _localEnvironmentGeneration;

        public event EventHandler? PersonalLightingRequested;

        /// <summary>World > Environment > My Environments (EV1).</summary>
        public event EventHandler? MyEnvironmentsRequested;

        public void RequestMyEnvironments()
        {
            if (RlvPermits(RlvViewerFeature.Environment) == false)
            {
                return;
            }

            MyEnvironmentsRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// World, Environment (menu_viewer.xml:940-1007): the shared environment (0), sunrise, midday, sunset or midnight (4).
        /// Each replaces a sky, water or day cycle of one's own, as they are all the local environment there.
        /// </summary>
        public void ChooseEnvironment(int time)
        {
            if (RlvPermits(RlvViewerFeature.Environment) == false)
            {
                return;
            }

            ResetPersonalLighting();
            WorldEnvironmentTime = time;
            Announcer.Announce(time switch
            {
                1 => "Sunrise.",
                2 => "Midday.",
                3 => "Sunset.",
                4 => "Midnight.",
                _ => "Shared environment.",
            }, AnnouncementPriority.Polite);
        }

        public void RequestPersonalLighting()
        {
            if (RlvPermits(RlvViewerFeature.Environment) == false)
            {
                return;
            }

            PersonalLightingRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>True while a personal sky overrides the shared environment.</summary>
        public bool PersonalLightingActive => _personalSky is not null;

        /// <summary>True while any local environment (day, sky or water) overrides the shared environment.</summary>
        public bool LocalEnvironmentActive => _personalSky is not null || _localWater is not null || _localDay is not null;

        /// <summary>The applied item's name, or "Personal lighting" for a captured sky; null when shared.</summary>
        public string? LocalEnvironmentName => LocalEnvironmentActive ? _localEnvironmentName ?? "Personal lighting" : null;

        /// <summary>
        /// Settings item "Apply Only To Myself" (<c>apply_settings_local</c>, llinventorybridge.cpp:7909-7917, and My
        /// Environments' DoApply local, llfloatermyenvironment.cpp:322-327): loads the settings asset and makes it the
        /// local environment instantly. As in <c>LLEnvironment::setEnvironment(ENV_LOCAL, settings)</c>
        /// (llenvironment.cpp:1249-1286) a day cycle replaces the layer (the local day's length, else the 4 h default),
        /// while a sky or water becomes the fixed sky or water and keeps the other half the layer already had.
        /// </summary>
        public async Task<bool> ApplyLocalEnvironmentAsync(InventoryItem item, InventorySource source)
        {
            ArgumentNullException.ThrowIfNull(item);
            var assetId = item.AssetId ?? Guid.Empty;
            if (_session.Client is null || (assetId == Guid.Empty && source != InventorySource.Personal))
            {
                return false;
            }

            // @setenv: only the restricting scripts change the environment
            return RlvPermits(RlvViewerFeature.Environment)
                && await LoadLocalEnvironmentAsync(item.Id, assetId, item.Name).ConfigureAwait(true);
        }

        /// <summary>Loads a settings asset, or with no asset id a personal settings item, into the local environment.</summary>
        private async Task<bool> LoadLocalEnvironmentAsync(Guid itemId, Guid assetId, string name)
        {
            if (_session.Client is not { } client)
            {
                return false;
            }

            var generation = ++_localEnvironmentGeneration;
            try
            {
                // A cached row can lack its asset id; a personal item is then read through its item id.
                var bytes = assetId != Guid.Empty
                    ? await client.Inventory.GetAssetAsync(assetId, ViewerAssetType.Settings, _sessionLifetime.Token).ConfigureAwait(true)
                    : (await client.Inventory.GetSettingsAssetAsync(itemId, _sessionLifetime.Token).ConfigureAwait(true)).Asset;
                if (generation != _localEnvironmentGeneration)
                {
                    return false;
                }

                if (SettingsCodec.Decode(bytes) is not LlsdXml.Map root || ApplyLocalSettings(root, name) == false)
                {
                    throw new FormatException("The settings asset is not a sky, water or day cycle.");
                }

                return true;
            }
            catch (Exception exception) when (exception is GridException or FormatException or InvalidOperationException or ArgumentException)
            {
                // FailedToFindSettings (onSetEnvAssetLoaded, llenvironment.cpp:1305-1316).
                AddSystemMessage($"Unable to load the settings for {name}.", ChatMessageKind.System);
                DiagnosticsHub.Record("local-environment", "Local environment asset unavailable.", new { assetId, name, error = exception.Message });
                return false;
            }
        }

        /// <summary>Installs one decoded settings document into the local layer (no download).</summary>
        internal bool ApplyLocalSettings(LlsdXml.Map root, string name)
        {
            if (LayerLocalSettings(root, name, _localDay, _personalSky, _localWater) is not { } layer)
            {
                return false;
            }

            (_localDay, _personalSky, _localWater) = layer;
            _localEnvironmentName = name;
            _localEnvironmentGeneration++;
            ApplyEnvironmentSelection(0);
            RenderScene.MarkProbesStale();
            NotifyLocalEnvironmentChanged();
            DiagnosticsHub.Record("local-environment", "Local environment applied.", new { name, type = SettingsCodec.ReadType(root), source = ActiveEnvironmentSource });
            return true;
        }

        /// <summary>
        /// The local layer after applying one settings document (llenvironment.cpp:1249-1286): a day cycle replaces the
        /// layer and keeps the previous local day's length/offset (else the 4 h / 16 h defaults); a sky or water replaces
        /// only that half. Null when the document is none of the three.
        /// </summary>
        internal static (EnvironmentSettings? Day, LlsdXml.Map? Sky, LlsdXml.Map? Water)? LayerLocalSettings(
            LlsdXml.Map root,
            string name,
            EnvironmentSettings? day,
            LlsdXml.Map? sky,
            LlsdXml.Map? water)
        {
            var type = SettingsCodec.ReadType(root);
            if (string.Equals(type, "daycycle", StringComparison.OrdinalIgnoreCase))
            {
                return EnvironmentSettings.ReadDayCycle(
                        root,
                        day?.DayLength ?? EnvironmentSettings.DefaultDayLength,
                        day?.DayOffset ?? EnvironmentSettings.DefaultDayOffset) is { } newDay
                    ? (newDay with { Name = name }, null, null)
                    : null;
            }

            if (string.Equals(type, "sky", StringComparison.OrdinalIgnoreCase))
            {
                return (day, root, water);
            }

            return string.Equals(type, "water", StringComparison.OrdinalIgnoreCase) ? (day, sky, root) : null;
        }

        /// <summary>
        /// The local environment document: an applied day cycle as is, or the fixed sky and/or water over the local day
        /// (else the shared parcel/region document). The half that is not fixed stays live rather than frozen.
        /// </summary>
        internal static EnvironmentSettings? ComposeLocalEnvironment(
            EnvironmentSettings? day,
            LlsdXml.Map? sky,
            LlsdXml.Map? water,
            EnvironmentSettings? shared,
            string? name)
        {
            if (sky is null && water is null)
            {
                return day;
            }

            var baseSettings = day ?? shared;
            return MergePushedEnvironment(baseSettings, sky, water, baseSettings?.DayLength ?? 14400, baseSettings?.DayOffset ?? 0) with
            {
                Name = name ?? "Personal lighting",
                TrackAltitudes = [],
            };
        }

        private void NotifyLocalEnvironmentChanged()
        {
            OnPropertyChanged(nameof(PersonalLightingActive));
            OnPropertyChanged(nameof(LocalEnvironmentActive));
            OnPropertyChanged(nameof(LocalEnvironmentName));
        }

        /// <summary>Freezes the current parcel/region sky as the personal sky (no-op when one is active).</summary>
        public bool BeginPersonalLighting()
        {
            if (_personalSky is not null)
            {
                return true;
            }

            // captureCurrentEnvironment (llfloaterenvironmentadjust.cpp:214-246) freezes the local day's sky when one
            // is applied, otherwise the shared one.
            var baseSettings = _localDay ?? _parcelEnvironmentSettings ?? _regionEnvironmentSettings ?? _environmentSettings;
            if (baseSettings is null
                || WorldPersonalSky.Capture(baseSettings, TrueTime.UtcNow, EffectiveForcedEnvironmentPosition, CurrentEnvironmentAltitude) is not { } sky)
            {
                return false;
            }

            _personalSky = sky;
            ApplyEnvironmentSelection(0);
            NotifyLocalEnvironmentChanged();
            DiagnosticsHub.Record("personal-lighting", "Personal lighting captured.", new { source = baseSettings.Name });
            return true;
        }

        /// <summary>
        /// Clears the whole local environment (<c>clearEnvironment(ENV_LOCAL)</c>, llfloaterenvironmentadjust.cpp:248-262
        /// and World > Environment > Use Shared Environment); the shared environment returns instantly.
        /// </summary>
        public void ResetPersonalLighting()
        {
            _localEnvironmentGeneration++;
            if (LocalEnvironmentActive == false)
            {
                return;
            }

            _personalSky = null;
            _localWater = null;
            _localDay = null;
            _localEnvironmentName = null;
            _personalProbeTimer?.Stop();
            ApplyEnvironmentSelection(0);
            RenderScene.MarkProbesStale();
            NotifyLocalEnvironmentChanged();
            DiagnosticsHub.Record("personal-lighting", "Personal lighting reset.", new { source = ActiveEnvironmentSource });
        }

        /// <summary>Forgets the local layer at session end without touching the renderer.</summary>
        private void ClearLocalEnvironmentState()
        {
            _personalSky = null;
            _localWater = null;
            _localDay = null;
            _localEnvironmentName = null;
            _localEnvironmentGeneration++;
        }

        public float? GetPersonalSkyValue(string id)
        {
            return _personalSky is { } sky ? WorldPersonalSky.Get(sky, id) : null;
        }

        /// <summary>Applies one control change to the personal sky and re-resolves the lighting.</summary>
        public void SetPersonalSkyValue(string id, float value)
        {
            if (_personalSky is not { } sky)
            {
                return;
            }

            _personalSky = WorldPersonalSky.Set(sky, id, value);
            // An edit is not a document change: no transition, texture queue or immediate probe recapture.
            RefreshLocalEnvironmentLive();
        }

        /// <summary>The controls of the personal lighting window for its sky or its water, showing what is there now.</summary>
        internal EnvironmentFieldSet CreatePersonalFields(SettingsEditorKind kind)
        {
            var isSky = kind == SettingsEditorKind.Sky;
            var fields = isSky
                ? WorldPersonalSky.Fields.Select(static field => new SettingsEditorField(field.Id, field.Label, string.Empty, field.Minimum, field.Maximum)).ToArray()
                : [];
            var texture = isSky ? new SettingsEditorTexture("cloud_id", "Cloud image", string.Empty) : new SettingsEditorTexture("normal_map", "Water image", string.Empty);
            var set = new EnvironmentFieldSet(kind, fields, [texture], SetPersonalSkyValue, (key, id) => SetPersonalTexture(kind, key, id), MayShowAssetId);
            if (CurrentPersonalFrame(kind) is { } frame)
            {
                set.Load(frame);
            }

            return set;
        }

        private LlsdXml.Map? CurrentPersonalFrame(SettingsEditorKind kind)
        {
            if (GetEditedEnvironmentFrame(kind) is { } own)
            {
                return own;
            }

            var shown = _localDay ?? _parcelEnvironmentSettings ?? _regionEnvironmentSettings ?? _environmentSettings;
            return kind == SettingsEditorKind.Sky || shown is null ? null
                : WorldSettingsEditorFields.CaptureWater(shown, TrueTime.UtcNow, EffectiveForcedEnvironmentPosition);
        }

        /// <summary>onCloudMapChanged and onWaterMapChanged; the water stays the shared one until its image is changed.</summary>
        private void SetPersonalTexture(SettingsEditorKind kind, string key, Guid id)
        {
            // Nothing after a reset
            if (_personalSky is null || CurrentPersonalFrame(kind) is not { } frame)
            {
                return;
            }

            SetEditedEnvironmentFrame(kind, WorldSettingsEditorFields.SetTexture(frame, key, id), texturesChanged: true);
            DiagnosticsHub.Record("personal-lighting", "Personal texture set.", new { key, id });
        }

        /// <summary>
        /// The local environment document: an applied day cycle as is, or the fixed sky and/or water over the local day
        /// (else the parcel/region document). The half that is not fixed stays live rather than frozen (see docs/viewer.md).
        /// </summary>
        private EnvironmentSettings? BuildPersonalEnvironmentSettings() =>
            ComposeLocalEnvironment(_localDay, _personalSky, _localWater, _parcelEnvironmentSettings ?? _regionEnvironmentSettings, _localEnvironmentName);
    }
}
