using System.Globalization;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class RlvSkyCommandsTests
    {
        private static readonly LlsdXml.Map Empty = new(new Dictionary<string, LlsdXml.Value>());

        private static string Get(LlsdXml.Map frame, string name)
        {
            Assert.True(RlvSkyCommands.TryGet(frame, name, out var reply), name);
            return reply;
        }

        private static LlsdXml.Map Set(LlsdXml.Map frame, string name, string option)
        {
            Assert.True(RlvSkyCommands.TrySet(frame, name, option, out var updated), name);
            return updated;
        }

        [Fact]
        public void ValuesRoundTripInTheFloatersUnits()
        {
            var frame = Set(Empty, "hazedensity", "1.5");
            frame = Set(frame, "ambient", "0.1/0.2/0.3");
            frame = Set(frame, "densitymultiplier", "0.25");
            frame = Set(frame, "cloudscroll", "0.5/-0.25");
            frame = Set(frame, "sunglowsize", "1.25");

            Assert.Equal("1.500000", Get(frame, "hazedensity"));
            Assert.Equal("0.100000/0.200000/0.300000", Get(frame, "ambient"));
            Assert.Equal("0.250000", Get(frame, "densitymultiplier"));
            Assert.Equal("0.500000/-0.250000", Get(frame, "cloudscroll"));
            Assert.Equal("1.250000", Get(frame, "sunglowsize"));
            // Stored as the sky keeps them: ambient times 3 in the legacy haze block, density times 0.001
            Assert.Equal(0.3f, WorldPersonalSky.ReadValues(frame, "ambient", legacy: true)![0], 5);
            Assert.Equal(0.00025f, WorldPersonalSky.ReadValues(frame, "density_multiplier", legacy: true)![0], 7);
        }

        [Fact]
        public void LegacyComponentsAndIntensity()
        {
            var frame = Set(Empty, "sunlightcolor", "0.2/0.4/0.8");

            Assert.Equal("0.400000", Get(frame, "sunmooncolorg"));
            Assert.Equal("0.800000", Get(frame, "sunmooncolori"));

            frame = Set(frame, "sunmooncolorr", "0.6");
            Assert.Equal("0.600000/0.400000/0.800000", Get(frame, "sunlightcolor"));

            // The intensity scales all three so the largest becomes the value
            frame = Set(frame, "sunmooncolori", "0.4");
            Assert.Equal("0.300000/0.200000/0.400000", Get(frame, "sunlightcolor"));

            frame = Set(frame, "cloudscrolly", "3");
            Assert.EndsWith("/3.000000", Get(frame, "cloudscroll"));
            frame = Set(frame, "cloudd", "0.75");
            Assert.EndsWith("/0.750000", Get(frame, "clouddensity"));
        }

        [Theory]
        [InlineData("hazedensity", "")]
        [InlineData("hazedensity", "abc")]
        [InlineData("ambient", "0.1/0.2")]
        [InlineData("cloudscroll", "1")]
        [InlineData("cloudtexture", "not-a-key")]
        [InlineData("cloudscrolli", "1")]
        [InlineData("nosuchsetting", "1")]
        [InlineData("daytime", "0.5")]
        public void BadNamesAndOptionsAreRefused(string name, string option)
        {
            Assert.False(RlvSkyCommands.TrySet(Empty, name, option, out var updated));
            Assert.Same(Empty, updated);
        }

        [Fact]
        public void NumbersAreReadLikeStof()
        {
            Assert.True(RlvSkyCommands.TryParseFloats("0.5abc", 1, out var single));
            Assert.Equal(0.5f, single[0]);
            Assert.True(RlvSkyCommands.TryParseFloats(" -1e1/2.", 2, out var pair));
            Assert.Equal([-10f, 2f], pair);
            Assert.False(RlvSkyCommands.TryParseFloats(".", 1, out _));
        }

        [Fact]
        public void TexturesAreSetAndReadBack()
        {
            var id = Guid.NewGuid();
            var frame = Set(Empty, "suntexture", id.ToString());

            Assert.Equal(id.ToString("D"), Get(frame, "suntexture"));
            Assert.Equal(Guid.Empty.ToString("D"), Get(frame, "moontexture"));
        }

        [Fact]
        public void SunAndMoonAnglesFollowTheReference()
        {
            var frame = Set(Empty, "sunazimuth", "1");
            frame = Set(frame, "sunelevation", "0.5");

            Assert.Equal(1f, float.Parse(Get(frame, "sunazimuth"), CultureInfo.InvariantCulture), 4);
            Assert.Equal(0.5f, float.Parse(Get(frame, "sunelevation"), CultureInfo.InvariantCulture), 4);

            // Elevation is clamped to a quarter turn
            frame = Set(frame, "sunelevation", "3");
            Assert.Equal(MathF.PI / 2f, float.Parse(Get(frame, "sunelevation"), CultureInfo.InvariantCulture), 3);

            // The legacy sun position puts the moon opposite: same azimuth plus a half turn, elevation negated
            frame = Set(Empty, "sunmoonposition", "0.125");
            Assert.Equal(0.125f, float.Parse(Get(frame, "sunmoonposition"), CultureInfo.InvariantCulture), 4);
            Assert.Equal(7f * MathF.PI / 4f, float.Parse(Get(frame, "moonelevation"), CultureInfo.InvariantCulture), 3);

            // (Off the axes: on them the reference's exact-zero tests pick fixed angles)
            frame = Set(Empty, "eastangle", "0.1");
            Assert.Equal(0.1f, float.Parse(Get(frame, "eastangle"), CultureInfo.InvariantCulture), 4);
        }
    }
}
