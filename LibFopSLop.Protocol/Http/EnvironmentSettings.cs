using System.Numerics;

namespace LibFopSLop.Protocol.Http
{
    /// <summary>One keyframe from an environment day-cycle track, resolved to the frame's settings type.</summary>
    public sealed record EnvironmentKeyframe(double Position, string KeyName, string Type, Guid? AssetId);

    /// <summary>One day-cycle track; LLSettingsDay track 0 is water and track 1 is sky.</summary>
    public sealed record EnvironmentTrack(IReadOnlyList<EnvironmentKeyframe> Keyframes);

    /// <summary>Read-only environment document from the ExtEnvironment capability.</summary>
    public sealed record EnvironmentSettings
    {
        /// <summary>LLSettingsDay::DEFAULT_DAYLENGTH (llsettingsdaycycle.cpp:108), a four-hour day.</summary>
        public const double DefaultDayLength = 14400;

        /// <summary>LLSettingsDay::DEFAULT_DAYOFFSET (llsettingsdaycycle.cpp:112), the -8 hour SLT offset.</summary>
        public const double DefaultDayOffset = 57600;

        public string? Name { get; init; }
        public Guid? AssetId { get; init; }
        public int EnvironmentVersion { get; init; }
        public bool IsDefault { get; init; }
        public Guid? RegionId { get; init; }
        public int? ParcelId { get; init; }
        public double DayLength { get; init; }
        public double DayOffset { get; init; }
        public Guid? DayAssetId { get; init; }
        public string? DayName { get; init; }
        public int DayHash { get; init; }
        public IReadOnlyList<string> DayNames { get; init; } = Array.Empty<string>();
        public int Flags { get; init; }
        public IReadOnlyList<double> TrackAltitudes { get; init; } = Array.Empty<double>();
        public IReadOnlyList<EnvironmentTrack> Tracks { get; init; } = Array.Empty<EnvironmentTrack>();
        // The day cycle's frames keyed by key_name. Each value is the frame's inline settings map (or an
        // asset reference); the renderer needs sun_direction/sky colors from these, not just the key list.
        public IReadOnlyDictionary<string, LlsdXml.Value> Frames { get; init; } =
            new Dictionary<string, LlsdXml.Value>();
        public int FrameCount { get; init; }

        public override string ToString()
        {
            return nameof(EnvironmentSettings);
        }

        internal static EnvironmentSettings Read(LlsdXml.Value value, double currentDayLength = 0, double currentDayOffset = 0)
        {
            if (value is not LlsdXml.Map map)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse);
            }

            var dayCycle = map.Entries.GetValueOrDefault("day_cycle") as LlsdXml.Map;
            var (tracks, frameCount, frames) = ReadTracks(dayCycle);
            var isDefault = ReadBool(map, "is_default", defaultValue: true);

            // Without a day cycle the viewer keeps the current region day length/offset; with one, an omitted field
            // means -1 (llenvironment.cpp:2230-2270).
            var dayLength = dayCycle is null
                ? currentDayLength
                : ReadReal(map, "day_length") ?? -1;
            var dayOffset = dayCycle is null
                ? currentDayOffset
                : ReadReal(map, "day_offset") ?? -1;
            var envVersion = ReadInt(map, "env_version") ?? (isDefault == true ? -1 : -2);
            return new EnvironmentSettings
            {
                Name = ReadText(map, "name") ?? (dayCycle is null ? null : ReadText(dayCycle, "name")),
                AssetId = ReadGuid(map, "asset_id") ?? (dayCycle is null ? null : ReadGuid(dayCycle, "asset_id")),
                EnvironmentVersion = envVersion,
                IsDefault = isDefault,
                RegionId = ReadGuid(map, "region_id"),
                ParcelId = ReadInt(map, "parcel_id"),
                DayLength = dayLength,
                DayOffset = dayOffset,
                DayAssetId = ReadGuid(map, "day_asset"),
                DayName = ReadText(map, "day_name"),
                DayHash = ReadInt(map, "day_hash") ?? 0,
                DayNames = ReadDayNames(map, dayCycle),
                Flags = ReadInt(map, "flags") ?? 0,
                TrackAltitudes = ReadRealArray(map, "track_altitudes"),
                Tracks = tracks,
                Frames = frames,
                FrameCount = frameCount,
            };
        }

        /// <summary>
        /// Reads a day-cycle settings asset (type <c>daycycle</c>) fetched through the ViewerAsset capability,
        /// used when the ExtEnvironment document carries no inline day cycle (llenvironment.cpp:1757-1777 loads
        /// LLSettingsDay::GetDefaultAssetId in that case). The day length/offset come from the environment
        /// document; missing values use the viewer defaults (llsettingsdaycycle.cpp:108-112).
        /// </summary>
        public static EnvironmentSettings? ReadDayCycle(LlsdXml.Value value, double dayLength, double dayOffset)
        {
            if (value is not LlsdXml.Map map
                || string.Equals(SettingsCodec.ReadType(map), "daycycle", StringComparison.Ordinal) == false)
            {
                return null;
            }

            var (tracks, frameCount, frames) = ReadTracks(map);
            if (frames.Count == 0 || tracks.All(track => track.Keyframes.Count == 0))
            {
                return null;
            }

            return new EnvironmentSettings
            {
                Name = ReadText(map, "name"),
                IsDefault = true,
                DayLength = dayLength > 0 && double.IsFinite(dayLength) ? dayLength : DefaultDayLength,
                DayOffset = double.IsFinite(dayOffset) ? dayOffset : DefaultDayOffset,
                Tracks = tracks,
                Frames = frames,
                FrameCount = frameCount,
                TrackAltitudes = ReadRealArray(map, "track_altitudes"),
            };
        }

        /// <summary>
        /// Converts the legacy Windlight document served by the EnvironmentSettings capability into the
        /// day-cycle model the renderer consumes when a region does not grant ExtEnvironment. Ports
        /// LLSettingsVODay::buildFromLegacyMessage (llsettingsvo.cpp:1320-1374) with
        /// LLSettingsSky::translateLegacySettings (llsettingssky.cpp:989-1118) and
        /// LLSettingsWater::translateLegacySettings (llsettingswater.cpp:164-233). The array layout is
        /// [region info, day cycle, sky presets, water] (llenvironment.cpp:2304-2331); the day cycle is an
        /// array of [position, preset name] pairs, the presets a map of name to legacy parameter map, and
        /// the water map a single legacy parameter map. Legacy regions run the default four-hour day.
        /// Returns null when the document names another region or carries no usable sky keyframe.
        /// </summary>
        public static EnvironmentSettings? FromLegacy(GridHttp.LegacyEnvironmentSettings legacy)
        {
            if (legacy.MatchesRegion == false
                || legacy.DayCycle is not LlsdXml.Array dayCycle
                || legacy.Sky is not LlsdXml.Map skyPresets
                || legacy.Water is not LlsdXml.Map water)
            {
                return null;
            }

            var frames = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal);
            foreach (var preset in skyPresets.Entries)
            {
                if (preset.Key.Length == 0 || preset.Value is not LlsdXml.Map parameters)
                {
                    continue;
                }

                var frame = TranslateLegacySky(parameters);
                var keyName = "sky:" + preset.Key;
                frame["name"] = Text(keyName);
                frame["type"] = Text("sky");
                frames[keyName] = new LlsdXml.Map(frame);
            }

            // The legacy water map carries no name and the official converter reads SETTING_NAME from the
            // translated defaults, which have none, so the frame is literally named "water:"
            // (llsettingsvo.cpp:1335-1338).
            const string waterKeyName = "water:";
            var waterFrame = TranslateLegacyWater(water);
            waterFrame["name"] = Text(waterKeyName);
            waterFrame["type"] = Text("water");
            frames[waterKeyName] = new LlsdXml.Map(waterFrame);

            var skyTrack = new List<LlsdXml.Value>();
            foreach (var item in dayCycle.Items)
            {
                if (item is not LlsdXml.Array pair
                    || pair.Items.Count < 2
                    || TryReadLegacyReal(pair.Items[0], out var position) == false
                    || pair.Items[1] is not LlsdXml.Scalar<string> name)
                {
                    continue;
                }

                var keyName = "sky:" + name.Data;
                if (frames.ContainsKey(keyName) == false)
                {
                    continue;
                }

                skyTrack.Add(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["key_keyframe"] = Real(position),
                    ["key_name"] = Text(keyName),
                }));
            }

            if (skyTrack.Count == 0)
            {
                return null;
            }

            var waterTrack = new LlsdXml.Array(new LlsdXml.Value[]
            {
                new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["key_keyframe"] = Real(0),
                    ["key_name"] = Text(waterKeyName),
                }),
            });
            var day = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["name"] = Text("Region (legacy)"),
                ["type"] = Text("daycycle"),
                ["tracks"] = new LlsdXml.Array(new LlsdXml.Value[] { waterTrack, new LlsdXml.Array(skyTrack) }),
                ["frames"] = new LlsdXml.Map(frames),
            });

            var settings = ReadDayCycle(day, DefaultDayLength, DefaultDayOffset);
            if (settings is null)
            {
                return null;
            }

            // LLEnvironment::EnvironmentInfo::extractLegacy seeds the four-slot altitude array as
            // {0, 0, 10001, 10002} (llenvironment.cpp:2325-2328; the written [4] overruns the array).
            // Rendered thresholds for tracks 1..3 are the last three slots.
            return settings with
            {
                Name = "Region (legacy)",
                IsDefault = false,
                RegionId = legacy.RegionId,
                TrackAltitudes = Array.AsReadOnly(new double[] { 0, 10001, 10002 }),
            };
        }

        /// <summary>
        /// Ports LLSettingsSky::translateLegacySettings (llsettingssky.cpp:989-1118) for one named Windlight
        /// sky preset. Legacy colors are arrays with a trailing alpha the EEP reader ignores; the haze
        /// family is moved into the <c>legacy_haze</c> inner map; the clock angles become the sun/moon
        /// quaternions (azimuth is the negated legacy east angle, altitude the legacy sun angle, and the
        /// moon is diametrically opposed). Everything else keeps the legacy key name.
        /// </summary>
        private static Dictionary<string, LlsdXml.Value> TranslateLegacySky(LlsdXml.Map legacy)
        {
            var frame = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal);
            var haze = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal);
            CopyColor(legacy, haze, "blue_density");
            CopyColor(legacy, haze, "blue_horizon");
            CopyFirstComponent(legacy, haze, "density_multiplier");
            CopyFirstComponent(legacy, haze, "distance_multiplier");
            CopyFirstComponent(legacy, haze, "haze_density");
            CopyFirstComponent(legacy, haze, "haze_horizon");
            if (haze.Count > 0)
            {
                frame["legacy_haze"] = new LlsdXml.Map(haze);
            }

            CopyColor(legacy, frame, "cloud_color");
            CopyColor(legacy, frame, "cloud_pos_density1");
            CopyColor(legacy, frame, "cloud_pos_density2");
            CopyFirstComponent(legacy, frame, "cloud_scale");
            CopyFirstComponent(legacy, frame, "cloud_shadow");
            CopyFirstComponent(legacy, frame, "gamma");
            CopyColor(legacy, frame, "glow");
            CopyFirstComponent(legacy, frame, "max_y");
            CopyColor(legacy, frame, "sunlight_color", 4);
            CopyScalar(legacy, frame, "planet_radius");
            CopyScalar(legacy, frame, "sky_bottom_radius");
            CopyScalar(legacy, frame, "sky_top_radius");
            CopyScalar(legacy, frame, "sun_arc_radians");
            if (TryReadLegacyReal(legacy, "star_brightness", out var starBrightness))
            {
                // The legacy star amount is scaled into the EEP range (llsettingssky.cpp:1064-1068).
                frame["star_brightness"] = Real(starBrightness * 250.0);
            }

            if (TryReadLegacyNumbers(legacy, "cloud_scroll_rate", out var scroll) && scroll.Count >= 2)
            {
                // Legacy scroll rates are offset by (10, 10) and gates by enable_cloud_scroll
                // (llsettingssky.cpp:1024-1040).
                var x = scroll[0] - 10.0;
                var y = scroll[1] - 10.0;
                if (TryReadLegacyBooleans(legacy, "enable_cloud_scroll", out var enabled))
                {
                    if (enabled.Count > 0 && enabled[0] == false)
                    {
                        x = 0;
                    }

                    if (enabled.Count > 1 && enabled[1] == false)
                    {
                        y = 0;
                    }
                }

                frame["cloud_scroll_rate"] = new LlsdXml.Array(new LlsdXml.Value[] { Real(x), Real(y) });
            }

            if (TryReadLegacyReal(legacy, "east_angle", out var east) && TryReadLegacyReal(legacy, "sun_angle", out var sun))
            {
                var azimuth = -east;
                var altitude = sun;
                WriteQuaternion(frame, "sun_rotation", AzimuthAltitudeToQuaternion(azimuth, altitude));
                // The legacy moon rides diametrically opposed to the sun (llsettingssky.cpp:1106-1107).
                WriteQuaternion(frame, "moon_rotation", AzimuthAltitudeToQuaternion(azimuth + Math.PI, -altitude));
            }
            else
            {
                // LLSettingsSky::defaults at track position 0 (llsettingssky.cpp:891-897). The official code
                // passes (altitude, azimuth) to the helper — a longstanding argument-order quirk — with
                // altitude 0 and azimuth 80 degrees; the moon rides a parallel offset track.
                WriteQuaternion(frame, "sun_rotation", AzimuthAltitudeToQuaternion(0, 80.0 * Math.PI / 180.0));
                WriteQuaternion(
                    frame,
                    "moon_rotation",
                    AzimuthAltitudeToQuaternion(Math.PI * 0.125, (80.0 * Math.PI / 180.0) + (Math.PI * 0.125)));
            }

            return frame;
        }

        /// <summary>Ports LLSettingsWater::translateLegacySettings (llsettingswater.cpp:164-233).</summary>
        private static Dictionary<string, LlsdXml.Value> TranslateLegacyWater(LlsdXml.Map legacy)
        {
            var frame = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal);
            CopyScalar(legacy, frame, "blurMultiplier", "blur_multiplier");
            CopyColor(legacy, frame, "waterFogColor", targetKey: "water_fog_color");
            CopyScalar(legacy, frame, "waterFogDensity", "water_fog_density");
            CopyScalar(legacy, frame, "underWaterFogMod", "underwater_fog_mod");
            CopyScalar(legacy, frame, "fresnelOffset", "fresnel_offset");
            CopyScalar(legacy, frame, "fresnelScale", "fresnel_scale");
            CopyNumbers(legacy, frame, "normScale", "normal_scale");
            CopyNumbers(legacy, frame, "wave1Dir", "wave1_direction");
            CopyNumbers(legacy, frame, "wave2Dir", "wave2_direction");
            CopyScalar(legacy, frame, "scaleAbove", "scale_above");
            CopyScalar(legacy, frame, "scaleBelow", "scale_below");
            if (legacy.Entries.GetValueOrDefault("normalMap") is LlsdXml.Scalar<Guid> normalMap && normalMap.Data != Guid.Empty)
            {
                frame["normal_map"] = normalMap;
            }
            else if (legacy.Entries.GetValueOrDefault("normalMap") is LlsdXml.Scalar<string> text
                && Guid.TryParse(text.Data, out var parsed)
                && parsed != Guid.Empty)
            {
                frame["normal_map"] = new LlsdXml.Scalar<Guid>(parsed);
            }

            return frame;
        }

        /// <summary>
        /// Builds a body quaternion from the same construction the official converter uses
        /// (convert_azimuth_and_altitude_to_quat, llsetsettingssky.cpp:48-70): the body direction is
        /// (cos(az)·cos(alt), sin(az)·cos(alt), sin(alt)) and the quaternion is the shortest arc from the
        /// +X axis to it.
        /// </summary>
        private static Quaternion AzimuthAltitudeToQuaternion(double azimuth, double altitude)
        {
            var x = (float)(Math.Cos(azimuth) * Math.Cos(altitude));
            var y = (float)(Math.Sin(azimuth) * Math.Cos(altitude));
            var z = (float)Math.Sin(altitude);
            var axis = Vector3.Cross(Vector3.UnitX, new Vector3(x, y, z));
            var angle = MathF.Acos(Math.Clamp(x, -1f, 1f));
            if (axis.LengthSquared() < 1e-12f)
            {
                // The body sits on the +X or -X pole; the official normalizer would degenerate here.
                return angle < 0.0001f
                    ? Quaternion.Identity
                    : Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI);
            }

            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), angle);
        }

        private static void WriteQuaternion(Dictionary<string, LlsdXml.Value> frame, string key, Quaternion quaternion)
        {
            frame[key] = new LlsdXml.Array(new LlsdXml.Value[]
            {
                Real(quaternion.X),
                Real(quaternion.Y),
                Real(quaternion.Z),
                Real(quaternion.W),
            });
        }

        private static void CopyColor(
            LlsdXml.Map source,
            Dictionary<string, LlsdXml.Value> target,
            string key,
            int components = 3,
            string? targetKey = null)
        {
            if (TryReadLegacyNumbers(source, key, out var values) == false || values.Count < 3)
            {
                return;
            }

            var count = Math.Min(Math.Max(components, 3), values.Count);
            var items = new LlsdXml.Value[count];
            for (var index = 0; index < count; index++)
            {
                items[index] = Real(values[index]);
            }

            target[targetKey ?? key] = new LlsdXml.Array(items);
        }

        /// <summary>Reads <c>legacy[key][0]</c>, the shape the legacy preset scalars use.</summary>
        private static void CopyFirstComponent(LlsdXml.Map source, Dictionary<string, LlsdXml.Value> target, string key, string? targetKey = null)
        {
            if (TryReadLegacyNumbers(source, key, out var values) && values.Count > 0)
            {
                target[targetKey ?? key] = Real(values[0]);
            }
        }

        /// <summary>Reads a legacy scalar written as a plain real (water settings and radii).</summary>
        private static void CopyScalar(LlsdXml.Map source, Dictionary<string, LlsdXml.Value> target, string key, string? targetKey = null)
        {
            if (TryReadLegacyReal(source, key, out var value))
            {
                target[targetKey ?? key] = Real(value);
            }
        }

        private static void CopyNumbers(LlsdXml.Map source, Dictionary<string, LlsdXml.Value> target, string key, string targetKey)
        {
            if (TryReadLegacyNumbers(source, key, out var values) && values.Count > 0)
            {
                target[targetKey] = new LlsdXml.Array(values.Select(Real).ToArray());
            }
        }

        private static bool TryReadLegacyNumbers(LlsdXml.Map map, string key, out IReadOnlyList<double> values)
        {
            if (map.Entries.GetValueOrDefault(key) is LlsdXml.Array array)
            {
                var numbers = new List<double>(array.Items.Count);
                foreach (var item in array.Items)
                {
                    if (TryReadLegacyReal(item, out var number))
                    {
                        numbers.Add(number);
                    }
                }

                values = numbers;
                return numbers.Count > 0;
            }

            values = Array.Empty<double>();
            return false;
        }

        private static bool TryReadLegacyBooleans(LlsdXml.Map map, string key, out IReadOnlyList<bool> values)
        {
            if (map.Entries.GetValueOrDefault(key) is LlsdXml.Array array)
            {
                var flags = new List<bool>(array.Items.Count);
                foreach (var item in array.Items)
                {
                    if (item is LlsdXml.Scalar<bool> flag)
                    {
                        flags.Add(flag.Data);
                    }
                }

                values = flags;
                return flags.Count > 0;
            }

            values = Array.Empty<bool>();
            return false;
        }

        private static bool TryReadLegacyReal(LlsdXml.Map map, string key, out double value)
        {
            return TryReadLegacyReal(map.Entries.GetValueOrDefault(key), out value);
        }

        private static bool TryReadLegacyReal(LlsdXml.Value? value, out double result)
        {
            switch (value)
            {
                case LlsdXml.Scalar<double> real:
                    result = real.Data;
                    return true;
                case LlsdXml.Scalar<int> integer:
                    result = integer.Data;
                    return true;
                case LlsdXml.Scalar<uint> unsigned:
                    result = unsigned.Data;
                    return true;
                default:
                    result = 0;
                    return false;
            }
        }

        private static LlsdXml.Value Real(double value) => new LlsdXml.Scalar<double>(value);

        private static LlsdXml.Value Text(string value) => new LlsdXml.Scalar<string>(value);

        private static IReadOnlyList<string> ReadDayNames(LlsdXml.Map map, LlsdXml.Map? dayCycle)
        {
            if (map.Entries.GetValueOrDefault("day_names") is LlsdXml.Array names)
            {
                return Array.AsReadOnly(names.Items.OfType<LlsdXml.Scalar<string>>().Select(item => item.Data).ToArray());
            }

            if (map.Entries.GetValueOrDefault("day_names") is LlsdXml.Scalar<string> single)
            {
                return Array.AsReadOnly(new[] { single.Data });
            }

            var cycleName = dayCycle is null ? null : ReadText(dayCycle, "name");
            return cycleName is null ? Array.Empty<string>() : Array.AsReadOnly(new[] { cycleName });
        }

        private static (IReadOnlyList<EnvironmentTrack> Tracks, int FrameCount, IReadOnlyDictionary<string, LlsdXml.Value> Frames) ReadTracks(LlsdXml.Map? dayCycle)
        {
            if (dayCycle is null || dayCycle.Entries.GetValueOrDefault("tracks") is not LlsdXml.Array trackList)
            {
                return (Array.Empty<EnvironmentTrack>(), 0, new Dictionary<string, LlsdXml.Value>());
            }

            var frames = dayCycle.Entries.GetValueOrDefault("frames") as LlsdXml.Map;
            var frameSettings = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal);
            if (frames is not null)
            {
                foreach (var entry in frames.Entries)
                {
                    frameSettings[entry.Key] = entry.Value;
                }
            }
            var trackRecords = new List<EnvironmentTrack>(trackList.Items.Count);
            var frameCount = 0;
            foreach (var item in trackList.Items)
            {
                if (item is not LlsdXml.Array entries)
                {
                    continue;
                }

                var keyframes = new List<EnvironmentKeyframe>(entries.Items.Count);
                foreach (var entry in entries.Items)
                {
                    if (entry is not LlsdXml.Map frame)
                    {
                        continue;
                    }

                    var keyName = ReadText(frame, "key_name") ?? string.Empty;
                    var position = ReadReal(frame, "key_keyframe") ?? 0;
                    var settings = frames is null ? null : frames.Entries.GetValueOrDefault(keyName) as LlsdXml.Map;
                    var type = settings is null ? string.Empty : ReadText(settings, "type") ?? string.Empty;
                    var assetId = settings is null ? null : ReadGuid(settings, "asset_id") ?? ReadGuid(settings, "id");
                    keyframes.Add(new EnvironmentKeyframe(position, keyName, type, assetId));
                }

                trackRecords.Add(new EnvironmentTrack(keyframes.AsReadOnly()));
                frameCount += keyframes.Count;
            }

            return (trackRecords.AsReadOnly(), frameCount, frameSettings);
        }

        private static bool ReadBool(LlsdXml.Map map, string key, bool defaultValue = false)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<bool> value => value.Data,
                LlsdXml.Scalar<int> value => value.Data != 0,
                LlsdXml.Scalar<uint> value => value.Data != 0,
                _ => defaultValue,
            };
        }

        private static int? ReadInt(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<int> value => value.Data,
                LlsdXml.Scalar<uint> { Data: <= int.MaxValue } value => (int)value.Data,
                LlsdXml.Scalar<double> value when value.Data >= int.MinValue && value.Data <= int.MaxValue => (int)value.Data,
                _ => null,
            };
        }

        private static double? ReadReal(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<double> value => value.Data,
                LlsdXml.Scalar<int> value => value.Data,
                LlsdXml.Scalar<uint> value => value.Data,
                _ => null,
            };
        }

        private static string? ReadText(LlsdXml.Map map, string key)
        {
            return (map.Entries.GetValueOrDefault(key) as LlsdXml.Scalar<string>)?.Data;
        }

        private static Guid? ReadGuid(LlsdXml.Map map, string key)
        {
            if (map.Entries.GetValueOrDefault(key) is not LlsdXml.Scalar<string> text || Guid.TryParse(text.Data, out var id) == false || id == Guid.Empty)
            {
                return null;
            }

            return id;
        }

        private static IReadOnlyList<double> ReadRealArray(LlsdXml.Map map, string key)
        {
            if (map.Entries.GetValueOrDefault(key) is not LlsdXml.Array array)
            {
                return Array.Empty<double>();
            }

            var values = new List<double>(array.Items.Count);
            foreach (var item in array.Items)
            {
                switch (item)
                {
                    case LlsdXml.Scalar<double> real:
                        values.Add(real.Data);
                        break;
                    case LlsdXml.Scalar<int> integer:
                        values.Add(integer.Data);
                        break;
                    case LlsdXml.Scalar<uint> unsigned:
                        values.Add(unsigned.Data);
                        break;
                }
            }

            return values.AsReadOnly();
        }
    }
}
