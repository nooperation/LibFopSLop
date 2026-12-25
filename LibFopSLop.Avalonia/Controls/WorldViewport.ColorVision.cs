using System.Diagnostics;
using Avalonia;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// The last pass over the finished picture, HUDs and name tags included, that changes its colours for people who see some of them
    /// badly (<see cref="ColorVision"/>). Without a mode it does nothing at all. Snapshots and films keep the true colours.
    /// </summary>
    public sealed partial class WorldViewport
    {
        public static readonly StyledProperty<ColorVisionMode> ColorVisionModeProperty =
            AvaloniaProperty.Register<WorldViewport, ColorVisionMode>(nameof(ColorVisionMode));

        public static readonly StyledProperty<int> ColorVisionStrengthProperty =
            AvaloniaProperty.Register<WorldViewport, int>(nameof(ColorVisionStrength), 100);

        private uint _colorVisionProgram;
        private uint _colorVisionTexture;
        private uint _colorVisionFramebuffer;
        private int _colorVisionWidth;
        private int _colorVisionHeight;
        private int _colorVisionSceneLocation = -1;
        private int _colorVisionRedLocation = -1;
        private int _colorVisionGreenLocation = -1;
        private int _colorVisionBlueLocation = -1;
        private bool _colorVisionUnavailable;
        private float _colorVisionMilliseconds;

        public ColorVisionMode ColorVisionMode
        {
            get => GetValue(ColorVisionModeProperty);
            set => SetValue(ColorVisionModeProperty, value);
        }

        /// <summary>In percent.</summary>
        public int ColorVisionStrength
        {
            get => GetValue(ColorVisionStrengthProperty);
            set => SetValue(ColorVisionStrengthProperty, value);
        }

        /// <summary>Whether the pass ran, and what it cost the render thread (diagnostics).</summary>
        public (bool Runs, float Milliseconds) ColorVisionCost => (_colorVisionFramebuffer != 0, _colorVisionMilliseconds);

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetColorVisionShaderSources(GlProfileType profileType)
        {
            return BuildDofVariants(profileType, """
                uniform sampler2D uSceneTexture;
                uniform vec3 uRed;
                uniform vec3 uGreen;
                uniform vec3 uBlue;
                in vec2 vUv;
                out vec4 outputColor;
                void main()
                {
                    vec4 seen = texture(uSceneTexture, vUv);
                    vec3 light = mix(seen.rgb / 12.92, pow((seen.rgb + 0.055) / 1.055, vec3(2.4)), step(vec3(0.04045), seen.rgb));
                    light = clamp(vec3(dot(uRed, light), dot(uGreen, light), dot(uBlue, light)), 0.0, 1.0);
                    outputColor = vec4(mix(light * 12.92, 1.055 * pow(light, vec3(0.41666)) - 0.055, step(vec3(0.0031308), light)), seen.a);
                }
                """);
        }

        private void DrawColorVision(OpenGlApi api, int framebuffer, int width, int height)
        {
            if (_snapshotFrame)
            {
                return;
            }

            if (ColorVision.Matrix(_colorVisionMode, _colorVisionStrength) is not { } matrix)
            {
                DeleteColorVisionTarget(api);
                return;
            }

            if (EnsureColorVision(api, width, height) == false)
            {
                return;
            }

            var started = Stopwatch.GetTimestamp();
            api.Disable(OpenGlApi.ScissorTest);
            api.BindFramebuffer(OpenGlApi.ReadFramebuffer, checked((uint)framebuffer));
            api.BindFramebuffer(OpenGlApi.DrawFramebuffer, _colorVisionFramebuffer);
            api.BlitFramebuffer!(0, 0, width, height, 0, 0, width, height, OpenGlApi.ColorBufferBit, checked((uint)OpenGlApi.Nearest));
            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, width, height);
            api.UseProgram(_colorVisionProgram);
            api.BindVertexArray(_skyVertexArray);
            api.Disable(OpenGlApi.DepthTest);
            api.Disable(OpenGlApi.Blend);
            api.DepthMask(false);
            SetCullFace(api, false);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, _colorVisionTexture);
            api.Uniform1i(_colorVisionSceneLocation, 0);
            api.Uniform3f(_colorVisionRedLocation, matrix.Red.X, matrix.Red.Y, matrix.Red.Z);
            api.Uniform3f(_colorVisionGreenLocation, matrix.Green.X, matrix.Green.Y, matrix.Green.Z);
            api.Uniform3f(_colorVisionBlueLocation, matrix.Blue.X, matrix.Blue.Y, matrix.Blue.Z);
            api.DrawArrays(OpenGlApi.Triangles, 0, 3);
            api.DepthMask(true);
            api.Enable(OpenGlApi.DepthTest);
            SetCullFace(api, true);
            _colorVisionMilliseconds = (float)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }

        private bool EnsureColorVision(OpenGlApi api, int width, int height)
        {
            if (_colorVisionUnavailable || width <= 0 || height <= 0 || _skyVertexArray == 0)
            {
                return false;
            }

            if (_colorVisionFramebuffer != 0 && _colorVisionWidth == width && _colorVisionHeight == height)
            {
                return true;
            }

            if (api.BlitFramebuffer is null || api.GenFramebuffers is null || api.FramebufferTexture2D is null || api.CheckFramebufferStatus is null
                || EnsureColorVisionProgram(api) == false)
            {
                _colorVisionUnavailable = true;
                DiagnosticsHub.Record("renderer", "The colours cannot be changed on this graphics driver.");
                return false;
            }

            DeleteColorVisionTarget(api);
            api.GenTextures(1, out _colorVisionTexture);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, _colorVisionTexture);
            api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, width, height, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, IntPtr.Zero);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            api.GenFramebuffers(1, out _colorVisionFramebuffer);
            api.BindFramebuffer(OpenGlApi.Framebuffer, _colorVisionFramebuffer);
            api.FramebufferTexture2D(OpenGlApi.Framebuffer, OpenGlApi.ColorAttachment0, OpenGlApi.Texture2D, _colorVisionTexture, 0);
            if (api.CheckFramebufferStatus(OpenGlApi.Framebuffer) != OpenGlApi.FramebufferComplete)
            {
                DeleteColorVisionTarget(api);
                _colorVisionUnavailable = true;
                return false;
            }

            _colorVisionWidth = width;
            _colorVisionHeight = height;
            return true;
        }

        private bool EnsureColorVisionProgram(OpenGlApi api)
        {
            if (_colorVisionProgram != 0)
            {
                return true;
            }

            foreach (var sources in GetColorVisionShaderSources(_glProfileType))
            {
                try
                {
                    _colorVisionProgram = CreateLinkedProgram(api, sources.VertexShader, sources.FragmentShader);
                    _colorVisionSceneLocation = api.GetUniformLocation(_colorVisionProgram, "uSceneTexture");
                    _colorVisionRedLocation = api.GetUniformLocation(_colorVisionProgram, "uRed");
                    _colorVisionGreenLocation = api.GetUniformLocation(_colorVisionProgram, "uGreen");
                    _colorVisionBlueLocation = api.GetUniformLocation(_colorVisionProgram, "uBlue");
                    return true;
                }
                catch (NotSupportedException exception)
                {
                    Trace.TraceWarning($"Colour vision shader unavailable ({sources.Name}): {exception.Message}");
                }
            }

            return false;
        }

        private void DeleteColorVisionTarget(OpenGlApi api)
        {
            if (_colorVisionFramebuffer != 0)
            {
                api.DeleteFramebuffers?.Invoke(1, ref _colorVisionFramebuffer);
                _colorVisionFramebuffer = 0;
            }

            if (_colorVisionTexture != 0)
            {
                api.DeleteTextures(1, ref _colorVisionTexture);
                _colorVisionTexture = 0;
            }
        }

        private void DeleteColorVisionResources(OpenGlApi api)
        {
            DeleteColorVisionTarget(api);
            if (_colorVisionProgram != 0)
            {
                api.DeleteProgram(_colorVisionProgram);
                _colorVisionProgram = 0;
            }
        }

        /// <summary>After the graphics context was lost, and everything in it.</summary>
        private void ForgetColorVisionResources()
        {
            _colorVisionProgram = 0;
            _colorVisionTexture = 0;
            _colorVisionFramebuffer = 0;
            _colorVisionUnavailable = false;
        }
    }
}
