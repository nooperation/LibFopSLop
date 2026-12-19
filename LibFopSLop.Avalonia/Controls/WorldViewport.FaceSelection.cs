using System.Numerics;
using Avalonia;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// LLToolFace ("Select Face"): clicks select texture entries instead of whole objects. The selected
    /// faces are painted with the official 50%-alpha white highlight (pipeline.cpp renderHighlights ->
    /// renderSelectedFaces), and the object selection follows the exact picked prim like
    /// LLToolFace::pickCallback's selectObjectOnly(hit_obj, face).
    /// </summary>
    public sealed partial class WorldViewport
    {
        // pipeline.cpp renderHighlights: highlight_selected_color(1, 1, 1, 0.5).
        private static readonly Vector4 FaceSelectionColor = new(1f, 1f, 1f, 0.5f);

        /// <summary>Tools.SelectFace: clicks select the texture entry under the pointer.</summary>
        public static readonly StyledProperty<bool> FaceSelectionEnabledProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(FaceSelectionEnabled));

        private readonly HashSet<WorldFaceSelection> _selectedFaces = [];
        private readonly SelectionHighlightLayer _faceHighlightLayer = new();
        private uint _faceHighlightVertexArray;
        private uint _faceHighlightVertexBuffer;
        private uint _faceHighlightIndexBuffer;
        private long _faceHighlightStaticSerial = -1;
        private long _faceHighlightFaceHash = -1;
        private long _faceHighlightStaticExtractions;

        public bool FaceSelectionEnabled
        {
            get => GetValue(FaceSelectionEnabledProperty);
            set => SetValue(FaceSelectionEnabledProperty, value);
        }

        /// <summary>Diagnostics: number of selected texture entries.</summary>
        internal int SelectedFaceCount => _selectedFaces.Count;

        /// <summary>
        /// The texture entry the editor should open on, or -1 when the selection is not exactly one
        /// face (the official Texture tool drives the build floater's face panel).
        /// </summary>
        internal int SingleSelectedFaceIndex =>
            _selectedFaces.Count == 1 ? _selectedFaces.Min(face => face.FaceIndex) : -1;

        /// <summary>Diagnostics: selected (object id, face index) pairs, ordered for stable output.</summary>
        internal IReadOnlyList<WorldFaceSelection> SelectedFaces =>
            _selectedFaces.OrderBy(face => face.ObjectId).ThenBy(face => face.FaceIndex).ToArray();

        /// <summary>Diagnostics: indices uploaded for the face tint.</summary>
        internal int FaceHighlightIndexCount => _faceHighlightLayer.IndexCount;

        /// <summary>Diagnostics: how many times the face tint geometry was re-extracted.</summary>
        internal long FaceHighlightStaticExtractionCount => Interlocked.Read(ref _faceHighlightStaticExtractions);

        /// <summary>
        /// Selects one texture entry. Plain selection replaces the face set, Shift toggles the face like
        /// LLToolFace::pickCallback's MASK_SHIFT path. The owning object becomes the selection so the
        /// editor and manipulator target the exact prim rather than its linkset root.
        /// </summary>
        public bool SelectFace(Guid objectId, int faceIndex, bool extend = false)
        {
            EnsureUiThread();
            if (objectId == Guid.Empty
                || faceIndex < 0
                || Scene is not { } scene
                || scene.TryGetObject(objectId, out var worldObject) == false
                || worldObject is null
                || worldObject.Shape == WorldPrimitiveShape.Avatar)
            {
                return false;
            }

            var face = new WorldFaceSelection(objectId, faceIndex);
            _lastOperatedFace = face;
            if (extend)
            {
                if (_selectedFaces.Remove(face) == false)
                {
                    _selectedFaces.Add(face);
                    _selectionRoots[worldObject.Id] = worldObject;
                }
                else if (_selectedFaces.Any(candidate => candidate.ObjectId == objectId) == false)
                {
                    _selectionRoots.Remove(worldObject.Id);
                }
            }
            else
            {
                _selectedFaces.Clear();
                _selectedFaces.Add(face);
                _selectionRoots.Clear();
                _selectionRoots[worldObject.Id] = worldObject;
            }

            InvalidateFaceHighlightGeometry();
            if (_selectedFaces.Count == 0 || _selectionRoots.Count == 0)
            {
                ClearSelection("face-deselect");
                return true;
            }

            var focus = _selectionRoots.TryGetValue(worldObject.Id, out var stillSelected) && stillSelected is not null
                ? worldObject
                : _selectionRoots.Values.OrderBy(root => root.Id).First();
            CommitSelection(focus, contextSelection: false, pointAtOffset: null);
            return true;
        }

        /// <summary>
        /// Routes a click through the face tool. Avatars are consumed without changing the selection
        /// (LLToolFace::pickCallback returns early); a hit without a face falls back to object selection.
        /// </summary>
        internal bool TrySelectFaceAt(WorldSceneObject worldObject, WorldObjectContextSurface? surface, bool extend)
        {
            if (worldObject.Shape == WorldPrimitiveShape.Avatar)
            {
                return true;
            }

            if (surface is not { FaceIndex: >= 0 } pick)
            {
                return false;
            }

            SelectFace(worldObject.Id, pick.FaceIndex, extend);
            return true;
        }

        /// <summary>Clears the TE-level face selection without touching the object selection.</summary>
        internal void ClearSelectedFaces()
        {
            if (_selectedFaces.Count == 0)
            {
                return;
            }

            _selectedFaces.Clear();
            InvalidateFaceHighlightGeometry();
        }

        private void InvalidateFaceHighlightGeometry()
        {
            _faceHighlightStaticSerial = -1;
            _faceHighlightFaceHash = -1;
            _faceHighlightLayer.Reset();
            RequestNextFrameRendering();
        }

        private static long ComputeFaceHash(IReadOnlyList<WorldFaceSelection> faces)
        {
            var hash = 14695981039346656037UL;
            foreach (var face in faces)
            {
                foreach (var value in face.ObjectId.ToByteArray())
                {
                    hash ^= value;
                    hash *= 1099511628211UL;
                }

                hash ^= unchecked((uint)face.FaceIndex);
                hash *= 1099511628211UL;
            }

            return unchecked((long)hash);
        }

        private void DrawFaceHighlights(OpenGlApi api, Matrix4x4 viewProjection)
        {
            if (_selectedFaces.Count == 0 || _selectionProgram == 0)
            {
                return;
            }

            var faces = SelectedFaces;
            var faceHash = ComputeFaceHash(faces);
            var objectIds = faces.Select(face => face.ObjectId).Distinct().ToArray();
            var staticSerial = Interlocked.Read(ref _meshUploads);
            var key = new WorldSelectionCacheKey(
                Guid.Empty,
                staticSerial,
                _activeFlexibleMesh?.Generation ?? -1,
                faceHash,
                WorldSelectionGeometry.ComputeTransformHash(objectIds, GetModelTransform));
            if (_faceHighlightLayer.Geometry is null || _faceHighlightLayer.GeometryKey != key)
            {
                if (_faceHighlightLayer.StaticGeometryValid == false
                    || staticSerial != _faceHighlightStaticSerial
                    || faceHash != _faceHighlightFaceHash)
                {
                    _faceHighlightLayer.StaticGeometry = WorldSelectionGeometry.ExtractFaces(
                        _activeMesh,
                        null,
                        _selectedFaces);
                    _faceHighlightStaticSerial = staticSerial;
                    _faceHighlightFaceHash = faceHash;
                    _faceHighlightLayer.StaticGeometryValid = true;
                    Interlocked.Increment(ref _faceHighlightStaticExtractions);
                }

                var dynamicGeometry = WorldSelectionGeometry.ExtractFaces(
                    null,
                    _activeFlexibleMesh,
                    _selectedFaces,
                    GetModelTransform);
                var geometry = WorldSelectionGeometry.Combine(
                    _faceHighlightLayer.StaticGeometry ?? WorldSelectionMesh.Empty,
                    dynamicGeometry);
                if (geometry.IsEmpty || EnsureFaceHighlightResources(api) == false)
                {
                    _faceHighlightLayer.IndexCount = 0;
                    return;
                }

                UploadHighlightGeometry(
                    api,
                    _faceHighlightLayer,
                    geometry,
                    geometry.IndexCount,
                    0,
                    _faceHighlightVertexArray,
                    _faceHighlightVertexBuffer,
                    _faceHighlightIndexBuffer);
                _faceHighlightLayer.Geometry = geometry;
                _faceHighlightLayer.GeometryKey = key;
            }

            if (_faceHighlightLayer.IndexCount == 0)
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
                FaceSelectionColor.X,
                FaceSelectionColor.Y,
                FaceSelectionColor.Z,
                FaceSelectionColor.W);
            api.BindVertexArray(_faceHighlightVertexArray);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            SetCullFace(api, true);
            api.SetCullFace(OpenGlApi.Back);
            api.DrawElements(OpenGlApi.Triangles, _faceHighlightLayer.IndexCount, OpenGlApi.UnsignedInt, IntPtr.Zero);

            api.Disable(OpenGlApi.Blend);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(true);
            SetCullFace(api, true);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
        }

        private bool EnsureFaceHighlightResources(OpenGlApi api)
        {
            if (_faceHighlightVertexArray != 0)
            {
                return true;
            }

            if (_selectionProgram == 0)
            {
                return false;
            }

            api.GenVertexArrays(1, out _faceHighlightVertexArray);
            api.GenBuffers(1, out _faceHighlightVertexBuffer);
            api.GenBuffers(1, out _faceHighlightIndexBuffer);
            ConfigureSelectionBuffers(
                api,
                _faceHighlightVertexArray,
                _faceHighlightVertexBuffer,
                _faceHighlightIndexBuffer);
            return true;
        }

        private void DeleteFaceHighlightResources(OpenGlApi api)
        {
            if (_faceHighlightVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _faceHighlightVertexBuffer);
                _faceHighlightVertexBuffer = 0;
            }

            if (_faceHighlightIndexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _faceHighlightIndexBuffer);
                _faceHighlightIndexBuffer = 0;
            }

            if (_faceHighlightVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _faceHighlightVertexArray);
                _faceHighlightVertexArray = 0;
            }

            _faceHighlightLayer.Reset();
        }
    }
}
