using System.Numerics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldPersonalSkyTests
    {
        private static LlsdXml.Map Frame(params (string Key, LlsdXml.Value Value)[] entries)
        {
            return new LlsdXml.Map(entries.ToDictionary(entry => entry.Key, entry => entry.Value));
        }

        private static LlsdXml.Array Reals(params double[] values)
        {
            return new LlsdXml.Array(values.Select(value => (LlsdXml.Value)new LlsdXml.Scalar<double>(value)).ToArray());
        }

        [Fact]
        public void BlendLerpsRealsAndArraysAndRecursesIntoLegacyHaze()
        {
            var first = Frame(("gamma", new LlsdXml.Scalar<double>(1)), ("cloud_color", Reals(0, 0, 0)), ("legacy_haze", Frame(("haze_density", new LlsdXml.Scalar<double>(2)))), ("name", new LlsdXml.Scalar<string>("a")));
            var second = Frame(("gamma", new LlsdXml.Scalar<double>(3)), ("cloud_color", Reals(1, 1, 1)), ("legacy_haze", Frame(("haze_density", new LlsdXml.Scalar<double>(4)))), ("name", new LlsdXml.Scalar<string>("b")));

            var mixed = WorldPersonalSky.Blend(first, second, 0.25f);

            Assert.Equal(1.5f, WorldPersonalSky.Get(mixed, "gamma"), 3);
            Assert.Equal(0.25f, WorldPersonalSky.Get(mixed, "cloud_color.1"), 3);
            Assert.Equal(2.5f, WorldPersonalSky.Get(mixed, "haze_density"), 3);
            Assert.Equal("a", ((LlsdXml.Scalar<string>)mixed.Entries["name"]).Data);
        }

        [Theory]
        [InlineData(0f, 30f)]
        [InlineData(90f, 10f)]
        [InlineData(250f, -20f)]
        public void AzimuthAndElevationRoundTripThroughTheRotation(float azimuth, float elevation)
        {
            var rotation = WorldPersonalSky.RotationFromAzimuthElevation(azimuth, elevation);
            var (readAzimuth, readElevation) = WorldPersonalSky.AzimuthElevation(rotation);
            // Like the official float maths, 0 can read back as 359.9999.
            var difference = MathF.Abs(azimuth - readAzimuth) % 360f;
            Assert.True(MathF.Min(difference, 360f - difference) < 0.01f, $"{azimuth} read back as {readAzimuth}");
            Assert.Equal(elevation, readElevation, 2);
            Assert.Equal(MathF.Sin(elevation * MathF.PI / 180f), Vector3.Transform(Vector3.UnitX, rotation).Z, 4);
        }

        [Fact]
        public void SettersUseTheOfficialScalesAndStorage()
        {
            var frame = Frame();
            frame = WorldPersonalSky.Set(frame, "ambient.0", 0.5f);
            frame = WorldPersonalSky.Set(frame, "glow_size", 1.5f);
            frame = WorldPersonalSky.Set(frame, "glow_focus", 0.2f);
            frame = WorldPersonalSky.Set(frame, "sun_elevation", 45f);

            // setAmbientColor(swatch * 3) lands in legacy_haze; other channels keep the default.
            var haze = (LlsdXml.Map)frame.Entries["legacy_haze"];
            var ambient = WorldPersonalSky.ReadValues(haze, "ambient")!;
            Assert.Equal(1.5f, ambient[0], 4);
            Assert.Equal(0.25f, ambient[1], 4);
            // onGlowChanged: ((2 - size) * 20, 0, focus * -5).
            var glow = WorldPersonalSky.ReadValues(frame, "glow")!;
            Assert.Equal(new[] { 10f, 0f, -1f }, glow);
            Assert.Equal(1.5f, WorldPersonalSky.Get(frame, "glow_size"), 4);
            Assert.Equal(45f, WorldPersonalSky.Get(frame, "sun_elevation"), 2);
        }
    }
}
