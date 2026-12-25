using System.Numerics;

namespace LibFopSLop.Client.Models
{
    /// <summary>Convex shapes for collision, small enough for a mesh asset.</summary>
    public static class ModelHulls
    {
        /// <summary>A hull's point count is stored in one byte.</summary>
        public const int MaximumPoints = 255;

        /// <summary>Hulls beyond this many are dropped, the smallest first; the count is stored one byte per hull and every one costs weight.</summary>
        public const int MaximumHulls = 64;

        private static readonly Vector3[] s_directions = SpreadDirections(192);

        /// <summary>
        /// The corners of a convex shape around the points. A shape with many corners is reduced to those that reach
        /// farthest in evenly spread directions, which keeps its extent and slightly undercuts its curves.
        /// </summary>
        public static Vector3[] Around(IReadOnlyList<Vector3> points, int maximumPoints = 32)
        {
            maximumPoints = Math.Clamp(maximumPoints, 8, MaximumPoints);
            var reach = points.Count > s_directions.Length ? FarthestPoints(points, s_directions.Length) : [.. points.Distinct()];
            var triangles = new List<Vector3>();
            if (ConvexHull3D.Build(reach, triangles) == false)
            {
                // Flat or thinner: the points themselves are all there is.
                return reach.Length <= maximumPoints ? reach : FarthestPoints(reach, maximumPoints);
            }

            var corners = triangles.Distinct().ToArray();
            return corners.Length <= maximumPoints ? corners : FarthestPoints(corners, maximumPoints);
        }

        /// <summary>The eight corners of the box around a shape.</summary>
        public static Vector3[] Box(Vector3 minimum, Vector3 maximum)
        {
            var corners = new Vector3[8];
            for (var index = 0; index < corners.Length; index++)
            {
                corners[index] = new Vector3(
                    (index & 1) == 0 ? minimum.X : maximum.X,
                    (index & 2) == 0 ? minimum.Y : maximum.Y,
                    (index & 4) == 0 ? minimum.Z : maximum.Z);
            }

            return corners;
        }

        /// <summary>One hull for each separate piece of a model: the legs and the top of a table built from parts, say.</summary>
        public static IReadOnlyList<IReadOnlyList<Vector3>> AroundParts(ModelGeometry geometry, int maximumPoints = 32)
        {
            var parts = SeparateParts(geometry);
            return parts
                .Select(points => Around(points, maximumPoints))
                .Where(static hull => hull.Length >= 4)
                .OrderByDescending(BoxVolume)
                .Take(MaximumHulls)
                .ToArray();
        }

        /// <summary>The corner positions of each connected piece; pieces connect where corners share a position.</summary>
        internal static IReadOnlyList<IReadOnlyList<Vector3>> SeparateParts(ModelGeometry geometry)
        {
            var ids = new Dictionary<Vector3, int>();
            var parents = new List<int>();
            foreach (var face in geometry.Faces)
            {
                for (var index = 0; index + 2 < face.Indices.Length; index += 3)
                {
                    var a = Id(face.Positions[face.Indices[index]]);
                    var b = Id(face.Positions[face.Indices[index + 1]]);
                    var c = Id(face.Positions[face.Indices[index + 2]]);
                    parents[Root(a)] = Root(b);
                    parents[Root(b)] = Root(c);
                }
            }

            return ids.GroupBy(pair => Root(pair.Value), pair => pair.Key).Select(static group => (IReadOnlyList<Vector3>)[.. group]).ToArray();

            int Id(Vector3 position)
            {
                if (ids.TryGetValue(position, out var id) == false)
                {
                    id = parents.Count;
                    ids[position] = id;
                    parents.Add(id);
                }

                return id;
            }

            int Root(int id)
            {
                while (parents[id] != id)
                {
                    parents[id] = parents[parents[id]];
                    id = parents[id];
                }

                return id;
            }
        }

        private static float BoxVolume(Vector3[] points)
        {
            var size = points.Aggregate(Vector3.Max) - points.Aggregate(Vector3.Min);
            return size.X * size.Y * size.Z;
        }

        private static Vector3[] FarthestPoints(IReadOnlyList<Vector3> points, int count)
        {
            var directions = count == s_directions.Length ? s_directions : SpreadDirections(count);
            var best = new int[directions.Length];
            var reach = new float[directions.Length];
            Array.Fill(reach, float.NegativeInfinity);
            for (var index = 0; index < points.Count; index++)
            {
                for (var direction = 0; direction < directions.Length; direction++)
                {
                    var distance = Vector3.Dot(points[index], directions[direction]);
                    if (distance > reach[direction])
                    {
                        reach[direction] = distance;
                        best[direction] = index;
                    }
                }
            }

            return [.. best.Distinct().Select(index => points[index]).Distinct()];
        }

        /// <summary>The six axes, the eight diagonals, and an even spiral over the sphere.</summary>
        private static Vector3[] SpreadDirections(int count)
        {
            var directions = new List<Vector3>(count) { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ };
            directions.AddRange(Box(-Vector3.One, Vector3.One).Select(Vector3.Normalize));
            var spiral = count - directions.Count;
            for (var index = 0; index < spiral; index++)
            {
                var z = 1f - (((2f * index) + 1f) / spiral);
                var (sine, cosine) = MathF.SinCos(index * MathF.PI * (3f - MathF.Sqrt(5f)));
                var radius = MathF.Sqrt(1f - (z * z));
                directions.Add(new Vector3(cosine * radius, sine * radius, z));
            }

            return [.. directions.Take(count)];
        }
    }
}
