using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>Which fixed settings document an editor edits (LLSettingsType sky 0 / water 1).</summary>
    public enum SettingsEditorKind
    {
        Sky = 0,
        Water = 1,
    }

    /// <summary>One slider: <c>Key</c> or <c>Key.component</c>, its tab, label and UI range.</summary>
    public sealed record SettingsEditorField(string Id, string Label, string Tab, float Minimum, float Maximum);

    /// <summary>One texture id control (LLTextureCtrl): the settings key holding the UUID.</summary>
    public sealed record SettingsEditorTexture(string Key, string Label, string Tab);

    /// <summary>
    /// The fixed sky and water editors' controls (EV2, <c>LLFloaterFixedEnvironment</c>, llfloaterfixedenvironment.cpp;
    /// panels llpaneleditsky.cpp and llpaneleditwater.cpp with panel_settings_sky_atmos/clouds/sunmoon.xml and
    /// panel_settings_water.xml ranges). Colours are split into R/G/B sliders like Personal lighting; trackballs and XY
    /// pads are their component sliders. Sky values go through <see cref="WorldPersonalSky"/> (same scales and legacy_haze
    /// placement as the official setters); water has its own table here.
    /// </summary>
    public static class WorldSettingsEditorFields
    {
        public const string AtmosphereTab = "Atmosphere & Lighting";
        public const string CloudsTab = "Clouds";
        public const string SunMoonTab = "Sun & Moon";
        public const string DensityTab = "Density";
        public const string WaterTab = "Water";
        public const string WavesTab = "Waves & Reflection";

        public static IReadOnlyList<SettingsEditorField> Sky { get; } =
        [
            new("ambient.0", "Ambient red", AtmosphereTab, 0f, 1f), new("ambient.1", "Ambient green", AtmosphereTab, 0f, 1f), new("ambient.2", "Ambient blue", AtmosphereTab, 0f, 1f),
            new("blue_horizon.0", "Blue horizon red", AtmosphereTab, 0f, 1f), new("blue_horizon.1", "Blue horizon green", AtmosphereTab, 0f, 1f), new("blue_horizon.2", "Blue horizon blue", AtmosphereTab, 0f, 1f),
            new("blue_density.0", "Blue density red", AtmosphereTab, 0f, 1f), new("blue_density.1", "Blue density green", AtmosphereTab, 0f, 1f), new("blue_density.2", "Blue density blue", AtmosphereTab, 0f, 1f),
            new("haze_horizon", "Haze horizon", AtmosphereTab, 0f, 5f),
            new("haze_density", "Haze density", AtmosphereTab, 0f, 5f),
            new("moisture_level", "Moisture level", AtmosphereTab, 0f, 1f),
            new("droplet_radius", "Droplet radius", AtmosphereTab, 5f, 1000f),
            new("ice_level", "Ice level", AtmosphereTab, 0f, 1f),
            new("density_multiplier", "Density multiplier", AtmosphereTab, 0.0001f, 2f),
            new("distance_multiplier", "Distance multiplier", AtmosphereTab, 0.05f, 1000f),
            new("max_y", "Maximum altitude", AtmosphereTab, 0f, 10000f),
            new("reflection_probe_ambiance", "Reflection probe ambiance", AtmosphereTab, 0f, 10f),
            new("gamma", "Scene gamma", AtmosphereTab, 0f, 20f),

            new("cloud_color.0", "Cloud red", CloudsTab, 0f, 1f), new("cloud_color.1", "Cloud green", CloudsTab, 0f, 1f), new("cloud_color.2", "Cloud blue", CloudsTab, 0f, 1f),
            new("cloud_shadow", "Cloud coverage", CloudsTab, 0f, 1f),
            new("cloud_scale", "Cloud scale", CloudsTab, 0.01f, 3f),
            new("cloud_variance", "Cloud variance", CloudsTab, 0f, 1f),
            new("cloud_scroll_rate.0", "Cloud scroll X", CloudsTab, -30f, 30f),
            new("cloud_scroll_rate.1", "Cloud scroll Y", CloudsTab, -30f, 30f),
            new("cloud_pos_density1.0", "Cloud density X", CloudsTab, 0f, 1f),
            new("cloud_pos_density1.1", "Cloud density Y", CloudsTab, 0f, 1f),
            new("cloud_pos_density1.2", "Cloud density D", CloudsTab, 0f, 3f),
            new("cloud_pos_density2.0", "Cloud detail X", CloudsTab, 0f, 1f),
            new("cloud_pos_density2.1", "Cloud detail Y", CloudsTab, 0f, 1f),
            new("cloud_pos_density2.2", "Cloud detail D", CloudsTab, 0f, 1f),

            new("sunlight_color.0", "Sun and moon red", SunMoonTab, 0f, 1f), new("sunlight_color.1", "Sun and moon green", SunMoonTab, 0f, 1f), new("sunlight_color.2", "Sun and moon blue", SunMoonTab, 0f, 1f),
            new("sun_scale", "Sun scale", SunMoonTab, 0.25f, 20f),
            new("sun_azimuth", "Sun azimuth", SunMoonTab, 0f, 359.99f),
            new("sun_elevation", "Sun elevation", SunMoonTab, -90f, 90f),
            new("glow_focus", "Glow focus", SunMoonTab, -2f, 2f),
            new("glow_size", "Glow size", SunMoonTab, 0f, 1.99f),
            new("star_brightness", "Star brightness", SunMoonTab, 0f, 500f),
            new("moon_scale", "Moon scale", SunMoonTab, 0.25f, 20f),
            new("moon_azimuth", "Moon azimuth", SunMoonTab, 0f, 359.99f),
            new("moon_elevation", "Moon elevation", SunMoonTab, -90f, 90f),
            new("moon_brightness", "Moon brightness", SunMoonTab, 0f, 1f),

            // panel_settings_sky_density.xml ranges; ids are profile/term (WorldPersonalSky density path).
            new("rayleigh_config/exp_term", "Rayleigh exponential term", DensityTab, 0f, 1f),
            new("rayleigh_config/exp_scale", "Rayleigh exponential scale", DensityTab, -0.01f, 0.01f),
            new("rayleigh_config/linear_term", "Rayleigh linear term", DensityTab, 0f, 0.00001f),
            new("rayleigh_config/constant_term", "Rayleigh constant term", DensityTab, 0f, 1f),
            new("rayleigh_config/width", "Rayleigh max altitude", DensityTab, 1000f, 40000f),
            new("mie_config/exp_term", "Mie exponential term", DensityTab, 0f, 3f),
            new("mie_config/exp_scale", "Mie exponential scale", DensityTab, -0.01f, 0.01f),
            new("mie_config/linear_term", "Mie linear term", DensityTab, 0f, 0.000004f),
            new("mie_config/constant_term", "Mie constant term", DensityTab, 0f, 1f),
            new("mie_config/anisotropy", "Mie anisotropy factor", DensityTab, 0.2f, 1.8f),
            new("mie_config/width", "Mie max altitude", DensityTab, 1000f, 30000f),
            new("absorption_config/exp_term", "Absorption exponential term", DensityTab, 0f, 1f),
            new("absorption_config/exp_scale", "Absorption exponential scale", DensityTab, -1f, 1f),
            new("absorption_config/linear_term", "Absorption linear term", DensityTab, 0f, 1f),
            new("absorption_config/constant_term", "Absorption constant term", DensityTab, 0f, 1f),
            new("absorption_config/width", "Absorption max altitude", DensityTab, 1000f, 25000f),
        ];

        public static IReadOnlyList<SettingsEditorTexture> SkyTextures { get; } =
        [
            new("cloud_id", "Cloud texture", CloudsTab),
            new("sun_id", "Sun texture", SunMoonTab),
            new("moon_id", "Moon texture", SunMoonTab),
        ];

        public static IReadOnlyList<SettingsEditorField> Water { get; } =
        [
            new("water_fog_color.0", "Fog red", WaterTab, 0f, 1f), new("water_fog_color.1", "Fog green", WaterTab, 0f, 1f), new("water_fog_color.2", "Fog blue", WaterTab, 0f, 1f),
            new("water_fog_density", "Fog density exponent", WaterTab, 0.001f, 100f),
            new("underwater_fog_mod", "Underwater fog modifier", WaterTab, 0f, 20f),
            new("fresnel_scale", "Fresnel scale", WaterTab, 0f, 1f),
            new("fresnel_offset", "Fresnel offset", WaterTab, 0f, 1f),
            new("wave1_direction.0", "Large wave X", WavesTab, -20f, 20f),
            new("wave1_direction.1", "Large wave Y", WavesTab, -20f, 20f),
            new("wave2_direction.0", "Small wave X", WavesTab, -20f, 20f),
            new("wave2_direction.1", "Small wave Y", WavesTab, -20f, 20f),
            new("normal_scale.0", "Normal scale X", WavesTab, 0f, 10f),
            new("normal_scale.1", "Normal scale Y", WavesTab, 0f, 10f),
            new("normal_scale.2", "Normal scale Z", WavesTab, 0f, 10f),
            new("scale_above", "Refraction scale above", WavesTab, 0f, 3f),
            new("scale_below", "Refraction scale below", WavesTab, 0f, 3f),
            new("blur_multiplier", "Blur multiplier", WavesTab, 0f, 0.5f),
        ];

        public static IReadOnlyList<SettingsEditorTexture> WaterTextures { get; } =
        [
            new("normal_map", "Normal map", WavesTab),
        ];

        public static IReadOnlyList<SettingsEditorField> Fields(SettingsEditorKind kind) => kind == SettingsEditorKind.Sky ? Sky : Water;

        public static IReadOnlyList<SettingsEditorTexture> Textures(SettingsEditorKind kind) => kind == SettingsEditorKind.Sky ? SkyTextures : WaterTextures;

        public static string TypeName(SettingsEditorKind kind) => kind == SettingsEditorKind.Sky ? "sky" : "water";

        public static float Get(SettingsEditorKind kind, LlsdXml.Map frame, string id)
        {
            if (kind == SettingsEditorKind.Sky)
            {
                return WorldPersonalSky.Get(frame, id);
            }

            var (key, component) = SplitId(id);
            var (scale, defaults) = DescribeWater(key);
            var values = WorldPersonalSky.ReadValues(frame, key) ?? defaults;
            var index = Math.Max(component, 0);
            return (index < values.Length ? values[index] : defaults[Math.Min(index, defaults.Length - 1)]) / scale;
        }

        public static LlsdXml.Map Set(SettingsEditorKind kind, LlsdXml.Map frame, string id, float value)
        {
            if (kind == SettingsEditorKind.Sky)
            {
                return WorldPersonalSky.Set(frame, id, value);
            }

            var (key, component) = SplitId(id);
            var (scale, defaults) = DescribeWater(key);
            if (component < 0)
            {
                return WorldPersonalSky.With(frame, key, false, value * scale);
            }

            var current = WorldPersonalSky.ReadValues(frame, key) is { } existing && existing.Length >= defaults.Length
                ? (float[])existing.Clone()
                : (float[])defaults.Clone();
            current[component] = value * scale;
            return WorldPersonalSky.With(frame, key, false, current);
        }

        public static Guid GetTexture(LlsdXml.Map frame, string key) =>
            frame.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<Guid> uuid => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParse(text.Data, out var parsed) => parsed,
                _ => Guid.Empty,
            };

        public static LlsdXml.Map SetTexture(LlsdXml.Map frame, string key, Guid id)
        {
            var entries = new Dictionary<string, LlsdXml.Value>(frame.Entries, StringComparer.Ordinal) { [key] = new LlsdXml.Scalar<Guid>(id) };
            return new LlsdXml.Map(entries);
        }

        /// <summary>The document saved to inventory: the edited frame with its <c>type</c> and <c>name</c> set.</summary>
        public static LlsdXml.Map Document(SettingsEditorKind kind, LlsdXml.Map frame, string name) =>
            SettingsCodec.WithString(SettingsCodec.WithString(frame, "type", TypeName(kind)), "name", name);

        /// <summary>
        /// The water frame showing now: the water track's keyframes around the day position, blended like the sky capture
        /// (water has one track, so altitude does not matter). Null when the document has no water.
        /// </summary>
        public static LlsdXml.Map? CaptureWater(EnvironmentSettings settings, DateTimeOffset now, double? forcedPosition)
        {
            var position = forcedPosition ?? WorldEnvironment.TrackPosition(settings.DayLength, settings.DayOffset, now);
            if (double.IsFinite(position) == false)
            {
                return null;
            }

            position %= 1.0;
            if (position < 0)
            {
                position += 1.0;
            }

            var keyframes = settings.Tracks
                .SelectMany(track => track.Keyframes)
                .Where(keyframe => string.Equals(keyframe.Type, "water", StringComparison.OrdinalIgnoreCase))
                .OrderBy(keyframe => keyframe.Position)
                .ToArray();
            if (keyframes.Length == 0)
            {
                return null;
            }

            var (first, second, blend) = WorldEnvironment.BoundingKeyframes(keyframes, position);
            var a = settings.Frames.GetValueOrDefault(first.KeyName) as LlsdXml.Map;
            var b = settings.Frames.GetValueOrDefault(second.KeyName) as LlsdXml.Map;
            return (a, b) switch
            {
                (null, null) => null,
                (null, { } only) => only,
                ({ } only, null) => only,
                ({ } left, { } right) => WorldPersonalSky.Blend(left, right, blend),
            };
        }

        private static (string Key, int Component) SplitId(string id)
        {
            var dot = id.LastIndexOf('.');
            return dot > 0 ? (id[..dot], id[dot + 1] - '0') : (id, -1);
        }

        /// <summary>
        /// Water keys with the renderer's defaults (WorldEnvironment.ReadWaterFrame and LLSettingsWater::defaults). The wave
        /// pads show the direction flipped "so that north and east are +" (llpaneleditwater.cpp refresh), hence scale -1.
        /// </summary>
        private static (float Scale, float[] Defaults) DescribeWater(string key) => key switch
        {
            "water_fog_color" => (1f, [0.0156f, 0.149f, 0.2509f]),
            "water_fog_density" => (1f, [2f]),
            "underwater_fog_mod" => (1f, [0.25f]),
            "fresnel_scale" => (1f, [0.3999f]),
            "fresnel_offset" => (1f, [0.5f]),
            "wave1_direction" => (-1f, [1.05f, -0.42f]),
            "wave2_direction" => (-1f, [1.11f, -1.16f]),
            "normal_scale" => (1f, [2f, 2f, 2f]),
            "scale_above" => (1f, [0.0299f]),
            "scale_below" => (1f, [0.2f]),
            "blur_multiplier" => (1f, [0.04f]),
            _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown water field."),
        };
    }
}
