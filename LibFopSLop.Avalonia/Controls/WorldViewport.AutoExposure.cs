using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// HDR eye adaptation, ported from LLPipeline::generateLuminance/generateExposure and
    /// luminanceF.glsl / exposureF.glsl. A 32x32 luminance target is downsampled to 1x1, an exposure
    /// map (1x1 RGBA16F, ping-ponged for temporal history) blends toward the official dynamic
    /// exposure range, and the post tonemap multiplies RenderExposure by that map.
    /// </summary>
    public sealed partial class WorldViewport
    {
        // The official reduces a 32x32 luminance buffer through a mip chain. ANGLE rejects
        // glGenerateMipmap on RGBA16F (INVALID_OPERATION), so the same centre-60% window is averaged
        // with an 8x8 grid into one 1x1 texel in a single pass; the exposure pass samples that texel.
        // RenderDynamicExposureCoefficient: settings.xml ships 0.5 (Persist 0); the 0.175 in pipeline.cpp:7184 is only
        // the LLCachedControl fallback for a missing key, so the running viewer divides luminance by 0.5.
        private const float AutoExposureCoefficient = 0.5f;
        private const float AutoExposureSpeedError = 0.1f; // RenderDynamicExposureSpeedError
        private const float AutoExposureSpeedTarget = 2f; // RenderDynamicExposureSpeedTarget
        // The dynamic exposure range is [1/sky_hdr_scale, sky_hdr_scale] (pipeline.cpp:7214);
        // sky_hdr_scale is sqrt(gamma) * 2 for probe-ambiance skies and 1 for classic skies, so
        // classic skies get no eye adaptation.
        private float AutoExposureMax => MathF.Max(1f, _environmentSkyHdrScale);
        private float AutoExposureMin => 1f / AutoExposureMax;

        private uint _luminanceFramebuffer;
        private uint _luminanceTexture;
        private uint _exposureFramebuffer;
        private uint _exposureTextureA;
        private uint _exposureTextureB;
        private int _exposureWriteIndex;
        private uint _autoExposureTexture;
        private uint _luminanceProgram;
        private uint _exposureProgram;
        private int _luminanceSceneLocation = -1;
        private int _luminanceDepthLocation = -1;
        private int _luminanceScaleLocation = -1;
        private int _exposureLuminanceLocation = -1;
        private int _exposureHistoryLocation = -1;
        private int _exposureParamsLocation = -1;
        private int _exposureParams2Location = -1;
        private int _exposureDeltaSecondsLocation = -1;
        private int _exposureUseHistoryLocation = -1;
        private bool _autoExposureTargetsUnavailable;
        private bool _autoExposureActive;
        private bool _autoExposureHistoryValid;
        private long _lastAutoExposureTimestamp;

        internal bool AutoExposureActive => _autoExposureActive;

        private long _autoExposureSampleTimestamp;
        private float _autoExposureSampleValue;
        private volatile bool _autoExposureReadbackRequested;

        internal long AutoExposureSampleTimestamp => Interlocked.Read(ref _autoExposureSampleTimestamp);

        /// <summary>
        /// Diagnostics: asks the render thread to read the last 1x1 eye-adaptation value from the GPU.
        /// glReadPixels must run with the OpenGL context current, which is only true on the render
        /// thread; the value lands in <see cref="ReadAutoExposureValue"/> after the next frame.
        /// </summary>
        internal void RequestAutoExposureReadback()
        {
            _autoExposureReadbackRequested = true;
            RequestNextFrameRendering();
        }

        /// <summary>Diagnostics: the most recent on-demand exposure sample (null before the first).</summary>
        internal float? ReadAutoExposureValue()
        {
            return AutoExposureSampleTimestamp == 0 ? null : Volatile.Read(ref _autoExposureSampleValue);
        }

        /// <summary>Render-thread readback of the exposure target; only called when requested.</summary>
        private void SampleAutoExposureValue(OpenGlApi api)
        {
            _autoExposureReadbackRequested = false;
            if (_autoExposureTexture == 0
                || _exposureFramebuffer == 0
                || api.ReadPixels is null
                || api.FramebufferTexture2D is null
                || api.CheckFramebufferStatus is null)
            {
                return;
            }

            api.BindFramebuffer(OpenGlApi.Framebuffer, _exposureFramebuffer);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _autoExposureTexture, 0);
            var status = api.CheckFramebufferStatus(OpenGlApi.Framebuffer);
            if (status != OpenGlApi.FramebufferComplete)
            {
                api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
                return;
            }

            var pointer = Marshal.AllocHGlobal(sizeof(ushort) * 4);
            try
            {
                var raw = new short[4];
                api.ReadPixels(0, 0, 1, 1, OpenGlApi.Rgba, OpenGlApi.HalfFloat, pointer);
                Marshal.Copy(pointer, raw, 0, 4);
                Volatile.Write(ref _autoExposureSampleValue, (float)BitConverter.UInt16BitsToHalf((ushort)raw[0]));
                Interlocked.Exchange(ref _autoExposureSampleTimestamp, Stopwatch.GetTimestamp());
            }
            finally
            {
                Marshal.FreeHGlobal(pointer);
                api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
            }
        }

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetLuminanceShaderSources(GlProfileType profileType)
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
                uniform sampler2D uSceneTexture;
                uniform sampler2D uDepthTexture;
                uniform float uDiffuseLuminanceScale;
                in vec2 vUv;
                out vec4 outputColor;
                float luminance(vec3 color)
                {
                    return dot(vec3(0.2126, 0.7152, 0.0722), max(color, vec3(0.0)));
                }
                void main()
                {
                    // luminanceF.glsl: average the centre 60% of the frame with a downward nudge to
                    // favour the ground over the sky; diffuse surfaces are scaled, the sky is not.
                    float total = 0.0;
                    for (int y = 0; y < 8; y++)
                    {
                        for (int x = 0; x < 8; x++)
                        {
                            vec2 tc = vec2(0.2) + (vec2(float(x), float(y)) + 0.5) * 0.075;
                            tc.y -= 0.1;
                            vec3 color = texture(uSceneTexture, tc).rgb;
                            float depth = texture(uDepthTexture, tc).r;
                            if (depth < 0.9999)
                            {
                                color *= uDiffuseLuminanceScale;
                            }
                            total += luminance(color);
                        }
                    }
                    outputColor = vec4(total / 64.0, 0.0, 0.0, 1.0);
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

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetExposureShaderSources(GlProfileType profileType)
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
                uniform sampler2D uLuminanceTexture;
                uniform sampler2D uPreviousExposure;
                uniform vec4 uExposureParams;
                uniform vec4 uExposureParams2;
                uniform float uDeltaSeconds;
                uniform int uUseHistory;
                in vec2 vUv;
                out vec4 outputColor;
                void main()
                {
                    // exposureF.glsl: L is the 1x1 luminance average; the exposure moves between
                    // exp_max (dark) and exp_min (bright), squared toward the dark end.
                    float l = texture(uLuminanceTexture, vec2(0.5, 0.5)).r;
                    float maxL = max(uExposureParams.x, 0.0001);
                    l = clamp(l, 0.0, maxL) / maxL;
                    l *= l;
                    float value = mix(uExposureParams.z, uExposureParams.y, l);
                    if (uUseHistory != 0)
                    {
                        float previous = texture(uPreviousExposure, vec2(0.5, 0.5)).r;
                        float speed = -log(clamp(uExposureParams.w, 0.001, 0.999))
                            / max(uExposureParams2.w, 0.0001);
                        value = mix(previous, value, 1.0 - exp(-speed * uDeltaSeconds));
                    }
                    outputColor = vec4(value, value, value, uDeltaSeconds);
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

        private bool EnsureAutoExposureTargets(OpenGlApi api)
        {
            if (_luminanceFramebuffer != 0 && _exposureFramebuffer != 0)
            {
                return true;
            }

            if (_autoExposureTargetsUnavailable
                || api.GenFramebuffers is null
                || api.FramebufferTexture2D is null
                || api.CheckFramebufferStatus is null)
            {
                return false;
            }

            api.GenTextures(1, out _luminanceTexture);
            api.BindTexture(OpenGlApi.Texture2D, _luminanceTexture);
            api.TexImage2D(
                OpenGlApi.Texture2D,
                0,
                OpenGlApi.Rgba16F,
                1,
                1,
                0,
                OpenGlApi.Rgba,
                OpenGlApi.HalfFloat,
                IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            api.GenFramebuffers(1, out _luminanceFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _luminanceFramebuffer);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _luminanceTexture, 0);
            var luminanceStatus = api.CheckFramebufferStatus(OpenGlApi.Framebuffer);

            api.GenTextures(1, out _exposureTextureA);
            api.BindTexture(OpenGlApi.Texture2D, _exposureTextureA);
            AllocateExposureTexture(api);
            api.GenTextures(1, out _exposureTextureB);
            api.BindTexture(OpenGlApi.Texture2D, _exposureTextureB);
            AllocateExposureTexture(api);
            api.GenFramebuffers(1, out _exposureFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _exposureFramebuffer);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _exposureTextureA, 0);
            var exposureStatus = api.CheckFramebufferStatus(OpenGlApi.Framebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, 0);

            if (luminanceStatus != OpenGlApi.FramebufferComplete || exposureStatus != OpenGlApi.FramebufferComplete)
            {
                DiagnosticsHub.Record("renderer", "Auto-exposure target unavailable.", new
                {
                    luminanceStatus = $"0x{luminanceStatus:x}",
                    exposureStatus = $"0x{exposureStatus:x}",
                });
                Trace.TraceWarning(
                    $"Auto-exposure disabled: luminance/exposure framebuffer status 0x{luminanceStatus:x}/0x{exposureStatus:x}.");
                DeleteAutoExposureTargets(api);
                _autoExposureTargetsUnavailable = true;
                return false;
            }

            _exposureWriteIndex = 0;
            _autoExposureHistoryValid = false;
            return true;
        }

        private static void AllocateExposureTexture(OpenGlApi api)
        {
            api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba16F, 1, 1, 0, OpenGlApi.Rgba, OpenGlApi.HalfFloat, IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
        }

        private void DeleteAutoExposureTargets(OpenGlApi api)
        {
            if (_luminanceFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _luminanceFramebuffer);
            }

            if (_exposureFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _exposureFramebuffer);
            }

            if (_luminanceTexture != 0)
            {
                api.DeleteTextures(1, ref _luminanceTexture);
            }

            if (_exposureTextureA != 0)
            {
                api.DeleteTextures(1, ref _exposureTextureA);
            }

            if (_exposureTextureB != 0)
            {
                api.DeleteTextures(1, ref _exposureTextureB);
            }

            _luminanceFramebuffer = 0;
            _exposureFramebuffer = 0;
            _luminanceTexture = 0;
            _exposureTextureA = 0;
            _exposureTextureB = 0;
            _autoExposureTexture = 0;
            _autoExposureHistoryValid = false;
        }

        /// <summary>
        /// Runs the luminance reduction and temporal exposure pass for the HDR scene. Returns true when
        /// the post tonemap should sample <c>_autoExposureTexture</c>.
        /// </summary>
        private bool DrawAutoExposure(OpenGlApi api)
        {
            _autoExposureActive = false;
            if (_hdrSceneActive == false
                || _environmentClassicSky == true
                || AutoExposureMax <= 1f
                || _luminanceProgram == 0
                || _exposureProgram == 0
                || _skyVertexArray == 0
                || _sceneColorTexture == 0
                || _sceneDepthTexture == 0)
            {
                return false;
            }

            if (EnsureAutoExposureTargets(api) == false)
            {
                return false;
            }

            // 1. Luminance average into the 1x1 target.
            api.BindFramebuffer(OpenGlApi.Framebuffer, _luminanceFramebuffer);
            api.Viewport(0, 0, 1, 1);
            api.UseProgram(_luminanceProgram);
            api.BindVertexArray(_skyVertexArray);
            api.Disable(OpenGlApi.DepthTest);
            SetCullFace(api, false);
            api.Disable(OpenGlApi.Blend);
            api.DepthMask(false);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, _sceneColorTexture);
            api.Uniform1i(_luminanceSceneLocation, 0);
            api.ActiveTexture(OpenGlApi.Texture0 + 1);
            api.BindTexture(OpenGlApi.Texture2D, _sceneDepthTexture);
            api.Uniform1i(_luminanceDepthLocation, 1);
            api.Uniform1f(_luminanceScaleLocation, 0.5f);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);

            // 2. The exposure pass samples the 1x1 luminance texel directly; no mip chain is needed.
            var writeTexture = _exposureWriteIndex == 0 ? _exposureTextureA : _exposureTextureB;
            var readTexture = _exposureWriteIndex == 0 ? _exposureTextureB : _exposureTextureA;
            api.BindFramebuffer(OpenGlApi.Framebuffer, _exposureFramebuffer);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, writeTexture, 0);
            var status = api.CheckFramebufferStatus!(OpenGlApi.Framebuffer);
            if (status != OpenGlApi.FramebufferComplete)
            {
                api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
                return false;
            }

            var now = Stopwatch.GetTimestamp();
            var deltaSeconds = _lastAutoExposureTimestamp == 0
                ? 1f / 60f
                : (float)Stopwatch.GetElapsedTime(_lastAutoExposureTimestamp, now).TotalSeconds;
            _lastAutoExposureTimestamp = now;
            deltaSeconds = Math.Clamp(deltaSeconds, 1f / 240f, 0.2f);

            api.Viewport(0, 0, 1, 1);
            api.UseProgram(_exposureProgram);
            api.BindVertexArray(_skyVertexArray);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, _luminanceTexture);
            api.Uniform1i(_exposureLuminanceLocation, 0);
            api.ActiveTexture(OpenGlApi.Texture0 + 1);
            api.BindTexture(OpenGlApi.Texture2D, readTexture);
            api.Uniform1i(_exposureHistoryLocation, 1);
            api.Uniform4f(_exposureParamsLocation, AutoExposureCoefficient, AutoExposureMin, AutoExposureMax, AutoExposureSpeedError);
            api.Uniform4f(_exposureParams2Location, 1f, AutoExposureMin, AutoExposureMax, AutoExposureSpeedTarget);
            api.Uniform1f(_exposureDeltaSecondsLocation, deltaSeconds);
            api.Uniform1i(_exposureUseHistoryLocation, _autoExposureHistoryValid ? 1 : 0);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);

            _autoExposureTexture = writeTexture;
            _exposureWriteIndex ^= 1;
            _autoExposureHistoryValid = true;
            _autoExposureActive = true;
            if (_autoExposureReadbackRequested)
            {
                SampleAutoExposureValue(api);
            }

            return true;
        }
    }
}
