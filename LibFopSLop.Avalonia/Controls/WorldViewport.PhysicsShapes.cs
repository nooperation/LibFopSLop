using System.Numerics;
using Avalonia;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Develop &gt; Render Metadata &gt; Physics Shapes (<c>LLPipeline::renderPhysicsDisplay</c>, pipeline.cpp:4368-4420): the
    /// view model's <see cref="PhysicsShapeOverlay"/> drawn in the official three passes: depth-only fill, alpha-blended
    /// cost-coloured fill, then the half-colour wireframe. The geometry is uploaded only when a new overlay arrives.
    /// </summary>
    public sealed partial class WorldViewport
    {
        public static readonly StyledProperty<PhysicsShapeOverlay?> PhysicsShapesProperty =
            AvaloniaProperty.Register<WorldViewport, PhysicsShapeOverlay?>(nameof(PhysicsShapes));

        private PhysicsShapeOverlay? _uploadedPhysicsShapes;
        private uint _physicsFillVertexArray;
        private uint _physicsFillVertexBuffer;
        private uint _physicsLineVertexArray;
        private uint _physicsLineVertexBuffer;

        public PhysicsShapeOverlay? PhysicsShapes
        {
            get => GetValue(PhysicsShapesProperty);
            set => SetValue(PhysicsShapesProperty, value);
        }

        internal int PhysicsShapeObjectCount => _uploadedPhysicsShapes?.ObjectCount ?? 0;

        internal int PhysicsShapeFillVertices => (_uploadedPhysicsShapes?.Fill.Length ?? 0) / 6;

        internal int PhysicsShapeLineVertices => (_uploadedPhysicsShapes?.Lines.Length ?? 0) / 6;

        private void DrawPhysicsShapes(OpenGlApi api, Matrix4x4 viewProjection)
        {
            var overlay = PhysicsShapes;
            if (overlay is null || overlay.ObjectCount == 0 || _selectionProgram == 0)
            {
                if (_uploadedPhysicsShapes is not null)
                {
                    DeletePhysicsShapeResources(api);
                }

                return;
            }

            if (ReferenceEquals(overlay, _uploadedPhysicsShapes) == false)
            {
                UploadPhysicsShapes(api, overlay);
            }

            api.UseProgram(_selectionProgram);
            api.UniformMatrix4fv(_selectionViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.UniformMatrix4fv(_selectionModelLocation, 1, false, MatrixToOpenGlColumnMajor(Matrix4x4.Identity));
            api.Uniform1f(_selectionThicknessLocation, 0f);
            api.Uniform1f(_selectionShellScaleLocation, 0f);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            SetCullFace(api, false);

            // Pass 0: depth write, no colour. Pass 1: colour, no depth write. Shapes coincide with their prims'
            // surfaces, so the fill is pulled slightly toward the camera to avoid z-fighting speckle.
            var offset = api.PolygonOffset is not null;
            if (offset)
            {
                api.Enable(OpenGlApi.PolygonOffsetFill);
                api.PolygonOffset!(-1f, -2f);
            }

            api.BindVertexArray(_physicsFillVertexArray);
            for (var pass = 0; pass < 2; pass++)
            {
                api.DepthMask(pass == 0);
                if (pass == 0)
                {
                    api.ColorMask(false, false, false, false);
                }
                else
                {
                    RestoreSceneColorMask(api);
                }

                foreach (var range in overlay.FillRanges)
                {
                    api.Uniform4f(_selectionColorLocation, range.Color.X, range.Color.Y, range.Color.Z, range.Color.W);
                    api.DrawArrays(OpenGlApi.Triangles, range.FirstVertex, range.VertexCount);
                }
            }

            if (offset)
            {
                api.PolygonOffset!(0f, 0f);
                api.Disable(OpenGlApi.PolygonOffsetFill);
            }

            // Pass 2: wireframe at half colour (and the fallback box outlines).
            api.DepthMask(false);
            api.BindVertexArray(_physicsLineVertexArray);
            foreach (var range in overlay.LineRanges)
            {
                api.Uniform4f(_selectionColorLocation, range.Color.X, range.Color.Y, range.Color.Z, range.Color.W);
                api.DrawArrays(OpenGlApi.Lines, range.FirstVertex, range.VertexCount);
            }

            api.Disable(OpenGlApi.Blend);
            api.DepthMask(true);
            SetCullFace(api, true);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
        }

        private void UploadPhysicsShapes(OpenGlApi api, PhysicsShapeOverlay overlay)
        {
            if (_physicsFillVertexArray == 0)
            {
                CreatePhysicsShapeVertexArray(api, out _physicsFillVertexArray, out _physicsFillVertexBuffer);
                CreatePhysicsShapeVertexArray(api, out _physicsLineVertexArray, out _physicsLineVertexBuffer);
            }

            api.BindVertexArray(_physicsFillVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _physicsFillVertexBuffer);
            UploadArray(api, OpenGlApi.ArrayBuffer, overlay.Fill.Length > 0 ? overlay.Fill : new float[6], OpenGlApi.StaticDraw);
            api.BindVertexArray(_physicsLineVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _physicsLineVertexBuffer);
            UploadArray(api, OpenGlApi.ArrayBuffer, overlay.Lines.Length > 0 ? overlay.Lines : new float[6], OpenGlApi.StaticDraw);
            api.BindVertexArray(_vertexArray);
            _uploadedPhysicsShapes = overlay;
        }

        private void CreatePhysicsShapeVertexArray(OpenGlApi api, out uint vertexArray, out uint vertexBuffer)
        {
            api.GenVertexArrays(1, out vertexArray);
            api.GenBuffers(1, out vertexBuffer);
            api.BindVertexArray(vertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, vertexBuffer);
            const int stride = 6 * sizeof(float);
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, stride, IntPtr.Zero);
            api.EnableVertexAttribArray(1);
            api.VertexAttribPointer(1, 3, OpenGlApi.Float, false, stride, new IntPtr(3 * sizeof(float)));
            api.BindVertexArray(_vertexArray);
        }

        private void DeletePhysicsShapeResources(OpenGlApi api)
        {
            foreach (ref var buffer in new Span<uint>([_physicsFillVertexBuffer, _physicsLineVertexBuffer]))
            {
                if (buffer != 0)
                {
                    api.DeleteBuffers(1, ref buffer);
                }
            }

            if (_physicsFillVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _physicsFillVertexArray);
            }

            if (_physicsLineVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _physicsLineVertexArray);
            }

            _physicsFillVertexArray = 0;
            _physicsFillVertexBuffer = 0;
            _physicsLineVertexArray = 0;
            _physicsLineVertexBuffer = 0;
            _uploadedPhysicsShapes = null;
        }
    }
}
