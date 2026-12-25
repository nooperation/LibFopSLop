using System.Numerics;
using System.Text.Json.Nodes;
using LibFopSLop.Protocol;

namespace LibFopSLop.Client
{
    /// <summary>
    /// Writes only what a face changes about its material, as LLGLTFMaterial::asJSON does for an override
    /// (llgltfmaterial.cpp:300-390). <see cref="PbrMaterialOverrideCodec"/> writes every value instead, which needs the material itself.
    /// </summary>
    public static class PbrFaceChanges
    {
        private const int Slots = 4;
        private const int MetallicRoughness = 2;
        private static readonly string[] s_alphaModes = ["OPAQUE", "BLEND", "MASK"];

        /// <summary>The placement of a texture slot: base colour, normal, metallic-roughness, emissive.</summary>
        public static PbrTextureTransform Placement(ObjectMaterialFaceOverride? changes, int slot)
        {
            if (changes is null || slot >= changes.TextureTransforms.Count)
            {
                return PbrTextureTransform.Default;
            }

            var row = changes.TextureTransforms[slot];
            return new PbrTextureTransform(
                row.Offset.Count >= 2 ? new Vector2((float)row.Offset[0], (float)row.Offset[1]) : Vector2.Zero,
                row.Scale.Count >= 2 ? new Vector2((float)row.Scale[0], (float)row.Scale[1]) : Vector2.One,
                (float)(row.Rotation ?? 0));
        }

        public static string Encode(ObjectMaterialFaceOverride? changes, IReadOnlyList<PbrTextureTransform> placements)
        {
            ArgumentNullException.ThrowIfNull(placements);
            ArgumentOutOfRangeException.ThrowIfNotEqual(placements.Count, Slots);
            var images = new JsonArray();
            var textures = new JsonArray();
            JsonObject? Texture(int slot)
            {
                var id = changes is not null && slot < changes.Textures.Count ? changes.Textures[slot] : Guid.Empty;
                var placement = placements[slot];
                if (id == Guid.Empty && placement.IsDefault)
                {
                    return null;
                }

                images.Add(new JsonObject { ["uri"] = id.ToString("D") });
                textures.Add(new JsonObject { ["source"] = images.Count - 1 });
                var info = new JsonObject { ["index"] = textures.Count - 1 };
                if (placement.IsDefault == false)
                {
                    info["extensions"] = new JsonObject
                    {
                        ["KHR_texture_transform"] = new JsonObject
                        {
                            ["offset"] = new JsonArray(placement.Offset.X, placement.Offset.Y),
                            ["scale"] = new JsonArray(placement.Scale.X, placement.Scale.Y),
                            ["rotation"] = placement.Rotation,
                        },
                    };
                }

                return info;
            }

            var pbr = new JsonObject();
            var material = new JsonObject { ["pbrMetallicRoughness"] = pbr };
            AddIfAny(pbr, "baseColorTexture", Texture(0));
            AddIfAny(material, "normalTexture", Texture(1));
            AddIfAny(pbr, "metallicRoughnessTexture", Texture(MetallicRoughness));
            AddIfAny(material, "emissiveTexture", Texture(3));
            AddIfAny(material, "occlusionTexture", Texture(MetallicRoughness));
            if (changes is not null)
            {
                AddFactors(changes, material, pbr);
            }

            var root = new JsonObject
            {
                ["asset"] = new JsonObject { ["version"] = "2.0" },
                ["materials"] = new JsonArray(material),
            };
            if (textures.Count > 0)
            {
                root["textures"] = textures;
                root["images"] = images;
            }

            return root.ToJsonString();
        }

        private static void AddFactors(ObjectMaterialFaceOverride changes, JsonObject material, JsonObject pbr)
        {
            if (changes.BaseColor.Count >= 4)
            {
                pbr["baseColorFactor"] = Numbers(changes.BaseColor, 4);
            }

            if (changes.MetallicFactor is { } metallic)
            {
                pbr["metallicFactor"] = metallic;
            }

            if (changes.RoughnessFactor is { } roughness)
            {
                pbr["roughnessFactor"] = roughness;
            }

            if (changes.EmissiveColor.Count >= 3)
            {
                material["emissiveFactor"] = Numbers(changes.EmissiveColor, 3);
            }

            if (changes.AlphaCutoff is { } cutoff)
            {
                material["alphaCutoff"] = cutoff;
            }

            // The defaults say in the extras that they are meant
            var extras = new JsonObject();
            if (changes.AlphaMode is { } mode and >= 0 and <= 2)
            {
                material["alphaMode"] = s_alphaModes[mode];
                if (mode == 0)
                {
                    extras["override_alpha_mode"] = true;
                }
            }

            if (changes.DoubleSided is { } doubleSided)
            {
                material["doubleSided"] = doubleSided;
                if (doubleSided == false)
                {
                    extras["override_double_sided"] = true;
                }
            }

            if (extras.Count > 0)
            {
                material["extras"] = extras;
            }
        }

        private static JsonArray Numbers(IReadOnlyList<double> values, int count)
        {
            var array = new JsonArray();
            for (var index = 0; index < count; index++)
            {
                array.Add(values[index]);
            }

            return array;
        }

        private static void AddIfAny(JsonObject to, string name, JsonObject? value)
        {
            if (value is not null)
            {
                to[name] = value;
            }
        }
    }
}
