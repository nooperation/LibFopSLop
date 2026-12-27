using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// The second texture of the clouds, the sun, the stars and the water waves while one sky or water setting blends into
    /// the next (cloudsF.glsl, sunDiscF.glsl, starsF.glsl and waterF.glsl: mix(current, next, blend_factor)). The moon, the
    /// rainbow and the halo have one texture in the official shaders too.
    /// </summary>
    public sealed partial class WorldViewport
    {
        private Guid _environmentNextCloudTextureId;
        private Guid _environmentNextSunTextureId;
        private Guid _environmentNextBloomTextureId;
        private Guid _environmentNextWaterNormalTextureId;
        private float _environmentSkyTextureBlend;
        private float _environmentWaterTextureBlend;
        private int _skyNextCloudTextureLocation = -1;
        private int _skyNextSunTextureLocation = -1;
        private int _skyNextStarTextureLocation = -1;
        private int _skyCloudBlendLocation = -1;
        private int _skySunBlendLocation = -1;
        private int _skyStarBlendLocation = -1;
        private int _waterNormalBlendLocation = -1;

        private void ApplyNextEnvironmentTextures(WorldEnvironmentLighting? lighting)
        {
            _environmentNextCloudTextureId = lighting?.NextCloudTextureId ?? Guid.Empty;
            _environmentNextSunTextureId = lighting?.NextSunTextureId ?? Guid.Empty;
            _environmentNextBloomTextureId = lighting?.NextBloomTextureId ?? Guid.Empty;
            _environmentNextWaterNormalTextureId = lighting?.NextWaterNormalTextureId ?? Guid.Empty;
            _environmentSkyTextureBlend = Math.Clamp(lighting?.SkyTextureBlend ?? 0f, 0f, 1f);
            _environmentWaterTextureBlend = Math.Clamp(lighting?.WaterTextureBlend ?? 0f, 0f, 1f);
        }

        private void ReadSkyTextureBlendLocations(OpenGlApi api)
        {
            _skyNextCloudTextureLocation = api.GetUniformLocation(_skyProgram, "uNextCloudTexture");
            _skyNextSunTextureLocation = api.GetUniformLocation(_skyProgram, "uNextSunTexture");
            _skyNextStarTextureLocation = api.GetUniformLocation(_skyProgram, "uNextStarTexture");
            _skyCloudBlendLocation = api.GetUniformLocation(_skyProgram, "uCloudBlend");
            _skySunBlendLocation = api.GetUniformLocation(_skyProgram, "uSunBlend");
            _skyStarBlendLocation = api.GetUniformLocation(_skyProgram, "uStarBlend");
        }

        /// <summary>
        /// The textures to mix and how far. One that is not on the GPU yet leaves the other alone (LLDrawPoolWLSky::renderSkyCloudsDeferred);
        /// handle 0 when neither is.
        /// </summary>
        private (uint First, uint Next, float Blend) ResolveBlendedTexture(Guid firstId, Guid nextId, float blend)
        {
            var first = HandleOf(firstId);
            if (nextId == Guid.Empty || nextId == firstId)
            {
                return (first, first, 0f);
            }

            var next = HandleOf(nextId);
            return next == 0 ? (first, first, 0f) : first == 0 ? (next, next, 0f) : (first, next, blend);

            uint HandleOf(Guid textureId)
            {
                if (textureId == Guid.Empty || TryGetPlainGpuTexture(textureId, out var texture) == false)
                {
                    return 0;
                }

                texture.LastAccess = ++_textureAccessSequence;
                return texture.Handle;
            }
        }
    }
}
