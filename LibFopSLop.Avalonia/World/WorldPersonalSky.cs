using System.Numerics;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Personal lighting sky frames (<c>LLFloaterEnvironmentAdjust</c>, llfloaterenvironmentadjust.cpp): capture the
    /// sky currently showing as one fixed LLSD frame (<c>getEnvironmentFixedSky(...)->buildClone()</c>), then edit
    /// its fields the way the floater's setters do. Frames stay plain LLSD so the normal resolve path renders them.
    /// </summary>
    public static class WorldPersonalSky
    {
        public const float AmbientScale = 3f;
        public const float BlueScale = 2f;
        public const float GlowSizeScale = 20f;
        public const float GlowFocusScale = -5f;
        private const string LegacyHaze = "legacy_haze";

        /// <summary>The blended sky frame for the current day position and altitude track, or null without a sky.</summary>
        public static LlsdXml.Map? Capture(EnvironmentSettings settings, DateTimeOffset now, double? forcedPosition, double altitude)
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

            var track = WorldEnvironment.SelectSkyTrack(settings, altitude);
            if (track is null || track.Keyframes.Count == 0)
            {
                return null;
            }

            var keyframes = track.Keyframes.OrderBy(keyframe => keyframe.Position).ToArray();
            var (first, second, blend) = WorldEnvironment.BoundingKeyframes(keyframes, position);
            var a = settings.Frames.GetValueOrDefault(first.KeyName) as LlsdXml.Map;
            var b = settings.Frames.GetValueOrDefault(second.KeyName) as LlsdXml.Map;
            return (a, b) switch
            {
                (null, null) => null,
                (null, { } only) => only,
                ({ } only, null) => only,
                ({ } left, { } right) => Blend(left, right, blend),
            };
        }

        /// <summary>
        /// LLSettingsBase::interpolateSDMap-style blend: reals and equal-length real arrays lerp, *_rotation quaternions
        /// slerp, nested maps recurse, anything else takes the nearer frame's value.
        /// </summary>
        public static LlsdXml.Map Blend(LlsdXml.Map first, LlsdXml.Map second, float t)
        {
            if (t <= 0f)
            {
                return first;
            }

            if (t >= 1f)
            {
                return second;
            }

            var entries = new Dictionary<string, LlsdXml.Value>(first.Entries.Count, StringComparer.Ordinal);
            foreach (var (key, value) in first.Entries)
            {
                entries[key] = second.Entries.TryGetValue(key, out var other) ? BlendValue(key, value, other, t) : value;
            }

            foreach (var (key, value) in second.Entries)
            {
                entries.TryAdd(key, value);
            }

            return new LlsdXml.Map(entries);
        }

        private static LlsdXml.Value BlendValue(string key, LlsdXml.Value first, LlsdXml.Value second, float t)
        {
            if (TryReal(first, out var a) && TryReal(second, out var b))
            {
                return new LlsdXml.Scalar<double>(a + ((b - a) * t));
            }

            if (first is LlsdXml.Map firstMap && second is LlsdXml.Map secondMap)
            {
                return Blend(firstMap, secondMap, t);
            }

            if (first is LlsdXml.Array firstArray && second is LlsdXml.Array secondArray
                && firstArray.Items.Count == secondArray.Items.Count
                && ReadReals(firstArray) is { } left && ReadReals(secondArray) is { } right)
            {
                if (left.Length == 4 && key.EndsWith("_rotation", StringComparison.Ordinal))
                {
                    var q = Quaternion.Slerp(new Quaternion(left[0], left[1], left[2], left[3]), new Quaternion(right[0], right[1], right[2], right[3]), t);
                    return Reals(q.X, q.Y, q.Z, q.W);
                }

                var mixed = new float[left.Length];
                for (var index = 0; index < mixed.Length; index++)
                {
                    mixed[index] = left[index] + ((right[index] - left[index]) * t);
                }

                return Reals(mixed);
            }

            return t < 0.5f ? first : second;
        }

        /// <summary>One floater control: <c>Key</c> plus a component for colours (r/g/b = 0/1/2), its UI range and scale.</summary>
        public sealed record Field(string Id, string Label, float Minimum, float Maximum);

        /// <summary>
        /// The floater_adjust_environment.xml controls in panel order. Colour swatches are split into R/G/B sliders
        /// (0..1 like the swatch, multiplied by the setter's scale); the trackballs are their azimuth/elevation sliders.
        /// </summary>
        public static IReadOnlyList<Field> Fields { get; } =
        [
            new("ambient.0", "Ambient red", 0f, 1f), new("ambient.1", "Ambient green", 0f, 1f), new("ambient.2", "Ambient blue", 0f, 1f),
            new("blue_horizon.0", "Blue horizon red", 0f, 1f), new("blue_horizon.1", "Blue horizon green", 0f, 1f), new("blue_horizon.2", "Blue horizon blue", 0f, 1f),
            new("blue_density.0", "Blue density red", 0f, 1f), new("blue_density.1", "Blue density green", 0f, 1f), new("blue_density.2", "Blue density blue", 0f, 1f),
            new("haze_horizon", "Haze horizon", 0f, 5f),
            new("haze_density", "Haze density", 0f, 5f),
            new("reflection_probe_ambiance", "Reflection probe ambiance", 0f, 10f),
            new("gamma", "Scene gamma", 0f, 20f),
            new("sunlight_color.0", "Sun red", 0f, 1f), new("sunlight_color.1", "Sun green", 0f, 1f), new("sunlight_color.2", "Sun blue", 0f, 1f),
            new("cloud_color.0", "Cloud red", 0f, 1f), new("cloud_color.1", "Cloud green", 0f, 1f), new("cloud_color.2", "Cloud blue", 0f, 1f),
            new("cloud_shadow", "Cloud coverage", 0f, 1f),
            new("cloud_scale", "Cloud scale", 0.01f, 3f),
            new("sun_azimuth", "Sun azimuth", 0f, 359.99f),
            new("sun_elevation", "Sun elevation", -90f, 90f),
            new("sun_scale", "Sun scale", 0.25f, 20f),
            new("glow_focus", "Glow focus", -2f, 2f),
            new("glow_size", "Glow size", 0f, 1.99f),
            new("star_brightness", "Star brightness", 0f, 500f),
            new("moon_azimuth", "Moon azimuth", 0f, 359.99f),
            new("moon_elevation", "Moon elevation", -90f, 90f),
        ];

        /// <summary>The control value for <paramref name="id"/> (refresh(), :160-212), using the renderer's defaults for absent keys.</summary>
        public static float Get(LlsdXml.Map frame, string id)
        {
            if (TrySplitDensityId(id, out var profileKey, out var term))
            {
                return ReadDensityTerm(frame, profileKey, term);
            }

            switch (id)
            {
                case "glow_size":
                    return 2f - (Glow(frame)[0] / GlowSizeScale);
                case "glow_focus":
                    return Glow(frame)[2] / GlowFocusScale;
                case "sun_azimuth" or "sun_elevation" or "moon_azimuth" or "moon_elevation":
                    var (azimuth, elevation) = AzimuthElevation(Rotation(frame, id.StartsWith("sun", StringComparison.Ordinal) ? "sun_rotation" : "moon_rotation"));
                    return id.EndsWith("azimuth", StringComparison.Ordinal) ? azimuth : elevation;
            }

            var (key, component) = SplitId(id);
            var (legacy, scale, defaults) = Describe(key);
            var values = ReadValues(frame, key, legacy) ?? defaults;
            var index = Math.Max(component, 0);
            return (index < values.Length ? values[index] : defaults[Math.Min(index, defaults.Length - 1)]) / scale;
        }

        /// <summary>Applies one control change the way the matching on*Changed handler does (:258-470).</summary>
        public static LlsdXml.Map Set(LlsdXml.Map frame, string id, float value)
        {
            if (TrySplitDensityId(id, out var profileKey, out var changedTerm))
            {
                return WriteDensityProfile(frame, profileKey, changedTerm, value);
            }

            switch (id)
            {
                case "glow_size":
                case "glow_focus":
                    // onGlowChanged: LLColor3(size, 0, focus) -> ((2 - size) * 20, 0, focus * -5).
                    var size = id == "glow_size" ? value : Get(frame, "glow_size");
                    var focus = id == "glow_focus" ? value : Get(frame, "glow_focus");
                    return With(frame, "glow", false, (2f - size) * GlowSizeScale, 0f, focus * GlowFocusScale);
                case "sun_azimuth" or "sun_elevation" or "moon_azimuth" or "moon_elevation":
                    var body = id.StartsWith("sun", StringComparison.Ordinal) ? "sun" : "moon";
                    var azimuth = id.EndsWith("azimuth", StringComparison.Ordinal) ? value : Get(frame, body + "_azimuth");
                    var elevation = id.EndsWith("elevation", StringComparison.Ordinal) ? value : Get(frame, body + "_elevation");
                    var q = RotationFromAzimuthElevation(azimuth, elevation);
                    return With(frame, body + "_rotation", false, q.X, q.Y, q.Z, q.W);
            }

            var (key, component) = SplitId(id);
            var (legacy, scale, defaults) = Describe(key);
            if (component < 0)
            {
                return With(frame, key, legacy, value * scale);
            }

            var current = ReadValues(frame, key, legacy) is { } existing && existing.Length >= defaults.Length
                ? (float[])existing.Clone()
                : (float[])defaults.Clone();
            current[component] = value * scale;
            return With(frame, key, legacy, current);
        }

        /// <summary>The density-profile layer terms (llsettingssky.cpp:128-132,124).</summary>
        public static readonly string[] DensityTerms = ["exp_term", "exp_scale", "linear_term", "constant_term", "width", "anisotropy"];

        /// <summary>Density ids are <c>rayleigh_config/exp_term</c> style: the profile key and a layer term.</summary>
        private static bool TrySplitDensityId(string id, out string profileKey, out string term)
        {
            var slash = id.IndexOf('/');
            if (slash > 0)
            {
                profileKey = id[..slash];
                term = id[(slash + 1)..];
                return true;
            }

            profileKey = term = string.Empty;
            return false;
        }

        /// <summary>
        /// The official defaults' first layer (rayleighConfigDefault / mieConfigDefault / absorptionConfigDefault,
        /// llsettingssky.cpp:860-880): width, exp_term, exp_scale, linear_term, constant_term, anisotropy.
        /// </summary>
        private static float DefaultDensityTerm(string profileKey, string term)
        {
            var layer = profileKey switch
            {
                "mie_config" => (Width: 0f, Exp: 1f, Scale: -1f / 1200f, Linear: 0f, Constant: 0f, Aniso: 0.8f),
                "absorption_config" => (Width: 25000f, Exp: 0f, Scale: 0f, Linear: -1f / 25000f, Constant: -2f / 3f, Aniso: 0f),
                _ => (Width: 0f, Exp: 1f, Scale: -1f / 8000f, Linear: 0f, Constant: 0f, Aniso: 0f),
            };
            return term switch
            {
                "width" => layer.Width,
                "exp_term" => layer.Exp,
                "exp_scale" => layer.Scale,
                "linear_term" => layer.Linear,
                "constant_term" => layer.Constant,
                "anisotropy" => layer.Aniso,
                _ => 0f,
            };
        }

        /// <summary>
        /// The first layer's term, as LLPanelSettingsSkyDensityTab::refresh reads it (llpaneleditsky.cpp:851-871). Upstream
        /// shows absorption's exp_term in the absorption constant slider (:869); this reads the real constant_term.
        /// </summary>
        public static float ReadDensityTerm(LlsdXml.Map frame, string profileKey, string term)
        {
            if (frame.Entries.GetValueOrDefault(profileKey) is LlsdXml.Array { Items.Count: > 0 } layers
                && layers.Items[0] is LlsdXml.Map layer
                && layer.Entries.GetValueOrDefault(term) is { } value)
            {
                return value switch
                {
                    LlsdXml.Scalar<double> real => (float)real.Data,
                    LlsdXml.Scalar<int> integer => integer.Data,
                    _ => DefaultDensityTerm(profileKey, term),
                };
            }

            // A layer without the anisotropy key is 0 (createDensityProfileLayer omits a zero factor).
            return term == "anisotropy" && frame.Entries.ContainsKey(profileKey) ? 0f : DefaultDensityTerm(profileKey, term);
        }

        /// <summary>
        /// updateProfile (llpaneleditsky.cpp:892-918): any density slider rewrites the whole profile as one layer from the
        /// shown values (createSingleLayerDensityProfile), so the default two-layer absorption becomes one layer once edited.
        /// Anisotropy is written only when non-zero, as createDensityProfileLayer does.
        /// </summary>
        private static LlsdXml.Map WriteDensityProfile(LlsdXml.Map frame, string profileKey, string changedTerm, float value)
        {
            // Upstream reads every term back from its slider, so unchanged terms are clamped to the slider ranges (a default
            // Rayleigh width of 0 saves as 1000 once any density slider is touched).
            float Term(string term)
            {
                var current = term == changedTerm ? value : ReadDensityTerm(frame, profileKey, term);
                var id = profileKey + "/" + term;
                foreach (var field in WorldSettingsEditorFields.Sky)
                {
                    if (field.Id == id)
                    {
                        return Math.Clamp(current, field.Minimum, field.Maximum);
                    }
                }

                return current;
            }

            var layer = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["width"] = new LlsdXml.Scalar<double>(Term("width")),
                ["exp_term"] = new LlsdXml.Scalar<double>(Term("exp_term")),
                ["exp_scale"] = new LlsdXml.Scalar<double>(Term("exp_scale")),
                ["linear_term"] = new LlsdXml.Scalar<double>(Term("linear_term")),
                ["constant_term"] = new LlsdXml.Scalar<double>(Term("constant_term")),
            };
            if (profileKey == "mie_config" && Term("anisotropy") is var aniso && aniso != 0f)
            {
                layer["anisotropy"] = new LlsdXml.Scalar<double>(aniso);
            }

            var entries = new Dictionary<string, LlsdXml.Value>(frame.Entries, StringComparer.Ordinal)
            {
                [profileKey] = new LlsdXml.Array([new LlsdXml.Map(layer)]),
            };
            return new LlsdXml.Map(entries);
        }

        private static (string Key, int Component) SplitId(string id)
        {
            var dot = id.LastIndexOf('.');
            return dot > 0 ? (id[..dot], id[dot + 1] - '0') : (id, -1);
        }

        private static (bool Legacy, float Scale, float[] Defaults) Describe(string key) => key switch
        {
            "ambient" => (true, AmbientScale, [0.25f, 0.25f, 0.25f]),
            "blue_horizon" => (true, BlueScale, [0.4954f, 0.4954f, 0.6399f]),
            "blue_density" => (true, BlueScale, [0.2447f, 0.4487f, 0.7599f]),
            "haze_horizon" => (true, 1f, [0.19f]),
            "haze_density" => (true, 1f, [0.7f]),
            "sunlight_color" => (false, AmbientScale, [0.735f, 0.782f, 0.9f]),
            "cloud_color" => (false, 1f, [0.4099f, 0.4099f, 0.4099f]),
            "cloud_shadow" => (false, 1f, [0.2699f]),
            "cloud_scale" => (false, 1f, [0.4199f]),
            "gamma" => (false, 1f, [1f]),
            "sun_scale" => (false, 1f, [1f]),
            "star_brightness" => (false, 1f, [0f]),
            "reflection_probe_ambiance" => (false, 1f, [0f]),
            // The fixed sky editor's further controls (EV2, panel_settings_sky_*.xml through llpaneleditsky.cpp); defaults
            // are the renderer's for absent keys. density_multiplier shows /0.001 (SLIDER_SCALE_DENSITY_MULTIPLIER).
            "density_multiplier" => (true, 0.001f, [0.0001f]),
            "distance_multiplier" => (true, 1f, [0.8f]),
            "max_y" => (false, 1f, [1605f]),
            "moisture_level" => (false, 1f, [0f]),
            "droplet_radius" => (false, 1f, [800f]),
            "ice_level" => (false, 1f, [0f]),
            "cloud_variance" => (false, 1f, [0f]),
            "cloud_scroll_rate" => (false, 1f, [0.2f, 0.01f]),
            "cloud_pos_density1" => (false, 1f, [1f, 0.526f, 1f]),
            "cloud_pos_density2" => (false, 1f, [1f, 0.526f, 1f]),
            "moon_scale" => (false, 1f, [1f]),
            "moon_brightness" => (false, 1f, [0.5f]),
            _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown personal lighting field."),
        };

        private static float[] Glow(LlsdXml.Map frame)
        {
            return ReadValues(frame, "glow") is { Length: >= 3 } glow ? glow : [5f, 0.001f, -0.4799f];
        }

        private static Quaternion Rotation(LlsdXml.Map frame, string key)
        {
            return ReadRotation(frame, key) ?? Quaternion.Identity;
        }

        /// <summary>Reads a real or real array (colours, glow) from the frame or its legacy_haze map.</summary>
        public static float[]? ReadValues(LlsdXml.Map frame, string key, bool legacy = false)
        {
            if (legacy && frame.Entries.GetValueOrDefault(LegacyHaze) is LlsdXml.Map haze
                && haze.Entries.GetValueOrDefault(key) is { } hazeValue)
            {
                return ToFloats(hazeValue);
            }

            return frame.Entries.GetValueOrDefault(key) is { } value ? ToFloats(value) : null;
        }

        /// <summary>Writes a real or real array, into legacy_haze for the legacy atmosphere values (setAmbientColor etc.).</summary>
        public static LlsdXml.Map With(LlsdXml.Map frame, string key, bool legacy, params float[] values)
        {
            LlsdXml.Value value = values.Length == 1 ? new LlsdXml.Scalar<double>(values[0]) : Reals(values);
            var entries = new Dictionary<string, LlsdXml.Value>(frame.Entries, StringComparer.Ordinal);
            if (legacy)
            {
                var haze = frame.Entries.GetValueOrDefault(LegacyHaze) is LlsdXml.Map existing
                    ? new Dictionary<string, LlsdXml.Value>(existing.Entries, StringComparer.Ordinal)
                    : new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal);
                haze[key] = value;
                entries[LegacyHaze] = new LlsdXml.Map(haze);
            }
            else
            {
                entries[key] = value;
            }

            return new LlsdXml.Map(entries);
        }

        /// <summary>onSunAzimElevChanged: rotate by -elevation about Y, then by 2π - azimuth about Z (degrees in).</summary>
        public static Quaternion RotationFromAzimuthElevation(float azimuthDegrees, float elevationDegrees)
        {
            var azimuth = azimuthDegrees * (MathF.PI / 180f);
            var elevation = elevationDegrees * (MathF.PI / 180f);
            if (MathF.Abs(elevation) < 1e-6f)
            {
                elevation = 1e-6f;
            }

            // LLQuaternion quat *= az_quat applies quat first; Concatenate(first, second) does the same.
            return Quaternion.Concatenate(
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, -elevation),
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (2f * MathF.PI) - azimuth));
        }

        /// <summary>LLVirtualTrackball::getAzimuthAndElevationDeg (llvirtualtrackball.cpp:352-385).</summary>
        public static (float Azimuth, float Elevation) AzimuthElevation(Quaternion rotation)
        {
            var point = Vector3.Transform(Vector3.UnitX, rotation);
            var azimuth = MathF.Abs(point.X) > 1e-6f || MathF.Abs(point.Y) > 1e-6f ? MathF.Atan2(point.X, point.Y) : 0f;
            azimuth -= MathF.PI / 2f;
            if (azimuth < 0)
            {
                azimuth += MathF.PI * 2f;
            }

            var elevation = MathF.Asin(Math.Clamp(point.Z, -1f, 1f));
            return (azimuth * (180f / MathF.PI), elevation * (180f / MathF.PI));
        }

        public static Quaternion? ReadRotation(LlsdXml.Map frame, string key)
        {
            return ReadValues(frame, key) is { Length: >= 4 } q ? Quaternion.Normalize(new Quaternion(q[0], q[1], q[2], q[3])) : null;
        }

        private static float[]? ToFloats(LlsdXml.Value value)
        {
            if (TryReal(value, out var single))
            {
                return [(float)single];
            }

            return value is LlsdXml.Array array ? ReadReals(array) : null;
        }

        private static float[]? ReadReals(LlsdXml.Array array)
        {
            var values = new float[array.Items.Count];
            for (var index = 0; index < values.Length; index++)
            {
                if (TryReal(array.Items[index], out var real) == false)
                {
                    return null;
                }

                values[index] = (float)real;
            }

            return values;
        }

        private static bool TryReal(LlsdXml.Value value, out double real)
        {
            switch (value)
            {
                case LlsdXml.Scalar<double> number:
                    real = number.Data;
                    return true;
                case LlsdXml.Scalar<int> integer:
                    real = integer.Data;
                    return true;
                case LlsdXml.Scalar<long> integer:
                    real = integer.Data;
                    return true;
                default:
                    real = 0;
                    return false;
            }
        }

        private static LlsdXml.Array Reals(params float[] values)
        {
            var items = new LlsdXml.Value[values.Length];
            for (var index = 0; index < values.Length; index++)
            {
                items[index] = new LlsdXml.Scalar<double>(values[index]);
            }

            return new LlsdXml.Array(items);
        }
    }
}
