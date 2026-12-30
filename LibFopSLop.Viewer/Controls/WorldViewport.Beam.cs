using System.Numerics;
using Avalonia;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// The grab tractor beam (LLVOAvatarSelf::idleUpdateTractorBeam creating LLHUDEffectBeam): five white
    /// dots stream from the avatar's hand to the grabbed object while the grab tool is active. The
    /// official source point is the left-wrist joint; this renderer does not expose named skeleton joints,
    /// so the presented self root plus a hand-height offset approximates it.
    /// </summary>
    public partial class WorldViewport
    {
        /// <summary>ShowSelectionBeam (official default on): the grab particle beam.</summary>
        public static readonly StyledProperty<bool> ShowSelectionBeamProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(ShowSelectionBeam), defaultValue: true);

        public bool ShowSelectionBeam
        {
            get => GetValue(ShowSelectionBeamProperty);
            set => SetValue(ShowSelectionBeamProperty, value);
        }
        private const float BeamSourceHeight = 1.05f;
        private static readonly Vector4 BeamColor = Vector4.One;

        private uint _beamProgram;
        private uint _beamVertexArray;
        private uint _beamVertexBuffer;
        private int _beamViewProjectionLocation = -1;
        private readonly WorldSelectionBeamDot[] _beamDots = new WorldSelectionBeamDot[WorldSelectionBeam.DotCount];
        // Six vertices per dot, nine floats each (x, y, z, r, g, b, a, cornerX, cornerY). The corner is
        // used by the fragment shader to cut each quad down to the circular silhouette of the official
        // unlit sphere dots (LLHUDEffectBeam renders gSphere with a flat colour, no lighting).
        private readonly float[] _beamVertices = new float[WorldSelectionBeam.DotCount * 6 * 9];
        private Vector3 _grabTargetSl;
        // Diagnostics for the last beam frame (exposed through /status frameLoop).
        private int _beamLastVertexCount;
        private Vector3 _beamLastSourceSl;
        private Vector3 _beamLastTargetSl;

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetBeamShaderSources(
            GlProfileType profileType)
        {
            const string ModernVertex = """
                in vec3 aPosition;
                in vec4 aColor;
                in vec2 aTextureCoordinate;
                uniform mat4 uViewProjection;
                out vec4 vColor;
                out vec2 vCorner;
                void main()
                {
                    vColor = aColor;
                    vCorner = aTextureCoordinate;
                    gl_Position = uViewProjection * vec4(aPosition, 1.0);
                }
                """;
            const string ModernFragment = """
                in vec4 vColor;
                in vec2 vCorner;
                out vec4 outputColor;
                void main()
                {
                    // The official dots are unlit spheres: flat colour inside the circular silhouette.
                    float radius = length(vCorner);
                    float edge = 1.0 - smoothstep(0.85, 1.0, radius);
                    if (edge <= 0.0)
                    {
                        discard;
                    }

                    outputColor = vec4(vColor.rgb, vColor.a * edge);
                }
                """;
            const string CompatibilityVertex = """
                attribute vec3 aPosition;
                attribute vec4 aColor;
                attribute vec2 aTextureCoordinate;
                uniform mat4 uViewProjection;
                varying vec4 vColor;
                varying vec2 vCorner;
                void main()
                {
                    vColor = aColor;
                    vCorner = aTextureCoordinate;
                    gl_Position = uViewProjection * vec4(aPosition, 1.0);
                }
                """;
            const string CompatibilityFragment = """
                varying vec4 vColor;
                varying vec2 vCorner;
                void main()
                {
                    float radius = length(vCorner);
                    float edge = 1.0 - smoothstep(0.85, 1.0, radius);
                    if (edge <= 0.0)
                    {
                        discard;
                    }

                    gl_FragColor = vec4(vColor.rgb, vColor.a * edge);
                }
                """;

            var shaderSources = new List<(string Name, string VertexShader, string FragmentShader)>();
            if (profileType == GlProfileType.OpenGLES)
            {
                shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + ModernVertex, "#version 300 es\nprecision highp float;\nprecision highp int;\n" + ModernFragment));
                shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + CompatibilityVertex, "#version 100\nprecision mediump float;\n" + CompatibilityFragment));
                return shaderSources;
            }

            shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + ModernVertex, "#version 300 es\nprecision highp float;\nprecision highp int;\n" + ModernFragment));
            shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + CompatibilityVertex, "#version 100\nprecision mediump float;\n" + CompatibilityFragment));
            shaderSources.Add(("GLSL 1.50", "#version 150\n" + ModernVertex, "#version 150\n" + ModernFragment));
            shaderSources.Add(("GLSL 1.20", "#version 120\n" + CompatibilityVertex, "#version 120\n" + CompatibilityFragment));
            return shaderSources;
        }

        private void CreateBeamResources(OpenGlApi api, GlProfileType profileType)
        {
            var shaderErrors = new List<string>();
            foreach (var shaderSources in GetBeamShaderSources(profileType))
            {
                try
                {
                    _beamProgram = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }

            if (_beamProgram == 0)
            {
                System.Diagnostics.Trace.TraceWarning($"Grab beam shader unavailable. {string.Join(" | ", shaderErrors)}");
                return;
            }

            _beamViewProjectionLocation = api.GetUniformLocation(_beamProgram, "uViewProjection");
            api.GenVertexArrays(1, out _beamVertexArray);
            api.BindVertexArray(_beamVertexArray);
            api.GenBuffers(1, out _beamVertexBuffer);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _beamVertexBuffer);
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

        private void DeleteBeamResources(OpenGlApi api)
        {
            if (_beamProgram != 0)
            {
                api.DeleteProgram(_beamProgram);
                _beamProgram = 0;
            }

            if (_beamVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _beamVertexBuffer);
                _beamVertexBuffer = 0;
            }

            if (_beamVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _beamVertexArray);
                _beamVertexArray = 0;
            }
        }

        /// <summary>
        /// Draws the grab beam dots as camera-facing quads after the selection silhouette. The official
        /// effect is an LLHUDObject: LLHUDObject::renderAll disables the depth test
        /// (llhudobject.cpp:279) and LLHUDEffectBeam::render never re-enables it, so the alpha-blended
        /// dots show through everything.
        /// </summary>
        private void DrawSelectionBeam(OpenGlApi api, Matrix4x4 viewProjection, Vector3 cameraPosition, Vector3 cameraFocus)
        {
            if (_objectGrabActive == false || _beamProgram == 0 || ShowSelectionBeam == false)
            {
                _beamLastVertexCount = 0;
                return;
            }

            var sourceSl = Camera?.CaptureView().Position ?? Vector3.Zero;
            var scene = Scene;
            if (scene is not null)
            {
                var selfId = scene.CaptureSelfAvatarPresentation().AvatarId;
                if (selfId != Guid.Empty && _selfSkin.State.TryGetRootMatrix(selfId, out var selfRoot))
                {
                    sourceSl = selfRoot.Translation;
                }
            }

            sourceSl += new Vector3(0f, 0f, BeamSourceHeight);
            _beamLastSourceSl = sourceSl;
            _beamLastTargetSl = _grabTargetSl;
            WorldSelectionBeam.Sample(sourceSl, _grabTargetSl, _shaderTimeSeconds, _beamDots);

            var forward = cameraFocus - cameraPosition;
            if (forward.LengthSquared() < 0.000001f)
            {
                return;
            }

            forward = Vector3.Normalize(forward);
            var upHint = SecondLifeCoordinates.ToRenderPosition(Vector3.UnitZ);
            var right = Vector3.Cross(forward, upHint);
            if (right.LengthSquared() < 0.000001f)
            {
                right = Vector3.UnitX;
            }
            else
            {
                right = Vector3.Normalize(right);
            }

            var up = Vector3.Normalize(Vector3.Cross(right, forward));
            var offset = 0;
            var vertexCount = 0;
            foreach (var dot in _beamDots)
            {
                if (dot.Alpha <= 0.01f || dot.Scale <= 0f)
                {
                    continue;
                }

                var center = SecondLifeCoordinates.ToRenderPosition(dot.Position);
                var rx = right * dot.Scale;
                var uy = up * dot.Scale;
                var a = center - rx - uy;
                var b = center + rx - uy;
                var c = center + rx + uy;
                var d = center - rx + uy;
                var alpha = dot.Alpha * BeamColor.W;
                AddBeamVertex(a, alpha, -1f, -1f);
                AddBeamVertex(b, alpha, 1f, -1f);
                AddBeamVertex(c, alpha, 1f, 1f);
                AddBeamVertex(a, alpha, -1f, -1f);
                AddBeamVertex(c, alpha, 1f, 1f);
                AddBeamVertex(d, alpha, -1f, 1f);
                vertexCount += 6;
            }

            if (vertexCount == 0)
            {
                _beamLastVertexCount = 0;
                return;
            }

            _beamLastVertexCount = vertexCount;

            api.UseProgram(_beamProgram);
            api.UniformMatrix4fv(_beamViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.BindVertexArray(_beamVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _beamVertexBuffer);
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(_beamVertices, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                api.BufferData(OpenGlApi.ArrayBuffer, new IntPtr(offset * sizeof(float)), handle.AddrOfPinnedObject(), OpenGlApi.DynamicDraw);
            }
            finally
            {
                handle.Free();
            }

            api.Disable(OpenGlApi.DepthTest);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            SetCullFace(api, false);
            api.DrawArrays(OpenGlApi.Triangles, 0, vertexCount);
            SetCullFace(api, true);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(true);
            api.Disable(OpenGlApi.Blend);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);

            void AddBeamVertex(Vector3 position, float alpha, float cornerX, float cornerY)
            {
                _beamVertices[offset] = position.X;
                _beamVertices[offset + 1] = position.Y;
                _beamVertices[offset + 2] = position.Z;
                _beamVertices[offset + 3] = BeamColor.X;
                _beamVertices[offset + 4] = BeamColor.Y;
                _beamVertices[offset + 5] = BeamColor.Z;
                _beamVertices[offset + 6] = alpha;
                _beamVertices[offset + 7] = cornerX;
                _beamVertices[offset + 8] = cornerY;
                offset += 9;
            }
        }
    }
}
