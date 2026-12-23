using System.Diagnostics;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// GPU ballast: a measurement load that costs GPU time and next to no CPU time (<c>gpuStress ballast=n</c>).
    /// <para>The development laptop's GPU lowers its clock when a frame leaves head-room under vsync, so at 60 FPS
    /// every stage time stretches to the same share of the frame and a saving cannot be seen. <c>gpuStress
    /// repeat=n</c> gets past vsync by drawing the scene pass n times, but that multiplies the render thread's work
    /// too, and from repeat 5 the lite frame is bound by the CPU, not the GPU. The ballast instead draws
    /// <see cref="GpuBallastDraws"/> full-target triangles of pure arithmetic into its own small target at the start
    /// of the frame: one uniform and one draw call each. With enough of them the frame is past one refresh, the GPU
    /// runs at full clock, the render thread is idle most of the frame, and both the frame rate and the scene
    /// pass's timer queries measure the scene's own GPU cost.</para>
    /// <para>It runs inside the dynamic resolution's GPU frame, so with that controller on the viewer also behaves
    /// as it would on a GPU that much slower (scale and lite detail drop).</para>
    /// </summary>
    public sealed partial class WorldViewport
    {
        private const int GpuBallastTargetSize = 1024;
        private const int MaximumGpuBallastDraws = 512;

        private int _gpuBallastDraws;
        private uint _gpuBallastProgram;
        private uint _gpuBallastFramebuffer;
        private uint _gpuBallastTexture;
        private int _gpuBallastSeedLocation = -1;
        private bool _gpuBallastUnavailable;
        private int _gpuBallastFrame;

        /// <summary>Ballast draws a frame (0 = off). Each is 48 vec4 sine steps on 1024 x 1024 pixels.</summary>
        public int GpuBallastDraws
        {
            get => _gpuBallastDraws;
            set
            {
                EnsureUiThread();
                var next = Math.Clamp(value, 0, MaximumGpuBallastDraws);
                if (next == _gpuBallastDraws)
                {
                    return;
                }

                _gpuBallastDraws = next;
                DiagnosticsHub.Record("renderer", "GPU ballast changed.", new { draws = next });
                RequestNextFrameRendering();
            }
        }

        /// <summary>Called before the frame binds its own target: leaves the framebuffer, viewport and program for it to set.</summary>
        private void DrawGpuBallast(OpenGlApi api)
        {
            if (_gpuBallastDraws <= 0 || _snapshotFrame == true || _skyVertexArray == 0 || EnsureGpuBallast(api) == false)
            {
                return;
            }

            api.BindFramebuffer(OpenGlApi.Framebuffer, _gpuBallastFramebuffer);
            api.Viewport(0, 0, GpuBallastTargetSize, GpuBallastTargetSize);
            api.UseProgram(_gpuBallastProgram);
            api.BindVertexArray(_skyVertexArray);
            _gpuBallastFrame = (_gpuBallastFrame + 1) & 1023;
            for (var draw = 0; draw < _gpuBallastDraws; draw++)
            {
                // A different seed per draw, so no two draws write the same picture.
                api.Uniform1f(_gpuBallastSeedLocation, (_gpuBallastFrame + (draw * 0.37f)) * 0.001f);
                api.DrawArrays(OpenGlApi.Triangles, 0, 3);
            }
        }

        private bool EnsureGpuBallast(OpenGlApi api)
        {
            if (_gpuBallastProgram != 0 && _gpuBallastFramebuffer != 0)
            {
                return true;
            }

            if (_gpuBallastUnavailable == true
                || api.GenFramebuffers is null
                || api.FramebufferTexture2D is null
                || api.CheckFramebufferStatus is null)
            {
                return false;
            }

            const string Vertex = """
                in vec2 aPosition;
                out vec2 vUv;
                void main()
                {
                    vUv = aPosition * 0.5 + 0.5;
                    gl_Position = vec4(aPosition, 0.0, 1.0);
                }
                """;
            const string Fragment = """
                uniform float uSeed;
                in vec2 vUv;
                out vec4 outputColor;
                void main()
                {
                    vec4 value = vec4(vUv, uSeed, 0.5);
                    for (int step = 0; step < 48; step++)
                    {
                        value = fract(sin(value.yzwx * 12.9898 + value) * 43758.5453 + 0.1);
                    }
                    outputColor = value;
                }
                """;
            (string Name, string VertexShader, string FragmentShader)[] dialects =
            [
                ("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + Vertex, "#version 300 es\nprecision highp float;\n" + Fragment),
                ("GLSL 1.50", "#version 150\n" + Vertex, "#version 150\n" + Fragment),
            ];
            var errors = new List<string>();
            foreach (var sources in dialects)
            {
                try
                {
                    _gpuBallastProgram = CreateLinkedProgram(api, sources.VertexShader, sources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    errors.Add($"{sources.Name}: {exception.Message}");
                }
            }

            if (_gpuBallastProgram == 0)
            {
                _gpuBallastUnavailable = true;
                Trace.TraceWarning($"GPU ballast shader unavailable: {string.Join(" | ", errors)}");
                return false;
            }

            _gpuBallastSeedLocation = api.GetUniformLocation(_gpuBallastProgram, "uSeed");
            api.GenTextures(1, out _gpuBallastTexture);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, _gpuBallastTexture);
            api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, GpuBallastTargetSize, GpuBallastTargetSize, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
            api.BindTexture(OpenGlApi.Texture2D, 0);
            api.GenFramebuffers(1, out _gpuBallastFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _gpuBallastFramebuffer);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _gpuBallastTexture, 0);
            var status = api.CheckFramebufferStatus(OpenGlApi.Framebuffer);
            if (status != OpenGlApi.FramebufferComplete)
            {
                DeleteGpuBallast(api);
                _gpuBallastUnavailable = true;
                Trace.TraceWarning($"GPU ballast target unavailable: status 0x{status:X}.");
                return false;
            }

            return true;
        }

        private void DeleteGpuBallast(OpenGlApi api)
        {
            if (_gpuBallastFramebuffer != 0 && api.DeleteFramebuffers is not null)
            {
                api.DeleteFramebuffers(1, ref _gpuBallastFramebuffer);
            }

            if (_gpuBallastTexture != 0)
            {
                api.DeleteTextures(1, ref _gpuBallastTexture);
            }

            if (_gpuBallastProgram != 0)
            {
                api.DeleteProgram(_gpuBallastProgram);
            }

            _gpuBallastFramebuffer = 0;
            _gpuBallastTexture = 0;
            _gpuBallastProgram = 0;
        }
    }
}
