using System.Text;

namespace LibFopSLop.Protocol
{
    /// <summary>
    /// A material asset as the viewer stores it: the binary LLSD map <c>{version, type, data}</c> whose <c>data</c> field
    /// holds the tinygltf scene JSON with exactly one material (llmaterialeditor.cpp:1356-1369).
    /// </summary>
    public sealed record MaterialAsset(string Version, string GltfJson)
    {
        /// <summary>The viewer's current asset version (LLGLTFMaterial::ASSET_VERSION).</summary>
        public const string CurrentVersion = "1.1";

        /// <summary>The only asset type the viewer accepts (LLGLTFMaterial::ASSET_TYPE).</summary>
        public const string AssetTypeName = "GLTF 2.0";

        /// <summary>True for the versions the viewer accepts (1.0 and 1.1).</summary>
        public bool IsAcceptedVersion => Version is "1.0" or "1.1";
    }

    /// <summary>Encodes and decodes the binary LLSD material asset wrapper.</summary>
    public static class MaterialCodec
    {
        public const int MaximumAssetBytes = 1024 * 1024;

        /// <summary>
        /// The viewer's blank/default PBR material asset id (BLANK_MATERIAL_ASSET_ID,
        /// indra/llcommon/indra_constants.cpp). Faces carrying it render the default material and
        /// must not be fetched as an asset.
        /// </summary>
        public static readonly Guid BlankAssetId = new("968cbad0-4dad-d64e-71b5-72bf13ad051a");

        /// <summary>Encodes a material asset into the viewer's binary LLSD wrapper.</summary>
        public static byte[] Encode(MaterialAsset material)
        {
            ArgumentNullException.ThrowIfNull(material);
            if (material.IsAcceptedVersion == false)
            {
                throw new ArgumentException("The material version must be 1.0 or 1.1.", nameof(material));
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(material.GltfJson);
            var entries = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["version"] = new LlsdXml.Scalar<string>(material.Version),
                ["type"] = new LlsdXml.Scalar<string>(MaterialAsset.AssetTypeName),
                ["data"] = new LlsdXml.Scalar<string>(material.GltfJson),
            };
            var payload = LlsdBinary.Write(new LlsdXml.Map(entries));
            if (payload.Length > MaximumAssetBytes)
            {
                throw new ArgumentException("The material asset exceeds one megabyte.", nameof(material));
            }

            return payload;
        }

        /// <summary>Decodes and validates the viewer's material asset wrapper.</summary>
        public static MaterialAsset Decode(ReadOnlyMemory<byte> payload)
        {
            if (payload.Length == 0 || payload.Length > MaximumAssetBytes)
            {
                throw Invalid("MaterialAssetSize");
            }

            LlsdXml.Value value;
            try
            {
                // Material assets may include the viewer's terminating NUL after the LLSD map.
                var bytes = payload.Span;
                value = LlsdBinary.Read(bytes.Length > 0 && bytes[^1] == 0 ? bytes[..^1] : bytes);
            }
            catch (LlsdBinary.ParseException)
            {
                throw Invalid("MaterialAssetNotBinaryLlsd");
            }

            if (value is not LlsdXml.Map map
                || map.Entries.TryGetValue("version", out var version) == false
                || version is not LlsdXml.Scalar<string> { Data.Length: > 0 } versionValue
                || map.Entries.TryGetValue("type", out var type) == false
                || type is not LlsdXml.Scalar<string> typeValue
                || map.Entries.TryGetValue("data", out var data) == false
                || data is not LlsdXml.Scalar<string> dataValue)
            {
                throw Invalid("MaterialAssetMissingFields");
            }

            var material = new MaterialAsset(versionValue.Data, dataValue.Data);
            if (material.IsAcceptedVersion == false)
            {
                throw Invalid("MaterialAssetVersion");
            }

            if (typeValue.Data != MaterialAsset.AssetTypeName)
            {
                throw Invalid("MaterialAssetType");
            }

            if (dataValue.Data.Length == 0 || IsJson(dataValue.Data) == false)
            {
                throw Invalid("MaterialAssetData");
            }

            return material;
        }

        private static bool IsJson(string text)
        {
            try
            {
                using var document = System.Text.Json.JsonDocument.Parse(text);
                return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object;
            }
            catch (System.Text.Json.JsonException)
            {
                return false;
            }
        }

        private static FormatException Invalid(string code)
        {
            return new FormatException("Invalid material asset: " + code + ".");
        }

        /// <summary>Builds the smallest GLTF scene JSON the viewer accepts for one solid-colour material.</summary>
        public static string BuildStandardMaterialJson(float red, float green, float blue, float alpha = 1.0f, float metallic = 0.0f, float roughness = 0.5f)
        {
            foreach (var component in new[] { red, green, blue, alpha, metallic, roughness })
            {
                if (component is < 0 or > 1 || float.IsNaN(component) == true)
                {
                    throw new ArgumentOutOfRangeException(nameof(red), "Material factors must be between 0 and 1.");
                }
            }

            var builder = new StringBuilder();
            // tinygltf omits default-valued members, so the canonical scene carries only the non-default factors.
            builder.Append("{\"asset\":{\"version\":\"2.0\"},\"materials\":[{\"pbrMetallicRoughness\":{");
            builder.Append("\"baseColorFactor\":[")
                .Append(Format(red)).Append(',').Append(Format(green)).Append(',').Append(Format(blue)).Append(',').Append(Format(alpha))
                .Append("],\"metallicFactor\":").Append(Format(metallic))
                .Append(",\"roughnessFactor\":").Append(Format(roughness));
            builder.Append("}}]}");
            return builder.ToString();
        }

        private static string Format(float value)
        {
            return value.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
