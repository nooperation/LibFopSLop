using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>LLSelectMgr grid modes (llselectmgr.h:140-145), saved as the GridMode setting.</summary>
    public enum WorldGridMode
    {
        World = 0,
        Local = 1,
        Reference = 2,
    }

    /// <summary>
    /// One build grid frame in Second Life region space: LLSelectMgr::getGrid's origin, rotation and per-axis
    /// scale (llselectmgr.cpp:1382-1484). World grids sit at the region origin with the GridResolution cube; local
    /// grids use the saved selection box centre, rotation and half extents; reference grids use the bounds of the
    /// objects chosen with "Use selection for grid".
    /// </summary>
    public readonly record struct WorldGridFrame(Vector3 Origin, Quaternion Rotation, Vector3 Scale)
    {
        public static WorldGridFrame World(float resolution)
        {
            var scale = WorldBuildGrid.SanitizeResolution(resolution);
            return new WorldGridFrame(Vector3.Zero, Quaternion.Identity, new Vector3(scale));
        }

        /// <summary>Grid axis <paramref name="index"/> (0 = X, 1 = Y, 2 = Z) in region space.</summary>
        public Vector3 Axis(int index) => Vector3.Transform(WorldBuildGrid.UnitAxis(index), Rotation);

        public float ScaleOf(int index) => index switch
        {
            0 => Scale.X,
            1 => Scale.Y,
            _ => Scale.Z,
        };

        /// <summary>A region-space point in grid coordinates (offset from the origin, unrotated).</summary>
        public Vector3 ToGrid(Vector3 point) => Vector3.Transform(point - Origin, Quaternion.Conjugate(Rotation));

        public Vector3 FromGrid(Vector3 gridPoint) => Origin + Vector3.Transform(gridPoint, Rotation);
    }

    /// <summary>
    /// LLManip/LLManipTranslate grid snapping and snap-guide geometry (llmanip.cpp:179-255, llmaniptranslate.cpp:
    /// 505-645 and 1007-1590). Everything here is allocation free; guide builders append to caller-owned buffers so
    /// the per-frame drag path reuses one list.
    /// </summary>
    public static class WorldBuildGrid
    {
        /// <summary>LLManip::sGridMinSubdivisionLevel.</summary>
        public const float MinSubdivisionLevel = 1f / 32f;

        /// <summary>MIN_DIVISION_PIXEL_WIDTH (llmanip.h:40).</summary>
        public const int MinDivisionPixelWidth = 3;

        /// <summary>SNAP_GUIDE_SCREEN_SIZE: the ruler spans 70% of the view height.</summary>
        public const float SnapGuideScreenSize = 0.7f;

        /// <summary>SNAP_ARROW_SCALE for the snap-regime arrow heads.</summary>
        public const float SnapArrowScale = 0.7f;

        /// <summary>LLManipTranslate::mAxisArrowLength in pixels.</summary>
        public const float AxisArrowLengthPixels = 50f;

        /// <summary>LLManip::sTickLabelSpacing (x along the screen's left axis, y along up).</summary>
        public static readonly Vector2 TickLabelSpacing = new(60f, 25f);

        /// <summary>Official defaults (app_settings/settings.xml).</summary>
        public const float DefaultResolution = 0.5f;
        public const int DefaultSubdivision = 32;
        public const float DefaultOpacity = 0.7f;
        public const float DefaultDrawSize = 12f;

        /// <summary>The longest ruler side we build; ticks finer than a pixel add nothing but vertices.</summary>
        public const int MaximumTicksPerSide = 1024;

        /// <summary>LINE_ALPHA in LLManip::renderGuidelines.</summary>
        public const float GuidelineAlpha = 0.33f;

        public static Vector3 UnitAxis(int index) => index switch
        {
            0 => Vector3.UnitX,
            1 => Vector3.UnitY,
            2 => Vector3.UnitZ,
            _ => throw new ArgumentOutOfRangeException(nameof(index)),
        };

        /// <summary>GridResolution as the build options spinner allows it (0.01-5 m).</summary>
        public static float SanitizeResolution(float resolution)
        {
            return float.IsFinite(resolution) ? Math.Clamp(resolution, 0.01f, 5f) : DefaultResolution;
        }

        /// <summary>LLManip::updateGridSettings: sub-unit snapping uses GridSubdivision, otherwise whole units.</summary>
        public static float MaxSubdivisionLevel(bool subUnit, int subdivision)
        {
            return subUnit ? Math.Clamp(subdivision, 1, 32) : 1f;
        }

        /// <summary>LLViewerCamera::getPixelMeterRatio: view height over the frustum height at one metre.</summary>
        public static float PixelMeterRatio(float viewHeightPixels, float verticalFieldOfViewRadians)
        {
            var tangent = MathF.Tan(verticalFieldOfViewRadians * 0.5f);
            return tangent > 0f ? viewHeightPixels / (2f * tangent) : viewHeightPixels;
        }

        /// <summary>
        /// LLManip::getSubdivisionLevel: the largest power of two subdividing <paramref name="gridScale"/> whose
        /// divisions stay at least <paramref name="minPixelSpacing"/> pixels apart along the axis on screen.
        /// </summary>
        public static float SubdivisionLevel(
            Vector3 referencePoint,
            Vector3 cameraOrigin,
            Vector3 translateAxis,
            float gridScale,
            float pixelMeterRatio,
            float maxSubdivisions,
            int minPixelSpacing = MinDivisionPixelWidth,
            float minSubdivisions = MinSubdivisionLevel)
        {
            var toReference = referencePoint - cameraOrigin;
            var range = toReference.Length();
            if (range <= 0.0001f || pixelMeterRatio <= 0f || minPixelSpacing <= 0)
            {
                return maxSubdivisions;
            }

            var projected = Vector3.Cross(translateAxis, toReference / range).Length();
            var subdivisions = MathF.Max(projected * gridScale / (range / pixelMeterRatio * minPixelSpacing), 0f);
            var power = subdivisions > 0f ? MathF.Pow(2f, MathF.Floor(MathF.Log2(subdivisions))) : 0f;
            return float.IsFinite(power) ? Math.Clamp(power, minSubdivisions, maxSubdivisions) : maxSubdivisions;
        }

        /// <summary>
        /// The axis snap of LLManipTranslate::handleHover (llmaniptranslate.cpp:552-566): a cursor distance from
        /// the grid origin moves to the nearest multiple of <c>gridScale / subdivisions</c>.
        /// </summary>
        public static float SnapAxisDistance(float cursorGridDistance, float gridScale, float subdivisions)
        {
            var step = gridScale / subdivisions;
            if (step <= 0f || float.IsFinite(step) == false)
            {
                return cursorGridDistance;
            }

            var snapDistance = step * 0.5f;
            var relative = (MathF.Abs(cursorGridDistance) + snapDistance) % step;
            if (relative < snapDistance * 2f)
            {
                cursorGridDistance += cursorGridDistance > 0f ? -(relative - snapDistance) : relative - snapDistance;
            }

            return cursorGridDistance;
        }

        /// <summary>The planar snap of one grid coordinate (llmaniptranslate.cpp:610-627), C fmod semantics.</summary>
        public static float SnapPlaneCoordinate(float value, float step)
        {
            if (step <= 0f || float.IsFinite(step) == false)
            {
                return value;
            }

            return value - (((value + step * 0.5f) % step) - step * 0.5f);
        }

        /// <summary>LLManipTranslate::getMinGridScale: the arrow's own scale, or the smaller of a plane's two.</summary>
        public static float MinGridScale(WorldGridFrame frame, int axisIndex, int planeIndex)
        {
            if (axisIndex >= 0)
            {
                return frame.ScaleOf(axisIndex);
            }

            return planeIndex switch
            {
                0 => MathF.Min(frame.Scale.Y, frame.Scale.Z),
                1 => MathF.Min(frame.Scale.X, frame.Scale.Z),
                2 => MathF.Min(frame.Scale.X, frame.Scale.Y),
                _ => 1f,
            };
        }

        /// <summary>
        /// The grid axis the ruler is offset along for an arrow drag (llmaniptranslate.cpp:1170-1227): the axis
        /// least aligned with the view that is not the dragged one, from <paramref name="viewInGrid"/>, the
        /// camera-to-selection direction in grid coordinates.
        /// </summary>
        public static int SnapOffsetAxisIndex(int dragAxis, Vector3 viewInGrid)
        {
            var a = Vector3.Abs(viewInGrid);
            if (a.X > a.Y && a.X > a.Z)
            {
                return dragAxis switch
                {
                    1 => 2,
                    2 => 1,
                    _ => a.Y > a.Z ? 2 : 1,
                };
            }

            if (a.Y > a.Z)
            {
                return dragAxis switch
                {
                    0 => 2,
                    2 => 0,
                    _ => a.X > a.Z ? 2 : 0,
                };
            }

            return dragAxis switch
            {
                0 => 1,
                1 => 0,
                _ => a.X > a.Y ? 1 : 0,
            };
        }

        /// <summary>
        /// mSnapOffsetMeters for a world selection: 1.5 times the apparent arrow length at the selection's range
        /// (llmaniptranslate.cpp:1243-1247).
        /// </summary>
        public static float SnapOffsetMeters(float range, float viewHeightPixels, float verticalFieldOfViewRadians)
        {
            if (viewHeightPixels <= 0f)
            {
                return 0f;
            }

            var apparentAngle = AxisArrowLengthPixels / viewHeightPixels * verticalFieldOfViewRadians;
            return range * MathF.Tan(apparentAngle) * 1.5f;
        }

        /// <summary>guide_size_meters for a world selection (llmaniptranslate.cpp:1239-1241).</summary>
        public static float GuideSizeMeters(float range, float viewHeightPixels, float pixelMeterRatio)
        {
            return pixelMeterRatio > 0f ? SnapGuideScreenSize * viewHeightPixels * range / pixelMeterRatio : 0f;
        }

        /// <summary>
        /// Tick length factor: 0.7 for every halving of the subdivision level the tick index is not a multiple of
        /// (llmaniptranslate.cpp:1308-1316).
        /// </summary>
        public static float TickScale(int index, int subdivisionOffset, float maxSubdivisions)
        {
            var scale = 1f;
            var value = (float)(index + subdivisionOffset);
            for (var level = maxSubdivisions; level >= MinSubdivisionLevel; level *= 0.5f)
            {
                if (value % level == 0f)
                {
                    break;
                }

                scale *= 0.7f;
            }

            return scale;
        }

        /// <summary>renderTickValue's text: whole units with the suffix, or whole units and two decimals.</summary>
        public static string FormatTickValue(float value, string suffix)
        {
            var rounded = MathF.Round(value * 1000f) / 1000f;
            var fraction = (int)MathF.Round(MathF.Abs(rounded) % 1f * 100f);
            var whole = (int)MathF.Truncate(MathF.Abs(rounded));
            var sign = rounded < 0f ? "-" : string.Empty;
            if (fraction == 0 || fraction == 100)
            {
                return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{sign}{whole + (fraction == 100 ? 1 : 0)}{suffix}");
            }

            return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{sign}{whole}.{fraction:00}{suffix}");
        }

        /// <summary>One ruler tick: the outer and inner end on the positive and negative ruler sides.</summary>
        public readonly record struct RulerTick(int Index, Vector3 Position, float Scale);

        /// <summary>
        /// The tick layout of the arrow ruler (llmaniptranslate.cpp:1250-1330): <paramref name="offsetNearest"/>
        /// is the selection's distance past the last fine grid line, and the ticks run
        /// <paramref name="ticksPerSide"/> fine units either side of the selection.
        /// </summary>
        public static void RulerLayout(
            Vector3 selectionCenter,
            Vector3 gridOrigin,
            Vector3 translateAxis,
            float minGridScale,
            float maxSubdivisions,
            float guideSizeMeters,
            out float smallestUnit,
            out float offsetNearest,
            out int subdivisionOffset,
            out int ticksPerSide)
        {
            smallestUnit = minGridScale / maxSubdivisions;
            var distance = Vector3.Dot(selectionCenter - gridOrigin, translateAxis);
            offsetNearest = smallestUnit > 0f ? distance % smallestUnit : 0f;
            subdivisionOffset = smallestUnit > 0f
                ? (int)MathF.Round(((distance - offsetNearest) % (minGridScale / MinSubdivisionLevel)) / smallestUnit)
                : 0;
            ticksPerSide = smallestUnit > 0f
                ? Math.Clamp((int)MathF.Floor(0.5f * guideSizeMeters / smallestUnit), 1, MaximumTicksPerSide)
                : 1;
        }

        /// <summary>
        /// renderGrid's fade for the planar snapping grid: <c>sqrt(1 - sqrt(r) / size)</c> with r the squared
        /// distance from the selection in grid units (llmaniptranslate.cpp:1598-1630).
        /// </summary>
        public static float PlanarGridFade(float u, float v, float size)
        {
            if (size <= 0f)
            {
                return 0f;
            }

            return MathF.Sqrt(MathF.Max(0f, 1f - MathF.Sqrt(u * u + v * v) / size));
        }

        /// <summary>
        /// The two grid spacings of the planar grid: the in-plane scales, the smaller doubled until it is within four
        /// times the larger (the texture-matrix loop halving the larger repeat at llmaniptranslate.cpp:1520-1531),
        /// then both doubled while more than <paramref name="maximumLinesPerSide"/> lines would fit in the radius.
        /// </summary>
        public static (float U, float V) PlanarGridSpacing(float scaleU, float scaleV, float drawSize, int maximumLinesPerSide = 64)
        {
            var u = MathF.Max(scaleU, 0.001f);
            var v = MathF.Max(scaleV, 0.001f);
            while (u * 4f < v)
            {
                u *= 2f;
            }

            while (v * 4f < u)
            {
                v *= 2f;
            }

            while (drawSize / MathF.Min(u, v) > maximumLinesPerSide)
            {
                u *= 2f;
                v *= 2f;
            }

            return (u, v);
        }
    }
}
