using System.Diagnostics;
using System.Numerics;
using Avalonia;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Stretch snap guides (BG2): LLManipScale's snap regimes and renderSnapGuides. Face drags snap the box size once
    /// the cursor leaves the stretch line by the guide offset; corner drags snap along the diagonal against whichever
    /// of the two guide rows the cursor crossed. The guides are appended to the stretch batch while a drag runs.
    /// </summary>
    public sealed partial class WorldViewport
    {
        private const int StretchSnapMaximumLabelsPerRow = 48;

        private WorldStretchSnap.Guides _stretchGuides;
        private bool _stretchGuidesValid;
        private float _stretchSnapOffset;
        private float _stretchGuideLength;
        private float _stretchStartDistance;
        private float _stretchSnappedDistance;
        // 0 none, 1 upper row (guide 1), 2 lower row (guide 2), 3 both (face drags).
        private int _stretchSnapRegime;
        private Vector3 _stretchSelectionCenterStartSl;

        private (Vector3 At, Vector3 Up, Vector3 Left, Vector3 Eye) StretchCameraBasis()
        {
            var pose = ManipulatorCameraPose() ?? new WorldCameraPose(Vector3.Zero, Vector3.UnitX);
            var at = pose.Focus - pose.Eye;
            at = at.LengthSquared() > 1e-8f ? Vector3.Normalize(at) : Vector3.UnitX;
            var up = Vector3.UnitZ - Vector3.Dot(Vector3.UnitZ, at) * at;
            up = up.LengthSquared() > 1e-8f ? Vector3.Normalize(up) : Vector3.UnitY;
            return (at, up, Vector3.Cross(up, at), pose.Eye);
        }

        /// <summary>updateSnapGuides at the press: guide directions, units, limits and the screen offsets.</summary>
        private void BeginStretchSnapGuides(int corner, int face)
        {
            _stretchGuidesValid = false;
            _stretchSnapRegime = 0;
            var (at, up, _, eye) = StretchCameraBasis();
            var rotation = _manipulatorBoxRotationSl;
            var half = _manipulatorBoxHalfExtentsSl;
            var center = _manipulatorBoundsCenterSl;
            var gridScale = _manipulatorGridFrame.Scale;
            _stretchSelectionCenterStartSl = center;
            Vector3 partLocal;
            Vector3 scaleCenter;
            Vector3 partPoint;
            Vector3 guide1;
            Vector3 guide2;
            Vector3 snap1;
            Vector3 snap2;
            float unit1;
            float unit2;
            if (corner >= 0)
            {
                partLocal = new Vector3((corner & 1) != 0 ? 1f : -1f, (corner & 2) != 0 ? 1f : -1f, (corner & 4) != 0 ? 1f : -1f);
                scaleCenter = _manipulatorOppositeCornerSl;
                partPoint = ManipulatorCornerSl(corner);
                var toCamera = Vector3.Transform(eye - partPoint, Quaternion.Conjugate(rotation));
                toCamera = toCamera.LengthSquared() > 1e-12f ? Vector3.Normalize(toCamera) : -Vector3.UnitX;
                var (local1, rawUnit1, local2, rawUnit2) = WorldStretchSnap.CornerGuidesLocal(corner, toCamera, half * 2f, gridScale);
                guide1 = Vector3.Transform(local1, rotation);
                guide2 = Vector3.Transform(local2, rotation);
                snap1 = -guide2;
                snap2 = -guide1;
                unit1 = rawUnit1;
                unit2 = rawUnit2;
            }
            else if (face >= 0)
            {
                var (axis, sign) = WorldManipulatorMath.FaceAxisAndSign(face);
                partLocal = WorldBuildGrid.UnitAxis(axis) * sign;
                scaleCenter = _stretchesBothSides ? center : center + Vector3.Transform(-partLocal * half, rotation);
                partPoint = center + Vector3.Transform(partLocal * half, rotation);
                var direction = Vector3.Transform(partLocal, rotation);
                guide1 = WorldStretchSnap.FaceGuideDirection(direction, at, up, rotation);
                guide2 = -guide1;
                snap1 = direction;
                snap2 = direction;
                unit1 = MathF.Abs(Component(gridScale, axis));
                unit2 = unit1;
            }
            else
            {
                return;
            }

            var scaleDirection = partPoint - scaleCenter;
            _stretchStartDistance = scaleDirection.Length();
            if (_stretchStartDistance < 1e-5f || unit1 <= 0f || unit2 <= 0f)
            {
                return;
            }

            scaleDirection /= _stretchStartDistance;
            var limits = WorldStretchSnap.PartLimits(partLocal, half);
            if (_stretchesBothSides)
            {
                limits = (limits.Min * 0.5f, limits.Max * 0.5f);
            }

            _stretchGuides = WorldStretchSnap.Complete(
                scaleCenter,
                scaleDirection,
                guide1,
                guide2,
                snap1,
                snap2,
                unit1,
                unit2,
                limits);
            var width = (float)Bounds.Width;
            var pixelMeterRatio = ManipulatorPixelMeterRatio((float)Bounds.Height);
            var distance = Vector3.Distance(partPoint, eye);
            _stretchSnapOffset = WorldStretchSnap.ScreenMeters(WorldStretchSnap.ScreenOffset, width, distance, pixelMeterRatio);
            _stretchGuideLength = WorldStretchSnap.GuideLength(
                WorldStretchSnap.ScreenMeters(WorldStretchSnap.ScreenLength, width, distance, pixelMeterRatio),
                guide1,
                guide2,
                at);
            _stretchSnappedDistance = _stretchStartDistance;
            _stretchGuidesValid = _stretchSnapOffset > 0f && float.IsFinite(_stretchGuideLength);
            BeginSnapHelpText(stretch: true);
        }

        private bool TryStretchPlaneHit(Point position, Vector3 planeNormal, out Vector3 fromCenter)
        {
            fromCenter = default;
            if (_renderedViewProjection is not { } worldViewProjection
                || planeNormal == Vector3.Zero
                || WorldMeshPicker.TryCreateRay(
                    new Vector2((float)position.X, (float)position.Y),
                    new Vector2((float)Bounds.Width, (float)Bounds.Height),
                    CurrentManipulatorViewProjection(worldViewProjection),
                    out var ray) == false)
            {
                return false;
            }

            var centerRender = SecondLifeCoordinates.ToRenderPosition(_stretchGuides.ScaleCenter);
            if (WorldManipulatorMath.TryIntersectPlane(
                    ray.Origin,
                    ray.Direction,
                    centerRender,
                    SecondLifeCoordinates.ToRenderDirection(planeNormal),
                    out var hit) == false)
            {
                return false;
            }

            fromCenter = SecondLifeCoordinates.ToSecondLifeDirection(hit - centerRender);
            return true;
        }

        private float StretchSubdivisions(Vector3 point, float unit, int pixelSpacing)
        {
            var eye = StretchCameraBasis().Eye;
            var pixelMeterRatio = ManipulatorPixelMeterRatio((float)Bounds.Height);
            return WorldBuildGrid.SubdivisionLevel(
                point,
                eye,
                _stretchGuides.ScaleDirection,
                unit,
                pixelMeterRatio,
                WorldBuildGrid.MaxSubdivisionLevel(GridSubUnit, GridSubdivision),
                pixelSpacing);
        }

        /// <summary>
        /// dragFace's snap regime: returns the snapped face delta (metres added to the box size) when the cursor is
        /// more than the guide offset off the stretch line, otherwise null (free drag).
        /// </summary>
        private float? StretchFaceSnapDelta(Point position)
        {
            _stretchSnapRegime = 0;
            if (ManipulatorSnapEnabled == false
                || _stretchGuidesValid == false
                || TryStretchPlaneHit(position, _stretchGuides.PlaneNormal1, out var fromCenter) == false)
            {
                return null;
            }

            var guides = _stretchGuides;
            var along = Vector3.Dot(fromCenter, guides.ScaleDirection);
            var offLine = (fromCenter - along * guides.ScaleDirection).Length();
            if (offLine <= _stretchSnapOffset)
            {
                return null;
            }

            var subdivisions = StretchSubdivisions(guides.ScaleCenter + guides.ScaleDirection * along, guides.Unit1, guides.TickPixelSpacing1);
            _stretchSnappedDistance = WorldStretchSnap.SnapFaceDistance(along, guides.Unit1, subdivisions, guides.MinScale, guides.MaxScale);
            _stretchSnapRegime = 3;
            return (_stretchSnappedDistance - _stretchStartDistance) * (_stretchesBothSides ? 2f : 1f);
        }

        /// <summary>dragCorner's two snap regimes: the snapped scale factor, or null for a free drag.</summary>
        private float? StretchCornerSnapFactor(Point position)
        {
            _stretchSnapRegime = 0;
            if (ManipulatorSnapEnabled == false || _stretchGuidesValid == false || _manipulatorScaleDiagonalMeters <= 0f)
            {
                return null;
            }

            var guides = _stretchGuides;
            for (var row = 1; row <= 2; row++)
            {
                var normal = row == 1 ? guides.PlaneNormal1 : guides.PlaneNormal2;
                var guide = row == 1 ? guides.GuideDirection1 : guides.GuideDirection2;
                if (TryStretchPlaneHit(position, normal, out var fromCenter) == false)
                {
                    continue;
                }

                var projected = WorldStretchSnap.ProjectedDragPosition(guides.ScaleDirection, fromCenter, guide);
                if (Vector3.Dot(fromCenter - projected, guide) <= _stretchSnapOffset)
                {
                    continue;
                }

                var unit = row == 1 ? guides.Unit1 : guides.Unit2;
                var spacing = row == 1 ? guides.TickPixelSpacing1 : guides.TickPixelSpacing2;
                var drag = Vector3.Dot(guides.ScaleDirection, projected);
                var subdivisions = StretchSubdivisions(guides.ScaleCenter + projected, unit, spacing);
                _stretchSnappedDistance = WorldStretchSnap.SnapCornerDistance(drag, unit, subdivisions, guides.MinScale, guides.MaxScale);
                _stretchSnapRegime = row;
                return _stretchSnappedDistance / _manipulatorScaleDiagonalMeters;
            }

            return null;
        }

        /// <summary>The current distance of the dragged face or corner from the scale centre.</summary>
        private float StretchCurrentDistance() => _manipulatorFaceDrag
            ? _stretchStartDistance + _manipulatorFaceDeltaMeters * (_stretchesBothSides ? 0.5f : 1f)
            : _manipulatorScaleDiagonalMeters * _manipulatorScaleFactor;

        /// <summary>LLManipScale::renderSnapGuides (llmanipscale.cpp:1547-1866) in the stretch batch.</summary>
        private void AppendStretchSnapGuides(float viewportHeight, Vector3 eyeRender)
        {
            var guides = _stretchGuides;
            var offset = _stretchSnapOffset;
            var length = _stretchGuideLength;
            var current = MathF.Max(0f, StretchCurrentDistance());
            var opacity = GridOpacity;
            var line = s_gridLineColor with { W = s_gridLineColor.W * opacity };
            var faded = line with { W = line.W * 0.1f };
            var center = guides.ScaleCenter;
            var direction = guides.ScaleDirection;
            var pointSl = center + direction * current;
            var range = Vector3.Distance(eyeRender, SecondLifeCoordinates.ToRenderPosition(pointSl));
            var halfWidth = ManipulatorScreenMeters(range, viewportHeight, 1f, _currentFieldOfView) * 0.5f;
            Vector3 R(Vector3 sl) => SecondLifeCoordinates.ToRenderPosition(sl);

            // The two side lines through the current size, fading toward the scale centre and the size limit.
            for (var row = 1; row <= 2; row++)
            {
                var guide = row == 1 ? guides.GuideDirection1 : guides.GuideDirection2;
                var mid = pointSl + guide * offset;
                var start = mid - direction * MathF.Min(current, length * 0.5f);
                var end = mid + direction * MathF.Min(guides.MaxScale - current, length * 0.5f);
                AddShadowedGuideLine(R(start), R(mid), faded, line, halfWidth, eyeRender, opacity);
                AddShadowedGuideLine(R(mid), R(end), line, faded, halfWidth, eyeRender, opacity);
            }

            var maxSubdivisions = WorldBuildGrid.MaxSubdivisionLevel(GridSubUnit, GridSubdivision);
            if (_stretchSnapRegime != 0)
            {
                var lineStart = pointSl + guides.GuideDirection1 * offset;
                var lineEnd = pointSl + guides.GuideDirection2 * offset;
                AddShadowedGuideLine(R(lineStart), R(pointSl), line, line, halfWidth, eyeRender, opacity);
                AddShadowedGuideLine(R(pointSl), R(lineEnd), line, line, halfWidth, eyeRender, opacity);
                var arrow = offset * 0.1f;
                AddManipulatorTriangle(R(lineStart + guides.GuideDirection1 * arrow), R(lineStart + direction * arrow), R(lineStart - direction * arrow), line);
                AddManipulatorTriangle(R(lineEnd + guides.GuideDirection2 * arrow), R(lineEnd + direction * arrow), R(lineEnd - direction * arrow), line);
            }

            var (at, up, left, eye) = StretchCameraBasis();
            var screenAxis = new Vector2(MathF.Abs(Vector3.Dot(direction, left)), MathF.Abs(Vector3.Dot(direction, up)));
            screenAxis = screenAxis.LengthSquared() > 1e-8f ? Vector2.Normalize(screenAxis) : Vector2.UnitX;
            var labelSpacing = Math.Max(1, (int)MathF.Round(Vector2.Dot(screenAxis, WorldBuildGrid.TickLabelSpacing)));
            var pixelMeterRatio = ManipulatorPixelMeterRatio(viewportHeight);
            var worldMode = GridMode == WorldGridMode.World || (GridMode == WorldGridMode.Reference && _gridReferenceFrame is null);
            var resolution = MathF.Max(GridResolution, 0.001f);
            for (var row = 1; row <= 2; row++)
            {
                var guide = row == 1 ? guides.GuideDirection1 : guides.GuideDirection2;
                var unit = row == 1 ? guides.Unit1 : guides.Unit2;
                var smallest = unit / maxSubdivisions;
                if (smallest <= 0f || float.IsFinite(smallest) == false)
                {
                    continue;
                }

                var units = current / smallest;
                var multiple = MathF.Floor(units);
                var gridOffset = current % smallest;
                var subdivisionOffset = (int)MathF.Round(((current - gridOffset) % (unit / WorldBuildGrid.MinSubdivisionLevel)) / smallest);
                var ticksPerSide = Math.Max(1, (int)(0.5f * length / smallest));
                var startTick = Math.Max(-Math.Min((int)units, ticksPerSide), -WorldBuildGrid.MaximumTicksPerSide);
                var stopTick = Math.Min(Math.Min((int)MathF.Ceiling(guides.MaxScale / smallest - units), ticksPerSide), WorldBuildGrid.MaximumTicksPerSide);
                for (var i = startTick; i <= stopTick; i++)
                {
                    var alpha = 1f - MathF.Abs(i) / ticksPerSide;
                    var tick = center + direction * ((multiple + i) * smallest);
                    var tickScale = WorldBuildGrid.TickScale(i, subdivisionOffset, maxSubdivisions);
                    var tickStart = tick + guide * offset;
                    var color = line with { W = line.W * alpha };
                    AddShadowedGuideLine(R(tickStart), R(tickStart + guide * (offset * tickScale)), color, color, halfWidth, eyeRender, opacity * alpha);
                }

                // Labels: the second row only when its unit differs (corner drags on unequal grid axes).
                if (row == 2 && MathF.Abs(guides.Unit2 - guides.Unit1) < 1e-6f)
                {
                    continue;
                }

                var labelOffset = (int)MathF.Round(((current - gridOffset) % (unit * 32f)) / smallest);
                var snappedTick = (int)MathF.Round(_stretchSnappedDistance / smallest);
                var rowActive = row == 1
                    ? MathF.Abs(guides.Unit2 - guides.Unit1) < 1e-6f || (_stretchSnapRegime & 1) != 0
                    : (_stretchSnapRegime & 2) != 0;
                var labels = 0;
                for (var i = startTick; i <= stopTick && labels < StretchSnapMaximumLabelsPerRow; i++)
                {
                    var tick = center + direction * ((multiple + i) * smallest);
                    var level = MathF.Min(maxSubdivisions, WorldBuildGrid.SubdivisionLevel(tick, eye, direction, unit, pixelMeterRatio, maxSubdivisions, labelSpacing));
                    if ((i + labelOffset) % (maxSubdivisions / level) != 0f)
                    {
                        continue;
                    }

                    var tickScale = WorldBuildGrid.TickScale(i, labelOffset, maxSubdivisions);
                    var value = WorldStretchSnap.TickValue(multiple + i, maxSubdivisions, worldMode, resolution);
                    var highlight = rowActive && (int)(multiple + i) == snappedTick ? 1f : 0.8f;
                    var alpha = MathF.Round(opacity * (1f - 0.5f * MathF.Abs(i) / ticksPerSide) * 10f) / 10f;
                    _snapGuideLabels.Add(new SnapGuideLabel(
                        R(tick + guide * (offset * (1f + tickScale))),
                        WorldBuildGrid.FormatTickValue(value, worldMode ? "m" : "x"),
                        new Vector4(highlight, highlight, highlight, alpha)));
                    labels++;
                }
            }

            AppendStretchHelpText(at, up, offset, opacity);
        }

        private void AppendStretchHelpText(Vector3 at, Vector3 up, float offset, float opacity)
        {
            if (_snapHelpTextStartedAt == 0)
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

            var guides = _stretchGuides;
            var direction = Vector3.Dot(guides.GuideDirection1, at) > Vector3.Dot(guides.GuideDirection2, at)
                ? guides.GuideDirection2
                : guides.GuideDirection1;
            var anchor = _stretchSelectionCenterStartSl + direction * (offset * 5f);
            var color = new Vector4(1f, 1f, 1f, MathF.Round(alpha * 10f) / 10f);
            _snapGuideLabels.Add(new SnapGuideLabel(SecondLifeCoordinates.ToRenderPosition(anchor), "Move mouse cursor over ruler", color));
            _snapGuideLabels.Add(new SnapGuideLabel(SecondLifeCoordinates.ToRenderPosition(anchor - up * (offset * 0.4f)), "to snap to grid", color));
            RequestNextFrameRendering();
        }
    }
}
