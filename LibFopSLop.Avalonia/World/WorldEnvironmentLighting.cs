using System.Numerics;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// One resolved region environment lighting sample. Directions use the Second Life region frame
    /// (x east, y north, z up) and colors are the raw EEP values before any exposure scaling.
    /// </summary>
    public sealed record WorldEnvironmentLighting(
        double Position,
        Vector3 SunDirection,
        Vector3 SunlightColor,
        Vector3 HorizonColor,
        Vector3 ZenithColor,
        float Daylight)
    {
        public Vector3 MoonDirection { get; init; } = -Vector3.UnitZ;
        public float MoonBrightness { get; init; } = 0.5f;
        public float StarBrightness { get; init; }
        public Vector3 WaterColor { get; init; } = new(0.016f, 0.149f, 0.251f);
        public float WaterFogDensity { get; init; } = 10f;
        public Guid CloudTextureId { get; init; }
        public Guid MoonTextureId { get; init; }

        public bool SunIsUp => SunDirection.Z >= 0f;
        public bool MoonIsUp => MoonDirection.Z >= 0f;

        /// <summary>
        /// The direct-light direction as the official viewer chooses it: the sun while it is up, otherwise
        /// the moon, otherwise straight down (LLSettingsSky::getLightDirection).
        /// </summary>
        public Vector3 LightDirection => SunIsUp
            ? SunDirection
            : MoonIsUp
                ? MoonDirection
                : -Vector3.UnitZ;

        /// <summary>
        /// The direct-light color: the attenuated sunlight while the sun is up, otherwise the moonlight
        /// color (which shares the sunlight color) scaled by the frame's moon brightness
        /// (LLSettingsSky::calculateLightSettings).
        /// </summary>
        public Vector3 LightColor => SunIsUp
            ? SunlightColor
            : MoonIsUp
                ? SunlightColor * MoonBrightness
                : Vector3.Zero;
    }

    /// <summary>
    /// Resolves the active sky from a region's <see cref="EnvironmentSettings"/> day cycle. The position
    /// formula and the sun direction match the official viewer: <c>fmod(epoch + dayOffset, dayLength) / dayLength</c>
    /// (LLEnvironment::DayInstance::getProgress, llenvironment.cpp:2758-2767) and
    /// <c>LLVector3::x_axis * sun_rotation</c>, normalized (LLSettingsSky::calculateHeavenlyBodyPositions,
    /// llsettingssky.cpp:1335-1350). Bounding keyframes are blended linearly across the wrap point; the
    /// official viewer uses an LLSettingsBlender but the sky track here is a short keyframe list.
    /// </summary>
    public static class WorldEnvironment
    {
        private const string SkyType = "sky";

        /// <summary>
        /// Maps the World tab Environment time selection (0 estate clock, 1 sunrise, 2 day, 3 sunset,
        /// 4 night) to a fixed day-cycle position; null follows the estate clock.
        /// </summary>
        public static double? PresetPosition(int option)
        {
            return option switch
            {
                1 => 0.25,
                2 => 0.5,
                3 => 0.75,
                4 => 0.0,
                _ => null,
            };
        }

        /// <summary>The normalized day-cycle position for a UTC time, or -1 when the region has no cycle.</summary>
        public static double TrackPosition(double dayLength, double dayOffset, DateTimeOffset now)
        {
            if (double.IsFinite(dayLength) == false
                || dayLength <= 0
                || double.IsFinite(dayOffset) == false)
            {
                return -1;
            }

            var seconds = now.ToUnixTimeMilliseconds() / 1000.0 + dayOffset;
            var position = seconds % dayLength;
            if (position < 0)
            {
                position += dayLength;
            }

            return position / dayLength;
        }

        /// <summary>
        /// Resolves the sun and sky colors for the current day-cycle position. <paramref name="forcedPosition"/>
        /// (0..1, wrapped) is for diagnostics and A/B captures; null uses the region's clock.
        /// </summary>
        public static WorldEnvironmentLighting? Resolve(
            EnvironmentSettings? settings,
            DateTimeOffset now,
            double? forcedPosition = null)
        {
            if (settings is null)
            {
                return null;
            }

            var position = forcedPosition ?? TrackPosition(settings.DayLength, settings.DayOffset, now);
            if (double.IsFinite(position) == false || position < 0)
            {
                return null;
            }

            position %= 1.0;
            if (position < 0)
            {
                position += 1.0;
            }

            var track = settings.Tracks.FirstOrDefault(track =>
                track.Keyframes.Any(keyframe => string.Equals(keyframe.Type, SkyType, StringComparison.OrdinalIgnoreCase)));
            if (track is null || track.Keyframes.Count == 0)
            {
                return null;
            }

            var keyframes = track.Keyframes.OrderBy(keyframe => keyframe.Position).ToArray();
            var (first, second, blend) = BoundingKeyframes(keyframes, position);
            var firstValues = ReadFrame(settings, first);
            var secondValues = ReadFrame(settings, second);
            if (firstValues is null && secondValues is null)
            {
                return null;
            }

            if (firstValues is null)
            {
                firstValues = secondValues;
                blend = 0;
            }
            else if (secondValues is null)
            {
                secondValues = firstValues;
                blend = 0;
            }

            var direction = Vector3.Lerp(firstValues!.SunDirection, secondValues!.SunDirection, blend);
            if (direction.LengthSquared() < 0.000001f)
            {
                direction = firstValues.SunDirection;
            }

            direction = Vector3.Normalize(direction);
            var moonDirection = Vector3.Lerp(firstValues.MoonDirection, secondValues.MoonDirection, blend);
            if (moonDirection.LengthSquared() < 0.000001f)
            {
                moonDirection = -Vector3.UnitZ;
            }
            else
            {
                moonDirection = Vector3.Normalize(moonDirection);
            }

            TryReadWater(settings, out var waterColor, out var waterFogDensity);
            return new WorldEnvironmentLighting(
                position,
                direction,
                Vector3.Lerp(firstValues.SunlightColor, secondValues.SunlightColor, blend),
                Vector3.Lerp(firstValues.HorizonColor, secondValues.HorizonColor, blend),
                Vector3.Lerp(firstValues.ZenithColor, secondValues.ZenithColor, blend),
                SmoothStep(-0.08f, 0.12f, direction.Z))
            {
                MoonDirection = moonDirection,
                MoonBrightness = MathF.Max(0, Lerp(firstValues.MoonBrightness, secondValues.MoonBrightness, blend)),
                StarBrightness = MathF.Max(0, Lerp(firstValues.StarBrightness, secondValues.StarBrightness, blend)),
                WaterColor = waterColor,
                WaterFogDensity = waterFogDensity,
                CloudTextureId = firstValues.CloudTextureId != Guid.Empty
                    ? firstValues.CloudTextureId
                    : secondValues.CloudTextureId,
                MoonTextureId = firstValues.MoonTextureId != Guid.Empty
                    ? firstValues.MoonTextureId
                    : secondValues.MoonTextureId,
            };
        }

        /// <summary>
        /// Reads the region water track's <c>water_fog_color</c> and <c>water_fog_density</c>. Water uses
        /// track 0 in LLSettingsDay; the values drive the base water color and the underwater fog.
        /// </summary>
        private static bool TryReadWater(EnvironmentSettings settings, out Vector3 color, out float density)
        {
            color = new Vector3(0.016f, 0.149f, 0.251f);
            density = 10f;
            var track = settings.Tracks.FirstOrDefault(track =>
                track.Keyframes.Any(keyframe => string.Equals(keyframe.Type, "water", StringComparison.OrdinalIgnoreCase)));
            if (track is null)
            {
                return false;
            }

            var found = false;
            foreach (var keyframe in track.Keyframes)
            {
                if (settings.Frames.TryGetValue(keyframe.KeyName, out var value) == false
                    || value is not LlsdXml.Map frame)
                {
                    continue;
                }

                if (TryReadFloats(frame, "water_fog_color", out var values) && values.Length >= 3)
                {
                    color = new Vector3(values[0], values[1], values[2]);
                    found = true;
                }

                if (TryReadFloat(frame, "water_fog_density", out var densityValue))
                {
                    density = MathF.Max(0, densityValue);
                    found = true;
                }

                if (found)
                {
                    break;
                }
            }

            return found;
        }

        private static float Lerp(float first, float second, float blend)
        {
            return first + (second - first) * blend;
        }

        private static (EnvironmentKeyframe First, EnvironmentKeyframe Second, float Blend) BoundingKeyframes(
            EnvironmentKeyframe[] keyframes,
            double position)
        {
            if (keyframes.Length == 1)
            {
                return (keyframes[0], keyframes[0], 0);
            }

            if (position < keyframes[0].Position)
            {
                var first = keyframes[0];
                var previous = keyframes[^1];
                var span = first.Position + 1 - previous.Position;
                var blend = (float)((position + 1 - previous.Position) / Math.Max(span, 0.000001));
                return (previous, first, Math.Clamp(blend, 0, 1));
            }

            var index = 0;
            for (var candidate = 0; candidate < keyframes.Length; candidate++)
            {
                if (keyframes[candidate].Position <= position)
                {
                    index = candidate;
                }
                else
                {
                    break;
                }
            }

            var start = keyframes[index];
            var end = index + 1 < keyframes.Length ? keyframes[index + 1] : keyframes[0];
            var distance = end.Position > start.Position
                ? end.Position - start.Position
                : end.Position + 1 - start.Position;
            var fraction = (float)((position - start.Position) / Math.Max(distance, 0.000001));
            return (start, end, Math.Clamp(fraction, 0, 1));
        }

        private static FrameValues? ReadFrame(EnvironmentSettings settings, EnvironmentKeyframe keyframe)
        {
            if (settings.Frames.TryGetValue(keyframe.KeyName, out var value) == false
                || value is not LlsdXml.Map frame
                || TryReadFloats(frame, "sun_rotation", out var rotation) == false
                || rotation.Length < 4)
            {
                return null;
            }

            var quaternion = Quaternion.Normalize(new Quaternion(rotation[0], rotation[1], rotation[2], rotation[3]));
            var direction = Vector3.Transform(Vector3.UnitX, quaternion);
            if (direction.LengthSquared() < 0.000001f)
            {
                return null;
            }

            direction = Vector3.Normalize(direction);
            var sunlight = TryReadFloats(frame, "sunlight_color", out var sunColor) && sunColor.Length >= 3
                ? new Vector3(sunColor[0], sunColor[1], sunColor[2])
                : new Vector3(0.735f, 0.782f, 0.9f);
            var horizon = new Vector3(0.24f);
            var zenith = new Vector3(0.45f);
            if (frame.Entries.GetValueOrDefault("legacy_haze") is LlsdXml.Map haze)
            {
                if (TryReadFloats(haze, "blue_horizon", out var horizonColor) && horizonColor.Length >= 3)
                {
                    horizon = new Vector3(horizonColor[0], horizonColor[1], horizonColor[2]);
                }

                if (TryReadFloats(haze, "blue_density", out var zenithColor) && zenithColor.Length >= 3)
                {
                    zenith = new Vector3(zenithColor[0], zenithColor[1], zenithColor[2]);
                }
            }

            var moonDirection = -Vector3.UnitZ;
            if (TryReadFloats(frame, "moon_rotation", out var moonRotation) && moonRotation.Length >= 4)
            {
                var moonQuaternion = Quaternion.Normalize(new Quaternion(moonRotation[0], moonRotation[1], moonRotation[2], moonRotation[3]));
                var moon = Vector3.Transform(Vector3.UnitX, moonQuaternion);
                if (moon.LengthSquared() > 0.000001f)
                {
                    moonDirection = Vector3.Normalize(moon);
                }
            }

            return new FrameValues(
                direction,
                sunlight,
                horizon,
                zenith,
                moonDirection,
                TryReadFloat(frame, "moon_brightness", out var moonBrightness) ? moonBrightness : 0.5f,
                TryReadFloat(frame, "star_brightness", out var starBrightness) ? starBrightness : 0f,
                TryReadGuid(frame, "cloud_id", out var cloudId) ? cloudId : Guid.Empty,
                TryReadGuid(frame, "moon_id", out var moonId) ? moonId : Guid.Empty);
        }

        private static bool TryReadGuid(LlsdXml.Map map, string key, out Guid value)
        {
            if (map.Entries.GetValueOrDefault(key) is LlsdXml.Scalar<Guid> id && id.Data != Guid.Empty)
            {
                value = id.Data;
                return true;
            }

            value = Guid.Empty;
            return false;
        }

        private static bool TryReadFloat(LlsdXml.Map map, string key, out float value)
        {
            switch (map.Entries.GetValueOrDefault(key))
            {
                case LlsdXml.Scalar<double> real:
                    value = (float)real.Data;
                    return float.IsFinite(value);
                case LlsdXml.Scalar<int> integer:
                    value = integer.Data;
                    return true;
                case LlsdXml.Scalar<uint> unsigned:
                    value = unsigned.Data;
                    return true;
                default:
                    value = 0;
                    return false;
            }
        }

        private static bool TryReadFloats(LlsdXml.Map map, string key, out float[] values)
        {
            values = [];
            if (map.Entries.GetValueOrDefault(key) is not LlsdXml.Array array)
            {
                return false;
            }

            var list = new List<float>(array.Items.Count);
            foreach (var item in array.Items)
            {
                switch (item)
                {
                    case LlsdXml.Scalar<double> real:
                        list.Add((float)real.Data);
                        break;
                    case LlsdXml.Scalar<int> integer:
                        list.Add(integer.Data);
                        break;
                    case LlsdXml.Scalar<uint> unsigned:
                        list.Add(unsigned.Data);
                        break;
                    default:
                        return false;
                }
            }

            values = list.ToArray();
            return values.Length > 0;
        }

        private static float SmoothStep(float minimum, float maximum, float value)
        {
            var fraction = Math.Clamp((value - minimum) / Math.Max(maximum - minimum, 0.000001f), 0f, 1f);
            return fraction * fraction * (3f - 2f * fraction);
        }

        private sealed record FrameValues(
            Vector3 SunDirection,
            Vector3 SunlightColor,
            Vector3 HorizonColor,
            Vector3 ZenithColor,
            Vector3 MoonDirection,
            float MoonBrightness,
            float StarBrightness,
            Guid CloudTextureId,
            Guid MoonTextureId);
    }
}
