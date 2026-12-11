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
        public void ResolveReadsTheCloudAndMoonTextureIds()
        {
            var cloudId = Guid.Parse("1dc1368f-e8fe-f02d-a08d-9d9f11c1af6b");
            var moonId = Guid.Parse("d07f6eed-b96a-47cd-b51d-400ad4a1c428");
            var settings = CreateSettings(
                (0, "a", Frame([0, 0, 0, 1], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f], cloudId: cloudId, moonId: moonId)));

            var lighting = WorldEnvironment.Resolve(settings, Epoch, forcedPosition: 0);

            Assert.NotNull(lighting);
            Assert.Equal(cloudId, lighting!.CloudTextureId);
            Assert.Equal(moonId, lighting.MoonTextureId);
        }

        [Fact]
        public void ResolveReadsTheWaterFogColor()
        {
            var sky = CreateSettings(
                (0, "a", Frame([0, -0.70710677f, 0, 0.70710677f], [1, 1, 1, 0], [0.2f, 0.2f, 0.2f], [0.3f, 0.3f, 0.3f])));
            var waterFrame = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["type"] = new LlsdXml.Scalar<string>("water"),
                ["water_fog_color"] = Floats(0.02f, 0.15f, 0.25f),
                ["water_fog_density"] = new LlsdXml.Scalar<double>(10),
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
            Guid? moonId = null)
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
