using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Incremental 3D convex hull. The official viewer builds physics hull meshes with the convex decomposition
    /// library (<c>generateSingleHullMeshFromMesh</c>, llspatialpartition.cpp:2363 and LLMeshRepository::buildHull),
    /// which is not part of the open source; any exact hull of the same points produces the same surface.
    /// Point counts here are small (decomposition hulls hold at most 256 points, prim volumes at physics detail a few
    /// hundred), so the O(points x faces) insertion is cheaper than a full quickhull.
    /// </summary>
    internal static class ConvexHull3D
    {
        /// <summary>Appends the hull's outward-facing triangles to <paramref name="triangles"/> (three positions each).</summary>
        public static bool Build(ReadOnlySpan<Vector3> points, List<Vector3> triangles)
        {
            if (points.Length < 4)
            {
                return false;
            }

            var minimum = points[0];
            var maximum = points[0];
            foreach (var point in points)
            {
                minimum = Vector3.Min(minimum, point);
                maximum = Vector3.Max(maximum, point);
            }

            var epsilon = MathF.Max((maximum - minimum).Length(), 1e-6f) * 1e-5f;
            if (TryInitialTetrahedron(points, epsilon, out var a, out var b, out var c, out var d) == false)
            {
                return false;
            }

            var faces = new List<Face>(64);
            var interior = (points[a] + points[b] + points[c] + points[d]) / 4f;
            AddFace(faces, points, a, b, c, interior);
            AddFace(faces, points, a, c, d, interior);
            AddFace(faces, points, a, d, b, interior);
            AddFace(faces, points, b, d, c, interior);
            var horizon = new Dictionary<(int, int), bool>();
            var visible = new List<int>();
            for (var index = 0; index < points.Length; index++)
            {
                if (index == a || index == b || index == c || index == d)
                {
                    continue;
                }

                var point = points[index];
                visible.Clear();
                for (var face = 0; face < faces.Count; face++)
                {
                    if (Vector3.Dot(faces[face].Normal, point) - faces[face].Offset > epsilon)
                    {
                        visible.Add(face);
                    }
                }

                if (visible.Count == 0)
                {
                    continue;
                }

                // The horizon is every directed edge of a visible face whose reverse edge is not also visible.
                horizon.Clear();
                foreach (var face in visible)
                {
                    var f = faces[face];
                    ToggleEdge(horizon, f.A, f.B);
                    ToggleEdge(horizon, f.B, f.C);
                    ToggleEdge(horizon, f.C, f.A);
                }

                for (var remove = visible.Count - 1; remove >= 0; remove--)
                {
                    var last = faces.Count - 1;
                    faces[visible[remove]] = faces[last];
                    faces.RemoveAt(last);
                }

                foreach (var edge in horizon.Keys)
                {
                    AddFace(faces, points, edge.Item1, edge.Item2, index, interior);
                }
            }

            foreach (var face in faces)
            {
                triangles.Add(points[face.A]);
                triangles.Add(points[face.B]);
                triangles.Add(points[face.C]);
            }

            return faces.Count > 0;
        }

        private static void ToggleEdge(Dictionary<(int, int), bool> edges, int from, int to)
        {
            if (edges.Remove((to, from)) == false)
            {
                edges[(from, to)] = true;
            }
        }

        private static void AddFace(List<Face> faces, ReadOnlySpan<Vector3> points, int a, int b, int c, Vector3 interior)
        {
            var normal = Vector3.Cross(points[b] - points[a], points[c] - points[a]);
            var length = normal.Length();
            if (length <= 0f)
            {
                return;
            }

            normal /= length;
            var offset = Vector3.Dot(normal, points[a]);
            if (Vector3.Dot(normal, interior) - offset > 0f)
            {
                // Keep every face wound outward from the initial tetrahedron's centroid.
                (b, c) = (c, b);
                normal = -normal;
                offset = -offset;
            }

            faces.Add(new Face(a, b, c, normal, offset));
        }

        private static bool TryInitialTetrahedron(ReadOnlySpan<Vector3> points, float epsilon, out int a, out int b, out int c, out int d)
        {
            a = 0;
            for (var index = 1; index < points.Length; index++)
            {
                if (points[index].X < points[a].X)
                {
                    a = index;
                }
            }

            b = -1;
            var best = epsilon;
            for (var index = 0; index < points.Length; index++)
            {
                var distance = Vector3.Distance(points[index], points[a]);
                if (distance > best)
                {
                    best = distance;
                    b = index;
                }
            }

            c = -1;
            d = -1;
            if (b < 0)
            {
                return false;
            }

            var axis = Vector3.Normalize(points[b] - points[a]);
            best = epsilon;
            for (var index = 0; index < points.Length; index++)
            {
                var offset = points[index] - points[a];
                var distance = (offset - (axis * Vector3.Dot(offset, axis))).Length();
                if (distance > best)
                {
                    best = distance;
                    c = index;
                }
            }

            if (c < 0)
            {
                return false;
            }

            var normal = Vector3.Normalize(Vector3.Cross(points[b] - points[a], points[c] - points[a]));
            best = epsilon;
            for (var index = 0; index < points.Length; index++)
            {
                var distance = MathF.Abs(Vector3.Dot(points[index] - points[a], normal));
                if (distance > best)
                {
                    best = distance;
                    d = index;
                }
            }

            return d >= 0;
        }

        private readonly record struct Face(int A, int B, int C, Vector3 Normal, float Offset);
    }
}
