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

            _settings.GraphicsPresetActive = GraphicsPresetStore.IsDefault(name) ? GraphicsPresetStore.DefaultName : name.Trim();
            ApplyPreferences();
            OnPropertyChanged(nameof(WorldDrawDistanceIndex));
            OnPropertyChanged(nameof(WorldMaximumFrameRateIndex));
            DiagnosticsHub.Record("graphics-preset", $"Loaded graphics preset \"{name}\".", new { name, loaded = true, values.Count });
            return true;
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
