using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>Anti-aliasing mode, matching the official RenderFSAAType setting.</summary>
    public enum WorldAntiAliasing
    {
        None = 0,
        Fxaa = 1,
        Smaa = 2,
    }

    /// <summary>
    /// Subpixel Morphological Anti-Aliasing (SMAA 1x), ported from the official viewer
    /// (<c>LLPipeline::generateSMAABuffers</c>/<c>applySMAA</c> in <c>pipeline.cpp</c> and the
    /// <c>deferred/SMAA*.glsl</c> shaders, with the area/search lookup tables from
    /// <c>SMAAAreaTex.h</c>/<c>SMAASearchTex.h</c>). The official viewer runs its AA pass after
    /// tone mapping and bloom, so SMAA reads the tone-mapped LDR image produced by the post pass
    /// (through the CAS pass when sharpening is on), detects edges, computes blending weights from
    /// the area/search tables, and neighborhood-blends the two nearest edges into the output.
    /// </summary>
    public sealed partial class WorldViewport
    {
        internal const int SmaaAreaTextureWidth = 160;
        internal const int SmaaAreaTextureHeight = 560;
        internal const int SmaaSearchTextureWidth = 64;
        internal const int SmaaSearchTextureHeight = 16;

        private static readonly Assembly ResourceAssembly = typeof(WorldViewport).Assembly;

        private uint _smaaEdgeProgram;
        private uint _smaaBlendProgram;
        private uint _smaaNeighborhoodProgram;
        private uint _smaaAreaTexture;
        private uint _smaaSearchTexture;
        private uint _smaaSourceFramebuffer;
        private uint _smaaSourceTexture;
        private uint _smaaEdgeFramebuffer;
        private uint _smaaEdgeTexture;
        private uint _smaaBlendFramebuffer;
        private uint _smaaBlendTexture;
        private int _smaaWidth;
        private int _smaaHeight;
        private bool _smaaUnavailable;
        private int _smaaSourceTextureLocation = -1;
        private int _smaaEdgeTextureLocation = -1;
        private int _smaaAreaTextureLocation = -1;
        private int _smaaSearchTextureLocation = -1;
        private int _smaaBlendTextureLocation = -1;
        private int _smaaNeighborhoodDiffuseLocation = -1;
        private int _smaaRtMetricsEdgeLocation = -1;
        private int _smaaRtMetricsBlendLocation = -1;
        private int _smaaRtMetricsNeighborhoodLocation = -1;
        // Agent diagnostics: present the SMAA intermediate buffers instead of the final image.
        // 1 = edge-detect buffer (white where an edge was found), 2 = blend weights (R horizontal,
        // G vertical) so an agent can verify the pass is producing geometry-appropriate weights.
        private int _smaaDebugMode;
        private uint _smaaDebugProgram;
        private int _smaaDebugTextureLocation = -1;
        private int _smaaDebugModeLocation = -1;

        /// <summary>
        /// Builds the three SMAA programs for one GL profile. The official shader loader prepends
        /// the stage defines and concatenates the shared <c>SMAA.glsl</c> after each entry shader;
        /// this assembles the same order in managed code. Only the GLSL 3 path is emitted (ANGLE ES
        /// 3.00 and desktop GLSL 1.50); a context that cannot compile it falls back to FXAA.
        /// </summary>
        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetSmaaShaderSources(GlProfileType profileType)
        {
            var common = ReadEmbeddedShader("SMAA.glsl");
            var edgeVertex = ReadEmbeddedShader("SMAAEdgeDetectV.glsl");
            var edgeFragment = ReadEmbeddedShader("SMAAEdgeDetectF.glsl");
            var blendVertex = ReadEmbeddedShader("SMAABlendWeightsV.glsl");
            var blendFragment = ReadEmbeddedShader("SMAABlendWeightsF.glsl");
            var neighborhoodVertex = ReadEmbeddedShader("SMAANeighborhoodBlendV.glsl");
            var neighborhoodFragment = ReadEmbeddedShader("SMAANeighborhoodBlendF.glsl");
            var esPreamble = """
                #version 300 es
                precision highp float;
                precision highp int;
                precision highp sampler2D;
                #define SMAA_GLSL_3 1
                #define SMAA_PRESET_HIGH 1
                #define SMAA_PREDICATION 0
                #define SMAA_REPROJECTION 0

                """;
            var desktopPreamble = """
                #version 150
                #define SMAA_GLSL_3 1
                #define SMAA_PRESET_HIGH 1
                #define SMAA_PREDICATION 0
                #define SMAA_REPROJECTION 0

                """;
            // SMAA.glsl declares the sRGB transfer helpers and blends in linear space; the official
            // LL shader prelude supplies these definitions (environment/srgbF.glsl). They are
            // appended after SMAA.glsl, which declares the prototypes before use.
            var srgbHelpers = """
                vec3 srgb_to_linear(vec3 cs)
                {
                    vec3 lowRange = cs / vec3(12.92);
                    vec3 highRange = pow((cs + vec3(0.055)) / vec3(1.055), vec3(2.4));
                    return mix(highRange, lowRange, lessThanEqual(cs, vec3(0.04045)));
                }
                vec4 srgb_to_linear4(vec4 cs)
                {
                    vec4 lowRange = cs / vec4(12.92);
                    vec4 highRange = pow((cs + vec4(0.055)) / vec4(1.055), vec4(2.4));
                    return mix(highRange, lowRange, lessThanEqual(cs, vec4(0.04045)));
                }
                vec3 linear_to_srgb(vec3 cl)
                {
                    cl = clamp(cl, vec3(0.0), vec3(1.0));
                    vec3 lowRange = cl * 12.92;
                    vec3 highRange = 1.055 * pow(cl, vec3(0.41666)) - 0.055;
                    return mix(highRange, lowRange, lessThan(cl, vec3(0.0031308)));
                }

                """;
            var results = new List<(string Name, string VertexShader, string FragmentShader)>
            {
                (
                    "GLSL ES 3.00",
                    esPreamble + "#define VERTEX_SHADER 1\n" + edgeVertex + "\n" + common,
                    esPreamble + edgeFragment + "\n" + common + "\n" + srgbHelpers),
                (
                    "GLSL ES 3.00",
                    esPreamble + "#define VERTEX_SHADER 1\n" + blendVertex + "\n" + common,
                    esPreamble + blendFragment + "\n" + common + "\n" + srgbHelpers),
                (
                    "GLSL ES 3.00",
                    esPreamble + "#define VERTEX_SHADER 1\n" + neighborhoodVertex + "\n" + common,
                    esPreamble + neighborhoodFragment + "\n" + common + "\n" + srgbHelpers),
            };
            if (profileType == GlProfileType.OpenGL)
            {
                // Desktop GL always tries the ES variant first (an ANGLE-style desktop context can
                // accept it); these are the GLSL 1.50 fallbacks for native desktop contexts.
                results.Add((
                    "GLSL 1.50",
                    desktopPreamble + "#define VERTEX_SHADER 1\n" + edgeVertex + "\n" + common,
                    desktopPreamble + edgeFragment + "\n" + common + "\n" + srgbHelpers));
                results.Add((
                    "GLSL 1.50",
                    desktopPreamble + "#define VERTEX_SHADER 1\n" + blendVertex + "\n" + common,
                    desktopPreamble + blendFragment + "\n" + common + "\n" + srgbHelpers));
                results.Add((
                    "GLSL 1.50",
                    desktopPreamble + "#define VERTEX_SHADER 1\n" + neighborhoodVertex + "\n" + common,
                    desktopPreamble + neighborhoodFragment + "\n" + common + "\n" + srgbHelpers));
            }

            return results;
        }

        /// <summary>
        /// Diagnostics shader that presents an SMAA intermediate buffer (edge-detect or blend
        /// weights) fullscreen, for agent verification of the pass. Mode 1 shows the edge mask as
        /// white; mode 2 shows the horizontal weight in red and the vertical weight in green.
        /// </summary>
        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetSmaaDebugShaderSources(GlProfileType profileType)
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
                uniform sampler2D uDebugTexture;
                uniform int uDebugMode;
                in vec2 vUv;
                out vec4 outputColor;
                void main()
                {
                    vec4 value = texture(uDebugTexture, vUv);
                    outputColor = uDebugMode == 1
                        ? vec4(vec3(value.r), 1.0)
                        : vec4(value.r, value.g, 0.0, 1.0);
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
        /// Diagnostics: 0 = off, 1 = show the SMAA edge-detect buffer, 2 = show the blend-weight
        /// buffer. Only takes effect while the SMAA anti-aliasing mode is active.
        /// </summary>
        public void SetSmaaDebugMode(int mode)
        {
            EnsureUiThread();
            var next = Math.Clamp(mode, 0, 2);
            if (_smaaDebugMode == next)
            {
                return;
            }

            _smaaDebugMode = next;
            DiagnosticsHub.Record("renderer", "SMAA debug view changed.", new
            {
                mode = next switch { 1 => "edges", 2 => "blend", _ => "off" },
            });
            RequestNextFrameRendering();
        }

        private bool EnsureSmaaDebugProgram(OpenGlApi api)
        {
            if (_smaaDebugProgram != 0)
            {
                return true;
            }

            foreach (var sources in GetSmaaDebugShaderSources(_glProfileType))
            {
                try
                {
                    _smaaDebugProgram = CreateLinkedProgram(api, sources.VertexShader, sources.FragmentShader);
                    _smaaDebugTextureLocation = api.GetUniformLocation(_smaaDebugProgram, "uDebugTexture");
                    _smaaDebugModeLocation = api.GetUniformLocation(_smaaDebugProgram, "uDebugMode");
                    return true;
                }
                catch (NotSupportedException)
                {
                    // Try the next profile variant; the last failure leaves the debug view off.
                }
            }

            DiagnosticsHub.Record("renderer", "SMAA debug shader unavailable.");
            return false;
        }

        private static string ReadEmbeddedShader(string name)
        {
            using var stream = ResourceAssembly.GetManifestResourceStream($"LibFopSLop.Avalonia.Shaders.{name}")
                ?? throw new InvalidOperationException($"Missing embedded SMAA shader '{name}'.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        private static byte[] ReadEmbeddedBinary(string name)
        {
            using var stream = ResourceAssembly.GetManifestResourceStream($"LibFopSLop.Avalonia.Shaders.{name}")
                ?? throw new InvalidOperationException($"Missing embedded SMAA lookup table '{name}'.");
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }

        /// <summary>
        /// Creates the SMAA programs, lookup textures and render targets for the current output size.
        /// Returns false when the mode is not SMAA, the context lacks framebuffer support, or the
        /// shaders fail to compile (the caller then keeps FXAA, matching a viewer that falls back
        /// when the SMAA programs are incomplete).
        /// </summary>
        private bool EnsureSmaaResources(OpenGlApi api, int width, int height)
        {
            if (_antiAliasingMode != (int)WorldAntiAliasing.Smaa || _smaaUnavailable || width <= 0 || height <= 0)
            {
                return false;
            }

            if (api.GenFramebuffers is null
                || api.FramebufferTexture2D is null
                || api.CheckFramebufferStatus is null
                || api.DeleteFramebuffers is null)
            {
                _smaaUnavailable = true;
                return false;
            }

            if (_smaaEdgeProgram == 0)
            {
                if (CreateSmaaPrograms(api) == false)
                {
                    return false;
                }
            }

            if (_smaaAreaTexture == 0)
            {
                CreateSmaaLookupTextures(api);
            }

            if (_smaaSourceFramebuffer != 0 && _smaaWidth == width && _smaaHeight == height)
            {
                return true;
            }

            DeleteSmaaTargets(api);
            var created =
                CreateSmaaTarget(api, width, height, out _smaaSourceTexture, out _smaaSourceFramebuffer)
                && CreateSmaaTarget(api, width, height, out _smaaEdgeTexture, out _smaaEdgeFramebuffer)
                && CreateSmaaTarget(api, width, height, out _smaaBlendTexture, out _smaaBlendFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
            if (created == false)
            {
                DeleteSmaaTargets(api);
                _smaaUnavailable = true;
                DiagnosticsHub.Record("renderer", "SMAA targets unavailable; falling back to FXAA.", new { width, height });
                Trace.TraceWarning("SMAA disabled: output-sized post targets unavailable.");
                return false;
            }

            _smaaWidth = width;
            _smaaHeight = height;
            return true;
        }

        private bool CreateSmaaPrograms(OpenGlApi api)
        {
            var shaderErrors = new List<string>();
            var sources = GetSmaaShaderSources(_glProfileType);
            // Sources are ordered edge, blend, neighborhood for each language; try the first
            // language that compiles all three so the pass never mixes profiles.
            var pipelineCount = 3;
            for (var offset = 0; offset + pipelineCount <= sources.Count; offset += pipelineCount)
            {
                var edge = 0u;
                var blend = 0u;
                var neighborhood = 0u;
                try
                {
                    edge = CreateLinkedProgram(api, sources[offset].VertexShader, sources[offset].FragmentShader);
                    blend = CreateLinkedProgram(api, sources[offset + 1].VertexShader, sources[offset + 1].FragmentShader);
                    neighborhood = CreateLinkedProgram(api, sources[offset + 2].VertexShader, sources[offset + 2].FragmentShader);
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{sources[offset].Name}: {exception.Message}");
                    if (edge != 0)
                    {
                        api.DeleteProgram(edge);
                    }
                    if (blend != 0)
                    {
                        api.DeleteProgram(blend);
                    }
                    if (neighborhood != 0)
                    {
                        api.DeleteProgram(neighborhood);
                    }

                    continue;
                }

                _smaaEdgeProgram = edge;
                _smaaBlendProgram = blend;
                _smaaNeighborhoodProgram = neighborhood;
                _smaaSourceTextureLocation = api.GetUniformLocation(_smaaEdgeProgram, "diffuseRect");
                _smaaEdgeTextureLocation = api.GetUniformLocation(_smaaBlendProgram, "edgesTex");
                _smaaAreaTextureLocation = api.GetUniformLocation(_smaaBlendProgram, "areaTex");
                _smaaSearchTextureLocation = api.GetUniformLocation(_smaaBlendProgram, "searchTex");
                _smaaNeighborhoodDiffuseLocation = api.GetUniformLocation(_smaaNeighborhoodProgram, "diffuseRect");
                _smaaBlendTextureLocation = api.GetUniformLocation(_smaaNeighborhoodProgram, "blendTex");
                _smaaRtMetricsEdgeLocation = api.GetUniformLocation(_smaaEdgeProgram, "SMAA_RT_METRICS");
                _smaaRtMetricsBlendLocation = api.GetUniformLocation(_smaaBlendProgram, "SMAA_RT_METRICS");
                _smaaRtMetricsNeighborhoodLocation = api.GetUniformLocation(_smaaNeighborhoodProgram, "SMAA_RT_METRICS");
                DiagnosticsHub.Record("renderer", "SMAA shaders compiled.", new { profile = sources[offset].Name });
                return true;
            }

            _smaaUnavailable = true;
            DiagnosticsHub.Record("renderer", "SMAA shaders unavailable; falling back to FXAA.", new { errors = shaderErrors });
            Trace.TraceWarning($"SMAA shaders unavailable; falling back to FXAA. {string.Join(" | ", shaderErrors)}");
            return false;
        }

        private void CreateSmaaLookupTextures(OpenGlApi api)
        {
            // The official flips the lookup tables vertically on upload (pipeline.cpp) and compiles
            // SMAA with SMAA_FLIP_Y=1. Expand RG/R data to RGBA8 so the same textures work on the
            // GLES and desktop compatibility paths without sized-format entry points.
            var area = ReadEmbeddedBinary("smaa-area.bin");
            var search = ReadEmbeddedBinary("smaa-search.bin");
            if (area.Length != SmaaAreaTextureWidth * SmaaAreaTextureHeight * 2
                || search.Length != SmaaSearchTextureWidth * SmaaSearchTextureHeight)
            {
                throw new InvalidOperationException("The embedded SMAA lookup tables have an unexpected size.");
            }

            var areaRgba = new byte[SmaaAreaTextureWidth * SmaaAreaTextureHeight * 4];
            for (var y = 0; y < SmaaAreaTextureHeight; y++)
            {
                var sourceRow = (SmaaAreaTextureHeight - 1 - y) * SmaaAreaTextureWidth * 2;
                var destinationRow = y * SmaaAreaTextureWidth * 4;
                for (var x = 0; x < SmaaAreaTextureWidth; x++)
                {
                    var source = sourceRow + x * 2;
                    var destination = destinationRow + x * 4;
                    areaRgba[destination] = area[source];
                    areaRgba[destination + 1] = area[source + 1];
                    areaRgba[destination + 2] = 0;
                    areaRgba[destination + 3] = 255;
                }
            }

            var searchRgba = new byte[SmaaSearchTextureWidth * SmaaSearchTextureHeight * 4];
            for (var y = 0; y < SmaaSearchTextureHeight; y++)
            {
                var sourceRow = (SmaaSearchTextureHeight - 1 - y) * SmaaSearchTextureWidth;
                var destinationRow = y * SmaaSearchTextureWidth * 4;
                for (var x = 0; x < SmaaSearchTextureWidth; x++)
                {
                    var destination = destinationRow + x * 4;
                    searchRgba[destination] = search[sourceRow + x];
                    searchRgba[destination + 1] = 0;
                    searchRgba[destination + 2] = 0;
                    searchRgba[destination + 3] = 255;
                }
            }

            _smaaAreaTexture = CreateSmaaLookupTexture(api, areaRgba, SmaaAreaTextureWidth, SmaaAreaTextureHeight);
            _smaaSearchTexture = CreateSmaaLookupTexture(api, searchRgba, SmaaSearchTextureWidth, SmaaSearchTextureHeight);
        }

        private static uint CreateSmaaLookupTexture(OpenGlApi api, byte[] pixels, int width, int height)
        {
            api.GenTextures(1, out var texture);
            api.BindTexture(OpenGlApi.Texture2D, texture);
            var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                api.TexImage2D(
                    OpenGlApi.Texture2D,
                    0,
                    OpenGlApi.Rgba,
                    width,
                    height,
                    0,
                    OpenGlApi.Rgba,
                    OpenGlApi.UnsignedByte,
                    handle.AddrOfPinnedObject());
            }
            finally
            {
                handle.Free();
            }

            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            return texture;
        }

        private static bool CreateSmaaTarget(OpenGlApi api, int width, int height, out uint texture, out uint framebuffer)
        {
            texture = 0;
            framebuffer = 0;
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
            if (status == OpenGlApi.FramebufferComplete)
            {
                return true;
            }

            DiagnosticsHub.Record("renderer", "SMAA target format unsupported.", new
            {
                width,
                height,
                status = $"0x{status:X}",
            });
            return false;
        }

        /// <summary>
        /// Runs the three SMAA passes (edge detection, blending-weight calculation, neighborhood
        /// blending) from the tone-mapped source texture into the destination framebuffer.
        /// </summary>
        private void DrawSmaa(OpenGlApi api, uint sourceTexture, int destinationFramebuffer, int width, int height)
        {
            api.BindVertexArray(_skyVertexArray);
            api.Disable(OpenGlApi.DepthTest);
            api.Disable(OpenGlApi.Blend);
            api.DepthMask(false);
            SetCullFace(api, false);
            var metricsX = 1f / Math.Max(1, width);
            var metricsY = 1f / Math.Max(1, height);

            api.BindFramebuffer(OpenGlApi.Framebuffer, _smaaEdgeFramebuffer);
            api.Viewport(0, 0, width, height);
            api.UseProgram(_smaaEdgeProgram);
            api.Uniform4f(_smaaRtMetricsEdgeLocation, metricsX, metricsY, width, height);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, sourceTexture);
            api.Uniform1i(_smaaSourceTextureLocation, 0);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);

            api.BindFramebuffer(OpenGlApi.Framebuffer, _smaaBlendFramebuffer);
            api.UseProgram(_smaaBlendProgram);
            api.Uniform4f(_smaaRtMetricsBlendLocation, metricsX, metricsY, width, height);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, _smaaEdgeTexture);
            api.Uniform1i(_smaaEdgeTextureLocation, 0);
            api.ActiveTexture(OpenGlApi.Texture0 + 1);
            api.BindTexture(OpenGlApi.Texture2D, _smaaAreaTexture);
            api.Uniform1i(_smaaAreaTextureLocation, 1);
            api.ActiveTexture(OpenGlApi.Texture0 + 2);
            api.BindTexture(OpenGlApi.Texture2D, _smaaSearchTexture);
            api.Uniform1i(_smaaSearchTextureLocation, 2);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);

            if (_smaaDebugMode != 0 && EnsureSmaaDebugProgram(api))
            {
                // Agent diagnostics: present the requested intermediate buffer instead of the
                // neighborhood-blended image.
                api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)destinationFramebuffer));
                api.Viewport(0, 0, width, height);
                api.UseProgram(_smaaDebugProgram);
                api.ActiveTexture(OpenGlApi.Texture0);
                api.BindTexture(OpenGlApi.Texture2D, _smaaDebugMode == 1 ? _smaaEdgeTexture : _smaaBlendTexture);
                api.Uniform1i(_smaaDebugTextureLocation, 0);
                api.Uniform1i(_smaaDebugModeLocation, _smaaDebugMode);
                api.DrawArrays(OpenGlApi.Triangles, 0, 3);
                api.ActiveTexture(OpenGlApi.Texture0);
                return;
            }

            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)destinationFramebuffer));
            api.Viewport(0, 0, width, height);
            api.UseProgram(_smaaNeighborhoodProgram);
            api.Uniform4f(_smaaRtMetricsNeighborhoodLocation, metricsX, metricsY, width, height);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, sourceTexture);
            api.Uniform1i(_smaaNeighborhoodDiffuseLocation, 0);
            api.ActiveTexture(OpenGlApi.Texture0 + 1);
            api.BindTexture(OpenGlApi.Texture2D, _smaaBlendTexture);
            api.Uniform1i(_smaaBlendTextureLocation, 1);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
            api.ActiveTexture(OpenGlApi.Texture0);
        }

        private void DeleteSmaaTargets(OpenGlApi api)
        {
            if (_smaaSourceFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _smaaSourceFramebuffer);
            }
            if (_smaaEdgeFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _smaaEdgeFramebuffer);
            }
            if (_smaaBlendFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _smaaBlendFramebuffer);
            }

            if (_smaaSourceTexture != 0)
            {
                api.DeleteTextures(1, ref _smaaSourceTexture);
            }
            if (_smaaEdgeTexture != 0)
            {
                api.DeleteTextures(1, ref _smaaEdgeTexture);
            }
            if (_smaaBlendTexture != 0)
            {
                api.DeleteTextures(1, ref _smaaBlendTexture);
            }

            _smaaSourceFramebuffer = 0;
            _smaaEdgeFramebuffer = 0;
            _smaaBlendFramebuffer = 0;
            _smaaSourceTexture = 0;
            _smaaEdgeTexture = 0;
            _smaaBlendTexture = 0;
            _smaaWidth = 0;
            _smaaHeight = 0;
        }

        private void DeleteSmaaResources(OpenGlApi api)
        {
            DeleteSmaaTargets(api);
            if (_smaaAreaTexture != 0)
            {
                api.DeleteTextures(1, ref _smaaAreaTexture);
            }
            if (_smaaSearchTexture != 0)
            {
                api.DeleteTextures(1, ref _smaaSearchTexture);
            }

            foreach (var program in new[] { _smaaEdgeProgram, _smaaBlendProgram, _smaaNeighborhoodProgram })
            {
                if (program != 0)
                {
                    api.DeleteProgram(program);
                }
            }

            _smaaEdgeProgram = 0;
            _smaaBlendProgram = 0;
            _smaaNeighborhoodProgram = 0;
            if (_smaaDebugProgram != 0)
            {
                api.DeleteProgram(_smaaDebugProgram);
                _smaaDebugProgram = 0;
            }
            _smaaAreaTexture = 0;
            _smaaSearchTexture = 0;
            _smaaUnavailable = false;
        }
    }
}
