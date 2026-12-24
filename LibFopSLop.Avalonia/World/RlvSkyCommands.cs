using System.Globalization;
using System.Numerics;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The sky half of <c>@setenv_*</c> and <c>@getenv_*</c> as the reference implements it (rlvenvironment.cpp, the
    /// registerSkyFn and registerLegacySkyFn tables): each name reads or edits one value of a fixed sky frame, in the
    /// units of the environment floaters (colours and multipliers divided by the slider scales), angles in radians.
    /// Replies use C's <c>%f</c> (six decimals); colours are <c>r/g/b</c>, vectors <c>x/y</c>. The legacy WindLight
    /// names take one component as a suffix (<c>ambientr</c>, <c>cloudscrollx</c>, <c>sunmooncolori</c>: r/x, g/y,
    /// b/d, and i for the largest of the three). Day time, presets and assets are the caller's (they replace the sky).
    /// </summary>
    public static class RlvSkyCommands
    {
        private enum Kind
        {
            Real,
            Color,
            Vector2,
            Texture,
            Angle,
        }

        // Name -> kind and the WorldPersonalSky id (or LLSD key for textures, or the angle's name)
        private static readonly Dictionary<string, (Kind Kind, string Id)> _names = new(StringComparer.Ordinal)
        {
            ["ambient"] = (Kind.Color, "ambient"),
            ["bluedensity"] = (Kind.Color, "blue_density"),
            ["bluehorizon"] = (Kind.Color, "blue_horizon"),
            ["densitymultiplier"] = (Kind.Real, "density_multiplier"),
            ["distancemultiplier"] = (Kind.Real, "distance_multiplier"),
            ["dropletradius"] = (Kind.Real, "droplet_radius"),
            ["hazedensity"] = (Kind.Real, "haze_density"),
            ["hazehorizon"] = (Kind.Real, "haze_horizon"),
            ["icelevel"] = (Kind.Real, "ice_level"),
            ["maxaltitude"] = (Kind.Real, "max_y"),
            ["moisturelevel"] = (Kind.Real, "moisture_level"),
            ["scenegamma"] = (Kind.Real, "gamma"),
            ["cloudcolor"] = (Kind.Color, "cloud_color"),
            ["cloudcoverage"] = (Kind.Real, "cloud_shadow"),
            ["clouddensity"] = (Kind.Color, "cloud_pos_density1"),
            ["clouddetail"] = (Kind.Color, "cloud_pos_density2"),
            ["cloudscale"] = (Kind.Real, "cloud_scale"),
            ["cloudscroll"] = (Kind.Vector2, "cloud_scroll_rate"),
            ["cloudtexture"] = (Kind.Texture, "cloud_id"),
            ["cloudvariance"] = (Kind.Real, "cloud_variance"),
            ["moonbrightness"] = (Kind.Real, "moon_brightness"),
            ["moonscale"] = (Kind.Real, "moon_scale"),
            ["moontexture"] = (Kind.Texture, "moon_id"),
            ["sunglowsize"] = (Kind.Real, "glow_size"),
            ["sunglowfocus"] = (Kind.Real, "glow_focus"),
            ["sunlightcolor"] = (Kind.Color, "sunlight_color"),
            ["sunscale"] = (Kind.Real, "sun_scale"),
            ["suntexture"] = (Kind.Texture, "sun_id"),
            ["starbrightness"] = (Kind.Real, "star_brightness"),
            ["sunazimuth"] = (Kind.Angle, "sunazimuth"),
            ["sunelevation"] = (Kind.Angle, "sunelevation"),
            ["moonazimuth"] = (Kind.Angle, "moonazimuth"),
            ["moonelevation"] = (Kind.Angle, "moonelevation"),
            ["eastangle"] = (Kind.Angle, "eastangle"),
            ["sunmoonposition"] = (Kind.Angle, "sunmoonposition"),
        };

        // The legacy names that take a component suffix, and what they stand for
        private static readonly Dictionary<string, (Kind Kind, string Id)> _legacyNames = new(StringComparer.Ordinal)
        {
            ["ambient"] = (Kind.Color, "ambient"),
            ["bluedensity"] = (Kind.Color, "blue_density"),
            ["bluehorizon"] = (Kind.Color, "blue_horizon"),
            ["cloudcolor"] = (Kind.Color, "cloud_color"),
            ["cloud"] = (Kind.Color, "cloud_pos_density1"),
            ["clouddetail"] = (Kind.Color, "cloud_pos_density2"),
            ["cloudscroll"] = (Kind.Vector2, "cloud_scroll_rate"),
            ["sunmooncolor"] = (Kind.Color, "sunlight_color"),
        };

        /// <summary>Whether <paramref name="name"/> (lower case, without <c>setenv_</c>) is a sky value this class handles.</summary>
        public static bool IsSkyName(string name)
        {
            return _names.ContainsKey(name) || TrySplitLegacy(name, out _, out _);
        }

        /// <summary>The <c>@getenv_*</c> reply for one sky value, or false for a name that is not one.</summary>
        public static bool TryGet(LlsdXml.Map frame, string name, out string reply)
        {
            reply = string.Empty;
            if (_names.TryGetValue(name, out var entry))
            {
                reply = entry.Kind switch
                {
                    Kind.Real => Format(WorldPersonalSky.Get(frame, entry.Id)),
                    Kind.Color => string.Join('/', ReadComponents(frame, entry.Id, 3).Select(Format)),
                    Kind.Vector2 => string.Join('/', ReadComponents(frame, entry.Id, 2).Select(Format)),
                    Kind.Texture => ReadTexture(frame, entry.Id).ToString("D"),
                    _ => Format(GetAngle(frame, entry.Id)),
                };
                return true;
            }

            if (TrySplitLegacy(name, out var legacy, out var component))
            {
                var values = ReadComponents(frame, legacy.Id, legacy.Kind == Kind.Color ? 3 : 2);
                reply = Format(component == 3 ? values.Max() : values[component]);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Applies <c>@setenv_&lt;name&gt;:&lt;option&gt;=force</c> to the frame. False for an unknown name or an option
        /// that does not parse (the reference's RLV_RET_FAILED_PARAM); the frame is then unchanged.
        /// </summary>
        public static bool TrySet(LlsdXml.Map frame, string name, string option, out LlsdXml.Map updated)
        {
            updated = frame;
            if (_names.TryGetValue(name, out var entry))
            {
                switch (entry.Kind)
                {
                    case Kind.Real:
                        if (TryParseFloats(option, 1, out var real) == false)
                        {
                            return false;
                        }

                        updated = WorldPersonalSky.Set(frame, entry.Id, real[0]);
                        return true;
                    case Kind.Color:
                    case Kind.Vector2:
                        var count = entry.Kind == Kind.Color ? 3 : 2;
                        if (TryParseFloats(option, count, out var values) == false)
                        {
                            return false;
                        }

                        updated = WriteComponents(frame, entry.Id, values);
                        return true;
                    case Kind.Texture:
                        if (Guid.TryParse(option, out var texture) == false)
                        {
                            return false;
                        }

                        updated = WithValue(frame, entry.Id, new LlsdXml.Scalar<Guid>(texture));
                        return true;
                    default:
                        if (TryParseFloats(option, 1, out var angle) == false)
                        {
                            return false;
                        }

                        updated = SetAngle(frame, entry.Id, angle[0]);
                        return true;
                }
            }

            if (TrySplitLegacy(name, out var legacy, out var component) == false || TryParseFloats(option, 1, out var single) == false)
            {
                return false;
            }

            var current = ReadComponents(frame, legacy.Id, legacy.Kind == Kind.Color ? 3 : 2);
            if (component < 3)
            {
                current[component] = single[0];
            }
            else
            {
                // The intensity scales the colour so its largest component becomes the value (handleLegacySetFn)
                var largest = current.Max();
                if (single[0] == 0f || largest == 0f)
                {
                    Array.Fill(current, single[0]);
                }
                else
                {
                    var factor = 1f + ((single[0] - largest) / largest);
                    for (var index = 0; index < current.Length; index++)
                    {
                        current[index] *= factor;
                    }
                }
            }

            updated = WriteComponents(frame, legacy.Id, current);
            return true;
        }

        /// <summary>
        /// Leading numbers separated by "/", as <c>std::stof</c> and <c>sscanf("%f/%f/%f")</c> read them: anything after
        /// the last number is ignored.
        /// </summary>
        public static bool TryParseFloats(string option, int count, out float[] values)
        {
            values = new float[count];
            var position = 0;
            for (var index = 0; index < count; index++)
            {
                if (index > 0)
                {
                    if (position >= option.Length || option[position] != '/')
                    {
                        return false;
                    }

                    position++;
                }

                if (TryReadNumber(option, ref position, out values[index]) == false)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool TryReadNumber(string text, ref int position, out float value)
        {
            value = 0f;
            var start = position;
            while (start < text.Length && char.IsWhiteSpace(text[start]))
            {
                start++;
            }

            var end = start;
            if (end < text.Length && (text[end] == '+' || text[end] == '-'))
            {
                end++;
            }

            var digits = 0;
            while (end < text.Length && char.IsAsciiDigit(text[end]))
            {
                end++;
                digits++;
            }

            if (end < text.Length && text[end] == '.')
            {
                end++;
                while (end < text.Length && char.IsAsciiDigit(text[end]))
                {
                    end++;
                    digits++;
                }
            }

            if (digits == 0)
            {
                return false;
            }

            // An exponent counts only when digits follow it
            if (end < text.Length && (text[end] == 'e' || text[end] == 'E'))
            {
                var exponent = end + 1;
                if (exponent < text.Length && (text[exponent] == '+' || text[exponent] == '-'))
                {
                    exponent++;
                }

                if (exponent < text.Length && char.IsAsciiDigit(text[exponent]))
                {
                    while (exponent < text.Length && char.IsAsciiDigit(text[exponent]))
                    {
                        exponent++;
                    }

                    end = exponent;
                }
            }

            if (float.TryParse(text.AsSpan(start, end - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value) == false
                || float.IsFinite(value) == false)
            {
                return false;
            }

            position = end;
            return true;
        }

        private static bool TrySplitLegacy(string name, out (Kind Kind, string Id) legacy, out int component)
        {
            legacy = default;
            component = -1;
            if (name.Length < 2 || _legacyNames.TryGetValue(name[..^1], out legacy) == false)
            {
                return false;
            }

            // rlvGetColorComponentFromCharacter
            component = name[^1] switch
            {
                'r' or 'x' => 0,
                'g' or 'y' => 1,
                'b' or 'd' => 2,
                'i' => 3,
                _ => -1,
            };
            var size = legacy.Kind == Kind.Color ? 3 : 2;
            return component >= 0 && (component < size || (component == 3 && legacy.Kind == Kind.Color));
        }

        private static float[] ReadComponents(LlsdXml.Map frame, string id, int count)
        {
            var values = new float[count];
            for (var index = 0; index < count; index++)
            {
                values[index] = WorldPersonalSky.Get(frame, $"{id}.{index}");
            }

            return values;
        }

        private static LlsdXml.Map WriteComponents(LlsdXml.Map frame, string id, float[] values)
        {
            for (var index = 0; index < values.Length; index++)
            {
                frame = WorldPersonalSky.Set(frame, $"{id}.{index}", values[index]);
            }

            return frame;
        }

        private static Guid ReadTexture(LlsdXml.Map frame, string key)
        {
            return frame.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<Guid> id => id.Data,
                LlsdXml.Scalar<string> text when Guid.TryParse(text.Data, out var parsed) => parsed,
                _ => Guid.Empty,
            };
        }

        private static LlsdXml.Map WithValue(LlsdXml.Map frame, string key, LlsdXml.Value value)
        {
            var entries = new Dictionary<string, LlsdXml.Value>(frame.Entries, StringComparer.Ordinal)
            {
                [key] = value,
            };
            return new LlsdXml.Map(entries);
        }

        private static float GetAngle(LlsdXml.Map frame, string name)
        {
            var sun = Direction(frame, "sun_rotation");
            return name switch
            {
                "sunazimuth" => Azimuth(sun),
                "sunelevation" => Elevation(sun),
                "moonazimuth" => Azimuth(Direction(frame, "moon_rotation")),
                "moonelevation" => Elevation(Direction(frame, "moon_rotation")),
                "eastangle" => NormalizeAngle(-Azimuth(sun)) / (2f * MathF.PI),
                _ => Elevation(sun) / (2f * MathF.PI),
            };
        }

        private static LlsdXml.Map SetAngle(LlsdXml.Map frame, string name, float value)
        {
            var sun = Direction(frame, "sun_rotation");
            var moon = Direction(frame, "moon_rotation");
            switch (name)
            {
                case "sunazimuth":
                    return WithRotation(frame, "sun_rotation", FromAzimuthAltitude(value, Elevation(sun)));
                case "sunelevation":
                    return WithRotation(frame, "sun_rotation", FromAzimuthAltitude(Azimuth(sun), Math.Clamp(value, -MathF.PI / 2f, MathF.PI / 2f)));
                case "moonazimuth":
                    return WithRotation(frame, "moon_rotation", FromAzimuthAltitude(value, Elevation(moon)));
                case "moonelevation":
                    return WithRotation(frame, "moon_rotation", FromAzimuthAltitude(Azimuth(moon), Math.Clamp(value, -MathF.PI / 2f, MathF.PI / 2f)));
                case "eastangle":
                {
                    // The moon sits opposite the sun (legacy WindLight)
                    var azimuth = -value * 2f * MathF.PI;
                    var elevation = Elevation(sun);
                    frame = WithRotation(frame, "sun_rotation", FromAzimuthAltitude(azimuth, elevation));
                    return WithRotation(frame, "moon_rotation", FromAzimuthAltitude(azimuth + MathF.PI, -elevation));
                }

                default:
                {
                    var azimuth = Azimuth(sun);
                    var elevation = value * 2f * MathF.PI;
                    frame = WithRotation(frame, "sun_rotation", FromAzimuthAltitude(azimuth, elevation));
                    return WithRotation(frame, "moon_rotation", FromAzimuthAltitude(azimuth + MathF.PI, -elevation));
                }
            }
        }

        private static Vector3 Direction(LlsdXml.Map frame, string key)
        {
            return Vector3.Transform(Vector3.UnitX, WorldPersonalSky.ReadRotation(frame, key) ?? Quaternion.Identity);
        }

        private static LlsdXml.Map WithRotation(LlsdXml.Map frame, string key, Quaternion rotation)
        {
            return WorldPersonalSky.With(frame, key, false, rotation.X, rotation.Y, rotation.Z, rotation.W);
        }

        /// <summary>rlvGetAzimuthFromDirectionVector: [0, 2π), 0 when y is zero and π/2 when x is.</summary>
        private static float Azimuth(Vector3 direction)
        {
            if (IsZero(direction.Y))
            {
                return 0f;
            }

            if (IsZero(direction.X))
            {
                return MathF.PI / 2f;
            }

            var azimuth = MathF.Atan2(direction.Y, direction.X);
            return azimuth >= 0f ? azimuth : azimuth + (2f * MathF.PI);
        }

        /// <summary>rlvGetElevationFromDirectionVector: [0, 2π), wider than ±π/2 on the axis planes.</summary>
        private static float Elevation(Vector3 direction)
        {
            if (IsZero(direction.Z))
            {
                return 0f;
            }

            float elevation;
            if (IsZero(direction.X) && IsZero(direction.Y) == false)
            {
                elevation = MathF.Atan2(direction.Z, direction.Y);
            }
            else if (IsZero(direction.X) == false && IsZero(direction.Y))
            {
                elevation = MathF.Atan2(direction.Z, direction.X);
            }
            else
            {
                elevation = MathF.Asin(Math.Clamp(direction.Z, -1f, 1f));
            }

            return elevation >= 0f ? elevation : elevation + (2f * MathF.PI);
        }

        /// <summary>convert_azimuth_and_altitude_to_quat (llsettingssky.cpp:48): the rotation taking +X to the direction.</summary>
        public static Quaternion FromAzimuthAltitude(float azimuth, float altitude)
        {
            var direction = new Vector3(
                MathF.Cos(azimuth) * MathF.Cos(altitude),
                MathF.Sin(azimuth) * MathF.Cos(altitude),
                MathF.Sin(altitude));
            var axis = Vector3.Cross(Vector3.UnitX, direction);
            var angle = MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.UnitX, direction), -1f, 1f));
            if (axis.LengthSquared() < 1e-12f)
            {
                // Straight ahead needs no turn; straight behind turns half way about the vertical
                return angle < MathF.PI / 2f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI);
            }

            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), angle);
        }

        private static float NormalizeAngle(float angle)
        {
            while (angle < 0f)
            {
                angle += 2f * MathF.PI;
            }

            while (angle > 2f * MathF.PI)
            {
                angle -= 2f * MathF.PI;
            }

            return angle;
        }

        private static bool IsZero(float value)
        {
            // llmath.h:102 is_zero: exactly plus or minus zero
            return value == 0f;
        }

        private static string Format(float value)
        {
            return value.ToString("F6", CultureInfo.InvariantCulture);
        }
    }
}
