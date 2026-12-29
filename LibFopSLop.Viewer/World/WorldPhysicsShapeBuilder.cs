using LibFopSLop.Client.Models;
using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>One prim to draw in the physics shape view.</summary>
    internal readonly record struct PhysicsShapeInput(
        WorldSceneObject Object,
        Matrix4x4 RenderTransform,
        byte ShapeType,
        float Cost,
        SecondLifeMeshPhysics? MeshPhysics);

    /// <summary>A run of vertices drawn with one colour.</summary>
    public readonly record struct PhysicsShapeRange(Vector4 Color, int FirstVertex, int VertexCount);

    /// <summary>
    /// Finished physics shape geometry in render space: filled triangles and wireframe lines, both as six floats per
    /// vertex (position, zero normal) for the selection program, with colour runs.
    /// </summary>
    public sealed record PhysicsShapeOverlay(
        float[] Fill,
        IReadOnlyList<PhysicsShapeRange> FillRanges,
        float[] Lines,
        IReadOnlyList<PhysicsShapeRange> LineRanges,
        int ObjectCount,
        int MissingDecompositions)
    {
        public static readonly PhysicsShapeOverlay Empty = new([], [], [], [], 0, 0);
    }

    /// <summary>
    /// Builds the geometry of <c>renderPhysicsShape</c> (llspatialpartition.cpp:2208-2518) for a set of prims. Unit-space
    /// shapes are cached per prim shape, detail and mesh asset, so a rebuild only re-transforms them.
    /// </summary>
    internal sealed class WorldPhysicsShapeBuilder
    {
        private const float OutlineHalfSize = 0.25f;

        private readonly Dictionary<(PhysicsShapeKind Kind, WorldPrimitiveParameters Parameters, int Detail), Vector3[]> _primShapes = [];
        private readonly Dictionary<Guid, MeshShapes> _meshShapes = [];
        private readonly List<Vector3> _scratch = [];
        private Vector3[]? _sphere;
        private Vector3[]? _cylinder;

        private sealed class MeshShapes
        {
            public required Vector3[] Hulls;
            public required Vector3[] BaseHull;
            public Vector3[]? PhysicsMesh;
        }

        public PhysicsShapeOverlay Build(IReadOnlyList<PhysicsShapeInput> inputs)
        {
            var fill = new List<float>(4096);
            var lines = new List<float>(4096);
            var fillRanges = new List<PhysicsShapeRange>();
            var lineRanges = new List<PhysicsShapeRange>();
            var objects = 0;
            var missing = 0;
            foreach (var input in inputs)
            {
                if (input.ShapeType == SecondLifePhysicsShapes.ShapeTypeNone)
                {
                    continue;
                }

                var worldObject = input.Object;
                var isMesh = (worldObject.GeometryType & 0x3F) == 5 && worldObject.GeometryAssetId != Guid.Empty;
                var isSculpt = worldObject.GeometryAssetId != Guid.Empty && isMesh == false;
                var meshShapes = isMesh && input.MeshPhysics is { } physics ? MeshShapesFor(worldObject.GeometryAssetId, physics) : null;
                var volume = WorldVolumeMeshBuilder.PhysicsVolumeParams(worldObject);
                var spec = SecondLifePhysicsShapes.Determine(
                    volume,
                    worldObject.Scale,
                    isMesh,
                    isSculpt,
                    hasDecomposition: meshShapes is not null,
                    forceConvex: input.ShapeType == SecondLifePhysicsShapes.ShapeTypeConvexHull);
                var color = SecondLifePhysicsShapes.CostColor(input.Cost);
                var wireColor = color * 0.5f;
                var transform = input.RenderTransform;
                objects++;
                switch (spec.Kind)
                {
                    case PhysicsShapeKind.UserMesh:
                        if (meshShapes is null)
                        {
                            missing++;
                            AppendOutline(lines, lineRanges, transform, SecondLifePhysicsShapes.MissingDecompositionColor);
                        }
                        else
                        {
                            var shape = meshShapes.Hulls.Length > 0 ? meshShapes.Hulls : meshShapes.PhysicsMesh ?? meshShapes.BaseHull;
                            AppendShape(fill, fillRanges, lines, lineRanges, shape, transform, color, wireColor, wire: true);
                        }

                        break;
                    case PhysicsShapeKind.UserConvex:
                    case PhysicsShapeKind.PrimConvex:
                        if (isMesh)
                        {
                            if (meshShapes is null)
                            {
                                missing++;
                                AppendOutline(lines, lineRanges, transform, SecondLifePhysicsShapes.MissingHullColor);
                            }
                            else if (meshShapes.BaseHull.Length == 0)
                            {
                                AppendOutline(lines, lineRanges, transform, SecondLifePhysicsShapes.BuildingHullColor);
                            }
                            else
                            {
                                AppendShape(fill, fillRanges, lines, lineRanges, meshShapes.BaseHull, transform, color, wireColor, wire: true);
                            }
                        }
                        else
                        {
                            var hull = PrimShape(PhysicsShapeKind.PrimConvex, worldObject, volume);
                            if (hull.Length == 0)
                            {
                                AppendOutline(lines, lineRanges, transform, SecondLifePhysicsShapes.MissingHullColor);
                            }
                            else
                            {
                                AppendShape(fill, fillRanges, lines, lineRanges, hull, transform, color, wireColor, wire: true);
                            }
                        }

                        break;
                    case PhysicsShapeKind.Box:
                    {
                        // drawBox(center, scale / (2 * object scale)) inside the object's matrix; the official keeps
                        // the centre in metres although it is applied in unit space (llspatialpartition.cpp:2427-2433).
                        var objectScale = Vector3.Max(worldObject.Scale, new Vector3(1e-4f));
                        var half = spec.Scale / (objectScale * 2f);
                        AppendShape(fill, fillRanges, lines, lineRanges, BoxTriangles(spec.Center, half), transform, color, wireColor, wire: false);
                        break;
                    }

                    case PhysicsShapeKind.Sphere:
                        AppendShape(fill, fillRanges, lines, lineRanges, _sphere ??= Canonical(sphere: true), transform, color, wireColor, wire: false);
                        break;
                    case PhysicsShapeKind.Cylinder:
                        AppendShape(fill, fillRanges, lines, lineRanges, _cylinder ??= Canonical(sphere: false), transform, color, wireColor, wire: false);
                        break;
                    case PhysicsShapeKind.PrimMesh:
                        AppendShape(fill, fillRanges, lines, lineRanges, PrimShape(PhysicsShapeKind.PrimMesh, worldObject, volume), transform, color, wireColor, wire: true);
                        break;
                    default:
                        // SCULPT: "TODO: implement sculpted prim physics display" (llspatialpartition.cpp:2508-2511).
                        objects--;
                        break;
                }
            }

            return new PhysicsShapeOverlay(fill.ToArray(), fillRanges, lines.ToArray(), lineRanges, objects, missing);
        }

        private Vector3[] PrimShape(PhysicsShapeKind kind, WorldSceneObject worldObject, in WorldVolumeMeshBuilder.VolumeParams volume)
        {
            var detail = SecondLifePhysicsShapes.PhysicsDetail(worldObject.Scale);
            var key = (kind, worldObject.Parameters, detail);
            if (_primShapes.TryGetValue(key, out var cached))
            {
                return cached;
            }

            _scratch.Clear();
            WorldVolumeMeshBuilder.AppendVolumeTriangles(volume, SecondLifePhysicsShapes.DetailScale(detail), _scratch);
            Vector3[] shape;
            if (kind == PhysicsShapeKind.PrimConvex)
            {
                var points = _scratch.Distinct().ToArray();
                _scratch.Clear();
                shape = ConvexHull3D.Build(points, _scratch) ? _scratch.ToArray() : [];
            }
            else
            {
                shape = _scratch.ToArray();
            }

            _primShapes[key] = shape;
            return shape;
        }

        private MeshShapes MeshShapesFor(Guid assetId, SecondLifeMeshPhysics physics)
        {
            if (_meshShapes.TryGetValue(assetId, out var cached))
            {
                return cached;
            }

            var hulls = new List<Vector3>();
            foreach (var hull in physics.Hulls)
            {
                ConvexHull3D.Build(hull, hulls);
            }

            var baseHull = new List<Vector3>();
            ConvexHull3D.Build(physics.BaseHull, baseHull);
            Vector3[]? physicsMesh = null;
            if (physics.PhysicsMeshPositions is { } positions && physics.PhysicsMeshIndices is { } indices)
            {
                physicsMesh = new Vector3[indices.Length - (indices.Length % 3)];
                for (var index = 0; index < physicsMesh.Length; index++)
                {
                    physicsMesh[index] = positions[(int)indices[index]];
                }
            }

            var shapes = new MeshShapes { Hulls = hulls.ToArray(), BaseHull = baseHull.ToArray(), PhysicsMesh = physicsMesh };
            _meshShapes[assetId] = shapes;
            return shapes;
        }

        private static Vector3[] Canonical(bool sphere)
        {
            var triangles = new List<Vector3>();
            WorldVolumeMeshBuilder.AppendVolumeTriangles(WorldVolumeMeshBuilder.CanonicalVolume(sphere), SecondLifePhysicsShapes.DetailScale(3), triangles);
            return triangles.ToArray();
        }

        internal static Vector3[] BoxTriangles(Vector3 center, Vector3 half)
        {
            Span<Vector3> corners = stackalloc Vector3[8];
            for (var index = 0; index < 8; index++)
            {
                corners[index] = center + new Vector3(
                    (index & 1) == 0 ? -half.X : half.X,
                    (index & 2) == 0 ? -half.Y : half.Y,
                    (index & 4) == 0 ? -half.Z : half.Z);
            }

            ReadOnlySpan<int> faces =
            [
                0, 2, 1, 1, 2, 3,
                4, 5, 6, 5, 7, 6,
                0, 1, 4, 1, 5, 4,
                2, 6, 3, 3, 6, 7,
                0, 4, 2, 2, 4, 6,
                1, 3, 5, 3, 7, 5,
            ];
            var triangles = new Vector3[faces.Length];
            for (var index = 0; index < faces.Length; index++)
            {
                triangles[index] = corners[faces[index]];
            }

            return triangles;
        }

        private static void AppendShape(
            List<float> fill,
            List<PhysicsShapeRange> fillRanges,
            List<float> lines,
            List<PhysicsShapeRange> lineRanges,
            Vector3[] triangles,
            Matrix4x4 transform,
            Vector4 color,
            Vector4 wireColor,
            bool wire)
        {
            if (triangles.Length < 3)
            {
                return;
            }

            var first = fill.Count / 6;
            foreach (var point in triangles)
            {
                AppendVertex(fill, Vector3.Transform(point, transform));
            }

            AddRange(fillRanges, color, first, triangles.Length);
            if (wire == false)
            {
                // The official skips implicit box/sphere/cylinder shapes in the wireframe pass.
                return;
            }

            first = lines.Count / 6;
            for (var index = 0; index + 2 < triangles.Length; index += 3)
            {
                var a = Vector3.Transform(triangles[index], transform);
                var b = Vector3.Transform(triangles[index + 1], transform);
                var c = Vector3.Transform(triangles[index + 2], transform);
                AppendVertex(lines, a);
                AppendVertex(lines, b);
                AppendVertex(lines, b);
                AppendVertex(lines, c);
                AppendVertex(lines, c);
                AppendVertex(lines, a);
            }

            AddRange(lineRanges, wireColor, first, (lines.Count / 6) - first);
        }

        /// <summary>drawBoxOutline(0, 0.25) in the object's unit space.</summary>
        private static void AppendOutline(List<float> lines, List<PhysicsShapeRange> lineRanges, Matrix4x4 transform, Vector4 color)
        {
            var first = lines.Count / 6;
            Span<Vector3> corners = stackalloc Vector3[8];
            for (var index = 0; index < 8; index++)
            {
                corners[index] = Vector3.Transform(
                    new Vector3(
                        (index & 1) == 0 ? -OutlineHalfSize : OutlineHalfSize,
                        (index & 2) == 0 ? -OutlineHalfSize : OutlineHalfSize,
                        (index & 4) == 0 ? -OutlineHalfSize : OutlineHalfSize),
                    transform);
            }

            ReadOnlySpan<int> edges = [0, 1, 1, 3, 3, 2, 2, 0, 4, 5, 5, 7, 7, 6, 6, 4, 0, 4, 1, 5, 2, 6, 3, 7];
            foreach (var corner in edges)
            {
                AppendVertex(lines, corners[corner]);
            }

            AddRange(lineRanges, color, first, edges.Length);
        }

        private static void AppendVertex(List<float> target, Vector3 position)
        {
            target.Add(position.X);
            target.Add(position.Y);
            target.Add(position.Z);
            target.Add(0f);
            target.Add(0f);
            target.Add(0f);
        }

        private static void AddRange(List<PhysicsShapeRange> ranges, Vector4 color, int first, int count)
        {
            if (count <= 0)
            {
                return;
            }

            if (ranges.Count > 0 && ranges[^1] is var last && last.Color == color && last.FirstVertex + last.VertexCount == first)
            {
                ranges[^1] = last with { VertexCount = last.VertexCount + count };
                return;
            }

            ranges.Add(new PhysicsShapeRange(color, first, count));
        }
    }
}
