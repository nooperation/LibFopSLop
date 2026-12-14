using System.Numerics;
using Avalonia;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// View &gt; Show Light Radius for Selection (official RenderLightRadius): while the build/edit
    /// tool is active, draws a translucent sphere of the selected prim's local light radius in the
    /// light colour, matching LLViewerWindow::renderSelections' light-radius block
    /// (llviewerwindow.cpp:4418-4455). The official renders the sphere twice (outside and inside);
    /// this pass disables culling, which has the same effect.
    /// </summary>
    public sealed partial class WorldViewport
    {
        public static readonly StyledProperty<bool> ShowLightRadiusProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(ShowLightRadius));

        private const int LightSphereStacks = 12;
        private const int LightSphereSlices = 24;
        private uint _lightSphereVertexArray;
        private uint _lightSphereVertexBuffer;
        private uint _lightSphereIndexBuffer;
        private int _lightSphereIndexCount;
        private int _lightRadiusSpheres;

        public bool ShowLightRadius
        {
            get => GetValue(ShowLightRadiusProperty);
            set => SetValue(ShowLightRadiusProperty, value);
        }

        internal int LightRadiusSphereCount => _lightRadiusSpheres;

        private void DrawSelectionLightRadius(OpenGlApi api, Matrix4x4 viewProjection)
        {
            _lightRadiusSpheres = 0;
            if (ShowLightRadius == false
                || ManipulatorEnabled == false
                || _selectionProgram == 0
                || _selectionRoots.Count == 0)
            {
                return;
            }

            if (EnsureLightSphereResources(api) == false)
            {
                return;
            }

            api.UseProgram(_selectionProgram);
            api.UniformMatrix4fv(_selectionViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.Uniform1f(_selectionThicknessLocation, 0f);
            api.Uniform1f(_selectionShellScaleLocation, 0f);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            // The official draws the sphere with back faces, then flips to front faces for a second
            // pass; culling disabled produces both surfaces in one draw.
            SetCullFace(api, false);
            api.BindVertexArray(_lightSphereVertexArray);
            foreach (var selected in _selectionRoots.Values)
            {
                if (selected.Light is not { Radius: > 0f } light)
                {
                    continue;
                }

                var center = SecondLifeCoordinates.ToRenderPosition(selected.Position);
                var model = Matrix4x4.CreateScale(light.Radius)
                    * Matrix4x4.CreateTranslation(center);
                api.UniformMatrix4fv(_selectionModelLocation, 1, false, MatrixToOpenGlColumnMajor(model));
                api.Uniform4f(
                    _selectionColorLocation,
                    light.Color.X,
                    light.Color.Y,
                    light.Color.Z,
                    0.5f);
                api.DrawElements(
                    OpenGlApi.Triangles,
                    _lightSphereIndexCount,
                    OpenGlApi.UnsignedInt,
                    IntPtr.Zero);
                _lightRadiusSpheres++;
            }

            api.Disable(OpenGlApi.Blend);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(true);
            SetCullFace(api, true);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
        }

        private bool EnsureLightSphereResources(OpenGlApi api)
        {
            if (_lightSphereVertexArray != 0)
            {
                return true;
            }

            var sphere = WorldLightRadiusSphere.Build(LightSphereStacks, LightSphereSlices);
            api.GenVertexArrays(1, out _lightSphereVertexArray);
            api.GenBuffers(1, out _lightSphereVertexBuffer);
            api.GenBuffers(1, out _lightSphereIndexBuffer);
            ConfigureSelectionBuffers(
                api,
                _lightSphereVertexArray,
                _lightSphereVertexBuffer,
                _lightSphereIndexBuffer);
            api.BindVertexArray(_lightSphereVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _lightSphereVertexBuffer);
            UploadArray(api, OpenGlApi.ArrayBuffer, sphere.Vertices, OpenGlApi.StaticDraw);
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, _lightSphereIndexBuffer);
            UploadArray(api, OpenGlApi.ElementArrayBuffer, sphere.Indices, OpenGlApi.StaticDraw);
            api.BindVertexArray(_vertexArray);
            _lightSphereIndexCount = sphere.Indices.Length;
            return true;
        }

        private void DeleteLightSphereResources(OpenGlApi api)
        {
            if (_lightSphereVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _lightSphereVertexBuffer);
                _lightSphereVertexBuffer = 0;
            }

            if (_lightSphereIndexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _lightSphereIndexBuffer);
                _lightSphereIndexBuffer = 0;
            }

            if (_lightSphereVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _lightSphereVertexArray);
                _lightSphereVertexArray = 0;
            }

            _lightSphereIndexCount = 0;
            _lightRadiusSpheres = 0;
        }
    }
}
