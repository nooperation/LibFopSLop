using System.Numerics;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Beacons-window Highlights mode: the official pipeline's "paint 'em red" pass
    /// (pipeline.cpp renderHighlights -> LLFace::renderSelected with sNullImage and a 50%-alpha red).
    /// It reuses the selection extractor and shader, but draws the raw triangles with no shell so
    /// matching objects are tinted rather than outlined.
    /// </summary>
    public sealed partial class WorldViewport
    {
        private const int MaximumCategoryHighlights = 128;
        private static readonly Vector4 CategoryHighlightColor = new(1f, 0f, 0f, 0.5f);

        private readonly List<Guid> _categoryHighlightIds = [];
        private readonly HashSet<Guid> _categoryHighlightSet = [];
        private readonly SelectionHighlightLayer _categoryHighlightLayer = new();
        private uint _categoryHighlightVertexArray;
        private uint _categoryHighlightVertexBuffer;
        private uint _categoryHighlightIndexBuffer;
        private long _categoryHighlightStaticSerial = -1;
        private long _categoryHighlightFamilyHash = -1;
        private long _categoryHighlightStaticExtractions;

        /// <summary>Diagnostics: object count in the current highlight set.</summary>
        internal int CategoryHighlightObjectCount => _categoryHighlightSet.Count;

        /// <summary>
        /// Diagnostics: how many times the static half was re-extracted. It should advance after a
        /// static mesh upload, which proves the extractor is not pinned to a stale streaming build.
        /// </summary>
        internal long CategoryHighlightStaticExtractionCount => Interlocked.Read(ref _categoryHighlightStaticExtractions);

        /// <summary>Diagnostics: triangle indices uploaded for the last highlight draw.</summary>
        internal int CategoryHighlightIndexCount => _categoryHighlightLayer.IndexCount;

        /// <summary>
        /// Sets the objects to tint. Empty disables the pass. More than 128 ids keep the nearest
        /// ones; the set is compared so the once-per-second category rescan does not re-extract
        /// identical geometry.
        /// </summary>
        public void SetCategoryHighlights(IReadOnlyList<Guid> objectIds)
        {
            EnsureUiThread();
            var distinct = objectIds.Where(id => id != Guid.Empty).Distinct().ToArray();
            if (distinct.Length > MaximumCategoryHighlights)
            {
                var eye = Camera?.CapturePose().Eye ?? Vector3.Zero;
                distinct = distinct
                    .Select(id => (Id: id, Distance: Scene is { } scene && scene.TryGetObject(id, out var item) && item is not null
                        ? Vector3.Distance(item.Position, eye)
                        : float.MaxValue))
                    .OrderBy(candidate => candidate.Distance)
                    .Take(MaximumCategoryHighlights)
                    .Select(candidate => candidate.Id)
                    .ToArray();
            }

            if (distinct.Length == _categoryHighlightSet.Count
                && distinct.All(_categoryHighlightSet.Contains))
            {
                return;
            }

            _categoryHighlightSet.Clear();
            foreach (var id in distinct)
            {
                _categoryHighlightSet.Add(id);
            }

            _categoryHighlightIds.Clear();
            _categoryHighlightIds.AddRange(distinct);
            _categoryHighlightStaticSerial = -1;
            _categoryHighlightFamilyHash = -1;
            _categoryHighlightLayer.Reset();
            RequestNextFrameRendering();
        }

        private void DrawCategoryHighlights(
            OpenGlApi api,
            Matrix4x4 viewProjection,
            Vector3 cameraPosition)
        {
            if (_categoryHighlightSet.Count == 0 || _selectionProgram == 0 || Scene is null)
            {
                return;
            }

            // WorldMesh.Generation is the region generation, so it does not change when streaming
            // replaces the static mesh. The mesh-upload counter advances on every whole-mesh or cell
            // build that becomes active, which is the actual lifetime of the extracted triangles.
            var staticSerial = Interlocked.Read(ref _meshUploads);
            var familyHash = WorldSelectionGeometry.ComputeFamilyHash(_categoryHighlightIds);
            var key = new WorldSelectionCacheKey(
                Guid.Empty,
                staticSerial,
                _activeFlexibleMesh?.Generation ?? -1,
                familyHash,
                WorldSelectionGeometry.ComputeTransformHash(_categoryHighlightIds, GetModelTransform));
            if (_categoryHighlightLayer.Geometry is null || _categoryHighlightLayer.GeometryKey != key)
            {
                if (_categoryHighlightLayer.StaticGeometryValid == false
                    || staticSerial != _categoryHighlightStaticSerial
                    || familyHash != _categoryHighlightFamilyHash)
                {
                    _categoryHighlightLayer.StaticGeometry = WorldSelectionGeometry.Extract(
                        _activeMesh,
                        null,
                        _categoryHighlightSet);
                    _categoryHighlightStaticSerial = staticSerial;
                    _categoryHighlightFamilyHash = familyHash;
                    _categoryHighlightLayer.StaticGeometryValid = true;
                    Interlocked.Increment(ref _categoryHighlightStaticExtractions);
                }

                var dynamicGeometry = WorldSelectionGeometry.Extract(
                    null,
                    _activeFlexibleMesh,
                    _categoryHighlightSet,
                    GetModelTransform);
                var geometry = WorldSelectionGeometry.Combine(
                    _categoryHighlightLayer.StaticGeometry ?? WorldSelectionMesh.Empty,
                    dynamicGeometry);
                if (geometry.IsEmpty || EnsureCategoryHighlightResources(api) == false)
                {
                    _categoryHighlightLayer.IndexCount = 0;
                    return;
                }

                UploadHighlightGeometry(
                    api,
                    _categoryHighlightLayer,
                    geometry,
                    geometry.IndexCount,
                    0,
                    _categoryHighlightVertexArray,
                    _categoryHighlightVertexBuffer,
                    _categoryHighlightIndexBuffer);
                _categoryHighlightLayer.Geometry = geometry;
                _categoryHighlightLayer.GeometryKey = key;
            }

            if (_categoryHighlightLayer.IndexCount == 0)
            {
                return;
            }

            api.UseProgram(_selectionProgram);
            api.UniformMatrix4fv(_selectionViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.UniformMatrix4fv(_selectionModelLocation, 1, false, MatrixToOpenGlColumnMajor(Matrix4x4.Identity));
            api.Uniform1f(_selectionThicknessLocation, 0f);
            api.Uniform1f(_selectionShellScaleLocation, 0f);
            api.Uniform4f(
                _selectionColorLocation,
                CategoryHighlightColor.X,
                CategoryHighlightColor.Y,
                CategoryHighlightColor.Z,
                CategoryHighlightColor.W);
            api.BindVertexArray(_categoryHighlightVertexArray);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            // LLGLSPipelineAlpha (used by renderHighlights) only enables blending; the renderer's
            // normal back-face culling is still in effect. Culling here keeps each visible surface
            // tinted once instead of double-blending a closed prim's front and back faces.
            SetCullFace(api, true);
            api.SetCullFace(OpenGlApi.Back);
            api.DrawElements(OpenGlApi.Triangles, _categoryHighlightLayer.IndexCount, OpenGlApi.UnsignedInt, IntPtr.Zero);

            // Restore the state the manipulator/beam passes expect.
            api.Disable(OpenGlApi.Blend);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(true);
            SetCullFace(api, true);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
        }

        private bool EnsureCategoryHighlightResources(OpenGlApi api)
        {
            if (_categoryHighlightVertexArray != 0)
            {
                return true;
            }

            if (_selectionProgram == 0)
            {
                return false;
            }

            api.GenVertexArrays(1, out _categoryHighlightVertexArray);
            api.GenBuffers(1, out _categoryHighlightVertexBuffer);
            api.GenBuffers(1, out _categoryHighlightIndexBuffer);
            ConfigureSelectionBuffers(
                api,
                _categoryHighlightVertexArray,
                _categoryHighlightVertexBuffer,
                _categoryHighlightIndexBuffer);
            return true;
        }

        private void DeleteCategoryHighlightResources(OpenGlApi api)
        {
            if (_categoryHighlightVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _categoryHighlightVertexBuffer);
                _categoryHighlightVertexBuffer = 0;
            }

            if (_categoryHighlightIndexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _categoryHighlightIndexBuffer);
                _categoryHighlightIndexBuffer = 0;
            }

            if (_categoryHighlightVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _categoryHighlightVertexArray);
                _categoryHighlightVertexArray = 0;
            }

            _categoryHighlightLayer.Reset();
        }
    }
}
