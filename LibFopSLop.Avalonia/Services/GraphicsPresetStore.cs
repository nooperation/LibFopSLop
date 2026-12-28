using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Graphics presets (GP1, <c>LLPresetsManager</c>, llpresetsmanager.cpp:265-520): named snapshots of the graphics
    /// settings in <c>presets/graphic/&lt;escaped name&gt;.json</c>. "Default" is built in (a fresh ViewerSettings, the
    /// counterpart of the hardware-recommended default file) and can be neither overwritten nor deleted.
    /// </summary>
    public sealed class GraphicsPresetStore
    {
        public const string DefaultName = "Default";

        /// <summary>
        /// The graphics settings a preset covers: what the World preferences tab and the 3D quality overlay change (upstream
        /// stores every control of the Graphics panel, LLFloaterPreference::getControlNames).
        /// </summary>
        public static IReadOnlyList<string> SettingNames { get; } =
        [
            nameof(ViewerSettings.WorldQualityLevel),
            nameof(ViewerSettings.WorldQualityAuto),
            nameof(ViewerSettings.WorldVolumeLodBias),
            nameof(ViewerSettings.WorldDrawDistance),
            nameof(ViewerSettings.WorldMaximumFrameRate),
            nameof(ViewerSettings.WorldRenderScale),
            nameof(ViewerSettings.WorldDynamicRenderResolution),
            nameof(ViewerSettings.WorldTonemap),
            nameof(ViewerSettings.WorldAntiAliasing),
            nameof(ViewerSettings.WorldDepthOfField),
            nameof(ViewerSettings.WorldScreenSpaceReflections),
            nameof(ViewerSettings.WorldCasSharpness),
            nameof(ViewerSettings.WorldAvatarImpostors),
            nameof(ViewerSettings.WorldAvatarMaxComplexity),
            nameof(ViewerSettings.WorldAvatarMaxAttachmentArea),
            nameof(ViewerSettings.WorldRenderAttachedLights),
            nameof(ViewerSettings.WorldRenderAttachedParticles),
            nameof(ViewerSettings.WorldParticleLimit),
            nameof(ViewerSettings.WorldHidePlants),
            nameof(ViewerSettings.NeighborRegionLimit),
        ];

        private static readonly IReadOnlyDictionary<string, PropertyInfo> s_properties = SettingNames.ToDictionary(
            name => name,
            name => typeof(ViewerSettings).GetProperty(name) ?? throw new InvalidOperationException($"ViewerSettings.{name} is missing."),
            StringComparer.Ordinal);

        public GraphicsPresetStore(string directory)
        {
            Directory = directory;
        }

        public static GraphicsPresetStore ForViewer() => new(Path.Combine(ViewerPaths.RootDirectory, "presets", "graphic"));

        public string Directory { get; }

        /// <summary>"Default" first, then the saved presets by name (loadPresetNamesFromDir with DEFAULT_TOP).</summary>
        public IReadOnlyList<string> Names()
        {
            var names = new List<string> { DefaultName };
            if (System.IO.Directory.Exists(Directory))
            {
                names.AddRange(System.IO.Directory.EnumerateFiles(Directory, "*.json")
                    .Select(path => Uri.UnescapeDataString(Path.GetFileNameWithoutExtension(path)))
                    .Where(name => IsDefault(name) == false && name.Length > 0)
                    .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase));
            }

            return names;
        }

        public static bool IsDefault(string name) => string.Equals(name.Trim(), DefaultName, StringComparison.OrdinalIgnoreCase);

        /// <summary>savePreset: refuses "Default" and empty names; overwrites an existing preset of the same name.</summary>
        public bool Save(string name, ViewerSettings settings)
        {
            name = name.Trim();
            if (name.Length == 0 || IsDefault(name))
            {
                return false;
            }

            var json = new JsonObject();
            foreach (var (key, property) in s_properties)
            {
                json[key] = JsonSerializer.SerializeToNode(property.GetValue(settings), property.PropertyType, ViewerSettings.SerializerOptions);
            }

            OwnFiles.Replace(PathOf(name), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }

        /// <summary>The preset's values by setting name, or null when it does not exist or cannot be read.</summary>
        public IReadOnlyDictionary<string, object?>? Load(string name)
        {
            if (IsDefault(name))
            {
                var defaults = new ViewerSettings();
                return s_properties.ToDictionary(pair => pair.Key, pair => pair.Value.GetValue(defaults), StringComparer.Ordinal);
            }

            try
            {
                var path = PathOf(name.Trim());
                if (File.Exists(path) == false || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject json)
                {
                    return null;
                }

                var values = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var (key, node) in json)
                {
                    // Unknown keys (a newer or older preset) are ignored, as loadFromFile skips unknown controls.
                    if (s_properties.TryGetValue(key, out var property))
                    {
                        values[key] = node.Deserialize(property.PropertyType, ViewerSettings.SerializerOptions);
                    }
                }

                return values;
            }
            catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
            {
                return null;
            }
        }

        /// <summary>deletePreset: the default cannot be deleted.</summary>
        public bool Delete(string name)
        {
            if (IsDefault(name))
            {
                return false;
            }

            var path = PathOf(name.Trim());
            if (File.Exists(path) == false)
            {
                return false;
            }

            File.Delete(path);
            return true;
        }

        /// <summary>True when every value the preset stores equals the current setting.</summary>
        public static bool Matches(IReadOnlyDictionary<string, object?> preset, ViewerSettings settings) =>
            preset.All(pair => s_properties.TryGetValue(pair.Key, out var property) && Equals(property.GetValue(settings), pair.Value));

        internal static PropertyInfo Property(string name) => s_properties[name];

        /// <summary>
        /// The graphics bundle lite mode applies (not an official preset): the Low tier at three quarters of the
        /// window resolution, adapted to the frame time, a 64 m draw distance, no post effects, impostors on and
        /// attachment lights off. Settings it does not name keep their values.
        /// </summary>
        public static IReadOnlyDictionary<string, object?> LiteValues { get; } = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [nameof(ViewerSettings.WorldQualityLevel)] = 0,
            [nameof(ViewerSettings.WorldQualityAuto)] = false,
            [nameof(ViewerSettings.WorldDrawDistance)] = 64,
            [nameof(ViewerSettings.WorldRenderScale)] = 0.75,
            [nameof(ViewerSettings.WorldDynamicRenderResolution)] = true,
            [nameof(ViewerSettings.WorldTonemap)] = false,
            [nameof(ViewerSettings.WorldAntiAliasing)] = 0,
            [nameof(ViewerSettings.WorldDepthOfField)] = false,
            [nameof(ViewerSettings.WorldScreenSpaceReflections)] = false,
            [nameof(ViewerSettings.WorldAvatarImpostors)] = true,
            [nameof(ViewerSettings.WorldRenderAttachedLights)] = false,
        };

        /// <summary>What ultra-lite sets on top of <see cref="LiteValues"/>.</summary>
        public static IReadOnlyDictionary<string, object?> UltraLiteValues { get; } = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [nameof(ViewerSettings.WorldDrawDistance)] = 48,
        };

        /// <summary>The current value of every covered setting, in the form a preset file stores.</summary>
        public static Dictionary<string, JsonElement> Capture(ViewerSettings settings)
        {
            var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var (key, property) in s_properties)
            {
                values[key] = JsonSerializer.SerializeToElement(property.GetValue(settings), property.PropertyType, ViewerSettings.SerializerOptions);
            }

            return values;
        }

        /// <summary>Typed values from <see cref="Capture"/>'s form; unknown names and unreadable values are skipped.</summary>
        public static IReadOnlyDictionary<string, object?> Restore(IReadOnlyDictionary<string, JsonElement> captured)
        {
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (key, element) in captured)
            {
                if (s_properties.TryGetValue(key, out var property) == false)
                {
                    continue;
                }

                try
                {
                    values[key] = element.Deserialize(property.PropertyType, ViewerSettings.SerializerOptions);
                }
                catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
                {
                }
            }

            return values;
        }

        private string PathOf(string name) => Path.Combine(Directory, Uri.EscapeDataString(name) + ".json");
    }
}
