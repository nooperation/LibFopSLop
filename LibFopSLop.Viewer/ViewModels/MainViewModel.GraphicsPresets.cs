using System.Globalization;
using System.Reflection;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Graphics presets (GP1, <c>LLPresetsManager</c> save/load/delete with <c>PresetGraphicActive</c>). A preset is applied
    /// through the same view-model properties the graphics controls use, so each value keeps its side effects (texture
    /// budget, simulator draw distance, render-scale refresh); settings without such a property are written directly
    /// and picked up by <see cref="ApplyPreferences"/>.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private GraphicsPresetStore? _graphicsPresets;

        public GraphicsPresetStore GraphicsPresets => _graphicsPresets ??= GraphicsPresetStore.ForViewer();

        /// <summary>
        /// The preset the current graphics settings came from, or empty once any covered setting differs from it (the
        /// pulldown's check mark; upstream clears PresetGraphicActive when a graphics control is changed,
        /// llfloaterpreference.cpp:2581-2588). Compared on demand, so no setter needs to know about presets.
        /// </summary>
        public string ActiveGraphicsPreset
        {
            get
            {
                var name = _settings.GraphicsPresetActive;
                if (string.IsNullOrEmpty(name))
                {
                    return string.Empty;
                }

                return GraphicsPresets.Load(name) is { } values && GraphicsPresetStore.Matches(values, _settings) ? name : string.Empty;
            }
        }

        public bool SaveGraphicsPreset(string name)
        {
            name = name.Trim();
            if (GraphicsPresets.Save(name, _settings) == false)
            {
                DiagnosticsHub.Record("graphics-preset", $"Preset \"{name}\" was not saved.", new { name, saved = false });
                return false;
            }

            _settings.GraphicsPresetActive = name;
            _settings.Save();
            DiagnosticsHub.Record("graphics-preset", $"Saved graphics preset \"{name}\".", new { name, saved = true });
            return true;
        }

        public bool LoadGraphicsPreset(string name)
        {
            if (GraphicsPresets.Load(name) is not { } values)
            {
                DiagnosticsHub.Record("graphics-preset", $"Preset \"{name}\" could not be loaded.", new { name, loaded = false });
                return false;
            }

            ApplyGraphicsValues(values);
            _settings.GraphicsPresetActive = GraphicsPresetStore.IsDefault(name) ? GraphicsPresetStore.DefaultName : name.Trim();
            ApplyPreferences();
            OnPropertyChanged(nameof(WorldDrawDistanceIndex));
            OnPropertyChanged(nameof(WorldMaximumFrameRateIndex));
            DiagnosticsHub.Record("graphics-preset", $"Loaded graphics preset \"{name}\".", new { name, loaded = true, values.Count });
            return true;
        }

        private void ApplyGraphicsValues(IReadOnlyDictionary<string, object?> values)
        {
            foreach (var (key, value) in values)
            {
                if (typeof(MainViewModel).GetProperty(key, BindingFlags.Public | BindingFlags.Instance) is { CanWrite: true } property
                    && property.SetMethod?.IsPublic == true)
                {
                    property.SetValue(this, value is null || property.PropertyType.IsInstanceOfType(value)
                        ? value
                        : Convert.ChangeType(value, Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType, CultureInfo.InvariantCulture));
                }
                else
                {
                    GraphicsPresetStore.Property(key).SetValue(_settings, value);
                }
            }
        }

        /// <summary>
        /// Lite mode (<see cref="ViewerSettings.WorldLiteMode"/>, not an official feature): for weak machines and small
        /// screens. Turning it on remembers the current graphics settings, applies
        /// <see cref="GraphicsPresetStore.LiteValues"/> and switches the viewport's lite render path on; turning it off
        /// puts the remembered settings back. Graphics settings changed while it is on apply as usual and are
        /// replaced by the remembered ones when it is turned off.
        /// </summary>
        /// <summary>
        /// The lite mode value the switch below last applied (at start, the stored one). The Debug settings editor
        /// writes the stored flag directly, so afterwards the flag cannot say whether the switch has to run.
        /// </summary>
        private bool _liteModeApplied;

        /// <summary>The same for <see cref="WorldUltraLite"/>.</summary>
        private bool _ultraLiteApplied;

        public bool WorldLiteMode
        {
            get => _settings.WorldLiteMode;
            set
            {
                if (_settings.WorldLiteMode == value)
                {
                    return;
                }

                IReadOnlyDictionary<string, object?> values;
                if (value == true)
                {
                    // A record that is already there holds the settings from before lite mode: never replace it
                    // with a capture of the lite values themselves.
                    _settings.WorldLiteRestore ??= GraphicsPresetStore.Capture(_settings);
                    values = GraphicsPresetStore.LiteValues;
                }
                else
                {
                    values = _settings.WorldLiteRestore is { } restore
                        ? GraphicsPresetStore.Restore(restore)
                        : new Dictionary<string, object?>();
                    _settings.WorldLiteRestore = null;
                }

                _settings.WorldLiteMode = value;
                _liteModeApplied = value;
                if (value == false)
                {
                    _settings.WorldUltraLite = false;
                    _ultraLiteApplied = false;
                    // Texture loads that lite mode held back until a mesh referenced them.
                    RenderScene.ReleaseDeferredTextures();
                    ReleaseLiteDeferredGeometry();
                }

                ApplyGraphicsValues(values);
                ApplyPreferences();
                _settings.Save();
                OnPropertyChanged();
                OnPropertyChanged(nameof(WorldUltraLite));
                Login.RefreshWorld();
                OnPropertyChanged(nameof(WorldDrawDistanceIndex));
                OnPropertyChanged(nameof(WorldMaximumFrameRateIndex));
                DiagnosticsHub.Record("world-renderer", value ? "Lite mode on." : "Lite mode off.", new { liteMode = value, values.Count });
            }
        }

        /// <summary>
        /// Ultra-lite (<see cref="ViewerSettings.WorldUltraLite"/>). It includes lite mode: turning it on turns that on,
        /// turning it off goes back to lite mode, and turning lite mode off ends both.
        /// </summary>
        public bool WorldUltraLite
        {
            get => _settings.WorldUltraLite && _settings.WorldLiteMode;
            set
            {
                if (WorldUltraLite == value)
                {
                    return;
                }

                if (value)
                {
                    WorldLiteMode = true;
                }

                _settings.WorldUltraLite = value;
                _ultraLiteApplied = value;
                ApplyGraphicsValues(value ? GraphicsPresetStore.UltraLiteValues : GraphicsPresetStore.LiteValues);
                ApplyPreferences();
                _settings.Save();
                OnPropertyChanged();
                Login.RefreshWorld();
                OnPropertyChanged(nameof(WorldDrawDistanceIndex));
                DiagnosticsHub.Record("world-renderer", value ? "Ultra-lite on." : "Ultra-lite off.", new { ultraLite = value });
            }
        }

        /// <summary>
        /// After a setting was written straight into <see cref="Settings"/> (Debug settings), raises PropertyChanged for
        /// the same-named view-model property, if any, so bindings such as the viewport's draw distance see it at once.
        /// </summary>
        public void NotifySettingChanged(string settingName)
        {
            if (settingName == nameof(ViewerSettings.HideGroupTitle))
            {
                _ = SendHideGroupTitleAsync();
            }

            if (settingName == nameof(ViewerSettings.WorldLiteMode))
            {
                // Written directly: run the real switch (graphics bundle, restore record) for the new value, but
                // only when it differs from what the switch last applied. Committing the value it already had
                // used to run the switch again, and turning "on" twice captured the lite values as the settings
                // to go back to.
                var wanted = _settings.WorldLiteMode;
                if (wanted != _liteModeApplied)
                {
                    _settings.WorldLiteMode = _liteModeApplied;
                    WorldLiteMode = wanted;
                }

                return;
            }

            if (settingName == nameof(ViewerSettings.WorldUltraLite))
            {
                // As above. Without lite mode the switch counts as off whatever is stored, so a stored value that
                // is not the one last applied would stay behind.
                var wanted = _settings.WorldUltraLite;
                if (wanted != _ultraLiteApplied)
                {
                    _settings.WorldUltraLite = _ultraLiteApplied;
                    WorldUltraLite = wanted;
                }

                return;
            }

            if (typeof(MainViewModel).GetProperty(settingName, BindingFlags.Public | BindingFlags.Instance) is not null)
            {
                OnPropertyChanged(settingName);
            }
        }

        public bool DeleteGraphicsPreset(string name)
        {
            var deleted = GraphicsPresets.Delete(name);
            if (deleted && string.Equals(_settings.GraphicsPresetActive, name.Trim(), StringComparison.Ordinal))
            {
                _settings.GraphicsPresetActive = string.Empty;
                _settings.Save();
            }

            DiagnosticsHub.Record("graphics-preset", deleted ? $"Deleted graphics preset \"{name}\"." : $"Preset \"{name}\" was not deleted.", new { name, deleted });
            return deleted;
        }
    }
}
