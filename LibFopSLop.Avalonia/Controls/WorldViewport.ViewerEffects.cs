using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Received ViewerEffect trails (LLHUDEffectSpiral in llhudeffecttrail.cpp): a one-metre particle
    /// helix around a teleporting avatar and the source-to-target inventory/texture beam. Particles are
    /// camera-facing soft dots drawn alpha-blended on the scene depth buffer, like LLViewerPartSim.
    /// </summary>
    public sealed partial class WorldViewport
    {
        public static readonly StyledProperty<WorldViewerEffectStore?> ViewerEffectsProperty =
            AvaloniaProperty.Register<WorldViewport, WorldViewerEffectStore?>(nameof(ViewerEffects));

        private readonly WorldViewerEffectSimulator _viewerEffects = new();
        private Func<Guid, Vector3?>? _viewerEffectPositionResolver;
        private uint _viewerEffectProgram;
        private uint _viewerEffectVertexArray;
        private uint _viewerEffectVertexBuffer;
        private int _viewerEffectViewProjectionLocation = -1;
        private float[] _viewerEffectVertexData = [];
        private int _viewerEffectLastVertexCount;
        private int _viewerEffectParticleCount;

        /// <summary>The thread-safe inbox of effects received from the simulator. Bound from the view model.</summary>
        public WorldViewerEffectStore? ViewerEffects
        {
            get => GetValue(ViewerEffectsProperty);
            set => SetValue(ViewerEffectsProperty, value);
        }

        internal bool ViewerEffectRendererReady => _viewerEffectProgram != 0;

        internal int ViewerEffectParticleCount => _viewerEffectParticleCount;

        internal int ViewerEffectVertexCount => _viewerEffectLastVertexCount;

        /// <summary>Effect sources the simulator is currently tracking (updated on the render thread).</summary>
        internal int ViewerEffectModelCount => _viewerEffects.ActiveEffectCount;

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetViewerEffectShaderSources(
            GlProfileType profileType)
        {
            const string ModernVertex = """
                in vec3 aPosition;
                in vec4 aColor;
                in vec2 aCorner;
                uniform mat4 uViewProjection;
                out vec4 vColor;
                out vec2 vCorner;
                void main()
                {
                    vColor = aColor;
                    vCorner = aCorner;
                    gl_Position = uViewProjection * vec4(aPosition, 1.0);
                }
                """;
            const string ModernFragment = """
                in vec4 vColor;
                in vec2 vCorner;
                out vec4 outputColor;
                void main()
                {
                    // The official particle image is a soft round puff; a radial falloff gives the same
                    // silhouette without uploading the default asset.
                    float radius = length(vCorner);
                    float alpha = 1.0 - smoothstep(0.1, 1.0, radius);
                    if (alpha <= 0.0)
                    {
                        discard;
                    }

                    outputColor = vec4(vColor.rgb, vColor.a * alpha);
                }
                """;
            const string CompatibilityVertex = """
                attribute vec3 aPosition;
                attribute vec4 aColor;
                attribute vec2 aCorner;
                uniform mat4 uViewProjection;
                varying vec4 vColor;
                varying vec2 vCorner;
                void main()
                {
                    vColor = aColor;
                    vCorner = aCorner;
                    gl_Position = uViewProjection * vec4(aPosition, 1.0);
                }
                """;
            const string CompatibilityFragment = """
                varying vec4 vColor;
                varying vec2 vCorner;
                void main()
                {
                    float radius = length(vCorner);
                    float alpha = 1.0 - smoothstep(0.1, 1.0, radius);
                    if (alpha <= 0.0)
                    {
                        discard;
                    }

                    gl_FragColor = vec4(vColor.rgb, vColor.a * alpha);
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

        private void CreateViewerEffectResources(OpenGlApi api, GlProfileType profileType)
        {
            var shaderErrors = new List<string>();
            foreach (var shaderSources in GetViewerEffectShaderSources(profileType))
            {
                try
                {
                    _viewerEffectProgram = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }

            if (_viewerEffectProgram == 0)
            {
                System.Diagnostics.Trace.TraceWarning($"Viewer effect shader unavailable. {string.Join(" | ", shaderErrors)}");
                return;
            }

            _viewerEffectViewProjectionLocation = api.GetUniformLocation(_viewerEffectProgram, "uViewProjection");
            api.GenVertexArrays(1, out _viewerEffectVertexArray);
            api.BindVertexArray(_viewerEffectVertexArray);
            api.GenBuffers(1, out _viewerEffectVertexBuffer);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _viewerEffectVertexBuffer);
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

        private void DeleteViewerEffectResources(OpenGlApi api)
        {
            if (_viewerEffectProgram != 0)
            {
                api.DeleteProgram(_viewerEffectProgram);
                _viewerEffectProgram = 0;
            }

            if (_viewerEffectVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _viewerEffectVertexBuffer);
                _viewerEffectVertexBuffer = 0;
            }

            if (_viewerEffectVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _viewerEffectVertexArray);
                _viewerEffectVertexArray = 0;
            }
        }

        /// <summary>The live source/target object position used by a received effect, in scene space.</summary>
        private Vector3? ResolveViewerEffectPosition(Guid id)
        {
            if (id == Guid.Empty || Scene is not { } scene)
            {
                return null;
            }

            if (scene.TryGetObject(id, out var worldObject) == true && worldObject is not null)
            {
                return worldObject.Position;
            }

            var self = scene.CaptureSelfAvatarPresentation();
            return self.AvatarId == id ? self.Pose?.Position : null;
        }

        /// <summary>
        /// Advances the effect simulator and draws the resulting trail. Called inside the particle stage
        /// so the frozen-time and particles-enabled diagnostics cover effects too.
        /// </summary>
        private void DrawViewerEffects(
            OpenGlApi api,
            Matrix4x4 viewProjection,
            Vector3 cameraPositionRender,
            float maximumDistance,
            float deltaSeconds)
        {
            _viewerEffectParticleCount = 0;
            _viewerEffectLastVertexCount = 0;
            if (_viewerEffectProgram == 0)
            {
                return;
            }

            var effects = ViewerEffects?.Capture() ?? [];
            _viewerEffectPositionResolver ??= ResolveViewerEffectPosition;
            _viewerEffects.Sync(effects, _viewerEffectPositionResolver, deltaSeconds);
            _viewerEffectParticleCount = _viewerEffects.ParticleCount;
            var vertices = _viewerEffects.CaptureVertices(cameraPositionRender, maximumDistance, out var vertexCount);
            if (vertexCount == 0)
            {
                return;
            }

            const int floatsPerVertex = 9;
            var requiredFloats = vertexCount * floatsPerVertex;
            if (_viewerEffectVertexData.Length < requiredFloats)
            {
                _viewerEffectVertexData = new float[Math.Max(requiredFloats, _viewerEffectVertexData.Length * 2)];
            }

            var data = _viewerEffectVertexData;
            var offset = 0;
            for (var index = 0; index < vertexCount; index++)
            {
                var vertex = vertices[index];
                data[offset++] = vertex.Position.X;
                data[offset++] = vertex.Position.Y;
                data[offset++] = vertex.Position.Z;
                data[offset++] = vertex.Color.X;
                data[offset++] = vertex.Color.Y;
                data[offset++] = vertex.Color.Z;
                data[offset++] = vertex.Color.W;
                data[offset++] = vertex.Corner.X;
                data[offset++] = vertex.Corner.Y;
            }

            _viewerEffectLastVertexCount = vertexCount;
            api.UseProgram(_viewerEffectProgram);
            api.UniformMatrix4fv(_viewerEffectViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.BindVertexArray(_viewerEffectVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _viewerEffectVertexBuffer);
            var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                api.BufferData(OpenGlApi.ArrayBuffer, new IntPtr(requiredFloats * sizeof(float)), handle.AddrOfPinnedObject(), OpenGlApi.DynamicDraw);
            }
            finally
            {
                handle.Free();
            }

            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            api.Disable(OpenGlApi.CullFaceCapability);
            api.DrawArrays(OpenGlApi.Triangles, 0, vertexCount);
            api.Enable(OpenGlApi.CullFaceCapability);
            api.DepthMask(true);
            api.Disable(OpenGlApi.Blend);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
        }
    }
}
