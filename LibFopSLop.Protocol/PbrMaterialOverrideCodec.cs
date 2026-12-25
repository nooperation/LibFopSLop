using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LibFopSLop.Protocol
{
    /// <summary>glTF alpha modes in the official LLGLTFMaterial order (OPAQUE=0, BLEND=1, MASK=2).</summary>
    public enum PbrAlphaMode
    {
        Opaque = 0,
        Blend = 1,
        Mask = 2,
    }

    /// <summary>
    /// One glTF texture-info slot in an override document. Inherit leaves the slot out of the JSON
    /// (the base material supplies it); None writes the viewer's ffffffff "no texture" sentinel;
    /// Texture writes the chosen image UUID.
    /// </summary>
    public enum PbrTextureState
    {
        Inherit,
        None,
        Texture,
    }

    /// <summary>KHR_texture_transform values; the defaults are (0,0) offset, (1,1) scale and 0 rotation.</summary>
    public sealed record PbrTextureTransform(Vector2 Offset, Vector2 Scale, float Rotation)
    {
        public static PbrTextureTransform Default { get; } = new(Vector2.Zero, Vector2.One, 0f);

        public bool IsDefault =>
            Offset == Vector2.Zero && Scale == Vector2.One && Rotation == 0f;
    }

    /// <summary>One texture slot of a PBR override.</summary>
    public sealed record PbrTextureBinding(
        PbrTextureState State,
        Guid TextureId = default,
        PbrTextureTransform? Transform = null)
    {
        public static PbrTextureBinding Inherit { get; } = new(PbrTextureState.Inherit);

        public static PbrTextureBinding None { get; } = new(PbrTextureState.None);

        public PbrTextureTransform EffectiveTransform => Transform ?? PbrTextureTransform.Default;
    }

    /// <summary>
    /// A complete glTF material override document as LLMaterialEditor writes it (LLGLTFMaterial::
    /// asJSON, indra/llprimitive/llgltfmaterial.cpp). Default-valued factors are nudged off their
    /// defaults by one float epsilon and explicit OPAQUE / non-double-sided state is carried in
    /// extras, because the grid's material verifier treats default-valued fields as "not
    /// overridden".
    /// </summary>
    public sealed record PbrMaterialOverride(
        PbrTextureBinding BaseColorTexture,
        PbrTextureBinding NormalTexture,
        PbrTextureBinding MetallicRoughnessTexture,
        PbrTextureBinding EmissiveTexture,
        Vector4 BaseColor,
        float MetallicFactor,
        float RoughnessFactor,
        Vector3 EmissiveColor,
        PbrAlphaMode AlphaMode,
        float AlphaCutoff,
        bool DoubleSided)
    {
        /// <summary>The glTF default alpha cutoff.</summary>
        public const float DefaultAlphaCutoff = 0.5f;

        /// <summary>True when the override explicitly sets the default OPAQUE mode.</summary>
        public bool AlphaModeSpecified { get; init; } = true;

        /// <summary>True when the override explicitly sets the default single-sided state.</summary>
        public bool DoubleSidedSpecified { get; init; } = true;

        public static PbrMaterialOverride Default { get; } = new(
            PbrTextureBinding.Inherit,
            PbrTextureBinding.Inherit,
            PbrTextureBinding.Inherit,
            PbrTextureBinding.Inherit,
            Vector4.One,
            1f,
            1f,
            Vector3.Zero,
            PbrAlphaMode.Opaque,
            DefaultAlphaCutoff,
            DoubleSided: false);
    }

    /// <summary>
    /// Encodes and decodes the glTF JSON document used as a face's PBR material override. The
    /// encoding mirrors LLGLTFMaterial::writeToModel/asJSON, including the epsilon/sentinel hacks
    /// and the UUID-in-image-URI convention; decoding reverses them.
    /// </summary>
    public static class PbrMaterialOverrideCodec
    {
        /// <summary>LLGLTFMaterial::GLTF_OVERRIDE_NULL_UUID: "this override clears the texture".</summary>
        public static readonly Guid OverrideNullTextureId = new("ffffffff-ffff-ffff-ffff-ffffffffffff");

        /// <summary>FLT_EPSILON, the nudge the official writer applies to default-valued factors.</summary>
        public const float FloatEpsilon = 1.1920929e-07f;

        private const string TransformExtension = "KHR_texture_transform";
        private const float SentinelTolerance = 5e-07f;

        /// <summary>Serializes an override document exactly as the official material editor does.</summary>
        public static string Encode(PbrMaterialOverride material)
        {
            return Encode(material, forOverride: true);
        }

        /// <summary>
        /// Serializes a material of its own (LLMaterialEditor::getEncodedAsset): values as they are, without the marks and
        /// nudges that tell an override's defaults from "not overridden". Slots left at Inherit have no texture.
        /// </summary>
        public static string EncodeAsset(PbrMaterialOverride material)
        {
            return Encode(material, forOverride: false);
        }

        private static string Encode(PbrMaterialOverride material, bool forOverride)
        {
            ArgumentNullException.ThrowIfNull(material);
            Validate(material);

            var images = new JsonArray();
            var textures = new JsonArray();
            // The official write order allocates image/texture entries base, normal, MR, emissive,
            // then a duplicate occlusion entry for the MR texture (GLTF_TEXTURE_INFO_OCCLUSION
            // aliases METALLIC_ROUGHNESS and allocateTextureImage does not deduplicate).
            var baseColorTexture = AddTexture(material.BaseColorTexture, images, textures);
            var normalTexture = AddTexture(material.NormalTexture, images, textures);
            var metallicRoughnessTexture = AddTexture(material.MetallicRoughnessTexture, images, textures);
            var emissiveTexture = AddTexture(material.EmissiveTexture, images, textures);
            var occlusionTexture = AddTexture(material.MetallicRoughnessTexture, images, textures);

            var pbr = new JsonObject();
            if (baseColorTexture is not null)
            {
                pbr["baseColorTexture"] = baseColorTexture;
            }

            var baseColor = material.BaseColor;
            if (forOverride && baseColor == Vector4.One)
            {
                // Nudge the alpha off the default so the verifier sees an explicit value.
                baseColor = new Vector4(1f, 1f, 1f, 1f - FloatEpsilon);
            }

            pbr["baseColorFactor"] = new JsonArray(
                JsonValue.Create(baseColor.X),
                JsonValue.Create(baseColor.Y),
                JsonValue.Create(baseColor.Z),
                JsonValue.Create(baseColor.W));
            if (metallicRoughnessTexture is not null)
            {
                pbr["metallicRoughnessTexture"] = metallicRoughnessTexture;
            }

            pbr["metallicFactor"] = JsonValue.Create(forOverride ? NudgeUnit(material.MetallicFactor) : material.MetallicFactor);
            pbr["roughnessFactor"] = JsonValue.Create(forOverride ? NudgeUnit(material.RoughnessFactor) : material.RoughnessFactor);

            var materialObject = new JsonObject
            {
                ["pbrMetallicRoughness"] = pbr,
            };
            if (normalTexture is not null)
            {
                materialObject["normalTexture"] = normalTexture;
            }

            if (emissiveTexture is not null)
            {
                materialObject["emissiveTexture"] = emissiveTexture;
            }

            if (occlusionTexture is not null)
            {
                materialObject["occlusionTexture"] = occlusionTexture;
            }

            var emissive = material.EmissiveColor;
            if (forOverride && emissive == Vector3.Zero)
            {
                // Nudge X off black so the verifier sees an explicit emissive colour.
                emissive = new Vector3(FloatEpsilon, 0f, 0f);
            }

            materialObject["emissiveFactor"] = new JsonArray(
                JsonValue.Create(emissive.X),
                JsonValue.Create(emissive.Y),
                JsonValue.Create(emissive.Z));
            materialObject["alphaMode"] = JsonValue.Create(AlphaModeName(material.AlphaMode));
            materialObject["alphaCutoff"] = JsonValue.Create(forOverride ? NudgeAlphaCutoff(material.AlphaCutoff) : material.AlphaCutoff);
            materialObject["doubleSided"] = JsonValue.Create(material.DoubleSided);

            var extras = new JsonObject();
            if (forOverride && material.AlphaModeSpecified && material.AlphaMode == PbrAlphaMode.Opaque)
            {
                extras["override_alpha_mode"] = true;
            }

            if (forOverride && material.DoubleSidedSpecified && material.DoubleSided == false)
            {
                extras["override_double_sided"] = true;
            }

            if (extras.Count > 0)
            {
                materialObject["extras"] = extras;
            }

            var root = new JsonObject
            {
                ["asset"] = new JsonObject { ["version"] = "2.0" },
                ["materials"] = new JsonArray(materialObject),
            };
            if (textures.Count > 0)
            {
                root["textures"] = textures;
                root["images"] = images;
            }

            return root.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
        }

        /// <summary>Parses an override document, snapping the writer's epsilon nudges back to defaults.</summary>
        public static PbrMaterialOverride Decode(ReadOnlySpan<char> json)
        {
            JsonNode? root;
            try
            {
                root = JsonNode.Parse(json.ToString());
            }
            catch (JsonException exception)
            {
                throw new FormatException("Invalid PBR material JSON.", exception);
            }

            if (root is not JsonObject document
                || document["materials"] is not JsonArray materials
                || materials.Count == 0
                || materials[0] is not JsonObject material)
            {
                throw new FormatException("Invalid PBR material JSON: materials[0] is missing.");
            }

            var pbr = material["pbrMetallicRoughness"] as JsonObject;
            var baseColor = ReadVector4(pbr?["baseColorFactor"], Vector4.One);
            if (MathF.Abs(baseColor.W - 1f) <= SentinelTolerance)
            {
                baseColor = baseColor with { W = 1f };
            }

            var emissive = ReadVector3(material["emissiveFactor"], Vector3.Zero);
            if (MathF.Abs(emissive.X) <= SentinelTolerance
                && MathF.Abs(emissive.Y) <= SentinelTolerance
                && MathF.Abs(emissive.Z) <= SentinelTolerance)
            {
                emissive = Vector3.Zero;
            }

            var alphaMode = ReadAlphaMode(material["alphaMode"]);
            var extras = material["extras"] as JsonObject;
            var doubleSided = ReadBool(material["doubleSided"], false);
            return new PbrMaterialOverride(
                DecodeTexture(document, pbr?["baseColorTexture"]),
                DecodeTexture(document, material["normalTexture"]),
                DecodeTexture(document, pbr?["metallicRoughnessTexture"]),
                DecodeTexture(document, material["emissiveTexture"]),
                baseColor,
                SnapUnit(ReadFloat(pbr?["metallicFactor"], 1f)),
                SnapUnit(ReadFloat(pbr?["roughnessFactor"], 1f)),
                emissive,
                alphaMode,
                SnapAlphaCutoff(ReadFloat(material["alphaCutoff"], PbrMaterialOverride.DefaultAlphaCutoff)),
                doubleSided)
            {
                AlphaModeSpecified = alphaMode != PbrAlphaMode.Opaque
                    || ReadBool(extras?["override_alpha_mode"], false),
                DoubleSidedSpecified = doubleSided
                    || ReadBool(extras?["override_double_sided"], false),
            };
        }

        private static JsonObject? AddTexture(PbrTextureBinding binding, JsonArray images, JsonArray textures)
        {
            ArgumentNullException.ThrowIfNull(binding);
            if (binding.State == PbrTextureState.Inherit && binding.EffectiveTransform.IsDefault)
            {
                return null;
            }

            // A placement of its own for the base material's texture goes with an empty id (llvocache_test.cpp:84)
            var textureId = binding.State switch
            {
                PbrTextureState.None => OverrideNullTextureId,
                PbrTextureState.Inherit => Guid.Empty,
                _ => binding.TextureId,
            };
            var imageIndex = images.Count;
            images.Add(new JsonObject { ["uri"] = textureId.ToString("D") });
            var textureIndex = textures.Count;
            textures.Add(new JsonObject { ["source"] = imageIndex });
            var info = new JsonObject { ["index"] = textureIndex };
            var transform = binding.EffectiveTransform;
            if (transform.IsDefault == false)
            {
                info["extensions"] = new JsonObject
                {
                    [TransformExtension] = new JsonObject
                    {
                        ["offset"] = new JsonArray(JsonValue.Create(transform.Offset.X), JsonValue.Create(transform.Offset.Y)),
                        ["scale"] = new JsonArray(JsonValue.Create(transform.Scale.X), JsonValue.Create(transform.Scale.Y)),
                        ["rotation"] = JsonValue.Create(transform.Rotation),
                    },
                };
            }

            return info;
        }

        private static PbrTextureBinding DecodeTexture(JsonObject document, JsonNode? textureInfo)
        {
            if (textureInfo is not JsonObject info)
            {
                return PbrTextureBinding.Inherit;
            }

            if (info["index"] is not JsonValue indexValue
                || indexValue.TryGetValue<int>(out var textureIndex) == false
                || textureIndex < 0
                || document["textures"] is not JsonArray textures
                || textureIndex >= textures.Count
                || textures[textureIndex] is not JsonObject texture
                || texture["source"] is not JsonValue sourceValue
                || sourceValue.TryGetValue<int>(out var imageIndex) == false
                || document["images"] is not JsonArray images
                || imageIndex < 0
                || imageIndex >= images.Count
                || images[imageIndex] is not JsonObject image
                || image["uri"] is not JsonValue uriValue
                || uriValue.TryGetValue<string>(out var uri) == false
                || Guid.TryParse(uri, out var textureId) == false)
            {
                throw new FormatException("Invalid PBR material JSON: texture image URI is missing.");
            }

            var transform = PbrTextureTransform.Default;
            if (info["extensions"] is JsonObject extensions
                && extensions[TransformExtension] is JsonObject transformObject)
            {
                transform = new PbrTextureTransform(
                    ReadVector2(transformObject["offset"], Vector2.Zero),
                    ReadVector2(transformObject["scale"], Vector2.One),
                    ReadFloat(transformObject["rotation"], 0f));
            }

            if (textureId == Guid.Empty)
            {
                return new PbrTextureBinding(PbrTextureState.Inherit, default, transform);
            }

            return textureId == OverrideNullTextureId
                ? new PbrTextureBinding(PbrTextureState.None, default, transform)
                : new PbrTextureBinding(PbrTextureState.Texture, textureId, transform);
        }

        private static PbrAlphaMode ReadAlphaMode(JsonNode? node)
        {
            return node is JsonValue value && value.TryGetValue<string>(out var name)
                ? name switch
                {
                    "BLEND" => PbrAlphaMode.Blend,
                    "MASK" => PbrAlphaMode.Mask,
                    _ => PbrAlphaMode.Opaque,
                }
                : PbrAlphaMode.Opaque;
        }

        private static string AlphaModeName(PbrAlphaMode mode)
        {
            return mode switch
            {
                PbrAlphaMode.Blend => "BLEND",
                PbrAlphaMode.Mask => "MASK",
                _ => "OPAQUE",
            };
        }

        private static Vector4 ReadVector4(JsonNode? node, Vector4 fallback)
        {
            if (node is not JsonArray array || array.Count < 4)
            {
                return fallback;
            }

            return new Vector4(
                ReadFloat(array[0], fallback.X),
                ReadFloat(array[1], fallback.Y),
                ReadFloat(array[2], fallback.Z),
                ReadFloat(array[3], fallback.W));
        }

        private static Vector3 ReadVector3(JsonNode? node, Vector3 fallback)
        {
            if (node is not JsonArray array || array.Count < 3)
            {
                return fallback;
            }

            return new Vector3(
                ReadFloat(array[0], fallback.X),
                ReadFloat(array[1], fallback.Y),
                ReadFloat(array[2], fallback.Z));
        }

        private static Vector2 ReadVector2(JsonNode? node, Vector2 fallback)
        {
            if (node is not JsonArray array || array.Count < 2)
            {
                return fallback;
            }

            return new Vector2(
                ReadFloat(array[0], fallback.X),
                ReadFloat(array[1], fallback.Y));
        }

        private static float ReadFloat(JsonNode? node, float fallback)
        {
            return node is JsonValue value && value.TryGetValue<float>(out var result)
                ? result
                : fallback;
        }

        private static bool ReadBool(JsonNode? node, bool fallback)
        {
            return node is JsonValue value && value.TryGetValue<bool>(out var result)
                ? result
                : fallback;
        }

        private static float NudgeUnit(float value)
        {
            return value >= 1f ? 1f - FloatEpsilon : value;
        }

        private static float NudgeAlphaCutoff(float value)
        {
            return MathF.Abs(value - PbrMaterialOverride.DefaultAlphaCutoff) <= float.Epsilon
                ? value - FloatEpsilon
                : value;
        }

        private static float SnapUnit(float value)
        {
            return MathF.Abs(value - 1f) <= SentinelTolerance ? 1f : value;
        }

        private static float SnapAlphaCutoff(float value)
        {
            return MathF.Abs(value - PbrMaterialOverride.DefaultAlphaCutoff) <= SentinelTolerance
                ? PbrMaterialOverride.DefaultAlphaCutoff
                : value;
        }

        private static void Validate(PbrMaterialOverride material)
        {
            ValidateFactor(material.BaseColor.X, nameof(material.BaseColor));
            ValidateFactor(material.BaseColor.Y, nameof(material.BaseColor));
            ValidateFactor(material.BaseColor.Z, nameof(material.BaseColor));
            ValidateFactor(material.BaseColor.W, nameof(material.BaseColor));
            ValidateFactor(material.EmissiveColor.X, nameof(material.EmissiveColor));
            ValidateFactor(material.EmissiveColor.Y, nameof(material.EmissiveColor));
            ValidateFactor(material.EmissiveColor.Z, nameof(material.EmissiveColor));
            ValidateFactor(material.MetallicFactor, nameof(material.MetallicFactor));
            ValidateFactor(material.RoughnessFactor, nameof(material.RoughnessFactor));
            ValidateFactor(material.AlphaCutoff, nameof(material.AlphaCutoff));
            if (Enum.IsDefined(material.AlphaMode) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(material), "The alpha mode is not defined.");
            }

            ValidateBinding(material.BaseColorTexture, nameof(material.BaseColorTexture));
            ValidateBinding(material.NormalTexture, nameof(material.NormalTexture));
            ValidateBinding(material.MetallicRoughnessTexture, nameof(material.MetallicRoughnessTexture));
            ValidateBinding(material.EmissiveTexture, nameof(material.EmissiveTexture));
        }

        private static void ValidateBinding(PbrTextureBinding binding, string name)
        {
            ArgumentNullException.ThrowIfNull(binding, name);
            if (binding.State == PbrTextureState.Texture
                && (binding.TextureId == Guid.Empty || binding.TextureId == OverrideNullTextureId))
            {
                throw new ArgumentException("A texture binding needs a real image UUID.", name);
            }

            if (binding.Transform is { } transform)
            {
                ValidateFinite(transform.Offset.X, name);
                ValidateFinite(transform.Offset.Y, name);
                ValidateFinite(transform.Scale.X, name);
                ValidateFinite(transform.Scale.Y, name);
                ValidateFinite(transform.Rotation, name);
            }
        }

        private static void ValidateFactor(float value, string name)
        {
            if (float.IsFinite(value) == false || value is < 0f or > 1f)
            {
                throw new ArgumentOutOfRangeException(name, "Material factors must be finite values between 0 and 1.");
            }
        }

        private static void ValidateFinite(float value, string name)
        {
            if (float.IsFinite(value) == false)
            {
                throw new ArgumentOutOfRangeException(name, "Texture transform values must be finite.");
            }
        }
    }
}
