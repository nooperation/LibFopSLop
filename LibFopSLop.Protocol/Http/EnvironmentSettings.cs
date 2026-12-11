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
        internal static EnvironmentSettings? ReadDayCycle(LlsdXml.Value value, double dayLength, double dayOffset)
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
