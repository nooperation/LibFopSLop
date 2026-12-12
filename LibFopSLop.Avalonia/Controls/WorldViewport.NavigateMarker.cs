using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// The walk_to destination blob (LLHUDEffectBlob created by LLToolPie::walkToClickedLocation,
    /// lltoolpie.cpp:626-631): a camera-facing dot at the clicked point, pixelSize 5 (10 px across),
    /// colour (170,210,190), with alpha fading linearly to zero over 3 s. The official draws it with the
    /// depth test disabled over the scene (LLHUDObject::renderAll, llhudobject.cpp:279) using the soft
    /// "Camera_Drag_Dot" image; this pass uses a procedural radial falloff. The fade is driven by the
    /// render clock, so the diagnostics freezeTime action pins the dot's phase for A/B captures.
    /// </summary>
    public sealed partial class WorldViewport
    {
        // walkToClickedLocation: mAutoPilotDestination->setPixelSize(5), setColor(170,210,190),
        // setDuration(3.f) (lltoolpie.cpp:626-631); the parameters live in WorldNavigateMarker.
        private uint _navigateMarkerProgram;
        private uint _navigateMarkerVertexArray;
        private uint _navigateMarkerVertexBuffer;
        private int _navigateMarkerViewProjectionLocation = -1;
        private int _navigateMarkerColorLocation = -1;
        // Six vertices, five floats each (x, y, z, cornerX, cornerY).
        private readonly float[] _navigateMarkerVertices = new float[6 * 5];
        private Vector3? _navigateMarkerTargetSl;
        private float _navigateMarkerShownAt;
        private float _navigateMarkerDuration = WorldNavigateMarker.DurationSeconds;
        private int _navigateMarkerLastVertexCount;

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetNavigateMarkerShaderSources(
            GlProfileType profileType)
        {
            const string ModernVertex = """
                in vec3 aPosition;
                in vec2 aTextureCoordinate;
                uniform mat4 uViewProjection;
                out vec2 vCorner;
                void main()
                {
                    vCorner = aTextureCoordinate;
                    gl_Position = uViewProjection * vec4(aPosition, 1.0);
                }
                """;
            const string ModernFragment = """
                in vec2 vCorner;
                uniform vec4 uColor;
                out vec4 outputColor;
                void main()
                {
                    // Camera_Drag_Dot is a soft round dot: solid centre, falloff to the quad edge.
                    float alpha = (1.0 - smoothstep(0.35, 1.0, length(vCorner))) * uColor.a;
                    if (alpha <= 0.001)
                    {
                        discard;
                    }

                    outputColor = vec4(uColor.rgb, alpha);
                }
                """;
            const string CompatibilityVertex = """
                attribute vec3 aPosition;
                attribute vec2 aTextureCoordinate;
                uniform mat4 uViewProjection;
                varying vec2 vCorner;
                void main()
                {
                    vCorner = aTextureCoordinate;
                    gl_Position = uViewProjection * vec4(aPosition, 1.0);
                }
                """;
            const string CompatibilityFragment = """
                varying vec2 vCorner;
                uniform vec4 uColor;
                void main()
                {
                    float alpha = (1.0 - smoothstep(0.35, 1.0, length(vCorner))) * uColor.a;
                    if (alpha <= 0.001)
                    {
                        discard;
                    }

                    gl_FragColor = vec4(uColor.rgb, alpha);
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

        private void CreateNavigateMarkerResources(OpenGlApi api, GlProfileType profileType)
        {
            var shaderErrors = new List<string>();
            foreach (var shaderSources in GetNavigateMarkerShaderSources(profileType))
            {
                try
                {
                    _navigateMarkerProgram = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }

            if (_navigateMarkerProgram == 0)
            {
                System.Diagnostics.Trace.TraceWarning($"Navigate marker shader unavailable. {string.Join(" | ", shaderErrors)}");
                return;
            }

            _navigateMarkerViewProjectionLocation = api.GetUniformLocation(_navigateMarkerProgram, "uViewProjection");
            _navigateMarkerColorLocation = api.GetUniformLocation(_navigateMarkerProgram, "uColor");
            api.GenVertexArrays(1, out _navigateMarkerVertexArray);
            api.BindVertexArray(_navigateMarkerVertexArray);
            api.GenBuffers(1, out _navigateMarkerVertexBuffer);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _navigateMarkerVertexBuffer);
            const int stride = 5 * sizeof(float);
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, stride, IntPtr.Zero);
            api.EnableVertexAttribArray(2);
            api.VertexAttribPointer(2, 2, OpenGlApi.Float, false, stride, new IntPtr(3 * sizeof(float)));
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
        }

        private void DeleteNavigateMarkerResources(OpenGlApi api)
        {
            if (_navigateMarkerProgram != 0)
            {
                api.DeleteProgram(_navigateMarkerProgram);
                _navigateMarkerProgram = 0;
            }

            if (_navigateMarkerVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _navigateMarkerVertexBuffer);
                _navigateMarkerVertexBuffer = 0;
            }

            if (_navigateMarkerVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _navigateMarkerVertexArray);
                _navigateMarkerVertexArray = 0;
            }

            _navigateMarkerTargetSl = null;
        }

        /// <summary>Shows the destination blob at a region-local SL position; it fades out over the duration.</summary>
        private void ShowNavigateMarker(Vector3 targetSl, float durationSeconds = WorldNavigateMarker.DurationSeconds)
        {
            _navigateMarkerTargetSl = targetSl;
            _navigateMarkerShownAt = _shaderTimeSeconds;
            _navigateMarkerDuration = MathF.Max(0.01f, durationSeconds);
        }

        /// <summary>Diagnostics: show or clear the marker directly, without a double click.</summary>
        public void ShowNavigateMarkerForDiagnostics(Vector3 targetSl)
        {
            EnsureUiThread();
            ShowNavigateMarker(targetSl);
            RequestNextFrameRendering();
        }

        public void ClearNavigateMarker()
        {
            EnsureUiThread();
            _navigateMarkerTargetSl = null;
            RequestNextFrameRendering();
        }

        /// <summary>
        /// Draws the destination dot as a pixel-sized camera-facing quad after the beam, with the depth
        /// test disabled like the official HUD pass, so the marker stays visible through walls.
        /// </summary>
        private void DrawNavigateMarker(
            OpenGlApi api,
            Matrix4x4 viewProjection,
            Vector3 cameraPosition,
            Vector3 cameraFocus,
            int pixelHeight)
        {
            _navigateMarkerLastVertexCount = 0;
            if (_navigateMarkerProgram == 0 || _navigateMarkerTargetSl is not { } targetSl || pixelHeight <= 0)
            {
                return;
            }

            var age = _shaderTimeSeconds - _navigateMarkerShownAt;
            if (age < 0 || age >= _navigateMarkerDuration)
            {
                _navigateMarkerTargetSl = null;
                return;
            }

            var forward = cameraFocus - cameraPosition;
            if (forward.LengthSquared() < 0.000001f)
            {
                return;
            }

            forward = Vector3.Normalize(forward);
            var center = SecondLifeCoordinates.ToRenderPosition(targetSl);
            var depth = Vector3.Dot(center - cameraPosition, forward);
            if (depth <= 0.05f)
            {
                return;
            }

            // LLViewerCamera::getPixelVectors: the half-height at the dot's depth is
            // depth * tan(fov/2), over pixelHeight/2 pixels.
            const float fieldOfView = MathF.PI / 3f;
            var half = WorldNavigateMarker.HalfExtentMeters(depth, pixelHeight, fieldOfView);
            if (half <= 0f)
            {
                return;
            }

            var upHint = SecondLifeCoordinates.ToRenderPosition(Vector3.UnitZ);
            var right = Vector3.Cross(forward, upHint);
            right = right.LengthSquared() < 0.000001f ? Vector3.UnitX : Vector3.Normalize(right);
            var up = Vector3.Normalize(Vector3.Cross(right, forward));
            var rx = right * half;
            var uy = up * half;
            var a = center - rx - uy;
            var b = center + rx - uy;
            var c = center + rx + uy;
            var d = center - rx + uy;
            var offset = 0;
            AddMarkerVertex(a, -1f, -1f);
            AddMarkerVertex(b, 1f, -1f);
            AddMarkerVertex(c, 1f, 1f);
            AddMarkerVertex(a, -1f, -1f);
            AddMarkerVertex(c, 1f, 1f);
            AddMarkerVertex(d, -1f, 1f);
            _navigateMarkerLastVertexCount = 6;

            // clamp_rescale(time, 0, duration, 255, 0).
            var alpha = WorldNavigateMarker.AlphaAt(age, _navigateMarkerDuration);
            api.UseProgram(_navigateMarkerProgram);
            api.UniformMatrix4fv(_navigateMarkerViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.Uniform4f(
                _navigateMarkerColorLocation,
                WorldNavigateMarker.Color.X,
                WorldNavigateMarker.Color.Y,
                WorldNavigateMarker.Color.Z,
                alpha);
            api.BindVertexArray(_navigateMarkerVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _navigateMarkerVertexBuffer);
            var handle = GCHandle.Alloc(_navigateMarkerVertices, GCHandleType.Pinned);
            try
            {
                api.BufferData(
                    OpenGlApi.ArrayBuffer,
                    new IntPtr(offset * sizeof(float)),
                    handle.AddrOfPinnedObject(),
                    OpenGlApi.DynamicDraw);
            }
            finally
            {
                handle.Free();
            }

            // LLHUDObject::renderAll disables depth testing for every HUD object, so the dot is not
            // occluded by the world.
            api.Disable(OpenGlApi.DepthTest);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            api.Disable(OpenGlApi.CullFaceCapability);
            api.DrawArrays(OpenGlApi.Triangles, 0, 6);
            api.Enable(OpenGlApi.CullFaceCapability);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthMask(true);
            api.Disable(OpenGlApi.Blend);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);

            void AddMarkerVertex(Vector3 position, float cornerX, float cornerY)
            {
                _navigateMarkerVertices[offset] = position.X;
                _navigateMarkerVertices[offset + 1] = position.Y;
                _navigateMarkerVertices[offset + 2] = position.Z;
                _navigateMarkerVertices[offset + 3] = cornerX;
                _navigateMarkerVertices[offset + 4] = cornerY;
                offset += 5;
            }
        }
    }
}
