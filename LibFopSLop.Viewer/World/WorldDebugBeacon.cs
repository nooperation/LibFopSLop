using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// One debug beacon in region-local Second Life coordinates. The official viewer's
    /// LLViewerObjectList::addDebugBeacon draws a cross hair, a 50 m vertical line and a small cube
    /// (llglsandbox.cpp renderObjectBeacons) and attaches an HUD text label; the pathfinding floaters
    /// and the Beacons floater categories are its callers.
    /// </summary>
    public sealed record WorldDebugBeacon
    {
        /// <summary>Region-local X/Y/Z (metres, Z up), the same space as avatar and object positions.</summary>
        public required Vector3 Position { get; init; }

        /// <summary>
        /// The object this marker describes, when known. The Beacons window's Highlights mode uses
        /// the distinct ids to draw the official red face overlay; diagnostics beacons may leave it
        /// empty.
        /// </summary>
        public Guid ObjectId { get; init; }

        /// <summary>Text drawn at the beacon; empty skips the label.</summary>
        public string Label { get; init; } = string.Empty;

        /// <summary>Beam/cross colour; the official pathfinding default is red (linksets use blue).</summary>
        public Vector4 Color { get; init; } = new(1f, 0.2f, 0.2f, 1f);

        /// <summary>Label colour; the official text is white.</summary>
        public Vector4 TextColor { get; init; } = new(1f, 1f, 1f, 1f);

        /// <summary>Line width in pixels; pathfinding uses 6, DebugBeaconLineWidth defaults to 1.</summary>
        public float WidthPixels { get; init; } = 6f;
    }

    public readonly record struct WorldDebugBeaconSegment(Vector3 Start, Vector3 End);

    /// <summary>The Beacons window's category toggles, mirroring LLPipeline's beacon statics.</summary>
    public sealed record WorldBeaconOptions(
        bool Enabled,
        bool Physical,
        bool Scripted,
        bool ScriptedTouch,
        bool Sound,
        bool Particles,
        bool Media,
        float WidthPixels,
        bool Highlights = false)
    {
        public bool AnyCategory => Physical || Scripted || ScriptedTouch || Sound || Particles || Media;
    }

    /// <summary>Where a beacon came from, so each producer can replace or clear only its own set.</summary>
    public enum WorldDebugBeaconSource
    {
        /// <summary>Explicit agent beacons from the diagnostics action.</summary>
        Manual,
        /// <summary>The pathfinding window's Show beacons checkbox.</summary>
        Pathfinding,
        /// <summary>The Beacons window's Physical/Scripted/Sound/Particle/Media categories.</summary>
        Categories,
        /// <summary>What the Find objects window has found.</summary>
        ObjectSearch,
    }

    /// <summary>
    /// Ports the beacon geometry from llglsandbox.cpp: renderObjectBeacons draws the cross twice,
    /// first depth-disabled at one-quarter alpha with a 2 m X/Y cross and a 50 m Z line, then
    /// depth-tested at full alpha with a half-metre cross. Both passes draw the 0.1 m cube.
    /// </summary>
    public static class WorldDebugBeaconGeometry
    {
        public const float FaintCrossHalfExtent = 2f;
        public const float FaintVerticalHalfExtent = 50f;
        public const float CrispCrossHalfExtent = 0.5f;
        public const float CubeHalfExtent = 0.05f;

        public static void AppendSegments(Vector3 position, bool faint, List<WorldDebugBeaconSegment> segments)
        {
            var half = faint ? FaintCrossHalfExtent : CrispCrossHalfExtent;
            var vertical = faint ? FaintVerticalHalfExtent : CrispCrossHalfExtent;
            segments.Add(new(position + new Vector3(-half, 0, 0), position + new Vector3(half, 0, 0)));
            segments.Add(new(position + new Vector3(0, -half, 0), position + new Vector3(0, half, 0)));
            segments.Add(new(position + new Vector3(0, 0, -vertical), position + new Vector3(0, 0, vertical)));

            // draw_line_cube(0.10f, position): twelve edges of a 0.1 m cube.
            const float c = CubeHalfExtent;
            var p = position;
            var corners = new Vector3[8]
            {
                p + new Vector3(-c, -c, -c),
                p + new Vector3(c, -c, -c),
                p + new Vector3(c, c, -c),
                p + new Vector3(-c, c, -c),
                p + new Vector3(-c, -c, c),
                p + new Vector3(c, -c, c),
                p + new Vector3(c, c, c),
                p + new Vector3(-c, c, c),
            };
            ReadOnlySpan<(int A, int B)> edges =
            [
                (0, 1), (1, 2), (2, 3), (3, 0),
                (4, 5), (5, 6), (6, 7), (7, 4),
                (0, 4), (1, 5), (2, 6), (3, 7),
            ];
            foreach (var (a, b) in edges)
            {
                segments.Add(new(corners[a], corners[b]));
            }
        }

        /// <summary>
        /// Appends one camera-facing quad (two triangles, six vertices) for a line segment. Each
        /// vertex is position followed by a zero normal so the selection shader's attribute layout
        /// can be reused with uThickness = 0. The width is pixels at the segment midpoint, matching
        /// the viewer's glLineWidth in screen space.
        /// </summary>
        public static bool AppendRibbon(
            List<float> vertices,
            Vector3 start,
            Vector3 end,
            Vector3 camera,
            float fieldOfViewRadians,
            int pixelHeight,
            float widthPixels)
        {
            var mid = (start + end) * 0.5f;
            var toCamera = camera - mid;
            var distance = toCamera.Length();
            var axis = end - start;
            var length = axis.Length();
            if (distance < 0.0001f || length < 0.00001f || pixelHeight <= 0)
            {
                return false;
            }

            var view = toCamera / distance;
            axis /= length;
            var side = Vector3.Cross(axis, view);
            if (side.LengthSquared() < 0.0000001f)
            {
                side = Vector3.Cross(axis, MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
            }

            side = Vector3.Normalize(side);
            var fieldOfView = Math.Clamp(fieldOfViewRadians, 0.017f, 3.124f);
            var worldPerPixel = 2f * distance * MathF.Tan(fieldOfView * 0.5f) / pixelHeight;
            var halfWidth = worldPerPixel * Math.Max(1f, widthPixels) * 0.5f;
            var offset = side * halfWidth;
            var a0 = start - offset;
            var a1 = start + offset;
            var b0 = end - offset;
            var b1 = end + offset;
            AppendVertex(vertices, a0);
            AppendVertex(vertices, a1);
            AppendVertex(vertices, b1);
            AppendVertex(vertices, a0);
            AppendVertex(vertices, b1);
            AppendVertex(vertices, b0);
            return true;
        }

        private static void AppendVertex(List<float> vertices, Vector3 position)
        {
            vertices.Add(position.X);
            vertices.Add(position.Y);
            vertices.Add(position.Z);
            vertices.Add(0f);
            vertices.Add(0f);
            vertices.Add(0f);
        }
    }
}
