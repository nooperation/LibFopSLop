using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Directional shadow cascade layout and hardware-compared shadow sampling.
    /// The official deferred viewer renders four sun shadow splits (RenderShadowSplitExponent, blended
    /// over 0.75x-1.25x of each split) and samples them through sampler2DShadow with five bilinear
    /// comparison taps (shadowUtil.glsl pcfShadow). Here the cascades are light-aligned boxes around the
    /// camera focus in one 2x2 depth atlas: two on Balanced/Low (the old layout) and four on High/Ultra,
    /// where the smallest box keeps contact shadows sharp near the avatar.
    /// </summary>
    public sealed partial class WorldViewport
    {
        private const int MaximumShadowCascades = 4;
        private const float ShadowCascadeNear = 0.1f;
        // Cascade edge (usable-edge units) where the next cascade starts to blend in.
        private const float ShadowCascadeBlendStart = 0.8f;
        // Border kept free of PCF taps at each atlas tile edge, in cascade texels (snap + 1.5-texel taps
        // + the bilinear footprint stay inside the tile).
        private const float ShadowTileMarginTexels = 4f;

        // GLES 3.0 depth-comparison texture state (glTexParameteri).
        private const uint TextureCompareModeParameter = 0x884C;
        private const uint TextureCompareFuncParameter = 0x884D;
        private const int CompareRefToTexture = 0x884E;

        private readonly bool[] _shadowCascadeDirty = [true, true, true, true];
        private readonly float[] _shadowCascadeExtents = new float[MaximumShadowCascades];
        private readonly float[] _shadowCascadeCapturedExtent = new float[MaximumShadowCascades];
        private int _shadowActiveCascadeCount;
        // 0 = quality tier default (4 on High/Ultra, 2 on Balanced/Low); 2 or 4 override for A/Bs.
        private int _shadowCascadeCountOverride;
        private long _shadowCascadeCaptureCount;

        /// <summary>
        /// Box half-extents (metres around the shadow centre) for each cascade. Two cascades keep the
        /// original split (min(0.35 * draw distance, 48 m), then the draw distance). Four follow the
        /// official split curve, near + range * ((i + 1) / 4)^exponent, with exponent 2 because these
        /// are boxes around the focus rather than view-frustum slices: 1/16, 1/4, 9/16 and all of the
        /// draw distance, the first at least 6 m and each at least 1.5x the previous.
        /// </summary>
        internal static void ComputeShadowCascadeExtents(float drawDistance, int cascadeCount, Span<float> extents)
        {
            var far = MathF.Max(drawDistance, 16f);
            if (cascadeCount <= 2)
            {
                extents[0] = MathF.Min(far * 0.35f, 48f);
                extents[1] = far;
                for (var index = 2; index < extents.Length; index++)
                {
                    extents[index] = far;
                }
                return;
            }

            for (var index = 0; index < MaximumShadowCascades; index++)
            {
                var fraction = (index + 1) / (float)MaximumShadowCascades;
                var extent = far * fraction * fraction;
                if (index == 0)
                {
                    extent = MathF.Max(extent, 6f);
                }
                else
                {
                    extent = MathF.Max(extent, extents[index - 1] * 1.5f);
                }
                extents[index] = index == MaximumShadowCascades - 1 ? MathF.Max(far, extent) : MathF.Min(extent, far);
            }
        }

        /// <summary>
        /// Receiver depth bias for one cascade in its stored (window) depth units. The light ortho
        /// projection maps [near, 4 * extent] to window depth [0.5, 1], so a metre is
        /// 1 / (2 * (far - near)). The bias is one cascade texel plus 2 cm; the shader scales it by the
        /// surface slope to the light. (The official pcfShadow adds RenderShadowBias -0.002 * 2 in its
        /// own fitted light depth range, which has no fixed metric size.)
        /// </summary>
        internal static float ShadowCascadeDepthBias(float extent, int mapSize)
        {
            if (extent <= 0f || mapSize <= 0)
            {
                return 0f;
            }

            var texel = extent * 2f / mapSize;
            var depthRange = 2f * (extent * 4f - ShadowCascadeNear);
            return (texel + 0.02f) / depthRange;
        }

        /// <summary>
        /// Radial start of the end-of-range fade in the last cascade, in usable-edge units. The
        /// official sampleDirectionalShadow adds max((z + clip.z) / (clip.z - clip.w) * 2 - 1, 0) in the
        /// last split: the shadow fades to fully lit over the second half of the last split interval.
        /// </summary>
        internal static float ShadowRangeFadeStart(ReadOnlySpan<float> capturedExtents, int cascadeCount)
        {
            if (cascadeCount < 2)
            {
                return 0.5f;
            }

            var last = capturedExtents[cascadeCount - 1];
            var previous = capturedExtents[cascadeCount - 2];
            if (last <= 0f || previous <= 0f || previous >= last)
            {
                return 0.5f;
            }

            return 0.5f * (previous / last + 1f);
        }

        /// <summary>Scale from centred tile coordinates to usable-edge units (1 at the tap-safe border).</summary>
        internal static float ShadowUsableEdgeScale(int mapSize)
        {
            var margin = 2f * ShadowTileMarginTexels / Math.Max(mapSize, 16);
            return 1f / (1f - margin);
        }

        private int EffectiveShadowCascadeCount()
        {
            if (_shadowCascadeCountOverride > 0)
            {
                return _shadowCascadeCountOverride;
            }

            return QualityLevel >= 2 ? 4 : 2;
        }

        /// <summary>World-shader tap mode: 1 = single compare, otherwise the official five taps.</summary>
        private int EffectiveShadowTapMode()
        {
            return _shadowTapCountOverride == 1 ? 1 : 2;
        }

        private bool AnyShadowCascadeDirty(int cascadeCount)
        {
            for (var index = 0; index < cascadeCount; index++)
            {
                if (_shadowCascadeDirty[index] == true || _shadowCascadeCaptured[index] == false)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Cascades usable by the shader: the captured prefix of the active layout.</summary>
        private int CapturedShadowCascadeCount()
        {
            var count = 0;
            var active = Math.Min(_shadowActiveCascadeCount, MaximumShadowCascades);
            while (count < active && _shadowCascadeCaptured[count] == true)
            {
                count++;
            }

            return count;
        }

        /// <summary>
        /// Depth texture state for sampler2DShadow sampling: LINEAR filtering gives the bilinear 2x2
        /// comparison per tap (ANGLE maps it to a D3D11 comparison sampler), LEQUAL compares the
        /// receiver depth against the stored occluder depth.
        /// </summary>
        private static void ConfigureShadowCompareTexture(OpenGlApi api)
        {
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, TextureCompareModeParameter, CompareRefToTexture);
            api.TexParameteri(OpenGlApi.Texture2D, TextureCompareFuncParameter, (int)OpenGlApi.LessOrEqual);
        }

        /// <summary>
        /// Points the world program's shadow samplers at their own units right after linking. Two
        /// samplers of different types (sampler2DShadow vs sampler2D) on one unit make every draw fail
        /// with INVALID_OPERATION, and the uniforms default to unit 0, the base texture's unit, until
        /// the shadow resources set them.
        /// </summary>
        private void InitializeShadowSamplerUnits(OpenGlApi api)
        {
            api.UseProgram(_program);
            var directional = api.GetUniformLocation(_program, "uShadowMapAtlas");
            if (directional >= 0)
            {
                api.Uniform1i(directional, 10);
            }
            var spot = api.GetUniformLocation(_program, "uSpotShadowMap0");
            if (spot >= 0)
            {
                api.Uniform1i(spot, 11);
            }
        }

        /// <summary>
        /// Diagnostics: overrides the directional cascade count (0 = quality default, 2 or 4) for a
        /// GPU/CPU cost A/B. Session-only.
        /// </summary>
        public void SetShadowCascadeCountOverride(int cascadeCount)
        {
            EnsureUiThread();
            var next = cascadeCount <= 0 ? 0 : cascadeCount <= 2 ? 2 : 4;
            if (_shadowCascadeCountOverride == next)
            {
                return;
            }

            _shadowCascadeCountOverride = next;
            _shadowNeedsCapture = true;
            DiagnosticsHub.Record("renderer", "Shadow cascade count override changed.", new
            {
                mode = next,
                effectiveCascades = EffectiveShadowCascadeCount(),
            });
            RequestNextFrameRendering();
        }

        private object DescribeShadowCascades()
        {
            return new
            {
                layout = _shadowActiveCascadeCount,
                cascadeOverride = _shadowCascadeCountOverride,
                captured = CapturedShadowCascadeCount(),
                captures = _shadowCascadeCaptureCount,
                extents = _shadowCascadeCapturedExtent.ToArray(),
                dirty = _shadowCascadeDirty.ToArray(),
                atlasSize = _shadowMapSize * 2,
                tapMode = EffectiveShadowTapMode(),
            };
        }
    }
}
