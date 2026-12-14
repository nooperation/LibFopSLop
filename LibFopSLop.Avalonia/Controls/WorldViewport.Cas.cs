using System.Diagnostics;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Contrast Adaptive Sharpening, ported from the official post chain
    /// (<c>LLPipeline::applyCAS</c> and <c>CASF.glsl</c>, <c>RenderCASSharpness</c> default 0.4).
    /// In the HDR path the official tone-map pass writes tone-mapped linear colour without the sRGB
    /// encode; CAS sharpens a 3x3 neighbourhood with per-channel AMD FidelityFX weights and then
    /// applies <c>linear_to_srgb</c>. The pass runs only when the HDR scene target is active, which
    /// matches the official pipeline (the LDR path uses <c>gammaCorrect</c> and never CAS).
    /// </summary>
    public sealed partial class WorldViewport
    {
        // RenderCASSharpness default (pipeline.cpp:7479). Off by default here so the stored render
        // regression baselines keep their current look; enabling it is an explicit A/B.
        internal const float OfficialCasSharpness = 0.4f;

        private uint _casProgram;
        private uint _casFramebuffer;
        private uint _casTexture;
        private int _casWidth;
        private int _casHeight;
        private int _casSceneLocation = -1;
        private int _casTexelSizeLocation = -1;
        private int _casSharpnessLocation = -1;
        private float _casSharpness;
        private bool _casActive;
        private bool _casTargetUnavailable;

        internal bool CasActive => _casActive;

        /// <summary>
        /// AMD FidelityFX contrast-adaptive sharpening strength in [0, 1]; 0 disables the pass. The
        /// official RenderCASSharpness default is 0.4. Only effective with the HDR tone-map path.
        /// </summary>
        public void SetCasSharpness(float sharpness)
        {
            EnsureUiThread();
            var next = Math.Clamp(sharpness, 0f, 1f);
            if (Math.Abs(_casSharpness - next) < 0.0001f)
            {
                return;
            }

            _casSharpness = next;
            _casTargetUnavailable = false;
            DiagnosticsHub.Record("renderer", "CAS sharpness changed.", new { sharpness = next });
            RequestNextFrameRendering();
        }

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetCasShaderSources(GlProfileType profileType)
        {
            var modernVertex = """
                in vec2 aPosition;
                out vec2 vUv;
                void main()
                {
                    vUv = aPosition * 0.5 + 0.5;
                    gl_Position = vec4(aPosition, 0.0, 1.0);
                }
                """;
            var modernFragmentBody = """
                uniform sampler2D uCasTexture;
                uniform vec2 uCasTexelSize;
                uniform float uCasSharpness;
                in vec2 vUv;
                out vec4 outputColor;
                vec3 srgbEncode(vec3 color)
                {
                    // srgbF.glsl linear_to_srgb, applied by CASF.glsl itself in the official chain.
                    color = clamp(color, vec3(0.0), vec3(1.0));
                    vec3 highRange = 1.055 * pow(color, vec3(0.41666)) - 0.055;
                    return mix(color * 12.92, highRange, step(vec3(0.0031308), color));
                }
                vec3 casLoad(vec2 offset)
                {
                    // Point-sampled texel centre; the CAS target is allocated with NEAREST filtering.
                    return texture(uCasTexture, vUv + offset * uCasTexelSize).rgb;
                }
                float min3(float x, float y, float z)
                {
                    return min(x, min(y, z));
                }
                float max3(float x, float y, float z)
                {
                    return max(x, max(y, z));
                }
                void main()
                {
                    // CASF.glsl non-scaling path (noScaling=true) with CAS_BETTER_DIAGONALS and the
                    // per-channel CAS_SLOW weights the official shader compiles with.
                    vec3 a = casLoad(vec2(-1.0, -1.0));
                    vec3 b = casLoad(vec2(0.0, -1.0));
                    vec3 c = casLoad(vec2(1.0, -1.0));
                    vec3 d = casLoad(vec2(-1.0, 0.0));
                    vec3 e = casLoad(vec2(0.0, 0.0));
                    vec3 f = casLoad(vec2(1.0, 0.0));
                    vec3 g = casLoad(vec2(-1.0, 1.0));
                    vec3 h = casLoad(vec2(0.0, 1.0));
                    vec3 i = casLoad(vec2(1.0, 1.0));
                    // Soft min and max, 2x scaled like the reference (the extra 0.5 factors cancel).
                    float mnR = min3(min3(d.r, e.r, f.r), b.r, h.r);
                    float mnG = min3(min3(d.g, e.g, f.g), b.g, h.g);
                    float mnB = min3(min3(d.b, e.b, f.b), b.b, h.b);
                    mnR += min3(min3(mnR, a.r, c.r), g.r, i.r);
                    mnG += min3(min3(mnG, a.g, c.g), g.g, i.g);
                    mnB += min3(min3(mnB, a.b, c.b), g.b, i.b);
                    float mxR = max3(max3(d.r, e.r, f.r), b.r, h.r);
                    float mxG = max3(max3(d.g, e.g, f.g), b.g, h.g);
                    float mxB = max3(max3(d.b, e.b, f.b), b.b, h.b);
                    mxR += max3(max3(mxR, a.r, c.r), g.r, i.r);
                    mxG += max3(max3(mxG, a.g, c.g), g.g, i.g);
                    mxB += max3(max3(mxB, a.b, c.b), g.b, i.b);
                    // Smooth minimum distance to the signal limit divided by the smooth max. The
                    // reference relies on an approximate reciprocal that keeps 0 * rcp finite for
                    // black pixels; guard the exact reciprocal the same way.
                    float rcpMR = mxR > 0.0 ? 1.0 / mxR : 0.0;
                    float rcpMG = mxG > 0.0 ? 1.0 / mxG : 0.0;
                    float rcpMB = mxB > 0.0 ? 1.0 / mxB : 0.0;
                    float ampR = sqrt(clamp(min(mnR, 2.0 - mxR) * rcpMR, 0.0, 1.0));
                    float ampG = sqrt(clamp(min(mnG, 2.0 - mxG) * rcpMG, 0.0, 1.0));
                    float ampB = sqrt(clamp(min(mnB, 2.0 - mxB) * rcpMB, 0.0, 1.0));
                    // CasSetup: sharp = -1 / mix(8, 5, sat(sharpness)); peak is that negative weight.
                    float peak = -1.0 / mix(8.0, 5.0, clamp(uCasSharpness, 0.0, 1.0));
                    float wR = ampR * peak;
                    float wG = ampG * peak;
                    float wB = ampB * peak;
                    //  0 w 0
                    //  w 1 w
                    //  0 w 0
                    float pixR = clamp((b.r * wR + d.r * wR + f.r * wR + h.r * wR + e.r) / (1.0 + 4.0 * wR), 0.0, 1.0);
                    float pixG = clamp((b.g * wG + d.g * wG + f.g * wG + h.g * wG + e.g) / (1.0 + 4.0 * wG), 0.0, 1.0);
                    float pixB = clamp((b.b * wB + d.b * wB + f.b * wB + h.b * wB + e.b) / (1.0 + 4.0 * wB), 0.0, 1.0);
                    outputColor = vec4(srgbEncode(vec3(pixR, pixG, pixB)), 1.0);
                }
                """;
            var compatibilityVertex = modernVertex
                .Replace("in vec2", "attribute vec2", StringComparison.Ordinal)
                .Replace("out vec2", "varying vec2", StringComparison.Ordinal);
            var compatibilityFragment = modernFragmentBody
                .Replace("in vec2", "varying vec2", StringComparison.Ordinal)
                .Replace("out vec4 outputColor;\n", string.Empty, StringComparison.Ordinal)
                .Replace("texture(", "texture2D(", StringComparison.Ordinal)
                .Replace("outputColor", "gl_FragColor", StringComparison.Ordinal);
            return BuildPostShaderVariants(profileType, modernVertex, modernFragmentBody, compatibilityVertex, compatibilityFragment);
        }

        /// <summary>
        /// Returns true when the post pass must render tone-mapped linear colour into
        /// <c>_casFramebuffer</c> instead of encoding sRGB into the window framebuffer.
        /// </summary>
        private bool BeginCas(OpenGlApi api, int width, int height)
        {
            _casActive = false;
            if (_hdrSceneActive == false || _casSharpness <= 0f || _casProgram == 0)
            {
                return false;
            }

            if (EnsureCasTarget(api, width, height) == false)
            {
                return false;
            }

            _casActive = true;
            return true;
        }

        private bool EnsureCasTarget(OpenGlApi api, int width, int height)
        {
            if (_casFramebuffer != 0 && _casWidth == width && _casHeight == height)
            {
                return true;
            }

            if (_casTargetUnavailable
                || api.GenFramebuffers is null
                || api.FramebufferTexture2D is null
                || api.CheckFramebufferStatus is null)
            {
                return false;
            }

            DeleteCasTarget(api);
            // The official uses RenderHighPrecisionPostProcess: RGBA16F when available, RGBA8
            // otherwise. Tone-mapped linear values band badly in 8 bits, so prefer half float.
            if (CreateCasTarget(api, width, height, OpenGlApi.Rgba16F) == false
                && CreateCasTarget(api, width, height, OpenGlApi.Rgba) == false)
            {
                DeleteCasTarget(api);
                _casTargetUnavailable = true;
                DiagnosticsHub.Record("renderer", "CAS target unavailable; sharpening disabled.", new { width, height });
                Trace.TraceWarning("Contrast-adaptive sharpening disabled: post target unavailable.");
                return false;
            }

            _casWidth = width;
            _casHeight = height;
            return true;
        }

        private bool CreateCasTarget(OpenGlApi api, int width, int height, int internalFormat)
        {
            if (api.GenFramebuffers is null || api.FramebufferTexture2D is null || api.CheckFramebufferStatus is null)
            {
                return false;
            }

            api.GenTextures(1, out _casTexture);
            api.BindTexture(OpenGlApi.Texture2D, _casTexture);
            // RGBA16F needs HALF_FLOAT even with a null data pointer on ANGLE/D3D11 (see CreateSceneTarget).
            var type = internalFormat == OpenGlApi.Rgba16F ? OpenGlApi.HalfFloat : OpenGlApi.UnsignedByte;
            api.TexImage2D(OpenGlApi.Texture2D, 0, internalFormat, width, height, 0, OpenGlApi.Rgba, type, IntPtr.Zero);
            // CAS samples exact texel centres, matching the official TFO_POINT binding.
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            api.GenFramebuffers(1, out _casFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _casFramebuffer);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _casTexture, 0);
            var status = api.CheckFramebufferStatus(OpenGlApi.Framebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
            if (status == OpenGlApi.FramebufferComplete)
            {
                return true;
            }

            DiagnosticsHub.Record("renderer", "CAS target format unsupported.", new
            {
                format = $"0x{internalFormat:X}",
                status = $"0x{status:X}",
            });
            DeleteCasTarget(api);
            return false;
        }

        private void DeleteCasTarget(OpenGlApi api)
        {
            if (_casFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _casFramebuffer);
            }
            if (_casTexture != 0)
            {
                api.DeleteTextures(1, ref _casTexture);
            }

            _casFramebuffer = 0;
            _casTexture = 0;
            _casWidth = 0;
            _casHeight = 0;
        }

        private void DrawCasPass(OpenGlApi api, int framebuffer, int width, int height)
        {
            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, width, height);
            api.UseProgram(_casProgram);
            api.BindVertexArray(_skyVertexArray);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, _casTexture);
            api.Uniform1i(_casSceneLocation, 0);
            api.Uniform2f(_casTexelSizeLocation, 1f / Math.Max(1, width), 1f / Math.Max(1, height));
            api.Uniform1f(_casSharpnessLocation, _casSharpness);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
            api.ActiveTexture(OpenGlApi.Texture0);
        }
    }
}
