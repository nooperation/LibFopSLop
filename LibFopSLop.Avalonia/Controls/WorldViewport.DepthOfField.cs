using System.Diagnostics;
using System.Numerics;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Depth of field, ported from the official post chain (<c>LLPipeline::renderDoF</c> and the
    /// <c>deferred/cofF.glsl</c>, <c>postDeferredF.glsl</c> and <c>dofCombineF.glsl</c> passes).
    /// The CoC pass reconstructs view-space depth through the inverse scene projection, converts the
    /// camera's circle of confusion to screen pixels with the official
    /// <c>focal_length² / (f-number · (subject - focal_length))</c> model, and stores it in alpha. A
    /// circular bokeh blur then samples the CoF image at up to CameraMaxCoF pixels, and the combine
    /// pass mixes the sharp and blurred images by CoC. The official order is tone map → DoF → FXAA/
    /// SMAA; this port preserves it by feeding the DoF result into the standalone FXAA or SMAA pass
    /// when either is active. Disabled by default (official RenderDepthOfField default 0).
    /// </summary>
    public sealed partial class WorldViewport
    {
        private bool _depthOfFieldEnabled;
        private bool _dofUnavailable;
        private bool _dofDebug;
        // Auto-focus follows the camera focus point every frame; a pinned focus (diagnostics) keeps
        // the requested subject distance for reproducible captures.
        private bool _dofAutoFocus = true;
        private float _dofSubjectDistance = 16f;
        private bool _dofSubjectInitialized;
        private int _dofFNumber = 9;
        private int _dofFocalLength = 50;
        private float _dofMaxCof = 10f;
        private float _dofResScale = 0.7f;
        private uint _dofCofProgram;
        private uint _dofBlurProgram;
        private uint _dofCombineProgram;
        private uint _dofInputFramebuffer;
        private uint _dofInputTexture;
        private uint _dofCofFramebuffer;
        private uint _dofCofTexture;
        private uint _dofBlurFramebuffer;
        private uint _dofBlurTexture;
        private uint _dofResultFramebuffer;
        private uint _dofResultTexture;
        private uint _fxaaProgram;
        private int _fxaaSourceLocation = -1;
        private int _fxaaTexelSizeLocation = -1;
        private int _dofWidth;
        private int _dofHeight;
        private int _dofBlurWidth;
        private int _dofBlurHeight;
        private int _dofCofDiffuseLocation = -1;
        private int _dofCofDepthLocation = -1;
        private int _dofCofInverseProjectionLocation = -1;
        private int _dofCofScreenResolutionLocation = -1;
        private int _dofCofFocalDistanceLocation = -1;
        private int _dofCofBlurConstantLocation = -1;
        private int _dofCofTanPixelAngleLocation = -1;
        private int _dofCofMagnificationLocation = -1;
        private int _dofCofMaxCofLocation = -1;
        private int _dofBlurDiffuseLocation = -1;
        private int _dofBlurScreenResolutionLocation = -1;
        private int _dofBlurMaxCofLocation = -1;
        private int _dofCombineBlurLocation = -1;
        private int _dofCombineCocLocation = -1;
        private int _dofCombineScreenResolutionLocation = -1;
        private int _dofCombineMaxCofLocation = -1;
        private int _dofCombineResScaleLocation = -1;
        private int _dofCombineDebugLocation = -1;
        private long _dofFrames;
        private long _dofLastMilliseconds;

        /// <summary>Diagnostics A/B and preference setter for depth of field.</summary>
        public void SetDepthOfFieldEnabled(bool enabled)
        {
            EnsureUiThread();
            if (_depthOfFieldEnabled == enabled)
            {
                return;
            }

            _depthOfFieldEnabled = enabled;
            DiagnosticsHub.Record("renderer", "Depth of field toggled.", new { enabled });
            RequestNextFrameRendering();
        }

        /// <summary>Diagnostics: shows the circle-of-confusion map instead of the shaded frame.</summary>
        public void SetDepthOfFieldDebug(bool enabled)
        {
            EnsureUiThread();
            _dofDebug = enabled;
            RequestNextFrameRendering();
        }

        /// <summary>Diagnostics: overrides the focus distance (metres) instead of the camera focus.</summary>
        public void SetDepthOfFieldFocus(float distance)
        {
            EnsureUiThread();
            if (float.IsFinite(distance) == false || distance <= 0.05f)
            {
                return;
            }

            _dofSubjectDistance = distance;
            _dofSubjectTargetDistance = distance;
            _dofSubjectInitialized = true;
            DiagnosticsHub.Record("renderer", "Depth of field focus set.", new { distance });
            RequestNextFrameRendering();
        }

        /// <summary>Diagnostics: true follows the camera focus, false keeps a pinned distance.</summary>
        public void SetDepthOfFieldAutoFocus(bool enabled)
        {
            EnsureUiThread();
            if (_dofAutoFocus == enabled)
            {
                return;
            }

            _dofAutoFocus = enabled;
            DiagnosticsHub.Record("renderer", "Depth of field autofocus changed.", new { enabled });
            RequestNextFrameRendering();
        }

        /// <summary>Diagnostics: lens parameters (f-number, focal length mm, max CoC px, blur scale).</summary>
        public void SetDepthOfFieldLens(int fNumber, int focalLength, float maxCof, float resScale)
        {
            EnsureUiThread();
            if (fNumber > 0)
            {
                _dofFNumber = Math.Clamp(fNumber, 1, 64);
            }
            if (focalLength > 0)
            {
                _dofFocalLength = Math.Clamp(focalLength, 5, 500);
            }
            var cof = maxCof > 0 ? Math.Clamp(maxCof, 0.5f, 40f) : _dofMaxCof;
            var scale = resScale > 0 ? Math.Clamp(resScale, 0.25f, 1f) : _dofResScale;
            var changed = cof != _dofMaxCof || scale != _dofResScale;
            _dofMaxCof = cof;
            _dofResScale = scale;
            if (changed)
            {
                // Force EnsureDofResources to rebuild on the render thread, where the GL handles can
                // be deleted safely (this setter may run from the diagnostics/UI thread).
                _dofWidth = 0;
                _dofHeight = 0;
                _dofBlurWidth = 0;
                _dofBlurHeight = 0;
            }

            RequestNextFrameRendering();
        }

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetDofCofShaderSources(GlProfileType profileType)
        {
            var modernVertex = FullscreenVertexShader();
            var modernFragmentBody = """
                uniform sampler2D uDiffuseTexture;
                uniform sampler2D uDepthTexture;
                uniform mat4 uInverseProjection;
                uniform vec2 uScreenResolution;
                uniform float uFocalDistance;
                uniform float uBlurConstant;
                uniform float uTanPixelAngle;
                uniform float uMagnification;
                uniform float uMaxCof;
                in vec2 vUv;
                out vec4 outputColor;
                float calcCoc(float depth)
                {
                    float sc = (depth - uFocalDistance) / -depth * uBlurConstant;
                    sc /= uMagnification;
                    float pixelLength = uTanPixelAngle * -uFocalDistance;
                    sc /= pixelLength;
                    sc *= 1.414;
                    return sc;
                }
                void main()
                {
                    float z = texture(uDepthTexture, vUv).r * 2.0 - 1.0;
                    vec4 projected = uInverseProjection * vec4(0.0, 0.0, z, 1.0);
                    float depth = projected.z / projected.w;
                    vec4 diffuse = texture(uDiffuseTexture, vUv);
                    float sc = clamp(calcCoc(depth), -uMaxCof, uMaxCof);
                    outputColor = vec4(diffuse.rgb, sc / uMaxCof * 0.5 + 0.5);
                }
                """;
            return BuildDofVariants(profileType, modernFragmentBody);
        }

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetDofBlurShaderSources(GlProfileType profileType)
        {
            var modernFragmentBody = """
                uniform sampler2D uDiffuseTexture;
                uniform vec2 uScreenResolution;
                uniform float uMaxCof;
                in vec2 vUv;
                out vec4 outputColor;
                void dofSample(inout vec4 diff, inout float w, float minSc, vec2 tc)
                {
                    vec4 sampleValue = texture(uDiffuseTexture, tc);
                    float sc = abs(sampleValue.a * 2.0 - 1.0) * uMaxCof;
                    if (sc > minSc)
                    {
                        float weight = 0.25 + sampleValue.r + sampleValue.g + sampleValue.b;
                        diff += weight * sampleValue;
                        w += weight;
                    }
                }
                void dofSampleNear(inout vec4 diff, inout float w, float minSc, vec2 tc)
                {
                    vec4 sampleValue = texture(uDiffuseTexture, tc);
                    float weight = 0.25 + sampleValue.r + sampleValue.g + sampleValue.b;
                    diff += weight * sampleValue;
                    w += weight;
                }
                void main()
                {
                    vec4 diff = texture(uDiffuseTexture, vUv);
                    float sc = (diff.a * 2.0 - 1.0) * uMaxCof;
                    float w = 1.0;
                    const float pi = 3.14159265358979323846264;
                    if (sc > 0.5)
                    {
                        while (sc > 0.5)
                        {
                            int iterations = int(max(1.0, sc * 3.7));
                            for (int index = 0; index < iterations; index++)
                            {
                                float angle = sc + float(index) * 2.0 * pi / float(iterations);
                                vec2 offset = vec2(sin(angle), cos(angle)) * sc / uScreenResolution;
                                dofSampleNear(diff, w, sc, vUv + offset);
                            }
                            sc -= 1.0;
                        }
                    }
                    else if (sc < -0.5)
                    {
                        sc = abs(sc);
                        while (sc > 0.5)
                        {
                            int iterations = int(max(1.0, sc * 3.7));
                            for (int index = 0; index < iterations; index++)
                            {
                                float angle = sc + float(index) * 2.0 * pi / float(iterations);
                                vec2 offset = vec2(sin(angle), cos(angle)) * sc / uScreenResolution;
                                dofSample(diff, w, sc, vUv + offset);
                            }
                            sc -= 1.0;
                        }
                    }
                    outputColor = diff / w;
                }
                """;
            return BuildDofVariants(profileType, modernFragmentBody);
        }

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetDofCombineShaderSources(GlProfileType profileType)
        {
            var modernFragmentBody = """
                uniform sampler2D uBlurTexture;
                uniform sampler2D uCocTexture;
                uniform vec2 uScreenResolution;
                uniform float uMaxCof;
                uniform float uResScale;
                uniform int uDebugCoc;
                in vec2 vUv;
                out vec4 outputColor;
                void main()
                {
                    vec4 blurred = texture(uBlurTexture, vUv);
                    vec4 sharp = texture(uCocTexture, vUv);
                    float coc = abs(sharp.a * 2.0 - 1.0);
                    if (uDebugCoc != 0)
                    {
                        outputColor = vec4(vec3(coc), 1.0);
                        return;
                    }
                    float a = min(coc * uMaxCof * uResScale * uResScale, 1.0);
                    vec4 diff = sharp;
                    if (a > 0.25 && a < 0.75)
                    {
                        float sc = a / uResScale;
                        vec4 neighbours = texture(uCocTexture, vUv + vec2(sc, sc) / uScreenResolution);
                        neighbours += texture(uCocTexture, vUv + vec2(-sc, sc) / uScreenResolution);
                        neighbours += texture(uCocTexture, vUv + vec2(sc, -sc) / uScreenResolution);
                        neighbours += texture(uCocTexture, vUv + vec2(-sc, -sc) / uScreenResolution);
                        diff = mix(diff, neighbours * 0.25, a);
                    }
                    outputColor = vec4(mix(diff, blurred, a).rgb, 1.0);
                }
                """;
            return BuildDofVariants(profileType, modernFragmentBody);
        }

        private static string FullscreenVertexShader()
        {
            return """
                in vec2 aPosition;
                out vec2 vUv;
                void main()
                {
                    vUv = aPosition * 0.5 + 0.5;
                    gl_Position = vec4(aPosition, 0.0, 1.0);
                }
                """;
        }

        private static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> BuildDofVariants(GlProfileType profileType, string modernFragmentBody)
        {
            var modernVertex = FullscreenVertexShader();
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

        private bool EnsureDofResources(OpenGlApi api, int width, int height)
        {
            if (_depthOfFieldEnabled == false || _dofUnavailable || width <= 0 || height <= 0 || _sceneDepthTexture == 0)
            {
                return false;
            }

            if (_dofCombineProgram == 0 && EnsureDofPrograms(api) == false)
            {
                return false;
            }

            var blurWidth = Math.Max(1, (int)(width * _dofResScale));
            var blurHeight = Math.Max(1, (int)(height * _dofResScale));
            if (_dofInputFramebuffer != 0
                && _dofWidth == width
                && _dofHeight == height
                && _dofBlurWidth == blurWidth
                && _dofBlurHeight == blurHeight)
            {
                return true;
            }

            DeleteDofTargetHandles(api);
            var created =
                CreateDofTarget(api, width, height, out _dofInputTexture, out _dofInputFramebuffer)
                && CreateDofTarget(api, width, height, out _dofCofTexture, out _dofCofFramebuffer)
                && CreateDofTarget(api, blurWidth, blurHeight, out _dofBlurTexture, out _dofBlurFramebuffer)
                && CreateDofTarget(api, width, height, out _dofResultTexture, out _dofResultFramebuffer);
            if (created == false)
            {
                DeleteDofTargetHandles(api);
                _dofUnavailable = true;
                DiagnosticsHub.Record("renderer", "Depth-of-field targets unavailable; disabled.", new { width, height });
                return false;
            }

            _dofWidth = width;
            _dofHeight = height;
            _dofBlurWidth = blurWidth;
            _dofBlurHeight = blurHeight;
            return true;
        }

        private bool EnsureDofPrograms(OpenGlApi api)
        {
            var cofSources = GetDofCofShaderSources(_glProfileType);
            var blurSources = GetDofBlurShaderSources(_glProfileType);
            var combineSources = GetDofCombineShaderSources(_glProfileType);
            for (var index = 0; index < cofSources.Count; index++)
            {
                var cof = 0u;
                var blur = 0u;
                var combine = 0u;
                try
                {
                    cof = CreateLinkedProgram(api, cofSources[index].VertexShader, cofSources[index].FragmentShader);
                    blur = CreateLinkedProgram(api, blurSources[index].VertexShader, blurSources[index].FragmentShader);
                    combine = CreateLinkedProgram(api, combineSources[index].VertexShader, combineSources[index].FragmentShader);
                }
                catch (NotSupportedException exception)
                {
                    if (cof != 0) api.DeleteProgram(cof);
                    if (blur != 0) api.DeleteProgram(blur);
                    if (combine != 0) api.DeleteProgram(combine);
                    Trace.TraceWarning($"Depth-of-field shader unavailable ({cofSources[index].Name}): {exception.Message}");
                    continue;
                }

                _dofCofProgram = cof;
                _dofBlurProgram = blur;
                _dofCombineProgram = combine;
                _dofCofDiffuseLocation = api.GetUniformLocation(cof, "uDiffuseTexture");
                _dofCofDepthLocation = api.GetUniformLocation(cof, "uDepthTexture");
                _dofCofInverseProjectionLocation = api.GetUniformLocation(cof, "uInverseProjection");
                _dofCofScreenResolutionLocation = api.GetUniformLocation(cof, "uScreenResolution");
                _dofCofFocalDistanceLocation = api.GetUniformLocation(cof, "uFocalDistance");
                _dofCofBlurConstantLocation = api.GetUniformLocation(cof, "uBlurConstant");
                _dofCofTanPixelAngleLocation = api.GetUniformLocation(cof, "uTanPixelAngle");
                _dofCofMagnificationLocation = api.GetUniformLocation(cof, "uMagnification");
                _dofCofMaxCofLocation = api.GetUniformLocation(cof, "uMaxCof");
                _dofBlurDiffuseLocation = api.GetUniformLocation(blur, "uDiffuseTexture");
                _dofBlurScreenResolutionLocation = api.GetUniformLocation(blur, "uScreenResolution");
                _dofBlurMaxCofLocation = api.GetUniformLocation(blur, "uMaxCof");
                _dofCombineBlurLocation = api.GetUniformLocation(combine, "uBlurTexture");
                _dofCombineCocLocation = api.GetUniformLocation(combine, "uCocTexture");
                _dofCombineScreenResolutionLocation = api.GetUniformLocation(combine, "uScreenResolution");
                _dofCombineMaxCofLocation = api.GetUniformLocation(combine, "uMaxCof");
                _dofCombineResScaleLocation = api.GetUniformLocation(combine, "uResScale");
                _dofCombineDebugLocation = api.GetUniformLocation(combine, "uDebugCoc");
                DiagnosticsHub.Record("renderer", "Depth-of-field shaders compiled.", new { profile = cofSources[index].Name });
                return true;
            }

            _dofUnavailable = true;
            DiagnosticsHub.Record("renderer", "Depth-of-field shaders unavailable.");
            return false;
        }

        private static bool CreateDofTarget(OpenGlApi api, int width, int height, out uint texture, out uint framebuffer)
        {
            texture = 0;
            framebuffer = 0;
            if (api.GenFramebuffers is null || api.FramebufferTexture2D is null || api.CheckFramebufferStatus is null)
            {
                return false;
            }

            api.GenTextures(1, out texture);
            api.BindTexture(OpenGlApi.Texture2D, texture);
            api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, width, height, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            api.GenFramebuffers!(1, out framebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, framebuffer);
            api.FramebufferTexture2D!(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, texture, 0);
            var status = api.CheckFramebufferStatus!(OpenGlApi.Framebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
            if (status == OpenGlApi.FramebufferComplete)
            {
                return true;
            }

            DiagnosticsHub.Record("renderer", "Depth-of-field target format unsupported.", new { width, height, status = $"0x{status:X}" });
            return false;
        }

        /// <summary>
        /// Runs the three DoF passes from the finished AA image into the destination framebuffer.
        /// The CoC pass uses the scene depth (render resolution) and the same projection as the scene;
        /// the blur is rendered at CameraDoFResScale and the combine pass mixes by CoC.
        /// </summary>
        private void DrawDepthOfField(OpenGlApi api, int destinationFramebuffer, int width, int height, int renderWidth, int renderHeight)
        {
            var stageStart = Stopwatch.GetTimestamp();
            var aspect = renderWidth / (float)Math.Max(1, renderHeight);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(
                _currentFieldOfView,
                aspect,
                0.1f,
                WorldSkyline.FarPlane(_lastDrawDistance));
            Matrix4x4.Invert(projection, out var inverseProjection);

            // The camera focus point (alt-zoom target / avatar focus) is the subject distance. Smooth
            // it over CameraFocusTransitionTime (0.5 s) like the official current_distance lerp.
            var targetDistance = Math.Clamp(_dofSubjectTargetDistance, 0.5f, 240f);
            if (_dofSubjectInitialized == false)
            {
                _dofSubjectDistance = targetDistance;
                _dofSubjectInitialized = true;
            }
            else
            {
                var blend = 1f - MathF.Exp(-2f * MathF.Max(0.001f, _lastFrameMilliseconds / 1000f));
                _dofSubjectDistance += (targetDistance - _dofSubjectDistance) * Math.Clamp(blend, 0f, 1f);
            }

            var defaultFov = 60f * MathF.PI / 180f;
            var focalLength = _dofFocalLength * MathF.Tan(defaultFov * 0.5f) / MathF.Tan(_currentFieldOfView * 0.5f);
            var subjectMillimeters = _dofSubjectDistance * 1000f;
            var blurConstant = focalLength * focalLength / (_dofFNumber * MathF.Max(1f, subjectMillimeters - focalLength)) / 1000f;
            var magnification = focalLength / MathF.Max(1f, subjectMillimeters - focalLength);
            var focalPixels = renderHeight / (2f * MathF.Tan(_currentFieldOfView * 0.5f));
            var tanPixelAngle = 1f / MathF.Max(1f, focalPixels);

            api.BindVertexArray(_skyVertexArray);
            api.Disable(OpenGlApi.DepthTest);
            api.Disable(OpenGlApi.Blend);
            api.DepthMask(false);
            SetCullFace(api, false);
            InvalidateMaterialTextureBindings();

            api.BindFramebuffer(OpenGlApi.Framebuffer, _dofCofFramebuffer);
            api.Viewport(0, 0, width, height);
            api.UseProgram(_dofCofProgram);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, _dofInputTexture);
            api.Uniform1i(_dofCofDiffuseLocation, 0);
            api.ActiveTexture(OpenGlApi.Texture0 + 1);
            api.BindTexture(OpenGlApi.Texture2D, _sceneDepthTexture);
            api.Uniform1i(_dofCofDepthLocation, 1);
            api.UniformMatrix4fv(_dofCofInverseProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(inverseProjection));
            api.Uniform2f(_dofCofScreenResolutionLocation, width, height);
            api.Uniform1f(_dofCofFocalDistanceLocation, -_dofSubjectDistance);
            api.Uniform1f(_dofCofBlurConstantLocation, blurConstant);
            api.Uniform1f(_dofCofTanPixelAngleLocation, tanPixelAngle);
            api.Uniform1f(_dofCofMagnificationLocation, magnification);
            api.Uniform1f(_dofCofMaxCofLocation, _dofMaxCof);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);

            api.BindFramebuffer(OpenGlApi.Framebuffer, _dofBlurFramebuffer);
            api.Viewport(0, 0, _dofBlurWidth, _dofBlurHeight);
            api.UseProgram(_dofBlurProgram);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, _dofCofTexture);
            api.Uniform1i(_dofBlurDiffuseLocation, 0);
            api.Uniform2f(_dofBlurScreenResolutionLocation, width, height);
            api.Uniform1f(_dofBlurMaxCofLocation, _dofMaxCof);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);

            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)destinationFramebuffer));
            api.Viewport(0, 0, width, height);
            api.UseProgram(_dofCombineProgram);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, _dofBlurTexture);
            api.Uniform1i(_dofCombineBlurLocation, 0);
            api.ActiveTexture(OpenGlApi.Texture0 + 1);
            api.BindTexture(OpenGlApi.Texture2D, _dofCofTexture);
            api.Uniform1i(_dofCombineCocLocation, 1);
            api.Uniform2f(_dofCombineScreenResolutionLocation, width, height);
            api.Uniform1f(_dofCombineMaxCofLocation, _dofMaxCof);
            api.Uniform1f(_dofCombineResScaleLocation, _dofResScale);
            api.Uniform1i(_dofCombineDebugLocation, _dofDebug ? 1 : 0);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
            api.ActiveTexture(OpenGlApi.Texture0);
            _dofFrames++;
            _dofLastMilliseconds = (long)Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;
        }

        /// <summary>Subject distance from the camera focus, refreshed by the render frame.</summary>
        private float _dofSubjectTargetDistance = 16f;

        /// <summary>Called once per rendered frame with the camera's focus distance.</summary>
        private void UpdateDepthOfFieldFocus(float focusDistance)
        {
            if (_dofAutoFocus && float.IsFinite(focusDistance) && focusDistance > 0.1f)
            {
                _dofSubjectTargetDistance = focusDistance;
            }
        }

        /// <summary>
        /// Standalone FXAA pass used after depth of field, so the official order (DoF before AA) is
        /// preserved. The default path keeps FXAA inside the post shader.
        /// </summary>
        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetFxaaShaderSources(GlProfileType profileType)
        {
            var modernFragmentBody = """
                uniform sampler2D uSceneTexture;
                uniform vec2 uTexelSize;
                in vec2 vUv;
                out vec4 outputColor;
                float luma(vec3 color)
                {
                    return dot(color, vec3(0.299, 0.587, 0.114));
                }
                void main()
                {
                    vec3 rgbM = texture(uSceneTexture, vUv).rgb;
                    vec3 rgbNW = texture(uSceneTexture, vUv + vec2(-1.0, -1.0) * uTexelSize).rgb;
                    vec3 rgbNE = texture(uSceneTexture, vUv + vec2(1.0, -1.0) * uTexelSize).rgb;
                    vec3 rgbSW = texture(uSceneTexture, vUv + vec2(-1.0, 1.0) * uTexelSize).rgb;
                    vec3 rgbSE = texture(uSceneTexture, vUv + vec2(1.0, 1.0) * uTexelSize).rgb;
                    float lumaM = luma(rgbM);
                    float lumaNW = luma(rgbNW);
                    float lumaNE = luma(rgbNE);
                    float lumaSW = luma(rgbSW);
                    float lumaSE = luma(rgbSE);
                    float lumaMin = min(lumaM, min(min(lumaNW, lumaNE), min(lumaSW, lumaSE)));
                    float lumaMax = max(lumaM, max(max(lumaNW, lumaNE), max(lumaSW, lumaSE)));
                    float lumaRange = lumaMax - lumaMin;
                    vec3 finalColor;
                    if (lumaRange < max(0.0312, lumaMax * 0.125))
                    {
                        finalColor = rgbM;
                    }
                    else
                    {
                        vec2 direction;
                        direction.x = -((lumaNW + lumaNE) - (lumaSW + lumaSE));
                        direction.y = (lumaNW + lumaSW) - (lumaNE + lumaSE);
                        float directionReduce = max((lumaNW + lumaNE + lumaSW + lumaSE) * 0.25 * 0.25, 0.0078125);
                        float inverseDirection = 1.0 / (min(abs(direction.x), abs(direction.y)) + directionReduce);
                        direction = min(vec2(8.0), max(vec2(-8.0), direction * inverseDirection)) * uTexelSize;
                        vec3 rgbA = 0.5 * (
                            texture(uSceneTexture, vUv + direction * (1.0 / 3.0 - 0.5)).rgb
                            + texture(uSceneTexture, vUv + direction * (2.0 / 3.0 - 0.5)).rgb);
                        vec3 rgbB = rgbA * 0.5 + 0.25 * (
                            texture(uSceneTexture, vUv - direction * 0.5).rgb
                            + texture(uSceneTexture, vUv + direction * 0.5).rgb);
                        float lumaB = luma(rgbB);
                        finalColor = (lumaB < lumaMin || lumaB > lumaMax) ? rgbA : rgbB;
                    }
                    outputColor = vec4(finalColor, 1.0);
                }
                """;
            return BuildDofVariants(profileType, modernFragmentBody);
        }

        private bool EnsureFxaaProgram(OpenGlApi api)
        {
            if (_fxaaProgram != 0)
            {
                return true;
            }

            foreach (var sources in GetFxaaShaderSources(_glProfileType))
            {
                try
                {
                    _fxaaProgram = CreateLinkedProgram(api, sources.VertexShader, sources.FragmentShader);
                    _fxaaSourceLocation = api.GetUniformLocation(_fxaaProgram, "uSceneTexture");
                    _fxaaTexelSizeLocation = api.GetUniformLocation(_fxaaProgram, "uTexelSize");
                    return true;
                }
                catch (NotSupportedException exception)
                {
                    Trace.TraceWarning($"Standalone FXAA shader unavailable ({sources.Name}): {exception.Message}");
                }
            }

            DiagnosticsHub.Record("renderer", "Standalone FXAA shader unavailable; depth-of-field output is not anti-aliased.");
            return false;
        }

        private void DrawFxaa(OpenGlApi api, uint sourceTexture, int destinationFramebuffer, int width, int height)
        {
            if (EnsureFxaaProgram(api) == false)
            {
                return;
            }

            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)destinationFramebuffer));
            api.Viewport(0, 0, width, height);
            api.UseProgram(_fxaaProgram);
            api.BindVertexArray(_skyVertexArray);
            api.Disable(OpenGlApi.DepthTest);
            api.Disable(OpenGlApi.Blend);
            api.DepthMask(false);
            SetCullFace(api, false);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, sourceTexture);
            api.Uniform1i(_fxaaSourceLocation, 0);
            api.Uniform2f(_fxaaTexelSizeLocation, 1f / Math.Max(1, width), 1f / Math.Max(1, height));
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
            api.ActiveTexture(OpenGlApi.Texture0);
        }

        private void DeleteDofTargetHandles(OpenGlApi api)
        {
            if (_dofInputFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _dofInputFramebuffer);
            }
            if (_dofCofFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _dofCofFramebuffer);
            }
            if (_dofBlurFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _dofBlurFramebuffer);
            }
            if (_dofResultFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _dofResultFramebuffer);
            }
            if (_dofInputTexture != 0) api.DeleteTextures(1, ref _dofInputTexture);
            if (_dofCofTexture != 0) api.DeleteTextures(1, ref _dofCofTexture);
            if (_dofBlurTexture != 0) api.DeleteTextures(1, ref _dofBlurTexture);
            if (_dofResultTexture != 0) api.DeleteTextures(1, ref _dofResultTexture);

            _dofInputFramebuffer = 0;
            _dofCofFramebuffer = 0;
            _dofBlurFramebuffer = 0;
            _dofResultFramebuffer = 0;
            _dofInputTexture = 0;
            _dofCofTexture = 0;
            _dofBlurTexture = 0;
            _dofResultTexture = 0;
            _dofWidth = 0;
            _dofHeight = 0;
            _dofBlurWidth = 0;
            _dofBlurHeight = 0;
        }

        private void DeleteDofResources(OpenGlApi api)
        {
            DeleteDofTargetHandles(api);
            foreach (var program in new[] { _dofCofProgram, _dofBlurProgram, _dofCombineProgram })
            {
                if (program != 0) api.DeleteProgram(program);
            }
            if (_fxaaProgram != 0)
            {
                api.DeleteProgram(_fxaaProgram);
            }

            _dofCofProgram = 0;
            _dofBlurProgram = 0;
            _dofCombineProgram = 0;
            _fxaaProgram = 0;
            _dofUnavailable = false;
        }
    }
}
