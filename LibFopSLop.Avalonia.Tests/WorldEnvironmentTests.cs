using System.Numerics;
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
            AssertVector(new Vector3(0.02f, 0.15f, 0.25f), lighting!.WaterColor);
            Assert.Equal(10, lighting.WaterFogDensity, 3);
            Assert.Equal(normalMapId, lighting.WaterNormalTextureId);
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
            float? cloudShadow = null)
        {
            var entries = new Dictionary<string, LlsdXml.Value>
            {
                ["sun_rotation"] = Floats(rotation),
                ["sunlight_color"] = Floats(sunlight),
                ["legacy_haze"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["blue_horizon"] = Floats(horizon),
                    ["blue_density"] = Floats(zenith),
                }),
            };
            if (moonRotation is not null)
            {
                entries["moon_rotation"] = Floats(moonRotation);
                entries["moon_brightness"] = new LlsdXml.Scalar<double>(moonBrightness);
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
