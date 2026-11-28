using LibFopSLop.Protocol;

namespace LibFopSLop.Tests
{
    public sealed class SettingsCodecTests
    {
        [Fact]
        public void SettingsAssetRoundTripsThroughLlsdNotation()
        {
            var sky = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["type"] = new LlsdXml.Scalar<string>("sky"),
                ["name"] = new LlsdXml.Scalar<string>("Fixture Sky"),
                ["sky_top_color"] = new LlsdXml.Array([
                    new LlsdXml.Scalar<double>(0.1),
                    new LlsdXml.Scalar<double>(0.2),
                    new LlsdXml.Scalar<double>(0.3),
                ]),
                ["sun_angle"] = new LlsdXml.Scalar<double>(1.5),
                ["legacy_haze"] = new LlsdXml.Scalar<bool>(true),
                ["sun_texture_id"] = new LlsdXml.Scalar<Guid>(new Guid("6b4a4b0e-8b39-4d5d-9a3a-1b2c3d4e5f60")),
            });

            var encoded = SettingsCodec.Encode(sky);
            var text = System.Text.Encoding.UTF8.GetString(encoded);
            Assert.StartsWith("<? llsd/notation ?>", text);
            Assert.Contains("'type':'sky'", text);
            Assert.Contains("r1.5", text);

            var decoded = Assert.IsType<LlsdXml.Map>(SettingsCodec.Decode(encoded));
            Assert.Equal("sky", SettingsCodec.ReadType(decoded));
            Assert.Equal(0.2, Assert.IsType<LlsdXml.Scalar<double>>(
                Assert.IsType<LlsdXml.Array>(decoded.Entries["sky_top_color"]).Items[1]).Data);
            Assert.Equal(new Guid("6b4a4b0e-8b39-4d5d-9a3a-1b2c3d4e5f60"),
                Assert.IsType<LlsdXml.Scalar<Guid>>(decoded.Entries["sun_texture_id"]).Data);
        }

        [Fact]
        public void SettingsDecodeRejectsForeignBodies()
        {
            Assert.Throws<FormatException>(() => SettingsCodec.Decode("not llsd"u8.ToArray()));
            Assert.Throws<FormatException>(() => SettingsCodec.Decode("{'name':'x'}"u8.ToArray()));
            Assert.Throws<FormatException>(() => SettingsCodec.Decode("['sky']"u8.ToArray()));
            Assert.Throws<ArgumentException>(() => SettingsCodec.Encode(new LlsdXml.Scalar<string>("sky")));
        }

        [Fact]
        public void DefaultSkyAssetFromTheGridParses()
        {
            // Captured from a settings item the live grid created; it is the simulator's default sky environment.
            var path = Path.Combine(AppContext.BaseDirectory, "TestData", "default-sky.notation");
            var text = File.ReadAllText(path);
            var settings = SettingsCodec.Decode(System.Text.Encoding.UTF8.GetBytes(text));
            var map = Assert.IsType<LlsdXml.Map>(settings);
            Assert.Equal("sky", SettingsCodec.ReadType(map));
            Assert.Equal(40, map.Entries.Count);
            Assert.Equal("Deterministic Midday", Assert.IsType<LlsdXml.Scalar<string>>(map.Entries["name"]).Data);
            Assert.Equal(0.0, Assert.IsType<LlsdXml.Scalar<double>>(map.Entries["cloud_variance"]).Data);
            Assert.Equal(new Guid("3c59f7fe-9dc8-47f9-8aaf-a9dd1fbc3bef"),
                Assert.IsType<LlsdXml.Scalar<Guid>>(map.Entries["bloom_id"]).Data);
            var haze = Assert.IsType<LlsdXml.Map>(map.Entries["legacy_haze"]);
            Assert.Equal(7, haze.Entries.Count);

            // Re-encoding the parsed document must produce notation the viewer can read back.
            var roundTrip = LlsdNotation.Write(map);
            Assert.True(LlsdNotation.TryRead(roundTrip, out var reparsed));
            Assert.Equal(LlsdXml.Write(map), LlsdXml.Write(reparsed));
        }

        [Fact]
        public void WithStringReplacesOneEntryAndKeepsTheRest()
        {
            var map = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["type"] = new LlsdXml.Scalar<string>("water"),
                ["name"] = new LlsdXml.Scalar<string>("Original"),
                ["water_fog_density"] = new LlsdXml.Scalar<double>(0.5),
            });

            var updated = SettingsCodec.WithString(map, "name", "Renamed");
            Assert.Equal("Renamed", Assert.IsType<LlsdXml.Scalar<string>>(updated.Entries["name"]).Data);
            Assert.Equal("Original", Assert.IsType<LlsdXml.Scalar<string>>(map.Entries["name"]).Data);
            Assert.Equal("water", SettingsCodec.ReadType(updated));
            Assert.Equal(3, updated.Entries.Count);
        }
    }
}