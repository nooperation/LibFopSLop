using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Parcel ban/pass lines, ported from LLViewerParcelMgr::renderCollisionSegments and
    /// renderOneSegment (llglsandbox.cpp:362-660): each boundary edge of the simulator's blocked-cell
    /// bitmap becomes a vertical wall from the terrain to +50 m (+5000 m when banned), textured with
    /// the official yellow stripe pattern (green L$ stripes when the parcel sells passes). Alpha
    /// follows the official 5–13 m distance ramp around the avatar. The collision state comes from
    /// the client's ParcelCollisionReceivedEvent and expires after ten seconds.
    /// </summary>
    public sealed partial class WorldViewport
    {
        public static readonly StyledProperty<WorldParcelBanLines?> BanLinesProperty =
            AvaloniaProperty.Register<WorldViewport, WorldParcelBanLines?>(nameof(BanLines));

        private uint _banLineProgram;
        private uint _banLineVertexArray;
        private uint _banLineVertexBuffer;
        private int _banLineViewProjectionLocation = -1;
        private int _banLineTextureLocation = -1;
        private uint _banLineBlockedTexture;
        private uint _banLinePassTexture;
        private readonly List<float> _banLineVertices = [];
        private float[] _banLineData = [];
        private int _banLineVertexCount;
        private WorldParcelBanLines? _builtBanLines;
        private Vector3 _builtBanLineAgentPosition;
        private int _banLineLastVertexCount;
        private int _banLineLastSegmentCount;
        private bool _banLineLastVisible;

        public WorldParcelBanLines? BanLines
        {
            get => GetValue(BanLinesProperty);
            set => SetValue(BanLinesProperty, value);
        }

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetBanLineShaderSources(
            GlProfileType profileType)
        {
            const string ModernVertex = """
                in vec3 aPosition;
                in vec4 aColor;
                in vec2 aTextureCoordinate;
                uniform mat4 uViewProjection;
                out vec4 vColor;
                out vec2 vTextureCoordinate;
                void main()
                {
                    vColor = aColor;
                    vTextureCoordinate = aTextureCoordinate;
                    gl_Position = uViewProjection * vec4(aPosition, 1.0);
                }
                """;
            const string ModernFragment = """
                uniform sampler2D uTexture;
                in vec4 vColor;
                in vec2 vTextureCoordinate;
                out vec4 outputColor;
                void main()
                {
                    vec4 texel = texture(uTexture, vTextureCoordinate);
                    float alpha = texel.a * vColor.a;
                    if (alpha <= 0.004)
                    {
                        discard;
                    }

                    outputColor = vec4(texel.rgb * vColor.rgb, alpha);
                }
                """;
            const string CompatibilityVertex = """
                attribute vec3 aPosition;
                attribute vec4 aColor;
                attribute vec2 aTextureCoordinate;
                uniform mat4 uViewProjection;
                varying vec4 vColor;
                varying vec2 vTextureCoordinate;
                void main()
                {
                    vColor = aColor;
                    vTextureCoordinate = aTextureCoordinate;
                    gl_Position = uViewProjection * vec4(aPosition, 1.0);
                }
                """;
            const string CompatibilityFragment = """
                uniform sampler2D uTexture;
                varying vec4 vColor;
                varying vec2 vTextureCoordinate;
                void main()
                {
                    vec4 texel = texture2D(uTexture, vTextureCoordinate);
                    float alpha = texel.a * vColor.a;
                    if (alpha <= 0.004)
                    {
                        discard;
                    }

                    gl_FragColor = vec4(texel.rgb * vColor.rgb, alpha);
                }
                """;

            var shaderSources = new List<(string Name, string VertexShader, string FragmentShader)>();
            if (profileType == GlProfileType.OpenGLES)
            {
                shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + ModernVertex, "#version 300 es\nprecision mediump float;\n" + ModernFragment));
                shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + CompatibilityVertex, "#version 100\nprecision mediump float;\n" + CompatibilityFragment));
                return shaderSources;
            }

            shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + ModernVertex, "#version 300 es\nprecision mediump float;\n" + ModernFragment));
            shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + CompatibilityVertex, "#version 100\nprecision mediump float;\n" + CompatibilityFragment));
            shaderSources.Add(("GLSL 1.50", "#version 150\n" + ModernVertex, "#version 150\n" + ModernFragment));
            shaderSources.Add(("GLSL 1.20", "#version 120\n" + CompatibilityVertex, "#version 120\n" + CompatibilityFragment));
            return shaderSources;
        }

        private void CreateBanLineResources(OpenGlApi api, GlProfileType profileType)
        {
            var shaderErrors = new List<string>();
            foreach (var shaderSources in GetBanLineShaderSources(profileType))
            {
                try
                {
                    _banLineProgram = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }

            if (_banLineProgram == 0)
            {
                Trace.TraceWarning($"Ban-line shader unavailable. {string.Join(" | ", shaderErrors)}");
                return;
            }

            _banLineViewProjectionLocation = api.GetUniformLocation(_banLineProgram, "uViewProjection");
            _banLineTextureLocation = api.GetUniformLocation(_banLineProgram, "uTexture");
            api.GenVertexArrays(1, out _banLineVertexArray);
            api.BindVertexArray(_banLineVertexArray);
            api.GenBuffers(1, out _banLineVertexBuffer);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _banLineVertexBuffer);
            const int stride = 9 * sizeof(float);
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, stride, IntPtr.Zero);
            api.EnableVertexAttribArray(3);
            api.VertexAttribPointer(3, 4, OpenGlApi.Float, false, stride, new IntPtr(3 * sizeof(float)));
            api.EnableVertexAttribArray(2);
            api.VertexAttribPointer(2, 2, OpenGlApi.Float, false, stride, new IntPtr(7 * sizeof(float)));
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
        }

        private void DeleteBanLineResources(OpenGlApi api)
        {
            if (_banLineProgram != 0)
            {
                api.DeleteProgram(_banLineProgram);
                _banLineProgram = 0;
            }

            if (_banLineVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _banLineVertexBuffer);
                _banLineVertexBuffer = 0;
            }

            if (_banLineVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _banLineVertexArray);
                _banLineVertexArray = 0;
            }

            if (_banLineBlockedTexture != 0)
            {
                api.DeleteTextures(1, ref _banLineBlockedTexture);
                _banLineBlockedTexture = 0;
            }

            if (_banLinePassTexture != 0)
            {
                api.DeleteTextures(1, ref _banLinePassTexture);
                _banLinePassTexture = 0;
            }

            _builtBanLines = null;
            _banLineVertices.Clear();
            _banLineData = [];
            _banLineVertexCount = 0;
        }

        /// <summary>
        /// Two 256x256 stripe bands standing in for the viewer's world/NoEntryLines.png and
        /// world/NoEntryPassLines.png (local UI assets this repository does not redistribute). The
        /// band position and diagonal stripes match the originals' layout; the pass texture omits
        /// the painted "L$" glyphs.
        /// </summary>
        private void EnsureBanLineTextures(OpenGlApi api)
        {
            if (_banLineBlockedTexture != 0 && _banLinePassTexture != 0)
            {
                return;
            }

            _banLineBlockedTexture = CreateBanLineTexture(api, blocked: true);
            _banLinePassTexture = CreateBanLineTexture(api, blocked: false);
        }

        private static uint CreateBanLineTexture(OpenGlApi api, bool blocked)
        {
            const int size = 256;
            const int bandStart = 96;
            const int bandEnd = 160;
            var pixels = new byte[size * size * 4];
            for (var y = bandStart; y < bandEnd; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var stripe = (((x + y) / 24) & 1) == 0;
                    var index = ((y * size) + x) * 4;
                    if (blocked == true)
                    {
                        pixels[index] = stripe ? (byte)0xE8 : (byte)0xD5;
                        pixels[index + 1] = stripe ? (byte)0xE0 : (byte)0xC5;
                        pixels[index + 2] = stripe ? (byte)0x92 : (byte)0x4E;
                    }
                    else
                    {
                        pixels[index] = stripe ? (byte)0x9C : (byte)0x63;
                        pixels[index + 1] = stripe ? (byte)0xD8 : (byte)0xB0;
                        pixels[index + 2] = stripe ? (byte)0x7E : (byte)0x50;
                    }

                    pixels[index + 3] = 235;
                }
            }

            api.GenTextures(1, out var texture);
            api.BindTexture(OpenGlApi.Texture2D, texture);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.Repeat);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.Repeat);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, (int)OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, (int)OpenGlApi.Linear);
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                api.TexImage2D(
                    OpenGlApi.Texture2D,
                    0,
                    OpenGlApi.Rgba,
                    size,
                    size,
                    0,
                    OpenGlApi.Rgba,
                    OpenGlApi.UnsignedByte,
                    handle.AddrOfPinnedObject());
            }
            finally
            {
                handle.Free();
            }

            return texture;
        }

        private void RebuildBanLineGeometry(WorldParcelBanLines state, Vector3 agentPositionSl)
        {
            _banLineVertices.Clear();
            var segments = state.ExtractSegments();
            var wallHeight = state.Banned == true ? WorldParcelBanLines.BanHeight : WorldParcelBanLines.ParcelHeight;
            var origin = state.SceneOrigin;
            foreach (var segment in segments)
            {
                var x1 = origin.X + segment.X1;
                var y1 = origin.Y + segment.Y1;
                var x2 = origin.X + segment.X2;
                var y2 = origin.Y + segment.Y2;
                if (Scene?.TryGetLandHeight(x1, y1, out var z1) != true
                    || Scene.TryGetLandHeight(x2, y2, out var z2) != true)
                {
                    continue;
                }

                // renderCollisionSegments' 5-13 m alpha ramp around the agent (5 m^2 .. 169 m^2).
                float dx;
                float dy;
                if (segment.Vertical == false)
                {
                    dx = agentPositionSl.X < x1
                        ? agentPositionSl.X - x1
                        : agentPositionSl.X > x2
                            ? agentPositionSl.X - x2
                            : 0f;
                    dy = (agentPositionSl.Y - y1) + 5f;
                }
                else
                {
                    dx = (agentPositionSl.X - x1) + 5f;
                    dy = agentPositionSl.Y < y1
                        ? agentPositionSl.Y - y1
                        : agentPositionSl.Y > y2
                            ? agentPositionSl.Y - y2
                            : 0f;
                }

                var distanceSquared = (dx * dx) + (dy * dy);
                var alpha = distanceSquared < 25f
                    ? 0.95f
                    : distanceSquared > 169f
                        ? 0f
                        : 30f / distanceSquared;
                alpha = Math.Clamp(alpha, 0f, 0.95f);
                if (alpha <= 0.001f)
                {
                    continue;
                }

                var top = MathF.Max(z1, z2) + wallHeight;
                // The official maps the along-edge coordinate in 2 m tiles and the height as z*0.5.
                var u1 = (segment.Vertical == true ? y1 : x1) * 0.5f + 0.5f;
                var u2 = (segment.Vertical == true ? y2 : x2) * 0.5f + 0.5f;
                AddBanLineVertex(x1, y1, z1, 1f, 1f, 1f, alpha, u1, z1 * 0.5f);
                AddBanLineVertex(x2, y2, z2, 1f, 1f, 1f, alpha, u2, z2 * 0.5f);
                AddBanLineVertex(x2, y2, top, 1f, 1f, 1f, alpha, u2, top * 0.5f);
                AddBanLineVertex(x1, y1, z1, 1f, 1f, 1f, alpha, u1, z1 * 0.5f);
                AddBanLineVertex(x2, y2, top, 1f, 1f, 1f, alpha, u2, top * 0.5f);
                AddBanLineVertex(x1, y1, top, 1f, 1f, 1f, alpha, u1, top * 0.5f);
            }

            _banLineLastSegmentCount = segments.Count;
            // Snapshot once per rebuild; the draw path uploads this array every frame while visible.
            _banLineData = _banLineVertices.ToArray();
            _banLineVertexCount = _banLineData.Length / 9;
            _builtBanLines = state;
            _builtBanLineAgentPosition = agentPositionSl;
        }

        private void AddBanLineVertex(
            float x,
            float y,
            float z,
            float r,
            float g,
            float b,
            float a,
            float u,
            float v)
        {
            // The scene's terrain heights and the collision bitmap are in Second Life region space;
            // the overlay shader consumes render-space positions like the beam and effect passes.
            var position = SecondLifeCoordinates.ToRenderPosition(new Vector3(x, y, z));
            _banLineVertices.Add(position.X);
            _banLineVertices.Add(position.Y);
            _banLineVertices.Add(position.Z);
            _banLineVertices.Add(r);
            _banLineVertices.Add(g);
            _banLineVertices.Add(b);
            _banLineVertices.Add(a);
            _banLineVertices.Add(u);
            _banLineVertices.Add(v);
        }

        private void DrawBanLines(OpenGlApi api, Matrix4x4 viewProjection, Vector3 agentPositionSl)
        {
            _banLineLastVisible = false;
            _banLineLastVertexCount = 0;
            var state = BanLines;
            if (state is null
                || _banLineProgram == 0
                || state.Bitmap.Length < (WorldParcelBanLines.GridEdge * WorldParcelBanLines.GridEdge) / 8
                || Stopwatch.GetElapsedTime(state.ReceivedTimestamp).TotalSeconds > WorldParcelBanLines.VisibleSeconds)
            {
                return;
            }

            // The alpha ramp follows the avatar, so rebuild when it moves far enough during the
            // ten-second window (terrain heights and the bitmap itself are static).
            if (ReferenceEquals(state, _builtBanLines) == false
                || Vector3.DistanceSquared(agentPositionSl, _builtBanLineAgentPosition) > 0.0625f)
            {
                RebuildBanLineGeometry(state, agentPositionSl);
            }

            if (_banLineData.Length == 0)
            {
                return;
            }

            EnsureBanLineTextures(api);
            var passLines = state.UsePassList == true && state.Banned == false;
            api.UseProgram(_banLineProgram);
            api.UniformMatrix4fv(_banLineViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, passLines == true ? _banLinePassTexture : _banLineBlockedTexture);
            api.Uniform1i(_banLineTextureLocation, 0);
            api.BindVertexArray(_banLineVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _banLineVertexBuffer);
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(
                _banLineData,
                System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                api.BufferData(
                    OpenGlApi.ArrayBuffer,
                    new IntPtr(_banLineData.Length * sizeof(float)),
                    handle.AddrOfPinnedObject(),
                    OpenGlApi.DynamicDraw);
            }
            finally
            {
                handle.Free();
            }

            api.Enable(OpenGlApi.DepthTest);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            SetCullFace(api, false);
            // World vertices are render-space; the shader takes them directly (no uModel).
            api.DrawArrays(OpenGlApi.Triangles, 0, _banLineVertexCount);
            api.DepthMask(true);
            api.Disable(OpenGlApi.Blend);
            SetCullFace(api, true);
            _banLineLastVertexCount = _banLineVertexCount;
            _banLineLastVisible = true;
        }
    }
}
