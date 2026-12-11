using System.Numerics;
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
    public sealed partial class WorldViewport
    {
        // LLSelectMgr::sSilhouetteParentColor ("Yellow") with SelectionHighlightAlpha * 2 = 0.8.
        private static readonly Vector4 NormalSelectionColor = new(1f, 1f, 0f, 0.8f);
        // ContextSilhouetteColor is EmphasisColor (0.3, 0.82, 1) * 0.5, so alpha 0.5
        // (indra/newview/llselectmgr.cpp).
        private static readonly Vector4 ContextSelectionColor = new(0.15f, 0.41f, 0.5f, 0.5f);

        private uint _selectionProgram;
        private uint _selectionVertexArray;
        private uint _selectionVertexBuffer;
        private uint _selectionIndexBuffer;
        private int _selectionViewProjectionLocation = -1;
        private int _selectionModelLocation = -1;
        private int _selectionThicknessLocation = -1;
        private int _selectionShellScaleLocation = -1;
        private int _selectionColorLocation = -1;
        private int _selectionIndexCount;
        private bool _selectionLineGeometry;
        private WorldSelectionMesh? _selectionGeometry;
        private WorldSelectionCacheKey _selectionGeometryKey;
        private WorldSelectionMesh? _selectionStaticGeometry;
        private (Guid SelectedId, long Generation, long FamilyHash) _selectionStaticGeometryKey;
        private bool _selectionStaticGeometryValid;
        private Guid[] _selectionFamily = [];
        private HashSet<Guid> _selectionFamilySet = [];
        private long _selectionFamilyHash;
        private Guid[] _selectionModelObjectIds = [];
        private bool _selectionIsContext;
        private WorldSceneObject? _selectedObject;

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
            api.BindVertexArray(_selectionVertexArray);
            api.GenBuffers(1, out _selectionVertexBuffer);
            api.GenBuffers(1, out _selectionIndexBuffer);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _selectionVertexBuffer);
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, _selectionIndexBuffer);
            // Position and normal are interleaved so one small stream feeds the shell expansion.
            const int stride = 6 * sizeof(float);
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, stride, IntPtr.Zero);
            api.EnableVertexAttribArray(1);
            api.VertexAttribPointer(1, 3, OpenGlApi.Float, false, stride, new IntPtr(3 * sizeof(float)));
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
        }

        private void DeleteSelectionResources(OpenGlApi api)
        {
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

            _selectionIndexCount = 0;
            _selectionGeometry = null;
            _selectionGeometryKey = default;
            _selectionModelObjectIds = [];
        }

        /// <summary>
        /// Draws the selected family after the scene and particles. The depth test keeps hidden geometry
        /// occluded; depth writes stay off so the translucent shells do not disturb later passes.
        /// </summary>
        private void DrawSelectionHighlight(OpenGlApi api, Matrix4x4 viewProjection, Vector3 cameraPosition)
        {
            if (_selectionProgram == 0 || _selectedObjectId == Guid.Empty)
            {
                return;
            }

            var cacheKey = CaptureSelectionCacheKey();
            if (_selectionGeometry is null || cacheKey != _selectionGeometryKey)
            {
                RebuildSelectionHighlightGeometry(api);
            }

            if (_selectionIndexCount == 0 || _selectionGeometry is not { } geometry)
            {
                return;
            }

            // LLSelectNode::renderOneSilhouette scales the band by the camera-to-object distance and the
            // camera FOV; our FOV is fixed, so the distance term is the whole scale.
            var thickness = MathF.Max(0.02f, Vector3.Distance(geometry.Center, cameraPosition) * 0.01f);
            var color = _selectionIsContext == true ? ContextSelectionColor : NormalSelectionColor;

            api.UseProgram(_selectionProgram);
            api.UniformMatrix4fv(_selectionViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.UniformMatrix4fv(_selectionModelLocation, 1, false, MatrixToOpenGlColumnMajor(Matrix4x4.Identity));
            api.BindVertexArray(_selectionVertexArray);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            api.Enable(OpenGlApi.CullFaceCapability);
            if (_selectionLineGeometry == true)
            {
                // Bounding-box fallback: no normals, so no expansion.
                api.SetCullFace(OpenGlApi.Back);
                api.Uniform1f(_selectionThicknessLocation, 0f);
                api.Uniform1f(_selectionShellScaleLocation, 0f);
                api.Uniform4f(_selectionColorLocation, color.X, color.Y, color.Z, MathF.Min(1f, color.W + 0.1f));
                api.DrawElements(OpenGlApi.Lines, _selectionIndexCount, OpenGlApi.UnsignedInt, IntPtr.Zero);
            }
            else
            {
                // Front-face culling turns the expanded shells into a band around the silhouette.
                api.SetCullFace(OpenGlApi.Front);
                api.Uniform1f(_selectionThicknessLocation, thickness);
                api.Uniform1f(_selectionShellScaleLocation, 1f);
                api.Uniform4f(_selectionColorLocation, color.X, color.Y, color.Z, color.W * 0.35f);
                api.DrawElements(OpenGlApi.Triangles, _selectionIndexCount, OpenGlApi.UnsignedInt, IntPtr.Zero);
                api.Uniform1f(_selectionShellScaleLocation, 0.35f);
                api.Uniform4f(_selectionColorLocation, color.X, color.Y, color.Z, color.W);
                api.DrawElements(OpenGlApi.Triangles, _selectionIndexCount, OpenGlApi.UnsignedInt, IntPtr.Zero);
            }

            api.SetCullFace(OpenGlApi.Back);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(true);
            api.Disable(OpenGlApi.Blend);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
        }

        private WorldSelectionCacheKey CaptureSelectionCacheKey()
        {
            var transformHash = _selectionModelObjectIds.Length == 0
                ? 0
                : WorldSelectionGeometry.ComputeTransformHash(_selectionModelObjectIds, GetModelTransform);
            if (_selectedObject is { } selected
                && Array.IndexOf(_selectionModelObjectIds, selected.Id) < 0)
            {
                // Fallback boxes for avatars, skinned attachments and extraction failures are baked from the
                // object's live transform, which changes without a mesh rebuild.
                transformHash ^= WorldSelectionGeometry.ComputeTransformHash(selected.Id, GetModelTransform);
            }

            return WorldSelectionGeometry.CreateCacheKey(
                _selectedObjectId,
                _activeMesh?.Generation ?? -1,
                _activeFlexibleMesh?.Generation ?? -1,
                _selectionFamilyHash,
                transformHash);
        }

        private void RebuildSelectionHighlightGeometry(OpenGlApi api)
        {
            var geometry = WorldSelectionMesh.Empty;
            if (_selectedObject is { } selected)
            {
                if (selected.Shape == WorldPrimitiveShape.Avatar)
                {
                    // The avatar body is GPU-skinned; use the proxy box instead of extracting overlay triangles.
                    geometry = CreateSelectionBounds(selected);
                }
                else
                {
                    // The static half only changes with the static mesh or linkset membership, so a moving
                    // dynamic prim does not force another full-region triangle scan.
                    var staticKey = (selected.Id, _activeMesh?.Generation ?? -1, _selectionFamilyHash);
                    if (_selectionStaticGeometryValid == false || _selectionStaticGeometryKey != staticKey)
                    {
                        _selectionStaticGeometry = WorldSelectionGeometry.Extract(
                            _activeMesh,
                            null,
                            _selectionFamilySet);
                        _selectionStaticGeometryKey = staticKey;
                        _selectionStaticGeometryValid = true;
                    }

                    var dynamicGeometry = WorldSelectionGeometry.Extract(
                        null,
                        _activeFlexibleMesh,
                        _selectionFamilySet,
                        GetModelTransform);
                    geometry = WorldSelectionGeometry.Combine(
                        _selectionStaticGeometry ?? WorldSelectionMesh.Empty,
                        dynamicGeometry);
                    if (geometry.IsEmpty == true)
                    {
                        // GPU-skinned attachments and objects outside the active mesh have no extractable triangles.
                        geometry = CreateSelectionBounds(selected);
                    }
                }
            }

            _selectionGeometry = geometry;
            _selectionModelObjectIds = geometry.ModelObjectIds.Count == 0
                ? []
                : geometry.ModelObjectIds as Guid[] ?? geometry.ModelObjectIds.ToArray();
            UploadSelectionGeometry(api, geometry);
            // The key was captured before extraction learned which model objects it contains; record the
            // post-extraction hash so normal frames do not extract twice.
            _selectionGeometryKey = CaptureSelectionCacheKey();
        }

        private void UploadSelectionGeometry(OpenGlApi api, WorldSelectionMesh geometry)
        {
            _selectionIndexCount = geometry.IndexCount;
            _selectionLineGeometry = geometry.IsLineGeometry;
            if (geometry.IsEmpty == true)
            {
                _selectionIndexCount = 0;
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

            api.BindVertexArray(_selectionVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _selectionVertexBuffer);
            UploadArray(api, OpenGlApi.ArrayBuffer, vertexData, OpenGlApi.DynamicDraw);
            api.BindBuffer(OpenGlApi.ElementArrayBuffer, _selectionIndexBuffer);
            UploadArray(api, OpenGlApi.ElementArrayBuffer, geometry.Indices, OpenGlApi.DynamicDraw);
            api.BindVertexArray(_vertexArray);
        }

        private Guid[] BuildSelectionFamily(WorldSceneObject? worldObject)
        {
            if (worldObject is null)
            {
                return [];
            }

            if (worldObject.Shape == WorldPrimitiveShape.Avatar)
            {
                // Avatars use the proxy box; worn attachments are not part of the highlighted prim family.
                return [worldObject.Id];
            }

            var scene = Scene;
            if (scene is null)
            {
                return [worldObject.Id];
            }

            return WorldSelectionGeometry.CollectFamily(
                scene.Capture(includeAttachmentState: false).Objects,
                worldObject.Id);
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
            _selectionGeometry = null;
            _selectionGeometryKey = default;
            _selectionModelObjectIds = [];
            _selectionIndexCount = 0;
            _selectionStaticGeometry = null;
            _selectionStaticGeometryKey = default;
            _selectionStaticGeometryValid = false;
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
