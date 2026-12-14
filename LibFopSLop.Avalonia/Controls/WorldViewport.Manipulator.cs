using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Input;
using Avalonia.OpenGL;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Controls
{
    public sealed partial class WorldViewport
    {
        // LLManipTranslate constants: 50-pixel arrow, 10-pixel hotspot, 1.8x plane offset and a
        // 48 m drag cap (llmaniptranslate.cpp / llmanip.cpp; WorldManipulatorMath carries the math).
        private const float ManipulatorMaximumDragDistance = 48f;
        private const float ManipulatorMinimumDistance = 0.05f;

        private static readonly Vector4[] s_manipulatorAxisColors =
        [
            new(0.95f, 0.18f, 0.18f, 0.9f),
            new(0.18f, 0.9f, 0.28f, 0.9f),
            new(0.25f, 0.45f, 1f, 0.9f),
        ];

        public static readonly StyledProperty<bool> ManipulatorEnabledProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(ManipulatorEnabled));

        public static readonly StyledProperty<int> ManipulatorModeIndexProperty =
            AvaloniaProperty.Register<WorldViewport, int>(
                nameof(ManipulatorModeIndex),
                defaultValue: 0,
                coerce: (_, value) => Math.Clamp(value, 0, 2));

        public static readonly StyledProperty<bool> ManipulatorSnapEnabledProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(ManipulatorSnapEnabled));

        /// <summary>
        /// Tools.EditLinkedParts: selection targets the picked child prim instead of expanding to its
        /// linkset family (LLToolSelect::handleMouseUp passes the setting as ignore_group).
        /// </summary>
        public static readonly StyledProperty<bool> EditLinkedPartsProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(EditLinkedParts));

        public static readonly DirectProperty<WorldViewport, string> ManipulatorReadoutTextProperty =
            AvaloniaProperty.RegisterDirect<WorldViewport, string>(
                nameof(ManipulatorReadoutText),
                control => control.ManipulatorReadoutText);

        public static readonly DirectProperty<WorldViewport, bool> ManipulatorReadoutVisibleProperty =
            AvaloniaProperty.RegisterDirect<WorldViewport, bool>(
                nameof(ManipulatorReadoutVisible),
                control => control.ManipulatorReadoutVisible);

        private uint _manipulatorProgram;
        private uint _manipulatorVertexArray;
        private uint _manipulatorVertexBuffer;
        private int _manipulatorViewProjectionLocation = -1;
        private int _manipulatorAlphaLocation = -1;
        private readonly List<float> _manipulatorVertices = [];
        private float[] _manipulatorVertexData = [];
        private int _manipulatorVertexCount;
        private bool _manipulatorVisible;
        // The gizmo is screen-constant, so its state and VBO depend on the camera projection and the
        // selection, not on the frame count. Rebuilding and re-uploading it every frame was pure
        // waste while the camera and selected objects were stationary.
        private int _manipulatorRefreshKey = int.MinValue;
        private long _manipulatorRefreshTimestamp;
        private bool _manipulatorBufferDirty;
        private bool _manipulatorCanMove;
        private int _manipulatorHoverAxis = -1;
        private int _manipulatorDragAxis = -1;
        private bool _manipulatorDragActive;
        private bool _manipulatorPreviewActive;
        private bool _manipulatorAwaitingCommit;
        private bool _manipulatorRotationDrag;
        private bool _manipulatorPlaneDrag;
        private bool _manipulatorStretchDrag;
        private bool _manipulatorCanModify;
        private bool _manipulatorCanManipulate;
        private int _manipulatorHoverPlane = -1;
        private int _manipulatorDragPlane = -1;
        private int _manipulatorHoverCorner = -1;
        private int _manipulatorDragCorner = -1;
        private float _manipulatorRingRadiusMeters;
        private float _manipulatorScaleFactor = 1f;
        private float _manipulatorScaleDiagonalMeters;
        private Vector3 _manipulatorBoundsCenterSl;
        private Quaternion _manipulatorBoxRotationSl = Quaternion.Identity;
        private Vector3 _manipulatorBoxHalfExtentsSl;
        private int _manipulatorBoxMemberCount;
        private WorldManipulatorBoxMemberDiagnostics? _manipulatorBoxFarthestMember;
        private Vector3 _manipulatorOppositeCornerSl;
        private Vector3 _manipulatorScaleAnchorBaseline;
        private Vector2 _manipulatorScaleOppositeScreen;
        private Vector2 _manipulatorScaleCornerScreen;
        private readonly Vector3[] _manipulatorCornerRender = new Vector3[8];
        private readonly Vector3[] _manipulatorCornerScreen = new Vector3[8];
        private readonly bool[] _manipulatorCornerProjected = new bool[8];
        private readonly Vector3[] _manipulatorFaceRender = new Vector3[6];
        private readonly Vector3[] _manipulatorFaceScreen = new Vector3[6];
        private readonly bool[] _manipulatorFaceProjected = new bool[6];
        private readonly Vector3[] _manipulatorFaceAimScreen = new Vector3[6];
        private readonly bool[] _manipulatorFaceAimProjected = new bool[6];
        private readonly Vector3[] _manipulatorFaceAxisSl = new Vector3[6];
        private readonly Vector3[] _manipulatorFaceAxisRender = new Vector3[6];
        private int _manipulatorHoverFace = -1;
        private int _manipulatorDragFace = -1;
        private bool _manipulatorFaceDrag;
        private int _manipulatorFaceLocalAxis;
        private float _manipulatorFaceDeltaMeters;
        private float _manipulatorFaceSnapBaselineMeters;
        private Vector3 _manipulatorFaceDragPlanePoint;
        private Vector3 _manipulatorFaceDragPlaneNormal;
        private Vector3 _manipulatorFaceDragStart;
        private float _manipulatorRotationStartAngle;
        private float _manipulatorRotationLastAngle;
        private float _manipulatorRotationAccumulated;
        private Vector3 _manipulatorRotationAxisSl;
        private Quaternion _manipulatorRotationAnchorBaseline = Quaternion.Identity;
        private Quaternion _manipulatorAnchorRotationSl = Quaternion.Identity;
        private Vector3 _manipulatorAnchorScaleSl = Vector3.One;
        private Vector3 _manipulatorPivotRender;
        private Vector3 _manipulatorPivotSl;
        private float _manipulatorArrowLengthMeters;
        private Vector3 _manipulatorDragPlanePoint;
        private Vector3 _manipulatorDragPlaneNormal;
        private Vector3 _manipulatorDragStart;
        private Vector3 _manipulatorDragDeltaRender;
        private Vector3 _manipulatorDragPivotStartSl;
        private Guid[] _manipulatorDragRootIds = [];
        private bool _manipulatorDragShiftCopy;
        private bool _manipulatorCopyRequested;
        private Point _manipulatorDragPressScreen;
        private Guid _manipulatorDragAnchorId;
        private (Guid Id, ulong RegionHandle, uint LocalId, uint ParentLocalId, Vector3 Position, Quaternion Rotation, Quaternion WorldRotation, Vector3 Scale)[] _manipulatorPreviewBaselines = [];
        private readonly Vector3[] _manipulatorAxisStartScreen = new Vector3[3];
        private readonly Vector3[] _manipulatorAxisEndScreen = new Vector3[3];
        private readonly bool[] _manipulatorAxisProjected = new bool[3];
        private readonly Vector3[] _manipulatorRingSampleScreen = new Vector3[3];
        private readonly bool[] _manipulatorRingSampleProjected = new bool[3];
        private readonly Vector3[] _manipulatorPlaneSampleScreen = new Vector3[3];
        private readonly bool[] _manipulatorPlaneProjected = new bool[3];
        private readonly Vector3[] _manipulatorPlaneCenterRender = new Vector3[3];
        private readonly Vector3[,] _manipulatorPlaneCornersScreen = new Vector3[3, 4];
        private readonly Vector3[,] _manipulatorPlaneCornersRender = new Vector3[3, 4];
        private readonly bool[] _manipulatorPlaneVisible = new bool[3];
        private Vector3 _manipulatorPivotScreen;
        private bool _manipulatorPivotScreenProjected;
        private string _manipulatorReadoutText = string.Empty;
        private bool _manipulatorReadoutVisible;
        private string? _lastManipulatorCommitError;
        private bool _manipulatorForceDrag;

        /// <summary>Shows the build-floater manipulator on the current prim selection.</summary>
        public bool ManipulatorEnabled
        {
            get => GetValue(ManipulatorEnabledProperty);
            set => SetValue(ManipulatorEnabledProperty, value);
        }

        /// <summary>0 = translate arrows, 1 = rotate rings (the official Move/Rotate tool radio).</summary>
        public int ManipulatorModeIndex
        {
            get => GetValue(ManipulatorModeIndexProperty);
            set => SetValue(ManipulatorModeIndexProperty, value);
        }

        public bool IsRotateManipulator => ManipulatorModeIndex == 1;

        public bool IsStretchManipulator => ManipulatorModeIndex == 2;

        /// <summary>0.5 m grid snapping for translate drags and 5.625° detents for rotate drags.</summary>
        public bool ManipulatorSnapEnabled
        {
            get => GetValue(ManipulatorSnapEnabledProperty);
            set => SetValue(ManipulatorSnapEnabledProperty, value);
        }

        /// <summary>
        /// Build-floater "Edit linked parts": click and rectangle selection target individual child
        /// prims, and the manipulator edits only those parts through SetPartTransformAsync.
        /// </summary>
        public bool EditLinkedParts
        {
            get => GetValue(EditLinkedPartsProperty);
            set => SetValue(EditLinkedPartsProperty, value);
        }

        public string ManipulatorReadoutText
        {
            get => _manipulatorReadoutText;
            private set => SetAndRaise(ManipulatorReadoutTextProperty, ref _manipulatorReadoutText, value);
        }

        public bool ManipulatorReadoutVisible
        {
            get => _manipulatorReadoutVisible;
            private set => SetAndRaise(ManipulatorReadoutVisibleProperty, ref _manipulatorReadoutVisible, value);
        }

        /// <summary>Diagnostics/test hook: the last commit error, or null after a successful move.</summary>
        public string? LastManipulatorCommitError => _lastManipulatorCommitError;

        /// <summary>
        /// Diagnostics-only override that lets the gizmo capture a drag on an immovable selection.
        /// The commit still goes through the normal library permission gate, so the server's rejection
        /// is what the test observes; the local preview rolls back on failure.
        /// </summary>
        public bool ManipulatorForceDrag
        {
            get => _manipulatorForceDrag;
            set
            {
                _manipulatorForceDrag = value;
                RequestNextFrameRendering();
            }
        }

        public sealed record WorldManipulatorMoveRequest(Guid AnchorId, IReadOnlyList<Guid> RootIds, Vector3 Delta);

        public sealed record WorldManipulatorRotateRequest(
            Guid AnchorId,
            IReadOnlyList<Guid> RootIds,
            Quaternion Delta,
            Vector3 Pivot);

        public sealed record WorldManipulatorRingDiagnostics(
            int Index,
            string Name,
            float PointX,
            float PointY,
            bool Projected);

        public sealed record WorldManipulatorPlaneDiagnostics(
            int Index,
            string Name,
            float CenterX,
            float CenterY,
            bool Projected);

        public sealed record WorldManipulatorCornerDiagnostics(
            int Index,
            float X,
            float Y,
            bool Projected);

        public sealed record WorldManipulatorScaleRequest(
            Guid AnchorId,
            IReadOnlyList<Guid> RootIds,
            float Factor,
            Vector3 OppositeCorner);

        public sealed record WorldManipulatorFaceScaleRequest(
            Guid AnchorId,
            IReadOnlyList<Guid> RootIds,
            Vector3 Axis,
            float DeltaMeters);

        public sealed record WorldManipulatorBoxMemberDiagnostics(
            Guid Id,
            uint LocalId,
            uint ParentLocalId,
            float[] Position,
            float DistanceFromAnchor);

        public sealed record WorldManipulatorFaceDiagnostics(
            int Index,
            string Name,
            float X,
            float Y,
            bool Projected,
            float AimX,
            float AimY,
            bool AimProjected);

        public sealed record WorldManipulatorAxisDiagnostics(
            int Index,
            string Name,
            float StartX,
            float StartY,
            float EndX,
            float EndY,
            bool Projected);

        public sealed record WorldManipulatorDiagnostics(
            bool Enabled,
            bool Visible,
            bool CanMove,
            bool CanModify,
            bool CanManipulate,
            bool DragActive,
            int HoverAxis,
            int DragAxis,
            int HoverCorner,
            int DragCorner,
            int HoverFace,
            int DragFace,
            float FaceDeltaMeters,
            float ScaleFactor,
            float ScaleDiagonalMeters,
            float ArrowLengthMeters,
            float RingRadiusMeters,
            string Mode,
            bool Snap,
            bool ShiftCopy,
            bool CopyRequested,
            int HoverPlane,
            int DragPlane,
            float RotationDeltaDegrees,
            float[]? Pivot,
            float PivotScreenX,
            float PivotScreenY,
            bool PivotScreenProjected,
            float[] DragDelta,
            float[]? BoxCenter,
            float[]? BoxHalfExtents,
            int BoxMemberCount,
            WorldManipulatorBoxMemberDiagnostics? BoxFarthestMember,
            string Readout,
            string? LastCommitError,
            IReadOnlyList<WorldManipulatorAxisDiagnostics> Axes,
            IReadOnlyList<WorldManipulatorRingDiagnostics> Rings,
            IReadOnlyList<WorldManipulatorPlaneDiagnostics> Planes,
            IReadOnlyList<WorldManipulatorCornerDiagnostics> Corners,
            IReadOnlyList<WorldManipulatorFaceDiagnostics> Faces);

        /// <summary>Raised on release when a move drag should be committed through the library transform path.</summary>
        public event EventHandler<WorldManipulatorMoveRequest>? ManipulatorMoveRequested;

        /// <summary>Raised on release when a rotate ring drag should be committed.</summary>
        public event EventHandler<WorldManipulatorRotateRequest>? ManipulatorRotateRequested;

        /// <summary>Raised on release when a stretch corner drag should be committed.</summary>
        public event EventHandler<WorldManipulatorScaleRequest>? ManipulatorScaleRequested;

        /// <summary>Raised on release when a one-axis stretch face drag should be committed.</summary>
        public event EventHandler<WorldManipulatorFaceScaleRequest>? ManipulatorFaceScaleRequested;

        /// <summary>
        /// Raised once during a Shift translate drag when it leaves the official 2 px slop: the
        /// selection is duplicated at its pre-drag position and the originals keep moving
        /// (LLManipTranslate::handleHover's MASK_COPY -> selectDuplicate(zero, false)).
        /// </summary>
        public event EventHandler<WorldManipulatorCopyRequest>? ManipulatorCopyRequested;

        public sealed record WorldManipulatorCopyRequest(Guid AnchorId, IReadOnlyList<Guid> RootIds);

        public WorldManipulatorDiagnostics DescribeManipulator()
        {
            var axes = new WorldManipulatorAxisDiagnostics[3];
            for (var index = 0; index < axes.Length; index++)
            {
                var start = _manipulatorAxisStartScreen[index];
                var end = _manipulatorAxisEndScreen[index];
                axes[index] = new WorldManipulatorAxisDiagnostics(
                    index,
                    index switch { 0 => "X", 1 => "Y", _ => "Z" },
                    start.X,
                    start.Y,
                    end.X,
                    end.Y,
                    _manipulatorAxisProjected[index]);
            }

            var rings = new WorldManipulatorRingDiagnostics[3];
            for (var index = 0; index < rings.Length; index++)
            {
                var point = _manipulatorRingSampleScreen[index];
                rings[index] = new WorldManipulatorRingDiagnostics(
                    index,
                    index switch { 0 => "X", 1 => "Y", _ => "Z" },
                    point.X,
                    point.Y,
                    _manipulatorRingSampleProjected[index]);
            }

            var planes = new WorldManipulatorPlaneDiagnostics[3];
            for (var index = 0; index < planes.Length; index++)
            {
                var point = _manipulatorPlaneSampleScreen[index];
                planes[index] = new WorldManipulatorPlaneDiagnostics(
                    index,
                    index switch { 0 => "YZ", 1 => "XZ", _ => "XY" },
                    point.X,
                    point.Y,
                    _manipulatorPlaneProjected[index]);
            }

            var corners = new WorldManipulatorCornerDiagnostics[8];
            for (var index = 0; index < corners.Length; index++)
            {
                var point = _manipulatorCornerScreen[index];
                corners[index] = new WorldManipulatorCornerDiagnostics(
                    index,
                    point.X,
                    point.Y,
                    _manipulatorCornerProjected[index]);
            }

            var faces = new WorldManipulatorFaceDiagnostics[6];
            for (var index = 0; index < faces.Length; index++)
            {
                var point = _manipulatorFaceScreen[index];
                var aim = _manipulatorFaceAimScreen[index];
                faces[index] = new WorldManipulatorFaceDiagnostics(
                    index,
                    WorldManipulatorMath.FaceName(index),
                    point.X,
                    point.Y,
                    _manipulatorFaceProjected[index],
                    aim.X,
                    aim.Y,
                    _manipulatorFaceAimProjected[index]);
            }

            var dragDeltaSl = SecondLifeCoordinates.ToSecondLifeDirection(_manipulatorDragDeltaRender);
            return new WorldManipulatorDiagnostics(
                ManipulatorEnabled,
                _manipulatorVisible,
                _manipulatorCanMove,
                _manipulatorCanModify,
                _manipulatorCanManipulate,
                _manipulatorDragActive,
                _manipulatorHoverAxis,
                _manipulatorDragAxis,
                _manipulatorHoverCorner,
                _manipulatorDragCorner,
                _manipulatorHoverFace,
                _manipulatorDragFace,
                _manipulatorFaceDrag ? _manipulatorFaceDeltaMeters : 0f,
                _manipulatorStretchDrag ? _manipulatorScaleFactor : 1f,
                _manipulatorStretchDrag && _manipulatorFaceDrag == false
                    ? _manipulatorScaleDiagonalMeters
                    : 0f,
                _manipulatorArrowLengthMeters,
                _manipulatorRingRadiusMeters,
                IsRotateManipulator ? "Rotate" : (IsStretchManipulator ? "Stretch" : "Translate"),
                ManipulatorSnapEnabled,
                _manipulatorDragShiftCopy,
                _manipulatorCopyRequested,
                _manipulatorHoverPlane,
                _manipulatorDragPlane,
                _manipulatorRotationDrag ? ManipulatorRotationDegrees() : 0,
                _manipulatorVisible
                    ? [_manipulatorPivotSl.X, _manipulatorPivotSl.Y, _manipulatorPivotSl.Z]
                    : null,
                _manipulatorPivotScreen.X,
                _manipulatorPivotScreen.Y,
                _manipulatorPivotScreenProjected,
                // System.Numerics vectors serialize as empty objects; diagnostics use arrays.
                [dragDeltaSl.X, dragDeltaSl.Y, dragDeltaSl.Z],
                _manipulatorVisible
                    ? [_manipulatorBoundsCenterSl.X, _manipulatorBoundsCenterSl.Y, _manipulatorBoundsCenterSl.Z]
                    : null,
                _manipulatorVisible
                    ? [_manipulatorBoxHalfExtentsSl.X, _manipulatorBoxHalfExtentsSl.Y, _manipulatorBoxHalfExtentsSl.Z]
                    : null,
                _manipulatorBoxMemberCount,
                _manipulatorVisible ? _manipulatorBoxFarthestMember : null,
                _manipulatorReadoutText,
                _lastManipulatorCommitError,
                axes,
                rings,
                planes,
                corners,
                faces);
        }

        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetManipulatorShaderSources(
            GlProfileType profileType)
        {
            const string ModernVertex = """
                in vec3 aPosition;
                in vec4 aColor;
                uniform mat4 uViewProjection;
                out vec4 vColor;
                void main()
                {
                    vColor = aColor;
                    gl_Position = uViewProjection * vec4(aPosition, 1.0);
                }
                """;
            const string ModernFragment = """
                in vec4 vColor;
                uniform float uAlpha;
                out vec4 outputColor;
                void main()
                {
                    outputColor = vec4(vColor.rgb, vColor.a * uAlpha);
                }
                """;
            const string CompatibilityVertex = """
                attribute vec3 aPosition;
                attribute vec4 aColor;
                uniform mat4 uViewProjection;
                varying vec4 vColor;
                void main()
                {
                    vColor = aColor;
                    gl_Position = uViewProjection * vec4(aPosition, 1.0);
                }
                """;
            const string CompatibilityFragment = """
                varying vec4 vColor;
                uniform float uAlpha;
                void main()
                {
                    gl_FragColor = vec4(vColor.rgb, vColor.a * uAlpha);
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

        private void CreateManipulatorResources(OpenGlApi api, GlProfileType profileType)
        {
            var shaderErrors = new List<string>();
            foreach (var shaderSources in GetManipulatorShaderSources(profileType))
            {
                try
                {
                    _manipulatorProgram = CreateLinkedProgram(api, shaderSources.VertexShader, shaderSources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    shaderErrors.Add($"{shaderSources.Name}: {exception.Message}");
                }
            }

            if (_manipulatorProgram == 0)
            {
                System.Diagnostics.Trace.TraceWarning($"Move manipulator shader unavailable. {string.Join(" | ", shaderErrors)}");
                return;
            }

            _manipulatorViewProjectionLocation = api.GetUniformLocation(_manipulatorProgram, "uViewProjection");
            _manipulatorAlphaLocation = api.GetUniformLocation(_manipulatorProgram, "uAlpha");
            api.GenVertexArrays(1, out _manipulatorVertexArray);
            api.BindVertexArray(_manipulatorVertexArray);
            api.GenBuffers(1, out _manipulatorVertexBuffer);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _manipulatorVertexBuffer);
            const int stride = 7 * sizeof(float);
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, stride, IntPtr.Zero);
            api.EnableVertexAttribArray(3);
            api.VertexAttribPointer(3, 4, OpenGlApi.Float, false, stride, new IntPtr(3 * sizeof(float)));
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
        }

        private void DeleteManipulatorResources(OpenGlApi api)
        {
            if (_manipulatorProgram != 0)
            {
                api.DeleteProgram(_manipulatorProgram);
                _manipulatorProgram = 0;
            }

            if (_manipulatorVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _manipulatorVertexBuffer);
                _manipulatorVertexBuffer = 0;
            }

            if (_manipulatorVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _manipulatorVertexArray);
                _manipulatorVertexArray = 0;
            }

            _manipulatorVertexData = [];
            _manipulatorVertexCount = 0;
            _manipulatorVisible = false;
        }

        private void DrawMoveManipulator(OpenGlApi api, Matrix4x4 viewProjection, Vector3 eyeRender)
        {
            var viewportSize = new Vector2((float)Bounds.Width, (float)Bounds.Height);
            var selectionMayMove = ManipulatorSelectionMayMove();
            // A multi-root selection can have a non-anchor root move without changing the anchor
            // transform; keep the periodic safety refresh for it even when no root reports motion.
            var selectionNeedsSafetyRefresh = selectionMayMove || _selectionRoots.Count > 1;
            var refreshKey = ComputeManipulatorRefreshKey(viewportSize, viewProjection, selectionMayMove);
            var now = Stopwatch.GetTimestamp();
            // Active drags must track the pointer every frame. Otherwise cap refreshes at ~30 Hz even
            // while the camera moves (the screen-constant gizmo lags at most a frame or two). A
            // stationary single static root is fully described by the key and needs no periodic
            // refresh; moving/attached roots and multi-root selections keep the 250 ms safety.
            var sinceRefresh = Stopwatch.GetElapsedTime(_manipulatorRefreshTimestamp, now).TotalSeconds;
            var refresh = _manipulatorDragActive
                || (sinceRefresh >= 0.033
                    && (refreshKey != _manipulatorRefreshKey
                        || (selectionNeedsSafetyRefresh && sinceRefresh >= 0.25)));
            if (refresh)
            {
                _manipulatorRefreshKey = refreshKey;
                _manipulatorRefreshTimestamp = now;
                if (RefreshManipulatorState(viewportSize, eyeRender, viewProjection) == false)
                {
                    PublishManipulatorReadout(string.Empty, false);
                    _manipulatorBufferDirty = false;
                    return;
                }

                BuildManipulatorGeometry(viewportSize.Y, eyeRender);
                _manipulatorBufferDirty = true;
            }
            else if (_manipulatorVisible == false)
            {
                return;
            }

            if (_manipulatorProgram == 0 || _manipulatorVertexCount == 0 || _manipulatorVertexData.Length == 0)
            {
                return;
            }

            api.UseProgram(_manipulatorProgram);
            api.UniformMatrix4fv(_manipulatorViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.BindVertexArray(_manipulatorVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _manipulatorVertexBuffer);
            if (_manipulatorBufferDirty == true)
            {
                var handle = System.Runtime.InteropServices.GCHandle.Alloc(
                    _manipulatorVertexData,
                    System.Runtime.InteropServices.GCHandleType.Pinned);
                try
                {
                    api.BufferData(
                        OpenGlApi.ArrayBuffer,
                        new IntPtr(_manipulatorVertexData.Length * sizeof(float)),
                        handle.AddrOfPinnedObject(),
                        OpenGlApi.DynamicDraw);
                }
                finally
                {
                    handle.Free();
                }

                _manipulatorBufferDirty = false;
            }

            api.Enable(OpenGlApi.DepthTest);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            SetCullFace(api, false);
            // Official two-pass axes: the parts behind scene geometry stay faintly visible (GREATER),
            // then the visible parts draw at full alpha.
            api.DepthFunc(OpenGlApi.Greater);
            api.Uniform1f(_manipulatorAlphaLocation, 0.35f);
            api.DrawArrays(OpenGlApi.Triangles, 0, _manipulatorVertexCount);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.Uniform1f(_manipulatorAlphaLocation, 1f);
            api.DrawArrays(OpenGlApi.Triangles, 0, _manipulatorVertexCount);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(true);
            api.Disable(OpenGlApi.Blend);
            SetCullFace(api, true);
        }

        /// <summary>
        /// Cheap key for the manipulator's screen-space state: camera projection, viewport, selection,
        /// tool mode and every scene revision that can move a selected root. Hover changes refresh
        /// immediately; live drags bypass the cache entirely.
        /// </summary>
        private int ComputeManipulatorRefreshKey(Vector2 viewportSize, Matrix4x4 viewProjection, bool selectionMayMove)
        {
            var hash = new HashCode();
            hash.Add(viewportSize.X);
            hash.Add(viewportSize.Y);
            hash.Add(viewProjection.M11);
            hash.Add(viewProjection.M12);
            hash.Add(viewProjection.M13);
            hash.Add(viewProjection.M14);
            hash.Add(viewProjection.M21);
            hash.Add(viewProjection.M22);
            hash.Add(viewProjection.M23);
            hash.Add(viewProjection.M24);
            hash.Add(viewProjection.M31);
            hash.Add(viewProjection.M32);
            hash.Add(viewProjection.M33);
            hash.Add(viewProjection.M34);
            hash.Add(viewProjection.M41);
            hash.Add(viewProjection.M42);
            hash.Add(viewProjection.M43);
            hash.Add(viewProjection.M44);
            hash.Add(_selectionFamilyHash);
            hash.Add(_selectedObjectId);
            hash.Add(_selectionRoots.Count);
            hash.Add(ManipulatorModeIndex);
            hash.Add(EditLinkedParts);
            hash.Add(_manipulatorHoverAxis);
            hash.Add(_manipulatorHoverPlane);
            hash.Add(_manipulatorHoverCorner);
            hash.Add(_manipulatorHoverFace);
            hash.Add(AnimeshPaletteRevision);
            hash.Add(Interlocked.Read(ref _meshUploads));
            if (Scene is { } scene)
            {
                var version = scene.CaptureVersion();
                hash.Add(version.AvatarGeometryVersion);
                hash.Add(scene.StaticRevision);
                // Follow the selected anchor itself; global ObjectTransformVersion/MotionRevision
                // change every frame whenever any unrelated prim in the region moves, which forced
                // the 30 Hz gizmo refresh in a busy scene even for a stationary static selection.
                if (scene.TryGetRenderTransform(_selectedObjectId, out var anchorTransform))
                {
                    hash.Add(anchorTransform.M11);
                    hash.Add(anchorTransform.M12);
                    hash.Add(anchorTransform.M13);
                    hash.Add(anchorTransform.M21);
                    hash.Add(anchorTransform.M22);
                    hash.Add(anchorTransform.M23);
                    hash.Add(anchorTransform.M31);
                    hash.Add(anchorTransform.M32);
                    hash.Add(anchorTransform.M33);
                    hash.Add(anchorTransform.M41);
                    hash.Add(anchorTransform.M42);
                    hash.Add(anchorTransform.M43);
                }

                if (selectionMayMove)
                {
                    hash.Add(version.ObjectTransformVersion);
                    hash.Add(scene.MotionRevision);
                }
            }

            return hash.ToHashCode();
        }

        /// <summary>
        /// True when any selected root can move on its own (moving prim, attachment, or child of a
        /// moving parent). Only then do the global transform/motion revisions need to invalidate the
        /// manipulator cache; a stationary static selection can follow its anchor transform instead.
        /// </summary>
        private bool ManipulatorSelectionMayMove()
        {
            foreach (var root in _selectionRoots.Values)
            {
                if (root.IsMoving
                    || root.ParentLocalId != 0
                    || root.Velocity.LengthSquared() > 0.000001f
                    || root.AngularVelocity.LengthSquared() > 0.000001f)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Recomputes the pivot, 50-pixel arrow length, projected axis hotspots and the XYZ readout
        /// from the live selection and camera. Returns false when there is nothing to show.
        /// </summary>
        private bool RefreshManipulatorState(Vector2 viewportSize, Vector3 eyeRender, Matrix4x4 viewProjection)
        {
            _manipulatorVisible = false;
            _manipulatorBoxMemberCount = 0;
            _manipulatorBoxFarthestMember = null;
            _manipulatorAxisProjected[0] = false;
            _manipulatorAxisProjected[1] = false;
            _manipulatorAxisProjected[2] = false;
            _manipulatorRingSampleProjected[0] = false;
            _manipulatorRingSampleProjected[1] = false;
            _manipulatorRingSampleProjected[2] = false;
            _manipulatorPlaneProjected[0] = false;
            _manipulatorPlaneProjected[1] = false;
            _manipulatorPlaneProjected[2] = false;
            _manipulatorPlaneVisible[0] = false;
            _manipulatorPlaneVisible[1] = false;
            _manipulatorPlaneVisible[2] = false;
            _manipulatorPivotScreenProjected = false;
            for (var cornerIndex = 0; cornerIndex < 8; cornerIndex++)
            {
                _manipulatorCornerProjected[cornerIndex] = false;
            }
            for (var faceIndex = 0; faceIndex < 6; faceIndex++)
            {
                _manipulatorFaceProjected[faceIndex] = false;
                _manipulatorFaceAimProjected[faceIndex] = false;
            }
            if (ManipulatorEnabled == false
                || Scene is not { } scene
                || viewportSize.X < 1
                || viewportSize.Y < 1)
            {
                return false;
            }

            var roots = _selectionRoots.Values
                .Where(root => root.Shape != WorldPrimitiveShape.Avatar
                    && (ActiveRegionHandle == 0 || root.RegionHandle == ActiveRegionHandle))
                .ToArray();
            if (roots.Length == 0)
            {
                return false;
            }

            var pivots = new List<(Vector3 Position, Vector3 Scale)>(roots.Length);
            var canMove = true;
            var canModify = true;
            var anchorRoot = roots.FirstOrDefault(root => root.Id == _selectedObjectId) ?? roots[0];
            var liveAnchorAvailable = scene.TryGetObject(anchorRoot.Id, out var liveAnchor) && liveAnchor is not null;
            _manipulatorAnchorRotationSl = liveAnchorAvailable ? liveAnchor!.Rotation : anchorRoot.Rotation;
            _manipulatorAnchorScaleSl = liveAnchorAvailable ? liveAnchor!.Scale : anchorRoot.Scale;
            var anchorPositionSl = liveAnchorAvailable ? liveAnchor!.Position : anchorRoot.Position;
            if (EditLinkedParts
                && liveAnchorAvailable
                && liveAnchor!.ParentLocalId != 0
                && TryResolveWorldPose(
                    scene,
                    liveAnchor.RegionHandle,
                    liveAnchor.LocalId,
                    out var anchorWorldPosition,
                    out var anchorWorldRotation))
            {
                // A linked child stores parent-relative values; the gizmo box and its fallback
                // centre must use the composed world pose or they would sit at the linkset origin.
                _manipulatorAnchorRotationSl = anchorWorldRotation;
                anchorPositionSl = anchorWorldPosition;
            }
            foreach (var root in roots)
            {
                Vector3 position;
                if (scene.TryGetRenderTransform(root.Id, out var secondLifeTransform))
                {
                    position = SecondLifeCoordinates.ToRenderSpaceTransform(secondLifeTransform).Translation;
                }
                else
                {
                    position = SecondLifeCoordinates.ToRenderPosition(root.Position);
                }

                // Render axes are (SL X, SL Z, SL Y); scale magnitudes follow the same permutation.
                pivots.Add((position, new Vector3(root.Scale.X, root.Scale.Z, root.Scale.Y)));
                canMove &= root.Flags.HasFlag(ObjectFlags.CanMove);
                canModify &= root.Flags.HasFlag(ObjectFlags.CanModify);
            }

            if (EditLinkedParts)
            {
                // selectGetEditMoveLinksetPermissions: when editing individual parts the part needs
                // its own modify permission as well as move (selecting_linked_set is false).
                canMove &= canModify;
            }

            var pivot = WorldManipulatorMath.SelectionPivot(pivots);
            var range = Vector3.Distance(eyeRender, pivot);
            if (range < ManipulatorMinimumDistance || range > WorldManipulatorMath.MaximumSelectionDistanceMeters)
            {
                return false;
            }

            _manipulatorPivotRender = pivot;
            _manipulatorPivotSl = SecondLifeCoordinates.ToSecondLifePosition(pivot);
            _manipulatorArrowLengthMeters = WorldManipulatorMath.ScreenConstantMeters(
                range,
                viewportSize.Y,
                WorldManipulatorMath.ArrowLengthPixels,
                _currentFieldOfView);
            _manipulatorRingRadiusMeters = WorldManipulatorMath.ScreenConstantMeters(
                range,
                viewportSize.Y,
                WorldManipulatorMath.RotationRadiusPixels,
                _currentFieldOfView);
            _manipulatorCanMove = canMove;
            _manipulatorCanModify = canModify;
            _manipulatorCanManipulate = (IsStretchManipulator ? canModify : canMove) || _manipulatorForceDrag;
            var boxRotation = _manipulatorAnchorRotationSl;
            if (float.IsFinite(boxRotation.LengthSquared()) == false || boxRotation.LengthSquared() < 0.000001f)
            {
                boxRotation = Quaternion.Identity;
            }
            else
            {
                boxRotation = Quaternion.Normalize(boxRotation);
            }

            // The official selection box keeps the anchor root's orientation and unions every
            // selected prim's oriented box in that frame (children included). Child prims store
            // linkset-local transforms, so compose each member through its parent chain and use its
            // world corners; feeding local child positions into the union would create a giant box.
            // Parent lookup is scoped by region: a global local-ID map can resolve another region's
            // prim with the same id while the scene is still streaming, which produced huge boxes.
            var memberCorners = new List<Vector3>();
            var memberCount = 0;
            var familyIds = _selectionFamily.Length > 0 ? _selectionFamily : roots.Select(root => root.Id).ToArray();
            var familyMembers = new List<WorldSceneObject>();
            foreach (var familyId in familyIds)
            {
                if (scene.TryGetObject(familyId, out var member)
                    && member is not null
                    && member.Shape != WorldPrimitiveShape.Avatar)
                {
                    familyMembers.Add(member);
                }
            }

            var byRegionLocalId = new Dictionary<(ulong RegionHandle, uint LocalId), WorldSceneObject>();
            foreach (var member in familyMembers)
            {
                if (member.LocalId != 0)
                {
                    byRegionLocalId[(member.RegionHandle, member.LocalId)] = member;
                }
            }

            foreach (var member in familyMembers)
            {
                // Scale * rotation * translation, then each parent's rotation/translation. This is
                // the same composition TryGetRenderTransform uses (it deliberately omits parent
                // scale), but resolved from the family map instead of the global local-ID index.
                var memberTransform =
                    Matrix4x4.CreateScale(member.Scale)
                    * Matrix4x4.CreateFromQuaternion(member.Rotation)
                    * Matrix4x4.CreateTranslation(member.Position);
                var parentLocalId = member.ParentLocalId;
                var resolved = true;
                var visited = new HashSet<uint>();
                while (parentLocalId != 0)
                {
                    if (visited.Add(parentLocalId) == false)
                    {
                        resolved = false;
                        break;
                    }

                    if (byRegionLocalId.TryGetValue(
                            (member.RegionHandle, parentLocalId),
                            out var parent) == false)
                    {
                        // Edit-linked selections contain only the picked part, so its parent is
                        // outside the family map. Resolve the missing ancestor from the scene and
                        // cache it for the remaining corners.
                        if (scene.TryGetObjectByLocalId(parentLocalId, out var sceneParent) == false
                            || sceneParent is null
                            || (member.RegionHandle != 0 && sceneParent.RegionHandle != member.RegionHandle))
                        {
                            resolved = false;
                            break;
                        }

                        parent = sceneParent;
                        byRegionLocalId[(member.RegionHandle, parentLocalId)] = parent;
                    }

                    memberTransform *=
                        Matrix4x4.CreateFromQuaternion(parent.Rotation)
                        * Matrix4x4.CreateTranslation(parent.Position);
                    parentLocalId = parent.ParentLocalId;
                }

                if (resolved == false)
                {
                    // A child whose parent has not streamed yet must not be placed from its
                    // linkset-local position as if that were world space.
                    continue;
                }

                memberCount++;
                // Expose the member farthest from the anchor: a huge value here usually means a
                // local-ID collision pulled an unrelated region's prim into the family.
                var memberCenterSl = memberTransform.Translation;
                var memberDistance = Vector3.Distance(memberCenterSl, anchorPositionSl);
                if (_manipulatorBoxFarthestMember is null
                    || memberDistance > _manipulatorBoxFarthestMember.DistanceFromAnchor)
                {
                    _manipulatorBoxFarthestMember = new WorldManipulatorBoxMemberDiagnostics(
                        member.Id,
                        member.LocalId,
                        member.ParentLocalId,
                        [memberCenterSl.X, memberCenterSl.Y, memberCenterSl.Z],
                        memberDistance);
                }

                for (var cornerIndex = 0; cornerIndex < 8; cornerIndex++)
                {
                    var unitCorner = new Vector3(
                        (cornerIndex & 1) != 0 ? 0.5f : -0.5f,
                        (cornerIndex & 2) != 0 ? 0.5f : -0.5f,
                        (cornerIndex & 4) != 0 ? 0.5f : -0.5f);
                    memberCorners.Add(Vector3.Transform(unitCorner, memberTransform));
                }
            }

            _manipulatorBoxMemberCount = memberCount;

            if (WorldManipulatorMath.TryComputeOrientedBoundsFromPoints(
                    memberCorners,
                    boxRotation,
                    anchorPositionSl,
                    out var boundsCenter,
                    out var boundsHalfExtents) == false)
            {
                boundsCenter = anchorPositionSl;
                boundsHalfExtents = Vector3.Abs(_manipulatorAnchorScaleSl) * 0.5f;
            }

            _manipulatorBoundsCenterSl = boundsCenter;
            _manipulatorBoxRotationSl = boxRotation;
            _manipulatorBoxHalfExtentsSl = boundsHalfExtents;
            for (var cornerIndex = 0; cornerIndex < 8; cornerIndex++)
            {
                var cornerSl = boundsCenter + Vector3.Transform(
                    new Vector3(
                        (cornerIndex & 1) != 0 ? boundsHalfExtents.X : -boundsHalfExtents.X,
                        (cornerIndex & 2) != 0 ? boundsHalfExtents.Y : -boundsHalfExtents.Y,
                        (cornerIndex & 4) != 0 ? boundsHalfExtents.Z : -boundsHalfExtents.Z),
                    boxRotation);
                var cornerRender = SecondLifeCoordinates.ToRenderPosition(cornerSl);
                _manipulatorCornerRender[cornerIndex] = cornerRender;
                if (WorldManipulatorMath.TryProjectToScreen(
                        cornerRender,
                        viewProjection,
                        viewportSize.X,
                        viewportSize.Y,
                        out var cornerScreen,
                        out var cornerDepth))
                {
                    _manipulatorCornerProjected[cornerIndex] = true;
                    _manipulatorCornerScreen[cornerIndex] =
                        new Vector3(cornerScreen.X, cornerScreen.Y, cornerDepth);
                }
            }

            for (var faceIndex = 0; faceIndex < 6; faceIndex++)
            {
                var (faceAxis, faceSign) = WorldManipulatorMath.FaceAxisAndSign(faceIndex);
                var faceOffset = faceAxis switch
                {
                    0 => new Vector3(faceSign * boundsHalfExtents.X, 0, 0),
                    1 => new Vector3(0, faceSign * boundsHalfExtents.Y, 0),
                    _ => new Vector3(0, 0, faceSign * boundsHalfExtents.Z),
                };
                var faceSl = boundsCenter + Vector3.Transform(faceOffset, boxRotation);
                var faceRender = SecondLifeCoordinates.ToRenderPosition(faceSl);
                _manipulatorFaceRender[faceIndex] = faceRender;
                _manipulatorFaceAxisSl[faceIndex] = WorldManipulatorMath.FaceDirection(boxRotation, faceIndex);
                _manipulatorFaceAxisRender[faceIndex] =
                    SecondLifeCoordinates.ToRenderDirection(_manipulatorFaceAxisSl[faceIndex]);
                if (WorldManipulatorMath.TryProjectToScreen(
                        faceRender,
                        viewProjection,
                        viewportSize.X,
                        viewportSize.Y,
                        out var faceScreen,
                        out var faceDepth))
                {
                    _manipulatorFaceProjected[faceIndex] = true;
                    _manipulatorFaceScreen[faceIndex] =
                        new Vector3(faceScreen.X, faceScreen.Y, faceDepth);
                }

                // One-metre outward aim point for diagnostics/drag injection. It lies on the same
                // camera-facing drag plane, so a pointer ray through its pixel gives a 1 m delta.
                if (WorldManipulatorMath.TryProjectToScreen(
                        SecondLifeCoordinates.ToRenderPosition(
                            faceSl + _manipulatorFaceAxisSl[faceIndex]),
                        viewProjection,
                        viewportSize.X,
                        viewportSize.Y,
                        out var aimScreen,
                        out var aimDepth))
                {
                    _manipulatorFaceAimProjected[faceIndex] = true;
                    _manipulatorFaceAimScreen[faceIndex] =
                        new Vector3(aimScreen.X, aimScreen.Y, aimDepth);
                }
            }

            _manipulatorPivotScreenProjected = WorldManipulatorMath.TryProjectToScreen(
                pivot,
                viewProjection,
                viewportSize.X,
                viewportSize.Y,
                out var pivotScreen,
                out var pivotDepth);
            if (_manipulatorPivotScreenProjected)
            {
                _manipulatorPivotScreen = new Vector3(pivotScreen.X, pivotScreen.Y, pivotDepth);
            }

            if (_manipulatorCanManipulate == false)
            {
                _manipulatorHoverAxis = -1;
                _manipulatorHoverPlane = -1;
                _manipulatorHoverCorner = -1;
                _manipulatorHoverFace = -1;
            }

            for (var index = 0; index < 3; index++)
            {
                var axis = WorldManipulatorMath.AxisDirection(index);
                var startProjected = WorldManipulatorMath.TryProjectToScreen(
                    pivot + axis * (_manipulatorArrowLengthMeters * WorldManipulatorMath.HotspotStart),
                    viewProjection,
                    viewportSize.X,
                    viewportSize.Y,
                    out var start,
                    out var startDepth);
                var endProjected = WorldManipulatorMath.TryProjectToScreen(
                    pivot + axis * (_manipulatorArrowLengthMeters * WorldManipulatorMath.HotspotEnd),
                    viewProjection,
                    viewportSize.X,
                    viewportSize.Y,
                    out var end,
                    out var endDepth);
                _manipulatorAxisProjected[index] = startProjected && endProjected;
                if (_manipulatorAxisProjected[index])
                {
                    _manipulatorAxisStartScreen[index] = new Vector3(start.X, start.Y, startDepth);
                    _manipulatorAxisEndScreen[index] = new Vector3(end.X, end.Y, endDepth);
                }

                // One sample per ring (angle 0) is enough for diagnostics/UI-Automation to aim an
                // injected press at a visible point on each ring.
                var (ringU, _) = WorldManipulatorMath.AxisRingBasis(index);
                _manipulatorRingSampleProjected[index] = WorldManipulatorMath.TryProjectToScreen(
                    pivot + ringU * _manipulatorRingRadiusMeters,
                    viewProjection,
                    viewportSize.X,
                    viewportSize.Y,
                    out var ringSample,
                    out var ringDepth);
                if (_manipulatorRingSampleProjected[index])
                {
                    _manipulatorRingSampleScreen[index] = new Vector3(ringSample.X, ringSample.Y, ringDepth);
                }
            }

            var cameraDirection = range > 0.0001f ? (eyeRender - pivot) / range : Vector3.UnitZ;
            for (var planeIndex = 0; planeIndex < 3; planeIndex++)
            {
                var (u, v, normal) = WorldManipulatorMath.PlaneHandleAxes(planeIndex);
                if (MathF.Abs(Vector3.Dot(cameraDirection, normal))
                    <= WorldManipulatorMath.MinPlaneHandleDotProduct)
                {
                    continue;
                }

                var signU = Vector3.Dot(cameraDirection, u) >= 0 ? 1f : -1f;
                var signV = Vector3.Dot(cameraDirection, v) >= 0 ? 1f : -1f;
                var center = pivot + (u * signU + v * signV)
                    * (_manipulatorArrowLengthMeters * WorldManipulatorMath.PlaneHandleOffsetFactor);
                var half = _manipulatorArrowLengthMeters * WorldManipulatorMath.PlaneHandleSizeFactor * 0.5f;
                var c0 = center - u * half - v * half;
                var c1 = center + u * half - v * half;
                var c2 = center + u * half + v * half;
                var c3 = center - u * half + v * half;
                var projected = true;
                Span<Vector3> corners = [c0, c1, c2, c3];
                for (var cornerIndex = 0; cornerIndex < corners.Length; cornerIndex++)
                {
                    if (WorldManipulatorMath.TryProjectToScreen(
                            corners[cornerIndex],
                            viewProjection,
                            viewportSize.X,
                            viewportSize.Y,
                            out var cornerScreen,
                            out var cornerDepth) == false)
                    {
                        projected = false;
                        break;
                    }

                    _manipulatorPlaneCornersScreen[planeIndex, cornerIndex] =
                        new Vector3(cornerScreen.X, cornerScreen.Y, cornerDepth);
                }

                _manipulatorPlaneVisible[planeIndex] = projected;
                _manipulatorPlaneCornersRender[planeIndex, 0] = c0;
                _manipulatorPlaneCornersRender[planeIndex, 1] = c1;
                _manipulatorPlaneCornersRender[planeIndex, 2] = c2;
                _manipulatorPlaneCornersRender[planeIndex, 3] = c3;
                if (projected == false
                    || WorldManipulatorMath.TryProjectToScreen(
                        center,
                        viewProjection,
                        viewportSize.X,
                        viewportSize.Y,
                        out var centerScreen,
                        out var centerDepth) == false)
                {
                    continue;
                }

                _manipulatorPlaneProjected[planeIndex] = true;
                _manipulatorPlaneCenterRender[planeIndex] = center;
                _manipulatorPlaneSampleScreen[planeIndex] =
                    new Vector3(centerScreen.X, centerScreen.Y, centerDepth);
            }

            _manipulatorVisible = true;
            PublishManipulatorReadout(BuildManipulatorReadout(), true);
            return true;
        }

        private void BuildManipulatorGeometry(float viewportHeight, Vector3 eyeRender)
        {
            if (IsStretchManipulator)
            {
                BuildStretchGeometry(viewportHeight, eyeRender);
                return;
            }

            if (IsRotateManipulator)
            {
                BuildRotationRingGeometry();
                return;
            }

            _manipulatorVertices.Clear();
            var highlighted = _manipulatorDragActive ? _manipulatorDragAxis : _manipulatorHoverAxis;
            var range = Vector3.Distance(eyeRender, _manipulatorPivotRender);
            var toCamera = eyeRender - _manipulatorPivotRender;
            for (var index = 0; index < 3; index++)
            {
                var axis = WorldManipulatorMath.AxisDirection(index);
                var color = s_manipulatorAxisColors[index];
                var isHighlighted = index == highlighted;
                color.W = isHighlighted ? 1f : (_manipulatorCanManipulate ? 0.82f : 0.6f);
                var scale = isHighlighted ? 1.25f : 1f;

                var side = Vector3.Cross(axis, toCamera);
                if (side.LengthSquared() < 0.000001f)
                {
                    side = Vector3.Cross(axis, Vector3.UnitY);
                }

                if (side.LengthSquared() < 0.000001f)
                {
                    side = Vector3.Cross(axis, Vector3.UnitX);
                }

                side = Vector3.Normalize(side);
                var halfThickness = MathF.Max(
                    0.002f,
                    WorldManipulatorMath.ScreenConstantMeters(range, viewportHeight, 1.5f * scale, _currentFieldOfView));
                var shaftStart = _manipulatorPivotRender + axis * (_manipulatorArrowLengthMeters * WorldManipulatorMath.HotspotStart);
                var shaftEnd = _manipulatorPivotRender + axis * _manipulatorArrowLengthMeters;
                AddManipulatorQuad(
                    shaftStart - side * halfThickness,
                    shaftStart + side * halfThickness,
                    shaftEnd + side * halfThickness,
                    shaftEnd - side * halfThickness,
                    color);

                var up = Vector3.Normalize(Vector3.Cross(axis, side));
                var baseRadius = _manipulatorArrowLengthMeters * 0.125f * scale;
                var apex = _manipulatorPivotRender + axis * (_manipulatorArrowLengthMeters * WorldManipulatorMath.HotspotEnd);
                var base0 = shaftEnd + side * baseRadius;
                var base1 = shaftEnd + up * baseRadius;
                var base2 = shaftEnd - side * baseRadius;
                var base3 = shaftEnd - up * baseRadius;
                AddManipulatorTriangle(base0, base1, apex, color);
                AddManipulatorTriangle(base1, base2, apex, color);
                AddManipulatorTriangle(base2, base3, apex, color);
                AddManipulatorTriangle(base3, base0, apex, color);
                AddManipulatorQuad(base0, base1, base2, base3, color);
            }

            var activePlane = _manipulatorDragActive ? _manipulatorDragPlane : _manipulatorHoverPlane;
            for (var planeIndex = 0; planeIndex < 3; planeIndex++)
            {
                if (_manipulatorPlaneVisible[planeIndex] == false)
                {
                    continue;
                }

                var (u, v, _) = WorldManipulatorMath.PlaneHandleAxes(planeIndex);
                var uColor = s_manipulatorAxisColors[AxisColorIndex(u)];
                var vColor = s_manipulatorAxisColors[AxisColorIndex(v)];
                var isHighlighted = planeIndex == activePlane;
                var alpha = isHighlighted ? 1f : (_manipulatorCanManipulate ? 0.8f : 0.45f);
                uColor.W = alpha;
                vColor.W = alpha;
                var c0 = _manipulatorPlaneCornersRender[planeIndex, 0];
                var c1 = _manipulatorPlaneCornersRender[planeIndex, 1];
                var c2 = _manipulatorPlaneCornersRender[planeIndex, 2];
                var c3 = _manipulatorPlaneCornersRender[planeIndex, 3];
                AddManipulatorTriangle(c0, c1, c2, uColor);
                AddManipulatorTriangle(c0, c2, c3, vColor);
            }

            _manipulatorVertexData = _manipulatorVertices.ToArray();
            _manipulatorVertexCount = _manipulatorVertexData.Length / 7;
        }

        private static int AxisColorIndex(Vector3 axis)
        {
            if (Vector3.DistanceSquared(axis, WorldManipulatorMath.AxisX) < 0.01f)
            {
                return 0;
            }

            return Vector3.DistanceSquared(axis, WorldManipulatorMath.AxisY) < 0.01f ? 1 : 2;
        }

        private void BuildRotationRingGeometry()
        {
            _manipulatorVertices.Clear();
            var highlighted = _manipulatorDragActive ? _manipulatorDragAxis : _manipulatorHoverAxis;
            var radius = _manipulatorRingRadiusMeters;
            var halfWidth = radius * (WorldManipulatorMath.RotationRingWidthPixels / WorldManipulatorMath.RotationRadiusPixels) * 0.5f;
            for (var axisIndex = 0; axisIndex < 3; axisIndex++)
            {
                var isHighlighted = axisIndex == highlighted;
                var color = s_manipulatorAxisColors[axisIndex];
                color.W = isHighlighted ? 1f : (_manipulatorCanManipulate ? 0.72f : 0.42f);
                var scale = isHighlighted ? 1.05f : 1f;
                var ringRadius = radius * scale;
                var ringHalfWidth = halfWidth * scale;
                var (u, v) = WorldManipulatorMath.AxisRingBasis(axisIndex);
                const int steps = WorldManipulatorMath.RotationCircleSteps;
                for (var step = 0; step < steps; step++)
                {
                    var angle0 = step / (float)steps * MathF.PI * 2f;
                    var angle1 = (step + 1) / (float)steps * MathF.PI * 2f;
                    var direction0 = u * MathF.Cos(angle0) + v * MathF.Sin(angle0);
                    var direction1 = u * MathF.Cos(angle1) + v * MathF.Sin(angle1);
                    var inner0 = _manipulatorPivotRender + direction0 * (ringRadius - ringHalfWidth);
                    var outer0 = _manipulatorPivotRender + direction0 * (ringRadius + ringHalfWidth);
                    var inner1 = _manipulatorPivotRender + direction1 * (ringRadius - ringHalfWidth);
                    var outer1 = _manipulatorPivotRender + direction1 * (ringRadius + ringHalfWidth);
                    AddManipulatorQuad(inner0, outer0, outer1, inner1, color);
                }
            }

            _manipulatorVertexData = _manipulatorVertices.ToArray();
            _manipulatorVertexCount = _manipulatorVertexData.Length / 7;
        }

        private void BuildStretchGeometry(float viewportHeight, Vector3 eyeRender)
        {
            _manipulatorVertices.Clear();
            var highlightedCorner = _manipulatorDragActive ? _manipulatorDragCorner : _manipulatorHoverCorner;
            var wireColor = new Vector4(
                0.75f,
                0.75f,
                0.75f,
                _manipulatorCanManipulate ? 0.5f : 0.28f);
            ReadOnlySpan<(int A, int B)> edges =
            [
                (0, 1), (2, 3), (4, 5), (6, 7),
                (0, 2), (1, 3), (4, 6), (5, 7),
                (0, 4), (1, 5), (2, 6), (3, 7),
            ];
            foreach (var (a, b) in edges)
            {
                AddStretchRibbon(
                    _manipulatorCornerRender[a],
                    _manipulatorCornerRender[b],
                    wireColor,
                    eyeRender,
                    viewportHeight,
                    1.5f);
            }

            for (var index = 0; index < 8; index++)
            {
                if (_manipulatorCornerProjected[index] == false)
                {
                    continue;
                }

                var highlighted = index == highlightedCorner;
                var color = highlighted
                    ? Vector4.One
                    : new Vector4(0.78f, 0.78f, 0.78f, _manipulatorCanManipulate ? 0.85f : 0.45f);
                var corner = _manipulatorCornerRender[index];
                var range = Vector3.Distance(eyeRender, corner);
                if (range < 0.0001f)
                {
                    continue;
                }

                var half = WorldManipulatorMath.ScreenConstantMeters(
                    range,
                    viewportHeight,
                    WorldManipulatorMath.StretchCornerPixels * (highlighted ? 1.2f : 1f),
                    _currentFieldOfView);
                var toCamera = (eyeRender - corner) / range;
                var upReference = MathF.Abs(Vector3.Dot(toCamera, Vector3.UnitY)) > 0.95f
                    ? Vector3.UnitX
                    : Vector3.UnitY;
                var right = Vector3.Cross(upReference, toCamera);
                if (right.LengthSquared() < 0.000001f)
                {
                    continue;
                }

                right = Vector3.Normalize(right);
                var up = Vector3.Normalize(Vector3.Cross(toCamera, right));
                AddManipulatorQuad(
                    corner - right * half - up * half,
                    corner + right * half - up * half,
                    corner + right * half + up * half,
                    corner - right * half + up * half,
                    color);
            }

            // Six face handles at the oriented box face centers, coloured by the axis they stretch
            // (LLManipScale::renderFaces / renderBoxHandle with ScaleShowAxes off).
            var highlightedFace = _manipulatorDragActive ? _manipulatorDragFace : _manipulatorHoverFace;
            for (var index = 0; index < 6; index++)
            {
                if (_manipulatorFaceProjected[index] == false)
                {
                    continue;
                }

                var highlighted = index == highlightedFace;
                var (faceAxis, _) = WorldManipulatorMath.FaceAxisAndSign(index);
                var color = s_manipulatorAxisColors[faceAxis];
                color.W = highlighted ? 1f : (_manipulatorCanManipulate ? 0.62f : 0.32f);
                var face = _manipulatorFaceRender[index];
                var range = Vector3.Distance(eyeRender, face);
                if (range < 0.0001f)
                {
                    continue;
                }

                var half = WorldManipulatorMath.ScreenConstantMeters(
                    range,
                    viewportHeight,
                    WorldManipulatorMath.StretchCornerPixels * (highlighted ? 1.2f : 1f),
                    _currentFieldOfView);
                AddStretchBox(face, half, color);
            }

            _manipulatorVertexData = _manipulatorVertices.ToArray();
            _manipulatorVertexCount = _manipulatorVertexData.Length / 7;
        }

        private void AddStretchBox(Vector3 center, float half, Vector4 color)
        {
            var rotation = _manipulatorBoxRotationSl;
            var x = SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(Vector3.UnitX, rotation)) * half;
            var y = SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(Vector3.UnitY, rotation)) * half;
            var z = SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(Vector3.UnitZ, rotation)) * half;
            var p000 = center - x - y - z;
            var p100 = center + x - y - z;
            var p010 = center - x + y - z;
            var p110 = center + x + y - z;
            var p001 = center - x - y + z;
            var p101 = center + x - y + z;
            var p011 = center - x + y + z;
            var p111 = center + x + y + z;
            AddManipulatorQuad(p000, p100, p110, p010, color);
            AddManipulatorQuad(p001, p011, p111, p101, color);
            AddManipulatorQuad(p000, p001, p101, p100, color);
            AddManipulatorQuad(p010, p110, p111, p011, color);
            AddManipulatorQuad(p000, p010, p011, p001, color);
            AddManipulatorQuad(p100, p101, p111, p110, color);
        }

        private void AddStretchRibbon(
            Vector3 a,
            Vector3 b,
            Vector4 color,
            Vector3 eyeRender,
            float viewportHeight,
            float pixels)
        {
            var edge = b - a;
            if (edge.LengthSquared() < 0.000001f)
            {
                return;
            }

            var side = Vector3.Cross(edge, eyeRender - a);
            if (side.LengthSquared() < 0.000001f)
            {
                return;
            }

            side = Vector3.Normalize(side);
            var half = MathF.Max(
                0.002f,
                WorldManipulatorMath.ScreenConstantMeters(
                    Vector3.Distance(eyeRender, a),
                    viewportHeight,
                    pixels,
                    _currentFieldOfView));
            AddManipulatorQuad(
                a - side * half,
                a + side * half,
                b + side * half,
                b - side * half,
                color);
        }

        private void AddManipulatorQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector4 color)
        {
            AddManipulatorTriangle(a, b, c, color);
            AddManipulatorTriangle(a, c, d, color);
        }

        private void AddManipulatorTriangle(Vector3 a, Vector3 b, Vector3 c, Vector4 color)
        {
            AddManipulatorVertex(a, color);
            AddManipulatorVertex(b, color);
            AddManipulatorVertex(c, color);
        }

        private void AddManipulatorVertex(Vector3 position, Vector4 color)
        {
            _manipulatorVertices.Add(position.X);
            _manipulatorVertices.Add(position.Y);
            _manipulatorVertices.Add(position.Z);
            _manipulatorVertices.Add(color.X);
            _manipulatorVertices.Add(color.Y);
            _manipulatorVertices.Add(color.Z);
            _manipulatorVertices.Add(color.W);
        }

        private string BuildManipulatorReadout()
        {
            // During a drag the live pivot already includes the scene preview, so start from the
            // captured baseline pivot and add the drag delta exactly once.
            var deltaSl = SecondLifeCoordinates.ToSecondLifeDirection(_manipulatorDragDeltaRender);
            var position = IsStretchManipulator
                ? _manipulatorPivotSl
                : (_manipulatorDragActive
                    ? _manipulatorDragPivotStartSl + deltaSl
                    : _manipulatorPivotSl);

            var text = string.Format(
                CultureInfo.InvariantCulture,
                "X: {0:0.000}  Y: {1:0.000}  Z: {2:0.000}",
                position.X,
                position.Y,
                position.Z);
            if (IsStretchManipulator)
            {
                if (_manipulatorFaceDrag)
                {
                    var size = _manipulatorFaceLocalAxis switch
                    {
                        0 => _manipulatorScaleAnchorBaseline with { X = _manipulatorScaleAnchorBaseline.X + _manipulatorFaceDeltaMeters },
                        1 => _manipulatorScaleAnchorBaseline with { Y = _manipulatorScaleAnchorBaseline.Y + _manipulatorFaceDeltaMeters },
                        _ => _manipulatorScaleAnchorBaseline with { Z = _manipulatorScaleAnchorBaseline.Z + _manipulatorFaceDeltaMeters },
                    };
                    text += string.Format(
                        CultureInfo.InvariantCulture,
                        "  {0} Δ: {1:+0.000;-0.000} m  Size: {2:0.00}/{3:0.00}/{4:0.00}",
                        WorldManipulatorMath.FaceName(_manipulatorDragFace),
                        _manipulatorFaceDeltaMeters,
                        size.X,
                        size.Y,
                        size.Z);
                }
                else
                {
                    var factor = _manipulatorStretchDrag ? _manipulatorScaleFactor : 1f;
                    var size = _manipulatorStretchDrag
                        ? _manipulatorScaleAnchorBaseline * factor
                        : _manipulatorAnchorScaleSl;
                    text += string.Format(
                        CultureInfo.InvariantCulture,
                        "  S: {0:0.000}×  Size: {1:0.00}/{2:0.00}/{3:0.00}",
                        factor,
                        size.X,
                        size.Y,
                        size.Z);
                }
            }
            else if (IsRotateManipulator)
            {
                var rotation = _manipulatorRotationDrag
                    ? Quaternion.Multiply(ManipulatorRotationDelta(), _manipulatorRotationAnchorBaseline)
                    : _manipulatorAnchorRotationSl;
                var euler = SecondLifeRotation.ToDisplayEulerDegrees(rotation);
                text += string.Format(
                    CultureInfo.InvariantCulture,
                    "  R: {0:0.0}/{1:0.0}/{2:0.0}°",
                    euler.X,
                    euler.Y,
                    euler.Z);
                if (_manipulatorRotationDrag)
                {
                    var axisName = _manipulatorDragAxis switch { 0 => "X", 1 => "Y", _ => "Z" };
                    text += string.Format(
                        CultureInfo.InvariantCulture,
                        "  Δ{0}: {1:0.0}°",
                        axisName,
                        ManipulatorRotationDegrees());
                }
            }
            else if (_manipulatorDragActive)
            {
                if (_manipulatorPlaneDrag)
                {
                    text += string.Format(
                        CultureInfo.InvariantCulture,
                        "  Δ: {0:0.000}, {1:0.000}, {2:0.000} m",
                        deltaSl.X,
                        deltaSl.Y,
                        deltaSl.Z);
                }
                else
                {
                    var axisName = _manipulatorDragAxis switch { 0 => "X", 1 => "Y", _ => "Z" };
                    var component = _manipulatorDragAxis switch
                    {
                        0 => deltaSl.X,
                        1 => deltaSl.Y,
                        _ => deltaSl.Z,
                    };
                    text += string.Format(CultureInfo.InvariantCulture, "  Δ{0}: {1:0.000} m", axisName, component);
                }
            }

            if (_manipulatorCanManipulate == false)
            {
                text += IsStretchManipulator ? "  (scale not permitted)" : "  (move not permitted)";
            }
            else if (_manipulatorForceDrag
                && _selectionRoots.Values.Any(root => IsStretchManipulator
                    ? root.Flags.HasFlag(ObjectFlags.CanModify) == false
                    : root.Flags.HasFlag(ObjectFlags.CanMove) == false))
            {
                text += "  (diagnostic drag)";
            }

            return text;
        }

        private float ManipulatorRotationDegrees()
        {
            var stepDegrees = ManipulatorSnapEnabled
                ? WorldManipulatorMath.SnapRotationDegrees
                : WorldManipulatorMath.RotationStepDegrees;
            var step = stepDegrees * MathF.PI / 180f;
            return WorldManipulatorMath.QuantizeAngle(_manipulatorRotationAccumulated, step)
                * (180f / MathF.PI);
        }

        private Quaternion ManipulatorRotationDelta()
        {
            return Quaternion.CreateFromAxisAngle(
                _manipulatorRotationAxisSl,
                ManipulatorRotationDegrees() * MathF.PI / 180f);
        }

        private void PublishManipulatorReadout(string text, bool visible)
        {
            if (text == _manipulatorReadoutText && visible == _manipulatorReadoutVisible)
            {
                return;
            }

            _manipulatorReadoutText = text;
            _manipulatorReadoutVisible = visible;
            if (Dispatcher.UIThread.CheckAccess())
            {
                ManipulatorReadoutText = text;
                ManipulatorReadoutVisible = visible;
            }
            else
            {
                Dispatcher.UIThread.Post(() =>
                {
                    ManipulatorReadoutText = text;
                    ManipulatorReadoutVisible = visible;
                });
            }
        }

        private Vector3 CameraEyeRender()
        {
            return Camera is { } camera
                ? SecondLifeCoordinates.ToRenderPosition(camera.CapturePose().Eye)
                : Vector3.Zero;
        }

        private (int Axis, int Plane) HitManipulatorHandle(
            Vector2 pointer,
            Matrix4x4 viewProjection,
            Vector2 viewportSize)
        {
            if (IsRotateManipulator)
            {
                var found = -1;
                var bestDistance = float.MaxValue;
                for (var index = 0; index < 3; index++)
                {
                    if (WorldManipulatorMath.TryHitRing(
                            viewProjection,
                            pointer,
                            viewportSize.X,
                            viewportSize.Y,
                            _manipulatorPivotRender,
                            _manipulatorRingRadiusMeters,
                            index,
                            WorldManipulatorMath.RotationHotspotPixels,
                            out var ringHit)
                        && ringHit.DistancePixels < bestDistance)
                    {
                        found = index;
                        bestDistance = ringHit.DistancePixels;
                    }
                }

                return (found, -1);
            }

            var bestAxis = -1;
            var bestPlane = -1;
            var bestHandleDistance = float.MaxValue;
            var bestHandleDepth = float.MaxValue;
            if (WorldManipulatorMath.TryHitAxis(
                    viewProjection,
                    pointer,
                    viewportSize.X,
                    viewportSize.Y,
                    _manipulatorPivotRender,
                    _manipulatorArrowLengthMeters,
                    out var axisHit))
            {
                bestAxis = axisHit.Index;
                bestHandleDistance = axisHit.DistancePixels;
                bestHandleDepth = axisHit.Depth;
            }

            for (var planeIndex = 0; planeIndex < 3; planeIndex++)
            {
                if (_manipulatorPlaneVisible[planeIndex] == false)
                {
                    continue;
                }

                var c0 = _manipulatorPlaneCornersScreen[planeIndex, 0];
                var c1 = _manipulatorPlaneCornersScreen[planeIndex, 1];
                var c2 = _manipulatorPlaneCornersScreen[planeIndex, 2];
                var c3 = _manipulatorPlaneCornersScreen[planeIndex, 3];
                var distance = WorldManipulatorMath.DistanceToQuad(
                    pointer,
                    new Vector2(c0.X, c0.Y),
                    new Vector2(c1.X, c1.Y),
                    new Vector2(c2.X, c2.Y),
                    new Vector2(c3.X, c3.Y),
                    out _);
                if (distance > WorldManipulatorMath.PlaneHotspotPixels)
                {
                    continue;
                }

                var depth = (c0.Z + c1.Z + c2.Z + c3.Z) * 0.25f;
                if (distance < bestHandleDistance - 0.5f
                    || (MathF.Abs(distance - bestHandleDistance) <= 0.5f && depth < bestHandleDepth))
                {
                    bestAxis = -1;
                    bestPlane = planeIndex;
                    bestHandleDistance = distance;
                    bestHandleDepth = depth;
                }
            }

            return (bestAxis, bestPlane);
        }

        private int HitStretchCorner(Vector2 pointer)
        {
            var found = -1;
            var bestDistance = WorldManipulatorMath.StretchHotspotPixels;
            var bestDepth = float.MaxValue;
            for (var index = 0; index < 8; index++)
            {
                if (_manipulatorCornerProjected[index] == false)
                {
                    continue;
                }

                var corner = _manipulatorCornerScreen[index];
                var distance = Vector2.Distance(pointer, new Vector2(corner.X, corner.Y));
                if (distance > bestDistance)
                {
                    continue;
                }

                if (distance < bestDistance - 0.01f
                    || (MathF.Abs(distance - bestDistance) <= 0.01f && corner.Z < bestDepth))
                {
                    found = index;
                    bestDistance = distance;
                    bestDepth = corner.Z;
                }
            }

            return found;
        }

        private int HitStretchFace(Vector2 pointer)
        {
            var found = -1;
            var bestDistance = WorldManipulatorMath.StretchHotspotPixels;
            var bestDepth = float.MaxValue;
            for (var index = 0; index < 6; index++)
            {
                if (_manipulatorFaceProjected[index] == false)
                {
                    continue;
                }

                var face = _manipulatorFaceScreen[index];
                var distance = Vector2.Distance(pointer, new Vector2(face.X, face.Y));
                if (distance > bestDistance)
                {
                    continue;
                }

                if (distance < bestDistance - 0.01f
                    || (MathF.Abs(distance - bestDistance) <= 0.01f && face.Z < bestDepth))
                {
                    found = index;
                    bestDistance = distance;
                    bestDepth = face.Z;
                }
            }

            return found;
        }

        /// <summary>Hover pass; returns true when the pointer is over a live move axis.</summary>
        private bool UpdateManipulatorHover(Point position)
        {
            if (ManipulatorEnabled == false || _renderedViewProjection is not { } viewProjection)
            {
                return false;
            }

            var viewportSize = new Vector2((float)Bounds.Width, (float)Bounds.Height);
            if (RefreshManipulatorState(viewportSize, CameraEyeRender(), viewProjection) == false
                || _manipulatorCanManipulate == false)
            {
                return false;
            }

            if (IsStretchManipulator)
            {
                var pointer = new Vector2((float)position.X, (float)position.Y);
                var corner = HitStretchCorner(pointer);
                var face = corner < 0 ? HitStretchFace(pointer) : -1;
                if (corner != _manipulatorHoverCorner || face != _manipulatorHoverFace)
                {
                    _manipulatorHoverCorner = corner;
                    _manipulatorHoverFace = face;
                    _manipulatorHoverAxis = -1;
                    _manipulatorHoverPlane = -1;
                    if (corner >= 0)
                    {
                        DiagnosticsHub.Record("manipulator", "Stretch corner hovered.", new { corner });
                    }
                    else if (face >= 0)
                    {
                        DiagnosticsHub.Record("manipulator", "Stretch face hovered.", new { face, axis = WorldManipulatorMath.FaceName(face) });
                    }

                    RequestNextFrameRendering();
                }

                if (corner < 0 && face < 0)
                {
                    return false;
                }

                _hoverCursor = StandardCursorType.SizeAll;
                Cursor = new Cursor(StandardCursorType.SizeAll);
                return true;
            }

            var (axis, plane) = HitManipulatorHandle(
                new Vector2((float)position.X, (float)position.Y),
                viewProjection,
                viewportSize);
            if (axis != _manipulatorHoverAxis || plane != _manipulatorHoverPlane)
            {
                _manipulatorHoverAxis = axis;
                _manipulatorHoverPlane = plane;
                if (axis >= 0)
                {
                    DiagnosticsHub.Record("manipulator", "Manipulator axis hovered.", new { axis });
                }
                else if (plane >= 0)
                {
                    DiagnosticsHub.Record("manipulator", "Manipulator plane hovered.", new { plane });
                }

                RequestNextFrameRendering();
            }

            if (axis < 0 && plane < 0)
            {
                return false;
            }

            _hoverCursor = StandardCursorType.SizeAll;
            Cursor = new Cursor(StandardCursorType.SizeAll);
            return true;
        }

        private bool TryBeginStretchDrag(Point position, Matrix4x4 viewProjection, Vector2 viewportSize)
        {
            var pointer = new Vector2((float)position.X, (float)position.Y);
            var corner = HitStretchCorner(pointer);
            var face = corner < 0 ? HitStretchFace(pointer) : -1;
            if (corner < 0 && face < 0)
            {
                return false;
            }

            if (corner >= 0)
            {
                var opposite = corner ^ 7;
                if (_manipulatorCornerProjected[corner] == false || _manipulatorCornerProjected[opposite] == false)
                {
                    return false;
                }
            }
            else if (_manipulatorFaceProjected[face] == false)
            {
                return false;
            }

            var roots = _selectionRoots.Values
                .Where(root => root.Shape != WorldPrimitiveShape.Avatar
                    && (ActiveRegionHandle == 0 || root.RegionHandle == ActiveRegionHandle))
                .Select(root => root.Id)
                .ToArray();
            if (roots.Length == 0)
            {
                return false;
            }

            _manipulatorRotationDrag = false;
            _manipulatorPlaneDrag = false;
            _manipulatorDragAxis = -1;
            _manipulatorDragPlane = -1;
            _manipulatorDragActive = true;
            _manipulatorDragRootIds = roots;
            _manipulatorDragAnchorId = roots.Contains(_selectedObjectId) ? _selectedObjectId : roots[0];

            if (corner >= 0)
            {
                var opposite = corner ^ 7;
                var cornerScreen = _manipulatorCornerScreen[corner];
                var oppositeScreen = _manipulatorCornerScreen[opposite];
                _manipulatorDragCorner = corner;
                _manipulatorHoverCorner = corner;
                _manipulatorHoverFace = -1;
                _manipulatorFaceDrag = false;
                _manipulatorDragFace = -1;
                _manipulatorFaceDeltaMeters = 0;
                _manipulatorScaleCornerScreen = new Vector2(cornerScreen.X, cornerScreen.Y);
                _manipulatorScaleOppositeScreen = new Vector2(oppositeScreen.X, oppositeScreen.Y);
                _manipulatorOppositeCornerSl = ManipulatorCornerSl(opposite);
                _manipulatorScaleDiagonalMeters = Vector3.Distance(
                    ManipulatorCornerSl(corner),
                    _manipulatorOppositeCornerSl);
                _manipulatorScaleFactor = 1f;
                _manipulatorStretchDrag = true;
                CaptureManipulatorPreviewBaselines(roots);
                var anchorBaseline = _manipulatorPreviewBaselines
                    .FirstOrDefault(baseline => baseline.Id == _manipulatorDragAnchorId);
                _manipulatorScaleAnchorBaseline = anchorBaseline.Id == Guid.Empty
                    ? _manipulatorAnchorScaleSl
                    : anchorBaseline.Scale;
                DiagnosticsHub.Record("manipulator", "Stretch corner drag started.", new
                {
                    corner,
                    opposite,
                    anchorId = _manipulatorDragAnchorId,
                    roots,
                    oppositeCorner = _manipulatorOppositeCornerSl,
                    pointerX = position.X,
                    pointerY = position.Y,
                });
                RequestNextFrameRendering();
                return true;
            }

            // Face drag: intersect the pointer ray with a camera-facing plane containing the face
            // normal, so the drag stays stable even when the face is nearly edge-on. The plane and
            // the drag dot product are render-space; the commit axis stays in SL space.
            var axis = _manipulatorFaceAxisSl[face];
            var faceRender = _manipulatorFaceRender[face];
            var planeNormal = WorldManipulatorMath.AxisDragPlaneNormal(
                _manipulatorFaceAxisRender[face],
                CameraEyeRender() - faceRender);
            if (WorldMeshPicker.TryCreateRay(pointer, viewportSize, viewProjection, out var ray) == false
                || WorldManipulatorMath.TryIntersectPlane(
                    ray.Origin,
                    ray.Direction,
                    faceRender,
                    planeNormal,
                    out var start) == false)
            {
                return false;
            }

            _manipulatorDragFace = face;
            _manipulatorHoverFace = face;
            _manipulatorHoverCorner = -1;
            _manipulatorDragCorner = -1;
            _manipulatorFaceDrag = true;
            _manipulatorStretchDrag = true;
            _manipulatorScaleFactor = 1f;
            _manipulatorFaceDeltaMeters = 0;
            _manipulatorFaceDragPlanePoint = faceRender;
            _manipulatorFaceDragPlaneNormal = planeNormal;
            _manipulatorFaceDragStart = start;
            CaptureManipulatorPreviewBaselines(roots);
            var faceAnchorBaseline = _manipulatorPreviewBaselines
                .FirstOrDefault(baseline => baseline.Id == _manipulatorDragAnchorId);
            var anchorRotation = faceAnchorBaseline.Id == Guid.Empty
                ? _manipulatorAnchorRotationSl
                : faceAnchorBaseline.Rotation;
            _manipulatorScaleAnchorBaseline = faceAnchorBaseline.Id == Guid.Empty
                ? _manipulatorAnchorScaleSl
                : faceAnchorBaseline.Scale;
            _manipulatorFaceLocalAxis = WorldManipulatorMath.NearestLocalAxis(anchorRotation, axis);
            _manipulatorFaceSnapBaselineMeters = _manipulatorFaceLocalAxis switch
            {
                0 => _manipulatorScaleAnchorBaseline.X,
                1 => _manipulatorScaleAnchorBaseline.Y,
                _ => _manipulatorScaleAnchorBaseline.Z,
            };
            DiagnosticsHub.Record("manipulator", "Stretch face drag started.", new
            {
                face,
                axis = WorldManipulatorMath.FaceName(face),
                anchorId = _manipulatorDragAnchorId,
                roots,
                pointerX = position.X,
                pointerY = position.Y,
            });
            RequestNextFrameRendering();
            return true;
        }

        private Vector3 ManipulatorCornerSl(int cornerIndex)
        {
            return _manipulatorBoundsCenterSl + Vector3.Transform(
                new Vector3(
                    (cornerIndex & 1) != 0 ? _manipulatorBoxHalfExtentsSl.X : -_manipulatorBoxHalfExtentsSl.X,
                    (cornerIndex & 2) != 0 ? _manipulatorBoxHalfExtentsSl.Y : -_manipulatorBoxHalfExtentsSl.Y,
                    (cornerIndex & 4) != 0 ? _manipulatorBoxHalfExtentsSl.Z : -_manipulatorBoxHalfExtentsSl.Z),
                _manipulatorBoxRotationSl);
        }

        /// <summary>
        /// Intercepts a plain left press on a move axis. The drag plane contains the axis and faces
        /// the camera, as LLManipTranslate does.
        /// </summary>
        private bool TryBeginManipulatorDrag(Point position, KeyModifiers modifiers)
        {
            if (ManipulatorEnabled == false
                || _mouselookMode
                || _flycamMode
                || (modifiers & (KeyModifiers.Alt | KeyModifiers.Control)) != 0
                || _renderedViewProjection is not { } viewProjection)
            {
                return false;
            }

            var viewportSize = new Vector2((float)Bounds.Width, (float)Bounds.Height);
            if (RefreshManipulatorState(viewportSize, CameraEyeRender(), viewProjection) == false
                || _manipulatorCanManipulate == false)
            {
                return false;
            }

            if (IsStretchManipulator)
            {
                return TryBeginStretchDrag(position, viewProjection, viewportSize);
            }

            var (axisIndex, planeIndex) = HitManipulatorHandle(
                new Vector2((float)position.X, (float)position.Y),
                viewProjection,
                viewportSize);
            if (axisIndex < 0 && planeIndex < 0)
            {
                return false;
            }

            var eye = CameraEyeRender();
            if (WorldMeshPicker.TryCreateRay(
                    new Vector2((float)position.X, (float)position.Y),
                    viewportSize,
                    viewProjection,
                    out var ray) == false)
            {
                return false;
            }

            var axis = axisIndex >= 0 ? WorldManipulatorMath.AxisDirection(axisIndex) : Vector3.Zero;
            Vector3 planeNormal;
            if (planeIndex >= 0)
            {
                planeNormal = WorldManipulatorMath.PlaneHandleAxes(planeIndex).Normal;
            }
            else if (IsRotateManipulator)
            {
                // The rotation rings lie in the plane perpendicular to their axis; an edge-on ring
                // cannot receive a stable angular drag, so reject the press and let selection run.
                planeNormal = axis;
            }
            else
            {
                planeNormal = WorldManipulatorMath.AxisDragPlaneNormal(axis, eye - _manipulatorPivotRender);
            }

            if (WorldManipulatorMath.TryIntersectPlane(
                    ray.Origin,
                    ray.Direction,
                    _manipulatorPivotRender,
                    planeNormal,
                    out var start) == false)
            {
                return false;
            }

            var roots = _selectionRoots.Values
                .Where(root => root.Shape != WorldPrimitiveShape.Avatar
                    && (ActiveRegionHandle == 0 || root.RegionHandle == ActiveRegionHandle))
                .Select(root => root.Id)
                .ToArray();
            if (roots.Length == 0)
            {
                return false;
            }

            _manipulatorDragAxis = axisIndex;
            _manipulatorDragPlane = planeIndex;
            _manipulatorHoverAxis = axisIndex;
            _manipulatorHoverPlane = planeIndex;
            _manipulatorPlaneDrag = planeIndex >= 0;
            _manipulatorDragPlanePoint = _manipulatorPivotRender;
            _manipulatorDragPlaneNormal = planeNormal;
            _manipulatorDragStart = start;
            _manipulatorDragDeltaRender = Vector3.Zero;
            _manipulatorDragPivotStartSl = _manipulatorPivotSl;
            _manipulatorDragActive = true;
            _manipulatorDragRootIds = roots;
            _manipulatorDragAnchorId = roots.Contains(_selectedObjectId) ? _selectedObjectId : roots[0];
            _manipulatorDragPressScreen = position;
            _manipulatorDragShiftCopy = (modifiers & KeyModifiers.Shift) != 0;
            _manipulatorCopyRequested = false;
            CaptureManipulatorPreviewBaselines(roots);
            if (IsRotateManipulator && axisIndex >= 0)
            {
                var (u, v) = WorldManipulatorMath.AxisRingBasis(axisIndex);
                _manipulatorRotationDrag = true;
                _manipulatorRotationAxisSl = SecondLifeCoordinates.ToSecondLifeDirection(axis);
                _manipulatorRotationStartAngle = WorldManipulatorMath.AngleOnPlane(start, _manipulatorPivotRender, u, v);
                _manipulatorRotationLastAngle = _manipulatorRotationStartAngle;
                _manipulatorRotationAccumulated = 0;
                var anchorBaseline = _manipulatorPreviewBaselines
                    .FirstOrDefault(baseline => baseline.Id == _manipulatorDragAnchorId);
                _manipulatorRotationAnchorBaseline = anchorBaseline.Id == Guid.Empty
                    ? _manipulatorAnchorRotationSl
                    : anchorBaseline.Rotation;
            }
            else
            {
                _manipulatorRotationDrag = false;
            }

            DiagnosticsHub.Record(
                "manipulator",
                IsRotateManipulator
                    ? "Rotate drag started."
                    : (planeIndex >= 0 ? "Plane move drag started." : "Move drag started."),
                new
                {
                    axis = axisIndex,
                    plane = planeIndex,
                    anchorId = _manipulatorDragAnchorId,
                    roots,
                    pivot = _manipulatorPivotSl,
                    pointerX = position.X,
                    pointerY = position.Y,
                });
            RequestNextFrameRendering();
            return true;
        }

        /// <summary>
        /// LLManipTranslate::handleHover leaves its 2 px slop before duplicating, and only the
        /// translate tool makes a Shift copy. The duplicate keeps the originals selected (the
        /// official selectDuplicate(select_copy=false)), so the drag moves the originals and leaves
        /// the copies at their pre-drag position.
        /// </summary>
        private void MaybeRequestManipulatorCopy(Point position)
        {
            if (_manipulatorDragShiftCopy == false
                || _manipulatorCopyRequested
                || _manipulatorStretchDrag
                || _manipulatorRotationDrag
                || IsRotateManipulator)
            {
                return;
            }

            if (Math.Abs(position.X - _manipulatorDragPressScreen.X) < 2
                && Math.Abs(position.Y - _manipulatorDragPressScreen.Y) < 2)
            {
                return;
            }

            _manipulatorCopyRequested = true;
            // selectDuplicate packs roots (SEND_ONLY_ROOTS); an Edit Linked Parts child duplicates
            // its whole linkset even though only the child moves.
            var copyRoots = _manipulatorDragRootIds
                .Select(id => Scene is { } scene
                    && scene.TryGetObject(id, out var worldObject)
                    && worldObject is not null
                        ? ResolveSelectionRoot(worldObject)?.Id ?? id
                        : id)
                .Distinct()
                .ToArray();
            ManipulatorCopyRequested?.Invoke(
                this,
                new WorldManipulatorCopyRequest(_manipulatorDragAnchorId, copyRoots));
            DiagnosticsHub.Record("manipulator", "Shift drag copy requested.", new
            {
                anchorId = _manipulatorDragAnchorId,
                roots = copyRoots,
            });
        }

        private void UpdateManipulatorDrag(Point position)
        {            if (_manipulatorDragActive == false || _renderedViewProjection is not { } viewProjection)
            {
                return;
            }

            var viewportSize = new Vector2((float)Bounds.Width, (float)Bounds.Height);
            MaybeRequestManipulatorCopy(position);
            if (_manipulatorStretchDrag)
            {
                if (_manipulatorFaceDrag)
                {
                    if (WorldMeshPicker.TryCreateRay(
                            new Vector2((float)position.X, (float)position.Y),
                            viewportSize,
                            viewProjection,
                            out var faceRay) == false
                        || WorldManipulatorMath.TryIntersectPlane(
                            faceRay.Origin,
                            faceRay.Direction,
                            _manipulatorFaceDragPlanePoint,
                            _manipulatorFaceDragPlaneNormal,
                            out var faceCurrent) == false)
                    {
                        return;
                    }

                    var faceAxis = _manipulatorFaceAxisSl[_manipulatorDragFace];
                    var faceAxisRender = _manipulatorFaceAxisRender[_manipulatorDragFace];
                    var faceDelta = Vector3.Dot(faceCurrent - _manipulatorFaceDragStart, faceAxisRender);
                    if (ManipulatorSnapEnabled)
                    {
                        var grid = WorldManipulatorMath.SnapGridMeters;
                        var target = _manipulatorFaceSnapBaselineMeters + faceDelta;
                        target = MathF.Round(target / grid) * grid;
                        faceDelta = target - _manipulatorFaceSnapBaselineMeters;
                    }

                    // Every family member scales, so clamp the shared delta against each member's
                    // local scale on the axis nearest the shared face direction.
                    var faceMembers = _manipulatorPreviewBaselines
                        .Select(baseline => (baseline.Scale, baseline.WorldRotation))
                        .ToArray();
                    if (WorldManipulatorMath.TryClampFaceScaleDelta(
                            faceMembers,
                            faceAxis,
                            faceDelta,
                            out var clampedDelta))
                    {
                        _manipulatorFaceDeltaMeters = clampedDelta;
                        ApplyManipulatorPreview();
                        RefreshManipulatorState(viewportSize, CameraEyeRender(), viewProjection);
                        RequestNextFrameRendering();
                    }

                    return;
                }

                var factor = WorldManipulatorMath.SegmentParameter(
                    new Vector2((float)position.X, (float)position.Y),
                    _manipulatorScaleOppositeScreen,
                    _manipulatorScaleCornerScreen);
                if (ManipulatorSnapEnabled)
                {
                    factor = WorldManipulatorMath.SnapScaleFactor(
                        factor,
                        _manipulatorScaleDiagonalMeters,
                        WorldManipulatorMath.SnapGridMeters);
                }

                var scales = _manipulatorPreviewBaselines.Select(baseline => baseline.Scale).ToArray();
                if (WorldManipulatorMath.TryClampScaleFactor(factor, scales, out var clamped))
                {
                    _manipulatorScaleFactor = clamped;
                    ApplyManipulatorPreview();
                    RefreshManipulatorState(viewportSize, CameraEyeRender(), viewProjection);
                    RequestNextFrameRendering();
                }

                return;
            }

            if (WorldMeshPicker.TryCreateRay(
                    new Vector2((float)position.X, (float)position.Y),
                    viewportSize,
                    viewProjection,
                    out var ray) == false
                || WorldManipulatorMath.TryIntersectPlane(
                    ray.Origin,
                    ray.Direction,
                    _manipulatorDragPlanePoint,
                    _manipulatorDragPlaneNormal,
                    out var current) == false)
            {
                return;
            }

            if (_manipulatorRotationDrag)
            {
                var (u, v) = WorldManipulatorMath.AxisRingBasis(_manipulatorDragAxis);
                var angle = WorldManipulatorMath.AngleOnPlane(current, _manipulatorPivotRender, u, v);
                _manipulatorRotationAccumulated += WorldManipulatorMath.WrapAngle(angle - _manipulatorRotationLastAngle);
                _manipulatorRotationLastAngle = angle;
                ApplyManipulatorPreview();
                RefreshManipulatorState(viewportSize, CameraEyeRender(), viewProjection);
                RequestNextFrameRendering();
                return;
            }

            if (_manipulatorPlaneDrag)
            {
                var planeDelta = current - _manipulatorDragStart;
                if (ManipulatorSnapEnabled)
                {
                    planeDelta = WorldManipulatorMath.SnapDelta(
                        planeDelta,
                        WorldManipulatorMath.SnapGridMeters);
                }

                if (planeDelta.LengthSquared() > ManipulatorMaximumDragDistance * ManipulatorMaximumDragDistance)
                {
                    planeDelta = Vector3.Normalize(planeDelta) * ManipulatorMaximumDragDistance;
                }

                _manipulatorDragDeltaRender = planeDelta;
                ApplyManipulatorPreview();
                RefreshManipulatorState(viewportSize, CameraEyeRender(), viewProjection);
                RequestNextFrameRendering();
                return;
            }

            var axis = WorldManipulatorMath.AxisDirection(_manipulatorDragAxis);
            var delta = WorldManipulatorMath.DragTranslation(axis, _manipulatorDragStart, current);
            if (ManipulatorSnapEnabled)
            {
                var grid = WorldManipulatorMath.SnapGridMeters;
                var distance = MathF.Round(Vector3.Dot(delta, axis) / grid) * grid;
                delta = axis * distance;
            }

            if (delta.LengthSquared() > ManipulatorMaximumDragDistance * ManipulatorMaximumDragDistance)
            {
                delta = Vector3.Normalize(delta) * ManipulatorMaximumDragDistance;
            }

            _manipulatorDragDeltaRender = delta;
            ApplyManipulatorPreview();
            RefreshManipulatorState(viewportSize, CameraEyeRender(), viewProjection);
            RequestNextFrameRendering();
        }

        private bool EndManipulatorDrag()
        {
            if (_manipulatorDragActive == false)
            {
                return false;
            }

            var axis = _manipulatorDragAxis;
            if (_manipulatorStretchDrag)
            {
                if (_manipulatorFaceDrag)
                {
                    var face = _manipulatorDragFace;
                    var faceAxis = face >= 0 ? _manipulatorFaceAxisSl[face] : Vector3.Zero;
                    var deltaMeters = _manipulatorFaceDeltaMeters;
                    var requestScale = MathF.Abs(deltaMeters) >= 0.005f;
                    var anchorId = _manipulatorDragAnchorId;
                    var rootIds = _manipulatorDragRootIds;
                    _manipulatorDragActive = false;
                    _manipulatorStretchDrag = false;
                    _manipulatorFaceDrag = false;
                    _manipulatorDragFace = -1;
                    _manipulatorHoverFace = -1;
                    _manipulatorFaceDeltaMeters = 0;
                    _manipulatorFaceSnapBaselineMeters = 0;
                    _manipulatorScaleFactor = 1f;
                    if (requestScale == false)
                    {
                        RestoreManipulatorPreview();
                        DiagnosticsHub.Record("manipulator", "Stretch face released without scaling.", new { face });
                    }
                    else if (ManipulatorFaceScaleRequested is { } faceHandler)
                    {
                        _manipulatorAwaitingCommit = true;
                        faceHandler(this, new WorldManipulatorFaceScaleRequest(
                            anchorId,
                            rootIds,
                            faceAxis,
                            deltaMeters));
                        DiagnosticsHub.Record("manipulator", "Stretch face committed.", new
                        {
                            face,
                            axis = WorldManipulatorMath.FaceName(face),
                            anchorId,
                            roots = rootIds,
                            deltaMeters,
                        });
                    }
                    else
                    {
                        RestoreManipulatorPreview();
                    }
                }
                else
                {
                    var factor = _manipulatorScaleFactor;
                    var requestScale = MathF.Abs(factor - 1f) >= 0.005f;
                    var corner = _manipulatorDragCorner;
                    _manipulatorDragActive = false;
                    _manipulatorStretchDrag = false;
                    _manipulatorDragCorner = -1;
                    _manipulatorScaleFactor = 1f;
                    _manipulatorScaleDiagonalMeters = 0;
                    if (requestScale == false)
                    {
                        RestoreManipulatorPreview();
                        DiagnosticsHub.Record("manipulator", "Stretch drag released without scaling.", new { corner });
                    }
                    else if (ManipulatorScaleRequested is { } scaleHandler)
                    {
                        _manipulatorAwaitingCommit = true;
                        scaleHandler(this, new WorldManipulatorScaleRequest(
                            _manipulatorDragAnchorId,
                            _manipulatorDragRootIds,
                            factor,
                            _manipulatorOppositeCornerSl));
                        DiagnosticsHub.Record("manipulator", "Stretch drag committed.", new
                        {
                            corner,
                            anchorId = _manipulatorDragAnchorId,
                            roots = _manipulatorDragRootIds,
                            factor,
                            oppositeCorner = _manipulatorOppositeCornerSl,
                        });
                    }
                    else
                    {
                        RestoreManipulatorPreview();
                    }
                }
            }
            else if (_manipulatorRotationDrag)
            {
                var angle = ManipulatorRotationDegrees() * MathF.PI / 180f;
                var delta = Quaternion.CreateFromAxisAngle(_manipulatorRotationAxisSl, angle);
                var requestRotate = MathF.Abs(angle) >= 0.0005f;
                _manipulatorDragActive = false;
                _manipulatorRotationDrag = false;
                _manipulatorPlaneDrag = false;
                _manipulatorDragAxis = -1;
                _manipulatorDragPlane = -1;
                _manipulatorRotationAccumulated = 0;
                if (requestRotate == false)
                {
                    RestoreManipulatorPreview();
                    DiagnosticsHub.Record("manipulator", "Rotate drag released without rotation.", new { axis });
                }
                else if (ManipulatorRotateRequested is { } rotateHandler)
                {
                    _manipulatorAwaitingCommit = true;
                    rotateHandler(this, new WorldManipulatorRotateRequest(
                        _manipulatorDragAnchorId,
                        _manipulatorDragRootIds,
                        delta,
                        _manipulatorDragPivotStartSl));
                    DiagnosticsHub.Record("manipulator", "Rotate drag committed.", new
                    {
                        axis,
                        anchorId = _manipulatorDragAnchorId,
                        roots = _manipulatorDragRootIds,
                        degrees = angle * (180f / MathF.PI),
                        pivot = _manipulatorDragPivotStartSl,
                    });
                }
                else
                {
                    RestoreManipulatorPreview();
                }
            }
            else
            {
                var deltaSl = SecondLifeCoordinates.ToSecondLifeDirection(_manipulatorDragDeltaRender);
                var requestMove = deltaSl.LengthSquared() >= 0.0005f * 0.0005f;
                _manipulatorDragActive = false;
                _manipulatorPlaneDrag = false;
                _manipulatorDragAxis = -1;
                _manipulatorDragPlane = -1;
                _manipulatorDragDeltaRender = Vector3.Zero;
                if (requestMove == false)
                {
                    RestoreManipulatorPreview();
                    DiagnosticsHub.Record("manipulator", "Move drag released without movement.", new { axis });
                }
                else if (ManipulatorMoveRequested is { } handler)
                {
                    // Keep the local preview until the simulator confirms; the shell rolls it back on failure.
                    _manipulatorAwaitingCommit = true;
                    handler(this, new WorldManipulatorMoveRequest(
                        _manipulatorDragAnchorId,
                        _manipulatorDragRootIds,
                        deltaSl));
                    DiagnosticsHub.Record("manipulator", "Move drag committed.", new
                    {
                        axis,
                        anchorId = _manipulatorDragAnchorId,
                        roots = _manipulatorDragRootIds,
                        delta = new[] { deltaSl.X, deltaSl.Y, deltaSl.Z },
                    });
                }
                else
                {
                    RestoreManipulatorPreview();
                }
            }

            RefreshManipulatorState(
                new Vector2((float)Bounds.Width, (float)Bounds.Height),
                CameraEyeRender(),
                _renderedViewProjection ?? Matrix4x4.Identity);
            _manipulatorDragShiftCopy = false;
            _manipulatorCopyRequested = false;
            RequestNextFrameRendering();
            return true;
        }

        private void CancelManipulatorDrag(string reason)
        {
            if (_manipulatorDragActive == false && _manipulatorPreviewActive == false)
            {
                return;
            }

            if (_manipulatorAwaitingCommit)
            {
                // The batch is already in flight; the shell will report success or roll the preview back.
                _manipulatorDragActive = false;
                _manipulatorDragAxis = -1;
                _manipulatorDragPlane = -1;
                _manipulatorPlaneDrag = false;
                _manipulatorDragDeltaRender = Vector3.Zero;
                _manipulatorRotationDrag = false;
                _manipulatorRotationAccumulated = 0;
                _manipulatorStretchDrag = false;
                _manipulatorFaceDrag = false;
                _manipulatorDragCorner = -1;
                _manipulatorDragFace = -1;
                _manipulatorHoverFace = -1;
                _manipulatorFaceDeltaMeters = 0;
                _manipulatorFaceSnapBaselineMeters = 0;
                _manipulatorScaleFactor = 1f;
                _manipulatorScaleDiagonalMeters = 0;
                return;
            }

            RestoreManipulatorPreview();
            var wasActive = _manipulatorDragActive;
            _manipulatorDragActive = false;
            _manipulatorDragAxis = -1;
            _manipulatorDragPlane = -1;
            _manipulatorPlaneDrag = false;
            _manipulatorDragDeltaRender = Vector3.Zero;
            _manipulatorRotationDrag = false;
            _manipulatorRotationAccumulated = 0;
            _manipulatorStretchDrag = false;
            _manipulatorFaceDrag = false;
            _manipulatorDragCorner = -1;
            _manipulatorDragFace = -1;
            _manipulatorHoverFace = -1;
            _manipulatorFaceDeltaMeters = 0;
            _manipulatorFaceSnapBaselineMeters = 0;
            _manipulatorScaleFactor = 1f;
            _manipulatorScaleDiagonalMeters = 0;
            if (wasActive)
            {
                DiagnosticsHub.Record("manipulator", "Move drag canceled.", new { reason });
            }

            _manipulatorDragShiftCopy = false;
            _manipulatorCopyRequested = false;
            RequestNextFrameRendering();
        }

        private void CaptureManipulatorPreviewBaselines(IReadOnlyList<Guid> roots)
        {
            if (Scene is not { } scene)
            {
                _manipulatorPreviewBaselines = [];
                return;
            }

            // Capture the whole linkset, not just the roots: corner stretching must scale every
            // child's linkset-local position and size to preview the same transform the simulator
            // applies to the linked set. With EditLinkedParts the selection is the exact part set and
            // must not expand to siblings. Roots stay first-class (ParentLocalId 0) because move and
            // rotate only rewrite roots; children follow their parent transform automatically.
            var rootsSet = new HashSet<Guid>(roots);
            var family = EditLinkedParts
                ? roots.Distinct().ToArray()
                : WorldSelectionGeometry.CollectFamilies(
                    scene.Capture(includeAttachmentState: false).Objects,
                    roots);
            var ids = new List<Guid>(family.Length + roots.Count);
            ids.AddRange(family);
            foreach (var root in roots)
            {
                if (rootsSet.Contains(root) && ids.Contains(root) == false)
                {
                    ids.Add(root);
                }
            }

            var baselines = new List<(Guid Id, ulong RegionHandle, uint LocalId, uint ParentLocalId, Vector3 Position, Quaternion Rotation, Quaternion WorldRotation, Vector3 Scale)>(ids.Count);
            foreach (var id in ids)
            {
                if (scene.TryGetObject(id, out var worldObject) && worldObject is not null)
                {
                    baselines.Add((
                        id,
                        worldObject.RegionHandle,
                        worldObject.LocalId,
                        worldObject.ParentLocalId,
                        worldObject.Position,
                        worldObject.Rotation,
                        Quaternion.Identity,
                        worldObject.Scale));
                }
            }

            // Composed world rotation for face scaling: the child's local rotation applied before
            // each parent's rotation (row-vector convention), matching TryGetRenderTransform.
            var byLocalId = new Dictionary<(ulong RegionHandle, uint LocalId), (uint ParentLocalId, Quaternion Rotation)>();
            foreach (var baseline in baselines)
            {
                if (baseline.LocalId != 0)
                {
                    byLocalId[(baseline.RegionHandle, baseline.LocalId)] = (baseline.ParentLocalId, baseline.Rotation);
                }
            }

            for (var index = 0; index < baselines.Count; index++)
            {
                var baseline = baselines[index];
                var rotation = baseline.Rotation;
                var parentLocalId = baseline.ParentLocalId;
                var visited = new HashSet<uint>();
                while (parentLocalId != 0
                    && visited.Add(parentLocalId)
                    && byLocalId.TryGetValue((baseline.RegionHandle, parentLocalId), out var parent))
                {
                    rotation = WorldManipulatorMath.ComposeWorldRotation(parent.Rotation, rotation);
                    parentLocalId = parent.ParentLocalId;
                }

                rotation = float.IsFinite(rotation.LengthSquared()) && rotation.LengthSquared() > 0.000001f
                    ? Quaternion.Normalize(rotation)
                    : Quaternion.Identity;
                baselines[index] = (
                    baseline.Id,
                    baseline.RegionHandle,
                    baseline.LocalId,
                    baseline.ParentLocalId,
                    baseline.Position,
                    baseline.Rotation,
                    rotation,
                    baseline.Scale);
            }

            _manipulatorPreviewBaselines = baselines.ToArray();
            _manipulatorPreviewActive = false;
        }

        /// <summary>
        /// Scene-local preview: moves only the selected roots in the render scene so simple prims
        /// follow the pointer immediately. The client's observed state and the simulator are not
        /// touched until release. Decoded-mesh and planar-mapped prims can stay at their old place
        /// until the simulator update (the dynamic model-matrix path excludes them).
        /// </summary>
        /// <summary>
        /// World (region-space) position and rotation of a scene prim, composing its linkset parents.
        /// Child positions and rotations are parent-relative; the preview needs the parent frame to
        /// convert a world-space drag into a linkset-local edit.
        /// </summary>
        private static bool TryResolveWorldPose(
            WorldScene scene,
            ulong regionHandle,
            uint localId,
            out Vector3 position,
            out Quaternion rotation)
        {
            position = default;
            rotation = Quaternion.Identity;
            if (localId == 0 || scene.TryGetObjectByLocalId(localId, out var current) != true || current is null)
            {
                return false;
            }

            var chain = new List<WorldSceneObject>();
            var visited = new HashSet<uint>();
            while (current is not null && visited.Add(current.LocalId))
            {
                chain.Add(current);
                if (current.ParentLocalId == 0
                    || scene.TryGetObjectByLocalId(current.ParentLocalId, out var parent) != true
                    || parent is null)
                {
                    break;
                }

                current = parent;
            }

            var root = chain[^1];
            position = root.Position;
            rotation = root.Rotation;
            rotation = float.IsFinite(rotation.LengthSquared()) && rotation.LengthSquared() > 0.000001f
                ? Quaternion.Normalize(rotation)
                : Quaternion.Identity;
            for (var index = chain.Count - 2; index >= 0; index--)
            {
                var child = chain[index];
                position += Vector3.Transform(child.Position, rotation);
                rotation = Quaternion.Multiply(rotation, child.Rotation);
                rotation = float.IsFinite(rotation.LengthSquared()) && rotation.LengthSquared() > 0.000001f
                    ? Quaternion.Normalize(rotation)
                    : Quaternion.Identity;
            }

            return true;
        }

        private void ApplyManipulatorPreview()
        {
            if (Scene is not { } scene || _manipulatorPreviewBaselines.Length == 0)
            {
                return;
            }

            if (_manipulatorFaceDrag)
            {
                var axis = _manipulatorFaceAxisSl[_manipulatorDragFace];
                var parentWorldRotations = new Dictionary<(ulong RegionHandle, uint LocalId), Quaternion>();
                foreach (var baseline in _manipulatorPreviewBaselines)
                {
                    if (baseline.LocalId != 0)
                    {
                        parentWorldRotations[(baseline.RegionHandle, baseline.LocalId)] = baseline.WorldRotation;
                    }
                }

                foreach (var baseline in _manipulatorPreviewBaselines)
                {
                    if (scene.TryGetObject(baseline.Id, out var current) == false || current is null)
                    {
                        continue;
                    }

                    // LLManipScale::stretchFace adjusts each prim's own bbox axis nearest the drag
                    // direction and shifts it by half the delta along that world direction. Children
                    // are linkset-local, so convert the world shift into their parent's frame.
                    var localAxis = WorldManipulatorMath.NearestLocalAxis(baseline.WorldRotation, axis);
                    var scaledScale = localAxis switch
                    {
                        0 => baseline.Scale with { X = baseline.Scale.X + _manipulatorFaceDeltaMeters },
                        1 => baseline.Scale with { Y = baseline.Scale.Y + _manipulatorFaceDeltaMeters },
                        _ => baseline.Scale with { Z = baseline.Scale.Z + _manipulatorFaceDeltaMeters },
                    };
                    Vector3 scaledPosition;
                    if (baseline.ParentLocalId == 0)
                    {
                        scaledPosition = baseline.Position + axis * (_manipulatorFaceDeltaMeters * 0.5f);
                    }
                    else
                    {
                        var parentRotation = parentWorldRotations.TryGetValue(
                            (baseline.RegionHandle, baseline.ParentLocalId),
                            out var parent)
                            ? parent
                            : TryResolveWorldPose(
                                scene,
                                baseline.RegionHandle,
                                baseline.ParentLocalId,
                                out _,
                                out var resolvedParentRotation)
                                ? resolvedParentRotation
                                : Quaternion.Identity;
                        var parentLocalShift = Vector3.Transform(
                            axis,
                            Quaternion.Conjugate(parentRotation)) * (_manipulatorFaceDeltaMeters * 0.5f);
                        scaledPosition = baseline.Position + parentLocalShift;
                    }

                    scene.AddOrUpdate(
                        current with { Position = scaledPosition, Scale = scaledScale },
                        preserveGeometry: true);
                }
            }
            else if (_manipulatorStretchDrag)
            {
                foreach (var baseline in _manipulatorPreviewBaselines)
                {
                    if (scene.TryGetObject(baseline.Id, out var current) && current is not null)
                    {
                        if (baseline.ParentLocalId == 0)
                        {
                            WorldManipulatorMath.ScaleAboutCorner(
                                _manipulatorOppositeCornerSl,
                                baseline.Position,
                                baseline.Scale,
                                _manipulatorScaleFactor,
                                out var scaledPosition,
                                out var scaledScale);
                            scene.AddOrUpdate(
                                current with { Position = scaledPosition, Scale = scaledScale },
                                preserveGeometry: true);
                        }
                        else if (EditLinkedParts)
                        {
                            // Edit-linked stretch scales only the picked part about the same world
                            // corner; convert the resulting world offset back into its parent frame.
                            var hasParent = TryResolveWorldPose(
                                scene,
                                baseline.RegionHandle,
                                baseline.ParentLocalId,
                                out var parentPosition,
                                out var parentRotation);
                            var worldPosition = hasParent
                                ? parentPosition + Vector3.Transform(baseline.Position, parentRotation)
                                : baseline.Position;
                            WorldManipulatorMath.ScaleAboutCorner(
                                _manipulatorOppositeCornerSl,
                                worldPosition,
                                baseline.Scale,
                                _manipulatorScaleFactor,
                                out var scaledWorldPosition,
                                out var scaledScale);
                            var localPosition = hasParent
                                ? Vector3.Transform(
                                    scaledWorldPosition - parentPosition,
                                    Quaternion.Inverse(parentRotation))
                                : scaledWorldPosition;
                            scene.AddOrUpdate(
                                current with { Position = localPosition, Scale = scaledScale },
                                preserveGeometry: true);
                        }
                        else
                        {
                            // TryGetRenderTransform composes parent rotation/translation but not
                            // parent scale, so children would otherwise stay their old size. This
                            // mirrors LLManipScale::dragCorner: scale each child's linkset-local
                            // position and size; the root's far-corner move anchors the linkset.
                            scene.AddOrUpdate(
                                current with
                                {
                                    Position = baseline.Position * _manipulatorScaleFactor,
                                    Scale = baseline.Scale * _manipulatorScaleFactor,
                                },
                                preserveGeometry: true);
                        }
                    }
                }
            }
            else if (_manipulatorRotationDrag)
            {
                var delta = ManipulatorRotationDelta();
                foreach (var baseline in _manipulatorPreviewBaselines)
                {
                    // Children follow the root's rotated parent transform; rewriting their local
                    // transforms would apply the rotation twice. Edit-linked parts are the selection
                    // itself and must rotate in their parent frame instead.
                    if (baseline.ParentLocalId != 0)
                    {
                        if (EditLinkedParts == false)
                        {
                            continue;
                        }

                        if (scene.TryGetObject(baseline.Id, out var part) == false || part is null)
                        {
                            continue;
                        }

                        var hasParent = TryResolveWorldPose(
                            scene,
                            baseline.RegionHandle,
                            baseline.ParentLocalId,
                            out var parentPosition,
                            out var parentRotation);
                        var worldPosition = hasParent
                            ? parentPosition + Vector3.Transform(baseline.Position, parentRotation)
                            : baseline.Position;
                        WorldManipulatorMath.RotateAboutPivot(
                            worldPosition,
                            baseline.WorldRotation,
                            _manipulatorDragPivotStartSl,
                            delta,
                            out var rotatedWorldPosition,
                            out var rotatedWorldRotation);
                        var localPosition = hasParent
                            ? Vector3.Transform(
                                rotatedWorldPosition - parentPosition,
                                Quaternion.Inverse(parentRotation))
                            : rotatedWorldPosition;
                        var localRotation = hasParent
                            ? Quaternion.Multiply(Quaternion.Inverse(parentRotation), rotatedWorldRotation)
                            : rotatedWorldRotation;
                        scene.AddOrUpdate(
                            part with { Position = localPosition, Rotation = localRotation },
                            preserveGeometry: true);
                        continue;
                    }

                    if (scene.TryGetObject(baseline.Id, out var current) && current is not null)
                    {
                        WorldManipulatorMath.RotateAboutPivot(
                            baseline.Position,
                            baseline.Rotation,
                            _manipulatorDragPivotStartSl,
                            delta,
                            out var rotatedPosition,
                            out var rotatedRotation);
                        scene.AddOrUpdate(
                            current with { Position = rotatedPosition, Rotation = rotatedRotation },
                            preserveGeometry: true);
                    }
                }
            }
            else
            {
                var offset = SecondLifeCoordinates.ToSecondLifeDirection(_manipulatorDragDeltaRender);
                foreach (var baseline in _manipulatorPreviewBaselines)
                {
                    if (scene.TryGetObject(baseline.Id, out var current) == false || current is null)
                    {
                        continue;
                    }

                    if (baseline.ParentLocalId == 0)
                    {
                        // Translation of the root moves the whole linkset through parent composition.
                        scene.AddOrUpdate(
                            current with { Position = baseline.Position + offset },
                            preserveGeometry: true);
                    }
                    else if (EditLinkedParts)
                    {
                        // Edit-linked translation moves only the picked part; convert the world delta
                        // into its parent's frame so the part slides within the linkset.
                        var hasParent = TryResolveWorldPose(
                            scene,
                            baseline.RegionHandle,
                            baseline.ParentLocalId,
                            out _,
                            out var parentRotation);
                        var localOffset = hasParent
                            ? Vector3.Transform(offset, Quaternion.Inverse(parentRotation))
                            : offset;
                        scene.AddOrUpdate(
                            current with { Position = baseline.Position + localOffset },
                            preserveGeometry: true);
                    }
                }
            }

            _manipulatorPreviewActive = true;
        }

        private void RestoreManipulatorPreview()
        {
            if (Scene is not { } scene || _manipulatorPreviewActive == false)
            {
                return;
            }

            foreach (var baseline in _manipulatorPreviewBaselines)
            {
                if (scene.TryGetObject(baseline.Id, out var current) && current is not null)
                {
                    scene.AddOrUpdate(
                        current with
                        {
                            Position = baseline.Position,
                            Rotation = baseline.Rotation,
                            Scale = baseline.Scale,
                        },
                        preserveGeometry: true);
                }
            }

            _manipulatorPreviewActive = false;
        }

        /// <summary>Called by the shell after the transform batch succeeds or fails.</summary>
        public void SetManipulatorCommitResult(bool success, string? error)
        {
            _manipulatorAwaitingCommit = false;
            _lastManipulatorCommitError = success ? null : error;
            if (success == false)
            {
                RestoreManipulatorPreview();
            }
            else
            {
                // The preview position matches the committed transform; drop the rollback state.
                _manipulatorPreviewActive = false;
            }

            DiagnosticsHub.Record(
                "manipulator",
                IsRotateManipulator
                    ? (success ? "Rotate committed." : "Rotate rejected.")
                    : (success ? "Move committed." : "Move rejected."),
                new
                {
                    success,
                    error,
                });
            RequestNextFrameRendering();
        }
    }
}
