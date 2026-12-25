using System.Diagnostics;
using System.Numerics;
using Avalonia;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Build grid (BG1): LLSelectMgr's world/local/reference grid frames, LLManipTranslate's snap regime and the snap
    /// guides (ruler ticks and labels for arrow drags, the faded planar grid for plane drags, and the grid-axis
    /// guidelines). The guides are appended to the manipulator's own triangle batch, so they cost no extra draw call
    /// and are only built while the manipulator geometry is rebuilt (every frame of a drag, on change otherwise).
    /// </summary>
    public sealed partial class WorldViewport
    {
        // GridlineColor / GridlineShadowColor (skins/default/colors.xml:394-401).
        private static readonly Vector4 s_gridLineColor = new(1f, 1f, 1f, 1f);
        private static readonly Vector4 s_gridShadowColor = new(0f, 0f, 0f, 0.31f);

        // LLManip::sMaxTimesShowHelpText, sHelpTextVisibleTime and sHelpTextFadeTime (llmanip.cpp:60-63).
        private const int SnapHelpTextMaximumShows = 5;
        private const double SnapHelpTextVisibleSeconds = 2;
        private const double SnapHelpTextFadeSeconds = 2;

        public static readonly StyledProperty<float> GridResolutionProperty =
            AvaloniaProperty.Register<WorldViewport, float>(
                nameof(GridResolution),
                WorldBuildGrid.DefaultResolution,
                coerce: (_, value) => WorldBuildGrid.SanitizeResolution(value));

        public static readonly StyledProperty<bool> GridSubUnitProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(GridSubUnit));

        public static readonly StyledProperty<int> GridSubdivisionProperty =
            AvaloniaProperty.Register<WorldViewport, int>(
                nameof(GridSubdivision),
                WorldBuildGrid.DefaultSubdivision,
                coerce: (_, value) => Math.Clamp(value, 1, 32));

        public static readonly StyledProperty<float> GridOpacityProperty =
            AvaloniaProperty.Register<WorldViewport, float>(
                nameof(GridOpacity),
                WorldBuildGrid.DefaultOpacity,
                coerce: (_, value) => float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : WorldBuildGrid.DefaultOpacity);

        public static readonly StyledProperty<float> GridDrawSizeProperty =
            AvaloniaProperty.Register<WorldViewport, float>(
                nameof(GridDrawSize),
                WorldBuildGrid.DefaultDrawSize,
                coerce: (_, value) => float.IsFinite(value) ? Math.Clamp(value, 1f, 50f) : WorldBuildGrid.DefaultDrawSize);

        public static readonly StyledProperty<bool> StretchBothSidesProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(StretchBothSides));

        public static readonly StyledProperty<WorldGridMode> GridModeProperty =
            AvaloniaProperty.Register<WorldViewport, WorldGridMode>(nameof(GridMode));

        private readonly List<SnapGuideLabel> _snapGuideLabels = [];
        private WorldGridFrame _manipulatorGridFrame = WorldGridFrame.World(WorldBuildGrid.DefaultResolution);
        private WorldGridFrame? _gridReferenceFrame;
        private bool _snapInRegime;
        private int _snapOffsetAxisIndex = -1;
        private float _snapOffsetMeters;
        private float _snapSubdivisions = 1f;
        private long _snapHelpTextStartedAt;
        private static int s_snapHelpTextShows;

        /// <summary>GridResolution: the world grid's unit in metres (0.01-5, default 0.5).</summary>
        public float GridResolution
        {
            get => GetValue(GridResolutionProperty);
            set => SetValue(GridResolutionProperty, value);
        }

        /// <summary>GridSubUnit: snap to <see cref="GridSubdivision"/> sub-units of the grid unit.</summary>
        public bool GridSubUnit
        {
            get => GetValue(GridSubUnitProperty);
            set => SetValue(GridSubUnitProperty, value);
        }

        /// <summary>GridSubdivision: the finest sub-unit division (default 32).</summary>
        public int GridSubdivision
        {
            get => GetValue(GridSubdivisionProperty);
            set => SetValue(GridSubdivisionProperty, value);
        }

        /// <summary>ScaleUniform: a stretch holds the middle of the selection instead of the other side.</summary>
        public bool StretchBothSides
        {
            get => GetValue(StretchBothSidesProperty);
            set => SetValue(StretchBothSidesProperty, value);
        }

        /// <summary>GridOpacity: alpha of the ruler, ticks and planar grid (default 0.7).</summary>
        public float GridOpacity
        {
            get => GetValue(GridOpacityProperty);
            set => SetValue(GridOpacityProperty, value);
        }

        /// <summary>GridDrawSize: the planar grid's radius in metres (1-50, default 12).</summary>
        public float GridDrawSize
        {
            get => GetValue(GridDrawSizeProperty);
            set => SetValue(GridDrawSizeProperty, value);
        }

        /// <summary>GridMode: world, local (selection box) or reference (objects chosen for the grid).</summary>
        public WorldGridMode GridMode
        {
            get => GetValue(GridModeProperty);
            set => SetValue(GridModeProperty, value);
        }

        /// <summary>The grid frame the move tool uses now (held fixed for the length of a drag).</summary>
        public WorldGridFrame ManipulatorGridFrame => _manipulatorGridFrame;

        public WorldGridFrame? GridReferenceFrame => _gridReferenceFrame;

        public bool SnapInRegime => _snapInRegime;

        public float SnapSubdivisions => _snapSubdivisions;

        public int SnapGuideLabelCount => _snapGuideLabels.Count;

        /// <summary>The ruler labels built for the current frame, for diagnostics.</summary>
        public IReadOnlyList<string> SnapGuideLabelTexts => _snapGuideLabels.ConvertAll(label => label.Text);

        /// <summary>
        /// Tools.UseSelectionForGrid: the selection's bounds become the reference grid and the mode switches to
        /// reference (llviewermenu.cpp:9124-9141). The official keeps the objects and re-reads their extents every
        /// frame; we keep the frame the box had when it was chosen, since a reference object rarely moves while it
        /// is the grid.
        /// </summary>
        public bool UseSelectionForGrid()
        {
            if (_selectionRoots.Count == 0 || _manipulatorBoxHalfExtentsSl == Vector3.Zero)
            {
                return false;
            }

            _gridReferenceFrame = new WorldGridFrame(
                _manipulatorBoundsCenterSl,
                _manipulatorBoxRotationSl,
                Vector3.Max(_manipulatorBoxHalfExtentsSl, new Vector3(0.001f)));
            GridMode = WorldGridMode.Reference;
            RequestNextFrameRendering();
            return true;
        }

        /// <summary>
        /// LLSelectMgr::getGrid for a world selection: reference objects' box, the saved selection box (local) or the
        /// region-origin GridResolution cube (world, and reference with no objects chosen).
        /// </summary>
        private WorldGridFrame ComputeManipulatorGridFrame()
        {
            switch (GridMode)
            {
                case WorldGridMode.Local when _manipulatorBoxHalfExtentsSl != Vector3.Zero:
                    return new WorldGridFrame(
                        _manipulatorBoundsCenterSl,
                        _manipulatorBoxRotationSl,
                        Vector3.Max(_manipulatorBoxHalfExtentsSl, new Vector3(0.001f)));
                case WorldGridMode.Reference when _gridReferenceFrame is { } reference:
                    return reference;
                case WorldGridMode.Reference:
                case WorldGridMode.World:
                    if (_manipulatorHud)
                    {
                        return HudWorldGridFrame();
                    }

                    // SELECT_TYPE_ATTACHMENT: a worn selection's world grid is its attachment point's posed frame
                    // at GridResolution (LLSelectMgr::getGrid, llselectmgr.cpp:1462-1471).
                    return _manipulatorAnchorAttachmentFrame is { } point
                        ? new WorldGridFrame(point.Position, point.Rotation, new Vector3(GridResolution))
                        : WorldGridFrame.World(GridResolution);
                default:
                    return WorldGridFrame.World(GridResolution);
            }
        }

        /// <summary>Called once the selection box is known; a drag keeps the frame it started with.</summary>
        private void UpdateManipulatorGridFrame()
        {
            if (_manipulatorDragActive == false)
            {
                _manipulatorGridFrame = ComputeManipulatorGridFrame();
            }
        }

        /// <summary>
        /// The move arrows and the rotate rings follow the grid rotation (LLManipRotate::getConstraintAxis multiplies
        /// by the grid rotation, llmaniprotate.cpp:1350-1362); stretch keeps the selection box frame.
        /// </summary>
        private Vector3 ManipulatorAxisRender(int index)
        {
            return IsStretchManipulator
                ? WorldManipulatorMath.AxisDirection(index)
                : SecondLifeCoordinates.ToRenderDirection(_manipulatorGridFrame.Axis(index));
        }

        /// <summary>The rotate ring basis for one grid axis, with u x v = the axis (as AxisRingBasis in world frame).</summary>
        private (Vector3 U, Vector3 V) ManipulatorRingBasisRender(int axisIndex) =>
            (SecondLifeCoordinates.ToRenderDirection(_manipulatorGridFrame.Axis((axisIndex + 1) % 3)),
             SecondLifeCoordinates.ToRenderDirection(_manipulatorGridFrame.Axis((axisIndex + 2) % 3)));

        /// <summary>Plane handle basis in grid axes: 0 = YZ, 1 = XZ, 2 = XY with u x v = normal.</summary>
        private (Vector3 U, Vector3 V, Vector3 Normal) ManipulatorPlaneAxesRender(int planeIndex)
        {
            var (u, v, n) = PlaneAxisIndices(planeIndex);
            return (ManipulatorAxisRender(u), ManipulatorAxisRender(v), ManipulatorAxisRender(n));
        }

        private static (int U, int V, int Normal) PlaneAxisIndices(int planeIndex) => planeIndex switch
        {
            0 => (1, 2, 0),
            1 => (2, 0, 1),
            2 => (0, 1, 2),
            _ => throw new ArgumentOutOfRangeException(nameof(planeIndex)),
        };

        /// <summary>
        /// The ruler's offset axis and distance for the current arrow drag (llmaniptranslate.cpp:1158-1248), shared
        /// by the snap test and the guide pass.
        /// </summary>
        private void UpdateSnapGuideFrame(Vector3 eyeRender, float viewportHeight)
        {
            if (_manipulatorDragAxis < 0)
            {
                _snapOffsetAxisIndex = -1;
                return;
            }

            var startRender = SecondLifeCoordinates.ToRenderPosition(_manipulatorDragPivotStartSl);
            var view = startRender - eyeRender;
            var range = view.Length();
            var viewSl = range > 0.0001f ? SecondLifeCoordinates.ToSecondLifeDirection(view / range) : Vector3.UnitX;
            var viewGrid = Vector3.Transform(viewSl, Quaternion.Conjugate(_manipulatorGridFrame.Rotation));
            _snapOffsetAxisIndex = WorldBuildGrid.SnapOffsetAxisIndex(_manipulatorDragAxis, viewGrid);
            _snapOffsetMeters = ManipulatorSnapOffsetMeters(range, viewportHeight);
        }

        /// <summary>
        /// LLManipTranslate::handleHover's arrow snap (llmaniptranslate.cpp:540-570): only while the cursor is moved
        /// off the arrow past the ruler does the selection snap, landing on the grid line nearest the cursor.
        /// </summary>
        private Vector3 SnapAxisDragDelta(
            Vector3 rayOrigin,
            Vector3 rayDirection,
            Vector3 axisRender,
            Vector3 unsnappedDelta,
            Vector3 eyeRender,
            float viewportHeight)
        {
            _snapInRegime = false;
            if (ManipulatorSnapEnabled == false || _manipulatorDragAxis < 0)
            {
                return unsnappedDelta;
            }

            UpdateSnapGuideFrame(eyeRender, viewportHeight);
            if (_snapOffsetAxisIndex < 0)
            {
                return unsnappedDelta;
            }

            var offsetAxis = SecondLifeCoordinates.ToRenderDirection(_manipulatorGridFrame.Axis(_snapOffsetAxisIndex));
            var normal = Vector3.Cross(offsetAxis, axisRender);
            if (normal.LengthSquared() < 1e-8f
                || WorldManipulatorMath.TryIntersectPlane(
                    rayOrigin,
                    rayDirection,
                    _manipulatorPivotRender,
                    Vector3.Normalize(normal),
                    out var cursorOnSnapLine) == false)
            {
                return unsnappedDelta;
            }

            if (MathF.Abs(Vector3.Dot(cursorOnSnapLine - _manipulatorPivotRender, offsetAxis)) <= _snapOffsetMeters)
            {
                return unsnappedDelta;
            }

            _snapInRegime = true;
            var frame = _manipulatorGridFrame;
            var axisSl = frame.Axis(_manipulatorDragAxis);
            var gridScale = frame.ScaleOf(_manipulatorDragAxis);
            var eyeSl = SecondLifeCoordinates.ToSecondLifePosition(eyeRender);
            _snapSubdivisions = WorldBuildGrid.SubdivisionLevel(
                _manipulatorPivotSl,
                eyeSl,
                axisSl,
                gridScale,
                ManipulatorPixelMeterRatio(viewportHeight),
                WorldBuildGrid.MaxSubdivisionLevel(GridSubUnit, GridSubdivision));
            var cursorSl = SecondLifeCoordinates.ToSecondLifePosition(cursorOnSnapLine);
            var cursorDistance = WorldBuildGrid.SnapAxisDistance(
                Vector3.Dot(cursorSl - frame.Origin, axisSl),
                gridScale,
                _snapSubdivisions);
            var startDistance = Vector3.Dot(_manipulatorDragPivotStartSl - frame.Origin, axisSl);
            return axisRender * (cursorDistance - startDistance);
        }

        /// <summary>
        /// The planar snap (llmaniptranslate.cpp:572-634): the selection position the cursor asks for is snapped to
        /// the grid in the plane's two grid axes, at the subdivision the camera can resolve along the view.
        /// </summary>
        private Vector3 SnapPlaneDragDelta(Vector3 planeDelta, Vector3 eyeRender, float viewportHeight)
        {
            _snapInRegime = false;
            if (ManipulatorSnapEnabled == false || _manipulatorDragPlane < 0)
            {
                return planeDelta;
            }

            var frame = _manipulatorGridFrame;
            var (a, b, n) = PlaneAxisIndices(_manipulatorDragPlane);
            var eyeSl = SecondLifeCoordinates.ToSecondLifePosition(eyeRender);
            var view = _manipulatorPivotSl - eyeSl;
            var normalSl = frame.Axis(n);
            var projected = view - Vector3.Dot(view, normalSl) * normalSl;
            if (projected.LengthSquared() < 1e-8f)
            {
                projected = frame.Axis(a);
            }

            projected = Vector3.Normalize(projected);
            var weighted = Vector3.Abs(Vector3.Transform(projected, Quaternion.Conjugate(frame.Rotation)) * frame.Scale);
            var maxGridScale = weighted.X > weighted.Y && weighted.X > weighted.Z
                ? frame.Scale.X
                : weighted.Y > weighted.Z ? frame.Scale.Y : frame.Scale.Z;
            _snapSubdivisions = WorldBuildGrid.SubdivisionLevel(
                _manipulatorPivotSl,
                eyeSl,
                projected,
                maxGridScale,
                ManipulatorPixelMeterRatio(viewportHeight),
                WorldBuildGrid.MaxSubdivisionLevel(GridSubUnit, GridSubdivision));

            var candidateSl = _manipulatorDragPivotStartSl + SecondLifeCoordinates.ToSecondLifeDirection(planeDelta);
            var grid = frame.ToGrid(candidateSl);
            grid = SetComponent(grid, a, WorldBuildGrid.SnapPlaneCoordinate(Component(grid, a), frame.ScaleOf(a) / _snapSubdivisions));
            grid = SetComponent(grid, b, WorldBuildGrid.SnapPlaneCoordinate(Component(grid, b), frame.ScaleOf(b) / _snapSubdivisions));
            _snapInRegime = true;
            return SecondLifeCoordinates.ToRenderDirection(frame.FromGrid(grid) - _manipulatorDragPivotStartSl);
        }

        private static float Component(Vector3 value, int index) => index switch
        {
            0 => value.X,
            1 => value.Y,
            _ => value.Z,
        };

        private static Vector3 SetComponent(Vector3 value, int index, float component)
        {
            switch (index)
            {
                case 0:
                    value.X = component;
                    break;
                case 1:
                    value.Y = component;
                    break;
                default:
                    value.Z = component;
                    break;
            }

            return value;
        }

        /// <summary>Starts the official "Move mouse cursor over ruler" hint for the first few snapping drags.</summary>
        private void BeginSnapHelpText(bool stretch = false)
        {
            _snapInRegime = false;
            _snapHelpTextStartedAt = 0;
            if (ManipulatorSnapEnabled && (_manipulatorDragAxis >= 0 || stretch) && s_snapHelpTextShows < SnapHelpTextMaximumShows)
            {
                _snapHelpTextStartedAt = Stopwatch.GetTimestamp();
                s_snapHelpTextShows++;
            }
        }

        /// <summary>
        /// Appends the build-grid guides to the move tool's batch: the three grid-axis guidelines through the pivot
        /// (LLManip::renderGuidelines), then, while dragging with snapping on, the arrow ruler or the planar grid.
        /// </summary>
        private void AppendBuildGridGuides(float viewportHeight, Vector3 eyeRender)
        {
            _snapGuideLabels.Clear();
            var range = Vector3.Distance(eyeRender, _manipulatorPivotRender);
            if (range < 0.0001f)
            {
                return;
            }

            var pixel = ManipulatorScreenMeters(range, viewportHeight, 1f, _currentFieldOfView);
            // renderGuidelines: region-width lines along each grid axis at LINE_ALPHA, 1.5 px wide.
            for (var index = 0; index < 3; index++)
            {
                var axis = ManipulatorAxisRender(index);
                var color = s_manipulatorAxisColors[index];
                color.W = WorldBuildGrid.GuidelineAlpha;
                AddGuideLine(
                    _manipulatorPivotRender - axis * 256f,
                    _manipulatorPivotRender + axis * 256f,
                    color,
                    color,
                    pixel * 0.75f,
                    eyeRender);
            }

            if (_manipulatorDragActive == false || ManipulatorSnapEnabled == false || GridOpacity <= 0f)
            {
                return;
            }

            if (_manipulatorDragAxis >= 0)
            {
                AppendSnapRuler(viewportHeight, eyeRender, range, pixel);
            }
            else if (_manipulatorDragPlane >= 0)
            {
                AppendPlanarGrid(eyeRender, pixel);
            }
        }

        /// <summary>LLManipTranslate::renderSnapGuides for an arrow (llmaniptranslate.cpp:1124-1458).</summary>
        private void AppendSnapRuler(float viewportHeight, Vector3 eyeRender, float range, float pixel)
        {
            UpdateSnapGuideFrame(eyeRender, viewportHeight);
            if (_snapOffsetAxisIndex < 0)
            {
                return;
            }

            var frame = _manipulatorGridFrame;
            var axis = ManipulatorAxisRender(_manipulatorDragAxis);
            var offsetAxis = SecondLifeCoordinates.ToRenderDirection(frame.Axis(_snapOffsetAxisIndex));
            var offset = _snapOffsetMeters;
            var center = _manipulatorPivotRender;
            var originRender = SecondLifeCoordinates.ToRenderPosition(frame.Origin);
            var minGridScale = frame.ScaleOf(_manipulatorDragAxis);
            var maxSubdivisions = WorldBuildGrid.MaxSubdivisionLevel(GridSubUnit, GridSubdivision);
            var pixelMeterRatio = ManipulatorPixelMeterRatio(viewportHeight);
            var guideSize = WorldBuildGrid.GuideSizeMeters(range, viewportHeight, pixelMeterRatio);
            WorldBuildGrid.RulerLayout(
                center,
                originRender,
                axis,
                minGridScale,
                maxSubdivisions,
                guideSize,
                out var smallest,
                out var offsetNearest,
                out var subdivisionOffset,
                out var ticksPerSide);

            var opacity = GridOpacity;
            var line = s_gridLineColor with { W = s_gridLineColor.W * opacity };
            var faded = line with { W = line.W * 0.2f };
            var halfWidth = pixel * 0.5f;

            // The two rulers either side of the arrow, fading toward their ends.
            var outerA = center + offsetAxis * offset + axis * (guideSize * 0.5f + offsetNearest);
            var outerB = center + offsetAxis * offset - axis * (guideSize * 0.5f + offsetNearest);
            AddShadowedGuideLine(outerA, (outerA + outerB) * 0.5f, faded, line, halfWidth, eyeRender, opacity);
            AddShadowedGuideLine((outerA + outerB) * 0.5f, outerB, line, faded, halfWidth, eyeRender, opacity);
            var innerA = center - offsetAxis * offset + axis * (guideSize * 0.5f);
            var innerB = center - offsetAxis * offset - axis * (guideSize * 0.5f);
            AddShadowedGuideLine(innerA, (innerA + innerB) * 0.5f, faded, line, halfWidth, eyeRender, opacity);
            AddShadowedGuideLine((innerA + innerB) * 0.5f, innerB, line, faded, halfWidth, eyeRender, opacity);

            for (var i = -ticksPerSide; i <= ticksPerSide; i++)
            {
                var along = axis * (smallest * i - offsetNearest);
                var tickScale = WorldBuildGrid.TickScale(i, subdivisionOffset, maxSubdivisions);
                var startA = center + along + offsetAxis * offset;
                AddShadowedGuideLine(startA, startA + offsetAxis * (offset * tickScale), line, line, halfWidth, eyeRender, opacity);
                var startB = center + along - offsetAxis * offset;
                AddShadowedGuideLine(startB, startB - offsetAxis * (offset * tickScale), line, line, halfWidth, eyeRender, opacity);
            }

            if (_snapInRegime)
            {
                // The snap line across the selection with an arrow head at each ruler.
                var lineStart = center - offsetAxis * offset;
                var lineEnd = center + offsetAxis * offset;
                AddShadowedGuideLine(lineStart, lineEnd, line, line, halfWidth, eyeRender, opacity);
                var cone = _manipulatorArrowLengthMeters / 4f * WorldBuildGrid.SnapArrowScale;
                AddManipulatorTriangle(lineStart - offsetAxis * cone, lineStart + axis * cone, lineStart - axis * cone, line);
                AddManipulatorTriangle(lineEnd + offsetAxis * cone, lineEnd + axis * cone, lineEnd - axis * cone, line);
            }

            AppendRulerLabels(
                eyeRender,
                center,
                axis,
                offsetAxis,
                offset,
                smallest,
                offsetNearest,
                ticksPerSide,
                minGridScale,
                maxSubdivisions,
                pixelMeterRatio,
                opacity);
        }

        /// <summary>The ruler's tick values (llmaniptranslate.cpp:1373-1434) as screen-facing labels.</summary>
        private void AppendRulerLabels(
            Vector3 eyeRender,
            Vector3 center,
            Vector3 axis,
            Vector3 offsetAxis,
            float offset,
            float smallest,
            float offsetNearest,
            int ticksPerSide,
            float minGridScale,
            float maxSubdivisions,
            float pixelMeterRatio,
            float opacity)
        {
            if (smallest <= 0f || ManipulatorCameraPose() is not { } pose)
            {
                return;
            }

            var forward = pose.Focus - pose.Eye;
            forward = forward.LengthSquared() > 1e-8f ? Vector3.Normalize(forward) : Vector3.UnitX;
            var upSl = Vector3.UnitZ - Vector3.Dot(Vector3.UnitZ, forward) * forward;
            upSl = upSl.LengthSquared() > 1e-8f ? Vector3.Normalize(upSl) : Vector3.UnitY;
            var leftSl = Vector3.Cross(upSl, forward);
            var axisSl = SecondLifeCoordinates.ToSecondLifeDirection(axis);
            var screenAxis = new Vector2(MathF.Abs(Vector3.Dot(axisSl, leftSl)), MathF.Abs(Vector3.Dot(axisSl, upSl)));
            screenAxis = screenAxis.LengthSquared() > 1e-8f ? Vector2.Normalize(screenAxis) : Vector2.UnitX;
            var labelSpacing = Math.Max(1, (int)MathF.Round(Vector2.Dot(screenAxis, WorldBuildGrid.TickLabelSpacing)));
            var offsetSign = Vector3.Dot(SecondLifeCoordinates.ToSecondLifeDirection(offsetAxis), upSl) > 0f ? 1f : -1f;
            var frame = _manipulatorGridFrame;
            var originRender = SecondLifeCoordinates.ToRenderPosition(frame.Origin);
            var distance = Vector3.Dot(center - originRender, axis);
            var labelOffset = (int)MathF.Round(((distance - offsetNearest) % (minGridScale * 32f)) / smallest);
            var snappedTick = (int)MathF.Round(offsetNearest / smallest);
            var eyeSl = SecondLifeCoordinates.ToSecondLifePosition(eyeRender);
            var worldMode = GridMode == WorldGridMode.World || (GridMode == WorldGridMode.Reference && _gridReferenceFrame is null);
            for (var i = -ticksPerSide; i <= ticksPerSide; i++)
            {
                var tickRender = center + axis * (smallest * i - offsetNearest);
                var tickSl = SecondLifeCoordinates.ToSecondLifePosition(tickRender);
                var labelLevel = WorldBuildGrid.SubdivisionLevel(tickSl, eyeSl, axisSl, minGridScale, pixelMeterRatio, maxSubdivisions, labelSpacing);
                if ((i + labelOffset) % (maxSubdivisions / labelLevel) != 0f)
                {
                    continue;
                }

                var tickScale = WorldBuildGrid.TickScale(i, labelOffset, maxSubdivisions);
                var anchor = tickRender + offsetAxis * (offsetSign * offset * (1f + tickScale));
                var along = Component(frame.ToGrid(tickSl), _manipulatorDragAxis);
                var value = 0.5f * along / minGridScale;
                var text = worldMode
                    ? WorldBuildGrid.FormatTickValue(value * 2f * minGridScale, "m")
                    : WorldBuildGrid.FormatTickValue(value, "x");
                var highlight = i - snappedTick == 0 && _snapInRegime ? 1f : 0.8f;
                // Alpha is quantized so the rasterized label textures (keyed by text and colour) are reused.
                var alpha = MathF.Round(opacity * (1f - 0.5f * MathF.Abs(i) / ticksPerSide) * 10f) / 10f;
                _snapGuideLabels.Add(new SnapGuideLabel(anchor, text, new Vector4(highlight, highlight, highlight, alpha)));
            }

            if (_snapHelpTextStartedAt != 0)
            {
                var seconds = Stopwatch.GetElapsedTime(_snapHelpTextStartedAt).TotalSeconds;
                var helpAlpha = seconds <= SnapHelpTextVisibleSeconds
                    ? opacity
                    : opacity * (float)Math.Max(0, 1 - (seconds - SnapHelpTextVisibleSeconds) / SnapHelpTextFadeSeconds);
                if (helpAlpha > 0.01f)
                {
                    var start = SecondLifeCoordinates.ToRenderPosition(_manipulatorDragPivotStartSl);
                    var helpAnchor = start + offsetAxis * (offsetSign * offset * 3f);
                    var helpColor = new Vector4(1f, 1f, 1f, helpAlpha);
                    _snapGuideLabels.Add(new SnapGuideLabel(helpAnchor, "Move mouse cursor over ruler", helpColor));
                    var upRender = SecondLifeCoordinates.ToRenderDirection(upSl);
                    _snapGuideLabels.Add(new SnapGuideLabel(helpAnchor - upRender * (offset * 0.2f), "to snap to grid", helpColor));
                    RequestNextFrameRendering();
                }
                else
                {
                    _snapHelpTextStartedAt = 0;
                }
            }
        }

        /// <summary>
        /// The planar snapping grid (llmaniptranslate.cpp:1459-1590): grid lines on the dragged plane through the
        /// selection, aligned to the grid origin and faded to nothing at GridDrawSize metres.
        /// </summary>
        private void AppendPlanarGrid(Vector3 eyeRender, float pixel)
        {
            var frame = _manipulatorGridFrame;
            var (a, b, _) = PlaneAxisIndices(_manipulatorDragPlane);
            // renderGrid's u runs along the lower grid axis.
            if (a > b)
            {
                (a, b) = (b, a);
            }

            var axisA = ManipulatorAxisRender(a);
            var axisB = ManipulatorAxisRender(b);
            var center = _manipulatorPivotRender;
            var gridCenter = frame.ToGrid(_manipulatorPivotSl);
            var size = GridDrawSize;
            var (spacingA, spacingB) = WorldBuildGrid.PlanarGridSpacing(frame.ScaleOf(a), frame.ScaleOf(b), size);
            var opacity = GridOpacity;
            var halfWidth = pixel * 0.5f;
            AppendPlanarGridLines(center, axisA, axisB, Component(gridCenter, a), spacingA, size, opacity, halfWidth, eyeRender, false);
            AppendPlanarGridLines(center, axisB, axisA, Component(gridCenter, b), spacingB, size, opacity, halfWidth, eyeRender, true);
        }

        private void AppendPlanarGridLines(
            Vector3 center,
            Vector3 acrossAxis,
            Vector3 alongAxis,
            float gridCoordinate,
            float spacing,
            float size,
            float opacity,
            float halfWidth,
            Vector3 eyeRender,
            bool swapped)
        {
            const int SegmentsPerSide = 6;
            var remainder = gridCoordinate % spacing;
            if (remainder < 0f)
            {
                remainder += spacing;
            }

            var first = (int)MathF.Ceiling((-size + remainder) / spacing);
            var last = (int)MathF.Floor((size + remainder) / spacing);
            var segment = size / SegmentsPerSide;
            for (var k = first; k <= last; k++)
            {
                var across = k * spacing - remainder;
                for (var s = -SegmentsPerSide; s < SegmentsPerSide; s++)
                {
                    var along0 = s * segment;
                    var along1 = along0 + segment;
                    var fade0 = swapped
                        ? WorldBuildGrid.PlanarGridFade(along0, across, size)
                        : WorldBuildGrid.PlanarGridFade(across, along0, size);
                    var fade1 = swapped
                        ? WorldBuildGrid.PlanarGridFade(along1, across, size)
                        : WorldBuildGrid.PlanarGridFade(across, along1, size);
                    if (fade0 <= 0.01f && fade1 <= 0.01f)
                    {
                        continue;
                    }

                    var p0 = center + acrossAxis * across + alongAxis * along0;
                    var p1 = center + acrossAxis * across + alongAxis * along1;
                    AddGuideLine(
                        p0,
                        p1,
                        s_gridLineColor with { W = opacity * fade0 },
                        s_gridLineColor with { W = opacity * fade1 },
                        halfWidth,
                        eyeRender);
                }
            }
        }

        /// <summary>The official shadow pass (2 px GridlineShadowColor) under a 1 px visible line.</summary>
        private void AddShadowedGuideLine(Vector3 a, Vector3 b, Vector4 colorA, Vector4 colorB, float halfWidth, Vector3 eyeRender, float opacity)
        {
            var shadowA = s_gridShadowColor with { W = s_gridShadowColor.W * opacity * MathF.Min(1f, colorA.W / MathF.Max(opacity, 0.001f)) };
            var shadowB = s_gridShadowColor with { W = s_gridShadowColor.W * opacity * MathF.Min(1f, colorB.W / MathF.Max(opacity, 0.001f)) };
            AddGuideLine(a, b, shadowA, shadowB, halfWidth * 2f, eyeRender);
            AddGuideLine(a, b, colorA, colorB, halfWidth, eyeRender);
        }

        /// <summary>A camera-facing quad standing in for a GL line (core profiles have no wide lines).</summary>
        private void AddGuideLine(Vector3 a, Vector3 b, Vector4 colorA, Vector4 colorB, float halfWidth, Vector3 eyeRender)
        {
            var direction = b - a;
            var side = Vector3.Cross(direction, eyeRender - (a + b) * 0.5f);
            if (side.LengthSquared() < 1e-12f)
            {
                return;
            }

            side = Vector3.Normalize(side) * halfWidth;
            AddManipulatorVertex(a - side, colorA);
            AddManipulatorVertex(a + side, colorA);
            AddManipulatorVertex(b + side, colorB);
            AddManipulatorVertex(a - side, colorA);
            AddManipulatorVertex(b + side, colorB);
            AddManipulatorVertex(b - side, colorB);
        }

        /// <summary>Adds the ruler labels to the name-tag batch; like the official HUD text they ignore depth.</summary>
        private void CollectSnapGuideLabels(
            OpenGlApi api,
            Vector3 cameraRender,
            Matrix4x4 viewProjection,
            int pixelWidth,
            int pixelHeight,
            float pixelScale,
            long now,
            List<NameTagDrawItem> items)
        {
            foreach (var label in _snapGuideLabels)
            {
                if (WorldAvatarNameTagLayout.TryProjectToScreen(
                        label.AnchorRender,
                        viewProjection,
                        pixelWidth,
                        pixelHeight,
                        out var screen,
                        out var windowDepth) == false)
                {
                    continue;
                }

                var color = label.Color;
                var colorKey = (PackColorByte(color.X) << 24)
                    | (PackColorByte(color.Y) << 16)
                    | (PackColorByte(color.Z) << 8)
                    | PackColorByte(color.W);
                if (GetOrCreateHoverTextTexture(api, label.Text, color, colorKey, pixelScale, now) is not { } texture)
                {
                    continue;
                }

                var height = (float)Math.Max(1, texture.Height);
                var width = height * texture.Width / Math.Max(1, texture.Height);
                if (screen.X + width * 0.5f < 0 || screen.X - width * 0.5f > pixelWidth || screen.Y - height > pixelHeight)
                {
                    continue;
                }

                items.Add(new NameTagDrawItem(
                    Guid.Empty,
                    texture.Handle,
                    screen.X - width * 0.5f,
                    screen.Y - height * 0.5f,
                    width,
                    height,
                    1f,
                    Vector3.Distance(label.AnchorRender, cameraRender),
                    windowDepth,
                    false));
            }
        }

        /// <summary>Diagnostics snapshot of the grid frame, snap regime and the guides in the current batch.</summary>
        public object DescribeBuildGrid()
        {
            var frame = _manipulatorGridFrame;
            return new
            {
                mode = GridMode.ToString(),
                resolution = GridResolution,
                subUnit = GridSubUnit,
                subdivision = GridSubdivision,
                opacity = GridOpacity,
                drawSize = GridDrawSize,
                snapEnabled = ManipulatorSnapEnabled,
                frame = new
                {
                    origin = new[] { frame.Origin.X, frame.Origin.Y, frame.Origin.Z },
                    rotation = new[] { frame.Rotation.X, frame.Rotation.Y, frame.Rotation.Z, frame.Rotation.W },
                    scale = new[] { frame.Scale.X, frame.Scale.Y, frame.Scale.Z },
                },
                reference = _gridReferenceFrame is { } reference
                    ? new { origin = new[] { reference.Origin.X, reference.Origin.Y, reference.Origin.Z }, scale = new[] { reference.Scale.X, reference.Scale.Y, reference.Scale.Z } }
                    : null,
                dragActive = _manipulatorDragActive,
                dragAxis = _manipulatorDragAxis,
                dragPlane = _manipulatorDragPlane,
                dragDelta = new[] { _manipulatorDragDeltaRender.X, -_manipulatorDragDeltaRender.Z, _manipulatorDragDeltaRender.Y },
                pivot = new[] { _manipulatorPivotSl.X, _manipulatorPivotSl.Y, _manipulatorPivotSl.Z },
                snapInRegime = _snapInRegime,
                rotateSnapRegime = _rotateSnapRegime,
                rotateEdgeOn = _manipulatorRotationDrag && _rotateEdgeOn,
                rotateSnapPlane = _rotateSnapPlane,
                stretchSnapRegime = _stretchSnapRegime,
                stretchSnappedMeters = _stretchSnappedDistance,
                stretchUnits = _stretchGuidesValid ? new[] { _stretchGuides.Unit1, _stretchGuides.Unit2 } : null,
                stretchOffsetMeters = _stretchSnapOffset,
                anchorAttachmentFrame = _manipulatorAnchorAttachmentFrame is { } point
                    ? new
                    {
                        position = new[] { point.Position.X, point.Position.Y, point.Position.Z },
                        rotation = new[] { point.Rotation.X, point.Rotation.Y, point.Rotation.Z, point.Rotation.W },
                    }
                    : null,
                gridOrigin = new[] { _manipulatorGridFrame.Origin.X, _manipulatorGridFrame.Origin.Y, _manipulatorGridFrame.Origin.Z },
                rotateDegrees = _manipulatorRotationDrag ? ManipulatorRotationDegrees() : 0f,
                ringRadiusMeters = _manipulatorRingRadiusMeters,
                snapSubdivisions = _snapSubdivisions,
                snapOffsetAxis = _snapOffsetAxisIndex,
                snapOffsetMeters = _snapOffsetMeters,
                manipulatorVertices = _manipulatorVertexCount,
                labels = _snapGuideLabels.Take(16).Select(label => label.Text).ToArray(),
                labelCount = _snapGuideLabels.Count,
            };
        }

        private bool RotateGridRelative() =>
            (GridMode == WorldGridMode.Reference && _gridReferenceFrame is not null) || ManipulatorAnchorIsAttachment();

        private bool ManipulatorAnchorIsAttachment() =>
            _selectionRoots.TryGetValue(_manipulatorDragAnchorId, out var anchor) && anchor.AttachmentPoint != 0;

        /// <summary>
        /// dragConstrained's snap test: with snapping on and the ring not edge-on, a cursor outside the guide ring snaps
        /// the object axis nearest the press to absolute 5.625 degree steps.
        /// </summary>
        private void UpdateRotateSnap(Vector3 cursorFromCenterSl)
        {
            _rotateSnapRegime = false;
            if (ManipulatorSnapEnabled == false || _manipulatorDragAxis < 0)
            {
                return;
            }

            var axisSl = _manipulatorRotationAxisSl;
            var toCamera = SecondLifeCoordinates.ToSecondLifeDirection(CameraEyeRender() - _manipulatorPivotRender);
            if (toCamera.LengthSquared() < 1e-10f || WorldRotateSnap.IsEdgeOn(axisSl, Vector3.Normalize(toCamera)))
            {
                return;
            }

            var onPlane = cursorFromCenterSl - Vector3.Dot(cursorFromCenterSl, axisSl) * axisSl;
            if (WorldRotateSnap.InSnapRegime(onPlane, _manipulatorRingRadiusMeters) == false)
            {
                return;
            }

            _rotateSnapAngle = SnappedRotateAngle(onPlane);
            _rotateSnapRegime = true;
        }

        private float SnappedRotateAngle(Vector3 cursorOnPlaneSl)
        {
            var axisSl = _manipulatorRotationAxisSl;
            var snapAxis = WorldRotateSnap.SnapAxis(axisSl, _manipulatorGridFrame.Rotation, RotateGridRelative(), out _);
            var objectAxis = WorldRotateSnap.ObjectAxisClosestTo(_manipulatorRotationPressDirectionSl, _manipulatorRotationAnchorBaseline);
            return WorldRotateSnap.SnappedRotation(cursorOnPlaneSl, axisSl, snapAxis, objectAxis);
        }

        /// <summary>
        /// dragConstrained's edge-on branch: snap against the two planes either side of the ring, otherwise turn by the
        /// cursor's travel along "up from axis" on the camera-facing plane.
        /// </summary>
        private void UpdateEdgeOnRotation(Vector3 rayOriginRender, Vector3 rayDirectionRender, Vector3 currentRender)
        {
            _rotateSnapRegime = false;
            _rotateSnapPlane = 0;
            var axisSl = _manipulatorRotationAxisSl;
            var eyeRender = CameraEyeRender();
            var toCamera = SecondLifeCoordinates.ToSecondLifeDirection(eyeRender - _manipulatorPivotRender);
            if (toCamera.LengthSquared() < 1e-10f)
            {
                return;
            }

            toCamera = Vector3.Normalize(toCamera);
            if (ManipulatorSnapEnabled
                && WorldRotateSnap.TryEdgeOnSnapCursor(
                    SecondLifeCoordinates.ToSecondLifePosition(rayOriginRender),
                    SecondLifeCoordinates.ToSecondLifeDirection(rayDirectionRender),
                    SecondLifeCoordinates.ToSecondLifePosition(eyeRender),
                    _manipulatorPivotSl,
                    axisSl,
                    _manipulatorRingRadiusMeters,
                    out var cursor,
                    out var plane))
            {
                _rotateSnapAngle = SnappedRotateAngle(cursor);
                _rotateSnapRegime = true;
                _rotateSnapPlane = plane;
                return;
            }

            _manipulatorRotationAccumulated = WorldRotateSnap.EdgeOnFreeAngle(
                SecondLifeCoordinates.ToSecondLifeDirection(currentRender - _manipulatorPivotRender),
                toCamera,
                axisSl,
                _rotateEdgePressUp,
                _manipulatorRingRadiusMeters);
        }

        /// <summary>
        /// LLManipRotate::renderSnapGuides (llmaniprotate.cpp:782-1151): the guide circle at twice the ring radius, 64
        /// ticks in five lengths, compass labels on the major ticks, and while snapping the object axis with its arrow
        /// head. A ring seen edge-on gets two half circles (the camera-side halves) half a ring radius either side of
        /// it, with the ticks bent along the axis and back-side ticks dropped. Appended to the rotate ring batch.
        /// </summary>
        private void AppendRotateSnapGuides(float viewportHeight, Vector3 eyeRender)
        {
            var range = Vector3.Distance(eyeRender, _manipulatorPivotRender);
            if (range < 0.0001f || _manipulatorDragAxis < 0)
            {
                return;
            }

            var axisSl = _manipulatorRotationAxisSl;
            var toCamera = SecondLifeCoordinates.ToSecondLifeDirection(eyeRender - _manipulatorPivotRender) / range;
            var edgeOn = WorldRotateSnap.IsEdgeOn(axisSl, toCamera);
            var camAt = SecondLifeCoordinates.ToRenderDirection(-toCamera);
            var pixel = ManipulatorScreenMeters(range, viewportHeight, 1f, _currentFieldOfView);
            var halfWidth = pixel * 0.5f;
            var opacity = GridOpacity;
            var line = s_gridLineColor with { W = s_gridLineColor.W * opacity };
            var radius = _manipulatorRingRadiusMeters;
            var inner = radius * WorldRotateSnap.InnerRadiusFactor;
            var axis = SecondLifeCoordinates.ToRenderDirection(axisSl);
            var (u, v) = ManipulatorRingBasisRender(_manipulatorDragAxis);
            var snapAxisSl = WorldRotateSnap.SnapAxis(axisSl, _manipulatorGridFrame.Rotation, RotateGridRelative(), out var worldAxisIndex);
            var snapAxis = SecondLifeCoordinates.ToRenderDirection(snapAxisSl);
            var attachment = ManipulatorAnchorIsAttachment();
            var labelColor = new Vector4(1f, 1f, 1f, MathF.Round(opacity * 10f) / 10f);
            Vector3 objectAxis = default;
            var hasObjectAxis = false;
            if (_rotateSnapRegime)
            {
                // The object axis nearest the press, as it is now, projected into the ring plane.
                var current = Quaternion.Multiply(ManipulatorRotationDelta(), _manipulatorRotationAnchorBaseline);
                var local = Vector3.Transform(
                    WorldRotateSnap.ObjectAxisClosestTo(_manipulatorRotationPressDirectionSl, _manipulatorRotationAnchorBaseline),
                    Quaternion.Conjugate(_manipulatorRotationAnchorBaseline));
                var objectSl = Vector3.Transform(local, current);
                objectSl -= Vector3.Dot(objectSl, axisSl) * axisSl;
                if (objectSl.LengthSquared() > 1e-10f)
                {
                    objectAxis = SecondLifeCoordinates.ToRenderDirection(Vector3.Normalize(objectSl));
                    hasObjectAxis = true;
                }
            }

            const int circleSteps = WorldRotateSnap.TickCount * 2;
            var rings = edgeOn ? 2 : 1;
            for (var ring = 0; ring < rings; ring++)
            {
                var side = ring == 0 ? 1f : -1f;
                var center = edgeOn ? _manipulatorPivotRender + axis * (radius * 0.5f * side) : _manipulatorPivotRender;
                var startAngle = 0f;
                var sweep = MathF.PI * 2f;
                var steps = circleSteps;
                if (edgeOn)
                {
                    // gl_arc_2d from the edge normal minus half a turn to the edge normal: the camera-side half.
                    var edgeNormal = Vector3.Cross(camAt, axis);
                    edgeNormal = edgeNormal.LengthSquared() > 1e-10f ? Vector3.Normalize(edgeNormal) : u;
                    var endAngle = MathF.Atan2(Vector3.Dot(edgeNormal, v), Vector3.Dot(edgeNormal, u));
                    startAngle = endAngle - MathF.PI;
                    sweep = MathF.PI;
                    steps = circleSteps / 2;
                }

                var previous = center + (u * MathF.Cos(startAngle) + v * MathF.Sin(startAngle)) * inner;
                for (var step = 1; step <= steps; step++)
                {
                    var angle = startAngle + step / (float)steps * sweep;
                    var point = center + (u * MathF.Cos(angle) + v * MathF.Sin(angle)) * inner;
                    AddShadowedGuideLine(previous, point, line, line, halfWidth, eyeRender, opacity);
                    previous = point;
                }

                for (var i = 0; i < WorldRotateSnap.TickCount; i++)
                {
                    var direction = Vector3.Transform(snapAxis, Quaternion.CreateFromAxisAngle(axis, i * WorldRotateSnap.AngleIncrementDegrees * (MathF.PI / 180f)));
                    var tickStart = center + direction * inner;
                    var tickLength = radius * WorldRotateSnap.TickLengthFactor(i);
                    Vector3 tickEnd;
                    if (edgeOn)
                    {
                        if (Vector3.Dot(camAt, direction) > 0f)
                        {
                            continue;
                        }

                        tickEnd = tickStart + axis * (tickLength * side);
                    }
                    else
                    {
                        tickEnd = tickStart + direction * tickLength;
                    }

                    AddShadowedGuideLine(tickStart, tickEnd, line, line, halfWidth, eyeRender, opacity);
                    if (WorldRotateSnap.TickLabel(i, worldAxisIndex, axisSl, attachment) is { } text)
                    {
                        _snapGuideLabels.Add(new SnapGuideLabel(tickEnd + direction * (radius * 0.1f), text, labelColor));
                    }
                }

                if (hasObjectAxis)
                {
                    var end = center + objectAxis * inner;
                    AddShadowedGuideLine(center, end, line, line, halfWidth, eyeRender, opacity);
                    var span = Vector3.Normalize(Vector3.Cross(objectAxis, axis));
                    var arrow = edgeOn ? axis * side : objectAxis;
                    AddManipulatorTriangle(end + arrow * (radius * 0.1f), end + span * (radius * 0.1f), end - span * (radius * 0.1f), line);
                }
            }

            AppendRotateHelpText(radius, opacity);
        }

        /// <summary>The manip_hint1/manip_hint2 lines three ring radii above the selection for the first few drags.</summary>
        private void AppendRotateHelpText(float radius, float opacity)
        {
            if (_snapHelpTextStartedAt == 0 || ManipulatorCameraPose() is not { } pose)
            {
                return;
            }

            var seconds = Stopwatch.GetElapsedTime(_snapHelpTextStartedAt).TotalSeconds;
            var alpha = seconds <= SnapHelpTextVisibleSeconds
                ? opacity
                : opacity * (float)Math.Max(0, 1 - (seconds - SnapHelpTextVisibleSeconds) / SnapHelpTextFadeSeconds);
            if (alpha <= 0.01f)
            {
                _snapHelpTextStartedAt = 0;
                return;
            }

            var forward = pose.Focus - pose.Eye;
            forward = forward.LengthSquared() > 1e-8f ? Vector3.Normalize(forward) : Vector3.UnitX;
            var upSl = Vector3.UnitZ - Vector3.Dot(Vector3.UnitZ, forward) * forward;
            upSl = upSl.LengthSquared() > 1e-8f ? Vector3.Normalize(upSl) : Vector3.UnitY;
            var up = SecondLifeCoordinates.ToRenderDirection(upSl);
            var anchor = SecondLifeCoordinates.ToRenderPosition(_manipulatorDragPivotStartSl) + up * (radius * 3f);
            var color = new Vector4(1f, 1f, 1f, MathF.Round(alpha * 10f) / 10f);
            _snapGuideLabels.Add(new SnapGuideLabel(anchor, "Move mouse cursor over ruler", color));
            _snapGuideLabels.Add(new SnapGuideLabel(anchor - up * (radius * 0.4f), "to snap to grid", color));
            RequestNextFrameRendering();
        }

        private readonly record struct SnapGuideLabel(Vector3 AnchorRender, string Text, Vector4 Color);
    }
}
