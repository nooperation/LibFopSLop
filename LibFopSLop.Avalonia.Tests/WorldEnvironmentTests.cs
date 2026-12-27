using System.Numerics;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldEnvironmentTests
    {
        private static readonly DateTimeOffset Epoch = DateTimeOffset.FromUnixTimeSeconds(0);

        [Fact]
        public void TrackPositionMatchesTheViewerDayCycleFormula()
        {
            Assert.Equal(0, WorldEnvironment.TrackPosition(14400, 57600, Epoch), 6);
            Assert.Equal(0.25, WorldEnvironment.TrackPosition(14400, 57600, Epoch.AddSeconds(3600)), 6);
            Assert.Equal(0, WorldEnvironment.TrackPosition(14400, 57600, Epoch.AddSeconds(14400)), 6);
            Assert.Equal(-1, WorldEnvironment.TrackPosition(0, 57600, Epoch));
            Assert.Equal(-1, WorldEnvironment.TrackPosition(double.NaN, 57600, Epoch));
        }

        [Fact]
        public void PresetPositionsMatchTheWorldTabOptions()
        {
            Assert.Null(WorldEnvironment.PresetPosition(0));
            Assert.Equal(0.25, WorldEnvironment.PresetPosition(1));
            Assert.Equal(0.5, WorldEnvironment.PresetPosition(2));
            Assert.Equal(0.75, WorldEnvironment.PresetPosition(3));
            Assert.Equal(0, WorldEnvironment.PresetPosition(4));
            Assert.Null(WorldEnvironment.PresetPosition(99));
        }

        [Fact]
        public void ResolveComputesTheLegacyAtmosphericColors()
        {
            // Identity sun rotation puts the sun on the eastern horizon (unit +X), so the
            // atmospheric glow differs between the sun-ward and anti-sun horizon directions.
            var settings = CreateSettings(
                (0, "a", Frame([0, 0, 0, 1], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f])));

            var lighting = WorldEnvironment.Resolve(settings, Epoch, forcedPosition: 0);

            Assert.NotNull(lighting);
            var sunHorizon = lighting!.AtmosphericSunHorizonColor;
            var antiHorizon = lighting.AtmosphericHorizonColor;
            var zenith = lighting.AtmosphericZenithColor;
            foreach (var color in new[] { sunHorizon, antiHorizon, zenith })
            {
                Assert.True(float.IsFinite(color.X) && float.IsFinite(color.Y) && float.IsFinite(color.Z));
                Assert.True(color.X >= 0f && color.Y >= 0f && color.Z >= 0f);
            }

            Assert.True(
                Luminance(sunHorizon) > Luminance(antiHorizon),
                $"The sun-ward horizon ({sunHorizon}) should be brighter than the anti-sun horizon ({antiHorizon}).");
        }

        [Fact]
        public void ResolveReadsTheRainbowHaloAndMoistureLevels()
        {
            var rainbowId = Guid.Parse("11b4c57c-56b3-04ed-1f82-2004363882e4");
            var haloId = Guid.Parse("12149143-f599-91a7-77ac-b52a3c0f59cd");
            var settings = CreateSettings(
                (0, "a", Frame([0, 0, 0, 1], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f],
                    rainbowId: rainbowId, haloId: haloId, moisture: 0.6f, droplet: 400f, ice: 0.25f)));

            var lighting = WorldEnvironment.Resolve(settings, Epoch, forcedPosition: 0);

            Assert.NotNull(lighting);
            Assert.Equal(rainbowId, lighting!.RainbowTextureId);
            Assert.Equal(haloId, lighting.HaloTextureId);
            Assert.Equal(0.6f, lighting.MoistureLevel, 4);
            Assert.Equal(400f, lighting.DropletRadius, 4);
            Assert.Equal(0.25f, lighting.IceLevel, 4);
        }

        [Fact]
        public void ResolveClampsTheRainbowHaloLevels()
        {
            // LLSettingsSky validates moisture/ice to [0,1] and droplet radius to [5,1000]
            // (llsettingssky.cpp:803-810); out-of-range authored values are clamped at parse time.
            var settings = CreateSettings(
                (0, "a", Frame([0, 0, 0, 1], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f],
                    moisture: 2f, droplet: 2000f, ice: -1f)));

            var lighting = WorldEnvironment.Resolve(settings, Epoch, forcedPosition: 0);

            Assert.NotNull(lighting);
            Assert.Equal(1f, lighting!.MoistureLevel, 4);
            Assert.Equal(1000f, lighting.DropletRadius, 4);
            Assert.Equal(0f, lighting.IceLevel, 4);
        }

        [Fact]
        public void ResolveReadsTheCloudLayerParameters()
        {
            var settings = CreateSettings(
                (0, "a", Frame([0, 0, 0, 1], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f],
                    cloudColor: [0.2f, 0.2f, 0.2f],
                    cloudScale: 0.42f,
                    cloudPosDensity1: [1f, 0.526f, 0.88f, 0f],
                    cloudPosDensity2: [1f, 0.526f, 0.125f, 0f],
                    cloudScrollRate: [0.1f, 0.01f],
                    cloudVariance: 0.3f,
                    cloudShadow: 0.27f)));

            var lighting = WorldEnvironment.Resolve(settings, Epoch, forcedPosition: 0);

            Assert.NotNull(lighting);
            AssertVector(new Vector3(0.2f, 0.2f, 0.2f), lighting!.CloudColor);
            Assert.Equal(0.42f, lighting.CloudScale, 4);
            Assert.Equal(1f, lighting.CloudPosDensity1.X, 4);
            Assert.Equal(0.88f, lighting.CloudPosDensity1.Z, 4);
            Assert.Equal(0.125f, lighting.CloudPosDensity2.Z, 4);
            Assert.Equal(0.1f, lighting.CloudScrollRate.X, 4);
            Assert.Equal(0.3f, lighting.CloudVariance, 4);
            Assert.Equal(0.27f, lighting.CloudShadow, 4);
        }

        [Fact]
        public void ResolveReadsTheSunAndMoonScales()
        {
            var defaults = WorldEnvironment.Resolve(
                CreateSettings((0, "a", Frame([0, 0, 0, 1], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f]))),
                Epoch,
                forcedPosition: 0);
            Assert.NotNull(defaults);
            Assert.Equal(1f, defaults!.SunScale, 4);
            Assert.Equal(1f, defaults.MoonScale, 4);

            var authored = WorldEnvironment.Resolve(
                CreateSettings((0, "a", Frame(
                    [0, 0, 0, 1],
                    [1, 1, 1, 0],
                    [0.2f, 0.2f, 0.2f],
                    [0.3f, 0.3f, 0.3f],
                    sunScale: 1.5f,
                    moonScale: 0.75f))),
                Epoch,
                forcedPosition: 0);
            Assert.NotNull(authored);
            Assert.Equal(1.5f, authored!.SunScale, 4);
            Assert.Equal(0.75f, authored.MoonScale, 4);
        }

        [Fact]
        public void ResolveReadsTheAtmosphericDistanceMultiplier()
        {
            // LLSettingsSky reads density_multiplier/distance_multiplier from legacy_haze when
            // present, else the frame, defaulting to 0.0001 and 0.8 (llsettingssky.cpp:1226-1227).
            var defaults = WorldEnvironment.Resolve(
                CreateSettings((0, "a", Frame([0, 0, 0, 1], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f]))),
                Epoch,
                forcedPosition: 0);

            Assert.NotNull(defaults);
            Assert.Equal(0.0001f, defaults!.AtmosphereDensityMultiplier, 6);
            Assert.Equal(0.8f, defaults.AtmosphereDistanceMultiplier, 4);

            var authored = WorldEnvironment.Resolve(
                CreateSettings((0, "a", Frame(
                    [0, 0, 0, 1],
                    [1, 1, 1, 0],
                    [0.2f, 0.2f, 0.2f],
                    [0.3f, 0.3f, 0.3f],
                    densityMultiplier: 0.0008f,
                    distanceMultiplier: 2.2f))),
                Epoch,
                forcedPosition: 0);

            Assert.NotNull(authored);
            Assert.Equal(0.0008f, authored!.AtmosphereDensityMultiplier, 6);
            Assert.Equal(2.2f, authored.AtmosphereDistanceMultiplier, 4);
        }

        private static float Luminance(Vector3 color)
        {
            return 0.2126f * color.X + 0.7152f * color.Y + 0.0722f * color.Z;
        }

        [Fact]
        public void ResolveReadsTheCloudAndMoonTextureIds()
        {
            var cloudId = Guid.Parse("1dc1368f-e8fe-f02d-a08d-9d9f11c1af6b");
            var moonId = Guid.Parse("d07f6eed-b96a-47cd-b51d-400ad4a1c428");
            var sunId = Guid.Parse("11111111-2222-3333-4444-555555555555");
            var settings = CreateSettings(
                (0, "a", Frame([0, 0, 0, 1], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f], cloudId: cloudId, moonId: moonId, sunId: sunId)));

            var lighting = WorldEnvironment.Resolve(settings, Epoch, forcedPosition: 0);

            Assert.NotNull(lighting);
            Assert.Equal(cloudId, lighting!.CloudTextureId);
            Assert.Equal(moonId, lighting.MoonTextureId);
            Assert.Equal(sunId, lighting.SunTextureId);
        }

        [Fact]
        public void ResolveReadsTheWaterFogColor()
        {
            var normalMapId = Guid.Parse("822ded49-9a6c-f61c-cb89-6df54f42cdf4");
            var sky = CreateSettings(
                (0, "a", Frame([0, -0.70710677f, 0, 0.70710677f], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f])));
            var waterFrame = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["type"] = new LlsdXml.Scalar<string>("water"),
                ["water_fog_color"] = Floats(0.02f, 0.15f, 0.25f),
                ["water_fog_density"] = new LlsdXml.Scalar<double>(10),
                ["underwater_fog_mod"] = new LlsdXml.Scalar<double>(0.5),
                ["fresnel_scale"] = new LlsdXml.Scalar<double>(0.3),
                ["fresnel_offset"] = new LlsdXml.Scalar<double>(0.6),
                ["normal_map"] = new LlsdXml.Scalar<Guid>(normalMapId),
                ["scale_above"] = new LlsdXml.Scalar<double>(0.05),
                ["scale_below"] = new LlsdXml.Scalar<double>(0.3),
                ["wave1_direction"] = Floats(0.5f, -0.25f),
                ["wave2_direction"] = Floats(-1.5f, 2f),
            });
            var frames = new Dictionary<string, LlsdXml.Value>(sky.Frames)
            {
                ["w"] = waterFrame,
            };
            var settings = sky with
            {
                Tracks = [.. sky.Tracks, new EnvironmentTrack([new EnvironmentKeyframe(0, "w", "water", null)])],
                Frames = frames,
            };

            var lighting = WorldEnvironment.Resolve(settings, Epoch, forcedPosition: 0);

            Assert.NotNull(lighting);
            AssertVector(new Vector3(0.02f, 0.15f, 0.25f), lighting!.WaterColor);
            Assert.Equal(10, lighting.WaterFogDensity, 3);
            Assert.Equal(0.5f, lighting.WaterFogMod, 4);
            Assert.Equal(0.3f, lighting.WaterFresnelScale, 4);
            Assert.Equal(0.6f, lighting.WaterFresnelOffset, 4);
            Assert.Equal(normalMapId, lighting.WaterNormalTextureId);
            Assert.Equal(0.05f, lighting.WaterRefractionScale, 5);
            Assert.Equal(0.3f, lighting.WaterRefractionScaleBelow, 5);
            // waterV.glsl's waveDir1/waveDir2 scroll the big and little wave samples.
            Assert.Equal(new Vector2(0.5f, -0.25f), lighting.WaterWave1Direction);
            Assert.Equal(new Vector2(-1.5f, 2f), lighting.WaterWave2Direction);
        }

        [Fact]
        public void ResolveBlendsTheWaterTrackBetweenKeyframes()
        {
            // LLSettingsWater::blend (llsettingswater.cpp:235-266): the water track blends its color, fog
            // density, fresnel and distortion scales between the bounding keyframes, so water follows the
            // day cycle like the sky track instead of using one arbitrary frame.
            var sky = CreateSettings(
                (0, "a", Frame([0, -0.70710677f, 0, 0.70710677f], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f])));
            var waterA = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["type"] = new LlsdXml.Scalar<string>("water"),
                ["water_fog_color"] = Floats(0.0f, 0.0f, 0.0f),
                ["water_fog_density"] = new LlsdXml.Scalar<double>(2),
                ["fresnel_scale"] = new LlsdXml.Scalar<double>(0.2),
                ["scale_above"] = new LlsdXml.Scalar<double>(0.04),
            });
            var waterB = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["type"] = new LlsdXml.Scalar<string>("water"),
                ["water_fog_color"] = Floats(0.4f, 0.8f, 1.0f),
                ["water_fog_density"] = new LlsdXml.Scalar<double>(6),
                ["fresnel_scale"] = new LlsdXml.Scalar<double>(0.6),
                ["scale_above"] = new LlsdXml.Scalar<double>(0.08),
            });
            var frames = new Dictionary<string, LlsdXml.Value>(sky.Frames)
            {
                ["wa"] = waterA,
                ["wb"] = waterB,
            };
            var settings = sky with
            {
                Tracks =
                [
                    .. sky.Tracks,
                    new EnvironmentTrack(
                    [
                        new EnvironmentKeyframe(0, "wa", "water", null),
                        new EnvironmentKeyframe(0.5, "wb", "water", null),
                    ]),
                ],
                Frames = frames,
            };

            var lighting = WorldEnvironment.Resolve(settings, Epoch, forcedPosition: 0.25);

            Assert.NotNull(lighting);
            AssertVector(new Vector3(0.2f, 0.4f, 0.5f), lighting!.WaterColor);
            Assert.Equal(4f, lighting.WaterFogDensity, 4);
            Assert.Equal(0.4f, lighting.WaterFresnelScale, 4);
            Assert.Equal(0.06f, lighting.WaterRefractionScale, 5);
        }

        [Fact]
        public void AttenuateSunlightWarmsTheLightTowardTheHorizon()
        {
            // atmosphericsFuncs.glsl:62-76: the zenith-path optical depth is divided by the light
            // elevation, so a low sun is strongly extincted and the blue channel is absorbed most.
            var noon = new WorldEnvironmentLighting(
                0.5,
                new Vector3(0, 0, 1),
                new Vector3(1, 1, 1),
                new Vector3(0.5f),
                new Vector3(0.5f),
                1)
            {
                AtmosphereBlueDensity = new Vector3(0.2447f, 0.4487f, 0.7599f),
                AtmosphereHazeDensity = 0.7f,
                AtmosphereDensityMultiplier = 0.00018f,
                AtmosphereMaxY = 1605f,
            };

            var overhead = WorldEnvironment.AttenuateSunlight(new Vector3(1, 1, 1), noon);
            Assert.InRange(overhead.X, 0.8f, 1f);
            Assert.True(overhead.Z < overhead.X, $"Overhead blue ({overhead.Z}) should be attenuated more than red ({overhead.X}).");

            var lowSun = noon with { SunDirection = new Vector3(1, 0, 0.05f) };
            var horizon = WorldEnvironment.AttenuateSunlight(new Vector3(1, 1, 1), lowSun);
            Assert.True(horizon.X < overhead.X);
            Assert.True(horizon.Z < horizon.X * 0.7f, $"Horizon light should be strongly blue-starved ({horizon}).");
        }

        [Fact]
        public void GetModifiedWaterFogDensityFollowsTheOfficialWaterModifier()
        {
            // LLSettingsWater::getModifiedWaterFogDensity raises the authored density to the fog
            // modifier under water and leaves it untouched above (llsettingswater.cpp:378-401).
            Assert.Equal(10f, WorldEnvironment.GetModifiedWaterFogDensity(10f, 0.25f, underwater: false), 4);
            Assert.Equal(
                MathF.Pow(10f, 0.25f),
                WorldEnvironment.GetModifiedWaterFogDensity(10f, 0.25f, underwater: true),
                4);
            Assert.Equal(2f, WorldEnvironment.GetModifiedWaterFogDensity(2f, 0f, underwater: true), 4);

            // A negative density with a non-integral exponent becomes 1 instead of NaN; an integral
            // exponent keeps the signed power.
            Assert.Equal(1f, WorldEnvironment.GetModifiedWaterFogDensity(-2f, 0.5f, underwater: true), 4);
            Assert.Equal(4f, WorldEnvironment.GetModifiedWaterFogDensity(-2f, 2f, underwater: true), 4);
        }

        [Fact]
        public void WaterRefractionScaleDefaultsToTheOfficialScaleAbove()
        {
            // LLSettingsWater::defaults uses scale_above 0.0299 (llsettingswater.cpp defaults()).
            var normalMapId = Guid.Parse("822ded49-9a6c-f61c-cb89-6df54f42cdf4");
            var sky = CreateSettings(
                (0, "a", Frame([0, -0.70710677f, 0, 0.70710677f], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f])));
            var waterFrame = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["type"] = new LlsdXml.Scalar<string>("water"),
                ["water_fog_color"] = Floats(0.02f, 0.15f, 0.25f),
                ["water_fog_density"] = new LlsdXml.Scalar<double>(10),
                ["normal_map"] = new LlsdXml.Scalar<Guid>(normalMapId),
            });
            var frames = new Dictionary<string, LlsdXml.Value>(sky.Frames)
            {
                ["w"] = waterFrame,
            };
            var settings = sky with
            {
                Tracks = [.. sky.Tracks, new EnvironmentTrack([new EnvironmentKeyframe(0, "w", "water", null)])],
                Frames = frames,
            };

            var lighting = WorldEnvironment.Resolve(settings, Epoch, forcedPosition: 0);

            Assert.NotNull(lighting);
            Assert.Equal(0.0299f, lighting!.WaterRefractionScale, 5);
            // LLSettingsWater::defaults: fresnel_scale 0.3999, fresnel_offset 0.5,
            // scale_above 0.0299, scale_below 0.2.
            Assert.Equal(0.3999f, lighting.WaterFresnelScale, 5);
            Assert.Equal(0.5f, lighting.WaterFresnelOffset, 5);
            Assert.Equal(0.2f, lighting.WaterRefractionScaleBelow, 5);
            Assert.Equal(new Vector2(1.04999f, -0.42f), lighting.WaterWave1Direction);
            Assert.Equal(new Vector2(1.10999f, -1.16f), lighting.WaterWave2Direction);
        }

        [Fact]
        public void ResolveBlendsTheBoundingSkyFrames()
        {
            var settings = CreateSettings(
                (0, "a", Frame([0, 0, 0, 1], [1, 1, 1, 0], [0.2f, 0.3f, 0.4f], [0.5f, 0.6f, 0.7f])),
                (0.5, "b", Frame([0, 0.70710677f, 0, 0.70710677f], [0, 0, 1, 0], [0.6f, 0.7f, 0.8f], [0.1f, 0.2f, 0.3f])));

            var lighting = WorldEnvironment.Resolve(settings, Epoch, forcedPosition: 0.25);

            Assert.NotNull(lighting);
            Assert.Equal(0.25, lighting!.Position, 6);
            AssertVector(new Vector3(0.70710677f, 0, -0.70710677f), lighting.SunDirection);
            AssertVector(new Vector3(0.5f, 0.5f, 1f), lighting.SunlightColor);
            AssertVector(new Vector3(0.4f, 0.5f, 0.6f), lighting.HorizonColor);
            AssertVector(new Vector3(0.3f, 0.4f, 0.5f), lighting.ZenithColor);
            Assert.Equal(0, lighting.Daylight);
            Assert.False(lighting.SunIsUp);
        }

        [Fact]
        public void ResolveUsesTheExactFrameAtAKeyframe()
        {
            var settings = CreateSettings(
                (0, "a", Frame([0, -0.70710677f, 0, 0.70710677f], [1, 0, 0, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f])),
                (0.5, "b", Frame([0, 0.70710677f, 0, 0.70710677f], [0, 1, 0, 0], [0.8f, 0.8f, 0.8f], [0.9f, 0.9f, 0.9f], [0, -0.70710677f, 0, 0.70710677f], 0.5f)));

            var first = WorldEnvironment.Resolve(settings, Epoch, forcedPosition: 0);
            var second = WorldEnvironment.Resolve(settings, Epoch, forcedPosition: 0.5);

            AssertVector(Vector3.UnitZ, first!.SunDirection);
            AssertVector(new Vector3(1, 0, 0), first.SunlightColor);
            AssertVector(Vector3.UnitZ, first.LightDirection);
            AssertVector(new Vector3(1, 0, 0), first.LightColor);
            AssertVector(new Vector3(0, 0, -1), second!.SunDirection);
            AssertVector(new Vector3(0, 1, 0), second.SunlightColor);
            Assert.True(second.MoonIsUp);
            AssertVector(Vector3.UnitZ, second.LightDirection);
            AssertVector(new Vector3(0, 0.5f, 0), second.LightColor);
            Assert.Equal(1, first.Daylight);
            Assert.Equal(0, second.Daylight);
        }

        [Fact]
        public void ResolveWrapsAcrossTheEndOfTheDay()
        {
            var settings = CreateSettings(
                (0.5, "a", Frame([0, 0, 0, 1], [0, 1, 0, 0], [0.1f, 0.1f, 0.1f], [0.1f, 0.1f, 0.1f])),
                (0.75, "b", Frame([0, 0, 0, 1], [1, 0, 0, 0], [0.2f, 0.2f, 0.2f], [0.2f, 0.2f, 0.2f])));

            var lighting = WorldEnvironment.Resolve(settings, Epoch, forcedPosition: 0.9);

            Assert.NotNull(lighting);
            AssertVector(new Vector3(0.8f, 0.2f, 0), lighting!.SunlightColor);
        }

        [Fact]
        public void ResolveReturnsNullWithoutASkyTrack()
        {
            var settings = new EnvironmentSettings
            {
                DayLength = 14400,
                DayOffset = 0,
                Tracks = [new EnvironmentTrack([new EnvironmentKeyframe(0, "water", "water", null)])],
            };

            Assert.Null(WorldEnvironment.Resolve(settings, Epoch, forcedPosition: 0.5));
            Assert.Null(WorldEnvironment.Resolve(null, Epoch));
        }

        [Fact]
        public void LerpBlendsTheEnvironmentSampleLinearly()
        {
            // A region crossing blends the outgoing sample into the incoming region's document for
            // TRANSITION_DEFAULT (5 s); the official blender mixes numeric settings linearly and
            // hands over the other sky's textures as the next ones (llsettingssky.cpp:677-682).
            var startCloud = Guid.Parse("11111111-1111-1111-1111-111111111111");
            var endCloud = Guid.Parse("22222222-2222-2222-2222-222222222222");
            var start = new WorldEnvironmentLighting(
                0.25,
                Vector3.UnitX,
                new Vector3(1, 0, 0),
                new Vector3(0, 0, 1),
                new Vector3(0, 1, 0),
                1f)
            {
                MoonDirection = Vector3.UnitY,
                MoonBrightness = 0.2f,
                WaterColor = new Vector3(0, 0, 1),
                WaterFogDensity = 2f,
                CloudTextureId = startCloud,
            };
            var end = new WorldEnvironmentLighting(
                0.75,
                Vector3.UnitY,
                new Vector3(0, 1, 0),
                new Vector3(1, 0, 0),
                new Vector3(0, 0, 1),
                0f)
            {
                MoonDirection = -Vector3.UnitY,
                MoonBrightness = 0.8f,
                WaterColor = new Vector3(1, 0, 0),
                WaterFogDensity = 6f,
                CloudTextureId = endCloud,
            };

            var quarter = WorldEnvironmentLighting.Lerp(start, end, 0.25f);

            // The live incoming day-cycle position is reported, not a blend of two clock positions.
            Assert.Equal(0.75, quarter.Position, 6);
            Assert.Equal(0.75f, quarter.Daylight, 5);
            AssertVector(new Vector3(0.75f, 0.25f, 0), quarter.SunlightColor);
            AssertVector(Vector3.Normalize(new Vector3(0.75f, 0.25f, 0)), quarter.SunDirection);
            Assert.Equal(0.35f, quarter.MoonBrightness, 5);
            AssertVector(new Vector3(0.25f, 0, 0.75f), quarter.WaterColor);
            Assert.Equal(3f, quarter.WaterFogDensity, 5);
            // The clouds, sun, stars and waves are drawn from both textures (cloudsF.glsl: mix(a, b, blend_factor)).
            Assert.Equal((startCloud, endCloud, 0.25f), (quarter.CloudTextureId, quarter.NextCloudTextureId, quarter.SkyTextureBlend));
            Assert.Equal([endCloud], quarter.NextTextureIds);
            // Blending on from a blend starts at the texture that shows more
            var later = WorldEnvironmentLighting.Lerp(WorldEnvironmentLighting.Lerp(start, end, 0.75f), start, 0.1f);
            Assert.Equal((endCloud, startCloud), (later.CloudTextureId, later.NextCloudTextureId));
        }

        [Fact]
        public void ADayCycleHandsOverTheTexturesOfTheNextSky()
        {
            var morningCloud = Guid.NewGuid();
            var eveningCloud = Guid.NewGuid();
            var calm = Guid.NewGuid();
            var rough = Guid.NewGuid();
            var settings = CreateSettings(
                (0, "a", Sky(morningCloud)),
                (0.5, "b", Sky(eveningCloud)));
            settings = settings with
            {
                Tracks = [.. settings.Tracks, new EnvironmentTrack([new EnvironmentKeyframe(0, "wa", "water", null), new EnvironmentKeyframe(0.5, "wb", "water", null)])],
                Frames = new Dictionary<string, LlsdXml.Value>(settings.Frames) { ["wa"] = Water(calm), ["wb"] = Water(rough) },
            };

            var lighting = WorldEnvironment.Resolve(settings, Epoch, forcedPosition: 0.1)!;

            Assert.Equal((morningCloud, eveningCloud), (lighting.CloudTextureId, lighting.NextCloudTextureId));
            Assert.Equal(0.2f, lighting.SkyTextureBlend, 4);
            Assert.Equal((calm, rough), (lighting.WaterNormalTextureId, lighting.NextWaterNormalTextureId));
            Assert.Equal(0.2f, lighting.WaterTextureBlend, 4);
            // The stars are the same in both
            Assert.Equal(Guid.Empty, lighting.NextBloomTextureId);

            static LlsdXml.Value Sky(Guid cloud) => Frame([0, 0, 0, 1], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f], cloudId: cloud);
            static LlsdXml.Value Water(Guid normals) => new LlsdXml.Map(new Dictionary<string, LlsdXml.Value> { ["normal_map"] = new LlsdXml.Scalar<Guid>(normals) });
        }

        [Fact]
        public void ATextureMissingInOneSkyIsThatOfTheOther()
        {
            var cloud = Guid.NewGuid();

            Assert.Equal((cloud, Guid.Empty), WorldEnvironmentLighting.TexturePair(cloud, Guid.Empty));
            Assert.Equal((cloud, Guid.Empty), WorldEnvironmentLighting.TexturePair(Guid.Empty, cloud));
            Assert.Equal((cloud, Guid.Empty), WorldEnvironmentLighting.TexturePair(cloud, cloud));
        }

        [Fact]
        public void LerpKeepsOppositeDirectionsUnitLength()
        {
            // Two regions can define antipodal sun rotations; the linear blend passes through zero, so
            // the direction must fall back to one endpoint instead of producing a zero light vector.
            var start = new WorldEnvironmentLighting(0, Vector3.UnitX, Vector3.One, Vector3.Zero, Vector3.Zero, 1f)
            {
                MoonDirection = Vector3.UnitY,
            };
            var end = new WorldEnvironmentLighting(0, -Vector3.UnitX, Vector3.One, Vector3.Zero, Vector3.Zero, 1f)
            {
                MoonDirection = -Vector3.UnitY,
            };

            var half = WorldEnvironmentLighting.Lerp(start, end, 0.5f);

            Assert.True(float.IsFinite(half.SunDirection.X));
            Assert.Equal(1f, half.SunDirection.Length(), 4);
            Assert.Equal(1f, half.MoonDirection.Length(), 4);
        }

        [Fact]
        public void EnvironmentDocumentsMatchComparesIdentityAndKeyframes()
        {
            // The child seed and the agent capability return the same region document as separate
            // parses; an identical parse must not restart the border blend.
            var first = CreateSettings((0, "a", Frame([0, 0, 0, 1], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f])));
            var second = CreateSettings((0, "a", Frame([0, 0, 0, 1], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f])));

            Assert.True(MainViewModel.EnvironmentDocumentsMatch(first, second));
            Assert.False(MainViewModel.EnvironmentDocumentsMatch(first, second with { DayOffset = second.DayOffset + 1 }));
            Assert.False(MainViewModel.EnvironmentDocumentsMatch(first, second with { EnvironmentVersion = second.EnvironmentVersion + 1 }));
        }

        [Fact]
        public void EnvironmentDocumentsMatchComparesFrameValues()
        {
            // A parcel environment can reuse the region's keyframe names with its own sky colors; the
            // identity/keyframe-layout comparison must not treat it as the same document.
            var first = CreateSettings((0, "a", Frame([0, 0, 0, 1], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f])));
            var second = CreateSettings((0, "a", Frame([0, 0, 0, 1], [1, 1, 1, 0], [0.7f, 0.7f, 0.7f], [0.3f, 0.3f, 0.3f])));

            Assert.False(MainViewModel.EnvironmentDocumentsMatch(first, second));
        }

        [Fact]
        public void ParcelEnvironmentDefinesItsOwnDayCycleRequiresTheParcelIdAndBothTracks()
        {
            var sky = CreateSettings((0, "a", Frame([0, 0, 0, 1], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f])));
            var withWater = sky with
            {
                ParcelId = 42,
                Tracks = [.. sky.Tracks, new EnvironmentTrack([new EnvironmentKeyframe(0, "w", "water", null)])],
            };

            // The server marks the owning parcel in parcel_id; a region response (no id or -1) means
            // the parcel inherits and ENV_PARCEL must be cleared (llenvironment.cpp:1760-1810).
            Assert.False(MainViewModel.ParcelEnvironmentDefinesItsOwnDayCycle(sky, 42));
            Assert.False(MainViewModel.ParcelEnvironmentDefinesItsOwnDayCycle(sky with { ParcelId = -1 }, 42));
            // Both the water and sky tracks are required; either empty clears the parcel selection.
            Assert.True(MainViewModel.ParcelEnvironmentDefinesItsOwnDayCycle(withWater, 42));
            Assert.False(MainViewModel.ParcelEnvironmentDefinesItsOwnDayCycle(withWater with { Tracks = [withWater.Tracks[1]] }, 42));
        }

        [Fact]
        public void SkyTrackSelectionMatchesTheViewerAltitudeThresholds()
        {
            // LLEnvironment::calculateSkyTrackForAltitude: the first of {0, a0, a1, a2} not exceeded,
            // otherwise track 4 (llenvironment.cpp:2415-2425).
            double[] thresholds = [1000, 2000, 3000];
            Assert.Equal(1, WorldEnvironment.CalculateSkyTrackForAltitude(thresholds, 22));
            Assert.Equal(1, WorldEnvironment.CalculateSkyTrackForAltitude(thresholds, 1000));
            Assert.Equal(2, WorldEnvironment.CalculateSkyTrackForAltitude(thresholds, 1000.1));
            Assert.Equal(2, WorldEnvironment.CalculateSkyTrackForAltitude(thresholds, 2000));
            Assert.Equal(3, WorldEnvironment.CalculateSkyTrackForAltitude(thresholds, 2000.1));
            Assert.Equal(3, WorldEnvironment.CalculateSkyTrackForAltitude(thresholds, 3000));
            Assert.Equal(4, WorldEnvironment.CalculateSkyTrackForAltitude(thresholds, 3000.1));
            Assert.Equal(1, WorldEnvironment.CalculateSkyTrackForAltitude(thresholds, -5));
            Assert.Equal(1, WorldEnvironment.CalculateSkyTrackForAltitude(thresholds, double.NaN));
            // No authored thresholds: every positive altitude exceeds all four implicit zeros, so the
            // viewer requests track 4 and its track blender walks down to the nearest populated track.
            Assert.Equal(4, WorldEnvironment.CalculateSkyTrackForAltitude([], 22));
            Assert.Equal(1, WorldEnvironment.CalculateSkyTrackForAltitude([], 0));
        }

        [Fact]
        public void ResolveSelectsTheAltitudeSkyTrack()
        {
            var lowFrame = Frame([0, 0, 0, 1], [1, 0, 0, 0], [0.1f, 0.1f, 0.1f], [0.2f, 0.2f, 0.2f]);
            var highFrame = Frame([0, 0, 0, 1], [0, 0, 1, 0], [0.1f, 0.1f, 0.1f], [0.2f, 0.2f, 0.2f]);
            var settings = new EnvironmentSettings
            {
                DayLength = 14400,
                DayOffset = 0,
                TrackAltitudes = [1000, 2000, 3000],
                // Day-cycle track order is [water, sky 1, sky 2, sky 3, sky 4].
                Tracks =
                [
                    new EnvironmentTrack([]),
                    new EnvironmentTrack([new EnvironmentKeyframe(0, "low", "sky", null)]),
                    new EnvironmentTrack([]),
                    new EnvironmentTrack([]),
                    new EnvironmentTrack([new EnvironmentKeyframe(0, "high", "sky", null)]),
                ],
                Frames = new Dictionary<string, LlsdXml.Value>
                {
                    ["low"] = lowFrame,
                    ["high"] = highFrame,
                },
            };

            // Ground: track 1 (low). Mid-altitude: track 2 is empty, so the blender walks down to
            // track 1 again. Above every threshold: track 4 (high).
            AssertVector(new Vector3(1, 0, 0), WorldEnvironment.Resolve(settings, Epoch, 0, altitude: 22)!.SunlightColor);
            AssertVector(new Vector3(1, 0, 0), WorldEnvironment.Resolve(settings, Epoch, 0, altitude: 1500)!.SunlightColor);
            AssertVector(new Vector3(0, 0, 1), WorldEnvironment.Resolve(settings, Epoch, 0, altitude: 3500)!.SunlightColor);
        }

        [Fact]
        public void ResolveFallsBackToTheFirstSkyTrackWhenTheSelectedAndLowerTracksAreEmpty()
        {
            var skyFrame = Frame([0, 0, 0, 1], [0, 0, 1, 0], [0.1f, 0.1f, 0.1f], [0.2f, 0.2f, 0.2f]);
            var settings = new EnvironmentSettings
            {
                DayLength = 14400,
                DayOffset = 0,
                TrackAltitudes = [1000, 2000, 3000],
                // [water, sky 1, sky 2, sky 3, sky 4] with the data on sky 2 only.
                Tracks =
                [
                    new EnvironmentTrack([]),
                    new EnvironmentTrack([]),
                    new EnvironmentTrack([new EnvironmentKeyframe(0, "high", "sky", null)]),
                    new EnvironmentTrack([]),
                    new EnvironmentTrack([]),
                ],
                Frames = new Dictionary<string, LlsdXml.Value>
                {
                    ["high"] = skyFrame,
                },
            };

            // Track 1 has no sky data; the viewer would request an empty track. Resolving the first
            // populated sky track keeps the renderer working on such documents.
            AssertVector(new Vector3(0, 0, 1), WorldEnvironment.Resolve(settings, Epoch, 0, altitude: 22)!.SunlightColor);
        }

        [Fact]
        public void PushedSkyEnvironmentReplacesTheSkyAndKeepsTheBaseWater()
        {
            // A full PushFullEnvironment sky asset replaces only the sky; the parcel/region water track
            // and day length stay in effect (llenvironment.cpp:2534-2545,3301-3308).
            var baseSettings = WithWaterTrack(
                CreateSettings((0, "a", Frame([0, 0, 0, 1], [1, 0, 0, 0], [0.1f, 0.1f, 0.1f], [0.2f, 0.2f, 0.2f]))));
            var pushedSky = (LlsdXml.Map)Frame([0, 0, 0, 1], [0, 1, 0, 0], [0.3f, 0.3f, 0.3f], [0.4f, 0.4f, 0.4f]);

            var merged = MainViewModel.MergePushedEnvironment(baseSettings, pushedSky, null, 14400, 57600);

            Assert.Contains(merged.Tracks, track => track.Keyframes.Any(keyframe => keyframe.Type == "water"));
            var skyTrack = Assert.Single(merged.Tracks, track => track.Keyframes.Any(keyframe => keyframe.Type == "sky"));
            Assert.Equal("$push-sky", Assert.Single(skyTrack.Keyframes).KeyName);
            var resolved = WorldEnvironment.Resolve(merged, Epoch, forcedPosition: 0);
            Assert.NotNull(resolved);
            AssertVector(new Vector3(0, 1, 0), resolved!.SunlightColor);
        }

        [Fact]
        public void PartialPushedSkyMergesOverridesIntoEveryBaseFrame()
        {
            // A partial push injects its keys over the animated base settings; overriding the sunlight
            // color makes every base keyframe green, so the blended result is green instead of red/blue.
            var baseSettings = CreateSettings(
                (0, "a", Frame([0, 0, 0, 1], [1, 0, 0, 0], [0.1f, 0.1f, 0.1f], [0.2f, 0.2f, 0.2f])),
                (0.5, "b", Frame([0, 0, 0, 1], [0, 0, 1, 0], [0.1f, 0.1f, 0.1f], [0.2f, 0.2f, 0.2f])));
            var overrides = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["type"] = new LlsdXml.Scalar<string>("sky"),
                ["sunlight_color"] = Floats(0, 1, 0, 0),
            });

            var merged = MainViewModel.MergePartialEnvironment(baseSettings, overrides, null, 14400, 57600);
            var resolved = WorldEnvironment.Resolve(merged, Epoch, forcedPosition: 0.25);

            Assert.NotNull(resolved);
            AssertVector(new Vector3(0, 1, 0), resolved!.SunlightColor);
        }

        [Fact]
        public void LegacyWindlightDocumentDrivesTheResolvedLighting()
        {
            // The legacy EnvironmentSettings document (regions without ExtEnvironment) is converted into the
            // same day-cycle model the EEP path renders (llsettingsvo.cpp:1320-1374).
            var region = Guid.Parse("77777777-1111-2222-3333-444444444444");
            var document = LlsdXml.Read(System.Xml.Linq.XDocument.Parse(
                $"<llsd><array><map><key>regionID</key><uuid>{region:D}</uuid></map>" +
                "<array><array><real>0</real><string>day</string></array></array>" +
                "<map><key>day</key><map>" +
                "<key>east_angle</key><real>0</real><key>sun_angle</key><real>0.6</real>" +
                "<key>star_brightness</key><real>2</real>" +
                "<key>blue_horizon</key><array><real>0.24</real><real>0.24</real><real>0.24</real><real>1</real></array>" +
                "<key>blue_density</key><array><real>0.45</real><real>0.45</real><real>0.45</real><real>1</real></array>" +
                "</map></map>" +
                "<map>" +
                "<key>waterFogColor</key><array><real>0.02</real><real>0.15</real><real>0.25</real><real>1</real></array>" +
                "<key>waterFogDensity</key><real>4</real>" +
                "</map></array></llsd>"));
            var entries = Assert.IsType<LlsdXml.Array>(document).Items;
            var legacy = new GridHttp.LegacyEnvironmentSettings(region, true, entries[1], entries[2], entries[3], entries);
            var settings = EnvironmentSettings.FromLegacy(legacy);
            Assert.NotNull(settings);

            var resolved = WorldEnvironment.Resolve(settings, Epoch, forcedPosition: 0);
            Assert.NotNull(resolved);
            // Legacy east angle 0 and sun angle 0.6 rad put the sun at (cos 0.6, 0, sin 0.6).
            AssertVector(new Vector3(MathF.Cos(0.6f), 0, MathF.Sin(0.6f)), resolved!.SunDirection);
            Assert.True(resolved.Daylight > 0.5f);
            Assert.Equal(4f, resolved.WaterFogDensity, 4);
            AssertVector(new Vector3(0.02f, 0.15f, 0.25f), resolved.WaterColor);
            Assert.True(resolved.StarBrightness > 100f);
        }

        private static EnvironmentSettings WithWaterTrack(EnvironmentSettings sky)
        {
            var waterFrame = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["type"] = new LlsdXml.Scalar<string>("water"),
                ["water_fog_color"] = Floats(0.02f, 0.15f, 0.25f),
            });
            var frames = new Dictionary<string, LlsdXml.Value>(sky.Frames)
            {
                ["w"] = waterFrame,
            };
            return sky with
            {
                Tracks = [.. sky.Tracks, new EnvironmentTrack([new EnvironmentKeyframe(0, "w", "water", null)])],
                Frames = frames,
            };
        }

        [Fact]
        public void ResolveClassifiesClassicAndProbeAmbianceSkies()
        {
            // llsettingsvo.cpp:810: a sky without reflection_probe_ambiance is a classic sky with
            // sky_hdr_scale 1; with a non-zero ambiance the HDR scale is sqrt(gamma) * 2.
            var classic = WorldEnvironment.Resolve(
                CreateSettings((0, "a", Frame([0, 0, 0, 1], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f]))),
                Epoch,
                forcedPosition: 0);
            Assert.NotNull(classic);
            Assert.True(classic!.ClassicSky);
            Assert.Equal(0f, classic.ReflectionProbeAmbiance);
            Assert.Equal(1f, classic.SkyGamma, 4);
            Assert.Equal(1f, classic.SkyHdrScale, 4);

            var probe = WorldEnvironment.Resolve(
                CreateSettings((0, "a", WithEntries(
                    Frame([0, 0, 0, 1], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f]),
                    ("reflection_probe_ambiance", 0.5),
                    ("gamma", 2.25)))),
                Epoch,
                forcedPosition: 0);
            Assert.NotNull(probe);
            Assert.False(probe!.ClassicSky);
            Assert.Equal(0.5f, probe.ReflectionProbeAmbiance, 4);
            Assert.Equal(2.25f, probe.SkyGamma, 4);
            Assert.Equal(3f, probe.SkyHdrScale, 4);
        }

        [Fact]
        public void ResolveUsesTheOfficialNightSkySunlightAndFogGlow()
        {
            // Sun below the horizon (rotated 90 degrees about +Y), moon on the horizon. skyF.glsl
            // takes moonlight_color * 0.7 with no moon brightness; the fog glow factor is
            // moon_brightness * 0.25 (getSunMoonGlowFactor) and the sky glow factor 0.
            var lighting = WorldEnvironment.Resolve(
                CreateSettings((0, "a", Frame(
                    [0, 0.70710677f, 0, 0.70710677f],
                    [0.8f, 0.6f, 0.4f, 0],
                    [0.2f, 0.2f, 0.2f],
                    [0.3f, 0.3f, 0.3f],
                    moonRotation: [0, 0, 0, 1],
                    moonBrightness: 0.4f))),
                Epoch,
                forcedPosition: 0);
            Assert.NotNull(lighting);
            Assert.False(lighting!.SunIsUp);
            Assert.True(lighting.MoonIsUp);
            AssertVector(new Vector3(0.56f, 0.42f, 0.28f), lighting.AtmosphereSunlight);
            Assert.Equal(0f, lighting.AtmosphereSunGlowFactor, 4);
            Assert.Equal(0.1f, lighting.AtmosphereFogGlowFactor, 4);
            // The deferred light keeps the full sunlight colour (the moon shares it).
            AssertVector(new Vector3(0.8f, 0.6f, 0.4f), lighting.DeferredSunlight);
        }

        [Fact]
        public void DeferredSunlightIsNormalizedAndClamped()
        {
            // pipeline.cpp setupHWLights: scale so the largest channel is 1, then clamp.
            AssertVector(new Vector3(1f, 0.5f, 0.25f), WorldEnvironmentLighting.ClampDeferredColor(new Vector3(4f, 2f, 1f)));
            AssertVector(new Vector3(0.5f, 0f, 0.25f), WorldEnvironmentLighting.ClampDeferredColor(new Vector3(0.5f, -1f, 0.25f)));
        }

        [Fact]
        public void AmblitFollowsCalcAtmosphericVars()
        {
            // pow(ambient + (1 - ambient) * cloud_shadow * 0.5, 0.9) * 0.57.
            var amblit = WorldEnvironment.ComputeAmblit(new Vector3(0.25f), 0.2699f);
            var expected = MathF.Pow(0.25f + 0.75f * 0.2699f * 0.5f, 0.9f) * 0.57f;
            Assert.Equal(expected, amblit.X, 5);
            Assert.Equal(expected, amblit.Z, 5);
            Assert.Equal(0.57f, WorldEnvironment.ComputeAmblit(Vector3.One, 0f).Y, 5);
        }

        [Fact]
        public void SunlitIsLinearisedOnlyForProbeAmbianceSkies()
        {
            var frame = Frame([0, -0.38268343f, 0, 0.9238795f], [0.9f, 0.8f, 0.7f, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f]);
            var classic = WorldEnvironment.Resolve(CreateSettings((0, "a", frame)), Epoch, forcedPosition: 0)!;
            var probe = WorldEnvironment.Resolve(
                CreateSettings((0, "a", WithEntries(frame, ("reflection_probe_ambiance", 1.0)))),
                Epoch,
                forcedPosition: 0)!;
            var classicSunlit = WorldEnvironment.ComputeSunlit(classic);
            var probeSunlit = WorldEnvironment.ComputeSunlit(probe);
            Assert.True(classicSunlit.X > 0f && classicSunlit.X <= 0.9f);
            Assert.Equal(WorldEnvironment.SrgbToLinear(classicSunlit.X), probeSunlit.X, 5);
            Assert.Equal(0.5f, WorldEnvironment.SrgbToLinear(0.735356983f), 4);
        }

        private static LlsdXml.Value WithEntries(LlsdXml.Value frame, params (string Key, double Value)[] extra)
        {
            var map = Assert.IsType<LlsdXml.Map>(frame);
            var entries = new Dictionary<string, LlsdXml.Value>(map.Entries);
            foreach (var (key, value) in extra)
            {
                entries[key] = new LlsdXml.Scalar<double>(value);
            }

            return new LlsdXml.Map(entries);
        }

        private static EnvironmentSettings CreateSettings(params (double Position, string Key, LlsdXml.Value Frame)[] frames)
        {
            var keyframes = frames
                .Select(frame => new EnvironmentKeyframe(frame.Position, frame.Key, "sky", null))
                .ToArray();
            return new EnvironmentSettings
            {
                DayLength = 14400,
                DayOffset = 0,
                Tracks = [new EnvironmentTrack(keyframes)],
                Frames = frames.ToDictionary(frame => frame.Key, frame => frame.Frame),
            };
        }

        [Fact]
        public void KhronosNeutralTonemapCompressesRadianceIntoDisplayRange()
        {
            Assert.Equal(Vector3.Zero, WorldEnvironment.TonemapNeutral(Vector3.Zero, 1f));

            // Below the compression knee the curve is linear minus the 0.04 toe: 0.5 * 0.5 - 0.04.
            var exposed = WorldEnvironment.TonemapNeutral(new Vector3(0.5f), 0.5f);
            Assert.Equal(0.21f, exposed.X, 4);

            // Bright atmospheric radiance compresses toward 1 instead of clipping.
            var bright = WorldEnvironment.TonemapNeutral(new Vector3(4f), 1f);
            Assert.InRange(bright.X, 0.9f, 1f);
            var brighter = WorldEnvironment.TonemapNeutral(new Vector3(8f), 1f);
            Assert.InRange(brighter.X, bright.X, 1f);

            // Zero exposure is black, and a neutral input stays neutral.
            Assert.Equal(Vector3.Zero, WorldEnvironment.TonemapNeutral(new Vector3(2f), 0f));
            var neutral = WorldEnvironment.TonemapNeutral(new Vector3(0.6f), 1f);
            Assert.Equal(neutral.X, neutral.Y, 5);
            Assert.Equal(neutral.X, neutral.Z, 5);
        }

        private static LlsdXml.Value Frame(
            float[] rotation,
            float[] sunlight,
            float[] horizon,
            float[] zenith,
            float[]? moonRotation = null,
            float moonBrightness = 0.5f,
            Guid? cloudId = null,
            Guid? moonId = null,
            Guid? sunId = null,
            Guid? rainbowId = null,
            Guid? haloId = null,
            float? moisture = null,
            float? droplet = null,
            float? ice = null,
            float[]? cloudColor = null,
            float? cloudScale = null,
            float[]? cloudPosDensity1 = null,
            float[]? cloudPosDensity2 = null,
            float[]? cloudScrollRate = null,
            float? cloudVariance = null,
            float? cloudShadow = null,
            float? densityMultiplier = null,
            float? distanceMultiplier = null,
            float? sunScale = null,
            float? moonScale = null)
        {
            var hazeEntries = new Dictionary<string, LlsdXml.Value>
            {
                ["blue_horizon"] = Floats(horizon),
                ["blue_density"] = Floats(zenith),
            };
            if (densityMultiplier is { } densityMultiplierValue)
            {
                hazeEntries["density_multiplier"] = new LlsdXml.Scalar<double>(densityMultiplierValue);
            }

            if (distanceMultiplier is { } distanceMultiplierValue)
            {
                hazeEntries["distance_multiplier"] = new LlsdXml.Scalar<double>(distanceMultiplierValue);
            }

            var entries = new Dictionary<string, LlsdXml.Value>
            {
                ["sun_rotation"] = Floats(rotation),
                ["sunlight_color"] = Floats(sunlight),
                ["legacy_haze"] = new LlsdXml.Map(hazeEntries),
            };
            if (moonRotation is not null)
            {
                entries["moon_rotation"] = Floats(moonRotation);
                entries["moon_brightness"] = new LlsdXml.Scalar<double>(moonBrightness);
            }

            if (sunScale is { } sunScaleValue)
            {
                entries["sun_scale"] = new LlsdXml.Scalar<double>(sunScaleValue);
            }

            if (moonScale is { } moonScaleValue)
            {
                entries["moon_scale"] = new LlsdXml.Scalar<double>(moonScaleValue);
            }

            if (cloudId is { } cloud)
            {
                entries["cloud_id"] = new LlsdXml.Scalar<Guid>(cloud);
            }

            if (moonId is { } moon)
            {
                entries["moon_id"] = new LlsdXml.Scalar<Guid>(moon);
            }

            if (sunId is { } sun)
            {
                entries["sun_id"] = new LlsdXml.Scalar<Guid>(sun);
            }

            if (rainbowId is { } rainbow)
            {
                entries["rainbow_id"] = new LlsdXml.Scalar<Guid>(rainbow);
            }

            if (haloId is { } halo)
            {
                entries["halo_id"] = new LlsdXml.Scalar<Guid>(halo);
            }

            if (moisture is { } moistureValue)
            {
                entries["moisture_level"] = new LlsdXml.Scalar<double>(moistureValue);
            }

            if (droplet is { } dropletValue)
            {
                entries["droplet_radius"] = new LlsdXml.Scalar<double>(dropletValue);
            }

            if (ice is { } iceValue)
            {
                entries["ice_level"] = new LlsdXml.Scalar<double>(iceValue);
            }

            if (cloudColor is not null)
            {
                entries["cloud_color"] = Floats(cloudColor);
            }

            if (cloudScale is { } cloudScaleValue)
            {
                entries["cloud_scale"] = new LlsdXml.Scalar<double>(cloudScaleValue);
            }

            if (cloudPosDensity1 is not null)
            {
                entries["cloud_pos_density1"] = Floats(cloudPosDensity1);
            }

            if (cloudPosDensity2 is not null)
            {
                entries["cloud_pos_density2"] = Floats(cloudPosDensity2);
            }

            if (cloudScrollRate is not null)
            {
                entries["cloud_scroll_rate"] = Floats(cloudScrollRate);
            }

            if (cloudVariance is { } cloudVarianceValue)
            {
                entries["cloud_variance"] = new LlsdXml.Scalar<double>(cloudVarianceValue);
            }

            if (cloudShadow is { } cloudShadowValue)
            {
                entries["cloud_shadow"] = new LlsdXml.Scalar<double>(cloudShadowValue);
            }

            return new LlsdXml.Map(entries);
        }

        private static LlsdXml.Value Floats(params float[] values)
        {
            return new LlsdXml.Array(values.Select(value => (LlsdXml.Value)new LlsdXml.Scalar<double>(value)).ToArray());
        }

        private static void AssertVector(Vector3 expected, Vector3 actual)
        {
            Assert.Equal(expected.X, actual.X, 5);
            Assert.Equal(expected.Y, actual.Y, 5);
            Assert.Equal(expected.Z, actual.Z, 5);
        }
    }
}
