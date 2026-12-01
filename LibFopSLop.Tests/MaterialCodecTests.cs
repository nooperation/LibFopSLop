using LibFopSLop.Protocol;

namespace LibFopSLop.Tests
{
    public sealed class MaterialCodecTests
    {
        [Fact]
        public void MaterialAssetRoundTripsThroughTheBinaryLlsdWrapper()
        {
            var json = MaterialCodec.BuildStandardMaterialJson(0.25f, 0.5f, 0.75f, 1.0f, 0.1f, 0.9f);
            var material = new MaterialAsset(MaterialAsset.CurrentVersion, json);
            var encoded = MaterialCodec.Encode(material);

            // The viewer writes the "<? LLSD/Binary ?>" header and a map with version, type and data.
            Assert.Equal("<? LLSD/Binary ?>\n"u8.ToArray(), encoded[..18]);
            var decoded = MaterialCodec.Decode(encoded);
            Assert.Equal((MaterialAsset.CurrentVersion, json), (decoded.Version, decoded.GltfJson));
            Assert.True(decoded.IsAcceptedVersion);
            Assert.Equal("GLTF 2.0", MaterialAsset.AssetTypeName);
        }

        [Fact]
        public void MaterialDecodeRejectsForeignWrappers()
        {
            var json = MaterialCodec.BuildStandardMaterialJson(1, 0, 0);
            var versionOne = new MaterialAsset("1.0", json);
            Assert.Equal("1.0", MaterialCodec.Decode(MaterialCodec.Encode(versionOne)).Version);

            var wrongVersion = MaterialCodec.Encode(new MaterialAsset("1.1", json))
                .Select((value, index) => (value, index)).ToArray();
            Assert.Throws<ArgumentException>(() => MaterialCodec.Encode(new MaterialAsset("2.0", json)));
            Assert.Throws<FormatException>(() => MaterialCodec.Decode("not llsd"u8.ToArray()));
            Assert.Throws<FormatException>(() => MaterialCodec.Decode(wrongVersion.Select(pair => pair.value).ToArray()[..20]));
            Assert.False(new MaterialAsset("3.0", json).IsAcceptedVersion);
        }

        [Fact]
        public void BuildStandardMaterialJsonProducesOneGltfMaterial()
        {
            var json = MaterialCodec.BuildStandardMaterialJson(0.5f, 0.25f, 0.125f, metallic: 0.2f, roughness: 0.8f);
            using var document = System.Text.Json.JsonDocument.Parse(json);
            Assert.Equal("2.0", document.RootElement.GetProperty("asset").GetProperty("version").GetString());
            var material = document.RootElement.GetProperty("materials")[0];
            var pbr = material.GetProperty("pbrMetallicRoughness");
            Assert.Equal(0.5, pbr.GetProperty("baseColorFactor")[0].GetDouble(), 4);
            Assert.Equal(0.125, pbr.GetProperty("baseColorFactor")[2].GetDouble(), 4);
            Assert.Equal(0.2, pbr.GetProperty("metallicFactor").GetDouble(), 4);
            Assert.Equal(0.8, pbr.GetProperty("roughnessFactor").GetDouble(), 4);
            Assert.Throws<ArgumentOutOfRangeException>(() => MaterialCodec.BuildStandardMaterialJson(1.5f, 0, 0));
        }
    }
}
