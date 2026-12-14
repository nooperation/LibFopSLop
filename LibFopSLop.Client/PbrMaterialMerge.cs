using System.Numerics;
using LibFopSLop.Protocol;

namespace LibFopSLop.Client
{
    /// <summary>
    /// Applies the simulator's per-face override delta (ObjectMaterialFaceOverride, read from the
    /// GenericStreaming glTF material override rows) on top of a base PBR material. This mirrors
    /// LLGLTFMaterial::applyOverride/applyOverrideLLSD so the editor can show and re-serialize the
    /// full override document (LLMaterialEditor::loadLive) instead of the sparse delta.
    /// </summary>
    public static class PbrMaterialMerge
    {
        /// <summary>FLT_EPSILON nudges in the delta snap back to their defaults.</summary>
        private const float SentinelTolerance = 5e-07f;

        public static PbrMaterialOverride Apply(PbrMaterialOverride baseMaterial, ObjectMaterialFaceOverride? delta)
        {
            ArgumentNullException.ThrowIfNull(baseMaterial);
            if (delta is null)
            {
                return baseMaterial;
            }

            return baseMaterial with
            {
                BaseColorTexture = ApplyTexture(baseMaterial.BaseColorTexture, delta, 0),
                NormalTexture = ApplyTexture(baseMaterial.NormalTexture, delta, 1),
                MetallicRoughnessTexture = ApplyTexture(baseMaterial.MetallicRoughnessTexture, delta, 2),
                EmissiveTexture = ApplyTexture(baseMaterial.EmissiveTexture, delta, 3),
                BaseColor = delta.BaseColor.Count >= 4
                    ? SnapBaseColor(new Vector4(
                        (float)delta.BaseColor[0],
                        (float)delta.BaseColor[1],
                        (float)delta.BaseColor[2],
                        (float)delta.BaseColor[3]))
                    : baseMaterial.BaseColor,
                MetallicFactor = delta.MetallicFactor is { } metallic
                    ? SnapUnit((float)metallic)
                    : baseMaterial.MetallicFactor,
                RoughnessFactor = delta.RoughnessFactor is { } roughness
                    ? SnapUnit((float)roughness)
                    : baseMaterial.RoughnessFactor,
                EmissiveColor = delta.EmissiveColor.Count >= 3
                    ? SnapEmissive(new Vector3(
                        (float)delta.EmissiveColor[0],
                        (float)delta.EmissiveColor[1],
                        (float)delta.EmissiveColor[2]))
                    : baseMaterial.EmissiveColor,
                AlphaMode = delta.AlphaMode is { } alphaMode && alphaMode is >= 0 and <= 2
                    ? (PbrAlphaMode)alphaMode
                    : baseMaterial.AlphaMode,
                AlphaCutoff = delta.AlphaCutoff is { } cutoff
                    ? SnapAlphaCutoff((float)cutoff)
                    : baseMaterial.AlphaCutoff,
                DoubleSided = delta.DoubleSided ?? baseMaterial.DoubleSided,
                AlphaModeSpecified = delta.AlphaMode is not null || baseMaterial.AlphaModeSpecified,
                DoubleSidedSpecified = delta.DoubleSided is not null || baseMaterial.DoubleSidedSpecified,
            };
        }

        private static PbrTextureBinding ApplyTexture(
            PbrTextureBinding baseBinding,
            ObjectMaterialFaceOverride delta,
            int index)
        {
            var binding = baseBinding;
            if (index < delta.Textures.Count)
            {
                var textureId = delta.Textures[index];
                if (textureId == Guid.Empty)
                {
                    // The delta omits unchanged textures; a present empty id means no override.
                }
                else if (textureId == PbrMaterialOverrideCodec.OverrideNullTextureId)
                {
                    binding = binding with { State = PbrTextureState.None, TextureId = Guid.Empty };
                }
                else
                {
                    binding = binding with { State = PbrTextureState.Texture, TextureId = textureId };
                }
            }

            if (index < delta.TextureTransforms.Count)
            {
                var transform = delta.TextureTransforms[index];
                var current = binding.EffectiveTransform;
                var hasOffset = transform.Offset.Count >= 2;
                var hasScale = transform.Scale.Count >= 2;
                var hasRotation = transform.Rotation is not null;
                if (hasOffset || hasScale || hasRotation)
                {
                    binding = binding with
                    {
                        Transform = new PbrTextureTransform(
                            hasOffset
                                ? new Vector2((float)transform.Offset[0], (float)transform.Offset[1])
                                : current.Offset,
                            hasScale
                                ? new Vector2((float)transform.Scale[0], (float)transform.Scale[1])
                                : current.Scale,
                            hasRotation ? (float)transform.Rotation!.Value : current.Rotation),
                    };
                }
            }

            return binding;
        }

        private static Vector4 SnapBaseColor(Vector4 color)
        {
            return MathF.Abs(color.W - 1f) <= SentinelTolerance ? color with { W = 1f } : color;
        }

        private static Vector3 SnapEmissive(Vector3 color)
        {
            return MathF.Abs(color.X) <= SentinelTolerance
                && MathF.Abs(color.Y) <= SentinelTolerance
                && MathF.Abs(color.Z) <= SentinelTolerance
                    ? Vector3.Zero
                    : color;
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
    }
}
