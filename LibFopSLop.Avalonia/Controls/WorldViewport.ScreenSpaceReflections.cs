using System.Diagnostics;
using System.Numerics;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Screen-space reflections, ported from the official <c>RenderScreenSpaceReflections</c> path
    /// (<c>LLPipeline::copyScreenSpaceReflections</c>, <c>bindReflectionProbes</c> and class3
    /// <c>screenSpaceReflUtil.glsl</c>). Like upstream, the march reads the <em>previous</em> frame: after the
    /// scene pass the finished HDR colour and its depth are copied into one RGBA16F texture (rgb = scene colour,
    /// a = linear view depth), and the next frame's world shader reprojects its reflection rays into it with the
    /// previous view-projection. Off by default (the official default is false); needs the HDR scene target.
    /// </summary>
    public sealed partial class WorldViewport
    {
        // settings.xml RenderScreenSpaceReflection* defaults.
        internal const int OfficialSsrIterations = 25;
        internal const float OfficialSsrRayStep = 0.1f;
        internal const float OfficialSsrDistanceBias = 0.015f;
        internal const float OfficialSsrDepthRejectBias = 0.001f;
        internal const float OfficialSsrAdaptiveStepMultiplier = 1.6f;
        internal const int OfficialSsrGlossySamples = 4;
        private const int SsrTextureUnit = 13;

        private bool _ssrEnabled;
        private bool _ssrOcclusionGuard = true;
        private uint _ssrCopyProgram;
        private int _ssrCopySceneLocation = -1;
        private int _ssrCopyDepthLocation = -1;
        private int _ssrCopyNearFarLocation = -1;
        private uint _ssrFramebuffer;
        private uint _ssrTexture;
        private int _ssrWidth;
        private int _ssrHeight;
        private bool _ssrTargetUnavailable;
        private bool _ssrCaptured;
        private Matrix4x4 _ssrPreviousViewProjection = Matrix4x4.Identity;
        private long _ssrCopies;
        private float _ssrLastCopyMilliseconds;
        private string _ssrState = "disabled";

        private int _ssrEnabledLocation = -1;
        private int _ssrSceneTextureLocation = -1;
        private int _ssrPreviousViewProjectionLocation = -1;
        private int _ssrParamsLocation = -1;
        private int _ssrParams2Location = -1;
        private int _ssrScreenSizeLocation = -1;
        private int _ssrCameraForwardLocation = -1;

        /// <summary>Preference / diagnostics setter for screen-space reflections.</summary>
        public void SetScreenSpaceReflectionsEnabled(bool enabled)
        {
            EnsureUiThread();
            if (_ssrEnabled == enabled)
            {
                return;
            }

            _ssrEnabled = enabled;
            _ssrCaptured = false;
            _ssrTargetUnavailable = false;
            DiagnosticsHub.Record("renderer", "Screen-space reflections toggled.", new { enabled });
            RequestNextFrameRendering();
        }

        internal bool ScreenSpaceReflectionsEnabled => _ssrEnabled;

        /// <summary>Diagnostics A/B: skip rays for fragments the previous frame showed occluded (default on).</summary>
        public void SetScreenSpaceReflectionOcclusionGuard(bool enabled)
        {
            EnsureUiThread();
            _ssrOcclusionGuard = enabled;
            RequestNextFrameRendering();
        }

        private object DescribeScreenSpaceReflections() => new
        {
            enabled = _ssrEnabled,
            occlusionGuard = _ssrOcclusionGuard,
            state = _ssrState,
            captured = _ssrCaptured,
            copies = Interlocked.Read(ref _ssrCopies),
            lastCopyMs = Math.Round(_ssrLastCopyMilliseconds, 3),
            width = _ssrWidth,
            height = _ssrHeight,
            iterations = OfficialSsrIterations,
            glossySamples = OfficialSsrGlossySamples,
        };

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetSsrCopyShaderSources(GlProfileType profileType)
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
                uniform vec2 uNearFar;
                in vec2 vUv;
                out vec4 outputColor;
                void main()
                {
                    // copyScreenSpaceReflections: scene colour plus depth. The depth is stored linearised
                    // (view distance along -z) so the march compares it with the reprojected clip w.
                    vec3 color = texture(uSceneTexture, vUv).rgb;
                    float depth = texture(uDepthTexture, vUv).r;
                    float ndc = depth * 2.0 - 1.0;
                    float nearPlane = uNearFar.x;
                    float farPlane = uNearFar.y;
                    float linearDepth = (2.0 * nearPlane * farPlane) / max(farPlane + nearPlane - ndc * (farPlane - nearPlane), 1.0e-6);
                    outputColor = vec4(color, linearDepth);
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

        private void CreateSsrCopyProgram(OpenGlApi api, GlProfileType profileType, List<string> shaderErrors)
        {
            foreach (var shaderSources in GetSsrCopyShaderSources(profileType))
            {
                try
                {
                    _ssrCopyProgram = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }

            if (_ssrCopyProgram == 0)
            {
                Trace.TraceWarning($"Screen-space reflection copy shader unavailable. {string.Join(" | ", shaderErrors)}");
                return;
            }

            _ssrCopySceneLocation = api.GetUniformLocation(_ssrCopyProgram, "uSceneTexture");
            _ssrCopyDepthLocation = api.GetUniformLocation(_ssrCopyProgram, "uDepthTexture");
            _ssrCopyNearFarLocation = api.GetUniformLocation(_ssrCopyProgram, "uNearFar");
        }

        private void LoadSsrUniformLocations(OpenGlApi api)
        {
            _ssrEnabledLocation = api.GetUniformLocation(_program, "uSsrEnabled");
            _ssrSceneTextureLocation = api.GetUniformLocation(_program, "uSsrSceneTexture");
            _ssrPreviousViewProjectionLocation = api.GetUniformLocation(_program, "uSsrPreviousViewProjection");
            _ssrParamsLocation = api.GetUniformLocation(_program, "uSsrParams");
            _ssrParams2Location = api.GetUniformLocation(_program, "uSsrParams2");
            _ssrScreenSizeLocation = api.GetUniformLocation(_program, "uSsrScreenSize");
            _ssrCameraForwardLocation = api.GetUniformLocation(_program, "uSsrCameraForward");
        }

        /// <summary>
        /// Main-pass uniforms. SSR stays off for every other use of the world program (probe/mirror/water
        /// captures and impostor bakes run before this, overlays after <see cref="DisableScreenSpaceReflections"/>),
        /// matching the official <c>!gCubeSnapshot</c> gate.
        /// </summary>
        private void SetScreenSpaceReflectionUniforms(OpenGlApi api, int width, int height, Vector3 cameraForward)
        {
            var active = _ssrEnabled
                && _ssrCaptured
                && _ssrTexture != 0
                && _ssrWidth == width
                && _ssrHeight == height
                && QualityLevel > 0;
            if (active == false)
            {
                api.Uniform1i(_ssrEnabledLocation, 0);
                return;
            }

            api.ActiveTexture(OpenGlApi.Texture0 + SsrTextureUnit);
            api.BindTexture(OpenGlApi.Texture2D, _ssrTexture);
            api.Uniform1i(_ssrSceneTextureLocation, SsrTextureUnit);
            api.UniformMatrix4fv(_ssrPreviousViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(_ssrPreviousViewProjection));
            api.Uniform4f(_ssrParamsLocation, OfficialSsrIterations, OfficialSsrRayStep, OfficialSsrDistanceBias, OfficialSsrDepthRejectBias);
            api.Uniform4f(_ssrParams2Location, OfficialSsrGlossySamples, OfficialSsrAdaptiveStepMultiplier, _ssrOcclusionGuard ? 1f : 0f, 0f);
            api.Uniform2f(_ssrScreenSizeLocation, width, height);
            var forward = cameraForward.LengthSquared() > 1e-8f ? Vector3.Normalize(cameraForward) : Vector3.UnitX;
            api.Uniform3f(_ssrCameraForwardLocation, forward.X, forward.Y, forward.Z);
            api.Uniform1i(_ssrEnabledLocation, 1);
            api.ActiveTexture(OpenGlApi.Texture0);
            _activeMaterialTextureUnit = -1;
        }

        private void DisableScreenSpaceReflections(OpenGlApi api)
        {
            api.UseProgram(_program);
            api.Uniform1i(_ssrEnabledLocation, 0);
        }

        /// <summary>
        /// copyScreenSpaceReflections: runs on the finished HDR scene (after the transparent pass, before the
        /// tone map) and keeps this frame's view-projection for next frame's reprojection.
        /// </summary>
        private void CaptureScreenSpaceReflectionSource(OpenGlApi api, int width, int height)
        {
            if (_ssrEnabled == false)
            {
                _ssrState = "disabled";
                _ssrCaptured = false;
                return;
            }

            if (_hdrSceneActive == false || _sceneDepthTexture == 0 || _ssrCopyProgram == 0 || QualityLevel <= 0)
            {
                _ssrState = _hdrSceneActive == false ? "needs-hdr-scene" : QualityLevel <= 0 ? "low-quality" : "unavailable";
                _ssrCaptured = false;
                return;
            }

            if (EnsureSsrTarget(api, width, height) == false)
            {
                _ssrState = "target-unavailable";
                _ssrCaptured = false;
                return;
            }

            var started = Stopwatch.GetTimestamp();
            api.BindFramebuffer(OpenGlApi.Framebuffer, _ssrFramebuffer);
            api.Viewport(0, 0, width, height);
            api.Disable(OpenGlApi.DepthTest);
            api.Disable(OpenGlApi.Blend);
            api.DepthMask(false);
            api.UseProgram(_ssrCopyProgram);
            api.BindVertexArray(_skyVertexArray);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, _sceneColorTexture);
            api.Uniform1i(_ssrCopySceneLocation, 0);
            api.ActiveTexture(OpenGlApi.Texture0 + 1);
            api.BindTexture(OpenGlApi.Texture2D, _sceneDepthTexture);
            api.Uniform1i(_ssrCopyDepthLocation, 1);
            api.Uniform2f(_ssrCopyNearFarLocation, 0.1f, WorldSkyline.FarPlane(_lastDrawDistance));
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
            api.BindTexture(OpenGlApi.Texture2D, 0);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.DepthMask(true);
            InvalidateMaterialTextureBindings();
            _ssrPreviousViewProjection = _renderedViewProjection ?? Matrix4x4.Identity;
            _ssrCaptured = _renderedViewProjection.HasValue;
            _ssrState = "active";
            Interlocked.Increment(ref _ssrCopies);
            _ssrLastCopyMilliseconds = (float)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }

        private bool EnsureSsrTarget(OpenGlApi api, int width, int height)
        {
            if (_ssrFramebuffer != 0 && _ssrWidth == width && _ssrHeight == height)
            {
                return true;
            }

            if (_ssrTargetUnavailable
                || api.GenFramebuffers is null
                || api.FramebufferTexture2D is null
                || api.CheckFramebufferStatus is null)
            {
                return false;
            }

            DeleteSsrTarget(api);
            api.GenTextures(1, out _ssrTexture);
            api.BindTexture(OpenGlApi.Texture2D, _ssrTexture);
            // RGBA16F needs HALF_FLOAT even with a null data pointer on ANGLE/D3D11 (see CreateSceneTarget).
            api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba16F, width, height, 0, OpenGlApi.Rgba, OpenGlApi.HalfFloat, IntPtr.Zero);
            // Point sampling: the alpha channel is depth, which must not be filtered across edges.
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            api.GenFramebuffers(1, out _ssrFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _ssrFramebuffer);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _ssrTexture, 0);
            var status = api.CheckFramebufferStatus(OpenGlApi.Framebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
            if (status != OpenGlApi.FramebufferComplete)
            {
                DiagnosticsHub.Record("renderer", "Screen-space reflection target unsupported.", new { status = $"0x{status:X}" });
                DeleteSsrTarget(api);
                _ssrTargetUnavailable = true;
                return false;
            }

            _ssrWidth = width;
            _ssrHeight = height;
            _ssrCaptured = false;
            return true;
        }

        private void DeleteSsrTarget(OpenGlApi api)
        {
            if (_ssrFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _ssrFramebuffer);
            }

            if (_ssrTexture != 0)
            {
                api.DeleteTextures(1, ref _ssrTexture);
            }

            _ssrFramebuffer = 0;
            _ssrTexture = 0;
            _ssrWidth = 0;
            _ssrHeight = 0;
            _ssrCaptured = false;
        }

        private void DeleteSsrResources(OpenGlApi api)
        {
            DeleteSsrTarget(api);
            if (_ssrCopyProgram != 0)
            {
                api.DeleteProgram(_ssrCopyProgram);
                _ssrCopyProgram = 0;
            }
        }

        private void ResetSsrHandles()
        {
            _ssrCopyProgram = 0;
            _ssrFramebuffer = 0;
            _ssrTexture = 0;
            _ssrWidth = 0;
            _ssrHeight = 0;
            _ssrCaptured = false;
            _ssrTargetUnavailable = false;
        }
    }
}
