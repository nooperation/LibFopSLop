using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// SELECT_TYPE_HUD editing. A selection worn on a HUD point is edited in the HUD camera: an orthographic view
    /// scaled by the HUD zoom (LLAgentCamera::mHUDCurZoom). The manipulator keeps working in its usual "render
    /// space", but for a HUD selection that space is the HUD pass's own: x right and y up in viewport heights,
    /// z toward the viewer. Each HUD root gets an attachment frame mapping its offset into that space, so the
    /// BG3 frame paths (box, preview, commit in attachment space) need no HUD branch of their own.
    /// </summary>
    public partial class WorldViewport
    {
        // llviewerdisplay.cpp:1276-1279: the target is clamped to [0.1, 1] and the current zoom follows it with a
        // 0.03 s smooth interpolant (llcriticaldamp.cpp:117-120).
        private const float HudMinimumZoom = 0.1f;
        private const float HudZoomTimeConstantSeconds = 0.03f;
        // The orthographic HUD manipulator space has no eye. Directions to the camera are +z; a virtual eye
        // 1/zoom in front of the pivot makes the range-based grid formulas use the HUD's pixel scale
        // (LLManip::getSubdivisionLevel uses 1/mHUDCurZoom as the HUD range, llmanip.cpp:183-186).
        private const float HudPoseEyeDistance = 1000f;

        private float _hudTargetZoom = 1f;
        private float _hudCurrentZoom = 1f;
        private long _hudZoomTimestamp;
        // True while the manipulator works on a HUD selection; set by every manipulator entry point.
        private bool _manipulatorHud;
        // HUD selection silhouettes, rebuilt only when the HUD mesh, selection, zoom or viewport height changes.
        private readonly List<float> _hudSilhouetteFloats = [];
        private readonly Dictionary<(uint A, uint B), int> _hudSilhouetteEdges = [];
        private float[] _hudSilhouetteData = [];
        private int _hudSilhouetteVertexCount;
        private int _hudSilhouetteKey;
        private bool _hudSilhouetteDirty;
        private uint _hudSilhouetteVertexArray;
        private uint _hudSilhouetteVertexBuffer;

        /// <summary>LLAgentCamera::mHUDCurZoom: the zoom the HUD pass draws with now.</summary>
        public float HudZoom => _hudCurrentZoom;

        /// <summary>LLAgentCamera::mHUDTargetZoom.</summary>
        public float HudTargetZoom => _hudTargetZoom;

        /// <summary>True when the manipulator currently edits a HUD selection.</summary>
        public bool ManipulatorIsHud => _manipulatorHud;

        /// <summary>
        /// The HUD pass projection: ortho(-aspect/2, aspect/2, -1/2, 1/2) around the screen centre, scaled by the
        /// HUD zoom (get_hud_matrices, llviewerdisplay.cpp:1398-1426).
        /// </summary>
        internal static Matrix4x4 HudProjection(float aspect, float zoom) =>
            Matrix4x4.CreateScale(zoom, zoom, 1f) * Matrix4x4.CreateOrthographic(aspect, 1f, 0.01f, 100f);

        /// <summary>The manipulator's HUD projection: the same x/y mapping with a depth range around the HUD.</summary>
        private Matrix4x4 HudManipulatorProjection()
        {
            var aspect = Bounds.Height > 0 ? (float)(Bounds.Width / Bounds.Height) : 1f;
            return Matrix4x4.CreateScale(_hudCurrentZoom, _hudCurrentZoom, 1f)
                * Matrix4x4.CreateOrthographic(aspect, 1f, -50f, 50f);
        }

        /// <summary>
        /// Chooses the manipulator camera for the current selection: the HUD camera for a HUD selection,
        /// otherwise the rendered world view-projection.
        /// </summary>
        private Matrix4x4 ManipulatorViewProjection(Matrix4x4 worldViewProjection)
        {
            _manipulatorHud = SelectionIsHud();
            return _manipulatorHud ? HudManipulatorProjection() : worldViewProjection;
        }

        /// <summary>The manipulator camera chosen when the current hover, press or drag began.</summary>
        private Matrix4x4 CurrentManipulatorViewProjection(Matrix4x4 worldViewProjection) =>
            _manipulatorHud ? HudManipulatorProjection() : worldViewProjection;

        /// <summary>LLSelectMgr::getSelectTypeForObject == SELECT_TYPE_HUD for the selection's anchor root.</summary>
        private bool SelectionIsHud()
        {
            if (_selectionRoots.Count == 0 || Scene is not { } scene)
            {
                return false;
            }

            if (_selectionRoots.TryGetValue(_selectedObjectId, out var anchor) == false)
            {
                foreach (var root in _selectionRoots.Values)
                {
                    anchor = root;
                    break;
                }
            }

            return anchor is not null && IsHudObject(scene, anchor);
        }

        /// <summary>True for a prim of a linkset worn on one of the eight HUD points.</summary>
        private static bool IsHudObject(WorldScene scene, WorldSceneObject worldObject)
        {
            var current = worldObject;
            for (var depth = 0; depth < 64; depth++)
            {
                if (current.AttachmentPoint != 0)
                {
                    return current.ParentLocalId != 0 && WorldHudLayout.IsHudPoint(current.AttachmentPoint);
                }

                if (current.ParentLocalId == 0
                    || scene.TryGetObjectByLocalId(current.ParentLocalId, out var parent) == false
                    || parent is null)
                {
                    return false;
                }

                current = parent;
            }

            return false;
        }

        /// <summary>The attachment frame of a HUD root in manipulator HUD space (WorldHudLayout.ManipulatorFrame).</summary>
        private bool TryGetHudAttachmentFrame(WorldSceneObject worldObject, out WorldRigidPose frame)
        {
            if (worldObject.ParentLocalId == 0 || WorldHudLayout.IsHudPoint(worldObject.AttachmentPoint) == false)
            {
                frame = default;
                return false;
            }

            var aspect = Bounds.Height > 0 ? (float)(Bounds.Width / Bounds.Height) : 1f;
            frame = WorldHudLayout.ManipulatorFrame(worldObject.AttachmentPoint, aspect);
            return true;
        }

        /// <summary>
        /// LLSelectMgr::getGrid for SELECT_TYPE_HUD in world mode: the HUD origin with identity HUD rotation and
        /// GridResolution capped at 0.5 (llselectmgr.cpp:1452-1453, 1472-1474).
        /// </summary>
        private WorldGridFrame HudWorldGridFrame() =>
            new(Vector3.Zero, WorldHudLayout.ManipulatorRotation, new Vector3(MathF.Min(GridResolution, 0.5f)));

        /// <summary>
        /// A screen-constant size: for a HUD selection pixels / view height / zoom (mArrowLengthMeters,
        /// llmaniptranslate.cpp:1832-1836; mBoxHandleSize, llmanipscale.cpp:236-240), otherwise the perspective rule.
        /// </summary>
        private float ManipulatorScreenMeters(float range, float viewportHeight, float pixels, float verticalFieldOfView)
        {
            if (_manipulatorHud)
            {
                return viewportHeight > 0 && pixels > 0 ? pixels / viewportHeight / _hudCurrentZoom : 0f;
            }

            return WorldManipulatorMath.ScreenConstantMeters(range, viewportHeight, pixels, verticalFieldOfView);
        }

        /// <summary>Pixels per meter at unit range: the view height for the orthographic HUD camera.</summary>
        private float ManipulatorPixelMeterRatio(float viewportHeight) =>
            _manipulatorHud ? viewportHeight : WorldBuildGrid.PixelMeterRatio(viewportHeight, _currentFieldOfView);

        /// <summary>mSnapOffsetMeters: 1.5 arrow lengths for a HUD selection (llmaniptranslate.cpp:1232-1236).</summary>
        private float ManipulatorSnapOffsetMeters(float range, float viewportHeight) =>
            _manipulatorHud
                ? ManipulatorScreenMeters(range, viewportHeight, WorldBuildGrid.AxisArrowLengthPixels, _currentFieldOfView) * 1.5f
                : WorldBuildGrid.SnapOffsetMeters(range, viewportHeight, _currentFieldOfView);

        /// <summary>
        /// The camera the manipulator's screen-aligned parts face, in SL convention. The HUD camera looks into
        /// the screen (cam_at_axis (1,0,0) in HUD space, llmaniprotate.cpp:800-803), which is +Y here.
        /// </summary>
        private WorldCameraPose? ManipulatorCameraPose()
        {
            if (_manipulatorHud)
            {
                var focus = _manipulatorPivotSl;
                return new WorldCameraPose(focus - Vector3.UnitY * HudPoseEyeDistance, focus);
            }

            return Camera?.CapturePose();
        }

        /// <summary>The HUD camera's virtual eye: 1/zoom in front of the pivot.</summary>
        private Vector3 HudManipulatorEyeRender() =>
            _manipulatorPivotRender + Vector3.UnitZ * (1f / _hudCurrentZoom);

        /// <summary>
        /// Per frame: a selection that is not a HUD selection resets the zoom (LLSelectMgr::resetAgentHUDZoom,
        /// llselectmgr.cpp:7526-7544), otherwise the current zoom eases toward the clamped target.
        /// </summary>
        private void UpdateHudZoom()
        {
            var now = Stopwatch.GetTimestamp();
            var seconds = _hudZoomTimestamp == 0 ? 0f : (float)Stopwatch.GetElapsedTime(_hudZoomTimestamp, now).TotalSeconds;
            _hudZoomTimestamp = now;
            if (_hudTargetZoom != 1f && SelectionIsHud() == false)
            {
                _hudTargetZoom = 1f;
                _hudCurrentZoom = 1f;
                return;
            }

            _hudTargetZoom = Math.Clamp(_hudTargetZoom, HudMinimumZoom, 1f);
            if (_hudCurrentZoom == _hudTargetZoom)
            {
                return;
            }

            var interpolant = Math.Clamp(1f - MathF.Pow(2f, -seconds / HudZoomTimeConstantSeconds), 0f, 1f);
            _hudCurrentZoom += (_hudTargetZoom - _hudCurrentZoom) * interpolant;
            if (MathF.Abs(_hudCurrentZoom - _hudTargetZoom) < 0.0005f)
            {
                _hudCurrentZoom = _hudTargetZoom;
            }

            RequestNextFrameRendering();
        }

        /// <summary>
        /// The wheel with a HUD selection in build mode zooms the HUD instead of the camera: each notch divides the
        /// target by 0.8^-clicks (llagentcamera.cpp:2242-2246 and 960-965). Wheel-up is a negative click.
        /// </summary>
        internal bool TryZoomHud(float notches)
        {
            if (ManipulatorEnabled == false || notches == 0f || SelectionIsHud() == false)
            {
                return false;
            }

            var clicks = -notches;
            _hudTargetZoom = Math.Clamp(_hudTargetZoom / MathF.Pow(0.8f, -clicks), HudMinimumZoom, 1f);
            DiagnosticsHub.Record("viewer", "HUD zoom.", new { notches, target = _hudTargetZoom, current = _hudCurrentZoom });
            RequestNextFrameRendering();
            return true;
        }

        /// <summary>Draws a HUD selection's silhouettes and manipulator on the output framebuffer after the HUD pass.</summary>
        private void DrawHudManipulator(OpenGlApi api, int framebuffer, int pixelWidth, int pixelHeight)
        {
            if (_selectionRoots.Count == 0 || SelectionIsHud() == false)
            {
                return;
            }

            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, pixelWidth, pixelHeight);
            DrawHudSilhouettes(api, pixelWidth, pixelHeight);
            if (ManipulatorEnabled)
            {
                DrawMoveManipulator(api, Matrix4x4.Identity, Vector3.Zero, hudPass: true);
            }

            api.BindVertexArray(_vertexArray);
        }

        /// <summary>
        /// The selection silhouette of a HUD selection, drawn with the HUD camera over the HUD (renderSilhouettes for
        /// SELECT_TYPE_HUD, llselectmgr.cpp:7316-7330). The world pass skips HUD selections, whose world transform is
        /// the screen joint's posed position beside the avatar.
        /// </summary>
        private void DrawHudSilhouettes(OpenGlApi api, int pixelWidth, int pixelHeight)
        {
            if (ShowSelectionOutlines == false
                || HudVisible == false
                || _manipulatorProgram == 0
                || pixelHeight <= 0
                || _activeHudMesh is not { } mesh)
            {
                return;
            }

            var zoom = _hudCurrentZoom;
            var color = _selectionIsContext == true ? ContextSelectionColor : NormalSelectionColor;
            var key = HashCode.Combine(RuntimeHelpers.GetHashCode(mesh), _selectionFamilyHash, zoom, pixelHeight, color);
            if (key != _hudSilhouetteKey)
            {
                _hudSilhouetteKey = key;
                _hudSilhouetteFloats.Clear();
                // Two output pixels wide on screen whatever the zoom.
                var halfWidth = 1f / (pixelHeight * zoom);
                _hudSilhouetteVertexCount = WorldHudSilhouette.Append(
                    mesh,
                    _selectionFamilySet,
                    halfWidth,
                    color,
                    _hudSilhouetteFloats,
                    _hudSilhouetteEdges);
                if (_hudSilhouetteData.Length < _hudSilhouetteFloats.Count)
                {
                    _hudSilhouetteData = new float[Math.Max(_hudSilhouetteFloats.Count, _hudSilhouetteData.Length * 2)];
                }

                CollectionsMarshal.AsSpan(_hudSilhouetteFloats).CopyTo(_hudSilhouetteData);
                _hudSilhouetteDirty = true;
            }

            if (_hudSilhouetteVertexCount == 0)
            {
                return;
            }

            if (_hudSilhouetteVertexArray == 0)
            {
                api.GenVertexArrays(1, out _hudSilhouetteVertexArray);
                api.BindVertexArray(_hudSilhouetteVertexArray);
                api.GenBuffers(1, out _hudSilhouetteVertexBuffer);
                api.BindBuffer(OpenGlApi.ArrayBuffer, _hudSilhouetteVertexBuffer);
                const int stride = WorldHudSilhouette.FloatsPerVertex * sizeof(float);
                api.EnableVertexAttribArray(0);
                api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, stride, IntPtr.Zero);
                api.EnableVertexAttribArray(3);
                api.VertexAttribPointer(3, 4, OpenGlApi.Float, false, stride, new IntPtr(3 * sizeof(float)));
                _hudSilhouetteDirty = true;
            }

            api.UseProgram(_manipulatorProgram);
            api.BindVertexArray(_hudSilhouetteVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _hudSilhouetteVertexBuffer);
            if (_hudSilhouetteDirty)
            {
                var handle = GCHandle.Alloc(_hudSilhouetteData, GCHandleType.Pinned);
                try
                {
                    api.BufferData(
                        OpenGlApi.ArrayBuffer,
                        new IntPtr(_hudSilhouetteVertexCount * WorldHudSilhouette.FloatsPerVertex * sizeof(float)),
                        handle.AddrOfPinnedObject(),
                        OpenGlApi.DynamicDraw);
                }
                finally
                {
                    handle.Free();
                }

                _hudSilhouetteDirty = false;
            }

            var aspect = pixelWidth / (float)pixelHeight;
            api.UniformMatrix4fv(_manipulatorViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(HudProjection(aspect, zoom)));
            api.Uniform1f(_manipulatorAlphaLocation, 1f);
            api.Disable(OpenGlApi.DepthTest);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            SetCullFace(api, false);
            api.DrawArrays(OpenGlApi.Triangles, 0, _hudSilhouetteVertexCount);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthMask(true);
            api.Disable(OpenGlApi.Blend);
            SetCullFace(api, true);
        }

        private void DeleteHudSilhouetteResources(OpenGlApi api)
        {
            if (_hudSilhouetteVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _hudSilhouetteVertexBuffer);
                _hudSilhouetteVertexBuffer = 0;
            }

            if (_hudSilhouetteVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _hudSilhouetteVertexArray);
                _hudSilhouetteVertexArray = 0;
            }

            _hudSilhouetteKey = 0;
            _hudSilhouetteVertexCount = 0;
        }

        /// <summary>
        /// The white viewport outline drawn while the HUD is zoomed out (render_ui, llviewerdisplay.cpp:1712-1727):
        /// the full viewport rectangle in manipulator HUD space, one pixel wide on screen.
        /// </summary>
        private void AppendHudZoomOutline(float viewportWidth, float viewportHeight)
        {
            if (_manipulatorHud == false || _hudCurrentZoom >= 0.98f || viewportHeight <= 0)
            {
                return;
            }

            var halfWidth = viewportWidth / viewportHeight * 0.5f;
            const float HalfHeight = 0.5f;
            var thickness = 1f / (viewportHeight * _hudCurrentZoom);
            var color = new Vector4(1f, 1f, 1f, 1f);
            AppendHudOutlineEdge(new Vector3(-halfWidth, HalfHeight, 0), new Vector3(halfWidth, HalfHeight, 0), Vector3.UnitY, thickness, color);
            AppendHudOutlineEdge(new Vector3(-halfWidth, -HalfHeight, 0), new Vector3(halfWidth, -HalfHeight, 0), Vector3.UnitY, thickness, color);
            AppendHudOutlineEdge(new Vector3(-halfWidth, -HalfHeight, 0), new Vector3(-halfWidth, HalfHeight, 0), Vector3.UnitX, thickness, color);
            AppendHudOutlineEdge(new Vector3(halfWidth, -HalfHeight, 0), new Vector3(halfWidth, HalfHeight, 0), Vector3.UnitX, thickness, color);
            PublishManipulatorVertices();
        }

        private void AppendHudOutlineEdge(Vector3 start, Vector3 end, Vector3 across, float thickness, Vector4 color)
        {
            var offset = across * (thickness * 0.5f);
            AddManipulatorQuad(start - offset, end - offset, end + offset, start + offset, color);
        }
    }
}
