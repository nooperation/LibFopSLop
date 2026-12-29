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
        /// <summary>
        /// The sky frame's sun_scale/moon_scale (defaults 1.0). The heavenly-body discs use an angular
        /// radius of 0.1 * scale * diskRadius with diskRadius 0.5 (sun) / 0.45 (moon)
        /// (LLVOSky::updateHeavenlyBodyGeometry, llvosky.cpp:72-73,1121-1135).
        /// </summary>
        public float SunScale { get; init; } = 1f;
        public float MoonScale { get; init; } = 1f;
        public Vector3 WaterColor { get; init; } = new(0.016f, 0.149f, 0.251f);
        public float WaterFogDensity { get; init; } = 2f;
        /// <summary>
        /// The water track's <c>underwater_fog_mod</c> (default 0.25, LLSettingsWater::defaults). Under
        /// water the effective fog density is <c>pow(density, mod)</c>, so authored densities are damped
        /// while the surface stays dense (LLSettingsWater::getModifiedWaterFogDensity,
        /// llinventory/llsettingswater.cpp:378-401).
        /// </summary>
        public float WaterFogMod { get; init; } = 0.25f;
        /// <summary>
        /// The water track's <c>fresnel_scale</c>/<c>fresnel_offset</c> (defaults 0.3999 and 0.5,
        /// LLSettingsWater::defaults), used by the official waterF.glsl Fresnel factors: each wave
        /// layer contributes <c>clamp01(dot(view, wave) * scale + offset)</c>.
        /// </summary>
        public float WaterFresnelScale { get; init; } = 0.3999f;
        public float WaterFresnelOffset { get; init; } = 0.5f;
        /// <summary>
        /// The water track's <c>wave1_direction</c>/<c>wave2_direction</c> (defaults (1.05, -0.42) and (1.11, -1.16),
        /// LLSettingsWater::defaults): the scroll directions of waterV.glsl's big wave and two little-wave samples.
        /// </summary>
        public Vector2 WaterWave1Direction { get; init; } = DefaultWave1Direction;
        public Vector2 WaterWave2Direction { get; init; } = DefaultWave2Direction;

        internal static readonly Vector2 DefaultWave1Direction = new(1.04999f, -0.42000f);
        internal static readonly Vector2 DefaultWave2Direction = new(1.10999f, -1.16000f);
        /// <summary>
        /// The water track's <c>scale_above</c> refraction distortion (default 0.0299, matching
        /// LLSettingsWater::defaults), used to offset the screen-space refraction sample by the wave normal.
        /// </summary>
        public float WaterRefractionScale { get; init; } = 0.0299f;
        /// <summary>
        /// The water track's <c>scale_below</c> (default 0.2). The official water pool switches refScale to
        /// this when the camera is underwater (lldrawpoolwater.cpp:283-290), producing the stronger
        /// wave distortion seen from below the surface.
        /// </summary>
        public float WaterRefractionScaleBelow { get; init; } = 0.2f;
        public Guid CloudTextureId { get; init; }
        public Guid MoonTextureId { get; init; }
        public Guid SunTextureId { get; init; }
        public Guid WaterNormalTextureId { get; init; }
        public Guid RainbowTextureId { get; init; }
        public Guid HaloTextureId { get; init; }
        /// <summary>
        /// The star texture (<c>bloom_id</c>); the official falls back to IMG_BLOOM1 when a frame does not
        /// author one (llsettingssky.cpp GetDefaultBloomTextureId, llvosky.cpp setBloomTextures).
        /// </summary>
        public Guid BloomTextureId { get; init; }
        /// <summary>
        /// The cloud, sun and star texture of the sky this one blends into, by <see cref="SkyTextureBlend"/>, or empty when it is
        /// the same one (LLSettingsSky::blend, mNextCloudTextureId and the like, llsettingssky.cpp:677-682).
        /// </summary>
        public Guid NextCloudTextureId { get; init; }
        public Guid NextSunTextureId { get; init; }
        public Guid NextBloomTextureId { get; init; }
        public float SkyTextureBlend { get; init; }
        /// <summary>The same for the waves of the water setting.</summary>
        public Guid NextWaterNormalTextureId { get; init; }
        public float WaterTextureBlend { get; init; }

        /// <summary>The textures to have ready besides the current ones.</summary>
        public IEnumerable<Guid> NextTextureIds =>
            new[] { NextCloudTextureId, NextSunTextureId, NextBloomTextureId, NextWaterNormalTextureId }.Where(static id => id != Guid.Empty);

        /// <summary>The first texture, and the next one unless it is the same or missing.</summary>
        internal static (Guid First, Guid Next) TexturePair(Guid first, Guid next) =>
            first == Guid.Empty ? (next, Guid.Empty) : (first, next == first ? Guid.Empty : next);

        /// <summary>Of a pair already blending, the one that shows more: only two textures can be mixed.</summary>
        private static Guid Dominant(Guid first, Guid next, float blend) => next != Guid.Empty && blend > 0.5f ? next : first;

        /// <summary>LLSettingsSky::GetDefaultBloomTextureId (IMG_BLOOM1).</summary>
        public static readonly Guid DefaultBloomTextureId = new("3c59f7fe-9dc8-47f9-8aaf-a9dd1fbc3bef");
        // The authored cloud layer: cloud_color tints the lit cloud, cloud_scale maps the noise field,
        // cloud_pos_density1/2 carry the large/small layer offsets and density weights, and the scroll
        // rate advances the large layer (llsettingsvo.cpp:774-777, skyF.glsl cloudsF.glsl:110-180).
        public Vector3 CloudColor { get; init; } = new(0.4099f);
        public float CloudScale { get; init; } = 0.4199f;
        public Vector4 CloudPosDensity1 { get; init; } = new(1f, 0.526f, 1f, 0f);
        public Vector4 CloudPosDensity2 { get; init; } = new(1f, 0.526f, 1f, 0f);
        public Vector2 CloudScrollRate { get; init; } = new(0.2f, 0.01f);
        public float CloudVariance { get; init; }
        public float CloudShadow { get; init; } = 0.2699f;
        // EEP atmospheric optics: moisture drives the rainbow layer, ice the 22-degree halo;
        // both are zeroed by the viewer when neither sun nor moon is up (lldrawpoolwlsky.cpp:197-202).
        public float MoistureLevel { get; init; }
        public float DropletRadius { get; init; } = 800f;
        public float IceLevel { get; init; }
        // Display-referred colors from the official legacy atmospheric model
        // (LLAtmospherics::calcSkyColorWLVert/calcSkyColorInDir, lllegacyatmospherics.cpp:206-378).
        // They are exposed separately from the raw legacy_haze coefficients so the renderer can
        // A/B the two before consuming them.
        public Vector3 AtmosphericHorizonColor { get; init; }
        public Vector3 AtmosphericSunHorizonColor { get; init; }
        public Vector3 AtmosphericZenithColor { get; init; }
        // Raw legacy_haze coefficients for the per-pixel skyF.glsl atmosphere in the sky shader.
        public Vector3 AtmosphereBlueDensity { get; init; }
        public Vector3 AtmosphereBlueHorizon { get; init; }
        public float AtmosphereHazeDensity { get; init; }
        public float AtmosphereHazeHorizon { get; init; }
        public float AtmosphereDensityMultiplier { get; init; }
        // Scales the distance the atmospheric line integral covers; LLSettingsSky defaults it to
        // 0.8 (llsettingssky.cpp:1226) and calcAtmosphericVars multiplies it into the haze exponent.
        public float AtmosphereDistanceMultiplier { get; init; } = 0.8f;
        public float AtmosphereMaxY { get; init; } = 4000f;
        public Vector3 AtmosphereGlow { get; init; }
        public Vector3 AtmosphereAmbient { get; init; }
        public Vector3 AtmosphereSunlight { get; init; }
        public float AtmosphereSunGlowFactor { get; init; }
        public float AtmosphereCloudShadow { get; init; }

        /// <summary>
        /// The haze-glow factor the deferred fog uses (LLSettingsSky::getSunMoonGlowFactor): 1 with
        /// the sun up, moon_brightness * 0.25 with only the moon up, else 0. Unlike the sky shader the
        /// fog has no below-1 cutoff.
        /// </summary>
        public float AtmosphereFogGlowFactor { get; init; }

        /// <summary>
        /// The sky's <c>reflection_probe_ambiance</c>; 0 for classic skies that do not carry the key.
        /// </summary>
        public float ReflectionProbeAmbiance { get; init; }

        /// <summary>
        /// True when the sky has no <c>reflection_probe_ambiance</c> key: a pre-PBR "classic" sky
        /// (LLSettingsSky::canAutoAdjust with RenderSkyAutoAdjustLegacy off, llsettingsvo.cpp:810).
        /// Classic skies light with the legacy curves and tone map with the legacy gamma.
        /// </summary>
        public bool ClassicSky { get; init; } = true;

        /// <summary>The sky's <c>gamma</c> (default 1).</summary>
        public float SkyGamma { get; init; } = 1f;

        /// <summary>
        /// sky_hdr_scale (llsettingsvo.cpp:840): sqrt(gamma) * 2 when the sky sets a non-zero
        /// reflection_probe_ambiance, else 1.
        /// </summary>
        public float SkyHdrScale => ClassicSky == false && ReflectionProbeAmbiance != 0f
            ? MathF.Sqrt(MathF.Max(0f, SkyGamma)) * 2f
            : 1f;

        /// <summary>
        /// The deferred sun/moon colour (pipeline.cpp setupHWLights): the sky's sunlight_color (the
        /// moon shares it) normalized so its largest channel is at most 1 and clamped, black when
        /// neither body is up. Shaders attenuate it per pixel through the atmosphere.
        /// </summary>
        public Vector3 DeferredSunlight
        {
            get
            {
                if (SunIsUp == false && MoonIsUp == false)
                {
                    return Vector3.Zero;
                }

                return ClampDeferredColor(SunlightColor);
            }
        }

        /// <summary>Normalizes a colour so its largest channel is at most 1, then clamps it to [0, 1].</summary>
        public static Vector3 ClampDeferredColor(Vector3 color)
        {
            var maximum = MathF.Max(color.X, MathF.Max(color.Y, color.Z));
            if (maximum > 1f)
            {
                color *= 1f / maximum;
            }

            return Vector3.Clamp(color, Vector3.Zero, Vector3.One);
        }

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

        /// <summary>
        /// Blends two resolved environment samples over a transition (<paramref name="mix"/> 0..1,
        /// linear in time like <c>LLSettingsBlenderTimeDelta::calculateBlend</c>). The official viewer
        /// blends the numeric sky/water settings linearly, slerps the sun and moon rotations and
        /// switches non-numeric values such as texture ids at the 0.5 break point
        /// (llsettingsbase.cpp:336,391, llinventory/llsettingssky.cpp:590-680). Directions are
        /// normalized after the linear blend so the light sweeps between the two region suns.
        /// </summary>
        public static WorldEnvironmentLighting Lerp(
            WorldEnvironmentLighting start,
            WorldEnvironmentLighting end,
            float mix)
        {
            var t = Math.Clamp(mix, 0f, 1f);
            var useEnd = t > 0.5f;
            var clouds = TexturePair(
                Dominant(start.CloudTextureId, start.NextCloudTextureId, start.SkyTextureBlend),
                Dominant(end.CloudTextureId, end.NextCloudTextureId, end.SkyTextureBlend));
            var suns = TexturePair(
                Dominant(start.SunTextureId, start.NextSunTextureId, start.SkyTextureBlend),
                Dominant(end.SunTextureId, end.NextSunTextureId, end.SkyTextureBlend));
            var blooms = TexturePair(
                Dominant(start.BloomTextureId, start.NextBloomTextureId, start.SkyTextureBlend),
                Dominant(end.BloomTextureId, end.NextBloomTextureId, end.SkyTextureBlend));
            var waterNormals = TexturePair(
                Dominant(start.WaterNormalTextureId, start.NextWaterNormalTextureId, start.WaterTextureBlend),
                Dominant(end.WaterNormalTextureId, end.NextWaterNormalTextureId, end.WaterTextureBlend));
            return new WorldEnvironmentLighting(
                end.Position,
                BlendDirection(start.SunDirection, end.SunDirection, t),
                Vector3.Lerp(start.SunlightColor, end.SunlightColor, t),
                Vector3.Lerp(start.HorizonColor, end.HorizonColor, t),
                Vector3.Lerp(start.ZenithColor, end.ZenithColor, t),
                start.Daylight + (end.Daylight - start.Daylight) * t)
            {
                MoonDirection = BlendDirection(start.MoonDirection, end.MoonDirection, t),
                MoonBrightness = Mix(start.MoonBrightness, end.MoonBrightness, t),
                StarBrightness = Mix(start.StarBrightness, end.StarBrightness, t),
                WaterColor = Vector3.Lerp(start.WaterColor, end.WaterColor, t),
                WaterFogDensity = Mix(start.WaterFogDensity, end.WaterFogDensity, t),
                WaterFogMod = Mix(start.WaterFogMod, end.WaterFogMod, t),
                WaterFresnelScale = Mix(start.WaterFresnelScale, end.WaterFresnelScale, t),
                WaterFresnelOffset = Mix(start.WaterFresnelOffset, end.WaterFresnelOffset, t),
                WaterWave1Direction = Vector2.Lerp(start.WaterWave1Direction, end.WaterWave1Direction, t),
                WaterWave2Direction = Vector2.Lerp(start.WaterWave2Direction, end.WaterWave2Direction, t),
                WaterRefractionScale = Mix(start.WaterRefractionScale, end.WaterRefractionScale, t),
                WaterRefractionScaleBelow = Mix(start.WaterRefractionScaleBelow, end.WaterRefractionScaleBelow, t),
                CloudTextureId = clouds.First,
                NextCloudTextureId = clouds.Next,
                SkyTextureBlend = t,
                MoonTextureId = useEnd ? end.MoonTextureId : start.MoonTextureId,
                SunTextureId = suns.First,
                NextSunTextureId = suns.Next,
                WaterNormalTextureId = waterNormals.First,
                NextWaterNormalTextureId = waterNormals.Next,
                WaterTextureBlend = t,
                RainbowTextureId = useEnd ? end.RainbowTextureId : start.RainbowTextureId,
                HaloTextureId = useEnd ? end.HaloTextureId : start.HaloTextureId,
                BloomTextureId = blooms.First,
                NextBloomTextureId = blooms.Next,
                CloudColor = Vector3.Lerp(start.CloudColor, end.CloudColor, t),
                CloudScale = Mix(start.CloudScale, end.CloudScale, t),
                CloudPosDensity1 = Vector4.Lerp(start.CloudPosDensity1, end.CloudPosDensity1, t),
                CloudPosDensity2 = Vector4.Lerp(start.CloudPosDensity2, end.CloudPosDensity2, t),
                CloudScrollRate = Vector2.Lerp(start.CloudScrollRate, end.CloudScrollRate, t),
                CloudVariance = Mix(start.CloudVariance, end.CloudVariance, t),
                CloudShadow = Mix(start.CloudShadow, end.CloudShadow, t),
                MoistureLevel = Mix(start.MoistureLevel, end.MoistureLevel, t),
                DropletRadius = Mix(start.DropletRadius, end.DropletRadius, t),
                IceLevel = Mix(start.IceLevel, end.IceLevel, t),
                AtmosphericHorizonColor = Vector3.Lerp(start.AtmosphericHorizonColor, end.AtmosphericHorizonColor, t),
                AtmosphericSunHorizonColor = Vector3.Lerp(start.AtmosphericSunHorizonColor, end.AtmosphericSunHorizonColor, t),
                AtmosphericZenithColor = Vector3.Lerp(start.AtmosphericZenithColor, end.AtmosphericZenithColor, t),
                AtmosphereBlueDensity = Vector3.Lerp(start.AtmosphereBlueDensity, end.AtmosphereBlueDensity, t),
                AtmosphereBlueHorizon = Vector3.Lerp(start.AtmosphereBlueHorizon, end.AtmosphereBlueHorizon, t),
                AtmosphereHazeDensity = Mix(start.AtmosphereHazeDensity, end.AtmosphereHazeDensity, t),
                AtmosphereHazeHorizon = Mix(start.AtmosphereHazeHorizon, end.AtmosphereHazeHorizon, t),
                AtmosphereDensityMultiplier = Mix(start.AtmosphereDensityMultiplier, end.AtmosphereDensityMultiplier, t),
                AtmosphereDistanceMultiplier = Mix(start.AtmosphereDistanceMultiplier, end.AtmosphereDistanceMultiplier, t),
                AtmosphereMaxY = Mix(start.AtmosphereMaxY, end.AtmosphereMaxY, t),
                AtmosphereGlow = Vector3.Lerp(start.AtmosphereGlow, end.AtmosphereGlow, t),
                AtmosphereAmbient = Vector3.Lerp(start.AtmosphereAmbient, end.AtmosphereAmbient, t),
                AtmosphereSunlight = Vector3.Lerp(start.AtmosphereSunlight, end.AtmosphereSunlight, t),
                AtmosphereSunGlowFactor = Mix(start.AtmosphereSunGlowFactor, end.AtmosphereSunGlowFactor, t),
                AtmosphereCloudShadow = Mix(start.AtmosphereCloudShadow, end.AtmosphereCloudShadow, t),
                AtmosphereFogGlowFactor = Mix(start.AtmosphereFogGlowFactor, end.AtmosphereFogGlowFactor, t),
                ReflectionProbeAmbiance = Mix(start.ReflectionProbeAmbiance, end.ReflectionProbeAmbiance, t),
                SkyGamma = Mix(start.SkyGamma, end.SkyGamma, t),
                ClassicSky = t < 0.5f ? start.ClassicSky : end.ClassicSky,
            };
        }

        private static float Mix(float start, float end, float t)
        {
            return start + (end - start) * t;
        }

        private static Vector3 BlendDirection(Vector3 start, Vector3 end, float t)
        {
            var blended = Vector3.Lerp(start, end, t);
            return blended.LengthSquared() > 0.000001f
                ? Vector3.Normalize(blended)
                : t > 0.5f
                    ? end
                    : start;
        }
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
        /// The sky track the viewer selects for an altitude. <c>track_altitudes</c> carries up to three
        /// thresholds; the viewer picks the first of {0, a0, a1, a2} the altitude does not exceed and
        /// falls back to track 4 when it exceeds all of them (LLEnvironment::calculateSkyTrackForAltitude,
        /// llenvironment.cpp:2415-2425).
        /// </summary>
        public static int CalculateSkyTrackForAltitude(IReadOnlyList<double> trackAltitudes, double altitude)
        {
            if (double.IsFinite(altitude) == false)
            {
                return 1;
            }

            if (altitude <= 0)
            {
                return 1;
            }

            for (var index = 0; index < 3; index++)
            {
                var threshold = index < trackAltitudes.Count ? trackAltitudes[index] : 0;
                if (altitude <= threshold)
                {
                    return index + 1;
                }
            }

            return 4;
        }

        /// <summary>
        /// The sky track with data at or below the altitude-selected track number. The day cycle's
        /// track list is [water, sky 1, sky 2, sky 3, sky 4] (LLSettingsDay::TRACK_WATER=0,
        /// TRACK_GROUND_LEVEL=1, TRACK_MAX=5), so sky track number N is <c>Tracks[N]</c>. The official
        /// track blender walks down from the requested number until it finds a non-empty track
        /// (llenvironment.cpp:2810-2825); a document with no usable track 1 still falls back to the
        /// first sky track present instead of resolving to an empty one.
        /// </summary>
        internal static EnvironmentTrack? SelectSkyTrack(EnvironmentSettings settings, double altitude)
        {
            var selected = CalculateSkyTrackForAltitude(settings.TrackAltitudes, altitude);
            for (var number = Math.Min(selected, settings.Tracks.Count - 1); number >= 1; number--)
            {
                var candidate = settings.Tracks[number];
                if (candidate.Keyframes.Any(keyframe =>
                    string.Equals(keyframe.Type, SkyType, StringComparison.OrdinalIgnoreCase)))
                {
                    return candidate;
                }
            }

            return settings.Tracks.FirstOrDefault(track =>
                track.Keyframes.Any(keyframe => string.Equals(keyframe.Type, SkyType, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>
        /// Resolves the sun and sky colors for the current day-cycle position. <paramref name="forcedPosition"/>
        /// (0..1, wrapped) is for diagnostics and A/B captures; null uses the region's clock.
        /// <paramref name="altitude"/> selects the authored sky track the way
        /// LLEnvironment::calculateSkyTrackForAltitude does (the agent's region-local Z, not the camera's).
        /// </summary>
        public static WorldEnvironmentLighting? Resolve(
            EnvironmentSettings? settings,
            DateTimeOffset now,
            double? forcedPosition = null,
            double altitude = 0)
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

            var track = SelectSkyTrack(settings, altitude);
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

            TryReadWater(settings, position, out var waterColor, out var waterFogDensity, out var waterFogMod, out var waterFresnelScale, out var waterFresnelOffset, out var waterNormals, out var waterBlend, out var waterRefractionScale, out var waterRefractionScaleBelow, out var waterWave1, out var waterWave2);
            var horizontalSun = new Vector2(direction.X, direction.Y);
            if (horizontalSun.LengthSquared() < 0.000001f)
            {
                horizontalSun = Vector2.UnitX;
            }

            horizontalSun = Vector2.Normalize(horizontalSun);
            var sunHorizonDirection = Vector3.Normalize(new Vector3(horizontalSun.X, horizontalSun.Y, 0.06f));
            var antiHorizonDirection = Vector3.Normalize(new Vector3(-horizontalSun.X, -horizontalSun.Y, 0.06f));
            var sunlight = Vector3.Lerp(firstValues.SunlightColor, secondValues.SunlightColor, blend);
            var moonBrightness = MathF.Max(0, Lerp(firstValues.MoonBrightness, secondValues.MoonBrightness, blend));
            // skyF.glsl: sunlight_color while the sun is up, else moonlight_color * 0.7 (the moon
            // shares the sunlight colour, LLSettingsSky::getMoonlightColor, and the sky shader applies
            // no moon brightness). The haze glow factor is 1 with the sun up and moonBrightness * 0.25
            // with the moon up, and the sky shader zeroes the glow whenever the factor is below 1
            // (llsettingssky.cpp:1317-1321); the deferred fog keeps the raw factor.
            var skySunlight = direction.Z >= 0
                ? sunlight
                : sunlight * 0.7f;
            var sunGlowFactor = direction.Z >= 0 ? 1f : 0f;
            var fogGlowFactor = direction.Z >= 0 ? 1f : moonDirection.Z >= 0 ? moonBrightness * 0.25f : 0f;
            var clouds = WorldEnvironmentLighting.TexturePair(firstValues.CloudTextureId, secondValues.CloudTextureId);
            var suns = WorldEnvironmentLighting.TexturePair(firstValues.SunTextureId, secondValues.SunTextureId);
            var blooms = WorldEnvironmentLighting.TexturePair(firstValues.BloomTextureId, secondValues.BloomTextureId);
            var atmosphere = BlendAtmosphere(firstValues, secondValues, blend, skySunlight, sunGlowFactor);
            var atmosphericSunHorizon = AtmosphericHazeColor(atmosphere, direction, sunHorizonDirection);
            var atmosphericHorizon = AtmosphericHazeColor(atmosphere, direction, antiHorizonDirection);
            var atmosphericZenith = AtmosphericHazeColor(atmosphere, direction, Vector3.UnitZ);
            return new WorldEnvironmentLighting(
                position,
                direction,
                Vector3.Lerp(firstValues.SunlightColor, secondValues.SunlightColor, blend),
                Vector3.Lerp(firstValues.HorizonColor, secondValues.HorizonColor, blend),
                Vector3.Lerp(firstValues.ZenithColor, secondValues.ZenithColor, blend),
                SmoothStep(-0.08f, 0.12f, direction.Z))
            {
                MoonDirection = moonDirection,
                MoonBrightness = moonBrightness,
                StarBrightness = MathF.Max(0, Lerp(firstValues.StarBrightness, secondValues.StarBrightness, blend)),
                SunScale = Lerp(firstValues.SunScale, secondValues.SunScale, blend),
                MoonScale = Lerp(firstValues.MoonScale, secondValues.MoonScale, blend),
                WaterColor = waterColor,
                WaterFogDensity = waterFogDensity,
                WaterFogMod = waterFogMod,
                WaterFresnelScale = waterFresnelScale,
                WaterFresnelOffset = waterFresnelOffset,
                WaterWave1Direction = waterWave1,
                WaterWave2Direction = waterWave2,
                WaterRefractionScale = waterRefractionScale,
                WaterRefractionScaleBelow = waterRefractionScaleBelow,
                WaterNormalTextureId = waterNormals.First,
                NextWaterNormalTextureId = waterNormals.Next,
                WaterTextureBlend = waterBlend,
                AtmosphericHorizonColor = atmosphericHorizon,
                AtmosphericSunHorizonColor = atmosphericSunHorizon,
                AtmosphericZenithColor = atmosphericZenith,
                AtmosphereBlueDensity = atmosphere.BlueDensity,
                AtmosphereBlueHorizon = atmosphere.BlueHorizon,
                AtmosphereHazeDensity = atmosphere.HazeDensity,
                AtmosphereHazeHorizon = atmosphere.HazeHorizon,
                AtmosphereDensityMultiplier = atmosphere.DensityMultiplier,
                AtmosphereDistanceMultiplier = atmosphere.DistanceMultiplier,
                AtmosphereMaxY = atmosphere.MaxY,
                AtmosphereGlow = atmosphere.Glow,
                AtmosphereAmbient = atmosphere.Ambient,
                AtmosphereSunlight = atmosphere.Sunlight,
                AtmosphereSunGlowFactor = atmosphere.SunGlowFactor,
                AtmosphereCloudShadow = atmosphere.CloudShadow,
                AtmosphereFogGlowFactor = fogGlowFactor,
                ReflectionProbeAmbiance = Lerp(firstValues.ReflectionProbeAmbiance ?? 0f, secondValues.ReflectionProbeAmbiance ?? 0f, blend),
                ClassicSky = (blend < 0.5f ? firstValues : secondValues).ReflectionProbeAmbiance is null,
                SkyGamma = Lerp(firstValues.Gamma, secondValues.Gamma, blend),
                CloudTextureId = clouds.First,
                NextCloudTextureId = clouds.Next,
                SkyTextureBlend = blend,
                MoonTextureId = firstValues.MoonTextureId != Guid.Empty
                    ? firstValues.MoonTextureId
                    : secondValues.MoonTextureId,
                SunTextureId = suns.First,
                NextSunTextureId = suns.Next,
                RainbowTextureId = firstValues.RainbowTextureId != Guid.Empty
                    ? firstValues.RainbowTextureId
                    : secondValues.RainbowTextureId,
                HaloTextureId = firstValues.HaloTextureId != Guid.Empty
                    ? firstValues.HaloTextureId
                    : secondValues.HaloTextureId,
                BloomTextureId = blooms.First,
                NextBloomTextureId = blooms.Next,
                MoistureLevel = Lerp(firstValues.MoistureLevel, secondValues.MoistureLevel, blend),
                DropletRadius = Lerp(firstValues.DropletRadius, secondValues.DropletRadius, blend),
                IceLevel = Lerp(firstValues.IceLevel, secondValues.IceLevel, blend),
                CloudColor = Vector3.Lerp(firstValues.CloudColor, secondValues.CloudColor, blend),
                CloudScale = Lerp(firstValues.CloudScale, secondValues.CloudScale, blend),
                CloudPosDensity1 = Vector4.Lerp(firstValues.CloudPosDensity1, secondValues.CloudPosDensity1, blend),
                CloudPosDensity2 = Vector4.Lerp(firstValues.CloudPosDensity2, secondValues.CloudPosDensity2, blend),
                CloudScrollRate = Vector2.Lerp(firstValues.CloudScrollRate, secondValues.CloudScrollRate, blend),
                CloudVariance = Lerp(firstValues.CloudVariance, secondValues.CloudVariance, blend),
                CloudShadow = Lerp(firstValues.CloudShadow, secondValues.CloudShadow, blend),
            };
        }

        /// <summary>
        /// Blends the legacy atmospheric parameters of the bounding sky frames. The colors are the
        /// coefficients from <c>legacy_haze</c> (or the frame's top level) and the scalar multipliers.
        /// </summary>
        private static Atmosphere BlendAtmosphere(FrameValues first, FrameValues second, float blend, Vector3 sunlight, float sunGlowFactor)
        {
            return new Atmosphere(
                Vector3.Lerp(first.BlueDensity, second.BlueDensity, blend),
                Vector3.Lerp(first.BlueHorizon, second.BlueHorizon, blend),
                Lerp(first.HazeDensity, second.HazeDensity, blend),
                Lerp(first.HazeHorizon, second.HazeHorizon, blend),
                Lerp(first.DensityMultiplier, second.DensityMultiplier, blend),
                Lerp(first.DistanceMultiplier, second.DistanceMultiplier, blend),
                Vector3.Lerp(first.Ambient, second.Ambient, blend),
                Lerp(first.MaxY, second.MaxY, blend),
                Vector3.Lerp(first.Glow, second.Glow, blend),
                Lerp(first.CloudShadow, second.CloudShadow, blend),
                sunlight,
                sunGlowFactor);
        }

        /// <summary>
        /// Evaluates the EEP sky's atmospheric haze color for a view direction, ported from
        /// <c>class1/deferred/skyF.glsl</c> (the model the current viewer renders with, unlike the
        /// older dome-projected C++ path in lllegacyatmospherics.cpp). Directions use the region
        /// frame (x east, y north, z up) and the returned color is the shader's linear-ish radiance.
        /// </summary>
        private static Vector3 AtmosphericHazeColor(Atmosphere values, Vector3 sunDirection, Vector3 direction)
        {
            direction = Vector3.Normalize(direction);
            var up = direction.Z;
            // skyF.glsl clamps the relative position to the atmosphere height, so the ray length is
            // max_y / sin(elevation) above the horizon and 32000 / sin(elevation) below it.
            var length = up > 0.000001f
                ? values.MaxY / up
                : up < -0.000001f
                    ? 32000f / -up
                    : 32000f;
            var combinedHaze = Vector3.Max(
                new Vector3(MathF.Abs(values.BlueDensity.X), MathF.Abs(values.BlueDensity.Y), MathF.Abs(values.BlueDensity.Z))
                    + new Vector3(MathF.Abs(values.HazeDensity)),
                new Vector3(0.000001f));
            var blueWeight = values.BlueDensity / combinedHaze;
            var hazeWeight = new Vector3(values.HazeDensity) / combinedHaze;

            var sunlight = values.Sunlight;
            var lightAttenuation = (values.BlueDensity + new Vector3(values.HazeDensity * 0.25f)) * (values.DensityMultiplier * values.MaxY);
            var offAxis = 1f / MathF.Max(0.000001f, MathF.Max(0f, up) + sunDirection.Z);
            sunlight *= ComponentExp(-lightAttenuation * offAxis);

            var transmittance = ComponentExp(-combinedHaze * (length * values.DensityMultiplier));
            var glow = 1f - Vector3.Dot(direction, sunDirection);
            glow = MathF.Max(glow, 0.001f);
            glow *= values.Glow.X;
            glow = MathF.Pow(glow, values.Glow.Z);
            glow = values.SunGlowFactor < 1f ? 0f : values.SunGlowFactor * (glow + 0.25f);

            var color = values.BlueHorizon * blueWeight * (sunlight + values.Ambient)
                + (values.HazeHorizon * hazeWeight) * (sunlight * glow + values.Ambient);
            color *= Vector3.One - transmittance;

            // skyF.glsl blends the high-altitude haze color toward the below-cloud color as the
            // atmosphere thins: ambient rises with cloud_shadow and sunlight is dimmed by it, and the
            // below-cloud term is not multiplied by the transmittance.
            var belowAmbient = values.Ambient
                + Vector3.Max(Vector3.Zero, Vector3.One - values.Ambient) * (values.CloudShadow * 0.5f);
            var belowSunlight = sunlight * MathF.Max(0f, 1f - values.CloudShadow);
            var belowCloud = values.BlueHorizon * blueWeight * (belowSunlight + belowAmbient)
                + (values.HazeHorizon * hazeWeight) * (belowSunlight * glow + belowAmbient);
            var sqrtTransmittance = new Vector3(
                MathF.Sqrt(MathF.Max(transmittance.X, 0f)),
                MathF.Sqrt(MathF.Max(transmittance.Y, 0f)),
                MathF.Sqrt(MathF.Max(transmittance.Z, 0f)));
            color += (belowCloud - color) * (Vector3.One - sqrtTransmittance);

            // The shader doubles and clamps the haze color before writing it to the HDR buffer.
            return Vector3.Clamp(color * 2f, Vector3.Zero, new Vector3(5f));
        }

        /// <summary>
        /// Applies the atmosphere's zenith-path extinction to a direct-light colour
        /// (atmosphericsFuncs.glsl:62-76): <c>sunlight *= exp(-(blue_density + haze_density·0.25) ·
        /// (density_multiplier·max_y) / max(1e-6, elevation))</c>. The blue channel is absorbed most, so
        /// the direct light warms and dims as the sun (or moon) approaches the horizon — the official
        /// object lighting receives the same attenuated <c>sunlit</c> colour.
        /// </summary>
        public static Vector3 AttenuateSunlight(Vector3 sunlight, WorldEnvironmentLighting lighting)
        {
            // LightDirection is in region coordinates (z up); its z component is the elevation.
            var elevation = MathF.Max(lighting.LightDirection.Z, 1e-6f);
            var attenuation = (lighting.AtmosphereBlueDensity + new Vector3(lighting.AtmosphereHazeDensity * 0.25f))
                * (lighting.AtmosphereDensityMultiplier * lighting.AtmosphereMaxY);
            var inverseElevation = 1f / elevation;
            return new Vector3(
                sunlight.X * MathF.Exp(-attenuation.X * inverseElevation),
                sunlight.Y * MathF.Exp(-attenuation.Y * inverseElevation),
                sunlight.Z * MathF.Exp(-attenuation.Z * inverseElevation));
        }

        /// <summary>
        /// calcAtmosphericVars' amblit in the sky's sRGB space: cloud cover lifts the ambient, then
        /// <c>pow(tmpAmbient, 0.9) * 0.57</c> (atmosphericsFuncs.glsl:112-125). The shader applies the
        /// per-normal ambientLighting term and, for probe-ambiance skies, the luminance of its
        /// linear value.
        /// </summary>
        public static Vector3 ComputeAmblit(Vector3 ambient, float cloudShadow)
        {
            var temporary = ambient + (Vector3.One - ambient) * (cloudShadow * 0.5f);
            return new Vector3(
                MathF.Pow(MathF.Max(temporary.X, 0f), 0.9f),
                MathF.Pow(MathF.Max(temporary.Y, 0f), 0.9f),
                MathF.Pow(MathF.Max(temporary.Z, 0f), 0.9f)) * 0.57f;
        }

        /// <summary>
        /// The deferred sunlit colour the object shaders receive (calcAtmosphericVarsLinear): the
        /// clamped sun/moon colour attenuated through the atmosphere, linearised for probe-ambiance
        /// skies and left in sRGB space for classic skies (RenderSkySunlightScale is 1).
        /// </summary>
        public static Vector3 ComputeSunlit(WorldEnvironmentLighting lighting)
        {
            var sunlit = AttenuateSunlight(lighting.DeferredSunlight, lighting);
            return lighting.ClassicSky ? sunlit : SrgbToLinear(sunlit);
        }

        /// <summary>The exact sRGB to linear transfer (the shaders' srgb_to_linear).</summary>
        public static Vector3 SrgbToLinear(Vector3 color)
        {
            return new Vector3(SrgbToLinear(color.X), SrgbToLinear(color.Y), SrgbToLinear(color.Z));
        }

        public static float SrgbToLinear(float value)
        {
            value = MathF.Max(value, 0f);
            return value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
        }

        private static Vector3 ComponentExp(Vector3 value)
        {
            return new Vector3(MathF.Exp(value.X), MathF.Exp(value.Y), MathF.Exp(value.Z));
        }

        /// <summary>
        /// Khronos Neutral tonemap from the viewer's <c>tonemapUtilF.glsl</c> (the deferred pipeline's
        /// default), applied to the EEP atmospheric radiance so the official sky color fits the LDR
        /// pipeline instead of washing out when it replaces the authored gradient.
        /// </summary>
        public static Vector3 TonemapNeutral(Vector3 color, float exposure)
        {
            var exposed = Vector3.Clamp(color * MathF.Max(0f, exposure), Vector3.Zero, new Vector3(float.MaxValue));
            var minimum = MathF.Min(exposed.X, MathF.Min(exposed.Y, exposed.Z));
            var offset = minimum < 0.08f ? minimum - (6.25f * minimum * minimum) : 0.04f;
            exposed -= new Vector3(offset);

            const float StartCompression = 0.8f - 0.04f;
            const float Desaturation = 0.15f;
            var peak = MathF.Max(exposed.X, MathF.Max(exposed.Y, exposed.Z));
            if (peak < StartCompression)
            {
                return Vector3.Clamp(exposed, Vector3.Zero, Vector3.One);
            }

            var d = 1f - StartCompression;
            var newPeak = 1f - (d * d / (peak + d - StartCompression));
            exposed *= newPeak / MathF.Max(peak, 0.00001f);
            var blend = 1f - (1f / ((Desaturation * (peak - newPeak)) + 1f));
            return Vector3.Clamp(Vector3.Lerp(exposed, new Vector3(newPeak), blend), Vector3.Zero, Vector3.One);
        }

        /// <summary>
        /// LLSettingsWater::getModifiedWaterFogDensity (llsettingswater.cpp:378-401): under water the
        /// authored fog density is raised to <paramref name="fogMod"/> (clamped 0..10); a negative density
        /// with a non-integral exponent falls back to 1 so the result cannot become NaN or black.
        /// </summary>
        public static float GetModifiedWaterFogDensity(float density, float fogMod, bool underwater)
        {
            if (underwater == false || fogMod <= 0f)
            {
                return density;
            }

            fogMod = Math.Clamp(fogMod, 0f, 10f);
            if (density < 0f && fogMod != MathF.Round(fogMod))
            {
                density = 1f;
            }

            return MathF.Pow(density, fogMod);
        }

        private sealed record Atmosphere(
            Vector3 BlueDensity,
            Vector3 BlueHorizon,
            float HazeDensity,
            float HazeHorizon,
            float DensityMultiplier,
            float DistanceMultiplier,
            Vector3 Ambient,
            float MaxY,
            Vector3 Glow,
            float CloudShadow,
            Vector3 Sunlight,
            float SunGlowFactor);

        /// <summary>
        /// Reads the region water track's <c>water_fog_color</c>, <c>water_fog_density</c>,
        /// <c>underwater_fog_mod</c>, <c>fresnel_scale/offset</c>, <c>normal_map</c> and
        /// <c>scale_above/below</c>, blended between the track's bounding keyframes at <paramref name="position"/>
        /// exactly as LLSettingsWater::blend does (llsettingswater.cpp:235-266). The values drive the base water
        /// color, the water fog, the surface Fresnel/distortion and the normal texture.
        /// </summary>
        private static bool TryReadWater(
            EnvironmentSettings settings,
            double position,
            out Vector3 color,
            out float density,
            out float fogMod,
            out float fresnelScale,
            out float fresnelOffset,
            out (Guid First, Guid Next) normalMaps,
            out float normalBlend,
            out float refractionScale,
            out float refractionScaleBelow,
            out Vector2 wave1Direction,
            out Vector2 wave2Direction)
        {
            wave1Direction = WorldEnvironmentLighting.DefaultWave1Direction;
            wave2Direction = WorldEnvironmentLighting.DefaultWave2Direction;
            color = new Vector3(0.0156f, 0.1490f, 0.2509f);
            density = 2f;
            fogMod = 0.25f;
            fresnelScale = 0.3999f;
            fresnelOffset = 0.5f;
            normalMaps = default;
            normalBlend = 0;
            refractionScale = 0.0299f;
            refractionScaleBelow = 0.2f;
            var track = settings.Tracks.FirstOrDefault(track =>
                track.Keyframes.Any(keyframe => string.Equals(keyframe.Type, "water", StringComparison.OrdinalIgnoreCase)));
            if (track is null)
            {
                return false;
            }

            var keyframes = track.Keyframes
                .Where(keyframe => string.Equals(keyframe.Type, "water", StringComparison.OrdinalIgnoreCase))
                .OrderBy(keyframe => keyframe.Position)
                .ToArray();
            if (keyframes.Length == 0)
            {
                return false;
            }

            var (first, second, blend) = BoundingKeyframes(keyframes, position);
            var firstValues = ReadWaterFrame(settings, first.KeyName);
            var secondValues = ReadWaterFrame(settings, second.KeyName);
            if (firstValues.Found == false && secondValues.Found == false)
            {
                return false;
            }

            if (firstValues.Found == false)
            {
                firstValues = secondValues;
                blend = 0;
            }
            else if (secondValues.Found == false)
            {
                secondValues = firstValues;
                blend = 0;
            }

            color = Vector3.Lerp(firstValues.Color, secondValues.Color, blend);
            density = Lerp(firstValues.Density, secondValues.Density, blend);
            fogMod = Lerp(firstValues.FogMod, secondValues.FogMod, blend);
            fresnelScale = Lerp(firstValues.FresnelScale, secondValues.FresnelScale, blend);
            fresnelOffset = Lerp(firstValues.FresnelOffset, secondValues.FresnelOffset, blend);
            normalMaps = WorldEnvironmentLighting.TexturePair(firstValues.NormalMapId, secondValues.NormalMapId);
            normalBlend = blend;
            refractionScale = MathF.Max(0, Lerp(firstValues.ScaleAbove, secondValues.ScaleAbove, blend));
            refractionScaleBelow = MathF.Max(0, Lerp(firstValues.ScaleBelow, secondValues.ScaleBelow, blend));
            wave1Direction = Vector2.Lerp(firstValues.Wave1, secondValues.Wave1, blend);
            wave2Direction = Vector2.Lerp(firstValues.Wave2, secondValues.Wave2, blend);
            return true;
        }

        private static WaterFrameValues ReadWaterFrame(EnvironmentSettings settings, string keyName)
        {
            var values = new WaterFrameValues(
                new Vector3(0.0156f, 0.1490f, 0.2509f),
                2f,
                0.25f,
                0.3999f,
                0.5f,
                Guid.Empty,
                0.0299f,
                0.2f,
                false);
            if (settings.Frames.TryGetValue(keyName, out var stored) == false || stored is not LlsdXml.Map frame)
            {
                return values;
            }

            var found = false;
            if (TryReadFloats(frame, "water_fog_color", out var colorValues) && colorValues.Length >= 3)
            {
                values = values with { Color = new Vector3(colorValues[0], colorValues[1], colorValues[2]) };
                found = true;
            }

            if (TryReadFloat(frame, "water_fog_density", out var densityValue))
            {
                values = values with { Density = MathF.Max(0, densityValue) };
                found = true;
            }

            if (TryReadFloat(frame, "underwater_fog_mod", out var fogModValue))
            {
                values = values with { FogMod = fogModValue };
                found = true;
            }

            if (TryReadFloat(frame, "fresnel_scale", out var fresnelScaleValue))
            {
                values = values with { FresnelScale = fresnelScaleValue };
                found = true;
            }

            if (TryReadFloat(frame, "fresnel_offset", out var fresnelOffsetValue))
            {
                values = values with { FresnelOffset = fresnelOffsetValue };
                found = true;
            }

            if (TryReadGuid(frame, "normal_map", out var normalMap))
            {
                values = values with { NormalMapId = normalMap };
                found = true;
            }

            if (TryReadFloat(frame, "scale_above", out var scaleValue))
            {
                values = values with { ScaleAbove = MathF.Max(0, scaleValue) };
                found = true;
            }

            if (TryReadFloat(frame, "scale_below", out var scaleBelowValue))
            {
                values = values with { ScaleBelow = MathF.Max(0, scaleBelowValue) };
                found = true;
            }

            if (TryReadFloats(frame, "wave1_direction", out var wave1Values) && wave1Values.Length >= 2)
            {
                values = values with { Wave1 = new Vector2(wave1Values[0], wave1Values[1]) };
                found = true;
            }

            if (TryReadFloats(frame, "wave2_direction", out var wave2Values) && wave2Values.Length >= 2)
            {
                values = values with { Wave2 = new Vector2(wave2Values[0], wave2Values[1]) };
                found = true;
            }

            return found ? values with { Found = true } : values;
        }

        private sealed record WaterFrameValues(
            Vector3 Color,
            float Density,
            float FogMod,
            float FresnelScale,
            float FresnelOffset,
            Guid NormalMapId,
            float ScaleAbove,
            float ScaleBelow,
            bool Found)
        {
            public Vector2 Wave1 { get; init; } = WorldEnvironmentLighting.DefaultWave1Direction;

            public Vector2 Wave2 { get; init; } = WorldEnvironmentLighting.DefaultWave2Direction;
        }

        private static float Lerp(float first, float second, float blend)
        {
            return first + (second - first) * blend;
        }

        internal static (EnvironmentKeyframe First, EnvironmentKeyframe Second, float Blend) BoundingKeyframes(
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

            // Legacy atmospheric parameters. LLSettingsSky reads each from the legacy_haze map when
            // present, else the frame's top level, else its defaults (llsettingssky.cpp:1226-1232);
            // max_y/dome_*/glow/gamma/cloud_shadow are top-level frame values.
            var hazeMap = frame.Entries.GetValueOrDefault("legacy_haze") as LlsdXml.Map;
            var blueDensity = ReadAtmosphereColor(frame, hazeMap, "blue_density", new Vector3(0.2447f, 0.4487f, 0.7599f));
            var blueHorizon = ReadAtmosphereColor(frame, hazeMap, "blue_horizon", new Vector3(0.4954f, 0.4954f, 0.6399f));
            var hazeDensity = ReadAtmosphereFloat(frame, hazeMap, "haze_density", 0.7f);
            var hazeHorizon = ReadAtmosphereFloat(frame, hazeMap, "haze_horizon", 0.19f);
            var densityMultiplier = ReadAtmosphereFloat(frame, hazeMap, "density_multiplier", 0.0001f);
            var distanceMultiplier = ReadAtmosphereFloat(frame, hazeMap, "distance_multiplier", 0.8f);
            var ambient = ReadAtmosphereColor(frame, hazeMap, "ambient", new Vector3(0.25f));
            var maxY = TryReadFloat(frame, "max_y", out var maxYValue) ? maxYValue : 1605f;
            var glow = ReadAtmosphereColor(frame, null, "glow", new Vector3(5f, 0.001f, -0.4799f));
            var cloudShadow = TryReadFloat(frame, "cloud_shadow", out var cloudShadowValue) ? cloudShadowValue : 0.2699f;
            var sunScale = TryReadFloat(frame, "sun_scale", out var sunScaleValue) ? MathF.Max(0f, sunScaleValue) : 1f;
            var moonScale = TryReadFloat(frame, "moon_scale", out var moonScaleValue) ? MathF.Max(0f, moonScaleValue) : 1f;
            // Rainbow/halo optics (skyF.glsl:94-102; defaults and ranges llsetsettingssky.cpp:936-938, 803-810).
            var moisture = Math.Clamp(TryReadFloat(frame, "moisture_level", out var moistureValue) ? moistureValue : 0f, 0f, 1f);
            var dropletRadius = Math.Clamp(TryReadFloat(frame, "droplet_radius", out var dropletValue) ? dropletValue : 800f, 5f, 1000f);
            var iceLevel = Math.Clamp(TryReadFloat(frame, "ice_level", out var iceValue) ? iceValue : 0f, 0f, 1f);

            return new FrameValues(
                direction,
                sunlight,
                horizon,
                zenith,
                moonDirection,
                TryReadFloat(frame, "moon_brightness", out var moonBrightness) ? moonBrightness : 0.5f,
                TryReadFloat(frame, "star_brightness", out var starBrightness) ? starBrightness : 0f,
                TryReadGuid(frame, "cloud_id", out var cloudId) ? cloudId : Guid.Empty,
                TryReadGuid(frame, "moon_id", out var moonId) ? moonId : Guid.Empty,
                TryReadGuid(frame, "sun_id", out var sunId) ? sunId : Guid.Empty,
                TryReadGuid(frame, "rainbow_id", out var rainbowId) ? rainbowId : Guid.Empty,
                TryReadGuid(frame, "halo_id", out var haloId) ? haloId : Guid.Empty,
                moisture,
                dropletRadius,
                iceLevel,
                ReadAtmosphereColor(frame, null, "cloud_color", new Vector3(0.4099f)),
                TryReadFloat(frame, "cloud_scale", out var cloudScaleValue) ? cloudScaleValue : 0.4199f,
                ReadAtmosphereVector4(frame, "cloud_pos_density1", new Vector4(1f, 0.526f, 1f, 0f)),
                ReadAtmosphereVector4(frame, "cloud_pos_density2", new Vector4(1f, 0.526f, 1f, 0f)),
                ReadAtmosphereVector2(frame, "cloud_scroll_rate", new Vector2(0.2f, 0.01f)),
                TryReadFloat(frame, "cloud_variance", out var cloudVarianceValue) ? cloudVarianceValue : 0f,
                blueDensity,
                blueHorizon,
                hazeDensity,
                hazeHorizon,
                densityMultiplier,
                distanceMultiplier,
                ambient,
                maxY,
                glow,
                cloudShadow,
                sunScale,
                moonScale)
            {
                ReflectionProbeAmbiance = TryReadFloat(frame, "reflection_probe_ambiance", out var probeAmbiance)
                    ? Math.Clamp(probeAmbiance, 0f, 10f)
                    : null,
                Gamma = TryReadFloat(frame, "gamma", out var gamma) ? gamma : 1f,
                BloomTextureId = TryReadGuid(frame, "bloom_id", out var bloomId) && bloomId != Guid.Empty
                    ? bloomId
                    : WorldEnvironmentLighting.DefaultBloomTextureId,
            };
        }

        private static Vector4 ReadAtmosphereVector4(LlsdXml.Map frame, string key, Vector4 fallback)
        {
            if (TryReadFloats(frame, key, out var values) == false)
            {
                return fallback;
            }

            return values.Length >= 4
                ? new Vector4(values[0], values[1], values[2], values[3])
                : values.Length >= 3
                    ? new Vector4(values[0], values[1], values[2], 0f)
                    : fallback;
        }

        private static Vector2 ReadAtmosphereVector2(LlsdXml.Map frame, string key, Vector2 fallback)
        {
            return TryReadFloats(frame, key, out var values) && values.Length >= 2
                ? new Vector2(values[0], values[1])
                : fallback;
        }

        private static float ReadAtmosphereFloat(LlsdXml.Map frame, LlsdXml.Map? haze, string key, float fallback)
        {
            if (haze is not null && TryReadFloat(haze, key, out var legacy))
            {
                return legacy;
            }

            return TryReadFloat(frame, key, out var value) ? value : fallback;
        }

        private static Vector3 ReadAtmosphereColor(LlsdXml.Map frame, LlsdXml.Map? haze, string key, Vector3 fallback)
        {
            if (haze is not null && TryReadFloats(haze, key, out var legacy) && legacy.Length >= 3)
            {
                return new Vector3(legacy[0], legacy[1], legacy[2]);
            }

            return TryReadFloats(frame, key, out var value) && value.Length >= 3
                ? new Vector3(value[0], value[1], value[2])
                : fallback;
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
            Guid MoonTextureId,
            Guid SunTextureId,
            Guid RainbowTextureId,
            Guid HaloTextureId,
            float MoistureLevel,
            float DropletRadius,
            float IceLevel,
            Vector3 CloudColor,
            float CloudScale,
            Vector4 CloudPosDensity1,
            Vector4 CloudPosDensity2,
            Vector2 CloudScrollRate,
            float CloudVariance,
            Vector3 BlueDensity,
            Vector3 BlueHorizon,
            float HazeDensity,
            float HazeHorizon,
            float DensityMultiplier,
            float DistanceMultiplier,
            Vector3 Ambient,
            float MaxY,
            Vector3 Glow,
            float CloudShadow,
            float SunScale,
            float MoonScale)
        {
            /// <summary>reflection_probe_ambiance, or null when the frame does not carry the key (classic sky).</summary>
            public float? ReflectionProbeAmbiance { get; init; }

            public float Gamma { get; init; } = 1f;

            public Guid BloomTextureId { get; init; }
        }
    }
}
