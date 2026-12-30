using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Selection highlighting. The official viewer draws a depth-tested, alpha-blended silhouette band
    /// whose thickness scales with camera distance (LLSelectMgr::renderSilhouettes and
    /// LLSelectNode::renderOneSilhouette in indra/newview/llselectmgr.cpp). This pass reproduces that look
    /// with two outward shells: a wide faint band and a narrow strong edge.
    /// </summary>
    public partial class WorldViewport
    {
        /// <summary>
        /// RenderHiddenSelections (official default off): draws a dim silhouette pass with a
        /// GEQUAL depth test and additive blending, so a selection behind other objects stays
        /// visible (LLSelectMgr::renderOneSilhouette's hidden-selection pass).
        /// </summary>
        public static readonly StyledProperty<bool> ShowHiddenSelectionProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(ShowHiddenSelection));

        /// <summary>RenderHighlightSelections (default on, session-only): draw selection silhouettes.</summary>
        public static readonly StyledProperty<bool> ShowSelectionOutlinesProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(ShowSelectionOutlines), defaultValue: true);

        public bool ShowHiddenSelection
        {
            get => GetValue(ShowHiddenSelectionProperty);
            set => SetValue(ShowHiddenSelectionProperty, value);
        }

        public bool ShowSelectionOutlines
        {
            get => GetValue(ShowSelectionOutlinesProperty);
            set => SetValue(ShowSelectionOutlinesProperty, value);
        }

        // LLSelectMgr::sSilhouetteParentColor ("Yellow") with SelectionHighlightAlpha * 2 = 0.8.
        private static readonly Vector4 NormalSelectionColor = new(1f, 1f, 0f, 0.8f);
        // ContextSilhouetteColor is EmphasisColor (0.3, 0.82, 1) * 0.5, so alpha 0.5
        // (indra/newview/llselectmgr.cpp). The official's emphasis blue is too dark against our LDR
        // scene (it vanished on teal objects), so the transient right-click highlight uses the bright
        // emphasis hue with a stronger alpha while the persistent selection keeps the official yellow.
        private static readonly Vector4 ContextSelectionColor = new(0.35f, 0.88f, 1f, 0.65f);

        /// <summary>
        /// One uploaded highlight mesh plus its extraction caches. The persistent selection and the
        /// in-progress rectangle highlight share the selection shader but keep separate buffers and
        /// caches, so a drag never has to rebuild the committed selection's geometry.
        /// </summary>
        private sealed class SelectionHighlightLayer
        {
            public WorldSelectionMesh? Geometry;
            public WorldSelectionCacheKey GeometryKey;
            public WorldSelectionMesh? StaticGeometry;
            public (Guid SelectedId, long Generation, long FamilyHash) StaticGeometryKey;
            public bool StaticGeometryValid;
            public Guid[] ModelObjectIds = [];
            public HashSet<Guid>? ModelObjectIdSet;
            // The transform hash drives highlight rebuilds. Recompute it only when a transform
            // revision moves, the selection changes, or 250 ms pass for animated poses that have no
            // scene revision; otherwise a linkset paid one scene lock per prim per frame.
            public long TransformHash;
            public long TransformHashTimestamp;
            public long TransformHashMeshUploads = -1;
            public long TransformHashObjectVersion = -1;
            public long TransformHashMotionRevision = -1;
            public long TransformHashAvatarGeometryVersion = -1;
            public long TransformHashFamilyHash = -1;
            public Guid TransformHashSelectedId;
            public int TransformHashRootCount = -1;
            public int IndexCount;
            public int TriangleIndexCount;
            public int LineIndexCount;

            public void Reset()
            {
                Geometry = null;
                GeometryKey = default;
                StaticGeometry = null;
                StaticGeometryKey = default;
                StaticGeometryValid = false;
                ModelObjectIds = [];
                ModelObjectIdSet = null;
                TransformHashTimestamp = 0;
                IndexCount = 0;
                TriangleIndexCount = 0;
                LineIndexCount = 0;
            }
        }

        private uint _selectionProgram;
        private uint _selectionVertexArray;
        private uint _selectionVertexBuffer;
        private uint _selectionIndexBuffer;
        private uint _rectHighlightVertexArray;
        private uint _rectHighlightVertexBuffer;
        private uint _rectHighlightIndexBuffer;
        private int _selectionViewProjectionLocation = -1;
        private int _selectionModelLocation = -1;
        private int _selectionThicknessLocation = -1;
        private int _selectionShellScaleLocation = -1;
        private int _selectionColorLocation = -1;
        private readonly SelectionHighlightLayer _selectionLayer = new();
        private readonly SelectionHighlightLayer _rectHighlightLayer = new();
        private Guid[] _selectionFamily = [];
        private HashSet<Guid> _selectionFamilySet = [];
        private long _selectionFamilyHash;
        // Selected linkset roots; the official viewer keeps a full object selection, but our selection
        // only needs the roots to expand families, draw the highlight and drive de-rez operations.
        // In the order they were selected: the last one becomes the root when they are linked.
        private readonly OrderedDictionary<Guid, WorldSceneObject> _selectionRoots = [];
        private Guid[] _selectionModelObjectIds = [];
        private bool _selectionIsContext;
        private WorldSceneObject? _selectedObject;
        private string? _lastSelectionClearReason;

        /// <summary>Diagnostics: the transient right-click selection is the active selection.</summary>
        internal bool SelectionIsContext => _selectionIsContext;

        /// <summary>
        /// The selected linkset roots, the last selected first (LLObjectSelection::addNode, llselectmgr.cpp:7977-7982).
        /// Linking takes them in this order, so it decides the root and the link numbers.
        /// </summary>
        internal IReadOnlyList<Guid> SelectedRootIds => _selectionRoots.Keys.Reverse().ToArray();

        /// <summary>Diagnostics: number of selected linkset roots; the official VisibleTakeMultiple gate.</summary>
        internal int SelectedRootCount => _selectionRoots.Count;

        /// <summary>Diagnostics: silhouette index count of the last uploaded highlight (0 = none).</summary>
        internal int SelectionIndexCount => _selectionLayer.IndexCount;

        /// <summary>Diagnostics: indices drawn as triangles (extracted prim families).</summary>
        internal int SelectionTriangleIndexCount => _selectionLayer.TriangleIndexCount;

        /// <summary>Diagnostics: indices drawn as lines (bounds boxes for avatars/non-extractable roots).</summary>
        internal int SelectionLineIndexCount => _selectionLayer.LineIndexCount;

        /// <summary>Diagnostics: the highlight fell back to bounding-box lines.</summary>
        internal bool SelectionUsesLines => _selectionLayer.LineIndexCount > 0;

        /// <summary>Diagnostics: the expanded selection family (roots, or the exact parts under EditLinkedParts).</summary>
        internal IReadOnlyList<Guid> SelectionFamilyIds => _selectionFamily;

        /// <summary>Diagnostics: why the selection was last cleared (scene-missing, left-click-miss, ...).</summary>
        internal string? LastSelectionClearReason => _lastSelectionClearReason;

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetSelectionShaderSources(
            GlProfileType profileType)
        {
            const string ModernVertex = """
                in vec3 aPosition;
                in vec3 aNormal;
                uniform mat4 uViewProjection;
                uniform mat4 uModel;
                uniform float uThickness;
                uniform float uShellScale;
                void main()
                {
                    vec4 worldPosition = uModel * vec4(aPosition, 1.0);
                    vec3 transformedNormal = (uModel * vec4(aNormal, 0.0)).xyz;
                    float normalLength = length(transformedNormal);
                    vec3 normal = normalLength > 0.000001 ? transformedNormal / normalLength : vec3(0.0);
                    gl_Position = uViewProjection * vec4(worldPosition.xyz + normal * (uThickness * uShellScale), 1.0);
                }
                """;
            const string ModernFragment = """
                uniform vec4 uColor;
                out vec4 outputColor;
                void main()
                {
                    outputColor = uColor;
                }
                """;
            const string CompatibilityVertex = """
                attribute vec3 aPosition;
                attribute vec3 aNormal;
                uniform mat4 uViewProjection;
                uniform mat4 uModel;
                uniform float uThickness;
                uniform float uShellScale;
                void main()
                {
                    vec4 worldPosition = uModel * vec4(aPosition, 1.0);
                    vec3 transformedNormal = (uModel * vec4(aNormal, 0.0)).xyz;
                    float normalLength = length(transformedNormal);
                    vec3 normal = normalLength > 0.000001 ? transformedNormal / normalLength : vec3(0.0);
                    gl_Position = uViewProjection * vec4(worldPosition.xyz + normal * (uThickness * uShellScale), 1.0);
                }
                """;
            const string CompatibilityFragment = """
                uniform vec4 uColor;
                void main()
                {
                    gl_FragColor = uColor;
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

        private void CreateSelectionResources(OpenGlApi api, GlProfileType profileType)
        {
            var shaderErrors = new List<string>();
            foreach (var shaderSources in GetSelectionShaderSources(profileType))
            {
                try
                {
                    _selectionProgram = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }

            if (_selectionProgram == 0)
            {
                System.Diagnostics.Trace.TraceWarning($"Selection highlight shader unavailable. {string.Join(" | ", shaderErrors)}");
                return;
            }

            _selectionViewProjectionLocation = api.GetUniformLocation(_selectionProgram, "uViewProjection");
            _selectionModelLocation = api.GetUniformLocation(_selectionProgram, "uModel");
            _selectionThicknessLocation = api.GetUniformLocation(_selectionProgram, "uThickness");
            _selectionShellScaleLocation = api.GetUniformLocation(_selectionProgram, "uShellScale");
            _selectionColorLocation = api.GetUniformLocation(_selectionProgram, "uColor");

            api.GenVertexArrays(1, out _selectionVertexArray);
            api.GenBuffers(1, out _selectionVertexBuffer);
            api.GenBuffers(1, out _selectionIndexBuffer);
            ConfigureSelectionBuffers(api, _selectionVertexArray, _selectionVertexBuffer, _selectionIndexBuffer);
            api.GenVertexArrays(1, out _rectHighlightVertexArray);
            api.GenBuffers(1, out _rectHighlightVertexBuffer);
            api.GenBuffers(1, out _rectHighlightIndexBuffer);
            ConfigureSelectionBuffers(api, _rectHighlightVertexArray, _rectHighlightVertexBuffer, _rectHighlightIndexBuffer);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
            CreateRectangleSelectionResources(api, profileType);
        }

        private static void ConfigureSelectionBuffers(
            OpenGlApi api,
            uint vertexArray,
            uint vertexBuffer,
            uint indexBuffer)
        {
            api.BindVertexArray(vertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, vertexBuffer);
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, indexBuffer);
            // Position and normal are interleaved so one small stream feeds the shell expansion.
            const int stride = 6 * sizeof(float);
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, stride, IntPtr.Zero);
            api.EnableVertexAttribArray(1);
            api.VertexAttribPointer(1, 3, OpenGlApi.Float, false, stride, new IntPtr(3 * sizeof(float)));
        }

        private void DeleteSelectionResources(OpenGlApi api)
        {
            DeleteRectangleSelectionResources(api);
            if (_selectionProgram != 0)
            {
                api.DeleteProgram(_selectionProgram);
                _selectionProgram = 0;
            }

            if (_selectionVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _selectionVertexBuffer);
                _selectionVertexBuffer = 0;
            }

            if (_selectionIndexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _selectionIndexBuffer);
                _selectionIndexBuffer = 0;
            }

            if (_selectionVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _selectionVertexArray);
                _selectionVertexArray = 0;
            }

            if (_rectHighlightVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _rectHighlightVertexBuffer);
                _rectHighlightVertexBuffer = 0;
            }

            if (_rectHighlightIndexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _rectHighlightIndexBuffer);
                _rectHighlightIndexBuffer = 0;
            }

            if (_rectHighlightVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _rectHighlightVertexArray);
                _rectHighlightVertexArray = 0;
            }

            _selectionLayer.Reset();
            _rectHighlightLayer.Reset();
            _rectSelectHighlightRoots.Clear();
            _rectSelectHighlightFamilySet.Clear();
            _rectSelectHighlightFamilyHash = 0;
        }

        /// <summary>
        /// Draws the selected family after the scene and particles. The depth test keeps hidden geometry
        /// occluded; depth writes stay off so the translucent shells do not disturb later passes.
        /// </summary>
        private void DrawSelectionHighlight(OpenGlApi api, Matrix4x4 viewProjection, Vector3 cameraPosition)
        {
            if (_selectionProgram == 0 || _selectionRoots.Count == 0 || ShowSelectionOutlines == false)
            {
                return;
            }

            // A HUD selection's silhouette draws in the HUD stage (DrawHudSilhouettes).
            if (SelectionIsHud())
            {
                return;
            }

            var color = _selectionIsContext == true ? ContextSelectionColor : NormalSelectionColor;
            DrawHighlightLayer(
                api,
                viewProjection,
                cameraPosition,
                _selectionLayer,
                _selectionRoots.Values,
                _selectionFamilySet,
                _selectionFamilyHash,
                _selectedObjectId,
                color,
                _selectionVertexArray,
                _selectionVertexBuffer,
                _selectionIndexBuffer,
                // LLSelectMgr skips hidden silhouettes for transient selections (node->isTransient()):
                // the context highlight is our transient equivalent.
                showHiddenSelection: ShowHiddenSelection && _selectionIsContext == false);
        }

        /// <summary>
        /// Draws the in-progress rectangle highlight: light-blue silhouettes, or red while the drag
        /// subtracts from the selection (LLSelectMgr::updateSilhouettes' highlighted-object pass,
        /// indra/newview/llselectmgr.cpp:6774-6807). It uses its own buffers so the committed selection
        /// keeps its cached geometry throughout the drag.
        /// </summary>
        private void DrawRectangleSelectionHighlight(OpenGlApi api, Matrix4x4 viewProjection, Vector3 cameraPosition)
        {
            if (_selectionProgram == 0 || _rectSelectHighlightRoots.Count == 0 || ShowSelectionOutlines == false)
            {
                return;
            }

            var color = _rectSelectSubtract
                ? new Vector4(1f, 0f, 0f, 0.9f)
                : new Vector4(0.67f, 0.83f, 0.96f, 0.9f);
            DrawHighlightLayer(
                api,
                viewProjection,
                cameraPosition,
                _rectHighlightLayer,
                _rectSelectHighlightRoots.Values,
                _rectSelectHighlightFamilySet,
                _rectSelectHighlightFamilyHash,
                Guid.Empty,
                color,
                _rectHighlightVertexArray,
                _rectHighlightVertexBuffer,
                _rectHighlightIndexBuffer);
        }

        private void DrawHighlightLayer(
            OpenGlApi api,
            Matrix4x4 viewProjection,
            Vector3 cameraPosition,
            SelectionHighlightLayer layer,
            IReadOnlyCollection<WorldSceneObject> roots,
            IReadOnlySet<Guid> familySet,
            long familyHash,
            Guid selectedObjectId,
            Vector4 color,
            uint vertexArray,
            uint vertexBuffer,
            uint indexBuffer,
            bool showHiddenSelection = false)
        {
            if (_selectionProgram == 0 || roots.Count == 0)
            {
                return;
            }

            var cacheKey = CaptureHighlightCacheKey(layer, roots, familyHash, selectedObjectId);
            if (layer.Geometry is null || cacheKey != layer.GeometryKey)
            {
                var rebuildStarted = Stopwatch.GetTimestamp();
                RebuildHighlightGeometry(
                    api,
                    layer,
                    roots,
                    familySet,
                    familyHash,
                    selectedObjectId,
                    vertexArray,
                    vertexBuffer,
                    indexBuffer);
                // Silhouette extraction scans the static cells; attribute it in selection timing.
                _selectionTimingHighlightBuildTicks += Stopwatch.GetTimestamp() - rebuildStarted;
            }

            if (layer.IndexCount == 0 || layer.Geometry is not { } geometry)
            {
                return;
            }

            // LLSelectNode::renderOneSilhouette scales the band by the camera-to-object distance and by
            // the current FOV relative to the default (llselectmgr.cpp:7328-7330), so a zoomed-in view
            // keeps the outline at a constant screen width.
            var thickness = MathF.Max(
                0.02f,
                Vector3.Distance(geometry.Center, cameraPosition)
                    * 0.01f
                    * (_currentFieldOfView / WorldCamera.DefaultFieldOfView));

            api.UseProgram(_selectionProgram);
            api.UniformMatrix4fv(_selectionViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.UniformMatrix4fv(_selectionModelLocation, 1, false, MatrixToOpenGlColumnMajor(Matrix4x4.Identity));
            api.BindVertexArray(vertexArray);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            SetCullFace(api, true);
            if (layer.TriangleIndexCount > 0)
            {
                // Front-face culling turns the expanded shells into a band around the silhouette.
                api.SetCullFace(OpenGlApi.Front);
                api.Uniform1f(_selectionThicknessLocation, thickness);
                api.Uniform1f(_selectionShellScaleLocation, 1f);
                api.Uniform4f(_selectionColorLocation, color.X, color.Y, color.Z, color.W * 0.35f);
                api.DrawElements(OpenGlApi.Triangles, layer.TriangleIndexCount, OpenGlApi.UnsignedInt, IntPtr.Zero);
                api.Uniform1f(_selectionShellScaleLocation, 0.35f);
                api.Uniform4f(_selectionColorLocation, color.X, color.Y, color.Z, color.W);
                api.DrawElements(OpenGlApi.Triangles, layer.TriangleIndexCount, OpenGlApi.UnsignedInt, IntPtr.Zero);
            }

            if (layer.LineIndexCount > 0)
            {
                // Bounding-box fallback for avatars and non-extractable roots: no normals, so no
                // expansion. Mixed selections draw the triangle range first, then these line indices.
                api.SetCullFace(OpenGlApi.Back);
                api.Uniform1f(_selectionThicknessLocation, 0f);
                api.Uniform1f(_selectionShellScaleLocation, 0f);
                api.Uniform4f(_selectionColorLocation, color.X, color.Y, color.Z, MathF.Min(1f, color.W + 0.1f));
                api.DrawElements(
                    OpenGlApi.Lines,
                    layer.LineIndexCount,
                    OpenGlApi.UnsignedInt,
                    new IntPtr(layer.TriangleIndexCount * sizeof(uint)));
            }

            if (showHiddenSelection == true)
            {
                // RenderHiddenSelections (llselectmgr.cpp:7337-7356): a second dim pass with a GEQUAL
                // depth test and additive source-colour blending, so a selection hidden behind other
                // geometry still shows a glowing silhouette without covering the occluder.
                api.DepthFunc(OpenGlApi.GreaterOrEqual);
                api.BlendFunc(OpenGlApi.SourceColor, OpenGlApi.One);
                if (layer.TriangleIndexCount > 0)
                {
                    api.SetCullFace(OpenGlApi.Front);
                    api.Uniform1f(_selectionThicknessLocation, thickness);
                    api.Uniform1f(_selectionShellScaleLocation, 0.35f);
                    api.Uniform4f(_selectionColorLocation, color.X, color.Y, color.Z, 0.4f);
                    api.DrawElements(
                        OpenGlApi.Triangles,
                        layer.TriangleIndexCount,
                        OpenGlApi.UnsignedInt,
                        IntPtr.Zero);
                }

                if (layer.LineIndexCount > 0)
                {
                    api.SetCullFace(OpenGlApi.Back);
                    api.Uniform1f(_selectionThicknessLocation, 0f);
                    api.Uniform1f(_selectionShellScaleLocation, 0f);
                    api.Uniform4f(_selectionColorLocation, color.X, color.Y, color.Z, 0.4f);
                    api.DrawElements(
                        OpenGlApi.Lines,
                        layer.LineIndexCount,
                        OpenGlApi.UnsignedInt,
                        new IntPtr(layer.TriangleIndexCount * sizeof(uint)));
                }
            }

            api.SetCullFace(OpenGlApi.Back);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(true);
            api.Disable(OpenGlApi.Blend);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
        }

        private WorldSelectionCacheKey CaptureHighlightCacheKey(
            SelectionHighlightLayer layer,
            IReadOnlyCollection<WorldSceneObject> roots,
            long familyHash,
            Guid selectedObjectId)
        {
            var meshUploads = Interlocked.Read(ref _meshUploads);
            var version = Scene?.CaptureVersion() ?? default;
            var motionRevision = Scene?.MotionRevision ?? -1;
            var now = Stopwatch.GetTimestamp();
            if (layer.TransformHashTimestamp == 0
                || layer.TransformHashMeshUploads != meshUploads
                || layer.TransformHashObjectVersion != version.ObjectTransformVersion
                || layer.TransformHashMotionRevision != motionRevision
                || layer.TransformHashAvatarGeometryVersion != version.AvatarGeometryVersion
                || layer.TransformHashFamilyHash != familyHash
                || layer.TransformHashSelectedId != selectedObjectId
                || layer.TransformHashRootCount != roots.Count
                || Stopwatch.GetElapsedTime(layer.TransformHashTimestamp, now).TotalSeconds >= 0.25)
            {
                var transformHash = layer.ModelObjectIds.Length == 0
                    ? 0
                    : WorldSelectionGeometry.ComputeTransformHash(layer.ModelObjectIds, GetModelTransform);
                var modelObjectIds = layer.ModelObjectIdSet;
                foreach (var selected in roots)
                {
                    if (modelObjectIds?.Contains(selected.Id) != true)
                    {
                        // Bounds fallbacks (avatars, skinned attachments and extraction failures) are baked
                        // from the object's live transform, which changes without a mesh rebuild.
                        transformHash ^= WorldSelectionGeometry.ComputeTransformHash(selected.Id, GetModelTransform);
                    }
                }

                layer.TransformHash = transformHash;
                layer.TransformHashTimestamp = now;
                layer.TransformHashMeshUploads = meshUploads;
                layer.TransformHashObjectVersion = version.ObjectTransformVersion;
                layer.TransformHashMotionRevision = motionRevision;
                layer.TransformHashAvatarGeometryVersion = version.AvatarGeometryVersion;
                layer.TransformHashFamilyHash = familyHash;
                layer.TransformHashSelectedId = selectedObjectId;
                layer.TransformHashRootCount = roots.Count;
            }

            return WorldSelectionGeometry.CreateCacheKey(
                selectedObjectId,
                meshUploads,
                _activeFlexibleMesh?.Generation ?? -1,
                familyHash,
                layer.TransformHash);
        }

        private void RebuildHighlightGeometry(
            OpenGlApi api,
            SelectionHighlightLayer layer,
            IReadOnlyCollection<WorldSceneObject> roots,
            IReadOnlySet<Guid> familySet,
            long familyHash,
            Guid selectedObjectId,
            uint vertexArray,
            uint vertexBuffer,
            uint indexBuffer)
        {
            var geometry = WorldSelectionMesh.Empty;
            var triangleIndexCount = 0;
            var lineIndexCount = 0;
            if (roots.Count > 0)
            {
                // The static half only changes with the static mesh or selected-family membership, so
                // moving dynamic prims do not force another full-region triangle scan. The mesh-upload
                // counter is the static mesh's real build serial (WorldMesh.Generation is the region
                // generation and survives streaming rebuilds).
                var staticKey = (selectedObjectId, Interlocked.Read(ref _meshUploads), familyHash);
                if (layer.StaticGeometryValid == false || layer.StaticGeometryKey != staticKey)
                {
                    layer.StaticGeometry = WorldSelectionGeometry.Extract(
                        _activeMesh,
                        null,
                        familySet);
                    layer.StaticGeometryKey = staticKey;
                    layer.StaticGeometryValid = true;
                }

                var dynamicGeometry = WorldSelectionGeometry.Extract(
                    null,
                    _activeFlexibleMesh,
                    familySet,
                    GetModelTransform);
                var extractedGeometry = WorldSelectionGeometry.Combine(
                    layer.StaticGeometry ?? WorldSelectionMesh.Empty,
                    dynamicGeometry);

                // Avatars are GPU-skinned and never contribute extractable triangles. Every selected
                // avatar gets a proxy box, and a selected family that contributed no triangles at all
                // (merged duplicate or outside the active mesh) falls back to its bounding box without
                // dropping the other selected families' silhouettes.
                var represented = extractedGeometry.ModelObjectIds.Count == 0
                    ? null
                    : new HashSet<Guid>(extractedGeometry.ModelObjectIds);
                // A selected root whose own triangles are missing is checked for a merged/represented
                // family member through the scene's linkset index (no full capture).
                var bounds = WorldSelectionMesh.Empty;
                foreach (var selected in roots)
                {
                    var needsBounds = extractedGeometry.IsEmpty
                        || selected.Shape == WorldPrimitiveShape.Avatar;
                    if (needsBounds == false
                        && represented is not null
                        && represented.Contains(selected.Id) == false)
                    {
                        if (Scene is { } familyScene)
                        {
                            var family = familyScene.CollectSelectionFamilies([selected.Id]);
                            needsBounds = family.Any(id => represented.Contains(id)) == false;
                        }
                    }

                    if (needsBounds)
                    {
                        bounds = WorldSelectionGeometry.Combine(bounds, CreateSelectionBounds(selected));
                    }
                }

                if (extractedGeometry.IsEmpty)
                {
                    geometry = bounds;
                    lineIndexCount = bounds.IndexCount;
                }
                else if (bounds.IsEmpty)
                {
                    geometry = extractedGeometry;
                    triangleIndexCount = extractedGeometry.IndexCount;
                }
                else
                {
                    // Triangles stay first so the line range starts at the triangle index count.
                    geometry = WorldSelectionGeometry.Combine(extractedGeometry, bounds);
                    triangleIndexCount = extractedGeometry.IndexCount;
                    lineIndexCount = bounds.IndexCount;
                }
            }

            layer.Geometry = geometry;
            layer.ModelObjectIds = geometry.ModelObjectIds.Count == 0
                ? []
                : geometry.ModelObjectIds as Guid[] ?? geometry.ModelObjectIds.ToArray();
            layer.ModelObjectIdSet = layer.ModelObjectIds.Length == 0
                ? null
                : new HashSet<Guid>(layer.ModelObjectIds);
            // Extraction just changed which ids the hash must cover; force the next capture to
            // recompute it instead of reusing the pre-extraction value.
            layer.TransformHashTimestamp = 0;
            UploadHighlightGeometry(api, layer, geometry, triangleIndexCount, lineIndexCount, vertexArray, vertexBuffer, indexBuffer);
            // The key was captured before extraction learned which model objects it contains; record the
            // post-extraction hash so normal frames do not extract twice.
            layer.GeometryKey = CaptureHighlightCacheKey(layer, roots, familyHash, selectedObjectId);
        }

        private void UploadHighlightGeometry(
            OpenGlApi api,
            SelectionHighlightLayer layer,
            WorldSelectionMesh geometry,
            int triangleIndexCount,
            int lineIndexCount,
            uint vertexArray,
            uint vertexBuffer,
            uint indexBuffer)
        {
            layer.IndexCount = geometry.IndexCount;
            layer.TriangleIndexCount = triangleIndexCount;
            layer.LineIndexCount = lineIndexCount;
            if (geometry.IsEmpty == true)
            {
                layer.IndexCount = 0;
                layer.TriangleIndexCount = 0;
                layer.LineIndexCount = 0;
                return;
            }

            var vertexData = new float[geometry.VertexCount * 6];
            for (var index = 0; index < geometry.VertexCount; index++)
            {
                vertexData[index * 6] = geometry.Positions[index * 3];
                vertexData[index * 6 + 1] = geometry.Positions[index * 3 + 1];
                vertexData[index * 6 + 2] = geometry.Positions[index * 3 + 2];
                vertexData[index * 6 + 3] = geometry.Normals[index * 3];
                vertexData[index * 6 + 4] = geometry.Normals[index * 3 + 1];
                vertexData[index * 6 + 5] = geometry.Normals[index * 3 + 2];
            }

            api.BindVertexArray(vertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, vertexBuffer);
            UploadArray(api, OpenGlApi.ArrayBuffer, vertexData, OpenGlApi.DynamicDraw);
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, indexBuffer);
            UploadArray(api, OpenGlApi.ElementArrayBuffer, geometry.Indices, OpenGlApi.DynamicDraw);
            api.BindVertexArray(_vertexArray);
        }

        private Guid[] BuildSelectionFamily()
        {
            if (_selectionRoots.Count == 0)
            {
                return [];
            }

            var scene = Scene;
            if (scene is null)
            {
                return _selectionRoots.Keys.Order().ToArray();
            }

            if (EditLinkedParts || FaceSelectionEnabled)
            {
                // Selected parts are individual nodes; expanding them would select their linkset.
                // Select Face uses LLToolFace's selectObjectOnly(hit_obj, face) selection, which also
                // stops at the clicked prim rather than its root.
                return _selectionRoots.Keys.Order().ToArray();
            }

            return scene.CollectSelectionFamilies(_selectionRoots.Keys);
        }

        /// <summary>The selected objects with their linksets, after each change. The set is not changed afterwards.</summary>
        internal event Action<IReadOnlySet<Guid>>? SelectionFamilyChanged;

        /// <summary>Re-expands every selected root's linkset after the selection set changes.</summary>
        private void RebuildSelectionFamily()
        {
            _selectionFamily = BuildSelectionFamily();
            _selectionFamilySet = new HashSet<Guid>(_selectionFamily);
            _selectionFamilyHash = WorldSelectionGeometry.ComputeFamilyHash(_selectionFamily);
            SelectionFamilyChanged?.Invoke(_selectionFamilySet);
        }

        /// <summary>
        /// The linkset root that owns <paramref name="worldObject"/>. Avatars are their own root; a prim
        /// with no known parent is already a root.
        /// </summary>
        private WorldSceneObject? ResolveSelectionRoot(WorldSceneObject? worldObject)
        {
            if (worldObject is null || worldObject.Shape == WorldPrimitiveShape.Avatar || Scene is not { } scene)
            {
                return worldObject;
            }

            var current = worldObject;
            var visited = new HashSet<uint> { current.LocalId };
            for (var depth = 0; depth < 64; depth++)
            {
                if (current.ParentLocalId == 0
                    || visited.Add(current.ParentLocalId) == false
                    || scene.TryGetObjectByLocalId(current.ParentLocalId, out var parent) == false
                    || parent is null)
                {
                    break;
                }

                if (parent.Shape == WorldPrimitiveShape.Avatar)
                {
                    // An attachment linkset roots at the prim attached to the avatar, not at the
                    // avatar itself (LLViewerObject::getRootEdit stops there for attachments).
                    break;
                }

                current = parent;
            }

            return current;
        }

        private WorldSelectionMesh CreateSelectionBounds(WorldSceneObject worldObject)
        {
            var renderTransform = Scene?.TryGetRenderTransform(worldObject.Id, out var sceneTransform) == true
                ? SecondLifeCoordinates.ToRenderSpaceTransform(sceneTransform)
                : SecondLifeCoordinates.ToRenderSpaceTransform(
                    Matrix4x4.CreateScale(worldObject.Scale)
                    * Matrix4x4.CreateFromQuaternion(worldObject.Rotation)
                    * Matrix4x4.CreateTranslation(worldObject.Position));
            return WorldSelectionGeometry.CreateBoundingBox(renderTransform);
        }

        private void InvalidateSelectionGeometry()
        {
            _selectionLayer.Reset();
        }

        /// <summary>
        /// Converts the transient right-click highlight to a normal selection once the user chooses an
        /// action, matching the official viewer's convertTransient path (indra/newview/llselectmgr.cpp).
        /// </summary>
        public void PromoteContextSelection()
        {
            if (_selectionIsContext == false)
            {
                return;
            }

            _selectionIsContext = false;
            RequestNextFrameRendering();
        }
    }
}
