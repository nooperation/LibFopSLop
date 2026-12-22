using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldVertexCacheOptimizerTests
{
    [Fact]
    public void ReorderingKeepsEveryTriangleAndItsWinding()
    {
        var indices = ShuffledGrid(24, 24, seed: 7);
        var ordered = new int[indices.Length];

        WorldVertexCacheOptimizer.Optimize(indices, ordered, 25 * 25);

        Assert.Equal(Triangles(indices), Triangles(ordered));
    }

    [Fact]
    public void ReorderingAShuffledGridCutsVertexCacheMisses()
    {
        var indices = ShuffledGrid(40, 40, seed: 3);
        var ordered = new int[indices.Length];

        WorldVertexCacheOptimizer.Optimize(indices, ordered, 41 * 41);

        var before = WorldVertexCacheOptimizer.AverageCacheMissRatio(indices);
        var after = WorldVertexCacheOptimizer.AverageCacheMissRatio(ordered);
        // A shuffled list misses on nearly every index; a good order of a grid shades well under one vertex a triangle.
        Assert.True(before > 2.5, $"before {before}");
        Assert.True(after < 0.85, $"after {after}");
    }

    [Fact]
    public void DegenerateAndDuplicateTrianglesSurvive()
    {
        int[] indices = [0, 0, 1, 2, 3, 4, 2, 3, 4, 4, 4, 4, 1, 2, 0, 5, 6];
        var ordered = new int[indices.Length];

        WorldVertexCacheOptimizer.Optimize(indices, ordered, 7);

        Assert.Equal(Triangles(indices), Triangles(ordered));
        // The trailing partial triangle is copied as it was.
        Assert.Equal(new[] { 5, 6 }, ordered[15..]);
    }

    [Fact]
    public void EmptyInputAndOutOfRangeIndices()
    {
        WorldVertexCacheOptimizer.Optimize([], [], 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldVertexCacheOptimizer.Optimize([0, 1, 9], new int[3], 3));
    }

    private static int[] ShuffledGrid(int width, int height, int seed)
    {
        var triangles = new List<(int A, int B, int C)>(width * height * 2);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var corner = (y * (width + 1)) + x;
                triangles.Add((corner, corner + 1, corner + width + 1));
                triangles.Add((corner + 1, corner + width + 2, corner + width + 1));
            }
        }

        var random = new Random(seed);
        for (var index = triangles.Count - 1; index > 0; index--)
        {
            var other = random.Next(index + 1);
            (triangles[index], triangles[other]) = (triangles[other], triangles[index]);
        }

        var indices = new int[triangles.Count * 3];
        for (var index = 0; index < triangles.Count; index++)
        {
            indices[index * 3] = triangles[index].A;
            indices[(index * 3) + 1] = triangles[index].B;
            indices[(index * 3) + 2] = triangles[index].C;
        }

        return indices;
    }

    /// <summary>The triangles as sorted (a, b, c) triples in their stored corner order, so winding counts.</summary>
    private static List<(int, int, int)> Triangles(int[] indices)
    {
        var triangles = new List<(int, int, int)>(indices.Length / 3);
        for (var index = 0; index + 2 < indices.Length; index += 3)
        {
            triangles.Add((indices[index], indices[index + 1], indices[index + 2]));
        }

        triangles.Sort();
        return triangles;
    }
}
