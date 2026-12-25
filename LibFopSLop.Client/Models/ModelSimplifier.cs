using System.Numerics;

namespace LibFopSLop.Client.Models
{
    /// <summary>
    /// Makes the coarser levels of detail of a model by collapsing edges, cheapest first, where the cost is how far the
    /// surface moves (quadric error, Garland and Heckbert). A collapse moves a corner onto a neighbour, so every corner
    /// left is one the artist made, with its normal and texture coordinate. Texture seams, material borders and open
    /// edges hold at first and give way only when the target cannot be met otherwise, as the official viewer falls back
    /// from its precise to its sloppy method (LLModelPreview::genMeshOptimizerLODs).
    /// </summary>
    public static class ModelSimplifier
    {
        private const float OpenEdgeWeight = 10f;
        private const float SeamWeight = 1f;

        private enum Strictness
        {
            /// <summary>Seams and open edges only collapse along themselves; the surface keeps its connections.</summary>
            KeepSeams,

            /// <summary>Texture coordinates may stretch across a seam.</summary>
            KeepShape,

            /// <summary>Holes may close and sheets may join.</summary>
            Free,
        }

        /// <summary>Returns the model with about <paramref name="targetTriangles"/> triangles, or unchanged when it has no more than that.</summary>
        public static ModelGeometry Simplify(ModelGeometry source, int targetTriangles, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(source);
            targetTriangles = Math.Max(targetTriangles, 4);
            if (source.TriangleCount <= targetTriangles)
            {
                return source;
            }

            var work = new Work(source);
            foreach (var strictness in Enum.GetValues<Strictness>())
            {
                work.Collapse(targetTriangles, strictness, token);
                if (work.Live <= targetTriangles)
                {
                    break;
                }
            }

            if (work.Live > targetTriangles)
            {
                work.DropSmallParts(targetTriangles);
            }

            return work.ToGeometry();
        }

        private sealed class Work
        {
            private readonly IReadOnlyList<ModelFace> _source;
            private readonly List<Corner> _corners = [];
            private readonly List<Vector3> _points = [];
            private readonly List<List<int>> _pointTriangles = [];
            private readonly List<Quadric> _quadrics = [];
            private readonly List<int> _versions = [];
            private readonly List<Triangle> _triangles = [];

            public Work(ModelGeometry geometry)
            {
                _source = geometry.Faces;
                var ids = new Dictionary<Vector3, int>();
                for (var faceIndex = 0; faceIndex < _source.Count; faceIndex++)
                {
                    var face = _source[faceIndex];
                    var first = _corners.Count;
                    for (var index = 0; index < face.Positions.Length; index++)
                    {
                        if (ids.TryGetValue(face.Positions[index], out var point) == false)
                        {
                            point = _points.Count;
                            ids[face.Positions[index]] = point;
                            _points.Add(face.Positions[index]);
                            _pointTriangles.Add([]);
                            _quadrics.Add(default);
                            _versions.Add(0);
                        }

                        _corners.Add(new Corner(point, face.Normals[index], face.TextureCoordinates[index], face.Weights?[index] ?? default));
                    }

                    for (var index = 0; index + 2 < face.Indices.Length; index += 3)
                    {
                        var triangle = new Triangle(faceIndex, first + face.Indices[index], first + face.Indices[index + 1], first + face.Indices[index + 2]);
                        int a = _corners[triangle.A].Point, b = _corners[triangle.B].Point, c = _corners[triangle.C].Point;
                        if (a == b || b == c || a == c)
                        {
                            continue;
                        }

                        _pointTriangles[a].Add(_triangles.Count);
                        _pointTriangles[b].Add(_triangles.Count);
                        _pointTriangles[c].Add(_triangles.Count);
                        _triangles.Add(triangle);
                    }
                }

                Live = _triangles.Count;
                BuildQuadrics();
            }

            public int Live { get; private set; }

            public void Collapse(int target, Strictness strictness, CancellationToken token)
            {
                var queue = new PriorityQueue<Candidate, float>();
                for (var point = 0; point < _points.Count; point++)
                {
                    foreach (var neighbor in Neighbors(point))
                    {
                        Enqueue(queue, point, neighbor);
                    }
                }

                var steps = 0;
                while (Live > target && queue.TryDequeue(out var candidate, out _))
                {
                    if ((++steps & 1023) == 0)
                    {
                        token.ThrowIfCancellationRequested();
                    }

                    if (_versions[candidate.From] != candidate.FromVersion || _versions[candidate.To] != candidate.ToVersion
                        || TryCollapse(candidate.From, candidate.To, strictness) == false)
                    {
                        continue;
                    }

                    foreach (var neighbor in Neighbors(candidate.To))
                    {
                        Enqueue(queue, candidate.To, neighbor);
                        Enqueue(queue, neighbor, candidate.To);
                    }
                }
            }

            /// <summary>Removes whole pieces, smallest surface first, always leaving the largest.</summary>
            public void DropSmallParts(int target)
            {
                var part = new int[_points.Count];
                Array.Fill(part, -1);
                var areas = new List<float>();
                var counts = new List<int>();
                var pending = new Stack<int>();
                for (var start = 0; start < _points.Count; start++)
                {
                    if (part[start] >= 0 || _pointTriangles[start].Count == 0)
                    {
                        continue;
                    }

                    part[start] = areas.Count;
                    pending.Push(start);
                    var area = 0f;
                    var count = 0;
                    while (pending.TryPop(out var point))
                    {
                        foreach (var index in _pointTriangles[point])
                        {
                            var triangle = _triangles[index];
                            var a = _corners[triangle.A].Point;
                            if (a == point)
                            {
                                // Counted once, at its first corner.
                                area += AreaNormal(triangle).Length();
                                count++;
                            }

                            Visit(a);
                            Visit(_corners[triangle.B].Point);
                            Visit(_corners[triangle.C].Point);
                        }
                    }

                    areas.Add(area);
                    counts.Add(count);

                    void Visit(int point)
                    {
                        if (part[point] < 0)
                        {
                            part[point] = areas.Count;
                            pending.Push(point);
                        }
                    }
                }

                var drop = new HashSet<int>();
                foreach (var index in Enumerable.Range(0, areas.Count).OrderBy(index => areas[index]).SkipLast(1))
                {
                    if (Live <= target)
                    {
                        break;
                    }

                    drop.Add(index);
                    Live -= counts[index];
                }

                for (var index = 0; index < _triangles.Count; index++)
                {
                    if (_triangles[index].Dead == false && drop.Contains(part[_corners[_triangles[index].A].Point]))
                    {
                        _triangles[index] = _triangles[index] with { Dead = true };
                    }
                }
            }

            public ModelGeometry ToGeometry()
            {
                var faces = new ModelFace[_source.Count];
                for (var faceIndex = 0; faceIndex < faces.Length; faceIndex++)
                {
                    var map = new Dictionary<int, int>();
                    var positions = new List<Vector3>();
                    var normals = new List<Vector3>();
                    var coordinates = new List<Vector2>();
                    var weights = new List<ModelWeights>();
                    var indices = new List<int>();
                    foreach (var triangle in _triangles)
                    {
                        if (triangle.Dead == false && triangle.Face == faceIndex)
                        {
                            indices.Add(Map(triangle.A));
                            indices.Add(Map(triangle.B));
                            indices.Add(Map(triangle.C));
                        }
                    }

                    faces[faceIndex] = new ModelFace([.. positions], [.. normals], [.. coordinates], [.. indices])
                    {
                        Material = _source[faceIndex].Material,
                        Weights = _source[faceIndex].Weights is null ? null : [.. weights],
                    };

                    int Map(int corner)
                    {
                        if (map.TryGetValue(corner, out var index) == false)
                        {
                            index = positions.Count;
                            map[corner] = index;
                            positions.Add(_points[_corners[corner].Point]);
                            normals.Add(_corners[corner].Normal);
                            coordinates.Add(_corners[corner].TextureCoordinate);
                            weights.Add(_corners[corner].Weights);
                        }

                        return index;
                    }
                }

                return new ModelGeometry(faces);
            }

            private void BuildQuadrics()
            {
                // Which corners meet at each edge: one triangle means open, two with other corners means a seam.
                var edges = new Dictionary<(int, int), (int Triangle, int First, int Second, bool Open, bool Seam)>();
                for (var index = 0; index < _triangles.Count; index++)
                {
                    var triangle = _triangles[index];
                    var normal = AreaNormal(triangle);
                    var area = normal.Length();
                    if (area > 0)
                    {
                        var plane = Quadric.FromPlane(normal / area, _points[_corners[triangle.A].Point], area);
                        AddQuadric(_corners[triangle.A].Point, plane);
                        AddQuadric(_corners[triangle.B].Point, plane);
                        AddQuadric(_corners[triangle.C].Point, plane);
                    }

                    AddEdge(index, triangle.A, triangle.B);
                    AddEdge(index, triangle.B, triangle.C);
                    AddEdge(index, triangle.C, triangle.A);
                }

                foreach (var ((a, b), edge) in edges)
                {
                    if (edge.Open == false && edge.Seam == false)
                    {
                        continue;
                    }

                    // A wall standing on the edge, so that moving the edge sideways costs.
                    var along = _points[b] - _points[a];
                    var wall = Vector3.Cross(along, AreaNormal(_triangles[edge.Triangle]));
                    var length = wall.Length();
                    if (length > 0)
                    {
                        var quadric = Quadric.FromPlane(wall / length, _points[a], along.LengthSquared() * (edge.Open ? OpenEdgeWeight : SeamWeight));
                        AddQuadric(a, quadric);
                        AddQuadric(b, quadric);
                    }
                }

                void AddQuadric(int point, Quadric quadric)
                {
                    _quadrics[point] = _quadrics[point] + quadric;
                }

                void AddEdge(int triangle, int first, int second)
                {
                    int a = _corners[first].Point, b = _corners[second].Point;
                    if (a > b)
                    {
                        (a, b, first, second) = (b, a, second, first);
                    }

                    edges[(a, b)] = edges.TryGetValue((a, b), out var known)
                        ? known with { Open = false, Seam = known.Seam || known.First != first || known.Second != second }
                        : (triangle, first, second, true, false);
                }
            }

            private bool TryCollapse(int from, int to, Strictness strictness)
            {
                Span<(int From, int To)> moves = stackalloc (int, int)[8];
                var moveCount = 0;
                var shared = 0;
                foreach (var index in _pointTriangles[from])
                {
                    var triangle = _triangles[index];
                    if (CornerAt(triangle, to) is not { } target)
                    {
                        continue;
                    }

                    shared++;
                    var source = CornerAt(triangle, from)!.Value;
                    if (Find(moves[..moveCount], source) < 0 && moveCount < moves.Length)
                    {
                        moves[moveCount++] = (source, target);
                    }
                }

                if (shared == 0)
                {
                    return false;
                }

                if (strictness != Strictness.Free && (shared > 2 || (shared > 1 && IsOpen(from)) || CommonNeighbors(from, to) != shared))
                {
                    return false;
                }

                foreach (var index in _pointTriangles[from])
                {
                    var triangle = _triangles[index];
                    if (CornerAt(triangle, to) is not null)
                    {
                        continue;
                    }

                    if (strictness == Strictness.KeepSeams && Find(moves[..moveCount], CornerAt(triangle, from)!.Value) < 0)
                    {
                        return false;
                    }

                    var before = AreaNormal(triangle);
                    var after = AreaNormal(triangle, from, _points[to]);
                    var product = Vector3.Dot(before, after);
                    if (product <= 0.2f * before.Length() * after.Length() && before != Vector3.Zero)
                    {
                        // The triangle would fold over or shrink to a line.
                        return false;
                    }
                }

                foreach (var index in _pointTriangles[from])
                {
                    var triangle = _triangles[index];
                    if (CornerAt(triangle, to) is not null)
                    {
                        _triangles[index] = triangle with { Dead = true };
                        Live--;
                        foreach (var corner in (ReadOnlySpan<int>)[triangle.A, triangle.B, triangle.C])
                        {
                            if (_corners[corner].Point != from)
                            {
                                _pointTriangles[_corners[corner].Point].Remove(index);
                            }
                        }

                        continue;
                    }

                    var source = CornerAt(triangle, from)!.Value;
                    var move = Find(moves[..moveCount], source);
                    int target;
                    if (move >= 0)
                    {
                        target = moves[move].To;
                    }
                    else
                    {
                        // Across a seam: the corner keeps its looks and takes the new place.
                        target = _corners.Count;
                        _corners.Add(_corners[source] with { Point = to });
                        if (moveCount < moves.Length)
                        {
                            moves[moveCount++] = (source, target);
                        }
                    }

                    _triangles[index] = triangle.Replace(source, target);
                    _pointTriangles[to].Add(index);
                }

                _pointTriangles[from].Clear();
                _quadrics[to] = _quadrics[to] + _quadrics[from];
                _versions[from]++;
                _versions[to]++;
                return true;
            }

            private void Enqueue(PriorityQueue<Candidate, float> queue, int from, int to)
            {
                var length = Vector3.DistanceSquared(_points[from], _points[to]);
                var quadric = _quadrics[from] + _quadrics[to];

                // On flat ground every collapse is free; prefer short edges there, so triangles stay well shaped.
                var cost = quadric.Error(_points[to]) + (length * quadric.Weight * 1e-4f);
                queue.Enqueue(new Candidate(from, to, _versions[from], _versions[to]), cost);
            }

            private List<int> Neighbors(int point)
            {
                var neighbors = new List<int>(8);
                foreach (var index in _pointTriangles[point])
                {
                    var triangle = _triangles[index];
                    foreach (var corner in (ReadOnlySpan<int>)[triangle.A, triangle.B, triangle.C])
                    {
                        var other = _corners[corner].Point;
                        if (other != point && neighbors.Contains(other) == false)
                        {
                            neighbors.Add(other);
                        }
                    }
                }

                return neighbors;
            }

            private int CommonNeighbors(int first, int second)
            {
                var others = Neighbors(second);
                return Neighbors(first).Count(others.Contains);
            }

            /// <summary>True for a corner on an open edge: it has more neighbours than triangles.</summary>
            private bool IsOpen(int point)
            {
                return Neighbors(point).Count > _pointTriangles[point].Count;
            }

            private int? CornerAt(Triangle triangle, int point)
            {
                return _corners[triangle.A].Point == point ? triangle.A
                    : _corners[triangle.B].Point == point ? triangle.B
                    : _corners[triangle.C].Point == point ? triangle.C
                    : null;
            }

            private Vector3 AreaNormal(Triangle triangle, int moved = -1, Vector3 place = default)
            {
                var a = At(triangle.A);
                return Vector3.Cross(At(triangle.B) - a, At(triangle.C) - a);

                Vector3 At(int corner)
                {
                    var point = _corners[corner].Point;
                    return point == moved ? place : _points[point];
                }
            }

            private static int Find(ReadOnlySpan<(int From, int To)> moves, int from)
            {
                for (var index = 0; index < moves.Length; index++)
                {
                    if (moves[index].From == from)
                    {
                        return index;
                    }
                }

                return -1;
            }
        }

        private readonly record struct Corner(int Point, Vector3 Normal, Vector2 TextureCoordinate, ModelWeights Weights);

        private readonly record struct Candidate(int From, int To, int FromVersion, int ToVersion);

        private readonly record struct Triangle(int Face, int A, int B, int C, bool Dead = false)
        {
            public Triangle Replace(int corner, int with)
            {
                return new Triangle(Face, A == corner ? with : A, B == corner ? with : B, C == corner ? with : C);
            }
        }

        /// <summary>The summed squared distance to a set of planes, as a symmetric matrix, and the weight it was summed with.</summary>
        private readonly record struct Quadric(double Xx, double Xy, double Xz, double Xw, double Yy, double Yz, double Yw, double Zz, double Zw, double Ww, float Weight)
        {
            public static Quadric FromPlane(Vector3 normal, Vector3 point, float weight)
            {
                double x = normal.X, y = normal.Y, z = normal.Z;
                var w = -((x * point.X) + (y * point.Y) + (z * point.Z));
                return new Quadric(x * x * weight, x * y * weight, x * z * weight, x * w * weight, y * y * weight, y * z * weight,
                    y * w * weight, z * z * weight, z * w * weight, w * w * weight, weight);
            }

            public static Quadric operator +(Quadric left, Quadric right)
            {
                return new Quadric(left.Xx + right.Xx, left.Xy + right.Xy, left.Xz + right.Xz, left.Xw + right.Xw, left.Yy + right.Yy,
                    left.Yz + right.Yz, left.Yw + right.Yw, left.Zz + right.Zz, left.Zw + right.Zw, left.Ww + right.Ww, left.Weight + right.Weight);
            }

            public float Error(Vector3 point)
            {
                double x = point.X, y = point.Y, z = point.Z;
                var error = (Xx * x * x) + (Yy * y * y) + (Zz * z * z) + Ww
                    + (2 * ((Xy * x * y) + (Xz * x * z) + (Yz * y * z) + (Xw * x) + (Yw * y) + (Zw * z)));
                return (float)Math.Max(error, 0);
            }
        }
    }
}
