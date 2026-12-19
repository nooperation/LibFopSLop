using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>
/// Terrain LOD stitching: a patch drawn at a finer stride than its neighbour must keep its edge on the neighbour's
/// coarser edge, or the T-junctions leave cracks that show the sky between distant patches.
/// </summary>
public sealed class WorldTerrainStitchTests
{
    private const int Size = 16;

    private static readonly WorldTerrainComposition s_composition =
        WorldTerrainComposition.ForRegion(new Vector4(5f, 10f, 15f, 20f), new Vector4(20f, 25f, 30f, 35f));

    [Theory]
    [InlineData(1, 2)]
    [InlineData(1, 4)]
    [InlineData(2, 4)]
    public void AFinerPatchKeepsItsEastEdgeOnTheCoarserNeighbour(int fineStep, int coarseStep)
    {
        var terrain = CreateTerrain();
        var fine = WorldMeshBuilder.BuildTerrainPatch(terrain[(0, 0)], terrain, fineStep, 0, s_composition, new TerrainEdgeSteps(0, coarseStep, 0, 0));
        var coarse = WorldMeshBuilder.BuildTerrainPatch(terrain[(1, 0)], terrain, coarseStep, 0, s_composition);

        AssertEdgeOnPolyline(fine, coarse, edgeX: Size, alongY: true);
    }

    [Fact]
    public void AFinerPatchKeepsItsNorthAndWestEdgesOnCoarserNeighbours()
    {
        var terrain = CreateTerrain();
        var fine = WorldMeshBuilder.BuildTerrainPatch(terrain[(1, 1)], terrain, 1, 0, s_composition, new TerrainEdgeSteps(4, 0, 0, 2));
        var north = WorldMeshBuilder.BuildTerrainPatch(terrain[(1, 2)], terrain, 2, 0, s_composition);
        var west = WorldMeshBuilder.BuildTerrainPatch(terrain[(0, 1)], terrain, 4, 0, s_composition);

        AssertEdgeOnPolyline(fine, north, edgeY: 2 * Size, alongY: false);
        AssertEdgeOnPolyline(fine, west, edgeX: Size, alongY: true);
    }

    [Fact]
    public void WithoutStitchingTheFixtureHasACrack()
    {
        var terrain = CreateTerrain();
        var fine = WorldMeshBuilder.BuildTerrainPatch(terrain[(0, 0)], terrain, 1, 0, s_composition);
        var coarse = WorldMeshBuilder.BuildTerrainPatch(terrain[(1, 0)], terrain, 4, 0, s_composition);

        Assert.True(MaximumEdgeGap(fine, coarse, edgeX: Size, edgeY: float.NaN, alongY: true) > 0.01f);
    }

    [Fact]
    public void StitchingLeavesInteriorAndSharedVerticesUnchanged()
    {
        var terrain = CreateTerrain();
        var plain = WorldMeshBuilder.BuildTerrainPatch(terrain[(1, 1)], terrain, 1, 0, s_composition);
        var stitched = WorldMeshBuilder.BuildTerrainPatch(terrain[(1, 1)], terrain, 1, 0, s_composition, new TerrainEdgeSteps(4, 4, 4, 4));

        Assert.Equal(plain.Indices, stitched.Indices);
        for (var index = 0; index < plain.Vertices.Length; index++)
        {
            var position = plain.Vertices[index].Position;
            var x = position.X - Size;
            var y = -position.Z - Size;
            var onEdge = x == 0 || x == Size || y == 0 || y == Size;
            var sharedWithCoarse = (x % 4 == 0) && (y % 4 == 0);
            if (onEdge == false || sharedWithCoarse)
            {
                Assert.Equal(plain.Vertices[index], stitched.Vertices[index]);
            }
        }
    }

    [Fact]
    public void EdgeStepsNameOnlyCoarserInRangeNeighbours()
    {
        var patch = new WorldTerrainPatch(5, 5, Size, new float[Size * Size]);
        var steps = new Dictionary<(int X, int Y), int>
        {
            [(4, 5)] = 4,
            [(6, 5)] = 1,
            [(5, 4)] = 2,
        };

        var edges = WorldMeshBuilder.ResolveTerrainEdgeSteps(patch, 2, steps);

        Assert.Equal(new TerrainEdgeSteps(4, 0, 0, 0), edges);
    }

    private static void AssertEdgeOnPolyline(TerrainPatchGeometry fine, TerrainPatchGeometry coarse, float edgeX = float.NaN, float edgeY = float.NaN, bool alongY = true)
    {
        Assert.True(MaximumEdgeGap(fine, coarse, edgeX, edgeY, alongY) < 1e-4f);
    }

    /// <summary>The largest height difference between the fine patch's edge vertices and the coarse edge polyline.</summary>
    private static float MaximumEdgeGap(TerrainPatchGeometry fine, TerrainPatchGeometry coarse, float edgeX, float edgeY, bool alongY)
    {
        // Render space: (x, height, -y).
        var polyline = coarse.Vertices
            .Where(vertex => OnEdge(vertex.Position))
            .Select(vertex => (Along: Along(vertex.Position), Height: vertex.Position.Y))
            .OrderBy(point => point.Along)
            .ToArray();
        Assert.True(polyline.Length >= 2);
        var gap = 0f;
        var tested = 0;
        foreach (var vertex in fine.Vertices.Where(vertex => OnEdge(vertex.Position)))
        {
            var along = Along(vertex.Position);
            if (along < polyline[0].Along || along > polyline[^1].Along)
            {
                continue;
            }

            var high = Array.FindIndex(polyline, point => point.Along >= along);
            var low = Math.Max(0, high - 1);
            var expected = polyline[high].Along == along || high == low
                ? polyline[high].Height
                : polyline[low].Height + ((polyline[high].Height - polyline[low].Height) * (along - polyline[low].Along) / (polyline[high].Along - polyline[low].Along));
            gap = MathF.Max(gap, MathF.Abs(expected - vertex.Position.Y));
            tested++;
        }

        Assert.True(tested > 2);
        return gap;

        bool OnEdge(Vector3 position) => alongY ? position.X == edgeX : -position.Z == edgeY;

        float Along(Vector3 position) => alongY ? -position.Z : position.X;
    }

    private static Dictionary<(int X, int Y), WorldTerrainPatch> CreateTerrain()
    {
        var terrain = new Dictionary<(int X, int Y), WorldTerrainPatch>();
        for (var patchY = 0; patchY < 3; patchY++)
        {
            for (var patchX = 0; patchX < 3; patchX++)
            {
                var heights = new float[Size * Size];
                for (var y = 0; y < Size; y++)
                {
                    for (var x = 0; x < Size; x++)
                    {
                        heights[y * Size + x] = 20f + (patchX * 1.5f) + (patchY * 0.5f) + ((((x * 7) + (y * 13)) % 11) * 0.4f);
                    }
                }

                terrain[(patchX, patchY)] = new WorldTerrainPatch(patchX, patchY, Size, heights);
            }
        }

        return terrain;
    }
}
