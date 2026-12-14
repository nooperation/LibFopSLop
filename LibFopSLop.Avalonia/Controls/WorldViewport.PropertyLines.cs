using System.Numerics;
using Avalonia;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// View &gt; Show Property Lines: the official parcel-boundary ribbons
    /// (LLViewerParcelOverlay::renderPropertyLines). Geometry is built from the simulator's ParcelOverlay
    /// cells, follows the loaded terrain, and is coloured by ownership; the whole pass is one buffer
    /// grouped into at most five draws.
    /// </summary>
    public sealed partial class WorldViewport
    {
        /// <summary>ShowPropertyLines (official default off): draws parcel boundary ribbons.</summary>
        public static readonly StyledProperty<bool> ShowParcelPropertyLinesProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(ShowParcelPropertyLines));

        private ParcelOverlaySnapshot? _parcelOverlay;
        private WorldParcelPropertyLines.Geometry _propertyLineGeometry = WorldParcelPropertyLines.Geometry.Empty;
        private long _propertyLineOverlayRevision = -1;
        private long _propertyLineTerrainRevision = -1;
        private float? _propertyLineWaterHeight;
        private uint _propertyLineVertexArray;
        private uint _propertyLineVertexBuffer;
        private uint _propertyLineIndexBuffer;

        public bool ShowParcelPropertyLines
        {
            get => GetValue(ShowParcelPropertyLinesProperty);
            set => SetValue(ShowParcelPropertyLinesProperty, value);
        }

        internal bool PropertyLineOverlayAvailable => _parcelOverlay is not null;
        internal long PropertyLineOverlayRevision => _parcelOverlay?.Revision ?? -1;
        internal int PropertyLineOverlayChunks => _parcelOverlay?.ChunksReceived ?? 0;
        internal int PropertyLineVertexCount => _propertyLineGeometry.VertexCount;
        internal int PropertyLineIndexCount => _propertyLineGeometry.Indices.Length;
        internal int PropertyLineGroupCount => _propertyLineGeometry.Groups.Count;

        /// <summary>
        /// Replaces the region's decoded ParcelOverlay snapshot. Null clears the overlay (region change or
        /// disconnect). The geometry is rebuilt lazily on the next frame that draws property lines.
        /// </summary>
        public void SetParcelOverlay(ParcelOverlaySnapshot? overlay)
        {
            EnsureUiThread();
            if (ReferenceEquals(_parcelOverlay, overlay))
            {
                return;
            }

            _parcelOverlay = overlay;
            InvalidateParcelPropertyLineGeometry();
        }

        private void InvalidateParcelPropertyLineGeometry()
        {
            _propertyLineOverlayRevision = -1;
            _propertyLineTerrainRevision = -1;
            _propertyLineWaterHeight = null;
            _propertyLineGeometry = WorldParcelPropertyLines.Geometry.Empty;
            RequestNextFrameRendering();
        }

        private void DrawParcelPropertyLines(OpenGlApi api, Matrix4x4 viewProjection, Vector3 eye, Vector3 focus)
        {
            if (ShowParcelPropertyLines == false
                || _parcelOverlay is not { } overlay
                || Scene is not { } scene
                || _selectionProgram == 0)
            {
                return;
            }

            var waterHeight = scene.WaterHeight ?? float.NegativeInfinity;
            var terrainRevision = scene.TerrainRevision;
            if (_propertyLineOverlayRevision != overlay.Revision
                || _propertyLineTerrainRevision != terrainRevision
                || _propertyLineWaterHeight != scene.WaterHeight)
            {
                var geometry = WorldParcelPropertyLines.Build(
                    overlay.Cells,
                    (x, y) => scene.TryGetLandHeight(x, y, out var height) ? height : null,
                    waterHeight);
                // Record the inputs even for an all-public overlay so an empty build is not retried
                // every frame; only GL resource failure leaves the cache invalid for a later attempt.
                _propertyLineOverlayRevision = overlay.Revision;
                _propertyLineTerrainRevision = terrainRevision;
                _propertyLineWaterHeight = scene.WaterHeight;
                if (geometry.IsEmpty)
                {
                    _propertyLineGeometry = WorldParcelPropertyLines.Geometry.Empty;
                    return;
                }

                if (EnsurePropertyLineResources(api) == false)
                {
                    _propertyLineGeometry = WorldParcelPropertyLines.Geometry.Empty;
                    return;
                }

                UploadPropertyLineGeometry(api, geometry);
                _propertyLineGeometry = geometry;
            }

            if (_propertyLineGeometry.IsEmpty)
            {
                return;
            }

            // The official pass pulls lines toward the camera by 1 cm per metre of camera height and
            // lifts them 1 cm, so a boundary on the ground never z-fights the terrain.
            var slEye = SecondLifeCoordinates.ToSecondLifePosition(eye);
            var cameraHeight = scene.TryGetLandHeight(slEye.X, slEye.Y, out var groundHeight)
                ? Math.Clamp(slEye.Z - groundHeight, 0f, 100f)
                : 0f;
            var forward = focus - eye;
            var pull = forward.LengthSquared() > 0.000001f
                ? -Vector3.Normalize(forward) * (0.01f * cameraHeight)
                : Vector3.Zero;
            pull.Y += 0.01f;

            api.UseProgram(_selectionProgram);
            api.UniformMatrix4fv(_selectionViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.UniformMatrix4fv(
                _selectionModelLocation,
                1,
                false,
                MatrixToOpenGlColumnMajor(Matrix4x4.CreateTranslation(pull)));
            api.Uniform1f(_selectionThicknessLocation, 0f);
            api.Uniform1f(_selectionShellScaleLocation, 0f);
            api.BindVertexArray(_propertyLineVertexArray);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            // Boundary strips have no consistent winding (each edge points into its own cell), and the
            // official UI pipeline does not cull them.
            SetCullFace(api, false);
            foreach (var group in _propertyLineGeometry.Groups)
            {
                api.Uniform4f(
                    _selectionColorLocation,
                    group.Color.X,
                    group.Color.Y,
                    group.Color.Z,
                    group.Color.W);
                api.DrawElements(
                    OpenGlApi.Triangles,
                    group.IndexCount,
                    OpenGlApi.UnsignedInt,
                    new IntPtr(group.StartIndex * sizeof(uint)));
            }

            api.Disable(OpenGlApi.Blend);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(true);
            SetCullFace(api, true);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
        }

        private bool EnsurePropertyLineResources(OpenGlApi api)
        {
            if (_propertyLineVertexArray != 0)
            {
                return true;
            }

            api.GenVertexArrays(1, out _propertyLineVertexArray);
            api.GenBuffers(1, out _propertyLineVertexBuffer);
            api.GenBuffers(1, out _propertyLineIndexBuffer);
            ConfigureSelectionBuffers(
                api,
                _propertyLineVertexArray,
                _propertyLineVertexBuffer,
                _propertyLineIndexBuffer);
            return true;
        }

        private void UploadPropertyLineGeometry(OpenGlApi api, WorldParcelPropertyLines.Geometry geometry)
        {
            var vertexData = new float[geometry.VertexCount * 6];
            for (var index = 0; index < geometry.VertexCount; index++)
            {
                vertexData[index * 6] = geometry.Positions[index * 3];
                vertexData[index * 6 + 1] = geometry.Positions[index * 3 + 1];
                vertexData[index * 6 + 2] = geometry.Positions[index * 3 + 2];
                // The selection shader only offsets along the normal when uThickness is non-zero.
                vertexData[index * 6 + 3] = 0f;
                vertexData[index * 6 + 4] = 1f;
                vertexData[index * 6 + 5] = 0f;
            }

            api.BindVertexArray(_propertyLineVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _propertyLineVertexBuffer);
            UploadArray(api, OpenGlApi.ArrayBuffer, vertexData, OpenGlApi.DynamicDraw);
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, _propertyLineIndexBuffer);
            UploadArray(api, OpenGlApi.ElementArrayBuffer, geometry.Indices, OpenGlApi.DynamicDraw);
            api.BindVertexArray(_vertexArray);
        }

        private void DeletePropertyLineResources(OpenGlApi api)
        {
            if (_propertyLineVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _propertyLineVertexBuffer);
                _propertyLineVertexBuffer = 0;
            }

            if (_propertyLineIndexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _propertyLineIndexBuffer);
                _propertyLineIndexBuffer = 0;
            }

            if (_propertyLineVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _propertyLineVertexArray);
                _propertyLineVertexArray = 0;
            }

            _propertyLineGeometry = WorldParcelPropertyLines.Geometry.Empty;
        }
    }
}
