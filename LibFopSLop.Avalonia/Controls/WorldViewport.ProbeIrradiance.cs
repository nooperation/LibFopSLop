using System.Diagnostics;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Diffuse irradiance for captured reflection probes. The official viewer renders a separate
    /// irradiance cube (LLReflectionMapManager's 12-pass radiance+irradiance cycle) and ambient
    /// samples it. The world shader is already at the ES 3.0 16-sampler limit, so this port stores
    /// the irradiance result in the top mip levels of the radiance cube instead: after the six faces
    /// are captured and mipmapped, a cosine-weighted hemisphere convolution overwrites the three
    /// smallest levels. Ambient already samples the blurred end of the chain
    /// (<c>sampleEnvironment(direction, 0.9)</c>), so it receives direction-aware irradiance without a
    /// new texture unit; rough reflections get the same convolved end, which is close to the
    /// radiance blur they expect.
    /// </summary>
    public sealed partial class WorldViewport
    {
        private uint _probeIrradianceProgram;
        private uint _probeIrradianceFramebuffer;
        private uint _probeIrradianceScratchCube;
        private int _probeIrradianceScratchSize;
        private int _probeIrradianceSourceLocation = -1;
        private int _probeIrradianceFaceLocation = -1;
        private int _probeIrradianceModeLocation = -1;
        private int _probeIrradianceSampleLodLocation = -1;
        private bool _probeIrradianceUnavailable;
        private bool _probeIrradianceEnabled = true;
        private long _probeIrradianceUpdates;
        // R28: each region probe slot and the default probe capture a second, irradiance-pass cube
        // (uIrradiancePass: ambient off, probe radiance halved) after their six radiance faces; the
        // cosine convolution reads it instead of the radiance capture.
        private readonly uint[] _probeIrradianceCaptureCubes = new uint[2];
        private readonly int[] _probeIrradianceCaptureSizes = new int[2];
        private uint _defaultProbeIrradianceCube;
        private int _defaultProbeIrradianceSize;
        private int _irradiancePassLocation = -1;
        // Irradiance-pass faces captured since start (diagnostics).
        private long _probeIrradiancePassFaces;

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetProbeIrradianceShaderSources(GlProfileType profileType)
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
                uniform samplerCube uSourceCube;
                uniform int uFace;
                uniform int uMode;
                uniform float uSampleLod;
                in vec2 vUv;
                out vec4 outputColor;
                // GL cube-face texel -> direction (GLSL cube map convention, s/t in [-1, 1]).
                vec3 cubeDirection(int face, vec2 uv)
                {
                    float s = uv.x * 2.0 - 1.0;
                    float t = uv.y * 2.0 - 1.0;
                    if (face == 0) { return vec3(1.0, -t, -s); }
                    if (face == 1) { return vec3(-1.0, -t, s); }
                    if (face == 2) { return vec3(s, 1.0, t); }
                    if (face == 3) { return vec3(s, -1.0, -t); }
                    if (face == 4) { return vec3(s, -t, 1.0); }
                    return vec3(-s, -t, -1.0);
                }
                // The official irradiance pass renders the sky with blue_horizon/blue_density replaced by
                // their HSL lightness (llsettingsvo.cpp draw_color, RenderDesaturateIrradiance) so the
                // ambient light is not tinted blue. This port has one capture per cube, so sky texels
                // (written with alpha 0 by the probe sky pass; geometry writes 1) are desaturated to
                // their HSL lightness here instead.
                vec3 irradianceSource(vec3 direction)
                {
                    vec4 radiance = textureLod(uSourceCube, direction, uSampleLod);
                    float lightness = (max(radiance.r, max(radiance.g, radiance.b)) + min(radiance.r, min(radiance.g, radiance.b))) * 0.5;
                    return mix(radiance.rgb, vec3(lightness), clamp(1.0 - radiance.a, 0.0, 1.0));
                }
                vec3 irradiance(vec3 normal)
                {
                    // Cosine-weighted hemisphere sampling: a uniform average over samples drawn with
                    // the cosine distribution equals the normalized cosine integral. 64 samples at
                    // a blurred LOD are enough for the 1-4 px irradiance mips.
                    vec3 up = abs(normal.y) < 0.999 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
                    vec3 tangent = normalize(cross(up, normal));
                    vec3 bitangent = cross(normal, tangent);
                    const int sampleCount = 64;
                    vec3 sum = vec3(0.0);
                    for (int index = 0; index < sampleCount; index++)
                    {
                        float u1 = (float(index) + 0.5) / float(sampleCount);
                        float cosTheta = sqrt(u1);
                        float sinTheta = sqrt(max(0.0, 1.0 - cosTheta * cosTheta));
                        float phi = float(index) * 2.39996323;
                        vec3 direction = tangent * (cos(phi) * sinTheta)
                            + bitangent * (sin(phi) * sinTheta)
                            + normal * cosTheta;
                        sum += irradianceSource(direction);
                    }
                    return sum / float(sampleCount);
                }
                void main()
                {
                    vec3 direction = cubeDirection(uFace, vUv);
                    if (uMode == 0)
                    {
                        // Scratch copy of level 0 so the convolution can sample the cube while
                        // writing into the same cube's top mip levels; alpha keeps the sky marker.
                        outputColor = textureLod(uSourceCube, direction, 0.0);
                    }
                    else
                    {
                        outputColor = vec4(irradiance(direction), 1.0);
                    }
                }
                """;
            var compatibilityVertex = modernVertex
                .Replace("in vec2", "attribute vec2", StringComparison.Ordinal)
                .Replace("out vec2", "varying vec2", StringComparison.Ordinal);
            var compatibilityFragment = modernFragmentBody
                .Replace("in vec2", "varying vec2", StringComparison.Ordinal)
                .Replace("out vec4 outputColor;\n", string.Empty, StringComparison.Ordinal)
                .Replace("textureLod(", "textureCubeLod(", StringComparison.Ordinal)
                .Replace("outputColor", "gl_FragColor", StringComparison.Ordinal);
            return BuildPostShaderVariants(profileType, modernVertex, modernFragmentBody, compatibilityVertex, compatibilityFragment);
        }

        /// <summary>
        /// Diagnostics A/B: skips the cosine convolution so captured probes keep the plain mip chain
        /// (ambient returns to a directionless average at the lowest level). The <c>probeIrradiance</c>
        /// input action sets it; <c>frameLoop.probeIrradiance</c> reports the state.
        /// </summary>
        public void SetProbeIrradianceEnabled(bool enabled)
        {
            EnsureUiThread();
            if (_probeIrradianceEnabled == enabled)
            {
                return;
            }

            _probeIrradianceEnabled = enabled;
            DiagnosticsHub.Record("renderer", "Probe irradiance convolution toggled.", new { enabled });
            RequestNextFrameRendering();
        }

        private bool EnsureProbeIrradianceResources(OpenGlApi api, int size)
        {
            if (_probeIrradianceUnavailable)
            {
                return false;
            }

            if (api.GenFramebuffers is null || api.FramebufferTexture2D is null || api.CheckFramebufferStatus is null)
            {
                _probeIrradianceUnavailable = true;
                return false;
            }

            if (_probeIrradianceProgram == 0)
            {
                foreach (var sources in GetProbeIrradianceShaderSources(_glProfileType))
                {
                    try
                    {
                        _probeIrradianceProgram = CreateLinkedProgram(api, sources.VertexShader, sources.FragmentShader);
                        _probeIrradianceSourceLocation = api.GetUniformLocation(_probeIrradianceProgram, "uSourceCube");
                        _probeIrradianceFaceLocation = api.GetUniformLocation(_probeIrradianceProgram, "uFace");
                        _probeIrradianceModeLocation = api.GetUniformLocation(_probeIrradianceProgram, "uMode");
                        _probeIrradianceSampleLodLocation = api.GetUniformLocation(_probeIrradianceProgram, "uSampleLod");
                        break;
                    }
                    catch (NotSupportedException exception)
                    {
                        Trace.TraceWarning($"Probe irradiance shader unavailable: {exception.Message}");
                    }
                }

                if (_probeIrradianceProgram == 0)
                {
                    _probeIrradianceUnavailable = true;
                    DiagnosticsHub.Record("renderer", "Probe irradiance shader unavailable.");
                    return false;
                }
            }

            if (_probeIrradianceFramebuffer == 0)
            {
                api.GenFramebuffers!(1, out _probeIrradianceFramebuffer);
            }

            if (_probeIrradianceScratchCube == 0 || _probeIrradianceScratchSize != size)
            {
                DeleteProbeIrradianceScratch(api);
                api.GenTextures(1, out _probeIrradianceScratchCube);
                api.BindTexture(OpenGlApi.CubeMap, _probeIrradianceScratchCube);
                for (var face = 0; face < 6; face++)
                {
                    api.TexImage2D(
                        OpenGlApi.CubeMapPositiveX + (uint)face,
                        0,
                        OpenGlApi.Rgba,
                        size,
                        size,
                        0,
                        OpenGlApi.Rgba,
                        OpenGlApi.UnsignedByte,
                        IntPtr.Zero);
                }

                // Level 0 only; the copy and convolution sample it with an explicit LOD.
                api.TexParameteri(OpenGlApi.CubeMap, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
                api.TexParameteri(OpenGlApi.CubeMap, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
                api.TexParameteri(OpenGlApi.CubeMap, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
                api.TexParameteri(OpenGlApi.CubeMap, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
                _probeIrradianceScratchSize = size;
            }

            return true;
        }

        /// <summary>
        /// Replaces the smallest mip levels of a captured probe cube with cosine-convolved
        /// irradiance. Runs once per completed cube (region probes and the default probe). Sizes
        /// whose top three levels are not bigger than a few texels are left alone: a 64² cube's
        /// levels 4-6 are 16+4+1 texels per face, and larger capture sizes use the same three
        /// relative levels.
        /// </summary>
        /// <param name="sourceCube">
        /// The probe's separate irradiance-pass capture (ambient off, probe radiance halved; R28), with a
        /// mip chain. When 0, the captured radiance cube's level 0 is copied and convolved instead.
        /// </param>
        private void UpdateProbeIrradiance(OpenGlApi api, uint cubeTexture, int size, uint sourceCube = 0)
        {
            if (_probeIrradianceEnabled == false || size < 8 || EnsureProbeIrradianceResources(api, size) == false)
            {
                return;
            }

            var topLevel = (int)MathF.Log2(size);
            var firstLevel = Math.Max(1, topLevel - 2);
            if (firstLevel > topLevel)
            {
                return;
            }

            var stageStart = Stopwatch.GetTimestamp();
            api.BindVertexArray(_skyVertexArray);
            api.Disable(OpenGlApi.DepthTest);
            api.Disable(OpenGlApi.Blend);
            api.DepthMask(false);
            SetCullFace(api, false);
            api.UseProgram(_probeIrradianceProgram);
            api.Uniform1i(_probeIrradianceSourceLocation, 0);
            var sampleLod = MathF.Max(0f, topLevel - 4f);
            api.Uniform1f(_probeIrradianceSampleLodLocation, sampleLod);

            // Copy level 0 into the scratch cube, sampling the captured cube while rendering to a
            // different texture (the final passes render into the captured cube itself).
            api.BindFramebuffer(OpenGlApi.Framebuffer, _probeIrradianceFramebuffer);
            api.Viewport(0, 0, size, size);
            for (var face = 0; sourceCube == 0 && face < 6; face++)
            {
                api.FramebufferTexture2D!(
                    OpenGlApi.Framebuffer,
                    OpenGlApi.ColorAttachment0,
                    OpenGlApi.CubeMapPositiveX + (uint)face,
                    _probeIrradianceScratchCube,
                    0);
                if (api.CheckFramebufferStatus!(OpenGlApi.Framebuffer) != OpenGlApi.FramebufferComplete)
                {
                    continue;
                }

                api.ActiveTexture(OpenGlApi.Texture0);
                api.BindTexture(OpenGlApi.CubeMap, cubeTexture);
                api.Uniform1i(_probeIrradianceFaceLocation, face);
                api.Uniform1i(_probeIrradianceModeLocation, 0);
                api.DrawArrays(OpenGlApi.Triangles, 0, 3);
            }

            // Cosine-convolve the scratch cube into the captured cube's top mips.
            for (var level = firstLevel; level <= topLevel; level++)
            {
                var mipSize = Math.Max(1, size >> level);
                api.Viewport(0, 0, mipSize, mipSize);
                api.ActiveTexture(OpenGlApi.Texture0);
                api.BindTexture(OpenGlApi.CubeMap, sourceCube != 0 ? sourceCube : _probeIrradianceScratchCube);
                api.Uniform1i(_probeIrradianceModeLocation, 1);
                for (var face = 0; face < 6; face++)
                {
                    api.FramebufferTexture2D!(
                        OpenGlApi.Framebuffer,
                        OpenGlApi.ColorAttachment0,
                        OpenGlApi.CubeMapPositiveX + (uint)face,
                        cubeTexture,
                        level);
                    if (api.CheckFramebufferStatus!(OpenGlApi.Framebuffer) != OpenGlApi.FramebufferComplete)
                    {
                        continue;
                    }

                    api.Uniform1i(_probeIrradianceFaceLocation, face);
                    api.DrawArrays(OpenGlApi.Triangles, 0, 3);
                }
            }

            // The callers rebind their own target right after this (the probe framebuffer for the
            // next slot, or the main framebuffer at the end of the default-probe capture).
            api.BindFramebuffer(OpenGlApi.Framebuffer, 0);
            api.ActiveTexture(OpenGlApi.Texture0);
            // Put the depth state back. Leaving GL_DEPTH_TEST off made the main pass that followed draw its static
            // opaque geometry in material order without depth testing: near trees, facades and worn hair vanished
            // behind farther buildings for one frame on every probe refresh (the reported flicker).
            api.Enable(OpenGlApi.DepthTest);
            api.DepthMask(true);
            InvalidateBlendStateCache();
            _probeIrradianceUpdates++;
            Interlocked.Exchange(ref _probeIrradianceLastMilliseconds, (long)Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds);
        }

        private long _probeIrradianceLastMilliseconds;

        /// <summary>
        /// Creates (or keeps) an RGBA8 cube with a full mip chain for a probe's irradiance-pass capture
        /// (R28). The convolution samples its blurred mips.
        /// </summary>
        private static uint EnsureIrradianceCaptureCube(OpenGlApi api, ref uint cube, ref int cubeSize, int size)
        {
            if (cube != 0 && cubeSize == size)
            {
                return cube;
            }

            if (cube != 0)
            {
                api.DeleteTextures(1, ref cube);
            }

            api.GenTextures(1, out cube);
            api.BindTexture(OpenGlApi.CubeMap, cube);
            for (var face = 0; face < 6; face++)
            {
                api.TexImage2D(OpenGlApi.CubeMapPositiveX + (uint)face, 0, OpenGlApi.Rgba, size, size, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, IntPtr.Zero);
            }

            api.TexParameteri(OpenGlApi.CubeMap, OpenGlApi.TextureMinFilter, OpenGlApi.LinearMipmapLinear);
            api.TexParameteri(OpenGlApi.CubeMap, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.CubeMap, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.CubeMap, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            api.GenerateMipmap?.Invoke(OpenGlApi.CubeMap);
            cubeSize = size;
            return cube;
        }

        private void DeleteProbeIrradianceScratch(OpenGlApi api)
        {
            if (_probeIrradianceScratchCube != 0)
            {
                api.DeleteTextures(1, ref _probeIrradianceScratchCube);
            }

            _probeIrradianceScratchCube = 0;
            _probeIrradianceScratchSize = 0;
        }

        private void DeleteProbeIrradianceResources(OpenGlApi api)
        {
            DeleteProbeIrradianceScratch(api);
            for (var slot = 0; slot < _probeIrradianceCaptureCubes.Length; slot++)
            {
                if (_probeIrradianceCaptureCubes[slot] != 0)
                {
                    api.DeleteTextures(1, ref _probeIrradianceCaptureCubes[slot]);
                }

                _probeIrradianceCaptureCubes[slot] = 0;
                _probeIrradianceCaptureSizes[slot] = 0;
            }

            if (_defaultProbeIrradianceCube != 0)
            {
                api.DeleteTextures(1, ref _defaultProbeIrradianceCube);
            }

            _defaultProbeIrradianceCube = 0;
            _defaultProbeIrradianceSize = 0;
            if (_probeIrradianceFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _probeIrradianceFramebuffer);
            }
            if (_probeIrradianceProgram != 0)
            {
                api.DeleteProgram(_probeIrradianceProgram);
            }

            _probeIrradianceFramebuffer = 0;
            _probeIrradianceProgram = 0;
            _probeIrradianceUnavailable = false;
            _probeIrradianceUpdates = 0;
        }
    }
}
